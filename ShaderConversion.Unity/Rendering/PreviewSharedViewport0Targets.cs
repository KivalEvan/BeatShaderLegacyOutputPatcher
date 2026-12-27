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
        private sealed partial class Pass
        {
            // URP imports the XR swapchain as separate color/depth roles whose wrappers
            // may both name xr.renderTarget. A backbuffer label or shared wrapper does
            // not determine dimensionality, attachment role or effective scaling.
            private sealed class SharedViewport0TargetState : ISharedViewport0Targets
            {
                private readonly UniversalCameraData camera;
                private readonly TextureHandle color, depth;
                private readonly RenderTargetInfo colorInfo, depthInfo;
                private readonly AttachmentLayout colorLayout, depthLayout;
                private readonly RenderTextureDescriptor cameraDescriptor, xrDescriptor;
                private readonly RenderTargetIdentifier xrTarget;
                private readonly bool backBuffer, allowsDynamicResolution;
                private readonly int frame;
                private string observedStage = "Recording";
                private float observedWidthScale, observedHeightScale;
                private RenderTextureDescriptor observedCameraDescriptor, observedXrDescriptor;
                private RenderTargetIdentifier observedXrTarget;
                private bool observedAllowsDynamicResolution, observedSharedHandle, observedTwoEye;
                private int observedFrame, observedLeftSlice, observedRightSlice;
                private Rect observedLeftViewport, observedRightViewport;
                private HandleObservation observedColor, observedDepth;
                private RTHandle uploadedColor, uploadedDepth;
                private RenderTexture uploadedColorTexture, uploadedDepthTexture;
                private RenderTargetIdentifier uploadedColorId, uploadedDepthId;
                private RenderTextureDescriptor uploadedColorDescriptor, uploadedDepthDescriptor;
                private bool uploaded, uploadedColorHasTexture, uploadedDepthHasTexture;

                internal SharedViewport0TargetState(UniversalCameraData camera, TextureHandle color, TextureHandle depth,
                    RenderTargetInfo colorInfo, RenderTargetInfo depthInfo, AttachmentLayout colorLayout, AttachmentLayout depthLayout, bool backBuffer)
                {
                    this.camera = camera; this.color = color; this.depth = depth; this.colorInfo = colorInfo; this.depthInfo = depthInfo;
                    this.colorLayout = colorLayout; this.depthLayout = depthLayout; this.backBuffer = backBuffer;
                    frame = Time.frameCount; allowsDynamicResolution = camera.camera.allowDynamicResolution;
                    cameraDescriptor = camera.cameraTargetDescriptor; xrDescriptor = camera.xr.renderTargetDesc; xrTarget = camera.xr.renderTarget;
                    ObserveCurrent(camera);
                }

                internal void ValidateRecording()
                {
                    Require(camera.xr.enabled && camera.xr.singlePassEnabled && camera.xr.viewCount == 2,
                        "the actual current camera is not paired single-pass XR");
                    Require(colorInfo.width > 1 && colorInfo.height > 1 && colorInfo.volumeDepth == 2
                        && depthInfo.width == colorInfo.width && depthInfo.height == colorInfo.height && depthInfo.volumeDepth == 2
                        && depthInfo.msaaSamples == colorInfo.msaaSamples && colorInfo.msaaSamples >= 1,
                        "recorded color/depth role dimensions, layers or sample counts differ");
                    Require(colorLayout.Dimension == TextureDimension.Tex2DArray && depthLayout.Dimension == TextureDimension.Tex2DArray,
                        "recorded attachment roles are not Texture2DArray");
                    Require(colorInfo.format != GraphicsFormat.None && !GraphicsFormatUtility.IsDepthFormat(colorInfo.format)
                        && depthInfo.format != GraphicsFormat.None && GraphicsFormatUtility.IsDepthFormat(depthInfo.format),
                        "recorded color/depth role formats are unavailable or inverted");
                    ValidateCurrent(camera);
                }

                private void ObserveCurrent(UniversalCameraData current)
                {
                    observedFrame = Time.frameCount;
                    observedTwoEye = current.xr.enabled && current.xr.singlePassEnabled && current.xr.viewCount == 2;
                    observedLeftViewport = observedTwoEye ? current.xr.GetViewport(0) : default;
                    observedRightViewport = observedTwoEye ? current.xr.GetViewport(1) : default;
                    observedLeftSlice = observedTwoEye ? current.xr.GetTextureArraySlice(0) : -1;
                    observedRightSlice = observedTwoEye ? current.xr.GetTextureArraySlice(1) : -1;
                    observedWidthScale = ScalableBufferManager.widthScaleFactor; observedHeightScale = ScalableBufferManager.heightScaleFactor;
                    observedCameraDescriptor = current.cameraTargetDescriptor; observedXrDescriptor = current.xr.renderTargetDesc;
                    observedXrTarget = current.xr.renderTarget; observedAllowsDynamicResolution = current.camera.allowDynamicResolution;
                }

                private void ValidateCurrent(UniversalCameraData current)
                {
                    ObserveCurrent(current);
                    Require(ReferenceEquals(camera, current) && frame == Time.frameCount
                        && DescriptorsMatch(current.cameraTargetDescriptor, cameraDescriptor)
                        && DescriptorsMatch(current.xr.renderTargetDesc, xrDescriptor) && current.xr.renderTarget.Equals(xrTarget)
                        && current.camera.allowDynamicResolution == allowsDynamicResolution,
                        "camera/frame, XR target identifier or complete target descriptors changed after recording");
                    Require(UnitHardwareScale(colorLayout.UseDynamicScale || colorLayout.UseDynamicScaleExplicit
                        || depthLayout.UseDynamicScale || depthLayout.UseDynamicScaleExplicit),
                        "a recorded dynamically scaled attachment has non-unit effective hardware scale");
                    ValidateEyeViewports(current, colorInfo.width, colorInfo.height);
                }

                public void ValidateUpload(UniversalCameraData current)
                {
                    observedStage = "Upload"; ValidateCurrent(current);
                    RTHandle c = color, d = depth;
                    ObserveHandles(c, d);
                    ValidateRole(c, colorInfo, false); ValidateRole(d, depthInfo, true);
                    if (uploaded)
                    {
                        Require(SameUploadedTargets(c, d), "actual attachment identities changed between controlled uploads");
                        return;
                    }
                    uploadedColor = c; uploadedDepth = d; uploadedColorTexture = c.rt; uploadedDepthTexture = d.rt;
                    uploadedColorHasTexture = c.rt; uploadedDepthHasTexture = d.rt;
                    uploadedColorId = c.nameID; uploadedDepthId = d.nameID;
                    if (c.rt) uploadedColorDescriptor = c.rt.descriptor;
                    if (d.rt) uploadedDepthDescriptor = d.rt.descriptor;
                    uploaded = true;
                }

                internal void ValidateSubmission(UniversalCameraData current)
                {
                    observedStage = "Submission"; ValidateCurrent(current);
                    RTHandle c = color, d = depth;
                    ObserveHandles(c, d);
                    Require(SameUploadedTargets(c, d), "actual color/depth wrappers, allocations or descriptors changed after upload");
                    ValidateRole(c, colorInfo, false); ValidateRole(d, depthInfo, true);
                }

                private bool SameUploadedTargets(RTHandle c, RTHandle d)
                    => uploaded && c != null && d != null && ReferenceEquals(c, uploadedColor) && ReferenceEquals(d, uploadedDepth)
                        && ReferenceEquals(c.rt, uploadedColorTexture) && ReferenceEquals(d.rt, uploadedDepthTexture)
                        && (bool)c.rt == uploadedColorHasTexture && (bool)d.rt == uploadedDepthHasTexture
                        && c.nameID.Equals(uploadedColorId) && d.nameID.Equals(uploadedDepthId)
                        && (!c.rt || DescriptorsMatch(c.rt.descriptor, uploadedColorDescriptor))
                        && (!d.rt || DescriptorsMatch(d.rt.descriptor, uploadedDepthDescriptor));

                // Unity 6000.3's descriptor only inherits Equals(object). Compare all fields,
                // including the complete creation flags, without boxing either descriptor.
                private static bool DescriptorsMatch(RenderTextureDescriptor left, RenderTextureDescriptor right)
                    => left.width == right.width && left.height == right.height && left.msaaSamples == right.msaaSamples
                        && left.volumeDepth == right.volumeDepth && left.mipCount == right.mipCount
                        && left.graphicsFormat == right.graphicsFormat && left.stencilFormat == right.stencilFormat
                        && left.depthStencilFormat == right.depthStencilFormat && left.dimension == right.dimension
                        && left.shadowSamplingMode == right.shadowSamplingMode && left.vrUsage == right.vrUsage
                        && left.flags == right.flags && left.memoryless == right.memoryless;

                private void ValidateRole(RTHandle handle, RenderTargetInfo info, bool isDepth)
                {
                    Require(handle != null, isDepth ? "depth role has no actual RTHandle" : "color role has no actual RTHandle");
                    if (handle.rt)
                    {
                        var texture = handle.rt;
                        Require(texture.dimension == TextureDimension.Tex2DArray && texture.volumeDepth == 2
                            && texture.width == info.width && texture.height == info.height && texture.antiAliasing == info.msaaSamples
                            && (isDepth ? texture.depthStencilFormat : texture.graphicsFormat) == info.format
                            && UnitHardwareScale(texture.useDynamicScale || texture.useDynamicScaleExplicit)
                            && FullTextureAllocation(handle, info.width, info.height)
                            && (!handle.useScaling || handle.rtHandleProperties.currentRenderTargetSize == new Vector2Int(info.width, info.height)
                                && handle.GetScaledSize(handle.rtHandleProperties.currentViewportSize) == new Vector2Int(info.width, info.height)
                                && handle.rtHandleProperties.rtHandleScale.x == 1 && handle.rtHandleProperties.rtHandleScale.y == 1),
                            isDepth ? "depth actual allocation/format/effective viewport does not match its recorded full array role"
                                : "color actual allocation/format/effective viewport does not match its recorded full array role");
                        return;
                    }
                    // Version-matched URP SetupTargetHandles/ImportBackBuffers supplies
                    // these opaque wrappers and role metadata directly from this XR pass.
                    GraphicsFormat format = isDepth ? xrDescriptor.depthStencilFormat : xrDescriptor.graphicsFormat;
                    if (isDepth && format == GraphicsFormat.None) format = SystemInfo.GetGraphicsFormat(DefaultFormat.DepthStencil);
                    Require(handle.nameID.Equals(xrTarget) && !handle.useScaling
                        && UnitHardwareScale(xrDescriptor.useDynamicScale || xrDescriptor.useDynamicScaleExplicit)
                        && xrDescriptor.dimension == TextureDimension.Tex2DArray && xrDescriptor.volumeDepth == 2
                        && xrDescriptor.width == info.width && xrDescriptor.height == info.height
                        && xrDescriptor.msaaSamples == info.msaaSamples && format == info.format,
                        isDepth ? "depth opaque wrapper is not the exact current XR target and recorded attachment role"
                            : "color opaque wrapper is not the exact current XR target and recorded attachment role");
                }

                private void ObserveHandles(RTHandle colorHandle, RTHandle depthHandle)
                {
                    observedColor = new HandleObservation(colorHandle); observedDepth = new HandleObservation(depthHandle);
                    observedSharedHandle = colorHandle != null && ReferenceEquals(colorHandle, depthHandle);
                }

                public IReadOnlyDictionary<string, object> Diagnostics()
                    => new Dictionary<string, object>
                    {
                        ["Stage"] = observedStage, ["RecordedFrame"] = frame, ["ObservedFrame"] = observedFrame,
                        ["TwoEye"] = observedTwoEye,
                        ["EyeViewports"] = new[] { observedLeftViewport.ToString(), observedRightViewport.ToString() },
                        ["EyeLayers"] = new[] { observedLeftSlice, observedRightSlice },
                        ["BackBufferFlag"] = backBuffer, ["CameraAllowsDynamicResolution"] = allowsDynamicResolution,
                        ["HardwareScale"] = new[] { observedWidthScale, observedHeightScale },
                        ["CurrentCameraAllowsDynamicResolution"] = observedAllowsDynamicResolution,
                        ["CurrentCameraDescriptor"] = Descriptor(observedCameraDescriptor),
                        ["CurrentXrTargetIdentifier"] = observedXrTarget.ToString(), ["CurrentXrDescriptor"] = Descriptor(observedXrDescriptor),
                        ["CameraDescriptor"] = Descriptor(cameraDescriptor), ["XrTargetIdentifier"] = xrTarget.ToString(),
                        ["XrTargetDescriptor"] = Descriptor(xrDescriptor),
                        ["ColorRole"] = Role(colorInfo, colorLayout), ["DepthRole"] = Role(depthInfo, depthLayout),
                        ["ColorHandle"] = observedColor.Diagnostics(), ["DepthHandle"] = observedDepth.Diagnostics(),
                        ["SharedHandle"] = observedSharedHandle, ["UploadObserved"] = uploaded
                    };

                private static object Descriptor(RenderTextureDescriptor desc) => new Dictionary<string, object>
                {
                    ["Width"] = desc.width, ["Height"] = desc.height, ["Layers"] = desc.volumeDepth,
                    ["Dimension"] = desc.dimension.ToString(), ["Samples"] = desc.msaaSamples,
                    ["ColorFormat"] = desc.graphicsFormat.ToString(), ["DepthFormat"] = desc.depthStencilFormat.ToString(),
                    ["UseDynamicScale"] = desc.useDynamicScale, ["UseDynamicScaleExplicit"] = desc.useDynamicScaleExplicit
                };
                private static object Role(RenderTargetInfo info, AttachmentLayout layout) => new Dictionary<string, object>
                {
                    ["Width"] = info.width, ["Height"] = info.height, ["Layers"] = info.volumeDepth,
                    ["Samples"] = info.msaaSamples, ["Format"] = info.format.ToString(), ["Dimension"] = layout.Dimension.ToString(),
                    ["UseDynamicScale"] = layout.UseDynamicScale, ["UseDynamicScaleExplicit"] = layout.UseDynamicScaleExplicit
                };
                // Capture only values in the render callback; build diagnostic dictionaries
                // on demand, without allocating nested logs for every frame or draw.
                private readonly struct HandleObservation
                {
                    private readonly bool exists, hasTexture, scaling;
                    private readonly RenderTargetIdentifier identifier;
                    private readonly RenderTextureDescriptor descriptor;
                    private readonly Vector2Int viewport, targetSize;
                    private readonly Vector4 scale;
                    internal HandleObservation(RTHandle handle)
                    {
                        exists = handle != null; hasTexture = handle != null && handle.rt; scaling = handle != null && handle.useScaling;
                        identifier = handle?.nameID ?? default; descriptor = hasTexture ? handle.rt.descriptor : default;
                        viewport = scaling ? handle.rtHandleProperties.currentViewportSize : default;
                        targetSize = scaling ? handle.rtHandleProperties.currentRenderTargetSize : default;
                        scale = scaling ? handle.rtHandleProperties.rtHandleScale : default;
                    }
                    internal object Diagnostics() => !exists ? null : new Dictionary<string, object>
                    {
                        ["Identifier"] = identifier.ToString(), ["HasRenderTexture"] = hasTexture, ["UseScaling"] = scaling,
                        ["Descriptor"] = hasTexture ? Descriptor(descriptor) : null,
                        ["CurrentViewport"] = scaling ? (object)viewport.ToString() : null,
                        ["CurrentTargetSize"] = scaling ? (object)targetSize.ToString() : null,
                        ["Scale"] = scaling ? (object)scale.ToString() : null
                    };
                }
                private static bool UnitHardwareScale(bool applies)
                    => !applies || ScalableBufferManager.widthScaleFactor == 1 && ScalableBufferManager.heightScaleFactor == 1;

                private static void Require(bool valid, string reason)
                { if (!valid) throw new ShaderInputLayoutException("Shared viewport0 target witness: " + reason + "."); }
            }
        }
    }
}
