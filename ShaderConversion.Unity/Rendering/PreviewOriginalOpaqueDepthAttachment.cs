using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // A current RenderGraph attachment receipt. No replacement texture, copy,
    // clear, stock DepthOnly shader or synthetic attenuation is created here.
    internal sealed class PreviewOriginalOpaqueDepthAttachment
    {
        private readonly UniversalCameraData camera;
        private readonly UniversalResourceData resources;
        private readonly ScriptableRenderPass pass;
        private readonly Camera authority;
        private readonly ScriptableRenderer renderer;
        private readonly int frame, width, height;
        private readonly GraphicsFormat depthFormat;
        private readonly TextureHandle depth;
        private PreviewOriginalOpaqueDepthAttachment(UniversalCameraData camera, UniversalResourceData resources,
            ScriptableRenderPass pass, Camera authority, TextureHandle depth, int width, int height, GraphicsFormat depthFormat)
        { this.camera = camera; this.resources = resources; this.pass = pass; this.authority = authority; renderer = camera.renderer;
            this.depth = depth; this.width = width; this.height = height; this.depthFormat = depthFormat; frame = Time.frameCount; }

        // Call during owned pass setup, before URP summarizes custom-pass depth
        // demand. Forward/non-primed URP then prepasses into cameraDepthTexture.
        internal static void ConfigureOwnedPass(ScriptableRenderPass pass)
        {
            if (pass == null) throw new ArgumentNullException(nameof(pass));
            pass.renderPassEvent = RenderPassEvent.AfterRenderingPrePasses;
            pass.ConfigureInput(pass.input | ScriptableRenderPassInput.Depth);
        }
        internal static PreviewOriginalOpaqueDepthAttachment Capture(RenderGraph graph, ContextContainer frameData,
            ScriptableRenderPass pass, Camera authorizedCamera)
        {
            if (graph == null || frameData == null || pass == null || !authorizedCamera) throw new ArgumentNullException();
            var camera = frameData.Get<UniversalCameraData>(); var resources = frameData.Get<UniversalResourceData>();
            PinnedUrpContract.Validate(); PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
            if (camera.camera != authorizedCamera || !authorizedCamera.isActiveAndEnabled || camera.renderType != CameraRenderType.Base
                || !camera.xr.enabled || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2
                || !camera.isDefaultViewport || pass.renderPassEvent != RenderPassEvent.AfterRenderingPrePasses
                || (pass.input & ScriptableRenderPassInput.Depth) == 0)
                throw new NotSupportedException("Depth attachment requires the actual authorized SPI base camera and owned post-prepass depth-demand pass.");
            var depth = resources.cameraDepthTexture;
            if (!depth.IsValid()) throw new NotSupportedException("The current frame has no real cameraDepthTexture.");
            var descriptor = graph.GetTextureDesc(depth); var info = graph.GetRenderTargetInfo(depth);
            if (descriptor.dimension != TextureDimension.Tex2DArray || info.volumeDepth != 2 || info.width <= 1 || info.height <= 1
                || info.msaaSamples != 1 || descriptor.bindTextureMS || descriptor.useMipMap || descriptor.useDynamicScaleExplicit
                || descriptor.depthBufferBits == DepthBits.None || !GraphicsFormatUtility.IsDepthFormat(info.format))
                throw new NotSupportedException("Depth producer requires the real two-slice non-MSAA depth-format camera prepass attachment; an R32 color copy is not writable depth.");
            for (int eye = 0; eye < 2; eye++)
                if (!camera.xr.GetViewport(eye).Equals(new Rect(0, 0, info.width, info.height)))
                    throw new NotSupportedException("Original depth requires each actual XR eye viewport to cover its complete native array slice.");
            return new PreviewOriginalOpaqueDepthAttachment(camera, resources, pass, authorizedCamera, depth, info.width, info.height, info.format);
        }
        // RenderGraph owns Load/Store and every array slice. Bind the same
        // cameraDepthTexture that the real screen collector reads at event+1.
        internal void Attach(IRasterRenderGraphBuilder builder)
        {
            ValidateFrame();
            if (builder == null) throw new ArgumentNullException(nameof(builder));
            if (!resources.cameraDepthTexture.Equals(depth))
                throw new NotSupportedException("The frame camera-depth handle changed before attachment recording.");
            builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
        }
        // UniversalResourceData getters are record-only. Execution validates the
        // captured handle's actual allocation, never reads resourceData again.
        internal bool ValidateExecution(RasterGraphContext context)
        {
            ValidateAllocation();
            return SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in depth) == TextureUVOrigin.BottomLeft;
        }
        internal bool ValidateExecution(UnsafeGraphContext context)
        {
            ValidateAllocation();
            return SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in depth) == TextureUVOrigin.BottomLeft;
        }
        private void ValidateAllocation()
        {
            ValidateFrame(); RTHandle target = depth;
            if (target?.rt == null || !target.rt.IsCreated() || target.rt.dimension != TextureDimension.Tex2DArray || target.rt.volumeDepth != 2
                || target.rt.width != width || target.rt.height != height || target.rt.antiAliasing != 1
                || target.rt.depthStencilFormat != depthFormat || target.rt.useMipMap
                || target.useScaling && (target.GetScaledSize(target.rtHandleProperties.currentViewportSize) != new Vector2Int(width, height)
                    || target.rtHandleProperties.currentRenderTargetSize != new Vector2Int(width, height)))
                throw new NotSupportedException("Camera depth execution lost its actual full two-eye depth allocation.");
            for (int eye = 0; eye < 2; eye++)
                if (!camera.xr.GetViewport(eye).Equals(new Rect(0, 0, width, height)))
                    throw new NotSupportedException("Camera depth execution viewport changed after graph recording.");
        }
        internal Rect FullViewport => new Rect(0, 0, width, height);
        private void ValidateFrame()
        {
            if (frame != Time.frameCount || !authority || camera.camera != authority || !authority.isActiveAndEnabled
                || camera.renderer != renderer || !camera.isDefaultViewport
                || camera.renderType != CameraRenderType.Base || !camera.xr.enabled || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2
                || pass.renderPassEvent != RenderPassEvent.AfterRenderingPrePasses
                || (pass.input & ScriptableRenderPassInput.Depth) == 0)
                throw new NotSupportedException("Depth attachment lost its exact frame/camera/resource/scheduling owner.");
            PinnedUrpContract.ValidateRenderer(renderer, true, true);
        }
        internal TextureHandle FrameOwnedDepth => depth;
        internal bool NativeDepthParticipationQualified => false;
        internal bool RuntimeAdmissionAllowed => false;
    }
}
