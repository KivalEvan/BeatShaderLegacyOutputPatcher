using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        /// <summary>Registers the complete static-array consumer closure of one named native stock capture boundary.</summary>
        /// <remarks>Explicit main-thread diagnostics outside rendering. Every source Material slot, including genuine nulls,
        /// requires exact serialized ownership; non-null arrays require separately certified complete-array role requests.
        /// All capture consumers of the named resource must share the proved dimension, queue and native sorting domain.
        /// Opaque capture also retains complete noncapture arrays in its opaque source domain, so their pixels precede
        /// the native first-use copy. An individual array need not contain a capture, but the complete registration must.
        /// Complete source arrays and final-submesh overlays stay engine-owned. All these arrays are excluded from the
        /// earlier controlled capture dispatcher. Source programs, selectors, getters, geometry and native input owners
        /// remain borrowed and unchanged through deferred release. No default values, production admission, original-pixel
        /// parity or native rendering qualification are supplied. Unsupported consumers retain their previous fallback contract.</remarks>
        /// <returns>A reversible registration, retaining borrowed source owners until IsReleased.</returns>
        /// <exception cref="ArgumentException">The complete static-array capture map is absent.</exception>
        /// <exception cref="NotSupportedException">A complete source, input, capture, ordering or lifetime proof is unavailable.</exception>
        public PreviewMonoShaderRegistration RegisterWithNativeStaticCaptureArrays(GameObject root,
            PreviewIgnoredTextRendererRegistration ignoredTextOwners, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> captureArrays,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots = null,
            IReadOnlyDictionary<ParticleSystemRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> particleRoles = null,
            PreviewNativeSchedulingHandoff scheduling = null, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null,
            PreviewNonParticipatingShaderInputs nonParticipatingInputs = null, bool enableDiagnosticNativeSkinnedPerDraw = false,
            bool enableGeneratedTrailLighting = false, bool inheritOriginalNativeVertexInputs = false)
        {
            if (captureArrays == null || captureArrays.Count == 0)
                throw new ArgumentException("Exact complete static capture arrays are required.", nameof(captureArrays));
            if (captureArrays.Any(array => !array.Key || array.Value == null
                || array.Value.Values.Any(selection => selection == null || selection.Contracts.Length == 0)))
                throw new ArgumentException("Live complete static capture arrays and nonempty role selections are required.", nameof(captureArrays));
            if (!captureArrays.Values.SelectMany(slots => slots.Values).Any(selection => selection.Contracts.Any(contract =>
                contract.ParticleRole?.Request.IsCompleteStaticCaptureArray == true && PreviewMonoShaderContract.HasNullableStaticCaptureGroups(contract))))
                throw new NotSupportedException("Complete static capture arrays require their separate positive source-role and capture-family proof.");
            foreach (var array in captureArrays)
            {
                bool complete = array.Value.Count != 0 && array.Value.Values.All(selection => selection != null
                    && selection.Contracts.Length != 0 && selection.Contracts.All(contract => contract.ParticleRole?.Request.IsCompleteStaticCaptureArray == true));
                bool requested = array.Value.Values.Any(selection => selection?.Contracts.Any(contract => contract.ParticleRole?.Request.IsCompleteStaticCaptureArray == true) == true);
                if (requested && !complete || !complete && !array.Key.sharedMaterials.Any(material => ReferenceEquals(material, null)))
                    throw new NotSupportedException("A complete static capture array needs every exact source role; the nullable fallback still requires its genuine null topology.");
            }
            return RegisterNativeParticleScheduling(root, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports,
                nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw,
                enableGeneratedTrailLighting, false, inheritOriginalNativeVertexInputs, nonParticipatingInputs, ignoredTextOwners,
                staticMaterialSlots, particleRoles, captureArrays);
        }
    }
}
