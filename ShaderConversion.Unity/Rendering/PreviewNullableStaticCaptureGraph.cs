using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoShaderRendererFeature
    {
        private NullableCaptureUpper nullableCaptureUpper;
        private sealed class NullableCaptureFrame : ContextItem
        {
            internal int Frame, CameraId, Width, Height;
            internal long Generation;
            internal TextureHandle Color, Capture;
            internal PreviewNativeRoleTexture Resource;
            internal List<PreviewMonoShaderRegistration.Draw> Draws;
            internal PreviewNativeStockCapturePartition.Queries Queries;
            internal PreviewCameraCapturePlan Plan;
            internal NamedCaptureReflectionPrefix ReflectionPrefix;
            internal bool InputsReady, Populated, Copied;

            public override void Reset()
            {
                Frame = -1; CameraId = Width = Height = 0; Generation = 0;
                Color = Capture = default; Queries = default;
                Resource = null; Draws = null; Plan = null; ReflectionPrefix = null;
                InputsReady = Populated = Copied = false;
            }

            internal void Validate(PreviewMonoShaderRuntime runtime, UniversalCameraData camera)
            {
                if (Frame != Time.frameCount || CameraId != camera.camera.GetInstanceID() || Generation != runtime.Generation
                    || runtime.NullableStockCapturePlan != Plan || Resource?.Handle?.rt == null)
                    throw new NotSupportedException("Nullable stock capture lost its exact frame, camera, generation or persistent texture owner.");
                runtime.ValidateNullableCaptureFrameOwners();
                runtime.NullableStockCapturePartition.ValidatePreparedLayerQueueSorting(camera);
                ReflectionPrefix?.ValidateFrame(runtime, camera, Color);
                Resource.ValidateAllocation();
            }
        }
        private static NullableCaptureFrame PrepareNullableCaptureFrame(PreviewMonoShaderRuntime runtime, RenderGraph graph,
            ContextContainer frameData, UniversalCameraData camera, TextureHandle color, List<PreviewMonoShaderRegistration.Draw> draws)
        {
            var captures = frameData.GetOrCreate<CaptureFrameData>();
            if (captures.Nullable != null) throw new NotSupportedException("The nullable native capture frame was prepared twice.");
            runtime.ValidateNullableCaptureFrameOwners();
            var reflectionPrefix = captures.ReflectionPrefix;
            if (runtime.HasNullableReflectionCaptureCohort && reflectionPrefix == null)
                throw new NotSupportedException("The named stock capture has no recorded current opaque reflection prefix.");
            reflectionPrefix?.ValidateFrame(runtime, camera, color);
            var plan = runtime.NullableStockCapturePlan; var key = new NativeRoleKey(plan);
            if (captures.Targets.ContainsKey(key)) throw new NotSupportedException("The named capture already belongs to another current-camera producer.");
            var info = graph.GetRenderTargetInfo(color); var descriptor = graph.GetTextureDesc(color);
            bool stereo = camera.xr.enabled, array = plan.TextureDimension == 5;
            if (frameData.Get<UniversalResourceData>().isActiveTargetBackBuffer || descriptor.bindTextureMS || info.msaaSamples != 1
                || descriptor.useDynamicScale || descriptor.useDynamicScaleExplicit || camera.camera.allowDynamicResolution
                || camera.cameraTargetDescriptor.useDynamicScale || !stereo && !camera.isDefaultViewport
                || plan.RequiresPairedCamera && !stereo || array && !stereo)
                throw new NotSupportedException("Nullable capture needs its actual resolved fixed-size full camera attachment and required eye layout.");
            if (stereo) Pass.ValidateEyeViewports(camera, info.width, info.height);
            descriptor.name = plan.NullableLabel;
            descriptor.sizeMode = TextureSizeMode.Explicit; descriptor.width = info.width * (stereo && !array ? 2 : 1); descriptor.height = info.height;
            descriptor.dimension = array ? TextureDimension.Tex2DArray : TextureDimension.Tex2D; descriptor.slices = array ? 2 : 1;
            descriptor.msaaSamples = MSAASamples.None; descriptor.bindTextureMS = false;
            descriptor.useDynamicScale = false; descriptor.useDynamicScaleExplicit = false;
            descriptor.clearBuffer = false; descriptor.useMipMap = false; descriptor.autoGenerateMips = false; descriptor.enableRandomWrite = false;
            descriptor.filterMode = FilterMode.Bilinear; descriptor.wrapMode = TextureWrapMode.Clamp;
            using var userLease = ListPool<PreviewMonoBindings>.Get(out var users);
            runtime.CollectNullableStockCaptureUsers(users);
            var resource = runtime.AcquireNativeRoleTexture(key, descriptor.width, descriptor.height, descriptor.colorFormat,
                descriptor.dimension, descriptor.slices, descriptor.filterMode, users);
            var handle = graph.ImportTexture(resource.Handle);
            foreach (var draw in draws)
                if (draw.Bindings.Contract.Capture != null)
                {
                    draw.Bindings.ObservePreparedCaptureCameraProducer(camera, info.width, info.height, resource.Handle.rt);
                    draw.Bindings.PrepareNativeStockCaptureMaterial(camera, descriptor.width, descriptor.height, resource.Handle.rt);
                }
            var result = frameData.GetOrCreate<NullableCaptureFrame>();
            result.Frame = Time.frameCount; result.CameraId = camera.camera.GetInstanceID(); result.Generation = runtime.Generation;
            result.Width = descriptor.width; result.Height = descriptor.height; result.Color = color; result.Capture = handle; result.Resource = resource;
            result.Draws = draws; result.Plan = plan; result.ReflectionPrefix = reflectionPrefix;
            result.Queries = runtime.NullableStockCapturePartition.PrepareQueries(graph, frameData);
            captures.Targets.Add(key, (handle, resource, true)); captures.Nullable = result;
            runtime.CaptureInputsObserved(camera, info.width, info.height, false);
            return result;
        }
        private static void ValidateNullableQueries(PreviewMonoShaderRuntime runtime, NullableCaptureFrame frame)
        {
            if (runtime.NativeRoleListPopulated(frame.Queries.StockAtBoundary))
                throw new NotSupportedException("A foreign or native null/default stock draw shares the first-use capture queue; no source order is invented.");
            RendererList errors = frame.Queries.FullStockErrors;
            if (errors.isValid && runtime.NativeRoleListPopulated(frame.Queries.FullStockErrors))
                throw new NotSupportedException("The original stock error list is populated; splitting normal/error submissions would change their native order.");
            if (frame.Queries.HasLowerSortingLayers && runtime.NativeRoleListPopulated(frame.Queries.LowerSortingLayers)
                || frame.Queries.HasUpperSortingLayers && runtime.NativeRoleListPopulated(frame.Queries.UpperSortingLayers))
                throw new NotSupportedException("A native stock consumer outside the common sorting layer crosses the proposed queue partition.");
            frame.Populated = runtime.NativeRoleListPopulated(frame.Queries.Captures);
        }
        private sealed class NullableCaptureUpper : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private sealed class Data
            {
                internal PreviewMonoShaderRuntime Runtime;
                internal UniversalCameraData Camera;
                internal NullableCaptureFrame Frame;
                internal CaptureFrameData Captures;
            }
            internal NullableCaptureUpper(PreviewMonoShaderRendererFeature feature)
            { this.feature = feature; renderPassEvent = RenderPassEvent.AfterRenderingTransparents; }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner; if (runtime == null || !runtime.HasNullableStockCaptures) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>(); var captures = frameData.GetOrCreate<CaptureFrameData>(); var frame = captures.Nullable;
                    if (frame == null) throw new NotSupportedException("The native upper list has no same-frame input/resource preparation.");
                    if (!runtime.Authorize(camera.camera, camera.renderer, frame.Generation))
                        throw new NotSupportedException("Native nullable upper recording lost its exact camera authority.");
                    frame.Validate(runtime, camera); runtime.ValidateNullableCapturePassQueue(this);
                    var resources = frameData.Get<UniversalResourceData>();
                    if (!frame.Color.Equals(resources.activeColorTexture))
                        throw new NotSupportedException("A camera target swap interposes before the native upper continuation.");
                    using (var builder = graph.AddUnsafePass<Data>("Native nullable named first-use capture", out var data))
                    {
                        data.Runtime = runtime; data.Camera = camera; data.Frame = frame; data.Captures = captures;
                        builder.UseTexture(frame.Color, AccessFlags.Read); builder.UseTexture(frame.Capture, AccessFlags.Write);
                        builder.UseRendererList(frame.Queries.Captures); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                        {
                            d.Runtime.EnterCallback();
                            try
                            {
                                if (!d.Runtime.Authorize(d.Camera.camera, d.Camera.renderer, d.Frame.Generation))
                                    throw new NotSupportedException("Native nullable capture lost its exact camera authority before stock submission.");
                                d.Frame.Validate(d.Runtime, d.Camera);
                                if (!d.Frame.InputsReady) throw new NotSupportedException("Named nullable capture precedes its successful native input/list gate.");
                                d.Frame.ReflectionPrefix?.RequireSubmitted(d.Runtime, d.Camera, d.Frame.Color);
                                d.Runtime.ValidateNullableCapturePublication(d.Camera, d.Frame.Draws, d.Frame.Resource.Handle.rt);
                                if (!d.Frame.Populated) return;
                                if (d.Captures.Completed.Contains(new NativeRoleKey(d.Frame.Plan)))
                                    throw new NotSupportedException("The closed named capture was copied by another producer before its native first-use boundary.");
                                var sourceOrigin = context.GetTextureUVOrigin(in d.Frame.Color);
                                var targetOrigin = context.GetTextureUVOrigin(in d.Frame.Capture);
                                if (d.Frame.Plan.TextureDimension == 5)
                                    Pass.CopyCurrentArrayEyes(context, d.Camera, d.Frame.Color, d.Frame.Capture, d.Frame.Width, d.Frame.Height);
                                else if (d.Camera.xr.enabled)
                                    Pass.CopyCurrentEyes(context, d.Camera, d.Frame.Color, d.Frame.Capture, d.Frame.Width / 2, d.Frame.Height);
                                else
                                {
                                    bool flip = sourceOrigin != targetOrigin;
                                    context.cmd.SetRenderTarget(d.Frame.Capture, 0, CubemapFace.Unknown, 0);
                                    Blitter.BlitTexture(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), d.Frame.Color,
                                        new Vector4(1, flip ? -1 : 1, 0, flip ? 1 : 0), 0, true);
                                }
                                d.Runtime.CaptureQueued(true, d.Frame.Width, d.Frame.Height, (int)sourceOrigin, (int)targetOrigin);
                                d.Captures.Completed.Add(new NativeRoleKey(d.Frame.Plan)); d.Frame.Copied = true;
                            }
                            catch (Exception failure) { d.Runtime.Failed(failure); throw; }
                            finally { d.Runtime.ExitCallback(); }
                        });
                    }
                    // The stock method owns its own sealed builder. This explicit bridge
                    // declares the imported Material texture read and the common color
                    // dependency, so copy -> bridge -> stock color cannot be reordered.
                    using (var builder = graph.AddUnsafePass<Data>("Native nullable capture input barrier", out var data))
                    {
                        data.Runtime = runtime; data.Camera = camera; data.Frame = frame; data.Captures = captures;
                        builder.UseTexture(frame.Capture, AccessFlags.Read); builder.UseTexture(frame.Color, AccessFlags.ReadWrite);
                        builder.AllowPassCulling(false); builder.AllowGlobalStateModification(true);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext unused) =>
                        {
                            d.Runtime.EnterCallback();
                            try
                            {
                                if (!d.Runtime.Authorize(d.Camera.camera, d.Camera.renderer, d.Frame.Generation))
                                    throw new NotSupportedException("Native nullable input barrier lost its exact camera authority before stock submission.");
                                d.Frame.Validate(d.Runtime, d.Camera);
                                d.Runtime.ValidateNullableCapturePublication(d.Camera, d.Frame.Draws, d.Frame.Resource.Handle.rt);
                                if (!d.Frame.InputsReady || d.Frame.Populated && !d.Frame.Copied)
                                    throw new NotSupportedException("The populated native capture list has no completed same-frame named copy.");
                                foreach (var draw in d.Frame.Draws)
                                    draw.Bindings?.ValidatePreparedCaptureCameraDelivery(d.Camera.camera);
                                d.Runtime.NullableCapturePrepared();
                            }
                            catch (Exception failure) { d.Runtime.Failed(failure); throw; }
                            finally { d.Runtime.ExitCallback(); }
                        });
                    }
                    runtime.NullableStockCapturePartition.RecordUpper(graph, frameData);
                }
                catch (Exception failure) { runtime.Failed(failure); throw; }
                finally { runtime.ExitCallback(); }
            }
        }
    }
}
