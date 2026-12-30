using System;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_6000_0_OR_NEWER
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.Mock;
#endif

// This runs only in a generated project. No game, bundle or converter is a build input.
public static class HarnessBuilder
{
    const BuildTarget Target = BuildTarget.StandaloneWindows64;
    const BuildTargetGroup Group = BuildTargetGroup.Standalone;
    const string ScenePath = "Assets/Probe.unity";

    static string Option(string key)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, key);
        if (i < 0 || i + 1 >= args.Length) throw new ArgumentException("Expected " + key);
        return args[i + 1];
    }

    public static void Build()
    {
        if (Application.unityVersion != Option("-harnessVersion") ||
            !File.Exists(Path.Combine(Application.dataPath, "../.harness")))
            throw new InvalidOperationException("Wrong Editor or project");
        PlayerSettings.companyName = "BSLOP";
        PlayerSettings.productName = "BundleProbe";
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.runInBackground = true;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.SetUseDefaultGraphicsAPIs(Target, false);
        PlayerSettings.SetGraphicsAPIs(Target, new[] { GraphicsDeviceType.Direct3D11 });
#if UNITY_6000_0_OR_NEWER
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        ConfigureMock();
#else
        PlayerSettings.SetScriptingBackend(Group, ScriptingImplementation.Mono2x);
#endif
        // Preserve the bundle's own font resources. No project font or fallback list.
        if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            AssetDatabase.CreateFolder("Assets", "Resources");
        const string settings = "Assets/Resources/TMP Settings.asset";
        if (!AssetDatabase.LoadAssetAtPath<TMP_Settings>(settings))
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TMP_Settings>(), settings);

        string target = Option("-harnessTarget");
        if (target == "all" || target == "birp") BuildOne(null);
#if UNITY_6000_0_OR_NEWER
        if (target == "all" || target == "urp") BuildOne(Universal());
#endif
    }

#if UNITY_6000_0_OR_NEWER
    static void ConfigureMock()
    {
        const string path = "Assets/XR.asset";
        var settings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(path);
        if (!settings)
        {
            settings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            AssetDatabase.CreateAsset(settings, path);
        }
        EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, settings, true);
        if (!settings.HasManagerSettingsForBuildTarget(Group))
            settings.CreateDefaultManagerSettingsForBuildTarget(Group);
        var general = settings.SettingsForBuildTarget(Group);
        general.InitManagerOnStart = false;
        if (!XRPackageMetadataStore.AssignLoader(general.Manager, typeof(OpenXRLoader).FullName, Group))
            throw new InvalidOperationException("OpenXR loader unavailable");
        FeatureHelpers.RefreshFeatures(Group);
        var xr = OpenXRSettings.GetSettingsForBuildTargetGroup(Group);
        xr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
        var mock = xr.GetFeature<MockRuntime>();
        var input = xr.GetFeature<KHRSimpleControllerProfile>();
        mock.enabled = true;
        input.enabled = true;
        EditorUtility.SetDirty(mock);
        EditorUtility.SetDirty(input);
        EditorUtility.SetDirty(xr);
        EditorUtility.SetDirty(general);
        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();
    }

    static UniversalRenderPipelineAsset Universal()
    {
        const string path = "Assets/Universal.asset";
        var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
        var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Renderer.asset");
        if (!renderer)
        {
            renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(renderer, "Assets/Renderer.asset");
        }
        if (!renderer.rendererFeatures.Exists(feature => feature is ProbeOpaque))
        {
            var feature = ScriptableObject.CreateInstance<ProbeOpaque>();
            feature.name = "Optional opaque input";
            AssetDatabase.AddObjectToAsset(feature, renderer);
            renderer.rendererFeatures.Add(feature);
            EditorUtility.SetDirty(renderer);
        }
        if (!asset)
        {
            asset = UniversalRenderPipelineAsset.Create(renderer);
            AssetDatabase.CreateAsset(asset, path);
        }
        asset.msaaSampleCount = 1;
        asset.supportsHDR = false;
        asset.supportsCameraDepthTexture = true;
        asset.supportsCameraOpaqueTexture = true;
        var serialized = new SerializedObject(asset);
        serialized.FindProperty("m_OpaqueDownsampling").intValue = (int)Downsampling.None;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(asset);
        return asset;
    }
#endif

    static void BuildOne(RenderPipelineAsset pipeline)
    {
        string label = pipeline ? "urp" : "birp";
        string root = Path.Combine(Option("-harnessOutput"), label);
        Directory.CreateDirectory(root);
#if UNITY_6000_0_OR_NEWER
        GraphicsSettings.defaultRenderPipeline = pipeline;
#else
        GraphicsSettings.renderPipelineAsset = pipeline;
#endif
        QualitySettings.renderPipeline = pipeline;
        QualitySettings.antiAliasing = 0;
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var probe = new GameObject("Isolated probe").AddComponent<BundleProbe>();
        probe.unlit = Shader.Find(pipeline ? "Universal Render Pipeline/Unlit" : "Unlit/Color");
        if (!probe.unlit) throw new InvalidOperationException("Missing control shader");
        if (!EditorSceneManager.SaveScene(scene, ScenePath))
            throw new InvalidOperationException("Failed to save probe scene");
        AssetDatabase.SaveAssets();
        BuildReport result = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = Path.Combine(root, "BundleProbe.exe"),
            target = Target,
            options = BuildOptions.None
        });
        if (result.summary.result != BuildResult.Succeeded || result.summary.totalErrors != 0)
            throw new InvalidOperationException($"Build failed for {label} ({result.summary.totalErrors} errors)");
        Debug.Log($"HARNESS_BUILD_OK {Application.unityVersion} {label}");
    }
}
