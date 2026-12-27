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
    internal static class OriginalProceduralSourceRule
    {
        private const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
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
            => PatchCore(tree, version, addTags, context, null);

        internal static ShaderRewrite PatchOwnPrograms(AssetTypeValueField tree, string version, bool addTags,
            OriginalAuthoredSubshaderSelectionRule.Context context)
            => PatchCore(tree, version, addTags, null, context);

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context, OriginalAuthoredSubshaderSelectionRule.Context ownPrograms)
        {
            RequireValid((context != null) != (ownPrograms != null), "Original procedural source conversion requires exactly one current owner context");
            if (ownPrograms != null) ownPrograms.Validate(tree, version);
            else context.Validate(tree, version);
            if (OriginalSpiSourceRule.HasStoredSpi(tree, version))
            {
                Require(ownPrograms == null, "Own procedural source conversion has no retained original-SPI dispatch qualification");
                return OriginalSpiSourceRule.PatchProcedural(tree, version, addTags, context);
            }
            OriginalProceduralSourceProfile.RequireOwner(tree, version); // Includes the unchanged missing-source fallback/dependency gate.
            Require(!addTags, "Original procedural source conversion preserves authored pass routing tags");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer, "Player program/parameter serialization requires its separately qualified conversion route");
            int entrySize = schema.EntrySize;
            string keywordField = entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            Require(subs.Count > 0, "Original procedural source conversion needs executable subshaders");
            var layout = ShaderProgramLayout.Read(tree, entrySize, version);
            var original = layout.TargetPrograms; var envelopes = original.Select(UnityProgram.Parse).ToArray();
            for (int i = 0; i < envelopes.Length; i++)
            {
                RequireValid(LegacyUnlitRule.HasCompatibleEnvelope(schema, envelopes[i].Version), "Original procedural source envelope/schema mismatch");
                RequirePreserved(envelopes[i].Encode().SequenceEqual(original[i]), "Original procedural source envelope cannot round-trip");
            }
            var output = new List<byte[]>(original); var reports = new List<StageConversionReport>();
            long addedOccurrences = subs.Sum(s => Items(s, "m_Passes").Where(p => Number(p, "m_Type") != 2)
                .Sum(p => (long)layout.TargetRecords(p, "progVertex").Count() + layout.TargetRecords(p, "progFragment").Count()));
            bool compact = original.Count + addedOccurrences > UnityProgramTable.MaximumOutputProgramCount;
            var sharedEnvelopes = compact ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
            var requirements = new List<ShaderRuntimeRequirement>(); var covered = new HashSet<int>(); int eyeReads = 0;
            requirements.Add(new ShaderRuntimeRequirement(context == null || context.IndependentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph",
                "OriginalProceduralSource", "UNFULFILLED original native ownership, input producers, source draw delivery and lifetime. This last offline route preserves the entire original ABI and math; it supplies no host semantic mapping, generic native provider, fallback source, pass service or runtime admission."));
            for (int si = 0; si < subs.Count; si++)
            {
                var passes = Items(subs[si], "m_Passes");
                Require(passes.Count > 0, "Original procedural source subshader has no passes");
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
                        "Original procedural source route rejects UsePass or unknown pass types");
                    if (OriginalProceduralSourceProfile.IsProgramless(pass))
                    {
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalProceduralProgramlessPass", Text(Field(pass, "m_State"), "m_Name"),
                            "UNFULFILLED original programless pass selection, order, render state, targets and scheduling. Preserve the entire stored pass byte-for-byte. No executable is recovered or synthesized, and empty stored programs do not establish a discard or no-op contract. No pass service or runtime admission is supplied.", si, pi)
                        { OriginalEmptyPass = ownPrograms == null ? null : OriginalStoredPassPrograms.Describe(pass) });
                        continue;
                    }
                    Require(Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Original procedural source requires retained procedural ownership");
                    foreach (var stage in entrySize == 8 ? new[] { "progGeometry", "progHull", "progDomain" } : new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        Require(!layout.TargetRecords(pass, stage).Any(), "Original procedural source route rejects stage " + stage);
                    var variants = new List<Variant>();
                    foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    {
                        var array = Array(Field(Field(pass, stage.Item1), "m_SubPrograms"));
                        foreach (var record in array.Children.Where(layout.IsTarget))
                        {
                            var global = Items(record, keywordField).Select(Number).ToArray(); var local = entrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                            var all = global.Concat(local).Select(Name).ToArray();
                            OriginalProceduralSourceProfile.RequireSelector(all, pass);
                            Require(!all.Any(k => k == Compatibility || k.Contains("INSTANCING") && k != "PROCEDURAL_INSTANCING_ON" || k.Contains("MULTIVIEW") || IsStereo(k) && k != Sps),
                                "Original procedural source route excludes existing SPI/multiview/instance selectors");
                            Require(!local.Select(Name).Any(IsStereo), "Original procedural source eye selector must be global");
                            int index = checked((int)Number(record, "m_BlobIndex"));
                            RequireValid(index >= 0 && index < envelopes.Length, "Invalid original SPS source program index"); covered.Add(index);
                            var v = new Variant { Record = record, Array = array, Stage = stage.Item2, Index = index, Global = global, Local = local, Stereo = global.Any(i => Name(i) == Sps) };
                            var envelope = envelopes[index];
                            RequireValid(envelope.ProgramType == Number(record, "m_GpuProgramType") && envelope.Keywords.SequenceEqual(global.Select(Name)) && envelope.LocalKeywords.SequenceEqual(local.Select(Name)), "Original procedural source metadata/envelope mismatch");
                            Require(Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3, "Original procedural source hardware tier is unsupported");
                            v.Plan = Plan(v, Name, version, pass, properties, envelope.Dxbc);
                            RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>(), v.Plan.ProceduralParticle).SequenceEqual(envelope.Bindings), "Original procedural source native bindings changed");

                            v.Conversion = v.Stereo ? D3D11OriginalProceduralSource.Convert(envelope.Dxbc, v.Plan, true) : D3D11ProgramRetargeter.Convert(envelope.Dxbc, v.Plan);
                            RequireProgram(v.Conversion.RejectionKind, "Original procedural source " + stage.Item1 + " program" + index + " DXBC: " + string.Join("; ", v.Conversion.Diagnostics));
                            RequireValid(v.Conversion.Report.VersionToken == Version(v), "Original procedural source stage/model mismatch");
                            if (!v.Stereo) RequirePreserved(v.Conversion.Program.SequenceEqual(envelope.Dxbc), "Original procedural source MONO must remain byte-identical");
                            eyeReads += v.Conversion.Report.EyeReadCount;
                            variants.Add(v);
                        }
                    }
                    var selectors = new List<IGrouping<string, Variant>>();
                    foreach (int stage in new[] { 1, 0 })
                    {
                        var cohort = variants.Where(v => v.Stage == stage).ToArray();
                        string Selector(Variant v) => Version(v) + ":" + Number(v.Record, "m_ShaderHardwareTier") + ":" + string.Join(",", v.Global.Where(i => Name(i) != Sps).OrderBy(i => i)) + "|" + string.Join(",", v.Local.OrderBy(i => i));
                        var mono = cohort.Where(v => !v.Stereo).GroupBy(Selector).ToArray(); var sps = cohort.Where(v => v.Stereo).GroupBy(Selector).ToArray();
                        Require(mono.Length > 0 && mono.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(sps.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal)), "Original procedural source requires paired MONO/SPS model/tier/features in each VS/PS stage");
                        foreach (var group in mono.Concat(sps))
                        {
                            var first = group.First();
                            if (group.Skip(1).Any())
                            {
                                var record = first.Record.WriteToByteArray(false);
                                Require(group.Skip(1).All(v => v.Record.WriteToByteArray(false).SequenceEqual(record)
                                    && original[v.Index].SequenceEqual(original[first.Index])),
                                    "Original procedural source duplicate selector has conflicting original metadata or envelope");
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
                        var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(envelopes[vertex.Index].Dxbc, vertex.Plan, envelopes[fragment.Index].Dxbc, fragment.Plan);
                        RequireProgram(link.RejectionKind, "Original procedural source VS/PS link: " + string.Join("; ", link.Diagnostics));
                        vertex.Links.Add(fragment.Index); fragment.Links.Add(vertex.Index);
                    }
                    foreach (var group in selectors)
                    foreach (var repeated in group.Skip(1)) repeated.Links.AddRange(group.First().Links);
                    Require(variants.All(v => v.Links.Count > 0), "Original procedural source stage has no compatible original VS/PS producer or consumer");
                    var routed = OriginalSourceViewportRouting.Resolve(variants.Where(v => v.Stereo)
                        .Select(v => new OriginalSourceViewportRouting.Stage(v.Index, v.Conversion.Report, v.Links)));
                    foreach (var v in variants.Where(v => v.Stereo))
                    {
                        v.RoutesOriginalViewports = routed.Contains(v.Index);
                        if (v.RoutesOriginalViewports) continue;
                        v.Conversion = D3D11OriginalProceduralSource.Convert(envelopes[v.Index].Dxbc, v.Plan, false);
                        RequireProgram(v.Conversion.RejectionKind, "Original procedural source without rasterizer x/y: " + string.Join("; ", v.Conversion.Diagnostics));
                    }
                    Require(map.Values.Contains(Sps), "Original procedural source pass has no SPS selector");
                    long spsIndex = map.Single(x => x.Value == Sps).Key; long next = checked(map.Keys.Max() + 1);
                    RequireLimit(next < int.MaxValue - 1, "Original procedural source name index overflow");
                    AppendPair(names, Spi, (int)next); long spiIndex = next++; AppendPair(names, Compatibility, (int)next); long markerIndex = next;
                    foreach (var v in variants)
                    {
                        RequireLimit(v.Global.Length + v.Local.Length < 256, "Original procedural source compatibility selector limit");
                        var record = v.Record.Clone(); var envelope = envelopes[v.Index].Clone();
                        envelope.Dxbc = v.Conversion.Program; envelope.Keywords = envelope.Keywords.Select(k => k == Sps ? Spi : k).Concat(new[] { Compatibility }).ToArray();
                        var keywords = Array(Field(record, keywordField));
                        foreach (var item in keywords.Children) if (Number(item) == spsIndex) SetNumber(item, spiIndex);
                        var marker = Array(Field(variants.First(x => x.Stereo).Record, keywordField)).Children.First().Clone(); SetNumber(marker, markerIndex);
                        ReplaceArray(keywords, keywords.Children.Concat(new[] { marker }).ToList());
                        if (v.Stereo) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 11) | (v.Stage == 1 ? 1L << 21 : 0));
                        byte[] encoded = envelope.Encode(); int programIndex = output.Count;
                        if (compact)
                        {
                            string hash = OriginalDependencyPackageBuilder.Hash(encoded);
                            if (sharedEnvelopes.TryGetValue(hash, out var existing))
                            {
                                RequirePreserved(output[existing].SequenceEqual(encoded), "Compatibility envelope hash collision");
                                programIndex = existing;
                            }
                            else { sharedEnvelopes.Add(hash, programIndex); output.Add(encoded); }
                        }
                        else output.Add(encoded);
                        SetNumber(Field(record, "m_BlobIndex"), programIndex);
                        var occurrence = compact ? new OriginalSpsSourceOccurrence(programIndex, v.Array.Children.Count,
                            OriginalDependencyPackageBuilder.Hash(record.WriteToByteArray(false))) : null;
                        ReplaceArray(v.Array, v.Array.Children.Concat(new[] { record }).ToList()); reports.Add(v.Conversion.Report);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsSourceData", "OriginalProgram" + v.Index,
                            "UNFULFILLED every original source buffer bit, native texture/view/sampler, producer and source-eye/draw association, including native fields outside the stereo group. Paired source draws must have identical whole native buffer bits, resource views and samplers, except the sole adapted singleton eye word; otherwise this shared SPI draw is unavailable. Preserve source camera/light/baking/shadow semantics, packed-screen coordinates and arithmetic; no source-to-host meaning or native delivery is inferred. "
                            + (!v.Stereo ? "Compatibility MONO retains its exact original rasterizer coordinates, source viewport and native draw contract. "
                                : v.RoutesOriginalViewports ? "Linked pixel SV_Position x/y remains unchanged and requires the separately routed exact original source viewport[eye]. "
                                : "This linked SPS stage component has no consumed pixel SV_Position x/y; ordinary layer routing retains the original per-eye pixel extent obligation. ")
                            + "Clip-position instructions and pixel Position operands remain unchanged. Only proved SPS Int32 eye reads adapt to paired SPI eye/layer. Reject generic native providers, host URP defaults and runtime registration.", si, pi)
                            { OriginalSpsSource = new OriginalSpsSourceData(v.Index, v.Stage, v.Stereo, v.Buffers.AsReadOnly(), v.Textures.AsReadOnly(), v.Samplers.AsReadOnly(), v.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly(), v.Plan.ProceduralParticle, v.RoutesOriginalViewports, compatibilityOccurrence: occurrence) });
                    }
                    ReplaceArray(names, names.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
                    if (variants.Any(v => v.RoutesOriginalViewports)) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalProceduralSourceViewportArray", "SV_ViewportArrayIndex",
                        "UNFULFILLED source viewport array and D3D11 OPTIONS3 VPAndRTArrayIndexFromAnyShaderFeedingRasterizer capability for routed SPI stage components. Each routed SPI vertex writes viewport E and layer E from the same proved UInt32 parity. Supply viewport[E] equal to the actual corresponding source draw viewport, including packed x/y origins, width/height, MinDepth/MaxDepth, depth/scissor/target association and draw order. No viewport transform, per-eye origin, host dimensions or scheduling is inferred. Exact original clip-position and PS Position operands plus that indexed viewport transform preserve original rasterizer coordinates; differing source footprints cannot use a shared substitute viewport.", si, pi));
                    requirements.Add(new ShaderRuntimeRequirement("OriginalProceduralParticleDraw", "unity_ParticleInstanceData",
                        "UNFULFILLED exact original structured SRV t0 identity, view, stride56, capacity, origin and every record bit: Float32 transform0..47, packed UInt32 RGBA48, Float32 animation52. Preserve source entry instance sequence, base Int32 bits, modulo-UInt32 IADD, native draw/count/order and OOB behavior. SPI requires actual physical entry IDs P=2*V+E and unchanged base addition after V=P>>1, E=P&1, with widened representability proof. No native producer, structured provider, host reconstruction or runtime admission is supplied.", si, pi));
                    requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpsPassDraw", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED exact original pass selection, multipass order, render state, target/depth/eye/viewport, draw conditions and native ownership. Retain noncamera shadow, Meta, baking and other authored semantics. Source SPS packed resources need their exact original addressing contract; no full-slice or host camera substitute is supplied.", si, pi));
                }
            }
            RequireValid(covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count)), "Unreferenced original SPS source programs");
            Require(eyeReads > 0, "Original procedural source owner contains no genuine proved eye adaptation");
            RequireLimit(output.Count <= UnityProgramTable.MaximumOutputProgramCount, "Original procedural source output exceeds program budget");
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
            bool procedural = v.Global.Concat(v.Local).Select(name).Contains("PROCEDURAL_INSTANCING_ON");
            var structured = Items(record, "m_BufferParams");
            Require(Items(record, "m_UAVParams").Count == 0 && structured.Count == (v.Stage == 1 && procedural ? 1 : 0)
                && (structured.Count == 0 || name(Number(structured[0], "m_NameIndex")) == "unity_ParticleInstanceData" && Number(structured[0], "m_Index") == 0),
                "Original procedural source structured metadata is unqualified");
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams" }) Require(Items(record, field).Count == 0, "Original procedural source loose fields are unqualified");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count, "Original procedural source group/binding count mismatch");
            v.Buffers = new List<OriginalSpsSourceBuffer>(); var slots = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>();
            foreach (var group in groups)
            {
                string semantic = name(Number(group, "m_NameIndex")); var matches = bindings.Where(b => name(Number(b, "m_NameIndex")) == semantic).ToArray();
                RequireValid(matches.Length == 1, "Original procedural source group has ambiguous binding"); int register = checked((int)Number(matches[0], "m_Index"));
                foreach (var matrix in Items(group, "m_MatrixParams")) RequireValid(Number(matrix, "m_Type") == 0, "Invalid original SPS source matrix numeric type");
                var measured = OriginalProceduralSourceProfile.Read(group, name, version);
                RuntimeNativeBufferPlan raw = measured.Buffer;
                var eyeFields = raw.Members.Where(m => m.Parameter.Semantic == "unity_StereoEyeIndex").ToArray();
                if (v.Stereo && eyeFields.Length > 0)
                {
                    var eye = eyeFields[0].Parameter;
                    Require(v.Stereo && eyeFields.Length == 1 && raw.ByteSize == 16 && raw.Members.Count == 1
                        && eye.ByteOffset == 0 && eye.ComponentCount == 1 && eye.ArrayCount == 0 && eye.MatrixRows == 0 && eye.NumericType == UnityShaderNumericType.Int32,
                        "Original procedural source eye needs an exclusive singleton scalar Int32 group");
                    eyes.Add(new BufferScalarLocation(register, 0, 0));
                }
                slots.Add(new ConstantBufferSlot(register, raw.ByteSize / 16, semantic == "UnityDrawCallInfo" ? measured.ReadableMasks : null));
                v.Buffers.Add(new OriginalSpsSourceBuffer(register, raw, v.Stereo && eyeFields.Length > 0));
            }
            v.Textures = new List<OriginalSpsSourceTexture>(); var textures = new List<TextureSlot>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                int dimension = checked((int)Number(texture, "m_Dim"));
                Require(!Field(texture, "m_MultiSampled").AsBool && new[] { 2, 3, 4, 5 }.Contains(dimension), "Original procedural source texture dimension or multisampling unsupported");
                int register = checked((int)Number(texture, "m_Index")); int sampler = checked((int)Number(texture, "m_SamplerIndex"));
                string semantic = name(Number(texture, "m_NameIndex"));
                Require(new[] { "_MainTex", "_EmissionMap", "_DitherMaskLOD", "_CameraDepthTexture", "_GrabTexture", "_ShadowMapTexture", "unity_ProbeVolumeSH", "unity_SpecCube0", "unity_SpecCube1" }.Contains(semantic)
                    && dimension == (semantic == "_DitherMaskLOD" || semantic == "unity_ProbeVolumeSH" ? 3 : semantic.StartsWith("unity_SpecCube", StringComparison.Ordinal) ? 4 : 2), "Original procedural source texture shape is unqualified");
                textures.Add(new TextureSlot(register, dimension == 2 ? 3 : dimension == 3 ? 5 : 6));
                v.Textures.Add(new OriginalSpsSourceTexture(name(Number(texture, "m_NameIndex")), register, dimension, sampler));
            }
            v.Samplers = Items(record, "m_Samplers").Select(s => new OriginalSpsSourceSampler(checked((int)Number(s, "bindPoint")), Number(s, "sampler"))).ToList();
            var samplers = v.Textures.Select(t => t.SamplerRegister).Where(s => s >= 0).Concat(v.Samplers.Select(s => s.Register)).Distinct();
            int? baseSlot = v.Buffers.Where(b => b.Layout.SourceBufferName == "UnityDrawCallInfo").Select(b => (int?)b.Register).SingleOrDefault();
            Require(baseSlot.HasValue == (v.Stage == 1 && procedural), "Original procedural source base group ownership is unqualified");
            bool shadow = OriginalProceduralSourceProfile.Mode(pass) == "SHADOWCASTER";
            bool frame = version != "2018.1.6f1" && v.Global.Concat(v.Local).Select(name).Any(k => k == "_ALPHABLEND_ON" || k == "_ALPHAPREMULTIPLY_ON");
            bool surface = properties.ContainsKey("_MetallicGlossMap");
            ProgramRetargetingPlan Create(bool animationFrame)
            {
                var particle = baseSlot.HasValue ? new OriginalProceduralParticleInstancingPlan(baseSlot.Value, shadow, animationFrame, v.Stereo, surface && !shadow, surface && !shadow) : null;
                return new ProgramRetargetingPlan(v.Stage, slots, textures, samplers, eyes, null, new StereoRowMapping[0], false, v.Stereo,
                    null, new SignedScalarInputRange[0], null, null, particle);
            }
            if (!baseSlot.HasValue || !shadow) return Create(frame);
            // AlphaBlend affects only the shadow structured-read contract. Prove its two existing
            // complete read sets against the compiled source; version and keyword labels cannot select it.
            var withoutFrame = Create(false); var withFrame = Create(true);
            var withoutProof = D3D11ProgramRetargeter.Convert(dxbc, withoutFrame);
            var withProof = D3D11ProgramRetargeter.Convert(dxbc, withFrame);
            if (!withoutProof.Success && !withProof.Success)
                RequireProgram(withoutProof.RejectionKind, "Original procedural shadow has no proved frame contract: "
                    + string.Join("; ", withoutProof.Diagnostics.Concat(withProof.Diagnostics)));
            Require(withoutProof.Success != withProof.Success, "Original procedural shadow has ambiguous compiled frame contracts");
            return withProof.Success ? withFrame : withoutFrame;
        }

        private static bool IsStereo(string k) => k.StartsWith("STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || k.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);
        private static uint Version(Variant v)
        {
            long type = Number(v.Record, "m_GpuProgramType"); bool sm4 = v.Stage == 1 && type == 15 || v.Stage == 0 && type == 17; bool sm5 = v.Stage == 1 && type == 16 || v.Stage == 0 && type == 18;
            Require(sm4 || sm5, "Original procedural source supports metadata-proved SM4/SM5 VS/PS only"); return (uint)v.Stage << 16 | (sm5 ? 0x50u : 0x40u);
        }
    }
}
