using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed class CameraBindings : IDisposable
    {
        private sealed class Buffer : IDisposable
        {
            internal readonly GraphicsBuffer Gpu;
            internal readonly Vector4[] Data;
            internal readonly int Id;
            internal int BindCount;
            internal Buffer(RuntimeBufferPlan plan)
            {
                Data = new Vector4[plan.ByteSize / SupportContract.VectorSizeBytes];
                Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, Data.Length, SupportContract.VectorSizeBytes);
                Id = Shader.PropertyToID(plan.BindingName);
            }
            public void Dispose() => Gpu.Dispose();
        }

        private readonly Dictionary<string, Buffer> buffers = new Dictionary<string, Buffer>(StringComparer.Ordinal);
        private readonly HashSet<string> retainedMonoAliases = new HashSet<string>(StringComparer.Ordinal);
        private bool retainedTime, retainedMono;
        internal RuntimeBufferPlan[] PrepareRetained(RuntimeBufferPlan[] ordinaryPlans, IReadOnlyList<RetainedStockCurrentSlot> slots)
        {
            if (slots == null) throw new ArgumentNullException(nameof(slots));
            var accepted = new List<RuntimeBufferPlan>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var plan in ordinaryPlans)
            {
                if (!SupportContract.ValidatePlan(plan, out var reason, retainedStock: true)) throw new NotSupportedException(reason);
                if (!buffers.ContainsKey(plan.BindingName)) buffers.Add(plan.BindingName, new Buffer(plan));
                if (names.Add(plan.BindingName)) accepted.Add(plan);
            }

            retainedTime = retainedMono = false;
            foreach (var slot in slots)
            {
                var publication = slot.Publication; publication.RequireLive();
                foreach (var plan in slot.CameraPlans)
                {
                    bool mono = publication.Mono && publication.Use.Projection.Mono.Proof.Banks.Any(bank => ReferenceEquals(bank, plan));
                    bool time = publication.Use.Projection.Head.UsesStructuralCameraTime
                        && plan.BindingName == SupportContract.Camera128 && plan.SourceBufferName == "UnityPerCamera" && plan.ByteSize == 128
                        && plan.Lifetime == RuntimeBufferLifetime.Camera && plan.EyeStrideBytes == 0 && plan.Parameters.Count == 1
                        && plan.Parameters[0].Semantic == "_Time" && plan.Parameters[0].ByteOffset == 0
                        && plan.Parameters[0].ComponentCount == 4 && plan.Parameters[0].MatrixRows == 0
                        && plan.Parameters[0].ArrayCount == 0 && plan.Parameters[0].NumericType == UnityShaderNumericType.Float32;
                    if (!mono && !time) throw new NotSupportedException("A retained current alias lacks its exact typed execution proof/schema.");
                    if (mono) { retainedMonoAliases.Add(plan.BindingName); retainedMono = true; }
                    if (time) retainedTime = true;
                    if (!buffers.ContainsKey(plan.BindingName)) buffers.Add(plan.BindingName, new Buffer(plan));
                    if (names.Add(plan.BindingName)) accepted.Add(plan);
                }
            }
            return accepted.ToArray();
        }
        // Unbind touches every allocation, even after its active plan was removed.
        internal IEnumerable<string> AllocatedGlobalWriteNames => buffers.Keys;
        internal int Count => buffers.Count;
        internal GraphicsBuffer[] SnapshotBuffers() => buffers.Values.Select(buffer => buffer.Gpu).ToArray();
        internal void Unbind(RasterCommandBuffer command)
        {
            foreach (var buffer in buffers.Values) command.SetGlobalConstantBuffer((GraphicsBuffer)null, buffer.Id, 0, 0);
            if (retainedMono) command.SetInstanceMultiplier(1);
        }
        internal void PrepareRetainedRaster(RasterCommandBuffer command, UniversalCameraData camera)
        {
            if (retainedMono)
            {
                if (camera.xr.enabled) throw new NotSupportedException("Retained mono aliases cannot execute on an XR view.");
                command.SetInstanceMultiplier(1);
            }
        }

        internal void Bind(CommandBuffer cmd, UniversalCameraData cameraData, bool flipped, RuntimeBufferPlan[] plans,
            UniversalLightData lights = null)
        {
            var camera = cameraData.camera;
            float time = Application.isPlaying ? Time.time : Time.realtimeSinceStartup;
            float delta = Time.deltaTime, smooth = Time.smoothDeltaTime;
            float near = camera.nearClipPlane, far = camera.farClipPlane;
            float invNear = Mathf.Approximately(near, 0f) ? 0f : 1f / near;
            float invFar = Mathf.Approximately(far, 0f) ? 0f : 1f / far;
            float width = cameraData.xr.enabled ? cameraData.cameraTargetDescriptor.width : PinnedUrpContract.Width(cameraData);
            float height = cameraData.xr.enabled ? cameraData.cameraTargetDescriptor.height : PinnedUrpContract.Height(cameraData);
            if (width <= 0 || height <= 0) throw new NotSupportedException("The active camera has an empty native viewport.");
            float z0 = 1f - far * invNear, z1 = far * invNear;
            var z = new Vector4(z0, z1, z0 * invFar, z1 * invFar);
            if (SystemInfo.usesReversedZBuffer) { z.y += z.x; z.x = -z.x; z.w += z.z; z.z = -z.z; }

            foreach (var plan in plans)
            {
                // SPI programs read URP's stereo view buffer. Only compatibility MONO reads this alias.
                bool frame = plan.BindingName == SupportContract.Frame368 || plan.BindingName == SupportContract.FrameProjection368;
                if (frame && cameraData.xr.enabled) continue;
                if (!buffers.TryGetValue(plan.BindingName, out var buffer))
                    buffers.Add(plan.BindingName, buffer = new Buffer(plan));
                var data = buffer.Data;
                Array.Clear(data, 0, data.Length); // Only verified unlisted padding is cleared.
                if (plan.SourceBufferName == "UnityLighting")
                {
                    if (lights == null) throw new NotSupportedException("Stock lighting requires this camera's URP light data.");
                    if (plan.Parameters.Count == 1)
                        UniversalRenderPipeline.InitializeLightConstants_Common(lights.visibleLights, lights.mainLightIndex,
                            out data[0], out _, out _, out _, out _);
                    else WritePointLights(data, lights);
                }
                else if (retainedMonoAliases.Contains(plan.BindingName))
                {
                    if (cameraData.xr.enabled || cameraData.renderType != CameraRenderType.Base
                        || cameraData.cameraTargetDescriptor.dimension != TextureDimension.Tex2D || cameraData.cameraTargetDescriptor.volumeDepth != 1)
                        throw new NotSupportedException("A proved retained mono alias needs its actual native Base mono 2D camera phase.");
                    var view = cameraData.GetViewMatrix(0); var raw = cameraData.GetProjectionMatrix(0);
                    var projection = PinnedUrpContract.Projection(cameraData, flipped, 0);
                    var inverseView = view.inverse; var inverseProjection = projection.inverse; var inverseRaw = raw.inverse;
                    var vp = projection * view; var inverseVp = vp.inverse;
                    if (!Finite(view) || !Finite(raw) || !Finite(projection) || !Finite(inverseView) || !Finite(inverseProjection)
                        || !Finite(inverseRaw) || !Finite(inverseVp) || view.determinant == 0 || raw.determinant == 0 || projection.determinant == 0)
                        throw new NotSupportedException("Retained mono aliases require actual finite invertible camera matrices.");
                    foreach (var field in plan.Parameters)
                        for (int eye = 0; eye < 2; eye++)
                        {
                            if (field.Semantic == "unity_StereoWorldSpaceCameraPos")
                            {
                                var position = inverseView.GetColumn(3); position.w = 0; data[field.ByteOffset / 16 + eye] = position; continue;
                            }
                            Matrix4x4 matrix;
                            switch (field.Semantic)
                            {
                                case "unity_StereoMatrixP": matrix = projection; break;
                                case "unity_StereoMatrixInvP": matrix = inverseProjection; break;
                                case "unity_StereoMatrixV": matrix = view; break;
                                case "unity_StereoMatrixInvV": matrix = inverseView; break;
                                case "unity_StereoMatrixVP": matrix = vp; break;
                                case "unity_StereoMatrixInvVP": matrix = inverseVp; break;
                                case "unity_StereoCameraProjection": matrix = raw; break;
                                case "unity_StereoCameraInvProjection": matrix = inverseRaw; break;
                                default: throw new NotSupportedException("Retained mono proof has another camera semantic.");
                            }
                            PutMatrix(data, field.ByteOffset + eye * 64, matrix);
                        }
                }
                else if (plan.BindingName == SupportContract.Camera128 && plan.Parameters.Count == 1)
                {
                    // Exact inspected native RenderGraph Time.time scalar; the
                    // owning retained phase already checked camera/frame/generation.
                    data[0] = Time.time * new Vector4(1f / 20f, 1f, 2f, 3f);
                }
                else if (plan.BindingName == NativeAuthoredSoleCameraProof.StereoAlias)
                {
                    // Same conditional program family: actual paired views for SPI,
                    // actual mono view in both entries for native instance0/slice0.
                    int nativeEyes = cameraData.xr.enabled ? 2 : 1;
                    for (int eye = 0; eye < nativeEyes; eye++)
                    {
                        var view = cameraData.GetViewMatrix(eye);
                        var projection = PinnedUrpContract.Projection(cameraData, flipped, eye);
                        var inverseView = view.inverse; var viewProjection = projection * view; float determinant = view.determinant;
                        if (!Finite(view) || !Finite(projection) || determinant == 0 || float.IsNaN(determinant) || float.IsInfinity(determinant)
                            || !Finite(inverseView) || !Finite(viewProjection))
                            throw new NotSupportedException("Native sole-camera inputs require finite actual camera matrices and an invertible native view.");
                        var position = inverseView.GetColumn(3); position.w = 0;
                        for (int targetEye = eye; targetEye < (cameraData.xr.enabled ? eye + 1 : 2); targetEye++)
                        {
                            PutMatrix(data, targetEye * 64, projection);
                            PutMatrix(data, 256 + targetEye * 64, view);
                            PutMatrix(data, 384 + targetEye * 64, inverseView);
                            PutMatrix(data, 512 + targetEye * 64, viewProjection);
                            data[64 + targetEye] = position;
                        }
                    }
                }
                else if (frame)
                {
                    var view = cameraData.GetViewMatrix();
                    var projection = PinnedUrpContract.Projection(cameraData, flipped);
                    if (plan.BindingName == SupportContract.FrameProjection368) PutMatrix(data, SupportContract.FrameProjectionOffsetBytes, projection);
                    PutMatrix(data, SupportContract.FrameViewOffsetBytes, view); PutMatrix(data, SupportContract.FrameInverseViewOffsetBytes, view.inverse);
                    PutMatrix(data, SupportContract.FrameViewProjectionOffsetBytes, projection * view);
                    // The Int32 eye field is zero bits, not a floating-point conversion.
                    data[SupportContract.FrameEyeIndexOffsetBytes / SupportContract.VectorSizeBytes] = Vector4.zero;
                }
                else
                {
                    float cameraTime = retainedTime && plan.BindingName == SupportContract.Camera128 ? Time.time : time;
                    data[0] = cameraTime * new Vector4(1f / 20f, 1f, 2f, 3f);
                    data[1] = new Vector4(Mathf.Sin(time / 8f), Mathf.Sin(time / 4f), Mathf.Sin(time / 2f), Mathf.Sin(time));
                    data[2] = new Vector4(Mathf.Cos(time / 8f), Mathf.Cos(time / 4f), Mathf.Cos(time / 2f), Mathf.Cos(time));
                    data[3] = new Vector4(delta, 1f / delta, smooth, 1f / smooth);
                    int projection = plan.ByteSize == SupportContract.CameraWithoutPositionSizeBytes
                        ? SupportContract.CameraProjectionOffsetBytes / SupportContract.VectorSizeBytes
                        : SupportContract.CameraWithPositionProjectionOffsetBytes / SupportContract.VectorSizeBytes;
                    if (plan.ByteSize == SupportContract.CameraWithPositionSizeBytes) { var p = PinnedUrpContract.CameraPosition(cameraData); data[SupportContract.CameraPositionOffsetBytes / SupportContract.VectorSizeBytes] = new Vector4(p.x, p.y, p.z, 0); }
                    data[projection] = new Vector4(flipped ? -1f : 1f, near, far, invFar);
                    data[projection + 1] = new Vector4(width, height, 1f + 1f / width, 1f + 1f / height);
                    data[projection + 2] = z;
                    data[projection + 3] = new Vector4(camera.orthographicSize * PinnedUrpContract.AspectRatio(cameraData), camera.orthographicSize, 0, camera.orthographic ? 1f : 0f);
                }
                // Queue the upload and binding together; CPU global shader reads cannot identify this camera's queued data.
                cmd.SetBufferData(buffer.Gpu, data);
                cmd.SetGlobalConstantBuffer(buffer.Gpu, buffer.Id, 0, plan.ByteSize);
                buffer.BindCount++;
            }
        }

        // Retain the shader's falloff math with URP's visible order, linear
        // colors and inverse squared ranges. Empty lanes have zero intensity.
        private static void WritePointLights(Vector4[] data, UniversalLightData lights)
        {
            if (!lights.supportsAdditionalLights || lights.supportsLightLayers) return;
            var visible = lights.visibleLights;
            int maximum = Math.Min(4, lights.maxPerObjectAdditionalLightsCount);
            int remaining = lights.additionalLightsCount;
            for (int i = 0, lane = 0; i < visible.Length && remaining > 0 && lane < maximum; i++)
            {
                if (i == lights.mainLightIndex) continue;
                remaining--;
                if (visible[i].lightType != LightType.Point) continue;
                UniversalRenderPipeline.InitializeLightConstants_Common(visible, i, out var position,
                    out data[7 + lane], out var attenuation, out _, out _);
                data[3][lane] = position.x; data[4][lane] = position.y; data[5][lane] = position.z;
                data[6][lane] = attenuation.x;
                lane++;
            }
        }

        private static bool Finite(Matrix4x4 matrix)
        {
            for (int row = 0; row < 4; row++) for (int column = 0; column < 4; column++)
                if (float.IsNaN(matrix[row, column]) || float.IsInfinity(matrix[row, column])) return false;
            return true;
        }

        private static void PutMatrix(Vector4[] data, int offset, Matrix4x4 matrix)
        {
            for (int column = 0; column < 4; column++) data[offset / SupportContract.VectorSizeBytes + column] = matrix.GetColumn(column);
        }

        internal IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in buffers)
            {
                var values = pair.Value.Data.SelectMany(v => new[] { v.x, v.y, v.z, v.w }).ToArray();
                var bytes = new byte[values.Length * sizeof(float)];
                System.Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
                string digest;
                using (var sha = SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                result[pair.Key] = new Dictionary<string, object>
                {
                    ["ByteSize"] = bytes.Length, ["BindCount"] = pair.Value.BindCount, ["PayloadSha256"] = digest,
                    ["PayloadFloatComponents"] = values.Select(v => float.IsNaN(v) || float.IsInfinity(v) ? (object)v.ToString(CultureInfo.InvariantCulture) : v).ToArray()
                };
            }
            return result;
        }

        public void Dispose() { foreach (var buffer in buffers.Values) buffer.Dispose(); buffers.Clear(); retainedMonoAliases.Clear(); }
    }
}
