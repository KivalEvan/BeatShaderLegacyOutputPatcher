using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // This authenticates preparation only. It cannot admit a capture into the old
    // stock nullable route: a complete native list/capture owner is also required.
    internal sealed class PreviewNullableStaticCaptureGroups
    {
        private readonly ShaderConversionReport report;
        private readonly long[] owners;
        private readonly PreviewCameraCapturePlan projectionCapture;
        private readonly CaptureCohort[] cohorts;
        internal readonly string SourceShaderSha256;
        internal readonly string NativeCaptureTexelSizeName;
        private readonly bool hasCohortWithoutGlobals;
        internal readonly bool NeedsTargetAlphaProof;
        internal int DerivativeCameraPass => projectionCapture.DerivativeOrdinaryPass;
        internal PreviewNullableStaticCaptureGroups(ShaderConversionReport report, long[] owners,
            string sourceShaderSha256, PreviewCameraCapturePlan capture,
            IEnumerable<Tuple<IReadOnlyDictionary<string, bool>, PreviewMonoShaderContract>> cohorts, bool allowCaptureTexelSize = false,
            OriginalSpiCaptureCameraAliasProof originalCamera = null)
        {
            this.report = report; this.owners = (long[])owners.Clone(); SourceShaderSha256 = sourceShaderSha256;
            projectionCapture = capture;
            var selected = cohorts.ToArray();
            hasCohortWithoutGlobals = selected.Any(value => PreviewMonoShaderContract.IsConvertedCaptureWithoutGlobals(value.Item2));
            NeedsTargetAlphaProof = capture.Named && hasCohortWithoutGlobals;
            this.cohorts = selected.Select(value => new CaptureCohort(value.Item1, value.Item2, originalCamera)).ToArray();
            if (allowCaptureTexelSize)
            {
                var names = selected.Select(value => PreviewMonoShaderContract.ReadRetainedCaptureTexelSizeField(value.Item2)?.Name)
                    .Where(name => name != null).Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length > 1) throw new NotSupportedException("Capture texel-size cohorts disagree on their exact native field.");
                NativeCaptureTexelSizeName = names.SingleOrDefault();
            }
        }
        private sealed class CaptureCohort
        {
            private readonly PreviewNullableNativeMaterialGroups.Cohort materialGroups;
            private readonly PreviewNullableNativeMaterialGroups.Cohort privateCameraGroups;
            private readonly OriginalSpiCaptureCameraAliasProof originalCamera;
            private readonly PreviewCameraCapturePlan capture;
            internal CaptureCohort(IReadOnlyDictionary<string, bool> states, PreviewMonoShaderContract contract,
                OriginalSpiCaptureCameraAliasProof originalCamera)
            {
                materialGroups = new PreviewNullableNativeMaterialGroups.Cohort(states, contract);
                this.originalCamera = originalCamera;
                if (originalCamera != null)
                    privateCameraGroups = new PreviewNullableNativeMaterialGroups.Cohort(states,
                        PreviewMonoShaderContract.WithOriginalSpiCaptureCameraAlias(contract, originalCamera));
                capture = contract.Capture;
            }
            internal bool Matches(PreviewMonoShaderContract contract)
                => SameCapture(contract.Capture, capture) && (materialGroups.Matches(contract)
                    || originalCamera != null && ReferenceEquals(contract.PreparedNamedCaptureMaterial?.Prepared.Shader.OriginalSpiCamera, originalCamera)
                        && privateCameraGroups.Matches(contract));
        }
        internal bool Owns(PreviewNativeParticleRoleRequest request)
            => request != null && request.StaticMaterialSlot && request.MaterialSlotCount > 0
                && (request.NullSlots.Count > 0 || request.IsCompleteStaticCaptureArray)
                && ReferenceEquals(request.Report, report) && request.MaterialFile == report.SerializedFile
                && owners.Contains(request.MaterialPathId);
        internal bool MatchesRoleProof(PreviewNativeParticleRoleRequest request)
            => Owns(request) && request.NullableCaptureGroups?.Owns(request) == true
                && request.NullableCaptureGroups.SourceShaderSha256 == SourceShaderSha256
                && SameCapture(request.NullableCaptureGroups.projectionCapture, projectionCapture);
        internal void ValidateProjection(PreviewNativeParticleRoleRequest request, string currentShaderHash,
            PreviewCameraCaptureArtifact artifact)
        {
            if (!Owns(request) || artifact == null
                || !artifact.ShaderLineage.TryGetValue(Tuple.Create(report.SerializedFile, report.ShaderPathId), out var lineage)
                || lineage.Item1 != SourceShaderSha256 || lineage.Item2 != currentShaderHash
                || !artifact.Contracts.Any(contract => ReferenceEquals(contract.Report, report) && SameCapture(contract.Capture, projectionCapture)))
                throw new System.IO.InvalidDataException("Nullable capture projection lost its exact original Shader, capture derivative or continuation lineage.");
        }
        private static bool SameCapture(PreviewCameraCapturePlan actual, PreviewCameraCapturePlan capture)
            => actual != null && actual.Named == capture.Named && actual.TextureName == capture.TextureName
                && actual.TextureDimension == capture.TextureDimension && actual.SourceCapturePass == capture.SourceCapturePass
                && actual.SourceOrdinaryPass == capture.SourceOrdinaryPass && actual.DerivativeOrdinaryPass == capture.DerivativeOrdinaryPass
                && actual.CapturePassSha256 == capture.CapturePassSha256 && actual.OrdinaryPassSha256 == capture.OrdinaryPassSha256
                && actual.ShadowPassSha256 == capture.ShadowPassSha256
                && actual.RequiresPairedCamera == capture.RequiresPairedCamera && actual.RequiresSingleViewCamera == capture.RequiresSingleViewCamera
                && actual.OriginallyUnexposedInputs.OrderBy(name => name, StringComparer.Ordinal)
                    .SequenceEqual(capture.OriginallyUnexposedInputs.OrderBy(name => name, StringComparer.Ordinal))
                && actual.OriginallyUnexposedTextureDimensions.Count == capture.OriginallyUnexposedTextureDimensions.Count
                && actual.OriginallyUnexposedTextureDimensions.All(pair =>
                    capture.OriginallyUnexposedTextureDimensions.TryGetValue(pair.Key, out int dimension) && dimension == pair.Value);
        private bool Matches(PreviewMonoShaderContract contract)
            => contract != null && ReferenceEquals(contract.Report, report) && contract.PassIndex == projectionCapture.DerivativeOrdinaryPass
                && contract.PrimaryPassCount == projectionCapture.DerivativePassCount && contract.NativeRendererPropertyBlocks
                && contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals
                // Exact cohort matching below also checks the complete prepared bank layout.
                && (PreviewMonoShaderContract.IsNativeTypedGlobals(contract) || hasCohortWithoutGlobals
                    && PreviewMonoShaderContract.IsConvertedCaptureWithoutGlobals(contract))
                && PreviewMonoBindings.NativeStaticPrefix(contract)
                && !contract.SinglePassNativeInputs && !contract.RequiresNativeGlobalArrayProvider
                && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && !contract.Original2021DiagnosticView && !contract.RetainsOriginalInstancingCapability
                && contract.NativeVariantSelection == null
                && cohorts.Any(cohort => cohort.Matches(contract));
        internal PreviewMonoShaderContract Bind(PreviewMonoShaderContract contract, Material source,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy, PreparedCaptureOrdinaryDispatch dispatch = null)
        {
            if (getter == null) throw new System.IO.InvalidDataException("Nullable capture groups require their exact stored Material getter.");
            var original = colorCopy?.Original ?? source;
            var selected = owners.Where(id => getter(id) == original).ToArray();
            if (selected.Length != 1 || !original || !source || original.shader != source.shader
                || getter(report.ShaderPathId) != source.shader || colorCopy != null && colorCopy.Material != source)
                throw new System.IO.InvalidDataException("Nullable capture groups lost their exact stored Material, Shader or checked caller-copy identity.");
            dispatch?.QualifySelection(contract);
            if ((source.enableInstancing || original.enableInstancing) && (dispatch == null || !dispatch.Owns(contract, source, original)))
                throw new NotSupportedException("Nullable capture groups require disabled object instancing on the exact original and submission Materials; an enabled source capability needs a separately qualified non-object-instanced capture dispatch role.");
            if (!Matches(contract))
                throw new System.IO.InvalidDataException("Nullable capture groups lost their exact selected capture/pass, native buffer layout or effective feature cohort.");
            colorCopy?.Validate();
            var globals = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            var result = contract.WithStoredNativeMaterialFieldOwner(source.shader, original, getter,
                new PreviewStoredNativeMaterialFields(selected[0], globals == null ? Array.Empty<string>() : globals.Fields.Select(field => field.Name)));
            result.PreparedCaptureWithoutGlobals = globals == null;
            if (colorCopy != null) result = result.WithNativeMaterialColorCopy(colorCopy);
            result.NullableStaticCaptureGroups = this;
            result.PreparedCaptureOrdinaryDispatch = dispatch;
            dispatch?.Validate(result);
            return result;
        }
        internal bool Validates(PreviewMonoShaderContract contract)
        {
            if (!Matches(contract) || contract.StoredNativeMaterialOwner == null
                || !owners.Contains(contract.StoredNativeMaterialOwner.Fields.Owner)) return false;
            contract.StoredNativeMaterialOwner.Validate();
            contract.PreparedCaptureOrdinaryDispatch?.Validate(contract);
            return !contract.StoredNativeMaterialOwner.Original.enableInstancing || contract.PreparedCaptureOrdinaryDispatch != null;
        }
        internal bool SuppliesNativeCaptureTexelSize(PreviewMonoShaderContract contract)
            => NativeCaptureTexelSizeName != null && Matches(contract)
                && PreviewMonoShaderContract.ReadRetainedCaptureTexelSizeField(contract)?.Name == NativeCaptureTexelSizeName;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNullableStaticCaptureGroups NullableStaticCaptureGroups;
        // The compiled continuation really has no Material globals bank, rather
        // than an unread, empty or unavailable declaration that needs a provider.
        internal bool PreparedCaptureWithoutGlobals;
        private static bool CanPrepareCaptureWithoutGlobals(PreviewMonoShaderContract contract,
            IReadOnlyDictionary<string, int> properties, bool allowNamed, bool allowUrpOpaqueCapture)
        {
            if (!IsConvertedCaptureWithoutGlobals(contract)) return false;
            // Named captures still require the independent target-alpha proof. An unnamed
            // URP scene-color pass may keep its properties solely in authored banks.
            if (contract.Capture.Named) return allowNamed;
            if (!allowUrpOpaqueCapture) return false;
            bool hasBank = false;
            foreach (var bank in contract.Buffers)
            {
                // Engine and converted camera banks have separate producer checks.
                if (PreviewMonoBindings.IsDiagnosticBuffer(bank.Name)) continue;
                if (!IsPreparedCaptureMaterialGroup(bank, properties)) return false;
                hasBank = true;
            }
            return hasBank;
        }

        internal static bool IsConvertedCaptureWithoutGlobals(PreviewMonoShaderContract contract)
        {
            if (contract.NativeMaterialGlobals != NativeMaterialGroup.TypedGlobals || contract.Capture == null
                || contract.Capture.TextureDimension != 2 || contract.Report.StructuralStageOccurrences == null
                || !contract.HasNonInstancedViewer) return false;
            foreach (var buffer in contract.Buffers)
                if (buffer.Name == "$Globals" || buffer.DeferredOriginalInstancing || buffer.Name == "UnityDrawCallInfo"
                    || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)) return false;
            return true;
        }

        internal static bool HasNullableStaticCaptureGroups(PreviewMonoShaderContract contract)
            => contract.NullableStaticCaptureGroups?.Validates(contract) == true;

        internal static bool TryReadNativeNullableStaticCaptureFamily(PreparationArchive bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, out string reason, PreviewMaterialArtifactSnapshot snapshot, bool allowUrpOpaqueCapture = false,
            OriginalSpiCaptureCameraAliasProof originalCamera = null, bool allowMissingCaptureGlobals = false)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!PreviewCameraCaptureArtifact.DeclaresCapture(report))
            {
                reason = "The Shader report declares no capture.";
                return false;
            }
            try
            {
                // Projection exposes the complete pass's resource union. Binding still
                // requires the exact selected cohort's capture and native groups.
                var source = ReadCameraCaptureFamily(bytes, report, snapshot, out var captureContracts);
                var native = originalCamera == null ? source.WithPreparedCapturePropertyBlocks(allowUrpOpaqueCapture, allowMissingCaptureGlobals)
                    : source.WithOriginalSpiCapturePropertyBlocks(originalCamera, allowUrpOpaqueCapture);
                var proof = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                    var passes = Items(subs[0], "m_Passes");
                    if (!CurrentNamedCaptureCameraProof.HasIsolatedCaptureSource(subs)
                        || subs.Count != 1 && (!allowUrpOpaqueCapture || originalCamera != null || captureContracts.Single().Capture.Named)
                        || passes.Count != 1 + (originalCamera?.DerivativePassCount ?? 1) || native.CameraPassIndices.Count != 1
                        || native.CameraPassIndices[0] != 1 || Number(passes[0], "m_Type") != 2 || Number(passes[1], "m_Type") != 0)
                        throw new NotSupportedException("Nullable capture preparation requires one initial named capture and its sole native camera continuation.");
                    var features = ReadMaterialFeatureCohorts(passes[1], UsesLegacyKeywordSchema(tree));
                    if (features.RetainsInstancing && originalCamera?.CaptureTextureDimension != 5)
                        throw new NotSupportedException("Nullable capture with retained object-instancing variants requires a proved paired static dispatch.");
                    var storedOwners = new Lazy<StoredMaterialOwner[]>(() => ReadStoredMaterialOwners(assets, manager, report.ShaderPathId));
                    var cohorts = features.States.Select(states => {
                        var contract = ReadInitialCapture(tree, assets, manager, report, states, originalCamera != null,
                            captureContracts.Single().Capture.TextureDimension, storedOwners, originalCamera).Item1.Single();
                        contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                        contract.NativeRendererPropertyBlocks = true;
                        if (!contract.Capture.Named && !allowUrpOpaqueCapture || contract.Capture.RequiresSingleViewCamera)
                            throw new NotSupportedException("Nullable capture preparation needs a named capture or an explicit URP opaque-color policy, with a paired-capable camera contract.");
                        if (!(IsNativeTypedGlobals(contract) || originalCamera == null
                            && CanPrepareCaptureWithoutGlobals(contract, native.NativePropertyTypes, allowMissingCaptureGlobals, allowUrpOpaqueCapture))
                            || !PreviewMonoBindings.NativeStaticPrefix(contract))
                            throw new NotSupportedException("Nullable capture preparation needs a complete typed native group and canonical object prefix.");
                        return Tuple.Create(states, contract);
                    }).ToArray();
                    var owners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
                    Require(owners.Length != 0, "Nullable capture preparation has no exact local Material owners.");
                    foreach (long owner in owners)
                        ReadStoredNativeMaterialFields(tree, manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetsTools.NET.Extra.AssetClassID.Material)
                            .Single(info => info.PathId == owner)), owner, cohorts.Select(value => value.Item2).ToArray());
                    return new PreviewNullableStaticCaptureGroups(report, owners,
                        PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)), captureContracts.Single().Capture, cohorts,
                        allowUrpOpaqueCapture, originalCamera);
                });
                family = native.WithNullableStaticCaptureGroups(proof);
                reason = null;
                return true;
            }
            catch (NotSupportedException failure)
            {
                reason = failure.Message;
                return false;
            }
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        internal PreviewNullableStaticCaptureGroups NullableStaticCaptureGroups { get; private set; }
        internal PreviewMaterialPassFamily WithNullableStaticCaptureGroups(PreviewNullableStaticCaptureGroups proof)
        { var copy = (PreviewMaterialPassFamily)MemberwiseClone(); copy.NullableStaticCaptureGroups = proof; return copy; }
    }
}
