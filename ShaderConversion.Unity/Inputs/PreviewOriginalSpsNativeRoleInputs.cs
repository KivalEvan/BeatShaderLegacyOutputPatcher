using System;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // The complete pair owns geometry and source selection. This separate witness
    // retains only its original-SPS slot's existing native scalar/vector group owner.
    internal sealed class PreviewOriginalSpsNativeRoleInputs
    {
        private readonly PreviewMonoShaderContract contract;
        private readonly PreviewNativeParticleRoleReceipt role;
        private readonly Material source, original;
        private readonly Shader shader;
        private readonly Func<long, UnityEngine.Object> getter;
        private readonly long ownerPathId;

        internal static bool SupportsContract(PreviewMonoShaderContract value)
            => value != null && value.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                && value.OriginalSpsView && value.HasNonInstancedViewer && value.MaterialPassSelection != null
                && value.ParticleRole != null && !value.ParticleRole.Request.StaticMaterialSlot
                && value.ParticleRole.Request.MaterialFile == value.Report.SerializedFile
                && value.StoredMaterialOwners != null && value.StoredMaterialOwners.Contains(value.ParticleRole.Request.MaterialPathId)
                && value.Capture == null && value.NativeVariantSelection == null && value.NativeScheduling == null
                && value.NativeDepthProperty == null && !value.NativeRendererPropertyBlocks
                && !value.Original2021DiagnosticView && !value.CurrentCameraViewport0Diagnostic
                && value.MaterialPassSelection.States.All(state => !state.Value
                    || state.Key != "INSTANCING_ON" && state.Key != "PROCEDURAL_INSTANCING_ON" && state.Key != "DOTS_INSTANCING_ON")
                && PreviewNativeParticleProfiles.CameraPass(value) && value.NativeVertexInputInheritance?.Matches(value) == true
                && PreviewMonoShaderContract.OriginalSpsNativeGlobalsShape(value.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals"));

        internal static PreviewOriginalSpsNativeRoleInputs TryCreate(Material source, PreviewMonoShaderContract contract)
            => SupportsContract(contract) && contract.HasNativeParticleRolePairInstancingCapability
                ? new PreviewOriginalSpsNativeRoleInputs(source, contract) : null;

        private PreviewOriginalSpsNativeRoleInputs(Material source, PreviewMonoShaderContract contract)
        {
            this.source = source; this.contract = contract; role = contract.ParticleRole;
            original = contract.NativeMaterialColorCopy?.Original ?? source; shader = source.shader;
            getter = contract.OriginalSpsNativeMaterialGetter; ownerPathId = role.Request.MaterialPathId;
            Validate(source, contract);
        }

        internal void Validate(Material currentSource, PreviewMonoShaderContract currentContract)
        {
            if (!ReferenceEquals(contract, currentContract) || currentSource != source || !SupportsContract(contract)
                || !contract.HasNativeParticleRolePairInstancingCapability || !ReferenceEquals(role, contract.ParticleRole)
                || !source || !shader || source.shader != shader || !original || original.shader != shader
                || contract.OriginalSpsNativeMaterial != original || contract.OriginalSpsNativeMaterialShader != shader
                || getter == null || !ReferenceEquals(getter, contract.OriginalSpsNativeMaterialGetter)
                || getter(ownerPathId) != original || contract.NativeMaterialOwner(source) != ownerPathId
                || contract.MaterialPassSelection.Source != source)
                throw new NotSupportedException("Original-SPS native role lost its exact complete pair, source Material or stored group owner.");
            contract.MaterialPassSelection.Validate(source);
            contract.NativeMaterialColorCopy?.Validate();
        }
    }
}
