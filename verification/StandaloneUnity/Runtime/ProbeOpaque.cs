#if UNITY_6000_0_OR_NEWER
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

// Optional probe-camera inputs for converted shaders.
public sealed class ProbeOpaque : ScriptableRendererFeature
{
    const string AfterOpaqueCopy = "BSLOPAfterOpaqueCopy";
    static readonly int LightBankId = Shader.PropertyToID("BSLOP_DirectionalLighting");
    static Camera owner;
    static int[] ids;
    static RTHandle snapshot;
    static RenderObjectsPass afterCopy;
    static GraphicsBuffer lightBuffer;
    static BindLightBank publishLight, retireLight;
    Copy pass;

    internal static void Begin(Camera camera, string[] aliases, int layers, DirectionalBank light)
    {
        owner = camera;
        if (aliases.Length != 0) ids = Array.ConvertAll(aliases, Shader.PropertyToID);
        if (layers != 0)
        {
            if (ids == null) throw new ArgumentException("Opaque readers need a scene color alias");
            afterCopy = new RenderObjectsPass("Probe opaque scene color readers", RenderPassEvent.BeforeRenderingTransparents,
                new[] { AfterOpaqueCopy }, RenderQueueType.Opaque, layers, new RenderObjects.CustomCameraSettings());
        }
        if (light == null) return;

        const int RowBytes = 16;
        if (light.byteSize != 768 && light.byteSize != 1280) throw new ArgumentException("Unexpected light bank extent");
        var rows = new Vector4[light.byteSize / RowBytes];
        rows[0] = -(Quaternion.Euler(light.euler) * Vector3.forward);
        rows[46] = (Color.white * light.intensity).linear;
        // Indexed variants expect neutral attenuation and zero color for empty local slots.
        if (rows.Length == 80)
            for (int i = 48; i < 64; ++i) rows[i].w = 1f;
        lightBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, rows.Length, RowBytes);
        lightBuffer.SetData(rows);
        publishLight = new BindLightBank(lightBuffer, light.byteSize);
        retireLight = new BindLightBank(null, 0);
    }

    internal static RenderTexture Result
    {
        get
        {
            if (snapshot == null) throw new InvalidOperationException("No opaque image produced");
            return snapshot.rt;
        }
    }

    internal static void End()
    {
        if (ids != null)
            foreach (int id in ids) Shader.SetGlobalTexture(id, null);
        ids = null;
        owner = null;
        afterCopy = null;
        snapshot?.Release();
        snapshot = null;
        if (lightBuffer != null)
        {
            Shader.SetGlobalConstantBuffer(LightBankId, (GraphicsBuffer)null, 0, 0);
            lightBuffer.Dispose();
            lightBuffer = null;
        }
        publishLight = retireLight = null;
    }

    public override void Create() { pass = new Copy(); }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (!owner || renderingData.cameraData.camera != owner) return;
        if (publishLight != null) renderer.EnqueuePass(publishLight);
        if (ids != null) renderer.EnqueuePass(pass);
        // Stable order at BeforeRenderingTransparents publishes the alias before its readers.
        if (afterCopy != null) renderer.EnqueuePass(afterCopy);
        if (retireLight != null) renderer.EnqueuePass(retireLight);
    }

    sealed class BindLightBank : ScriptableRenderPass
    {
        readonly GraphicsBuffer buffer;
        readonly int bytes;

        public BindLightBank(GraphicsBuffer buffer, int bytes)
        {
            this.buffer = buffer;
            this.bytes = bytes;
            renderPassEvent = buffer == null ? RenderPassEvent.AfterRendering + 1 : RenderPassEvent.BeforeRenderingPrePasses;
        }

        sealed class Data
        {
            public GraphicsBuffer buffer;
            public int bytes;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer context)
        {
            using var builder = graph.AddUnsafePass<Data>(buffer == null ? "Retire probe light bank" : "Probe directional light bank", out var data);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            data.buffer = buffer;
            data.bytes = bytes;
            builder.SetRenderFunc<Data>(static (d, ctx) => CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd)
                .SetGlobalConstantBuffer(d.buffer, LightBankId, 0, d.bytes));
        }
    }

    sealed class Copy : ScriptableRenderPass
    {
        public Copy()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Color);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer context)
        {
            var resources = context.Get<UniversalResourceData>();
            var source = resources.cameraOpaqueTexture;
            if (!source.IsValid() || source.Equals(resources.activeColorTexture))
                throw new InvalidOperationException("No distinct URP opaque image");
            var info = graph.GetRenderTargetInfo(source);
            var dimension = graph.GetTextureDesc(source).dimension;
            if (info.msaaSamples != 1 || info.volumeDepth != (owner.stereoEnabled ? 2 : 1))
                throw new InvalidOperationException("Unexpected opaque image layout");
            if (snapshot == null)
            {
                snapshot = RTHandles.Alloc(info.width, info.height, slices: info.volumeDepth,
                    colorFormat: info.format, dimension: dimension, filterMode: FilterMode.Bilinear,
                    name: "Probe opaque input");
            }
            var copy = graph.ImportTexture(snapshot);
            using var builder = graph.AddCopyPass(source, copy, "Probe opaque input", returnBuilder: true);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            foreach (int id in ids) builder.SetGlobalTextureAfterPass(copy, id);
        }
    }
}
#endif
