using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        [StructLayout(LayoutKind.Explicit)]
        private struct SourceControlWord { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal uint Bits; }
        private int sourceControlPositiveZeroValidations, sourceControlPositiveZeroFrame = -1;
        internal bool HasSourceControlConditionalInputs => SourceControlGeometry?.ConditionalInputs != null;
        internal bool SourceControlFieldUnread(string buffer, Field field)
            => SourceControlGeometry?.ConditionalInputs?.ContainsField(buffer, field.Name, field.Offset,
                field.Components, field.Rows, field.ArraySize, field.Type) == true
                || SourceControlGeometry?.DirectionalAdditive?.ContainsUnusedField(buffer, field.Name, field.Offset, field.Components, field.Rows, field.ArraySize, field.Type) == true;
        internal bool SourceControlTextureUnread(TextureInput input)
            => SourceControlGeometry?.ConditionalInputs?.ContainsTexture(input.Name, input.Dimension) == true
                || SourceControlGeometry?.DirectionalAdditive?.ContainsUnusedTexture(input.Name, input.Dimension) == true;
        internal bool SourceControlBufferUnread(Buffer buffer)
        {
            foreach (var field in buffer.Fields)
                if (!SourceControlFieldUnread(buffer.Name, field)) return false;
            return buffer.Fields.Length != 0;
        }
        internal void ValidateSourceControlPositiveZero(Material source, Material copy)
        {
            if (!HasSourceControlConditionalInputs) return;
            var original = NativeMaterialColorCopy?.Original ?? source;
            var conditions = SourceControlGeometry.ConditionalInputs.Conditions;
            for (int i = 0; i < conditions.Count; i++)
            {
                var condition = conditions[i];
                if (condition.BufferName != "UnityPerMaterial" || RetainedNativePropertyTypes == null || !RetainedNativePropertyTypes.TryGetValue(condition.Name, out int type)
                    || type != 2 && type != 3 || !original || !source || original.shader != SourceControlGeometryShader
                    || source.shader != SourceControlGeometryShader || !original.HasProperty(condition.Name) || !source.HasProperty(condition.Name)
                    || !original.GetConstantBuffer(condition.BufferName).Equals(default(GraphicsBufferHandle))
                    || !source.GetConstantBuffer(condition.BufferName).Equals(default(GraphicsBufferHandle))
                    || new SourceControlWord { Value = original.GetFloat(condition.Name) }.Bits != 0
                    || new SourceControlWord { Value = source.GetFloat(condition.Name) }.Bits != 0
                    || copy && (copy.shader != SourceControlGeometryShader || !copy.HasProperty(condition.Name)
                        || !copy.GetConstantBuffer(condition.BufferName).Equals(default(GraphicsBufferHandle))
                        || new SourceControlWord { Value = copy.GetFloat(condition.Name) }.Bits != 0))
                    throw new NotSupportedException("Conditional source camera requires the exact positive-zero Float/Range Material guard without coercion: "
                        + condition.Name + "; negative zero and other words remain unqualified.");
            }
            sourceControlPositiveZeroValidations++; sourceControlPositiveZeroFrame = Time.frameCount;
        }
        internal object SourceControlConditionalDiagnostics() => !HasSourceControlConditionalInputs ? null : new Dictionary<string, object>
        {
            ["Conditions"] = SourceControlGeometry.ConditionalInputs.Conditions,
            ["PositiveZeroGetterValidationCount"] = sourceControlPositiveZeroValidations,
            ["LastPositiveZeroGetterFrame"] = sourceControlPositiveZeroFrame,
            ["WorldTransformParametersWOnly"] = SourceControlGeometry.ConditionalInputs.WorldTransformParametersWOnly,
            ["OrthographicParametersWOnly"] = SourceControlGeometry.ConditionalInputs.OrthographicParametersWOnly,
            ["OriginalProgramsUnchanged"] = true, ["NativeIntegerMarshalingVerified"] = false,
            ["NativeGuardBitsVerified"] = false, ["NativeStageDeliveryVerified"] = false,
            ["Policy"] = "Exact positive-zero Float/Range getters and complete native Material ownership are controlled-preview premises; original native/GPU obligations remain unfulfilled."
        };
    }

    internal sealed partial class PreviewMonoBindings
    {
        private UniversalCameraData sourceControlCameraData;
        private Camera sourceControlCamera;
        private int sourceControlCameraFrame = -1, sourceControlCameraUploadFrame = -1, sourceControlCameraUploads, sourceControlCameraSubmissions;
        private bool sourceControlOrthographic;
        internal void ValidateSourceControlConditionalCamera(UniversalCameraData data, int frame, bool requireUpload)
        {
            if (contract.SourceControlGeometry?.ConditionalInputs?.OrthographicParametersWOnly != true) return;
            if (!requireUpload && sourceControlCameraFrame != frame)
            {
                if (data == null || !data.camera || frame != Time.frameCount)
                    throw new NotSupportedException("Conditional current-camera recording requires its live current frame.");
                sourceControlCameraData = data; sourceControlCamera = data.camera; sourceControlCameraFrame = frame;
                sourceControlOrthographic = data.camera.orthographic; sourceControlCameraUploadFrame = -1;
            }
            RequireSourceControlConditionalCamera(data, frame);
            if (requireUpload)
            {
                if (sourceControlCameraUploadFrame != frame)
                    throw new NotSupportedException("Conditional current-camera submission requires this frame's exact uploaded orthographic flag.");
                sourceControlCameraSubmissions++;
            }
        }
        private void RequireSourceControlConditionalCamera(UniversalCameraData data, int frame)
        {
            if (data == null || !sourceControlCamera || !ReferenceEquals(data, sourceControlCameraData)
                || data.camera != sourceControlCamera || frame != Time.frameCount || sourceControlCameraFrame != frame
                || data.camera.orthographic != sourceControlOrthographic)
                throw new NotSupportedException("Conditional current-camera owner, frame or orthographic mode changed after recording.");
        }
        private float SourceControlOrthographicValue(UniversalCameraData data)
        {
            RequireSourceControlConditionalCamera(data, Time.frameCount);
            return sourceControlOrthographic ? 1 : 0;
        }
        private void ObserveSourceControlConditionalCameraUpload(UniversalCameraData data)
        {
            if (contract.SourceControlGeometry?.ConditionalInputs?.OrthographicParametersWOnly != true) return;
            RequireSourceControlConditionalCamera(data, Time.frameCount);
            sourceControlCameraUploadFrame = Time.frameCount; sourceControlCameraUploads++;
        }
        private object SourceControlConditionalCameraDiagnostics()
            => contract.SourceControlGeometry?.ConditionalInputs?.OrthographicParametersWOnly != true ? null : new Dictionary<string, object>
            {
                ["RecordedFrame"] = sourceControlCameraFrame, ["UploadedFrame"] = sourceControlCameraUploadFrame,
                ["CameraId"] = sourceControlCamera ? sourceControlCamera.GetInstanceID() : 0,
                ["OrthographicFlagW"] = sourceControlOrthographic ? 1 : 0,
                ["UploadCount"] = sourceControlCameraUploads, ["SubmissionValidationCount"] = sourceControlCameraSubmissions,
                ["XyzProvedUnread"] = true, ["GpuDeliveryVerified"] = false
            };
    }

}
