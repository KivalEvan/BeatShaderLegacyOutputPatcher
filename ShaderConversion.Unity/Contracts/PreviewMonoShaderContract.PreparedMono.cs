using System;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Source schemas/receipts are immutable and remain shared. Only the explicit
        // execution profile is camera-specific; this grants no native-list authority.
        internal PreviewMonoShaderContract ForPreparedMonoCamera(PreparedMonoCameraRoleBinding binding)
        {
            var head = RequirePreparedMonoCameraRole(binding, PassIndex);
            if (!ReferenceEquals(this, head) || !binding.Camera)
                throw new NotSupportedException("A mono contract requires its exact admitted head role and bound live camera.");
            if (binding.Artifact.Proof.RetainedCapture != null)
                return binding.Artifact.MonoCaptureRecipe.Bind(this, binding);
            var result = (PreviewMonoShaderContract)MemberwiseClone();
            result.SubshaderIdentity = binding.Artifact.SubshaderIdentity;
            result.SubshaderIdentityShader = binding.MonoShader;
            if (CurrentUrpForward != null)
            {
                result.CurrentUrpForward = CurrentUrpForward.ForMono(result, binding);
                result.CurrentUrpForward.Validate(result, null);
            }
            else
            {
                result.TypedCameraMaterialOwner = TypedCameraMaterialOwner?.ForContractCopy(this, result);
                result.NativeAuthoredCamera = NativeAuthoredCamera.ForMono(result, binding);
                result.NativeAuthoredCamera.Validate(result, binding.Owner.Source);
            }
            return result;
        }

        internal static PreviewMonoShaderContract RequirePreparedMonoCameraRole(PreparedMonoCameraRoleBinding binding)
        {
            var contracts = RequirePreparedMonoCameraRoles(binding);
            if (contracts.Length != 1) throw new NotSupportedException("A scalar mono-role caller cannot select an ordered family.");
            return contracts[0];
        }
        internal static PreviewMonoShaderContract RequirePreparedMonoCameraRole(PreparedMonoCameraRoleBinding binding, int executionPass)
        {
            var contracts = RequirePreparedMonoCameraRoles(binding);
            if (executionPass < 0 || executionPass >= contracts.Length) throw new NotSupportedException("Mono execution pass is outside its complete head family.");
            return contracts[executionPass];
        }
        internal static PreviewMonoShaderContract[] RequirePreparedMonoCameraRoles(PreparedMonoCameraRoleBinding binding)
        {
            if (binding?.Owner == null || binding.HeadRole == null || binding.HeadRole.Contracts.Length == 0
                || binding.HeadRole.Contracts.Length != binding.Artifact.Proof.ExecutionPassCount)
                throw new NotSupportedException("A mono camera requires an exact complete prepared head pass set.");
            var contracts = binding.HeadRole.Contracts;
            if (binding.Artifact.Proof.RetainedCapture != null)
            {
                binding.Owner.RequireRetainedMonoCaptureHead(binding.HeadRole);
                return contracts;
            }
            for (int execution = 0; execution < contracts.Length; execution++)
            {
                var contract = contracts[execution];
                bool current = contract.CurrentUrpForward != null && contract.NativeAuthoredCamera == null;
                bool native = contract.NativeAuthoredCamera != null && contract.CurrentUrpForward == null;
                if (!(current || native) || current && (contract.CurrentUrpForward.MonoCameraRole != null
                        || !contract.CurrentUrpForward.UsesUnshadowedCurrentInputs || contract.CurrentUrpForward.UsesTransparentStock)
                    || native && (contract.NativeAuthoredCamera.MonoCameraRole != null || !contract.NativeRendererPropertyBlocks
                        || contract.CurrentMonoLineDepth != null || contract.NativeReflection != null)
                    || contract.PassIndex != execution || contract.PrimaryPassCount != contracts.Length || !contract.HasNonInstancedViewer
                    || contract.SerializedPassTypes.Length != contracts.Length || Array.Exists(contract.SerializedPassTypes, type => type != 0)
                    || contracts.Length > 1 && (!native || !contract.NativeAuthoredCamera.IsOrderedPrimaryFamily
                        || contract.NativeCameraExecutionArtifact?.OwnsExecutionContract(contract) != true)
                    || contract.TriangleGeometryStage || contract.Tessellation != null || contract.Capture != null
                    || contract.PublishedCurrentRendererSlot != null
                    || contract.ParticleRole != null || contract.PreparedNamedCaptureSlot != null
                    || contract.NativeScheduling != null || contract.NativeVariantSelection != null
                    || contract.RetainsOriginalInstancingCapability && !contract.HasPreparedNativeCameraStaticCapability
                    || contract.OriginalSpiInstancedCamera != null)
                    throw new NotSupportedException("Mono camera profiles require a complete supported static current-forward or native-authored vertex/fragment role.");
                if (current) contract.CurrentUrpForward.RequireMonoSource(contract, binding);
                else contract.NativeAuthoredCamera.RequireMonoSource(contract, binding);
            }
            return contracts;
        }
    }
}
