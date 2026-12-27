using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal static class CurrentMonoNativeTimeRole
    {
        private const string Trail = "MonoToSpiNativeTimeTrailInputs", Regular = "MonoToSpiRegularNativeTimeInputs", Texture = "MonoToSpiNativeTimeTextureInputs";
        internal static bool Applies(ShaderConversionReport report)
        {
            if (report == null) return false;
            for (int index = 0; index < report.RuntimeRequirements.Count; index++)
            {
                string kind = report.RuntimeRequirements[index].Kind;
                if (kind == Trail || kind == Regular || kind == Texture) return true;
            }
            return IsBaseFamily(report);
        }
        internal static void RequireRequirement(ShaderConversionReport report, ShaderRuntimeRequirement selected)
        {
            RequireReport(report);
            if (!report.RuntimeRequirements.Contains(selected)) throw new NotSupportedException("The current-time requirement belongs to another source report.");
        }
        internal static void RequireReport(ShaderConversionReport report)
        {
            if (IsBaseFamily(report))
            {
                RequireBaseReport(report);
                return;
            }
            var descriptor = report?.MonoToSpi;
            if (descriptor == null || !descriptor.OriginalMonoOnly || descriptor.Pass.SubShaderIndex != 0 || descriptor.Pass.PassIndex != 0
                || !string.Equals(descriptor.Pass.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                || descriptor.Pass.Lighting || descriptor.Pass.SeparateBlend || descriptor.Pass.FogMode != -1)
                throw new NotSupportedException("Current native-time execution requires its complete unlit sole-pass MONO descriptor.");
            var families = report.RuntimeRequirements.Where(item => item.Kind == Trail || item.Kind == Regular || item.Kind == Texture).ToArray();
            if (families.Length != 1) throw new NotSupportedException("Current native-time execution has ambiguous source cohorts.");
            string family = families[0].Kind;
            var expected = new Dictionary<string, string>(StringComparer.Ordinal) {
                ["MonoToSpiNativeBinding"] = "UnityStereoViewBuffer", [family] = "UnityPerCamera",
                [family == Trail ? "MonoToSpiNativeTimeTrailInstancingCapability" : family == Regular ? "MonoToSpiRegularNativeTimeInstancingCapability" : "MonoToSpiNativeTimeTextureInstancingCapability"] = "m_HasInstancingVariant",
                ["PassRouting"] = descriptor.Pass.LightMode, ["MaterialKeyword"] = SupportContract.Keyword
            };
            if (family == Trail) expected.Add("MonoToSpiFragmentNativeTime", "UnityPerCamera");
            if (report.RuntimeRequirements.Count != expected.Count) throw new NotSupportedException("Current native-time execution has another live producer, capture, lighting, fallback, caster or depth obligation.");
            foreach (var pair in expected)
            {
                var matches = report.RuntimeRequirements.Where(item => item.Kind == pair.Key).ToArray();
                if (matches.Length != 1 || matches[0].BindingName != pair.Value
                    || (pair.Key == "MaterialKeyword" ? matches[0].SubShaderIndex.HasValue || matches[0].PassIndex.HasValue
                        : matches[0].SubShaderIndex != 0 || matches[0].PassIndex != 0)
                    || matches[0].NativeBuffer != null || matches[0].NativeTexture != null)
                    throw new NotSupportedException("Current native-time execution lacks its exact complete source obligation: " + pair.Key + ".");
            }
            var variants = descriptor.Variants;
            int vertices = variants.Count(item => item.Vertex), pixels = variants.Count - vertices;
            if ((vertices != 1 && vertices != 2) || pixels != vertices || variants.Count != report.StageConversions.Count
                || variants.Any(item => item.HardwareTier != 3 || item.VersionToken != (item.Vertex ? 0x10040u : 0x40u)
                    || item.LocalKeywords.Count != 0 || item.GlobalKeywords.Any(key => key != "_CUSTOMCOLORS_ON")
                    || item.UsesFragmentDiscard || !item.Vertex && (item.MaterialOnlyFragment || !item.FragmentProgramUnchanged)))
                throw new NotSupportedException("Current native-time execution lacks complete static source pairs with unchanged non-discarding native-time fragments.");
            foreach (var stage in report.StageConversions.Where(item => item.Stage == "Fragment"))
                if (stage.OriginalProgramSha256 != stage.OutputProgramSha256 || stage.EyeInputRegister != -1 || stage.WritesFragmentDepth
                    || stage.UsesFragmentDiscard || stage.OriginalInputs == null)
                    throw new NotSupportedException("Current native-time execution cannot change original fragment arithmetic, eye inputs, depth or discard.");
        }

        private static bool IsBaseFamily(ShaderConversionReport report)
            => report != null && report.RuntimeRequirements.Count == 3
                && report.RuntimeRequirements.Any(item => item.Kind == "MonoToSpiNativeBinding")
                && report.RuntimeRequirements.Any(item => item.Kind == "MonoToSpiFragmentNativeTime")
                && report.RuntimeRequirements.Any(item => item.Kind == "MaterialKeyword");

        private static void RequireBaseReport(ShaderConversionReport report)
        {
            var descriptor = report.MonoToSpi;
            if (descriptor == null || !descriptor.OriginalMonoOnly || descriptor.Pass.SubShaderIndex != 0
                || descriptor.Pass.PassIndex != 0 || descriptor.Pass.LightMode != string.Empty || descriptor.Pass.Lighting
                || descriptor.Pass.SeparateBlend || descriptor.Pass.FogMode != -1 || report.StructuralStageOccurrences != null
                || report.OriginalProgramCount != 2 || report.OutputProgramCount != 4 || report.RuntimeBufferPlans.Count != 0)
                throw new NotSupportedException("Base current native-time execution requires its complete untagged unlit sole-pass MONO descriptor.");
            foreach (var requirement in report.RuntimeRequirements)
            {
                bool marker = requirement.Kind == "MaterialKeyword";
                string binding = marker ? SupportContract.Keyword
                    : requirement.Kind == "MonoToSpiNativeBinding" ? "UnityStereoViewBuffer" : "UnityPerCamera";
                if (requirement.BindingName != binding
                    || (marker ? requirement.SubShaderIndex.HasValue || requirement.PassIndex.HasValue
                        : requirement.SubShaderIndex != 0 || requirement.PassIndex != 0)
                    || !HasOnlyBaseRequirementData(requirement))
                    throw new NotSupportedException("Base current native-time execution lacks its exact source obligation: " + requirement.Kind + ".");
            }
            var variants = descriptor.Variants;
            if (variants.Count != 2 || !variants[0].Vertex || variants[1].Vertex
                || variants.Any(item => item.HardwareTier != 3 || item.VersionToken != (item.Vertex ? 0x10040u : 0x40u)
                    || item.GlobalKeywords.Count != 0 || item.LocalKeywords.Count != 0 || item.UsesFragmentDiscard
                    || !item.Vertex && (item.MaterialOnlyFragment || !item.FragmentProgramUnchanged))
                || variants[0].ObjectToWorldSlot != 0 || variants[0].ObjectBufferBytes != 176
                || variants[0].ViewProjectionSlot != 1 || variants[0].VertexInputs == null)
                throw new NotSupportedException("Base current native-time execution requires its exact single static SM4 source pair without object-instancing selectors.");
            var stages = report.StageConversions;
            if (stages.Count != 2 || stages[0].Stage != "Vertex" || stages[1].Stage != "Fragment"
                || stages[0].OriginalProgramIndex != 0 || stages[1].OriginalProgramIndex != 1
                || stages.Any(stage => !stage.StereoInstancing || stage.OriginalInputs == null
                    || stage.UsesFragmentDiscard || stage.WritesFragmentDepth)
                || stages[1].OriginalProgramSha256 != stages[1].OutputProgramSha256 || stages[1].EyeInputRegister != -1)
                throw new NotSupportedException("Base current native-time execution requires its complete added SPI pair and unchanged non-discarding fragment.");
        }

        private static bool HasOnlyBaseRequirementData(ShaderRuntimeRequirement value)
            => value.NativeBuffer == null && value.NativeTexture == null && value.DependencyClosure == null
                && value.ParsedDependencies == null && value.AuthoredTimeOriginalDraw == null && value.ObjectInstancing == null
                && value.InstanceStage == null && value.OriginalSpsSource == null && value.OriginalEmptyPass == null
                && value.OriginalNamedFallback == null && value.OriginalInstanceSource == null && value.OriginalMonoInstanceBank == null
                && value.NativeMonoCohort == null && value.UserUniform == null && value.StructuralInlineSampler == null
                && value.StereoSourceCopy == null && value.AuthoredSubshaderSelection == null && value.StereoModeSelection == null
                && value.ObjectInstancingSelection == null && value.OriginalTessellationSource == null && value.Original2021Source == null
                && value.Unity2021MonoSource == null && value.Unity2021PipelineSource == null && value.OriginalStaticStereoSource == null
                && value.OriginalSpiSource == null && value.OriginalBuiltinMultiview == null;

        internal static void RequireInputs(PreviewMonoShaderContract contract, Material source)
        {
            PreviewMonoShaderContract.Buffer time = null;
            foreach (var buffer in contract.Buffers)
                if (buffer.Name == "UnityPerCamera")
                {
                    if (time != null) throw new NotSupportedException("Current native-time execution has duplicate camera-time banks.");
                    time = buffer;
                }
            if (time == null || time.Bytes != 144 || time.DeferredOriginalInstancing || time.Fields.Length != 1)
                throw new NotSupportedException("Current native-time execution requires the exact 144-byte source camera bank with one consumed time field.");
            var field = time.Fields[0];
            if (field.Name != "_Time" || field.Offset != 0 || field.Type != 0 || field.Components != 4 || field.Rows != 0
                || field.Count != 1 || field.ArraySize != 0 || field.RequiresUnreadProof || field.UnreadByProgram || field.UnconsumedVarying
                || source.HasProperty("_Time"))
                throw new NotSupportedException("Current native-time execution cannot reinterpret another field or authored time override.");
        }
    }
}
