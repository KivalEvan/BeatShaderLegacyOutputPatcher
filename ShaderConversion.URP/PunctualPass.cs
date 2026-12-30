using System;
using ShaderConversion;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.URP;

// Enqueue once on the live game camera, before other AfterRenderingOpaques consumers.
// The tagged passes must be additive, depth-read-only, and exclude custom cookies and shadows.
// Lists share the native camera cull and layer filters. Tagged shaders perform the
// range and cone attenuation, so a retained list can submit unaffected geometry.
internal sealed class PunctualPass : ScriptableRenderPass, IDisposable
{
    private const string Label = "Legacy punctual ForwardAdd";
    private const int RowCount = 48;
    private const int RowBytes = 16;
    private const int BankBytes = RowCount * RowBytes;
    private static readonly int BankId = Shader.PropertyToID(StereoDirectionalLightingRequirement.PunctualBuffer);
    private static readonly ShaderTagId PointTag = new(StereoDirectionalLightingRequirement.PointPass);
    private static readonly ShaderTagId SpotTag = new(StereoDirectionalLightingRequirement.SpotPass);

    internal int PointOwners, SpotOwners;
    internal bool Projected;
    private readonly Draw[] _draws;
    private readonly WeakReference<PunctualPass> _self;
    private readonly Vector4[] _rows = new Vector4[RowCount];
    private GraphicsBuffer? _bank;

    internal PunctualPass()
    {
        _self = new WeakReference<PunctualPass>(this);
        int capacity = UniversalRenderPipeline.maxVisibleAdditionalLights;
        _draws = new Draw[capacity];
        if (capacity > 0)
            _bank = new GraphicsBuffer(GraphicsBuffer.Target.Constant, RowCount, RowBytes);
        renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
    }

    private struct Draw
    {
        internal RendererListHandle List;
        internal bool IsSpot;
        internal int LayerMask;
        internal uint RenderingLayers;
        internal Vector4 Position, Attenuation, Color;
        internal Matrix4x4 WorldToLight;
    }

    private sealed class PassData
    {
        internal WeakReference<PunctualPass>? Owner;
        internal TextureHandle Color, Depth;
        internal Rect BackBufferViewport;
        internal bool IsBackBuffer;
        internal int DrawCount;
    }

    public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
    {
        if (_bank == null)
            return;

        var state = frame.GetOrCreate<StereoSceneLighting.Publication>();
        if (!state.Published || state.Punctual) return;
        state.Punctual = true;
        var cameraData = frame.Get<UniversalCameraData>();
        var camera = cameraData.camera;
        var xr = cameraData.xr;
        if (camera == null || camera.cameraType != CameraType.Game ||
            xr == null || !xr.enabled || !xr.singlePassEnabled || xr.viewCount != 2)
            return;

        var resources = frame.Get<UniversalResourceData>();
        var color = resources.activeColorTexture;
        var depth = resources.activeDepthTexture;
        if (!color.IsValid() || !depth.IsValid())
            return;

        var lighting = frame.Get<UniversalLightData>();
        var rendering = frame.Get<UniversalRenderingData>();
        var shadows = resources.additionalShadowsTexture;
        bool renderShadows = frame.Get<UniversalShadowData>().supportsAdditionalLightShadows &&
            shadows.IsValid() && shadows != graph.defaultResources.defaultShadowTexture;
        var culling = xr.cullingParams;
        Span<Vector4> planes = stackalloc Vector4[culling.cullingPlaneCount];
        for (int index = 0; index < planes.Length; index++)
        {
            var plane = culling.GetCullingPlane(index);
            var normal = plane.normal;
            float length = normal.magnitude;
            planes[index] = length > 0f ? new Vector4(normal.x, normal.y, normal.z, plane.distance) / length : default;
        }

        int mask = camera.cullingMask & state.OpaqueLayers(cameraData.renderer);
        if (mask == 0) return;
        int drawCount = SelectLights(lighting, rendering.cullResults, planes, mask, renderShadows, state);
        if (drawCount == 0)
            return;

        using var builder = graph.AddUnsafePass<PassData>(Label, out var passData);
        builder.UseTexture(color, AccessFlags.ReadWrite);
        builder.UseTexture(depth, AccessFlags.Read);
        builder.AllowGlobalStateModification(true);
        // A RendererListHandle is single-use, including when several lights have the
        // same filters. Reuse drawing settings, never the graph's submission handle.
        DrawingSettings pointSettings = default, spotSettings = default;
        bool pointReady = false, spotReady = false;
        for (int index = 0; index < drawCount; index++)
        {
            ref Draw draw = ref _draws[index];
            ref var settings = ref (draw.IsSpot ? ref spotSettings : ref pointSettings);
            ref var ready = ref (draw.IsSpot ? ref spotReady : ref pointReady);
            if (!ready)
            {
                settings = RenderingUtils.CreateDrawingSettings(draw.IsSpot ? SpotTag : PointTag,
                    rendering, cameraData, lighting, cameraData.defaultOpaqueSortFlags);
                ready = true;
            }
            var filter = new FilteringSettings(RenderQueueRange.opaque, draw.LayerMask, draw.RenderingLayers);
            draw.List = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
            builder.UseRendererList(in draw.List);
        }

        // URP records and executes each camera graph before recording the next camera.
        // The weak reference keeps pooled data from retaining the map after a graph abort.
        passData.Owner = _self;
        passData.Color = color;
        passData.Depth = depth;
        passData.DrawCount = drawCount;
        passData.IsBackBuffer = resources.isActiveTargetBackBuffer;
        passData.BackBufferViewport = passData.IsBackBuffer ? xr.GetViewport() : default;
        builder.SetRenderFunc<PassData>(static (data, context) => Execute(data, context));
    }

    private int SelectLights(UniversalLightData lighting, CullingResults culling, ReadOnlySpan<Vector4> planes,
        int cameraMask, bool renderShadows, StereoSceneLighting.Publication requests)
    {
        var visible = lighting.visibleLights;
        uint definedRenderingLayers = lighting.supportsLightLayers
            ? RenderingLayerMask.GetDefinedRenderingLayersCombinedMaskValue()
            : uint.MaxValue;
        int count = 0;
        for (int index = 0; index < visible.Length; index++)
        {
            var entry = visible[index];
            bool isSpot = entry.lightType == LightType.Spot;
            if (isSpot ? !requests.Spots : entry.lightType != LightType.Point || !requests.Points)
                continue;

            // Use the same world-space stereo cull planes as URP. A spot's range sphere
            // encloses its lit cone. Keep a padding band around frustum boundaries.
            var position = entry.localToWorldMatrix.GetColumn(3);
            position.w = 1f;
            float range = entry.range;
            if (!(range > 0f) || float.IsInfinity(range) ||
                !(entry.finalColor.maxColorComponent > 0f))
                continue;

            // URP 17.3 clamps the squared range to at least 0.0001.
            if (OutsideCull(planes, position, Mathf.Max(range, 0.01f)))
                continue;

            var light = entry.light;
            if (light == null)
                continue;

            int mask = light.cullingMask & cameraMask;
            if (mask == 0)
                continue;

            uint renderingLayers = uint.MaxValue;
            if (lighting.supportsLightLayers)
            {
                renderingLayers = light.TryGetComponent<UniversalAdditionalLightData>(out var extra)
                    ? extra.renderingLayers
                    : RenderingLayerMask.defaultRenderingLayerMask;
                renderingLayers &= definedRenderingLayers;
                if (renderingLayers == 0)
                    continue;
            }

            if (light.cookie != null)
                continue;

            bool castsShadows = light.shadows != LightShadows.None && light.shadowStrength > 0f;
            if (castsShadows && renderShadows && culling.GetShadowCasterBounds(index, out _))
                continue;

            // Keep URP's native light order and budget, even on an unlit renderer.
            if (count == _draws.Length)
                continue;

            // Use URP's own small-range and narrow-cone policy, including UUM-104997.
            UniversalRenderPipeline.GetLightAttenuationAndSpotDirection(entry.lightType, range,
                entry.localToWorldMatrix, entry.spotAngle, isSpot ? light.innerSpotAngle : (float?)null,
                out var attenuation, out _);
            if (!(attenuation.x > 0f)) continue;

            // Rotation supplies the actual +Z light axis without importing scale or
            // shear from parent transforms. Use the position captured by the cull.
            Matrix4x4 worldToLight = Matrix4x4.Rotate(Quaternion.Inverse(light.transform.rotation));
            Vector3 translation = worldToLight.MultiplyVector(-(Vector3)position);
            worldToLight.SetColumn(3, new Vector4(translation.x, translation.y, translation.z, 1f));
            if (isSpot && Projected)
            {
                // Keep XYZ in world units for radial attenuation. The original shader
                // projects XY / W + 0.5 onto its stock texture, with a positive Z gate.
                float scale = 2f * Mathf.Tan(entry.spotAngle * Mathf.Deg2Rad * 0.5f);
                if (!(scale > 0f) || float.IsInfinity(scale)) continue;
                worldToLight.SetRow(3, worldToLight.GetRow(2) * scale);
            }
            _draws[count++] = new Draw
            {
                IsSpot = isSpot,
                LayerMask = mask,
                RenderingLayers = renderingLayers,
                Position = position,
                WorldToLight = worldToLight,
                Attenuation = new Vector4(attenuation.x, attenuation.z, attenuation.w, 0f),
                Color = StereoSceneLighting.LegacyLightColor(light, entry.finalColor),
            };
        }

        return count;
    }

    private static bool OutsideCull(ReadOnlySpan<Vector4> planes, Vector4 position, float range)
    {
        float paddedRange = range + Mathf.Max(0.001f, range * 0.0001f);
        foreach (var plane in planes)
        {
            if (Vector4.Dot(plane, position) < -paddedRange)
                return true;
        }

        return false;
    }

    private static void Execute(PassData data, UnsafeGraphContext context)
    {
        var ownerReference = data.Owner;
        data.Owner = null;
        if (ownerReference == null || !ownerReference.TryGetTarget(out var owner))
            return;
        var bank = owner._bank;
        if (bank == null)
            return;

        var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
        var rows = owner._rows;

        try
        {
            // Unsafe permits ordered constant-buffer uploads. CoreUtils binds the entire
            // array and takes the RTHandle viewport. URP sets the XR state around this pass.
            CoreUtils.SetRenderTarget(cmd, (RTHandle)data.Color, (RTHandle)data.Depth, depthSlice: -1);
            if (data.IsBackBuffer)
                cmd.SetViewport(data.BackBufferViewport);

            for (int index = 0; index < data.DrawCount; index++)
            {
                ref Draw draw = ref owner._draws[index];
                rows[0] = draw.Position;
                for (int column = 0; column < 4; column++)
                    rows[39 + column] = draw.WorldToLight.GetColumn(column);
                rows[43] = draw.Attenuation;
                rows[46] = draw.Color;
                cmd.SetBufferData(bank, rows);
                cmd.SetGlobalConstantBuffer(bank, BankId, 0, BankBytes);
                cmd.DrawRendererList(draw.List);
            }
        }
        finally
        {
            cmd.SetGlobalConstantBuffer((GraphicsBuffer)null!, BankId, 0, 0);
            Array.Clear(owner._draws, 0, data.DrawCount);
        }
    }

    public void Dispose()
    {
        var bank = _bank;
        _bank = null;
        bank?.Dispose();
    }
}
