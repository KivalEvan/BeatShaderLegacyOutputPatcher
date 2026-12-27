using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // A named fallback declaration is not fallback execution authority. This witness only
    // admits the uniquely selected original/private primary of a replayed camera role.
    internal sealed class NativeCameraPrimarySelection
    {
        private readonly LoadedNativeAuthoredCameraMaterial owner;
        private readonly Material source;
        private readonly NativeCameraArtifact artifact;
        private readonly PreviewNativePassProjection original, execution;
        private NativeCameraPrimarySelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            OriginalSpiStaticCameraArtifact artifact, PreviewMonoShaderContract contract)
        {
            this.owner = owner; this.source = source; this.artifact = artifact;
            if (!Owns(contract, source) || contract.SubshaderIdentity != null || contract.ConsumerSubshaderOwnership != null)
                throw new NotSupportedException("Strict original-SPI primary selection lacks its exact source artifact/pass/fallback authority.");
            if ((string.IsNullOrEmpty(artifact.AuthoredFallback)
                    || string.Equals(artifact.AuthoredFallback, "False", StringComparison.OrdinalIgnoreCase))
                && (owner.OriginalShader.subshaderCount != 1 || owner.PrivateShader.subshaderCount != 1))
                throw new NotSupportedException("An original-SPI role without a named fallback requires one exact original and private native SubShader.");
            var modeTag = new ShaderTagId(artifact.Proof.SourceLightModeTagName);
            original = PreviewNativePassProjection.CreateStrictOriginalSpiSourceMetadata(owner.OriginalShader, contract, artifact);
            execution = PreviewNativePassProjection.CreateStrictPrimaryMetadata(owner.PrivateShader, contract, modeTag);
        }
        private NativeCameraPrimarySelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Original2021PlayerCameraArtifact artifact, PreviewMonoShaderContract contract)
        {
            this.owner = owner; this.source = source; this.artifact = artifact;
            if (!Owns(contract, source) || contract.SubshaderIdentity != null || contract.ConsumerSubshaderOwnership != null)
                throw new NotSupportedException("Player primary selection lacks its exact source artifact/pass/fallback authority.");
            Validate(owner, source);
        }
        internal static NativeCameraPrimarySelection Prepare(LoadedNativeAuthoredCameraMaterial owner,
            Material source, PreviewMonoShaderContract contract)
        {
            if (owner.Prepared.CameraArtifact is Original2021PlayerCameraArtifact player && player.AuthoredSelection != null)
                return new NativeCameraPrimarySelection(owner, source, player, contract);
            if (owner.Prepared.CameraArtifact is not OriginalSpiStaticCameraArtifact artifact
                || contract.Report.RuntimeRequirements.Any(item => item.Kind == OwnedShaderSelection.AuthoredPrimaryKind)) return null;
            bool namedFallback = !string.IsNullOrEmpty(contract.AuthoredFallback)
                && !string.Equals(contract.AuthoredFallback, "False", StringComparison.OrdinalIgnoreCase);
            // An ordered family validates every original/private ordinal and omission together.
            if (!namedFallback && (artifact.ExecutionPassCount > 1 || artifact.OmittedPasses.Count == 0)) return null;
            owner.Validate();
            return new NativeCameraPrimarySelection(owner, source, artifact, contract);
        }
        internal bool Owns(PreviewMonoShaderContract contract, Material material)
            => material == source && source && source.shader == owner.OriginalShader
                && ReferenceEquals(owner.Prepared.CameraArtifact, artifact)
                && ReferenceEquals(contract.Report, artifact.Report)
                && ReferenceEquals(contract.NativeCameraExecutionArtifact, artifact)
                && ReferenceEquals(contract.NativeAuthoredMaterialOwnerFamily, owner.Prepared.Family)
                && owner.Prepared.Family.OwnsNativeAuthoredMaterialContract(contract)
                && NativeAuthoredCameraRole.HasPreparedPassShape(contract)
                && (artifact is OriginalSpiStaticCameraArtifact spi
                    ? contract.PassIndex == 0 && spi.ExecutionPassCount == 1 && contract.AuthoredFallback == spi.AuthoredFallback
                        && string.Equals(contract.LightMode, spi.Proof.SourceLightMode, StringComparison.OrdinalIgnoreCase)
                    : artifact is Original2021PlayerCameraArtifact player && player.OwnsQualifiedContract(contract)
                        && player.AuthoredSelection?.FallbackName == contract.AuthoredFallback);
        internal void Validate(LoadedNativeAuthoredCameraMaterial actualOwner, Material material)
        {
            owner.Validate();
            if (!ReferenceEquals(actualOwner, owner) || material != source || !source || source.shader != owner.OriginalShader)
                throw new NotSupportedException("Strict camera primary selection lost its exact loaded Material owner.");
            if (artifact is Original2021PlayerCameraArtifact player)
            {
                player.ValidatePrimaryShader(owner.OriginalShader, true);
                player.ValidatePrimaryShader(owner.PrivateShader);
                player.ValidatePrimaryMaterial(source, true);
                player.ValidatePrimaryMaterial(owner.Source, true);
            }
            else { original.Validate(); execution.Validate(); }
        }
        internal int OriginalSubshaderCount => original.NativeSubshaderCount;
        internal int PrivateSubshaderCount => execution.NativeSubshaderCount;
    }

    // One acquired binding owns both probes and retires them with its submission copy.
    internal sealed class NativeCameraSelection
    {
        private readonly LoadedNativeAuthoredCameraMaterial owner;
        private readonly Material source, copy;
        private readonly int executionPass;
        private readonly NativeCameraPrimarySelection primarySelection;
        private Material originalProbe, privateProbe;
        private bool retired;
        private PreparedRegistrationValidation preparedValidation;
        internal void SetPreparedValidationState(PreparedRegistrationValidation validation) => preparedValidation = validation;
        private int frame = -1, cameraId;
        private string phase;
        internal NativeCameraSelection(LoadedNativeAuthoredCameraMaterial owner, Material source, Material copy)
            : this(owner, source, copy, 0)
        {
            if (owner.Prepared.CameraArtifact.ExecutionPassCount != 1)
                throw new NotSupportedException("A scalar camera selection cannot select an ordered family.");
        }
        internal NativeCameraSelection(LoadedNativeAuthoredCameraMaterial owner, Material source, Material copy, int executionPass,
            NativeCameraPrimarySelection primarySelection = null)
        { this.owner = owner; this.source = source; this.copy = copy; this.executionPass = executionPass; this.primarySelection = primarySelection; }
        internal void Initialize()
        {
            if (originalProbe || privateProbe || retired) throw new InvalidOperationException("Native camera selection was initialized twice.");
            originalProbe = new Material(owner.OriginalShader) { hideFlags = HideFlags.HideAndDontSave };
            privateProbe = new Material(owner.PrivateShader) { hideFlags = HideFlags.HideAndDontSave };
            ValidateMetadata();
        }
        internal void Configure() => owner.Prepared.CameraArtifact.Configure(copy);
        internal void Validate(Camera camera, bool? activeStereo = null)
        {
            if (retired) throw new ObjectDisposedException(nameof(NativeCameraSelection));
            if (preparedValidation?.RequiresStructuralValidation == false)
            {
                if (!camera) throw new NotSupportedException("The registered camera is no longer alive.");
                frame = Time.frameCount; cameraId = camera.GetInstanceID();
                phase = activeStereo.HasValue ? "service-frame" : "before-culling";
                return;
            }
            if (!camera || !camera.isActiveAndEnabled || !(activeStereo ?? camera.stereoEnabled) || !camera.stereoEnabled
                || !XRSettings.enabled || XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.SinglePassInstanced)
                throw new NotSupportedException("The private camera projection requires the actual two-eye single-pass-instanced camera.");
            if (Shader.IsKeywordEnabled("UNITY_SINGLE_PASS_STEREO") || Shader.IsKeywordEnabled("STEREO_MULTIVIEW_ON")
                || !copy.IsKeywordEnabled(SupportContract.Keyword) || !copy.IsKeywordEnabled("STEREO_INSTANCING_ON")
                || copy.IsKeywordEnabled("UNITY_SINGLE_PASS_STEREO") || copy.IsKeywordEnabled("STEREO_MULTIVIEW_ON")
                || copy.enableInstancing || source.enableInstancing && !owner.Prepared.CameraArtifact.RetainsSourceInstancingCapability)
                throw new NotSupportedException("The private camera lost its exact owned compatibility/SPI selector policy.");
            owner.Prepared.CameraArtifact.ValidateEngineSelectors(copy);
            ValidateMetadata(); frame = Time.frameCount; cameraId = camera.GetInstanceID();
            phase = activeStereo.HasValue ? "service-frame" : "before-culling";
        }
        private void ValidateMetadata()
        {
            owner.Validate();
            if (!source || source.shader != owner.OriginalShader || !copy || copy == source || copy.shader != owner.PrivateShader
                || !owner.OriginalShader.isSupported || !originalProbe || originalProbe.shader != owner.OriginalShader
                || !privateProbe || privateProbe.shader != owner.PrivateShader)
                throw new NotSupportedException("The private camera lost an exact original/private Material or Shader owner.");
            void MatchKeywords(Material probe, Material material)
            {
                foreach (var keyword in probe.shader.keywordSpace.keywords)
                    if (material.IsKeywordEnabled(keyword.name)) probe.EnableKeyword(keyword.name); else probe.DisableKeyword(keyword.name);
            }
            MatchKeywords(originalProbe, source); MatchKeywords(privateProbe, copy);
            if (primarySelection != null && owner.Prepared.CameraArtifact is OriginalSpiStaticCameraArtifact spi)
                spi.ValidateNativeSelection(owner, source, copy, originalProbe, privateProbe, primarySelection);
            else owner.Prepared.CameraArtifact.ValidateNativeSelection(owner, source, copy, originalProbe, privateProbe);
        }
        internal void Retire()
        {
            if (retired) return; retired = true;
            if (originalProbe) Object.Destroy(originalProbe);
            if (privateProbe) Object.Destroy(privateProbe);
        }
        internal bool IsReleased => retired && !originalProbe && !privateProbe;
        internal object Diagnostics() => new
        {
            Mode = owner.Prepared.CameraArtifact.Lineage.ToString(), Frame = frame, CameraId = cameraId, Phase = phase,
            ExecutionPassIndex = executionPass, SourcePassIndex = owner.Prepared.CameraArtifact.SourcePassIndex(executionPass),
            OriginalShaderId = owner.OriginalShader ? owner.OriginalShader.GetInstanceID() : 0,
            PrivateShaderId = owner.PrivateShader ? owner.PrivateShader.GetInstanceID() : 0,
            MaterialId = copy ? copy.GetInstanceID() : 0,
            owner.Prepared.CameraArtifact.SourceShaderSha256, owner.Prepared.CameraArtifact.PrivateShaderSha256,
            owner.Prepared.CameraArtifact.OccurrenceCount,
            Outcome = owner.Prepared.CameraArtifact.OmittedPasses.Count == 0 ? "Working" : "Degraded",
            OmittedAuxiliaryPasses = owner.Prepared.CameraArtifact.OmittedPasses,
            HeldOriginalRequirements = owner.Prepared.CameraArtifact.HeldRequirements.Select(requirement => requirement.Kind).ToArray(),
            OriginalInputsFulfilled = false, SelectedNativeProgramGetterAvailable = false
        };
    }
}
