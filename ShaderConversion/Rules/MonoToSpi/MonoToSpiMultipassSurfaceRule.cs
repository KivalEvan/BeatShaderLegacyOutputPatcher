using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Viewer passes acquire SPI; the original shadow light/face/slice draw stays MONO.
    internal static class MonoToSpiMultipassSurfaceRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";

        private sealed class Source
        {
            internal AssetTypeValueField Form, Subshader;
            internal AssetTypeValueField[] Passes;
            internal Dictionary<long, string>[] Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
        }

        internal static bool IsCandidate(AssetTypeValueField tree) => MonoToSpiMultipassSurfaceProfile.IsCandidate(tree);

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
        {
            var source = ReadSource(tree, version); ShaderDependencyRequirements.RequireStandalone(tree, version);
            return Prepare(version, addTags, source);
        }

        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(version, addTags, ReadSource(tree, version));

        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var source = ReadSource(tree, version); context.Validate(tree, version);
            return Prepare(version, addTags, source);
        }

        private static Source ReadSource(AssetTypeValueField tree, string version)
        {
            Require(version == "2019.3.2f1" && LegacyUnlitRule.EntrySize(tree) == 12,
                "Unqualified original multipass surface source version/schema");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 4, "Multipass surface requires its complete original subshader");
            var subshader = subs[0]; var passes = Items(subshader, "m_Passes").ToArray();
            var tags = Items(Field(subshader, "m_Tags"), "tags");
            Require(tags.Count == 1 && Text(tags[0], "first") == "RenderType" && Text(tags[0], "second") == "Opaque",
                "Unqualified multipass surface subshader tags");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            MonoToSpiMultipassSurfaceProfile.RequireProperties(form, version);
            var layout = ShaderProgramLayout.Read(tree, 12, version);
            Require(!layout.IsMixed, "Multipass surface requires its complete original D3D11-only source");
            var programs = layout.TargetPrograms.Select(UnityProgram.Parse).ToArray();
            Require(programs.Length == 46, "Unqualified original multipass surface program count");
            var maps = new Dictionary<long, string>[4];
            for (int passIndex = 0; passIndex < 4; passIndex++)
            {
                var pass = passes[passIndex]; MonoToSpiMultipassSurfaceProfile.RequirePass(pass, passIndex);
                foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    Require(!layout.TargetRecords(pass, stage).Any(), "Unsupported multipass surface stage: " + stage);
                var names = new Dictionary<long, string>(); var nameArray = Items(pass, "m_NameIndices");
                foreach (var pair in nameArray)
                {
                    long index = Number(pair, "second"); string name = Text(pair, "first");
                    RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(name),
                        "Invalid multipass surface name map"); names.Add(index, name);
                }
                Require(nameArray.Select(n => Text(n, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal))
                    && !names.Values.Intersect(new[] { Spi, Compatibility, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON",
                        "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(), "Multipass surface requires canonical original static MONO names");
                maps[passIndex] = names;
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing multipass surface name index"); return name; }
                for (int stage = 0; stage < 2; stage++)
                {
                    bool vertex = stage == 0; var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                    var selectors = MonoToSpiMultipassSurfaceProfile.Selectors(passIndex, vertex);
                    var indices = MonoToSpiMultipassSurfaceProfile.ProgramIndices(passIndex, vertex);
                    Require(records.Count == selectors.Length, "Unqualified original multipass surface record count");
                    for (int i = 0; i < records.Count; i++)
                    {
                        var record = records[i]; var keys = selectors[i]; int index = indices[i];
                        Require(Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(keys)
                            && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                            && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227,
                            "Unqualified multipass surface original selector/model/tier/requirements");
                        Require(Number(record, "m_BlobIndex") == index, "Unqualified multipass surface original alias graph");
                        var envelope = programs[index];
                        RequireValid(envelope.Version == 201806140 && envelope.ProgramType == Number(record, "m_GpuProgramType")
                            && envelope.Keywords.SequenceEqual(keys) && envelope.LocalKeywords.Length == 0, "Multipass surface metadata/envelope mismatch");
                        RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[index]), "Original multipass surface envelope cannot round-trip");
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                            "Original multipass surface envelope bindings disagree");
                        var plan = MonoToSpiMultipassSurfaceProfile.Plan(record, vertex, passIndex, keys.Contains("SHADOWS_CUBE"), Name);
                        var proof = D3D11MonoMultipassSurfaceContract.Validate(envelope.Dxbc, plan, passIndex, passIndex == 3 && keys.Contains("SHADOWS_CUBE"));
                        RequireProgram(proof.RejectionKind, "Multipass surface original source: " + string.Join("; ", proof.Diagnostics));
                    }
                }
                var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms"); var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
                for (int i = 0; i < vertices.Count; i++)
                {
                    int pixel = passIndex == 0 ? i % 4 : i;
                    var vs = vertices[i]; var ps = fragments[pixel]; bool cube = passIndex == 3 && i == 1;
                    var proof = D3D11ProgramRetargeter.ValidateOriginalParticleLink(programs[(int)Number(vs, "m_BlobIndex")].Dxbc,
                        MonoToSpiMultipassSurfaceProfile.Plan(vs, true, passIndex, cube, Name), programs[(int)Number(ps, "m_BlobIndex")].Dxbc,
                        MonoToSpiMultipassSurfaceProfile.Plan(ps, false, passIndex, cube, Name));
                    RequireProgram(proof.RejectionKind, "Multipass surface original selector link: " + string.Join("; ", proof.Diagnostics));
                }
            }
            return new Source { Form = form, Subshader = subshader, Passes = passes, Names = maps, Layout = layout, Programs = programs };
        }

        private static ShaderRewrite Prepare(string version, bool addTags, Source source)
        {
            var original = source.Layout.TargetPrograms; var output = new List<byte[]>(original);
            var added = new Dictionary<int, int>(); var reports = new List<StageConversionReport>();
            for (int passIndex = 0; passIndex < 4; passIndex++)
            {
                var pass = source.Passes[passIndex]; var names = source.Names[passIndex]; var nameArray = Array(Field(pass, "m_NameIndices"));
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing multipass surface name index"); return name; }
                long Index(string name)
                {
                    foreach (var pair in names) if (pair.Value == name) return pair.Key;
                    long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "Multipass surface name-index overflow");
                    names.Add(index, name); AppendPair(nameArray, name, (int)index); return index;
                }
                bool viewer = passIndex < 3; long marker = Index(Compatibility), spi = viewer ? Index(Spi) : -1;
                for (int stage = 0; stage < 2; stage++)
                {
                    bool vertex = stage == 0; var array = Array(Field(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                    var records = array.Children.ToList();
                    foreach (var old in array.Children)
                    {
                        var record = old.Clone(); int sourceIndex = (int)Number(old, "m_BlobIndex"); var envelope = source.Programs[sourceIndex].Clone();
                        var plan = MonoToSpiMultipassSurfaceProfile.Plan(old, vertex, passIndex, envelope.Keywords.Contains("SHADOWS_CUBE"), Name);
                        var edits = new List<BufferBindingEdit>();
                        if (vertex && viewer)
                        {
                            var edit = new BufferBindingEdit { SourceName = "UnityPerFrame", TargetName = "UnityStereoViewBuffer", TargetSize = 1056 };
                            edit.ParameterNames.Add("unity_MatrixVP", "unity_StereoMatrixVP"); edit.ParameterOffsets.Add("unity_MatrixVP", 512);
                            edit.ParameterArraySizes.Add("unity_MatrixVP", 2); edits.Add(edit);
                        }
                        else if (vertex)
                            foreach (string group in new[] { "UnityLighting", "UnityShadows", "UnityPerDraw", "UnityPerFrame" })
                                edits.Add(new BufferBindingEdit { SourceName = group, TargetName = MonoToSpiMultipassSurfaceProfile.ShadowAlias(group),
                                    TargetSize = (int)Number(Items(old, "m_ConstantBuffers").Single(b => Name(Number(b, "m_NameIndex")) == group), "m_Size") });
                        envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, edits, new HashSet<string>());
                        var converted = vertex && passIndex < 2 ? D3D11MonoToSpiRetargeter.ConvertSurface(envelope.Dxbc, new MonoToSpiSurfacePlan(1, plan.Buffers))
                            : vertex && passIndex == 2 ? D3D11MonoToSpiRetargeter.Convert(envelope.Dxbc, new MonoToSpiVertexPlan(plan.Buffers, 0, 1))
                            : D3D11ProgramRetargeter.Convert(envelope.Dxbc, plan);
                        RequireProgram(converted.RejectionKind, "Multipass surface DXBC: " + string.Join("; ", converted.Diagnostics));
                        RequireInputs(converted.Report, vertex, passIndex);
                        if (!vertex || !viewer) RequirePreserved(converted.Program.SequenceEqual(source.Programs[sourceIndex].Dxbc), "Original multipass fragment/shadow DXBC changed");
                        RequireProgram(D3D11ProgramValidator.Validate(converted.Program).RejectionKind, "Invalid added multipass surface DXBC");
                        RequireProgram(D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program).RejectionKind, "Invalid added multipass surface buffer access");
                        foreach (var edit in edits)
                        {
                            var group = Items(record, "m_ConstantBuffers").Single(b => Name(Number(b, "m_NameIndex")) == edit.SourceName);
                            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex"));
                            SetNumber(Field(group, "m_NameIndex"), Index(edit.TargetName)); SetNumber(Field(binding, "m_NameIndex"), Index(edit.TargetName));
                            if (viewer)
                            {
                                SetNumber(Field(group, "m_Size"), 1056); var matrix = Items(group, "m_MatrixParams").Single();
                                SetNumber(Field(matrix, "m_NameIndex"), Index("unity_StereoMatrixVP")); SetNumber(Field(matrix, "m_Index"), 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
                            }
                        }
                        envelope.Dxbc = converted.Program; envelope.Keywords = envelope.Keywords.Concat(viewer ? new[] { Spi, Compatibility } : new[] { Compatibility }).ToArray();
                        AppendKeywords(record, viewer ? new[] { spi, marker } : new[] { marker });
                        if (viewer) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | 1L << 11 | (vertex ? 1L << 21 : 0));
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                            "Added multipass surface bindings disagree");
                        var bytes = envelope.Encode();
                        if (added.TryGetValue(sourceIndex, out int index)) RequirePreserved(output[index].SequenceEqual(bytes), "Shared original alias has conflicting added semantics");
                        else { index = output.Count; added.Add(sourceIndex, index); output.Add(bytes); reports.Add(converted.Report); }
                        SetNumber(Field(record, "m_BlobIndex"), index); records.Add(record);
                    }
                    ReplaceArray(array, records);
                }
                ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            }
            RequirePreserved(added.Count == 46 && output.Count == 92, "Multipass surface program alias coverage changed");
            if (addTags) AppendPair(Array(Field(Field(source.Subshader, "m_Tags"), "tags")), "RenderPipeline", "UniversalPipeline");
            source.Layout.Write(output);
            var native = new[] { Tuple.Create("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }),
                Tuple.Create("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }),
                Tuple.Create("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, 4) }),
                Tuple.Create("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, 4) }) };
            var plans = native.Select(p => new RuntimeBufferPlan(p.Item1, MonoToSpiMultipassSurfaceProfile.ShadowAlias(p.Item1), p.Item2, p.Item3, RuntimeBufferLifetime.Draw)).ToList();
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(source.Form, "m_Name"), original.Count, output.Count, new List<ConversionReport>().AsReadOnly(),
                    reports.AsReadOnly(), plans.AsReadOnly(), MonoToSpiMultipassSurfaceProfile.Requirements().ToList().AsReadOnly(), monoToSpi: null) };
        }

        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices"));
            Require(array.TemplateField.Children.Count == 2 && array.TemplateField.Children[1].Type == "UInt16" && !array.TemplateField.Children[1].IsArray,
                "Unsupported multipass surface keyword schema");
            var entries = array.Children.ToList();
            foreach (long index in indices) entries.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1],
                Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            ReplaceArray(array, entries);
        }

        private static void RequireInputs(StageConversionReport report, bool vertex, int pass)
        {
            var inputs = report.OriginalInputs;
            string[] names = vertex ? pass == 2 ? new[] { "POSITION", "NORMAL" } : new[] { "POSITION", "NORMAL", "TEXCOORD" }
                : pass == 2 ? new[] { "SV_POSITION" } : new[] { "SV_POSITION", "TEXCOORD", "TEXCOORD", "TEXCOORD" };
            int[] masks = vertex ? pass == 2 ? new[] { 15, 7 } : new[] { 15, 7, 15 } : pass == 2 ? new[] { 15 } : new[] { 15, 15, 15, 15 };
            int[] used = vertex ? pass == 2 ? new[] { 7, 0 } : new[] { pass == 3 ? 15 : 7, 7, 3 }
                : pass < 2 ? new[] { 0, 3, 0, 0 } : pass == 2 ? new[] { 0 } : new[] { 0, 0, 0, 0 };
            Require(inputs != null && inputs.Count == names.Length && report.VersionToken == (vertex ? 0x10040u : 0x40u)
                && report.UsesFragmentDiscard == (!vertex && pass != 2) && !report.WritesFragmentDepth, "Unqualified multipass surface original stage behavior");
            for (int i = 0; i < inputs.Count; i++) Require(inputs[i].Semantic == names[i] && inputs[i].Register == i
                && inputs[i].SemanticIndex == (!vertex && i > 0 ? i : 0) && inputs[i].ComponentType == 3u
                && inputs[i].SystemValue == (!vertex && i == 0 ? 1u : 0u) && inputs[i].SignatureMask == masks[i]
                && inputs[i].UsedMask == used[i] && inputs[i].ConsumedMask == used[i] && inputs[i].DeclaredMask == used[i],
                "Unqualified multipass surface original input: " + names[i]);
        }
    }
}
