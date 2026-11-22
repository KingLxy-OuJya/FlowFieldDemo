using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Imports the Noire (诺瓦露) model from Hyperdimension Neptunia Re;Birth2 and wires up the
/// game's running animation. There is no walk state: every moving input plays Run.
///
/// Sources located under E:\2026-11-08:
///   model + idle : wan\outputs\Noire_ReferenceWalk\Noire_ReferenceWalk.fbx
///   run (004.cl3): ba-w\outputs\Noire_GameRun_004\Noire_GameRun_004.fbx
///   textures     : ba-w\outputs\NeptuniaReBirth2_Converted\...\chara\015\texture\001..004
///
/// The rig is a Generic 104-bone game skeleton with no foot/toe bones, so it is imported
/// as Generic instead of Humanoid.
/// </summary>
public static class NoireSetup
{
    public const string ModelPath = "Assets/Noire/Model/Noire.fbx";
    private const string RunSourcePath = "Assets/Noire/Animation/Source/Noire_Run.fbx";
    private const string RunClipPath = "Assets/Noire/Animation/Noire_Run.anim";
    private const string Root = "Assets/Noire";
    private const string MaterialFolder = Root + "/Materials";
    private const string AnimationFolder = Root + "/Animation";
    private const string ControllerPath = AnimationFolder + "/Noire.controller";
    private const string PrefabPath = Root + "/Noire.prefab";
    private const string ScenePath = "Assets/Scenes/SampleScene.unity";
    private const string TextureFolder = Root + "/Textures/001";

    private const string RunTakeName = "Noire_GameRun_004";
    private const string IdleTakeName = "Noire_Idle";
    // 21 frames at 30 fps.
    private const float RunClipLength = 21f / 30f;

    [MenuItem("Tools/Noire/1. Import model + run animation", false, 10)]
    public static void ConfigureModel()
    {
        ModelImporter importer = AssetImporter.GetAtPath(ModelPath) as ModelImporter;
        if (importer == null)
            throw new Exception("NoireSetup: no ModelImporter at " + ModelPath);

        importer.animationType = ModelImporterAnimationType.Generic;
        importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        importer.importAnimation = true;
        importer.importBlendShapes = false;
        importer.importCameras = false;
        importer.importLights = false;
        importer.importVisibility = false;
        importer.materialImportMode = ModelImporterMaterialImportMode.None;
        importer.importNormals = ModelImporterNormals.Import;

        // Only Idle is taken from the character FBX. The walk takes are dropped on
        // purpose: movement uses the game run clip instead.
        ModelImporterClipAnimation[] clips = importer.defaultClipAnimations
            .Where(c => CleanClipName(c.takeName) == IdleTakeName)
            .ToArray();
        if (clips.Length == 0)
            throw new Exception("NoireSetup: idle take not found in " + ModelPath);
        foreach (ModelImporterClipAnimation clip in clips)
        {
            clip.name = IdleTakeName;
            clip.loopTime = true;
            clip.loopPose = true;
            clip.wrapMode = WrapMode.Loop;
            clip.keepOriginalOrientation = true;
            clip.keepOriginalPositionY = true;
            clip.keepOriginalPositionXZ = true;
            clip.heightFromFeet = false;
        }
        importer.clipAnimations = clips;
        importer.SaveAndReimport();

        Debug.Log("NoireSetup: model configured. Imported takes = " + clips.Length +
                  " (" + IdleTakeName + "). Walk takes are intentionally excluded.");

        CreateMaterials();
        ConfigureRunSource();
    }

    private static void ConfigureRunSource()
    {
        ModelImporter importer = AssetImporter.GetAtPath(RunSourcePath) as ModelImporter;
        if (importer == null)
        {
            Debug.LogWarning("NoireSetup: run source missing at " + RunSourcePath);
            return;
        }

        importer.animationType = ModelImporterAnimationType.Generic;
        importer.avatarSetup = ModelImporterAvatarSetup.NoAvatar;
        importer.importAnimation = true;
        importer.materialImportMode = ModelImporterMaterialImportMode.None;

        ModelImporterClipAnimation[] clips = importer.defaultClipAnimations
            .Where(c => CleanClipName(c.takeName) == RunTakeName)
            .ToArray();
        foreach (ModelImporterClipAnimation clip in clips)
        {
            clip.name = RunTakeName;
            clip.loopTime = true;
            clip.loopPose = true;
            clip.wrapMode = WrapMode.Loop;
        }
        if (clips.Length > 0)
            importer.clipAnimations = clips;
        importer.SaveAndReimport();

        AnimationClip source = FindClip(RunSourcePath, RunTakeName);
        if (source == null)
        {
            Debug.LogWarning("NoireSetup: run clip not found in " + RunSourcePath);
            return;
        }
        ExtractClip(source, RunClipPath, "Noire_Run");
        Debug.Log("NoireSetup: run clip extracted to " + RunClipPath + " (len=" +
                  source.length.ToString("F4") + "s)");
    }

    [MenuItem("Tools/Noire/2. Build animation controller (Idle + Run)", false, 11)]
    public static AnimatorController BuildController()
    {
        EnsureFolder(AnimationFolder);
        if (!AssetDatabase.IsValidFolder(AnimationFolder + "/Source"))
            Debug.LogWarning("NoireSetup: run source folder missing, clip may be stale.");

        AnimationClip idle = FindClip(ModelPath, IdleTakeName);
        AnimationClip run = AssetDatabase.LoadAssetAtPath<AnimationClip>(RunClipPath);
        if (run == null)
            throw new Exception("NoireSetup: " + RunClipPath + " missing. Run step 1 first.");
        if (idle == null)
            throw new Exception("NoireSetup: idle clip missing from " + ModelPath);

        // Rebuild from scratch so no stale Walk state can survive.
        if (AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath) != null)
            AssetDatabase.DeleteAsset(ControllerPath);

        AnimatorController controller =
            AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        AnimatorStateMachine machine = controller.layers[0].stateMachine;

        controller.AddParameter("Speed", AnimatorControllerParameterType.Float);

        AnimatorState idleState = machine.AddState("Idle", new Vector3(300f, 80f, 0f));
        AnimatorState runState = machine.AddState("Run", new Vector3(620f, 80f, 0f));
        idleState.motion = idle;
        runState.motion = run;
        runState.speed = 1f;
        machine.defaultState = idleState;

        AnimatorStateTransition idleToRun = idleState.AddTransition(runState);
        idleToRun.hasExitTime = false;
        idleToRun.duration = 0.10f;
        idleToRun.AddCondition(AnimatorConditionMode.Greater, 0.05f, "Speed");

        AnimatorStateTransition runToIdle = runState.AddTransition(idleState);
        runToIdle.hasExitTime = false;
        runToIdle.duration = 0.12f;
        runToIdle.AddCondition(AnimatorConditionMode.Less, 0.05f, "Speed");

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        Debug.Log("NoireSetup: controller rebuilt with " +
                  machine.states.Length + " states (" +
                  string.Join(", ", machine.states.Select(s => s.state.name)) +
                  "), parameter Speed only.");
        return controller;
    }

    [MenuItem("Tools/Noire/3. Build prefab", false, 12)]
    public static GameObject BuildPrefab()
    {
        GameObject model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null)
            throw new Exception("NoireSetup: model missing at " + ModelPath);

        AnimatorController controller = BuildController();
        Avatar avatar = AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<Avatar>().FirstOrDefault();

        GameObject instance = UnityEngine.Object.Instantiate(model);
        instance.name = "Noire";

        SkinnedMeshRenderer renderer = instance.GetComponentInChildren<SkinnedMeshRenderer>(true);
        if (renderer == null)
            throw new Exception("NoireSetup: SkinnedMeshRenderer not found on the model");

        Material body = AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + "/Noire_Body.mat");
        Material face = AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + "/Noire_Face.mat");
        Material hair = AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + "/Noire_Hair.mat");
        renderer.sharedMaterials = new[] { body, face, hair };
        renderer.updateWhenOffscreen = true;

        Animator animator = instance.GetComponent<Animator>();
        if (animator == null)
            animator = instance.AddComponent<Animator>();
        animator.avatar = avatar;
        animator.runtimeAnimatorController = controller;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        CharacterController character = instance.GetComponent<CharacterController>();
        if (character == null)
            character = instance.AddComponent<CharacterController>();
        character.height = 1.55f;
        character.radius = 0.28f;
        character.center = new Vector3(0f, 0.775f, 0f);
        character.slopeLimit = 45f;
        character.stepOffset = 0.25f;
        character.skinWidth = 0.02f;

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, PrefabPath);
        UnityEngine.Object.DestroyImmediate(instance);
        AssetDatabase.SaveAssets();

        Debug.Log("NoireSetup: prefab saved at " + PrefabPath +
                  " avatar=" + (avatar != null ? avatar.name + "/" + avatar.isValid : "<none>"));
        return prefab;
    }

    [MenuItem("Tools/Noire/4. Add Noire to SampleScene", false, 13)]
    public static void AddToScene()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null)
            prefab = BuildPrefab();

        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        foreach (GameObject root in scene.GetRootGameObjects().ToArray())
        {
            if (root.name == "Noire")
                UnityEngine.Object.DestroyImmediate(root);
        }

        GameObject noire = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
        // Top surface of the scene's floor slab (Cube (2) at y=-0.11, scale y=0.17).
        noire.transform.position = new Vector3(4.8f, -0.02f, 5.0f);
        noire.transform.rotation = Quaternion.Euler(0f, 180f, 0f);

        NoireMoveDemo demo = noire.GetComponent<NoireMoveDemo>();
        if (demo == null)
            demo = noire.AddComponent<NoireMoveDemo>();
        demo.animator = noire.GetComponent<Animator>();
        // Measured from the 0.7 s run cycle: 0.76 m foot travel per step.
        demo.moveSpeed = 2.2f;

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Debug.Log("NoireSetup: Noire placed in " + ScenePath);
    }

    [MenuItem("Tools/Noire/Rebuild everything", false, 1)]
    public static void RebuildAll()
    {
        ConfigureModel();
        BuildController();
        BuildPrefab();
        AddToScene();
        Validate();
    }

    [MenuItem("Tools/Noire/Validate setup", false, 20)]
    public static void Validate()
    {
        AnimationClip run = AssetDatabase.LoadAssetAtPath<AnimationClip>(RunClipPath);
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        Avatar avatar = AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<Avatar>().FirstOrDefault();
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);

        string[] stateNames = controller == null
            ? new string[0]
            : controller.layers[0].stateMachine.states.Select(s => s.state.name).ToArray();
        bool runClipOk = run != null && !run.empty && Mathf.Abs(run.length - RunClipLength) < 0.02f;
        bool statesOk = stateNames.SequenceEqual(new[] { "Idle", "Run" });
        bool noWalk = !stateNames.Any(n => n.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0);
        bool runWired = controller != null &&
                        controller.layers[0].stateMachine.states
                            .Any(s => s.state.name == "Run" && s.state.motion == run);
        bool noWalkClipInModel = !AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<AnimationClip>()
            .Any(c => !c.name.StartsWith("__preview__") && c.name.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0);
        bool avatarOk = avatar != null && avatar.isValid;

        SkinnedMeshRenderer smr = prefab == null ? null : prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
        bool prefabOk = prefab != null && prefab.GetComponent<Animator>() != null &&
                        prefab.GetComponent<Animator>().runtimeAnimatorController == controller;
        bool meshOk = smr != null && smr.sharedMesh != null && smr.sharedMesh.vertexCount > 10000;
        bool matsOk = smr != null && smr.sharedMaterials.Length == 3 &&
                      smr.sharedMaterials.All(m => m != null && m.GetTexture("_BaseMap") != null);

        Scene activeScene = SceneManager.GetActiveScene();
        if (activeScene.path != ScenePath && !activeScene.isDirty)
            activeScene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        bool sceneChecked = activeScene.path == ScenePath;
        GameObject sceneNoire = sceneChecked
            ? activeScene.GetRootGameObjects().FirstOrDefault(g => g.name == "Noire")
            : null;
        bool sceneOk = !sceneChecked || (sceneNoire != null &&
                                         sceneNoire.GetComponent<Animator>() != null &&
                                         sceneNoire.GetComponent<NoireMoveDemo>() != null &&
                                         sceneNoire.GetComponent<CharacterController>() != null);

        string report =
            "states=[" + string.Join(",", stateNames) + "] " +
            "runClip=" + runClipOk + " (len=" + (run != null ? run.length.ToString("F4") : "-") +
            " expected " + RunClipLength.ToString("F4") + ") " +
            "runWired=" + runWired + " noWalkState=" + noWalk + " noWalkClip=" + noWalkClipInModel +
            " avatar=" + avatarOk + " prefab=" + prefabOk + " mesh=" + meshOk + " materials=" + matsOk +
            " scene=" + (sceneChecked ? sceneOk.ToString() : "skipped");

        if (runClipOk && statesOk && noWalk && runWired && noWalkClipInModel && avatarOk &&
            prefabOk && meshOk && matsOk && sceneOk)
            Debug.Log("NOIRE_RUN_SETUP_OK: " + report);
        else
            Debug.LogError("NOIRE_RUN_SETUP_FAILED: " + report);
    }

    private static void ExtractClip(AnimationClip source, string path, string name)
    {
        if (AssetDatabase.LoadAssetAtPath<AnimationClip>(path) != null)
            AssetDatabase.DeleteAsset(path);

        AnimationClip copy = UnityEngine.Object.Instantiate(source);
        copy.name = name;
        AssetDatabase.CreateAsset(copy, path);

        AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(copy);
        settings.loopTime = true;
        settings.loopBlend = false;
        AnimationUtility.SetAnimationClipSettings(copy, settings);
        copy.wrapMode = WrapMode.Loop;

        EditorUtility.SetDirty(copy);
        AssetDatabase.SaveAssets();
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
    }

    private static string CleanClipName(string takeName)
    {
        if (string.IsNullOrEmpty(takeName))
            return takeName;
        int bar = takeName.LastIndexOf('|');
        return bar >= 0 ? takeName.Substring(bar + 1) : takeName;
    }

    private static AnimationClip FindClip(string assetPath, string name)
    {
        return AssetDatabase.LoadAllAssetsAtPath(assetPath)
            .OfType<AnimationClip>()
            .FirstOrDefault(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal) &&
                                 c.name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static void CreateMaterials()
    {
        EnsureFolder(MaterialFolder);
        BuildMaterial("Noire_Body", TextureFolder + "/body_c.png", 0.10f);
        BuildMaterial("Noire_Face", TextureFolder + "/face_c.png", 0.05f);
        BuildMaterial("Noire_Hair", TextureFolder + "/hair_c.png", 0.16f);
        AssetDatabase.SaveAssets();
        Debug.Log("NoireSetup: 3 URP materials written to " + MaterialFolder);
    }

    private static void BuildMaterial(string name, string texturePath, float smoothness)
    {
        string materialPath = MaterialFolder + "/" + name + ".mat";
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null)
            shader = Shader.Find("Standard");

        Material material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        if (material == null)
        {
            material = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(material, materialPath);
        }
        else if (material.shader != shader)
        {
            material.shader = shader;
        }

        Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        if (texture == null)
        {
            AssetDatabase.ImportAsset(texturePath, ImportAssetOptions.ForceUpdate);
            texture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        }
        if (texture == null)
            throw new Exception("NoireSetup: texture missing " + texturePath);

        if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
        material.SetTexture("_MainTex", texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
        material.SetColor("_Color", Color.white);
        if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", smoothness);
        if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 0f);
        material.doubleSidedGI = true;

        EditorUtility.SetDirty(material);
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path))
            return;
        string parent = path.Substring(0, path.LastIndexOf('/'));
        string leaf = path.Substring(path.LastIndexOf('/') + 1);
        if (!AssetDatabase.IsValidFolder(parent))
            EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }
}
