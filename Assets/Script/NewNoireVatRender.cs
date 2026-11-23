using UnityEngine;
using UnityEngine.Rendering;

//用顶点动画数据画Noire,每实例两帧插值
public sealed class NewNoireVatRender : MonoBehaviour
{
    //数据来源
    public NewCrowdSim sim;

    //烘好的顶点动画数据
    public NewNoireVatBake bake;

    //材质用的shader,留空则找 RTS/NoireVat
    public Shader shader;

    //投不投阴影,先关掉,VAT还没有阴影pass
    public bool castShadows = false;

    //上一帧的渲染统计,给HUD读
    public int lastInstances { get; private set; }
    public int lastDraws { get; private set; }
    public long lastVerts { get; private set; }

    private Material[] materials;
    private ComputeBuffer animBuffer;
    private Vector4[] anim;
    private Matrix4x4[] batchMatrices;
    private MaterialPropertyBlock mpb;
    private Bounds worldBounds = new Bounds(Vector3.zero, Vector3.one * 1000f);

    //Unity单次实例化上限
    private const int maxBatch = 1023;

    private void Awake()
    {
        if (sim == null) sim = FindFirstObjectByType<NewCrowdSim>();
        if (bake == null) bake = FindFirstObjectByType<NewNoireVatBake>();

        if (shader == null) shader = Shader.Find("RTS/NoireVat");
        if (shader == null)
        {
            Debug.LogError("[NewNoireVatRender] 找不到 shader RTS/NoireVat");
            enabled = false;
            return;
        }

        int capacity = sim != null ? Mathf.Max(16, sim.maxAgents) : 2000;

        anim = new Vector4[capacity];
        animBuffer = new ComputeBuffer(capacity, 16);
        batchMatrices = new Matrix4x4[maxBatch];

        mpb = new MaterialPropertyBlock();
        mpb.SetBuffer("_AnimBuffer", animBuffer);
    }

    //等烘焙完成后再建材质
    private void ensureMaterials()
    {
        if (materials != null) return;
        if (bake == null || !bake.baked || bake.materials == null) return;

        int count = bake.materials.Length;
        materials = new Material[count];

        for (int i = 0; i < count; i++)
        {
            Material source = bake.materials[i];

            materials[i] = new Material(shader);
            materials[i].enableInstancing = true;

            if (source != null && source.HasProperty("_BaseMap"))
                materials[i].SetTexture("_BaseMap", source.GetTexture("_BaseMap"));

            if (source != null && source.HasProperty("_BaseColor"))
                materials[i].SetColor("_BaseColor", source.GetColor("_BaseColor"));

            materials[i].SetFloat("_FrameCount", bake.frameCount);
            materials[i].SetFloat("_VertexCount", bake.vertexCount);
            materials[i].SetBuffer("_VatBuffer", bake.vatBuffer);
        }
    }

    private void LateUpdate()
    {
        if (sim == null || sim.state == null || bake == null || !bake.baked) return;

        ensureMaterials();
        if (materials == null) return;

        NewAgentState st = sim.state;
        int count = Mathf.Min(st.count, anim.Length);
        if (count == 0) return;

        //每单位两帧和插值权重
        for (int i = 0; i < count; i++)
        {
            if (st.moving[i] == 0)
            {
                anim[i] = new Vector4(bake.idleFrame, bake.idleFrame, 0f, 0f);
                continue;
            }

            float f = st.phase[i] * bake.runFrameCount;
            int a = Mathf.FloorToInt(f);
            int b = (a + 1) % bake.runFrameCount;

            anim[i] = new Vector4(a, b, f - a, 0f);
        }

        animBuffer.SetData(anim, 0, 0, count);

        //每个子网格,分批画
        int subMeshCount = Mathf.Min(materials.Length, bake.mesh.subMeshCount);

        lastInstances = count;
        lastDraws = subMeshCount * Mathf.CeilToInt(count / (float)maxBatch);
        lastVerts = (long)count * bake.vertexCount;

        for (int sub = 0; sub < subMeshCount; sub++)
        {
            for (int offset = 0; offset < count; offset += maxBatch)
            {
                int batch = Mathf.Min(maxBatch, count - offset);

                for (int k = 0; k < batch; k++)
                {
                    int index = offset + k;

                    batchMatrices[k] = Matrix4x4.TRS(
                        new Vector3(st.position[index].x, 0f, st.position[index].y),
                        Quaternion.Euler(0f, st.yaw[index], 0f),
                        Vector3.one);
                }

                mpb.SetInt("_BatchIDBase", offset);

                var rp = new RenderParams(materials[sub])
                {
                    worldBounds = worldBounds,
                    shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true,
                    layer = 0,
                    matProps = mpb,
                };

                Graphics.RenderMeshInstanced(rp, bake.mesh, sub, batchMatrices, batch);
            }
        }
    }

    private void OnDestroy()
    {
        if (animBuffer != null)
        {
            animBuffer.Release();
            animBuffer = null;
        }
    }
}
