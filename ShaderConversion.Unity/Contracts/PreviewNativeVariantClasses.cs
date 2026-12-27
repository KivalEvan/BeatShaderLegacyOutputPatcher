using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal static NativeVariantEquivalence[] ReadNativeVariantClasses(byte[] bytes, ShaderConversionReport report,
            AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager)
        {
            // These complete groups keep their exact native renderer/Material policy.
            // Ordinary variant receipts cannot transport that policy to a private Shader.
            if (HasProvedNativeMixedCameraSourcePolicy(tree, report, assets.file.Metadata.UnityVersion))
                return Array.Empty<NativeVariantEquivalence>();
            if (report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoRetainedMixedProps")
                && (TryReadDiagnosticNativeStaticMixedMaterialGroupsFamily(bytes, report, out _)
                    || TryReadDiagnosticNativeMixedMaterialGroupsFamily(bytes, report, out _)
                    || TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily(bytes, report, out _)))
                return Array.Empty<NativeVariantEquivalence>();
            if (HasProvedMetaOnlyNativeGlobals(tree, assets, report)) return Array.Empty<NativeVariantEquivalence>();
            // Ordinary class receipts cannot transport the hybrid family's retained
            // opaque source obligations and exact effective typed-cohort selection.
            if (report.RuntimeRequirements.Any(requirement => requirement.NativeMonoCohort != null)
                && TryReadSinglePassMaterialFeatureFamily(bytes, report, out _))
                return Array.Empty<NativeVariantEquivalence>();
            var complete = ReadNativeVariantEquivalence(bytes, report, tree, assets, manager, out var structuralOccurrences);
            if (complete != null) return UsesIncompatibleNativeVariantSourcePolicy(bytes, report)
                ? Array.Empty<NativeVariantEquivalence>() : new[] { complete };
            var tierNeutral = ReadNativeTierNeutralEquivalence(bytes, report, tree, assets, manager, structuralOccurrences);
            if (tierNeutral != null) return new[] { tierNeutral };
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return Array.Empty<NativeVariantEquivalence>();
            bool legacy = UsesLegacyKeywordSchema(tree), typed = HasNativeMaterialGlobalReport(report);
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count == 0 || passes.Count > 64 || passes.Any(pass => Number(pass, "m_Type") != 0)) return Array.Empty<NativeVariantEquivalence>();
            var camera = passes.Select((pass, index) => new { pass, index }).Where(item => IsAssociatedCameraPass(item.pass, legacy)).ToArray();
            if (camera.Length == 0 || camera.Length > 8) return Array.Empty<NativeVariantEquivalence>();
            if (UsesIncompatibleNativeVariantSourcePolicy(bytes, report)) return Array.Empty<NativeVariantEquivalence>();
            if (report.StageConversions.Any(conversion => !conversion.OriginalProgramIndex.HasValue
                || conversion.OriginalProgramSha256 == null || conversion.OutputProgramSha256 == null)) return Array.Empty<NativeVariantEquivalence>();
            var programs = ReadCaptureVariantPrograms(tree, assets);
            Require(programs.Length == report.OutputProgramCount && report.StageConversions.Count == programs.Length - report.OriginalProgramCount,
                "Native function classes require the complete original/added program report.");
            if (structuralOccurrences == null) structuralOccurrences = ReadStructuralStageOccurrences(tree, assets, report, programs);
            // Preserve the existing no-derivative route before invoking a family reader
            // whose provider policy does not cover original object-instanced candidates.
            foreach (var item in camera)
            {
                var names = Items(item.pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                if (new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(item.pass, stage), "m_SubPrograms"))
                    .Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector))) return Array.Empty<NativeVariantEquivalence>();
            }
            PreviewMaterialPassFamily family;
            bool singlePassFeatures = !typed && camera.Length == 1;
            if (singlePassFeatures)
            {
                // This extension retains ordinary SPS inputs only. Opaque MONO cohorts,
                // instance producers and source viewport routing keep their existing paths.
                if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalSpsSource != null)
                    || report.RuntimeRequirements.Any(requirement => requirement.NativeMonoCohort != null
                        || requirement.OriginalInstanceSource != null || requirement.OriginalSpsSource?.RequiresOriginalSourceViewportArray == true))
                    return Array.Empty<NativeVariantEquivalence>();
                try { if (!TryReadSinglePassMaterialFeatureFamily(bytes, report, out family)) return Array.Empty<NativeVariantEquivalence>(); }
                catch (NotSupportedException) { return Array.Empty<NativeVariantEquivalence>(); }
            }
            else
            {
                try { family = typed ? ReadNativeMaterialGlobalsFamily(bytes, report) : ReadMaterialCameraPassFamily(bytes, report); }
                catch (NotSupportedException) { return Array.Empty<NativeVariantEquivalence>(); }
            }
            try { family = ReadNativeVariantSourceFamily(bytes, report, family); }
            catch (NotSupportedException) { return Array.Empty<NativeVariantEquivalence>(); }
            Require(family.CameraPassIndices.SequenceEqual(camera.Select(item => item.index)), "Native function classes lose an authored camera pass.");
            string sourceShaderHash = PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness));
            var cohorts = new Dictionary<int, MaterialFeatureCohorts>();
            var classes = new List<PreviewEquivalentCameraStage[]>();
            bool ambiguousSelectors = false;
            foreach (var item in camera)
            {
                if (Number(item.pass, "m_ProgramMask") != 6 || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .Any(stage => item.pass.Children.Any(field => field.FieldName == stage) && Items(Get(item.pass, stage), "m_SubPrograms").Count != 0))
                    return Array.Empty<NativeVariantEquivalence>();
                var cohort = ReadMaterialFeatureCohorts(item.pass, legacy);
                if (cohort.RetainsInstancing) return Array.Empty<NativeVariantEquivalence>();
                cohorts.Add(item.index, cohort);
                var names = Items(item.pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var all = DistinctNativeVariantOccurrences(Items(Get(item.pass, stage), "m_SubPrograms"), assets.file.Header.Endianness);
                    var records = all.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                    Require(records.Length > 0 && records.Length <= 2048, "Native function class candidates exceed the existing stage bound.");
                    var candidates = records.Select(record =>
                    {
                        int index = Number(record, "m_BlobIndex");
                        Require(index >= report.OriginalProgramCount && index < programs.Length && all.Count(entry => Number(entry, "m_BlobIndex") == index) == 1,
                            "Native function class has ambiguous physical program ownership.");
                        var envelope = ShaderMetadataAccess.ParseProgram(programs[index]);
                        Require(ShaderMetadataAccess.EncodeProgram(envelope).SequenceEqual(programs[index]),
                            "Native function class complete envelope does not roundtrip.");
                        var code = envelope.Dxbc; var validation = D3D11ProgramValidator.Validate(code);
                        Require(validation.Success, "Native function class executable is not completely understood: " + string.Join("; ", validation.Diagnostics));
                        envelope.Keywords = Array.Empty<string>();
                        envelope.LocalKeywords = Array.Empty<string>();
                        var normalized = record.Clone(); Get(normalized, "m_BlobIndex").AsInt = 0;
                        foreach (string name in new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                        {
                            var field = normalized[name]; if (field.IsDummy) continue;
                            var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                            array.Children = new List<AssetTypeValueField>(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(0));
                        }
                        return new PreviewEquivalentCameraStage(item.index, stage, new[] { index }, PreviewCameraCaptureArtifact.Hash(code),
                            PreviewCameraCaptureArtifact.Hash(ShaderMetadataAccess.EncodeProgram(envelope)),
                            PreviewCameraCaptureArtifact.Hash(normalized.WriteToByteArray(assets.file.Header.Endianness)),
                            new[] { Keywords(record, names, legacy).ToArray() });
                    }).ToArray();
                    var groups = candidates.GroupBy(candidate => candidate.DxbcSha256 + candidate.EnvelopeSha256 + candidate.MetadataSha256, StringComparer.Ordinal)
                        .Select(group => new PreviewEquivalentCameraStage(item.index, stage, group.SelectMany(candidate => candidate.ProgramIndices).ToArray(),
                            group.First().DxbcSha256, group.First().EnvelopeSha256, group.First().MetadataSha256, group.SelectMany(candidate => candidate.Selectors).ToArray())).ToList();
                    // Bind each complete class to the retained original programs and their own full layouts.
                    // Class partitioning covers every added candidate; no record is silently discarded here.
                    groups = QualifyCrossPassOriginalVariants(tree, assets, report, programs, groups, legacy, false, structuralOccurrences);
                    // Repeated selectors may own only one completely qualified original/added
                    // function class; separate physical programs remain retained in that class.
                    ambiguousSelectors |= !groups.SelectMany((group, owner) => group.Selectors.Select(keys => new
                        { owner, identity = string.Join(";", keys.OrderBy(key => key, StringComparer.Ordinal)) }))
                        .GroupBy(item => item.identity, StringComparer.Ordinal).All(group => group.Select(item => item.owner).Distinct().Count() == 1);
                    var associated = NativeVariantAssociatedPrograms(report, item.index, stage, all, names, legacy, structuralOccurrences);
                    Require(new HashSet<int>(associated).SetEquals(groups.SelectMany(group => group.ProgramIndices)),
                        "Native function classes lose a complete original/added stage association.");
                    classes.Add(groups.ToArray());
                }
            }
            if (ambiguousSelectors && CanRetainNativeTierSelection(tree, report, programs, family, classes, legacy))
                return Array.Empty<NativeVariantEquivalence>();
            Require(!ambiguousSelectors, "Native function class selectors have ambiguous candidate ownership.");
            var policy = new NativeVariantEquivalence(); family.CopyNativeVariantPolicy(policy, sourceShaderHash);
            var partitions = singlePassFeatures
                ? PartitionNativeFunctionClasses(classes, cohorts[camera[0].index].States, policy.Features)
                : new[] { new NativeClassPartition { Stages = classes, Conditions = new Dictionary<string, bool>(StringComparer.Ordinal) } };
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
            {
                var material = manager.GetBaseField(assets, info);
                return Number(Get(material, "m_Shader"), "m_FileID") == 0 && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId;
            }).Select(info => info.PathId).ToArray();
            Require(owners.Length > 0, "Native function classes require exact stored local Material owners.");
            var proofs = new List<NativeVariantEquivalence>();
            foreach (var partition in partitions)
            {
                var required = ReadNativeClassDiscriminators(partition.Stages);
                required.UnionWith(partition.Conditions.Keys);
                Require(required.All(policy.Features.Contains), "Native function class discriminator is outside the original family policy.");
                var partitionCohorts = camera.Select(item => new MaterialFeatureCohorts
                {
                    Features = cohorts[item.index].Features,
                    States = cohorts[item.index].States.Where(state => partition.Conditions.All(condition =>
                        state.TryGetValue(condition.Key, out bool value) && value == condition.Value)).ToArray(),
                    RetainsInstancing = cohorts[item.index].RetainsInstancing
                }).ToArray();
                var projections = JoinNativeClassCohorts(partitionCohorts, required);
                foreach (var projection in projections)
                {
                    var selected = SelectNativeClassStages(partition.Stages, projection);
                    if (selected == null) return Array.Empty<NativeVariantEquivalence>();
                    foreach (var item in camera)
                    {
                        var contract = ReadNativeClassPass(tree, report, legacy, item.index, selected, family.NativeVariantMaterialGroup);
                        if (family.NativeVariantMaterialGroup == NativeMaterialGroup.TypedGlobals) ReadNativeGlobalArrays(contract, tree, assets, manager);
                        QualifyNativeVariantMaterialPolicy(family.NativeVariantMaterialGroup, tree, assets, manager, contract, report,
                            selected.Where(stage => stage.PassIndex == item.index).ToArray());
                        if (family.NativeVariantMaterialGroup == NativeMaterialGroup.TypedGlobals && !IsNativeTypedGlobals(contract) || (!singlePassFeatures && contract.Textures.Any(texture => texture.UsesCurrentCameraArrayDepth))
                            || contract.LegacyParticleArrayDepth || contract.RequiresNativeGlobalArrayProvider) return Array.Empty<NativeVariantEquivalence>();
                    }
                    var proof = new NativeVariantEquivalence { Passes = camera.Select(item => item.index).ToArray(), Owners = owners, Stages = selected,
                        Properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")), EquivalentKeywords = policy.Features.Where(key => !required.Contains(key)).ToArray(),
                        RepresentativeStates = policy.Features.ToDictionary(key => key, key => projection.TryGetValue(key, out bool enabled) && enabled, StringComparer.Ordinal) };
                    family.CopyNativeVariantPolicy(proof, sourceShaderHash); proofs.Add(proof);
                }
            }
            return proofs.ToArray();
        }

        private static bool UsesIncompatibleNativeVariantSourcePolicy(byte[] bytes, ShaderConversionReport report)
        {
            if (!HasNativeAuthoredMaterialGroupReport(report)
                || HasNativeStarNestMaterialProfile(report)
                || HasNativeFloatGlobalReport(report) || HasNativeGlobalArrayReport(report)
                || report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalSinglePassBloomFogResource"))
                return false;

            // Follow ordinary preparation's earlier source-family precedence. A reader
            // that can also qualify does not replace the family actually selected there.
            if (TryReadTessellationMaterialFeatureFamily(bytes, report, out _)
                || TryReadOriginalSpiNativeGlobalsFamily(bytes, report, out _)
                || HasOriginalSpsNativeGlobalsReport(report)
                    && TryReadOriginalSpsNativeGlobalsFamily(bytes, report, out _)
                || TryReadOriginal2021MaterialFeatureFamily(bytes, report, out _)
                || report.MonoToSpi != null
                    && (TryReadCurrentSpiMonoDepthFeatureFamily(bytes, report, out _)
                        || TryReadSinglePassMonoMaterialFeatureFamily(bytes, report, out _))
                || TryReadSinglePassMaterialFeatureFamily(bytes, report, out _))
                return false;

            // The ordinary preview selects Sprite before Line and associated-camera
            // families. Its resolver cannot consume the generic typed-global receipt.
            if (TryReadNativeSpriteMaterialFeatureFamily(bytes, report, out _)) return true;

            // Generated line inputs retain their selected ABI, texture defaults and
            // exact owner resolver. Ordinary class receipts cannot supply that policy.
            if (TryReadNativeLineMaterialFeatureFamily(bytes, report, out _)) return true;

            // This optional receipt cannot carry associated Material owners, keyword
            // scopes and source capability policy. Keep their exact ordinary resolver.
            return TryReadAssociatedCameraMaterialFeatureFamily(bytes, report, out _);
        }

        private sealed class NativeClassPartition
        {
            internal List<PreviewEquivalentCameraStage[]> Stages;
            internal Dictionary<string, bool> Conditions;
        }

        private static NativeClassPartition[] PartitionNativeFunctionClasses(List<PreviewEquivalentCameraStage[]> classes,
            IReadOnlyDictionary<string, bool>[] states, string[] features)
        {
            var partitions = new List<NativeClassPartition>();
            void Add(List<PreviewEquivalentCameraStage[]> stages, IReadOnlyDictionary<string, bool>[] sourceStates,
                Dictionary<string, bool> conditions)
            {
                Require(sourceStates.Length != 0 && sourceStates.All(state => state.Count == features.Length
                    && features.All(state.ContainsKey) && conditions.All(condition => state.TryGetValue(condition.Key, out bool value)
                        && value == condition.Value)), "Native function partition conditions disagree with their complete source feature states.");
                // Split only labels invariant within every complete function/layout class.
                // Each branch retains its discriminator, so conditional neutral labels never
                // create overlapping receipts or choose between different functions.
                var splitters = features.OrderBy(feature => feature, StringComparer.Ordinal).Where(feature =>
                    !conditions.ContainsKey(feature) && sourceStates.Select(state => state[feature]).Distinct().Count() == 2
                    && stages.All(groups => groups.All(group => group.Selectors.Select(keys => keys.Contains(feature)).Distinct().Count() == 1))).ToArray();
                // Correlated invariant labels give no precedence for absent cross states.
                // Require their complete represented joint domain without enumerating it.
                long domainSize = 1;
                foreach (var unused in splitters) { domainSize *= 2; if (domainSize > sourceStates.Length) break; }
                bool completeDomain = domainSize <= sourceStates.Length && sourceStates.Select(state =>
                    string.Concat(splitters.Select(feature => state[feature] ? "1" : "0"))).Distinct(StringComparer.Ordinal).LongCount() == domainSize;
                string split = completeDomain ? splitters.FirstOrDefault() : null;
                if (split == null)
                {
                    // Retain a branch invariant only when an otherwise neutral equal-function
                    // class would reintroduce its opposite label. Existing discriminators
                    // already filter their alternatives; same-valued and absent labels stay neutral.
                    var discriminators = ReadNativeClassDiscriminators(stages);
                    foreach (string feature in features)
                        if (!discriminators.Contains(feature) && sourceStates.All(state => state[feature] == sourceStates[0][feature])
                            && stages.Any(groups => groups.Any(group => group.Selectors.Any(keys => keys.Contains(feature))
                                && group.Selectors.Any(keys => !keys.Contains(feature)))))
                            conditions[feature] = sourceStates[0][feature];
                    partitions.Add(new NativeClassPartition { Stages = stages, Conditions = conditions });
                    return;
                }
                foreach (bool enabled in new[] { false, true })
                {
                    var branch = stages.Select(groups =>
                    {
                        bool observes = groups.SelectMany(group => group.Selectors).Any(keys => keys.Contains(split));
                        return observes ? groups.Where(group => group.Selectors[0].Contains(split) == enabled).ToArray() : groups;
                    }).ToList();
                    Require(branch.All(groups => groups.Length != 0), "Native function partition loses an original executable stage.");
                    var selectedStates = sourceStates.Where(state => state[split] == enabled).ToArray();
                    var selectedConditions = new Dictionary<string, bool>(conditions, StringComparer.Ordinal) { [split] = enabled };
                    Add(branch, selectedStates, selectedConditions);
                }
            }
            Add(classes, states, new Dictionary<string, bool>(StringComparer.Ordinal));
            return partitions.ToArray();
        }

        private static HashSet<string> ReadNativeClassDiscriminators(List<PreviewEquivalentCameraStage[]> classes)
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            foreach (var groups in classes)
            foreach (string feature in groups.SelectMany(group => group.Selectors).SelectMany(keys => keys).Distinct(StringComparer.Ordinal))
            {
                bool[] values = groups.SelectMany(group => group.Selectors).Select(keys => keys.Contains(feature)).Distinct().ToArray();
                // Constant labels never distinguish this stage's functions. A varying label is
                // neutral only if every complete function/layout class contains both values.
                if (values.Length == 2 && groups.Any(group => group.Selectors.Select(keys => keys.Contains(feature)).Distinct().Count() == 1)) required.Add(feature);
            }
            return required;
        }

        private static PreviewEquivalentCameraStage[] SelectNativeClassStages(List<PreviewEquivalentCameraStage[]> classes,
            IReadOnlyDictionary<string, bool> projection)
        {
            var selected = new List<PreviewEquivalentCameraStage>();
            foreach (var stageClasses in classes)
            {
                var domain = new HashSet<string>(stageClasses.SelectMany(group => group.Selectors).SelectMany(keys => keys), StringComparer.Ordinal);
                var matches = stageClasses.Where(group => group.Selectors.Any(keys => projection.All(state => !domain.Contains(state.Key)
                    || keys.Contains(state.Key) == state.Value))).ToArray();
                // Sparse or correlated labels cannot erase a distinct function or invent a closest match.
                if (matches.Length != 1) return null;
                var match = matches[0];
                var positions = Enumerable.Range(0, match.Selectors.Length).Where(index => projection.All(state => !domain.Contains(state.Key)
                    || match.Selectors[index].Contains(state.Key) == state.Value)).ToArray();
                selected.Add(new PreviewEquivalentCameraStage(match.PassIndex, match.Stage, positions.Select(index => match.ProgramIndices[index]).ToArray(),
                    match.DxbcSha256, match.EnvelopeSha256, match.MetadataSha256, positions.Select(index => match.Selectors[index]).ToArray(),
                    positions.Select(index => match.OriginalProgramIndices[index]).ToArray(), match.OriginalDxbcSha256, match.OriginalEnvelopeSha256, match.OriginalMetadataSha256));
            }
            return selected.ToArray();
        }

        private static IReadOnlyDictionary<string, bool>[] JoinNativeClassCohorts(MaterialFeatureCohorts[] passes, HashSet<string> required)
        {
            const int maximumSelectorCells = 16 * 2048; // Same stored-cohort work/storage budget as ReadMaterialFeatureCohorts.
            var result = new[] { new Dictionary<string, bool>(StringComparer.Ordinal) };
            foreach (var pass in passes)
            {
                var projected = pass.States.Select(state => state.Where(pair => required.Contains(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal))
                    .GroupBy(state => string.Join(";", state.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value)), StringComparer.Ordinal)
                    .Select(group => group.First()).ToArray();
                var joined = new Dictionary<string, Dictionary<string, bool>>(StringComparer.Ordinal);
                var shared = pass.Features.Where(required.Contains).Where(key => result.Length != 0 && result[0].ContainsKey(key)).OrderBy(key => key, StringComparer.Ordinal).ToArray();
                string SharedIdentity(IReadOnlyDictionary<string, bool> state) => string.Join("", shared.Select(key => state[key] ? "1" : "0"));
                var compatible = projected.GroupBy(SharedIdentity, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
                foreach (var left in result)
                {
                    if (!compatible.TryGetValue(SharedIdentity(left), out var rightStates)) continue;
                    foreach (var right in rightStates)
                    {
                        var state = new Dictionary<string, bool>(left, StringComparer.Ordinal);
                        foreach (var pair in right) state[pair.Key] = pair.Value;
                        string identity = string.Join(";", state.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));
                        joined[identity] = state;
                        Require((long)joined.Count * Math.Max(1, required.Count) <= maximumSelectorCells, "Native function class selector storage exceeds the existing cohort budget.");
                    }
                }
                result = joined.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray();
            }
            Require(result.All(state => required.All(state.ContainsKey)), "Native function class has an unwitnessed discriminator.");
            return result;
        }

        private static PreviewMonoShaderContract ReadNativeClassPass(AssetTypeValueField tree, ShaderConversionReport report, bool legacy,
            int pass, PreviewEquivalentCameraStage[] stages, NativeMaterialGroup group)
            => ReadTree(tree, report, legacy, pass, nativeMaterialGroup: group,
                nativeVariantPrograms: stages.Where(stage => stage.PassIndex == pass).ToDictionary(stage => stage.Stage, stage => stage.ProgramIndices.ToArray(), StringComparer.Ordinal),
                nativeVariantMaterialProfile: true);

        internal static PreviewMonoShaderContract[] ReadNativeVariantClassPasses(byte[] bytes, ShaderConversionReport report, PreviewNativeVariantSelectionReceipt receipt)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                receipt.ValidateSource(bytes, report);
                var contracts = receipt.CameraPassIndices.Select(index => ReadNativeClassPass(tree, report, UsesLegacyKeywordSchema(tree), index,
                    receipt.Stages.ToArray(), receipt.MaterialGroup)).ToArray();
                var defaults = ReadMaterialTextureDefaults(tree, contracts);
                foreach (var contract in contracts)
                {
                    if (receipt.MaterialGroup == NativeMaterialGroup.TypedGlobals) ReadNativeGlobalArrays(contract, tree, assets, manager);
                    else if (receipt.NativeMaterialPolicy != null)
                    {
                        contract.MaterialTextureDefaults = defaults;
                        if (receipt.MaterialGroup == NativeMaterialGroup.AuthoredGroups) ReadNativeLineTextureDefaults(contract, tree, assets, manager);
                        contract.NativeMaterialGlobals = receipt.MaterialGroup;
                        QualifyNativeVariantMaterialPolicy(receipt.MaterialGroup, tree, assets, manager, contract, report,
                            receipt.Stages.Where(stage => stage.PassIndex == contract.PassIndex).ToArray());
                        contract.MaterialTextureDefaults = defaults;
                    }
                    else { contract.MaterialTextureDefaults = defaults; ReadNativeLineTextureDefaults(contract, tree, assets, manager); }
                    contract.SinglePassNativeInputs = receipt.SinglePassNativeInputs;
                    contract.RetainsOriginalInstancingCapability = receipt.RetainsOriginalInstancingCapability;
                    contract.RetainedSourceHasNoObjectInstancingPrograms = receipt.RetainedSourceWithoutObjectInstancing;
                    if (contract.LegacyParticleArrayDepth) ReadLegacyArrayDepthOwners(contract, tree, assets, manager);
                }
                ReadNativeTrailNoShadowDemand(tree, assets, receipt, contracts);
                return contracts;
            });
    }
}
