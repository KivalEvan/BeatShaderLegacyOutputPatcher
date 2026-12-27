using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // One admitted mono camera owns these buffers. Only private aliases are
    // command-bound; shared Materials and Unity's native stereo globals stay untouched.
    internal sealed class PreviewPreparedMonoCameraInputs
    {
        private sealed class Bank
        {
            internal RuntimeBufferPlan Plan;
            internal GraphicsBuffer Buffer;
            internal Vector4[] Words;
            internal int Id;
        }
        private readonly Camera target;
        private readonly Bank[] banks;
        private readonly GraphicsBuffer[] buffers;
        private readonly PreparedMonoRendererListReceipt rendererList;
        private readonly PreparedMonoDirectDrawReceipt directDraw;
        private readonly bool retainedCapture;
        private UniversalCameraData producer;
        private long uploadedExecution;
        private int uploadedFrame = -1, users, queuedFrame = -1;
        private bool retired, bound, released;
        internal IReadOnlyList<GraphicsBuffer> Buffers => buffers;

        // Source role/getter/Material/renderer/no-shadow admission belongs to the
        // existing root. This constructor adds the separate mono data capability.
        internal PreviewPreparedMonoCameraInputs(PreparedMonoCameraArtifact artifact, Camera target, Material copy, Shader loadedMonoShader)
            : this(artifact, target, copy, loadedMonoShader, null) { }

        internal PreviewPreparedMonoCameraInputs(PreparedMonoCameraArtifact artifact, Camera target, Material copy, Shader loadedMonoShader,
            PreparedMonoRendererListReceipt rendererList, PreparedMonoDirectDrawReceipt directDraw = null)
        {
            if (artifact == null || !target) throw new ArgumentNullException();
            PinnedUrpContract.Validate(); artifact.RequireConfiguredCopy(copy, loadedMonoShader);
            rendererList?.RequireBinding(artifact, target, copy, loadedMonoShader);
            if (rendererList != null && directDraw != null) throw new ArgumentException("A mono binding needs one exact submission authority.");
            directDraw?.RequireBinding(artifact, target, copy, loadedMonoShader);
            this.target = target; this.rendererList = rendererList; this.directDraw = directDraw;
            retainedCapture = artifact.Proof.RetainedCapture != null;
            banks = new Bank[artifact.Proof.Banks.Count]; buffers = new GraphicsBuffer[banks.Length];
            try
            {
                for (int index = 0; index < banks.Length; index++)
                {
                    var plan = artifact.Proof.Banks[index];
                    var bank = new Bank { Plan = plan, Id = Shader.PropertyToID(plan.BindingName), Words = new Vector4[plan.ByteSize / 16] };
                    banks[index] = bank; bank.Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, bank.Words.Length, 16);
                    buffers[index] = bank.Buffer;
                }
            }
            catch { foreach (var bank in banks) bank?.Buffer?.Dispose(); throw; }
        }

        internal void Upload(CommandBuffer command, UniversalCameraData camera, bool targetFlipped, long execution)
        {
            RequireCamera(camera);
            rendererList?.Validate(camera, execution); directDraw?.Validate(camera, execution);
            if (execution <= uploadedExecution || users != 0 || bound)
                throw new NotSupportedException("Mono camera aliases cannot change while an earlier submission retains them.");
            var view = camera.GetViewMatrix(0);
            var rawProjection = camera.GetProjectionMatrix(0);
            var gpuProjection = PinnedUrpContract.Projection(camera, targetFlipped, 0);
            var inverseView = view.inverse; var inverseRawProjection = rawProjection.inverse;
            var inverseGpuProjection = gpuProjection.inverse; var viewProjection = gpuProjection * view;
            var inverseViewProjection = viewProjection.inverse;
            RequireFinite(view); RequireFinite(rawProjection); RequireFinite(gpuProjection);
            RequireFinite(inverseView); RequireFinite(inverseRawProjection); RequireFinite(inverseGpuProjection); RequireFinite(inverseViewProjection);
            if (view.determinant == 0 || rawProjection.determinant == 0 || gpuProjection.determinant == 0)
                throw new NotSupportedException("Mono camera aliases require actual invertible view and projection matrices.");
            foreach (var bank in banks)
            {
                if (retainedCapture) FillRetainedCapture(bank, camera, targetFlipped, viewProjection, inverseView);
                else for (int index = 0; index < bank.Plan.Parameters.Count; index++)
                {
                    var field = bank.Plan.Parameters[index];
                    for (int eye = 0; eye < 2; eye++)
                    {
                        if (field.Semantic == "unity_StereoWorldSpaceCameraPos")
                        {
                            var position = inverseView.GetColumn(3);
                            bank.Words[field.ByteOffset / 16 + eye] = new Vector4(position.x, position.y, position.z, 0);
                            continue;
                        }
                        Matrix4x4 matrix;
                        switch (field.Semantic)
                        {
                            case "unity_StereoMatrixP": matrix = gpuProjection; break;
                            case "unity_StereoMatrixInvP": matrix = inverseGpuProjection; break;
                            case "unity_StereoMatrixV": matrix = view; break;
                            case "unity_StereoMatrixInvV": matrix = inverseView; break;
                            case "unity_StereoMatrixVP": matrix = viewProjection; break;
                            case "unity_StereoMatrixInvVP": matrix = inverseViewProjection; break;
                            case "unity_StereoCameraProjection": matrix = rawProjection; break;
                            case "unity_StereoCameraInvProjection": matrix = inverseRawProjection; break;
                            default: throw new NotSupportedException("The admitted mono camera plan lost its exact producer.");
                        }
                        for (int column = 0; column < 4; column++) bank.Words[field.ByteOffset / 16 + eye * 4 + column] = matrix.GetColumn(column);
                    }
                }
                command.SetBufferData(bank.Buffer, bank.Words);
            }
            producer = camera; uploadedFrame = Time.frameCount; uploadedExecution = execution;
        }

        private static void FillRetainedCapture(Bank bank, UniversalCameraData camera, bool flipped, Matrix4x4 viewProjection, Matrix4x4 inverseView)
        {
            float time = Time.time, near = camera.camera.nearClipPlane, far = camera.camera.farClipPlane;
            for (int index = 0; index < bank.Plan.Parameters.Count; index++)
            {
                var field = bank.Plan.Parameters[index];
                if (field.Semantic == "unity_MatrixVP")
                {
                    for (int column = 0; column < 4; column++)
                        bank.Words[field.ByteOffset / 16 + column] = viewProjection.GetColumn(column);
                    continue;
                }
                Vector4 value;
                switch (field.Semantic)
                {
                    case "_Time": value = new Vector4(time / 20, time, time * 2, time * 3); break;
                    case "_SinTime": value = new Vector4(Mathf.Sin(time / 8), Mathf.Sin(time / 4), Mathf.Sin(time / 2), Mathf.Sin(time)); break;
                    case "_CosTime": value = new Vector4(Mathf.Cos(time / 8), Mathf.Cos(time / 4), Mathf.Cos(time / 2), Mathf.Cos(time)); break;
                    case "unity_DeltaTime": value = new Vector4(Time.deltaTime, Time.deltaTime > 0 ? 1 / Time.deltaTime : 0,
                        Time.smoothDeltaTime, Time.smoothDeltaTime > 0 ? 1 / Time.smoothDeltaTime : 0); break;
                    case "_WorldSpaceCameraPos": value = inverseView.GetColumn(3); value.w = 0; break;
                    case "_ProjectionParams": value = new Vector4(flipped ? -1 : 1, near, far, 1 / far); break;
                    case "_ScreenParams":
                        int width = camera.cameraTargetDescriptor.width, height = camera.cameraTargetDescriptor.height;
                        value = new Vector4(width, height, 1f + 1f / width, 1f + 1f / height); break;
                    case "_ZBufferParams":
                        float x = 1 - far / near, y = far / near;
                        if (SystemInfo.usesReversedZBuffer) { x = -x; y = 1; }
                        value = new Vector4(x, y, x / far, y / far); break;
                    case "unity_OrthoParams": value = new Vector4(camera.camera.orthographicSize * camera.camera.aspect,
                        camera.camera.orthographicSize, 0, camera.camera.orthographic ? 1 : 0); break;
                    default: throw new NotSupportedException("The retained mono capture alias lost its qualified scalar camera producer.");
                }
                int word = field.ByteOffset / 16, first = field.ByteOffset % 16 / 4;
                var packed = bank.Words[word];
                for (int component = 0; component < field.ComponentCount; component++)
                    packed[first + component] = value[component];
                bank.Words[word] = packed;
            }
        }

        internal void BindForDirectStaticDraw(RasterCommandBuffer command, UniversalCameraData camera, PreparedMonoDirectDrawReceipt receipt, long execution)
        {
            if (rendererList != null || directDraw == null || !ReferenceEquals(directDraw, receipt))
                throw new NotSupportedException("Mono direct aliases require their exact native direct-draw receipt.");
            directDraw.Validate(camera, execution); RequireUpload(camera, execution); Bind(command);
        }
        internal void BindForRendererList(RasterCommandBuffer command, UniversalCameraData camera, PreparedMonoRendererListReceipt receipt, long execution)
        {
            if (rendererList == null || !ReferenceEquals(rendererList, receipt))
                throw new NotSupportedException("Mono RendererList aliases require their exact typed execution receipt.");
            RequireUpload(camera, execution); receipt.BeginBinding(camera, execution); Bind(command);
        }
        private void Bind(RasterCommandBuffer command)
        {
            if (bound) throw new NotSupportedException("Mono camera aliases are already command-bound.");
            bound = true; queuedFrame = Time.frameCount;
            command.SetInstanceMultiplier(1);
            foreach (var bank in banks) command.SetGlobalConstantBuffer(bank.Buffer, bank.Id, 0, bank.Plan.ByteSize);
        }
        internal void Unbind(RasterCommandBuffer command, UniversalCameraData camera, long execution)
        {
            if (!bound) return;
            if (!ReferenceEquals(producer, camera) || uploadedExecution != execution)
                throw new NotSupportedException("Mono camera cleanup belongs to another bound execution.");
            try
            {
                foreach (var bank in banks) command.SetGlobalConstantBuffer((GraphicsBuffer)null, bank.Id, 0, 0);
                command.SetInstanceMultiplier(1);
            }
            finally { bound = false; rendererList?.EndBinding(camera, execution); }
        }
        internal void RetainSubmission(long execution)
        {
            if (retired || !bound || uploadedFrame != Time.frameCount || uploadedExecution != execution)
                throw new NotSupportedException("A mono submission needs its exact live command-bound execution.");
            checked { users++; } queuedFrame = Time.frameCount;
        }
        internal void ReleaseSubmission()
        {
            if (users <= 0) throw new InvalidOperationException("No mono camera submission is retained.");
            users--;
        }
        internal void Retire() { retired = true; }
        internal void Queued() { queuedFrame = Time.frameCount; }
        internal bool TryRelease()
        {
            if (released) return true;
            if (!retired || bound || users != 0 || Time.frameCount <= queuedFrame) return false;
            for (int index = 0; index < banks.Length; index++)
            { banks[index].Buffer?.Dispose(); banks[index].Buffer = null; buffers[index] = null; }
            producer = null; released = true; return true;
        }
        private void RequireUpload(UniversalCameraData camera, long execution)
        {
            RequireCamera(camera);
            if (!ReferenceEquals(producer, camera) || uploadedFrame != Time.frameCount || uploadedExecution != execution)
                throw new NotSupportedException("Mono camera aliases have no actual upload for this camera/execution.");
        }
        // A manual render request leaves automatic camera scheduling disabled.
        // Only the attached camera's current live destination authorizes that draw.
        internal static bool HasLiveSubmission(UniversalCameraData actual, Camera camera)
        {
            if (actual == null || !camera || actual.camera != camera) return false;
            if (camera.isActiveAndEnabled) return true;
            var destination = actual.targetTexture;
            return !camera.enabled && camera.gameObject.activeInHierarchy && destination
                && camera.targetTexture == destination && destination.IsCreated()
                && destination.dimension == TextureDimension.Tex2D && destination.volumeDepth == 1;
        }

        private void RequireCamera(UniversalCameraData camera)
        {
            if (retired || !HasLiveSubmission(camera, target) || camera.xr.enabled
                || camera.renderType != CameraRenderType.Base || !camera.isDefaultViewport || target.allowDynamicResolution
                || camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2D || camera.cameraTargetDescriptor.volumeDepth != 1
                || camera.cameraTargetDescriptor.width <= 0 || camera.cameraTargetDescriptor.height <= 0
                || camera.cameraTargetDescriptor.useDynamicScale || camera.cameraTargetDescriptor.useDynamicScaleExplicit)
                throw new NotSupportedException("Mono camera aliases require the exact admitted live Base mono camera and ordinary 2D target.");
        }
        private static void RequireFinite(Matrix4x4 value)
        {
            for (int row = 0; row < 4; row++) for (int column = 0; column < 4; column++)
                if (float.IsNaN(value[row, column]) || float.IsInfinity(value[row, column]))
                    throw new NotSupportedException("Mono camera aliases cannot upload a non-finite current matrix.");
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["CameraId"] = target ? target.GetInstanceID() : 0, ["Frame"] = uploadedFrame, ["Execution"] = uploadedExecution,
            ["BankCount"] = banks.Length, ["Bound"] = bound, ["RetainedSubmissions"] = users, ["QueuedFrame"] = queuedFrame,
            ["RendererListAuthority"] = rendererList != null, ["DirectDrawAuthority"] = directDraw != null, ["Retired"] = retired, ["Released"] = released,
            ["Upload"] = "CommandBuffer.SetBufferData in declared input pass; private aliases only"
        };
    }
}
