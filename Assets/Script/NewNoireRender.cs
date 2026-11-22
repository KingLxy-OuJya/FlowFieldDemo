using UnityEngine;
using UnityEngine.Rendering;

//按相位分组,用实例化把Noire画出来
public sealed class NewNoireRender : MonoBehaviour
{
    //数据来源
    public NewCrowdSim sim;

    //烘好的网格和材质
    public NewNoireBake bake;

    //投不投阴影
    public bool castShadows = true;

    //每批最多实例数,Unity上限1023
    private const int maxBatch = 1023;

    //每个相位的矩阵缓存
    private Matrix4x4[][] phaseMatrices;
    private int[] phaseCounts;

    private Bounds worldBounds;

    private void Awake()
    {
        if (sim == null) sim = FindFirstObjectByType<NewCrowdSim>();
        if (bake == null) bake = FindFirstObjectByType<NewNoireBake>();

        refreshBounds();
    }

    //整个网格的包围盒,给实例化剔除用
    private void refreshBounds()
    {
        if (sim != null && sim.field != null)
        {
            float size = Mathf.Max(sim.field.width, sim.field.height) * sim.field.cellDiameter;
            Vector3 center = new Vector3(
                sim.field.originPos.x + size * 0.5f,
                10f,
                sim.field.originPos.y + size * 0.5f);

            worldBounds = new Bounds(center, new Vector3(size, 40f, size));
        }
        else
        {
            worldBounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
        }
    }

    //画在所有逻辑之后
    private void LateUpdate()
    {
        if (sim == null || bake == null || !bake.baked || sim.state == null) return;

        if (sim.field != null && worldBounds.size.x < 900f) refreshBounds();

        int phases = bake.runFrameCount + 1;
        ensureBuffers(phases);

        for (int i = 0; i < phases; i++) phaseCounts[i] = 0;

        NewAgentState st = sim.state;

        for (int i = 0; i < st.count; i++)
        {
            int phase;
            if (st.moving[i] == 0)
            {
                phase = bake.runFrameCount;
            }
            else
            {
                int f = Mathf.FloorToInt(st.phase[i] * bake.runFrameCount);
                phase = Mathf.Clamp(f, 0, bake.runFrameCount - 1);
            }

            int index = phaseCounts[phase];
            if (index >= phaseMatrices[phase].Length) continue;

            phaseMatrices[phase][index] = Matrix4x4.TRS(
                new Vector3(st.position[i].x, 0f, st.position[i].y),
                Quaternion.Euler(0f, st.yaw[i], 0f),
                Vector3.one);

            phaseCounts[phase] = index + 1;
        }

        //每个相位,每个子网格画一次
        for (int phase = 0; phase < phases; phase++)
        {
            int count = phaseCounts[phase];
            if (count == 0) continue;

            Mesh mesh = bake.meshes[phase];
            Matrix4x4[] matrices = phaseMatrices[phase];

            for (int sub = 0; sub < bake.materials.Length; sub++)
            {
                var rp = new RenderParams(bake.materials[sub])
                {
                    worldBounds = worldBounds,
                    shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true,
                    layer = 0,
                };

                for (int offset = 0; offset < count; offset += maxBatch)
                {
                    int chunk = Mathf.Min(maxBatch, count - offset);
                    Graphics.RenderMeshInstanced(rp, mesh, sub, matrices, chunk, offset);
                }
            }
        }
    }

    //按相位数分配矩阵缓存
    private void ensureBuffers(int phases)
    {
        if (phaseMatrices != null && phaseMatrices.Length == phases) return;

        phaseMatrices = new Matrix4x4[phases][];
        phaseCounts = new int[phases];

        int capacity = Mathf.Max(16, sim.state.capacity);
        for (int i = 0; i < phases; i++) phaseMatrices[i] = new Matrix4x4[capacity];
    }
}
