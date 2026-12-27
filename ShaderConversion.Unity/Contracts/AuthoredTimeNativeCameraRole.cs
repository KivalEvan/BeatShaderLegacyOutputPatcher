using System;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // A narrowly authenticated bridge from the authored-time SPI family to the existing
    // native-authored current-camera DrawRenderer path. This does not admit the family by name.
    internal static class AuthoredTimeNativeCameraRole
    {
        private const string DrawKind = "AuthoredTimeOriginalDraw";
        private const string BufferKind = "AuthoredTimeOriginalBuffer";

        internal static bool Applies(ShaderConversionReport report)
        {
            if (report == null) return false;
            for (int i = 0; i < report.RuntimeRequirements.Count; i++)
                if (report.RuntimeRequirements[i]?.AuthoredTimeOriginalDraw != null) return true;
            return false;
        }

        internal static void Authenticate(byte[] bytes, ShaderConversionReport report)
        {
            RequireReport(report);
            PreviewMonoShaderContract.AuthenticateCurrentAuthoredTime(bytes, report);
        }

        internal static void RequireRequirement(ShaderConversionReport report, ShaderRuntimeRequirement requirement)
        {
            RequireReport(report);
            if (requirement == null || !report.RuntimeRequirements.Contains(requirement)
                || (requirement.Kind != DrawKind && requirement.Kind != BufferKind))
                throw new NotSupportedException("The authored-time current-camera obligation belongs to another exact report.");
        }

        internal static void RequireInputs(PreviewMonoShaderContract contract, Material source)
        {
            if (contract == null || !Applies(contract.Report))
                throw new NotSupportedException("The authored-time current-camera role lacks its authenticated report.");
            if (!SystemInfo.supportsRenderTargetArrayIndexFromVertexShader)
                throw new NotSupportedException("Authored-time SPI draws require vertex-stage render-target array-index support.");

            // Reuse the existing camera-scoped UnityPerCamera time snapshot. This is the
            // current engine's _Time convention, not a reconstructed historical clock.
            CurrentMonoNativeTimeRole.RequireInputs(contract, source);
        }

        internal static void RequireReport(ShaderConversionReport report)
        {
            if (report == null || report.MonoToSpi != null || report.StructuralStageOccurrences != null
                || report.OriginalProgramCount != 4 || report.OutputProgramCount != 8
                || report.VertexConversions.Count != 0 || report.StageConversions.Count != 4)
                throw new NotSupportedException("Authored-time camera execution requires the complete four-program MONO-to-SPI source report.");

            var expectedRequirements = MonoToSpiAuthoredTimeProfile.Requirements().ToArray();
            if (report.RuntimeRequirements.Count != expectedRequirements.Length
                || !report.RuntimeRequirements.Zip(expectedRequirements, SameRequirement).All(equal => equal))
                throw new NotSupportedException("Authored-time camera execution requires its exact typed draw and original-buffer obligations.");

            var vertices = report.StageConversions.Where(stage => stage != null && stage.Stage == "Vertex").ToArray();
            var fragments = report.StageConversions.Where(stage => stage != null && stage.Stage == "Fragment").ToArray();
            if (report.StageConversions.Any(stage => stage == null) || vertices.Length != 2 || fragments.Length != 2
                || vertices.Any(stage => stage.VersionToken != 0x10040 || !stage.StereoInstancing
                    || !stage.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer)
                || fragments.Any(stage => stage.VersionToken != 0x40 || !stage.StereoInstancing
                    || stage.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer))
                throw new NotSupportedException("Authored-time camera execution requires its exact paired SM4 SPI stage family and vertex-array-layer capability report.");

            var expectedBuffers = new[] { MonoToSpiAuthoredTimeProfile.StereoBuffer() };
            if (report.RuntimeBufferPlans.Any(plan => plan == null) || report.RuntimeBufferPlans.Count != expectedBuffers.Length
                || !report.RuntimeBufferPlans.Zip(expectedBuffers, (left, right) => new RuntimeBufferPlanSchema(left).Equals(new RuntimeBufferPlanSchema(right))).All(equal => equal))
                throw new NotSupportedException("Authored-time camera execution requires the exact paired current-camera VP bank.");
        }

        private static bool SameRequirement(ShaderRuntimeRequirement left, ShaderRuntimeRequirement right)
        {
            if (left == null || right == null || left.Kind != right.Kind || left.BindingName != right.BindingName || left.Detail != right.Detail
                || left.SubShaderIndex != right.SubShaderIndex || left.PassIndex != right.PassIndex
                || left.NativeTexture != null || right.NativeTexture != null
                || !SameNativeBuffer(left.NativeBuffer, right.NativeBuffer)
                || !SameDraw(left.AuthoredTimeOriginalDraw, right.AuthoredTimeOriginalDraw)) return false;

            // These routes are not allowed to infer an SPS source, fallback, external
            // dependency, instancing producer or a separate native service from this report.
            return left.DependencyClosure == null && right.DependencyClosure == null
                && left.ParsedDependencies == null && right.ParsedDependencies == null
                && left.ObjectInstancing == null && right.ObjectInstancing == null
                && left.InstanceStage == null && right.InstanceStage == null
                && left.OriginalSpsSource == null && right.OriginalSpsSource == null
                && left.OriginalEmptyPass == null && right.OriginalEmptyPass == null
                && left.OriginalNamedFallback == null && right.OriginalNamedFallback == null
                && left.OriginalInstanceSource == null && right.OriginalInstanceSource == null
                && left.OriginalMonoInstanceBank == null && right.OriginalMonoInstanceBank == null
                && left.NativeMonoCohort == null && right.NativeMonoCohort == null
                && left.UserUniform == null && right.UserUniform == null
                && left.StructuralInlineSampler == null && right.StructuralInlineSampler == null
                && left.StereoSourceCopy == null && right.StereoSourceCopy == null
                && left.AuthoredSubshaderSelection == null && right.AuthoredSubshaderSelection == null
                && left.StereoModeSelection == null && right.StereoModeSelection == null
                && left.ObjectInstancingSelection == null && right.ObjectInstancingSelection == null
                && left.OriginalTessellationSource == null && right.OriginalTessellationSource == null
                && left.Original2021Source == null && right.Original2021Source == null
                && left.Unity2021MonoSource == null && right.Unity2021MonoSource == null
                && left.Unity2021PipelineSource == null && right.Unity2021PipelineSource == null
                && left.OriginalStaticStereoSource == null && right.OriginalStaticStereoSource == null
                && left.OriginalSpiSource == null && right.OriginalSpiSource == null
                && left.OriginalBuiltinMultiview == null && right.OriginalBuiltinMultiview == null;
        }

        private static bool SameDraw(AuthoredTimeOriginalDrawData left, AuthoredTimeOriginalDrawData right)
        {
            if (left == null || right == null) return left == right;
            return left.SourceVersion == right.SourceVersion && left.SubShaderIndex == right.SubShaderIndex
                && left.PassIndex == right.PassIndex && left.LightMode == right.LightMode
                && left.OriginalProgramCount == right.OriginalProgramCount
                && left.OriginalVertexProgramCount == right.OriginalVertexProgramCount
                && left.OriginalFragmentProgramCount == right.OriginalFragmentProgramCount
                && left.OriginalSelectorCohortCount == right.OriginalSelectorCohortCount
                && left.LocalSelectorCount == right.LocalSelectorCount
                && left.ObjectBufferName == right.ObjectBufferName && left.ObjectMatrixName == right.ObjectMatrixName
                && left.ObjectMatrixByteOffset == right.ObjectMatrixByteOffset && left.ObjectBufferBytes == right.ObjectBufferBytes
                && left.StereoViewBufferName == right.StereoViewBufferName
                && left.StereoViewProjectionName == right.StereoViewProjectionName
                && left.StereoViewProjectionByteOffset == right.StereoViewProjectionByteOffset
                && left.EyeCount == right.EyeCount && left.EyeMatrixStrideBytes == right.EyeMatrixStrideBytes
                && left.StereoViewBufferBytes == right.StereoViewBufferBytes
                && left.TimeBufferName == right.TimeBufferName && left.TimeFieldName == right.TimeFieldName
                && left.TimeByteOffset == right.TimeByteOffset && left.TimeComponents == right.TimeComponents
                && left.TimeBufferBytes == right.TimeBufferBytes
                && left.RequiresOriginalMaterialGroups == right.RequiresOriginalMaterialGroups
                && left.RequiresCameraScopedTime == right.RequiresCameraScopedTime
                && left.RequiresSameEyeMatrices == right.RequiresSameEyeMatrices
                && left.RequiresVertexArrayLayer == right.RequiresVertexArrayLayer
                && left.RequiresD3D11Options3 == right.RequiresD3D11Options3;
        }

        private static bool SameNativeBuffer(RuntimeNativeBufferPlan left, RuntimeNativeBufferPlan right)
        {
            if (left == null || right == null) return left == right;
            return left.Members != null && right.Members != null
                && left.SourceBufferName == right.SourceBufferName && left.ByteSize == right.ByteSize
                && left.LayoutId == right.LayoutId && left.Members.Count == right.Members.Count
                && left.Members.Zip(right.Members, (a, b) => a != null && b != null && a.Parameter != null && b.Parameter != null
                    && a.IsMaterialProperty == b.IsMaterialProperty
                    && a.RequiredValue == b.RequiredValue && SameParameter(a.Parameter, b.Parameter)).All(equal => equal);
        }

        private static bool SameParameter(RuntimeBufferParameter left, RuntimeBufferParameter right)
            => left.Semantic == right.Semantic && left.ByteOffset == right.ByteOffset
                && left.ComponentCount == right.ComponentCount && left.MatrixRows == right.MatrixRows
                && left.ArrayCount == right.ArrayCount && left.NumericType == right.NumericType;
    }
}
