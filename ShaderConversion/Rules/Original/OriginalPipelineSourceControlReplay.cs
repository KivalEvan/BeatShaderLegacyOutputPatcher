using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using static ShaderConversion.OriginalPipelineSourceControlProfile;

namespace ShaderConversion
{
    // Rebuilds source occurrences, metadata and complete compatible tuples from the immutable original pass.
    internal static class OriginalPipelineSourceControlReplay
    {
        private sealed class Entry
        {
            internal AssetTypeValueField Record;
            internal UnityProgram Program;
            internal OriginalSpiPipelineSourceLayout Layout;
            internal int Index, Stage, Tier, Model;
            internal string[] Global, Local;
            internal bool Stereo => Global.Contains("STEREO_INSTANCING_ON");
        }

        internal static AssetTypeValueField RebuildOriginalPrefix(AssetTypeValueField converted, ShaderConversionReport report, string version)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            var schema = ShaderSerializationSchema.Read(converted);
            var programs = ShaderProgramLayout.Read(converted, schema.EntrySize, version, converted: true).TargetPrograms;
            RequirePreserved(programs.Count == report.OutputProgramCount && report.OriginalProgramCount > 0
                && report.OriginalProgramCount <= programs.Count,
                "Original pipeline source-control prefix does not match the exact report program table");
            var before = converted.Clone();
            foreach (var pass in Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes"))
            {
                if (Number(pass, "m_Type") != 0 || OriginalProceduralSourceProfile.IsProgramless(pass)) continue;
                var names = Items(pass, "m_NameIndices");
                RequirePreserved(names.Count > 0 && Text(names.Last(), "first") == "ASSET_PIPELINE_COMPATIBILITY",
                    "Source-control reconstruction lacks the exact appended compatibility selector");
                ReplaceArray(Array(Field(pass, "m_NameIndices")), names.Take(names.Count - 1).Select(item => item.Clone()).ToList());
                foreach (string stage in new[] { "progVertex", "progGeometry", "progFragment" })
                {
                    var records = Array(Field(Field(pass, stage), "m_SubPrograms"));
                    ReplaceArray(records, records.Children.Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                }
            }
            ShaderProgramLayout.Read(before, schema.EntrySize, version, converted: true).Write(programs.Take(report.OriginalProgramCount).ToArray());
            return before;
        }

        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report, string version)
        {
            var required = report.RuntimeRequirements.Where(r => r.Kind == Kind
                || r.OriginalTessellationSource?.SourceControl != null).ToArray();
            if (required.Length == 0) return;
            RequirePreserved(required.All(r => r.SubShaderIndex.HasValue && r.PassIndex.HasValue
                && r.OriginalTessellationSource?.SourceControl != null && !r.OriginalTessellationSource.RuntimeAdmissionAllowed
                && r.Kind == Kind),
                "Original pipeline control kind, pass or typed native obligation differs");
            var schema = ShaderSerializationSchema.Read(before);
            OriginalSpiPipelineSourceRule.VerifyPreservation(before, after, schema.EntrySize, version);
            var storage = ShaderProgramLayout.Read(before, schema.EntrySize, version);
            var original = storage.TargetPrograms; var output = ShaderProgramLayout.Read(after, schema.EntrySize, version, converted: true).TargetPrograms;
            RequirePreserved(original.Count == report.OriginalProgramCount && output.Count == report.OutputProgramCount
                && original.Zip(output, (a, b) => a.SequenceEqual(b)).All(v => v), "Original pipeline control program prefix changed");
            foreach (var group in required.GroupBy(r => Tuple.Create(r.SubShaderIndex.Value, r.PassIndex.Value)))
            {
                var pass = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[group.Key.Item1], "m_Passes")[group.Key.Item2];
                var emitted = Items(Items(Field(after, "m_ParsedForm"), "m_SubShaders")[group.Key.Item1], "m_Passes")[group.Key.Item2];
                var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                string Name(long index) { RequirePreserved(names.TryGetValue(index, out var value), "Original pipeline replay keyword disappeared"); return value; }
                string keys = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
                var entries = new List<Entry>();
                foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progGeometry", 2), Tuple.Create("progFragment", 0) })
                foreach (var record in storage.TargetRecords(pass, stage.Item1))
                {
                    int index = checked((int)Number(record, "m_BlobIndex"));
                    RequirePreserved(index >= 0 && index < original.Count, "Original pipeline replay program association disappeared");
                    var program = UnityProgram.Parse(original[index]); var global = Items(record, keys).Select(Number).Select(Name).ToArray();
                    var local = schema.EntrySize == 8 ? new string[0] : Items(record, "m_LocalKeywordIndices").Select(Number).Select(Name).ToArray();
                    RequirePreserved(program.ProgramType == Number(record, "m_GpuProgramType") && program.Keywords.SequenceEqual(global)
                        && program.LocalKeywords.SequenceEqual(local), "Original pipeline replay source metadata/envelope differs");
                    var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, stage.Item2, global.Contains("STEREO_INSTANCING_ON"),
                        global.Contains("INSTANCING_ON"), global.Contains("PROCEDURAL_INSTANCING_ON"), program.Dxbc);
                    RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                        "Original pipeline replay native bindings differ");
                    entries.Add(new Entry { Record = record, Program = program, Index = index, Stage = stage.Item2,
                        Tier = checked((int)Number(record, "m_ShaderHardwareTier")), Model = program.ProgramType % 2 == 0 ? 5 : 4,
                        Global = global, Local = local, Layout = layout });
                }
                string Words(IEnumerable<string> value) => string.Join("|", value.OrderBy(v => v, StringComparer.Ordinal).Select(v => v.Length + ":" + v));
                bool Compatible(Entry a, Entry b)
                {
                    var left = entries.Where(e => e.Stage == a.Stage).ToArray(); var right = entries.Where(e => e.Stage == b.Stage).ToArray();
                    var global = new HashSet<string>(left.SelectMany(e => e.Global), StringComparer.Ordinal); global.IntersectWith(right.SelectMany(e => e.Global));
                    var local = new HashSet<string>(left.SelectMany(e => e.Local), StringComparer.Ordinal); local.IntersectWith(right.SelectMany(e => e.Local));
                    return a.Stereo == b.Stereo && a.Tier == b.Tier && a.Model == b.Model && Words(a.Global.Where(global.Contains)) == Words(b.Global.Where(global.Contains))
                        && Words(a.Local.Where(local.Contains)) == Words(b.Local.Where(local.Contains));
                }
                int[] chain = entries.Any(e => e.Stage == 2) ? new[] { 1, 2, 0 } : new[] { 1, 0 };
                var tuples = new List<OriginalPipelineControlTuple>(); var reports = new Dictionary<Entry, StageConversionReport>();
                var viewportConversions = new Dictionary<OriginalPipelineControlTuple, StageConversionResult>();
                var partners = entries.ToDictionary(e => e, e => new HashSet<int>()); int work = 0;
                void Visit(List<Entry> current)
                {
                    if (current.Count < chain.Length)
                    {
                        foreach (var entry in entries.Where(e => e.Stage == chain[current.Count] && current.All(peer => Compatible(e, peer))))
                        { current.Add(entry); Visit(current); current.RemoveAt(current.Count - 1); }
                        return;
                    }
                    RequireLimit(++work <= 4096, "Original pipeline replay complete-cohort budget exceeded");
                    var code = current.Select(e => e.Program.Dxbc).ToArray(); var plans = current.Select(e => e.Layout.Plan).ToArray();
                    var strict = D3D11OriginalSpiPipelineSource.ValidateLink(code, plans, out var stageReports);
                    if (!strict.Success)
                    {
                        var proof = Qualify(current.Select(e => e.Record).ToArray(), current.Select(e => e.Program).ToArray(),
                            current.Select(e => e.Layout).ToArray(), out stageReports, out var tuple);
                        StageConversionResult viewportConversion = null;
                        if (!proof.Success && chain.SequenceEqual(new[] { 1, 0 }))
                        {
                            proof = OriginalPipelineSourceControlProfile.QualifyWithSourceViewport(current.Select(e => e.Record).ToArray(),
                                current.Select(e => e.Program).ToArray(), current.Select(e => e.Layout).ToArray(),
                                out stageReports, out tuple, out viewportConversion);
                        }
                        RequirePreserved(proof.Success, "Original pipeline independent control replay: " + string.Join("; ", proof.Diagnostics));
                        tuples.Add(tuple);
                        if (current.Any(entry => entry.Stereo && entry.Stage == 2))
                        {
                            var generated = current.Select(entry => entry.Stage == 2
                                ? DxbcSourceControlGeometryLimit.Convert(entry.Program.Dxbc, entry.Stereo).Program : entry.Program.Dxbc).ToArray();
                            var finalLink = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(generated, plans, out _, out _);
                            RequirePreserved(finalLink.Success, "Original pipeline complete generated invocation-limit replay: " + string.Join("; ", finalLink.Diagnostics));
                        }
                        if (viewportConversion != null) viewportConversions.Add(tuple, viewportConversion);
                    }
                    for (int i = 0; i < current.Count; i++)
                    {
                        reports[current[i]] = stageReports[i]; foreach (var peer in current.Where(e => e != current[i])) partners[current[i]].Add(peer.Index);
                    }
                }
                Visit(new List<Entry>());
                var expectedSelected = entries.Where(e => e.Stereo && tuples.Any(t => t.Programs.Any(p => p.OriginalProgramIndex == e.Index
                    && p.Stage == e.Stage && p.RecordSha256 == Hash(e.Record.WriteToByteArray(false))))).ToArray();
                RequirePreserved(expectedSelected.Length == group.Count(), "Original pipeline control source occurrence cohort differs");
                foreach (var requirement in group)
                {
                    var source = requirement.OriginalTessellationSource; var data = source.SourceControl;
                    var entry = expectedSelected.FirstOrDefault(e => e.Stage == source.Stage && e.Index == source.OriginalProgramIndex
                        && Hash(e.Record.WriteToByteArray(false)) == data.OriginalRecordSha256);
                    RequirePreserved(entry != null && source.PreservesOriginalPipeline && source.StereoInstancing
                        && source.OriginalPipelineStages.SequenceEqual(chain) && source.PairedStaticGeometryCorrection == null
                        && source.StaticFirstEye == null && source.TopologyApproximation == null && source.HullCameraCorrection == null && source.NativeFreeStaticCorrection == null,
                        "Original pipeline control occurrence or unrelated correction differs");
                    var guarded = entry.Stage == 2 ? DxbcSourceControlGeometryLimit.Convert(entry.Program.Dxbc, true) : null;
                    var expected = new OriginalPipelineSourceControlData(data.CompatibilityProgramIndex, Hash(pass.WriteToByteArray(false)),
                        Hash(entry.Record.WriteToByteArray(false)), tuples, guarded == null ? null
                            : new OriginalPipelineSourceControlDeclaredLimit(entry.Program.Dxbc, guarded.Program));
                    RequirePreserved(expected.Same(data) && partners[entry].OrderBy(i => i).SequenceEqual(source.LinkedOriginalProgramIndices),
                        "Original pipeline control tuple or complete stage partners differ");
                    bool SameFamily(Entry peer) => !peer.Stereo && peer.Stage == entry.Stage && peer.Tier == entry.Tier && peer.Model == entry.Model
                        && Words(peer.Global) == Words(entry.Global.Where(k => k != "STEREO_INSTANCING_ON")) && Words(peer.Local) == Words(entry.Local);
                    RequirePreserved(entries.Where(SameFamily).Select(e => e.Index).Distinct().OrderBy(i => i).SequenceEqual(source.PairedMonoProgramIndices),
                        "Original pipeline control paired MONO family differs");
                    RequirePreserved(source.Buffers.Count == entry.Layout.Buffers.Count && source.Buffers.Zip(entry.Layout.Buffers,
                        (a, b) => a.Register == b.Register && a.Layout.LayoutId == b.Layout.LayoutId && a.Layout.SourceBufferName == b.Layout.SourceBufferName
                            && a.Layout.ByteSize == b.Layout.ByteSize).All(v => v)
                        && source.Textures.Count == entry.Layout.Textures.Count && source.Textures.Zip(entry.Layout.Textures,
                            (a, b) => a.Register == b.Register && a.BindingName == b.BindingName && a.UnityDimension == b.UnityDimension && a.SamplerRegister == b.SamplerRegister).All(v => v)
                        && source.InlineSamplers.Count == entry.Layout.Samplers.Count && source.InlineSamplers.Zip(entry.Layout.Samplers,
                            (a, b) => a.Register == b.Register && a.Descriptor == b.Descriptor).All(v => v),
                        "Original pipeline control native input metadata differs");
                    RequirePreserved(source.OriginalInstanceArrays != null && source.OriginalInstanceArrays.Count == entry.Layout.Arrays.Count
                        && source.OriginalInstanceArrays.Zip(entry.Layout.Arrays, (a, b) => a.GroupName == b.GroupName
                            && a.StructureName == b.StructureName && a.Register == b.Register && a.ElementStrideBytes == b.ElementStrideBytes
                            && a.Fields.Count == b.Fields.Count && a.Fields.Zip(b.Fields, (x, y) => x.Semantic == y.Semantic
                                && x.ByteOffset == y.ByteOffset && x.ComponentCount == y.ComponentCount && x.MatrixRows == y.MatrixRows
                                && x.ArrayCount == y.ArrayCount && x.NumericType == y.NumericType).All(v => v)).All(v => v)
                        && (source.StructuredSource == null && entry.Layout.Structured == null
                            || source.StructuredSource != null && entry.Layout.Structured != null
                                && source.StructuredSource.Name == entry.Layout.Structured.Name
                                && source.StructuredSource.Register == entry.Layout.Structured.Register
                                && source.StructuredSource.ElementStrideBytes == entry.Layout.Structured.ElementStrideBytes),
                        "Original pipeline control native array or structured metadata differs");
                    int index = data.CompatibilityProgramIndex; RequirePreserved(index >= original.Count && index < output.Count,
                        "Original pipeline control appended program index differs");
                    var marker = Items(emitted, "m_NameIndices").Single(n => Text(n, "first") == "ASSET_PIPELINE_COMPATIBILITY");
                    var record = entry.Record.Clone(); SetNumber(Field(record, "m_BlobIndex"), index);
                    var target = Items(Field(emitted, entry.Stage == 1 ? "progVertex" : entry.Stage == 2 ? "progGeometry" : "progFragment"), "m_SubPrograms")
                        .Where(r => Number(r, "m_BlobIndex") == index).ToArray();
                    RequirePreserved(target.Length == 1 && Items(target[0], keys).Select(Number).SequenceEqual(Items(record, keys).Select(Number).Concat(new[] { Number(marker, "second") })),
                        "Original pipeline control appended record selector differs");
                    var restored = target[0].Clone(); SetNumber(Field(restored, "m_BlobIndex"), entry.Index);
                    ReplaceArray(Array(Field(restored, keys)), Items(record, keys).Select(k => k.Clone()).ToList());
                    var routes = tuples.Where(t => t.SourceViewportRoute != null && t.SourceViewportRoute.VertexOriginalProgramIndex == entry.Index).ToArray();
                    var routedPrograms = routes.Select(t => t.SourceViewportRoute.StereoInstancing
                        && viewportConversions.TryGetValue(t, out var conversion) ? conversion : null).ToArray();
                    RequirePreserved(routes.Select((route, i) => !route.SourceViewportRoute.StereoInstancing || routedPrograms[i] != null).All(valid => valid)
                        && routedPrograms.Where(conversion => conversion != null).Select(conversion => Hash(conversion.Program)).Distinct(StringComparer.Ordinal).Count() <= 1,
                        "Original pipeline viewport replay lacks a unique independently reproduced source vertex route");
                    var envelope = entry.Program.Clone(); envelope.Keywords = envelope.Keywords.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }).ToArray();
                    if (routedPrograms.Length != 0) envelope.Dxbc = routedPrograms[0].Program;
                    if (guarded != null) envelope.Dxbc = guarded.Program;
                    RequirePreserved(routes.All(route => route.SourceViewportRoute.OutputVertexDxbcSha256 == Hash(envelope.Dxbc))
                        && restored.WriteToByteArray(false).SequenceEqual(entry.Record.WriteToByteArray(false)) && output[index].SequenceEqual(envelope.Encode()),
                        "Original pipeline control source code/native metadata/envelope differs");
                    var stage = guarded?.Report ?? reports[entry];
                    if (guarded != null)
                    {
                        stage.OriginalInputs = reports[entry].OriginalInputs;
                        stage.EyeInputRegister = reports[entry].EyeInputRegister; stage.EyeOutputRegister = reports[entry].EyeOutputRegister;
                        stage.EyeReadCount = reports[entry].EyeReadCount;
                    }
                    stage.AssociatePrograms(entry.Index, entry.Program.Dxbc, envelope.Dxbc);
                    var actual = report.StageConversions.Where(r => r.OriginalProgramIndex == entry.Index && r.OutputProgramSha256 == Hash(envelope.Dxbc)).ToArray();
                    RequirePreserved(actual.Length > 0 && actual.Any(r => SameReport(stage, r)), "Original pipeline control report cannot independently reproduce");
                }
            }
        }
        private static bool SameReport(StageConversionReport a, StageConversionReport b) => a.VersionToken == b.VersionToken && a.Stage == b.Stage
            && a.StereoInstancing == b.StereoInstancing && a.OriginalProgramIndex == b.OriginalProgramIndex && a.OriginalProgramSha256 == b.OriginalProgramSha256
            && a.OutputProgramSha256 == b.OutputProgramSha256 && a.OriginalInstructionCount == b.OriginalInstructionCount
            && a.UnchangedOriginalInstructionCount == b.UnchangedOriginalInstructionCount && a.InsertedInstructionCount == b.InsertedInstructionCount
            && a.ChangedOriginalInstructionOffsets.SequenceEqual(b.ChangedOriginalInstructionOffsets) && a.EyeInputRegister == b.EyeInputRegister
            && a.EyeOutputRegister == b.EyeOutputRegister && a.EyeReadCount == b.EyeReadCount && a.UsesFragmentDiscard == b.UsesFragmentDiscard
            && a.WritesFragmentDepth == b.WritesFragmentDepth && a.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer == b.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
            && a.OriginalInputs.Count == b.OriginalInputs.Count && a.OriginalInputs.Zip(b.OriginalInputs, (x, y) => x.Semantic == y.Semantic
                && x.SemanticIndex == y.SemanticIndex && x.SystemValue == y.SystemValue && x.ComponentType == y.ComponentType && x.Register == y.Register
                && x.SignatureMask == y.SignatureMask && x.UsedMask == y.UsedMask && x.DeclaredMask == y.DeclaredMask && x.ConsumedMask == y.ConsumedMask).All(v => v);
    }
}
