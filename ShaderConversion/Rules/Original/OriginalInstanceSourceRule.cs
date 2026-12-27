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
    internal static class OriginalInstanceSourceRule
    {
        private const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON", Cubemap = "STEREO_CUBEMAP_RENDER_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Variant
        {
            internal AssetTypeValueField Record, Array;
            internal int Stage, Index;
            internal long[] Global, Local;
            internal bool Stereo, RoutesOriginalViewports;
            internal ProgramRetargetingPlan Plan;
            internal StageConversionResult Conversion;
            internal List<OriginalSpsSourceBuffer> Buffers;
            internal List<OriginalInstanceSourceArray> Arrays;
            internal List<OriginalSpsSourceTexture> Textures;
            internal List<OriginalSpsSourceSampler> Samplers;
            internal List<int> Links = new List<int>();
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
        {
            bool originalViewport = true;
            RequireValid(context != null, "Original instance source conversion requires a real unadmitted graph owner context");
            context.Validate(tree, version); // Includes the unchanged missing-source fallback/dependency gate.
            Require(!addTags, "Original instance source conversion preserves authored pass routing tags");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer, "Player program/parameter serialization requires its separately qualified conversion route");
            Require(Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes"))
                .Any(p => Field(p, "m_HasInstancingVariant").AsBool && !LegacyUnlitRule.HasProceduralInstancingVariant(p)),
                "Original instance source requires ordinary instance ownership");
            int entrySize = schema.EntrySize;
            string keywordField = entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            Require(subs.Count > 0, "Original instance source conversion needs executable subshaders");
            var layout = ShaderProgramLayout.Read(tree, entrySize, version);
            var original = layout.TargetPrograms; var envelopes = original.Select(UnityProgram.Parse).ToArray();
            for (int i = 0; i < envelopes.Length; i++)
            {
                RequireValid(LegacyUnlitRule.HasCompatibleEnvelope(schema, envelopes[i].Version), "Original instance source envelope/schema mismatch");
                RequirePreserved(envelopes[i].Encode().SequenceEqual(original[i]), "Original instance source envelope cannot round-trip");
            }
            var output = new List<byte[]>(original); var reports = new List<StageConversionReport>();
            var requirements = new List<ShaderRuntimeRequirement>(); var covered = new HashSet<int>(); int eyeReads = 0, rasterizerReads = 0;
            requirements.Add(new ShaderRuntimeRequirement(context.IndependentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph",
                "OriginalInstanceSource", "UNFULFILLED original native ownership, input producers, source draw delivery and lifetime. This last offline route preserves the entire original ABI and math; it supplies no host semantic mapping, generic native provider, fallback source, pass service or runtime admission."));
            for (int si = 0; si < subs.Count; si++)
            {
                var passes = Items(subs[si], "m_Passes");
                Require(passes.Count > 0, "Original instance source subshader has no passes");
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
                        "Original instance source route rejects UsePass or unknown pass types");
                    Require(!LegacyUnlitRule.HasProceduralInstancingVariant(pass), "Original instance source route rejects procedural ownership");
                    foreach (var stage in entrySize == 8 ? new[] { "progGeometry", "progHull", "progDomain" } : new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        Require(!layout.TargetRecords(pass, stage).Any(), "Original instance source route rejects stage " + stage);
                    var variants = new List<Variant>();
                    foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    {
                        var array = Array(Field(Field(pass, stage.Item1), "m_SubPrograms"));
                        foreach (var record in array.Children.Where(layout.IsTarget))
                        {
                            var global = Items(record, keywordField).Select(Number).ToArray(); var local = entrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                            var all = global.Concat(local).Select(Name).ToArray();
                            Require(!all.Any(k => k == Compatibility || k.Contains("INSTANCING") && k != "INSTANCING_ON" || k.Contains("MULTIVIEW") || IsStereo(k) && k != Sps && k != Cubemap),
                                "Original instance source route excludes existing SPI/multiview/instance selectors");
                            Require(!local.Select(Name).Any(IsStereo), "Original instance source eye selector must be global");
                            int index = checked((int)Number(record, "m_BlobIndex"));
                            RequireValid(index >= 0 && index < envelopes.Length, "Invalid original SPS source program index"); covered.Add(index);
                            var v = new Variant { Record = record, Array = array, Stage = stage.Item2, Index = index, Global = global, Local = local, Stereo = global.Any(i => Name(i) == Sps) };
                            var envelope = envelopes[index];
                            RequireValid(envelope.ProgramType == Number(record, "m_GpuProgramType") && envelope.Keywords.SequenceEqual(global.Select(Name)) && envelope.LocalKeywords.SequenceEqual(local.Select(Name)), "Original instance source metadata/envelope mismatch");
                            RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original instance source native bindings changed");
                            Require(Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3, "Original instance source hardware tier is unsupported");
                            v.Plan = Plan(v, Name, version, pass, properties, envelope.Dxbc);
                            v.Conversion = v.Stereo
                                ? D3D11OriginalInstanceSource.Convert(envelope.Dxbc, v.Plan, originalViewport)
                                : D3D11ProgramRetargeter.Convert(envelope.Dxbc, v.Plan);
                            RequireProgram(v.Conversion.RejectionKind, "Original instance source DXBC: " + string.Join("; ", v.Conversion.Diagnostics));
                            RequireValid(v.Conversion.Report.VersionToken == Version(v), "Original instance source stage/model mismatch");
                            if (!v.Stereo) RequirePreserved(v.Conversion.Program.SequenceEqual(envelope.Dxbc), "Original instance source MONO must remain byte-identical");
                            eyeReads += v.Conversion.Report.EyeReadCount;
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
                        Require(mono.Length > 0 && mono.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(sps.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal)), "Original instance source requires paired MONO/SPS model/tier/features in each VS/PS stage");
                        foreach (var group in mono.Concat(sps))
                        {
                            var first = group.First();
                            if (group.Skip(1).Any())
                            {
                                var record = first.Record.WriteToByteArray(false);
                                Require(group.Skip(1).All(v => v.Record.WriteToByteArray(false).SequenceEqual(record)
                                    && original[v.Index].SequenceEqual(original[first.Index])),
                                    "Original instance source duplicate selector has conflicting original metadata or envelope");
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
                        var link = vertex.Plan.InstanceStage != null && fragment.Plan.InstanceStage == null
                            ? D3D11ProgramRetargeter.ValidateOriginalVertexInstanceStaticFragmentLink(envelopes[vertex.Index].Dxbc, vertex.Plan, envelopes[fragment.Index].Dxbc, fragment.Plan)
                            : vertex.Plan.InstanceStage != null || fragment.Plan.InstanceStage != null
                            ? D3D11ProgramRetargeter.ValidateOriginalInstanceLink(envelopes[vertex.Index].Dxbc, vertex.Plan, envelopes[fragment.Index].Dxbc, fragment.Plan)
                            : D3D11ProgramRetargeter.ValidateOriginalStaticLink(envelopes[vertex.Index].Dxbc, vertex.Plan, envelopes[fragment.Index].Dxbc, fragment.Plan);
                        RequireProgram(link.RejectionKind, "Original instance source VS/PS link: " + string.Join("; ", link.Diagnostics));
                        vertex.Links.Add(fragment.Index); fragment.Links.Add(vertex.Index);
                    }
                    foreach (var group in selectors)
                    foreach (var repeated in group.Skip(1)) repeated.Links.AddRange(group.First().Links);
                    Require(variants.All(v => v.Links.Count > 0), "Original instance source stage has no compatible original VS/PS producer or consumer");
                    // A viewport-array requirement follows actual rasterizer-coordinate reads,
                    // not ordinary instance ownership. Preserve it across every linked stage
                    // when one consumer reads x/y; unrelated components need only layer routing.
                    var routed = OriginalSourceViewportRouting.Resolve(variants.Where(v => v.Stereo)
                        .Select(v => new OriginalSourceViewportRouting.Stage(v.Index, v.Conversion.Report, v.Links)));
                    foreach (var v in variants.Where(v => v.Stereo))
                    {
                        v.RoutesOriginalViewports = routed.Contains(v.Index);
                        if (v.RoutesOriginalViewports) continue;
                        v.Conversion = D3D11OriginalInstanceSource.Convert(envelopes[v.Index].Dxbc, v.Plan);
                        RequireProgram(v.Conversion.RejectionKind, "Original instance source without rasterizer x/y: " + string.Join("; ", v.Conversion.Diagnostics));
                    }
                    Require(map.Values.Contains(Sps), "Original instance source pass has no SPS selector");
                    long spsIndex = map.Single(x => x.Value == Sps).Key; long next = checked(map.Keys.Max() + 1);
                    RequireLimit(next < int.MaxValue - 1, "Original instance source name index overflow");
                    AppendPair(names, Spi, (int)next); long spiIndex = next++; AppendPair(names, Compatibility, (int)next); long markerIndex = next;
                    foreach (var v in variants)
                    {
                        RequireLimit(v.Global.Length + v.Local.Length < 256, "Original instance source compatibility selector limit");
                        var record = v.Record.Clone(); var envelope = envelopes[v.Index].Clone();
                        envelope.Dxbc = v.Conversion.Program; envelope.Keywords = envelope.Keywords.Select(k => k == Sps ? Spi : k).Concat(new[] { Compatibility }).ToArray();
                        var keywords = Array(Field(record, keywordField));
                        foreach (var item in keywords.Children) if (Number(item) == spsIndex) SetNumber(item, spiIndex);
                        var marker = Array(Field(variants.First(x => x.Stereo).Record, keywordField)).Children.First().Clone(); SetNumber(marker, markerIndex);
                        ReplaceArray(keywords, keywords.Children.Concat(new[] { marker }).ToList()); SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (v.Stereo) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 11) | (v.Stage == 1 ? 1L << 21 : 0));
                        ReplaceArray(v.Array, v.Array.Children.Concat(new[] { record }).ToList()); output.Add(envelope.Encode()); reports.Add(v.Conversion.Report);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalInstanceSourceData", "OriginalProgram" + v.Index,
                            "UNFULFILLED every original source buffer bit, native texture/view/sampler, producer and source-eye/draw association, including native fields outside the stereo group. Paired source draws must have identical whole native buffer bits, resource views and samplers, except the sole adapted singleton eye word; otherwise this shared SPI draw is unavailable. Preserve source camera/light/baking/shadow semantics, packed-screen coordinates and arithmetic; no source-to-host meaning or native delivery is inferred. Both SPI layer viewports require the original SPS per-eye pixel extent, sampling/derivative footprint and depth convention. "
                            + (!v.Stereo ? "Compatibility MONO retains its exact original rasterizer coordinates, source viewport and native draw contract. "
                                : v.RoutesOriginalViewports ? "Linked pixel SV_Position x/y remains unchanged and requires the separately routed exact original source viewport[eye]. "
                                : "This linked SPS stage component has no consumed pixel SV_Position x/y; ordinary layer routing retains the original per-eye pixel extent obligation. ")
                            + "Only proved SPS Int32 eye reads adapt to paired SPI eye/layer; genuine original object V becomes logical P>>1 before unchanged Q=V+B, strides and addresses. Original flat fragment V remains logical and is never divided again. Exact native draw and array bounds remain unfulfilled typed obligations. Reject generic native providers, host URP defaults and runtime registration.", si, pi)
                            { OriginalInstanceSource = new OriginalInstanceSourceData(new OriginalSpsSourceData(v.Index, v.Stage, v.Stereo, v.Buffers.AsReadOnly(), v.Textures.AsReadOnly(), v.Samplers.AsReadOnly(), v.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly(), routesOriginalSourceViewports: v.RoutesOriginalViewports), v.Plan.InstanceStage, v.Arrays.AsReadOnly()) });
                    }
                    ReplaceArray(names, names.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
                    requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsPassDraw", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED exact original pass selection, multipass order, render state, target/depth/eye/viewport, draw conditions and native ownership. Retain noncamera shadow, Meta, baking and other authored semantics. Source SPS packed resources need their exact original addressing contract; no full-slice or host camera substitute is supplied.", si, pi));
                    if (variants.Any(v => v.RoutesOriginalViewports)) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSourceViewport", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED exact original viewport[eye] and source draw/eye association for every routed appended SPI stage pair in this pass. Each generated VS writes both SV_ViewportArrayIndex=eye and SV_RenderTargetArrayIndex=eye; the corresponding native viewport must retain the original source x/y origin, width/height, min/max depth, scissor and sample mapping, including packed placement. Retain original clip-position calculations, all pixel SV_Position operands, derivatives, resource addressing and depth convention. Supply matching source targets, bounds and rasterizer state; use OPTIONS3 and the same physical-instance parity for viewport and layer. No native viewport values, packed-origin inference, target producer, default provider or runtime admission is supplied.", si, pi));
                    if (variants.Any(v => v.Global.Select(Name).Contains(Cubemap))) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalStereoCubemap", Cubemap,
                        "UNFULFILLED original cubemap source draw, face/eye association, camera buffers, separation words, projection, targets and pass scheduling. The cubemap feature remains an unchanged member of the fully qualified MONO/SPS model/tier/stage selector pairs; it supplies no native provider. Both source eyes must retain identical complete unadapted groups, including any half-stereo-separation words. Differing per-eye words require a separately qualified route; no camera inference, separation adaptation, buffer packing or runtime admission is supplied.", si, pi));
                }
            }
            RequireValid(covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count)), "Unreferenced original SPS source programs");
            Require(eyeReads > 0, "Original instance source owner contains no genuine proved eye adaptation");

            RequireLimit(output.Count <= UnityProgramTable.MaximumOutputProgramCount, "Original instance source output exceeds program budget");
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
            Require(Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0, "Original instance source route excludes structured/UAV resources");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count, "Original instance source group/binding count mismatch");
            RuntimeNativeBufferPlan qualifiedControls = null;
            bool panoramicToggle = LegacyPanoramicToggleProfile.IsCandidate(record, name, version, v.Stage);
            if (!panoramicToggle && groups.SelectMany(g => Items(g, "m_VectorParams")).Any(f => Number(f, "m_Type") == 2))
                qualifiedControls = ReadMeasuredMetaControls(record, v.Stage, version, pass, name, dxbc);
            var instance = OriginalInstanceSourceProfile.ReadMetadataOrMeasured(record, v.Stage, v.Stereo, name, properties, dxbc);
            v.Arrays = instance.Arrays;
            v.Buffers = new List<OriginalSpsSourceBuffer>(); var slots = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>();
            foreach (var group in groups)
            {
                string semantic = name(Number(group, "m_NameIndex")); var matches = bindings.Where(b => name(Number(b, "m_NameIndex")) == semantic).ToArray();
                RequireValid(matches.Length == 1, "Original instance source group has ambiguous binding"); int register = checked((int)Number(matches[0], "m_Index"));
                var array = v.Arrays.SingleOrDefault(a => a.Register == register);
                if (array != null)
                {
                    slots.Add(new ConstantBufferSlot(register, array.Layout.ByteSize / 16, array.Layout.ReadableMasks));
                    continue;
                }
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
                        "Original instance source eye needs an exclusive singleton scalar Int32 group");
                    eyes.Add(new BufferScalarLocation(register, 0, 0));
                }
                slots.Add(new ConstantBufferSlot(register, raw.ByteSize / 16, instance.Plan?.BaseBufferRegister == register ? new[] { 1 } : null));
                v.Buffers.Add(new OriginalSpsSourceBuffer(register, raw, v.Stereo && eyeFields.Length > 0));
            }
            v.Textures = new List<OriginalSpsSourceTexture>(); var textures = new List<TextureSlot>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                int dimension = checked((int)Number(texture, "m_Dim"));
                Require(!Field(texture, "m_MultiSampled").AsBool && new[] { 2, 3, 4, 5 }.Contains(dimension), "Original instance source texture dimension or multisampling unsupported");
                int register = checked((int)Number(texture, "m_Index")); int sampler = checked((int)Number(texture, "m_SamplerIndex"));
                textures.Add(new TextureSlot(register, dimension == 2 ? 3 : dimension == 3 ? 5 : dimension == 4 ? 6 : 8));
                v.Textures.Add(new OriginalSpsSourceTexture(name(Number(texture, "m_NameIndex")), register, dimension, sampler));
            }
            v.Samplers = Items(record, "m_Samplers").Select(s => new OriginalSpsSourceSampler(checked((int)Number(s, "bindPoint")), Number(s, "sampler"))).ToList();
            var samplers = v.Textures.Select(t => t.SamplerRegister).Where(s => s >= 0).Concat(v.Samplers.Select(s => s.Register)).Distinct();
            return new ProgramRetargetingPlan(v.Stage, slots, textures, samplers, eyes, null, new StereoRowMapping[0], false, v.Stereo, null, new SignedScalarInputRange[0], null, instance.Plan);
        }

        private static RuntimeNativeBufferPlan ReadMeasuredMetaControls(AssetTypeValueField record, int stage, string version,
            AssetTypeValueField pass, Func<long, string> name, byte[] dxbc)
        {
            // Whole-source preservation needs the measured control layout/use proof, not a lighting-family alias.
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(modes.Length == 1 && Text(modes[0], "second").Equals("Meta", StringComparison.OrdinalIgnoreCase),
                "Original instance source Bool32 requires an exclusive original Meta pass role");
            LegacyMetaPassProfile.ValidateControlBounds(record, name);
            long type = Number(record, "m_GpuProgramType");
            bool sm4 = type == (stage == 1 ? 15 : 17);
            bool sm5 = type == (stage == 1 ? 16 : 18);
            Require((sm4 || sm5) && Number(record, "m_ShaderHardwareTier") == 3,
                "Original instance source Meta controls require the measured source model/tier");
            var groups = Items(record, "m_ConstantBuffers").Where(g => Items(g, "m_VectorParams").Any(f => Number(f, "m_Type") == 2)).ToArray();
            Require(groups.Length == 1 && name(Number(groups[0], "m_NameIndex")) == "UnityMetaPass",
                "Original instance source Bool32 is limited to the measured Meta control group");
            var group = groups[0]; var fields = Items(group, "m_VectorParams");
            string semantic = stage == 1 ? "unity_MetaVertexControl" : "unity_MetaFragmentControl";
            int offset = stage == 1 ? 0 : 16;
            Require(Number(group, "m_Size") == 48 && fields.Count == 1 && Items(group, "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0 && name(Number(fields[0], "m_NameIndex")) == semantic
                && Number(fields[0], "m_Index") == offset && Number(fields[0], "m_ArraySize") == 0
                && Number(fields[0], "m_Dim") == 4 && Number(fields[0], "m_Type") == 2,
                "Original instance source Meta control layout differs from the measured original group");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
            RequireValid(bindings.Length == 1, "Missing or duplicate original SPS source Meta control binding");
            int slot = checked((int)Number(bindings[0], "m_Index"));
            var proof = sm5
                ? DxbcMetaControlProof.ValidateSourceModel(dxbc, stage, slot, stage == 1 ? 0 : 1, 0x50u)
                : DxbcMetaControlProof.Validate(dxbc, stage, slot, stage == 1 ? 0 : 1);
            RequireProgram(proof.RejectionKind, "Original instance source Meta controls: " + string.Join("; ", proof.Diagnostics));
            return new RuntimeNativeBufferPlan("UnityMetaPass", 48,
                new[] { new RuntimeNativeBufferMember(new RuntimeBufferParameter(semantic, offset, 4, numericType: UnityShaderNumericType.Bool32), false,
                    "UNFULFILLED original " + version + " Meta Bool32 words, including unread z/w and all group padding. Reused measured source group and ordered direct MOVC xxxx/yyyy proof; zero is false and any set bit true. Preserve bits without normalization, numeric conversion or inferred baking defaults.") });
        }

        private static bool IsStereo(string k) => k.StartsWith("STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);
        private static uint Version(Variant v)
        {
            long type = Number(v.Record, "m_GpuProgramType"); bool sm4 = v.Stage == 1 && type == 15 || v.Stage == 0 && type == 17; bool sm5 = v.Stage == 1 && type == 16 || v.Stage == 0 && type == 18;
            Require(sm4 || sm5, "Original instance source supports metadata-proved SM4/SM5 VS/PS only"); return (uint)v.Stage << 16 | (sm5 ? 0x50u : 0x40u);
        }
    }
}
