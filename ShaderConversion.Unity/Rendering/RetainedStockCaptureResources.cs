using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Stable Material resource identities are private to one actual camera view.
    // Retired allocations share the existing native phase's executed-fence frontier.
    internal sealed class RetainedStockCaptureResources
    {
        internal sealed class Surface
        {
            internal RTHandle Handle;
            internal RenderTextureDescriptor Descriptor;
            internal readonly HashSet<PreviewMonoBindings> Users = new HashSet<PreviewMonoBindings>();
            internal int ThroughFrame = -1;

            // These are the only variable inputs to the private descriptor below.
            // RenderTextureDescriptor.Equals(object) boxes on the Mono player.
            internal bool Matches(in RenderTextureDescriptor requested)
                => Descriptor.width == requested.width && Descriptor.height == requested.height
                    && Descriptor.graphicsFormat == requested.graphicsFormat
                    && Descriptor.dimension == requested.dimension && Descriptor.volumeDepth == requested.volumeDepth;
        }
        internal sealed class Frame
        {
            internal UrpSceneColorFrame Source;
            internal TextureHandle SourceTexture, Texture, Color;
            internal Surface Surface;
            internal UniversalCameraData Camera;
            internal IRetainedStockCameraView Owner;
            internal PreviewMonoBindings[] Bindings;
            internal int RecordedFrame;
            internal bool Copied;
            internal int Dimension;

            internal void Clear()
            {
                Source = null;
                SourceTexture = Texture = Color = default;
                Surface = null;
                Camera = null;
                Owner = null;
                Bindings = null;
                Copied = false;
            }

            internal void Validate()
            {
                Source.Validate(Camera);
                if (Owner.IsHeld || !Copied || RecordedFrame != Time.frameCount || !Surface.Handle?.rt || !Surface.Handle.rt.IsCreated())
                    throw new NotSupportedException("Prepared stock capture has no same-view current-frame scene-image copy.");
                foreach (var binding in Bindings) binding.ValidateNativeStockCaptureMaterial(Camera, Surface.Handle.rt);
            }
            internal void Upload(CommandBuffer command, bool flipped, UniversalLightData lights)
            {
                Validate();
                UniversalRenderPipeline.InitializeLightConstants_Common(lights.visibleLights, lights.mainLightIndex,
                    out var position, out var color, out _, out _, out _);
                foreach (var binding in Bindings)
                {
                    var renderer = binding.Contract.NativeStaticRoleRenderer;
                    binding.Upload(command, Camera, flipped, renderer.localToWorldMatrix, color, position,
                        Surface.Handle.rt.width, Surface.Handle.rt.height, renderer.worldToLocalMatrix,
                        renderer, binding.Contract.NativeStaticRoleSlot, nativeStockMaterialPrepared: true);
                    binding.Queued();
                }
            }
        }
        private sealed class CopyData { internal Frame Frame; }
        private Surface current;
        private Surface currentArray;
        private PreviewMonoBindings[] observedBindings;
        private CaptureGroup[] groups = Array.Empty<CaptureGroup>();
        private sealed class CaptureGroup
        {
            internal int Dimension;
            internal PreviewMonoBindings[] Bindings;
        }
        private readonly List<Surface> retired = new List<Surface>();
        private readonly Dictionary<PreviewMonoBindings, Surface> users = new Dictionary<PreviewMonoBindings, Surface>();
        private readonly List<PreviewMonoBindings> completedUsers = new List<PreviewMonoBindings>();

        internal Frame[] Prepare(RenderGraph graph, ContextContainer data, UniversalCameraData camera,
            TextureHandle color, PreviewMonoBindings[] bindings, IRetainedStockCameraView owner, Frame[] frames)
        {
            if (!ReferenceEquals(observedBindings, bindings))
            {
                if (bindings.Any(binding => binding.Contract.Capture == null
                    || binding.Contract.Capture.TextureDimension != 2 && binding.Contract.Capture.TextureDimension != 5
                    || !binding.Contract.UsesNativeUrpSceneColor || binding.Contract.PreparedNamedCaptureSlot?.RetainedPublication == null))
                    throw new NotSupportedException("Prepared stock capture requires complete source-bound scene-color helper publications.");
                groups = bindings.GroupBy(binding => binding.Contract.Capture.TextureDimension)
                    .Select(group => new CaptureGroup { Dimension = group.Key, Bindings = group.ToArray() }).ToArray();
                observedBindings = bindings;
                if (current != null && !groups.Any(group => group.Dimension == 2)) { retired.Add(current); current = null; }
                if (currentArray != null && !groups.Any(group => group.Dimension == 5)) { retired.Add(currentArray); currentArray = null; }
            }
            if (groups.Length == 0) return Array.Empty<Frame>();
            if (frames.Length != groups.Length)
            {
                frames = new Frame[groups.Length];
                for (int index = 0; index < frames.Length; index++) frames[index] = new Frame();
            }
            for (int index = 0; index < groups.Length; index++)
                Prepare(graph, data, camera, color, groups[index], owner, frames[index]);
            return frames;
        }

        private void Prepare(RenderGraph graph, ContextContainer data, UniversalCameraData camera,
            TextureHandle color, CaptureGroup group, IRetainedStockCameraView owner, Frame frame)
        {
            var bindings = group.Bindings;
            int dimension = group.Dimension;
            bool array = dimension == 5;
            if (array && (!camera.xr.enabled || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2))
                throw new NotSupportedException("Prepared array capture requires its actual paired-eye camera; mono delivery remains unqualified.");
            foreach (var binding in bindings)
                if (binding.Contract.PreparedNamedCaptureSlot?.RetainedPublication is PreparedRetainedSkinnedCapturePublication skinned)
                    skinned.RequireActiveCamera(camera.camera);
            var source = data.GetOrCreate<UrpSceneColorFrame>();
            var texture = source.Read(graph, camera, data.Get<UniversalResourceData>());
            var info = graph.GetRenderTargetInfo(texture); var cameraInfo = graph.GetRenderTargetInfo(color);
            var descriptor = new RenderTextureDescriptor(source.SampleWidth(dimension), source.SampleHeight)
            {
                graphicsFormat = info.format, depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.None,
                dimension = array ? TextureDimension.Tex2DArray : TextureDimension.Tex2D, volumeDepth = array ? 2 : 1, msaaSamples = 1,
                useMipMap = false, autoGenerateMips = false, useDynamicScale = false, useDynamicScaleExplicit = false
            };
            var surface = array ? currentArray : current;
            if (surface == null || !surface.Matches(in descriptor))
            {
                if (surface != null) retired.Add(surface);
                if (array) currentArray = null; else current = null;
                var image = new RenderTexture(descriptor) { name = "Owned retained stock view scene color",
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                try
                {
                    if (!image.Create()) throw new NotSupportedException("The exact retained-stock scene-image carrier allocation failed.");
                    surface = new Surface { Handle = RTHandles.Alloc(image, transferOwnership: true), Descriptor = descriptor };
                    if (array) currentArray = surface; else current = surface;
                }
                catch { UnityEngine.Object.Destroy(image); throw; }
            }
            if (!surface.Handle?.rt || !surface.Handle.rt.IsCreated() || surface.Handle.rt.descriptor.width != descriptor.width
                || surface.Handle.rt.descriptor.height != descriptor.height || surface.Handle.rt.graphicsFormat != descriptor.graphicsFormat
                || surface.Handle.rt.dimension != descriptor.dimension || surface.Handle.rt.volumeDepth != descriptor.volumeDepth
                || surface.Handle.rt.antiAliasing != 1 || surface.Handle.rt.useMipMap || surface.Handle.rt.useDynamicScale
                || surface.Handle.rt.useDynamicScaleExplicit)
                throw new NotSupportedException("The retained-stock private scene-image allocation changed.");
            foreach (var binding in bindings)
            {
                binding.ObservePreparedCaptureCameraProducer(camera, cameraInfo.width, cameraInfo.height, surface.Handle.rt);
                binding.PrepareNativeStockCaptureMaterial(camera, descriptor.width, descriptor.height, surface.Handle.rt);
                if (users.TryGetValue(binding, out var old) && !ReferenceEquals(old, surface)) old.Users.Remove(binding);
                users[binding] = surface; surface.Users.Add(binding);
            }
            surface.ThroughFrame = Time.frameCount;
            frame.Source = source;
            frame.SourceTexture = texture;
            frame.Texture = graph.ImportTexture(surface.Handle);
            frame.Surface = surface;
            frame.Camera = camera;
            frame.Owner = owner;
            frame.Bindings = bindings;
            frame.Color = color;
            frame.RecordedFrame = Time.frameCount;
            frame.Dimension = dimension;
        }
        internal void RecordCopy(RenderGraph graph, Frame[] frames)
        {
            foreach (var frame in frames) RecordCopy(graph, frame);
        }
        private void RecordCopy(RenderGraph graph, Frame frame)
        {
            if (frame == null) return;
            using (var builder = graph.AddUnsafePass<CopyData>("Retained stock: stable URP scene image", out var pass))
            {
                pass.Frame = frame; builder.UseTexture(frame.SourceTexture, AccessFlags.Read); builder.UseTexture(frame.Texture, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (CopyData copy, UnsafeGraphContext context) =>
                {
                    var f = copy.Frame;
                    try
                    {
                        if (f.Owner.IsHeld) return;
                        f.Source.ValidateOrientation(context.GetTextureUVOrigin(in f.SourceTexture), context.GetTextureUVOrigin(in f.Color));
                        f.Source.CopyTo(context, f.Camera, f.Texture, f.Dimension); f.Copied = true;
                    }
                    catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                    { f.Owner.Hold(failure); }
                });
            }
        }

        internal void Collect(Func<int, bool> pendingGpu, bool close = false)
        {
            foreach (var pair in users)
                if (pair.Key.IsReleased) completedUsers.Add(pair.Key);
            foreach (var binding in completedUsers)
            { users[binding].Users.Remove(binding); users.Remove(binding); }
            completedUsers.Clear();
            if (close) { observedBindings = null; groups = Array.Empty<CaptureGroup>(); }
            if (close && current != null) { retired.Add(current); current = null; }
            if (close && currentArray != null) { retired.Add(currentArray); currentArray = null; }
            for (int index = retired.Count - 1; index >= 0; index--)
            {
                var surface = retired[index];
                if (surface.Users.Count != 0 || pendingGpu(surface.ThroughFrame)) continue;
                surface.Handle.Release(); surface.Handle = null; retired.RemoveAt(index);
            }
        }
        internal bool IsReleased => current == null && currentArray == null && retired.Count == 0 && users.Count == 0;
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["CurrentSurface"] = current == null ? null : Describe(current),
            ["CurrentArraySurface"] = currentArray == null ? null : Describe(currentArray),
            ["RetiredSurfaces"] = retired.Select(Describe).ToArray(),
            ["MaterialUsers"] = users.Count,
            ["Lifetime"] = "Release only after all private Material users drain and the existing native phase fence frontier passes every referencing frame"
        };
        private static IReadOnlyDictionary<string, object> Describe(Surface surface) => new Dictionary<string, object>
        {
            ["TextureId"] = surface.Handle?.rt ? surface.Handle.rt.GetInstanceID() : 0,
            ["Width"] = surface.Descriptor.width, ["Height"] = surface.Descriptor.height,
            ["Dimension"] = surface.Descriptor.dimension.ToString(), ["Format"] = surface.Descriptor.graphicsFormat.ToString(),
            ["ThroughFrame"] = surface.ThroughFrame, ["MaterialUsers"] = surface.Users.Count
        };
    }
}
