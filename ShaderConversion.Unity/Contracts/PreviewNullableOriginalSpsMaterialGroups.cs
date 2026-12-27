using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // Metadata qualification and exact native Material ownership are separate gates.
    // A group-free cohort retains its ordinary pass; no empty buffer is created.
    internal sealed class PreviewNullableOriginalSpsMaterialGroups
    {
        private readonly ShaderConversionReport report;
        private readonly long[] owners;
        private readonly int[] passes;
        private readonly string[] features;
        private readonly Dictionary<int, Cohort[]> cohorts;
        internal readonly string ShaderSha256;

        private sealed class Cohort
        {
            internal readonly PreviewNullableNativeMaterialGroups.Cohort MaterialGroups;
            internal readonly PreviewNullableDiscardPassProof Discard;
            internal Cohort(IReadOnlyDictionary<string, bool> states, PreviewMonoShaderContract contract,
                PreviewNullableDiscardPassProof discard)
            { MaterialGroups = new PreviewNullableNativeMaterialGroups.Cohort(states, contract); Discard = discard; }
        }

        internal PreviewNullableOriginalSpsMaterialGroups(ShaderConversionReport report,
            PreviewOriginalSpsMaterialRequirements requirements,
            IEnumerable<Tuple<int, IReadOnlyDictionary<string, bool>, PreviewMonoShaderContract, PreviewNullableDiscardPassProof>> contracts)
        {
            this.report = report;
            owners = requirements.StoredMaterialOwners.ToArray(); passes = requirements.CameraPassIndices.ToArray();
            ShaderSha256 = requirements.ShaderSha256;
            features = requirements.Cohorts.SelectMany(cohort => cohort.FeatureStates.Keys)
                .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            cohorts = contracts.GroupBy(value => value.Item1).ToDictionary(group => group.Key,
                group => group.Select(value => new Cohort(value.Item2, value.Item3, value.Item4)).ToArray());
        }

        internal bool Owns(PreviewNativeParticleRoleRequest request)
            => request != null && request.StaticMaterialSlot && ReferenceEquals(request.Report, report)
                && request.MaterialFile == report.SerializedFile && owners.Contains(request.MaterialPathId);

        internal bool OwnsPasses(IReadOnlyList<int> selected) => selected != null && selected.SequenceEqual(passes);

        internal bool Matches(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states)
            => contract != null && ReferenceEquals(contract.Report, report) && states != null
                && contract.PrimaryPassCount == passes.Length
                && states.Count == features.Length && features.All(states.ContainsKey)
                && contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals
                && contract.NativeRendererPropertyBlocks && contract.OriginalSpsView && contract.HasNonInstancedViewer
                && PreviewMonoBindings.NativeStaticPrefix(contract) && contract.Capture == null && !contract.SinglePassNativeInputs
                && !contract.CurrentCameraViewport0Diagnostic && !contract.RequiresNativeGlobalArrayProvider
                && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && !contract.Original2021DiagnosticView && !contract.RetainsOriginalInstancingCapability
                && contract.NativeVariantSelection == null
                && cohorts.TryGetValue(contract.PassIndex, out var selected)
                && selected.Count(cohort => cohort.MaterialGroups.Matches(contract, states, allowAdditionalFeatureStates: true)) == 1;

        // Complete selected-pass metadata only. The caller must still arrange for
        // the contributing pass to be drawn; this supplies no native draw schedule.
        internal bool OrderIndependentSelection(PreviewMonoShaderContract[] selected)
        {
            if (selected == null || selected.Length != passes.Length || selected.Length == 0
                || !selected.Select(contract => contract?.PassIndex ?? -1).SequenceEqual(passes)) return false;
            var states = selected[0].MaterialPassSelection?.States;
            if (states == null) return false;
            int contributing = 0;
            foreach (var contract in selected)
            {
                var actual = contract.MaterialPassSelection?.States;
                if (!Matches(contract, actual) || actual.Count != states.Count
                    || states.Any(state => !actual.TryGetValue(state.Key, out bool value) || value != state.Value)) return false;
                var cohort = cohorts[contract.PassIndex].Single(value => value.MaterialGroups.Matches(contract, actual, allowAdditionalFeatureStates: true));
                if (cohort.Discard == null && ++contributing > 1) return false;
            }
            return true;
        }

        internal PreviewMonoShaderContract Bind(PreviewMonoShaderContract contract, Material source,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
        {
            if (getter == null) throw new System.IO.InvalidDataException("Nullable original-SPS groups require their exact stored Material getter.");
            var original = colorCopy?.Original ?? source;
            var selected = owners.Where(id => getter(id) == original).ToArray();
            if (selected.Length != 1 || !original || !source || original.shader != source.shader
                || source.enableInstancing || original.enableInstancing || getter(report.ShaderPathId) != source.shader
                || colorCopy != null && colorCopy.Material != source || !Matches(contract, contract.MaterialPassSelection?.States))
                throw new System.IO.InvalidDataException("Nullable original-SPS groups lost their exact Material, Shader or selected pass/cohort.");
            colorCopy?.Validate();
            UnityEngine.Object ExactOwner(long id)
            {
                if (!source || getter(report.ShaderPathId) != source.shader)
                    throw new System.IO.InvalidDataException("Nullable original-SPS groups lost their original Shader getter.");
                return getter(id);
            }
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            var result = contract.WithStoredNativeMaterialFieldOwner(source.shader, original, ExactOwner,
                new PreviewStoredNativeMaterialFields(selected[0], group == null ? Array.Empty<string>() : group.Fields.Select(field => field.Name)));
            if (colorCopy != null) result = result.WithNativeMaterialColorCopy(colorCopy);
            result.NullableOriginalSpsMaterialGroups = this;
            return result;
        }

        internal bool Validates(PreviewMonoShaderContract contract)
        {
            if (!Matches(contract, contract.MaterialPassSelection?.States) || contract.StoredNativeMaterialOwner == null
                || !owners.Contains(contract.StoredNativeMaterialOwner.Fields.Owner)) return false;
            contract.StoredNativeMaterialOwner.Validate();
            return !contract.StoredNativeMaterialOwner.Original.enableInstancing;
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNullableOriginalSpsMaterialGroups NullableOriginalSpsMaterialGroups;
        internal static bool HasNullableOriginalSpsMaterialGroups(PreviewMonoShaderContract contract)
            => contract.NullableOriginalSpsMaterialGroups?.Validates(contract) == true;

        private static bool TryReadNullableOriginalSpsMaterialGroups(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            family = null;
            if (!HasOriginalSpsNativeMaterialReport(report)) return false;
            try
            {
                var requirements = ReadOriginalSpsMaterialRequirements(bytes, report);
                var selected = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var contracts = requirements.Cohorts.Select(cohort => {
                        var contract = ReadTree(tree, report, legacy, cohort.PassIndex, cohort.FeatureStates, NativeMaterialGroup.TypedGlobals);
                        contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                        contract.NativeRendererPropertyBlocks = true;
                        return Tuple.Create(cohort.PassIndex, cohort.FeatureStates, contract,
                            QualifyNullableDiscardPass(tree, report, cohort.PassIndex, cohort.FeatureStates, legacy));
                    }).ToArray();
                    foreach (long owner in requirements.StoredMaterialOwners)
                        ReadStoredNativeMaterialFields(tree, manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetsTools.NET.Extra.AssetClassID.Material)
                            .Single(info => info.PathId == owner)), owner, contracts.Select(value => value.Item3).ToArray());
                    return Tuple.Create(new PreviewNullableOriginalSpsMaterialGroups(report, requirements, contracts),
                        ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")));
                });
                var features = requirements.Cohorts.SelectMany(cohort => cohort.FeatureStates.Keys)
                    .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                family = new PreviewMaterialPassFamily(bytes, report, requirements.CameraPassIndices.ToArray(), features, Array.Empty<string>(),
                    nativeMaterialGlobals: NativeMaterialGroup.TypedGlobals, nativePropertyTypes: selected.Item2,
                    nativeRendererPropertyBlocks: true, snapshot: snapshot)
                    .WithNullableOriginalSpsMaterialGroups(selected.Item1);
                return true;
            }
            catch (NotSupportedException) { return false; }
        }

        internal static PreviewMonoShaderContract[] ReadNullableOriginalSpsMaterialPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states, PreviewNullableOriginalSpsMaterialGroups proof)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(proof != null && proof.OwnsPasses(passes)
                    && PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) == proof.ShaderSha256,
                    "Nullable original-SPS groups lost their complete exact Shader payload.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var contracts = passes.Select(index => {
                    var contract = ReadTree(tree, report, legacy, index, states, NativeMaterialGroup.TypedGlobals);
                    contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                    contract.NativeRendererPropertyBlocks = true;
                    Require(proof.Matches(contract, states), "Nullable original-SPS groups lost their exact selected pass/cohort.");
                    QualifyOriginalSpsMaterialInputs(tree, contract, states, legacy, null,
                        !contract.Buffers.Any(buffer => buffer.Name == "$Globals"));
                    return contract;
                }).ToArray();
                var defaults = ReadMaterialTextureDefaults(tree, contracts);
                foreach (var contract in contracts) contract.MaterialTextureDefaults = defaults;
                return contracts;
            });
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        internal PreviewNullableOriginalSpsMaterialGroups NullableOriginalSpsMaterialGroups { get; private set; }
        internal PreviewMaterialPassFamily WithNullableOriginalSpsMaterialGroups(PreviewNullableOriginalSpsMaterialGroups proof)
        { var copy = (PreviewMaterialPassFamily)MemberwiseClone(); copy.NullableOriginalSpsMaterialGroups = proof; return copy; }
    }
}
