using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalSpiSourceRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Sps = "UNITY_SINGLE_PASS_STEREO", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Variant : OriginalSpiSelector
        {
            internal AssetTypeValueField Record, Records;
            internal bool Stereo, Sps;
            internal OriginalSpiSourceLayout Layout;
            internal StageConversionResult Proof;
            internal D3D11OriginalSpiLayerParityRepair.Witness LayerRepair;
            internal Variant[] LayerRepairConsumers;
            internal D3D11OriginalTwoElementArrayBoundsRepair.Witness ArrayBoundsRepair;
            internal Variant[] ArrayBoundsCompanions;
            internal OriginalStaticFirstEyePlan StaticPair;
            internal bool CameraPositionAdapted;
            internal OriginalStaticFirstEyePlan CameraPositionPair;
            internal OriginalSpiCameraFieldPlan CameraPositionResourcePlan;
            internal Variant CameraPositionMono;
            internal Variant StaticMono;
            internal int[] UnobservedCarrierPartners;
            internal uint? ConstantCarrierValue;
            internal Variant[] ConstantCarrierCohort;
            internal OriginalSpiUniformClippedExitData UniformClippedExit;
            internal Variant[] UniformClipConsumers;
            internal List<int> Mono = new List<int>(), Links = new List<int>();
        }

        internal static bool HasStoredSpi(AssetTypeValueField tree, string version)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            if (schema.IsPlayer) return false;
            string keys = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var layout = ShaderProgramLayout.Read(tree, schema.EntrySize, version,
                allowEmpty: ShaderInputValidation.HasNoStoredStageRecords(tree, schema.EntrySize));
            foreach (var pass in Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(sub => Items(sub, "m_Passes")))
            {
                var names = ReadNames(pass);
                foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => layout.TargetRecords(pass, stage)))
                    foreach (var key in Items(record, keys))
                    {
                        RequireValid(names.TryGetValue(Number(key), out var name), "Missing original flat SPI keyword index");
                        if (name == Spi) return true;
                    }
            }
            return false;
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
        {
            if (context == null || !context.AllowOriginalSpiLayerParityRepair) return PatchCore(tree, version, addTags, context, false);
            var before = tree.Clone();
            try { return PatchCore(tree, version, addTags, context, false); }
            catch (UnsupportedShaderException) when (context != null && context.AllowOriginalSpiLayerParityRepair)
            {
                var restored = before.Clone(); tree.Children = restored.Children; tree.Value = restored.Value;
                return PatchCore(tree, version, addTags, context, false, true);
            }
        }

        internal static ShaderRewrite PatchProcedural(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, true);

        // A standalone capture has no graph authority. Only the owning primary
        // analysis can temporarily separate and then restore external declarations.
        internal static bool TryPatchStandaloneCapture(AssetTypeValueField tree, string version, out ShaderRewrite rewrite)
        {
            rewrite = null;
            var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count != 2 || Number(passes[0], "m_Type") != 2 || Text(passes[0], "m_TextureName").Length == 0
                || Number(passes[1], "m_Type") != 0 || Number(passes[1], "m_ProgramMask") != 6) return false;
            bool spi = false;
            foreach (var pair in Items(passes[1], "m_NameIndices"))
            {
                string keyword = Text(pair, "first");
                if (keyword == Sps) return false;
                if (keyword == Spi) spi = true;
            }
            if (!spi || ShaderDependencyRequirements.HasDeclarations(tree)) return false;

            // The names only select the rule. Prove the actual paired records
            // and preserve the caller's source if any stage rejects the clone.
            var candidate = tree.Clone();
            rewrite = PatchPrograms(candidate, version, independentOwner: true, allowProcedural: false,
                repairLayerParity: false, repairArrayBounds: false);
            tree.Children = candidate.Children;
            tree.Value = candidate.Value;
            return true;
        }

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context, bool allowProcedural, bool repairLayerParity = false)
        {
            Require(context != null && !addTags, "Original flat SPI requires a bound offline graph and unchanged tags");
            context.Validate(tree, version);
            return PatchPrograms(tree, version, context.IndependentOwner, allowProcedural, repairLayerParity,
                context.AllowOriginalSpiTwoElementArrayBoundsRepair);
        }

        // Shader-local executable proof. Dependency closures and draw admission remain external.
        internal static ShaderRewrite ProveLocalStereo(AssetTypeValueField tree, string version, StereoProgramRepairs repairs,
            Dictionary<int, byte[]> sharedViewportVertices, Dictionary<int, byte[]> cameraEyes)
            => PatchPrograms(tree, version, independentOwner: false, allowProcedural: false,
                repairLayerParity: (repairs & StereoProgramRepairs.LayerParity) != 0,
                repairArrayBounds: (repairs & StereoProgramRepairs.CameraArrayBounds) != 0,
                sharedViewportVertices: sharedViewportVertices, cameraEyes: cameraEyes);

        private static ShaderRewrite PatchPrograms(AssetTypeValueField tree, string version, bool independentOwner,
            bool allowProcedural, bool repairLayerParity, bool repairArrayBounds,
            Dictionary<int, byte[]> sharedViewportVertices = null, Dictionary<int, byte[]> cameraEyes = null)
        {
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer, "Original flat SPI requires non-player serialized records");
            var storage = ShaderProgramLayout.Read(tree, schema.EntrySize, version);
            var original = storage.TargetPrograms; var programs = original.Select(UnityProgram.Parse).ToArray();
            foreach (var program in programs)
            {
                RequireValid(schema.SupportsEnvelope(program.Version), "Original flat SPI envelope/schema mismatch");
                var validity = D3D11ProgramValidator.Validate(program.Dxbc);
                if (validity.RejectionKind == ProgramRejectionKind.InvalidData || validity.RejectionKind == ProgramRejectionKind.ResourceLimit)
                    RequireProgram(validity.RejectionKind, "Original flat SPI retained program: " + string.Join("; ", validity.Diagnostics));
            }
            RequirePreserved(programs.Select(program => program.Encode()).Zip(original, (a, b) => a.SequenceEqual(b)).All(same => same),
                "Original flat SPI envelopes cannot round-trip");
            var before = tree.Clone(); var output = new List<byte[]>(original);
            var reports = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            var covered = new HashSet<int>(); var form = Field(tree, "m_ParsedForm");
            Dictionary<string, AssetTypeValueField> instanceProperties = null;
            string keys = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var subshaders = Items(form, "m_SubShaders"); Require(subshaders.Count > 0, "Original flat SPI requires authored subshaders");
            for (int si = 0; si < subshaders.Count; si++)
            {
                var passes = Items(subshaders[si], "m_Passes"); Require(passes.Count > 0, "Original flat SPI subshader has no passes");
                for (int pi = 0; pi < passes.Count; pi++)
                {
                    var pass = passes[pi];
                    if (Number(pass, "m_Type") == 1)
                    {
                        RequireUsePass(pass, schema.EntrySize);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiUsePass", Text(pass, "m_UseName"),
                            "UNFULFILLED original UsePass target identity, named pass selection, dependency resolution, source state and ordered native scheduling. The complete programless reference entry is retained unchanged; no referenced pass is reconstructed, resolved or admitted for execution.", si, pi));
                        continue;
                    }
                    if (Number(pass, "m_Type") == 2)
                    {
                        LegacyCapturePassProfile.RequireCapture(pass, schema.EntrySize);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiCapture", Text(pass, "m_TextureName"),
                            "UNFULFILLED original ordered capture side effect, resource view and source eye/viewport association. The complete capture entry stays unchanged; no producer or scheduling is supplied.", si, pi));
                        continue;
                    }
                    Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                        && (allowProcedural || !LegacyUnlitRule.HasProceduralInstancingVariant(pass)), "Original flat SPI excludes UsePass, unknown or procedural pass ownership");
                    foreach (string stage in schema.EntrySize == 8 ? new[] { "progGeometry", "progHull", "progDomain" }
                        : new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        Require(!storage.TargetRecords(pass, stage).Any(), "Original flat SPI excludes stage " + stage);
                    var names = ReadNames(pass);
                    string Name(long index) { RequireValid(names.TryGetValue(index, out var value), "Missing original flat SPI source name"); return value; }
                    Require(!names.Values.Contains(Marker), "Already-converted original flat SPI name table");
                    if (!allowProcedural && OriginalSpiNativeFreeVaryingPairProfile.IsCandidate(pass, storage))
                    {
                        var nativeFree = OriginalSpiNativeFreeVaryingPairProfile.Qualify(pass, storage, programs, schema.EntrySize);
                        foreach (var entry in nativeFree) covered.Add(entry.Index);
                        var nativeFreeAdditions = nativeFree.Where(e => e.Stereo).ToArray();
                        RequireLimit(output.Count + nativeFreeAdditions.Length <= UnityProgramTable.MaximumOutputProgramCount,
                            "Native-free varying output exceeds program budget");
                        var descriptors = nativeFreeAdditions.Select(e => OriginalSpiNativeFreeVaryingPairProfile.Describe(pass, e, nativeFree)).ToArray();
                        long nativeFreeMarker = checked(names.Keys.DefaultIfEmpty(-1).Max() + 1);
                        RequireLimit(nativeFreeMarker <= ushort.MaxValue, "Native-free varying nativeFreeMarker exceeds native keyword storage");
                        AppendPair(Array(Field(pass, "m_NameIndices")), Marker, (int)nativeFreeMarker);
                        for (int n = 0; n < nativeFreeAdditions.Length; n++)
                        {
                            var entry = nativeFreeAdditions[n]; var envelope = entry.Program.Clone(); envelope.Dxbc = entry.Converted.Program;
                            envelope.Keywords = envelope.Keywords.Concat(new[] { Marker }).ToArray();
                            var record = OriginalSpiNativeFreeVaryingPairProfile.AppendRecord(entry.Record, schema.EntrySize, nativeFreeMarker, output.Count);
                            ReplaceArray(entry.Records, entry.Records.Children.Concat(new[] { record }).ToList());
                            entry.Converted.Report.AssociatePrograms(entry.Index, entry.Program.Dxbc, entry.Converted.Program);
                            output.Add(envelope.Encode()); reports.Add(entry.Converted.Report);
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiNativeFreeVaryingPair", "OriginalProgram" + entry.Index,
                                "UNFULFILLED complete original MONO/SPI VS/PS selector cohort and native pass/pipeline delivery. Both source bodies remain unchanged. Fresh compatibility physical P=2*V+E, layer E=P&1 and viewport E are generated delivery mechanics, not original physical/eye provenance. Preserve original ordinary attributes and VertexID/start/base/index interpretation, including identical original per-logical-instance IA values for both eye invocations. Preserve authored clip coordinates, corresponding viewport/scissor/depth, topology, targets, pass state/order/scheduling, complete even paired dispatch and OPTIONS3 capability. Native-free does not imply input independence or an inert pass. No input values, draw, viewport, provider or native admission are supplied.", si, pi)
                            { OriginalSpiSource = new OriginalSpiSourceData(entry.Index, OriginalSpiNativeFreeVaryingPairProfile.Layout(entry.Stage, true),
                                entry.Mono.Distinct().OrderBy(i => i).ToList().AsReadOnly(), entry.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly(),
                                null, null, null, null, null, null, descriptors[n]) });
                        }
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiPass", Text(Field(pass, "m_State"), "m_Name"),
                            "UNFULFILLED original pass selection, state, clip/rasterizer observations, targets, topology, multipass order and scheduling. All original records and state remain unchanged; no discard or inert behavior is inferred.", si, pi));
                        continue;
                    }
                    var variants = new List<Variant>();
                    foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    foreach (var record in storage.TargetRecords(pass, stage.Item1))
                    {
                        int index = checked((int)Number(record, "m_BlobIndex"));
                        RequireValid(index >= 0 && index < programs.Length, "Invalid original flat SPI program index"); covered.Add(index);
                        var global = Items(record, keys).Select(Number).ToArray();
                        var local = schema.EntrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                        RequireValid(global.Distinct().Count() == global.Length && local.Distinct().Count() == local.Length,
                            "Duplicate original flat SPI keyword index");
                        RequireLimit(global.Length + local.Length < 256, "Original flat SPI compatibility keyword limit");
                        var program = programs[index]; var g = global.Select(Name).ToArray(); var l = local.Select(Name).ToArray();
                        RequireValid(program.ProgramType == Number(record, "m_GpuProgramType") && program.Keywords.SequenceEqual(g)
                            && program.LocalKeywords.SequenceEqual(l), "Original flat SPI metadata/envelope mismatch");
                        bool procedural = g.Contains("PROCEDURAL_INSTANCING_ON");
                        if (!allowProcedural || g.Contains(Sps))
                            RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                                "Original flat SPI native bindings cannot round-trip");
                        Require(!l.Any(IsStereo) && !l.Contains("INSTANCING_ON") && !l.Contains("PROCEDURAL_INSTANCING_ON") && !g.Concat(l).Any(key => key == Marker
                            || key == "PROCEDURAL_INSTANCING_ON" && !allowProcedural || key == "DOTS_INSTANCING_ON" || IsStereo(key) && key != Spi && key != Sps),
                            "Original flat SPI excludes other stereo or object/procedural selectors");
                        bool instanced = g.Contains("INSTANCING_ON");
                        Require(!procedural || !instanced && LegacyUnlitRule.HasProceduralInstancingVariant(pass),
                            "Original flat SPI procedural selector lacks its exclusive retained pass capability");
                        Require(!instanced || Field(pass, "m_HasInstancingVariant").AsBool,
                            "Original flat SPI instance selector lacks ordinary pass capability");
                        RequireValid(!(g.Contains(Spi) && g.Contains(Sps)), "Conflicting original flat SPI stereo modes");
                        int tier = checked((int)Number(record, "m_ShaderHardwareTier"));
                        RequireValid(tier >= 0 && tier <= 3, "Invalid original flat SPI hardware tier");
                        var variant = new Variant { Record = record, Records = Array(Field(Field(pass, stage.Item1), "m_SubPrograms")),
                            Program = program, Index = index, Stage = stage.Item2, Tier = tier, Global = g, Local = l,
                            Stereo = g.Contains(Spi), Sps = g.Contains(Sps) };
                        if (!variant.Sps)
                        {
                            Require(program.ProgramType == (stage.Item2 == 1 ? 15 : 17) || program.ProgramType == (stage.Item2 == 1 ? 16 : 18),
                                "Original flat SPI requires original SM4/SM5 VS/PS source models");
                            if (allowProcedural)
                            {
                                if (instanceProperties == null)
                                    instanceProperties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
                                variant.Layout = OriginalProceduralSourceProfile.ReadSpi(record, Name, stage.Item2, variant.Stereo, instanceProperties, program.Dxbc);
                                OriginalProceduralSourceProfile.RequireSpiBindings(program, record, Name, variant.Layout);
                            }
                            else if (instanced)
                            {
                                if (instanceProperties == null)
                                    instanceProperties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
                                variant.Layout = OriginalSpiSourceLayout.ReadInstanced(record, Name, stage.Item2, variant.Stereo, instanceProperties, program.Dxbc);
                            }
                            else variant.Layout = OriginalSpiSourceLayout.Read(record, Name, stage.Item2, variant.Stereo);
                            variant.Proof = ProveOriginalViews(variant, layout => D3D11Original2021Source.Preserve(program.Dxbc, layout.Plan));
                            if (variant.Proof.Success)
                                RequirePreserved(variant.Proof.Program.SequenceEqual(program.Dxbc), "Original flat SPI proof changed source bytecode");
                            else if (!(repairLayerParity && variant.Stereo && variant.Stage == 1)
                                && !(variant.Stereo && (CanQualifyStaticInstanceSource(variant) || CanQualifyCameraPositionFragment(variant)))
                                && (variant.Stage != 1 || !allowProcedural && !instanced) && (!variant.Stereo || instanced || procedural))
                                RequireProgram(variant.Proof.RejectionKind, "Original flat SPI source program " + index + ": " + string.Join("; ", variant.Proof.Diagnostics));
                        }
                        variants.Add(variant);
                    }
                    Require(variants.Any(v => v.Stage == 1) && variants.Any(v => v.Stage == 0), "Original flat SPI pass lacks complete executable VS/PS records");
                    QualifyPairs(variants, Name, allowProcedural, repairLayerParity, repairArrayBounds);
                    var additions = variants.Where(v => v.Stereo).ToArray();
                    Require(additions.Length > 0, "Original flat SPI pass lacks actual paired SPI selectors");
                    RequireLimit(output.Count + additions.Length <= UnityProgramTable.MaximumOutputProgramCount, "Original flat SPI output exceeds program budget");
                    long marker = checked(names.Keys.DefaultIfEmpty(-1).Max() + 1);
                    RequireLimit(marker <= ushort.MaxValue, "Original flat SPI marker index exceeds native keyword storage");
                    AppendPair(Array(Field(pass, "m_NameIndices")), Marker, (int)marker);
                    foreach (var variant in additions)
                    {
                        if (sharedViewportVertices != null && variant.Stage == 1 && variant.StaticPair != null)
                            sharedViewportVertices.Add(output.Count, SharedViewportVertex(variant, additions));
                        if (cameraEyes != null && variant.ArrayBoundsRepair != null)
                        {
                            // Keep the original proof and its default bounded derivative intact.
                            // The caller can select this alternative only for the exact proved occurrence.
                            var alternate = D3D11OriginalTwoElementArrayBoundsRepair.TrySelectEye(variant.Program.Dxbc, variant.ArrayBoundsRepair);
                            if (alternate != null && variant.ArrayBoundsCompanions.Length > 0 &&
                                variant.ArrayBoundsCompanions.All(peer => D3D11Original2021Source.ValidateLink(
                                    peer.Program.Dxbc, peer.Layout.Plan, alternate, variant.Layout.Plan).Success))
                                cameraEyes.Add(output.Count, alternate);
                        }
                        var envelope = variant.Program.Clone(); envelope.Dxbc = variant.Proof.Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Marker }).ToArray();
                        var record = variant.Record.Clone(); SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (variant.StaticPair != null && variant.Stage == 1 && !record["m_ShaderRequirements"].IsDummy)
                            SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 21));
                        var indices = Array(Field(record, keys)); var template = indices.TemplateField.Children[1];
                        ReplaceArray(indices, indices.Children.Concat(new[] { new AssetTypeValueField { TemplateField = template,
                            Value = new AssetTypeValue(checked((ushort)marker)), Children = new List<AssetTypeValueField>() } }).ToList());
                        ReplaceArray(variant.Records, variant.Records.Children.Concat(new[] { record }).ToList());
                        variant.Proof.Report.AssociatePrograms(variant.Index, variant.Program.Dxbc, variant.Proof.Program);
                        output.Add(envelope.Encode()); reports.Add(variant.Proof.Report);
                        var pairedViews = variants.Where(v => !v.Stereo && !v.Sps && v.Stage == variant.Stage && v.Tier == variant.Tier
                            && variant.Mono.Contains(v.Index)
                            && v.Proof.Report.OriginalBufferViewReads?.Count > 0)
                            .GroupBy(v => v.Index).Select(g => new OriginalSpiPairedMonoBufferViews(g.Key,
                                g.First().Proof.Report.OriginalBufferViewReads)).OrderBy(v => v.OriginalProgramIndex).ToArray();
                        if (variant.Proof.Report.OriginalBufferViewReads?.Count > 0 || pairedViews.Length != 0)
                            requirements.Add(new ShaderRuntimeRequirement("OriginalConstantBufferViews", "OriginalProgram" + variant.Index,
                                "UNFULFILLED exact original constant-buffer resource/view identity, visible origin and extent including ranged bindings, binding/null state, every accessible bit including padding and storage beyond nominal metadata, producer timing, source draw/eye association and lifetime. Retain the reported SPI and paired MONO declaration/address words exactly; these establish no field bounds or native view sizes. No relocated, repacked, duplicated stereo or object/base bank can use this contract. A separately reported opaque stereo-buffer address retains its exact source behavior for every raw index; it proves no same-eye camera address or numeric domain. No view, value, default, provider or native admission is supplied.", si, pi));
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalShaderData", "OriginalFlatSpiProgram" + variant.Index,
                            (variant.ArrayBoundsRepair != null
                                ? "EXPLICITLY APPROVED bounded-camera derivative, not strict source equivalence: only raw0/1 select the original Float3[2] elements and all other raw selectors return zero. Original programs and all other instructions, parameters, geometry, Materials and resources remain retained. Current input ownership, complete paired source/draw/eye delivery and lifetime remain unfulfilled. No native admission is supplied."
                                : variant.LayerRepair != null
                                ? "EXPLICITLY APPROVED active layer-routing repair: the separate SPI vertex derivative changes only its sole literal-zero layer MOV to genuine physical P&1. This is not strict authored-SPI equivalence. Preserve original source/target native layer capability, physical draw/index/instance interpretation, all native bindings/resources/viewport/pass state and producer lifetime. No native provider or runtime admission is supplied."
                                : variant.UniformClippedExit != null
                                ? "UNFULFILLED original native buffers, complete source selection, paired draw/eye delivery and lifetime. The original uniformly clipped exit retains its literal routing bits; genuine carrier/layer origins are qualified at rasterizing exits only. Preserve source and target D3D11 positive-W clipping and final VS-to-rasterizer delivery. No native clipping, pipeline, values or admission are supplied."
                                : variant.ConstantCarrierValue.HasValue
                                ? "UNFULFILLED original native source buffers, views, producer timing and lifetime plus complete source selector/draw/eye delivery. The separately proved scalar UInt32 carrier remains its exact literal bits, not a genuine instance ID. Indexed fragment source arithmetic selects base B; genuine vertex geometry separately retains its original B+V bounds and actual P parity/layer. No values, native producers or admission are supplied."
                                : variant.CameraPositionAdapted
                                ? "UNFULFILLED exact original SPI selection, full native buffers including padding, resource views/samplers and producer lifetime. The separately proved camera derivative reads explicitly associated canonical paired camera fields at the actual source eye, from physical P parity or its proved rasterizer-layer input; every original float/control/resource operation and other eye/object use stays unchanged. Preserve the complete linked original vertex cohort, its physical carrier/layer delivery, paired dispatch/first-instance and source eye/viewport/depth. No native admission is supplied."
                                : variant.StaticPair == null
                                ? "UNFULFILLED exact original flat-record SPI selection, all native buffer words including padding, resource views/samplers, producers and lifetime. Original physical instance parity, proved matrix/layer addressing and every source instruction stay unchanged. Any reported opaque stereo-buffer read retains the exact original native view/address semantics, without claiming a same-eye camera address or bounded index. Supply the original paired dispatch/first-instance, source eye/viewport/depth and pass scheduling; no host alias, generated resource, native registration or controlled reader admission is supplied."
                                : "UNFULFILLED exact original flat-record SPI selection, all native buffer words including padding, resource views/samplers, producers and lifetime. Already qualified SPI retains its original instructions and physical instance mechanics. A separately described static first-eye pair preserves both originals and corrects only the derivative parity, paired reads, layer and viewport. Supply the original paired dispatch/first-instance, source eye/viewport/depth and pass scheduling; no host alias, generated resource, native registration or controlled reader admission is supplied."), si, pi)
                        { OriginalSpiSource = new OriginalSpiSourceData(variant.Index, variant.Layout,
                            variant.Mono.Distinct().OrderBy(i => i).ToList().AsReadOnly(), variant.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly(),
                            variant.StaticPair == null ? null : new OriginalSpiStaticFirstEyeData(variant.StaticMono.Index, variant.StaticPair,
                                variant.StaticMono.Layout.Buffers, Hash(variant.StaticMono.Record.WriteToByteArray(false)), Hash(variant.Record.WriteToByteArray(false)),
                                Hash(variant.StaticMono.Program.Encode()), Hash(variant.Program.Encode()), Hash(variant.StaticMono.Program.Dxbc), Hash(variant.Program.Dxbc), Hash(variant.Proof.Program)),
                            variant.CameraPositionAdapted ? variant.CameraPositionResourcePlan == null
                                ? new OriginalSpiCameraPositionData(variant.CameraPositionMono.Index, variant.CameraPositionPair,
                                    variant.CameraPositionMono.Layout.Buffers, Hash(variant.CameraPositionMono.Record.WriteToByteArray(false)), Hash(variant.Record.WriteToByteArray(false)),
                                    Hash(variant.CameraPositionMono.Program.Encode()), Hash(variant.Program.Encode()), Hash(variant.CameraPositionMono.Program.Dxbc),
                                    Hash(variant.Program.Dxbc), Hash(variant.Proof.Program))
                                : new OriginalSpiCameraPositionData(variant.CameraPositionMono.Index, variant.CameraPositionResourcePlan,
                                    variant.CameraPositionMono.Layout.Buffers, Hash(variant.CameraPositionMono.Record.WriteToByteArray(false)), Hash(variant.Record.WriteToByteArray(false)),
                                    Hash(variant.CameraPositionMono.Program.Encode()), Hash(variant.Program.Encode()), Hash(variant.CameraPositionMono.Program.Dxbc),
                                    Hash(variant.Program.Dxbc), Hash(variant.Proof.Program)) : null,
                            variant.Proof.Report.OriginalBufferViewReads, pairedViews, ConstantCarrierData(variant, variants), variant.UniformClippedExit, null,
                            variant.LayerRepair == null ? null : new OriginalSpiLayerParityRepairData(variant.LayerRepair,
                                Hash(Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[si], "m_Passes")[pi].WriteToByteArray(false)),
                                Hash(variant.Record.WriteToByteArray(false)), Hash(variant.Program.Encode()), Hash(variant.Program.Dxbc), Hash(variant.Proof.Program),
                                variant.LayerRepairConsumers.Select(p => new OriginalSpiLayerParityConsumer(p.Index, Hash(p.Record.WriteToByteArray(false)),
                                    Hash(p.Program.Encode()), Hash(p.Program.Dxbc)))),
                            variant.ArrayBoundsRepair == null ? null : new OriginalSpiTwoElementArrayBoundsRepairData(variant.ArrayBoundsRepair,
                                Hash(Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[si], "m_Passes")[pi].WriteToByteArray(false)),
                                Hash(variant.Record.WriteToByteArray(false)), Hash(variant.Program.Encode()),
                                variant.ArrayBoundsCompanions.Select(peer => new OriginalSpiArrayBoundsCompanion(peer.Index,
                                    Hash(peer.Record.WriteToByteArray(false)), Hash(peer.Program.Encode()), Hash(peer.Program.Dxbc))))) });
                        if (variant.ArrayBoundsRepair != null)
                            requirements.Add(new ShaderRuntimeRequirement(OriginalSpiTwoElementArrayBoundsRepairData.Kind, "OriginalProgram" + variant.Index,
                                "EXPLICITLY APPROVED bounded Float3[2] camera lookup: raw0/1 retain original element bits; all other raw selectors return zero, including negative-NaN wrap reads into hidden rows. Not strict source equivalence. Original programs, every other instruction, native parameters/resources, geometry and Material remain retained. Current camera inputs, complete original source/draw/eye ownership, physical GPU delivery and lifetime remain unfulfilled; no runtime admission is supplied.", si, pi));
                        if (variant.LayerRepair != null)
                            requirements.Add(new ShaderRuntimeRequirement(OriginalSpiLayerParityRepairData.Kind, "OriginalProgram" + variant.Index,
                                "EXPLICITLY APPROVED layer0-to-physical-parity repair; not strict source equivalence. UNFULFILLED genuine source/target layer capability, exact original physical/index/instance draw interpretation, original native bindings/resources, viewport/state/targets, complete unchanged fragment selection, producer timing and lifetime. No native provider or runtime admission is supplied.", si, pi));
                        if (variant.CameraPositionAdapted)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiCameraPositionCompanions", "CompleteOriginalVertexCohort",
                                "UNFULFILLED exact original vertex selection for every compatible identity in LinkedOriginalProgramIndices. Every peer independently proves the actually consumed physical P carrier or rasterizer-layer delivery and the corrected fragment link. Preserve this complete model/tier/feature cohort and its native paired dispatch, source eye/layer/view/depth and resource lifetime; no assumed carrier range, object-index substitution, resource provider or runtime admission is supplied.", si, pi));
                        if (variant.Global.Contains("INSTANCING_ON"))
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalShaderData", "OriginalFlatSpiInstances" + variant.Index,
                                variant.ConstantCarrierValue.HasValue
                                    ? "UNFULFILLED complete original native arrays, all original member offsets/strides, views/extents and padding bits. The explicitly bound flat carrier retains literal UInt32 bits and transfers no genuine instance ID. Fragments prove unchanged array element B with Int32 B in{0,1}; genuine vertex geometry separately retains B+V bounds and P=2*V+E paired delivery. Metadata count2 supplies no producer or native API capacity; preserve source selectors, pass/eye/draw association and lifetime. No native admission is supplied."
                                    : variant.Layout.InstanceStage == null && variant.Layout.InstanceArrays.Count > 0 && variant.Layout.InstanceArrays.All(array => array.Layout.UsesStaticIndices)
                                    ? "UNFULFILLED exact typed original array groups, member semantics/offsets, full two-element extents/padding bits, resource producers and lifetime. Retain the proved fixed source rows and actually unconsumed optional instance carrier. No base field, dynamic instance index, metadata-derived native count/capacity, new draw relation or runtime admission is inferred. Preserve original selector, source eye/view and native draw delivery."
                                    : "UNFULFILLED exact original ordinary-instance structures, member semantics/offsets, two-element strides and full group/padding bits, alongside the flat groups in the SPI source requirement. Preserve original scalar Int32 base B and physical P=2*V+E, complete even SPI entry pairs, widened B+V bounds and same-eye original resource delivery. Original metadata count2 supplies no native capacity or API first-instance relation. The original MONO/SPS/instance selectors and records remain unmarked and unchanged; no array, buffer value, native draw, producer or runtime admission is supplied.", si, pi)
                            { OriginalInstanceSource = new OriginalInstanceSourceData(
                                new OriginalSpsSourceData(variant.Index, variant.Stage, true, variant.Layout.Buffers, variant.Layout.Textures,
                                    variant.Layout.Samplers, variant.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly()),
                                variant.Layout.InstanceStage, variant.Layout.InstanceArrays) });
                        if (variant.Layout.Plan.StructuredBufferRegister.HasValue)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiProceduralSource", "OriginalStructuredBuffer" + variant.Layout.Plan.StructuredBufferRegister.Value,
                                "UNFULFILLED exact original readonly structured SRV identity/register, native view, compiled stride " + variant.Layout.Plan.StructuredBufferByteStride
                                + ", capacity, lifetime and every original record bit. Preserve source physical P=2*V+E, logical V=P>>1, unchanged scalar Int32 base bits, modulo-UInt32 IADD and all original load offsets/OOB behavior. The retained base buffer, source-entry first/count units, complete paired eyes and native draw/delivery relation require independent proof; no particle producer, generic resource provider or runtime admission is supplied.", si, pi));
                        if (variant.ConstantCarrierValue.HasValue)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiConstantCarrier", "OriginalProgram" + variant.Index,
                                "UNFULFILLED exact original producer/consumer selection, record identities, literal UInt32 bits, complete flat interpolation and native delivery. The carrier is a literal, not a genuine logical or physical instance ID. Indexed fragments retain source base B and original shift/add/multiply operations; geometry separately retains B+V and its genuine input. Preserve full native views, offsets/extents, padding bits, producer timing, eye/draw/pass association and lifetime. No buffer, bounds value, provider or runtime admission is supplied.", si, pi));
                        if (variant.UniformClippedExit != null)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiUniformClippedExit", "OriginalProgram" + variant.Index,
                                "UNFULFILLED original and target D3D11 strict positive homogeneous W clipping, final VS-to-rasterizer delivery without intervening geometry/tessellation, complete source/final fragment selection, and identical guard binding/bits throughout every invocation of each original draw. Only the witnessed uniformly clipped arm retains non-genuine routing bits; source carrier/layer origins are proved at rasterizing exits only. Preserve all original output observations, native values, topology, resources, producer timing and lifetime. No clipping state, pipeline, provider or native admission is supplied.", si, pi));
                        if (variant.UnobservedCarrierPartners != null)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiUnobservedCarrier", "CompleteOriginalFragmentCohort",
                                "UNFULFILLED exact companion program selection: the original flat instance-carrier lane is unobserved only by every compatible original fragment identified by LinkedOriginalProgramIndices. Preserve this complete model/tier/keyword cohort and its proved executable lane reads; no other fragment, variant, packed layer-lane waiver or native admission is supplied.", si, pi));
                        if (variant.StaticPair != null && variant.Stage == 0)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiStaticFirstEyeCompanions", "CompleteGeneratedStageCohort",
                                "UNFULFILLED exact generated companion selection for every feature/tier-compatible source index in LinkedOriginalProgramIndices. The corrected fragment consumes the source eye from its fully proved SPI vertex companion, then reads each explicitly associated retained paired field at that eye. Select the corresponding marked derivatives together; an uncorrected fixed-first-eye source is not a valid replacement companion. Both original source programs/metadata remain unchanged. No resource values, source-eye convention, native provider or runtime admission is supplied.", si, pi));
                        if (variant.StaticPair != null)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiStaticFirstEye", "PairedNativeFields",
                                "UNFULFILLED paired source draw delivery, physical P=2*V+E, OPTIONS3 layer/viewport writes and exact original source viewport[E] origin, extent, scissor and depth transform. The vertex derivative supplies E=P&1; its fragment companion consumes that flat rasterizer layer. Each corrected stage reads its retained paired native fields at the proved E address; both source programs/metadata remain unchanged. Supply all original buffer bits, non-eye paired input equality, resource producers, selection and scheduling. No source value, host alias, registration or draw admission is supplied.", si, pi));
                    }
                    requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalSpiPass", Text(Field(pass, "m_State"), "m_Name"),
                        "UNFULFILLED original subshader/pass selection, lighting/shadow semantics, render state, targets, multipass order and scheduling. All source MONO/SPS and other-backend records remain unmarked and unchanged.", si, pi));
                }
            }
            RequireValid(covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count)), "Unreferenced original flat SPI source programs");
            requirements.Add(new ShaderRuntimeRequirement(independentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph",
                "OriginalFlatSpiOwner", "The original graph owner, dependency roots, native program selection and draw delivery remain unadmitted."));
            requirements.Add(new ShaderRuntimeRequirement("MaterialKeyword", Marker,
                "SPI-only compatibility selector. Enable only on consumer-owned material copies after all source/native requirements are independently fulfilled; no compatibility MONO/SPS alias is supplied."));
            storage.Write(output);
            VerifyOriginalRecords(before, tree);
            var report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count,
                new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), runtimeRequirements: requirements.AsReadOnly());
            OriginalSpiSourcePreservation.Verify(before, tree, report, version);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output, Report = report };
        }

        private static OriginalSpiConstantCarrierData ConstantCarrierData(Variant source, List<Variant> variants)
        {
            if (!source.ConstantCarrierValue.HasValue) return null;
            var cohort = source.ConstantCarrierCohort;
            var mono = cohort.SelectMany(v => v.Mono).Distinct().SelectMany(index => variants.Where(v => !v.Stereo && v.Index == index)).ToArray();
            Require(mono.All(v => v.ConstantCarrierValue == source.ConstantCarrierValue), "Constant carrier paired MONO proof is missing or differs");
            return new OriginalSpiConstantCarrierData(source.ConstantCarrierValue.Value, source.Stage,
                cohort.Any(v => v.Stage == 0 && v.Layout.Plan.BaseBuffer.HasValue), cohort.Concat(mono).Select(v => new OriginalConstantCarrierProgram(v.Index, v.Stage, v.Stereo,
                    Hash(v.Record.WriteToByteArray(false)), Hash(v.Program.Dxbc), Hash(v.Proof.Program)))
                    .OrderBy(v => v.OriginalProgramIndex).ThenBy(v => v.RecordSha256, StringComparer.Ordinal));
        }

        private static StageConversionResult ProveOriginalViews(Variant variant, Func<OriginalSpiSourceLayout, StageConversionResult> prove)
        {
            var strictLayout = variant.Layout;
            var layout = strictLayout.WithOriginalViews(true);
            if (!layout.Plan.Buffers.Any(b => b.PreserveOriginalView)) return prove(strictLayout);
            var preserved = prove(layout);
            if (!preserved.Success) return prove(strictLayout);
            if (preserved.Report.OriginalBufferViewReads?.Count > 0) variant.Layout = layout;
            return preserved;
        }

        // Use the same stage-local feature and tier links as QualifyPairs. A vertex
        // shared by fragment variants must have a single result for all of them.
        private static byte[] SharedViewportVertex(Variant vertex, Variant[] stereo)
        {
            byte[] common = null;
            foreach (var pixel in stereo)
            {
                if (pixel.Stage != 0 || pixel.LinkKey != vertex.LinkKey) continue;
                RequirePreserved(vertex.Links.Contains(pixel.Index), "Unproved shared viewport consumer");
                StageConversionResult result;
                if (pixel.StaticPair != null)
                    result = D3D11OriginalStaticFirstEyeSource.CreateSharedViewportZero(
                        vertex.StaticMono.Program.Dxbc, vertex.Program.Dxbc, vertex.StaticPair, vertex.Proof.Program,
                        pixel.StaticMono.Program.Dxbc, pixel.Program.Dxbc, pixel.StaticPair, pixel.Proof.Program);
                else
                {
                    Require(pixel.Program.Dxbc.SequenceEqual(pixel.Proof.Program),
                        "Shared viewport requires a preserved or paired fragment");
                    result = D3D11OriginalStaticFirstEyeSource.CreateSharedViewportZero(
                        vertex.StaticMono.Program.Dxbc, vertex.Program.Dxbc, vertex.StaticPair, vertex.Proof.Program,
                        pixel.Program.Dxbc, pixel.Layout.Plan);
                }
                RequireProgram(result.RejectionKind, "Shared viewport zero: " + string.Join("; ", result.Diagnostics));
                Require(common == null || common.SequenceEqual(result.Program), "Conflicting shared viewport derivatives");
                common = result.Program;
            }
            RequirePreserved(common != null, "Missing shared viewport fragment");
            return common;
        }

        private static void QualifyPairs(List<Variant> variants, Func<long, string> name, bool allowProcedural, bool repairLayerParity, bool repairArrayBounds)
        {
            var eligible = variants.Where(v => !v.Sps).ToArray();
            OriginalSpiSelector.PrepareKeys(variants);
            Variant[] Partners(Variant vertex) => eligible.Where(v => v.Stage == 0 && v.Stereo == vertex.Stereo && v.LinkKey == vertex.LinkKey).ToArray();
            // Correct fragments before qualifying a vertex's unused ordinary carrier. That proof
            // must see every final compatible fragment, including newly activated layer inputs.
            bool QualifyConstantCohort(Variant owner)
            {
                var producers = eligible.Where(v => v.Stage == 1 && v.Stereo == owner.Stereo && v.LinkKey == owner.LinkKey).ToArray();
                var consumers = Partners(owner);
                var proof = D3D11Original2021Source.PreserveConstantCarrierCohort(producers.Select(v => v.Program.Dxbc).ToArray(),
                    producers.Select(v => v.Layout.Plan).ToArray(), consumers.Select(v => v.Proof.Success ? v.Proof.Program : v.Program.Dxbc).ToArray(),
                    consumers.Select(v => v.Layout.Plan).ToArray());
                if (!proof.Success) return false;
                var cohort = producers.Concat(consumers).ToArray();
                for (int i = 0; i < producers.Length; i++) producers[i].Proof = proof.Vertices[i];
                for (int i = 0; i < consumers.Length; i++)
                {
                    var previous = consumers[i].Proof;
                    consumers[i].Proof = previous.Success ? new StageConversionResult(proof.Fragments[i].Program, previous.Report, new string[0]) : proof.Fragments[i];
                }
                foreach (var member in cohort)
                {
                    member.ConstantCarrierValue = proof.Value; member.ConstantCarrierCohort = cohort;
                    if (member.Layout.InstanceStage != null) member.Layout.InstanceStage = member.Layout.InstanceStage.WithConstantCarrier(proof.Value);
                }
                return true;
            }
            foreach (var family in eligible.GroupBy(v => v.FamilyKey).OrderBy(family => family.First().Stage))
            {
                var mono = family.Where(v => !v.Stereo).ToArray(); var spi = family.Where(v => v.Stereo).ToArray();
                Require(mono.Length > 0 && spi.Length > 0, "Original flat SPI requires complete same-stage MONO/SPI model/tier/features");
                foreach (var duplicate in new[] { mono, spi })
                    RequireValid(duplicate.Skip(1).All(v => v.Record.WriteToByteArray(false).SequenceEqual(duplicate[0].Record.WriteToByteArray(false))
                        && v.Program.Encode().SequenceEqual(duplicate[0].Program.Encode())), "Conflicting duplicate original flat SPI selector");
                foreach (var variant in mono.Where(v => !v.Proof.Success && (allowProcedural || v.Global.Contains("INSTANCING_ON"))))
                {
                    Require(variant.Stage == 1, "Original flat SPI MONO fragment requires its strict source proof");
                    var partners = Partners(variant);
                    var unobserved = ProveOriginalViews(variant, layout => D3D11Original2021Source.PreserveWithUnobservedMonoCarrier(variant.Program.Dxbc, layout.Plan,
                        partners.Select(p => p.Proof.Program).ToArray(), partners.Select(p => p.Layout.Plan).ToArray()));
                    if (!unobserved.Success && QualifyConstantCohort(variant)) continue;
                    RequireProgram(unobserved.RejectionKind, "Original flat SPI MONO source program " + variant.Index + ": " + string.Join("; ", unobserved.Diagnostics));
                    RequirePreserved(unobserved.Program.SequenceEqual(variant.Program.Dxbc), "Unobserved MONO carrier proof changed source bytecode");
                    variant.Proof = unobserved; variant.UnobservedCarrierPartners = partners.Select(p => p.Index).ToArray();
                }
                foreach (var variant in spi)
                {
                    variant.Mono.AddRange(mono.Select(v => v.Index));
                    if (variant.Proof.Success) continue;
                    var originalFailure = variant.Proof;
                    if (repairLayerParity && variant.Stage == 1)
                    {
                        var consumers = Partners(variant);
                        if (consumers.Length > 0 && consumers.All(p => p.Proof.Success && p.Proof.Program.SequenceEqual(p.Program.Dxbc)))
                        {
                            D3D11OriginalSpiLayerParityRepair.Witness witness = null;
                            var repaired = ProveOriginalViews(variant, layout => D3D11OriginalSpiLayerParityRepair.Convert(variant.Program.Dxbc, layout.Plan,
                                consumers.Select(p => p.Program.Dxbc).ToArray(), consumers.Select(p => p.Layout.Plan).ToArray(), out witness));
                            if (repaired.Success)
                            { variant.Proof = repaired; variant.LayerRepair = witness; variant.LayerRepairConsumers = consumers; continue; }
                        }
                    }
                    if (variant.Stage == 1)
                    {
                        var partners = Partners(variant);
                        var unobserved = ProveOriginalViews(variant, layout => D3D11Original2021Source.PreserveWithUnobservedCarrier(variant.Program.Dxbc, layout.Plan,
                            partners.Select(p => p.Proof.Program).ToArray(), partners.Select(p => p.Layout.Plan).ToArray()));
                        if (unobserved.Success)
                        {
                            variant.Proof = unobserved; variant.UnobservedCarrierPartners = partners.Select(p => p.Index).ToArray();
                            continue;
                        }
                        if (QualifyConstantCohort(variant)) continue;
                        if (partners.All(p => p.Proof.Success))
                        {
                            DxbcUniformClippedExitProof.Witness witness = null;
                            var clipped = ProveOriginalViews(variant, layout => D3D11Original2021Source.PreserveWithUniformClippedExit(
                                variant.Program.Dxbc, layout.Plan, partners.Select(p => p.Proof.Program).ToArray(),
                                partners.Select(p => p.Layout.Plan).ToArray(), out witness));
                            if (clipped.Success)
                            {
                                variant.UniformClippedExit = new OriginalSpiUniformClippedExitData(witness, variant.Layout,
                                    Hash(variant.Record.WriteToByteArray(false)), Hash(variant.Program.Dxbc), Hash(clipped.Program),
                                    partners.Select(p => new OriginalSpiUniformClipConsumer(p.Index, Hash(p.Record.WriteToByteArray(false)),
                                        Hash(p.Program.Dxbc), Hash(p.Proof.Program))));
                                variant.UniformClipConsumers = partners; variant.Proof = clipped;
                                continue;
                            }
                        }
                    }
                    if (CanQualifyCameraPositionFragment(variant))
                    {
                        var peers = eligible.Where(v => v.Stage == 1 && v.Stereo && v.LinkKey == variant.LinkKey).ToArray();
                        var sourceView = ProveOriginalViews(variant, layout => D3D11Original2021Source.PreserveWithOriginalStereoBufferViews(
                            variant.Program.Dxbc, layout.Plan, peers.Select(v => v.Program.Dxbc).ToArray(), peers.Select(v => v.Layout.Plan).ToArray()));
                        if (sourceView.Success)
                        {
                            if (repairArrayBounds && sourceView.Report.OriginalBufferViewReads.Count == 1
                                && eligible.All(value => !value.Global.Concat(value.Local).Any(key => key == "INSTANCING_ON"
                                    || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON"))
                                && peers.All(peer => peer.Proof.Success && peer.Proof.Program.SequenceEqual(peer.Program.Dxbc)))
                            {
                                var bounded = OriginalSpiTwoElementArrayBoundsProfile.Convert(variant.Program.Dxbc, mono[0].Layout,
                                    variant.Layout, peers.Select(peer => peer.Program.Dxbc).ToArray(),
                                    peers.Select(peer => peer.Layout.Plan).ToArray(), out var witness);
                                if (bounded.Success)
                                { variant.Proof = bounded; variant.Layout = variant.Layout.WithOriginalViews(false);
                                    variant.ArrayBoundsRepair = witness; variant.ArrayBoundsCompanions = peers; continue; }
                            }
                            variant.Proof = sourceView;
                            continue;
                        }
                    }
                    string cameraFailure = null;
                    bool PrepareCameraCohort()
                    {
                        if (!CanQualifyCameraPositionFragment(variant)) return false;
                        try
                        {
                            var fields = OriginalSpiCameraPositionProfile.Read(mono[0].Layout.WithOriginalViews(false),
                                variant.Layout.WithOriginalViews(false));
                            var prepared = D3D11OriginalSpiCameraPositionSource.PrepareWithOriginalResources(
                                mono[0].Program.Dxbc, variant.Program.Dxbc, fields);
                            if (prepared.Success)
                            {
                                variant.StaticPair = null; variant.StaticMono = null;
                                variant.Proof = prepared; variant.CameraPositionAdapted = true; variant.CameraPositionPair = null;
                                variant.CameraPositionResourcePlan = fields; variant.CameraPositionMono = mono[0];
                                return true;
                            }
                            cameraFailure += "; complete-cohort camera preparation: " + string.Join("; ", prepared.Diagnostics);
                        }
                        catch (UnsupportedShaderException error) { cameraFailure += "; complete-cohort camera preparation: " + error.Message; }
                        return false;
                    }
                    if (CanQualifyCameraPositionFragment(variant))
                    {
                        try
                        {
                            // Existing SPI and MONO channel maps round-trip separately above;
                            // this route retains their distinct original instance/eye channels.
                            var monoLayout = mono[0].Layout.WithOriginalViews(false);
                            var stereoLayout = variant.Layout.WithOriginalViews(false);
                            var associatedFields = OriginalSpiCameraPositionProfile.Read(monoLayout, stereoLayout);
                            bool distinctResources = OriginalSpiCameraPositionProfile.HasDistinctOriginalResources(monoLayout, stereoLayout);
                            var pair = distinctResources ? null : OriginalSpiStaticFirstEyeProfile.Read(mono[0].Record, monoLayout,
                                variant.Record, stereoLayout, name);
                            var resourcePlan = distinctResources ? associatedFields : null;
                            var peers = eligible.Where(v => v.Stage == 1 && v.Stereo && v.LinkKey == variant.LinkKey).ToArray();
                            var correction = distinctResources
                                ? D3D11OriginalSpiCameraPositionSource.ConvertWithOriginalResources(mono[0].Program.Dxbc, variant.Program.Dxbc,
                                    resourcePlan, peers.Select(v => v.Program.Dxbc).ToArray(), peers.Select(v => v.Layout.WithOriginalViews(false).Plan).ToArray())
                                : D3D11OriginalSpiCameraPositionSource.Convert(mono[0].Program.Dxbc, variant.Program.Dxbc,
                                    pair, peers.Select(v => v.Program.Dxbc).ToArray(), peers.Select(v => v.Layout.WithOriginalViews(false).Plan).ToArray());
                            if (correction.Success)
                            {
                                variant.Proof = correction; variant.CameraPositionAdapted = true;
                                variant.CameraPositionPair = pair; variant.CameraPositionResourcePlan = resourcePlan; variant.CameraPositionMono = mono[0];
                                continue;
                            }
                            cameraFailure = string.Join("; ", correction.Diagnostics);
                        }
                        catch (UnsupportedShaderException error) { cameraFailure = error.Message; }
                    }
                    if (variant.Global.Contains("INSTANCING_ON") && !CanQualifyStaticInstanceSource(variant)
                        || variant.Global.Contains("PROCEDURAL_INSTANCING_ON"))
                    {
                        if (PrepareCameraCohort()) continue;
                        RequireProgram(originalFailure.RejectionKind, "Original flat SPI "
                            + (variant.Global.Contains("PROCEDURAL_INSTANCING_ON") ? "procedural" : "instance")
                            + " source program " + variant.Index + ": " + string.Join("; ", originalFailure.Diagnostics)
                            + (cameraFailure == null ? "" : "; separate native camera-position correction: " + cameraFailure));
                    }
                    try
                    {
                        Require(OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(mono[0].Program, variant.Program),
                            "Static first-eye pair requires identical complete original same-stage channel envelopes");
                        variant.StaticPair = OriginalSpiStaticFirstEyeProfile.Read(mono[0].Record, mono[0].Layout.WithOriginalViews(false),
                            variant.Record, variant.Layout.WithOriginalViews(false), name);
                        variant.Proof = D3D11OriginalStaticFirstEyeSource.Convert(mono[0].Program.Dxbc, variant.Program.Dxbc, variant.StaticPair);
                        RequireProgram(variant.Proof.RejectionKind, "Static first-eye source pair: " + string.Join("; ", variant.Proof.Diagnostics));
                        if (variant.Global.Contains("INSTANCING_ON"))
                            Require(mono.All(CanQualifyStaticInstanceSource)
                                && mono.Select(v => v.Proof.Report).Concat(new[] { variant.Proof.Report }).All(report => report.OriginalInputs.All(input =>
                                    !input.Semantic.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) || input.SystemValue != 0
                                    || (input.UsedMask | input.ConsumedMask) == 0)),
                                "Static first-eye instance source consumes an original object carrier");
                        variant.StaticMono = mono[0];
                    }
                    catch (UnsupportedShaderException error)
                    {
                        // Preserve successful standalone/static-pair derivatives before trying the
                        // complete-cohort preparation required by an unobserved carrier producer.
                        if (PrepareCameraCohort()) continue;
                        throw new UnsupportedShaderException("Original flat SPI source program " + variant.Index + ": "
                            + string.Join("; ", originalFailure.Diagnostics) + "; separate static first-eye pair: " + error.Message
                            + (cameraFailure == null ? "" : "; separate native camera-position correction: " + cameraFailure));
                    }
                }
            }
            foreach (var vertex in eligible.Where(v => v.Stage == 1))
            foreach (var pixel in eligible.Where(v => v.Stage == 0 && v.Stereo == vertex.Stereo && v.LinkKey == vertex.LinkKey))
            {
                ConversionMeasurements.Add("cohort.original-spi.compatible-pairs");
                if (vertex.ConstantCarrierValue.HasValue)
                    Require(vertex.ConstantCarrierCohort.Contains(pixel), "Constant carrier source partner cohort changed");
                else if (vertex.UniformClippedExit != null)
                    Require(vertex.UniformClipConsumers.SequenceEqual(Partners(vertex)) && vertex.UniformClipConsumers.Contains(pixel),
                        "Uniform clipped exit complete final consumer cohort changed");
                else if (vertex.UnobservedCarrierPartners != null)
                    Require(vertex.UnobservedCarrierPartners.SequenceEqual(Partners(vertex).Select(p => p.Index))
                        && vertex.UnobservedCarrierPartners.Contains(pixel.Index), "Unobserved carrier source partner cohort changed");
                else
                {
                    // Each static pair separately proves both originals and every changed field address.
                    // A corrected fragment consumes the fully proved same-eye vertex derivative;
                    // never qualify it against an uncorrected static first-eye producer.
                    var stereoView = pixel.Proof.Report.OriginalBufferViewReads?.Any(read => read.Register == pixel.Layout.Plan.StereoBuffer) == true;
                    var viewLink = stereoView ? D3D11Original2021Source.PreserveWithOriginalStereoBufferViews(
                        pixel.Program.Dxbc, pixel.Layout.Plan, new[] { vertex.Program.Dxbc }, new[] { vertex.Layout.Plan }) : null;
                    var boundedLink = pixel.ArrayBoundsRepair == null ? null : OriginalSpiTwoElementArrayBoundsProfile.Convert(
                        pixel.Program.Dxbc, eligible.First(value => !value.Stereo && value.Stage == 0 && pixel.Mono.Contains(value.Index)).Layout,
                        pixel.Layout, new[] { vertex.Program.Dxbc }, new[] { vertex.Layout.Plan }, out _);
                    if (boundedLink != null) RequirePreserved(boundedLink.Success && boundedLink.Program.SequenceEqual(pixel.Proof.Program),
                        "Camera bounds repair pair differs from the complete generated cohort");
                    var proof = boundedLink != null ? new ProgramValidationResult(boundedLink.RejectionKind, boundedLink.Diagnostics)
                        : stereoView
                        ? new ProgramValidationResult(viewLink.RejectionKind, viewLink.Diagnostics)
                        : pixel.StaticPair != null || pixel.CameraPositionAdapted || pixel.Proof.Report.OriginalBufferViewReads?.Count > 0
                        ? D3D11Original2021Source.ValidateLink(vertex.Proof.Program, vertex.Layout.Plan,
                            pixel.Proof.Program, pixel.Layout.Plan)
                        : vertex.LayerRepair != null
                            ? D3D11Original2021Source.ValidateLink(vertex.Proof.Program, vertex.Layout.Plan, pixel.Program.Dxbc, pixel.Layout.Plan)
                        : vertex.StaticPair == null
                            ? D3D11Original2021Source.ValidateLink(vertex.Program.Dxbc, vertex.Layout.Plan, pixel.Program.Dxbc, pixel.Layout.Plan)
                            : D3D11OriginalStaticFirstEyeSource.ValidateLink(vertex.StaticMono.Program.Dxbc, vertex.Program.Dxbc,
                                vertex.StaticPair, pixel.Program.Dxbc, pixel.Layout.Plan);
                    RequireProgram(proof.RejectionKind, "Original flat SPI source link: " + string.Join("; ", proof.Diagnostics));
                }
                vertex.Links.Add(pixel.Index); pixel.Links.Add(vertex.Index);
                ConversionMeasurements.Add("cohort.original-spi.retained-associations");
            }
            Require(eligible.All(v => v.Links.Count > 0), "Original flat SPI selector lacks a fully proved opposite-stage association");
        }

        private static bool CanQualifyStaticInstanceSource(Variant variant)
            => CanQualifyStaticInstanceFragment(variant) || CanQualifyStaticInstanceVertex(variant);

        private static bool CanQualifyStaticInstanceVertex(Variant variant)
            => variant.Stage == 1 && variant.Global.Contains("INSTANCING_ON")
                && variant.Layout.InstanceStage?.UsesStaticInstanceArrays == true && variant.Layout.InstanceArrays.Count > 0
                && variant.Layout.InstanceArrays.All(array => array.Layout.UsesStaticIndices)
                && !variant.Layout.Plan.BaseBuffer.HasValue && !variant.Layout.Plan.StructuredBufferRegister.HasValue
                && variant.Layout.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0);

        private static bool CanQualifyStaticInstanceFragment(Variant variant)
            => variant.Stage == 0 && variant.Global.Contains("INSTANCING_ON")
                && variant.Layout.InstanceStage == null && variant.Layout.InstanceArrays.All(array => array.Layout.UsesStaticIndices)
                && !variant.Layout.Plan.BaseBuffer.HasValue && !variant.Layout.Plan.StructuredBufferRegister.HasValue
                && variant.Layout.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0);

        private static bool CanQualifyCameraPositionFragment(Variant variant)
            => variant.Stage == 0 && variant.Stereo
                && variant.Layout.Plan.StereoBuffer.HasValue && (variant.Layout.InstanceArrays == null
                    || variant.Layout.InstanceArrays.All(array => array.Layout.UsesStaticIndices))
                && !variant.Layout.Plan.BaseBuffer.HasValue && !variant.Layout.Plan.StructuredBufferRegister.HasValue
                && variant.Layout.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0);

        private static Dictionary<long, string> ReadNames(AssetTypeValueField pass)
        {
            var names = new Dictionary<long, string>(); var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in Items(pass, "m_NameIndices"))
            {
                long index = Number(pair, "second"); string name = Text(pair, "first");
                RequireValid(index >= 0 && index < int.MaxValue && name.Length > 0 && !names.ContainsKey(index) && values.Add(name),
                    "Invalid original flat SPI name map"); names.Add(index, name);
            }
            return names;
        }
        private static string Hash(byte[] bytes)
        {
            using (var hash = SHA256.Create()) return string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }
        private static bool IsStereo(string key) => key.StartsWith("STEREO_", StringComparison.Ordinal)
            || key.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || key.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);

        internal static void RequireUsePass(AssetTypeValueField pass, int entrySize)
        {
            string target = Text(pass, "m_UseName"); int separator = target.LastIndexOf('/');
            Require(target.IndexOf('\0') < 0 && separator > 0 && separator < target.Length - 1
                && Text(pass, "m_TextureName") == "" && Number(pass, "m_ProgramMask") == 0
                && !Field(pass, "m_HasInstancingVariant").AsBool && !LegacyUnlitRule.HasProceduralInstancingVariant(pass),
                "Invalid original flat SPI programless UsePass entry");
            foreach (string stage in entrySize == 8 ? new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                : new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Original flat SPI UsePass contains executable programs");
        }

        internal static void VerifyOriginalRecords(AssetTypeValueField before, AssetTypeValueField after)
        {
            var oldSubshaders = Items(Field(before, "m_ParsedForm"), "m_SubShaders");
            var newSubshaders = Items(Field(after, "m_ParsedForm"), "m_SubShaders");
            RequirePreserved(oldSubshaders.Count == newSubshaders.Count, "Original flat SPI subshader count changed");
            for (int s = 0; s < oldSubshaders.Count; s++)
            {
                var oldSubshader = oldSubshaders[s]; var newSubshader = newSubshaders[s];
                var passes = Items(oldSubshader, "m_Passes");
                RequirePreserved(passes.Count == Items(newSubshader, "m_Passes").Count,
                    "Original flat SPI subshader pass partition changed");
                var retained = newSubshader.Clone();
                ReplaceArray(Array(Field(retained, "m_Passes")), passes.Select(pass => pass.Clone()).ToList());
                RequirePreserved(oldSubshader.WriteToByteArray(false).SequenceEqual(retained.WriteToByteArray(false)),
                    "Original flat SPI subshader state or non-pass fields changed");
            }
            var oldPasses = oldSubshaders.SelectMany(sub => Items(sub, "m_Passes")).ToArray();
            var newPasses = newSubshaders.SelectMany(sub => Items(sub, "m_Passes")).ToArray();
            RequirePreserved(oldPasses.Length == newPasses.Length, "Original flat SPI pass count changed");
            for (int p = 0; p < oldPasses.Length; p++)
            {
                var oldPass = oldPasses[p]; var newPass = newPasses[p];
                if (Number(oldPass, "m_Type") != 0)
                { RequirePreserved(oldPass.WriteToByteArray(false).SequenceEqual(newPass.WriteToByteArray(false)),
                    Number(oldPass, "m_Type") == 1 ? "Original flat SPI UsePass changed" : "Original flat SPI capture changed"); continue; }
                var oldNames = Items(oldPass, "m_NameIndices"); var newNames = Items(newPass, "m_NameIndices");
                RequirePreserved(newNames.Count == oldNames.Count + 1 && oldNames.Zip(newNames,
                    (a, b) => a.WriteToByteArray(false).SequenceEqual(b.WriteToByteArray(false))).All(same => same), "Original flat SPI name entries changed");
                var retained = newPass.Clone();
                ReplaceArray(Array(Field(retained, "m_NameIndices")), oldNames.Select(value => value.Clone()).ToList());
                foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                {
                    if (oldPass[stage].IsDummy) continue;
                    var oldRecords = Items(Field(oldPass, stage), "m_SubPrograms"); var newRecords = Items(Field(newPass, stage), "m_SubPrograms");
                    RequirePreserved(newRecords.Count >= oldRecords.Count && oldRecords.Zip(newRecords,
                        (a, b) => a.WriteToByteArray(false).SequenceEqual(b.WriteToByteArray(false))).All(same => same), "Original flat SPI record occurrence changed");
                    ReplaceArray(Array(Field(Field(retained, stage), "m_SubPrograms")), oldRecords.Select(value => value.Clone()).ToList());
                }
                RequirePreserved(oldPass.WriteToByteArray(false).SequenceEqual(retained.WriteToByteArray(false)),
                    "Original flat SPI pass state, scheduling or non-record fields changed");
            }
        }
    }
}
