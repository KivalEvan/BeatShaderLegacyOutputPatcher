using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMaterialPassFamily
    {
        /// <summary>Authenticates existing equal-function classes under this complete authored camera family's input and owner policy.</summary>
        /// <param name="receipts">Original immutable class receipts from the same converted Shader and stored Materials.</param>
        /// <returns>Separate policy receipts for the same private Shaders, or an empty list when this family or a selector projection is unsupported.</returns>
        /// <remarks>Rechecks all authored camera/deferred programs and the original class partition. Additional family selectors must be constant
        /// within each complete original/added camera stage. Every native selector remains captured and lifetime-validated; none is written or defaulted.
        /// This metadata operation allocates no Unity resources, supplies no inputs and changes no archive. Rendering still needs exact graph getters,
        /// complete controlled static slots, property-block precedence and any separately proved missing-channel inheritance. Strict native selection remains authoritative.</remarks>
        /// <exception cref="ArgumentNullException">The collection or a receipt is null.</exception>
        /// <exception cref="InvalidDataException">Report, Shader, stored Material, source class or complete authored policy provenance disagrees.</exception>
        /// <exception cref="NotSupportedException">The original source requires an unsupported authored input or source topology.</exception>
        public IReadOnlyList<PreviewNativeVariantSelectionReceipt> ProjectNativeAuthoredEquivalentVariantReceipts(
            IEnumerable<PreviewNativeVariantSelectionReceipt> receipts)
        {
            if (receipts == null) throw new ArgumentNullException(nameof(receipts));
            var candidates = receipts.ToArray();
            if (candidates.Any(receipt => receipt == null)) throw new ArgumentNullException(nameof(receipts));
            if (nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups
                || !HasNativeVariantMaterialPolicyShape || candidates.Length == 0)
                return Array.Empty<PreviewNativeVariantSelectionReceipt>();
            var sourceFamily = PreviewMonoShaderContract.ReadNativeAuthoredMultipassMaterialGroupsFamily(artifact.Bytes, Report);
            foreach (var receipt in candidates)
            {
                receipt.ValidateSource(artifact.Bytes, Report);
                if (receipt.SourceMaterialSha256.Count != receipt.StoredLocalMaterialIds.Count
                    || !new HashSet<long>(receipt.SourceMaterialSha256.Keys).SetEquals(receipt.StoredLocalMaterialIds))
                    throw new InvalidDataException("Authored variant projection lost a complete stored Material snapshot.");
                if (receipt.NativeMaterialPolicy != null || receipt.IsCapture || receipt.SinglePassNativeInputs
                    || receipt.NativeRendererPropertyBlocks || receipt.CompleteNativeAuthoredCameraPasses
                    || receipt.NativeAuthoredPrimaryPassCount != 0 || receipt.RetainsOriginalInstancingCapability
                    || receipt.RetainedSourceWithoutObjectInstancing
                    || receipt.MaterialGroup != PreviewMonoShaderContract.NativeMaterialGroup.None
                        && receipt.MaterialGroup != PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals)
                    return Array.Empty<PreviewNativeVariantSelectionReceipt>();
                var policy = PreviewNativeVariantMaterialPolicy.Create(sourceFamily, receipt.SourceShaderSha256);
                if (!policy.Matches(this) || !receipt.CameraPassIndices.SequenceEqual(passes))
                    throw new InvalidDataException("Authored variant projection differs from its complete original camera/deferred/input policy.");
            }
            return PreviewMonoShaderContract.WithNativeVariantTree(artifact.Bytes, Report, (tree, assets, manager) =>
                PreviewMonoShaderContract.ProjectNativeAuthoredVariantClasses(artifact.Bytes, Report, tree, assets, manager, this, candidates));
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static IReadOnlyList<PreviewNativeVariantSelectionReceipt> ProjectNativeAuthoredVariantClasses(byte[] bytes,
            ShaderConversionReport report, AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager,
            PreviewMaterialPassFamily family, PreviewNativeVariantSelectionReceipt[] receipts)
        {
            // Replay the complete original partition, including all source-function and serialized ABI associations.
            var originals = ReadNativeVariantClasses(bytes, report, tree, assets, manager);
            var projected = new List<PreviewNativeVariantSelectionReceipt>();
            foreach (var receipt in receipts)
            {
                var matches = originals.Where(proof => SameNativeVariantClass(proof, receipt)).ToArray();
                Require(matches.Length == 1, "Authored variant projection requires one complete original source-function class.");
                var original = matches[0];
                if (!original.Features.All(family.NativeVariantFeatures.Contains))
                    return Array.Empty<PreviewNativeVariantSelectionReceipt>();
                var extra = family.NativeVariantFeatures.Except(original.Features, StringComparer.Ordinal).ToArray();
                var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                bool legacy = UsesLegacyKeywordSchema(tree);
                foreach (int passIndex in family.CameraPassIndices)
                {
                    var pass = passes[passIndex];
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                    {
                        var records = Items(Get(pass, stage), "m_SubPrograms");
                        Require(records.Count > 0, "Authored variant projection lost a complete source camera stage.");
                        // A new selector may differ between passes, but cannot distinguish any existing function in one stage.
                        if (extra.Any(key => records.Select(record => Keywords(record, names, legacy).Contains(key)).Distinct().Count() != 1))
                            return Array.Empty<PreviewNativeVariantSelectionReceipt>();
                    }
                }
                var proof = new NativeVariantEquivalence
                {
                    Passes = original.Passes, Owners = original.Owners, Stages = original.Stages, Properties = family.NativeVariantProperties,
                    Captures = original.Captures,
                    EquivalentKeywords = family.NativeVariantFeatures.Where(key => original.RepresentativeStates == null
                        || original.EquivalentKeywords.Contains(key) || extra.Contains(key)).ToArray(),
                    RepresentativeStates = family.NativeVariantFeatures.ToDictionary(key => key,
                        key => original.RepresentativeStates != null && original.RepresentativeStates.TryGetValue(key, out bool value) && value,
                        StringComparer.Ordinal)
                };
                family.CopyNativeVariantPolicy(proof, receipt.SourceShaderSha256);
                var result = new PreviewNativeVariantSelectionReceipt(report, receipt.DerivedShaderPathId, receipt.NativeShaderName,
                    receipt.SourceShaderSha256, receipt.DerivedShaderSha256, proof, receipt.SourceMaterialSha256);
                // The promoted input, texture-default, static-prefix and stored-owner checks run on the actual retained class.
                ReadNativeVariantClassPasses(bytes, report, result);
                projected.Add(result);
            }
            return Array.AsReadOnly(projected.ToArray());
        }

        private static bool SameNativeVariantClass(NativeVariantEquivalence proof, PreviewNativeVariantSelectionReceipt receipt)
            => proof.MaterialGroup == receipt.MaterialGroup && proof.SinglePassNativeInputs == receipt.SinglePassNativeInputs
                && proof.NativeMaterialPolicy == null && proof.NativeRendererPropertyBlocks == receipt.NativeRendererPropertyBlocks
                && proof.CompleteNativeAuthoredCameraPasses == receipt.CompleteNativeAuthoredCameraPasses
                && proof.NativeAuthoredPrimaryPassCount == receipt.NativeAuthoredPrimaryPassCount
                && proof.RetainsOriginalInstancingCapability == receipt.RetainsOriginalInstancingCapability
                && proof.RetainedSourceWithoutObjectInstancing == receipt.RetainedSourceWithoutObjectInstancing
                && proof.Passes.SequenceEqual(receipt.CameraPassIndices) && proof.Owners.SequenceEqual(receipt.StoredLocalMaterialIds)
                && proof.Features.SequenceEqual(receipt.Features) && proof.UnexposedInputs.SequenceEqual(receipt.UnexposedInputs)
                && proof.Properties.Count == receipt.PropertyTypes.Count
                && proof.Properties.All(pair => receipt.PropertyTypes.TryGetValue(pair.Key, out int value) && value == pair.Value)
                && (proof.Captures?.Length ?? 0) == receipt.CapturePasses.Count
                && (proof.EquivalentKeywords ?? Array.Empty<string>()).SequenceEqual(receipt.EquivalentKeywords)
                && (proof.RepresentativeStates == null ? receipt.RepresentativeStates == null
                    : receipt.RepresentativeStates != null && proof.RepresentativeStates.Count == receipt.RepresentativeStates.Count
                        && proof.RepresentativeStates.All(pair => receipt.RepresentativeStates.TryGetValue(pair.Key, out bool value) && value == pair.Value))
                && proof.Stages.Length == receipt.Stages.Count && proof.Stages.Zip(receipt.Stages, SameNativeVariantStage).All(same => same);

        private static bool SameNativeVariantStage(PreviewEquivalentCameraStage left, PreviewEquivalentCameraStage right)
            => left.PassIndex == right.PassIndex && left.Stage == right.Stage && left.ProgramIndices.SequenceEqual(right.ProgramIndices)
                && left.OriginalProgramIndices.SequenceEqual(right.OriginalProgramIndices)
                && left.DxbcSha256 == right.DxbcSha256 && left.EnvelopeSha256 == right.EnvelopeSha256 && left.MetadataSha256 == right.MetadataSha256
                && left.OriginalDxbcSha256 == right.OriginalDxbcSha256 && left.OriginalEnvelopeSha256 == right.OriginalEnvelopeSha256
                && left.OriginalMetadataSha256 == right.OriginalMetadataSha256 && left.TierNeutralMetadata == right.TierNeutralMetadata
                && left.HardwareTiers.SequenceEqual(right.HardwareTiers) && left.Selectors.Length == right.Selectors.Length
                && left.Selectors.Zip(right.Selectors, (a, b) => a.SequenceEqual(b)).All(same => same);
    }
}
