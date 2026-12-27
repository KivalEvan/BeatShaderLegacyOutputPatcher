using System;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Optional cold preparation of private camera-bank companions; execution admission remains separate.</summary>
    public enum PreparedMonoCameraPolicy
    {
        /// <summary>Retain the existing preparation and single-camera behavior.</summary>
        Disabled,
        /// <summary>Prepare separately proved companions for direct non-instanced static mono draws.</summary>
        DirectStatic
    }

    internal sealed class LoadedPreparedMonoCameraShader
    {
        internal readonly LoadedCurrentUrpForwardBundle Bundle;
        internal readonly PreparedMonoCameraArtifact Prepared;
        internal readonly Shader OriginalShader, SourceExecutionShader, MonoShader;
        internal LoadedPreparedMonoCameraShader(LoadedCurrentUrpForwardBundle bundle, PreparedMonoCameraArtifact prepared)
        {
            Bundle = bundle; Prepared = prepared;
            MonoShader = prepared.RequireLoadedShader(id => bundle.Get(bundle.ShaderMemberId(prepared.Report), id));
            OriginalShader = bundle.Get(bundle.ShaderMemberId(prepared.Report), prepared.Report.ShaderPathId) as Shader;
            SourceExecutionShader = bundle.Get(bundle.ShaderMemberId(prepared.Report), prepared.SourceExecutionShaderPathId) as Shader;
            if (!bundle.ShaderReports.TryGetValue(OriginalShader, out var report) || !ReferenceEquals(report, prepared.Report)
                || !bundle.Prepared.MonoCameraCompanions.TryGetValue(report, out var owner) || !ReferenceEquals(owner, prepared)
                || !(prepared.SourceRole is NativeCameraArtifact native && bundle.Prepared.NativeAuthoredCameraMaterials.Any(material =>
                        ReferenceEquals(material.Report, report) && ReferenceEquals(material.CameraArtifact, native))
                    || prepared.SourceRole is PreviewCurrentUrpForwardArtifact current && bundle.Prepared.Materials.Any(material =>
                        ReferenceEquals(material.Report, report) && ReferenceEquals(material.Artifact, current))
                    || prepared.SourceRole is PreparedNamedCaptureShader capture && prepared.Proof.RetainedCapture != null
                        && ReferenceEquals(prepared.Proof.RetainedCapture.HeadCameraProof, capture.OriginalSpiCamera)
                        && bundle.Prepared.NamedCaptureMaterials.Any(material => ReferenceEquals(material.Report, report)
                            && ReferenceEquals(material.Shader, capture))))
                throw new NotSupportedException("A mono Shader companion lost its exact original report and prepared source-role collection.");
        }
        internal void Validate()
        {
            if (!OriginalShader || !SourceExecutionShader || !MonoShader
                || Bundle.Get(Bundle.ShaderMemberId(Prepared.Report), Prepared.Report.ShaderPathId) != OriginalShader
                || Bundle.Get(Bundle.ShaderMemberId(Prepared.Report), Prepared.SourceExecutionShaderPathId) != SourceExecutionShader
                || Bundle.Get(Bundle.ShaderMemberId(Prepared.Report), Prepared.MonoShaderPathId) != MonoShader
                || MonoShader.name != Prepared.MonoShaderName)
                throw new NotSupportedException("The mono Shader companion lost its same-bundle native object lifetime.");
        }
    }

    // Returned only for an exact loaded original or its existing admitted
    // caller-copy association. This is a cold capability, not a render-list waiver.
    internal sealed class LoadedPreparedMonoCameraMaterial
    {
        internal readonly LoadedPreparedMonoCameraShader Shader;
        internal readonly Material Source;
        internal readonly long MaterialPathId;
        private readonly LoadedNativeAuthoredCameraMaterial nativeOwner;
        private readonly NativeAuthoredCameraMaterialAssociation association;
        private readonly LoadedNamedCaptureMaterial captureOwner;
        private readonly NamedCaptureMaterialColorAssociation captureAssociation;
        private readonly string materialMember;
        internal LoadedPreparedMonoCameraMaterial(LoadedPreparedMonoCameraShader shader, Material source, long materialId,
            LoadedNativeAuthoredCameraMaterial nativeOwner, NativeAuthoredCameraMaterialAssociation association, string materialMember,
            LoadedNamedCaptureMaterial captureOwner = null, NamedCaptureMaterialColorAssociation captureAssociation = null)
        {
            Shader = shader; Source = source; MaterialPathId = materialId; this.nativeOwner = nativeOwner; this.association = association; this.materialMember = materialMember;
            this.captureOwner = captureOwner; this.captureAssociation = captureAssociation;
            ValidateSource();
            if (!string.IsNullOrEmpty(Source.GetTag(Shader.Prepared.SubshaderIdentity.TagName, false, "")))
                throw new NotSupportedException("The mono primary identity key collides with a source Material override.");
        }

        // Admit once with the root's full source checks; approved camera contexts
        // retain this binding rather than repeating source admission every frame.
        internal PreparedMonoCameraRoleBinding AcceptHeadRole(PreviewMaterialPassSet headRole)
        {
            if (Shader.Prepared.Proof.RetainedCapture != null)
            {
                RequireRetainedMonoCaptureHead(headRole);
                return new PreparedMonoCameraRoleBinding(this, headRole);
            }
            ValidateSource();
            if (headRole == null || headRole.Source != Source || headRole.Contracts.Length != Shader.Prepared.Proof.ExecutionPassCount)
                throw new NotSupportedException("Mono companion admission requires its exact selected prepared head Material/pass set.");
            for (int execution = 0; execution < headRole.Contracts.Length; execution++)
            {
                var contract = headRole.Contracts[execution];
                if (!ReferenceEquals(contract.Report, Shader.Prepared.Report) || contract.PassIndex != execution || contract.PrimaryPassCount != headRole.Contracts.Length
                    || contract.Tessellation != null || contract.TriangleGeometryStage || !contract.HasNonInstancedViewer
                    || contract.NativeMaterialOwner(Source) != MaterialPathId)
                    throw new NotSupportedException("Mono companion admission lost the exact complete source/pass/Material identity.");
                contract.MaterialPassSelection.Validate(Source);
                if (nativeOwner != null)
                {
                    if (contract.NativeAuthoredCamera == null || contract.CurrentUrpForward != null
                        || contract.NativeAuthoredCamera.SubmissionShader != Shader.SourceExecutionShader)
                        throw new NotSupportedException("A native mono companion cannot replace another prepared role.");
                    contract.NativeAuthoredCamera.Validate(contract, Source);
                }
                else
                {
                    if (contract.CurrentUrpForward == null || contract.NativeAuthoredCamera != null
                        || contract.CurrentUrpForward.PrivateShader != Shader.SourceExecutionShader
                        || !(Shader.Prepared.SourceRole is PreviewCurrentUrpForwardArtifact artifact) || !contract.CurrentUrpForward.Owns(artifact))
                        throw new NotSupportedException("A current-forward mono companion cannot replace another prepared role.");
                    contract.CurrentUrpForward.Validate(contract, null);
                }
            }
            return new PreparedMonoCameraRoleBinding(this, headRole);
        }

        // Cold head identity only. The fresh mono contract receives no head
        // dispatch, slot publication, resource producer or source-instancing waiver.
        internal void RequireRetainedMonoCaptureHead(PreviewMaterialPassSet headRole)
        {
            ValidateSource();
            var artifact = Shader.Prepared; var retained = artifact.Proof.RetainedCapture;
            var recipe = artifact.MonoCaptureRecipe;
            if (captureOwner == null || nativeOwner != null || association != null || retained == null || recipe == null
                || !(artifact.SourceRole is PreparedNamedCaptureShader prepared)
                || !ReferenceEquals(prepared, captureOwner.Prepared.Shader)
                || !ReferenceEquals(retained.HeadCameraProof, prepared.OriginalSpiCamera)
                || !ReferenceEquals(recipe.Artifact, artifact) || !ReferenceEquals(recipe.HeadShader, prepared)
                || Shader.SourceExecutionShader != captureOwner.PrivateShader
                || !ReferenceEquals(captureOwner.Prepared.Report, artifact.Report)
                || headRole == null || headRole.Source != Source || headRole.Contracts.Length != 1
                || artifact.Proof.ExecutionPassCount != 1)
                throw new NotSupportedException("Retained-MONO capture requires its exact loaded source/head proof and cached sole-pass recipe.");
            var contract = headRole.Contracts[0]; var capture = contract.Capture;
            if (!ReferenceEquals(contract.Report, artifact.Report) || contract.PassIndex != retained.ExecutionPassIndex || contract.PrimaryPassCount != 1
                || contract.CurrentUrpForward != null || contract.NativeAuthoredCamera != null || contract.PreparedMonoCaptureRecipe != null
                || !ReferenceEquals(contract.PreparedNamedCaptureMaterial, captureOwner)
                || !ReferenceEquals(contract.PreparedNamedCaptureColorCopy, captureAssociation)
                || contract.MaterialPassSelection == null || contract.NativeMaterialOwner(Source) != MaterialPathId
                || !contract.HasNonInstancedViewer || contract.SerializedPassTypes.Length != 1 || contract.SerializedPassTypes[0] != 0
                || contract.TriangleGeometryStage || contract.Tessellation != null || contract.PublishedCurrentRendererSlot != null
                || contract.ParticleRole != null || contract.NativeScheduling != null || contract.NativeVariantSelection != null
                || contract.RetainsOriginalInstancingCapability || contract.OriginalSpiInstancedCamera != null
                || capture == null || !capture.Named || capture.RequiresSingleViewCamera
                || capture.TextureName != retained.TextureName || capture.TextureDimension != prepared.Capture.TextureDimension
                || capture.SourceCapturePass != retained.SourceCapturePassIndex || capture.SourceOrdinaryPass != retained.SourceOrdinaryPassIndex
                || capture.DerivativeOrdinaryPass != retained.ExecutionPassIndex
                || capture.CapturePassSha256 != retained.HeadCameraProof.CapturePassSha256
                || capture.OrdinaryPassSha256 != retained.HeadCameraProof.OrdinaryPassSha256
                || !PreviewMonoShaderContract.HasNullableStaticCaptureGroups(contract))
                throw new NotSupportedException("Retained-MONO capture lost its exact complete admitted static head Material/pass/selector role.");
            captureOwner.ValidateSourceMaterial(contract, Source);
            contract.PreparedNamedCaptureSlot?.ValidateSource();
            contract.PreparedCaptureOrdinaryDispatch?.Validate(contract);
        }

        private void ValidateSource()
        {
            Shader.Validate(); nativeOwner?.Validate(); association?.Validate(); captureOwner?.Validate(); captureAssociation?.Validate();
            var original = association?.Owner.Source ?? captureAssociation?.Owner.Source ?? Source;
            if (!Source || Source.shader != Shader.OriginalShader
                || Shader.Bundle.Get(materialMember, MaterialPathId) != original
                || nativeOwner != null && (association == null ? Source != nativeOwner.Source
                    : association.Owner != nativeOwner || association.Copy != Source)
                || captureOwner != null && (!ReferenceEquals(Shader.Prepared.SourceRole, captureOwner.Prepared.Shader)
                    || captureOwner.Prepared.MaterialMemberId != materialMember || captureOwner.Prepared.MaterialPathId != MaterialPathId
                    || (captureAssociation == null ? Source != captureOwner.Source
                        : !ReferenceEquals(captureAssociation.Owner, captureOwner) || captureAssociation.Copy != Source)))
                throw new NotSupportedException("The mono companion lost its exact stored original or admitted caller-copy provenance.");
        }
    }

    // Future runtime code must explicitly consume this identity when constructing
    // a mono camera context. Existing head profile/copy checks are unchanged.
    internal sealed class PreparedMonoCameraRoleBinding
    {
        internal readonly LoadedPreparedMonoCameraMaterial Owner;
        internal readonly PreviewMaterialPassSet HeadRole;
        internal PreparedMonoCameraArtifact Artifact => Owner.Shader.Prepared;
        internal Shader MonoShader => Owner.Shader.MonoShader;
        internal Camera Camera { get; }
        internal PreparedMonoCameraRoleBinding(LoadedPreparedMonoCameraMaterial owner, PreviewMaterialPassSet headRole)
            : this(owner, headRole, null) { }
        private PreparedMonoCameraRoleBinding(LoadedPreparedMonoCameraMaterial owner, PreviewMaterialPassSet headRole, Camera camera)
        { Owner = owner; HeadRole = headRole; Camera = camera; }

        // Camera identity admission only. Actual mono frame/list authority remains separate.
        internal PreparedMonoCameraRoleBinding ForCamera(Camera camera)
        {
            if (!camera) throw new ArgumentNullException(nameof(camera));
            PreviewMonoShaderContract.RequirePreparedMonoCameraRoles(this);
            Owner.Shader.Validate();
            if (!ReferenceEquals(Camera, null))
            {
                if (Camera != camera) throw new NotSupportedException("A prepared mono binding cannot change its exact camera.");
                return this;
            }
            return new PreparedMonoCameraRoleBinding(Owner, HeadRole, camera);
        }
    }
}
