using System.Diagnostics;
using Unity.Collections;
using Unity.Jobs;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Profiling;

//角色模拟:采样流场,分离,积分,滑墙,写Transform
public sealed class NewCrowdSim : MonoBehaviour
{
    //网格
    [Min(1)] public int width = 60;
    [Min(1)] public int height = 60;
    [Min(0.01f)] public float cellRadius = 0.2f;
    public Vector2 origin = Vector2.zero;

    //地形
    public string impassableLayerName = "impassible";
    public string roughLayerName = "RoughTerrain";
    [Min(0f)] public float agentRadius = 0.28f;

    //角色
    public Transform agentPrefab;
    [Min(0.1f)] public float maxSpeed = 2.2f;
    [Min(0.1f)] public float accel = 14f;
    [Min(0f)] public float separationWeight = 1.3f;
    [Min(1f)] public float separationScale = 1.15f;
    [Min(1)] public int maxAgents = 2000;
    [Min(1)] public int spawnPerClick = 10;
    [Min(0.1f)] public float spawnRadius = 1.2f;
    [Min(0.1f)] public float minSpawnSpacing = 0.6f;

    //用烘焙网格渲染真Noire,关掉则用胶囊
    public bool useVat = true;

    //跑步循环一个周期的位移,用来推进动画相位
    public float strideLength = 1.52f;

    //动画固定步频,不跟速度走,避免到点时变成慢动作,代价是轻微滑步
    public bool constantAnimRate = true;

    //跑步一个循环的长度(秒)
    public float runCycle = 0.7f;

    //进入目标圆后的最大速度,让人堆慢慢安定
    [Min(0.1f)] public float settleSpeed = 1f;

    //粗地上的速度倍率
    [Range(0.1f, 1f)] public float roughSpeedMul = 0.45f;

    //视图高度偏移,胶囊用0.775,脚跟原点的模型用0
    public float viewYOffset = 0.775f;

    //调试
    public bool showHud = true;
    public bool drawDebug = true;
    public bool drawCost = true;
    public bool drawDirection = true;
    public bool drawAgents = true;
    [Min(1)] public int gizmoStride = 2;

    public NewFlowField field { get; private set; }
    public NewAgentState state { get; private set; }

    //同时存在的命令上限
    [Min(1)] public int maxOrders = 32;

    //一条移动命令对应一张流场
    private sealed class Order
    {
        public NewFlowField field;
        public Vector2 goal;
        public float radius;
        public int refCount;
        public float idle;
        public bool active;
    }

    //所有命令,下标就是单位的orderId
    private readonly System.Collections.Generic.List<Order> orders =
        new System.Collections.Generic.List<Order>();

    //所有命令的方向场拼成一条大数组,下标 = slot * cellCount + cell
    private NativeArray<Vector2> orderDirs;

    //给Job读的命令数据
    private NativeArray<OrderRuntime> orderRuntime;

    //代价场拷贝,给Job读
    private NativeArray<byte> costNative;

    //贴墙格标记,用来筛出需要几何推出的单位
    private NativeArray<byte> nearWall;

    private float simMs;

    //分段耗时
    private float bucketMs;
    private float jobMs;
    private float geomMs;
    private float viewMs;

    //帧时间/帧率(指数平滑)
    private float frameMs = 16.6f;
    private float frameMsWorst = 16.6f;

    //最差帧的统计窗口
    private float worstWindow;

    //HUD 是否显示分段
    private bool hudDetail = true;

    //渲染统计,拿不到就跳过
    private NewNoireVatRender vatRender;

    //HUD 文本缓存,避免每帧新建
    private readonly System.Text.StringBuilder hudSb = new System.Text.StringBuilder(320);

    //URP 真实绘制调用计数(拿不到就是无效)
    private ProfilerRecorder drawCallsRecorder;
    private ProfilerRecorder setPassRecorder;

    private readonly Plane groundPlane = new Plane(Vector3.up, Vector3.zero);

    //墙体碰撞体,用来做几何推出
    private Collider[] walls;

    //框选起点和状态
    private Vector2 dragStart;
    private bool dragging;

    //按下和拖拽判定的像素差
    private const float dragThreshold = 8f;

    //初始化网格和代价场,开局不给目标
    private void Awake()
    {
        field = new NewFlowField(width, height, cellRadius, origin);

        vatRender = FindFirstObjectByType<NewNoireVatRender>();

        try
        {
            drawCallsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            setPassRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
        }
        catch
        {
            //某些版本没有这些计数器,忽略
        }

        int impassable = LayerMask.NameToLayer(impassableLayerName);
        int rough = LayerMask.NameToLayer(roughLayerName);
        if (impassable < 0) UnityEngine.Debug.LogError($"层 '{impassableLayerName}' 不存在");
        if (rough < 0) UnityEngine.Debug.LogError($"层 '{roughLayerName}' 不存在");

        field.buildCostField(impassable, rough, agentRadius);

        collectWalls(impassable);

        state = new NewAgentState(maxAgents, field, 1f);

        //给Job准备的原生数据
        int cells = field.Count;

        orderDirs = new NativeArray<Vector2>(maxOrders * cells, Allocator.Persistent);
        orderRuntime = new NativeArray<OrderRuntime>(maxOrders, Allocator.Persistent);

        costNative = new NativeArray<byte>(cells, Allocator.Persistent);
        costNative.CopyFrom(field.costField);

        nearWall = new NativeArray<byte>(cells, Allocator.Persistent);
        buildNearWall();
    }

    //标出靠墙的格子,几何推出只处理这些格子里的单位
    private void buildNearWall()
    {
        int w = field.width;
        int h = field.height;

        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
            {
                int cell = field.Index(x, y);

                byte v = 0;

                for (int dy = -1; dy <= 1 && v == 0; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        int ny = y + dy;

                        if (!field.inBounds(nx, ny)) continue;
                        if (field.costField[field.Index(nx, ny)] != NewFlowField.blockedCost) continue;

                        v = 1;
                        break;
                    }
                }

                nearWall[cell] = v;
            }
        }
    }

    //收集不可通行层的碰撞体,给几何滑墙用
    private void collectWalls(int impassableLayer)
    {
        if (impassableLayer < 0) return;

        float w = width * field.cellDiameter;
        float h = height * field.cellDiameter;

        Vector3 center = new Vector3(origin.x + w * 0.5f, 10f, origin.y + h * 0.5f);
        Vector3 half = new Vector3(w * 0.5f, 40f, h * 0.5f);

        walls = Physics.OverlapBox(center, half, Quaternion.identity,
            1 << impassableLayer, QueryTriggerInteraction.Ignore);
    }

    //输入 + 模拟
    private void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        //帧时间平滑,顺带记录每秒内最差的一帧
        float rawMs = Time.unscaledDeltaTime * 1000f;
        frameMs = Mathf.Lerp(frameMs, rawMs, 1f - Mathf.Exp(-10f * Time.unscaledDeltaTime));

        worstWindow += Time.unscaledDeltaTime;
        if (rawMs > frameMsWorst) frameMsWorst = rawMs;
        if (worstWindow >= 1f)
        {
            frameMsWorst = rawMs;
            worstWindow = 0f;
        }

        if (Keyboard.current != null && Keyboard.current.f1Key.wasPressedThisFrame)
            hudDetail = !hudDetail;

        handleInput();
        updateOrders(dt);
        simulate(dt);
    }

    //左键:点一下生成,拖拽框选;右键:给选中的单位换目标
    private void handleInput()
    {
        if (Mouse.current == null) return;

        Vector2 mouse = Mouse.current.position.ReadValue();

        //左键按下,记录起点
        if (Mouse.current.leftButton.wasPressedThisFrame)
        {
            dragStart = mouse;
            dragging = false;
        }

        //左键按住,超过阈值就进入框选
        if (Mouse.current.leftButton.isPressed && !dragging)
        {
            if ((mouse - dragStart).sqrMagnitude > dragThreshold * dragThreshold)
                dragging = true;
        }

        //左键松开:拖了就是框选,没拖就是生成
        if (Mouse.current.leftButton.wasReleasedThisFrame)
        {
            if (dragging) selectInScreenRect(dragStart, mouse);
            else spawnAtCursor();

            dragging = false;
        }

        //右键:只给选中的单位下命令,其他队伍继续执行自己的命令
        if (Mouse.current.rightButton.wasPressedThisFrame) setGoalAtCursor();
    }

    //左键单击:生成一批
    private void spawnAtCursor()
    {
        if (!tryGetMouseWorld(out Vector3 world)) return;
        spawnAt(world, spawnPerClick);
    }

    //右键:给选中的单位新建一条命令,每个命令一张流场
    private void setGoalAtCursor()
    {
        if (!tryGetMouseWorld(out Vector3 world)) return;
        if (!field.tryWorldToIndex(world, out int goalIndex)) return;

        //先确认选中人数,没人选中就不下命令
        int chosen = 0;
        for (int i = 0; i < state.count; i++)
            if (state.selected[i] != 0) chosen++;

        if (chosen == 0) return;

        float radius = computeGoalRadius();
        Order order = createOrder(goalIndex, radius);
        if (order == null) return;

        int orderIndex = orders.IndexOf(order);

        //只改选中的单位,其他队伍的命令不动
        for (int i = 0; i < state.count; i++)
            if (state.selected[i] != 0) state.orderId[i] = orderIndex;
    }

    //新建或复用一个命令槽,返回null表示没槽可用
    private Order createOrder(int goalIndex, float radius)
    {
        Order target = null;

        //先找空闲槽
        for (int i = 0; i < orders.Count; i++)
        {
            if (!orders[i].active) { target = orders[i]; break; }
        }

        //没有空闲就新建
        if (target == null && orders.Count < maxOrders)
        {
            target = new Order();
            orders.Add(target);
        }

        //满了就抢引用最少的
        if (target == null)
        {
            int best = -1;
            int bestRef = int.MaxValue;

            for (int i = 0; i < orders.Count; i++)
            {
                if (!orders[i].active) continue;
                if (orders[i].refCount >= bestRef) continue;

                bestRef = orders[i].refCount;
                best = i;
            }

            if (best < 0) return null;

            target = orders[best];

            //把还在用这张场的单位解绑
            for (int i = 0; i < state.count; i++)
                if (state.orderId[i] == best) state.orderId[i] = -1;
        }

        if (target.field == null) target.field = field.cloneTerrain();
        if (!target.field.build(goalIndex)) return null;

        target.goal = target.field.centerOf(target.field.goalCell);
        target.radius = Mathf.Max(0.5f, radius);
        target.refCount = 0;
        target.idle = 0f;
        target.active = true;

        //把方向场拷进大数组,并把命令数据写给Job
        int slot = orders.IndexOf(target);

        if (slot >= 0 && slot < maxOrders)
        {
            int cells = field.Count;
            NativeArray<Vector2> slice = orderDirs.GetSubArray(slot * cells, cells);
            slice.CopyFrom(target.field.directionField);

            orderRuntime[slot] = new OrderRuntime
            {
                goal = target.goal,
                radius = target.radius,
                active = 1
            };
        }

        return target;
    }

    //每帧统计引用,没人用的命令过一会儿就回收
    private void updateOrders(float dt)
    {
        for (int i = 0; i < orders.Count; i++) orders[i].refCount = 0;

        for (int i = 0; i < state.count; i++)
        {
            int oid = state.orderId[i];
            if (oid < 0 || oid >= orders.Count) continue;
            if (!orders[oid].active) { state.orderId[i] = -1; continue; }

            orders[oid].refCount++;
        }

        for (int i = 0; i < orders.Count; i++)
        {
            Order o = orders[i];
            if (!o.active) continue;

            if (o.refCount > 0)
            {
                o.idle = 0f;
                continue;
            }

            o.idle += dt;

            if (o.idle > 1.5f)
            {
                o.active = false;

                if (i < orderRuntime.Length)
                    orderRuntime[i] = new OrderRuntime { active = 0 };
            }
        }
    }

    //框选:屏幕矩形内的单位被选中,没框到就清空
    private void selectInScreenRect(Vector2 a, Vector2 b)
    {
        Camera cam = Camera.main;
        if (cam == null || state == null) return;

        float minX = Mathf.Min(a.x, b.x);
        float maxX = Mathf.Max(a.x, b.x);
        float minY = Mathf.Min(a.y, b.y);
        float maxY = Mathf.Max(a.y, b.y);

        for (int i = 0; i < state.count; i++)
        {
            Vector3 sp = cam.WorldToScreenPoint(
                new Vector3(state.position[i].x, 0.8f, state.position[i].y));

            bool inside = sp.z > 0f &&
                          sp.x >= minX && sp.x <= maxX &&
                          sp.y >= minY && sp.y <= maxY;

            state.selected[i] = inside ? (byte)1 : (byte)0;
        }
    }

    //鼠标位置投影到地面
    private bool tryGetMouseWorld(out Vector3 world)
    {
        world = default;

        Camera cam = Camera.main;
        if (cam == null) return false;

        Ray ray = cam.ScreenPointToRay(Mouse.current.position.ReadValue());
        if (!groundPlane.Raycast(ray, out float enter)) return false;

        world = ray.GetPoint(enter);
        return true;
    }

    //在点击位置附近生成,带最小间距,新生成的不自动选中
    private void spawnAt(Vector3 center, int amount)
    {
        //按人数算需要多大一片地方,否则100人挤在1.2米半径里只能放下十来个
        float spacing = Mathf.Max(0.05f, minSpawnSpacing);
        float area = amount * spacing * spacing * 0.866f;
        float needed = Mathf.Sqrt(area / Mathf.PI) * 1.3f;
        float radius = Mathf.Clamp(Mathf.Max(spawnRadius, needed), spawnRadius, 40f);

        for (int k = 0; k < amount; k++)
        {
            if (state.count >= state.capacity) break;
            if (!tryFindSpawnSpot(center, radius, out Vector2 spot)) continue;

            Transform view = createView(spot);
            state.spawn(spot, agentRadius, maxSpeed, view);
        }
    }

    //找一个可通行且不挤的落点
    private bool tryFindSpawnSpot(Vector3 center, float radius, out Vector2 spot)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            float angle = UnityEngine.Random.value * Mathf.PI * 2f;
            float dist = Mathf.Sqrt(UnityEngine.Random.value) * radius;

            Vector2 p = new Vector2(center.x, center.z) +
                        new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * dist;

            if (!field.tryWorldToIndex(new Vector3(p.x, 0f, p.y), out int cell)) continue;
            if (!field.isPassable(cell)) continue;
            if (state.hasAgentNear(p, minSpawnSpacing)) continue;

            spot = p;
            return true;
        }

        spot = default;
        return false;
    }

    //没有预制体时用胶囊代替,方便先调移动
    private Transform createView(Vector2 pos)
    {
        //用烘焙网格画Noire时不需要任何GameObject
        if (useVat) return null;

        if (agentPrefab != null)
        {
            GameObject instance = Instantiate(agentPrefab.gameObject,
                new Vector3(pos.x, viewYOffset, pos.y), Quaternion.identity, transform);
            return instance.transform;
        }

        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        go.name = "Agent";
        go.transform.SetParent(transform, false);
        go.transform.localScale = new Vector3(agentRadius * 2f, 0.775f, agentRadius * 2f);
        go.transform.position = new Vector3(pos.x, 0.775f, pos.y);

        Collider collider = go.GetComponent<Collider>();
        if (collider != null) Destroy(collider);

        return go.transform;
    }

    //目标圆半径,按选中的单位算,人越多圆越大,避免全挤在一个点
    private float computeGoalRadius()
    {
        int chosen = 0;
        float sum = 0f;

        for (int i = 0; i < state.count; i++)
        {
            if (state.selected[i] == 0) continue;
            sum += state.radius[i];
            chosen++;
        }

        if (chosen == 0) return 1f;

        float average = sum / chosen;
        return Mathf.Max(0.5f, average * 1.4142f * Mathf.Ceil(Mathf.Sqrt(chosen)));
    }

    //每帧推进所有角色:核心逻辑放在SimJob里跑Burst
    private void simulate(float dt)
    {
        if (state == null || state.count == 0) return;

        var sw = Stopwatch.StartNew();

        state.rebuildBuckets();

        //邻居查询用上一帧位置快照,避免跨索引读ReadWrite缓冲
        state.positionPrev.CopyFrom(state.position);

        bucketMs = (float)sw.Elapsed.TotalMilliseconds;

        SimJob job = new SimJob
        {
            position = state.position,
            positionPrev = state.positionPrev,
            velocity = state.velocity,
            curMaxSpeed = state.curMaxSpeed,
            orderId = state.orderId,
            cellOG = state.cellOG,
            yaw = state.yaw,
            phase = state.phase,
            moveSpeed = state.moveSpeed,
            moving = state.moving,

            radius = state.radius,
            bucketHead = state.bucketHead,
            bucketNext = state.bucketNext,
            cost = costNative,
            orders = orderRuntime,
            orderDirs = orderDirs,

            cellW = field.width,
            cellH = field.height,
            gridOrigin = field.originPos,
            invCellDiameter = 1f / field.cellDiameter,

            bucketW = state.bucketWidth,
            bucketH = state.bucketHeight,
            bucketOrigin = state.bucketOrigin,
            bucketInvSize = 1f / state.bucketSize,

            dt = dt,
            baseMaxSpeed = maxSpeed,
            accel = accel,
            sepWeight = separationWeight,
            sepScale = separationScale,
            settleSpeed = settleSpeed,
            roughMul = roughSpeedMul,
            strideLength = strideLength,
            runCycle = runCycle,
            constantRate = constantAnimRate,
        };

        JobHandle handle = job.Schedule(state.count, 64);
        handle.Complete();

        jobMs = (float)sw.Elapsed.TotalMilliseconds - bucketMs;

        //几何滑墙放主线程,只处理靠墙的单位
        geometryPass();

        geomMs = (float)sw.Elapsed.TotalMilliseconds - bucketMs - jobMs;

        //胶囊视图,useVat开着时view都是null
        writeViews();

        viewMs = (float)sw.Elapsed.TotalMilliseconds - bucketMs - jobMs - geomMs;

        sw.Stop();
        simMs = (float)sw.Elapsed.TotalMilliseconds;
    }

    //把单位从墙里推出来,只处理贴墙格里的单位
    private void geometryPass()
    {
        if (walls == null || walls.Length == 0) return;

        for (int i = 0; i < state.count; i++)
        {
            Vector2 p = state.position[i];

            int cell = field.worldToIndex(new Vector3(p.x, 0f, p.y));
            if (cell < 0 || nearWall[cell] == 0) continue;

            Vector2 v = state.velocity[i];

            p = slideGeometry(p, ref v);

            state.position[i] = p;
            state.velocity[i] = v;
        }
    }

    //胶囊视图,只有useVat关掉时才需要
    private void writeViews()
    {
        for (int i = 0; i < state.count; i++)
        {
            Transform view = state.view[i];
            if (view == null) continue;

            Vector2 p = state.position[i];

            view.SetPositionAndRotation(
                new Vector3(p.x, viewYOffset, p.y),
                Quaternion.Euler(0f, state.yaw[i], 0f));
        }
    }
    //几何滑墙:把单位从墙里推出来,并去掉朝墙的速度分量
    private Vector2 slideGeometry(Vector2 p, ref Vector2 v)
    {
        if (walls == null || walls.Length == 0) return p;

        //两次迭代,处理墙角
        for (int iter = 0; iter < 2; iter++)
        {
            bool corrected = false;

            for (int i = 0; i < walls.Length; i++)
            {
                Collider c = walls[i];
                if (c == null) continue;

                Bounds b = c.bounds;

                //粗筛,离得远就不做精确查询
                if (p.x < b.min.x - agentRadius || p.x > b.max.x + agentRadius) continue;
                if (p.y < b.min.z - agentRadius || p.y > b.max.z + agentRadius) continue;

                //用碰撞体包围盒中心的高度做平面查询
                Vector3 probe = new Vector3(p.x, b.center.y, p.y);
                Vector3 closest = c.ClosestPoint(probe);

                Vector2 delta = new Vector2(probe.x - closest.x, probe.z - closest.z);
                float dist = delta.magnitude;

                if (dist >= agentRadius) continue;

                Vector2 normal;

                if (dist > 1e-5f)
                {
                    normal = delta / dist;
                }
                else
                {
                    //点落在碰撞体内部:朝包围盒中心的反方向推
                    Vector2 toCenter = new Vector2(b.center.x - p.x, b.center.z - p.y);
                    normal = toCenter.sqrMagnitude > 1e-6f ? -toCenter.normalized : new Vector2(1f, 0f);
                }

                p += normal * (agentRadius - dist);
                corrected = true;

                //去掉朝墙的速度分量,沿切线滑
                float into = Vector2.Dot(v, normal);
                if (into < 0f) v -= normal * into;
            }

            if (!corrected) break;
        }

        return p;
    }

    //调试绘制,只在Scene视图可见
    private void OnDrawGizmos()
    {
        if (!drawDebug || field == null) return;

        int stride = Mathf.Max(1, gizmoStride);
        Vector3 cube = new Vector3(field.cellDiameter, 0.02f, field.cellDiameter);

        //只画"选中单位所属的那张场"的方向,多张场一起画会糊成一片
        NewFlowField shown = null;
        if (state != null)
        {
            for (int i = 0; i < state.count; i++)
            {
                int oid = state.orderId[i];
                if (oid < 0 || oid >= orders.Count || !orders[oid].active) continue;

                shown = orders[oid].field;
                break;
            }
        }

        //没选中任何带命令的单位时,退回到最近一条命令
        if (shown == null)
        {
            for (int i = orders.Count - 1; i >= 0; i--)
            {
                if (!orders[i].active) continue;
                shown = orders[i].field;
                break;
            }
        }

        for (int x = 0; x < field.width; x += stride)
        {
            for (int y = 0; y < field.height; y += stride)
            {
                int cell = field.Index(x, y);
                Vector3 center = field.center3Of(cell);

                if (drawCost)
                {
                    byte c = field.costField[cell];

                    if (c == NewFlowField.blockedCost)
                        Gizmos.color = new Color(1f, 0.2f, 0.2f, 0.9f);
                    else if (c == NewFlowField.roughCost)
                        Gizmos.color = new Color(1f, 0.9f, 0.2f, 0.9f);
                    else
                        Gizmos.color = new Color(1f, 1f, 1f, 0.12f);

                    Gizmos.DrawWireCube(center, cube);
                }

                if (!drawDirection || shown == null) continue;

                Vector2 dir = shown.directionField[cell];
                if (dir == Vector2.zero) continue;

                Gizmos.color = Color.cyan;
                Gizmos.DrawLine(center, center + new Vector3(dir.x, 0f, dir.y) * field.cellRadius * 1.2f);
            }
        }

        //每条命令一个目标圈,颜色按编号区分
        for (int i = 0; i < orders.Count; i++)
        {
            Order o = orders[i];
            if (!o.active) continue;

            Gizmos.color = Color.HSVToRGB((i * 0.618f) % 1f, 0.85f, 1f);
            Gizmos.DrawWireSphere(new Vector3(o.goal.x, 0f, o.goal.y), Mathf.Max(0.1f, o.radius));
        }

        //角色,选中的画大一点
        if (!drawAgents || state == null) return;

        for (int i = 0; i < state.count; i++)
        {
            bool chosen = state.selected[i] != 0;
            Gizmos.color = chosen
                ? new Color(0.9f, 0.9f, 0.9f, 0.95f)
                : new Color(1f, 1f, 1f, 0.2f);

            Gizmos.DrawWireSphere(
                new Vector3(state.position[i].x, 0.05f, state.position[i].y),
                state.radius[i] * (chosen ? 1.4f : 1f));
        }
    }

    //框选矩形 + 调试信息
    private void OnGUI()
    {
        if (state == null) return;

        drawSelectionRect();

        if (!showHud) return;

        int selected = 0;
        int working = 0;
        for (int i = 0; i < state.count; i++)
        {
            if (state.selected[i] != 0) selected++;
            if (state.orderId[i] >= 0) working++;
        }

        int activeOrders = 0;
        for (int i = 0; i < orders.Count; i++)
            if (orders[i].active) activeOrders++;

        System.Text.StringBuilder sb = hudSb;
        sb.Clear();
        sb.Append($"FPS {1000f / Mathf.Max(0.01f, frameMs):F0}  frame {frameMs:F1}ms (worst {frameMsWorst:F1})  sim {simMs:F2}ms");

        if (hudDetail)
        {
            sb.Append('\n');
            sb.Append($"sim: bucket {bucketMs:F2} | job {jobMs:F2} | wall {geomMs:F2} | view {viewMs:F2}");

            sb.Append('\n');
            sb.Append($"agents {state.count}/{state.capacity}  sel {selected}  move {working}  orders {activeOrders}/{maxOrders}");

            if (vatRender != null)
            {
                sb.Append('\n');
                sb.Append($"render: {vatRender.lastInstances} inst, {vatRender.lastDraws} batches, {vatRender.lastVerts / 1e6f:F1}M verts");

                if (drawCallsRecorder.Valid)
                {
                    sb.Append($"  |  URP draws {drawCallsRecorder.LastValue}  setpass {setPassRecorder.LastValue}");
                }
            }

            sb.Append('\n');
            sb.Append($"mem: native {Profiler.GetTotalAllocatedMemoryLong() / 1048576f:F0} MB, managed {Profiler.GetMonoUsedSizeLong() / 1048576f:F0} MB  (F1)");
        }

        GUI.color = new Color(0f, 0f, 0f, 0.75f);
        GUI.Label(new Rect(12f, 12f, 900f, 140f), sb.ToString());
        GUI.color = Color.white;
        GUI.Label(new Rect(10f, 10f, 900f, 140f), sb.ToString());
    }

    //把框选矩形画到Game视图上
    private void drawSelectionRect()
    {
        if (!dragging || Mouse.current == null) return;

        Vector2 mouse = Mouse.current.position.ReadValue();
        float minX = Mathf.Min(dragStart.x, mouse.x);
        float maxX = Mathf.Max(dragStart.x, mouse.x);
        float minY = Mathf.Min(dragStart.y, mouse.y);
        float maxY = Mathf.Max(dragStart.y, mouse.y);

        //鼠标是左下原点,OnGUI是左上原点
        Rect rect = new Rect(minX, Screen.height - maxY, maxX - minX, maxY - minY);

        Texture2D tex = Texture2D.whiteTexture;
        Color old = GUI.color;

        //半透明填充
        GUI.color = new Color(0.65f, 0.85f, 1f, 0.10f);
        GUI.DrawTexture(rect, tex);

        //2像素白边,和场景里的黄色目标圈区分开
        GUI.color = new Color(0.95f, 0.98f, 1f, 0.95f);
        GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 2f), tex);
        GUI.DrawTexture(new Rect(rect.x, rect.yMax - 2f, rect.width, 2f), tex);
        GUI.DrawTexture(new Rect(rect.x, rect.y, 2f, rect.height), tex);
        GUI.DrawTexture(new Rect(rect.xMax - 2f, rect.y, 2f, rect.height), tex);

        GUI.color = old;
    }

    //释放原生内存
    private void OnDestroy()
    {
        if (state != null) state.Dispose();

        if (orderDirs.IsCreated) orderDirs.Dispose();
        if (orderRuntime.IsCreated) orderRuntime.Dispose();
        if (costNative.IsCreated) costNative.Dispose();
        if (nearWall.IsCreated) nearWall.Dispose();

        if (drawCallsRecorder.Valid) drawCallsRecorder.Dispose();
        if (setPassRecorder.Valid) setPassRecorder.Dispose();
    }
}
