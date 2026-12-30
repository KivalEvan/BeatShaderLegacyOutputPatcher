using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Last offline graph route: keep the original ABI and arithmetic, adapt only the proved source eye.
    internal static class OriginalTessellationSourceRule
    {
        private const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Variant
        {
            internal AssetTypeValueField Record, Array;
            internal int Stage, Index;
            internal long[] Global, Local;
            internal bool Stereo;
            internal ProgramRetargetingPlan Plan;
            internal D3D11OriginalTessellationSource.QualifiedStageLink TessellationLink;
            internal StageConversionResult Conversion;
            internal List<OriginalSpsSourceBuffer> Buffers;
            internal List<OriginalSpsSourceTexture> Textures;
            internal List<OriginalSpsSourceSampler> Samplers;
            internal List<int> Links = new List<int>();
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
        {
            RequireValid(context != null, "Original tessellation source conversion requires a real unadmitted graph owner context");
            return PatchCore(tree, version, addTags, context.Validate, context.IndependentOwner);
        }

        internal static ShaderRewrite PatchOwnPrograms(AssetTypeValueField tree, string version, bool addTags,
            OriginalAuthoredSubshaderSelectionRule.Context context)
        {
            RequireValid(context != null, "Authored tessellation source conversion requires its exact retained-declaration owner context");
            return PatchCore(tree, version, addTags, context.Validate, true);
        }

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool addTags,
            Action<AssetTypeValueField, string> validateSource, bool independentOwner)
        {
            Require(new[] { "2018.1.6f1", "2019.3.1f1", "2019.3.5f1", "2019.3.15f1" }.Contains(version), "Original tessellation source schema is unqualified");
            validateSource(tree, version); // Both callers retain their separate source/declaration authority.
            Require(!addTags, "Original tessellation source conversion preserves authored pass routing tags");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer, "Player program/parameter serialization requires its separately qualified conversion route");
            int entrySize = schema.EntrySize;
            string keywordField = entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            var properties = ShaderMaterialProperties.Read(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            Require(subs.Count > 0, "Original tessellation source conversion needs executable subshaders");
            var layout = ShaderProgramLayout.Read(tree, entrySize, version);
            var original = layout.TargetPrograms; var envelopes = original.Select(UnityProgram.Parse).ToArray();
            for (int i = 0; i < envelopes.Length; i++)
            {
                RequireValid(LegacyUnlitRule.HasCompatibleEnvelope(schema, envelopes[i].Version), "Original tessellation source envelope/schema mismatch");
                RequirePreserved(envelopes[i].Encode().SequenceEqual(original[i]), "Original tessellation source envelope cannot round-trip");
            }
            var output = new List<byte[]>(original); var reports = new List<StageConversionReport>();
            var requirements = new List<ShaderRuntimeRequirement>(); var covered = new HashSet<int>(); int eyeReads = 0, tessellationPasses = 0;
            requirements.Add(new ShaderRuntimeRequirement(independentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph",
                "OriginalTessellationSource", "UNFULFILLED original native ownership, input producers, source draw delivery and lifetime. This last offline route preserves the entire original ABI and math; it supplies no host semantic mapping, generic native provider, fallback source, pass service or runtime admission."));
            for (int si = 0; si < subs.Count; si++)
            {
                var passes = Items(subs[si], "m_Passes");
                Require(passes.Count > 0, "Original tessellation source subshader has no passes");
                for (int pi = 0; pi < passes.Count; pi++)
                {
                    var pass = passes[pi]; var names = Array(Field(pass, "m_NameIndices"));
                    var map = new Dictionary<long, string>(); var values = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var pair in names.Children)
                    { long key = Number(pair, "second"); string value = Text(pair, "first"); RequireValid(key >= 0 && key < int.MaxValue && !map.ContainsKey(key) && values.Add(value), "Invalid original SPS source name indices"); map.Add(key, value); }
                    string Name(long id) { RequireValid(map.TryGetValue(id, out var value), "Missing original SPS source name index"); return value; }
                    if (Number(pass, "m_Type") == 2)
                    {
                        LegacyCapturePassProfile.RequireCapture(pass, entrySize);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsCapture", Text(pass, "m_TextureName"),
                            "UNFULFILLED exact original capture side effect, ordering, prior pixels, view/viewport and source packed-coordinate resource delivery. The serialized capture is retained verbatim; no capture replacement or automatic scheduling is supplied.", si, pi));
                        continue;
                    }
                    Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == "",
                        "Original tessellation source route rejects UsePass or unknown pass types");
                    Require(!Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Original tessellation source route rejects procedural ownership");
                    foreach (var stage in entrySize == 8 ? new[] { "progGeometry" } : new[] { "progGeometry", "progRayTracing" })
                        Require(!layout.TargetRecords(pass, stage).Any(), "Original tessellation source rejects stage " + stage);
                    bool tessellation = layout.TargetRecords(pass, "progHull").Any() || layout.TargetRecords(pass, "progDomain").Any();
                    if (tessellation) { Require(layout.TargetRecords(pass, "progHull").Any() && layout.TargetRecords(pass, "progDomain").Any(), "Incomplete original tessellation stage tree"); tessellationPasses++; }
                    var variants = new List<Variant>();
                    foreach (var stage in tessellation ? new[] { Tuple.Create("progVertex", 1), Tuple.Create("progHull", 3), Tuple.Create("progDomain", 4), Tuple.Create("progFragment", 0) } : new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    {
                        var array = Array(Field(Field(pass, stage.Item1), "m_SubPrograms"));
                        foreach (var record in array.Children.Where(layout.IsTarget))
                        {
                            var global = Items(record, keywordField).Select(Number).ToArray(); var local = entrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                            var all = global.Concat(local).Select(Name).ToArray();
                            Require(!all.Any(k => k == Compatibility || k.Contains("INSTANCING") || k.Contains("MULTIVIEW") || IsStereo(k) && k != Sps),
                                "Original tessellation source route excludes existing SPI/multiview/instance selectors");
                            Require(!local.Select(Name).Any(IsStereo), "Original tessellation source eye selector must be global");
                            int index = checked((int)Number(record, "m_BlobIndex"));
                            RequireValid(index >= 0 && index < envelopes.Length, "Invalid original SPS source program index"); covered.Add(index);
                            var v = new Variant { Record = record, Array = array, Stage = stage.Item2, Index = index, Global = global, Local = local, Stereo = global.Any(i => Name(i) == Sps) };
                            var envelope = envelopes[index];
                            RequireValid(envelope.ProgramType == Number(record, "m_GpuProgramType") && envelope.Keywords.SequenceEqual(global.Select(Name)) && envelope.LocalKeywords.SequenceEqual(local.Select(Name)), "Original tessellation source metadata/envelope mismatch");
                            RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original tessellation source native bindings changed");
                            Require(Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3, "Original tessellation source hardware tier is unsupported");
                            v.Plan = Plan(v, Name, version, pass, properties, envelope.Dxbc);
                            if (tessellation)
                            {
                                var tessellationPlan = new OriginalTessellationStagePlan(v.Stage, v.Plan, 31);
                                v.Conversion = D3D11OriginalTessellationSource.QualifiedStageLink.Convert(envelope.Dxbc, tessellationPlan, out v.TessellationLink);
                            }
                            else v.Conversion = v.Stereo ? D3D11OriginalSpsSource.Convert(envelope.Dxbc, v.Plan) : D3D11ProgramRetargeter.Convert(envelope.Dxbc, v.Plan);
                            RequireProgram(v.Conversion.RejectionKind, "Original tessellation source DXBC: " + string.Join("; ", v.Conversion.Diagnostics));
                            RequireValid(v.Conversion.Report.VersionToken == Version(v), "Original tessellation source stage/model mismatch");
                            if (!v.Stereo) RequirePreserved(v.Conversion.Program.SequenceEqual(envelope.Dxbc), "Original tessellation source MONO must remain byte-identical");
                            eyeReads += v.Conversion.Report.EyeReadCount;
                            variants.Add(v);
                        }
                    }
                    var selectors = new List<IGrouping<string, Variant>>();
                    foreach (int stage in tessellation ? new[] { 1, 3, 4, 0 } : new[] { 1, 0 })
                    {
                        var cohort = variants.Where(v => v.Stage == stage).ToArray();
                        string Selector(Variant v) => Version(v) + ":" + Number(v.Record, "m_ShaderHardwareTier") + ":" + string.Join(",", v.Global.Where(i => Name(i) != Sps).OrderBy(i => i)) + "|" + string.Join(",", v.Local.OrderBy(i => i));
                        var mono = cohort.Where(v => !v.Stereo).GroupBy(Selector).ToArray(); var sps = cohort.Where(v => v.Stereo).GroupBy(Selector).ToArray();
                        Require(mono.Length > 0 && mono.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(sps.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal)), "Original tessellation source requires paired MONO/SPS model/tier/features in every original stage");
                        foreach (var group in mono.Concat(sps))
                        {
                            var first = group.First();
                            if (group.Skip(1).Any())
                            {
                                var record = first.Record.WriteToByteArray(false);
                                Require(group.Skip(1).All(v => v.Record.WriteToByteArray(false).SequenceEqual(record)
                                    && original[v.Index].SequenceEqual(original[first.Index])),
                                    "Original tessellation source duplicate selector has conflicting original metadata or envelope");
                            }
                            selectors.Add(group);
                        }
                    }
                    // Exact repeated records share qualification only; every authored occurrence is appended below.
                    var representatives = selectors.Select(g => g.First()).ToArray();
                    var vertices = representatives.Where(v => v.Stage == 1).ToArray(); var fragments = representatives.Where(v => v.Stage == 0).ToArray();
                    IEnumerable<Variant> Stage(int stage) => representatives.Where(v => v.Stage == stage);
                    Func<Variant, IEnumerable<Variant>> Adjacent(Variant[] left, Variant[] right)
                    {
                        var globals = new HashSet<long>(left.SelectMany(v => v.Global)); globals.IntersectWith(right.SelectMany(v => v.Global));
                        var locals = new HashSet<long>(left.SelectMany(v => v.Local)); locals.IntersectWith(right.SelectMany(v => v.Local));
                        string Key(Variant v) => (Version(v) & 0xffffu) + ":" + Number(v.Record, "m_ShaderHardwareTier") + ":" + string.Join(",", v.Global.Where(globals.Contains).OrderBy(i => i)) + "|" + string.Join(",", v.Local.Where(locals.Contains).OrderBy(i => i));
                        var leftKeys = left.ToDictionary(v => v, Key);
                        var rightByKey = right.ToLookup(Key, StringComparer.Ordinal);
                        return variant => rightByKey[leftKeys[variant]];
                    }
                    if (tessellation)
                    {
                        var hulls = Stage(3).ToArray(); var domains = Stage(4).ToArray();
                        var vh = Adjacent(vertices, hulls); var hd = Adjacent(hulls, domains); var dp = Adjacent(domains, fragments);
                        foreach (var vertex in vertices)
                        foreach (var hull in vh(vertex))
                        foreach (var domain in hd(hull))
                        foreach (var fragment in dp(domain))
                        {
                            var link = D3D11OriginalTessellationSource.QualifiedStageLink.Validate(vertex.TessellationLink,
                                hull.TessellationLink, domain.TessellationLink, fragment.TessellationLink);
                            RequireProgram(link.RejectionKind, "Original tessellation full stage/patch link: " + string.Join("; ", link.Diagnostics));
                            var tuple = new[] { vertex, hull, domain, fragment };
                            foreach (var stage in tuple) stage.Links.AddRange(tuple.Where(v => v != stage).Select(v => v.Index));
                        }
                    }
                    else
                    {
                        var pv = Adjacent(fragments, vertices);
                        foreach (var fragment in fragments)
                        foreach (var vertex in pv(fragment))
                        {
                            var link = D3D11ProgramRetargeter.ValidateOriginalStaticLink(envelopes[vertex.Index].Dxbc, vertex.Plan, envelopes[fragment.Index].Dxbc, fragment.Plan);
                            RequireProgram(link.RejectionKind, "Original tessellation ordinary VS/PS link: " + string.Join("; ", link.Diagnostics));
                            vertex.Links.Add(fragment.Index); fragment.Links.Add(vertex.Index);
                        }
                    }
                    foreach (var group in selectors)
                    foreach (var repeated in group.Skip(1)) repeated.Links.AddRange(group.First().Links);
                    Require(variants.All(v => v.Links.Count > 0), "Original tessellation source stage has no compatible original complete stage chain");
                    Require(map.Values.Contains(Sps), "Original tessellation source pass has no SPS selector");
                    long spsIndex = map.Single(x => x.Value == Sps).Key; long next = checked(map.Keys.Max() + 1);
                    RequireLimit(next < int.MaxValue - 1, "Original tessellation source name index overflow");
                    AppendPair(names, Spi, (int)next); long spiIndex = next++; AppendPair(names, Compatibility, (int)next); long markerIndex = next;
                    foreach (var v in variants)
                    {
                        RequireLimit(v.Global.Length + v.Local.Length < 256, "Original tessellation source compatibility selector limit");
                        var record = v.Record.Clone(); var envelope = envelopes[v.Index];
                        var selectorsOut = new string[envelope.Keywords.Length + 1];
                        for (int k = 0; k < envelope.Keywords.Length; k++)
                            selectorsOut[k] = envelope.Keywords[k] == Sps ? Spi : envelope.Keywords[k];
                        selectorsOut[selectorsOut.Length - 1] = Compatibility;
                        var keywords = Array(Field(record, keywordField));
                        foreach (var item in keywords.Children) if (Number(item) == spsIndex) SetNumber(item, spiIndex);
                        var marker = Array(Field(variants.First(x => x.Stereo).Record, keywordField)).Children.First().Clone(); SetNumber(marker, markerIndex);
                        keywords.Children.Add(marker);
                        keywords.AsArray = new AssetTypeArrayInfo(keywords.Children.Count);
                        SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (v.Stereo) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 11) | (v.Stage == (tessellation ? 4 : 1) ? 1L << 21 : 0));
                        // Variants were captured before rewriting. Append directly to
                        // this private stage instead of copying the growing list.
                        v.Array.Children.Add(record);
                        v.Array.AsArray = new AssetTypeArrayInfo(v.Array.Children.Count);
                        output.Add(envelope.EncodeVariant(v.Conversion.Program, selectorsOut));
                        reports.Add(v.Conversion.Report);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalTessellationSourceData", "OriginalProgram" + v.Index,
                            "UNFULFILLED exact original whole native buffer bits, padding, resource views, samplers, producers and timing. Paired source draws must have identical non-eye native inputs; the sole adapted exclusive Int32 eye word is excepted. Retain all original source arithmetic,1088-byte stereo banks, relative addresses, packed coordinates, captures and noncamera semantics. Both SPI layers need the original per-eye pixel extent, derivatives and depth convention. No generic native provider, host defaults or runtime admission.", si, pi)
                            { OriginalTessellationSource = new OriginalTessellationSourceData(v.Index, v.Stage, v.Stereo, tessellation,
                                v.Buffers.AsReadOnly(), v.Textures.AsReadOnly(), v.Samplers.AsReadOnly(), v.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly()) });
                    }
                    ReplaceArray(names, names.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
                    requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsPassDraw", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED exact original pass selection, multipass order, render state, target/depth/eye/viewport, draw conditions and native ownership. Retain noncamera shadow, Meta, baking and other authored semantics. Source SPS packed resources need their exact original addressing contract; no full-slice or host camera substitute is supplied.", si, pi));
                    if (tessellation) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalTessellationDraw", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED native three-control-point patch topology, original VS/HS/DS/PS bindings, Hull fork/join invocation and patch-constant execution, fractional-odd triangle tessellation and clockwise output. Every generated control point in a patch must share the same physical instance and eye=InstanceID&1; retain original control-point order and source per-eye draw association. DS writes SV_RenderTargetArrayIndex=that eye and requires OPTIONS3 VPAndRTArrayIndexFromAnyShaderFeedingRasterizer. Preserve exact original rasterizer/depth/viewport/pass state. Native stages, topology, targets, captures, device capability and producers are not supplied or admitted.", si, pi));
                }
            }
            RequireValid(covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count)), "Unreferenced original SPS source programs");
            Require(eyeReads > 0, "Original tessellation source owner contains no genuine proved eye adaptation");
            Require(tessellationPasses > 0, "Original tessellation source route requires a genuine complete Hull/Domain owner");
            RequireLimit(output.Count <= UnityProgramTable.MaximumOutputProgramCount, "Original tessellation source output exceeds program budget");
            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsSelection", Compatibility,
                "UNFULFILLED consumer-owned material selection and paired native dispatch. Compatibility MONO retains exact original code; compatibility SPI selects SPS-derived code with STEREO_INSTANCING_ON. Disable original SPS selectors for compatibility draws. Existing unmarked selectors remain intact. No automatic adapter admission is allowed."));
            layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output, Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count,
                new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), requirements.AsReadOnly()) };
        }

        private static ProgramRetargetingPlan Plan(Variant v, Func<long, string> name, string version, AssetTypeValueField pass,
            Dictionary<string, AssetTypeValueField> properties, byte[] dxbc)
        {
            var record = v.Record;
            Require(Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0, "Original tessellation source route excludes structured/UAV resources");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count, "Original tessellation source group/binding count mismatch");
            RuntimeNativeBufferPlan qualifiedControls = null;
            if (groups.SelectMany(g => Items(g, "m_VectorParams")).Any(f => Number(f, "m_Type") == 2))
                qualifiedControls = ReadMetaControls(record, v.Stage, version, pass, name, dxbc);
            v.Buffers = new List<OriginalSpsSourceBuffer>(); var slots = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>();
            foreach (var group in groups)
            {
                string semantic = name(Number(group, "m_NameIndex")); var matches = bindings.Where(b => name(Number(b, "m_NameIndex")) == semantic).ToArray();
                RequireValid(matches.Length == 1, "Original tessellation source group has ambiguous binding"); int register = checked((int)Number(matches[0], "m_Index"));
                foreach (var matrix in Items(group, "m_MatrixParams")) RequireValid(Number(matrix, "m_Type") == 0, "Invalid original SPS source matrix numeric type");
                var raw = semantic == "UnityMetaPass" && qualifiedControls != null
                    ? qualifiedControls : OriginalUnadmittedNativeBuffer.Read(group, name).Buffer;
                var eyeFields = raw.Members.Where(m => m.Parameter.Semantic == "unity_StereoEyeIndex").ToArray();
                if (v.Stereo && eyeFields.Length > 0)
                {
                    var eye = eyeFields[0].Parameter;
                    Require(v.Stereo && eyeFields.Length == 1 && raw.ByteSize == 16 && raw.Members.Count == 1
                        && eye.ByteOffset == 0 && eye.ComponentCount == 1 && eye.ArrayCount == 0 && eye.MatrixRows == 0 && eye.NumericType == UnityShaderNumericType.Int32,
                        "Original tessellation source eye needs an exclusive singleton scalar Int32 group");
                    eyes.Add(new BufferScalarLocation(register, 0, 0));
                }
                slots.Add(new ConstantBufferSlot(register, raw.ByteSize / 16));
                v.Buffers.Add(new OriginalSpsSourceBuffer(register, raw, v.Stereo && eyeFields.Length > 0));
            }
            v.Textures = new List<OriginalSpsSourceTexture>(); var textures = new List<TextureSlot>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                int dimension = checked((int)Number(texture, "m_Dim"));
                Require(!Field(texture, "m_MultiSampled").AsBool && new[] { 2, 3, 4, 5 }.Contains(dimension), "Original tessellation source texture dimension or multisampling unsupported");
                int register = checked((int)Number(texture, "m_Index")); int sampler = checked((int)Number(texture, "m_SamplerIndex"));
                textures.Add(new TextureSlot(register, dimension == 2 ? 3 : dimension == 3 ? 5 : dimension == 4 ? 6 : 8));
                v.Textures.Add(new OriginalSpsSourceTexture(name(Number(texture, "m_NameIndex")), register, dimension, sampler));
            }
            v.Samplers = Items(record, "m_Samplers").Select(s => new OriginalSpsSourceSampler(checked((int)Number(s, "bindPoint")), Number(s, "sampler"))).ToList();
            var samplers = v.Textures.Select(t => t.SamplerRegister).Where(s => s >= 0).Concat(v.Samplers.Select(s => s.Register)).Distinct();
            return new ProgramRetargetingPlan(v.Stage == 0 ? 0 : 1, slots, textures, samplers, eyes, null, new StereoRowMapping[0], false, v.Stereo);
        }

        private static RuntimeNativeBufferPlan ReadMetaControls(AssetTypeValueField record, int stage, string version,
            AssetTypeValueField pass, Func<long, string> name, byte[] dxbc)
        {
            Require(version == "2018.1.6f1" && LegacyMetaPassProfile.IsMeta(pass, version) && (stage == 4 || stage == 0)
                && Number(record, "m_GpuProgramType") == (stage == 4 ? 22 : 18) && Number(record, "m_ShaderHardwareTier") == 3,
                "Original tessellation Bool32 requires the measured 2018.1.6f1 SM5 Domain/fragment Meta stage");
            LegacyMetaPassProfile.ValidateControlBounds(record, name);
            var groups = Items(record, "m_ConstantBuffers").Where(g => Items(g, "m_VectorParams").Any(f => Number(f, "m_Type") == 2)).ToArray();
            Require(groups.Length == 1 && name(Number(groups[0], "m_NameIndex")) == "UnityMetaPass",
                "Original tessellation Bool32 is limited to the measured Meta control group");
            var group = groups[0]; var fields = Items(group, "m_VectorParams");
            string semantic = stage == 4 ? "unity_MetaVertexControl" : "unity_MetaFragmentControl";
            int offset = stage == 4 ? 0 : 16;
            Require(Number(group, "m_Size") == 48 && fields.Count == 1 && Items(group, "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0 && name(Number(fields[0], "m_NameIndex")) == semantic
                && Number(fields[0], "m_Index") == offset && Number(fields[0], "m_ArraySize") == 0
                && Number(fields[0], "m_Dim") == 4 && Number(fields[0], "m_Type") == 2,
                "Original tessellation Meta control layout differs from the measured original group");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
            RequireValid(bindings.Length == 1, "Missing or duplicate original tessellation Meta control binding");
            int slot = checked((int)Number(bindings[0], "m_Index"));
            var proof = stage == 4 ? DxbcMetaControlProof.ValidateDomainSource(dxbc, slot)
                : DxbcMetaControlProof.ValidateSourceModel(dxbc, stage, slot, 1, 0x50u);
            RequireProgram(proof.RejectionKind, "Original tessellation Meta controls: " + string.Join("; ", proof.Diagnostics));
            return new RuntimeNativeBufferPlan("UnityMetaPass", 48,
                new[] { new RuntimeNativeBufferMember(new RuntimeBufferParameter(semantic, offset, 4, numericType: UnityShaderNumericType.Bool32), false,
                    "UNFULFILLED original 2018.1.6f1 tessellated Meta Bool32 words, including unread z/w and all group padding. Preserve the ordered direct MOVC x/y conditions and raw bits: zero is false and any set bit true. No normalization, numeric conversion, inferred baking defaults or native admission.") });
        }

        private static bool IsStereo(string k) => k.StartsWith("STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);
        private static uint Version(Variant v)
        {
            long type = Number(v.Record, "m_GpuProgramType");
            Require(type == (v.Stage == 1 ? 16 : v.Stage == 3 ? 21 : v.Stage == 4 ? 22 : 18) && Number(v.Record, "m_ShaderHardwareTier") == 3,
                "Original tessellation source supports exact SM5 tier3 VS/HS/DS/PS metadata only");
            return (uint)v.Stage << 16 | 0x50u;
        }
    }
}
