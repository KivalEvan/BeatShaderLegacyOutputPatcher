using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiAuthoredTimeRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Source
        {
            internal AssetTypeValueField Form, Subshader, Pass;
            internal Dictionary<long, string> Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
            internal MonoToSpiAuthoredTimePlan[] Plans;
        }
        internal static bool IsCandidate(AssetTypeValueField tree, string version)
            => MonoToSpiAuthoredTimeProfile.IsCandidate(tree, version);
        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
        {
            var source = ReadSource(tree, version); ShaderDependencyRequirements.RequireStandalone(tree, version);
            return Prepare(addTags, source);
        }
        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(addTags, ReadSource(tree, version));
        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var source = ReadSource(tree, version); context.Validate(tree, version); return Prepare(addTags, source);
        }
        private static Source ReadSource(AssetTypeValueField tree, string version)
        {
            ShaderInputValidation.ValidateKnownLayout(tree, version); MonoToSpiAuthoredTimeProfile.RequireOwner(tree, version);
            var form = Field(tree, "m_ParsedForm"); var sub = Items(form, "m_SubShaders").Single(); var pass = Items(sub, "m_Passes").Single();
            var layout = ShaderProgramLayout.Read(tree, 12, version); Require(!layout.IsMixed, "Authored native-time requires its complete original D3D11 source");
            var programs = layout.TargetPrograms.Select(UnityProgram.Parse).ToArray(); Require(programs.Length == 4, "Authored native-time complete original program count differs");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(!layout.TargetRecords(pass, stage).Any(), "Authored native-time unsupported executable stage: " + stage);
            var names = new Dictionary<long, string>(); var entries = Items(pass, "m_NameIndices");
            foreach (var pair in entries)
            {
                long index = Number(pair, "second"); string name = Text(pair, "first");
                RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(name), "Authored native-time original name map differs");
                names.Add(index, name);
            }
            Require(entries.Select(e => Text(e, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal))
                && !names.Values.Intersect(new[] { Spi, Compatibility, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(),
                "Authored native-time requires canonical original MONO names without instance selectors");
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing authored native-time original name index"); return name; }
            var plans = new MonoToSpiAuthoredTimePlan[4];
            foreach (bool vertex in new[] { true, false })
            {
                var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                Require(records.Count == 2, "Authored native-time complete original stage count differs");
                for (int i = 0; i < records.Count; i++)
                {
                    int index = (vertex ? 0 : 2) + i; var record = records[i]; var envelope = programs[index];
                    var selector = i == 0 ? new string[0] : new[] { "_CUSTOMCOLORS_ON" };
                    var locals = new[] { "_COLOURTYPE_CUSTOMCOLOURS", "_FADEMASKSELECTION_FADEMASK1", "_SCROLLINGAXIS1_X" };
                    Require(Number(record, "m_BlobIndex") == index && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                        && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227
                        && Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(selector)
                        && Items(record, "m_LocalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(locals),
                        "Authored native-time original selector/model/tier/program index differs");
                    RequireValid(envelope.Version == 201806140 && envelope.ProgramType == (vertex ? 15 : 17)
                        && envelope.Keywords.SequenceEqual(selector) && envelope.LocalKeywords.SequenceEqual(locals),
                        "Authored native-time original metadata/envelope differs");
                    RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[index]), "Authored native-time original envelope cannot round-trip");
                    RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Authored native-time original metadata/envelope bindings differ");
                    plans[index] = MonoToSpiAuthoredTimeProfile.Plan(record, vertex, Name);
                }
            }
            for (int i = 0; i < 2; i++)
            {
                var proof = D3D11MonoToSpiRetargeter.ValidateAuthoredTimeSource(programs[i].Dxbc, programs[2 + i].Dxbc, plans[i], plans[2 + i]);
                RequireProgram(proof.RejectionKind, "Authored native-time complete original pair: " + string.Join("; ", proof.Diagnostics));
            }
            return new Source { Form = form, Subshader = sub, Pass = pass, Names = names, Layout = layout, Programs = programs, Plans = plans };
        }
        private static ShaderRewrite Prepare(bool addTags, Source source)
        {
            var original = source.Layout.TargetPrograms; var output = new List<byte[]>(original); var results = new StageConversionResult[4];
            for (int i = 0; i < 4; i++)
            {
                int pair = (i + 2) % 4;
                results[i] = D3D11MonoToSpiRetargeter.ConvertAuthoredTime(source.Programs[i].Dxbc, source.Programs[pair].Dxbc, source.Plans[i], source.Plans[pair]);
                RequireProgram(results[i].RejectionKind, "Authored native-time SPI conversion: " + string.Join("; ", results[i].Diagnostics));
                // The generic native-material reader needs exact source-to-appended-program provenance.
                results[i].Report.AssociatePrograms(i, source.Programs[i].Dxbc, results[i].Program);
                Require(!results[i].Report.UsesFragmentDiscard && !results[i].Report.WritesFragmentDepth && results[i].Report.StereoInstancing
                    && results[i].Report.EyeInputRegister >= 0 && results[i].Report.StereoTextureSampleCount == 0, "Authored native-time added SPI stage behavior differs");
            }
            for (int i = 0; i < 2; i++) RequirePreserved(results[i].Report.EyeOutputRegister == results[i + 2].Report.EyeInputRegister, "Authored native-time paired eye carriers differ");
            var pass = source.Pass; var names = source.Names; var nameArray = Array(Field(pass, "m_NameIndices"));
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing authored native-time name index"); return name; }
            long Index(string name)
            {
                var old = names.Where(p => p.Value == name).ToArray(); if (old.Length != 0) return old[0].Key;
                long index = checked(names.Keys.Max() + 1); RequireLimit(index <= ushort.MaxValue, "Authored native-time name index overflow");
                names.Add(index, name); AppendPair(nameArray, name, (int)index); return index;
            }
            long spi = Index(Spi), marker = Index(Compatibility);
            foreach (bool vertex in new[] { true, false })
            {
                var array = Array(Field(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                var records = array.Children.ToList();
                foreach (var old in array.Children)
                {
                    int index = (int)Number(old, "m_BlobIndex"); var record = old.Clone(); var envelope = source.Programs[index].Clone();
                    if (vertex)
                    {
                        envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, new[] { MonoToSpiAuthoredTimeProfile.VertexEdit() }, new HashSet<string>());
                        MonoToSpiAuthoredTimeProfile.RewriteVertexMetadata(record, Index);
                    }
                    envelope.Dxbc = results[index].Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Spi, Compatibility }).ToArray();
                    AppendKeywords(record, new[] { spi, marker });
                    SetNumber(Field(record, "m_ShaderRequirements"), 227 | 1L << 11 | (vertex ? 1L << 21 : 0));
                    RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                        "Authored native-time added metadata/envelope bindings differ");
                    SetNumber(Field(record, "m_BlobIndex"), output.Count); output.Add(envelope.Encode()); records.Add(record);
                }
                ReplaceArray(array, records);
            }
            ReplaceArray(nameArray, nameArray.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
            RequirePreserved(output.Count == 8 && output.Take(4).Select((b, i) => b.SequenceEqual(original[i])).All(v => v), "Authored native-time original program prefix differs");
            if (addTags) AppendPair(Array(Field(Field(source.Subshader, "m_Tags"), "tags")), "RenderPipeline", "UniversalPipeline"); source.Layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output, Report = new ShaderConversionReport(Text(source.Form, "m_Name"), 4, 8,
                new List<ConversionReport>().AsReadOnly(), results.Select(r => r.Report).ToList().AsReadOnly(), new[] { MonoToSpiAuthoredTimeProfile.StereoBuffer() },
                MonoToSpiAuthoredTimeProfile.Requirements().ToList().AsReadOnly(), monoToSpi: null) };
        }
        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices")); Require(array.TemplateField.Children.Count == 2 && array.TemplateField.Children[1].Type == "UInt16"
                && !array.TemplateField.Children[1].IsArray, "Authored native-time original keyword schema differs"); var records = array.Children.ToList();
            foreach (long index in indices) records.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1], Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            ReplaceArray(array, records);
        }
    }
}
