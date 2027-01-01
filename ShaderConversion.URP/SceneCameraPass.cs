using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.URP;

public sealed partial class StereoSceneInputs
{
    // The scene bank contains only camera fields. Leave placement to the live vertex
    // shader, even when the host draws a quad with temporary view/projection matrices.
    private sealed class SceneCameraPass : ScriptableRenderPass
    {
        private static readonly SceneCameraPass Open = new(true), Close = new(false);
        private static ConstantBank? _bank;
        private static int _owners;
        private readonly bool _publish;

        private SceneCameraPass(bool publish)
        {
            _publish = publish;
            renderPassEvent = publish ? RenderPassEvent.BeforeRendering : RenderPassEvent.AfterRendering + 1;
        }

        internal static void Acquire()
        {
            _bank ??= new ConstantBank(StereoBlitResult.SceneCameraBuffer, 1088);
            ++_owners;
        }

        internal static void Release()
        {
            if (--_owners != 0) return;
            _bank!.Dispose();
            _bank = null;
        }

        internal static void Enqueue(ScriptableRenderer renderer)
        {
            renderer.EnqueuePass(Open);
            renderer.EnqueuePass(Close);
        }

        private sealed class Data
        {
            internal ConstantBank? Bank;
            internal bool Publish;
            internal Matrix4x4 View0, Projection0, View1, Projection1;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var once = frame.GetOrCreate<ScenePasses>();
            if (_publish ? once.CameraOpen : once.CameraClose) return;
            if (_publish) once.CameraOpen = true;
            else once.CameraClose = true;
            using var builder = graph.AddUnsafePass<Data>(_publish ? "Legacy scene camera" : "Retire scene camera", out var data);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            data.Bank = _bank;
            data.Publish = _publish;
            if (_publish)
            {
                var camera = frame.Get<UniversalCameraData>();
                data.View0 = camera.GetViewMatrix(0);
                data.Projection0 = camera.GetProjectionMatrix(0);
                data.View1 = camera.GetViewMatrix(1);
                data.Projection1 = camera.GetProjectionMatrix(1);
            }
            builder.SetRenderFunc<Data>(static (d, ctx) =>
            {
                var bank = d.Bank;
                d.Bank = null;
                if (bank == null || bank.Released) return;
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                if (d.Publish)
                {
                    SetView(bank.Rows, 0, d.View0, d.Projection0);
                    SetView(bank.Rows, 1, d.View1, d.Projection1);
                    bank.Bind(cmd);
                }
                else bank.Unbind(cmd);
            });
        }
    }
}
