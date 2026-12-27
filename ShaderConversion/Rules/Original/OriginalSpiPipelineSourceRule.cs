using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Whole original graphics pipelines remain native data obligations; only an owned selector is appended.
    internal static class OriginalSpiPipelineSourceRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private static readonly Tuple<string, int>[] Stages = { Tuple.Create("progVertex", 1), Tuple.Create("progHull", 3),
            Tuple.Create("progDomain", 4), Tuple.Create("progGeometry", 2), Tuple.Create("progFragment", 0) };
        private sealed class Variant
        {
            internal AssetTypeValueField Record, Records; internal UnityProgram Program;
            internal int Index, Stage, Tier; internal bool Stereo; internal string[] Global, Local;
            internal OriginalSpiPipelineSourceLayout Layout; internal StageConversionReport Report;
            internal OriginalTessellationSourceData EmittedSource; internal bool NativeFreeStatic, PairedStaticGeometry, SourceControl, PairedDeclaredLimit; internal IReadOnlyList<OriginalStaticFirstEyeField> PairedGeometryFields; internal StageConversionResult StaticCorrection, TopologyCorrection, SourceViewportCorrection, SourceControlGeometryCorrection; internal bool? RequiresPointApproximation; internal OriginalStaticFirstEyePlan StaticPair; internal Variant StaticMono;
            internal List<int> Links = new List<int>(), Mono = new List<int>();
        }

        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            var schema = ShaderSerializationSchema.Read(tree); if (schema.IsPlayer) return false;
            var layout = ShaderProgramLayout.Read(tree, schema.EntrySize, version, allowEmpty: ShaderInputValidation.HasNoStoredStageRecords(tree, schema.EntrySize));
            string keys = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            return Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")).Any(pass =>
            {
                var names = Names(pass);
                return layout.TargetRecords(pass, "progGeometry").Any(record => Items(record, keys).Any(k =>
                { RequireValid(names.TryGetValue(Number(k), out var name), "Missing original pipeline keyword index"); return name == Spi; }));
            });
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, false);

        internal static ShaderRewrite PatchWithPointTopologyApproximation(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context) => PatchCore(tree, version, addTags, context, true);

        internal static ShaderRewrite PatchPairedStaticGeometry(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context) => PatchCore(tree, version, addTags, context, false, true);

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context, bool allowPointTopologyApproximation, bool pairedStaticGeometry = false)
        {
            Require(context != null && !addTags, "Original SPI pipeline requires an offline graph owner and unchanged authored tags");
            context.Validate(tree, version);
            return PatchPrograms(tree, version, context.IndependentOwner, allowPointTopologyApproximation, pairedStaticGeometry);
        }

        // Shader-local executable proof. Dependency closures and draw admission remain external.
        internal static ShaderRewrite ProveLocalPairedStaticGeometry(AssetTypeValueField tree, string version)
            => PatchPrograms(tree, version, independentOwner: false, allowPointTopologyApproximation: false, pairedStaticGeometry: true);

        private static ShaderRewrite PatchPrograms(AssetTypeValueField tree, string version, bool independentOwner,
            bool allowPointTopologyApproximation, bool pairedStaticGeometry)
        {
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var schema = ShaderSerializationSchema.Read(tree); Require(!schema.IsPlayer, "Original SPI pipeline requires complete non-player storage");
            var storage = ShaderProgramLayout.Read(tree, schema.EntrySize, version);
            var original = storage.TargetPrograms; var envelopes = original.Select(UnityProgram.Parse).ToArray();
            foreach (var envelope in envelopes)
                RequireValid(schema.SupportsEnvelope(envelope.Version), "Original SPI pipeline envelope/schema mismatch");
            RequirePreserved(envelopes.Select(e => e.Encode()).Zip(original, (a, b) => a.SequenceEqual(b)).All(same => same), "Original pipeline envelope cannot round-trip");
            var before = tree.Clone(); var output = new List<byte[]>(original); var covered = new HashSet<int>();
            var reports = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            string keys = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm"); var subshaders = Items(form, "m_SubShaders");
            bool geometryOwner = false; Require(subshaders.Count > 0, "Original pipeline has no executable subshader");
            for (int si = 0; si < subshaders.Count; si++)
            {
                var passes = Items(subshaders[si], "m_Passes"); Require(passes.Count > 0, "Original pipeline subshader has no passes");
                for (int pi = 0; pi < passes.Count; pi++)
                {
                    var pass = passes[pi]; var originalPassHash = Hash(pass.WriteToByteArray(false));
                    if (Number(pass, "m_Type") == 2)
                    {
                        LegacyCapturePassProfile.RequireCapture(pass, schema.EntrySize);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalPipelineCapture", Text(pass, "m_TextureName"),
                            "UNFULFILLED exact original ordered capture, prior pixels, resource views and source eye/viewport association. The complete capture is unchanged; no producer or scheduling is supplied.", si, pi)); continue;
                    }
                    Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == "", "Original pipeline excludes unresolved UsePass or unknown passes");
                    Require(pass["progRayTracing"].IsDummy || !storage.TargetRecords(pass, "progRayTracing").Any(), "Original pipeline excludes ray tracing stages");
                    // Empty authored passes have no executable target to clone; preserve their complete original state and position.
                    if (OriginalProceduralSourceProfile.IsProgramless(pass))
                    {
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalPipelineProgramlessPass", "OriginalProgramlessPass",
                            "UNFULFILLED exact original pass role, selection, state, position and native stage delivery. All original empty stage arrays and other-backend data remain unchanged; stored emptiness proves neither discard/no-op behavior nor a native executable, and supplies no replacement.", si, pi));
                        continue;
                    }
                    bool geometry = storage.TargetRecords(pass, "progGeometry").Any(); geometryOwner |= geometry;
                    bool tessellation = storage.TargetRecords(pass, "progHull").Any() || storage.TargetRecords(pass, "progDomain").Any();
                    Require(!tessellation || geometry && storage.TargetRecords(pass, "progHull").Any() && storage.TargetRecords(pass, "progDomain").Any(), "Original SPI pipeline tessellation requires its complete five-stage chain");
                    int[] chain = tessellation ? new[] { 1, 3, 4, 2, 0 } : geometry ? new[] { 1, 2, 0 } : new[] { 1, 0 };
                    var names = Names(pass); Require(!names.Values.Contains(Marker), "Original pipeline already contains a compatibility selector");
                    string Name(long id) { RequireValid(names.TryGetValue(id, out var value), "Missing original pipeline name index"); return value; }
                    var variants = new List<Variant>();
                    foreach (var stage in Stages.Where(s => chain.Contains(s.Item2)))
                    foreach (var record in storage.TargetRecords(pass, stage.Item1))
                    {
                        int index = checked((int)Number(record, "m_BlobIndex")); RequireValid(index >= 0 && index < envelopes.Length, "Original pipeline program index is invalid");
                        covered.Add(index); var envelope = envelopes[index];
                        var global = Items(record, keys).Select(k => Name(Number(k))).ToArray();
                        var local = schema.EntrySize == 8 ? new string[0] : Items(record, "m_LocalKeywordIndices").Select(k => Name(Number(k))).ToArray();
                        RequireValid(global.Distinct(StringComparer.Ordinal).Count() == global.Length && local.Distinct(StringComparer.Ordinal).Count() == local.Length,
                            "Original pipeline selector repeats a keyword");
                        Require(global.All(k => !IsStereo(k) || k == Spi) && !local.Any(IsStereo)
                            && !global.Concat(local).Any(k => k.Contains("INSTANCING") && k != Spi && k != "INSTANCING_ON" && k != "PROCEDURAL_INSTANCING_ON"), "Original pipeline has an unqualified stereo/instance selector");
                        RequireValid(envelope.ProgramType == Number(record, "m_GpuProgramType") && envelope.Keywords.SequenceEqual(global) && envelope.LocalKeywords.SequenceEqual(local),
                            "Original pipeline metadata/envelope selector association differs");
                        int tier = checked((int)Number(record, "m_ShaderHardwareTier")); Require(tier >= 0 && tier <= 3, "Original pipeline hardware tier is unsupported");
                        int type = checked((int)envelope.ProgramType); bool sm4 = type == (stage.Item2 == 1 ? 15 : stage.Item2 == 0 ? 17 : stage.Item2 == 2 ? 19 : -1);
                        bool sm5 = type == (stage.Item2 == 1 ? 16 : stage.Item2 == 0 ? 18 : stage.Item2 == 2 ? 20 : stage.Item2 == 3 ? 21 : 22);
                        Require(sm4 || sm5, "Original pipeline metadata stage/model differs");
                        var v = new Variant { Record = record, Records = Array(Field(Field(pass, stage.Item1), "m_SubPrograms")), Program = envelope,
                            Index = index, Stage = stage.Item2, Tier = tier, Stereo = global.Contains(Spi), Global = global, Local = local };
                        bool procedural = global.Contains("PROCEDURAL_INSTANCING_ON");
                        Require(!procedural || ShaderSerializationSchema.ProceduralInstancing(pass), "Original pipeline procedural selector lacks its retained pass capability");
                        v.Layout = OriginalSpiPipelineSourceLayout.Read(record, Name, v.Stage, v.Stereo, global.Contains("INSTANCING_ON"), procedural, envelope.Dxbc);
                        var resource = v.Layout.Structured == null ? null : new OriginalProceduralParticleInstancingPlan(v.Layout.Plan.BaseBuffer.Value, false, false, v.Stereo);
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>(), resource).SequenceEqual(envelope.Bindings),
                            "Original pipeline native binding bytes differ"); variants.Add(v);
                    }
                    foreach (int stage in chain)
                    {
                        var cohort = variants.Where(v => v.Stage == stage).ToArray();
                        string Key(Variant v) => v.Program.ProgramType + ":" + v.Tier + ":" + Words(v.Global.Where(k => k != Spi)) + "|" + Words(v.Local);
                        var mono = cohort.Where(v => !v.Stereo).GroupBy(Key).ToArray(); var stereo = cohort.Where(v => v.Stereo).GroupBy(Key).ToArray();
                        Require(mono.Length > 0 && mono.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(stereo.Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal)),
                            "Original pipeline lacks complete MONO/SPI stage/model/tier/feature partners");
                        foreach (var group in mono.Concat(stereo))
                            Require(group.Count() == 1 || group.Skip(1).All(v => v.Record.WriteToByteArray(false).SequenceEqual(group.First().Record.WriteToByteArray(false))
                                && original[v.Index].SequenceEqual(original[group.First().Index])), "Original pipeline selector has conflicting duplicate records");
                        foreach (var v in cohort.Where(v => v.Stereo)) v.Mono.AddRange(mono.Single(g => g.Key == Key(v)).Select(m => m.Index));
                    }
                    if (chain.SequenceEqual(new[] { 1, 0 }))
                    foreach (var v in variants.Where(v => v.Stereo && v.Layout.Plan.Buffers.Count == 0 && v.Layout.Plan.Textures.Count == 0
                        && v.Layout.Plan.Samplers.Count == 0 && !v.Layout.Plan.StructuredBufferRegister.HasValue))
                    {
                        var mono = variants.First(m => !m.Stereo && v.Mono.Contains(m.Index));
                        Require(OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(mono.Program, v.Program), "Native-free static pair changes source envelope channels");
                        var converted = D3D11OriginalSpiNativeFreePair.Convert(mono.Program.Dxbc, v.Program.Dxbc, mono.Layout.Plan, v.Layout.Plan);
                        if (converted.Success) { v.StaticCorrection = converted; v.StaticMono = mono; v.NativeFreeStatic = true; }
                    }
                    foreach (var pixel in variants.Where(v => v.Stereo && v.Stage == 0 && v.Layout.Plan.StereoBuffer.HasValue
                        && !v.Layout.Plan.BaseBuffer.HasValue))
                    {
                        var sourceLayout = OriginalSpiSourceLayout.Read(pixel.Record, Name, 0, true);
                        if (D3D11Original2021Source.Preserve(pixel.Program.Dxbc, sourceLayout.Plan).Success) continue;
                        var candidates = variants.Where(v => v.Stage == 0 && !v.Stereo && pixel.Mono.Contains(v.Index)).ToArray();
                        // An unavailable static correction cannot reject the unchanged source before its complete stage-link proof.
                        if (candidates.Length != 1 || !OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(candidates[0].Program, pixel.Program)) continue;
                        var mono = candidates[0]; var monoLayout = OriginalSpiSourceLayout.Read(mono.Record, Name, 0, false);
                        pixel.StaticPair = OriginalSpiStaticFirstEyeProfile.Read(mono.Record, monoLayout, pixel.Record, sourceLayout, Name);
                        pixel.StaticCorrection = D3D11OriginalStaticFirstEyeSource.Convert(mono.Program.Dxbc, pixel.Program.Dxbc, pixel.StaticPair);
                        RequireProgram(pixel.StaticCorrection.RejectionKind, "Original pipeline static pixel pair: " + string.Join("; ", pixel.StaticCorrection.Diagnostics));
                        pixel.StaticMono = mono;
                    }
                    foreach (var hull in variants.Where(v => v.Stereo && v.Stage == 3 && v.Layout.Plan.StereoBuffer.HasValue
                        && D3D11OriginalSpiHullCamera.HasStaticCameraRead(v.Program.Dxbc, v.Layout.Plan.StereoBuffer.Value)))
                    {
                        var partners = variants.Where(v => v.Stage == 3 && !v.Stereo && hull.Mono.Contains(v.Index)).ToArray();
                        Require(partners.Length == 1 && OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(partners[0].Program, hull.Program),
                            "Original Hull static camera requires one exact MONO/source envelope partner");
                        var mono = partners[0];
                        var monoFields = OriginalSpiSourceLayout.Read(mono.Record, Name, 0, false);
                        var stereoFields = OriginalSpiSourceLayout.Read(hull.Record, Name, 0, true);
                        var pair = OriginalSpiStaticFirstEyeProfile.Read(mono.Record, monoFields, hull.Record, stereoFields, Name);
                        var correction = D3D11OriginalSpiHullCamera.Convert(mono.Program.Dxbc, hull.Program.Dxbc, pair);
                        RequireProgram(correction.RejectionKind, "Original Hull paired static camera: " + string.Join("; ", correction.Diagnostics));
                        hull.StaticPair = pair; hull.StaticCorrection = correction; hull.StaticMono = mono;
                    }
                    int tuples = 0; var completeTuples = new List<Variant[]>();
                    var sourceControlTuples = new List<OriginalPipelineControlTuple>();
                    void Visit(List<Variant> tuple)
                    {
                        if (tuple.Count != chain.Length)
                        {
                            foreach (var v in variants.Where(v => v.Stage == chain[tuple.Count] && tuple.All(partner => Compatible(partner, v, variants))))
                            { tuple.Add(v); Visit(tuple); tuple.RemoveAt(tuple.Count - 1); }
                            return;
                        }
                        RequireLimit(++tuples <= 4096, "Original pipeline complete-cohort proof budget exceeded");
                        if (allowPointTopologyApproximation && tessellation)
                        {
                            var hull = tuple.Single(v => v.Stage == 3); var gs = tuple.Single(v => v.Stage == 2);
                            var approximation = D3D11OriginalSpiPointTopology.Convert(hull.StaticCorrection?.Program ?? hull.Program.Dxbc, gs.Program.Dxbc);
                            Require(!hull.RequiresPointApproximation.HasValue || hull.RequiresPointApproximation.Value == approximation.Success,
                                "Original Hull has incompatible original/approximate topology partners"); hull.RequiresPointApproximation = approximation.Success;
                            if (approximation.Success)
                            {
                                Require(hull.TopologyCorrection == null || hull.TopologyCorrection.Program.SequenceEqual(approximation.Program),
                                    "Original Hull has conflicting topology approximation partners"); hull.TopologyCorrection = approximation;
                            }
                            else Require(hull.TopologyCorrection == null, "Original Hull approximation conflicts with another complete source chain");
                        }
                        var programs = tuple.Select(v => v.TopologyCorrection?.Program ?? v.StaticCorrection?.Program ?? v.Program.Dxbc).ToArray();
                        var plans = tuple.Select(v => v.Layout.Plan).ToArray(); IReadOnlyList<StageConversionReport> stageReports;
                        var proof = tuple.All(v => v.NativeFreeStatic)
                            ? D3D11OriginalSpiPipelineSource.ValidateNativeFreeStaticCompatibilityLink(programs, plans, out stageReports)
                            : D3D11OriginalSpiPipelineSource.ValidateLink(programs, plans, out stageReports);
                        if (!proof.Success && pairedStaticGeometry && chain.SequenceEqual(new[] { 1, 2, 0 })
                            && tuple.All(v => !v.Stereo && v.StaticCorrection == null && v.TopologyCorrection == null))
                            proof = D3D11OriginalPairedStaticGeometrySource.ValidateDeclaredLimitLink(programs, plans, out stageReports);
                        if (!proof.Success && !pairedStaticGeometry && tuple.All(v => v.StaticCorrection == null && v.TopologyCorrection == null))
                        {
                            var control = OriginalPipelineSourceControlProfile.Qualify(tuple.Select(v => v.Record).ToArray(),
                                tuple.Select(v => v.Program).ToArray(), tuple.Select(v => v.Layout).ToArray(), out stageReports, out var sourceTuple);
                            proof = control;
                            if (control.Success)
                            { sourceControlTuples.Add(sourceTuple); foreach (var v in tuple) v.SourceControl = true; }
                            else if (chain.SequenceEqual(new[] { 1, 0 }))
                            {
                                var viewport = OriginalPipelineSourceControlProfile.QualifyWithSourceViewport(tuple.Select(v => v.Record).ToArray(),
                                    tuple.Select(v => v.Program).ToArray(), tuple.Select(v => v.Layout).ToArray(),
                                    out var viewportReports, out var viewportTuple, out var viewportConversion);
                                proof = viewport;
                                if (viewport.Success)
                                {
                                    stageReports = viewportReports; sourceControlTuples.Add(viewportTuple);
                                    for (int n = 0; n < tuple.Count; n++)
                                    {
                                        var v = tuple[n]; v.SourceControl = true;
                                        if (v.Stage == 1 && v.Stereo)
                                        {
                                            Require(viewportConversion != null, "Original SPI viewport tuple omitted its generated vertex route");
                                            Require(v.SourceViewportCorrection == null || v.SourceViewportCorrection.Program.SequenceEqual(viewportConversion.Program),
                                                "Original pipeline source viewport route conflicts across complete pixel tuples");
                                            v.SourceViewportCorrection = viewportConversion;
                                        }
                                    }
                                }
                            }
                        }
                        if (!proof.Success && pairedStaticGeometry && chain.SequenceEqual(new[] { 1, 2, 0 }) && tuple.All(v => v.Stereo))
                        {
                            var monoTuple = tuple.Select(v => variants.First(m => !m.Stereo && m.Stage == v.Stage && v.Mono.Contains(m.Index))).ToArray();
                            Require(tuple.All(v => (v.StaticCorrection == null || v.PairedStaticGeometry) && v.TopologyCorrection == null), "Paired static geometry cannot replace another source correction");
                            var fields = new List<IReadOnlyList<OriginalStaticFirstEyeField>>();
                            for (int n = 0; n < tuple.Count; n++)
                            {
                                Require(OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(monoTuple[n].Program, tuple[n].Program),
                                    "Paired static geometry changes complete source envelope channels");
                                // Resource-only reads share the established field-role bijection; Core receives the actual stage plans.
                                var monoFields = OriginalSpiSourceLayout.Read(monoTuple[n].Record, Name, 0, false);
                                var stereoFields = OriginalSpiSourceLayout.Read(tuple[n].Record, Name, 0, true);
                                fields.Add(OriginalSpiStaticFirstEyeProfile.ReadFields(monoTuple[n].Record, monoFields, tuple[n].Record, stereoFields, Name));
                            }
                            var paired = D3D11OriginalPairedStaticGeometrySource.Convert(monoTuple.Select(v => v.Program.Dxbc).ToArray(),
                                tuple.Select(v => v.Program.Dxbc).ToArray(), monoTuple.Select(v => v.Layout.Plan).ToArray(), plans, fields[1], out var corrected);
                            bool declaredLimit = false;
                            if (!paired.Success)
                            {
                                paired = D3D11OriginalPairedStaticGeometrySource.ConvertWithDeclaredLimit(monoTuple.Select(v => v.Program.Dxbc).ToArray(),
                                    tuple.Select(v => v.Program.Dxbc).ToArray(), monoTuple.Select(v => v.Layout.Plan).ToArray(), plans, fields[1], out corrected);
                                declaredLimit = paired.Success;
                            }
                            RequireProgram(paired.RejectionKind, "Paired static geometry complete source link: " + string.Join("; ", paired.Diagnostics));
                            for (int n = 0; n < tuple.Count; n++)
                            {
                                var v = tuple[n];
                                Require(v.StaticCorrection == null || v.StaticCorrection.Program.SequenceEqual(corrected[n].Program), "Paired static geometry source has conflicting complete partners");
                                v.StaticCorrection = corrected[n]; v.StaticMono = monoTuple[n]; v.PairedGeometryFields = fields[n]; v.PairedStaticGeometry = true;
                                if (v.Stage == 2) v.PairedDeclaredLimit |= declaredLimit;
                            }
                            programs = corrected.Select(v => v.Program).ToArray();
                            proof = tuple.Single(v => v.Stage == 2).PairedDeclaredLimit
                                ? D3D11OriginalPairedStaticGeometrySource.ValidateDeclaredLimitLink(programs, plans, out stageReports)
                                : D3D11OriginalSpiPipelineSource.ValidateLink(programs, plans, out stageReports);
                        }
                        RequireProgram(proof.RejectionKind, "Original pipeline complete stage/patch/emit link [" + string.Join(",", tuple.Select(v => v.Index)) + "]: " + string.Join("; ", proof.Diagnostics));
                        completeTuples.Add(tuple.ToArray());
                        for (int n = 0; n < tuple.Count; n++)
                        {
                            var v = tuple[n]; v.Report = stageReports[n];
                            if (v.StaticCorrection != null) v.Report = v.StaticCorrection.Report;
                            if (v.TopologyCorrection != null)
                            {
                                v.Report.ChangedOriginalInstructionOffsets = v.Report.ChangedOriginalInstructionOffsets.Concat(v.TopologyCorrection.Report.ChangedOriginalInstructionOffsets)
                                    .Distinct().OrderBy(i => i).ToList().AsReadOnly();
                                v.Report.UnchangedOriginalInstructionCount = v.Report.OriginalInstructionCount - v.Report.ChangedOriginalInstructionOffsets.Count;
                            }
                            RequireValid(v.Report.VersionToken == ((uint)v.Stage << 16 | (Model(v.Program.ProgramType) == 4 ? 0x40u : 0x50u)),
                                "Original pipeline compiled model differs from exact metadata");
                            v.Links.AddRange(tuple.Where(partner => partner != v).Select(partner => partner.Index));
                        }
                    }
                    Visit(new List<Variant>());
                    foreach (var tuple in completeTuples.Where(t => t.Any(v => v.PairedStaticGeometry)))
                    {
                        Require(tuple.All(v => v.PairedStaticGeometry), "Paired static geometry cannot compose with an unqualified source-stage partner");
                        var proof = tuple.Single(v => v.Stage == 2).PairedDeclaredLimit
                            ? D3D11OriginalPairedStaticGeometrySource.ValidateDeclaredLimitLink(tuple.Select(v => v.StaticCorrection.Program).ToArray(),
                                tuple.Select(v => v.Layout.Plan).ToArray(), out _)
                            : D3D11OriginalSpiPipelineSource.ValidateLink(tuple.Select(v => v.StaticCorrection.Program).ToArray(),
                                tuple.Select(v => v.Layout.Plan).ToArray(), out _);
                        RequireProgram(proof.RejectionKind, "Final paired static geometry complete cohort: " + string.Join("; ", proof.Diagnostics));
                    }
                    foreach (var variant in variants.Where(v => v.Stereo && v.SourceControl && v.Stage == 2))
                    {
                        var previous = variant.Report;
                        var guarded = DxbcSourceControlGeometryLimit.Convert(variant.Program.Dxbc, true);
                        guarded.Report.OriginalInputs = previous.OriginalInputs;
                        guarded.Report.EyeInputRegister = previous.EyeInputRegister;
                        guarded.Report.EyeOutputRegister = previous.EyeOutputRegister;
                        guarded.Report.EyeReadCount = previous.EyeReadCount;
                        variant.SourceControlGeometryCorrection = guarded; variant.Report = guarded.Report;
                    }
                    foreach (var tuple in completeTuples.Where(t => t.Any(v => v.SourceControlGeometryCorrection != null)))
                    {
                        var generated = tuple.Select(v => v.SourceControlGeometryCorrection?.Program ?? v.Program.Dxbc).ToArray();
                        var linked = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(generated,
                            tuple.Select(v => v.Layout.Plan).ToArray(), out _, out _);
                        RequireProgram(linked.RejectionKind, "Generated source-control invocation-limit chain: " + string.Join("; ", linked.Diagnostics));
                    }
                    Require(variants.All(v => v.Report != null && v.Links.Count > 0), "Original pipeline record lacks a compatible complete source chain");
                    long marker = checked(names.Keys.Max() + 1); RequireLimit(marker <= ushort.MaxValue, "Original pipeline compatibility name exceeds native keyword storage");
                    AppendPair(Array(Field(pass, "m_NameIndices")), Marker, (int)marker);
                    foreach (var v in variants.Where(v => v.Stereo))
                    {
                        RequireLimit(output.Count < UnityProgramTable.MaximumOutputProgramCount && v.Global.Length + v.Local.Length < 256, "Original pipeline output/selector budget exceeded");
                        var envelope = v.Program.Clone(); envelope.Keywords = envelope.Keywords.Concat(new[] { Marker }).ToArray();
                        if (v.StaticCorrection != null) envelope.Dxbc = v.StaticCorrection.Program;
                        if (v.TopologyCorrection != null) envelope.Dxbc = v.TopologyCorrection.Program;
                        if (v.SourceViewportCorrection != null) envelope.Dxbc = v.SourceViewportCorrection.Program;
                        if (v.SourceControlGeometryCorrection != null) envelope.Dxbc = v.SourceControlGeometryCorrection.Program;
                        var record = v.Record.Clone(); SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        var indices = Array(Field(record, keys)); var template = indices.TemplateField.Children[1];
                        ReplaceArray(indices, indices.Children.Concat(new[] { new AssetTypeValueField { TemplateField = template,
                            Value = new AssetTypeValue(checked((ushort)marker)), Children = new List<AssetTypeValueField>() } }).ToList());
                        ReplaceArray(v.Records, v.Records.Children.Concat(new[] { record }).ToList());
                        output.Add(envelope.Encode()); v.Report.AssociatePrograms(v.Index, v.Program.Dxbc, envelope.Dxbc); reports.Add(v.Report);
                        string sourceControlKind = OriginalPipelineSourceControlProfile.Kind;
                        string sourceControlObligation = "UNFULFILLED complete original source MONO/SPI stage/model/tier/selector cohorts and all native bits/resources/draw/IA associations. Canonical VertexID remains an opaque native input and supplies no physical, logical, eye, address or range fact. Every original control/arithmetic/EMIT/native word remains unchanged. Source routing origins on an explicitly described uniform hidden arm are qualified only at contributing exits. A final VS requires original/target D3D11 positive-W clipping; a geometry chain requires the exact downstream no-input/no-EMIT guard and independently fulfilled equal uniform native bits across separately retained layouts. Original vertex/start/base/index semantics, complete paired physical dispatch, topology, viewport/scissor/depth, target, source stage scheduling and device services remain unfulfilled. For an original GS declaration, the appended compatibility stage independently replays a fresh invocation counter and returns after including the unchanged Nth emitted vertex. Source semantics and target stream0/topology/strip delivery remain required. Vulkan OutputVertices or DXVK equivalence is not inferred. No guard value, fur-count bound, viewport, native producer, draw or runtime admission is supplied."
                            + (sourceControlTuples.Any(t => t.SourceViewportRoute != null) ? " The source VS has no VPAI, so its source selector is implicit viewport zero for every physical instance. SPI adds target selector P & 1 from genuine SV_InstanceID parity; the consumer must bind target viewport[P & 1] to exact source viewport zero for that corresponding source draw/context, preserving coordinate origin, extent, depth, scissor and sample mapping. This does not infer an original viewport one or eye-specific source mapping. If the original schedule uses separate eye contexts, their actual contexts must be bound explicitly. Mono keeps implicit viewport zero. No viewport values or provider are supplied." : "");
                        requirements.Add(new ShaderRuntimeRequirement(v.SourceControl ? sourceControlKind
                            : v.PairedStaticGeometry ? "UnadmittedOriginalPairedStaticGeometrySource" : "UnadmittedOriginalSpiPipelineSource", "OriginalPipelineProgram" + v.Index,
                            v.SourceControl ? sourceControlObligation
                            :                             "UNFULFILLED exact complete original native pipeline, source MONO/SPI selector and every compatible stage partner, all native group/structure words including padding, resources/views/samplers, producers and lifetime. Every original stage, stream, topology, phase, patch/tessfactor and emission is retained in the source prefix. Compatibility code may add only explicitly described native-free static-pair eye/layer/viewport mechanics, paired static-pixel/Hull-camera same-eye reads, separately authenticated paired-static VS/GS/PS same-eye camera/carrier/layer copies and an explicitly opted-in Hull triangle-to-point topology approximation; the latter may change density and placement and does not claim source parity. All primitive/patch control points must share the original physical instance P=2*V+E; retain original base B, complete SPI pairs and widened B+V in 0..1 for two-element structures. When complete typed stage metadata declares no paired VP bank, retain its authored clip/projection/atlas math and pass role without inferring camera independence; paired camera reads use the same eye except an unchanged symmetric ADD consuming both original camera-position xyz vectors. That authored reduction requires both native values and creates no eye/object/index fact; no camera or VP is invented. Original source-entry first/count units, IA association, GS rasterization/stream selection, clip coordinates, targets, viewport, depth, multipass state/order and device capability remain unfulfilled. Original pixel loops retain their complete authored control flow through the existing opaque source proof; no loop/opaque-arm output definition, new native index fact or termination bound is inferred. No native producer, generic provider, default values, stage delivery or runtime admission is supplied."
                                + (v.PairedDeclaredLimit ? " The paired-static geometry copy explicitly counts stream-zero vertices across all strips and conditionally returns after the unchanged Nth emission. The authenticated counter supplies target invocation termination; source D3D11 semantics, original stream topology/strip completion and native draw services remain required." : ""), si, pi)
                        { OriginalTessellationSource = v.EmittedSource = new OriginalTessellationSourceData(v.Index, v.Stage, true, tessellation, geometry,
                            v.Layout.Buffers, v.Layout.Textures, v.Layout.Samplers, v.Links.Distinct().OrderBy(i => i).ToList().AsReadOnly(), v.Layout.Arrays,
                            System.Array.AsReadOnly(chain), v.Mono.Distinct().OrderBy(i => i).ToList().AsReadOnly(),
                            v.StaticPair == null || v.Stage != 0 ? null : new OriginalSpiStaticFirstEyeData(v.StaticMono.Index, v.StaticPair,
                                v.StaticMono.Layout.Buffers, Hash(v.StaticMono.Record.WriteToByteArray(false)), Hash(v.Record.WriteToByteArray(false)),
                                Hash(v.StaticMono.Program.Encode()), Hash(v.Program.Encode()), Hash(v.StaticMono.Program.Dxbc), Hash(v.Program.Dxbc), Hash(envelope.Dxbc)), v.Layout.Structured,
                            v.TopologyCorrection == null ? null : new OriginalSpiPipelineTopologyApproximation(v.Index, Hash(v.Program.Dxbc), Hash(envelope.Dxbc),
                                v.TopologyCorrection.Report.ChangedOriginalInstructionOffsets),
                            v.StaticPair == null || v.Stage != 3 ? null : new OriginalSpiPipelineHullCameraCorrection(v.StaticMono.Index,
                                Hash(v.StaticMono.Program.Dxbc), Hash(v.Program.Dxbc), Hash(envelope.Dxbc), v.StaticPair.Fields),
                            v.NativeFreeStatic ? new OriginalSpiPipelineNativeFreeStaticCorrection(v.StaticMono.Index, Hash(v.StaticMono.Program.Dxbc),
                                Hash(v.Program.Dxbc), Hash(envelope.Dxbc)) : null,
                            v.PairedStaticGeometry ? new OriginalSpiPipelinePairedStaticGeometryCorrection(v.StaticMono.Index, output.Count - 1, originalPassHash,
                                Hash(v.StaticMono.Record.WriteToByteArray(false)), Hash(v.Record.WriteToByteArray(false)),
                                Hash(v.StaticMono.Program.Encode()), Hash(v.Program.Encode()), Hash(v.StaticMono.Program.Dxbc), Hash(v.Program.Dxbc),
                                Hash(envelope.Dxbc), v.PairedGeometryFields, v.Report.EyeInputRegister, v.Report.EyeOutputRegister)
                                { DeclaredLimitTermination = v.PairedDeclaredLimit
                                    ? new OriginalPairedStaticGeometryDeclaredLimit(v.Program.Dxbc, envelope.Dxbc) : null } : null)
                            { SourceControl = v.SourceControl ? new OriginalPipelineSourceControlData(output.Count - 1, originalPassHash,
                                Hash(v.Record.WriteToByteArray(false)), sourceControlTuples, v.SourceControlGeometryCorrection == null ? null
                                    : new OriginalPipelineSourceControlDeclaredLimit(v.Program.Dxbc, envelope.Dxbc)) : null } });
                    }
                    foreach (var tuple in completeTuples.Where(t => t.All(v => v.PairedStaticGeometry)))
                        OriginalPairedStaticGeometryReplay.Replay(Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[si], "m_Passes")[pi],
                            pass, original, output, tuple.Select(v => v.EmittedSource).ToArray(), schema);
                }
            }
            Require(geometryOwner, "Original SPI pipeline route requires a genuine geometry owner");
            RequireValid(covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count)), "Original pipeline has unreferenced target programs");
            requirements.Add(new ShaderRuntimeRequirement(independentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph", "OriginalSpiPipelineOwner",
                "UNFULFILLED original owner/dependency identity, lifetime, native stage selection and complete source draw delivery. Complete offline qualification supplies no native admission."));
            requirements.Add(new ShaderRuntimeRequirement("MaterialKeyword", Marker,
                "Consumer-owned SPI-only compatibility selection after every original pipeline input and draw obligation is independently fulfilled. Original MONO/SPI records remain unmarked and byte-identical."));
            storage.Write(output); VerifyPreservation(before, tree, schema.EntrySize, version);
            var report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count,
                new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), runtimeRequirements: requirements.AsReadOnly());
            OriginalPipelineSourceControlReplay.Verify(before, tree, report, version);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output, Report = report };
        }

        private static bool Compatible(Variant a, Variant b, List<Variant> variants)
        {
            var left = variants.Where(v => v.Stage == a.Stage).ToArray(); var right = variants.Where(v => v.Stage == b.Stage).ToArray();
            var global = new HashSet<string>(left.SelectMany(v => v.Global), StringComparer.Ordinal); global.IntersectWith(right.SelectMany(v => v.Global));
            var local = new HashSet<string>(left.SelectMany(v => v.Local), StringComparer.Ordinal); local.IntersectWith(right.SelectMany(v => v.Local));
            return a.Stereo == b.Stereo && a.Tier == b.Tier && Model(a.Program.ProgramType) == Model(b.Program.ProgramType)
                && Words(a.Global.Where(global.Contains)) == Words(b.Global.Where(global.Contains)) && Words(a.Local.Where(local.Contains)) == Words(b.Local.Where(local.Contains));
        }
        private static int Model(uint type) => type == 15 || type == 17 || type == 19 ? 4 : 5;
        private static string Hash(byte[] bytes)
        { using (var sha = System.Security.Cryptography.SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2"))); }
        private static string Words(IEnumerable<string> words) => string.Concat(words.OrderBy(w => w, StringComparer.Ordinal).Select(w => w.Length + ":" + w));
        private static bool IsStereo(string key) => key.StartsWith("STEREO_", StringComparison.Ordinal) || key.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || key.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);
        private static Dictionary<long, string> Names(AssetTypeValueField pass)
        {
            var names = new Dictionary<long, string>(); var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in Items(pass, "m_NameIndices"))
            { long index = Number(pair, "second"); string name = Text(pair, "first"); RequireValid(index >= 0 && index < int.MaxValue && name.Length > 0 && !names.ContainsKey(index) && values.Add(name), "Invalid original pipeline name table"); names.Add(index, name); }
            return names;
        }
        internal static void VerifyPreservation(AssetTypeValueField before, AssetTypeValueField after, int entrySize, string version)
        {
            ShaderProgramLayout.VerifyOtherBackends(before, after, entrySize, version);
            var restored = after.Clone();
            var a = Items(Field(before, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")).ToArray();
            var b = Items(Field(restored, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")).ToArray();
            RequirePreserved(a.Length == b.Length, "Original pipeline pass count changed");
            for (int n = 0; n < a.Length; n++)
            {
                var oldNames = Items(a[n], "m_NameIndices"); var newNames = Array(Field(b[n], "m_NameIndices"));
                RequirePreserved(newNames.Children.Count == oldNames.Count + (Number(a[n], "m_Type") == 0 && !OriginalProceduralSourceProfile.IsProgramless(a[n]) ? 1 : 0)
                    && oldNames.Zip(newNames.Children, (x, y) => x.WriteToByteArray(false).SequenceEqual(y.WriteToByteArray(false))).All(same => same), "Original pipeline name prefix changed");
                ReplaceArray(newNames, oldNames.Select(f => f.Clone()).ToList());
                foreach (var stage in Stages)
                {
                    var oldRecords = Items(Field(a[n], stage.Item1), "m_SubPrograms"); var newRecords = Array(Field(Field(b[n], stage.Item1), "m_SubPrograms"));
                    RequirePreserved(newRecords.Children.Count >= oldRecords.Count && oldRecords.Zip(newRecords.Children,
                        (x, y) => x.WriteToByteArray(false).SequenceEqual(y.WriteToByteArray(false))).All(same => same), "Original pipeline record occurrence changed");
                    ReplaceArray(newRecords, oldRecords.Select(f => f.Clone()).ToList());
                }
            }
            foreach (string field in new[] { "offsets", "compressedLengths", "decompressedLengths", "compressedBlob" })
            { var old = Field(before, field).Clone(); var current = Field(restored, field); current.Children = old.Children; current.Value = old.Value; }
            RequirePreserved(before.WriteToByteArray(false).SequenceEqual(restored.WriteToByteArray(false)), "Original pipeline nonprogram metadata/state changed");
        }
    }
}
