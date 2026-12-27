using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Independent replay starts from original pass records/envelopes, not conversion's mutable Variant objects.
    internal static class OriginalPairedStaticGeometryReplay
    {
        internal const string Kind = "UnadmittedOriginalPairedStaticGeometrySource";
        private sealed class Entry
        {
            internal int Stage, Index, Tier, Model;
            internal string[] Global, Local;
            internal AssetTypeValueField Record;
            internal OriginalTessellationSourceData Source;
        }

        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report, string version)
        {
            var required = report.RuntimeRequirements.Where(r => r.Kind == Kind
                || r.OriginalTessellationSource?.PairedStaticGeometryCorrection != null).ToArray();
            if (required.Length == 0) return;
            RequirePreserved(required.All(r => r.Kind == Kind && r.SubShaderIndex.HasValue && r.PassIndex.HasValue
                && r.OriginalTessellationSource?.PairedStaticGeometryCorrection != null
                && !r.OriginalTessellationSource.RuntimeAdmissionAllowed), "Paired geometry source kind, pass or typed obligation differs");
            var schema = ShaderSerializationSchema.Read(before);
            OriginalSpiPipelineSourceRule.VerifyPreservation(before, after, schema.EntrySize, version);
            var original = ShaderProgramLayout.Read(before, schema.EntrySize, version).TargetPrograms;
            var emitted = ShaderProgramLayout.Read(after, schema.EntrySize, version, converted: true).TargetPrograms;
            RequirePreserved(original.Count == report.OriginalProgramCount && emitted.Count == report.OutputProgramCount
                && original.Zip(emitted, (a, b) => a.SequenceEqual(b)).All(v => v), "Paired geometry imported program prefix differs");
            var covered = new HashSet<int>();
            foreach (var group in required.GroupBy(r => Tuple.Create(r.SubShaderIndex.Value, r.PassIndex.Value)))
            {
                var pass = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[group.Key.Item1], "m_Passes")[group.Key.Item2];
                var output = Items(Items(Field(after, "m_ParsedForm"), "m_SubShaders")[group.Key.Item1], "m_Passes")[group.Key.Item2];
                var names = Items(pass, "m_NameIndices").ToDictionary(n => Number(n, "second"), n => Text(n, "first"));
                string[] Keys(AssetTypeValueField r, bool local) => local && schema.EntrySize == 8 ? System.Array.Empty<string>()
                    : Items(r, local ? "m_LocalKeywordIndices" : schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices")
                        .Select(Number).Select(n => names[n]).ToArray();
                var entries = new List<Entry>();
                foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progGeometry", 2), Tuple.Create("progFragment", 0) })
                foreach (var record in Items(Field(pass, stage.Item1), "m_SubPrograms").Where(r => Number(r, "m_GpuProgramType") >= 15 && Number(r, "m_GpuProgramType") <= 20))
                {
                    entries.Add(new Entry { Stage = stage.Item2, Index = checked((int)Number(record, "m_BlobIndex")),
                        Tier = checked((int)Number(record, "m_ShaderHardwareTier")), Model = Number(record, "m_GpuProgramType") % 2 == 0 ? 5 : 4,
                        Record = record, Global = Keys(record, false), Local = Keys(record, true) });
                }
                var selected = new List<Entry>();
                foreach (var source in group.Select(r => r.OriginalTessellationSource))
                {
                    var record = entries.FirstOrDefault(e => e.Stage == source.Stage && e.Index == source.OriginalProgramIndex
                        && source.PairedStaticGeometryCorrection.StereoRecordSha256 == Hash(e.Record.WriteToByteArray(false)));
                    RequirePreserved(record != null && source.OriginalPipelineStages.SequenceEqual(new[] { 1, 2, 0 }),
                        "Paired geometry source stage occurrence differs");
                    selected.Add(new Entry { Stage = record.Stage, Index = record.Index, Tier = record.Tier, Model = record.Model,
                        Record = record.Record, Global = record.Global, Local = record.Local, Source = source });
                }
                bool Compatible(Entry a, Entry b)
                {
                    var left = entries.Where(e => e.Stage == a.Stage).ToArray(); var right = entries.Where(e => e.Stage == b.Stage).ToArray();
                    var global = new HashSet<string>(left.SelectMany(e => e.Global), StringComparer.Ordinal); global.IntersectWith(right.SelectMany(e => e.Global));
                    var local = new HashSet<string>(left.SelectMany(e => e.Local), StringComparer.Ordinal); local.IntersectWith(right.SelectMany(e => e.Local));
                    string Words(IEnumerable<string> value) => string.Join("|", value.OrderBy(v => v, StringComparer.Ordinal).Select(v => v.Length + ":" + v));
                    return a.Tier == b.Tier && a.Model == b.Model && Words(a.Global.Where(global.Contains)) == Words(b.Global.Where(global.Contains))
                        && Words(a.Local.Where(local.Contains)) == Words(b.Local.Where(local.Contains));
                }
                bool IsSelected(Entry entry) => selected.Any(e => e.Stage == entry.Stage && e.Index == entry.Index
                    && e.Record.WriteToByteArray(false).SequenceEqual(entry.Record.WriteToByteArray(false)));
                int tuples = 0;
                foreach (var vertex in entries.Where(e => e.Stage == 1 && e.Global.Contains("STEREO_INSTANCING_ON")))
                foreach (var geometry in entries.Where(e => e.Stage == 2 && e.Global.Contains("STEREO_INSTANCING_ON") && Compatible(vertex, e)))
                foreach (var pixel in entries.Where(e => e.Stage == 0 && e.Global.Contains("STEREO_INSTANCING_ON") && Compatible(vertex, e) && Compatible(geometry, e)))
                {
                    RequirePreserved(++tuples <= 4096, "Paired geometry original complete-cohort proof budget exceeded");
                    var tuple = new[] { vertex, geometry, pixel };
                    RequirePreserved(!tuple.Any(IsSelected) || tuple.All(IsSelected),
                        "Paired geometry original cohort contains an unqualified stage partner");
                }
                tuples = 0;
                var partners = selected.ToDictionary(e => e, e => new HashSet<int>());
                foreach (var vertex in selected.Where(e => e.Stage == 1))
                foreach (var geometry in selected.Where(e => e.Stage == 2 && Compatible(vertex, e)))
                foreach (var pixel in selected.Where(e => e.Stage == 0 && Compatible(vertex, e) && Compatible(geometry, e)))
                {
                    RequirePreserved(++tuples <= 4096, "Paired geometry imported complete-cohort proof budget exceeded");
                    var tuple = new[] { vertex, geometry, pixel };
                    Replay(pass, output, original, emitted, tuple.Select(e => e.Source).ToArray(), schema);
                    foreach (var entry in tuple)
                    {
                        covered.Add(entry.Source.PairedStaticGeometryCorrection.CompatibilityProgramIndex);
                        foreach (var peer in tuple.Where(e => e != entry)) partners[entry].Add(peer.Index);
                    }
                }
                RequirePreserved(selected.All(e => partners[e].OrderBy(i => i).SequenceEqual(e.Source.LinkedOriginalProgramIndices)),
                    "Paired geometry complete source partner cohort differs");
            }
            RequirePreserved(required.All(r => covered.Contains(r.OriginalTessellationSource.PairedStaticGeometryCorrection.CompatibilityProgramIndex)),
                "Paired geometry reported source lacks a complete replayed cohort");
        }

        internal static IReadOnlyList<StageConversionResult> Replay(AssetTypeValueField originalPass, AssetTypeValueField emittedPass,
            IReadOnlyList<byte[]> originalPrograms, IReadOnlyList<byte[]> emittedPrograms,
            IReadOnlyList<OriginalTessellationSourceData> sources, ShaderSerializationSchema schema)
        {
            RequirePreserved(sources != null && sources.Count == 3 && sources.Select(s => s.Stage).SequenceEqual(new[] { 1, 2, 0 })
                && sources.All(s => s.PairedStaticGeometryCorrection != null && !s.RuntimeAdmissionAllowed), "Paired geometry replay requires complete reported source stages");
            var names = Items(originalPass, "m_NameIndices").ToDictionary(n => Number(n, "second"), n => Text(n, "first"));
            string Name(long n) => names.TryGetValue(n, out var value) ? value : throw new UnsupportedShaderException("Paired geometry replay source name is missing");
            var marker = Items(emittedPass, "m_NameIndices").Where(n => Text(n, "first") == "ASSET_PIPELINE_COMPATIBILITY").ToArray();
            RequirePreserved(marker.Length == 1 && !names.ContainsKey(Number(marker[0], "second")), "Paired geometry replay compatibility name differs");
            var mono = new List<UnityProgram>(); var stereo = new List<UnityProgram>();
            var monoPlans = new List<OriginalSpiPipelineStagePlan>(); var stereoPlans = new List<OriginalSpiPipelineStagePlan>();
            IReadOnlyList<OriginalStaticFirstEyeField> geometryFields = null;
            string[] stages = { "progVertex", "progGeometry", "progFragment" };
            for (int n = 0; n < sources.Count; n++)
            {
                var source = sources[n]; var data = source.PairedStaticGeometryCorrection;
                RequirePreserved(data.OriginalPassSha256 == Hash(originalPass.WriteToByteArray(false)), "Paired geometry replay original pass/state differs");
                var records = Items(Field(originalPass, stages[n]), "m_SubPrograms");
                AssetTypeValueField Find(int index, string hash)
                {
                    var matches = records.Where(r => Number(r, "m_BlobIndex") == index && Hash(r.WriteToByteArray(false)) == hash).ToArray();
                    RequirePreserved(matches.Length > 0 && index >= 0 && index < originalPrograms.Count, "Paired geometry replay original stage occurrence is missing");
                    return matches[0];
                }
                var m = Find(data.MonoProgramIndex, data.MonoRecordSha256); var s = Find(source.OriginalProgramIndex, data.StereoRecordSha256);
                var emitted = Items(Field(emittedPass, stages[n]), "m_SubPrograms")
                    .Where(r => Number(r, "m_BlobIndex") == data.CompatibilityProgramIndex).ToArray();
                RequirePreserved(emitted.Length == 1 && data.CompatibilityProgramIndex >= originalPrograms.Count
                    && data.CompatibilityProgramIndex < emittedPrograms.Count, "Paired geometry replay compatibility occurrence is missing");
                string keys = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
                RequirePreserved(Items(emitted[0], keys).Select(Number).SequenceEqual(Items(s, keys).Select(Number)
                    .Concat(new[] { Number(marker[0], "second") })), "Paired geometry replay compatibility selector differs");
                var restored = emitted[0].Clone(); SetNumber(Field(restored, "m_BlobIndex"), source.OriginalProgramIndex);
                ReplaceArray(Array(Field(restored, keys)), Items(s, keys).Select(k => k.Clone()).ToList());
                RequirePreserved(restored.WriteToByteArray(false).SequenceEqual(s.WriteToByteArray(false)), "Paired geometry replay compatibility native metadata differs");
                var mp = UnityProgram.Parse(originalPrograms[data.MonoProgramIndex]); var sp = UnityProgram.Parse(originalPrograms[source.OriginalProgramIndex]);
                string[] Keys(AssetTypeValueField r) => Items(r, schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(Number).Select(Name).ToArray();
                string[] Local(AssetTypeValueField r) => schema.EntrySize == 8 ? System.Array.Empty<string>()
                    : Items(r, "m_LocalKeywordIndices").Select(Number).Select(Name).ToArray();
                var mk = Keys(m); var sk = Keys(s); var ml = Local(m); var sl = Local(s);
                RequirePreserved(!mk.Contains("STEREO_INSTANCING_ON") && sk.Contains("STEREO_INSTANCING_ON")
                    && mk.SequenceEqual(sk.Where(k => k != "STEREO_INSTANCING_ON"))
                    && ml.SequenceEqual(sl) && mp.LocalKeywords.SequenceEqual(ml) && sp.LocalKeywords.SequenceEqual(sl)
                    && Number(m, "m_ShaderHardwareTier") == Number(s, "m_ShaderHardwareTier")
                    && mp.ProgramType == Number(m, "m_GpuProgramType") && sp.ProgramType == Number(s, "m_GpuProgramType")
                    && mp.ProgramType == sp.ProgramType && mp.Keywords.SequenceEqual(mk) && sp.Keywords.SequenceEqual(sk)
                    && OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(mp, sp), "Paired geometry replay source model/tier/feature/envelope correspondence differs");
                RequirePreserved(data.MonoEnvelopeSha256 == Hash(mp.Encode()) && data.StereoEnvelopeSha256 == Hash(sp.Encode())
                    && data.MonoProgramSha256 == Hash(mp.Dxbc) && data.StereoProgramSha256 == Hash(sp.Dxbc), "Paired geometry replay original envelope/hash differs");
                var mf = OriginalSpiSourceLayout.Read(m, Name, 0, false); var sf = OriginalSpiSourceLayout.Read(s, Name, 0, true);
                RequirePreserved(source.Buffers.Count == sf.Buffers.Count && source.Buffers.Zip(sf.Buffers, (a, b) =>
                    a.Register == b.Register && a.ContainsAdaptedInt32Eye == b.ContainsAdaptedInt32Eye
                    && a.Layout.SourceBufferName == b.Layout.SourceBufferName && a.Layout.ByteSize == b.Layout.ByteSize
                    && a.Layout.LayoutId == b.Layout.LayoutId).All(v => v)
                    && source.Textures.Count == sf.Textures.Count && source.Textures.Zip(sf.Textures, (a, b) =>
                        a.BindingName == b.BindingName && a.Register == b.Register && a.UnityDimension == b.UnityDimension
                        && a.SamplerRegister == b.SamplerRegister).All(v => v)
                    && source.InlineSamplers.Count == sf.Samplers.Count && source.InlineSamplers.Zip(sf.Samplers,
                        (a, b) => a.Register == b.Register && a.Descriptor == b.Descriptor).All(v => v),
                    "Paired geometry reported native resource obligation differs");
                var fields = OriginalSpiStaticFirstEyeProfile.ReadFields(m, mf, s, sf, Name);
                string Key(OriginalStaticFirstEyeField f) => f.MonoRegister + ":" + f.MonoRow + ":" + f.StereoRegister + ":" + f.StereoRow + ":" + f.Rows + ":" + f.Mask + ":" + f.EyeStrideRows;
                RequirePreserved(fields.Select(Key).SequenceEqual(data.Fields.Select(Key)), "Paired geometry replay complete native field roles differ");
                mono.Add(mp); stereo.Add(sp);
                monoPlans.Add(OriginalSpiPipelineSourceLayout.Read(m, Name, source.Stage, false, false, false, mp.Dxbc).Plan);
                stereoPlans.Add(OriginalSpiPipelineSourceLayout.Read(s, Name, source.Stage, true, false, false, sp.Dxbc).Plan);
                if (source.Stage == 2) geometryFields = fields;
            }
            RequirePreserved(sources.All(s => s.SourceControl == null)
                && sources.Where(s => s.Stage != 2).All(s => s.PairedStaticGeometryCorrection.DeclaredLimitTermination == null),
                "Paired geometry declared-limit proof cannot replace original provenance or appear on another stage");
            var limit = sources[1].PairedStaticGeometryCorrection.DeclaredLimitTermination;
            IReadOnlyList<StageConversionResult> converted;
            var proof = limit == null
                ? D3D11OriginalPairedStaticGeometrySource.Convert(mono.Select(p => p.Dxbc).ToArray(), stereo.Select(p => p.Dxbc).ToArray(),
                    monoPlans, stereoPlans, geometryFields, out converted)
                : D3D11OriginalPairedStaticGeometrySource.ConvertWithDeclaredLimit(mono.Select(p => p.Dxbc).ToArray(), stereo.Select(p => p.Dxbc).ToArray(),
                    monoPlans, stereoPlans, geometryFields, out converted);
            RequirePreserved(proof.Success, "Paired geometry replay complete original/generated link cannot reproduce: " + string.Join("; ", proof.Diagnostics));
            if (limit != null)
                RequirePreserved(new OriginalPairedStaticGeometryDeclaredLimit(stereo[1].Dxbc, converted[1].Program).Same(limit),
                    "Paired geometry declared-limit termination obligation cannot independently reproduce");
            for (int n = 0; n < sources.Count; n++)
            {
                var data = sources[n].PairedStaticGeometryCorrection;
                RequirePreserved(data.OutputProgramSha256 == Hash(converted[n].Program)
                    && data.GeneratedEyeInputRegister == converted[n].Report.EyeInputRegister && data.GeneratedEyeOutputRegister == converted[n].Report.EyeOutputRegister,
                    "Paired geometry replay generated bytes or routing differ");
                var expected = stereo[n].Clone(); expected.Keywords = expected.Keywords.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }).ToArray();
                expected.Dxbc = converted[n].Program;
                RequirePreserved(expected.Encode().SequenceEqual(emittedPrograms[data.CompatibilityProgramIndex]),
                    "Paired geometry replay actual emitted envelope differs");
            }
            return converted;
        }

        private static string Hash(byte[] bytes)
        { using (var sha = System.Security.Cryptography.SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2"))); }
    }
}
