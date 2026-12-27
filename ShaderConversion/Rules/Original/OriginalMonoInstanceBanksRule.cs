using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Separate fallback: complete source-eye flat banks, unchanged original instance/base arrays.
    internal static class OriginalMonoInstanceBanksRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Stage
        {
            internal AssetTypeValueField Record, Records;
            internal UnityProgram Envelope;
            internal int Index, Kind, Tier;
            internal string[] Global, Local;
            internal bool RetainedStereo, SignatureOnlyInput, HasGeneratedLink, StaticStereoSelector;
            internal List<int> PairedOriginals = new List<int>();
            internal ProgramRetargetingPlan Plan;
            internal StageConversionResult Converted;
            internal List<OriginalSpsSourceBuffer> Buffers = new List<OriginalSpsSourceBuffer>();
            internal List<OriginalInstanceSourceArray> Arrays;
            internal List<OriginalSpsSourceTexture> Textures = new List<OriginalSpsSourceTexture>();
            internal IReadOnlyList<OriginalSpsSourceSampler> Samplers;
            internal LegacyVertexLightingProfile VertexLighting;
            internal MonoOriginalBufferBank[] Banks;
            internal string[] BankNames;
            internal List<int> Links = new List<int>();
            internal MonoToSpiNativeFieldsRule.Stage Native;
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, false);

        internal static ShaderRewrite PatchFlatSource(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, true);

        internal static ShaderRewrite PatchMixedSource(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, true, mixedSource: true);

        internal static ShaderRewrite PatchStaticStereoSource(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, true, staticStereoSource: true);

        internal static ShaderRewrite PatchMultipassSource(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, false, true);

        internal static ShaderRewrite PatchSignatureOnlySource(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchCore(tree, version, addTags, context, false, false, true);

        internal static ShaderRewrite PatchTypedNativeCohorts(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
            => PatchTypedNativeCohortsCore(tree, version, addTags, context, false);

        internal static ShaderRewrite PatchStandaloneTypedNativeCohorts(AssetTypeValueField tree, string version, bool addTags)
            => PatchTypedNativeCohortsCore(tree, version, addTags, null, true);

        private static ShaderRewrite PatchTypedNativeCohortsCore(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context, bool standalone)
        {
            var original = tree.Clone();
            try { return PatchCore(tree, version, addTags, context, false, true, typedNativeCohorts: true, standalone: standalone); }
            catch (UnsupportedShaderException ordinary)
            {
                Restore();
                try { return PatchCore(tree, version, addTags, context, false, true, signatureOnlySource: true, typedNativeCohorts: true, standalone: standalone); }
                catch (UnsupportedShaderException signature)
                {
                    Restore();
                    throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("MONO native cohorts", ordinary),
                        new ShaderRuleAttempt("signature-only MONO native cohorts", signature));
                }
                catch { Restore(); throw; }
            }
            catch { Restore(); throw; }

            void Restore()
            {
                var restored = original.Clone();
                tree.Children = restored.Children; tree.Value = restored.Value;
            }
        }

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context, bool flatSource, bool multipassSource = false, bool signatureOnlySource = false, bool typedNativeCohorts = false, bool staticStereoSource = false, bool mixedSource = false, bool standalone = false)
        {
            RequireValid(standalone ? context == null && typedNativeCohorts : context != null,
                "Original MONO instance banks require a qualified standalone cohort or bound offline graph owner");
            if (standalone) ShaderDependencyRequirements.RequireStandalone(tree, version);
            else context.Validate(tree, version);
            var originalStaticTree = staticStereoSource || mixedSource ? tree.Clone() : null;
            bool retainedSpi = false;
            Require(!addTags, "Original MONO instance banks preserve authored routing tags");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer && (flatSource || multipassSource || schema.HasLocalKeywordArrays), "Original MONO instance banks require recognized non-player local-keyword storage");
            if (typedNativeCohorts)
                Require(schema.EntrySize == 12 && schema.HasLocalKeywordArrays && schema.HasProceduralFlag && !schema.IsPlayer,
                    "Typed native cohorts require the complete local-keyword source schema");
            string keywordField = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(!standalone || subs.Count == 1 && Items(subs[0], "m_Passes").Count <= 2
                && StructuralShaderRule.HasOriginalObjectInstancingLabel(tree),
                "Standalone typed MONO cohorts require an object-instanced primary pass with at most one additional light pass");
            Require((multipassSource ? subs.Count > 0 : subs.Count == 1)
                && subs.All(sub => Items(sub, "m_Passes").Count > 0 && (flatSource || multipassSource || Items(sub, "m_Passes").Count == 1)), "Original MONO instance banks require one ordinary source pass");
            Require(!typedNativeCohorts || subs.Count <= 64 && subs.All(sub => Items(sub, "m_Passes").Count <= 64),
                "Typed native cohorts require bounded original subshader/pass tables");
            var storage = ShaderProgramLayout.Read(tree, schema.EntrySize, version);
            Require(!typedNativeCohorts || !storage.IsMixed, "Typed native cohorts require the complete original D3D11 backend");
            var original = storage.TargetPrograms; var output = new List<byte[]>(original);
            var envelopes = original.Select(UnityProgram.Parse).ToArray();
            foreach (var envelope in envelopes) RequireValid(schema.SupportsEnvelope(envelope.Version), "Original MONO instance bank envelope/schema mismatch");
            RequirePreserved(envelopes.Select(envelope => envelope.Encode()).Zip(original, (a, b) => a.SequenceEqual(b)).All(same => same),
                "Original MONO instance bank envelopes do not round-trip");
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            var nativeProperties = typedNativeCohorts
                ? ShaderMaterialProperties.Read(Items(Field(form, "m_PropInfo"), "m_Props"), version) : null;
            var reports = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            var covered = new HashSet<int>(); bool hasTypedCamera = false;
            for (int subshaderIndex = 0; subshaderIndex < subs.Count; subshaderIndex++)
            {
                var passes = Items(subs[subshaderIndex], "m_Passes");
                bool standalonePair = standalone && passes.Count == 2;
                for (int passIndex = 0; passIndex < passes.Count; passIndex++)
                {
                    var pass = passes[passIndex];
                    if (!standalone && (flatSource || multipassSource) && Number(pass, "m_Type") == 2)
                    {
                        LegacyCapturePassProfile.RequireCapture(pass, schema.EntrySize);
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalPairedCapture", Text(pass, "m_TextureName"),
                            "UNFULFILLED exact original ordered capture side effect, prior pixels, source viewport/eye association, native captured resource views/samplers, producer ownership and lifetime. Preserve the complete capture pass verbatim. No replacement capture, packed-coordinate alias, host framebuffer or scheduler is supplied.", subshaderIndex, passIndex));
                        continue;
                    }
                    Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == ""
                        && Text(pass, "m_TextureName") == "" && !LegacyUnlitRule.HasProceduralInstancingVariant(pass),
                        "Original MONO instance banks exclude capture, UsePass and procedural ownership");
                    var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                        .Where(pair => Text(pair, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(pair => Text(pair, "second").ToUpperInvariant()).ToArray();
                    Require(modes.Length <= 1 && (modes.Length == 0 || modes[0] == "" || modes[0] == "FORWARDBASE" || modes[0] == "ALWAYS"
                        || (flatSource || multipassSource) && (modes[0] == "VERTEX" || modes[0] == "VERTEXLM" || modes[0] == "VERTEXLMRGBM")
                        || multipassSource && (modes[0] == "FORWARDADD" || modes[0] == "SHADOWCASTER" || modes[0] == "DEFERRED" || modes[0] == "META"
                            || modes[0] == "PREPASSBASE" || modes[0] == "PREPASSFINAL")),
                        "Original MONO instance banks require an ordinary view-camera pass role");
                    foreach (string stage in schema.EntrySize == 8 ? new[] { "progGeometry", "progHull", "progDomain" }
                        : new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        Require(!storage.TargetRecords(pass, stage).Any(), "Original MONO instance banks exclude stage " + stage);
                    if (standalonePair)
                        Require(modes.Length == 1 && modes[0] == (passIndex == 0 ? "FORWARDBASE" : "FORWARDADD"),
                            "Standalone paired MONO passes require ForwardBase followed by ForwardAdd");
                    bool typedCameraPass = subshaderIndex == 0 && (modes.Length == 0 || modes[0] == "" || modes[0] == "FORWARDBASE" || modes[0] == "ALWAYS");
                    bool typedOrdinaryPass = typedCameraPass || subshaderIndex == 0 && modes.SingleOrDefault() == "FORWARDADD";
                    var names = Array(Field(pass, "m_NameIndices")); var map = new Dictionary<long, string>();
                    foreach (var pair in names.Children)
                    {
                        long index = Number(pair, "second"); string name = Text(pair, "first");
                        RequireValid(index >= 0 && index <= ushort.MaxValue && !map.ContainsKey(index) && !map.ContainsValue(name), "Invalid original MONO instance bank name table");
                        map.Add(index, name);
                    }
                    Require(map.Count > 0 && !map.Values.Contains(Marker), "Original MONO instance banks require an original name table");
                    Require(names.Children.Select(pair => Text(pair, "first")).SequenceEqual(map.Values.OrderBy(name => name, StringComparer.Ordinal)),
                        "Original MONO instance bank name table is not canonical");
                    string Name(long index) { RequireValid(map.TryGetValue(index, out var name), "Missing original MONO instance bank name"); return name; }
                    long next = map.Keys.Max() + 1;
                    long Index(string name)
                    {
                        var existing = map.SingleOrDefault(pair => pair.Value == name); if (existing.Value != null) return existing.Key;
                        RequireLimit(next <= ushort.MaxValue, "Original MONO instance bank name limit"); long index = next++;
                        AppendPair(names, name, checked((int)index)); map.Add(index, name); return index;
                    }
                    var stages = new List<Stage>(); var retainedSpiStages = new List<Stage>();
                    foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
                    foreach (var record in storage.TargetRecords(pass, stage.Item1))
                    {
                        int index = checked((int)Number(record, "m_BlobIndex"));
                        RequireValid(index >= 0 && index < envelopes.Length, "Invalid original MONO instance bank program index"); covered.Add(index);
                        var envelope = envelopes[index];
                        var global = Items(record, keywordField).Select(keyword => Number(keyword)).ToArray();
                        var local = schema.EntrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(keyword => Number(keyword)).ToArray();
                        RequireValid(global.Distinct().Count() == global.Length && local.Distinct().Count() == local.Length, "Duplicate original MONO instance bank selector");
                        RequireLimit(global.Length + local.Length < 255, "Original MONO instance bank compatibility keyword limit");
                        var g = global.Select(Name).ToArray(); var l = local.Select(Name).ToArray();
                        Require(!g.Concat(l).Any(keyword => keyword == Marker || keyword == Spi && !staticStereoSource && !mixedSource || keyword == "UNITY_SINGLE_PASS_STEREO" && (!signatureOnlySource || standalonePair)
                            || keyword == "STEREO_MULTIVIEW_ON" || keyword == "STEREO_CUBEMAP_RENDER_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON")
                            && !l.Contains("INSTANCING_ON") && (!staticStereoSource || !l.Contains(Spi)) && (!signatureOnlySource || !l.Contains("UNITY_SINGLE_PASS_STEREO")), "Original MONO instance banks exclude other stereo/instance mechanisms");
                        bool instanced = g.Contains("INSTANCING_ON");
                        Require(!flatSource || !instanced, "Original flat MONO banks reject source instancing selectors");
                        Require(!instanced || Field(pass, "m_HasInstancingVariant").AsBool, "Original MONO instance selector lacks ordinary pass capability");
                        long type = Number(record, "m_GpuProgramType");
                        Require(type == (stage.Item2 == 1 ? 15 : 17) || type == (stage.Item2 == 1 ? 16 : 18), "Original MONO instance banks require original SM4/SM5 stages");
                        int tier = checked((int)Number(record, "m_ShaderHardwareTier")); RequireValid(tier >= 0 && tier <= 3, "Invalid original MONO instance bank hardware tier");
                        RequireValid(envelope.ProgramType == type && envelope.Keywords.SequenceEqual(g) && envelope.LocalKeywords.SequenceEqual(l), "Original MONO instance bank metadata/envelope mismatch");
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                            "Original MONO instance bank bindings do not round-trip");
                        var item = new Stage { Record = record, Records = Array(Field(Field(pass, stage.Item1), "m_SubPrograms")), Envelope = envelope,
                            Index = index, Kind = stage.Item2, Tier = tier, Global = g, Local = l,
                            RetainedStereo = signatureOnlySource && g.Contains("UNITY_SINGLE_PASS_STEREO"), StaticStereoSelector = staticStereoSource && g.Contains(Spi) };
                        if (mixedSource && g.Contains(Spi))
                        {
                            item.Converted = OriginalMixedSpiRetention.Prove(record, Name, stage.Item2, envelope.Dxbc);
                            RequireValid(item.Converted.Report.VersionToken == ((uint)stage.Item2 << 16 | (uint)(type == 15 || type == 17 ? 0x40 : 0x50)),
                                "Mixed source retained SPI model disagrees with its metadata");
                            retainedSpiStages.Add(item); retainedSpi = true;
                            requirements.Add(OriginalMixedSpiRetention.Requirement(index, subshaderIndex, passIndex));
                            continue;
                        }
                        item.Plan = Plan(item, Name, properties, multipassSource ? pass : null, schema, signatureOnlySource);
                        Require(!flatSource || item.Plan.InstanceStage == null && item.Arrays.Count == 0,
                            "Original flat MONO banks reject native instance/base/array inputs");
                        var source = ProveSource(item);
                        // Native count assumptions must not narrow an already proved ordinary source.
                        if (source.RejectionKind == ProgramRejectionKind.Unsupported && multipassSource)
                        {
                            item.VertexLighting = LegacyVertexLightingProfile.CreateForOriginalBank(record, item.Kind,
                                version, pass, Name, properties.ContainsKey(LegacyVertexLightingProfile.CountSemantic),
                                schema, envelope.Version);
                            if (item.VertexLighting != null)
                            {
                                var plan = item.Plan;
                                item.Plan = new ProgramRetargetingPlan(plan.Stage, plan.Buffers, plan.Textures, plan.Samplers,
                                    plan.EyeLocations, plan.StereoBuffer, plan.StereoRows, plan.ForwardEye, plan.StereoInstancing,
                                    plan.PerEyeScalarTail, new[] { item.VertexLighting.CountRange }, plan.ObjectInstancing,
                                    plan.InstanceStage, plan.ProceduralParticle);
                                source = ProveSource(item);
                            }
                        }
                        RequireProgram(source.RejectionKind, "Original MONO instance bank source: " + string.Join("; ", source.Diagnostics));
                        RequireValid(source.Report.VersionToken == ((uint)stage.Item2 << 16 | (uint)(type == 15 || type == 17 ? 0x40 : 0x50)),
                            "Original MONO instance bank source model disagrees with its metadata");
                        RequirePreserved(source.Program.SequenceEqual(envelope.Dxbc), "Original MONO instance bank source changed");
                        item.Converted = item.RetainedStereo || staticStereoSource && !item.StaticStereoSelector ? source
                            : item.SignatureOnlyInput ? D3D11OriginalSignatureOnlyInstanceSource.ConvertOriginalInstanceBanks(envelope.Dxbc, item.Plan, item.Banks)
                            : flatSource || (multipassSource || signatureOnlySource) && item.Plan.InstanceStage == null
                                ? D3D11MonoToSpiRetargeter.ConvertOriginalBanks(envelope.Dxbc, item.Plan, item.Banks)
                                : D3D11MonoToSpiRetargeter.ConvertOriginalInstanceBanks(envelope.Dxbc, item.Plan, item.Banks);
                        RequireProgram(item.Converted.RejectionKind, "Original MONO instance paired banks: " + string.Join("; ", item.Converted.Diagnostics));
                        if (item.Kind == 1 && !item.RetainedStereo && (!staticStereoSource || item.StaticStereoSelector)) item.Converted = D3D11OriginalSourceViewport.Convert(item.Converted);
                        RequireProgram(item.Converted.RejectionKind, "Original MONO instance bank viewports: " + string.Join("; ", item.Converted.Diagnostics));
                        item.BankNames = item.Banks.Select(bank => "AssetPipelineOriginalMonoBank_" + bank.SourceRegister + "_" + bank.OriginalRows).ToArray();
                        foreach (var name in item.BankNames) Require(!map.Values.Contains(name), "Original MONO instance added bank name conflicts with source ownership");
                        stages.Add(item);
                    }
                    Require(stages.Count > 0, "Original MONO instance banks require complete source record coverage");
                    Require(!signatureOnlySource || stages.Any(stage => stage.SignatureOnlyInput && !stage.RetainedStereo),
                        "Signature-only MONO source route requires an actually proved unused instance tail");
                    string Selector(Stage stage) => Model(stage) + ":" + stage.Tier + ":" + string.Join(",", stage.Global.OrderBy(k => k, StringComparer.Ordinal)) + "|" + string.Join(",", stage.Local.OrderBy(k => k, StringComparer.Ordinal));
                    foreach (var group in stages.Concat(retainedSpiStages).GroupBy(stage => stage.Kind + ":" + Selector(stage)))
                    {
                        var first = group.First();
                        Require(group.All(stage => stage.Record.WriteToByteArray(false).SequenceEqual(first.Record.WriteToByteArray(false))
                            && original[stage.Index].SequenceEqual(original[first.Index])), "Original MONO instance bank selector has conflicting metadata or envelope");
                    }
                    if (mixedSource)
                    {
                        string Family(Stage stage) => stage.Kind + ":" + Model(stage) + ":" + stage.Tier + ":"
                            + string.Join(",", stage.Global.Where(key => key != Spi).OrderBy(key => key, StringComparer.Ordinal))
                            + "|" + string.Join(",", stage.Local.OrderBy(key => key, StringComparer.Ordinal));
                        var families = new HashSet<string>(stages.Select(Family), StringComparer.Ordinal);
                        Require(retainedSpiStages.All(stage => families.Contains(Family(stage))),
                            "Mixed source SPI retention requires an exact original MONO model/tier/feature counterpart");
                    }
                    if (staticStereoSource)
                    {
                        Require(stages.Any(stage => stage.StaticStereoSelector), "Static stereo banks require stored stereo selectors");
                        string PairKey(Stage stage) => stage.Kind + ":" + Model(stage) + ":" + stage.Tier + ":"
                            + string.Join(",", stage.Global.Where(k => k != Spi).OrderBy(k => k, StringComparer.Ordinal)) + "|"
                            + string.Join(",", stage.Local.OrderBy(k => k, StringComparer.Ordinal));
                        foreach (var stereo in stages.Where(stage => stage.StaticStereoSelector))
                        {
                            var partners = stages.Where(stage => !stage.StaticStereoSelector && PairKey(stage) == PairKey(stereo)).ToArray();
                            Require(partners.Length > 0, "Static stereo source lacks its exact MONO selector cohort");
                            foreach (var mono in partners)
                            {
                                Require(OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(mono.Envelope, stereo.Envelope),
                                    "Static stereo pair changes its complete channel/header envelope");
                                var fields = OriginalStaticStereoSourceProfile.Read(mono.Buffers, stereo.Buffers, mono.Textures, stereo.Textures);
                                var paired = D3D11OriginalStaticSourcePair.Validate(mono.Envelope.Dxbc, mono.Plan, stereo.Envelope.Dxbc, stereo.Plan, fields);
                                RequireProgram(paired.RejectionKind, "Static stereo source pair: " + string.Join("; ", paired.Diagnostics));
                                stereo.PairedOriginals.Add(mono.Index); mono.PairedOriginals.Add(stereo.Index);
                            }
                        }
                        Require(stages.All(stage => stage.PairedOriginals.Count > 0), "Static stereo bank source has an unpaired selector");
                    }
                    var vertices = stages.Where(stage => stage.Kind == 1).ToArray(); var fragments = stages.Where(stage => stage.Kind == 0).ToArray();
                    var commonGlobal = new HashSet<string>(vertices.SelectMany(stage => stage.Global), StringComparer.Ordinal); commonGlobal.IntersectWith(fragments.SelectMany(stage => stage.Global));
                    var commonLocal = new HashSet<string>(vertices.SelectMany(stage => stage.Local), StringComparer.Ordinal); commonLocal.IntersectWith(fragments.SelectMany(stage => stage.Local));
                    string Join(Stage stage) => Model(stage) + ":" + stage.Tier + ":" + string.Join(",", stage.Global.Where(commonGlobal.Contains).OrderBy(k => k, StringComparer.Ordinal))
                        + "|" + string.Join(",", stage.Local.Where(commonLocal.Contains).OrderBy(k => k, StringComparer.Ordinal));
                    if (typedNativeCohorts)
                        foreach (var component in stages.GroupBy(Join))
                        {
                            // Every possible opposite-stage link shares this projected selector.
                            // A rejected stage keeps the entire connected component opaque.
                            bool typed = typedOrdinaryPass && component.All(stage => !stage.RetainedStereo)
                                && TryQualifyNativeComponent(component.ToArray(), Name, nativeProperties);
                            hasTypedCamera |= typed && typedCameraPass;
                        }
                    // Only take ownership of paired passes when the private base can
                    // separate every ordinary stage from its object-instanced siblings.
                    if (standalonePair && passIndex == 0)
                        Require(stages.All(stage => (stage.Native == null) == stage.Global.Contains("INSTANCING_ON"))
                            && vertices.Any(stage => stage.Native == null) && fragments.Any(stage => stage.Native == null),
                            "Paired primary requires complete ordinary and held object-instanced stages");
                    foreach (var vertex in vertices)
                    foreach (var fragment in fragments.Where(fragment => Join(vertex) == Join(fragment)))
                    {
                        var proof = vertex.SignatureOnlyInput
                            ? D3D11OriginalSignatureOnlyInstanceSource.ValidateOriginalLink(vertex.Envelope.Dxbc, vertex.Plan, fragment.Envelope.Dxbc, fragment.Plan)
                            : vertex.Plan.InstanceStage != null && fragment.Plan.InstanceStage == null
                            ? D3D11ProgramRetargeter.ValidateOriginalVertexInstanceStaticFragmentLink(vertex.Envelope.Dxbc, vertex.Plan, fragment.Envelope.Dxbc, fragment.Plan)
                            : vertex.Plan.InstanceStage != null || fragment.Plan.InstanceStage != null
                            ? D3D11ProgramRetargeter.ValidateOriginalInstanceLink(vertex.Envelope.Dxbc, vertex.Plan, fragment.Envelope.Dxbc, fragment.Plan)
                            : D3D11ProgramRetargeter.ValidateOriginalSourceStaticLink(vertex.Envelope.Dxbc, vertex.Plan, fragment.Envelope.Dxbc, fragment.Plan);
                        RequireProgram(proof.RejectionKind, "Original MONO instance bank source link: " + string.Join("; ", proof.Diagnostics));
                        if (typedNativeCohorts)
                        {
                            Require((vertex.Native == null) == (fragment.Native == null), "Mixed typed/opaque source link is not qualified");
                            if (vertex.Native != null)
                            {
                                proof = D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Envelope.Dxbc, vertex.Native.Plan, fragment.Envelope.Dxbc, fragment.Native.Plan);
                                RequireProgram(proof.RejectionKind, "Typed native cohort original link: " + string.Join("; ", proof.Diagnostics));
                            }
                        }
                        if (!vertex.RetainedStereo && !fragment.RetainedStereo && (!staticStereoSource || vertex.StaticStereoSelector && fragment.StaticStereoSelector))
                        {
                            proof = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(vertex.Converted.Program, fragment.Converted.Program);
                            RequireProgram(proof.RejectionKind, "Original MONO instance bank generated link: " + string.Join("; ", proof.Diagnostics));
                            vertex.HasGeneratedLink = fragment.HasGeneratedLink = true;
                        }
                        vertex.Links.Add(fragment.Index); fragment.Links.Add(vertex.Index);
                    }
                    Require(stages.All(stage => stage.Links.Count > 0), "Original MONO instance bank stage lacks a proved source producer or consumer");
                    Require(!signatureOnlySource || stages.Where(stage => !stage.RetainedStereo).All(stage => stage.HasGeneratedLink),
                        "Signature-only MONO derivative lacks a proved generated opposite-stage producer or consumer");
                    Require(!staticStereoSource || stages.Where(stage => stage.StaticStereoSelector).All(stage => stage.HasGeneratedLink),
                        "Static stereo derivative lacks a complete generated stage link");
                    long spi = Index(Spi), marker = Index(Marker);
                    foreach (var stage in stages)
                    {
                        if (stage.RetainedStereo)
                        {
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedRetainedOriginalSpsSource", "OriginalProgram" + stage.Index,
                                "UNFULFILLED exact original SPS selector, camera/eye words, whole native buffers, instance arrays, resources, packed-coordinate/viewports, pass selection, state, geometry, dispatch and producer lifetime. This stored cohort remains byte-identical and unmarked; no SPS executable or native delivery is synthesized. Its signature-only instance tail, when present, has no original declaration/read/base/carrier and supplies no logical instance semantics. Original array element0 stays fixed. No native provider, renderer, source camera interpretation or runtime admission is supplied.", subshaderIndex, passIndex)
                                { OriginalInstanceSource = new OriginalInstanceSourceData(new OriginalSpsSourceData(stage.Index, stage.Kind, false,
                                    stage.Buffers.AsReadOnly(), stage.Textures.AsReadOnly(), stage.Samplers,
                                    stage.Links.Distinct().OrderBy(index => index).ToList().AsReadOnly()), stage.Plan.InstanceStage, stage.Arrays.AsReadOnly()) });
                            continue;
                        }
                        if (flatSource || multipassSource || signatureOnlySource) RequireLimit(output.Count < UnityProgramTable.MaximumOutputProgramCount,
                            "Original flat MONO bank output exceeds the program budget");
                        var record = stage.Record.Clone(); var envelope = stage.Envelope.Clone();
                        if (stage.Native != null) MonoToSpiNativeFieldsRule.AddNativeCohortMetadata(record, envelope, stage.Native, Index);
                        for (int i = 0; stage.Native == null && (!staticStereoSource || stage.StaticStereoSelector) && i < stage.Banks.Length; i++)
                        {
                            var bank = stage.Banks[i];
                        envelope.Bindings = bank.TargetRegister == bank.SourceRegister
                            ? ReplaceBank(envelope.Bindings, bank, stage.BankNames[i], stage.Buffers.Single(buffer => buffer.Register == bank.SourceRegister).Layout.SourceBufferName)
                            : AppendBank(envelope.Bindings, bank, stage.BankNames[i]);
                            AddBankMetadata(record, stage.Banks[i], stage.BankNames[i], Index);
                        }
                        CompleteRecord(record, envelope, stage.Converted.Program, stage.Kind == 1, output.Count, keywordField,
                            spi, marker, staticStereoSource, stage.StaticStereoSelector);
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original MONO instance added bank bindings differ");
                        ReplaceArray(stage.Records, stage.Records.Children.Concat(new[] { record }).ToList());
                        stage.Converted.Report.AssociatePrograms(stage.Index, stage.Envelope.Dxbc, stage.Converted.Program);
                        output.Add(envelope.Encode()); reports.Add(stage.Converted.Report);
                        if (staticStereoSource)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalStaticStereoSource", "OriginalProgram" + stage.Index,
                                "UNFULFILLED exact original static MONO/stereo source correspondence, per-eye native buffer bits and viewport/target/clip/depth/stencil conventions. Every paired source instruction is identical after complete typed native address associations. Original programs and selectors remain intact. Compatibility MONO copies remain unchanged; compatibility stereo copies add raw per-eye banks, physical parity, rasterizer layer and vertex viewport routing. This does not infer an offscreen pass, supply native values, or admit runtime drawing.", subshaderIndex, passIndex)
                                { OriginalStaticStereoSource = new OriginalStaticStereoSourceData(stage.Index, output.Count - 1, stage.Kind,
                                    stage.StaticStereoSelector, stage.PairedOriginals.Distinct().OrderBy(index => index).ToArray(),
                                    stage.Links.Distinct().OrderBy(index => index).ToArray(), stage.Buffers.AsReadOnly(), stage.Textures.AsReadOnly(),
                                    stage.StaticStereoSelector ? stage.Banks : new MonoOriginalBufferBank[0],
                                    stage.StaticStereoSelector ? stage.BankNames : new string[0], stage.Samplers) });
                        if (typedNativeCohorts)
                            requirements.Add(new ShaderRuntimeRequirement("OriginalMonoCohortAssociation", "OriginalProgram" + stage.Index,
                                "Exact original-to-compatibility stage association. Typed cohorts retain native-field and original producer obligations. Opaque cohorts retain complete source pass/buffer/instance obligations and remain unsupported by the controlled static viewer.", subshaderIndex, passIndex)
                                { NativeMonoCohort = new NativeMonoCohortData(stage.Index, stage.Kind, output.Count - 1,
                                    stage.Records.Children.Count - 1, stage.Native != null, stage.Links.Distinct().OrderBy(index => index).ToArray(),
                                    NativeMonoCohortData.Hash(stage.Record.WriteToByteArray(false)), NativeMonoCohortData.Hash(record.WriteToByteArray(false)),
                                    NativeMonoCohortData.Hash(original[stage.Index]), NativeMonoCohortData.Hash(output[output.Count - 1])) });
                        if (stage.Native != null)
                            requirements.AddRange(MonoToSpiNativeFieldsRule.NativeCohortRequirements(stage.Native, Name, nativeProperties, passIndex));
                        if (stage.VertexLighting != null)
                            requirements.Add(stage.VertexLighting.OriginalBankRequirement(stage.Index, subshaderIndex, passIndex));
                        for (int i = 0; !staticStereoSource && stage.Native == null && i < Math.Max(1, stage.Banks.Length); i++)
                            requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalMonoInstanceBanks", "OriginalProgram" + stage.Index,
                                ((flatSource || (multipassSource || signatureOnlySource) && stage.Plan.InstanceStage == null)
                                    ? "UNFULFILLED complete original left/right source-eye native flat groups, including every unread word, numeric bit, padding and property override, and bit-identical original resource views/samplers across paired draws. This source stage has no instance/base/array mechanism; no logical instance or source SPS record is synthesized. Supply exact original per-eye source viewports, clip/depth/scissor/sample conventions, target/state/keyword selection, draw geometry, producer ownership and lifetime. Generated VS viewport/layer E requires native OPTIONS3 support. Preserve original programs, selectors, properties, pass scheduling and source calculations. No host semantic, default, AudioLink/render-texture producer, generic provider or runtime admission is supplied."
                                    : stage.SignatureOnlyInput
                                    ? "UNFULFILLED complete original left/right source-eye flat groups, including all unread words, numeric bits, padding and property overrides; identical original resource views/samplers across paired draws. Preserve the complete original fixed element0 matrix array and both unread matrix/element regions. The original unused instance signature has no declaration/read/base/carrier. The derivative activates its exact UInt32.x slot solely for physical eye E=P&1; no logical P>>1, source base or instance-dependent array address is inferred. Supply exact source eye/viewports, clip/depth/scissor/sample conventions, target/state/keyword selection, draw geometry, paired dispatch, native OPTIONS3, producer ownership and lifetime. Preserve every original program, selector, property, pass, dependency and calculation. No host semantics, native provider, renderer or runtime admission is supplied."
                                    : "UNFULFILLED complete original left/right source-eye flat groups, including every unread word, numeric bit, padding and property override. Bank only the declared complete flat groups; preserve original instance/base/array groups and every original native resource view/sampler bit-identically across paired draws. Vertex physical P becomes logical V=P>>1 before unchanged Q=V+B, strides and original element bounds; original flat fragment V is never divided again. Supply exact original per-eye source viewports, clip/depth/scissor/sample conventions, target/state/keyword selection, draw geometry, producer ownership and lifetime. Generated VS viewport/layer E requires native OPTIONS3 support. Preserve every original program, selector, property, pass, dependency and source calculation. No host semantic, default, AudioLink/render-texture producer, generic native provider, renderer or runtime admission is supplied.")
                                    + (stage.Banks.Length != 0 && stage.Banks[i].TargetRegister == stage.Banks[i].SourceRegister
                                        ? " This generated raw bank replaces its own original declaration/binding at the same slot. Supply the private raw-bank binding only for this generated stage, retaining complete original source groups as input evidence; never bind both original and paired groups to that slot or substitute native aliases."
                                        : ""), subshaderIndex, passIndex)
                                { OriginalMonoInstanceBank = new OriginalMonoInstanceBankData(stage.Index, stage.Kind, stage.Plan.InstanceStage, stage.Buffers.AsReadOnly(), stage.Arrays.AsReadOnly(), stage.Textures.AsReadOnly(),
                                    stage.Links.Distinct().OrderBy(index => index).ToList().AsReadOnly(), stage.Banks.Length == 0 ? null : stage.Banks[i], stage.Banks.Length == 0 ? null : stage.BankNames[i], stage.Samplers,
                                    stage.Plan.SignedScalarInputRanges) });
                    }
                    ReplaceArray(names, names.Children.OrderBy(pair => Text(pair, "first"), StringComparer.Ordinal).ToList());
                    if (multipassSource && modes.SingleOrDefault() == "DEFERRED") requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalDeferredTargets", "DEFERRED",
                        "UNFULFILLED exact original MRT count/formats/encoding, blend/write/depth/clear state, source eye/viewports and subsequent original lighting interpretation. Retain each original output and computation; no host GBuffer mapping, target producer or native deferred renderer is supplied.", subshaderIndex, passIndex));
                    if (multipassSource && (modes.SingleOrDefault() == "PREPASSBASE" || modes.SingleOrDefault() == "PREPASSFINAL"))
                        requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalLightPrepassTargets", modes.Single(),
                            "UNFULFILLED exact original light-prepass target count, formats, channel/normal/depth encodings, light accumulation texture, reconstruction and ordered source pass/eye scheduling. Preserve all original outputs, computations, resource identities and render states. No host target, URP GBuffer interpretation, light-buffer producer or native light-prepass renderer is supplied.", subshaderIndex, passIndex));
                    if (flatSource || multipassSource) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalMonoSourcePassDraw", modes.SingleOrDefault() ?? "",
                        "UNFULFILLED exact original pass selection, whole multipass order, render state/targets/depth, source lighting/lightmap roles, eye/viewports, geometry, resource producers and native lifetime. Preserve every original tag/state and vertex-lighting/lightmap calculation; no host lighting interpretation, pass scheduler or native renderer is supplied.", subshaderIndex, passIndex));
                }
            }
            Require(!typedNativeCohorts || hasTypedCamera,
                "Typed native cohorts require a proved primary camera component");
            Require(covered.Count == original.Count, "Original MONO instance banks require complete source record coverage");
            Require(!mixedSource || retainedSpi, "Mixed source banks require an actual retained SPI selector");
            storage.Write(output);
            if (standalone)
                requirements.Add(new ShaderRuntimeRequirement("StandaloneTypedMonoCameraSource", "INSTANCING_ON",
                    "Retains the complete authored variants. A separate private camera Shader may select only a proved typed non-object-instanced cohort.", 0, 0));
            if (mixedSource) OriginalMixedSpiRetention.VerifyOriginals(originalStaticTree, tree);
            if (staticStereoSource) VerifyStaticOriginals(originalStaticTree, tree);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output, Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count,
                output.Count, new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), requirements.AsReadOnly()) };
        }

        internal static void CompleteRecord(AssetTypeValueField record, UnityProgram envelope, byte[] program, bool vertex,
            int outputIndex, string keywordField, long spi, long marker, bool staticStereoSource = false, bool staticStereoSelector = false)
        {
            var addedKeywords = staticStereoSource ? new[] { Marker } : new[] { Spi, Marker };
            var addedIndices = staticStereoSource ? new[] { marker } : new[] { spi, marker };
            envelope.Dxbc = program; envelope.Keywords = envelope.Keywords.Concat(addedKeywords).ToArray();
            var keywords = Array(Field(record, keywordField)); var template = keywords.TemplateField.Children[1];
            ReplaceArray(keywords, keywords.Children.Concat(addedIndices.Select(index => new AssetTypeValueField { TemplateField = template,
                Value = new AssetTypeValue(checked((ushort)index)), Children = new List<AssetTypeValueField>() })).ToList());
            SetNumber(Field(record, "m_BlobIndex"), outputIndex);
            if (!staticStereoSource || staticStereoSelector)
                SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | 1L << 11 | (vertex ? 1L << 21 : 0));
        }

        private static void VerifyStaticOriginals(AssetTypeValueField before, AssetTypeValueField after)
        {
            var oldPasses = Items(Field(before, "m_ParsedForm"), "m_SubShaders").SelectMany(sub => Items(sub, "m_Passes")).ToArray();
            var newPasses = Items(Field(after, "m_ParsedForm"), "m_SubShaders").SelectMany(sub => Items(sub, "m_Passes")).ToArray();
            RequirePreserved(oldPasses.Length == newPasses.Length, "Static stereo source pass count changed");
            for (int pass = 0; pass < oldPasses.Length; pass++)
            {
                var oldNames = Items(oldPasses[pass], "m_NameIndices"); var newNames = Items(newPasses[pass], "m_NameIndices");
                RequirePreserved(oldNames.All(name => newNames.Count(candidate => candidate.WriteToByteArray(false).SequenceEqual(name.WriteToByteArray(false))) == 1),
                    "Static stereo source name identity changed");
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var oldRecords = Items(Field(oldPasses[pass], stage), "m_SubPrograms");
                    var newRecords = Items(Field(newPasses[pass], stage), "m_SubPrograms");
                    RequirePreserved(newRecords.Count == 2 * oldRecords.Count && oldRecords.Zip(newRecords,
                        (a, b) => a.WriteToByteArray(false).SequenceEqual(b.WriteToByteArray(false))).All(same => same),
                        "Static stereo source record occurrence changed");
                }
            }
        }

        private static bool TryQualifyNativeComponent(Stage[] component, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            if (component.Any(stage => stage.Global.Contains("INSTANCING_ON"))) return false;
            var native = new Dictionary<Stage, MonoToSpiNativeFieldsRule.Stage>();
            try
            {
                foreach (var stage in component)
                    native.Add(stage, MonoToSpiNativeFieldsRule.PrepareNativeCohort(stage.Record, stage.Envelope, stage.Kind == 1, name, properties, retainMixedMaterialGroups: true));
                foreach (var vertex in component.Where(stage => stage.Kind == 1))
                foreach (var fragment in component.Where(stage => stage.Kind == 0))
                {
                    var proof = D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Envelope.Dxbc, native[vertex].Plan, fragment.Envelope.Dxbc, native[fragment].Plan);
                    RequireProgram(proof.RejectionKind, "Typed native component original link: " + string.Join("; ", proof.Diagnostics));
                    proof = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(native[vertex].Converted.Program, native[fragment].Converted.Program);
                    RequireProgram(proof.RejectionKind, "Typed native component generated link: " + string.Join("; ", proof.Diagnostics));
                }
            }
            catch (UnsupportedShaderException) { return false; }
            foreach (var stage in component)
            { stage.Native = native[stage]; stage.Converted = stage.Native.Converted; }
            return true;
        }

        private static uint Model(Stage stage) => stage.Converted.Report.VersionToken & 0xffffu;
        private static StageConversionResult ProveSource(Stage stage) => stage.SignatureOnlyInput
            ? D3D11OriginalSignatureOnlyInstanceSource.Preserve(stage.Envelope.Dxbc, stage.Plan)
            : D3D11ProgramRetargeter.Convert(stage.Envelope.Dxbc, stage.Plan);

        internal static bool HasOrdinarySourceProof(AssetTypeValueField record, UnityProgram envelope, int kind,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            AssetTypeValueField pass, ShaderSerializationSchema schema)
        {
            foreach (bool signatureOnly in new[] { false, true })
            {
                try
                {
                    var stage = new Stage { Record = record, Envelope = envelope, Kind = kind,
                        RetainedStereo = envelope.Keywords.Contains("UNITY_SINGLE_PASS_STEREO") };
                    stage.Plan = Plan(stage, name, properties, pass, schema, signatureOnly);
                    var source = ProveSource(stage);
                    if (source.Success) return source.Program.SequenceEqual(envelope.Dxbc);
                    if (source.RejectionKind != ProgramRejectionKind.Unsupported)
                        RequireProgram(source.RejectionKind, "Original bank unconditional source proof: " + string.Join("; ", source.Diagnostics));
                }
                catch (UnsupportedShaderException) { }
            }
            return false;
        }

        private static ProgramRetargetingPlan Plan(Stage stage, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            AssetTypeValueField sourcePass = null, ShaderSerializationSchema schema = null, bool signatureOnlySource = false)
        {
            var record = stage.Record;
            Require(Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0,
                "Original MONO instance banks exclude structured/UAV resources");
            stage.Samplers = OriginalSourceInlineSamplers.Read(record);
            var profile = signatureOnlySource
                ? OriginalInstanceSourceProfile.ReadWithSignatureOnlyInput(record, stage.Kind, name, properties, stage.Envelope.Dxbc)
                : OriginalInstanceSourceProfile.ReadMetadataOrMeasured(record, stage.Kind, false, name, properties, stage.Envelope.Dxbc);
            stage.Arrays = profile.Arrays; stage.SignatureOnlyInput = profile.SignatureOnlyInput;
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings"); var slots = new List<ConstantBufferSlot>();
            RequireValid(groups.Count == bindings.Count && groups.Select(group => Number(group, "m_NameIndex")).Distinct().Count() == groups.Count
                && bindings.Select(binding => Number(binding, "m_Index")).Distinct().Count() == bindings.Count, "Original MONO instance group/binding ownership differs");
            foreach (var group in groups)
            {
                var matches = bindings.Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(matches.Length == 1, "Original MONO instance group has ambiguous binding"); int slot = checked((int)Number(matches[0], "m_Index"));
                var array = stage.Arrays.SingleOrDefault(item => item.Register == slot);
                if (array != null) { slots.Add(new ConstantBufferSlot(slot, array.Layout.ByteSize / 16, array.Layout.ReadableMasks)); continue; }
                foreach (var matrix in Items(group, "m_MatrixParams")) RequireValid(Number(matrix, "m_Type") == 0, "Invalid original MONO instance matrix numeric type");
                var meta = sourcePass == null ? null : OriginalMonoSourceMetaControls.ReadIfPresent(record, group, sourcePass, stage.Kind, schema, name, stage.Envelope.Dxbc);
                if (meta != null)
                {
                    var masks = new int[meta.ByteSize / 16]; masks[stage.Kind == 1 ? 0 : 1] = 15;
                    slots.Add(new ConstantBufferSlot(slot, meta.ByteSize / 16, masks));
                    stage.Buffers.Add(new OriginalSpsSourceBuffer(slot, meta, false));
                }
                else
                {
                    var native = OriginalUnadmittedNativeBuffer.Read(group, name); slots.Add(new ConstantBufferSlot(slot, native.Buffer.ByteSize / 16, stage.RetainedStereo ? null : native.ReadableMasks));
                    stage.Buffers.Add(new OriginalSpsSourceBuffer(slot, native.Buffer, false));
                }
            }
            var banked = stage.Buffers.Where(buffer => buffer.Register != profile.Plan?.BaseBufferRegister).OrderBy(buffer => buffer.Register).ToArray();
            var free = Enumerable.Range(0, 15).Where(slot => slots.All(buffer => buffer.Register != slot)).ToArray();
            RequireLimit(banked.All(buffer => buffer.Layout.ByteSize / 16 <= 2048), "Original MONO instance banks exceed original buffer/slot limits");
            bool reuseSourceSlots = free.Length < banked.Length;
            stage.Banks = banked.Select((buffer, index) => reuseSourceSlots
                ? MonoOriginalBufferBank.ReuseSourceSlot(buffer.Register, buffer.Layout.ByteSize / 16)
                : new MonoOriginalBufferBank(buffer.Register, free[index], buffer.Layout.ByteSize / 16)).ToArray();
            var textures = new List<TextureSlot>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                int dimension = checked((int)Number(texture, "m_Dim")), slot = checked((int)Number(texture, "m_Index")), sampler = checked((int)Number(texture, "m_SamplerIndex"));
                Require(!Field(texture, "m_MultiSampled").AsBool && new[] { 2, 3, 4, 5 }.Contains(dimension), "Original MONO instance texture shape is unsupported");
                textures.Add(dimension == 5 ? TextureSlot.ForOriginalTexture2DArray(slot) : new TextureSlot(slot, dimension == 2 ? 3 : dimension == 3 ? 5 : 6));
                stage.Textures.Add(new OriginalSpsSourceTexture(name(Number(texture, "m_NameIndex")), slot, dimension, sampler));
            }
            return new ProgramRetargetingPlan(stage.Kind, slots, textures, stage.Textures.Select(texture => texture.SamplerRegister).Where(slot => slot >= 0)
                .Concat(stage.Samplers.Select(sampler => sampler.Register)).Distinct(),
                new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false, null,
                new SignedScalarInputRange[0], null, profile.Plan);
        }
        private static void AddBankMetadata(AssetTypeValueField record, MonoOriginalBufferBank bank, string semantic, Func<string, long> index)
        {
            var groups = Items(record, "m_ConstantBuffers").ToList(); var bindings = Items(record, "m_ConstantBufferBindings").ToList();
            var source = bindings.Single(b => Number(b, "m_Index") == bank.SourceRegister); var originalGroup = groups.Single(g => Number(g, "m_NameIndex") == Number(source, "m_NameIndex")); var group = originalGroup.Clone();
            var vectors = Array(Field(group, "m_VectorParams")); var template = vectors.TemplateField.Children[1];
            Require(template.Children.Select(c => c.Name).OrderBy(n => n).SequenceEqual(new[] { "m_ArraySize", "m_Dim", "m_Index", "m_NameIndex", "m_Type" })
                && template.Children.All(c => c.Type == (c.Name == "m_Type" || c.Name == "m_Dim" ? "SInt8" : "int")), "Original MONO instance raw bank schema differs");
            var raw = new AssetTypeValueField { TemplateField = template, Children = template.Children.Select(c => new AssetTypeValueField { TemplateField = c,
                Value = c.Type == "SInt8" ? new AssetTypeValue((sbyte)0) : new AssetTypeValue(0), Children = new List<AssetTypeValueField>() }).ToList() };
            SetNumber(Field(raw, "m_NameIndex"), index("RawWords")); SetNumber(Field(raw, "m_ArraySize"), 2 * bank.OriginalRows); SetNumber(Field(raw, "m_Dim"), 4); SetNumber(Field(raw, "m_Type"), 1);
            SetNumber(Field(group, "m_NameIndex"), index(semantic)); SetNumber(Field(group, "m_Size"), 32 * bank.OriginalRows);
            ReplaceArray(vectors, new List<AssetTypeValueField> { raw }); ReplaceArray(Array(Field(group, "m_MatrixParams")), new List<AssetTypeValueField>()); ReplaceArray(Array(Field(group, "m_StructParams")), new List<AssetTypeValueField>());
            var target = source.Clone(); SetNumber(Field(target, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(target, "m_Index"), bank.TargetRegister);
            if (bank.TargetRegister == bank.SourceRegister) { groups[groups.IndexOf(originalGroup)] = group; bindings[bindings.IndexOf(source)] = target; }
            else { groups.Add(group); bindings.Add(target); }
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), groups); ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), bindings);
        }
        private static byte[] ReplaceBank(byte[] original, MonoOriginalBufferBank bank, string semantic, string sourceName)
        {
            int cursor = 0;
            int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated source-slot bank envelope"); int value = BitConverter.ToInt32(original, cursor); cursor += 4; return value; }
            string ReadName()
            {
                int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid source-slot bank name");
                string value = new UTF8Encoding(false, true).GetString(original, cursor, count); cursor = (cursor + count + 3) & ~3;
                RequireValid(cursor <= original.Length, "Truncated source-slot bank name padding"); return value;
            }
            Integer(); int channels = Integer(); RequireValid(channels >= 0 && channels <= (original.Length - cursor) / 8, "Invalid source-slot bank channels"); cursor += channels * 8;
            int groups = Integer(), groupStart = -1, groupEnd = -1;
            for (int g = 0; g < groups; g++)
            {
                int start = cursor; string name = ReadName(); Integer(); int fields = Integer();
                for (int i = 0; i < fields; i++) { ReadName(); for (int word = 0; word < 6; word++) Integer(); }
                int structures = Integer();
                for (int i = 0; i < structures; i++) { ReadName(); Integer(); Integer(); Integer(); int members = Integer(); for (int m = 0; m < members; m++) { ReadName(); for (int word = 0; word < 6; word++) Integer(); } }
                if (name == sourceName) { RequireValid(groupStart < 0, "Duplicate source-slot bank group"); groupStart = start; groupEnd = cursor; }
            }
            int bindings = Integer(), bindingStart = -1, bindingEnd = -1;
            for (int i = 0; i < bindings; i++)
            {
                int start = cursor; string name = ReadName(); int kind = Integer(), slot = Integer();
                Require(kind == 0 || kind == 1 || kind == 4, "Unsupported source-slot bank resource kind");
                int extra = Integer(); if (kind == 0) Integer();
                if (name == sourceName) { RequireValid(kind == 1 && slot == bank.SourceRegister && extra == 0 && bindingStart < 0, "Invalid source-slot bank binding"); bindingStart = start; bindingEnd = cursor; }
            }
            RequireValid(cursor == original.Length && groupStart >= 0 && bindingStart > groupEnd, "Missing source-slot bank envelope ownership");
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Name(string value) { var bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupStart); Name(semantic); writer.Write(32 * bank.OriginalRows); writer.Write(1); Name("RawWords");
                foreach (int value in new[] { 1, 1, 4, 0, 2 * bank.OriginalRows, 0 }) writer.Write(value); writer.Write(0);
                writer.Write(original, groupEnd, bindingStart - groupEnd); Name(semantic); writer.Write(1); writer.Write(bank.TargetRegister); writer.Write(0);
                writer.Write(original, bindingEnd, original.Length - bindingEnd); return stream.ToArray();
            }
        }
        private static byte[] AppendBank(byte[] original, MonoOriginalBufferBank bank, string semantic)
        {
            int cursor = 0; int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated original MONO instance bank binding"); int value = BitConverter.ToInt32(original, cursor); cursor += 4; return value; }
            void SkipName() { int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid original MONO instance bank name"); cursor = (cursor + count + 3) & ~3; }
            Integer(); int channels = Integer(); cursor += channels * 8; int groupAt = cursor, groups = Integer();
            for (int g = 0; g < groups; g++)
            {
                SkipName(); Integer(); int fields = Integer(); for (int f = 0; f < fields; f++) { SkipName(); cursor += 24; }
                int structures = Integer(); for (int s = 0; s < structures; s++) { SkipName(); Integer(); Integer(); Integer(); int members = Integer(); for (int m = 0; m < members; m++) { SkipName(); cursor += 24; } }
            }
            int bindingAt = cursor, bindings = Integer();
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Name(string value) { var bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupAt); writer.Write(groups + 1); writer.Write(original, groupAt + 4, bindingAt - groupAt - 4);
                Name(semantic); writer.Write(32 * bank.OriginalRows); writer.Write(1); Name("RawWords"); foreach (int value in new[] { 1, 1, 4, 0, 2 * bank.OriginalRows, 0 }) writer.Write(value); writer.Write(0);
                writer.Write(bindings + 1); writer.Write(original, bindingAt + 4, original.Length - bindingAt - 4); Name(semantic); writer.Write(1); writer.Write(bank.TargetRegister); writer.Write(0); return stream.ToArray();
            }
        }
    }
}
