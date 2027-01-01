using System;
using System.Collections.Generic;
using ShaderConversion;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.URP;

/// <summary>URP producers requested by one converted custom bundle. The shared loader or
/// an explicit renderer owner enqueues this lease and releases it after the final draw.</summary>
/// <remarks>Unity thread only. Do not retain the converted bundle for these inputs.</remarks>
public sealed partial class StereoSceneInputs : IDisposable
{
    private readonly LegacySceneColor? _color;
    private readonly RenderObjectsPass? _beforeCopy, _afterCopy;
    private readonly OpaqueDepthPass? _depth;
    private readonly DepthInput? _nativeDepth;
    private readonly PackedDepthNormalsPass? _packedDepthNormals;
    private readonly bool _viewsRequired;
    private readonly bool _sceneCamera;
    private readonly HashSet<RenderTexture>? _offscreenTargets;
    private readonly int _reflectionLayers;
    private readonly SelfSamplePass? _selfSample;
    private readonly StereoSceneLighting? _lighting;
    private ConstantBank? _views;
    private bool _active;

    public void RegisterTarget(RenderTexture target)
    {
        if (_offscreenTargets != null && target.dimension == TextureDimension.Tex2D && target.volumeDepth == 1)
            _offscreenTargets.Add(target);
        _selfSample?.Register(target);
    }

    public static bool SupportsLocalIndices => StereoSceneLighting.SupportsLocalIndices;
    public void PrepareLayeredLighting(GameObject instance) => _lighting?.PrepareLayeredLighting(instance);
    public void ReleaseLayeredLighting() => _lighting?.ReleaseLayeredLighting();
    public bool UsesViews => _views != null;
    public bool HasPackedDepthNormals => _packedDepthNormals?.Ready == true;

    public bool ReadsPackedDepthNormals(Material material, int pass)
        => _packedDepthNormals?.Reads(material, pass) == true;

    public TextureHandle RecordPackedDepthNormals(RenderGraph graph, ContextContainer frame,
        UniversalCameraData camera, TextureHandle depth)
        => _packedDepthNormals?.Record(graph, frame, camera, depth) ?? default;

    public const string DepthNormalsShader = PackedDepthNormalsPass.ShaderName;
    public const string DepthNormalsBinding = PackedDepthNormalsPass.BindingName;
    public const string DepthNormalsTexelSize = PackedDepthNormalsPass.TexelSizeName;

    public static bool SupportsPublishedColor => LegacySceneColor.SupportsPublishedColor;

    /// <summary>Build the lease before loading the prepared bytes. Null means no scene producer.
    /// The host supplies only capabilities proven for the target renderer and owns fullscreen draw scheduling.</summary>
    public static StereoSceneInputs? Prepare(StereoBlitResult plan, bool? automaticLighting = null,
        bool stableLayers = false, int? opaqueLayers = null, int particleLayers = 0,
        Func<int?>? publishedColor = null, Shader? depthNormalsShader = null)
    {
        if (plan == null) throw new ArgumentNullException(nameof(plan));
        if (plan.InputBlocker != null || plan.SceneColorBlocker != null)
            throw new InvalidOperationException(plan.InputBlocker ?? plan.SceneColorBlocker);
        if (plan.OpaqueColorBindings.Length == 0 &&
            (plan.RequiredInputs & ~StereoRenderingInputs.NativeBloomFog) == StereoRenderingInputs.None)
            return null;
        if ((plan.RequiredInputs & (StereoRenderingInputs.OpaqueCaptureOrder | StereoRenderingInputs.FullscreenDepthNormals)) != 0 &&
            !opaqueLayers.HasValue)
            throw new ArgumentException("A matching opaque layer mask is required.", nameof(opaqueLayers));
        if (plan.TransparentParticleBinding != null && particleLayers == 0)
            throw new ArgumentException("A matching transparent layer mask is required.", nameof(particleLayers));
        if (plan.FullscreenDepthNormalsReaders.Length != 0)
        {
            if (depthNormalsShader == null || !depthNormalsShader.isSupported ||
                depthNormalsShader.name != DepthNormalsShader || depthNormalsShader.passCount != 1)
                throw new ArgumentException("Missing compatible depth normals shader.", nameof(depthNormalsShader));
        }
        return new StereoSceneInputs(plan, automaticLighting, opaqueLayers, particleLayers, stableLayers, publishedColor, depthNormalsShader);
    }

    private StereoSceneInputs(StereoBlitResult plan, bool? automaticLighting, int? opaqueCaptureMask,
        int particleLayers, bool stableLayers, Func<int?>? publishedColor, Shader? depthNormalsShader)
    {
        if (plan.DrawBeforeOpaqueCopy)
            _beforeCopy = new OrderedPass(true, "Legacy transparent background", RenderPassEvent.AfterRenderingSkybox,
                new[] { OpaqueColorPrefix.LightMode }, RenderQueueType.Transparent, -1, new RenderObjects.CustomCameraSettings());
        if ((plan.RequiredInputs & StereoRenderingInputs.OpaqueCaptureOrder) != 0 && opaqueCaptureMask is int layers)
            _afterCopy = new OrderedPass(false, "Opaque scene color readers", RenderPassEvent.BeforeRenderingTransparents,
                new[] { StereoBlitResult.AfterOpaqueCopyLightMode }, RenderQueueType.Opaque, layers,
                new RenderObjects.CustomCameraSettings());
        bool nativeDepth = (plan.RequiredInputs & StereoRenderingInputs.NativeTransparentDepth) != 0;
        if (plan.OpaqueColorBindings.Length > 0)
            _color = new LegacySceneColor(plan.OpaqueColorBindings, plan.OpaqueTexelSizeBindings, plan.TransparentParticleBinding, particleLayers, publishedColor,
                nativeDepth, _afterCopy != null, opaqueCaptureMask);
        else if (nativeDepth)
            _nativeDepth = new DepthInput();
        if (plan.FullscreenDepthNormalsReaders.Length != 0)
            _packedDepthNormals = new PackedDepthNormalsPass(depthNormalsShader!, plan.FullscreenDepthNormalsReaders, opaqueCaptureMask!.Value);
        if ((plan.RequiredInputs & (StereoRenderingInputs.OpaqueDepthPrepass | StereoRenderingInputs.FullscreenOpaqueDepth)) != 0)
            _depth = new OpaqueDepthPass(plan);
        _viewsRequired = (plan.RequiredInputs & StereoRenderingInputs.FullscreenCamera) != 0;
        _sceneCamera = (plan.RequiredInputs & StereoRenderingInputs.SceneCamera) != 0;
        _lighting = StereoSceneLighting.Prepare(plan, automaticLighting, stableLayers);
        _reflectionLayers = unchecked((int)plan.ReflectionLightingLayers);
        if ((plan.RequiredInputs & StereoRenderingInputs.OffscreenLighting) != 0)
            _offscreenTargets = new HashSet<RenderTexture>();
        if (plan.SelfSampledColorTargets.Length != 0)
            _selfSample = new SelfSamplePass(plan.SelfSampledColorTargets);
    }

    /// <summary>Acquire shared inputs before rendering. Supply the host's actual quad placement if the plan reads fullscreen camera data.</summary>
    public void Activate(Matrix4x4? fullscreenPlacement = null)
    {
        try
        {
            if (_active) return;
            _color?.Activate();
            _packedDepthNormals?.Activate();
            if (_viewsRequired && _views == null)
            {
                _views = new ConstantBank(StereoBlitResult.FullscreenCameraBuffer, 1088);
                var placement = fullscreenPlacement ?? throw new ArgumentException(
                    "This plan needs the fullscreen draw's view-projection.", nameof(fullscreenPlacement));
                for (int column = 0; column < 4; ++column)
                    _views.Rows[24 + column] = _views.Rows[28 + column] = placement.GetColumn(column);
            }
            _lighting?.Activate();
            if (_sceneCamera) SceneCameraPass.Acquire();
            _active = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_active && _sceneCamera) SceneCameraPass.Release();
        _active = false;
        _views?.Dispose();
        _views = null;
        _lighting?.Dispose();
        _color?.Dispose();
        _packedDepthNormals?.Dispose();
        _offscreenTargets?.Clear();
        _depth?.Readers.Clear();
        _selfSample?.Targets.Clear();
    }

    public void Enqueue(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        var data = renderingData.cameraData;
        if (!_active) return;
        bool reflection = data.camera.cameraType == CameraType.Reflection;
        if (reflection || !IsXrArray(data.xr, data.cameraTargetDescriptor))
        {
            if (data.xr is { enabled: true } || data.cameraTargetDescriptor.dimension != TextureDimension.Tex2D ||
                data.cameraTargetDescriptor.volumeDepth != 1) return;
            if (!reflection && _selfSample != null && data.renderType == CameraRenderType.Base && data.resolveFinalTarget &&
                _selfSample.Targets.Contains(data.camera.targetTexture) && data.camera.clearFlags == CameraClearFlags.SolidColor &&
                !data.camera.orthographic && data.camera.rect == new Rect(0, 0, 1, 1))
                renderer.EnqueuePass(_selfSample);
            if (_lighting == null) return;
            if (reflection)
            {
                if ((_reflectionLayers & data.camera.cullingMask) == 0) return;
            }
            else if (_offscreenTargets == null || !_offscreenTargets.Contains(data.camera.targetTexture)) return;
            _lighting.Enqueue(renderer, false);
            return;
        }
        if (_sceneCamera) SceneCameraPass.Enqueue(renderer);
        if (_nativeDepth != null) renderer.EnqueuePass(_nativeDepth);
        if (_depth is { Scene: true }) renderer.EnqueuePass(_depth);
        if (_beforeCopy != null) renderer.EnqueuePass(_beforeCopy);
        _color?.Enqueue(renderer);
        // Equal events retain enqueue order, so the opaque-color alias is open here.
        if (_afterCopy != null) renderer.EnqueuePass(_afterCopy);
        _lighting?.Enqueue(renderer, true);
    }

    public static bool IsXrArray(UnityEngine.Experimental.Rendering.XRPass? xr, in RenderTextureDescriptor target)
        => xr != null && xr.enabled && xr.singlePassEnabled && xr.viewCount == 2 &&
            target.dimension == TextureDimension.Tex2DArray && target.volumeDepth == 2;

    public bool NeedsBlitDepth => _active && _depth is { Scene: false };
    public bool ReadsBlitDepth(Material material) => _depth != null && _depth.Readers.Contains(material);

    /// <summary>Enqueue for an active fullscreen reader, when scene geometry did not already need this depth.</summary>
    public void EnqueueBlitDepth(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (!NeedsBlitDepth) return;
        var data = renderingData.cameraData;
        if (IsXrArray(data.xr, data.cameraTargetDescriptor)) renderer.EnqueuePass(_depth!);
    }

    public void RegisterFullscreenMaterial(string address, Material material)
    {
        _packedDepthNormals?.Register(address, material);
        if (_depth != null && Array.IndexOf(_depth.Addresses, address) >= 0)
            _depth.Readers.Add(material);
    }

    // URP collects pass inputs before recording the graph. A depth-only reader
    // must not force an opaque color copy or depend on another mod requesting one.
    private sealed class DepthInput : ScriptableRenderPass
    {
        internal DepthInput()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame) { }
    }

    // Tagged renderer lists already include all eligible assets. Draw them once
    // per render even when several mods requested the same phase.
    internal sealed class ScenePasses : ContextItem
    {
        internal bool Background, Readers, Feedback, Particles, CameraOpen, CameraClose;
        public override void Reset() => Background = Readers = Feedback = Particles = CameraOpen = CameraClose = false;
    }

    private sealed class OrderedPass : RenderObjectsPass
    {
        private readonly bool _background;
        internal OrderedPass(bool background, string name, RenderPassEvent evt, string[] tags,
            RenderQueueType queue, int layers, RenderObjects.CustomCameraSettings settings)
            : base(name, evt, tags, queue, layers, settings) => _background = background;

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var scope = frame.GetOrCreate<ScenePasses>();
            if (_background ? scope.Background : scope.Readers) return;
            if (_background) scope.Background = true;
            else scope.Readers = true;
            base.RecordRenderGraph(graph, frame);
        }
    }

    private sealed class DepthOutput : ContextItem
    {
        internal TextureHandle Texture;
        public override void Reset() => Texture = default;
    }

    // Only this graph's producer may extend the private texture's lifetime.
    public void UseBlitDepth(IUnsafeRenderGraphBuilder builder, ContextContainer frame)
    {
        if (_depth != null && _depth.Addresses.Length != 0 && frame.Contains<DepthOutput>())
            builder.UseTexture(frame.Get<DepthOutput>().Texture, AccessFlags.Read);
    }

    // When the original attachment doubles as a shader input, an intermediate
    // exposes the previous frame. Clear only that old image, before its sole writer.
    private sealed class SelfSamplePass : ScriptableRenderPass
    {
        private sealed class Data { }
        private readonly string[] _names;
        internal readonly HashSet<RenderTexture> Targets = new();

        internal SelfSamplePass(string[] names)
        {
            _names = names;
            renderPassEvent = RenderPassEvent.BeforeRendering;
        }

        internal void Register(RenderTexture target)
        {
            if (target.dimension == TextureDimension.Tex2D && target.volumeDepth == 1 &&
                target.antiAliasing == 1 && !target.useDynamicScale && (!target.useMipMap || target.autoGenerateMips) &&
                target.graphicsFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.None &&
                Array.IndexOf(_names, target.name) >= 0 && Targets.Add(target))
                Debug.Log($"[BSLOP] Degraded: prepared offscreen self-sampling for {target.name}.");
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer || !resources.backBufferColor.IsValid()) return;
            var scope = frame.GetOrCreate<ScenePasses>();
            if (scope.Feedback) return;
            scope.Feedback = true;
            using var pass = graph.AddRasterRenderPass<Data>("Clear offscreen feedback", out _);
            pass.SetRenderAttachment(resources.backBufferColor, 0, AccessFlags.WriteAll);
            pass.AllowPassCulling(false);
            pass.SetRenderFunc<Data>(static (_, ctx) => ctx.cmd.ClearRenderTarget(RTClearFlags.Color, Color.clear, 1f, 0));
        }
    }

    // A late copy includes non-casters and cannot serve readers in the opaque queue.
    // Keep both the camera attachment and URP's own depth binding untouched.
    private sealed class OpaqueDepthPass : ScriptableRenderPass
    {
        private static readonly int TextureId = Shader.PropertyToID(StereoBlitResult.OpaqueDepthTexture);
        private static readonly ShaderTagId DepthOnly = new("DepthOnly");
        private static readonly ShaderTagId ShadowCaster = new("ShadowCaster");
        private sealed class Data
        {
            internal RendererListHandle List;
            internal UnityEngine.Experimental.Rendering.XRPass? Xr;
            internal TextureHandle Target;
        }

        internal readonly bool Scene;
        internal readonly string[] Addresses;
        internal readonly HashSet<Material> Readers = new();

        internal OpaqueDepthPass(StereoBlitResult plan)
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;
            // XR swapchains and sampled depth can have opposite Y origins.
            // Use URP's matching attachments only when this pass is enqueued.
            requiresIntermediateTexture = true;
            Scene = (plan.RequiredInputs & StereoRenderingInputs.OpaqueDepthPrepass) != 0;
            Addresses = plan.FullscreenDepthMaterials;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            if (frame.Contains<DepthOutput>()) return;
            var resources = frame.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer || !resources.activeDepthTexture.IsValid()) return;
            var depth = resources.activeDepthTexture;
            var desc = graph.GetTextureDesc(depth);
            var size = graph.GetRenderTargetInfo(depth);
            if (desc.dimension != TextureDimension.Tex2DArray || size.volumeDepth != 2 ||
                size.width < 2 || size.height < 2 || desc.depthBufferBits == DepthBits.None) return;

            desc.name = "Legacy opaque scene depth";
            desc.msaaSamples = MSAASamples.None;
            desc.bindTextureMS = false;
            desc.clearBuffer = true;
            desc.memoryless = RenderTextureMemoryless.None;
            var image = graph.CreateTexture(desc);
            frame.GetOrCreate<DepthOutput>().Texture = image;
            var camera = frame.Get<UniversalCameraData>();
            var rendering = frame.Get<UniversalRenderingData>();
            var settings = RenderingUtils.CreateDrawingSettings(DepthOnly, rendering, camera,
                frame.Get<UniversalLightData>(), camera.defaultOpaqueSortFlags);
            settings.perObjectData = PerObjectData.None;
            settings.SetShaderPassName(1, ShadowCaster);
            var filter = new FilteringSettings(RenderQueueRange.opaque, camera.camera.cullingMask);
            using var builder = graph.AddRasterRenderPass<Data>("Legacy opaque scene depth", out var data);
            data.Xr = camera.xr;
            data.Target = image;
            data.List = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
            builder.UseRendererList(data.List);
            builder.UseAllGlobalTextures(true);
            builder.SetRenderAttachmentDepth(image, AccessFlags.ReadWrite);
            builder.SetGlobalTextureAfterPass(image, TextureId);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc<Data>(static (d, ctx) =>
            {
                // A separate caster target starts clear. Restore the current headset's
                // hidden area using this attachment's orientation, just as URP does.
                var xr = d.Xr;
                d.Xr = null;
                if (xr is { hasValidOcclusionMesh: true })
                    xr.RenderOcclusionMesh(ctx.cmd, ctx.GetTextureUVOrigin(d.Target) == TextureUVOrigin.BottomLeft);
                ctx.cmd.DrawRendererList(d.List);
            });
        }
    }

    // Preserve the host's quad VP while supplying the scene fields read by either stage.
    public void BeginEffects(CommandBuffer cmd, Matrix4x4 view0, Matrix4x4 projection0,
        Matrix4x4 view1, Matrix4x4 projection1)
    {
        var bank = _views ?? throw new InvalidOperationException("No active fullscreen camera input.");
        SetView(bank.Rows, 0, view0, projection0);
        SetView(bank.Rows, 1, view1, projection1);
        bank.Bind(cmd);
    }

    private static void SetView(Vector4[] rows, int eye, Matrix4x4 view, Matrix4x4 projection)
    {
        var cameraToWorld = view.inverse;
        var inverseProjection = projection.inverse;
        rows[64 + eye] = cameraToWorld.GetColumn(3);
        int start = eye * 4;
        for (int i = 0; i < 4; ++i)
        {
            rows[32 + start + i] = projection.GetColumn(i);
            rows[40 + start + i] = inverseProjection.GetColumn(i);
            // The shader's camera-to-world field uses positive forward.
            var column = cameraToWorld.GetColumn(i);
            rows[56 + start + i] = i == 2 ? -column : column;
        }
    }

    public void EndEffects(CommandBuffer cmd)
    {
        (_views ?? throw new InvalidOperationException("No active fullscreen camera input.")).Unbind(cmd);
    }
}
