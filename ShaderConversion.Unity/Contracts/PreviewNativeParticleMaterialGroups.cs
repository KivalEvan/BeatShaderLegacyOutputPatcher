using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private bool nativeParticleAuthoredMaterialGroups;
        internal bool NativeAuthoredTrailHasNoObjectInstancingPrograms;

        // Set only on a copy of an exact owner-resolved authored-group family,
        // immediately before its separate private trail receipt is validated.
        internal bool HasNativeParticleAuthoredMaterialGroups => nativeParticleAuthoredMaterialGroups
            && CanRetainNativeParticleAuthoredMaterialGroups(this);

        internal static bool CanRetainNativeParticleAuthoredMaterialGroups(PreviewMonoShaderContract contract)
            => contract != null && contract.NativeAuthoredMaterialOwnerFamily != null
                && contract.NativeAuthoredMaterialOwnerFamily.OwnsNativeAuthoredMaterialContract(contract)
                && contract.IsSoleUntaggedPrimaryPass
                && (contract.StoredShaderHasNoObjectInstancingPrograms || contract.NativeAuthoredTrailHasNoObjectInstancingPrograms)
                && !contract.OriginalSpsView && !contract.Original2021DiagnosticView
                && !contract.CurrentCameraViewport0Diagnostic && contract.Capture == null
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing
                    || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal) || buffer.Name == "UnityDrawCallInfo")
                && PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract)
                && contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields
                    .All(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject");

        internal PreviewMonoShaderContract WithNativeParticleAuthoredMaterialGroups()
        {
            if (!CanRetainNativeParticleAuthoredMaterialGroups(this) || NativeScheduling != null)
                throw new NotSupportedException("Native retained particle groups require the exact complete owner-resolved authored family and an unscheduled sole untagged trail pass.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeParticleAuthoredMaterialGroups = true;
            return copy;
        }

        internal static string[] NativeParticleRetainedProperties(PreviewMonoShaderContract[] contracts,
            IReadOnlyCollection<PreviewMonoShaderContract> boundPairedParticleBanks = null)
            => contracts.SelectMany(contract => contract.Buffers.SelectMany(buffer => buffer.Fields
                    .Select(field => new { contract, buffer, field }))).GroupBy(input => input.field.Name, StringComparer.Ordinal)
                .Where(group => group.All(input => ((input.contract.HasNativeParticleAuthoredMaterialGroups
                        && input.contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                            || input.contract.HasNativeForwardBaseParticleAuthoredMaterialGroups
                            || input.contract.HasNativeMixedParticleMaterialGroups
                            || input.contract.HasNativeMixedCameraParticleMaterialGroups
                            || input.contract.PreparedParticleTrailInputs?.Owns(input.contract) == true)
                        && input.contract.RetainsNativeMaterialBuffer(input.buffer.Name))
                        || (boundPairedParticleBanks?.Contains(input.contract) == true && input.buffer.Name == "$Globals"
                            && input.field.Type == 0
                            && input.contract.PairedCaptureNativeMaterialProperties.TryGetValue(input.field.Name, out int type)
                            && (ShaderPropertyType)type >= ShaderPropertyType.Color && (ShaderPropertyType)type <= ShaderPropertyType.Range))
                    && !contracts.Any(contract => contract.StateProperties.Contains(group.Key)
                        || contract.Textures.Any(texture => texture.Name == group.Key)))
                .Select(group => group.Key).OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }
}
