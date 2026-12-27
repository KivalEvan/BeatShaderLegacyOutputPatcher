using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Whether the selected input reader has its required immutable metadata scope.</summary>
    public enum PreviewMaterialInputDispositionStatus
    {
        /// <summary>The applicable graph-dependent route cannot be inspected without its complete graph scope.</summary>
        MissingRequiredGraphScope,
        /// <summary>Immutable metadata qualifies; all actual native owners, selected cohorts and input providers remain unfulfilled.</summary>
        QualifiedButUnfulfilled
    }

    /// <summary>The evidence available for the separate ordinary texture-default owner query.</summary>
    public enum PreviewMaterialOwnerDiscoveryDisposition
    {
        /// <summary>No shared owner proof is available; retain the existing ordinary reader and its errors.</summary>
        RequiresOrdinaryReader,
        /// <summary>The selected direct ordinary contract already contains the exact owner requirement.</summary>
        OrdinaryContract,
        /// <summary>The existing qualified family owns this query's input policy; an ordinary field query is inapplicable.</summary>
        QualifiedFamily
    }

    /// <summary>The metadata reader selected for one exact artifact/report and preview context.</summary>
    /// <remarks>A successful decision is qualified but unfulfilled: resolve any family against the original live Material,
    /// then retain the existing native owner, selector, renderer, camera, input and lifetime checks. It allocates no native
    /// resources and grants no registration or rendering admission. A qualified decision contains exactly one of Family and
    /// Contract. Missing scope contains neither.</remarks>
    public sealed class PreviewMaterialInputDisposition
    {
        /// <summary>Metadata scope status; neither value grants native rendering admission.</summary>
        public PreviewMaterialInputDispositionStatus Status { get; }
        /// <summary>The selected existing metadata reader, for diagnostics.</summary>
        public string Reader { get; }
        /// <summary>The selected family requiring live Material/cohort resolution, or null for a direct contract.</summary>
        public PreviewMaterialPassFamily Family { get; }
        /// <summary>The selected direct input contract, or null while Material/cohort resolution is required.</summary>
        public PreviewMonoShaderContract Contract { get; }
        /// <summary>True when the associated-camera route still requires the consuming runtime's bloom/fog service.</summary>
        public bool RequiresAssociatedCameraBloomFog { get; }
        /// <summary>Whether owner discovery has direct evidence or must retain the existing ordinary-reader query.</summary>
        public PreviewMaterialOwnerDiscoveryDisposition OwnerDiscovery { get; }
        internal PreviewMaterialInputDisposition(string reader, PreviewMaterialPassFamily family, bool requiresAssociatedCameraBloomFog = false,
            bool qualifiesOwnerDiscovery = false)
        {
            Reader = reader; Family = family; RequiresAssociatedCameraBloomFog = requiresAssociatedCameraBloomFog;
            Status = PreviewMaterialInputDispositionStatus.QualifiedButUnfulfilled;
            OwnerDiscovery = qualifiesOwnerDiscovery ? PreviewMaterialOwnerDiscoveryDisposition.QualifiedFamily
                : PreviewMaterialOwnerDiscoveryDisposition.RequiresOrdinaryReader;
        }
        internal PreviewMaterialInputDisposition(string reader, PreviewMonoShaderContract contract, bool ordinaryOwnerContract = false)
        {
            Reader = reader; Contract = contract; Status = PreviewMaterialInputDispositionStatus.QualifiedButUnfulfilled;
            OwnerDiscovery = ordinaryOwnerContract ? PreviewMaterialOwnerDiscoveryDisposition.OrdinaryContract
                : PreviewMaterialOwnerDiscoveryDisposition.RequiresOrdinaryReader;
        }
        internal PreviewMaterialInputDisposition(string reader)
        { Reader = reader; Status = PreviewMaterialInputDispositionStatus.MissingRequiredGraphScope; }
    }

    public sealed partial class PreviewMaterialArtifactSnapshot
    {
        private sealed class InputDispositionEntry
        {
            internal ShaderConversionReport Report;
            internal bool XrActive;
            internal OriginalUnadmittedShaderGraphResult Graph;
            internal PreviewMaterialInputDisposition Value;
        }
        private readonly List<InputDispositionEntry> inputDispositions = new List<InputDispositionEntry>();

        /// <summary>Selects the existing input reader once for this artifact/report and explicit preview context.</summary>
        /// <param name="report">Exact converted report; do not mutate it or its graph while the snapshot is retained.</param>
        /// <param name="xrActive">The consuming runtime's XR mode. Discovery must pass an explicit mode without querying Unity.</param>
        /// <param name="graph">Complete immutable graph scope for graph-dependent readers, or null for a standalone artifact.</param>
        /// <param name="deferMissingGraphScope">For background owner discovery only: return MissingRequiredGraphScope for an applicable
        /// graph-dependent capture reader without its graph. The normal runtime call preserves that reader's missing-context exception.</param>
        /// <returns>A cached successful metadata decision, or an uncached explicit missing-scope result when requested.
        /// A family's selected cohort and all live input providers remain unfulfilled.</returns>
        /// <remarks>Optional readers returning false are NotApplicable and preserve the existing reader order. A matched reader's
        /// unsupported or invalid evidence is not downgraded to NotApplicable. Only successful metadata is cached, by exact report
        /// and graph reference and XR mode. Calls on one snapshot are serialized; no live Unity values or failures are cached.
        /// Legacy runtime and programless-primary admission remain separate consumer gates.</remarks>
        /// <exception cref="ArgumentNullException">The report is absent, or a graph-dependent runtime reader has no graph scope.</exception>
        /// <exception cref="NotSupportedException">The selected reader does not support the proved input requirements.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact report, artifact, selector, layout or owner evidence is inconsistent.</exception>
        public PreviewMaterialInputDisposition ReadInputDisposition(ShaderConversionReport report, bool xrActive,
            OriginalUnadmittedShaderGraphResult graph = null, bool deferMissingGraphScope = false)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            lock (inputDispositions)
            {
                var previous = inputDispositions.FirstOrDefault(entry => ReferenceEquals(entry.Report, report)
                    && entry.XrActive == xrActive && ReferenceEquals(entry.Graph, graph));
                if (previous != null) return previous.Value;
                var value = ReadInputDispositionCore(report, xrActive, graph, deferMissingGraphScope);
                if (value.Status != PreviewMaterialInputDispositionStatus.QualifiedButUnfulfilled) return value;
                inputDispositions.Add(new InputDispositionEntry { Report = report, XrActive = xrActive, Graph = graph, Value = value });
                return value;
            }
        }

        /// <summary>Reads the existing ordinary texture-default owner requirement using this snapshot's shared input decision.</summary>
        /// <param name="report">Exact converted report, unchanged while the snapshot is retained.</param>
        /// <param name="xrActive">Explicit preview mode; no live Unity state is queried.</param>
        /// <param name="graph">Complete immutable graph scope when available, otherwise null.</param>
        /// <returns>The direct ordinary contract's owner requirement, false for the existing qualified depth/StarNest family policy,
        /// or the unchanged ordinary reader's requirement for a family without that separate owner proof.</returns>
        /// <remarks>Family selection alone does not prove absence of ordinary owner requirements. Other families and missing graph scope
        /// retain the legacy ordinary-reader query. Qualified metadata still grants no native input or registration admission.</remarks>
        /// <exception cref="ArgumentNullException">The report is absent.</exception>
        /// <exception cref="NotSupportedException">The selected or ordinary reader does not support this input profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">The artifact, report or stored owner evidence is inconsistent.</exception>
        public bool RequiresNativeTextureTexelSizeDefaultOwners(ShaderConversionReport report, bool xrActive,
            OriginalUnadmittedShaderGraphResult graph = null)
        {
            var disposition = ReadInputDisposition(report, xrActive, graph, deferMissingGraphScope: true);
            if (disposition.OwnerDiscovery == PreviewMaterialOwnerDiscoveryDisposition.QualifiedFamily) return false;
            var contract = disposition.OwnerDiscovery == PreviewMaterialOwnerDiscoveryDisposition.OrdinaryContract
                ? disposition.Contract : PreviewMonoShaderContract.Read(bytes, report);
            return contract.RequiresNativeTextureTexelSizeDefaultOwners;
        }

        private PreviewMaterialInputDisposition ReadInputDispositionCore(ShaderConversionReport report, bool xrActive,
            OriginalUnadmittedShaderGraphResult graph, bool deferMissingGraphScope)
        {
            if (report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource?.ArrayBoundsRepair != null))
            {
                if (!xrActive) throw new NotSupportedException("Approved camera-array repair requires the controlled paired-eye preview.");
                if (!TryReadArrayBoundsRepairCameraFamily(report, out var boundedCameraFamily))
                    throw new NotSupportedException("The approved camera-array repair has no complete supported current-input family.");
                return new PreviewMaterialInputDisposition("ApprovedArrayBoundsCamera", boundedCameraFamily, qualifiesOwnerDiscovery: true);
            }
            if (report.RuntimeRequirements.Any(requirement => requirement.OriginalTessellationSource?.PairedStaticGeometryCorrection != null))
            {
                if (!xrActive) throw new NotSupportedException("Paired static geometry requires the separately controlled paired-eye current-camera preview.");
                return new PreviewMaterialInputDisposition("PairedStaticGeometry",
                    PreviewMonoShaderContract.ReadPairedStaticGeometryMaterialFamily(bytes, report, this), qualifiesOwnerDiscovery: true);
            }
            if (TryReadTessellationMaterialFeatureFamily(report, out var tessellationFamily))
            {
                if (tessellationFamily.UsesTessellationGeometryFeatureSelection && !xrActive)
                    throw new NotSupportedException("Tessellation geometry requires the separately controlled paired-eye current-camera route.");
                return new PreviewMaterialInputDisposition("TessellationMaterialFeature", tessellationFamily,
                    qualifiesOwnerDiscovery: tessellationFamily.UsesTessellationGeometryFeatureSelection);
            }
            if (PreviewCameraCaptureArtifact.DeclaresCapture(report))
            {
                if (deferMissingGraphScope && graph == null
                    && report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null))
                    return new PreviewMaterialInputDisposition("Original2021CameraCapture");
                return new PreviewMaterialInputDisposition("CameraCapture", report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null)
                    ? ReadOriginal2021CameraCaptureFamily(report, graph)
                    : ReadCameraCaptureFamily(report));
            }
            if (PreviewMonoShaderContract.HasNativeStarNestMaterialProfile(report))
            {
                return new PreviewMaterialInputDisposition("NativeStarNestMaterial", ReadNativeStarNestMaterialFamily(report), qualifiesOwnerDiscovery: true);
            }
            if (report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalSinglePassBloomFogResource"))
            {
                return new PreviewMaterialInputDisposition("SinglePassNativeInput", ReadSinglePassNativeInputFamily(report));
            }
            if (TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily(report, out var mixedParticleGroups))
            {
                return new PreviewMaterialInputDisposition("DiagnosticNativeMixedParticleMaterialGroups", mixedParticleGroups);
            }
            if (TryReadRetainedNativeMaterialGroupsFamily(report, out var retainedNativeGroups))
            {
                return new PreviewMaterialInputDisposition("RetainedNativeMaterialGroups", retainedNativeGroups);
            }
            if (PreviewMonoShaderContract.HasNativeFloatGlobalReport(report) || PreviewMonoShaderContract.HasNativeGlobalArrayReport(report))
            {
                return new PreviewMaterialInputDisposition("NativeMaterialGlobals", xrActive && PreviewMonoShaderContract.HasNativeGlobalArrayReport(report)
                    ? ReadXrNativeGlobalArrayMaterialFamily(report)
                    : ReadNativeMaterialGlobalsFamily(report));
            }
            if (TryReadOriginalSpiCameraFamily(report, out var originalSpiCameraFamily))
            {
                if (!xrActive) throw new NotSupportedException("Original-SPI camera replay requires the separately controlled paired-eye current-camera preview.");
                return new PreviewMaterialInputDisposition("OriginalSpiCamera", originalSpiCameraFamily, qualifiesOwnerDiscovery: true);
            }
            if (TryReadOriginalSpiScalarNativeGlobalsFamily(report, out var originalSpiScalarGlobalsFamily))
            {
                return new PreviewMaterialInputDisposition("OriginalSpiScalarNativeGlobals", originalSpiScalarGlobalsFamily);
            }
            if (TryReadOriginalSpiNativeGlobalsFamily(report, out var originalSpiGlobalsFamily))
            {
                return new PreviewMaterialInputDisposition("OriginalSpiNativeGlobals", originalSpiGlobalsFamily);
            }
            if (PreviewMonoShaderContract.HasOriginalSpsNativeGlobalsReport(report)
                && TryReadOriginalSpsNativeGlobalsFamily(report, out var originalSpsGlobalsFamily))
            {
                return new PreviewMaterialInputDisposition("OriginalSpsNativeGlobals", originalSpsGlobalsFamily);
            }
            if (TryReadOriginal2021MaterialFeatureFamily(report, out var playerFeatureFamily))
            {
                return new PreviewMaterialInputDisposition("Original2021MaterialFeature", playerFeatureFamily);
            }
            if (report.MonoToSpi != null && TryReadCurrentSpiMonoDepthFeatureFamily(report, out var currentSpiDepthFamily))
            {
                return new PreviewMaterialInputDisposition("CurrentSpiMonoDepthFeature", currentSpiDepthFamily, qualifiesOwnerDiscovery: true);
            }
            if (report.MonoToSpi != null && TryReadSinglePassMonoMaterialFeatureFamily(report, out var monoFeatureFamily))
            {
                return new PreviewMaterialInputDisposition("SinglePassMonoMaterialFeature", monoFeatureFamily);
            }
            if (TryReadSinglePassMaterialFeatureFamily(report, out var featureFamily))
            {
                return new PreviewMaterialInputDisposition("SinglePassMaterialFeature", featureFamily);
            }
            if (TryReadNativeSpriteMaterialFeatureFamily(report, out var spriteFeatureFamily))
            {
                if (spriteFeatureFamily.UsesNativeSpriteRendererFields && graph != null)
                    spriteFeatureFamily = spriteFeatureFamily.WithNativeSpriteGraphMaterialOwners(graph);
                return new PreviewMaterialInputDisposition("NativeSpriteMaterialFeature", spriteFeatureFamily);
            }
            if (TryReadNativeLineMaterialFeatureFamily(report, out var lineFeatureFamily))
            {
                return new PreviewMaterialInputDisposition("NativeLineMaterialFeature", lineFeatureFamily);
            }
            if (TryReadAssociatedCameraMaterialFeatureFamily(report, out var associatedCameraFamily))
            {
                return new PreviewMaterialInputDisposition("AssociatedCameraMaterialFeature", associatedCameraFamily,
                    requiresAssociatedCameraBloomFog: report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoOriginalGameValue"
                        && requirement.BindingName == "_StereoCameraEyeOffset"));
            }
            if (PreviewMonoShaderContract.TryReadNonLightmappedLegacyVertex(bytes, report, out var legacyVertexContract))
            {
                return new PreviewMaterialInputDisposition("NonLightmappedLegacyVertex", legacyVertexContract);
            }
            PreviewMonoShaderContract contract;
            try { contract = PreviewCameraCaptureArtifact.DeclaresCapture(report)
                ? PreviewMonoShaderContract.ReadCameraCapture(bytes, report)
                : report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalPanoramicMaterial")
                ? PreviewMonoShaderContract.ReadNativePanoramicDiagnostic(bytes, report)
                : report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalCubemapHdrDecode")
                ? PreviewMonoShaderContract.ReadNativeCubemapHdrDiagnostic(bytes, report)
                : PreviewMonoShaderContract.Read(bytes, report); }
            catch (NotSupportedException exception) when (exception.Message.StartsWith("Controlled preview requires exactly one converted viewer pass;", StringComparison.Ordinal))
            {
                // Preserve the report's independently qualified native material policy
                // when complete multipass metadata defers Material selection.
                return new PreviewMaterialInputDisposition("MaterialCameraPassFallback", HasTypedNativeMaterialFallback(report)
                    ? xrActive && PreviewMonoShaderContract.HasNativeGlobalArrayReport(report)
                        ? ReadXrNativeGlobalArrayMaterialFamily(report)
                        : ReadNativeMaterialGlobalsFamily(report)
                    : ReadMaterialCameraPassFamily(report));
            }
            catch (System.IO.InvalidDataException) when (HasTypedNativeMaterialFallback(report))
            {
                // A rejected private-field layout may still have a complete native
                // group. Its independent reader must prove every cohort and owner.
                return new PreviewMaterialInputDisposition("TypedNativeMaterialFallback", xrActive && PreviewMonoShaderContract.HasNativeGlobalArrayReport(report)
                    ? ReadXrNativeGlobalArrayMaterialFamily(report)
                    : ReadNativeMaterialGlobalsFamily(report));
            }
            return new PreviewMaterialInputDisposition("Ordinary", contract,
                ordinaryOwnerContract: !PreviewCameraCaptureArtifact.DeclaresCapture(report)
                    && !report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalPanoramicMaterial"
                        || requirement.Kind == "OriginalCubemapHdrDecode"));
        }

        private static bool HasTypedNativeMaterialFallback(ShaderConversionReport report)
            => PreviewMonoShaderContract.HasNativeMaterialGlobalReport(report)
                && !PreviewCameraCaptureArtifact.DeclaresCapture(report)
                && !PreviewMonoShaderContract.HasNativeStarNestMaterialProfile(report)
                && !report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalSinglePassBloomFogResource"
                    || requirement.Kind == "OriginalPanoramicMaterial" || requirement.Kind == "OriginalCubemapHdrDecode");
    }
}
