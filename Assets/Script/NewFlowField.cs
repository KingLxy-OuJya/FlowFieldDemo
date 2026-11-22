using System;
using System.Collections.Generic;
using UnityEngine;

//流场的纯数据层:几何,地形代价,积分场,方向场
public sealed class NewFlowField
{
    //格子代价表
    public const byte normalCost = 1;
    public const byte roughCost = 3;
    public const byte blockedCost = 255;
    public const ushort unReachableCost = ushort.MaxValue;

    //积分场边权:直走7,斜走10,比值1.4286近似根号2
    private const int straightWeight = 7;
    private const int diagonalWeight = 10;

    //桶队列数量,最大边权是roughCost乘diagonalWeight等于30,再加1
    private const int bucketCount = 31;

    //格子场中每个格子的基本信息
    public readonly int width;
    public readonly int height;
    public readonly float cellRadius;
    public readonly float cellDiameter;
    public readonly Vector2 originPos;

    //流场所需要铺设的场
    public readonly byte[] costField;
    public readonly ushort[] integrationField;
    public readonly Vector2[] directionField;

    //网格数
    public int Count => width * height;

    //是否存在非普通地形的格子
    public bool hasWeightTerrain { get; private set; }

    //当前目标格索引,-1表示还没有目标
    public int goalCell { get; private set; } = -1;

    //按距离分桶的队列,所有实例共用,构建是串行的
    private static Queue<int>[] openBuckets;

    //初始化流场
    public NewFlowField(int width, int height, float cellRadius, Vector2 origin)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (cellRadius <= 0f) throw new ArgumentOutOfRangeException(nameof(cellRadius));

        this.width = width;
        this.height = height;
        this.cellRadius = cellRadius;
        this.cellDiameter = 2f * cellRadius;
        this.originPos = origin;

        int n = width * height;
        costField = new byte[n];
        integrationField = new ushort[n];
        directionField = new Vector2[n];

        Array.Fill(costField, normalCost);
        Array.Fill(integrationField, unReachableCost);

    }

    //从行列得到网格索引
    public int Index(int x, int y)
    {
        return x * height + y;
    }

    //从网格索引得到对应行列
    public void Decompose(int index, out int x, out int y)
    {
        x = index / height;
        y = index % height;
    }

    //判断网格是否合法,两种方式(行列和索引)
    public bool inBounds(int x, int y) => (uint)x < (uint)width && (uint)y < (uint)height;
    public bool inBounds(int index) => (uint)index < (uint)Count;

    //查找网格中心从初始位置的偏移量,两种方式(行列和索引)
    public Vector2 centerOf(int x, int y) =>
        new Vector2(originPos.x + (x + 0.5f) * cellDiameter,
                    originPos.y + (y + 0.5f) * cellDiameter);

    public Vector2 centerOf(int index)
    {
        Decompose(index, out int x, out int y);
        return centerOf(x, y);
    }

    //格子中心的世界坐标,两种方式(行列和索引)
    public Vector3 center3Of(int x, int y)
    {
        Vector2 c = centerOf(x, y);
        return new Vector3(c.x, 0f, c.y);
    }

    public Vector3 center3Of(int index)
    {
        Vector2 c = centerOf(index);
        return new Vector3(c.x, 0f, c.y);
    }

    //世界坐标转行列,越界不校验
    public int cellXFromWorld(float worldX) => Mathf.FloorToInt((worldX - originPos.x) / cellDiameter);
    public int cellYFromWorld(float worldZ) => Mathf.FloorToInt((worldZ - originPos.y) / cellDiameter);

    //世界坐标转索引,越界返回false
    public bool tryWorldToIndex(Vector3 world, out int index)
    {
        int x = cellXFromWorld(world.x);
        int y = cellYFromWorld(world.z);
        if (!inBounds(x, y))
        {
            index = -1;
            return false;
        }
        index = Index(x, y);
        return true;
    }

    public int worldToIndex(Vector3 world) => tryWorldToIndex(world, out int i) ? i : -1;

    //取相对邻居,越界返回-1
    public int neighbor(int index, int dx, int dy)
    {
        Decompose(index, out int x, out int y);
        x += dx;
        y += dy;
        return inBounds(x, y) ? Index(x, y) : -1;
    }

    //能否通行
    public bool isPassable(int index) => inBounds(index) && costField[index] != blockedCost;
    public bool isBlocked(int index) => inBounds(index) && costField[index] == blockedCost;

    //是否可达,能走到目标
    public bool isReachable(int index) => inBounds(index) && integrationField[index] != unReachableCost;

    //取格子句柄
    public NewCell cellAt(int index) =>
        inBounds(index) ? new NewCell(index, centerOf(index)) : NewCell.invalid;

    //从世界坐标取格子
    public bool tryGetCell(Vector3 world, out NewCell cell)
    {
        if (tryWorldToIndex(world, out int index))
        {
            cell = new NewCell(index, centerOf(index));
            return true;
        }
        cell = NewCell.invalid;
        return false;
    }

    //局部开敞度,8邻居中可通行的个数(0..8),不占内存,按需调用
    public int openness(int index)
    {
        int open = 0;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int n = neighbor(index, dx, dy);
                if (n >= 0 && costField[n] != blockedCost) open++;
            }
        }
        return open;
    }

    //积分场换算成格子单位,用于调试和距离判断
    public float distanceOf(int index) =>
        integrationField[index] == unReachableCost
            ? float.PositiveInfinity
            : integrationField[index] / (float)straightWeight;

    //构建地形代价,一次性整块查询后光栅化,不是每格一次OverlapBox
    //agentRadius:格子中心离墙小于它的位置站不进去,直接标blocked
    public void buildCostField(int impassableLayer, int roughLayer, float agentRadius)
    {
        Array.Fill(costField, normalCost);
        hasWeightTerrain = false;

        int mask = 0;
        if (impassableLayer >= 0) mask |= 1 << impassableLayer;
        if (roughLayer >= 0) mask |= 1 << roughLayer;
        if (mask == 0) return;

        Vector3 gridCenter = new Vector3(
            originPos.x + width * cellDiameter * 0.5f, 0f,
            originPos.y + height * cellDiameter * 0.5f);
        Vector3 gridHalf = new Vector3(
            width * cellDiameter * 0.5f, 64f,
            height * cellDiameter * 0.5f);

        Collider[] hits = Physics.OverlapBox(
            gridCenter, gridHalf, Quaternion.identity, mask, QueryTriggerInteraction.Ignore);

        //不可通行优先
        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i];
            if (col == null || col.gameObject.layer != impassableLayer) continue;
            rasterizeImpassable(col, agentRadius);
        }

        //粗地次之
        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i];
            if (col == null || col.gameObject.layer != roughLayer) continue;
            rasterizeRough(col);
        }
    }

    //把不可通行碰撞体光栅化成格子,中心到表面距离小于等于角色半径则不可通行
    private void rasterizeImpassable(Collider col, float agentRadius)
    {
        Bounds b = col.bounds;
        float pad = Mathf.Max(agentRadius, 0.001f);
        float pad2 = pad * pad;

        int x0 = cellXFromWorld(b.min.x - pad);
        int x1 = cellXFromWorld(b.max.x + pad);
        int y0 = cellYFromWorld(b.min.z - pad);
        int y1 = cellYFromWorld(b.max.z + pad);

        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                if (!inBounds(x, y)) continue;

                Vector3 p = center3Of(x, y);
                Vector3 closest = col.ClosestPoint(p);
                if ((closest - p).sqrMagnitude <= pad2)
                    costField[Index(x, y)] = blockedCost;
            }
        }
    }

    //把粗地按俯视投影光栅化成格子
    private void rasterizeRough(Collider col)
    {
        Bounds b = col.bounds;

        int x0 = cellXFromWorld(b.min.x);
        int x1 = cellXFromWorld(b.max.x);
        int y0 = cellYFromWorld(b.min.z);
        int y1 = cellYFromWorld(b.max.z);

        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                if (!inBounds(x, y)) continue;

                Vector2 c = centerOf(x, y);
                if (c.x < b.min.x || c.x > b.max.x || c.y < b.min.z || c.y > b.max.z) continue;

                int i = Index(x, y);
                if (costField[i] == normalCost)
                {
                    costField[i] = roughCost;
                    hasWeightTerrain = true;
                }
            }
        }
    }

    //换目标:清空方向场,重建积分场,再生成方向场
    public bool build(int goalIndex)
    {
        if (!inBounds(goalIndex)) return false;
        if (costField[goalIndex] == blockedCost)
        {
            goalIndex = nearestPassable(goalIndex);
            if (goalIndex < 0) return false;
        }

        resetFlow();
        if (!buildIntegrationField(goalIndex)) return false;
        buildDirectionField();
        return true;
    }

    //构建积分场,从目标格按桶队列向外扩散,对角按根号2倍代价
    public bool buildIntegrationField(int goalIndex)
    {
        resetIntegration();
        if (!inBounds(goalIndex)) return false;

        if (costField[goalIndex] == blockedCost)
        {
            goalIndex = nearestPassable(goalIndex);
            if (goalIndex < 0) return false;
        }

        if (openBuckets == null)
        {
            openBuckets = new Queue<int>[bucketCount];
            for (int i = 0; i < bucketCount; i++) openBuckets[i] = new Queue<int>(256);
        }

        for (int i = 0; i < bucketCount; i++) openBuckets[i].Clear();

        goalCell = goalIndex;
        integrationField[goalIndex] = 0;
        openBuckets[0].Enqueue(goalIndex);

        int pending = 1;
        int dist = 0;

        while (pending > 0)
        {
            //跳过空桶,桶数量是最大边权加1,所以距离只会往前推进
            while (openBuckets[dist % bucketCount].Count == 0) dist++;

            Queue<int> bucket = openBuckets[dist % bucketCount];
            int cur = bucket.Dequeue();
            pending--;

            //过期条目,同一个格子已经被更短的距离更新过
            if (integrationField[cur] != dist) continue;

            Decompose(cur, out int cx, out int cy);

            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;

                    int nx = cx + dx;
                    int ny = cy + dy;
                    if (!inBounds(nx, ny)) continue;

                    int n = Index(nx, ny);
                    if (costField[n] == blockedCost) continue;

                    //斜向防穿角:两侧正交邻居都不可通行时不能斜走
                    if (dx != 0 && dy != 0 &&
                        costField[Index(cx + dx, cy)] == blockedCost &&
                        costField[Index(cx, cy + dy)] == blockedCost) continue;

                    int weight = (dx != 0 && dy != 0) ? diagonalWeight : straightWeight;
                    int cand = dist + weight * costField[n];

                    //ushort装不下就当不可达
                    if (cand >= unReachableCost) continue;
                    if (cand >= integrationField[n]) continue;

                    integrationField[n] = (ushort)cand;
                    openBuckets[cand % bucketCount].Enqueue(n);
                    pending++;
                }
            }
        }

        return true;
    }

    //生成方向场:每个格子指向积分值最小的邻居,斜向同样防穿角
    public void buildDirectionField()
    {
        for (int i = 0; i < Count; i++)
        {
            directionField[i] = Vector2.zero;

            if (costField[i] == blockedCost) continue;
            if (integrationField[i] == unReachableCost) continue;

            Decompose(i, out int cx, out int cy);

            int best = integrationField[i];
            int bestDx = 0;
            int bestDy = 0;
            bool bestIsDiagonal = true;

            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;

                    int nx = cx + dx;
                    int ny = cy + dy;
                    if (!inBounds(nx, ny)) continue;

                    int n = Index(nx, ny);
                    if (costField[n] == blockedCost) continue;

                    if (dx != 0 && dy != 0 &&
                        costField[Index(cx + dx, cy)] == blockedCost &&
                        costField[Index(cx, cy + dy)] == blockedCost) continue;

                    int cand = integrationField[n];
                    bool candIsDiagonal = dx != 0 && dy != 0;

                    //值更小就换,值相同优先直走,减少锯齿
                    if (cand < best || (cand == best && bestIsDiagonal && !candIsDiagonal))
                    {
                        best = cand;
                        bestDx = dx;
                        bestDy = dy;
                        bestIsDiagonal = candIsDiagonal;
                    }
                }
            }

            //目标格和孤立格没有方向
            if (bestDx == 0 && bestDy == 0) continue;

            directionField[i] = new Vector2(bestDx, bestDy).normalized;
        }
    }

    //从指定格子向外一圈圈找最近的可通行格,找不到返回-1
    private int nearestPassable(int index)
    {
        Decompose(index, out int cx, out int cy);

        int maxStep = Mathf.Max(width, height);
        for (int step = 1; step < maxStep; step++)
        {
            for (int dy = -step; dy <= step; dy++)
            {
                for (int dx = -step; dx <= step; dx++)
                {
                    //只扫当前这一圈
                    if (Mathf.Abs(dx) != step && Mathf.Abs(dy) != step) continue;

                    int nx = cx + dx;
                    int ny = cy + dy;
                    if (!inBounds(nx, ny)) continue;

                    int n = Index(nx, ny);
                    if (costField[n] != blockedCost) return n;
                }
            }
        }

        return -1;
    }

    //克隆一份地形,给多目标用,代价场不重复算
    public NewFlowField cloneTerrain()
    {
        NewFlowField copy = new NewFlowField(width, height, cellRadius, originPos);
        Array.Copy(costField, copy.costField, costField.Length);
        copy.hasWeightTerrain = hasWeightTerrain;
        return copy;
    }

    //换目标前清空积分场
    public void resetIntegration() => Array.Fill(integrationField, unReachableCost);

    //换目标前清空方向场
    public void resetFlow() => Array.Clear(directionField, 0, directionField.Length);
}
