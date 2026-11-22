using UnityEngine;

//把Noire的跑步循环烘成顶点动画数据,存进ComputeBuffer
public sealed class NewNoireVatBake : MonoBehaviour
{
    //模板,直接拖 Noire.prefab
    public GameObject template;

    //跑步片段,留空则从Animator控制器里自动找
    public AnimationClip runClip;

    //待机片段,留空则从Animator控制器里自动找
    public AnimationClip idleClip;

    //跑步烘多少帧
    [Min(1)] public int runFrames = 21;

    //烘好的原始网格,用来拿UV和索引
    public Mesh mesh { get; private set; }

    //原始材质,用来复制贴图
    public Material[] materials { get; private set; }

    //顶点动画数据,每帧每顶点两项:位置和法线
    public ComputeBuffer vatBuffer { get; private set; }

    //总帧数 = 跑步帧 + 1帧待机
    public int frameCount { get; private set; }

    //顶点数
    public int vertexCount { get; private set; }

    //待机帧的下标
    public int idleFrame { get; private set; }

    //跑步循环长度
    public float runLength { get; private set; }

    //跑步帧数
    public int runFrameCount => runFrames;

    //是否烘成功
    public bool baked { get; private set; }

    private void Awake()
    {
        bake();
    }

    //整个烘焙只在启动时做一次
    [ContextMenu("Bake")]
    public void bake()
    {
        if (template == null)
        {
            Debug.LogError("[NewNoireVatBake] 没有指定template");
            return;
        }

        GameObject instance = Instantiate(template, new Vector3(0f, -200f, 0f), Quaternion.identity);
        instance.name = "NoireVatTemp";

        SkinnedMeshRenderer smr = instance.GetComponentInChildren<SkinnedMeshRenderer>();
        if (smr == null)
        {
            Debug.LogError("[NewNoireVatBake] 找不到SkinnedMeshRenderer");
            Destroy(instance);
            return;
        }

        //烘的时候别被剔除
        smr.updateWhenOffscreen = true;

        Animator animator = instance.GetComponentInChildren<Animator>();
        if (runClip == null) runClip = findClip(animator, "run");
        if (idleClip == null) idleClip = findClip(animator, "idle");

        if (runClip == null)
        {
            Debug.LogError("[NewNoireVatBake] 找不到跑步片段");
            Destroy(instance);
            return;
        }

        //采样期间关掉Animator
        if (animator != null) animator.enabled = false;

        mesh = smr.sharedMesh;
        materials = smr.sharedMaterials;

        vertexCount = mesh.vertexCount;
        runLength = runClip.length;
        idleFrame = runFrames;
        frameCount = runFrames + 1;

        int stride = vertexCount * 2;
        Vector4[] data = new Vector4[frameCount * stride];

        Mesh tmp = new Mesh();

        //跑步:21个等分相位
        for (int f = 0; f < runFrames; f++)
        {
            float t = (f / (float)runFrames) * runLength;
            runClip.SampleAnimation(instance, t);
            smr.BakeMesh(tmp, true);

            fillFrame(data, f * stride, tmp);
        }

        //待机取一帧
        if (idleClip != null) idleClip.SampleAnimation(instance, 0f);
        smr.BakeMesh(tmp, true);

        fillFrame(data, idleFrame * stride, tmp);

        Destroy(instance);
        Destroy(tmp);

        //上传到显卡
        vatBuffer = new ComputeBuffer(data.Length, 16);
        vatBuffer.SetData(data);

        baked = true;

        Debug.Log($"[NewNoireVatBake] {frameCount} 帧, {vertexCount} 顶点, " +
                  $"{data.Length} 个float4, {data.Length * 16 / 1024} KB");
    }

    //把一帧的位置和法线写进数组
    private void fillFrame(Vector4[] data, int offset, Mesh bakedMesh)
    {
        Vector3[] verts = bakedMesh.vertices;
        Vector3[] normals = bakedMesh.normals;

        if (verts.Length < vertexCount)
        {
            Debug.LogWarning($"[NewNoireVatBake] 顶点数不一致: {verts.Length} < {vertexCount}");
            return;
        }

        for (int i = 0; i < vertexCount; i++)
        {
            Vector3 p = verts[i];
            Vector3 n = normals[i];

            data[offset + i * 2 + 0] = new Vector4(p.x, p.y, p.z, 0f);
            data[offset + i * 2 + 1] = new Vector4(n.x, n.y, n.z, 0f);
        }
    }

    //从控制器的动画片段里按关键字找
    private static AnimationClip findClip(Animator animator, string keyword)
    {
        if (animator == null || animator.runtimeAnimatorController == null) return null;

        AnimationClip[] clips = animator.runtimeAnimatorController.animationClips;
        string lower = keyword.ToLowerInvariant();

        for (int i = 0; i < clips.Length; i++)
        {
            AnimationClip c = clips[i];
            if (c != null && c.name.ToLowerInvariant().Contains(lower)) return c;
        }

        return null;
    }

    private void OnDestroy()
    {
        if (vatBuffer != null)
        {
            vatBuffer.Release();
            vatBuffer = null;
        }
    }
}
