using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private static void ValidateTypedMonoArrayCapture(AssetTypeValueField tree, ShaderConversionReport report, string version)
        {
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == "TypedMonoArrayCapture").ToArray();
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            Require(requirements.Length == 1 && requirements[0].SubShaderIndex == 0 && requirements[0].PassIndex == 0
                && requirements[0].BindingName == "_GrabTexture" && requirements[0].NativeTexture?.BindingName == "_GrabTexture"
                && requirements[0].NativeTexture.TextureDimension == 5 && subs.Count == 1,
                "Typed MONO capture requires its exact full-eye array report and primary owner.");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count >= 2 && passes.Count <= 4 && Number(passes[0], "m_Type") == 2
                && Get(passes[0], "m_TextureName").AsString == "" && passes.Skip(1).All(pass => Number(pass, "m_Type") == 0)
                && !report.RuntimeRequirements.Any(requirement => requirement.Kind.StartsWith("UnadmittedOriginalPaired", System.StringComparison.Ordinal)
                    || requirement.Kind == "UnadmittedOriginalSpsCapture" || requirement.Kind == "UnadmittedOriginalSpiCapture"),
                "Typed MONO capture does not provide original paired banks, source-eye services or unknown capture interleavings.");
            Require(!Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props").Any(property =>
                    Get(property, "m_Name").AsString == "_GrabTexture" || Get(property, "m_Name").AsString == "_GrabTexture_TexelSize"),
                "Typed MONO capture cannot replace authored capture inputs.");
            // Full regeneration checks the original and added selector/model/tier records,
            // metadata/envelope bindings and every program, including unscheduled passes.
            // Its native-field rule independently proves each original link and generated
            // physical-eye sample while preserving original XY and derivative instructions.
            ValidateAssociatedCameraProgramsCore(tree, report, UsesLegacyKeywordSchema(tree), version, false, true);
        }
    }
}
