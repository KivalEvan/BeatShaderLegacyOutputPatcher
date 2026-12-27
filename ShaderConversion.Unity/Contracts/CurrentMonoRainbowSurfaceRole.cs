using System;
using System.Linq;

namespace ShaderConversion.Unity
{
    // The engine labels do not authorize lighting. The equivalent-selector
    // reader independently checks the complete normalized original and SPI stages.
    internal static class CurrentMonoRainbowSurfaceRole
    {
        internal const string Selection = "MonoToSpiRainbowSurfaceSelection";
        internal const string Bindings = "MonoToSpiRainbowSurfaceBindings";
        internal const string Properties = "MonoToSpiRainbowSurfaceProperties";

        internal static bool Applies(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(requirement => requirement.Kind == Selection);

        internal static void RequireReport(ShaderConversionReport report)
        {
            var mono = report.MonoToSpi;
            if (mono == null || !mono.OriginalMonoOnly || mono.Pass.Lighting
                || !string.Equals(mono.Pass.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                || report.RuntimeBufferPlans.Count != 0 || report.StructuralStageOccurrences != null
                || report.OriginalProgramCount != 12 || report.OutputProgramCount != 24
                || report.StageConversions.Count != 12 || mono.Variants.Count != 12
                || mono.Variants.Count(variant => variant.Vertex) != 8
                || mono.Variants.Any(variant => variant.UsesFragmentDiscard
                    || !variant.Vertex && (variant.MaterialOnlyFragment || variant.FragmentProgramUnchanged))
                || report.StageConversions.Any(stage => stage.WritesFragmentDepth || stage.UsesFragmentDiscard))
                throw new NotSupportedException("Equivalent timed surface execution requires the complete sole unlit MONO color family.");

            Require(Selection, "OriginalRainbowSurfaceSelectors");
            Require(Bindings, "UnityStereoViewBuffer");
            Require(Properties, "Props");
            Require("MonoToSpiNativeBinding", "UnityStereoViewBuffer");
            Require("PassRouting", mono.Pass.LightMode);
            Require("MaterialKeyword", SupportContract.Keyword, false);
            var authored = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
            if (authored.Length > 1 || report.RuntimeRequirements.Count != 6 + authored.Length
                || authored.Length == 1 && (authored[0].AuthoredSubshaderSelection?.AuthoredSubshaderCount != 1
                    || authored[0].AuthoredSubshaderSelection.AuthoredPasses.Count != 1))
                throw new NotSupportedException("Equivalent timed surface execution cannot assume another authored input or dependency obligation.");

            void Require(string kind, string binding, bool pass = true)
            {
                var matches = report.RuntimeRequirements.Where(requirement => requirement.Kind == kind).ToArray();
                if (matches.Length != 1 || matches[0].BindingName != binding
                    || (pass ? matches[0].SubShaderIndex != 0 || matches[0].PassIndex != 0
                        : matches[0].SubShaderIndex.HasValue || matches[0].PassIndex.HasValue)
                    || matches[0].NativeBuffer != null || matches[0].NativeTexture != null)
                    throw new NotSupportedException("Equivalent timed surface execution lacks the exact scoped obligation: " + kind + ".");
            }
        }

        // Checked during family preparation, for every exact selector state.
        internal static bool HasCurrentClock(PreviewMonoShaderContract contract)
        {
            var camera = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerCamera");
            if (camera == null || camera.Bytes != 144 || camera.DeferredOriginalInstancing || camera.Fields.Length != 2)
                return false;
            return camera.Fields.All(field => field.Type == 0 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                    && !field.RequiresUnreadProof)
                && camera.Fields.Count(field => field.Name == "_Time" && field.Offset == 0 && field.Components == 4
                    && !field.UnreadByProgram && !field.UnconsumedVarying) == 1
                && camera.Fields.Count(field => field.Name == "_WorldSpaceCameraPos" && field.Offset == 64 && field.Components == 3
                    && (field.UnreadByProgram || field.UnconsumedVarying)) == 1
                && contract.Buffers.SelectMany(buffer => buffer.Fields).Count(field => field.Name == "_Time") == 1;
        }
    }
}
