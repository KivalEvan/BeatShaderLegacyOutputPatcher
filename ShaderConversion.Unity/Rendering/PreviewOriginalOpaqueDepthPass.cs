using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoShaderRendererFeature
    {
        private OriginalOpaqueDepthPass originalOpaqueDepthPass;
        private sealed class OriginalOpaqueDepthPass : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private sealed class Data { internal Snapshot Snapshot; }
            private readonly struct Snapshot
            {
                internal readonly PreviewMonoShaderRuntime Runtime;
                internal readonly UniversalCameraData Camera;
                internal readonly PreviewOriginalOpaqueDepthAttachment Depth;
                internal readonly PreviewOriginalOpaqueDepthRegistration Draw;
                internal readonly PreviewOriginalOpaqueDepthSemanticSelection.Frame Selection;
                internal readonly long Generation;
                internal readonly int Frame;

                internal Snapshot(PreviewMonoShaderRuntime runtime, UniversalCameraData camera, PreviewOriginalOpaqueDepthAttachment depth,
                    PreviewOriginalOpaqueDepthRegistration draw, PreviewOriginalOpaqueDepthSemanticSelection.Frame selection, long generation, int frame)
                {
                    Runtime = runtime; Camera = camera; Depth = depth; Draw = draw; Selection = selection;
                    Generation = generation; Frame = frame;
                }
            }
            internal OriginalOpaqueDepthPass(PreviewMonoShaderRendererFeature feature)
            { this.feature = feature; PreviewOriginalOpaqueDepthAttachment.ConfigureOwnedPass(this); }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner; var draw = runtime?.OriginalOpaqueDepthDraw;
                if (draw == null) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>(); long generation = runtime.Generation;
                    if (!runtime.Authorize(camera.camera, camera.renderer, generation))
                        throw new NotSupportedException("Original depth recording lost its actual current-camera runtime owner.");
                    var attachment = PreviewOriginalOpaqueDepthAttachment.Capture(graph, frameData, this, runtime.TargetCamera);
                    int frame = Time.frameCount;
                    var selection = PreviewOriginalOpaqueDepthSemanticSelection.Capture(graph, camera,
                        frameData.Get<UniversalLightData>(), frameData.Get<UniversalShadowData>(), frameData.Get<UniversalResourceData>(),
                        this, attachment, draw);
                    var snapshot = new Snapshot(runtime, camera, attachment, draw, selection, generation, frame);
                    runtime.RecordCurrentForwardDepth(draw, selection);
                    using var bufferLease = ListPool<BufferHandle>.Get(out var buffers);
                    draw.Inputs.ImportBuffers(graph, buffers);
                    using (var builder = graph.AddUnsafePass<Data>("Controlled original-VS opaque depth inputs", out var data))
                    {
                        data.Snapshot = snapshot;
                        builder.UseTexture(attachment.FrameOwnedDepth, AccessFlags.Read);
                        foreach (var buffer in buffers) builder.UseBuffer(buffer, AccessFlags.Write);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) => Upload(d.Snapshot, context));
                    }
                    using (var builder = graph.AddRasterRenderPass<Data>("Controlled original-VS camera depth", out var data))
                    {
                        data.Snapshot = snapshot;
                        foreach (var buffer in buffers) builder.UseBuffer(buffer, AccessFlags.Read);
                        attachment.Attach(builder);
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, RasterGraphContext context) => Submit(d.Snapshot, context));
                    }
                }
                catch (Exception error) { runtime.Failed(error); throw; }
                finally { runtime.ExitCallback(); }
            }
            private static void Validate(in Snapshot data)
            {
                if (data.Frame != Time.frameCount || !data.Runtime.Authorize(data.Camera.camera, data.Camera.renderer, data.Generation))
                    throw new NotSupportedException("Original depth execution lost its exact frame, renderer, lease or generation.");
                if (!ReferenceEquals(data.Selection.DepthAttachment, data.Depth))
                    throw new NotSupportedException("Original depth lost the exact collector/depth attachment association.");
                data.Selection.Validate(data.Draw.Source, data.Draw.Inputs.PrivateMaterial, data.Camera);
            }
            private static void Upload(in Snapshot data, UnsafeGraphContext context)
            {
                data.Runtime.EnterCallback();
                try
                {
                    Validate(data); bool flipped = data.Depth.ValidateExecution(context);
                    data.Selection.ValidateAtlasAllocation();
                    data.Draw.Inputs.Upload(context.cmd, data.Camera, flipped, data.Selection);
                }
                catch (Exception error) { data.Runtime.Failed(error); throw; }
                finally { data.Runtime.ExitCallback(); }
            }
            private static void Submit(in Snapshot data, RasterGraphContext context)
            {
                data.Runtime.EnterCallback();
                try
                {
                    Validate(data); bool flipped = data.Depth.ValidateExecution(context);
                    context.cmd.SetViewport(data.Depth.FullViewport); context.cmd.DisableScissorRect();
                    data.Selection.ValidateAtlasAllocation();
                    data.Draw.Inputs.Submit(context.cmd, data.Camera, flipped, data.Selection);
                }
                catch (Exception error) { data.Runtime.Failed(error); throw; }
                finally { data.Runtime.ExitCallback(); }
            }
        }
    }
}
