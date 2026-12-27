using System;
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
    private readonly bool _viewsRequired;
    private readonly StereoDirectionalLightingRequirement? _lighting;
    private DirectionPass? _open, _close;
    private PunctualPass? _punctual;
    private ConstantBank? _views, _light;
    internal bool UsesViews => _views != null;

    internal LegacySceneInputs(StereoBlitResult plan)
    {
        if (plan.OpaqueColorBindings.Length > 0)
            _color = new LegacySceneColor(plan.OpaqueColorBindings, plan.OpaqueTexelSizeBindings,
                (plan.RequiredInputs & StereoRenderingInputs.NativeTransparentDepth) != 0);
        _viewsRequired = (plan.RequiredInputs & StereoRenderingInputs.FullscreenCamera) != 0;
        _lighting = plan.DirectionalLighting;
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
                    _punctual = new PunctualPass(_lighting.PointShaders != 0, _lighting.SpotShaders != 0);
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
    }

    internal void Enqueue(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (!VivifyBlit.IsXrArray(renderingData.cameraData.xr, renderingData.cameraData.cameraTargetDescriptor)) return;
        _color?.Enqueue(renderer);
        if (_light == null) return;
        renderer.EnqueuePass(_open!);
        if (_punctual != null) renderer.EnqueuePass(_punctual);
        renderer.EnqueuePass(_close!);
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

        private sealed class Data
        {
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
            if (_publish) SelectLight(data, frame.Get<UniversalLightData>(), frame.Get<UniversalCameraData>().camera);
            builder.SetRenderFunc<Data>(static (d, ctx) =>
            {
                var bank = d.Bank;
                d.Bank = null;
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
                bank.Bind(cmd);
            });
        }

        private static void SelectLight(Data data, UniversalLightData lights, Camera camera)
        {
            var visible = lights.visibleLights;
            int selected = -1;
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
                if (primary == null || i == lights.mainLightIndex || selected != lights.mainLightIndex &&
                    (candidate == sun || primary != sun && candidate.intensity > primary.intensity))
                {
                    primary = candidate;
                    selected = i;
                }
            }
            data.Direction = selected < 0 ? Vector4.zero : -visible[selected].localToWorldMatrix.GetColumn(2);
            data.Direction.w = 0;
            data.Color = selected < 0 ? Vector4.zero : (Vector4)visible[selected].finalColor;
            data.Ambient = new SHCoefficients(RenderSettings.ambientProbe);
        }
    }
}
