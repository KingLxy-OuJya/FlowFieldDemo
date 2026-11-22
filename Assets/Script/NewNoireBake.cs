using UnityEngine;

//把Noire的跑步循环烘成一组静态网格,一个网格一个相位
public sealed class NewNoireBake : MonoBehaviour
{
    //模板,直接拖 Noire.prefab
    public GameObject template;

    //跑步片段,留空则从Animator控制器里自动找
    public AnimationClip runClip;

    //待机片段,留空则从Animator控制器里自动找
    public AnimationClip idleClip;

    //跑步烘多少帧,和0.7秒的循环对齐
    [Min(1)] public int runFrames = 21;

    //烘出来的网格,0到runFrames-1是跑步,runFrames是待机
    public Mesh[] meshes { get; private set; }

    //材质,每个子网格一个,已经开了实例化
    public Material[] materials { get; private set; }

    //跑步帧数
    public int runFrameCount => runFrames;

    //循环长度(秒)
    public float runLength { get; private set; }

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
            Debug.LogError("[NewNoireBake] 没有指定template");
            return;
        }

        //放到很远的地方,避免烘的过程中被看见
        GameObject instance = Instantiate(template, new Vector3(0f, -200f, 0f), Quaternion.identity);
        instance.name = "NoireBakeTemp";

        SkinnedMeshRenderer smr = instance.GetComponentInChildren<SkinnedMeshRenderer>();
        if (smr == null)
        {
            Debug.LogError("[NewNoireBake] 找不到SkinnedMeshRenderer");
            Destroy(instance);
            return;
        }

        //保证烘的时候不会被剔除
        smr.updateWhenOffscreen = true;

        //没有指定片段就从Animator里找
        Animator animator = instance.GetComponentInChildren<Animator>();
        if (runClip == null) runClip = findClip(animator, "run");
        if (idleClip == null) idleClip = findClip(animator, "idle");

        if (runClip == null)
        {
            Debug.LogError("[NewNoireBake] 找不到跑步片段");
            Destroy(instance);
            return;
        }

        runLength = runClip.length;

        //采样期间关掉Animator,避免它自己更新姿势
        if (animator != null) animator.enabled = false;

        int total = runFrames + 1;
        meshes = new Mesh[total];

        //跑步:取21个等分相位,不取最后一帧,避免和第一帧重复
        for (int f = 0; f < runFrames; f++)
        {
            float t = (f / (float)runFrames) * runLength;
            runClip.SampleAnimation(instance, t);

            meshes[f] = new Mesh();
            smr.BakeMesh(meshes[f], true);
            meshes[f].name = $"NoireRun_{f:00}";
        }

        //待机只取一帧
        if (idleClip != null) idleClip.SampleAnimation(instance, 0f);
        meshes[runFrames] = new Mesh();
        smr.BakeMesh(meshes[runFrames], true);
        meshes[runFrames].name = "NoireIdle";

        //材质做副本并打开实例化,避免改到美术资产
        Material[] source = smr.sharedMaterials;
        materials = new Material[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            materials[i] = new Material(source[i]);
            materials[i].enableInstancing = true;
        }

        Destroy(instance);

        baked = true;
        checkFramesDiffer();

        Debug.Log($"[NewNoireBake] 烘完 {total} 帧, 顶点 {meshes[0].vertexCount}, " +
                  $"子网格 {materials.Length}, 循环 {runLength:F2}s");
    }

    //检查相邻两帧是否真的不一样,防止SampleAnimation路径没对上
    private void checkFramesDiffer()
    {
        if (meshes.Length < 3) return;

        Vector3[] a = meshes[0].vertices;
        Vector3[] b = meshes[1].vertices;

        int step = Mathf.Max(1, a.Length / 64);
        for (int i = 0; i < a.Length; i += step)
        {
            if ((a[i] - b[i]).sqrMagnitude > 1e-8f) return;
        }

        Debug.LogWarning("[NewNoireBake] 第0帧和第1帧完全一样,烘焙可能没生效,检查片段路径或Avatar");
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
}
