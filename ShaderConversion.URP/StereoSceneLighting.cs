using System;
using System.Collections.Generic;
using ShaderConversion;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.URP;

/// <summary>One custom asset's lease on the light inputs requested by converted programs.</summary>
/// <remarks>Use on the Unity thread. The host selects cameras, handles any other requirements
/// and disposes the lease after the last camera using this asset. The plan's bundle is not retained.</remarks>
internal sealed partial class StereoSceneLighting : IDisposable
{
    private static Producer? _active;
    private Producer? _producer;
    private readonly StereoDirectionalLightingRequirement _lighting;
    private readonly bool? _automaticLighting;
    private readonly bool _projectedSpot;
    private readonly RequestPass _request;

    private StereoSceneLighting(StereoDirectionalLightingRequirement lighting, bool projectedSpot,
        bool? automaticLighting, bool stableLayers)
    {
        _request = new RequestPass(this);
        _lighting = lighting;
        _automaticLighting = automaticLighting;
        _projectedSpot = projectedSpot;
        _stableLayers = stableLayers;
    }

    /// <summary>Returns null when the prepared asset has no directional bank. No GPU work occurs here.</summary>
    public static StereoSceneLighting? Prepare(StereoBlitResult plan, bool? automaticLighting, bool stableLayers)
    {
        if (plan == null) throw new ArgumentNullException(nameof(plan));
        if (plan.DirectionalLighting is not { } light) return null;
        if (light.BillboardVertexLightingShaders != 0 || light.SharedFragmentLightShaders != 0)
            throw new NotSupportedException("This lighting bank does not supply a fixed set of four shared local lights.");
        var lease = new StereoSceneLighting(light, (plan.RequiredInputs & StereoRenderingInputs.ProjectedSpotCookie) != 0,
            automaticLighting, stableLayers);
        _active?.Check(lease);
        return lease;
    }

    /// <summary>Reserve GPU resources before rendering. Conflicting requests leave the first owner intact.</summary>
    public void Activate()
    {
        if (_producer != null) return;
        var producer = _active;
        if (producer == null)
        {
            producer = new Producer(this);
            try { producer.Add(this); }
            catch { producer.Bank.Dispose(); throw; }
            _active = producer;
        }
        else producer.Add(this);
        _producer = producer;
    }

    /// <summary>Call from the host's renderer feature for a supported camera. Disable only the additive draws for secondary views.</summary>
    public void Enqueue(ScriptableRenderer renderer, bool includePunctual)
    {
        var source = _producer;
        if (source == null) return;
        if (source.Owners.Count > 1) renderer.EnqueuePass(_request);
        renderer.EnqueuePass(source.Open);
        if (includePunctual && (_lighting.PointShaders != 0 || _lighting.SpotShaders != 0))
            renderer.EnqueuePass(source.Punctual!);
        renderer.EnqueuePass(source.Close);
    }

    /// <summary>Release this asset's bindings. Other owners keep their bank.</summary>
    public void Dispose()
    {
        ReleaseLayeredLighting();
        var source = _producer;
        _producer = null;
        if (source == null || !source.Remove(this)) return;
        _active = null;
        source.Bank.Dispose();
    }

    // A second mod may opt out of this camera. Merge only owners that
    // enqueued here, before any of their open passes. This records no GPU work.
    private sealed class RequestPass : ScriptableRenderPass
    {
        private readonly StereoSceneLighting _request;
        internal RequestPass(StereoSceneLighting request)
        {
            _request = request;
            renderPassEvent = RenderPassEvent.BeforeRenderingPrePasses - 1;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame) =>
            frame.GetOrCreate<Publication>().Include(frame, _request);
    }

    // Multiple independent features can enqueue the same input. URP resets this container
    // for every camera render, including a second render of the same camera in one frame.
    internal sealed class Publication : ContextItem
    {
        internal bool Published, Punctual, Retired, Points, Spots, Automatic;

        internal void Include(ContextContainer frame, StereoSceneLighting request)
        {
            Points |= request._lighting.PointShaders != 0;
            Spots |= request._lighting.SpotShaders != 0;
            Automatic |= request._automaticLighting == true;
            if (request._layered is { HasBindings: true } layers)
                frame.GetOrCreate<LayeredLighting.View>().Include(layers);
        }

        // The context belongs to one renderer. A layer-mask edit marks the renderer
        // data dirty and URP creates a new renderer and context for it.
        private int? _opaqueLayers;

        internal int OpaqueLayers(ScriptableRenderer renderer)
        {
            if (_opaqueLayers.HasValue) return _opaqueLayers.Value;
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp) return 0;
            var renderers = urp.renderers;
            var data = urp.rendererDataList;
            for (int i = 0; i < renderers.Length && i < data.Length; ++i)
                if (ReferenceEquals(renderer, renderers[i]) && data[i] is UniversalRendererData matched)
                {
                    int mask = matched.opaqueLayerMask;
                    _opaqueLayers = mask;
                    return mask;
                }
            return 0;
        }

        public override void Reset() => Published = Punctual = Retired = Points = Spots = Automatic = false;
    }

    private sealed class Producer
    {
        internal readonly ConstantBank Bank;
        internal readonly DirectionPass Open, Close;
        internal PunctualPass? Punctual;
        internal readonly bool Indexed;
        internal readonly List<StereoSceneLighting> Owners = new();
        private readonly string _name;
        private readonly int _bytes;

        internal Producer(StereoSceneLighting request)
        {
            var light = request._lighting;
            _name = light.BindingName;
            _bytes = light.ByteSize;
            Indexed = light.PerObjectLightShaders != 0;
            Open = new DirectionPass(this, true);
            Close = new DirectionPass(this, false);
            Bank = new ConstantBank(_name, _bytes);
        }

        internal void Check(StereoSceneLighting request)
        {
            var light = request._lighting;
            if (light.BindingName != _name || light.ByteSize != _bytes ||
                Indexed != (light.PerObjectLightShaders != 0) ||
                (light.SpotShaders != 0 && Punctual != null && Punctual.SpotOwners != 0 &&
                 Punctual.Projected != request._projectedSpot))
                throw new InvalidOperationException("Conflicting requirements for the active legacy lighting bank.");
            if (request._automaticLighting is bool mode)
                foreach (var owner in Owners)
                    if (owner._automaticLighting is bool policy && mode != policy)
                        throw new InvalidOperationException("Conflicting ambient lighting policies.");
        }

        internal void Add(StereoSceneLighting request)
        {
            Check(request);
            var light = request._lighting;
            if (light.PointShaders != 0 || light.SpotShaders != 0)
            {
                Punctual ??= new PunctualPass();
                if (light.PointShaders != 0) ++Punctual.PointOwners;
                if (light.SpotShaders != 0)
                {
                    Punctual.Projected = request._projectedSpot;
                    ++Punctual.SpotOwners;
                }
            }
            Owners.Add(request);
        }

        internal bool Remove(StereoSceneLighting request)
        {
            if (Punctual != null)
            {
                if (request._lighting.PointShaders != 0) --Punctual.PointOwners;
                if (request._lighting.SpotShaders != 0) --Punctual.SpotOwners;
                if (Punctual.PointOwners == 0 && Punctual.SpotOwners == 0)
                {
                    Punctual.Dispose();
                    Punctual = null;
                }
            }
            Owners.Remove(request);
            return Owners.Count == 0;
        }
    }

    // Shadow capability alone can stay enabled even when both light modes are off.
    // The render graph checks the effective shadow state for the current view.
    public static bool SupportsLocalIndices =>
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

    private sealed class DirectionPass : ScriptableRenderPass
    {
        private readonly Producer _owner;
        private readonly bool _publish;

        internal DirectionPass(Producer owner, bool publish)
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
            internal DirectionalSample Light;
            internal LayeredLighting.View? Layers;
            internal bool Collect;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var state = frame.GetOrCreate<Publication>();
            if (_publish ? state.Published : !state.Published || state.Retired) return;
            if (_publish)
            {
                if (_owner.Owners.Count == 1) state.Include(frame, _owner.Owners[0]);
                state.Published = true;
            }
            else state.Retired = true;
            using var builder = graph.AddUnsafePass<Data>(_publish ? "Legacy directional light" : "Retire legacy light", out var data);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            // Do not pick up a replacement bank if ownership changes before execution.
            data.Bank = _owner.Bank;
            data.Publish = _publish;
            data.Locals = null;
            data.Layers = frame.Contains<LayeredLighting.View>() ? frame.Get<LayeredLighting.View>() : null;
            if (_publish)
            {
                var lights = frame.Get<UniversalLightData>();
                var camera = frame.Get<UniversalCameraData>().camera;
                int mask = camera.cullingMask;
                data.Collect = data.Layers?.Begin(lights, camera, mask) == true;
                SelectLight(data, lights, mask, state.Automatic);
                if (_owner.Indexed)
                {
                    var locals = frame.GetOrCreate<LocalLights>();
                    locals.Prepare(frame, lights);
                    data.Locals = locals.Rows;
                }
            }
            else if (_owner.Indexed)
                frame.Get<LocalLights>().Restore(frame);
            builder.SetRenderFunc<Data>(static (d, ctx) =>
            {
                var bank = d.Bank;
                d.Bank = null;
                var locals = d.Locals;
                d.Locals = null;
                var layers = d.Layers;
                d.Layers = null;
                if (bank == null || bank.Released) return;
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                if (!d.Publish)
                {
                    layers?.Upload(cmd, null);
                    bank.Unbind(cmd);
                    return;
                }
                var rows = bank.Rows;
                d.Light.Write(rows);
                if (locals != null) Array.Copy(locals, 0, rows, 48, locals.Length);
                bank.Bind(cmd);
                layers?.Upload(cmd, rows);
            });
        }

        private static void SelectLight(Data data, UniversalLightData lights, int mask, bool automaticLighting)
        {
            var visible = lights.visibleLights;
            int selected = -1, other = -1, count = 0;
            Light? primary = null;
            Light? sun = RenderSettings.sun;
            // Prefer URP's selection. On this game's unlit renderer it may be -1 even
            // with visible directionals. Resolve those by sun, intensity, stable cull order.
            for (int i = 0; i < visible.Length; ++i)
            {
                var entry = visible[i];
                if (entry.lightType != LightType.Directional) continue;
                var candidate = entry.light;
                if (candidate == null) continue;
                int lightMask = candidate.cullingMask;
                if ((lightMask & mask) == 0) continue;
                if (data.Collect) data.Layers!.Observe(lightMask, i);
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
            if (data.Collect && ambient.Equals(default(SphericalHarmonicsL2)))
                data.Layers!.Resolve(lights);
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
            data.Light.Direction = selected < 0 ? Vector4.zero : -visible[selected].localToWorldMatrix.GetColumn(2);
            data.Light.Direction.w = 0;
            data.Light.Color = selected < 0 ? Vector4.zero : (Vector4)LegacyLightColor(primary!, visible[selected].finalColor);
            data.Light.Ambient = new SHCoefficients(ambient);
        }

        private static bool UniformRealtime(Light light) => light.cullingMask == -1 &&
            light.renderMode == LightRenderMode.Auto && !light.useColorTemperature &&
            light.cookie == null && light.bakingOutput.lightmapBakeType == LightmapBakeType.Realtime;
    }
}
