using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Qualify the complete static source before appending either viewer-pass family.
    internal static class MonoToSpiAdvancedUnlitRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Source
        {
            internal AssetTypeValueField Form, Subshader;
            internal AssetTypeValueField[] Passes;
            internal Dictionary<long, string>[] Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
            internal MonoToSpiAdvancedUnlitPlan[] Plans;
            internal int[] Partners;
        }

        internal static bool IsCandidate(AssetTypeValueField tree) => MonoToSpiAdvancedUnlitProfile.IsCandidate(tree);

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
            ShaderInputValidation.ValidateKnownLayout(tree, version); MonoToSpiAdvancedUnlitProfile.RequireOwner(tree, version);
            var form = Field(tree, "m_ParsedForm"); var sub = Items(form, "m_SubShaders").Single(); var passes = Items(sub, "m_Passes").ToArray();
            var layout = ShaderProgramLayout.Read(tree, 12, version); Require(!layout.IsMixed, "Advanced unlit requires its complete original D3D11 source");
            var programs = layout.TargetPrograms.Select(UnityProgram.Parse).ToArray(); Require(programs.Length == 32, "Unqualified advanced unlit original program count");
            var maps = new Dictionary<long, string>[2]; var plans = new MonoToSpiAdvancedUnlitPlan[32]; var partners = Enumerable.Repeat(-1, 32).ToArray();
            var covered = new HashSet<int>();
            for (int p = 0; p < 2; p++)
            {
                var pass = passes[p];
                foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    Require(!layout.TargetRecords(pass, stage).Any(), "Unsupported advanced unlit executable stage: " + stage);
                var names = new Dictionary<long, string>(); var entries = Items(pass, "m_NameIndices");
                foreach (var pair in entries)
                {
                    long index = Number(pair, "second"); string name = Text(pair, "first");
                    RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(name), "Invalid advanced unlit original name map");
                    names.Add(index, name);
                }
                Require(entries.Select(e => Text(e, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal))
                    && !names.Values.Intersect(new[] { Spi, Compatibility, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON",
                        "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(), "Advanced unlit requires canonical original static MONO names");
                maps[p] = names;
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing advanced unlit name index"); return name; }
                foreach (bool vertex in new[] { true, false })
                {
                    var selectors = MonoToSpiAdvancedUnlitProfile.Selectors(p, vertex);
                    var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                    Require(records.Count == selectors.Length, "Unqualified advanced unlit complete original selector count");
                    for (int i = 0; i < records.Count; i++)
                    {
                        var record = records[i]; var selector = selectors[i]; int index = selector.ProgramIndex;
                        Require(Number(record, "m_BlobIndex") == index && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                            && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227
                            && Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(selector.Global)
                            && Items(record, "m_LocalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(selector.Local),
                            "Unqualified advanced unlit original selector/model/tier/alias graph");
                        RequireValid(covered.Add(index), "Advanced unlit has a duplicate original program reference");
                        var envelope = programs[index]; RequireValid(envelope.Version == 201806140 && envelope.ProgramType == (vertex ? 15 : 17)
                            && envelope.Keywords.SequenceEqual(selector.Global) && envelope.LocalKeywords.SequenceEqual(selector.Local),
                            "Advanced unlit metadata/envelope selector mismatch");
                        RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[index]), "Original advanced unlit envelope cannot round-trip");
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                            "Original advanced unlit metadata/envelope bindings disagree");
                        plans[index] = MonoToSpiAdvancedUnlitProfile.Plan(record, p, vertex, selector, Name);
                    }
                }
                var vertices = MonoToSpiAdvancedUnlitProfile.Selectors(p, true); var pixels = MonoToSpiAdvancedUnlitProfile.Selectors(p, false);
                foreach (var vs in vertices)
                {
                    var ps = pixels.Single(pixel => pixel.Global.SequenceEqual(vs.Global.Where(k => k != "VERTEXLIGHT_ON")) && pixel.Gradient == vs.Gradient);
                    partners[vs.ProgramIndex] = ps.ProgramIndex;
                    if (partners[ps.ProgramIndex] == -1) partners[ps.ProgramIndex] = vs.ProgramIndex;
                    var proof = D3D11MonoToSpiRetargeter.ValidateAdvancedUnlitSource(programs[vs.ProgramIndex].Dxbc, programs[ps.ProgramIndex].Dxbc,
                        plans[vs.ProgramIndex], plans[ps.ProgramIndex]);
                    RequireProgram(proof.RejectionKind, "Advanced unlit original pair/source: " + string.Join("; ", proof.Diagnostics));
                }
            }
            RequirePreserved(covered.Count == 32 && plans.All(p => p != null) && partners.All(p => p >= 0), "Advanced unlit original program/pair coverage changed");
            return new Source { Form = form, Subshader = sub, Passes = passes, Names = maps, Layout = layout, Programs = programs, Plans = plans, Partners = partners };
        }

        private static ShaderRewrite Prepare(bool addTags, Source source)
        {
            var original = source.Layout.TargetPrograms; var output = new List<byte[]>(original); var results = new StageConversionResult[32];
            var reports = new List<StageConversionReport>();
            for (int i = 0; i < 32; i++)
            {
                int pair = source.Partners[i]; results[i] = D3D11MonoToSpiRetargeter.ConvertAdvancedUnlit(source.Programs[i].Dxbc,
                    source.Programs[pair].Dxbc, source.Plans[i], source.Plans[pair]);
                RequireProgram(results[i].RejectionKind, "Advanced unlit DXBC: " + string.Join("; ", results[i].Diagnostics));
                Require(!results[i].Report.UsesFragmentDiscard && !results[i].Report.WritesFragmentDepth
                    && results[i].Report.StereoInstancing && results[i].Report.EyeInputRegister >= 0, "Unqualified advanced unlit added stage behavior");
            }
            for (int i = 0; i < 32; i++) if (source.Plans[i].Stage == 1)
                RequirePreserved(results[i].Report.EyeOutputRegister == results[source.Partners[i]].Report.EyeInputRegister,
                    "Advanced unlit paired eye carriers differ");
            for (int p = 0; p < 2; p++)
            {
                var pass = source.Passes[p]; var names = source.Names[p]; var nameArray = Array(Field(pass, "m_NameIndices"));
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing advanced unlit name index"); return name; }
                long Index(string name)
                {
                    foreach (var pair in names) if (pair.Value == name) return pair.Key;
                    long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "Advanced unlit name-index overflow");
                    names.Add(index, name); AppendPair(nameArray, name, (int)index); return index;
                }
                long spi = Index(Spi), marker = Index(Compatibility);
                foreach (bool vertex in new[] { true, false })
                {
                    var array = Array(Field(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms")); var records = array.Children.ToList();
                    foreach (var old in array.Children)
                    {
                        int index = (int)Number(old, "m_BlobIndex"); var record = old.Clone(); var envelope = source.Programs[index].Clone(); var plan = source.Plans[index];
                        if (vertex)
                        {
                            var edit = new BufferBindingEdit { SourceName = "UnityPerFrame", TargetName = "UnityStereoViewBuffer", TargetSize = 1056 };
                            edit.ParameterNames.Add("unity_MatrixVP", "unity_StereoMatrixVP"); edit.ParameterOffsets.Add("unity_MatrixVP", 512); edit.ParameterArraySizes.Add("unity_MatrixVP", 2);
                            envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, new[] { edit }, new HashSet<string>());
                            MonoToSpiAdvancedUnlitProfile.RewriteVertexMetadata(record, plan, Index);
                        }
                        else
                        {
                            envelope.Bindings = MonoToSpiAdvancedUnlitProfile.AddCameraBinding(envelope.Bindings, plan);
                            MonoToSpiAdvancedUnlitProfile.AddCameraMetadata(record, Index);
                            RequirePreserved(!results[index].Program.SequenceEqual(envelope.Dxbc), "Advanced unlit fragment camera was not changed");
                        }
                        envelope.Dxbc = results[index].Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Spi, Compatibility }).ToArray();
                        AppendKeywords(record, new[] { spi, marker }); SetNumber(Field(record, "m_ShaderRequirements"), 227 | 1L << 11 | (vertex ? 1L << 21 : 0));
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                            "Added advanced unlit metadata/envelope bindings disagree");
                        SetNumber(Field(record, "m_BlobIndex"), output.Count); output.Add(envelope.Encode()); records.Add(record); reports.Add(results[index].Report);
                    }
                    ReplaceArray(array, records);
                }
                ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            }
            RequirePreserved(output.Count == 64 && reports.Count == 32 && output.Take(32).Select((b, i) => b.SequenceEqual(original[i])).All(b => b),
                "Advanced unlit original prefix/program coverage changed");
            if (addTags) AppendPair(Array(Field(Field(source.Subshader, "m_Tags"), "tags")), "RenderPipeline", "UniversalPipeline");
            source.Layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(source.Form, "m_Name"), 32, 64, new List<ConversionReport>().AsReadOnly(),
                    reports.AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), MonoToSpiAdvancedUnlitProfile.Requirements().ToList().AsReadOnly(), monoToSpi: null) };
        }

        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices")); Require(array.TemplateField.Children.Count == 2
                && array.TemplateField.Children[1].Type == "UInt16" && !array.TemplateField.Children[1].IsArray, "Unsupported advanced unlit keyword schema");
            var records = array.Children.ToList();
            foreach (long index in indices) records.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1],
                Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            ReplaceArray(array, records);
        }
    }
}
