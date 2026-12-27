using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The 2019.4.28 builtin headers define this compiler-carried two-view protocol.
    internal static class OriginalMultiviewSourceRule
    {
        private const string Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private const string Kind = "UnadmittedOriginalBuiltinMultiview";
        private const string Obligation = "UNFULFILLED exact original native buffers, textures, inline samplers, every accessible bit/padding, source draw/view ordering, lifetime and producer identity. The authenticated Unity 2019.4.28 two-view builtin is lowered to target E=P&1; original EyeIndices[E].x bits and Float32 BLENDWEIGHT linkage remain unchanged. Never infer identity EyeIndices, replace source values, alias OVR resources to unrelated host globals or clamp indices. Source object instances use original logical V=P>>1 followed by unchanged V+B and original array capacity; original base/draw bounds remain mandatory. Target paired dispatch P=2V+E, original view0/1-to-E association, viewport/depth/scissor/render-state semantics, actual shader selection and native OPTIONS3 layer capability remain unfulfilled. Original selectors and Unity requirement masks are preserved independently of compiled SFI0. No renderer, provider, default or runtime admission is supplied.";
        private sealed class Entry
        {
            internal int Index, Stage, Tier, Sub, Pass;
            internal AssetTypeValueField Record, Records;
            internal UnityProgram Program;
            internal string[] Global, Local;
            internal string Mode;
            internal OriginalSpiSourceLayout Layout;
            internal StageConversionResult Proof;
            internal int? View, Eyes;
            internal List<int> Linked = new List<int>();
        }

        internal static bool IsCandidate(AssetTypeValueField tree, string version) => version == "2019.4.28f1"
            && !ShaderSerializationSchema.Read(tree).IsPlayer
            && Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes"))
                .Any(p => Items(p, "m_NameIndices").Any(n => Text(n, "first") == "OVR_multiview")
                    && Items(p, "m_NameIndices").Any(n => Text(n, "first") == "UNITY_STEREO_MULTIVIEW_ENABLED"));

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
        {
            RequireValid(context != null, "Builtin multiview requires its exact graph owner"); context.Validate(tree, version);
            Require(!addTags, "Builtin multiview preserves original pass routing");
            return Build(tree, version);
        }

        private static ShaderRewrite Build(AssetTypeValueField tree, string version)
        {
            Require(IsCandidate(tree, version), "Builtin multiview requires the known original compiler protocol");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            Require(schema.EntrySize == 12 && schema.HasLocalKeywordArrays && !schema.IsPlayer,
                "Builtin multiview requires the complete known non-player schema");
            var storage = ShaderProgramLayout.Read(tree, schema.EntrySize, version);
            Require(!storage.IsMixed, "Builtin multiview requires the complete original D3D11 backend");
            var original = storage.TargetPrograms; var output = new List<byte[]>(original);
            var programs = original.Select(UnityProgram.Parse).ToArray();
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1, "Builtin multiview requires one complete ordinary pass");
            var pass = Items(subs[0], "m_Passes")[0];
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && !LegacyUnlitRule.HasProceduralInstancingVariant(pass), "Builtin multiview excludes foreign pass/stage ownership");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(!storage.TargetRecords(pass, stage).Any(), "Builtin multiview excludes stage " + stage);
            var names = Items(pass, "m_NameIndices").ToDictionary(n => Number(n, "second"), n => Text(n, "first"));
            RequireValid(names.Values.Distinct(StringComparer.Ordinal).Count() == names.Count, "Duplicate builtin multiview semantic");
            Require(!names.Values.Contains(Marker), "Builtin multiview source already has a compatibility marker");
            string Name(long i) { RequireValid(names.TryGetValue(i, out var value), "Missing builtin multiview semantic"); return value; }
            var entries = new List<Entry>(); var covered = new HashSet<int>();
            foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
            foreach (var record in storage.TargetRecords(pass, stage.Item1))
            {
                int index = checked((int)Number(record, "m_BlobIndex"));
                RequireValid(index >= 0 && index < programs.Length && covered.Add(index), "Builtin multiview requires unique complete source occurrence identity");
                var program = programs[index]; var global = Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).ToArray();
                var local = Items(record, "m_LocalKeywordIndices").Select(k => Name(Number(k))).ToArray();
                RequireValid(program.Keywords.SequenceEqual(global) && program.LocalKeywords.SequenceEqual(local)
                    && program.ProgramType == Number(record, "m_GpuProgramType"), "Builtin multiview envelope/selector metadata differs");
                RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                    "Builtin multiview native ABI does not round-trip");
                Require(program.ProgramType == (stage.Item2 == 1 ? 15 : 17) || program.ProgramType == (stage.Item2 == 1 ? 16 : 18),
                    "Builtin multiview requires an original SM4/SM5 stage");
                int tier = checked((int)Number(record, "m_ShaderHardwareTier"));
                RequireValid(tier >= 0 && tier <= 3, "Invalid builtin multiview hardware tier");
                Require(!global.Concat(local).Any(k => k == "UNITY_SINGLE_PASS_STEREO" || k == "STEREO_MULTIVIEW_ON"
                    || k == "STEREO_CUBEMAP_RENDER_ON" || k == "PROCEDURAL_INSTANCING_ON" || k == "DOTS_INSTANCING_ON")
                    && !local.Any(k => k.StartsWith("STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || k == "INSTANCING_ON"),
                    "Builtin multiview has an unrelated source mode");
                bool spi = global.Contains("STEREO_INSTANCING_ON") || global.Contains("UNITY_STEREO_INSTANCING_ENABLED");
                string mode = spi ? "SPI" : global.Contains("UNITY_STEREO_MULTIVIEW_ENABLED") ? "OVR" : "MONO";
                var entry = new Entry { Index = index, Stage = stage.Item2, Tier = tier, Sub = 0, Pass = 0, Record = record,
                    Records = Array(Field(Field(pass, stage.Item1), "m_SubPrograms")), Program = program, Global = global, Local = local, Mode = mode };
                bool instanced = global.Contains("INSTANCING_ON");
                Require(!instanced || Field(pass, "m_HasInstancingVariant").AsBool, "Builtin object selector lacks its original pass capability");
                if (mode == "OVR" && stage.Item2 == 1)
                {
                    var slots = Authenticate(record, Name, properties);
                    entry.View = slots.Item1; entry.Eyes = slots.Item2;
                    entry.Layout = OriginalSpiSourceLayout.ReadMultiview(record, Name, properties, program.Dxbc, instanced);
                    entry.Proof = D3D11OriginalMultiviewSource.Convert(program.Dxbc, entry.Layout.Plan, slots.Item1, slots.Item2);
                }
                else
                {
                    entry.Layout = instanced ? OriginalSpiSourceLayout.ReadInstanced(record, Name, stage.Item2, mode != "MONO", properties, program.Dxbc)
                        : OriginalSpiSourceLayout.Read(record, Name, stage.Item2, mode != "MONO");
                    entry.Proof = D3D11Original2021Source.Preserve(program.Dxbc, entry.Layout.Plan);
                }
                RequireProgram(entry.Proof.RejectionKind, "Builtin multiview source " + index + ": " + string.Join("; ", entry.Proof.Diagnostics));
                RequireValid(entry.Proof.Report.VersionToken == ((uint)stage.Item2 << 16
                    | (program.ProgramType == 15 || program.ProgramType == 17 ? 0x40u : 0x50u)),
                    "Builtin multiview program model differs from its original metadata");
                if (mode != "OVR" || stage.Item2 != 1)
                    RequirePreserved(entry.Proof.Program.SequenceEqual(program.Dxbc), "Builtin source preservation changed an unrelated stage");
                entries.Add(entry);
            }
            Require(covered.Count == original.Count && entries.Any(e => e.Mode == "OVR" && e.Stage == 1), "Builtin multiview requires actual complete OVR source coverage");
            foreach (var cohort in entries.GroupBy(Key))
            {
                var vertex = cohort.Where(e => e.Stage == 1).ToArray(); var pixel = cohort.Where(e => e.Stage == 0).ToArray();
                Require(vertex.Length == 1 && pixel.Length == 1 && vertex[0].Mode == pixel[0].Mode, "Builtin multiview selector cohort is incomplete or ambiguous");
                var link = D3D11Original2021Source.ValidateLink(vertex[0].Proof.Program, vertex[0].Layout.Plan, pixel[0].Proof.Program, pixel[0].Layout.Plan);
                RequireProgram(link.RejectionKind, "Builtin multiview complete cohort: " + string.Join("; ", link.Diagnostics));
                vertex[0].Linked.Add(pixel[0].Index); pixel[0].Linked.Add(vertex[0].Index);
            }
            var additions = entries.Where(e => e.Mode != "MONO").ToArray();
            RequireLimit(output.Count + additions.Length <= UnityProgramTable.MaximumOutputProgramCount, "Builtin multiview output program budget");
            long marker = names.Keys.Max() + 1; RequireLimit(marker <= ushort.MaxValue, "Builtin multiview marker budget");
            AppendPair(Array(Field(pass, "m_NameIndices")), Marker, checked((int)marker));
            var reports = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            foreach (var entry in additions)
            {
                var envelope = entry.Program.Clone(); envelope.Dxbc = entry.Proof.Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Marker }).ToArray();
                var record = entry.Record.Clone(); SetNumber(Field(record, "m_BlobIndex"), output.Count);
                var keys = Array(Field(record, "m_GlobalKeywordIndices")); var element = keys.TemplateField.Children[1];
                ReplaceArray(keys, keys.Children.Concat(new[] { new AssetTypeValueField { TemplateField = element,
                    Value = new AssetTypeValue(checked((ushort)marker)), Children = new List<AssetTypeValueField>() } }).ToList());
                var data = new OriginalBuiltinMultiviewSourceData(entry.Index, output.Count, entry.Mode, Number(entry.Record, "m_ShaderRequirements"),
                    Hash(entry.Record.WriteToByteArray(false)), Hash(original[entry.Index]), Hash(entry.Proof.Program), entry.Global, entry.Local,
                    entry.Linked, entry.Layout, entry.View, entry.Eyes);
                requirements.Add(new ShaderRuntimeRequirement(Kind, "OriginalProgram" + entry.Index, Obligation, entry.Sub, entry.Pass)
                    { OriginalBuiltinMultiview = data });
                entry.Proof.Report.AssociatePrograms(entry.Index, entry.Program.Dxbc, entry.Proof.Program);
                reports.Add(entry.Proof.Report); output.Add(envelope.Encode()); ReplaceArray(entry.Records, entry.Records.Children.Concat(new[] { record }).ToList());
            }
            var nameArray = Array(Field(pass, "m_NameIndices")); ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            storage.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count, new ConversionReport[0],
                    reports.AsReadOnly(), new RuntimeBufferPlan[0], requirements.AsReadOnly()) };
        }

        private static Tuple<int, int> Authenticate(AssetTypeValueField record, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(!properties.ContainsKey("gl_ViewID") && !properties.ContainsKey("unity_StereoEyeIndices"), "Builtin multiview fields cannot be material properties");
            var groups = Items(record, "m_ConstantBuffers");
            int Slot(string semantic, int size, string member, int type, int dim, int count)
            {
                var matches = groups.Where(g => name(Number(g, "m_NameIndex")) == semantic).ToArray();
                Require(matches.Length == 1, "Builtin multiview native group is absent or duplicated"); var group = matches[0]; var fields = Items(group, "m_VectorParams");
                Require(Number(group, "m_Size") == size && fields.Count == 1 && Items(group, "m_MatrixParams").Count == 0
                    && Items(group, "m_StructParams").Count == 0 && name(Number(fields[0], "m_NameIndex")) == member
                    && Number(fields[0], "m_Index") == 0 && Number(fields[0], "m_Type") == type
                    && Number(fields[0], "m_Dim") == dim && Number(fields[0], "m_ArraySize") == count,
                    "Builtin multiview original typed layout differs");
                var binding = Items(record, "m_ConstantBufferBindings").Where(x => Number(x, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(binding.Length == 1, "Builtin multiview binding is ambiguous"); return checked((int)Number(binding[0], "m_Index"));
            }
            return Tuple.Create(Slot("OVR_multiview", 16, "gl_ViewID", 1, 1, 0), Slot("UnityStereoEyeIndices", 32, "unity_StereoEyeIndices", 0, 4, 2));
        }

        private static string Key(Entry e) => (e.Program.ProgramType == 15 || e.Program.ProgramType == 17 ? "4:" : "5:")
            + e.Tier.ToString(CultureInfo.InvariantCulture) + ":" + Domain(e.Global) + "|" + Domain(e.Local);
        private static string Domain(IEnumerable<string> keywords) => string.Concat(keywords.OrderBy(x => x, StringComparer.Ordinal)
            .Select(x => x.Length.ToString(CultureInfo.InvariantCulture) + ":" + x));
        private static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2"))); }

        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report, string version)
        {
            if (!report.RuntimeRequirements.Any(r => r.Kind == Kind || r.OriginalBuiltinMultiview != null)) return;
            var expectedTree = before.Clone(); var expected = Build(expectedTree, version);
            RequirePreserved(expectedTree.WriteToByteArray(false).SequenceEqual(after.WriteToByteArray(false)), "Builtin multiview independent replay differs from the complete emitted shader");
            var a = expected.Report.RuntimeRequirements; var b = report.RuntimeRequirements;
            RequirePreserved(a.Count == b.Count && expected.Report.OriginalProgramCount == report.OriginalProgramCount
                && expected.Report.OutputProgramCount == report.OutputProgramCount && expected.Report.StageConversions.Count == report.StageConversions.Count,
                "Builtin multiview report coverage changed");
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i].OriginalBuiltinMultiview; var y = b[i].OriginalBuiltinMultiview;
                RequirePreserved(y != null && a[i].Kind == b[i].Kind && a[i].BindingName == b[i].BindingName && a[i].Detail == b[i].Detail
                    && a[i].SubShaderIndex == b[i].SubShaderIndex && a[i].PassIndex == b[i].PassIndex
                    && x.OriginalProgramIndex == y.OriginalProgramIndex && x.ConvertedProgramIndex == y.ConvertedProgramIndex
                    && x.OriginalMode == y.OriginalMode && x.OriginalShaderRequirements == y.OriginalShaderRequirements
                    && x.OriginalRecordSha256 == y.OriginalRecordSha256 && x.OriginalEnvelopeSha256 == y.OriginalEnvelopeSha256
                    && x.GeneratedProgramSha256 == y.GeneratedProgramSha256 && x.GlobalSelectors.SequenceEqual(y.GlobalSelectors)
                    && x.LocalSelectors.SequenceEqual(y.LocalSelectors) && x.LinkedOriginalProgramIndices.SequenceEqual(y.LinkedOriginalProgramIndices)
                    && x.OriginalViewRegister == y.OriginalViewRegister && x.OriginalEyeIndicesRegister == y.OriginalEyeIndicesRegister
                    && !y.RuntimeAdmissionAllowed && y.RequiresExactOriginalNativeData && y.RequiresOriginalPairedDispatch
                    && SamePlan(x.TargetPlan, y.TargetPlan) && SameNative(x, y), "Builtin multiview source lineage, plan or native obligation changed");
                var p = expected.Report.StageConversions[i]; var q = report.StageConversions[i];
                RequirePreserved(p.OriginalProgramIndex == q.OriginalProgramIndex && p.OriginalProgramSha256 == q.OriginalProgramSha256
                    && p.OutputProgramSha256 == q.OutputProgramSha256 && p.VersionToken == q.VersionToken && p.Stage == q.Stage
                    && p.StereoInstancing == q.StereoInstancing && p.EyeInputRegister == q.EyeInputRegister && p.EyeOutputRegister == q.EyeOutputRegister
                    && p.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer == q.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
                    && p.OriginalInstructionCount == q.OriginalInstructionCount && p.UnchangedOriginalInstructionCount == q.UnchangedOriginalInstructionCount
                    && p.InsertedInstructionCount == q.InsertedInstructionCount && p.ChangedOriginalInstructionOffsets.SequenceEqual(q.ChangedOriginalInstructionOffsets)
                    && p.RuntimeVerified == q.RuntimeVerified, "Builtin multiview compiled proof report changed");
            }
        }

        private static bool SameNative(OriginalBuiltinMultiviewSourceData a, OriginalBuiltinMultiviewSourceData b)
            => a.Buffers.Count == b.Buffers.Count && a.Buffers.Zip(b.Buffers, (x, y) => x.Register == y.Register
                && x.ContainsAdaptedInt32Eye == y.ContainsAdaptedInt32Eye && x.Layout.LayoutId == y.Layout.LayoutId
                && x.Layout.Members.Select(m => m.RequiredValue).SequenceEqual(y.Layout.Members.Select(m => m.RequiredValue))).All(v => v)
            && a.Textures.Count == b.Textures.Count && a.Textures.Zip(b.Textures, (x, y) => x.BindingName == y.BindingName
                && x.Register == y.Register && x.UnityDimension == y.UnityDimension && x.SamplerRegister == y.SamplerRegister).All(v => v)
            && a.Samplers.Count == b.Samplers.Count && a.Samplers.Zip(b.Samplers, (x, y) => x.Register == y.Register && x.Descriptor == y.Descriptor).All(v => v)
            && (a.OriginalInstanceStage == null) == (b.OriginalInstanceStage == null)
            && (a.OriginalInstanceStage == null || a.OriginalInstanceStage.Stage == b.OriginalInstanceStage.Stage
                && a.OriginalInstanceStage.Mode == b.OriginalInstanceStage.Mode && a.OriginalInstanceStage.BaseBufferRegister == b.OriginalInstanceStage.BaseBufferRegister
                && a.OriginalInstanceStage.TransfersInstanceId == b.OriginalInstanceStage.TransfersInstanceId
                && a.OriginalInstanceStage.UsesStaticInstanceArrays == b.OriginalInstanceStage.UsesStaticInstanceArrays
                && a.OriginalInstanceStage.UsesIdentityOnlyVertex == b.OriginalInstanceStage.UsesIdentityOnlyVertex
                && a.OriginalInstanceStage.AllowsInstanceIndependentFragmentLoops == b.OriginalInstanceStage.AllowsInstanceIndependentFragmentLoops)
            && a.InstanceArrays.Count == b.InstanceArrays.Count && a.InstanceArrays.Zip(b.InstanceArrays, (x, y) => x.SourceBufferName == y.SourceBufferName
                && x.StructureName == y.StructureName && x.Layout.Register == y.Layout.Register && x.Layout.Profile == y.Layout.Profile
                && x.Layout.DeclaredRows == y.Layout.DeclaredRows && x.Layout.ElementStrideBytes == y.Layout.ElementStrideBytes
                && x.Layout.UsesStaticIndices == y.Layout.UsesStaticIndices && x.Layout.ReadableMasks.SequenceEqual(y.Layout.ReadableMasks)
                && x.Members.Count == y.Members.Count && x.Members.Zip(y.Members, SameParameter).All(v => v)).All(v => v);

        private static bool SameParameter(RuntimeBufferParameter a, RuntimeBufferParameter b) => a.Semantic == b.Semantic
            && a.ByteOffset == b.ByteOffset && a.ComponentCount == b.ComponentCount && a.MatrixRows == b.MatrixRows
            && a.ArrayCount == b.ArrayCount && a.NumericType == b.NumericType;

        private static bool SamePlan(Original2021StagePlan a, Original2021StagePlan b) => a.Stage == b.Stage && a.Stereo == b.Stereo
            && a.BaseBuffer == b.BaseBuffer && a.StereoBuffer == b.StereoBuffer && a.StructuredBufferRegister == b.StructuredBufferRegister
            && a.StructuredBufferByteStride == b.StructuredBufferByteStride && a.Buffers.Count == b.Buffers.Count
            && a.Buffers.Zip(b.Buffers, (x, y) => x.Register == y.Register && x.Rows == y.Rows && x.ElementStrideRows == y.ElementStrideRows
                && x.PreserveOriginalView == y.PreserveOriginalView && x.ReadableMasks.SequenceEqual(y.ReadableMasks)).All(v => v)
            && a.Samplers.SequenceEqual(b.Samplers) && a.StereoBanks.Count == b.StereoBanks.Count
            && a.StereoBanks.Zip(b.StereoBanks, (x, y) => x.SourceRow == y.SourceRow && x.RowCount == y.RowCount && x.TargetRow == y.TargetRow).All(v => v)
            && a.Textures.Count == b.Textures.Count && a.Textures.Zip(b.Textures, (x, y) => x.Register == y.Register && x.Dimension == y.Dimension && x.StereoArray == y.StereoArray).All(v => v);
    }
}
