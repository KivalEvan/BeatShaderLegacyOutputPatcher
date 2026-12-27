using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Unity
{
    internal static class SupportContract
    {
        // Byte offsets and sizes of the exact legacy camera profiles validated below.
        internal const int VectorSizeBytes = 16;
        internal const int CameraWithoutPositionSizeBytes = 128;
        internal const int CameraWithPositionSizeBytes = 144;
        internal const int FrameSizeBytes = 368;
        internal const int CameraProjectionOffsetBytes = 64;
        internal const int CameraWithPositionProjectionOffsetBytes = 80;
        internal const int CameraPositionOffsetBytes = 64;
        internal const int FrameProjectionOffsetBytes = 80;
        internal const int FrameViewOffsetBytes = 144;
        internal const int FrameInverseViewOffsetBytes = 208;
        internal const int FrameViewProjectionOffsetBytes = 272;
        internal const int FrameEyeIndexOffsetBytes = 336;
        internal const string Keyword = "ASSET_PIPELINE_COMPATIBILITY";
        internal const string Camera128 = "_ShaderConversion_LegacyUnityPerCamera_128";
        internal const string Camera144 = "_ShaderConversion_LegacyUnityPerCamera_144";
        internal const string Frame368 = "_ShaderConversion_LegacyUnityPerFrame_368";
        internal const string FrameProjection368 = "_ShaderConversion_LegacyUnityPerFrameProjection_368";

        internal static bool ValidateStockCameraReport(ShaderConversionReport report, out bool requiresDepth, out string reason)
        {
            reason = null;
            requiresDepth = false;
            if (report?.NativeUrpCamera?.RequiresPreTransparentDepth == true)
            {
                requiresDepth = IsNativeCameraDepthReport(report);
                return requiresDepth || Reject("Native stock camera depth requires its exact sole pass input and no additional services.", out reason);
            }
            if (report == null || report.RuntimeBufferPlans.Count == 0)
                return Reject("Pooled stock materials need exact camera-lifetime buffer layouts.", out reason);
            bool keyword = false;
            foreach (var requirement in report.RuntimeRequirements)
            {
                switch (requirement.Kind)
                {
                    case "MaterialKeyword" when requirement.BindingName == Keyword: keyword = true; break;
                    case "ConstantBuffer": break;
                    case "CameraDepthTexture" when requirement.BindingName == PreparedRetainedStockDepthInput.TextureName:
                        requiresDepth = true; break;
                    default: return Reject("Pooled stock materials do not supply " + requirement.Kind + ": " + requirement.BindingName, out reason);
                }
            }
            foreach (var plan in report.RuntimeBufferPlans)
                if (plan.Lifetime != RuntimeBufferLifetime.Camera)
                    return Reject("Pooled stock materials do not supply per-draw buffers: " + plan.BindingName, out reason);
            if (!keyword) return Reject("Pooled stock materials need the compatibility keyword.", out reason);
            return true;
        }

        private static bool IsNativeCameraDepthReport(ShaderConversionReport report)
        {
            if (report.RuntimeBufferPlans.Count != 0 || report.RuntimeRequirements.Count != 1
                || report.VertexConversions.Count != 0 || report.StageConversions.Count == 0
                || report.OutputProgramCount - report.OriginalProgramCount != report.StageConversions.Count
                || string.IsNullOrEmpty(report.NativeUrpCamera.ShaderSha256))
                return false;
            var depth = report.RuntimeRequirements[0];
            return depth.Kind == "CameraDepthTexture" && depth.BindingName == PreparedRetainedStockDepthInput.TextureName
                && depth.SubShaderIndex == 0 && depth.PassIndex == 0;
        }

        internal static bool Validate(BundleConversionResult result, out string reason, INativeShaderResources nativeResources = null, bool enableOwnedUnlitMultipass = false, MonoToSpiRuntimeProfile? profile = null)
        {
            if (profile.HasValue) return MonoToSpiPilotContract.Validate(result, out reason);
            reason = null;
            if (result == null || !result.HasOutput) return Reject("A verified conversion output is required before runtime registration.", out reason);
            if (result.Shaders.Any(report => report.NativeUrpCamera?.RequiresPreTransparentDepth == true))
                return Reject("Native pre-transparent depth uses StockCameraAttachment.CanPrepareReport and RegisterStockCameraMaterials.", out reason);
            return ValidateReports(result.Shaders, out reason, nativeResources, enableOwnedUnlitMultipass);
        }

        internal static bool ValidateReports(IEnumerable<ShaderConversionReport> reports, out string reason, INativeShaderResources nativeResources = null,
            bool enableOwnedUnlitMultipass = false, bool previewMapped = false,
            IReadOnlyDictionary<ShaderConversionReport, RetainedCameraRoleProof> retainedCameraRoles = null,
            IReadOnlyDictionary<ShaderConversionReport, PreparedOrdinaryCameraShader> ordinaryCameraShaders = null,
            PreviewNamedGlobalTexturePropertyReceipt ordinaryAudioPreflight = null,
            RetainedObjectInstancingSelectionData ordinaryInstancingPreflight = null, bool retainedStock = false)
        {
            reason = null;
            var plans = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
            foreach (var shader in reports)
            {
                if (shader.NativeUrpCamera?.RequiresPreTransparentDepth == true && !IsNativeCameraDepthReport(shader))
                    return Reject("Invalid native camera depth report.", out reason);
                RetainedCameraRoleProof role = null;
                if (retainedCameraRoles != null && retainedCameraRoles.TryGetValue(shader, out role)
                    && (role == null || !ReferenceEquals(role.Report, shader)))
                    return Reject("Retained camera role belongs to another full conversion report.", out reason);
                var active = ActiveOrdinaryReport(shader, ordinaryCameraShaders);
                bool drawShell = false;
                var ordinaryAudio = ordinaryAudioPreflight;
                var ordinaryInstancing = ordinaryInstancingPreflight;
                if (ordinaryCameraShaders != null && ordinaryCameraShaders.TryGetValue(shader, out var projection)
                    && ReferenceEquals(projection.Report, shader))
                {
                    ordinaryAudio = projection.OptionalAudio;
                    ordinaryInstancing = projection.NonInstancedDraw;
                    drawShell = projection.DrawShell;
                }
                var activePlans = role?.CameraBufferPlans ?? active.RuntimeBufferPlans;
                var activeRequirements = role?.CameraRequirements ?? active.RuntimeRequirements;
                foreach (var plan in activePlans)
                {
                    if (!ValidatePlan(plan, out reason, retainedStock)) return false;
                    if (plans.TryGetValue(plan.BindingName, out var previous) && PlanKey(previous) != PlanKey(plan))
                        return Reject("Conflicting layouts for " + plan.BindingName + ".", out reason);
                    plans[plan.BindingName] = plan;
                }
                if (role == null && OwnedShaderSelection.IsRequired(shader) && !OwnedShaderSelection.CanSupportReport(shader, out reason, ordinaryInstancing != null)) return false;
                foreach (var requirement in activeRequirements)
                {
                    if (role == null && ordinaryAudio?.SavedGlow?.Handles(shader, requirement) == true) continue;
                    switch (requirement.Kind)
                    {
                        case "RetainedObjectInstancingSelection" when role == null && ordinaryInstancing != null
                            && ReferenceEquals(ordinaryInstancing, requirement.ObjectInstancingSelection):
                            // Only a replayed private projection can own this dispatch at runtime.
                            break;
                        case "OriginalAudioTextureResource" when role == null
                            && PreparedOrdinaryCameraShader.HandlesOptionalAudio(ordinaryAudio, shader, requirement):
                            // Only the exact ordinary private property owner may resolve this optional service.
                            break;
                        case "OriginalShaderDependencyClosure":
                        case "UnadmittedOriginalShaderGraph":
                            // Preview may retain an independently loaded closure. It does not execute or fulfill dependency/fallback passes.
                            if (!previewMapped) return Reject("Unfulfilled " + requirement.Kind + ": " + requirement.Detail, out reason);
                            break;
                        case OwnedShaderSelection.AuthoredPrimaryKind:
                        case OwnedShaderSelection.StereoModeKind:
                            // Registration owns native selection and revalidates before culling and each service phase.
                            break;
                        case "MaterialKeyword":
                            if (requirement.BindingName != Keyword) return Reject("Unsupported material keyword: " + requirement.BindingName, out reason);
                            break;
                        case "ConstantBuffer":
                            if (!activePlans.Any(p => p.BindingName == requirement.BindingName))
                                return Reject("No exact layout supplied for " + requirement.BindingName, out reason);
                            break;
                        case "CameraDepthTexture":
                            if (requirement.BindingName != "_CameraDepthTexture") return Reject("Unsupported depth binding: " + requirement.BindingName, out reason);
                            break;
                        case "PassRouting":
                            if (!string.Equals(requirement.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase))
                                return Reject("Only a single ForwardBase pass can be routed; unsupported " + requirement.BindingName, out reason);
                            if (requirement.SubShaderIndex.HasValue != requirement.PassIndex.HasValue || requirement.SubShaderIndex < 0 || requirement.PassIndex < 0)
                                return Reject("Invalid ForwardBase pass indices.", out reason);
                            break;
                        case "PassScheduling" when role == null && drawShell:
                            // Both pass indices are owned by the exact prepared private projection.
                            break;
                        case "PassScheduling":
                            if (role != null && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                                && string.Equals(requirement.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase))
                                break; // The exact sole private color pass uses the existing ForwardBase RendererList.
                            if (!enableOwnedUnlitMultipass) return Reject("Authored multipass requires explicit owned-cohort MONO opt-in.", out reason);
                            if (!OwnedUnlitMultipass.ValidateReport(shader, out reason)) return false;
                            break;
                        case "NativeGlobalBuffer":
                        case "NativeGlobalTexture":
                            if (requirement.Kind == "NativeGlobalBuffer"
                                ? requirement.NativeBuffer == null || requirement.BindingName != requirement.NativeBuffer.SourceBufferName
                                : requirement.NativeTexture == null || requirement.BindingName != requirement.NativeTexture.BindingName)
                                return Reject("Missing or inconsistent native resource contract: " + requirement.BindingName, out reason);
                            if (nativeResources == null) return Reject("A consumer-owned native resource provider is required for " + requirement.BindingName + ".", out reason);
                            if (!nativeResources.CanSupport(requirement, out reason))
                            {
                                if (string.IsNullOrEmpty(reason)) reason = "The consumer's native resource provider rejected " + requirement.BindingName + ".";
                                return false;
                            }
                            break;
                        case "NativeReflectionProbeBuffer":
                        case "NativeReflectionProbeTexture":
                        case "NativeProbeVolumeBuffer":
                        case "NativeProbeVolumeTexture":
                            if (!LegacyNativePerDrawServices.Validate(requirement, out reason)) return false;
                            if (!requirement.SubShaderIndex.HasValue || !requirement.PassIndex.HasValue
                                || requirement.SubShaderIndex < 0 || requirement.PassIndex < 0)
                                return Reject("Native per-object resources need exact subshader/pass indices.", out reason);
                            if (!activeRequirements.Any(r => r.Kind == "PassRouting"
                                && r.SubShaderIndex == requirement.SubShaderIndex && r.PassIndex == requirement.PassIndex))
                                return Reject("Native per-object resources require the adapter-owned renderer list; stock URP draws do not prove these flags.", out reason);
                            if (requirement.NativeTexture != null && !activeRequirements.Any(r =>
                                r.Kind == (requirement.Kind == "NativeProbeVolumeTexture" ? "NativeProbeVolumeBuffer" : "NativeReflectionProbeBuffer")
                                && r.SubShaderIndex == requirement.SubShaderIndex && r.PassIndex == requirement.PassIndex))
                                return Reject("Native per-object texture has no matching exact buffer profile.", out reason);
                            // Metadata validity cannot fulfill the execution proof that
                            // ValidateVolume unconditionally rejects on the pinned runtime.
                            if (requirement.Kind == "NativeProbeVolumeBuffer" || requirement.Kind == "NativeProbeVolumeTexture")
                                return Reject("Native LPPV flags are wired, but the current renderer's Texture3D/params freshness is not observable through the pinned API. Supply verified native resource evidence before enabling this draw; a component or global texture is not fulfillment.", out reason);
                            break;
                        default:
                            return Reject("Unfulfilled " + requirement.Kind + ": " + requirement.Detail, out reason);
                    }
                }
            }
            return true;
        }

        internal static ShaderConversionReport ActiveOrdinaryReport(ShaderConversionReport report,
            IReadOnlyDictionary<ShaderConversionReport, PreparedOrdinaryCameraShader> projections)
            => projections != null && projections.TryGetValue(report, out var projection)
                && ReferenceEquals(projection.Report, report) ? projection.ActiveReport : report;

        internal static bool ValidatePlan(RuntimeBufferPlan plan, out string reason, bool retainedStock = false)
        {
            reason = null;
            if (plan == null)
                return Reject("A camera buffer plan is missing.", out reason);
            if (plan.Lifetime != RuntimeBufferLifetime.Camera)
                return Reject($"Buffer {plan.BindingName} requires {plan.Lifetime} lifetime. This path binds camera-lifetime buffers only.", out reason);
            if (plan.EyeStrideBytes != 0)
                return Reject($"Camera buffer {plan.BindingName} requires a separate eye stride of {plan.EyeStrideBytes} bytes. This path does not bind that layout.", out reason);
            if (plan.BindingName == NativeAuthoredSoleCameraProof.StereoAlias)
                return NativeSoleCameraBufferSchema.MatchesStereoPlan(plan)
                    || Reject("Native sole-camera layout differs from its exact closed paired-camera schema.", out reason);
            var fields = new List<string>();
            string source; int bytes;
            switch (plan.BindingName)
            {
                case Camera128: source = "UnityPerCamera"; bytes = CameraWithoutPositionSizeBytes; CameraFields(fields, CameraProjectionOffsetBytes); break;
                case Camera144:
                    source = "UnityPerCamera"; bytes = CameraWithPositionSizeBytes; CameraFields(fields, CameraWithPositionProjectionOffsetBytes);
                    fields.Add(Field("_WorldSpaceCameraPos", CameraPositionOffsetBytes, 3)); break;
                case FrameProjection368:
                    fields.Add(Field("glstate_matrix_projection", FrameProjectionOffsetBytes, 4, 4));
                    goto case Frame368;
                case Frame368:
                    source = "UnityPerFrame"; bytes = FrameSizeBytes;
                    fields.Add(Field("unity_MatrixV", FrameViewOffsetBytes, 4, 4));
                    fields.Add(Field("unity_MatrixInvV", FrameInverseViewOffsetBytes, 4, 4));
                    fields.Add(Field("unity_MatrixVP", FrameViewProjectionOffsetBytes, 4, 4));
                    fields.Add(Field("unity_StereoEyeIndex", FrameEyeIndexOffsetBytes, 1, 0, UnityShaderNumericType.Int32)); break;
                case string binding when retainedStock && binding.StartsWith("_ShaderConversion_LegacyLightingLayout", StringComparison.Ordinal)
                    && binding.EndsWith("_00001_768", StringComparison.Ordinal):
                    source = "UnityLighting"; bytes = 768;
                    fields.Add(Field("_WorldSpaceLightPos0", 0, 4)); break;
                case string binding when retainedStock && binding.StartsWith("_ShaderConversion_LegacyLightingLayout", StringComparison.Ordinal)
                    && binding.EndsWith("_000f8_768", StringComparison.Ordinal):
                    source = "UnityLighting"; bytes = 768;
                    fields.Add(Field("unity_4LightPosX0", 48, 4)); fields.Add(Field("unity_4LightPosY0", 64, 4));
                    fields.Add(Field("unity_4LightPosZ0", 80, 4)); fields.Add(Field("unity_4LightAtten0", 96, 4));
                    fields.Add(Field("unity_LightColor", 112, 4, arrayCount: 8)); break;
                default: return Reject("Unsupported legacy ABI alias: " + plan.BindingName, out reason);
            }
            if (plan.SourceBufferName != source || plan.ByteSize != bytes || plan.Parameters == null
                || !fields.OrderBy(f => f, StringComparer.Ordinal).SequenceEqual(plan.Parameters.Select(Field).OrderBy(f => f, StringComparer.Ordinal)))
                return Reject("Layout differs from the exact verified profile: " + plan.BindingName, out reason);
            return true;
        }

        private static void CameraFields(List<string> fields, int projection)
        {
            fields.Add(Field("_Time", 0, 4)); fields.Add(Field("_SinTime", 16, 4));
            fields.Add(Field("_CosTime", 32, 4)); fields.Add(Field("unity_DeltaTime", 48, 4));
            fields.Add(Field("_ProjectionParams", projection, 4)); fields.Add(Field("_ScreenParams", projection + 16, 4));
            fields.Add(Field("_ZBufferParams", projection + 32, 4)); fields.Add(Field("unity_OrthoParams", projection + 48, 4));
        }

        private static string Field(string semantic, int offset, int components, int rows = 0, UnityShaderNumericType type = UnityShaderNumericType.Float32, int arrayCount = 0)
            => semantic + ":" + offset + ":" + components + ":" + rows + ":" + arrayCount + ":" + (int)type;
        private static string Field(RuntimeBufferParameter p) => p == null ? "null" : p.Semantic + ":" + p.ByteOffset + ":" + p.ComponentCount + ":" + p.MatrixRows + ":" + p.ArrayCount + ":" + (int)p.NumericType;
        internal static string PlanKey(RuntimeBufferPlan p) => p.SourceBufferName + ":" + p.ByteSize + ":" + p.Lifetime + ":" + p.EyeStrideBytes + ":" + string.Join(";", p.Parameters.Select(Field).OrderBy(f => f, StringComparer.Ordinal));

        internal static string ReportKey(ShaderConversionReport report)
            => string.Join("|", report.RuntimeBufferPlans.Select(p => p.BindingName + PlanKey(p)).OrderBy(p => p, StringComparer.Ordinal))
                + "\n" + string.Join("|", report.RuntimeRequirements.Select(RequirementKey).OrderBy(r => r, StringComparer.Ordinal))
                + "\n" + MonoToSpiPilotContract.Key(report.MonoToSpi);

        internal static string RequirementKey(ShaderRuntimeRequirement requirement)
            => requirement.Kind + ":" + requirement.BindingName + ":" + requirement.SubShaderIndex + ":" + requirement.PassIndex
                + ":" + requirement.NativeBuffer?.LayoutId + ":" + requirement.NativeTexture?.TextureDimension + ":" + requirement.NativeTexture?.RequiredValue;

        private static bool Reject(string message, out string reason) { reason = message; return false; }
    }
}
