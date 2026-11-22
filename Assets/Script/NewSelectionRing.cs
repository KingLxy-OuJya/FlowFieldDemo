using UnityEngine;
using UnityEngine.Rendering;

//给选中的单位画一个贴地圆环,只影响观感
public sealed class NewSelectionRing : MonoBehaviour
{
    //数据来源
    public NewCrowdSim sim;

    //圆环材质,留空则用 RTS/SelectionRing 现场创建
    public Material ringMaterial;

    //圆环颜色
    public Color color = new Color(0.35f, 1f, 0.6f, 0.85f);

    //圆环相对单位半径的倍数
    [Min(0.5f)] public float scale = 1.7f;

    //贴地高度,避免和地面打架
    public float groundY = 0.02f;

    private Mesh ring;
    private Material mat;
    private MaterialPropertyBlock mpb;
    private Matrix4x4[] matrices;

    private void Awake()
    {
        if (sim == null) sim = FindFirstObjectByType<NewCrowdSim>();

        ring = buildRing(40, 0.72f, 1f);

        if (ringMaterial != null)
        {
            mat = ringMaterial;
        }
        else
        {
            Shader shader = Shader.Find("RTS/SelectionRing");

            if (shader == null)
            {
                Debug.LogWarning("[NewSelectionRing] 找不到 RTS/SelectionRing,请手动指定材质");
                enabled = false;
                return;
            }

            mat = new Material(shader);
        }

        mat.enableInstancing = true;
        mpb = new MaterialPropertyBlock();
    }

    private void LateUpdate()
    {
        if (sim == null || sim.state == null || mat == null) return;

        NewAgentState st = sim.state;

        if (matrices == null || matrices.Length < st.capacity)
            matrices = new Matrix4x4[st.capacity];

        int n = 0;

        for (int i = 0; i < st.count; i++)
        {
            if (st.selected[i] == 0) continue;

            float s = st.radius[i] * scale;

            matrices[n++] = Matrix4x4.TRS(
                new Vector3(st.position[i].x, groundY, st.position[i].y),
                Quaternion.identity,
                new Vector3(s, 1f, s));
        }

        if (n == 0) return;

        mpb.SetColor("_Color", color);

        var rp = new RenderParams(mat)
        {
            worldBounds = new Bounds(Vector3.zero, Vector3.one * 1000f),
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            layer = 0,
            matProps = mpb,
        };

        Graphics.RenderMeshInstanced(rp, ring, 0, matrices, n);
    }

    //生成一个单位圆环,XZ平面,内径inner外径outer
    private static Mesh buildRing(int segments, float inner, float outer)
    {
        var mesh = new Mesh { name = "SelectionRing" };

        Vector3[] verts = new Vector3[segments * 2];
        int[] tris = new int[segments * 6];

        for (int i = 0; i < segments; i++)
        {
            float a = i / (float)segments * Mathf.PI * 2f;
            float c = Mathf.Cos(a);
            float s = Mathf.Sin(a);

            verts[i * 2 + 0] = new Vector3(c * inner, 0f, s * inner);
            verts[i * 2 + 1] = new Vector3(c * outer, 0f, s * outer);
        }

        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % segments;
            int v0 = i * 2;
            int v1 = v0 + 1;
            int v2 = next * 2;
            int v3 = v2 + 1;
            int t = i * 6;

            tris[t + 0] = v0;
            tris[t + 1] = v2;
            tris[t + 2] = v1;

            tris[t + 3] = v1;
            tris[t + 4] = v2;
            tris[t + 5] = v3;
        }

        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();

        return mesh;
    }
}
