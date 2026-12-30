using System;
using ShaderConversion;
using ShaderConversion.URP;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Vivify.PostProcessing;

// Vivify owns its effects, scheduling, and prefab lifetime. Other consumers can
// use the same scene producers without a reference to this adapter.
internal sealed class LegacySceneInputs : IDisposable
{
    private readonly StereoSceneInputs? _scene;
    private readonly bool _views;
    internal CameraBlend? Blend { get; }
    internal bool UsesViews => _scene?.UsesViews == true;
    internal bool HasPackedDepthNormals => _scene?.HasPackedDepthNormals == true;
    internal static bool SupportsLocalIndices => StereoSceneInputs.SupportsLocalIndices;
    internal static bool SupportsParticleColor =>
        StereoSceneInputs.SupportsPublishedColor && ScreenDisplacementEffectRendererFeature.enabled;

    internal LegacySceneInputs(StereoBlitResult plan, bool automaticLighting, int? opaqueCaptureMask,
        int particleLayers, bool stableLayers, Shader? normalsShader)
    {
        if (plan.CameraBlendMaterials.Length != 0) Blend = new CameraBlend(plan.CameraBlendMaterials);
        _views = (plan.RequiredInputs & StereoRenderingInputs.FullscreenCamera) != 0;
        _scene = StereoSceneInputs.Prepare(plan, automaticLighting, stableLayers, opaqueCaptureMask, particleLayers,
            plan.TransparentParticleBinding == null ? null : PublishedColor, normalsShader);
    }

    private static int? PublishedColor() => ScreenDisplacementEffectRendererFeature.enabled
        ? ScreenDisplacementEffectRendererFeature.kGrabTexturePropertyId : null;

    internal void Activate() => _scene?.Activate(_views ? VivifyBlit.QuadViewProjection : null);

    public void Dispose()
    {
        _scene?.Dispose();
        Blend?.Clear();
    }

    internal void RegisterTarget(RenderTexture target) => _scene?.RegisterTarget(target);
    internal void PrepareLayeredLighting(GameObject instance) => _scene?.PrepareLayeredLighting(instance);
    internal void ReleaseLayeredLighting() => _scene?.ReleaseLayeredLighting();

    internal void RegisterFullscreenMaterial(string address, Material material)
    {
        Blend?.Register(address, material);
        _scene?.RegisterFullscreenMaterial(address, material);
    }

    internal bool ReadsPackedDepthNormals(Material material, int pass) =>
        _scene?.ReadsPackedDepthNormals(material, pass) == true;

    internal TextureHandle RecordPackedDepthNormals(RenderGraph graph, ContextContainer frame,
        UniversalCameraData camera, TextureHandle depth) =>
        _scene?.RecordPackedDepthNormals(graph, frame, camera, depth) ?? default;

    internal void UseBlitDepth(IUnsafeRenderGraphBuilder builder, ContextContainer frame) => _scene?.UseBlitDepth(builder, frame);

    internal void BeginEffects(CommandBuffer cmd, Matrix4x4 view0, Matrix4x4 projection0,
        Matrix4x4 view1, Matrix4x4 projection1) => _scene!.BeginEffects(cmd, view0, projection0, view1, projection1);

    internal void EndEffects(CommandBuffer cmd) => _scene!.EndEffects(cmd);

    internal void Enqueue(ScriptableRenderer renderer, ref RenderingData renderingData) =>
        _scene?.Enqueue(renderer, ref renderingData);

    internal void EnqueueBlitDepth(ScriptableRenderer renderer, ref RenderingData renderingData, PostProcessingController controller)
    {
        if (_scene?.NeedsBlitDepth != true) return;
        var data = renderingData.cameraData;
        if (!StereoSceneInputs.IsXrArray(data.xr, data.cameraTargetDescriptor)) return;
        foreach (var queue in controller.Effects)
        {
            var items = queue.Value;
            for (int i = 0; i < items.Count; ++i)
            {
                var item = items[i];
                if (item.Material is { } material && _scene.ReadsBlitDepth(material) &&
                    (!item.Frame.HasValue || item.Frame == Time.frameCount))
                {
                    _scene.EnqueueBlitDepth(renderer, ref renderingData);
                    return;
                }
            }
        }
    }
}
