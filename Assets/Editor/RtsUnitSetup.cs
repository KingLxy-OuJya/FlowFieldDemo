using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// 把 UnityRTS 的单位模型接进 VAT 流程：切 clip → 建 prefab → 复制场景并换 template
public static class RtsUnitSetup
{
    const string ModelPath = "Assets/FromRTS/Model/unit_orange.fbx";
    const string PrefabPath = "Assets/FromRTS/UnitOrange.prefab";
    const string SrcScene = "Assets/Scenes/SampleScene.unity";
    const string DstScene = "Assets/Scenes/CompareScene.unity";
    const string OutPng = @"D:\GUST\unit_orange_preview.png";

    [MenuItem("Tools/Setup RTS Unit Compare Scene")]
    public static void Run()
    {
        // ---------- 1. 切 clip ----------
        var imp = AssetImporter.GetAtPath(ModelPath) as ModelImporter;
        if (imp == null) { Debug.LogError("[RtsUnit] 找不到 importer"); return; }

        imp.importAnimation = true;
        var defs = imp.defaultClipAnimations;
        if (defs == null || defs.Length == 0) { Debug.LogError("[RtsUnit] 没有动画 take"); return; }

        var baseClip = defs[0];
        int total = Mathf.RoundToInt(baseClip.lastFrame);
        int mid = Mathf.RoundToInt(total * 0.6f);   // 他的 UnitAgent：idle 从 0，walk 从 90/150 帧

        Debug.Log($"[RtsUnit] take={baseClip.takeName} frames 0..{total}, 切分点 {mid}");

        var idle = Clone(baseClip, "idle", 0, mid - 1);
        var run = Clone(baseClip, "run", mid, total);
        imp.clipAnimations = new[] { idle, run };
        imp.SaveAndReimport();
        Debug.Log("[RtsUnit] clip 已切分为 idle / run");

        // ---------- 2. 建 prefab ----------
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null) { Debug.LogError("[RtsUnit] 模型加载失败"); return; }

        var inst = (GameObject)Object.Instantiate(model);
        inst.name = "UnitOrange";
        var prefab = PrefabUtility.SaveAsPrefabAsset(inst, PrefabPath);
        Object.DestroyImmediate(inst);
        Debug.Log("[RtsUnit] prefab: " + PrefabPath);

        // ---------- 3. 复制场景 ----------
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(DstScene) != null)
            AssetDatabase.DeleteAsset(DstScene);
        AssetDatabase.CopyAsset(SrcScene, DstScene);
        AssetDatabase.Refresh();

        var scene = EditorSceneManager.OpenScene(DstScene, OpenSceneMode.Single);

        // ---------- 4. 换 template 和 clip ----------
        NewNoireVatBake bake = null;
        foreach (var root in scene.GetRootGameObjects())
        {
            bake = root.GetComponentInChildren<NewNoireVatBake>(true);
            if (bake != null) break;
        }
        if (bake == null) { Debug.LogError("[RtsUnit] 场景里没有 NewNoireVatBake"); return; }

        bake.template = prefab;
        bake.runClip = LoadClip("run");
        bake.idleClip = LoadClip("idle");
        bake.runFrames = 21;
        EditorUtility.SetDirty(bake);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log($"[RtsUnit] CompareScene 已生成，template={prefab.name} run={bake.runClip?.name} idle={bake.idleClip?.name}");

        RenderPreview(prefab);
    }

    static AnimationClip LoadClip(string name)
    {
        foreach (var o in AssetDatabase.LoadAllAssetsAtPath(ModelPath))
            if (o is AnimationClip c && c.name == name) return c;
        return null;
    }

    static ModelImporterClipAnimation Clone(ModelImporterClipAnimation src, string name, int first, int last)
    {
        var c = new ModelImporterClipAnimation
        {
            name = name,
            takeName = src.takeName,
            firstFrame = first,
            lastFrame = last,
            loopTime = true,
            loop = true,
            wrapMode = WrapMode.Loop,
        };
        return c;
    }

    static void RenderPreview(GameObject prefab)
    {
        var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        inst.transform.position = new Vector3(0, 0, 0);

        var clip = LoadClip("run");
        if (clip != null) clip.SampleAnimation(inst, 0.3f);

        var camGo = new GameObject("PreviewCam");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.12f, 0.12f, 0.14f);
        cam.fieldOfView = 30f;

        var rs = inst.GetComponentsInChildren<Renderer>(true);
        var b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);

        float radius = Mathf.Max(b.extents.magnitude, 0.1f);
        camGo.transform.position = b.center + new Vector3(0.6f, 0.25f, 1f).normalized * radius * 3.2f;
        camGo.transform.LookAt(b.center);

        var lightGo = new GameObject("PreviewLight");
        lightGo.transform.rotation = Quaternion.Euler(45, -30, 0);
        var l = lightGo.AddComponent<Light>();
        l.type = LightType.Directional;
        l.intensity = 1.2f;

        var rt = new RenderTexture(512, 512, 24);
        cam.targetTexture = rt;
        cam.Render();
        cam.targetTexture = null;
        RenderTexture.active = rt;
        var tex = new Texture2D(512, 512, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, 512, 512), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        File.WriteAllBytes(OutPng, tex.EncodeToPNG());

        Object.DestroyImmediate(tex);
        Object.DestroyImmediate(rt);
        Object.DestroyImmediate(camGo);
        Object.DestroyImmediate(lightGo);
        Object.DestroyImmediate(inst);
        Debug.Log("[RtsUnit] 预览图: " + OutPng);
    }
}
