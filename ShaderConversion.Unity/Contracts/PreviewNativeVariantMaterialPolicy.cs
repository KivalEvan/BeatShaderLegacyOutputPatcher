using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    // Source-family authority is separate from function equality. No group/value provider is inferred from a receipt label.
    internal sealed class PreviewNativeVariantMaterialPolicy
    {
        private readonly ShaderConversionReport report;
        private readonly string sourceShaderHash;
        private readonly PreviewMonoShaderContract.NativeMaterialGroup group;
        private readonly string[] features, unexposed;
        private readonly int[] passes;
        private readonly bool rendererPropertyBlocks, completeAuthoredCameraPasses;
        private readonly int primaryPassCount;
        private readonly IReadOnlyDictionary<string, int> properties;

        private PreviewNativeVariantMaterialPolicy(PreviewMaterialPassFamily family, string sourceShaderHash)
        {
            report = family.Report; this.sourceShaderHash = sourceShaderHash; group = family.NativeVariantMaterialGroup;
            features = family.NativeVariantFeatures; unexposed = family.NativeVariantUnexposedInputs;
            passes = family.CameraPassIndices.ToArray(); properties = family.NativeVariantProperties;
            rendererPropertyBlocks = family.NativeVariantRendererPropertyBlocks;
            completeAuthoredCameraPasses = family.NativeVariantCompleteAuthoredCameraPasses;
            primaryPassCount = family.NativeVariantPrimaryPassCount;
        }

        internal static bool Requires(PreviewMonoShaderContract.NativeMaterialGroup group)
            => group == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                || group == PreviewMonoShaderContract.NativeMaterialGroup.StarNest224
                || group == PreviewMonoShaderContract.NativeMaterialGroup.StarNest240
                || group == PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups;

        internal static PreviewNativeVariantMaterialPolicy Create(PreviewMaterialPassFamily family, string sourceShaderHash)
        {
            if (!Requires(family.NativeVariantMaterialGroup)) return null;
            if (string.IsNullOrEmpty(sourceShaderHash) || !family.HasNativeVariantMaterialPolicyShape)
                throw new System.IO.InvalidDataException("Native variant groups require their independently qualified complete source family.");
            return new PreviewNativeVariantMaterialPolicy(family, sourceShaderHash);
        }

        internal bool Matches(PreviewMaterialPassFamily family)
            => family != null && ReferenceEquals(family.Report, report) && family.HasNativeVariantMaterialPolicyShape
                && family.NativeVariantMaterialGroup == group && family.CameraPassIndices.SequenceEqual(passes)
                && family.NativeVariantFeatures.SequenceEqual(features) && family.NativeVariantUnexposedInputs.SequenceEqual(unexposed)
                && SameProperties(family.NativeVariantProperties)
                && family.NativeVariantRendererPropertyBlocks == rendererPropertyBlocks
                && family.NativeVariantCompleteAuthoredCameraPasses == completeAuthoredCameraPasses
                && family.NativeVariantPrimaryPassCount == primaryPassCount;

        internal bool Matches(PreviewMonoShaderContract.NativeVariantEquivalence proof, ShaderConversionReport candidate, string sourceHash)
            => ReferenceEquals(candidate, report) && sourceHash == sourceShaderHash && proof.MaterialGroup == group
                && !proof.SinglePassNativeInputs && !proof.RetainsOriginalInstancingCapability && !proof.RetainedSourceWithoutObjectInstancing
                && (proof.Captures == null || proof.Captures.Length == 0) && proof.Passes.SequenceEqual(passes)
                && proof.Features.SequenceEqual(features) && proof.UnexposedInputs.SequenceEqual(unexposed) && SameProperties(proof.Properties)
                && proof.NativeRendererPropertyBlocks == rendererPropertyBlocks
                && proof.CompleteNativeAuthoredCameraPasses == completeAuthoredCameraPasses
                && proof.NativeAuthoredPrimaryPassCount == primaryPassCount;

        internal void ValidateSource(byte[] bytes, ShaderConversionReport candidate, string sourceHash)
        {
            if (!ReferenceEquals(candidate, report) || sourceHash != sourceShaderHash)
                throw new System.IO.InvalidDataException("Native variant material policy belongs to another exact original Shader/report.");
            if (completeAuthoredCameraPasses && !Matches(PreviewMonoShaderContract.ReadNativeAuthoredMultipassMaterialGroupsFamily(bytes, candidate)))
                throw new System.IO.InvalidDataException("Native variant material policy lost its complete authored camera/deferred/input source proof.");
        }

        private bool SameProperties(IReadOnlyDictionary<string, int> actual)
            => actual != null && actual.Count == properties.Count
                && properties.All(pair => actual.TryGetValue(pair.Key, out int value) && value == pair.Value);
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        internal PreviewMonoShaderContract.NativeMaterialGroup NativeVariantMaterialGroup => nativeMaterialGlobals;
        internal string[] NativeVariantFeatures => (string[])features.Clone();
        internal string[] NativeVariantUnexposedInputs => (string[])unexposedInputs.Clone();
        internal IReadOnlyDictionary<string, int> NativeVariantProperties
            => nativePropertyTypes?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        internal bool NativeVariantRendererPropertyBlocks => nativeRendererPropertyBlocks;
        internal bool NativeVariantCompleteAuthoredCameraPasses => completeNativeAuthoredCameraPasses;
        internal int NativeVariantPrimaryPassCount => nativeAuthoredPrimaryPassCount;
        internal bool HasNativeVariantMaterialPolicyShape
            => PreviewNativeVariantMaterialPolicy.Requires(nativeMaterialGlobals) && !singlePassNativeInputs && !cameraCapture
                && !RequiresOriginalSpiScalarNativeMaterialOwner && !UsesArrayBoundsRepairCameraFamily
                && !retainOriginalInstancingCapability && !retainedSourceWithoutObjectInstancing
                && !original2021Features && !nativeSpriteFeatures && !nativeLineFeatures && !nativeBillboardBodyTrail
                && !currentSpiMonoDepthFeatures && !tessellationFeatures && associatedCameraMaterialOwners == null
                && keywordOverridability == null && nativePropertyTypes != null
                && (nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups
                    ? nativeRendererPropertyBlocks && completeNativeAuthoredCameraPasses && passes.Length >= 2 && passes.Length <= 8
                        && nativeAuthoredPrimaryPassCount >= passes.Length && nativeAuthoredPrimaryPassCount <= 8
                        && !nativeMixedMaterialGroups && !nativeStaticMixedMaterialGroups && !nativeCameraMixedMaterialGroups
                    : !nativeRendererPropertyBlocks && !completeNativeAuthoredCameraPasses && nativeAuthoredPrimaryPassCount == 0 && passes.Length == 1);
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private static PreviewMaterialPassFamily ReadNativeVariantSourceFamily(byte[] bytes, ShaderConversionReport report,
            PreviewMaterialPassFamily ordinary)
        {
            // These same earlier readers own the preview's source material policy. They
            // recheck all original cohorts and stored owners; function equality adds no provider.
            if (HasNativeStarNestMaterialProfile(report)) return ReadNativeStarNestMaterialFamily(bytes, report);
            if (HasNativeFloatGlobalReport(report) || HasNativeGlobalArrayReport(report)) return ordinary;
            if (TryReadTessellationMaterialFeatureFamily(bytes, report, out _)
                || TryReadOriginalSpiNativeGlobalsFamily(bytes, report, out _)) return ordinary;
            return HasOriginalSpsNativeGlobalsReport(report) && TryReadOriginalSpsNativeGlobalsFamily(bytes, report, out var family)
                ? family : ordinary;
        }

        private static void QualifyNativeVariantMaterialPolicy(NativeMaterialGroup group, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, PreviewMonoShaderContract contract, ShaderConversionReport report,
            PreviewEquivalentCameraStage[] stages)
        {
            if (!PreviewNativeVariantMaterialPolicy.Requires(group)) return;
            Require(ReferenceEquals(contract.Report, report) && stages.Length == 2
                && stages.All(stage => stage.PassIndex == contract.PassIndex)
                && stages.Select(stage => stage.Stage).OrderBy(value => value, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "progFragment", "progVertex" }),
                "Retained native variant group requires its complete exact camera-stage class.");
            contract.NativeMaterialGlobals = group;
            if (group == NativeMaterialGroup.AuthoredGroups)
                QualifyNativeAuthoredMaterialContract(contract, tree, assets, manager, ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")));
            else if (group == NativeMaterialGroup.OriginalSpsGlobals)
            {
                var programs = stages.ToDictionary(stage => stage.Stage, stage => stage.ProgramIndices.ToArray(), StringComparer.Ordinal);
                QualifyOriginalSpsNativeGlobals(tree, contract, null, UsesLegacyKeywordSchema(tree), programs);
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                var unexposed = new HashSet<string>(contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                    .Concat(contract.Textures.Select(texture => texture.Name)).Where(name => !properties.ContainsKey(name)), StringComparer.Ordinal);
                contract.StoredMaterialOwners = ReadOriginalSpsNativeGlobalsOwners(tree, assets, manager, report, unexposed);
            }
            else Require(IsNativeStarNestMaterialGlobals(contract), "Native variant class differs from its complete native StarNest group profile.");
        }
    }
}
