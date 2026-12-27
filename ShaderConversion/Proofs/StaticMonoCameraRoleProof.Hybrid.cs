using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class StaticMonoCameraRoleProof
    {
        internal CameraAuxiliaryPassOmission OmittedLighting { get; private set; }

        /// <summary>Prunes to standalone hybrid reports before an exact source and typed-stage replay.</summary>
        public static bool IsStandaloneHybridCandidate(ShaderConversionReport report)
            => report != null && report.MonoToSpi == null && report.StructuralStageOccurrences == null
                && report.RuntimeBufferPlans.Count == 0
                && report.RuntimeRequirements.Count(value => value.Kind == "StandaloneTypedMonoCameraSource"
                    && value.BindingName == "INSTANCING_ON" && value.SubShaderIndex == 0 && value.PassIndex == 0) == 1
                && report.RuntimeRequirements.Any(value => value.NativeMonoCohort?.TypedNativeFields == true);

        private static StaticMonoCameraRoleProof CreateStandaloneHybrid(AssetTypeValueField source, ShaderConversionReport report, string version)
        {
            if (source == null || version == null) throw new ArgumentNullException();
            try
            {
                var schema = ShaderSerializationSchema.Read(source);
                Require(schema.EntrySize == 12 && schema.HasLocalKeywordArrays && !schema.IsPlayer,
                    "Standalone hybrid camera requires the complete local-keyword source layout");
                var layout = ShaderProgramLayout.Read(source, schema.EntrySize, version, true);
                var programs = layout.TargetPrograms;
                Require(!layout.IsMixed && report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                    && programs.Count == report.OutputProgramCount && programs.Count == 2 * report.OriginalProgramCount
                    && report.StageConversions.Count == report.OriginalProgramCount, "Standalone hybrid camera requires complete source and added tables");
                var restored = source.Clone();
                var subs = Items(Field(restored, "m_ParsedForm"), "m_SubShaders");
                Require(subs.Count == 1, "Standalone hybrid camera needs one subshader");
                var passes = Items(subs[0], "m_Passes");
                Require((passes.Count == 1 || passes.Count == 2) && Field(passes[0], "m_HasInstancingVariant").AsBool,
                    "Standalone hybrid camera needs an object-instanced primary with at most one additional role");
                var map = RestoreHybridPass(passes[0], report.OriginalProgramCount, "ForwardBase");
                if (passes.Count == 2)
                    RestoreHybridPass(passes[1], report.OriginalProgramCount, "ForwardAdd");
                ShaderProgramLayout.Read(restored, schema.EntrySize, version, true).Write(programs.Take(report.OriginalProgramCount).ToArray());
                string reconstructed = Hash(restored.WriteToByteArray(false));
                var replay = OriginalMonoInstanceBanksRule.PatchStandaloneTypedNativeCohorts(restored, version, false);
                RequirePreserved(restored.WriteToByteArray(false).SequenceEqual(source.WriteToByteArray(false))
                    && replay.OutputPrograms.Count == programs.Count
                    && replay.OutputPrograms.Zip(programs, (left, right) => left.SequenceEqual(right)).All(same => same)
                    && replay.Report.RuntimeRequirements.Count == report.RuntimeRequirements.Count
                    && replay.Report.RuntimeRequirements.Zip(report.RuntimeRequirements, SameHybridRequirement).All(same => same),
                    "Standalone hybrid camera exact source and ownership replay differs");
                var associations = report.RuntimeRequirements.Where(value => value.NativeMonoCohort != null)
                    .Select(value => value.NativeMonoCohort).ToDictionary(value => value.CompatibilityProgramIndex);
                var copies = new List<StructuralShaderStageOccurrence>();
                var projected = source.Clone();
                // Replay covered every original and generated stage. Only the ordinary
                // base pass belongs to this view. Keep additive lighting in HeldRequirements.
                var sub = Items(Field(projected, "m_ParsedForm"), "m_SubShaders")[0];
                var primary = Items(sub, "m_Passes")[0];
                var additional = passes.Count == 2 ? Items(sub, "m_Passes")[1] : null;
                if (additional != null)
                    ReplaceArray(Array(Field(sub, "m_Passes")), new List<AssetTypeValueField> { primary });
                foreach (var stage in new[] { "progVertex", "progFragment" })
                {
                    bool vertex = stage == "progVertex";
                    var records = Array(Field(Field(primary, stage), "m_SubPrograms"));
                    var kept = new List<AssetTypeValueField>();
                    foreach (var record in records.Children)
                    {
                        int blob = checked((int)Number(record, "m_BlobIndex"));
                        bool instanced = Items(record, "m_GlobalKeywordIndices").Any(value => map[Number(value)] == "INSTANCING_ON");
                        if (blob < report.OriginalProgramCount)
                        {
                            if (!instanced) kept.Add(record);
                            continue;
                        }
                        var authored = associations[blob];
                        var conversion = report.StageConversions[blob - report.OriginalProgramCount];
                        var expected = replay.Report.StageConversions[blob - report.OriginalProgramCount];
                        RequirePreserved(authored.TypedNativeFields != instanced && authored.Stage == (vertex ? 1 : 0)
                            && (!authored.TypedNativeFields || SameStage(conversion, expected)),
                            "A private hybrid camera would allow an opaque or changed typed stage");
                        if (instanced) continue;
                        var original = records.Children.Single(r => Number(r, "m_BlobIndex") == authored.OriginalProgramIndex
                            && Hash(r.WriteToByteArray(false)) == authored.SourceRecordSha256);
                        copies.Add(new StructuralShaderStageOccurrence(0, 0, conversion.Stage, true, authored.OriginalProgramIndex, blob,
                            records.Children.IndexOf(original), authored.RecordIndex, original.WriteToByteArray(false),
                            record.WriteToByteArray(false), System.Array.Empty<RuntimeBufferPlan>()));
                        kept.Add(record);
                    }
                    Require(kept.Count > 0 && kept.Count < records.Children.Count
                        && copies.Any(value => value.Stage == (vertex ? "Vertex" : "Fragment")),
                        "Standalone hybrid camera needs a typed and a held object-instanced cohort in both stages");
                    ReplaceArray(records, kept);
                }
                Field(primary, "m_HasInstancingVariant").AsBool = false;
                var privateForm = Field(projected, "m_ParsedForm");
                string privateName = "Hidden/ShaderConversion/StaticMonoHybridCamera/" + Hash(source.WriteToByteArray(false));
                Field(projected, "m_Name").AsString = privateName;
                Field(privateForm, "m_Name").AsString = privateName;
                var proof = new StaticMonoCameraRoleProof(source, projected, report, null, reconstructed, copies.ToArray(), true);
                if (additional != null)
                    proof.OmittedLighting = new CameraAuxiliaryPassOmission(report, proof.SourceShaderSha256, 1,
                        proof.SourceLightModes[1], Hash(additional.WriteToByteArray(false)),
                        CameraAuxiliaryPassKind.AdditionalLights, proof.SourceLightModeTagNames[1]);
                return proof;
            }
            catch (UnsupportedProgramException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (UnsupportedShaderException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (ShaderValidationException failure) { throw new InvalidDataException(failure.Message, failure); }
        }

        private static Dictionary<long, string> RestoreHybridPass(AssetTypeValueField restoredPass, int originalCount, string role)
        {
            var modes = Items(Field(Field(restoredPass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(modes.Length == 1 && Text(modes[0], "second").Equals(role, StringComparison.OrdinalIgnoreCase),
                "Unexpected standalone hybrid camera pass role, expected " + role);
            var map = Items(restoredPass, "m_NameIndices").ToDictionary(item => Number(item, "second"), item => Text(item, "first"));
            long firstNew = map.Single(item => item.Value == "STEREO_INSTANCING_ON").Key;
            RequirePreserved(map.TryGetValue(firstNew + 1, out var marker) && marker == "ASSET_PIPELINE_COMPATIBILITY"
                && map.Keys.Where(i => i < firstNew).DefaultIfEmpty(-1).Max() == firstNew - 1,
                "Standalone hybrid camera lost the appended name boundary");
            foreach (var stage in new[] { "progVertex", "progFragment" })
            {
                var records = Array(Field(Field(restoredPass, stage), "m_SubPrograms"));
                ReplaceArray(records, records.Children.Where(r => Number(r, "m_BlobIndex") < originalCount).ToList());
            }
            var namesField = Array(Field(restoredPass, "m_NameIndices"));
            ReplaceArray(namesField, namesField.Children.Where(r => Number(r, "second") < firstNew).ToList());
            return map;
        }

        private static bool SameHybridRequirement(ShaderRuntimeRequirement expected, ShaderRuntimeRequirement actual)
        {
            if (expected.NativeMonoCohort == null && expected.OriginalMonoInstanceBank == null)
                return SameRequirement(actual, expected);
            if (actual.Kind != expected.Kind || actual.BindingName != expected.BindingName || actual.Detail != expected.Detail
                || actual.SubShaderIndex != expected.SubShaderIndex || actual.PassIndex != expected.PassIndex) return false;
            if (expected.OriginalMonoInstanceBank != null)
                return actual.OriginalMonoInstanceBank?.OriginalProgramIndex == expected.OriginalMonoInstanceBank.OriginalProgramIndex
                    && actual.OriginalMonoInstanceBank.Stage == expected.OriginalMonoInstanceBank.Stage;
            var a = actual.NativeMonoCohort; var b = expected.NativeMonoCohort;
            return a != null && a.OriginalProgramIndex == b.OriginalProgramIndex && a.Stage == b.Stage
                && a.CompatibilityProgramIndex == b.CompatibilityProgramIndex && a.RecordIndex == b.RecordIndex
                && a.TypedNativeFields == b.TypedNativeFields && a.LinkedOriginalProgramIndices.SequenceEqual(b.LinkedOriginalProgramIndices)
                && a.SourceRecordSha256 == b.SourceRecordSha256 && a.RecordSha256 == b.RecordSha256
                && a.SourceProgramSha256 == b.SourceProgramSha256 && a.ProgramSha256 == b.ProgramSha256;
        }
    }
}
