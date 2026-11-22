using System;
using Unity.Collections;
using UnityEngine;

//所有角色的数据容器:并列数组(SoA)用NativeArray,外加一张粗格子的空间桶
public sealed class NewAgentState : IDisposable
{
    //最大数量
    public readonly int capacity;

    //当前数量
    public int count;

    //位置(世界xz)
    public NativeArray<Vector2> position;

    //速度(世界xz)
    public NativeArray<Vector2> velocity;

    //上一帧的位置快照,给Job做邻居查询(只读缓冲)
    public NativeArray<Vector2> positionPrev;

    //半径
    public NativeArray<float> radius;

    //配置的最大速度
    public NativeArray<float> maxSpeed;

    //当前最大速度,受地形影响会变慢
    public NativeArray<float> curMaxSpeed;

    //朝向(度)
    public NativeArray<float> yaw;

    //动画相位(0..1)
    public NativeArray<float> phase;

    //平滑后的实际移动速度,用来判断停顿
    public NativeArray<float> moveSpeed;

    //是否在移动,带滞回
    public NativeArray<byte> moving;

    //是否被框选
    public NativeArray<byte> selected;

    //跟随的命令编号,-1表示没有命令
    public NativeArray<int> orderId;

    //所在索引格
    public NativeArray<int> cellDG;

    //所在粗格子
    public NativeArray<int> cellOG;

    //视图,可以为空
    public readonly Transform[] view;

    //粗格子大小,用于分离查询
    public readonly float bucketSize;

    //粗格子的宽高
    public readonly int bucketWidth;
    public readonly int bucketHeight;

    //粗格子的原点
    public readonly Vector2 bucketOrigin;

    //桶头
    public NativeArray<int> bucketHead;

    //同格下一个
    public NativeArray<int> bucketNext;

    //初始化
    public NewAgentState(int capacity, NewFlowField field, float bucketSize)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (bucketSize <= 0f) throw new ArgumentOutOfRangeException(nameof(bucketSize));

        this.capacity = capacity;
        this.bucketSize = bucketSize;
        this.bucketOrigin = field.originPos;

        bucketWidth = Mathf.Max(1, Mathf.CeilToInt(field.width * field.cellDiameter / bucketSize));
        bucketHeight = Mathf.Max(1, Mathf.CeilToInt(field.height * field.cellDiameter / bucketSize));

        const Allocator alloc = Allocator.Persistent;

        position = new NativeArray<Vector2>(capacity, alloc);
        velocity = new NativeArray<Vector2>(capacity, alloc);
        positionPrev = new NativeArray<Vector2>(capacity, alloc);
        radius = new NativeArray<float>(capacity, alloc);
        maxSpeed = new NativeArray<float>(capacity, alloc);
        curMaxSpeed = new NativeArray<float>(capacity, alloc);
        yaw = new NativeArray<float>(capacity, alloc);
        phase = new NativeArray<float>(capacity, alloc);
        moveSpeed = new NativeArray<float>(capacity, alloc);
        moving = new NativeArray<byte>(capacity, alloc);
        selected = new NativeArray<byte>(capacity, alloc);
        orderId = new NativeArray<int>(capacity, alloc);
        cellDG = new NativeArray<int>(capacity, alloc);
        cellOG = new NativeArray<int>(capacity, alloc);
        view = new Transform[capacity];

        bucketHead = new NativeArray<int>(bucketWidth * bucketHeight, alloc);
        bucketNext = new NativeArray<int>(capacity, alloc);

        for (int i = 0; i < bucketHead.Length; i++) bucketHead[i] = -1;

        for (int i = 0; i < capacity; i++)
        {
            cellDG[i] = -1;
            cellOG[i] = -1;
            orderId[i] = -1;
            bucketNext[i] = -1;
        }
    }

    //粗格子的行列
    public void bucketCoords(int bucket, out int x, out int y)
    {
        x = bucket / bucketHeight;
        y = bucket % bucketHeight;
    }

    //粗格子的索引
    public int bucketIndex(int x, int y) => x * bucketHeight + y;

    //粗格子范围判断
    public bool inBucketRange(int x, int y) => (uint)x < (uint)bucketWidth && (uint)y < (uint)bucketHeight;

    //世界坐标对应的粗格子
    public int bucketIndexOf(Vector2 p)
    {
        int x = Mathf.FloorToInt((p.x - bucketOrigin.x) / bucketSize);
        int y = Mathf.FloorToInt((p.y - bucketOrigin.y) / bucketSize);
        x = Mathf.Clamp(x, 0, bucketWidth - 1);
        y = Mathf.Clamp(y, 0, bucketHeight - 1);
        return x * bucketHeight + y;
    }

    //桶头
    public int bucketHeadAt(int bucket) => bucketHead[bucket];

    //同格下一个
    public int bucketNextAt(int index) => bucketNext[index];

    //每帧重建桶,链表头插
    public void rebuildBuckets()
    {
        for (int i = 0; i < bucketHead.Length; i++) bucketHead[i] = -1;

        for (int i = 0; i < count; i++)
        {
            int c = bucketIndexOf(position[i]);
            cellOG[i] = c;
            bucketNext[i] = bucketHead[c];
            bucketHead[c] = i;
        }
    }

    //新增一个角色,返回索引,-1表示满了
    public int spawn(Vector2 pos, float agentRadius, float agentMaxSpeed, Transform agentView)
    {
        if (count >= capacity) return -1;

        int i = count++;
        position[i] = pos;
        velocity[i] = Vector2.zero;
        radius[i] = agentRadius;
        maxSpeed[i] = agentMaxSpeed;
        curMaxSpeed[i] = agentMaxSpeed;
        yaw[i] = 0f;
        phase[i] = UnityEngine.Random.value;
        moveSpeed[i] = 0f;
        moving[i] = 1;
        selected[i] = 0;
        orderId[i] = -1;
        cellDG[i] = -1;

        view[i] = agentView;

        //新角色直接挂进桶,不用等下一次重建
        int c = bucketIndexOf(pos);
        cellOG[i] = c;
        bucketNext[i] = bucketHead[c];
        bucketHead[c] = i;

        return i;
    }

    //删除一个角色,返回要销毁的视图
    public Transform removeAt(int index)
    {
        if ((uint)index >= (uint)count) return null;

        Transform removed = view[index];
        int last = count - 1;

        if (index != last)
        {
            position[index] = position[last];
            velocity[index] = velocity[last];
            radius[index] = radius[last];
            maxSpeed[index] = maxSpeed[last];
            curMaxSpeed[index] = curMaxSpeed[last];
            yaw[index] = yaw[last];
            phase[index] = phase[last];
            moveSpeed[index] = moveSpeed[last];
            moving[index] = moving[last];
            selected[index] = selected[last];
            orderId[index] = orderId[last];
            cellDG[index] = cellDG[last];
            cellOG[index] = cellOG[last];
            view[index] = view[last];
        }

        view[last] = null;
        count = last;
        return removed;
    }

    //附近有没有角色,生成时用来避免叠在一起
    public bool hasAgentNear(Vector2 p, float minDist)
    {
        bucketCoords(bucketIndexOf(p), out int bx, out int by);
        float min2 = minDist * minDist;

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = bx + dx;
                int y = by + dy;
                if (!inBucketRange(x, y)) continue;

                for (int j = bucketHeadAt(bucketIndex(x, y)); j >= 0; j = bucketNextAt(j))
                {
                    if ((position[j] - p).sqrMagnitude < min2) return true;
                }
            }
        }

        return false;
    }

    //释放原生内存
    public void Dispose()
    {
        position.Dispose();
        velocity.Dispose();
        positionPrev.Dispose();
        radius.Dispose();
        maxSpeed.Dispose();
        curMaxSpeed.Dispose();
        yaw.Dispose();
        phase.Dispose();
        moveSpeed.Dispose();
        moving.Dispose();
        selected.Dispose();
        orderId.Dispose();
        cellDG.Dispose();
        cellOG.Dispose();
        bucketHead.Dispose();
        bucketNext.Dispose();
    }
}
