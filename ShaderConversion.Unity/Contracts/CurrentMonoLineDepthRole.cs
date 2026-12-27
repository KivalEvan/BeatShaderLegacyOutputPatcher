using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Explicit target-URP camera semantics, separate from the retained MONO producer obligations.
    internal sealed class CurrentMonoLineDepthRole
    {
        internal readonly PreviewMaterialPassFamily Family;
        internal readonly PreviewNativeDepthPropertyReceipt DepthProperty;
        internal readonly byte[] QualificationBytes;
        internal readonly long[] MaterialOwners;

        private CurrentMonoLineDepthRole(PreviewMaterialPassFamily family, PreviewNativeDepthPropertyReceipt depth,
            byte[] qualification, long[] materials)
        { Family = family; DepthProperty = depth; QualificationBytes = qualification; MaterialOwners = materials; }

        internal static bool Applies(ShaderConversionReport report)
            => report.MonoToSpi != null && report.RuntimeRequirements.Any(requirement => requirement.Kind == "MonoToSpiParticleDepth");

        internal static CurrentMonoLineDepthRole Create(byte[] current, PreviewMaterialArtifactSnapshot snapshot, ShaderConversionReport report,
            out byte[] nativeBytes)
        {
            if (!PreviewMonoShaderContract.TryReadCurrentMonoLineDepthSource(snapshot, report,
                out var family, out var depth, out var materials))
                throw new NotSupportedException("Current URP line depth requires the complete source-proved MONO depth family and local one-slot LineRenderer Material owners.");
            if (report.MonoToSpi.Pass.Lighting)
                throw new NotSupportedException("Current URP line depth supplies no lighting or shadow producer.");
            foreach (var requirement in report.RuntimeRequirements)
            {
                string binding;
                switch (requirement.Kind)
                {
                    case "MonoToSpiNativeBinding": case "MonoToSpiParticleBindings": binding = "UnityStereoViewBuffer"; break;
                    case "MonoToSpiParticleCamera": binding = "UnityPerCamera"; break;
                    case "MonoToSpiParticleDepth": binding = "_CameraDepthTexture"; break;
                    case "MaterialKeyword":
                        if (requirement.BindingName != SupportContract.Keyword || requirement.SubShaderIndex.HasValue || requirement.PassIndex.HasValue)
                            throw new NotSupportedException("Current URP line depth cannot replace an authored global selector.");
                        continue;
                    default: throw new NotSupportedException("Current URP line depth has no producer for " + requirement.Kind + ".");
                }
                if (!report.MonoToSpi.OriginalMonoOnly || report.MonoToSpi.Pass.SubShaderIndex != 0 || report.MonoToSpi.Pass.PassIndex != 0
                    || requirement.SubShaderIndex != 0 || requirement.PassIndex != 0 || requirement.BindingName != binding)
                    throw new NotSupportedException("Current URP line depth requires its exact sole-pass MONO source obligations.");
            }
            var artifact = PreviewNativeDepthPropertyArtifact.CreateCurrentMonoLineDepth(current, snapshot.Bytes, report, depth);
            var receipt = artifact.Receipts.SingleOrDefault();
            if (receipt == null) throw new NotSupportedException("Current URP line depth could not preserve its original Shader and complete local Material snapshots.");
            nativeBytes = artifact.CopyBytes();
            return new CurrentMonoLineDepthRole(family, receipt, snapshot.Bytes, materials);
        }

        internal bool Owns(PreviewMonoShaderContract contract)
            => contract != null && ReferenceEquals(contract.CurrentMonoLineDepth, this) && ReferenceEquals(contract.Report, Family.Report)
                && contract.CurrentSpiMonoDepth?.Matches(contract) == true;

        internal void RequireInputs(PreviewMonoShaderContract contract, Material source)
        {
            var owner = contract?.NativeMaterialOwner(source);
            if (!Owns(contract) || !source || source.enableInstancing || !PreviewNativeLineInputs.HasCurrentMonoDepthSourceLayout(contract)
                || !owner.HasValue || !MaterialOwners.Contains(owner.Value)
                || source.renderQueue < RenderQueueRange.transparent.lowerBound || source.renderQueue > RenderQueueRange.transparent.upperBound
                || contract.NativeScheduling != null || contract.NativeVariantSelection != null || contract.CurrentUrpForward != null
                || contract.NativeReflection != null || contract.ParticleRole != null || contract.Capture != null
                || contract.TriangleGeometryStage || contract.Tessellation != null || contract.RequiresNativeGlobalArrayProvider
                || !(string.IsNullOrEmpty(contract.AuthoredFallback) || string.Equals(contract.AuthoredFallback, "False", StringComparison.OrdinalIgnoreCase))
                || contract.RequiresCurrentCameraArrayDepth && !ReferenceEquals(contract.NativeDepthProperty, DepthProperty)
                || !contract.RequiresCurrentCameraArrayDepth && contract.NativeDepthProperty != null)
                throw new NotSupportedException("Current URP line depth lost its exact transparent source Material, selected family or private depth declaration.");
            contract.MaterialPassSelection.Validate(source);
            contract.NativeMaterialColorCopy?.Validate();
            contract.ValidateNativeDepthPropertyOwner(source);
        }

        internal void RequireRenderer(LineRenderer renderer, PreviewMonoShaderContract contract, Material source)
        {
            RequireInputs(contract, source);
            if (!renderer || renderer.GetType() != typeof(LineRenderer) || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial != source)
                throw new NotSupportedException("Current URP line depth requires its exact original one-slot native LineRenderer owner.");
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal CurrentMonoLineDepthRole CurrentMonoLineDepth;

        internal static bool CanExposeCurrentMonoLineDepth(PreviewMonoShaderContract contract)
            => contract != null && contract.CurrentSpiMonoDepth != null && contract.UsesLegacyParticleArrayDepthLayout
                && contract.PrimaryPassCount == 1 && contract.PassIndex == 0 && contract.Capture == null
                && contract.NativeScheduling == null && contract.NativeVariantSelection == null && contract.SubshaderIdentity == null
                && contract.Textures.Count(input => input.UsesCurrentCameraArrayDepth) == 1
                && contract.Textures.Any(input => input.Name == "_CameraDepthTexture" && input.Dimension == 5 && input.CurrentCameraArrayDepth != null)
                && contract.StoredMaterialOwners != null && contract.StoredMaterialOwners.Length != 0;

        internal static bool TryReadCurrentMonoLineDepthSource(PreviewMaterialArtifactSnapshot snapshot, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, out PreviewMonoShaderContract depth, out long[] materials)
        {
            depth = null; materials = null;
            var bytes = snapshot.Bytes;
            if (!CurrentMonoLineDepthRole.Applies(report) || !TryReadCurrentSpiMonoDepthFeatureFamily(bytes, report, out family, snapshot))
            { family = null; return false; }
            var proof = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                var contracts = ReadMaterialFeatureCohorts(pass, UsesLegacyKeywordSchema(tree)).States
                    .Select(states => ReadCurrentMonoSpiDepthTree(tree, pass, report, assets, manager, states)).ToArray();
                if (!contracts.All(PreviewNativeLineInputs.HasCurrentMonoDepthSourceLayout)) return null;
                var witness = contracts.FirstOrDefault(contract => CanExposeCurrentMonoLineDepth(contract));
                if (witness == null) return null;
                var owners = new HashSet<long>(witness.StoredMaterialOwners);
                var lineMaterials = assets.file.GetAssetsOfType(AssetClassID.LineRenderer)
                    .Select(info => Items(manager.GetBaseField(assets, info), "m_Materials"))
                    .Where(slots => slots.Count == 1 && Number(slots[0], "m_FileID") == 0 && owners.Contains(Get(slots[0], "m_PathID").AsLong))
                    .Select(slots => Get(slots[0], "m_PathID").AsLong).Distinct().OrderBy(id => id).ToArray();
                return lineMaterials.Length == 0 ? null : Tuple.Create(witness, lineMaterials);
            });
            if (proof == null) { family = null; return false; }
            depth = proof.Item1; materials = proof.Item2; return true;
        }

        internal PreviewMonoShaderContract WithCurrentMonoLineDepthOwner(CurrentMonoLineDepthRole role, Material source,
            Material original, long pathId, Func<long, UnityEngine.Object> getter, Shader privateShader, PreviewMaterialColorCopy colorCopy)
        {
            if (role == null || !ReferenceEquals(role.Family.Report, Report) || CurrentSpiMonoDepth?.Matches(this) != true
                || !role.MaterialOwners.Contains(pathId) || !source || !original || getter == null || getter(pathId) != original
                || source.shader != original.shader || getter(Report.ShaderPathId) != source.shader)
                throw new System.IO.InvalidDataException("Current MONO line depth requires its exact stored Material and complete selected source family.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.CurrentMonoLineDepth = role;
            copy.StoredMaterialOwners = role.DepthProperty.SourceMaterialSha256.Keys.OrderBy(id => id).ToArray();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = pathId };
            if (colorCopy != null) copy = copy.WithNativeMaterialColorCopy(colorCopy);
            if (copy.RequiresCurrentCameraArrayDepth)
                copy = copy.WithNativeDepthProperty(role.DepthProperty, role.QualificationBytes, source, privateShader, pathId, getter, colorCopy);
            role.RequireInputs(copy, source);
            return copy;
        }
    }
}
