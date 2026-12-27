using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Stored SPI remains original evidence. Every compatibility executable is
    // separately generated from its own MONO family and exact source-eye words.
    internal static class OriginalMixedSpiRetention
    {
        private const string Kind = "UnadmittedRetainedOriginalMixedSpiSource";

        internal static StageConversionResult Prove(AssetTypeValueField record, Func<long, string> name, int stage, byte[] program)
        {
            var layout = OriginalSpiSourceLayout.Read(record, name, stage, true);
            var source = D3D11Original2021Source.Preserve(program, layout.Plan);
            RequireProgram(source.RejectionKind, "Mixed source retained original SPI: " + string.Join("; ", source.Diagnostics));
            RequirePreserved(source.Program.SequenceEqual(program), "Mixed source SPI retention changed an executable");
            return source;
        }

        internal static ShaderRuntimeRequirement Requirement(int original, int subshader, int pass)
            => new ShaderRuntimeRequirement(Kind, "OriginalProgram" + original,
                "UNFULFILLED exact original stored SPI program/selector and source physical-instance parity, matrix/layer association, complete native buffer words including unread fields and padding, texture views/samplers, producer timing and lifetime. This executable remains byte-identical and unmarked. Every compatibility SPI family is separately generated from its exact original MONO program and needs complete original left/right source-eye native banks, viewports, paired draw/geometry/state/targets and source scheduling. Retention proves neither MONO/SPI numeric equivalence nor native delivery; no value, provider or runtime admission is supplied.", subshader, pass);

        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report, string version)
        {
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == Kind).ToArray();
            if (requirements.Length == 0) return;
            VerifyOriginals(before, after);
            var schema = ShaderSerializationSchema.Read(before);
            var storage = ShaderProgramLayout.Read(before, schema.EntrySize, version);
            var programs = storage.TargetPrograms.Select(UnityProgram.Parse).ToArray();
            string keys = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var found = new HashSet<string>(StringComparer.Ordinal);
            var subs = Items(Field(before, "m_ParsedForm"), "m_SubShaders");
            for (int sub = 0; sub < subs.Count; sub++)
            {
                var passes = Items(subs[sub], "m_Passes");
                for (int pass = 0; pass < passes.Count; pass++)
                {
                    var originalPass = passes[pass];
                    var names = Items(originalPass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    string Name(long index) { RequirePreserved(names.TryGetValue(index, out var name), "Mixed source SPI name association changed"); return name; }
                    foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    foreach (var record in storage.TargetRecords(originalPass, stage.Item1))
                    {
                        if (!Items(record, keys).Select(Number).Select(Name).Contains("STEREO_INSTANCING_ON")) continue;
                        int index = checked((int)Number(record, "m_BlobIndex"));
                        Prove(record, Name, stage.Item2, programs[index].Dxbc);
                        string identity = sub + ":" + pass + ":OriginalProgram" + index;
                        RequirePreserved(requirements.Any(requirement => requirement.SubShaderIndex == sub && requirement.PassIndex == pass
                            && requirement.BindingName == "OriginalProgram" + index), "Mixed source SPI requirement omits an original program");
                        found.Add(identity);
                    }
                }
            }
            RequirePreserved(requirements.All(requirement => found.Contains(requirement.SubShaderIndex + ":" + requirement.PassIndex + ":" + requirement.BindingName)),
                "Mixed source SPI requirement has no original program association");
        }

        internal static void VerifyOriginals(AssetTypeValueField before, AssetTypeValueField after)
        {
            var oldSubs = Items(Field(before, "m_ParsedForm"), "m_SubShaders");
            var newSubs = Items(Field(after, "m_ParsedForm"), "m_SubShaders");
            RequirePreserved(oldSubs.Count == newSubs.Count, "Mixed source subshader count changed");
            for (int sub = 0; sub < oldSubs.Count; sub++)
            {
                var oldPasses = Items(oldSubs[sub], "m_Passes"); var newPasses = Items(newSubs[sub], "m_Passes");
                RequirePreserved(oldPasses.Count == newPasses.Count, "Mixed source pass count changed");
                for (int pass = 0; pass < oldPasses.Count; pass++)
                {
                    var original = oldPasses[pass]; var projected = newPasses[pass].Clone();
                    var oldNames = Items(original, "m_NameIndices"); var newNames = Items(projected, "m_NameIndices");
                    RequirePreserved(newNames.Select(name => Number(name, "second")).Distinct().Count() == newNames.Count
                        && newNames.Select(name => Text(name, "first")).Distinct(StringComparer.Ordinal).Count() == newNames.Count,
                        "Mixed source names have conflicting index or semantic associations");
                    RequirePreserved(oldNames.All(name => newNames.Count(candidate => Number(candidate, "second") == Number(name, "second")
                        && candidate.WriteToByteArray(false).SequenceEqual(name.WriteToByteArray(false))) == 1), "Mixed source original name association changed");
                    ReplaceArray(Array(Field(projected, "m_NameIndices")), oldNames.Select(name => name.Clone()).ToList());
                    foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    {
                        if (original[stage].IsDummy) continue;
                        var records = Array(Field(Field(projected, stage), "m_SubPrograms"));
                        var oldRecords = Items(Field(original, stage), "m_SubPrograms");
                        RequirePreserved(records.Children.Count >= oldRecords.Count && oldRecords.Zip(records.Children,
                            (old, current) => old.WriteToByteArray(false).SequenceEqual(current.WriteToByteArray(false))).All(same => same),
                            "Mixed source original selector/record occurrence changed");
                        ReplaceArray(records, oldRecords.Select(record => record.Clone()).ToList());
                    }
                    RequirePreserved(original.WriteToByteArray(false).SequenceEqual(projected.WriteToByteArray(false)),
                        "Mixed source pass state or non-record metadata changed");
                }
            }
        }
    }
}
