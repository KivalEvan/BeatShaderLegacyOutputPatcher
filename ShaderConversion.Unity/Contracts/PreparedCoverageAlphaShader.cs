using System;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // These qualified source families use alpha for coverage, not host bloom.
    internal sealed class PreparedCoverageAlphaShader
    {
        internal long PathId { get; }
        internal string Name { get; }
        internal string Sha256 { get; }
        internal ShaderConversionReport Report { get; }
        internal PreparedInputAdaptation Adaptation { get; }

        private PreparedCoverageAlphaShader(ShaderConversionReport report, OriginalPrivateShaderProjection projection,
            PreparedInputAdaptation adaptation)
        {
            Report = report;
            Adaptation = adaptation;
            PathId = projection.PrivateId;
            Name = Get(projection.PrivateTree, "m_Name").AsString;
            Sha256 = projection.PrivateSha256;
        }

        private static bool Requires(ShaderConversionReport report, string kind) => report.RuntimeRequirements.Any(requirement =>
            requirement.Kind == kind && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0);

        // Call only after NativeAuthoredCameraRole.Read has qualified the complete source family.
        internal static PreparedCoverageAlphaShader TryPrepare(PreparationArchive source, ShaderConversionReport report,
            out PreparationArchive output)
        {
            output = source;
            if (report.MonoToSpi?.OriginalMonoOnly != true) return null;
            bool opaque = Requires(report, "MonoToSpiDebrisBindings") && Requires(report, "MonoToSpiDebrisPassScheduling");
            if (!opaque && !Requires(report, "OriginalTextureTransformDraw")) return null;
            // For the opaque discard pass, zero alpha only where it actually covers the scene.
            // Masking alpha would leave the now-occluded background's bloom behind.
            string field = opaque ? "srcBlendAlpha" : "colMask";
            float oldValue = opaque ? 1f : 15f;
            float newValue = opaque ? 0f : 14f;
            try
            {
                var projection = OriginalPrivateShaderProjection.Create(source, report, (original, version, bigEndian) =>
                {
                    var parsed = Get(original, "m_ParsedForm");
                    var subshaders = Items(parsed, "m_SubShaders");
                    string fallback = Get(parsed, "m_FallbackName").AsString;
                    if (subshaders.Count != 1 || !(string.IsNullOrEmpty(fallback) || fallback.Equals("False", StringComparison.OrdinalIgnoreCase)))
                        throw new NotSupportedException("Coverage-alpha projection requires the exact sole source subshader without fallback.");
                    var passes = Items(subshaders[0], "m_Passes");
                    if (passes.Count != 1 || Number(passes[0], "m_Type") != 0)
                        throw new NotSupportedException("Coverage-alpha projection requires the exact sole color pass.");
                    var state = Get(passes[0], "m_State"); var blend = Get(state, "rtBlend0");
                    bool Literal(string field, float value) => Get(Get(blend, field), "name").AsString == "<noninit>"
                        && Get(Get(blend, field), "val").AsFloat == value;
                    float src = opaque ? 1f : 5f;
                    float dst = opaque ? 0f : 10f;
                    if (!Literal("colMask", 15) || !Literal("srcBlend", src) || !Literal("destBlend", dst)
                        || !Literal("srcBlendAlpha", src) || !Literal("destBlendAlpha", dst)
                        || !Literal("blendOp", 0) || !Literal("blendOpAlpha", 0) || Get(state, "rtSeparateBlend").AsBool
                        || Get(Get(state, "zWrite"), "name").AsString != "<noninit>" || Get(Get(state, "zWrite"), "val").AsFloat != (opaque ? 1f : 0f))
                        throw new NotSupportedException("Coverage-alpha projection requires the exact source blending and depth state.");
                    var changed = original.Clone();
                    var form = Get(changed, "m_ParsedForm");
                    var pass = Items(Items(form, "m_SubShaders")[0], "m_Passes")[0];
                    var scalar = Get(Get(Get(Get(pass, "m_State"), "rtBlend0"), field), "val");
                    var payload = original.WriteToByteArray(bigEndian);
                    scalar.AsFloat = newValue;
                    string name = "Hidden/ShaderConversion/CoverageAlpha/" + PreviewCameraCaptureArtifact.Hash(payload);
                    Get(changed, "m_Name").AsString = Get(form, "m_Name").AsString = name;
                    var restored = changed.Clone();
                    var restoredForm = Get(restored, "m_ParsedForm");
                    var restoredPass = Items(Items(restoredForm, "m_SubShaders")[0], "m_Passes")[0];
                    Get(Get(Get(Get(restoredPass, "m_State"), "rtBlend0"), field), "val").AsFloat = oldValue;
                    Get(restored, "m_Name").AsString = Get(original, "m_Name").AsString;
                    Get(restoredForm, "m_Name").AsString = Get(parsed, "m_Name").AsString;
                    if (!restored.WriteToByteArray(bigEndian).AsSpan().SequenceEqual(payload))
                        throw new System.IO.InvalidDataException("Coverage-alpha projection changed its exact source beyond names and one alpha state scalar.");
                    return changed;
                });
                output = projection.Archive;
                return new PreparedCoverageAlphaShader(report, projection, opaque
                    ? PreparedInputAdaptation.ClearCoveredTargetBloomAlpha : PreparedInputAdaptation.PreserveTargetBloomAlpha);
            }
            catch (NotSupportedException)
            {
                // Preserve the normal source execution when the optional coverage policy cannot qualify.
                return null;
            }
        }
    }
}
