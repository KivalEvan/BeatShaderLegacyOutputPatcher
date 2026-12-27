using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Last offline graph routes retain source ABI/math; the empty-pass retry qualifies only literal-zero programs.
    internal static class OriginalSpsSourceRule
    {
        private const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY",
            Cubemap = "STEREO_CUBEMAP_RENDER_ON";
        private sealed class Variant
        {
            internal AssetTypeValueField Record, Array;
            internal int Stage, Index;
            internal long[] Global, Local;
            internal bool Stereo, RoutesOriginalViewports;
            internal ProgramRetargetingPlan Plan;
            internal StageConversionResult Conversion;
            internal List<OriginalSpsSourceBuffer> Buffers;
            internal List<OriginalSpsSourceTexture> Textures;
            internal List<OriginalSpsSourceSampler> Samplers;
            internal List<int> Links = new List<int>();
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, false, false, false);

        internal static ShaderRewrite PatchWithOriginalViewport(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, true, false, false);

        internal static ShaderRewrite PatchWithOriginalVertexId(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, false, true, false);

        internal static ShaderRewrite PatchStoredConstantZero(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, false, false, true);

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context, bool originalViewport, bool originalVertexId, bool storedConstantZero)
        {
            RequireValid(context != null, "Original SPS source conversion requires a real unadmitted graph owner context");
            context.Validate(tree, version); // Includes the unchanged missing-source fallback/dependency gate.
            Require(!addTags, "Original SPS source conversion preserves authored pass routing tags");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            Require(!storedConstantZero || version == "2018.1.6f1", "Stored constant-zero source route requires the qualified original schema");
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer, "Player program/parameter serialization requires its separately qualified conversion route");
            int entrySize = schema.EntrySize;
            string keywordField = entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            Require(subs.Count > 0, "Original SPS source conversion needs executable subshaders");
            var layout = ShaderProgramLayout.Read(tree, entrySize, version);
            var original = layout.TargetPrograms; var envelopes = original.Select(UnityProgram.Parse).ToArray();
            for (int i = 0; i < envelopes.Length; i++)
            {
                RequireValid(LegacyUnlitRule.HasCompatibleEnvelope(schema, envelopes[i].Version), "Original SPS source envelope/schema mismatch");
                RequirePreserved(envelopes[i].Encode().SequenceEqual(original[i]), "Original SPS source envelope cannot round-trip");
            }
            var output = new List<byte[]>(original); var reports = new List<StageConversionReport>();
            var requirements = new List<ShaderRuntimeRequirement>(); var covered = new HashSet<int>(); int eyeReads = 0, rasterizerReads = 0, vertexIdReads = 0, emptyPasses = 0;
            requirements.Add(new ShaderRuntimeRequirement(context.IndependentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph",
                "OriginalSpsSource", "UNFULFILLED original native ownership, input producers, source draw delivery and lifetime. This last offline route preserves the entire original ABI and math; it supplies no host semantic mapping, generic native provider, fallback source, pass service or runtime admission."));
            for (int si = 0; si < subs.Count; si++)
            {
                var passes = Items(subs[si], "m_Passes");
                Require(passes.Count > 0, "Original SPS source subshader has no passes");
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
                        "Original SPS source route rejects UsePass or unknown pass types");
                    Require(!LegacyUnlitRule.HasProceduralInstancingVariant(pass), "Original SPS source route rejects procedural ownership");
                    foreach (var stage in entrySize == 8 ? new[] { "progGeometry", "progHull", "progDomain" } : new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        Require(!layout.TargetRecords(pass, stage).Any(), "Original SPS source route rejects stage " + stage);
                    if (storedConstantZero && new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                        .All(stage => Items(Field(pass, stage), "m_SubPrograms").Count == 0))
                    {
                        Require(names.Children.Count == 0 && Number(pass, "m_ProgramMask") == 6
                            && !Field(pass, "m_HasInstancingVariant").AsBool,
                            "Stored empty pass differs from the qualified no-program metadata");
                        emptyPasses++;
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalEmptyPass", Text(Field(pass, "m_State"), "m_Name"),
                            "UNFULFILLED original empty-pass support, subshader selection and execution semantics. Every stage record is absent; the entire pass is preserved verbatim, including depth/color state and program mask. No executable producer, discard, fixed-function behavior, no-op, skip or replacement is inferred. Qualify original-versus-target native selection and behavior before runtime admission.", si, pi)
                            { OriginalEmptyPass = new OriginalEmptyPassData(Number(pass, "m_ProgramMask"), OriginalDependencyPackageBuilder.Hash(pass.WriteToByteArray(false))) });
                        continue;
                    }
                    var variants = new List<Variant>();
                    foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    {
                        var array = Array(Field(Field(pass, stage.Item1), "m_SubPrograms"));
                        foreach (var record in array.Children.Where(layout.IsTarget))
                        {
                            var global = Items(record, keywordField).Select(Number).ToArray(); var local = entrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                            var all = global.Concat(local).Select(Name).ToArray();
                            Require(!all.Any(k => k == Compatibility || k.Contains("INSTANCING") || k.Contains("MULTIVIEW") || IsStereo(k) && k != Sps && k != Cubemap),
                                "Original SPS source route excludes existing SPI/multiview/instance selectors");
                            Require(!local.Select(Name).Any(IsStereo), "Original SPS source eye selector must be global");
                            int index = checked((int)Number(record, "m_BlobIndex"));
                            RequireValid(index >= 0 && index < envelopes.Length, "Invalid original SPS source program index"); covered.Add(index);
                            var v = new Variant { Record = record, Array = array, Stage = stage.Item2, Index = index, Global = global, Local = local, Stereo = global.Any(i => Name(i) == Sps) };
                            var envelope = envelopes[index];
                            RequireValid(envelope.ProgramType == Number(record, "m_GpuProgramType") && envelope.Keywords.SequenceEqual(global.Select(Name)) && envelope.LocalKeywords.SequenceEqual(local.Select(Name)), "Original SPS source metadata/envelope mismatch");
                            RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original SPS source native bindings changed");
                            Require(Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3, "Original SPS source hardware tier is unsupported");
                            v.Plan = Plan(v, Name, version, pass, properties, envelope.Dxbc);
                            if (storedConstantZero)
                            {
                                RequireConstantZeroProgram(envelope.Dxbc, v.Stage);
                                Require(v.Buffers.Count == 0 && v.Textures.Count == 0 && v.Samplers.Count == 0,
                                    "Stored constant-zero source route excludes native parameter/resource declarations");
                            }
                            if (!v.Stereo || storedConstantZero)
                                v.Conversion = originalVertexId ? D3D11ProgramRetargeter.ConvertWithOriginalVertexId(envelope.Dxbc, v.Plan) : D3D11ProgramRetargeter.Convert(envelope.Dxbc, v.Plan);
                            else if (originalVertexId)
                                v.Conversion = D3D11OriginalSpsSource.ConvertWithOriginalVertexId(envelope.Dxbc, v.Plan);
                            else
                                v.Conversion = originalViewport ? D3D11OriginalSpsSource.ConvertWithOriginalViewport(envelope.Dxbc, v.Plan) : D3D11OriginalSpsSource.Convert(envelope.Dxbc, v.Plan);
                            RequireProgram(v.Conversion.RejectionKind, "Original SPS source DXBC: " + string.Join("; ", v.Conversion.Diagnostics));
                            RequireValid(v.Conversion.Report.VersionToken == Version(v), "Original SPS source stage/model mismatch");
                            if (!v.Stereo) RequirePreserved(v.Conversion.Program.SequenceEqual(envelope.Dxbc), "Original SPS source MONO must remain byte-identical");
                            eyeReads += v.Conversion.Report.EyeReadCount;
                            vertexIdReads += v.Conversion.Report.OriginalInputs.Count(i => i.SystemValue == 6 && i.ConsumedMask != 0);
                            if (v.Stereo && v.Stage == 0 && v.Conversion.Report.OriginalInputs.Any(i => i.SystemValue == DxbcFormat.Position && (i.ConsumedMask & 3) != 0)) rasterizerReads++;
                            variants.Add(v);
                        }
                    }
                    var selectors = new List<IGrouping<string, Variant>>();
                    foreach (int stage in new[] { 1, 0 })
                    {
                        var cohort = variants.Where(v => v.Stage == stage).ToArray();
                        string Selector(Variant v) => Version(v) + ":" + Number(v.Record, "m_ShaderHardwareTier") + ":" + string.Join(",", v.Global.Where(i => Name(i) != Sps).OrderBy(i => i)) + "|" + string.Join(",", v.Local.OrderBy(i => i));
                        var mono = cohort.Where(v => !v.Stereo).GroupBy(Selector).ToArray(); var sps = cohort.Where(v => v.Stereo).GroupBy(Selector).ToArray();
                        Require(mono.Length > 0 && mono.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(sps.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal)), "Original SPS source requires paired MONO/SPS model/tier/features in each VS/PS stage");
                        foreach (var group in mono.Concat(sps))
                        {
                            var first = group.First();
                            if (group.Skip(1).Any())
                            {
                                var record = first.Record.WriteToByteArray(false);
                                Require(group.Skip(1).All(v => v.Record.WriteToByteArray(false).SequenceEqual(record)
                                    && original[v.Index].SequenceEqual(original[first.Index])),
                                    "Original SPS source duplicate selector has conflicting original metadata or envelope");
                            }
                            selectors.Add(group);
                        }
                    }
                    // Exact repeated records share qualification only; every authored occurrence is appended below.
                    var vertices = selectors.Select(g => g.First()).Where(v => v.Stage == 1).ToArray(); var fragments = selectors.Select(g => g.First()).Where(v => v.Stage == 0).ToArray();
                    var commonGlobal = new HashSet<long>(vertices.SelectMany(v => v.Global)); commonGlobal.IntersectWith(fragments.SelectMany(v => v.Global));
                    var commonLocal = new HashSet<long>(vertices.SelectMany(v => v.Local)); commonLocal.IntersectWith(fragments.SelectMany(v => v.Local));
                    string JoinSelector(Variant v) => (Version(v) & 0xffffu) + ":" + Number(v.Record, "m_ShaderHardwareTier") + ":" + string.Join(",", v.Global.Where(commonGlobal.Contains).OrderBy(i => i)) + "|" + string.Join(",", v.Local.Where(commonLocal.Contains).OrderBy(i => i));
                    foreach (var fragment in fragments)
                    foreach (var vertex in vertices.Where(v => JoinSelector(v) == JoinSelector(fragment)))
                    {
                        var link = originalVertexId
                            ? D3D11ProgramRetargeter.ValidateOriginalSourceVertexIdLink(envelopes[vertex.Index].Dxbc, vertex.Plan, envelopes[fragment.Index].Dxbc, fragment.Plan)
                            : D3D11ProgramRetargeter.ValidateOriginalSourceStaticLink(envelopes[vertex.Index].Dxbc, vertex.Plan, envelopes[fragment.Index].Dxbc, fragment.Plan);
                        RequireProgram(link.RejectionKind, "Original SPS source VS/PS link: " + string.Join("; ", link.Diagnostics));
                        vertex.Links.Add(fragment.Index); fragment.Links.Add(vertex.Index);
                    }
                    foreach (var group in selectors)
                    foreach (var repeated in group.Skip(1)) repeated.Links.AddRange(group.First().Links);
                    Require(variants.All(v => v.Links.Count > 0), "Original SPS source stage has no compatible original VS/PS producer or consumer");
                    if (originalViewport)
                    {
                        // A shared VS can feed several PS feature records. Route the complete linked
                        // SPS component if one consumer reads rasterizer x/y; unrelated passes stay unmodified.
                        var routed = OriginalSourceViewportRouting.Resolve(variants.Where(v => v.Stereo)
                            .Select(v => new OriginalSourceViewportRouting.Stage(v.Index, v.Conversion.Report, v.Links)));
                        foreach (var v in variants.Where(v => v.Stereo))
                        {
                            v.RoutesOriginalViewports = routed.Contains(v.Index);
                            if (v.RoutesOriginalViewports) continue;
                            v.Conversion = D3D11OriginalSpsSource.Convert(envelopes[v.Index].Dxbc, v.Plan);
                            RequireProgram(v.Conversion.RejectionKind, "Original SPS source without rasterizer x/y: " + string.Join("; ", v.Conversion.Diagnostics));
                        }
                    }
                    Require(map.Values.Contains(Sps), "Original SPS source pass has no SPS selector");
                    long spsIndex = map.Single(x => x.Value == Sps).Key; long next = checked(map.Keys.Max() + 1);
                    RequireLimit(next < int.MaxValue - 1, "Original SPS source name index overflow");
                    AppendPair(names, Spi, (int)next); long spiIndex = next++; AppendPair(names, Compatibility, (int)next); long markerIndex = next;
                    foreach (var v in variants)
                    {
                        RequireLimit(v.Global.Length + v.Local.Length < 256, "Original SPS source compatibility selector limit");
                        var record = v.Record.Clone(); var envelope = envelopes[v.Index].Clone();
                        envelope.Dxbc = v.Conversion.Program; envelope.Keywords = envelope.Keywords.Select(k => k == Sps ? Spi : k).Concat(new[] { Compatibility }).ToArray();
                        var keywords = Array(Field(record, keywordField));
                        foreach (var item in keywords.Children) if (Number(item) == spsIndex) SetNumber(item, spiIndex);
                        var marker = Array(Field(variants.First(x => x.Stereo).Record, keywordField)).Children.First().Clone(); SetNumber(marker, markerIndex);
                        ReplaceArray(keywords, keywords.Children.Concat(new[] { marker }).ToList()); SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (v.Stereo) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 11) | (v.Stage == 1 ? 1L << 21 : 0));
                        ReplaceArray(v.Array, v.Array.Children.Concat(new[] { record }).ToList()); output.Add(envelope.Encode());
                        v.Conversion.Report.AssociatePrograms(v.Index, envelopes[v.Index].Dxbc, v.Conversion.Program);
                        reports.Add(v.Conversion.Report);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsSourceData", "OriginalProgram" + v.Index,
                            "UNFULFILLED every original source buffer bit, native texture/view/sampler, producer and source-eye/draw association, including native fields outside the stereo group. Paired source draws must have identical whole native buffer bits, resource views and samplers, except the sole adapted singleton eye word; otherwise this shared SPI draw is unavailable. Preserve source camera/light/baking/shadow semantics, packed-screen coordinates and arithmetic; no source-to-host meaning or native delivery is inferred. Both SPI layer viewports require the original SPS per-eye pixel extent, sampling/derivative footprint and depth convention. "
                            + (!v.Stereo ? "Compatibility MONO retains its exact original rasterizer coordinates, source viewport and native draw contract. "
                                : v.RoutesOriginalViewports ? "Linked pixel SV_Position x/y remains unchanged and requires the separately routed exact original source viewport[eye]. "
                                : "This linked SPS stage component has no consumed pixel SV_Position x/y; ordinary layer routing retains the original per-eye pixel extent obligation. ")
                            + (originalVertexId ? "Consumed source SV_VertexID remains the genuine IA-generated UInt32 input. Require the exact original native topology, indexed/nonindexed mode, index and vertex buffers/format/count/start/base, original ID sequence and vertex-data association to repeat identically for both paired instances; do not infer, rebase, clamp or replace IDs. " : "")
                            + (storedConstantZero ? "The proved input-free literal-zero programs retain every original instruction; only generated SPI eye/layer plumbing is added. "
                                : "Only proved SPS Int32 eye reads adapt to paired SPI eye/layer. ")
                            + "Reject generic native providers, host URP defaults and runtime registration.", si, pi)
                            { OriginalSpsSource = new OriginalSpsSourceData(v.Index, v.Stage, v.Stereo, v.Buffers.AsReadOnly(), v.Textures.AsReadOnly(), v.Samplers.AsReadOnly(), v.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly(), routesOriginalSourceViewports: v.RoutesOriginalViewports, vertexId: originalVertexId && v.Stage == 1 ? v.Conversion.Report.OriginalInputs.Where(i => i.SystemValue == 6 && i.ConsumedMask != 0).Select(i => new OriginalSpsSourceVertexId(i.Register)).SingleOrDefault() : null) });
                    }
                    ReplaceArray(names, names.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
                    requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsPassDraw", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED exact original pass selection, multipass order, render state, target/depth/eye/viewport, draw conditions and native ownership. Retain noncamera shadow, Meta, baking and other authored semantics. Source SPS packed resources need their exact original addressing contract; no full-slice or host camera substitute is supplied.", si, pi));
                    if (variants.Any(v => v.Global.Any(i => Name(i) == Cubemap)))
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalCubemapDraw", Cubemap,
                            "UNFULFILLED original cubemap-face and source-eye selection, face/slice target delivery, camera position, half-stereo separation, matrices, resource views, viewport/depth convention and ordered pass scheduling. Every authored cubemap selector and camera calculation remains distinct and unchanged. A viewer-eye/layer proof supplies no cube target, face camera, capture producer or scheduling; do not substitute the current-view camera or ordinary noncubemap inputs. Compatibility rendering remains unavailable until the original cube draw and resource association are independently supplied.", si, pi));
                    if (variants.Any(v => v.RoutesOriginalViewports)) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSourceViewport", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED exact original viewport[eye] and source draw/eye association for every routed appended SPI stage pair in this pass. Each generated VS writes both SV_ViewportArrayIndex=eye and SV_RenderTargetArrayIndex=eye; the corresponding native viewport must retain the original source x/y origin, width/height, min/max depth, scissor and sample mapping, including packed placement. Retain original clip-position calculations, all pixel SV_Position operands, derivatives, resource addressing and depth convention. Supply matching source targets, bounds and rasterizer state; use OPTIONS3 and the same physical-instance parity for viewport and layer. No native viewport values, packed-origin inference, target producer, default provider or runtime admission is supplied.", si, pi));
                }
            }
            RequireValid(covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count)), "Unreferenced original SPS source programs");
            Require(storedConstantZero ? emptyPasses > 0 && original.Count > 0 : eyeReads > 0,
                storedConstantZero ? "Stored constant-zero source route requires a preserved empty pass and stored executable programs"
                    : "Original SPS source owner contains no genuine proved eye adaptation");
            Require(!originalVertexId || vertexIdReads > 0, "Original source VertexID route requires genuine consumed source IDs");
            Require(!originalViewport || rasterizerReads > 0, "Original source viewport route requires genuine SPS pixel x/y consumption");
            RequireLimit(output.Count <= UnityProgramTable.MaximumOutputProgramCount, "Original SPS source output exceeds program budget");
            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsSelection", Compatibility,
                "UNFULFILLED consumer-owned material selection and paired native dispatch. Compatibility MONO retains exact original code; compatibility SPI selects SPS-derived code with STEREO_INSTANCING_ON. Disable original SPS selectors for compatibility draws. Existing unmarked selectors remain intact. No automatic adapter admission is allowed."));
            layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output, Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count,
                new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), requirements.AsReadOnly()) };
        }

        private static void RequireConstantZeroProgram(byte[] dxbc, int stage)
        {
            var validation = D3D11ProgramValidator.Validate(dxbc);
            RequireProgram(validation.RejectionKind, "Stored constant-zero DXBC: " + string.Join("; ", validation.Diagnostics));
            var sections = DxbcFormat.ParseContainer(dxbc);
            Require(sections.Length == 3 && new[] { "ISGN", "OSGN", "SHDR" }.All(tag => sections.Any(s => s.Tag == tag)),
                "Stored constant-zero source requires the qualified SM4 signature/program container");
            var inputs = DxbcFormat.DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            var outputs = DxbcFormat.DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            Require(inputs.Length == 0 && outputs.Length == 1 && outputs[0].Register == 0 && outputs[0].Mask == 15
                && outputs[0].ComponentType == 3 && outputs[0].SemanticIndex == 0
                && outputs[0].SystemValue == (stage == 1 ? DxbcFormat.Position : 0)
                && outputs[0].Name.Equals(stage == 1 ? "SV_Position" : "SV_Target", StringComparison.OrdinalIgnoreCase),
                "Stored constant-zero source requires an input-free float4 position/target output");
            var instructions = DxbcFormat.DecodeShader(sections.Single(s => s.Tag == "SHDR").Data).Instructions;
            bool Output(DxbcFormat.Operand operand) => DxbcFormat.IsRegister(operand, DxbcFormat.Output, 0)
                && operand.Components == 15 && operand.Selection == 0 && (operand.Words[0] & 3) == 2 && operand.Modifier == 0;
            Require(instructions.Length == 3
                && instructions[0].Opcode == (stage == 1 ? DxbcFormat.DclOutputSiv : DxbcFormat.DclOutput)
                && instructions[0].Operands.Length == 1 && Output(instructions[0].Operands[0])
                && instructions[0].Suffix.SequenceEqual(stage == 1 ? new[] { DxbcFormat.Position } : new uint[0])
                && instructions[1].Words[0] == ((8u << 24) | DxbcFormat.Mov)
                && instructions[1].Operands.Length == 2 && Output(instructions[1].Operands[0])
                && instructions[1].Operands[1].Kind == DxbcFormat.Immediate32 && instructions[1].Operands[1].Modifier == 0
                && instructions[1].Operands[1].Literals.Length == 4 && instructions[1].Operands[1].Literals.All(value => value == 0)
                && instructions[2].Words.SequenceEqual(new[] { (1u << 24) | DxbcFormat.Ret }),
                "Stored constant-zero source requires exactly an output declaration, literal-zero MOV and RET");
        }

        private static ProgramRetargetingPlan Plan(Variant v, Func<long, string> name, string version, AssetTypeValueField pass,
            Dictionary<string, AssetTypeValueField> properties, byte[] dxbc)
        {
            var record = v.Record;
            Require(Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0, "Original SPS source route excludes structured/UAV resources");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count, "Original SPS source group/binding count mismatch");
            RuntimeNativeBufferPlan qualifiedControls = null;
            bool panoramicToggle = LegacyPanoramicToggleProfile.IsCandidate(record, name, version, v.Stage);
            if (!panoramicToggle && groups.SelectMany(g => Items(g, "m_VectorParams")).Any(f => Number(f, "m_Type") == 2))
                qualifiedControls = ReadMeasuredMetaControls(record, v.Stage, version, pass, name, dxbc);
            v.Buffers = new List<OriginalSpsSourceBuffer>(); var slots = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>();
            foreach (var group in groups)
            {
                string semantic = name(Number(group, "m_NameIndex")); var matches = bindings.Where(b => name(Number(b, "m_NameIndex")) == semantic).ToArray();
                RequireValid(matches.Length == 1, "Original SPS source group has ambiguous binding"); int register = checked((int)Number(matches[0], "m_Index"));
                foreach (var matrix in Items(group, "m_MatrixParams")) RequireValid(Number(matrix, "m_Type") == 0, "Invalid original SPS source matrix numeric type");
                RuntimeNativeBufferPlan raw;
                if (semantic == "$Globals" && panoramicToggle)
                    raw = LegacyPanoramicToggleProfile.Read(group, record, name, properties, dxbc);
                else if (semantic == "UnityMetaPass" && qualifiedControls != null)
                    raw = qualifiedControls;
                else raw = OriginalUnadmittedNativeBuffer.Read(group, name).Buffer;
                var eyeFields = raw.Members.Where(m => m.Parameter.Semantic == "unity_StereoEyeIndex").ToArray();
                if (v.Stereo && eyeFields.Length > 0)
                {
                    var eye = eyeFields[0].Parameter;
                    Require(v.Stereo && eyeFields.Length == 1 && raw.ByteSize == 16 && raw.Members.Count == 1
                        && eye.ByteOffset == 0 && eye.ComponentCount == 1 && eye.ArrayCount == 0 && eye.MatrixRows == 0 && eye.NumericType == UnityShaderNumericType.Int32,
                        "Original SPS source eye needs an exclusive singleton scalar Int32 group");
                    eyes.Add(new BufferScalarLocation(register, 0, 0));
                }
                slots.Add(new ConstantBufferSlot(register, raw.ByteSize / 16));
                v.Buffers.Add(new OriginalSpsSourceBuffer(register, raw, v.Stereo && eyeFields.Length > 0));
            }
            v.Textures = new List<OriginalSpsSourceTexture>(); var textures = new List<TextureSlot>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                int dimension = checked((int)Number(texture, "m_Dim"));
                Require(!ShaderSerializationSchema.MultisampledTexture(texture) && new[] { 2, 3, 4, 5 }.Contains(dimension), "Original SPS source texture dimension or multisampling unsupported");
                int register = checked((int)Number(texture, "m_Index")); int sampler = checked((int)Number(texture, "m_SamplerIndex"));
                textures.Add(dimension == 5 ? TextureSlot.ForOriginalTexture2DArray(register)
                    : new TextureSlot(register, dimension == 2 ? 3 : dimension == 3 ? 5 : 6));
                v.Textures.Add(new OriginalSpsSourceTexture(name(Number(texture, "m_NameIndex")), register, dimension, sampler));
            }
            v.Samplers = Items(record, "m_Samplers").Select(s => new OriginalSpsSourceSampler(checked((int)Number(s, "bindPoint")), Number(s, "sampler"))).ToList();
            var samplers = v.Textures.Select(t => t.SamplerRegister).Where(s => s >= 0).Concat(v.Samplers.Select(s => s.Register)).Distinct();
            return new ProgramRetargetingPlan(v.Stage, slots, textures, samplers, eyes, null, new StereoRowMapping[0], false, v.Stereo);
        }

        private static RuntimeNativeBufferPlan ReadMeasuredMetaControls(AssetTypeValueField record, int stage, string version,
            AssetTypeValueField pass, Func<long, string> name, byte[] dxbc)
        {
            // Whole-source preservation needs the measured control layout/use proof, not a lighting-family alias.
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(version == "2018.1.6f1" && LegacyMetaPassProfile.IsMeta(pass, version)
                || (version.StartsWith("2017.3.", StringComparison.Ordinal) || version == "2019.3.15f1")
                    && modes.Length == 1 && Text(modes[0], "second").Equals("Meta", StringComparison.OrdinalIgnoreCase),
                "Original SPS source Bool32 requires a qualified original 2017.3, 2018.1.6f1 or 2019.3.15f1 Meta pass");
            LegacyMetaPassProfile.ValidateControlBounds(record, name);
            long type = Number(record, "m_GpuProgramType");
            bool sm4 = type == (stage == 1 ? 15 : 17);
            bool sm5 = (version == "2018.1.6f1" || version.StartsWith("2017.3.", StringComparison.Ordinal)) && type == (stage == 1 ? 16 : 18);
            Require((sm4 || sm5) && Number(record, "m_ShaderHardwareTier") == 3,
                "Original SPS source Meta controls require the measured source model/tier");
            var groups = Items(record, "m_ConstantBuffers").Where(g => Items(g, "m_VectorParams").Any(f => Number(f, "m_Type") == 2)).ToArray();
            Require(groups.Length == 1 && name(Number(groups[0], "m_NameIndex")) == "UnityMetaPass",
                "Original SPS source Bool32 is limited to the measured Meta control group");
            var group = groups[0]; var fields = Items(group, "m_VectorParams");
            string semantic = stage == 1 ? "unity_MetaVertexControl" : "unity_MetaFragmentControl";
            int offset = stage == 1 ? 0 : 16;
            Require(Number(group, "m_Size") == 48 && fields.Count == 1 && Items(group, "m_MatrixParams").Count == 0
                && ShaderSerializationSchema.ConstantBufferStructures(group).Count == 0 && name(Number(fields[0], "m_NameIndex")) == semantic
                && Number(fields[0], "m_Index") == offset && Number(fields[0], "m_ArraySize") == 0
                && Number(fields[0], "m_Dim") == 4 && Number(fields[0], "m_Type") == 2,
                "Original SPS source Meta control layout differs from the measured original group");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
            RequireValid(bindings.Length == 1, "Missing or duplicate original SPS source Meta control binding");
            int slot = checked((int)Number(bindings[0], "m_Index"));
            var proof = sm5
                ? DxbcMetaControlProof.ValidateSourceModel(dxbc, stage, slot, stage == 1 ? 0 : 1, 0x50u)
                : DxbcMetaControlProof.Validate(dxbc, stage, slot, stage == 1 ? 0 : 1);
            RequireProgram(proof.RejectionKind, "Original SPS source Meta controls: " + string.Join("; ", proof.Diagnostics));
            return new RuntimeNativeBufferPlan("UnityMetaPass", 48,
                new[] { new RuntimeNativeBufferMember(new RuntimeBufferParameter(semantic, offset, 4, numericType: UnityShaderNumericType.Bool32), false,
                    "UNFULFILLED original " + version + " Meta Bool32 words, including unread z/w and all group padding. Reused measured source group and ordered direct MOVC xxxx/yyyy proof; zero is false and any set bit true. Preserve bits without normalization, numeric conversion or inferred baking defaults.") });
        }

        private static bool IsStereo(string k) => k.StartsWith("STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);
        private static uint Version(Variant v)
        {
            long type = Number(v.Record, "m_GpuProgramType"); bool sm4 = v.Stage == 1 && type == 15 || v.Stage == 0 && type == 17; bool sm5 = v.Stage == 1 && type == 16 || v.Stage == 0 && type == 18;
            Require(sm4 || sm5, "Original SPS source supports metadata-proved SM4/SM5 VS/PS only"); return (uint)v.Stage << 16 | (sm5 ? 0x50u : 0x40u);
        }
    }
}
