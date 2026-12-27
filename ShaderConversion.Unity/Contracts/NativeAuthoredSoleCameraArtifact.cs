using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    /// <summary>Authenticated sole-pass native Material family with private current-camera inputs.</summary>
    /// <remarks>Retains all original programs and requirements. Its selected appended SPI programs have the same
    /// physical eye throughout each VS/PS link. Stock MONO execution additionally requires native instance0/slice0;
    /// SPI requires the pinned native paired-instance delivery. Cold proof grants neither native execution nor pixels.</remarks>
    public sealed class NativeAuthoredSoleCameraArtifact
    {
        private readonly NativeAuthoredSoleCameraProof proof;
        internal NativeAuthoredSoleCameraArtifact(ShaderConversionReport report, NativeAuthoredSoleCameraProof proof,
            OriginalAuthoredSubshaderSelectionData authoredPrimary = null, StructuralMaterialCameraArtifact materialCamera = null)
        { Report = report; this.proof = proof; AuthoredPrimary = authoredPrimary; MaterialCamera = materialCamera; }
        internal StructuralMaterialCameraArtifact MaterialCamera { get; }
        internal static bool CanProject(NativeCameraArtifact artifact)
            => artifact is StructuralMaterialCameraArtifact material && material.ExecutionPassCount == 1
                && material.Proof.SourcePassIndex == 0 && material.Proof.AuthoredPrimarySelection != null
                && material.Proof.SourceRoleSha256.Count > 1 && material.Proof.AuthoredMaterialGlobals?.SourceBufferName == "$Globals";

        internal static NativeAuthoredSoleCameraArtifact FromMaterialCamera(StructuralMaterialCameraArtifact artifact)
        {
            var role = artifact.Proof;
            if (!CanProject(artifact))
                throw new NotSupportedException("The private camera lacks a complete primary color and authored material proof.");
            var report = artifact.Report;
            var selected = NativeAuthoredSoleCameraProof.Create(artifact.CopyPrivateTree(), report,
                report.StructuralStageOccurrences.SourceUnityVersion, false, new[] { role.AuthoredMaterialGlobals.SourceBufferName }, materialRole: role);
            return new NativeAuthoredSoleCameraArtifact(report, selected, role.AuthoredPrimarySelection, artifact);
        }
        /// <summary>Exact conversion report for the Shader supplying the authored camera pass.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>SHA-256 of the authenticated source Shader payload.</summary>
        public string SourceShaderSha256 => MaterialCamera?.SourceShaderSha256 ?? proof.SourceShaderSha256;
        /// <summary>SHA-256 of the private Shader payload containing the selected execution pass.</summary>
        public string ExecutionShaderSha256 => proof.ExecutionShaderSha256;
        /// <summary>Exact spelling of the source pass's LightMode tag key.</summary>
        public string SourceLightModeTagName => proof.SourceLightModeTagName;
        /// <summary>Authored LightMode value of the proved color pass.</summary>
        public string SourceLightMode => proof.SourceLightMode;
        /// <summary>Typed compatibility camera buffer bindings selected for the pass.</summary>
        public IReadOnlyList<RuntimeBufferPlan> CameraBufferPlans => proof.CameraBufferPlans;
        /// <summary>Native buffer names retained in the selected shader programs.</summary>
        public IReadOnlyList<string> NativeBufferNames => proof.NativeBufferNames;
        /// <summary>Number of certified linked vertex and fragment program pairs.</summary>
        public int LinkedPairs => proof.LinkedPairs;
        /// <summary>Number of stage occurrences covered by the selected camera proof.</summary>
        public int StageOccurrences => proof.StageOccurrences;
        /// <summary>Always false. Qualify native Shader, Material, renderer and camera ownership before drawing.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal OriginalAuthoredSubshaderSelectionData AuthoredPrimary { get; }
        internal AssetTypeValueField CopyPrivateTree() => proof.CopyPrivateTree();
        internal static bool IsCandidate(ShaderConversionReport report, bool includeTimedSurface = false)
            => report != null && report.StructuralStageOccurrences == null && report.RuntimeBufferPlans.Count == 0
                && PreviewMonoShaderContract.HasNativeAuthoredMaterialGroupReport(report)
                && (includeTimedSurface && CurrentMonoRainbowSurfaceRole.Applies(report) || CurrentMonoNativeTimeRole.Applies(report)
                    || report.RuntimeRequirements.Any(requirement => requirement.Kind == CurrentMonoNativeCameraRole.Metallic
                        || requirement.Kind.StartsWith("StaticMono", StringComparison.Ordinal)));
        internal static NativeAuthoredSoleCameraArtifact Create(byte[] bytes, ShaderConversionReport report)
        {
            if (!IsCandidate(report, includeTimedSurface: true))
                throw new NotSupportedException("The native sole-camera role requires an authenticated sole-pass source family.");
            // This reader authenticates every original/appended program association,
            // selector and native-field/time/Material group before the alias proof runs.
            NativeAuthoredCameraRole.Read(bytes, report);
            return PreviewMonoShaderContract.ReadNativeAuthoredSoleCameraArtifact(bytes, report);
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static NativeAuthoredSoleCameraArtifact ReadNativeAuthoredSoleCameraArtifact(byte[] bytes, ShaderConversionReport report)
            => WithMaterialTree(bytes, report, (source, assets, manager) =>
            {
                var pass = Items(Items(Get(source, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single();
                var cohorts = ReadMaterialFeatureCohorts(pass, UsesLegacyKeywordSchema(source));
                var properties = ReadNativeMaterialPropertyTypes(Get(source, "m_ParsedForm"));
                var materialGroups = new HashSet<string>(StringComparer.Ordinal);
                foreach (var state in cohorts.States)
                {
                    var contract = ReadTree(source, report, UsesLegacyKeywordSchema(source), 0, state);
                    contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
                    contract.RetainedNativePropertyTypes = properties;
                    contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties);
                    Require(IsNativeAuthoredMaterialGroups(contract) && PreviewMonoBindings.NativeStaticPrefix(contract)
                        && !contract.RequiresNativeGlobalArrayProvider && !contract.RequiresCurrentCameraArrayDepth
                        && !contract.LegacyParticleArrayDepth && !contract.Original2021DiagnosticView,
                        "Native sole-camera role requires another native resource producer.");
                    foreach (string name in contract.NativeAuthoredMaterialGroups) materialGroups.Add(name);
                }
                var authoredPrimary = CurrentMonoRainbowSurfaceRole.Applies(report)
                    && (!string.IsNullOrEmpty(Get(Get(source, "m_ParsedForm"), "m_FallbackName").AsString)
                        || Items(source, "m_Dependencies").Count != 0)
                    ? report.RuntimeRequirements.SingleOrDefault(r => r.Kind == OwnedShaderSelection.AuthoredPrimaryKind)?.AuthoredSubshaderSelection
                    : null;
                var proof = NativeAuthoredSoleCameraProof.Create(source, report, assets.file.Metadata.UnityVersion,
                    assets.file.Header.Endianness, materialGroups, authoredPrimary);
                return new NativeAuthoredSoleCameraArtifact(report, proof, authoredPrimary);
            });
    }
}
