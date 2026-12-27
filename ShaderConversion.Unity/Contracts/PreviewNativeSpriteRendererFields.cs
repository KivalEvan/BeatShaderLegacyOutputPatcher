using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool NativeSpriteRendererFields;
        internal static bool HasNativeSpriteRendererFieldReport(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalNativeSpriteRendererBuffer");

        // Unity 6000.3 UnitySprites.cginc retains this non-instanced native bank. Its values and
        // padding stay engine-owned; this proof grants no private buffer or authored-value upload.
        internal static void QualifyNativeSpriteRendererFields(PreviewMonoShaderContract contract)
        {
            Require(HasNativeSpriteRendererFieldReport(contract.Report) && contract.HasNonInstancedViewer
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                    || buffer.Name == "UnityDrawCallInfo"), "Native Sprite fields require the exact non-instanced source cohort.");
            var groups = contract.Buffers.Where(buffer => buffer.Name == "UnityPerDrawSprite").ToArray();
            Require(groups.Length == 1 && groups[0].Bytes == 32 && !groups[0].DeferredOriginalInstancing,
                "Native Sprite fields require the unchanged canonical 32-byte engine bank.");
            var group = groups[0];
            Require(group.Fields.Length >= 2 && group.Fields.Length <= 3
                && group.Fields.Count(field => field.Name == "_RendererColor") == 1 && group.Fields.Count(field => field.Name == "_Flip") == 1,
                "Native Sprite fields require complete Color/Flip declarations without duplicates.");
            var plans = contract.Report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalNativeSpriteRendererBuffer"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex && requirement.NativeBuffer != null
                && requirement.NativeBuffer.SourceBufferName == group.Name && requirement.NativeBuffer.ByteSize == 32).Select(requirement => requirement.NativeBuffer).ToArray();
            foreach (var field in group.Fields)
            {
                int offset = field.Name == "_RendererColor" ? 0 : field.Name == "_Flip" ? 16 : field.Name == "_EnableExternalAlpha" ? 24 : -1;
                int components = field.Name == "_RendererColor" ? 4 : field.Name == "_Flip" ? 2 : 1;
                Require(offset >= 0 && field.Offset == offset && field.Components == components && field.Type == 0
                    && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                    && plans.Any(plan => plan.Members.Any(member => !member.IsMaterialProperty
                        && member.Parameter.Semantic == field.Name && member.Parameter.ByteOffset == offset
                        && member.Parameter.ComponentCount == components && member.Parameter.MatrixRows == 0
                        && member.Parameter.ArrayCount == 0 && (int)member.Parameter.NumericType == 0)),
                    "Native Sprite field differs from its report-bound target engine ABI: " + field.Name + ".");
            }
            Require(!contract.Buffers.Where(buffer => buffer != group).SelectMany(buffer => buffer.Fields)
                .Any(field => group.Fields.Any(native => native.Name == field.Name)), "Native Sprite engine fields have another buffer alias.");
            contract.NativeSpriteRendererFields = true;
        }

        private static PreviewMaterialPassFamily ReadNativeSpriteRendererFieldFamily(byte[] bytes, ShaderConversionReport report,
            PreviewMaterialArtifactSnapshot snapshot)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                bool legacy = UsesLegacyKeywordSchema(tree);
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count == 0 || Items(subs[0], "m_Passes").Count != 1) return null;
                var pass = Items(subs[0], "m_Passes")[0];
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return null;
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                foreach (var state in cohorts.States)
                {
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    foreach (var stage in new[] { "progVertex", "progFragment" })
                    {
                        var records = Items(Get(pass, stage), "m_SubPrograms").Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                            && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                        var domain = new HashSet<string>(records.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                        Require(records.Count(record => state.All(selector => !domain.Contains(selector.Key)
                            || Keywords(record, names, legacy).Contains(selector.Key) == selector.Value)) == 1,
                            "Native Sprite feature selection has ambiguous or missing stage programs.");
                    }
                    var contract = ReadTree(tree, report, legacy, 0, state);
                    contract.NativeSpriteFeatures = true;
                    QualifyNativeSpriteRendererFields(contract);
                    Require(!HasSpriteLightingBuffer(contract) && PreviewNativeSpriteInputs.HasLayout(contract),
                        "Native Sprite fields require an ordinary unlit native Sprite input contract.");
                }
                return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, Array.Empty<string>(), snapshot: snapshot, nativeSpriteFeatures: true);
            });
    }
}
