using System;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // BIRP Always runs independently of lighting. Only this sole, complete source
        // pass gains explicit DrawMesh selection; URP stock routing is not assumed.
        private static bool QualifySoleAlwaysCameraPass(AssetTypeValueField tree, ShaderConversionReport report,
            AssetsFileInstance assets)
        {
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count == 0) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count != 1) return false;
            var pass = passes[0];
            if (Number(pass, "m_Type") != 0 || Get(pass, "m_UseName").AsString != ""
                || Get(pass, "m_TextureName").AsString != "") return false;
            var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("Always", StringComparison.OrdinalIgnoreCase)) return false;
            // Older/unknown optional receipts grant no new pass-role authority.
            if (report.StructuralStageOccurrences?.FormatVersion != 1) return false;
            var routing = report.RuntimeRequirements.Where(requirement => requirement.Kind == "PassRouting"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0).ToArray();
            Require(routing.Length == 1 && string.Equals(routing[0].BindingName, modes[0], StringComparison.OrdinalIgnoreCase),
                "Sole Always preview needs one exact primary pass routing requirement.");
            var programs = ReadCaptureVariantPrograms(tree, assets);
            var occurrences = ReadStructuralStageOccurrences(tree, assets, report, programs);
            Require(occurrences != null && new[] { "progVertex", "progFragment" }
                .All(stage => occurrences.Expected(report, 0, stage).Length != 0),
                "Sole Always preview needs complete source/added SPI vertex and fragment associations.");
            // The existing structural path permits retained MONO/SPS cohorts and
            // regenerates every full record/envelope/program, including ABI/requirements.
            // Its name reflects its original depth caller; it supplies no depth here.
            ValidateAssociatedCameraProgramsCore(tree, report, UsesLegacyKeywordSchema(tree),
                assets.file.Metadata.UnityVersion, structuralDepth: true);
            return true;
        }
    }
}
