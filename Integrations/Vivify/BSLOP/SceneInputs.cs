using System;
using System.Collections.Generic;
using ShaderConversion;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Vivify.PostProcessing;

// Prepared once per loaded map. Never retain the bundle bytes, a camera, or graph-owned handles.
internal sealed class LegacySceneInputs : IDisposable
{
    private readonly LegacySceneColor? _color;
    private readonly RenderObjectsPass? _beforeCopy;
    private readonly OpaqueDepthPass? _depth;
    private readonly bool _viewsRequired, _projectedSpot, _automaticLighting;
    private readonly HashSet<RenderTexture>? _offscreenTargets;
    private readonly int _reflectionLayers;
    private readonly SelfSamplePass? _selfSample;

    internal void RegisterTarget(RenderTexture target)
    {
        if (_offscreenTargets != null && target.dimension == TextureDimension.Tex2D && target.volumeDepth == 1)
            _offscreenTargets.Add(target);
        _selfSample?.Register(target);
    }
    private readonly StereoDirectionalLightingRequirement? _lighting;
    private DirectionPass? _open, _close;
    private PunctualPass? _punctual;
    private ConstantBank? _views, _light;
    internal bool UsesViews => _views != null;

    // Shadow capability alone can stay enabled even when both light modes are off.
    // The render graph checks the effective shadow state for the current view.
    internal static bool SupportsLocalIndices =>
        GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp &&
        urp.additionalLightsRenderingMode == LightRenderingMode.Disabled &&
        urp.mainLightRenderingMode == LightRenderingMode.Disabled &&
        !urp.useRenderingLayers;

    // The reference player applied intensity before converting the light to linear RGB.
    // Change only the value sent to legacy programs, never the scene's lighting settings.
    internal static Color LegacyLightColor(Light light, Color current)
    {
        if (!GraphicsSettings.lightsUseLinearIntensity || QualitySettings.activeColorSpace != ColorSpace.Linear ||
            light.useColorTemperature) return current;
        float intensity = light.intensity;
        return intensity == 1f ? current : (light.color * intensity).linear;
    }

    internal LegacySceneInputs(StereoBlitResult plan, bool automaticLighting)
    {
        _automaticLighting = automaticLighting;
        if (plan.DrawBeforeOpaqueCopy)
            _beforeCopy = new RenderObjectsPass("Legacy transparent background", RenderPassEvent.AfterRenderingSkybox,
                new[] { OpaqueColorPrefix.LightMode }, RenderQueueType.Transparent, -1, new RenderObjects.CustomCameraSettings());
        if (plan.OpaqueColorBindings.Length > 0)
            _color = new LegacySceneColor(plan.OpaqueColorBindings, plan.OpaqueTexelSizeBindings,
                (plan.RequiredInputs & StereoRenderingInputs.NativeTransparentDepth) != 0);
        if ((plan.RequiredInputs & (StereoRenderingInputs.OpaqueDepthPrepass | StereoRenderingInputs.FullscreenOpaqueDepth)) != 0)
            _depth = new OpaqueDepthPass(plan);
        _viewsRequired = (plan.RequiredInputs & StereoRenderingInputs.FullscreenCamera) != 0;
        _lighting = plan.DirectionalLighting;
        _reflectionLayers = unchecked((int)plan.ReflectionLightingLayers);
        if ((plan.RequiredInputs & StereoRenderingInputs.OffscreenLighting) != 0)
            _offscreenTargets = new HashSet<RenderTexture>();
        if (plan.SelfSampledColorTargets.Length != 0)
            _selfSample = new SelfSamplePass(plan.SelfSampledColorTargets);
        _projectedSpot = (plan.RequiredInputs & StereoRenderingInputs.ProjectedSpotCookie) != 0;
    }

    internal void Activate()
    {
        try
        {
            _color?.Activate();
            if (_viewsRequired && _views == null)
            {
                _views = new ConstantBank(StereoBlitResult.FullscreenCameraBuffer, 1088);
                var placement = VivifyBlit.QuadViewProjection;
                for (int column = 0; column < 4; ++column)
                    _views.Rows[24 + column] = _views.Rows[28 + column] = placement.GetColumn(column);
            }
            if (_lighting != null && _light == null)
            {
                _light = new ConstantBank(_lighting.BindingName, _lighting.ByteSize);
                _open = new DirectionPass(this, true);
                _close = new DirectionPass(this, false);
                if (_lighting.PointShaders != 0 || _lighting.SpotShaders != 0)
                    _punctual = new PunctualPass(_lighting.PointShaders != 0, _lighting.SpotShaders != 0, _projectedSpot);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _views?.Dispose();
        _views = null;
        _punctual?.Dispose();
        _punctual = null;
        _light?.Dispose();
        _light = null;
        _color?.Dispose();
        _offscreenTargets?.Clear();
        _depth?.Readers.Clear();
        _selfSample?.Targets.Clear();
    }

    internal void Enqueue(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        var data = renderingData.cameraData;
        bool reflection = data.camera.cameraType == CameraType.Reflection;
        if (reflection || !VivifyBlit.IsXrArray(data.xr, data.cameraTargetDescriptor))
        {
            if (data.xr is { enabled: true } || data.cameraTargetDescriptor.dimension != TextureDimension.Tex2D ||
                data.cameraTargetDescriptor.volumeDepth != 1) return;
            if (!reflection && _selfSample != null && data.renderType == CameraRenderType.Base && data.resolveFinalTarget &&
                _selfSample.Targets.Contains(data.camera.targetTexture) && data.camera.clearFlags == CameraClearFlags.SolidColor &&
                !data.camera.orthographic && data.camera.rect == new Rect(0, 0, 1, 1))
                renderer.EnqueuePass(_selfSample);
            if (_light == null) return;
            if (reflection)
            {
                if ((_reflectionLayers & data.camera.cullingMask) == 0) return;
            }
            else if (_offscreenTargets == null || !_offscreenTargets.Contains(data.camera.targetTexture)) return;
            renderer.EnqueuePass(_open!);
            renderer.EnqueuePass(_close!);
            return;
        }
        if (_depth is { Scene: true }) renderer.EnqueuePass(_depth);
        if (_beforeCopy != null) renderer.EnqueuePass(_beforeCopy);
        _color?.Enqueue(renderer);
        if (_light == null) return;
        renderer.EnqueuePass(_open!);
        if (_punctual != null) renderer.EnqueuePass(_punctual);
        renderer.EnqueuePass(_close!);
    }

    internal void EnqueueBlitDepth(ScriptableRenderer renderer, ref RenderingData renderingData, PostProcessingController controller)
    {
        if (_depth == null || _depth.Scene) return;
        var data = renderingData.cameraData;
        if (VivifyBlit.IsXrArray(data.xr, data.cameraTargetDescriptor) && _depth.Requested(controller))
            renderer.EnqueuePass(_depth);
    }

    internal void RegisterDepthReader(string address, Material material)
    {
        if (_depth != null && Array.IndexOf(_depth.Addresses, address) >= 0)
            _depth.Readers.Add(material);
    }

    private sealed class DepthOutput : ContextItem
    {
        internal TextureHandle Texture;
        public override void Reset() => Texture = default;
    }

    // Only this graph's producer may extend the private texture's lifetime.
    internal void UseBlitDepth(IUnsafeRenderGraphBuilder builder, ContextContainer frame)
    {
        if (_depth != null && frame.Contains<DepthOutput>())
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
                Debug.Log($"[BSLOP] Vivify degraded: prepared offscreen self-sampling for {target.name}.");
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer || !resources.backBufferColor.IsValid()) return;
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
        private sealed class Data { internal RendererListHandle List; }

        internal readonly bool Scene;
        internal readonly string[] Addresses;
        internal readonly HashSet<Material> Readers = new();

        internal OpaqueDepthPass(StereoBlitResult plan)
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;
            Scene = (plan.RequiredInputs & StereoRenderingInputs.OpaqueDepthPrepass) != 0;
            Addresses = plan.FullscreenDepthMaterials;
        }

        internal bool Requested(PostProcessingController controller)
        {
            foreach (var queue in controller.Effects)
            {
                var items = queue.Value;
                for (int i = 0; i < items.Count; ++i)
                {
                    var item = items[i];
                    if (item.Material is { } material && Readers.Contains(material) &&
                        (!item.Frame.HasValue || item.Frame == Time.frameCount)) return true;
                }
            }
            return false;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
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
            if (Addresses.Length != 0) frame.GetOrCreate<DepthOutput>().Texture = image;
            var camera = frame.Get<UniversalCameraData>();
            var rendering = frame.Get<UniversalRenderingData>();
            var settings = RenderingUtils.CreateDrawingSettings(DepthOnly, rendering, camera,
                frame.Get<UniversalLightData>(), camera.defaultOpaqueSortFlags);
            settings.perObjectData = PerObjectData.None;
            settings.SetShaderPassName(1, ShadowCaster);
            var filter = new FilteringSettings(RenderQueueRange.opaque, camera.camera.cullingMask);
            using var builder = graph.AddRasterRenderPass<Data>("Legacy opaque scene depth", out var data);
            data.List = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
            builder.UseRendererList(data.List);
            builder.UseAllGlobalTextures(true);
            builder.SetRenderAttachmentDepth(image, AccessFlags.ReadWrite);
            builder.SetGlobalTextureAfterPass(image, TextureId);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc<Data>(static (d, c) => c.cmd.DrawRendererList(d.List));
        }
    }

    // Preserve Vivify’s quad VP while supplying the scene fields read by either stage.
    internal void BeginEffects(CommandBuffer cmd, Matrix4x4 view0, Matrix4x4 projection0,
        Matrix4x4 view1, Matrix4x4 projection1)
    {
        var bank = _views!;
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

    internal void EndEffects(CommandBuffer cmd)
    {
        _views!.Unbind(cmd);
    }

    private sealed class ConstantBank : IDisposable
    {
        private readonly int _id, _size;
        private GraphicsBuffer? _buffer;
        internal bool Released => _buffer == null;
        internal readonly Vector4[] Rows;

        internal ConstantBank(string name, int size)
        {
            _id = Shader.PropertyToID(name);
            _size = size;
            Rows = new Vector4[size / 16];
            _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, Rows.Length, 16);
        }

        internal void Bind(CommandBuffer cmd)
        {
            // Upload in command order so a later view cannot replace a queued camera.
            var buffer = _buffer;
            if (buffer == null) return;
            cmd.SetBufferData(buffer, Rows);
            cmd.SetGlobalConstantBuffer(buffer, _id, 0, _size);
        }

        internal void Unbind(CommandBuffer cmd) => cmd.SetGlobalConstantBuffer((GraphicsBuffer)null!, _id, 0, 0);

        public void Dispose()
        {
            var buffer = _buffer;
            _buffer = null;
            if (buffer == null) return;
            Shader.SetGlobalConstantBuffer(_id, (GraphicsBuffer)null!, 0, 0);
            buffer.Dispose();
        }
    }

    private sealed class DirectionPass : ScriptableRenderPass
    {
        private readonly LegacySceneInputs _owner;
        private readonly bool _publish;

        internal DirectionPass(LegacySceneInputs owner, bool publish)
        {
            _owner = owner;
            _publish = publish;
            renderPassEvent = publish ? RenderPassEvent.BeforeRenderingPrePasses : RenderPassEvent.AfterRendering + 1;
        }

        // The stock unlit Forward renderer preserves the original culling order,
        // but doesn't request indices. Scope that flag to this render graph only.
        private sealed class LocalLights : ContextItem
        {
            internal readonly Vector4[] Rows = new Vector4[32];
            private bool _changed;

            public override void Reset() => _changed = false;

            internal void Prepare(ContextContainer frame, UniversalLightData lights)
            {
                var rendering = frame.Get<UniversalRenderingData>();
                var shadows = frame.Get<UniversalShadowData>();
                bool use = rendering.renderingMode == RenderingMode.Forward &&
                    (rendering.perObjectData & PerObjectData.LightData) != 0 &&
                    !lights.supportsAdditionalLights && !lights.supportsLightLayers &&
                    lights.mainLightIndex < 0 && lights.additionalLightsCount == 0 &&
                    !shadows.supportsAdditionalLightShadows && !shadows.supportsMainLightShadows;
                if (use && (rendering.perObjectData & PerObjectData.LightIndices) == 0)
                {
                    _changed = true;
                    rendering.perObjectData |= PerObjectData.LightIndices;
                }

                var visible = lights.visibleLights;
                // Unused slots, directionals and index 15 use a neutral, dark entry.
                for (int i = 0; i < 16; ++i)
                {
                    Rows[i] = new Vector4(0, 0, 0, 1);
                    Rows[i + 16] = default;
                    if (!use || i == 15 || i >= visible.Length) continue;
                    var entry = visible[i];
                    if (entry.lightType is not (LightType.Point or LightType.Spot) || !(entry.range > 0)) continue;
                    var light = entry.light;
                    if (light == null) continue;
                    var position = entry.localToWorldMatrix.GetColumn(3);
                    position.w = 25f / (entry.range * entry.range);
                    Rows[i] = position;
                    Rows[i + 16] = LegacyLightColor(light, entry.finalColor);
                }
            }

            internal void Restore(ContextContainer frame)
            {
                if (!_changed) return;
                frame.Get<UniversalRenderingData>().perObjectData &= ~PerObjectData.LightIndices;
                _changed = false;
            }
        }

        private sealed class Data
        {
            internal Vector4[]? Locals;
            internal ConstantBank? Bank;
            internal bool Publish;
            internal Vector4 Direction, Color;
            internal SHCoefficients Ambient;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            using var builder = graph.AddUnsafePass<Data>(_publish ? "Legacy directional light" : "Retire legacy light", out var data);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            // Do not pick up a replacement bank if ownership changes before execution.
            data.Bank = _owner._light;
            data.Publish = _publish;
            data.Locals = null;
            if (_publish)
            {
                var lights = frame.Get<UniversalLightData>();
                SelectLight(data, lights, frame.Get<UniversalCameraData>().camera, _owner._automaticLighting);
                if (_owner._lighting!.PerObjectLightShaders != 0)
                {
                    var locals = frame.GetOrCreate<LocalLights>();
                    locals.Prepare(frame, lights);
                    data.Locals = locals.Rows;
                }
            }
            else if (_owner._lighting!.PerObjectLightShaders != 0)
                frame.Get<LocalLights>().Restore(frame);
            builder.SetRenderFunc<Data>(static (d, ctx) =>
            {
                var bank = d.Bank;
                d.Bank = null;
                var locals = d.Locals;
                d.Locals = null;
                if (bank == null || bank.Released) return;
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                if (!d.Publish)
                {
                    bank.Unbind(cmd);
                    return;
                }
                var rows = bank.Rows;
                rows[0] = d.Direction;
                rows[39] = d.Ambient.SHAr;
                rows[40] = d.Ambient.SHAg;
                rows[41] = d.Ambient.SHAb;
                rows[42] = d.Ambient.SHBr;
                rows[43] = d.Ambient.SHBg;
                rows[44] = d.Ambient.SHBb;
                rows[45] = d.Ambient.SHC;
                rows[46] = d.Color;
                if (locals != null) Array.Copy(locals, 0, rows, 48, locals.Length);
                bank.Bind(cmd);
            });
        }

        private static void SelectLight(Data data, UniversalLightData lights, Camera camera, bool automaticLighting)
        {
            var visible = lights.visibleLights;
            int selected = -1, other = -1, count = 0;
            Light? primary = null;
            Light? sun = RenderSettings.sun;
            int mask = camera.cullingMask;
            // Prefer URP's selection. On this game's unlit renderer it may be -1 even
            // with visible directionals. Resolve those by sun, intensity, stable cull order.
            for (int i = 0; i < visible.Length; ++i)
            {
                var entry = visible[i];
                if (entry.lightType != LightType.Directional) continue;
                var candidate = entry.light;
                if (candidate == null || (candidate.cullingMask & mask) == 0) continue;
                ++count;
                other = i;
                if (primary == null || i == lights.mainLightIndex || selected != lights.mainLightIndex &&
                    (candidate == sun || primary != sun && candidate.intensity > primary.intensity))
                {
                    other = selected;
                    primary = candidate;
                    selected = i;
                }
            }
            var ambient = RenderSettings.ambientProbe;
            if (automaticLighting && count == 2 && other >= 0 && lights.mainLightIndex < 0 &&
                !lights.supportsLightLayers && QualitySettings.pixelLightCount == 0 &&
                ambient.Equals(default(SphericalHarmonicsL2)) && primary != null && UniformRealtime(primary) &&
                visible[other].light is Light fill && UniformRealtime(fill))
            {
                // BiRP used one direct light and folded the other into SH. Exact ties have no
                // portable culling order. Use prefab order only for identical sibling lights.
                // A weaker directional also contributes to SH when both lights request
                // shadows. Only the selected light owns the reference shadow map.
                bool addFill = primary.shadows != LightShadows.None &&
                    (fill.shadows == LightShadows.None || primary.intensity > fill.intensity);
                if (!addFill && fill.shadows == LightShadows.None &&
                    primary.intensity == fill.intensity && primary.color.Equals(fill.color))
                {
                    var first = primary.transform;
                    var second = fill.transform;
                    addFill = first.parent != null && first.parent == second.parent && first != second;
                    if (addFill && first.GetSiblingIndex() < second.GetSiblingIndex())
                    {
                        (selected, other) = (other, selected);
                        (primary, fill) = (fill, primary);
                    }
                }
                if (addFill && fill.intensity > 0f)
                {
                    var entry = visible[other];
                    // The reference SH uses one copy of the linear color. AddDirectionalLight
                    // applies a factor of two, and this color already includes intensity.
                    ambient.AddDirectionalLight(-entry.localToWorldMatrix.GetColumn(2),
                        LegacyLightColor(fill, entry.finalColor), 0.5f);
                }
            }
            data.Direction = selected < 0 ? Vector4.zero : -visible[selected].localToWorldMatrix.GetColumn(2);
            data.Direction.w = 0;
            data.Color = selected < 0 ? Vector4.zero : (Vector4)LegacyLightColor(primary!, visible[selected].finalColor);
            data.Ambient = new SHCoefficients(ambient);
        }

        private static bool UniformRealtime(Light light) => light.cullingMask == -1 &&
            light.renderMode == LightRenderMode.Auto && !light.useColorTemperature &&
            light.cookie == null && light.bakingOutput.lightmapBakeType == LightmapBakeType.Realtime;
    }
}
