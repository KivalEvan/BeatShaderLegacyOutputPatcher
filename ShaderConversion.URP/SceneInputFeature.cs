using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace ShaderConversion.URP;

// One installation per live renderer. Never edit a renderer data asset or trigger a
// rebuild, which would dispose unrelated features and invalidate pending camera work.
internal sealed class SceneInputFeature : ScriptableRendererFeature
{
    private static readonly List<(UnityEngine.Object Asset, StereoSceneInputs Inputs, CachedAssetInputs? Cache)> Owners = new();
    private static readonly List<SceneInputFeature> Installed = new();
    private static readonly PropertyInfo? Features = typeof(ScriptableRenderer).GetProperty(
        "rendererFeatures", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private ScriptableRenderer? _renderer;
    private List<ScriptableRendererFeature>? _features;
    private static int _renderDepth;

    public override void Create() { }

    internal static void Attach(AssetBundle bundle, StereoSceneInputs inputs, ScriptableRenderer renderer)
    {
        inputs.Activate();
        EnsureInstalled(renderer);
        if (Owners.Count == 0)
        {
            RenderPipelineManager.beginContextRendering += BeginContext;
            RenderPipelineManager.endContextRendering += EndContext;
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            SceneManager.sceneUnloaded += SceneUnloaded;
            Application.quitting += Shutdown;
        }
        Owners.Add((bundle, inputs, null));
    }

    internal static CachedAssetInputs? Transfer(AssetBundle bundle, UnityEngine.Object asset)
    {
        // After Unload(false) every unloaded bundle compares equal to Unity null.
        // Only the original managed handle identifies the lease being transferred.
        for (int i = 0; i < Owners.Count; ++i)
        {
            if (!ReferenceEquals(Owners[i].Asset, bundle)) continue;
            var cache = new CachedAssetInputs();
            Owners[i] = (asset, Owners[i].Inputs, cache);
            return cache;
        }
        return null;
    }

    private static void EnsureInstalled(ScriptableRenderer renderer)
    {
        for (int i = 0; i < Installed.Count; ++i)
            if (ReferenceEquals(Installed[i]._renderer, renderer)) return;
        // URP 17 copies the data asset's features on construction. This lookup runs only
        // when a renderer appears. Its AddRenderPasses callback has the actual XR state.
        if (renderer is not UniversalRenderer ||
            Features?.GetValue(renderer) is not List<ScriptableRendererFeature> features)
            throw new NotSupportedException("This URP renderer cannot host the scene inputs.");
        var feature = CreateInstance<SceneInputFeature>();
        feature.hideFlags = HideFlags.HideAndDontSave;
        feature._renderer = renderer;
        feature._features = features;
        features.Insert(0, feature);
        Installed.Add(feature);
    }

    private static void BeginCamera(ScriptableRenderContext context, Camera camera)
    {
        if (camera.cameraType is not (CameraType.Game or CameraType.Reflection) ||
            GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline) return;
        var renderer = camera.TryGetComponent<UniversalAdditionalCameraData>(out var data)
            ? data.scriptableRenderer : pipeline.scriptableRenderer;
        if (renderer is UniversalRenderer) EnsureInstalled(renderer);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (renderingData.cameraData.camera.cameraType is not (CameraType.Game or CameraType.Reflection)) return;
        for (int i = 0; i < Owners.Count; ++i)
        {
            var owner = Owners[i];
            if (owner.Cache?.Active ?? (owner.Asset != null)) owner.Inputs.Enqueue(renderer, ref renderingData);
        }
    }

    protected override void Dispose(bool disposing)
    {
        // The renderer can be rebuilt while the bundle is still alive. Its replacement
        // gets a fresh feature on first use without reacquiring any bundle resources.
        _renderer = null;
        base.Dispose(disposing);
    }

    private static void BeginContext(ScriptableRenderContext context, List<Camera> cameras)
    {
        Collect();
        if (Owners.Count != 0) ++_renderDepth;
    }

    private static void EndContext(ScriptableRenderContext context, List<Camera> cameras)
    {
        if (_renderDepth > 0) --_renderDepth;
        Collect();
    }

    private static void SceneUnloaded(Scene scene) => Collect();

    // Unity exposes a destroyed native handle after unload or asset destruction.
    // Retire only outside a rendering context, after all recorded passes have executed.
    internal static void Collect()
    {
        if (_renderDepth != 0 || Owners.Count == 0) return;
        for (int i = Owners.Count - 1; i >= 0; --i)
        {
            var owner = Owners[i];
            if (owner.Cache?.CollectInstances() == true || owner.Asset != null) continue;
            owner.Inputs.Dispose();
            Owners.RemoveAt(i);
        }
        if (Owners.Count == 0) Shutdown();
        else RemoveFeatures(false);
    }

    private static void RemoveFeatures(bool all)
    {
        for (int i = Installed.Count - 1; i >= 0; --i)
        {
            var feature = Installed[i];
            if (!all && feature._renderer != null) continue;
            Installed.RemoveAt(i);
            feature._features?.Remove(feature);
            feature._features = null;
            feature._renderer = null;
            Destroy(feature);
        }
    }

    private static void Shutdown()
    {
        RenderPipelineManager.beginContextRendering -= BeginContext;
        RenderPipelineManager.endContextRendering -= EndContext;
        RenderPipelineManager.beginCameraRendering -= BeginCamera;
        SceneManager.sceneUnloaded -= SceneUnloaded;
        Application.quitting -= Shutdown;
        _renderDepth = 0;
        RemoveFeatures(true);
        for (int i = Owners.Count - 1; i >= 0; --i) Owners[i].Inputs.Dispose();
        Owners.Clear();
    }
}
