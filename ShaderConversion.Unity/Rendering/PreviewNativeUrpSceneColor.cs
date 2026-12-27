using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoShaderRendererFeature
    {
        private static readonly object NativeUrpSceneColor2DKey = new object();
        private static readonly object NativeUrpSceneColorArrayKey = new object();

        // Stock RendererLists snapshot Material bindings during graph recording.
        // One stable texture per sampler layout is therefore shared by all native
        // consumers; URP's opaque image supplies its content before transparency.
        private sealed class NativeUrpCaptureFrame : ContextItem
        {
            internal sealed class Surface
            {
                internal PreviewNativeRoleTexture Resource;
                internal TextureHandle Texture;
                internal readonly int Dimension;
                internal bool Copied;
                internal Surface(int dimension) { Dimension = dimension; }
            }
            private readonly Surface flat = new Surface(2), array = new Surface(5);
            internal readonly Dictionary<int, Surface> Surfaces = new Dictionary<int, Surface>();
            internal UrpSceneColorFrame Source;
            internal TextureHandle SourceTexture, Color, Depth;
            internal long Generation;
            internal int PrivateTransparentLayers;
            internal bool NativeInputsReady;
            internal Surface AddSurface(int dimension, PreviewNativeRoleTexture resource, TextureHandle texture)
            {
                var surface = dimension == 5 ? array : flat;
                Surfaces.Add(dimension, surface);
                surface.Resource = resource;
                surface.Texture = texture;
                return surface;
            }
            public override void Reset()
            {
                foreach (var surface in Surfaces.Values)
                {
                    surface.Resource = null;
                    surface.Texture = default;
                    surface.Copied = false;
                }
                Surfaces.Clear(); Source = null; SourceTexture = Color = Depth = default; Generation = -1;
                PrivateTransparentLayers = 0; NativeInputsReady = false;
            }
            internal void Validate(PreviewMonoShaderRuntime runtime, UniversalCameraData camera, TextureUVOrigin sourceOrigin, TextureUVOrigin colorOrigin)
            {
                Source.Validate(camera); Source.ValidateOrientation(sourceOrigin, colorOrigin);
                const string missingCopy = "Native URP scene-color inputs precede their same-frame shared texture copy.";
                if (Generation != runtime.Generation) throw new NotSupportedException(missingCopy);
                foreach (var surface in Surfaces.Values)
                    if (!surface.Copied) throw new NotSupportedException(missingCopy);
                foreach (var surface in Surfaces.Values) surface.Resource.ValidateAllocation();
            }
        }
        private sealed class NativeUrpCopyData
        {
            internal PreviewMonoShaderRuntime Runtime;
            internal UniversalCameraData Camera;
            internal NativeUrpCaptureFrame Frame;
            internal NativeUrpCaptureFrame.Surface Surface;
            internal TextureHandle Color;
        }

        private sealed class NullableTransparentSupplement : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private sealed class Data
            {
                internal PreviewMonoShaderRuntime Runtime;
                internal UniversalCameraData Camera;
                internal NativeUrpCaptureFrame Inputs;
                internal object NativeData;
                internal int Layers;
            }
            internal NullableTransparentSupplement(PreviewMonoShaderRendererFeature feature)
            {
                this.feature = feature;
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner;
                var partition = runtime?.NullableTransparentSupplement;
                if (partition == null || runtime.HasNullableStockCaptures || runtime.HasCurrentTransparentStock) return;
                var inputs = frameData.GetOrCreate<NativeUrpCaptureFrame>();
                if (inputs.PrivateTransparentLayers == 0 || inputs.Generation != runtime.Generation) return;
                var camera = frameData.Get<UniversalCameraData>();
                var resources = frameData.Get<UniversalResourceData>();
                if (!inputs.Color.Equals(resources.activeColorTexture) || !inputs.Depth.Equals(resources.activeDepthTexture)
                    || !inputs.Color.IsValid() || !inputs.Depth.IsValid()) return;

                // The stock query already ran. Its ordinary renderers, errors and in-domain
                // private carriers cannot match this separate, layer-disjoint query.
                runtime.EnterCallback();
                try
                {
                    if (!runtime.Authorize(camera.camera, camera.renderer, inputs.Generation)
                        || !partition.TryPrepareNullableTransparentSupplement(graph, frameData, inputs.PrivateTransparentLayers, out var lists))
                        return;
                    PinnedCurrentTransparentStockExecution.Configure(lists.SupplementalData, resources, camera);
                    using (var builder = graph.AddRasterRenderPass<Data>("Native stock: excluded-layer private transparents", out var data))
                    {
                        data.Runtime = runtime; data.Camera = camera; data.Inputs = inputs;
                        data.NativeData = lists.SupplementalData; data.Layers = lists.SupplementalGameLayers;
                        PinnedCurrentTransparentStockExecution.UseResources(builder, resources);
                        builder.SetRenderAttachment(inputs.Color, 0, AccessFlags.Write);
                        builder.SetRenderAttachmentDepth(inputs.Depth, AccessFlags.ReadWrite);
                        foreach (var surface in inputs.Surfaces.Values) builder.UseTexture(surface.Texture, AccessFlags.Read);
                        builder.UseRendererList(lists.Supplemental); builder.UseRendererList(lists.SupplementalErrors);
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        if (camera.xr.enabled) builder.SetExtendedFeatureFlags(ExtendedFeatureFlags.MultiviewRenderRegionsCompatible);
                        builder.SetRenderFunc(static (Data d, RasterGraphContext context) =>
                        {
                            if (!d.Inputs.NativeInputsReady) return;
                            d.Runtime.EnterCallback();
                            try
                            {
                                if (!d.Runtime.Authorize(d.Camera.camera, d.Camera.renderer, d.Inputs.Generation)) return;
                                PinnedCurrentTransparentStockExecution.Execute(d.NativeData, context);
                                d.Runtime.ObserveNullableTransparentSupplement(d.Layers);
                            }
                            finally { d.Runtime.ExitCallback(); }
                        });
                    }
                }
                finally { runtime.ExitCallback(); }
            }
        }

        private static NativeUrpCaptureFrame PrepareNativeUrpCapture(PreviewMonoShaderRuntime runtime, RenderGraph graph,
            ContextContainer frameData, UniversalCameraData camera, TextureHandle color, List<PreviewMonoShaderRegistration.Draw> draws)
        {
            var frame = frameData.GetOrCreate<NativeUrpCaptureFrame>();
            if (frame.Source == null)
            {
                frame.Generation = runtime.Generation;
                frame.Source = frameData.GetOrCreate<UrpSceneColorFrame>();
                frame.SourceTexture = frame.Source.Read(graph, camera, frameData.Get<UniversalResourceData>());
            }
            var sourceInfo = graph.GetRenderTargetInfo(frame.SourceTexture);
            var cameraInfo = graph.GetRenderTargetInfo(color);
            foreach (var draw in draws)
            {
                if (!draw.Bindings.Contract.UsesNativeUrpSceneColor) continue;
                int dimension = draw.Bindings.Contract.Capture.TextureDimension;
                if (!frame.Surfaces.TryGetValue(dimension, out var surface))
                {
                    if (dimension != 2 && dimension != 5 || dimension == 5 && !camera.xr.enabled)
                        throw new NotSupportedException("Native URP capture requires its exact 2D or paired-eye array sampler layout.");
                    bool array = dimension == 5;
                    PreviewNativeRoleTexture resource;
                    // Acquisition consumes the bindings synchronously. The resource keeps its own users.
                    using (ListPool<PreviewMonoBindings>.Get(out var users))
                    {
                        // Lease only bindings about to receive this sampler. Previously bound
                        // materials keep their lease until release, including while hidden.
                        foreach (var input in draws)
                        {
                            var binding = input.Bindings;
                            if (binding.Contract.UsesNativeUrpSceneColor && binding.Contract.Capture.TextureDimension == dimension)
                                users.Add(binding);
                        }
                        resource = runtime.AcquireNativeRoleTexture(new NativeRoleKey(array ? NativeUrpSceneColorArrayKey : NativeUrpSceneColor2DKey),
                            frame.Source.SampleWidth(dimension), frame.Source.SampleHeight, sourceInfo.format,
                            array ? TextureDimension.Tex2DArray : TextureDimension.Tex2D, array ? 2 : 1, FilterMode.Bilinear, users);
                    }
                    surface = frame.AddSurface(dimension, resource, graph.ImportTexture(resource.Handle));
                    using (var builder = graph.AddUnsafePass<NativeUrpCopyData>("URP scene color: stable native sampler", out var data))
                    {
                        data.Runtime = runtime; data.Camera = camera; data.Frame = frame; data.Surface = surface; data.Color = color;
                        builder.UseTexture(frame.SourceTexture, AccessFlags.Read); builder.UseTexture(surface.Texture, AccessFlags.Write);
                        builder.SetRenderFunc(static (NativeUrpCopyData d, UnsafeGraphContext context) =>
                        {
                            d.Runtime.EnterCallback();
                            try
                            {
                                if (!d.Runtime.Authorize(d.Camera.camera, d.Camera.renderer, d.Frame.Generation))
                                    throw new NotSupportedException("Native scene-color copy lost its camera authority.");
                                d.Frame.Source.ValidateOrientation(context.GetTextureUVOrigin(in d.Frame.SourceTexture), context.GetTextureUVOrigin(in d.Color));
                                d.Surface.Resource.ValidateAllocation();
                                d.Frame.Source.CopyTo(context, d.Camera, d.Surface.Texture, d.Surface.Dimension);
                                d.Surface.Copied = true;
                                d.Runtime.ObserveNativeUrpSceneColorCopy();
                            }
                            catch (Exception failure) { d.Runtime.Failed(failure); throw; }
                            finally { d.Runtime.ExitCallback(); }
                        });
                    }
                }
                draw.Bindings.ObservePreparedCaptureCameraProducer(camera, cameraInfo.width, cameraInfo.height, surface.Resource.Handle.rt);
                draw.Bindings.PrepareNativeStockCaptureMaterial(camera, surface.Resource.Handle.rt.width, surface.Resource.Handle.rt.height, surface.Resource.Handle.rt);
            }
            return frame;
        }
    }
}
