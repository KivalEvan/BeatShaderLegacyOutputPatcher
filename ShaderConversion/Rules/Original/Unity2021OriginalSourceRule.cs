using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Offline original-player append. Existing successful 2021 rules keep their ABI.
    // Add selectors for preserved original SPI arithmetic and exact original parameters.
    // A missing vertex layer gains only fresh parity/layer mechanics.
    internal static class Unity2021OriginalSourceRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags,
            OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            bool stageScoped = schema.HasStageKeywordMasks;
            Require((version == "2021.3.16f1" || stageScoped) && context != null && !addTags, "Original 2021 source route requires a bound offline graph and unchanged tags");
            context.Validate(tree, version);
            return PatchCore(tree, version, context.IndependentOwner);
        }

        internal static ShaderRewrite PatchStandalone(AssetTypeValueField tree, string version, bool addTags)
        {
            Require(ShaderSerializationSchema.Read(tree).IsPlayer,
                "Standalone player source requires a recognized player storage schema");
            Require(!addTags, "Standalone player source preserves all existing tags");
            ShaderDependencyRequirements.RequireStandalone(tree, version);
            return PatchCore(tree, version, true);
        }

        // Ordinary bundle conversion calls this on the reopened serialized Shader.
        internal static void VerifyStandalone(AssetTypeValueField before, AssetTypeValueField after,
            ShaderConversionReport report, string version, bool bigEndian)
        {
            var schema = ShaderSerializationSchema.Read(before);
            RequirePreserved(schema.IsPlayer && ReferenceEquals(schema, ShaderSerializationSchema.Read(after)),
                "Standalone player source serialization shape changed");
            var authored = report.RuntimeRequirements.SingleOrDefault(requirement =>
                requirement.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind)?.AuthoredSubshaderSelection;
            if (authored == null)
            {
                ShaderDependencyRequirements.RequireStandalone(before, version);
                ShaderDependencyRequirements.RequireStandalone(after, version);
            }
            else after = OriginalAuthoredSubshaderSelectionRule.VerifyAndRemovePlayerSelectionTag(before, after, authored, bigEndian);
            Unity2021OriginalSourcePreservation.Verify(before, after, report);
            var mutableRoot = new HashSet<string>(new[]
                { "m_ParsedForm", "offsets", "compressedLengths", "decompressedLengths", "compressedBlob" }, StringComparer.Ordinal);
            foreach (var child in before.Children.Where(field => !mutableRoot.Contains(field.FieldName)))
                Same(child, Field(after, child.FieldName));
            var oldForm = Field(before, "m_ParsedForm"); var newForm = Field(after, "m_ParsedForm");
            foreach (var child in oldForm.Children.Where(field => field.FieldName != "m_SubShaders"
                && field.FieldName != "m_KeywordNames" && field.FieldName != "m_KeywordFlags"))
                Same(child, Field(newForm, child.FieldName));
            var oldSubshaders = Items(oldForm, "m_SubShaders"); var newSubshaders = Items(newForm, "m_SubShaders");
            RequirePreserved(oldSubshaders.Count == newSubshaders.Count, "Standalone player source subshader count changed");
            for (int subshader = 0; subshader < oldSubshaders.Count; subshader++)
                foreach (var child in oldSubshaders[subshader].Children.Where(field => field.FieldName != "m_Passes"))
                    Same(child, Field(newSubshaders[subshader], child.FieldName));
            void Same(AssetTypeValueField original, AssetTypeValueField converted)
                => RequirePreserved(original.WriteToByteArray().SequenceEqual(converted.WriteToByteArray()),
                    "Standalone player source changed protected " + original.FieldName);
        }

        // Preservation reproduces this pure append; conversion uses a bound graph or standalone entry.
        internal static ShaderRewrite ReproduceForPreservation(AssetTypeValueField tree, string version, bool independentOwner)
            => PatchCore(tree, version, independentOwner);

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool independentOwner)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            bool stageScoped = schema.HasStageKeywordMasks;
            var inspection = Unity2021ShaderSchema.Inspect(tree);
            bool Sps(Unity2021PlayerVariant v) => inspection.Programs[v.ProgramIndex].Keywords.Contains("UNITY_SINGLE_PASS_STEREO");
            var activeVariants = inspection.Variants.Where(v => !Sps(v)).ToArray();
            foreach (var v in inspection.Variants.Where(Sps))
            {
                Require(stageScoped, "Pass-scoped player source does not support retained SPS records");
                var program = inspection.Programs[v.ProgramIndex]; program.RequireMetadataModel();
                var valid = D3D11ProgramValidator.Validate(program.Dxbc);
                if (valid.RejectionKind == ProgramRejectionKind.InvalidData || valid.RejectionKind == ProgramRejectionKind.ResourceLimit)
                    RequireProgram(valid.RejectionKind, "Retained player SPS program: " + string.Join("; ", valid.Diagnostics));
            }
            var form = Field(tree, "m_ParsedForm");
            var subshaders = Items(form, "m_SubShaders");
            Require(subshaders.Count > 0, "Original 2021 source route requires an authored subshader");
            Require(inspection.StageCounts.SequenceEqual(new long[] { 2 }), "Original 2021 source requires the original two-stage D3D11 player layout");
            var passSources = new List<PassSource>();
            var owners = new Dictionary<Unity2021PlayerVariant, PassSource>();
            var requirements = new List<ShaderRuntimeRequirement>();
            int spiIndex = System.Array.IndexOf(inspection.KeywordNames, Spi);
            Require(spiIndex >= 0 && inspection.KeywordFlags[spiIndex] == 0, "Original 2021 SPI selector must be global");
            for (int subshaderIndex = 0; subshaderIndex < subshaders.Count; subshaderIndex++)
            {
                var passes = Items(subshaders[subshaderIndex], "m_Passes");
                Require(passes.Count > 0, "Original 2021 source route requires authored pass entries");
                for (int passIndex = 0; passIndex < passes.Count; passIndex++)
                {
                    var pass = passes[passIndex];
                    if (Number(pass, "m_Type") == 1)
                    {
                        RequireUsePass(pass);
                        requirements.Add(new ShaderRuntimeRequirement("Original2021UsePass", Text(pass, "m_UseName"),
                            "UNFULFILLED original UsePass target identity, named pass selection, dependency resolution, source state and ordered native scheduling. The complete programless reference entry is retained unchanged; no referenced pass is reconstructed, resolved or admitted for execution.", subshaderIndex, passIndex));
                        continue;
                    }
                    if (Number(pass, "m_Type") == 2)
                    {
                        RequireCapture(pass);
                        string capture = Text(pass, "m_TextureName");
                        requirements.Add(new ShaderRuntimeRequirement(capture.Length == 0 ? "PerObjectGrabPass" : "NamedGrabPass",
                            capture.Length == 0 ? "_GrabTexture" : capture,
                            "UNFULFILLED original 2021 capture side effect, resource identity, state and ordered per-object scheduling. The complete programless capture entry is retained unchanged; no capture producer, deduplication policy or native admission is supplied.", subshaderIndex, passIndex));
                        continue;
                    }
                    var source = ReadPass(pass, subshaderIndex, passIndex, inspection, spiIndex, schema);
                    passSources.Add(source);
                    foreach (var variant in source.Variants)
                    {
                        RequireValid(!owners.ContainsKey(variant), "Original 2021 source occurrence has ambiguous pass ownership");
                        owners.Add(variant, source);
                    }
                }
            }
            Require(passSources.Count > 0 && owners.Count == inspection.Variants.Count,
                "Original 2021 source requires complete executable pass associations");
            Require(!inspection.KeywordNames.Contains(Marker), "Already-converted original 2021 source keyword table");
            RequireLimit(inspection.KeywordNames.Length < 256, "Original 2021 compatibility keyword exceeds the keyword limit");
            Require(inspection.Variants.All(v => v.IsTierIndependent
                && (v.StageName == "progVertex" || v.StageName == "progFragment")),
                "Original 2021 source requires complete collapsed feature/instance cohorts");
            var plans = new Dictionary<Unity2021PlayerVariant, Unity2021OriginalSourceLayout>(); var reports = new Dictionary<Unity2021PlayerVariant, StageConversionReport>(); var convertedPrograms = new Dictionary<Unity2021PlayerVariant, byte[]>();
            var linked = activeVariants.ToDictionary(v => v, _ => new List<int>());
            bool Stereo(Unity2021PlayerVariant v) => inspection.Programs[v.ProgramIndex].Keywords.Contains(Spi);
            string Key(Unity2021PlayerVariant v) => v.StageName + ":" + v.Bucket + ":" + string.Join("/", inspection.Programs[v.ProgramIndex].Keywords.Where(k => k != Spi).OrderBy(k => k, StringComparer.Ordinal));
            foreach (var source in passSources)
            {
                foreach (var pair in source.Variants.Where(v => !Sps(v)).GroupBy(Key))
                {
                    var selectors = pair.GroupBy(Stereo).ToArray();
                    Require(selectors.All(selector => selector.All(variant =>
                        EquivalentOccurrence(selector.First(), variant))),
                        "Original 2021 source requires unambiguous complete selector occurrences for every pass");
                }
                bool declaredInstancing = Field(source.Pass, "m_HasInstancingVariant").AsBool;
                bool storedInstancing = source.Variants.Any(v => inspection.Programs[v.ProgramIndex].Keywords.Contains("INSTANCING_ON"));
                Require(declaredInstancing || !storedInstancing, "Original 2021 stored instance selector lacks its declared pass capability");
                // Preserve the declaration even when no object-instancing selector is stored. The
                // independent layout and compiled proofs below still qualify every actual mechanism.
                if (declaredInstancing && !storedInstancing)
                    requirements.Add(new ShaderRuntimeRequirement("Original2021InstancingCapability", "m_HasInstancingVariant",
                        "UNFULFILLED original native capability and stored-program selection. The true authored pass declaration is retained, but this complete stored cohort contains no INSTANCING_ON selector. Select only the retained original feature/stereo records and their proved compatibility additions; no missing object-instancing variant, native draw capability, base, array or provider is inferred from the flag. Original source inputs, draw delivery and runtime admission remain unfulfilled.", source.SubshaderIndex, source.PassIndex));
            }
            foreach (var variant in activeVariants)
            {
                var program = inspection.Programs[variant.ProgramIndex]; int stage = variant.StageName == "progVertex" ? 1 : 0;
                Require((program.ProgramType == (stage == 1 ? 15 : 17) || program.ProgramType == (stage == 1 ? 16 : 18))
                    && !program.Keywords.Any(k => k == "UNITY_SINGLE_PASS_STEREO" || k == "STEREO_MULTIVIEW_ON" || k == "STEREO_CUBEMAP_RENDER_ON"),
                    "Original 2021 source excludes other models/stereo modes");
                bool procedural = program.Keywords.Contains("PROCEDURAL_INSTANCING_ON");
                Require(!procedural || Field(owners[variant].Pass, "m_HasProceduralInstancingVariant").AsBool,
                    "Original 2021 procedural selector lacks its retained pass capability");
                Require(!procedural || !program.Keywords.Contains("INSTANCING_ON"),
                    "Original 2021 source cannot combine procedural and object instance selectors");
                var layout = procedural
                    ? Unity2021OriginalSourceLayout.ReadProcedural(inspection.Parameters[variant.ParameterIndex], variant.CommonParameters,
                        owners[variant].Names, stage, Stereo(variant), program.Dxbc)
                    : Unity2021OriginalSourceLayout.ReadWithSource(inspection.Parameters[variant.ParameterIndex], variant.CommonParameters,
                        owners[variant].Names, stage, Stereo(variant), program.Dxbc);
                Require(stage != 1 || layout.Plan.BaseBuffer.HasValue == (program.Keywords.Contains("INSTANCING_ON") || procedural), "Original 2021 vertex source instance selector/layout mismatch");
                Require(!layout.Plan.BaseBuffer.HasValue || program.Keywords.Contains("INSTANCING_ON") || procedural, "Original 2021 native array lacks its original instance selector");
                plans.Add(variant, layout);
            }
            var vertices = activeVariants.Where(v => v.StageName == "progVertex").ToArray();
            var pixels = activeVariants.Where(v => v.StageName == "progFragment").ToArray();
            var sharedDomains = passSources.ToDictionary(source => source, source => new HashSet<string>(
                source.Variants.Where(v => v.StageName == "progVertex").SelectMany(v => inspection.Programs[v.ProgramIndex].Keywords)
                    .Intersect(source.Variants.Where(v => v.StageName == "progFragment").SelectMany(v => inspection.Programs[v.ProgramIndex].Keywords), StringComparer.Ordinal), StringComparer.Ordinal));
            bool Compatible(Unity2021PlayerVariant vertex, Unity2021PlayerVariant pixel)
            {
                if (!ReferenceEquals(owners[vertex], owners[pixel]) || vertex.Bucket != pixel.Bucket || Stereo(vertex) != Stereo(pixel)) return false;
                var domain = sharedDomains[owners[vertex]];
                var vp = inspection.Programs[vertex.ProgramIndex]; var pp = inspection.Programs[pixel.ProgramIndex];
                return vp.ProgramType == (pp.ProgramType == 17 ? 15 : 16)
                    && vp.Keywords.Where(domain.Contains).OrderBy(k => k, StringComparer.Ordinal)
                        .SequenceEqual(pp.Keywords.Where(domain.Contains).OrderBy(k => k, StringComparer.Ordinal));
            }
            var unobservedCarriers = new Dictionary<Unity2021PlayerVariant, Unity2021PlayerVariant[]>();
            var staticSources = new Dictionary<Unity2021PlayerVariant, Original2021StaticFirstEyeSourceData>();
            foreach (var variant in activeVariants)
            {
                var program = inspection.Programs[variant.ProgramIndex];
                var proof = D3D11Original2021Source.Convert(program.Dxbc, plans[variant].Plan);
                if (!proof.Success && variant.StageName == "progVertex")
                {
                    var partners = pixels.Where(pixel => Compatible(variant, pixel)).ToArray();
                    var sourcePrograms = partners.Select(pixel => inspection.Programs[pixel.ProgramIndex].Dxbc).ToArray();
                    var sourcePlans = partners.Select(pixel => plans[pixel].Plan).ToArray();
                    var pairedProof = Stereo(variant)
                        ? D3D11Original2021Source.PreserveWithUnobservedCarrier(program.Dxbc, plans[variant].Plan, sourcePrograms, sourcePlans)
                        : D3D11Original2021Source.PreserveWithUnobservedMonoCarrier(program.Dxbc, plans[variant].Plan, sourcePrograms, sourcePlans);
                    if (pairedProof.Success)
                    {
                        proof = pairedProof;
                        unobservedCarriers.Add(variant, partners);
                    }
                }
                if (!proof.Success && Stereo(variant))
                {
                    try
                    {
                        var mono = owners[variant].Variants.FirstOrDefault(v => !Sps(v) && Key(v) == Key(variant) && !Stereo(v));
                        Require(mono != null, "Static first-eye player source requires its stored MONO companion");
                        Require((variant.StageName == "progVertex" || ReferenceEquals(mono.CommonParameters, variant.CommonParameters))
                            && program.Bindings.SequenceEqual(inspection.Programs[mono.ProgramIndex].Bindings),
                            variant.StageName == "progVertex" ? "Static first-eye source vertex channel envelopes differ across selectors"
                                : "Static first-eye source pixel channel/common envelopes differ across selectors");
                        var staticPlan = Unity2021StaticFirstEyeProfile.Read(plans[mono], plans[variant]);
                        var staticProof = D3D11Original2021StaticFirstEyeSource.Convert(inspection.Programs[mono.ProgramIndex].Dxbc, program.Dxbc, staticPlan);
                        RequireProgram(staticProof.RejectionKind, "Static first-eye source: " + string.Join("; ", staticProof.Diagnostics));
                        proof = staticProof;
                        staticSources.Add(variant, new Original2021StaticFirstEyeSourceData(mono.ProgramIndex, mono.ParameterIndex, mono.Bucket, staticPlan));
                    }
                    catch (UnsupportedShaderException error)
                    {
                        throw new UnsupportedShaderException("Original 2021 source program " + variant.ProgramIndex + ": "
                            + string.Join("; ", proof.Diagnostics) + "; separate static first-eye route: " + error.Message);
                    }
                }
                RequireProgram(proof.RejectionKind, "Original 2021 source program " + variant.ProgramIndex + ": " + string.Join("; ", proof.Diagnostics));
                reports.Add(variant, proof.Report); convertedPrograms.Add(variant, proof.Program);
            }

            foreach (var v in vertices)
            foreach (var p in pixels)
            {
                ConversionMeasurements.Add("cohort.original2021.stage-pairs-examined");
                var vp = inspection.Programs[v.ProgramIndex]; var pp = inspection.Programs[p.ProgramIndex];
                if (!Compatible(v, p)) continue;
                ConversionMeasurements.Add("cohort.original2021.compatible-pairs");
                if (unobservedCarriers.TryGetValue(v, out var partners))
                {
                    RequireValid(partners.Contains(p), "Original 2021 unobserved carrier lacks a proved compatible fragment occurrence");
                    if (!staticSources.ContainsKey(p))
                    {
                        linked[v].Add(p.ProgramIndex); linked[p].Add(v.ProgramIndex);
                        ConversionMeasurements.Add("cohort.original2021.retained-associations");
                        continue;
                    }
                }
                var proof = staticSources.ContainsKey(p)
                    ? D3D11Original2021Source.ValidateLink(convertedPrograms[v], plans[v].Plan, convertedPrograms[p], plans[p].Plan)
                    : staticSources.TryGetValue(v, out var staticSource)
                    ? D3D11Original2021StaticFirstEyeSource.ValidateLink(inspection.Programs[staticSource.MonoProgramIndex].Dxbc, vp.Dxbc,
                        staticSource.Plan, pp.Dxbc, plans[p].Plan)
                    : D3D11Original2021Source.ValidateLink(vp.Dxbc, plans[v].Plan, pp.Dxbc, plans[p].Plan);
                RequireProgram(proof.RejectionKind, "Original 2021 source link " + v.ProgramIndex + "/" + p.ProgramIndex + ": " + string.Join("; ", proof.Diagnostics));
                linked[v].Add(p.ProgramIndex); linked[p].Add(v.ProgramIndex);
                    ConversionMeasurements.Add("cohort.original2021.retained-associations");
            }
            Require(linked.Where(pair => !Stereo(pair.Key)).All(pair => pair.Value.Count > 0),
                "Original player MONO selector has no fully proved opposite-stage source");
            var monoSources = new Dictionary<Unity2021PlayerVariant, Unity2021MonoSourceLayout>();
            foreach (var variant in activeVariants.Where(variant => !Stereo(variant)
                && !owners[variant].Variants.Any(other => !Sps(other) && Stereo(other) && Key(other) == Key(variant))))
            {
                var layout = Unity2021MonoSourceLayout.Read(inspection.Parameters[variant.ParameterIndex], plans[variant]);
                var proof = D3D11Unity2021MonoSource.Convert(inspection.Programs[variant.ProgramIndex].Dxbc, layout.Plan);
                RequireProgram(proof.RejectionKind, "Player MONO source adaptation " + variant.ProgramIndex + ": " + string.Join("; ", proof.Diagnostics));
                monoSources.Add(variant, layout); convertedPrograms[variant] = proof.Program; reports[variant] = proof.Report;
            }
            var additions = activeVariants.Where(variant => Stereo(variant) || monoSources.ContainsKey(variant)).ToArray();
            var selectedLinks = additions.ToDictionary(variant => variant, _ => new List<int>());
            if (monoSources.Count != 0)
            foreach (var vertex in additions.Where(variant => variant.StageName == "progVertex"))
            foreach (var pixel in additions.Where(variant => variant.StageName == "progFragment"))
            {
                if (!ReferenceEquals(owners[vertex], owners[pixel]) || vertex.Bucket != pixel.Bucket) continue;
                var domain = sharedDomains[owners[vertex]];
                var vp = inspection.Programs[vertex.ProgramIndex]; var pp = inspection.Programs[pixel.ProgramIndex];
                if (vp.ProgramType != (pp.ProgramType == 17 ? 15 : 16)
                    || !vp.Keywords.Where(keyword => keyword != Spi && domain.Contains(keyword)).OrderBy(keyword => keyword, StringComparer.Ordinal)
                        .SequenceEqual(pp.Keywords.Where(keyword => keyword != Spi && domain.Contains(keyword)).OrderBy(keyword => keyword, StringComparer.Ordinal))) continue;
                var proof = D3D11Unity2021MonoSource.ValidateInterface(convertedPrograms[vertex], convertedPrograms[pixel]);
                RequireProgram(proof.RejectionKind, "Player MONO selected derivative link " + vertex.ProgramIndex + "/" + pixel.ProgramIndex
                    + ": " + string.Join("; ", proof.Diagnostics));
                selectedLinks[vertex].Add(pixel.ProgramIndex); selectedLinks[pixel].Add(vertex.ProgramIndex);
            }
            Require(monoSources.Count != 0 || linked.Values.All(links => links.Count > 0),
                "Original 2021 selector has no fully proved opposite-stage source");
            Require(monoSources.Count == 0 || selectedLinks.Values.All(links => links.Count > 0),
                "Player MONO selected SPI cohort lacks a complete opposite-stage producer or consumer");
            var output = new List<byte[]>(inspection.Entries);
            RequireLimit(output.Count + additions.Length + monoSources.Count <= UnityProgramTable.MaximumOutputProgramCount, "Original 2021 source append exceeds the table limit");
            int marker = inspection.KeywordNames.Length;
            foreach (var variant in additions)
            {
                bool mono = monoSources.TryGetValue(variant, out var monoSource);
                var envelope = inspection.Programs[variant.ProgramIndex].Clone(); envelope.Dxbc = convertedPrograms[variant];
                envelope.Keywords = envelope.Keywords.Concat(mono ? new[] { Spi, Marker } : new[] { Marker }).ToArray();
                int parameterIndex = variant.ParameterIndex;
                if (mono) { parameterIndex = output.Count; output.Add(monoSource.Parameters); }
                var record = variant.Record.Clone();
                bool appendedLayer = variant.StageName == "progVertex" && reports[variant].InsertedInstructionCount != 0;
                if (appendedLayer) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 21));
                if (mono) { SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 11)); Append(Array(Field(record, "m_KeywordIndices")), spiIndex); }
                int appendedProgramIndex = output.Count;
                SetNumber(Field(record, "m_BlobIndex"), appendedProgramIndex); Append(Array(Field(record, "m_KeywordIndices")), marker);
                var owner = owners[variant]; var stage = Field(owner.Pass, variant.StageName); var records = Array(Items(stage, "m_PlayerSubPrograms")[variant.Bucket]);
                ReplaceArray(records, records.Children.Concat(new[] { record }).ToList());
                Append(Array(Items(stage, "m_ParameterBlobIndices")[variant.Bucket]), parameterIndex); output.Add(envelope.Encode());
                var layout = plans[variant];
                if (mono)
                {
                    requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalShaderData", "Unity2021MonoSourceProgram" + variant.ProgramIndex,
                        "UNFULFILLED exact original player MONO source-eye data and native selection. The generated SPI copy retains every original declaration, resource, native group, field and arithmetic operation; each fresh raw bank contains every original left-draw word followed by every right-draw word, including unread fields and padding. Deliver exact source viewport origins, extents, scissors and depth transforms, complete paired shader-entry dispatch, same-eye layer/viewport routing, OPTIONS3, equal original resource views/contents and original lifetime. Original programs, selectors and common/variant metadata remain immutable. No native provider, source-eye reconstruction, default values, scheduler or runtime admission is supplied.", owner.SubshaderIndex, owner.PassIndex)
                    { Unity2021MonoSource = new Unity2021MonoSourceData(version, variant.ProgramIndex, variant.ParameterIndex, variant.Bucket,
                        appendedProgramIndex, parameterIndex, monoSource.Plan, layout.Buffers, layout.Textures, monoSource.Banks,
                        linked[variant].Distinct().OrderBy(index => index), selectedLinks[variant].Distinct().OrderBy(index => index)) });
                    continue;
                }
                if (layout.Plan.StructuredBufferRegister.HasValue)
                    requirements.Add(new ShaderRuntimeRequirement("Original2021StructuredSourceDraw", "OriginalProgram" + variant.ProgramIndex,
                        "UNFULFILLED exact original readonly structured SRV identity, register, native view, exact compiled stride" + layout.Plan.StructuredBufferByteStride + ", capacity, lifetime and every original record bit. Retain the original P=2*V+E relation, V=P>>1, unchanged Int32 base bits and modulo-UInt32 IADD before the unchanged structured loads. Source entry sequence, base/capacity/OOB behavior and native draw/count/order require independent delivery proof. No source resource producer, particle reconstruction, generic provider or runtime admission is supplied.", owner.SubshaderIndex, owner.PassIndex));
                string parity = staticSources.ContainsKey(variant)
                    ? variant.StageName == "progVertex"
                        ? "The separately qualified fixed first-eye vertex gains derivative physical-instance parity, layer output and VP indexing at unchanged native offsets. "
                        : "The separately qualified fixed first-eye pixel gains flat rasterizer-eye input and field indexing at unchanged native offsets. "
                    : "Original physical P=2*V+E and source E=P&1, V=P>>1 remain unchanged. ";
                if (unobservedCarriers.ContainsKey(variant))
                    requirements.Add(new ShaderRuntimeRequirement("Original2021UnobservedInstanceCarrier", "CompleteOriginalFragmentCohort",
                        "UNFULFILLED exact compatible fragment occurrence selection for this pass/model/tier/keyword cohort. Every linked original fragment was independently proved not to consume the original flat instance-carrier lane; no other fragment may replace or join this cohort. Original instructions, layer, parameter/common associations, native buffer/resource delivery and runtime admission remain unchanged and unfulfilled.", owner.SubshaderIndex, owner.PassIndex));
                if (reports[variant].OriginalBufferViewReads?.Count > 0)
                    requirements.Add(new ShaderRuntimeRequirement("OriginalConstantBufferViews", "OriginalProgram" + variant.ProgramIndex,
                        "UNFULFILLED exact original constant-buffer resource/view identity, visible origin and extent including ranged bindings, binding/null state, every accessible bit including padding and storage beyond nominal metadata, producer timing, source draw/eye association and lifetime. Reported declarations and address words are retained exactly; they do not establish in-bounds field reads or native view sizes. Relocated, repacked, duplicated stereo and object/base banks cannot use this preservation contract. No view, value, default, provider or native admission is supplied.", owner.SubshaderIndex, owner.PassIndex));
                requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalShaderData", "Original2021SourceProgram" + variant.ProgramIndex,
                    "UNFULFILLED original " + version + " stored-program/native selection and delivery. Select only this original SPI feature/instance cohort plus the local compatibility marker; retain exact common and variant parameter entries, all complete original native group bits (including unread fields and padding), source resources/views/samplers and draw lifetime. " + parity + (layout.Plan.StructuredBufferRegister.HasValue
                        ? "Structured SRVs retain their original modulo-UInt32 base addition, native capacity and OOB obligation; "
                        : layout.UsesStaticInstanceArrays
                            ? "The complete original two-element array storage retains its proved literal source addresses and every native bit; no absent base or dynamic index is inferred. "
                            : "Two-element arrays require original B in {0,1}, B+V<=1 and complete paired eyes; ") + "Plan.ContainsDraw checks only supplied original shader-entry units and never authorizes native first-instance semantics. Native source-equivalent composition, both eye viewports/depth states, source input producers, pinned-target selection and dispatch remain unverified. Any appended fresh vertex layer requires the pinned D3D11 OPTIONS3 capability and same-eye rasterizer delivery. No host alias, defaults, generic provider or runtime admission is supplied.", owner.SubshaderIndex, owner.PassIndex)
                { Original2021Source = new Original2021SourceData(variant.ProgramIndex, variant.ParameterIndex, variant.Bucket, layout.Plan,
                    layout.Buffers, layout.Textures, linked[variant].Distinct().OrderBy(index => index).ToList().AsReadOnly(), appendedLayer,
                    staticSources.TryGetValue(variant, out var staticSource) ? staticSource : null, unobservedCarriers.ContainsKey(variant),
                    reports[variant].OriginalBufferViewReads) });
            }
            foreach (var source in staticSources)
                requirements.Add(new ShaderRuntimeRequirement("Original2021StaticFirstEyeDraw", source.Key.StageName == "progVertex" ? "CanonicalPairedVP" : "PairedNativeFields",
                    source.Key.StageName == "progVertex"
                        ? "UNFULFILLED native camera/dispatch/layer delivery for a separately proved static first-eye source. The appended vertex gains physical-instance parity, layer output and eye-indexed VP reads at unchanged native offsets. Its exact paired MONO source proves only the canonical VP address difference; no original draw, producer or admission is supplied."
                        : "UNFULFILLED original native fields, paired non-eye inputs, source dispatch and same-eye flat layer delivery for a separately proved static first-eye pixel source. Its exact paired MONO source qualifies complete native field associations only; no source value, resource producer or admission is supplied.",
                    owners[source.Key].SubshaderIndex, owners[source.Key].PassIndex));
            requirements.Add(new ShaderRuntimeRequirement(independentOwner ? "UnadmittedOriginalShaderData" : "UnadmittedOriginalShaderGraph", "Original2021Owner",
                "The retained original owner, ordered dependency roots, source pass scheduling and stored-program/native dispatch remain unadmitted. Offline source proofs and appended selectors do not certify native execution.", 0, 0));
            foreach (var source in passSources)
            {
                requirements.Add(new ShaderRuntimeRequirement("PassRouting", source.Mode,
                    "Schedule this complete original pass role and every retained feature/instance selector explicitly, with original pass state, ordering and native source data.", source.SubshaderIndex, source.PassIndex));
                if (source.Mode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))
                    requirements.Add(new ShaderRuntimeRequirement("Original2021ShadowCasterPass", source.Mode,
                        "UNFULFILLED exact original shadow-caster pass selection, per-light/cascade/cubemap-face draw sequence, shadow-map color/depth targets, bias, depth convention, viewport/layer association and native lifetime. Every original source matrix, light/shadow word, resource, selector and render-state bit stays unchanged; paired native fields retain their original shadow-draw values and are never supplied from a current-view camera alias. No URP shadow equivalence, source producer, target scheduler or runtime admission is supplied.", source.SubshaderIndex, source.PassIndex));
                if (source.Mode.Equals("Vertex", StringComparison.OrdinalIgnoreCase))
                    requirements.Add(new ShaderRuntimeRequirement("Original2021VertexLightingPass", source.Mode,
                        "UNFULFILLED exact original vertex-lit camera-pass scheduling and native input delivery. Preserve the authored pass role, render state, all compiled vertex-lighting arithmetic and its complete original lighting/camera/resource words. No URP lighting substitution, native producer or runtime admission is supplied.", source.SubshaderIndex, source.PassIndex));
                if (source.Mode.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase))
                    requirements.Add(new ShaderRuntimeRequirement("Original2021AdditiveLightPass", source.Mode,
                        "UNFULFILLED exact original additional-light pass selection, per-light draw sequence, additive render state, targets/depth/viewports and source light/camera/resource delivery. Preserve every original common/variant buffer bit, matrix, light value, texture/view/sampler, selector and material/renderer/native precedence for the corresponding original draw. The compiled source ABI and arithmetic remain unchanged; no host light, current-view matrix substitution, native producer, pass scheduler or runtime admission is supplied.", source.SubshaderIndex, source.PassIndex));
                if (source.Mode.Equals("Deferred", StringComparison.OrdinalIgnoreCase))
                    requirements.Add(new ShaderRuntimeRequirement("Original2021DeferredPass", source.Mode,
                        "UNFULFILLED exact original deferred pass selection, MRT/G-buffer attachment formats and ordering, color/depth targets, original render state, viewports, native input delivery, source lighting composition and scheduling. Preserve every compiled output, source word, resource, selector and pass bit. This role is not a camera forward pass; no host G-buffer substitution, target scheduler, input producer or runtime admission is supplied.", source.SubshaderIndex, source.PassIndex));
            }
            if (inspection.Variants.Any(Sps))
                requirements.Add(new ShaderRuntimeRequirement("UnadmittedRetainedPlayerSps", "OriginalPlayerSpsOccurrences",
                    "UNFULFILLED original SPS program selection, native parameter composition, every buffer word including padding, resource views, viewport and draw delivery. All stored SPS occurrences and their original program/parameter payloads remain unmarked and unchanged. No SPS compatibility variant, MONO alias, input producer or runtime admission is supplied."));
            requirements.Add(new ShaderRuntimeRequirement("MaterialKeyword", Marker,
                "Local SPI-only marker. Enable only on consumer-owned material copies after every original native source/dispatch/selection obligation is fulfilled; no compatibility MONO alias is supplied."));
            var keywordArray = Array(Field(form, "m_KeywordNames")); var keyword = keywordArray.Children[0].Clone(); keyword.AsString = Marker;
            ReplaceArray(keywordArray, keywordArray.Children.Concat(new[] { keyword }).ToList());
            var flagField = Field(form, "m_KeywordFlags"); var flags = flagField.TemplateField.IsArray ? flagField : Field(flagField, "Array");
            if (flags.Value.ValueType == AssetValueType.ByteArray) flags.AsByteArray = inspection.KeywordFlags.Concat(new byte[] { 1 }).ToArray(); else Append(Array(flagField), 1);
            foreach (var source in passSources)
            {
                var passAdditions = additions.Where(variant => ReferenceEquals(owners[variant], source)).ToArray();
                PlayerKeywordSelection.AppendMarker(source.Pass, schema, marker, passAdditions);
            }
            var blob = UnityProgramTable.Encode(output, 12); Field(Field(tree, "compressedBlob"), "Array").AsByteArray = blob.Compressed;
            foreach (var value in new[] { Tuple.Create("offsets", 0L), Tuple.Create("compressedLengths", (long)blob.Compressed.Length), Tuple.Create("decompressedLengths", (long)blob.DecompressedLength) })
                SetSingleNumber(Array(Array(Field(tree, value.Item1)).Children[0]), value.Item2);
            var report = new ShaderConversionReport(Text(form, "m_Name"), inspection.Programs.Count, inspection.Programs.Count + additions.Length,
                new List<ConversionReport>().AsReadOnly(), additions.Select(v => reports[v]).ToList().AsReadOnly(), runtimeRequirements: requirements.AsReadOnly());
            return new ShaderRewrite { OriginalPrograms = inspection.Entries, OutputPrograms = output, Report = report };
        }
        private static bool EquivalentOccurrence(Unity2021PlayerVariant first, Unity2021PlayerVariant other)
            => first.ProgramIndex == other.ProgramIndex && first.ParameterIndex == other.ParameterIndex
                && first.Bucket == other.Bucket && first.StageName == other.StageName
                && ReferenceEquals(first.CommonParameters, other.CommonParameters)
                && first.Record.WriteToByteArray(false).SequenceEqual(other.Record.WriteToByteArray(false));

        private sealed class PassSource
        {
            internal AssetTypeValueField Pass;
            internal int SubshaderIndex, PassIndex;
            internal string Mode;
            internal IReadOnlyDictionary<long, string> Names;
            internal Unity2021PlayerVariant[] Variants;
        }

        private static PassSource ReadPass(AssetTypeValueField pass, int subshaderIndex, int passIndex,
            Unity2021ShaderInspection inspection, int spiIndex, ShaderSerializationSchema schema)
        {
            Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == "",
                "Original 2021 source route excludes UsePass");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(p => Text(p, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(p => Text(p, "second")).ToArray();
            RequireValid(modes.Length <= 1, "Duplicate original 2021 pass LightMode");
            string mode = modes.SingleOrDefault() ?? "";
            Require(mode.Length == 0 || mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase) || mode.Equals("UniversalForward", StringComparison.OrdinalIgnoreCase)
                || mode.Equals("UniversalForwardOnly", StringComparison.OrdinalIgnoreCase) || mode.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)
                || mode.Equals("Vertex", StringComparison.OrdinalIgnoreCase) || mode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)
                || mode.Equals("Deferred", StringComparison.OrdinalIgnoreCase),
                "Original 2021 source route requires a qualified camera, additive-light, shadow-caster or deferred pass role");
            Require(Number(pass, "m_ProgramMask") == 6, "Player source requires the original two-stage program mask");
            if (schema.HasPassCompilerPlatforms)
            {
                var platforms = Field(Field(pass, "m_Platforms"), "Array");
                Require(platforms.Value.ValueType == AssetValueType.ByteArray && platforms.AsByteArray.SequenceEqual(new byte[] { 4 }),
                    "Player pass compiler platforms differ from its D3D11 program table");
            }
            var names = new Dictionary<long, string>();
            foreach (var pair in Items(pass, "m_NameIndices"))
            { long index = Number(pair, "second"); string name = Text(pair, "first"); RequireValid(index >= 0 && name.Length != 0 && !names.ContainsKey(index), "Invalid original 2021 pass name index"); names.Add(index, name); }
            RequireValid(names.Values.Distinct(StringComparer.Ordinal).Count() == names.Count, "Duplicate original 2021 pass names");
            foreach (var absent in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }) RequireAbsent(Field(pass, absent));
            var vertexCommon = Field(Field(pass, "progVertex"), "m_CommonParameters");
            var pixelCommon = Field(Field(pass, "progFragment"), "m_CommonParameters");
            var variants = inspection.Variants.Where(v => ReferenceEquals(v.CommonParameters, vertexCommon) || ReferenceEquals(v.CommonParameters, pixelCommon)).ToArray();
            foreach (var stage in new[] { "progVertex", "progFragment" })
                RequireValid(PlayerKeywordSelection.Read(pass, stage, schema, inspection.KeywordNames.Length).Contains(spiIndex),
                    "Original SPI keyword is absent from a participating player stage mask");
            Require(variants.Any(v => v.StageName == "progVertex") && variants.Any(v => v.StageName == "progFragment"),
                "Original 2021 executable pass requires complete stored vertex and fragment programs");
            return new PassSource { Pass = pass, SubshaderIndex = subshaderIndex, PassIndex = passIndex, Mode = mode, Names = names, Variants = variants };
        }

        internal static void RequireCapture(AssetTypeValueField pass)
        {
            string name = Text(pass, "m_TextureName");
            Require(Text(pass, "m_UseName") == "" && name.Length <= 256 && name.IndexOf('\0') < 0
                && Number(pass, "m_ProgramMask") == 0 && !Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Invalid original 2021 programless capture entry");
            foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" }) RequireAbsent(Field(pass, stage));
        }

        internal static void RequireUsePass(AssetTypeValueField pass)
        {
            string target = Text(pass, "m_UseName"); int separator = target.LastIndexOf('/');
            Require(target.IndexOf('\0') < 0 && separator > 0 && separator < target.Length - 1
                && Text(pass, "m_TextureName") == "" && Number(pass, "m_ProgramMask") == 0
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Invalid original 2021 programless UsePass entry");
            foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" }) RequireAbsent(Field(pass, stage));
        }

        internal static void RequireAbsent(AssetTypeValueField stage)
            => Require(Items(stage, "m_SubPrograms").Count == 0 && Items(stage, "m_PlayerSubPrograms").Count == 0
                && Items(stage, "m_ParameterBlobIndices").Count == 0 && Field(stage, "m_CommonParameters").Children.All(f => Array(f).Children.Count == 0),
                "Unexpected original 2021 source absent-stage metadata");

        private static void Append(AssetTypeValueField array, long value)
        {
            AssetTypeValueField item;
            if (array.Children.Count != 0) { item = array.Children[0].Clone(); SetNumber(item, value); }
            else
            {
                var template = array.TemplateField.Children[1];
                RequireValid(template.ValueType == AssetValueType.UInt16, "Empty original player append requires its declared UInt16 keyword schema");
                item = new AssetTypeValueField { TemplateField = template, Value = new AssetTypeValue(checked((ushort)value)),
                    Children = new List<AssetTypeValueField>() };
            }
            ReplaceArray(array, array.Children.Concat(new[] { item }).ToList());
        }
    }
}
