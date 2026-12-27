using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private bool preparedCameraBuffersComplete;
        private UniversalCameraData captureCameraProducer;
        private int captureCameraProducerId;
        private RenderTexture captureCameraResource;
        private int captureCameraFrame = -1, captureCameraEyeWidth, captureCameraHeight, captureCameraEyes;
        private int captureCameraWrittenFrame = -1, captureCameraWrittenBanks;
        private Matrix4x4 captureCameraView0, captureCameraView1, captureCameraProjection0, captureCameraProjection1;
        private bool captureCameraFlipped;

        private void InitializePreparedCaptureCameraInputs()
        {
            var proof = contract.PreparedCaptureCamera;
            if (proof == null) return;
            proof.Validate(contract, Copy);
            foreach (var layout in proof.AllBanks)
            {
                if (buffers.Any(buffer => buffer.Contract.Name == layout.Name))
                    throw new NotSupportedException("A certified capture camera alias already has another buffer owner.");
                var buffer = new Buffer { Contract = layout, Words = new Vector4[layout.Bytes / 16], PreparedCurrentCamera = true };
                buffer.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, buffer.Words.Length, 16); buffers.Add(buffer);
                Copy.SetConstantBuffer(Shader.PropertyToID(layout.Name), buffer.Gpu, 0, layout.Bytes);
                buffer.PreparedCameraHandle = Copy.GetConstantBuffer(layout.Name);
                if (buffer.PreparedCameraHandle.Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("The private capture Material did not retain its exact camera alias buffer.");
            }
            preparedCameraBuffersComplete = true; ValidatePreparedCaptureCameraHandles();
        }
        private void ValidatePreparedCaptureCameraHandles()
        {
            if (!RequiresStructuralValidation) return;
            var proof = contract.PreparedCaptureCamera;
            if (proof == null) return;
            int count = 0;
            foreach (var buffer in buffers)
                if (buffer.PreparedCurrentCamera)
                {
                    count++;
                    if (!Copy || buffer.Gpu == null || !proof.AllBanks.Contains(buffer.Contract)
                        || buffer.PreparedCameraHandle.Equals(default(GraphicsBufferHandle))
                        || !Copy.GetConstantBuffer(buffer.Contract.Name).Equals(buffer.PreparedCameraHandle))
                        throw new NotSupportedException("A capture camera alias lost its owned buffer handle before recording/submission.");
                }
            if (preparedCameraBuffersComplete && count != proof.AllBanks.Count)
                throw new NotSupportedException("A certified capture camera alternative lost its complete alias allocation.");
        }
        private void RebindPreparedCaptureCameraBuffers()
        {
            if (contract.PreparedCaptureCamera == null) return;
            foreach (var buffer in buffers)
                if (buffer.PreparedCurrentCamera)
                {
                    Copy.SetConstantBuffer(Shader.PropertyToID(buffer.Contract.Name), buffer.Gpu, 0, buffer.Contract.Bytes);
                    if (RequiresStructuralValidation && !Copy.GetConstantBuffer(buffer.Contract.Name).Equals(buffer.PreparedCameraHandle))
                        throw new NotSupportedException("Capture camera buffer identity changed after the owned property-sheet reset.");
                }
        }
        private void ValidatePreparedCaptureCameraInputs()
        {
            if (!RequiresStructuralValidation) return;
            if (contract.PreparedCaptureCamera == null) return;
            contract.PreparedCaptureCamera.Validate(contract, Copy);
            ValidatePreparedCaptureCameraHandles();
        }

        private void ValidatePreparedCaptureCameraAndPublishedCopy()
        {
            if (!RequiresStructuralValidation) return;
            var slot = contract.PreparedNamedCaptureSlot;
            slot.ValidateSource();
            contract.PreparedCaptureCamera.ValidateAfterSource(contract, Copy);
            ValidatePreparedCaptureCameraHandles();
            slot.ValidatePublishedCopyAfterSource(Copy);
        }

        // Called only from the actual existing named-copy preparation, after its
        // resolved attachment, uniform eye viewports and owned target are checked.
        internal void ObservePreparedCaptureCameraProducer(UniversalCameraData camera, int eyeWidth, int height, RenderTexture resource)
        {
            if (contract.PreparedCaptureCamera == null) return;
            ValidatePreparedCaptureCameraAndPublishedCopy();
            if (camera == null) throw new ArgumentNullException(nameof(camera));
            int eyes = camera.xr.enabled ? 2 : 1;
            bool newLayout = captureCameraResource != resource || captureCameraEyeWidth != eyeWidth
                || captureCameraHeight != height || captureCameraEyes != eyes;
            if (!camera.camera || !resource || !resource.IsCreated())
                throw new NotSupportedException("Capture camera fields need a live current producer and retained texture.");
            bool array = contract.Capture.TextureDimension == 5;
            if ((RequiresStructuralValidation || newLayout) && (!preparedCameraBuffersComplete || !camera.camera.isActiveAndEnabled
                || camera.renderType != CameraRenderType.Base || camera.xr.enabled && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2
                    || camera.xr.supportsFoveatedRendering)
                || eyeWidth <= 1 || height <= 1 || !resource || !resource.IsCreated()
                || resource.dimension != (array ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || resource.volumeDepth != (array ? 2 : 1) || array && eyes != 2
                || !contract.UsesNativeUrpSceneColor && (resource.width != checked(eyeWidth * (array ? 1 : eyes)) || resource.height != height) || resource.antiAliasing != 1
                || resource.useMipMap || resource.useDynamicScale || resource.useDynamicScaleExplicit))
                throw new NotSupportedException("Capture camera fields need the actual current scene image and its certified physical-eye layout.");
            if (captureCameraFrame == Time.frameCount)
            {
                if (!ReferenceEquals(captureCameraProducer, camera) || captureCameraResource != resource
                    || captureCameraEyeWidth != eyeWidth || captureCameraHeight != height || captureCameraEyes != eyes)
                    throw new NotSupportedException("A native capture camera producer changed after its first same-frame preparation.");
                ValidateRecordedCaptureCamera(camera); return;
            }
            captureCameraProducer = camera; captureCameraResource = resource;
            captureCameraFrame = Time.frameCount; captureCameraEyeWidth = eyeWidth; captureCameraHeight = height; captureCameraEyes = eyes;
            if (RequiresStructuralValidation)
            { captureCameraView0 = camera.GetViewMatrix(0); captureCameraView1 = eyes == 2 ? camera.GetViewMatrix(1) : captureCameraView0; }
            captureCameraProducerId = camera.camera.GetInstanceID();
            captureCameraWrittenFrame = -1;
        }
        private void ValidateRecordedCaptureCamera(UniversalCameraData camera)
        {
            if (contract.PreparedCaptureCamera == null) return;
            if (!RequiresStructuralValidation)
            {
                if (camera == null || !ReferenceEquals(captureCameraProducer, camera) || captureCameraFrame != Time.frameCount
                    || !camera.camera || !captureCameraResource || !captureCameraResource.IsCreated())
                    throw new NotSupportedException("Capture camera aliases require their live current-frame producer and texture.");
                return;
            }
            ValidatePreparedCaptureCameraAndPublishedCopy();
            var expectedViewport = new Rect(0, 0, captureCameraEyeWidth, captureCameraHeight);
            if (camera == null || !ReferenceEquals(captureCameraProducer, camera) || captureCameraFrame != Time.frameCount
                || !camera.camera || !camera.camera.isActiveAndEnabled || !captureCameraResource || !captureCameraResource.IsCreated()
                || captureCameraEyes != (camera.xr.enabled ? 2 : 1) || camera.renderType != CameraRenderType.Base
                || camera.camera.rect != new Rect(0, 0, 1, 1) || camera.camera.allowDynamicResolution
                || !contract.UsesNativeUrpSceneColor && (camera.cameraTargetDescriptor.useDynamicScale || camera.cameraTargetDescriptor.useDynamicScaleExplicit)
                || contract.UsesNativeUrpSceneColor && (ScalableBufferManager.widthScaleFactor != 1 || ScalableBufferManager.heightScaleFactor != 1)
                || camera.cameraTargetDescriptor.width != captureCameraEyeWidth || camera.cameraTargetDescriptor.height != captureCameraHeight
                || camera.xr.enabled && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2 || camera.xr.supportsFoveatedRendering
                    || camera.xr.GetViewport(0) != expectedViewport || camera.xr.GetViewport(1) != expectedViewport
                    || camera.xr.GetTextureArraySlice(0) != 0 || camera.xr.GetTextureArraySlice(1) != 1)
                || !contract.UsesNativeUrpSceneColor && (captureCameraResource.width != captureCameraEyeWidth
                    * (contract.Capture.TextureDimension == 5 ? 1 : captureCameraEyes) || captureCameraResource.height != captureCameraHeight)
                || !camera.GetViewMatrix(0).Equals(captureCameraView0)
                || !(captureCameraEyes == 2 ? camera.GetViewMatrix(1) : camera.GetViewMatrix(0)).Equals(captureCameraView1))
                throw new NotSupportedException("Capture camera view/resource/physical-eye/frame changed after native recording.");
        }
        private void BeginPreparedCaptureCameraUpload(UniversalCameraData camera)
        {
            if (contract.PreparedCaptureCamera == null) return;
            ValidateRecordedCaptureCamera(camera); captureCameraWrittenBanks = 0; captureCameraWrittenFrame = -1;
        }
        private void FillPreparedCaptureCameraBuffer(Buffer buffer, Matrix4x4[] views, Matrix4x4[] projections, bool projectionFlipped)
        {
            if (RequiresStructuralValidation && (contract.PreparedCaptureCamera == null || !contract.PreparedCaptureCamera.AllBanks.Contains(buffer.Contract)))
                throw new NotSupportedException("Capture camera upload belongs to another exact bank/certificate.");
            foreach (var field in buffer.Contract.Fields)
                for (int eye = 0; eye < 2; eye++)
                {
                    if (field.Name == "unity_StereoMatrixV" || field.Name == "unity_StereoMatrixVP" || field.Name == "unity_StereoMatrixInvV")
                    {
                        var matrix = field.Name == "unity_StereoMatrixV" ? views[eye]
                            : field.Name == "unity_StereoMatrixInvV" ? views[eye].inverse : projections[eye] * views[eye];
                        for (int column = 0; column < 4; column++) buffer.Words[(field.Offset + eye * 64) / 16 + column] = matrix.GetColumn(column);
                    }
                    else if (field.Name == "unity_StereoWorldSpaceCameraPos")
                        Put(buffer.Words, field.Offset + eye * 16, 3, views[eye].inverse.GetColumn(3));
                    else if (field.Name == "unity_StereoScaleOffset")
                    {
                        float scale = 1f / captureCameraEyes;
                        // Counter only the active render target's projection flip for
                        // the proved grab varying. Leave raster position and eye X unchanged.
                        bool flip = projectionFlipped && captureCameraEyes == 2 && contract.PreparedCaptureCamera.CorrectPackedGrabProjectionFlip;
                        Put(buffer.Words, field.Offset + eye * 16, 4,
                            new Vector4(scale, flip ? -1f : 1f, captureCameraEyes == 2 ? eye * scale : 0, flip ? 1f : 0f));
                    }
                    else throw new NotSupportedException("A certified capture camera field lost its exact current producer.");
                }
            captureCameraWrittenBanks++;
        }
        private void CompletePreparedCaptureCameraUpload(UniversalCameraData camera, bool flipped, Matrix4x4[] projections)
        {
            if (contract.PreparedCaptureCamera == null) return;
            ValidateRecordedCaptureCamera(camera);
            if (captureCameraWrittenBanks != contract.PreparedCaptureCamera.AllBanks.Count)
                throw new NotSupportedException("Not every certified capture camera alternative was uploaded.");
            if (RequiresStructuralValidation)
            { captureCameraProjection0 = projections[0]; captureCameraProjection1 = projections[1]; captureCameraFlipped = flipped; }
            captureCameraWrittenFrame = Time.frameCount;
            ValidatePreparedCaptureCameraDelivery(camera.camera);
        }
        internal void ValidatePreparedCaptureCameraDelivery(Camera camera)
        {
            if (contract.PreparedCaptureCamera == null) return;
            ValidateRecordedCaptureCamera(captureCameraProducer);
            if (captureCameraWrittenFrame != Time.frameCount || camera != captureCameraProducer.camera
                || RequiresStructuralValidation && (!PinnedUrpContract.Projection(captureCameraProducer, captureCameraFlipped, 0).Equals(captureCameraProjection0)
                || !(captureCameraEyes == 2 ? PinnedUrpContract.Projection(captureCameraProducer, captureCameraFlipped, 1)
                    : PinnedUrpContract.Projection(captureCameraProducer, captureCameraFlipped, 0)).Equals(captureCameraProjection1)))
                throw new NotSupportedException("Capture camera aliases have no unchanged completed current camera/projection upload before stock submission.");
        }
    }
}
