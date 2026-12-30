using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal.Internal;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // All handles belong to this camera's graph. No persistent RT, global alias,
    // material mutation or stock-pass partition is needed to borrow opaque color.
    internal sealed class UrpSceneColorFrame : ContextItem
    {
        private static readonly int OpaqueTextureId = Shader.PropertyToID(BundleConverter.ScenePass.OpaqueTexture);

        private TextureHandle source, packed;
        private int frame = -1, cameraId, width, height, cameraWidth, cameraHeight;
        private bool stereo;
        internal bool PackingCopyQueued { get; private set; }
        internal int SampleWidth(int dimension) => checked(width * (stereo && dimension == 2 ? 2 : 1));
        internal int SampleHeight => height;

        public override void Reset()
        { source = packed = default; frame = -1; cameraId = width = height = cameraWidth = cameraHeight = 0; stereo = PackingCopyQueued = false; }

        internal TextureHandle Read(RenderGraph graph, UniversalCameraData camera, UniversalResourceData resources)
        {
            var current = resources.cameraOpaqueTexture;
            if (!current.IsValid() || current.Equals(resources.activeColorTexture))
                throw new NotSupportedException("URP has not produced a separate opaque scene-color texture for this camera frame.");
            if (source.IsValid())
            {
                Validate(camera);
                if (!source.Equals(current)) throw new NotSupportedException("The camera's URP opaque texture changed between controlled effect passes.");
                return source;
            }
            bool xr = camera.xr.enabled;
            var info = graph.GetRenderTargetInfo(current); var desc = graph.GetTextureDesc(current);
            var color = graph.GetRenderTargetInfo(resources.activeColorTexture);
            var expected = camera.cameraTargetDescriptor;
            CopyColorPass.ConfigureDescriptor(UniversalRenderPipeline.asset.opaqueDownsampling, ref expected, out _);
            if (camera.renderType != CameraRenderType.Base || xr && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2)
                || desc.dimension != (xr ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || info.volumeDepth != (xr ? 2 : 1) || info.msaaSamples != 1 || info.width <= 1 || info.height <= 1
                || info.width != expected.width || info.height != expected.height || desc.bindTextureMS || desc.useMipMap)
                throw new NotSupportedException("URP scene color differs from its native resolved opaque-copy descriptor: source="
                    + info.width + "x" + info.height + "/" + desc.dimension + "/slices=" + info.volumeDepth
                    + "/samples=" + info.msaaSamples + "; expected=" + expected.width + "x" + expected.height
                    + "; xr=" + xr + "; renderType=" + camera.renderType + "; bindMS=" + desc.bindTextureMS + "; mips=" + desc.useMipMap + ".");
            source = current; frame = Time.frameCount; cameraId = camera.camera.GetInstanceID();
            width = info.width; height = info.height; cameraWidth = color.width; cameraHeight = color.height; stereo = xr;
            return source;
        }

        internal TextureHandle ReadForRetainedStock(RenderGraph graph, UniversalCameraData camera, UniversalResourceData resources)
        {
            var texture = Read(graph, camera, resources);
            var target = graph.GetTextureDesc(resources.activeColorTexture);
            var info = graph.GetRenderTargetInfo(resources.activeColorTexture);
            if (target.dimension != (stereo ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || info.volumeDepth != (stereo ? 2 : 1) || info.width != cameraWidth || info.height != cameraHeight
                || cameraWidth != camera.cameraTargetDescriptor.width || cameraHeight != camera.cameraTargetDescriptor.height)
                throw new NotSupportedException("Retained stock opaque color requires the actual camera's full native color target and eye layout.");
            if (stereo) UrpProjectedCameraDepth.ValidateEyeViewports(camera, cameraWidth, cameraHeight);
            return texture;
        }

        internal void ValidatePublication(RenderGraph graph, UniversalResourceData resources)
        {
            // A feature can publish another texture without changing the camera
            // resource. This draw samples URP's binding and must never replace it.
            if (!source.Equals(resources.cameraOpaqueTexture) || !source.Equals(PublishedGraphTexture.Read(graph, OpaqueTextureId)))
                throw new NotSupportedException("The camera's opaque texture does not own the published scene-color binding.");
        }

        internal void Validate(UniversalCameraData camera)
        {
            if (!source.IsValid() || frame != Time.frameCount || !camera.camera || camera.camera.GetInstanceID() != cameraId
                || camera.xr.enabled != stereo || stereo && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2))
                throw new NotSupportedException("URP scene color lost its exact camera frame or eye layout.");
        }

        private void ValidateAllocation()
        {
            RTHandle handle = source;
            if (handle?.rt == null || handle.rt.width != width || handle.rt.height != height || handle.rt.antiAliasing != 1
                || handle.rt.dimension != (stereo ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || handle.rt.volumeDepth != (stereo ? 2 : 1) || handle.rt.useMipMap
                || (handle.rt.useDynamicScale || handle.rt.useDynamicScaleExplicit)
                    && (ScalableBufferManager.widthScaleFactor != 1 || ScalableBufferManager.heightScaleFactor != 1)
                || handle.useScaling && handle.GetScaledSize(handle.rtHandleProperties.currentViewportSize) != new Vector2Int(width, height))
                throw new NotSupportedException("The borrowed URP scene-color allocation is no longer a full resolved image at its recorded opaque-copy dimensions.");
        }

        internal void ValidateOrientation(TextureUVOrigin sampled, TextureUVOrigin target)
        {
            ValidateAllocation();
            if (sampled != target)
                throw new NotSupportedException("URP opaque scene color and the active camera attachment have different texture origins; the compiled capture projection needs an explicit orientation adaptation.");
        }

        internal TextureHandle Select(RenderGraph graph, UniversalCameraData camera, int textureDimension)
        {
            Validate(camera);
            if (textureDimension == 5 && stereo || textureDimension == 2 && !stereo) return source;
            if (textureDimension != 2 || !stereo)
                throw new NotSupportedException("The converted scene-color sampler does not match the camera's 2D or two-eye array layout.");
            if (packed.IsValid()) return packed;
            var desc = graph.GetTextureDesc(source);
            desc.name = "URP opaque scene color: packed eyes";
            desc.sizeMode = TextureSizeMode.Explicit; desc.width = checked(width * 2); desc.height = height;
            desc.dimension = TextureDimension.Tex2D; desc.slices = 1;
            desc.msaaSamples = MSAASamples.None; desc.bindTextureMS = false;
            desc.clearBuffer = false; desc.useMipMap = false; desc.autoGenerateMips = false;
            desc.enableRandomWrite = false; desc.useDynamicScale = false; desc.useDynamicScaleExplicit = false;
            desc.filterMode = FilterMode.Bilinear; desc.wrapMode = TextureWrapMode.Clamp;
            packed = graph.CreateTexture(desc);
            using (var builder = graph.AddUnsafePass<PackData>(desc.name, out var data))
            {
                data.Frame = this; data.Camera = camera;
                builder.UseTexture(source, AccessFlags.Read); builder.UseTexture(packed, AccessFlags.Write);
                builder.SetRenderFunc(static (PackData d, UnsafeGraphContext context) =>
                {
                    d.Frame.Validate(d.Camera);
                    d.Frame.ValidateAllocation();
                    d.Frame.Pack(context, d.Camera, d.Frame.packed);
                    d.Frame.PackingCopyQueued = true;
                });
            }
            return packed;
        }

        private void Pack(UnsafeGraphContext context, UniversalCameraData camera, TextureHandle target)
        {
            RTHandle from = source, to = target;
            PreviewMonoShaderRendererFeature.ValidateUrpSceneColorEyeViewports(camera, cameraWidth, cameraHeight);
            if (to?.rt == null || to.rt.width != checked(width * 2) || to.rt.height != height
                || to.rt.dimension != TextureDimension.Tex2D || to.rt.antiAliasing != 1
                || from.rt.graphicsFormat != to.rt.graphicsFormat
                || (SystemInfo.copyTextureSupport & CopyTextureSupport.DifferentTypes) == 0
                || context.GetTextureUVOrigin(in source) != context.GetTextureUVOrigin(in target))
                throw new NotSupportedException("URP packed scene color requires matching resolved copy formats, extents and texture origins.");
            var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            for (int eye = 0; eye < 2; eye++)
                command.CopyTexture(from.rt, camera.xr.GetTextureArraySlice(eye), 0, 0, 0, width, height,
                    to.rt, 0, 0, eye * width, 0);
        }

        internal void CopyTo(UnsafeGraphContext context, UniversalCameraData camera, TextureHandle target, int dimension)
        {
            Validate(camera); ValidateAllocation();
            if (dimension == 2 && stereo) { Pack(context, camera, target); return; }
            RTHandle from = source, to = target;
            if (dimension != (stereo ? 5 : 2) || to?.rt == null || to.rt.width != width || to.rt.height != height
                || to.rt.dimension != from.rt.dimension || to.rt.volumeDepth != from.rt.volumeDepth || to.rt.antiAliasing != 1
                || to.rt.graphicsFormat != from.rt.graphicsFormat
                || context.GetTextureUVOrigin(in source) != context.GetTextureUVOrigin(in target))
                throw new NotSupportedException("The native scene-color carrier differs from URP's resolved eye image.");
            CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).CopyTexture(from.rt, to.rt);
        }

        private sealed class PackData
        {
            internal UrpSceneColorFrame Frame;
            internal UniversalCameraData Camera;
        }
    }
}
