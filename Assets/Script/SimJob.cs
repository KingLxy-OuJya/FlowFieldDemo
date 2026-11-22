using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

//每条命令的运行时数据,给Job读
public struct OrderRuntime
{
    public Vector2 goal;
    public float radius;
    public int active;
}

//单位模拟的核心循环,跑在Burst里
[BurstCompile]
public struct SimJob : IJobParallelFor
{
    //读写
    public NativeArray<Vector2> position;
    public NativeArray<Vector2> velocity;
    public NativeArray<float> curMaxSpeed;
    public NativeArray<int> orderId;
    public NativeArray<int> cellOG;
    public NativeArray<float> yaw;
    public NativeArray<float> phase;
    public NativeArray<float> moveSpeed;
    public NativeArray<byte> moving;

    //只读
    [ReadOnly] public NativeArray<Vector2> positionPrev;
    [ReadOnly] public NativeArray<float> radius;
    [ReadOnly] public NativeArray<int> bucketHead;
    [ReadOnly] public NativeArray<int> bucketNext;
    [ReadOnly] public NativeArray<byte> cost;
    [ReadOnly] public NativeArray<OrderRuntime> orders;
    [ReadOnly] public NativeArray<Vector2> orderDirs;

    //网格参数
    public int cellW;
    public int cellH;
    public Vector2 gridOrigin;
    public float invCellDiameter;

    //桶参数
    public int bucketW;
    public int bucketH;
    public Vector2 bucketOrigin;
    public float bucketInvSize;

    //模拟参数
    public float dt;
    public float baseMaxSpeed;
    public float accel;
    public float sepWeight;
    public float sepScale;
    public float settleSpeed;
    public float roughMul;
    public float strideLength;
    public float runCycle;
    public bool constantRate;

    public void Execute(int i)
    {
        float2 pos = new float2(position[i].x, position[i].y);
        float2 vel = new float2(velocity[i].x, velocity[i].y);

        //1)取自己的命令
        int oid = orderId[i];
        bool hasOrder = false;
        float2 goal = default;
        float goalRadius = 0f;

        if (oid >= 0 && oid < orders.Length)
        {
            OrderRuntime o = orders[oid];

            if (o.active != 0)
            {
                hasOrder = true;
                goal = new float2(o.goal.x, o.goal.y);
                goalRadius = o.radius;
            }
            else
            {
                orderId[i] = -1;
            }
        }

        //2)采样方向场
        float2 flow = default;
        if (hasOrder) flow = sampleFlow(pos, oid);

        //3)分离
        float2 sep = separation(i, pos) * sepWeight;

        //4)到达
        float seek = 0f;
        if (hasOrder)
        {
            float dist = math.length(goal - pos);
            float band = math.max(0.35f, goalRadius * 0.12f);
            seek = math.saturate((dist - goalRadius) / band);

            if (dist < goalRadius) orderId[i] = -1;
        }

        //5)地形减速
        int cell = cellIndex(pos);
        float terrainMax = baseMaxSpeed;
        if (cell >= 0 && cost[cell] == 3) terrainMax *= roughMul;

        curMaxSpeed[i] = math.lerp(curMaxSpeed[i], terrainMax, math.saturate(3f * dt));

        //6)期望速度
        float speedCap = seek > 0.001f ? curMaxSpeed[i] : settleSpeed;
        float2 desired = flow * seek + sep;

        float desiredLen = math.length(desired);
        if (desiredLen > 1f) desired /= desiredLen;

        desired *= speedCap;

        float2 dv = desired - vel;
        float dvLen = math.length(dv);
        float maxStep = accel * dt;

        if (dvLen > maxStep && dvLen > 1e-5f) dv *= maxStep / dvLen;

        vel += dv;

        //7)积分 + 格级滑墙
        float2 from = pos;
        float2 to = pos + vel * dt;
        float2 solved = to;

        if (!passable(to))
        {
            float2 xOnly = new float2(to.x, from.y);
            float2 zOnly = new float2(from.x, to.y);

            if (passable(xOnly)) solved = xOnly;
            else if (passable(zOnly)) solved = zOnly;
            else solved = from;
        }

        pos = solved;

        //8)实际位移速度
        float actual = dt > 1e-5f ? math.length(pos - from) / dt : 0f;
        moveSpeed[i] = math.lerp(moveSpeed[i], actual, 1f - math.exp(-12f * dt));

        //9)移动状态
        byte m = moving[i];
        if (m == 0 && moveSpeed[i] > 0.4f) m = 1;
        else if (m == 1 && moveSpeed[i] < 0.15f) m = 0;

        moving[i] = m;

        //10)动画相位
        if (m != 0)
        {
            float rate = constantRate
                ? 1f / math.max(0.05f, runCycle)
                : moveSpeed[i] / math.max(0.01f, strideLength);

            phase[i] = math.frac(phase[i] + rate * dt);
        }

        //11)朝向
        float2 dir = pos - from;
        if (math.lengthsq(dir) > 1e-8f)
        {
            float target = math.atan2(dir.x, dir.y) * 57.29578f;
            float delta = target - yaw[i];

            delta = math.fmod(delta + 540f, 360f) - 180f;

            float step = 720f * dt;
            yaw[i] += math.clamp(delta, -step, step);
        }

        position[i] = new Vector2(pos.x, pos.y);
        velocity[i] = new Vector2(vel.x, vel.y);
    }

    //世界坐标所在格
    private int cellIndex(float2 p)
    {
        int x = (int)math.floor((p.x - gridOrigin.x) * invCellDiameter);
        int z = (int)math.floor((p.y - gridOrigin.y) * invCellDiameter);

        if ((uint)x >= (uint)cellW || (uint)z >= (uint)cellH) return -1;

        return x * cellH + z;
    }

    //这格能不能站
    private bool passable(float2 p)
    {
        int c = cellIndex(p);
        return c >= 0 && cost[c] != 255;
    }

    //方向场双线性采样
    private float2 sampleFlow(float2 p, int slot)
    {
        float fx = (p.x - gridOrigin.x) * invCellDiameter - 0.5f;
        float fz = (p.y - gridOrigin.y) * invCellDiameter - 0.5f;

        int x0 = (int)math.floor(fx);
        int z0 = (int)math.floor(fz);

        float tx = fx - x0;
        float tz = fz - z0;

        int cells = cellW * cellH;
        int baseIndex = slot * cells;

        float2 sum = default;
        float weightSum = 0f;

        for (int dz = 0; dz <= 1; dz++)
        {
            for (int dx = 0; dx <= 1; dx++)
            {
                int x = x0 + dx;
                int z = z0 + dz;

                if ((uint)x >= (uint)cellW || (uint)z >= (uint)cellH) continue;

                int c = x * cellH + z;
                if (cost[c] == 255) continue;

                Vector2 d = orderDirs[baseIndex + c];
                float2 dir = new float2(d.x, d.y);

                if (math.lengthsq(dir) < 1e-8f) continue;

                float w = ((dx == 0) ? 1f - tx : tx) * ((dz == 0) ? 1f - tz : tz);
                if (w <= 0f) continue;

                sum += dir * w;
                weightSum += w;
            }
        }

        if (weightSum <= 1e-4f) return default;

        sum /= weightSum;

        float len = math.length(sum);
        return len > 1e-5f ? sum / len : default;
    }

    //分离:只看自己所在粗格和周围一圈
    private float2 separation(int self, float2 p)
    {
        int og = cellOG[self];
        if (og < 0) return default;

        int bx = og / bucketH;
        int by = og % bucketH;

        float2 push = default;

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = bx + dx;
                int y = by + dy;

                if ((uint)x >= (uint)bucketW || (uint)y >= (uint)bucketH) continue;

                int bucket = x * bucketH + y;

                for (int j = bucketHead[bucket]; j >= 0; j = bucketNext[j])
                {
                    if (j == self) continue;

                    Vector2 other = positionPrev[j];
                    float2 diff = p - new float2(other.x, other.y);
                    float d2 = math.lengthsq(diff);

                    float want = (radius[self] + radius[j]) * sepScale;
                    if (d2 >= want * want) continue;

                    if (d2 < 1e-6f)
                    {
                        float a = self * 2.399963f;
                        diff = new float2(math.cos(a), math.sin(a));
                        d2 = 1f;
                    }

                    float d = math.sqrt(d2);
                    push += diff / d * (1f - d / want);
                }
            }
        }

        return push;
    }
}
