using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed class ShaderInputLayoutException : NotSupportedException
    { internal ShaderInputLayoutException(string message) : base(message) { } }

    // Borrowed only for this graph's camera execution. URP owns the resolved image;
    // no persistent texture or Material binding is created by this receipt.
    internal readonly struct UrpCameraDepthFrame
    {
        internal static readonly int TextureId = Shader.PropertyToID(PreparedRetainedStockDepthInput.TextureName);
        internal readonly TextureHandle Texture;
        private readonly TextureHandle color, attachment;
        private readonly UniversalCameraData camera;
        private readonly int frame, cameraId, width, height, slices;
        private readonly long token;
        private readonly TextureDimension dimension;
        private readonly GraphicsFormat format;
        private readonly bool projected;
        internal bool IsValid => camera != null;

        private UrpCameraDepthFrame(UniversalCameraData camera, UniversalResourceData resources,
            RenderTargetInfo info, long token, bool projected)
        {
            this.camera = camera; this.token = token; this.projected = projected;
            Texture = resources.cameraDepthTexture; color = resources.activeColorTexture; attachment = resources.activeDepthTexture;
            frame = Time.frameCount; cameraId = camera.camera.GetInstanceID(); width = info.width; height = info.height;
            slices = info.volumeDepth; dimension = camera.xr.enabled ? TextureDimension.Tex2DArray : TextureDimension.Tex2D; format = info.format;
        }

        internal static UrpCameraDepthFrame Read(RenderGraph graph, UniversalCameraData camera,
            UniversalResourceData resources, long token, bool projected = false)
        {
            var depth = resources.cameraDepthTexture;
            if (!depth.IsValid()) throw new NotSupportedException("URP did not produce this camera's depth before transparents.");
            var descriptor = graph.GetTextureDesc(depth); var info = graph.GetRenderTargetInfo(depth);
            if (depth.Equals(resources.activeDepthTexture))
                throw new NotSupportedException("Sampled camera depth aliases its writable depth attachment.");
            if (projected)
            {
                var target = graph.GetRenderTargetInfo(resources.activeColorTexture);
                UrpProjectedCameraDepth.ValidateRecording(descriptor, info, camera, target.width, target.height);
            }
            else if (descriptor.name != PreparedRetainedStockDepthInput.TextureName
                || descriptor.dimension != (camera.xr.enabled ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || info.volumeDepth != (camera.xr.enabled ? 2 : 1) || info.width <= 1 || info.height <= 1 || info.msaaSamples != 1)
                throw new NotSupportedException("Camera depth is not the resolved current-camera resource of the required dimension and eye count.");
            return new UrpCameraDepthFrame(camera, resources, info, token, projected);
        }

        internal void Validate(UniversalCameraData current, long executionToken)
        {
            if (!IsValid || !ReferenceEquals(camera, current) || !camera.camera || camera.camera.GetInstanceID() != cameraId
                || frame != Time.frameCount || token != executionToken)
                throw new NotSupportedException("URP camera depth lost its exact current camera/frame/execution receipt.");
        }

        internal void ValidateResources(UniversalResourceData resources)
        {
            if (!Texture.Equals(resources.cameraDepthTexture) || !color.Equals(resources.activeColorTexture)
                || !attachment.Equals(resources.activeDepthTexture))
                throw new NotSupportedException("The current camera's sampled depth or writable attachments changed across its draw interval.");
        }

        internal void ValidateExecution(UniversalCameraData current, long executionToken, TextureUVOrigin depthOrigin, TextureUVOrigin colorOrigin)
        {
            Validate(current, executionToken);
            if (projected) UrpProjectedCameraDepth.ValidateExecution(camera, Texture, color, depthOrigin, colorOrigin);
        }

        internal int Bind(CommandBuffer command, UniversalCameraData current, long executionToken)
        {
            Validate(current, executionToken);
            RTHandle texture = Texture;
            command.SetGlobalTexture(TextureId, texture.nameID);
            return texture.rt ? texture.rt.GetInstanceID() : 0;
        }

        internal int Bind(RasterCommandBuffer command, UniversalCameraData current, long executionToken)
        {
            Validate(current, executionToken);
            command.SetGlobalTexture(TextureId, Texture);
            RTHandle texture = Texture;
            return texture.rt ? texture.rt.GetInstanceID() : 0;
        }

        internal DiagnosticSnapshot Snapshot() => new DiagnosticSnapshot(this);
        internal IReadOnlyDictionary<string, object> Diagnostics() => Snapshot().ToDictionary();

        internal readonly struct DiagnosticSnapshot
        {
            private readonly int frame, cameraId, width, height, slices;
            private readonly long token;
            private readonly TextureDimension dimension;
            private readonly GraphicsFormat format;
            private readonly bool reversedZ;

            internal DiagnosticSnapshot(in UrpCameraDepthFrame depth)
            {
                frame = depth.frame;
                cameraId = depth.cameraId;
                width = depth.width;
                height = depth.height;
                slices = depth.slices;
                token = depth.token;
                dimension = depth.dimension;
                format = depth.format;
                reversedZ = SystemInfo.usesReversedZBuffer;
            }

            internal IReadOnlyDictionary<string, object> ToDictionary() => new Dictionary<string, object> {
                ["Name"] = PreparedRetainedStockDepthInput.TextureName, ["Dimension"] = dimension.ToString(),
                ["Width"] = width, ["Height"] = height, ["EyeSlices"] = slices, ["Samples"] = 1,
                ["Format"] = format.ToString(), ["ReversedZ"] = reversedZ,
                ["CameraInstanceId"] = cameraId, ["Frame"] = frame, ["ExecutionToken"] = token,
                ["SamplingTime"] = "BeforeRenderingTransparents" };
        }
    }

    // Shared by retained stock and the existing preview array-depth checks.
    internal static class UrpProjectedCameraDepth
    {
        internal static void ValidateRecording(RenderGraph graph, UniversalCameraData camera, TextureHandle depth,
            int width, int height, bool requireStereo = false)
            => ValidateRecording(graph.GetTextureDesc(depth), graph.GetRenderTargetInfo(depth), camera, width, height, requireStereo);

        internal static void ValidateRecording(TextureDesc descriptor, RenderTargetInfo info, UniversalCameraData camera,
            int width, int height, bool requireStereo = false)
        {
            bool stereo = camera.xr.enabled;
            if (requireStereo && !stereo || descriptor.name != PreparedRetainedStockDepthInput.TextureName
                || descriptor.dimension != (stereo ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || width <= 1 || height <= 1 || info.volumeDepth != (stereo ? 2 : 1)
                || info.width != width || info.height != height || info.msaaSamples != 1
                || descriptor.bindTextureMS || descriptor.useMipMap || descriptor.useDynamicScaleExplicit
                || info.format != GraphicsFormat.R32_SFloat && descriptor.depthBufferBits == DepthBits.None)
                throw new ShaderInputLayoutException("Current projected depth requires the actual resolved full-camera image with its exact eye count, format and dimensions. "
                    + $"Actual={info.width}x{info.height}/{descriptor.dimension}/slices={info.volumeDepth}/samples={info.msaaSamples}/format={info.format}; "
                    + $"expected={width}x{height}/stereo={stereo}; bindMS={descriptor.bindTextureMS}, mips={descriptor.useMipMap}, explicitDynamic={descriptor.useDynamicScaleExplicit}.");
            if (camera.camera.orthographic || !Finite(camera.camera.nearClipPlane) || !Finite(camera.camera.farClipPlane)
                || camera.camera.nearClipPlane <= 0 || camera.camera.farClipPlane <= camera.camera.nearClipPlane)
                throw new ShaderInputLayoutException("Current projected depth requires the actual finite perspective camera near/far range. "
                    + $"Actual orthographic={camera.camera.orthographic}, near={camera.camera.nearClipPlane:R}, far={camera.camera.farClipPlane:R}.");
            if (stereo) ValidateEyeViewports(camera, width, height);
            else if (!camera.isDefaultViewport || camera.camera.rect != new Rect(0, 0, 1, 1))
                throw new ShaderInputLayoutException("Current projected depth requires the full current single-view camera viewport.");
        }

        internal static void ValidateExecution(UniversalCameraData camera, TextureHandle depth, TextureHandle color,
            TextureUVOrigin depthOrigin, TextureUVOrigin colorOrigin, bool requireStereo = false)
        {
            RTHandle sampled = depth, target = color;
            bool stereo = camera.xr.enabled;
            var dimension = stereo ? TextureDimension.Tex2DArray : TextureDimension.Tex2D;
            int slices = stereo ? 2 : 1;
            if (requireStereo && !stereo || sampled?.rt == null || target?.rt == null
                || sampled.rt.dimension != dimension || sampled.rt.volumeDepth != slices
                || sampled.rt.antiAliasing != 1 || sampled.rt.useMipMap
                || target.rt.dimension != dimension || target.rt.volumeDepth != slices
                || sampled.rt.width != target.rt.width || sampled.rt.height != target.rt.height
                || !FullCurrentCameraAllocation(sampled, sampled.rt.width, sampled.rt.height)
                || !FullCurrentCameraAllocation(target, sampled.rt.width, sampled.rt.height) || depthOrigin != colorOrigin)
                throw new ShaderInputLayoutException("Current projected depth allocation/origin differs from the actual full-eye color projection; packed or substituted depth is unsupported. "
                    + $"Depth={Describe(sampled)}; color={Describe(target)}; depth origin={depthOrigin}, color origin={colorOrigin}; stereo={stereo}.");
            var format = sampled.rt.depthStencilFormat == GraphicsFormat.None ? sampled.rt.graphicsFormat : sampled.rt.depthStencilFormat;
            if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.Sample))
                throw new ShaderInputLayoutException("The current resolved camera depth format is not sampleable on this device: " + format + ".");
            if (stereo) ValidateEyeViewports(camera, sampled.rt.width, sampled.rt.height);
            else if (!camera.isDefaultViewport || camera.camera.rect != new Rect(0, 0, 1, 1))
                throw new ShaderInputLayoutException("Current projected depth requires the full current single-view camera viewport.");
            bool flipped = SystemInfo.graphicsUVStartsAtTop && colorOrigin == TextureUVOrigin.BottomLeft;
            float near = camera.camera.nearClipPlane, far = camera.camera.farClipPlane;
            float z = (SystemInfo.usesReversedZBuffer ? far / near - 1 : 1 - far / near) / far;
            float w = SystemInfo.usesReversedZBuffer ? 1 / far : 1 / near;
            if (!Finite(z) || !Finite(w))
                throw new ShaderInputLayoutException("Current camera depth requires finite retained ZBufferParams.z/w linearization.");
            for (int eye = 0; eye < slices; eye++)
            {
                var source = camera.GetProjectionMatrix(eye); var gpu = PinnedUrpContract.Projection(camera, flipped, eye);
                if (!MatchesProjection(source, gpu, near, far, SystemInfo.usesReversedZBuffer))
                    throw new ShaderInputLayoutException("Current camera depth projection does not match the retained ZBufferParams.z/w linearization. "
                        + $"Eye={eye}, near={near:R}, far={far:R}, reversedZ={SystemInfo.usesReversedZBuffer}, flipped={flipped}, z={z:R}, w={w:R}; "
                        + $"source m22={source[2, 2]:R}, m23={source[2, 3]:R}; GPU m20={gpu[2, 0]:R}, m21={gpu[2, 1]:R}, "
                        + $"m22={gpu[2, 2]:R}, m23={gpu[2, 3]:R}, m30={gpu[3, 0]:R}, m31={gpu[3, 1]:R}, m32={gpu[3, 2]:R}, m33={gpu[3, 3]:R}.");
            }
        }

        private static bool MatchesProjection(Matrix4x4 source, Matrix4x4 gpu, float near, float far, bool reversedZ)
        {
            if (!Finite(near) || !Finite(far) || near <= 0 || far <= near || !PerspectiveDepthRows(source) || !PerspectiveDepthRows(gpu)) return false;
            // Preserve the existing Float32 source construction and D3D reversed-Z
            // remap bounds; an approximate near/far label is not projection proof.
            const double unitRoundoff = 1.0 / 16777216;
            const double constructionRoundoff = 4 * unitRoundoff / (1 - 4 * unitRoundoff);
            double range = (double)far - near;
            double source22 = -((double)far + near) / range, source23 = -2 * (double)far * near / range;
            if (Math.Abs(source[2, 2] - source22) > constructionRoundoff * Math.Abs(source22)
                || Math.Abs(source[2, 3] - source23) > constructionRoundoff * Math.Abs(source23)) return false;
            double gpu22 = (reversedZ ? -source[2, 2] - 1.0 : source[2, 2] - 1.0) * 0.5;
            double gpu23 = (reversedZ ? -source[2, 3] : source[2, 3]) * 0.5;
            return Math.Abs(gpu[2, 2] - gpu22) <= unitRoundoff * Math.Abs(gpu22) + float.Epsilon
                && Math.Abs(gpu[2, 3] - gpu23) <= float.Epsilon;
        }

        private static bool PerspectiveDepthRows(Matrix4x4 projection)
            => projection[2, 0] == 0 && projection[2, 1] == 0 && projection[3, 0] == 0 && projection[3, 1] == 0
                && projection[3, 2] == -1 && projection[3, 3] == 0
                && Finite(projection[2, 2]) && Finite(projection[2, 3]) && projection[2, 3] != 0;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static void ValidateEyeViewports(UniversalCameraData camera, int width, int height)
        {
            var expected = new Rect(0, 0, width, height);
            if (!camera.xr.enabled || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2
                || camera.camera.rect != new Rect(0, 0, 1, 1)
                || camera.cameraTargetDescriptor.width != width || camera.cameraTargetDescriptor.height != height
                || camera.xr.GetViewport(0) != expected || camera.xr.GetViewport(1) != expected
                || camera.xr.GetTextureArraySlice(0) != 0 || camera.xr.GetTextureArraySlice(1) != 1)
                throw new ShaderInputLayoutException("Current stereo capture requires full matched native eye viewports and layers0/1. "
                    + $"Attachment={width}x{height}; descriptor={camera.cameraTargetDescriptor.width}x{camera.cameraTargetDescriptor.height}; "
                    + $"viewports={camera.xr.GetViewport(0)},{camera.xr.GetViewport(1)}; camera rect={camera.camera.rect}.");
        }

        private static string Describe(RTHandle handle)
            => handle?.rt == null ? "unavailable" : handle.rt.dimension + " " + handle.rt.width + "x" + handle.rt.height
                + "/slices=" + handle.rt.volumeDepth + "/samples=" + handle.rt.antiAliasing + "/format=" + handle.rt.graphicsFormat
                + "/mips=" + handle.rt.useMipMap + "/dynamic=" + handle.rt.useDynamicScale + "/explicitDynamic=" + handle.rt.useDynamicScaleExplicit
                + "/useScaling=" + handle.useScaling + "/scale=" + handle.rtHandleProperties.rtHandleScale
                + "/viewport=" + handle.rtHandleProperties.currentViewportSize + "/targetSize=" + handle.rtHandleProperties.currentRenderTargetSize;

        internal static bool FullCurrentCameraAllocation(RTHandle texture, int width, int height)
            => texture != null && texture.rt && texture.rt.width == width && texture.rt.height == height
                && !texture.rt.useDynamicScaleExplicit
                && (!texture.rt.useDynamicScale || ScalableBufferManager.widthScaleFactor == 1 && ScalableBufferManager.heightScaleFactor == 1)
                && (!texture.useScaling || texture.rtHandleProperties.currentViewportSize == new Vector2Int(width, height)
                    && texture.rtHandleProperties.currentRenderTargetSize == new Vector2Int(width, height)
                    && texture.GetScaledSize(texture.rtHandleProperties.currentViewportSize) == new Vector2Int(width, height)
                    && texture.rtHandleProperties.rtHandleScale.x == 1 && texture.rtHandleProperties.rtHandleScale.y == 1);
    }
}
