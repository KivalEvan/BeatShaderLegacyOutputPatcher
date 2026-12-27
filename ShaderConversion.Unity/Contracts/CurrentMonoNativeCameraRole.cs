using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // Complete intrinsic replay owns these source cohorts. This role supplies only
    // existing current-camera/time inputs and the native Material/static object path.
    internal static class CurrentMonoNativeCameraRole
    {
        private const string Lit = "MonoToSpiLitGlowBindings", Fresnel = "MonoToSpiFresnelSelection";
        internal const string Metallic = "MonoToSpiMetallicBindings";
        internal const string MatCap = "MonoToSpiMatCapSelection";
        private static bool IsSourceKind(string kind) => kind == Lit || kind == Metallic || kind == Fresnel || kind == MatCap;
        internal static bool Applies(ShaderConversionReport report)
        {
            if (report == null) return false;
            for (int i = 0; i < report.RuntimeRequirements.Count; i++)
                if (IsSourceKind(report.RuntimeRequirements[i].Kind)) return true;
            return false;
        }
        internal static bool UsesNativeTime(ShaderConversionReport report)
            => report != null && report.RuntimeRequirements.Any(requirement => requirement.Kind == Fresnel);

        internal static void RequireReport(ShaderConversionReport report)
        {
            var descriptor = report?.MonoToSpi;
            string sourceKind = report?.RuntimeRequirements.FirstOrDefault(requirement => IsSourceKind(requirement.Kind))?.Kind;
            bool fresnel = sourceKind == Fresnel;
            bool matCap = sourceKind == MatCap;
            bool unchangedFragment = !fresnel && !matCap;
            if (descriptor == null || sourceKind == null || !descriptor.OriginalMonoOnly
                || descriptor.Pass.SubShaderIndex != 0 || descriptor.Pass.PassIndex != 0
                || descriptor.Pass.Lighting || descriptor.Pass.SeparateBlend || descriptor.Pass.FogMode != -1
                || (!unchangedFragment ? !string.Equals(descriptor.Pass.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                    : !string.IsNullOrEmpty(descriptor.Pass.LightMode)))
                throw new NotSupportedException("Current camera execution requires one complete unlit sole-pass MONO source cohort.");
            var expected = new Dictionary<string, string>(StringComparer.Ordinal) {
                ["MonoToSpiNativeBinding"] = "UnityStereoViewBuffer", ["MaterialKeyword"] = SupportContract.Keyword
            };
            if (matCap)
            {
                expected.Add(MatCap, "OriginalMatCapSelectors");
                expected.Add("MonoToSpiMatCapBindings", "UnityStereoViewBuffer");
                expected.Add("MonoToSpiMatCapMaterialDraw", "OriginalMatCapTexture");
                expected.Add("PassRouting", descriptor.Pass.LightMode);
            }
            else if (!fresnel) expected.Add(sourceKind, "UnityStereoViewBuffer");
            else
            {
                expected.Add(Fresnel, "OriginalFresnelSelectors"); expected.Add("MonoToSpiFresnelBindings", "UnityStereoViewBuffer");
                expected.Add("MonoToSpiFresnelProperties", "$Globals"); expected.Add("PassRouting", descriptor.Pass.LightMode);
            }
            if (report.RuntimeRequirements.Count != expected.Count)
                throw new NotSupportedException("Current camera execution retains another unfulfilled role, source, lighting, capture, shadow, depth or fallback obligation.");
            foreach (var requirement in report.RuntimeRequirements)
            {
                if (requirement.Kind == null || !expected.TryGetValue(requirement.Kind, out var binding) || requirement.BindingName != binding
                    || (requirement.Kind == "MaterialKeyword" ? requirement.SubShaderIndex.HasValue || requirement.PassIndex.HasValue
                        : requirement.SubShaderIndex != 0 || requirement.PassIndex != 0)
                    || requirement.NativeBuffer != null || requirement.NativeTexture != null)
                    throw new NotSupportedException("Current camera execution lacks its exact complete source requirement: " + requirement.Kind);
                expected.Remove(requirement.Kind);
            }
            var variants = descriptor.Variants;
            var vertices = variants.Where(variant => variant.Vertex).ToArray(); var pixels = variants.Where(variant => !variant.Vertex).ToArray();
            int maximumPairs = matCap ? 3 : fresnel ? 2 : 1;
            if (vertices.Length == 0 || vertices.Length > maximumPairs || pixels.Length != vertices.Length
                || variants.Count != report.StageConversions.Count || variants.Count != report.OriginalProgramCount
                || report.OutputProgramCount != report.OriginalProgramCount * 2
                || variants.Any(variant => variant.HardwareTier != 3 || variant.VersionToken != (variant.Vertex ? 0x10040u : 0x40u)
                    || variant.LocalKeywords.Count != 0 || variant.UsesFragmentDiscard
                    || variant.GlobalKeywords.Any(keyword => keyword != "_CUSTOMCOLORS_ON" && (!matCap || keyword != "_GRAYSCALE_ON"))
                    || !variant.Vertex && (variant.MaterialOnlyFragment != unchangedFragment || variant.FragmentProgramUnchanged != unchangedFragment)))
                throw new NotSupportedException("Current camera execution differs from its complete typed source pairs or fragment camera/material behavior.");
            string Key(MonoToSpiVariant variant) => string.Join("\0", variant.GlobalKeywords);
            var keys = vertices.Select(Key).ToArray();
            if (keys.Distinct(StringComparer.Ordinal).Count() != vertices.Length
                || !keys.OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(pixels.Select(Key).OrderBy(key => key, StringComparer.Ordinal))
                || !keys.Contains("") || fresnel && vertices.Length == 2 && !keys.Contains("_CUSTOMCOLORS_ON")
                || matCap && keys.Any(key => key != "" && key != "_GRAYSCALE_ON" && key != "_CUSTOMCOLORS_ON\0_GRAYSCALE_ON"))
                throw new NotSupportedException("Current camera execution cannot invent, omit or cross-product an authored feature pair.");
            foreach (var stage in report.StageConversions.Where(stage => stage.Stage == "Fragment"))
                if (stage.WritesFragmentDepth || stage.UsesFragmentDiscard || stage.OriginalInputs == null
                    || unchangedFragment && (stage.OriginalProgramSha256 != stage.OutputProgramSha256 || stage.EyeInputRegister != -1))
                    throw new NotSupportedException("Current camera execution cannot reinterpret fragment depth/discard or change the Material-only fragment.");
        }

        internal static void RequireInputs(PreviewMonoShaderContract contract, Material source)
        {
            bool fresnel = UsesNativeTime(contract.Report);
            var cameras = contract.Buffers.Where(buffer => buffer.Name == "UnityPerCamera").ToArray();
            var stereo = contract.Buffers.Where(buffer => buffer.Name == "UnityStereoViewBuffer").ToArray();
            // MatCap consumes the per-eye view in the fragment, with no separate camera bank.
            if (contract.Report.RuntimeRequirements.Any(requirement => requirement.Kind == MatCap))
            {
                if (cameras.Length != 0 || stereo.Length != 1 || stereo[0].Bytes != 1056
                    || stereo[0].DeferredOriginalInstancing || stereo[0].Fields.Length != 2)
                    throw new NotSupportedException("MatCap requires a single paired view and view-projection bank.");
                bool view = false, vp = false;
                foreach (var field in stereo[0].Fields)
                {
                    if (field.Type != 0 || field.Count != 2 || field.ArraySize != 2 || field.Rows != 4 || field.Components != 4
                        || field.RequiresUnreadProof || source.HasProperty(field.Name))
                        throw new NotSupportedException("MatCap lost its paired matrix layout.");
                    view |= field.Name == "unity_StereoMatrixV" && field.Offset == 256;
                    vp |= field.Name == "unity_StereoMatrixVP" && field.Offset == 512;
                }
                if (!view || !vp) throw new NotSupportedException("MatCap requires both view matrices at their authored offsets.");
                return;
            }
            if (cameras.Length != 1 || cameras[0].Bytes != 144 || cameras[0].DeferredOriginalInstancing
                || cameras[0].Fields.Length != (fresnel ? 3 : 1)
                || stereo.Length != 1 || stereo[0].Bytes != 1056 || stereo[0].DeferredOriginalInstancing || stereo[0].Fields.Length != 2)
                throw new NotSupportedException("Current camera execution lacks its exact declared camera/paired-eye banks.");
            foreach (var field in cameras[0].Fields)
            {
                if (field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0 || field.RequiresUnreadProof || source.HasProperty(field.Name))
                    throw new NotSupportedException("Current camera execution cannot replace an authored or unqualified native camera input.");
                bool unreadCamera = field.Name == "_WorldSpaceCameraPos" && field.Offset == 64 && field.Components == 3
                    && (field.UnreadByProgram || field.UnconsumedVarying);
                bool nativeTime = fresnel && field.Name == "_Time" && field.Offset == 0 && field.Components == 4
                    && !field.UnreadByProgram && !field.UnconsumedVarying;
                bool projection = fresnel && field.Name == "_ProjectionParams" && field.Offset == 80 && field.Components == 4
                    && !field.UnreadByProgram && !field.UnconsumedVarying;
                if (!unreadCamera && !nativeTime && !projection)
                    throw new NotSupportedException("Current camera execution has no exact producer/unread proof for " + field.Name);
            }
            foreach (var field in stereo[0].Fields)
                if (field.Type != 0 || field.Count != 2 || field.ArraySize != 2 || field.RequiresUnreadProof || source.HasProperty(field.Name)
                    || !(field.Name == "unity_StereoMatrixVP" && field.Offset == 512 && field.Rows == 4 && field.Components == 4
                        || field.Name == "unity_StereoWorldSpaceCameraPos" && field.Offset == 1024 && field.Rows == 0 && field.Components == 3))
                    throw new NotSupportedException("Current camera execution changed its exact VP/camera paired-eye ABI.");
        }
    }
}
