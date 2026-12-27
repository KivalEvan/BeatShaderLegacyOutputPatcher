using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        private uint sharedCurrentForwardMask;
        private HashSet<Renderer> sharedSourceIndex;
        private int indexedRegistrations;

        // Each admitted shared group has a fixed source scope. Only reflection
        // helpers can add renderer identities outside it. An index hit is merely
        // a candidate: use Contains for exact slot ownership and mixed runtimes.
        private bool MayOverlapSharedSources(Renderer[] candidates)
        {
            if (sharedSourceIndex == null) sharedSourceIndex = new HashSet<Renderer>();
            while (indexedRegistrations < registrations.Count)
            {
                if (!registrations[indexedRegistrations].IndexSharedSources(sharedSourceIndex)) return true;
                indexedRegistrations++;
            }
            foreach (var candidate in candidates)
                if (sharedSourceIndex.Contains(candidate)) return true;
            return false;
        }

        internal uint CurrentForwardRenderingLayerMask => sharedCurrentForwardMask == 0 ? NativeParticleRenderingLayerMask : sharedCurrentForwardMask;
        internal bool OutsideRenderScopes => callbackDepth == 0 && cameraScope == 0 && contextScope == 0 && !scopeUnknown;
        internal bool PendingSharedCurrentCleanup => retired.Count != 0;
        internal static PreviewMonoShaderRuntime CreateSharedCurrentForward(uint mask, INativeShaderResources resources)
        {
            if (mask == 0 || (mask & (mask - 1)) != 0) throw new ArgumentException("Use the shared camera's exact rendering-layer bit.");
            return new PreviewMonoShaderRuntime(true, resources) { sharedCurrentForwardMask = mask };
        }
        internal PreviewMonoShaderRegistration RegisterSharedCurrentForward(GameObject root,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materials, Action<PreviewMonoShaderRegistration> allocated,
            Action<PreviewMonoShaderRegistration, Exception> failure, OwnedRootShaderScope sourceScope,
            IReadOnlyCollection<Renderer> selectedRenderers,
            IReadOnlyDictionary<Renderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> namedCaptureArrays,
            IReadOnlyDictionary<Renderer, PreparedCurrentRendererArrayOwner> publishedCurrentArrays,
            IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> preparedCameraRoles = null,
            ParticleSystemRenderer pairedParticleCapture = null)
        {
            if (sharedCurrentForwardMask == 0 || failure == null || materials == null || materials.Count == 0
                || sourceScope == null || sourceScope.Root != root || selectedRenderers == null
                || selectedRenderers.Any(renderer => !renderer || !sourceScope.Renderers.Contains(renderer)))
                throw new NotSupportedException("A shared current-forward owner and complete exact Material families are required.");
            if (pairedParticleCapture && (!IsXrPreview || selectedRenderers.Count != 1 || !selectedRenderers.Contains(pairedParticleCapture)
                || materials.Count != 1 || !materials.ContainsKey(pairedParticleCapture.sharedMaterial)))
                throw new NotSupportedException("Paired particle capture requires its own renderer group and the attached stereo camera.");
            foreach (var pair in materials)
            {
                if (pair.Value == null || pair.Value.Source != pair.Key || pair.Value.Contracts.Length == 0)
                    throw new NotSupportedException("The shared service requires its complete exact prepared Material role.");
                if (pairedParticleCapture)
                {
                    PreviewMonoShaderRegistration.ValidatePreparedPairedParticleCapture(pairedParticleCapture, pairedParticleCapture.sharedMaterials, pair.Value);
                    continue;
                }
                if (pair.Value.Contracts.Length > 1)
                {
                    if (preparedCameraRoles == null || !preparedCameraRoles.TryGetValue(pair.Key, out var role)
                        || role == null || !ReferenceEquals(role.HeadRole, pair.Value))
                        throw new NotSupportedException("A shared ordered family requires its exact complete prepared camera role.");
                    PreviewMonoShaderContract.RequirePreparedMonoCameraRoles(role);
                }
                foreach (var contract in pair.Value.Contracts)
                {
                    RequireSharedCurrentForwardRole(contract);
                    if (contract.PreparedNamedCaptureMaterial != null)
                    {
                        contract.PreparedNamedCaptureMaterial.Validate();
                        if (namedCaptureArrays == null || !namedCaptureArrays.Values.Any(slots => slots.Values.Any(selection => selection.Source == pair.Key)))
                            throw new NotSupportedException("A prepared capture requires its complete native static source array.");
                    }
                    else if (contract.NativeAuthoredCamera != null)
                        contract.NativeAuthoredCamera.Validate(contract, pair.Key);
                    else
                    {
                        contract.CurrentUrpForward.RenderingLayerMask = sharedCurrentForwardMask;
                        contract.CurrentUrpForward.CaptureSharedOwnedRoot(root.transform, sourceScope);
                    }
                }
            }
            bool hasNativeAuthoredSkinnedOwner = false;
            foreach (var skinned in selectedRenderers.OfType<SkinnedMeshRenderer>())
            {
                if (publishedCurrentArrays != null && publishedCurrentArrays.TryGetValue(skinned, out var publication))
                { publication.ValidateGeometry(); continue; }
                LoadedCurrentUrpForwardBundle.RequirePreparedNativeAuthoredSkinnedRenderer(skinned, materials);
                hasNativeAuthoredSkinnedOwner = true;
            }
            var registration = RegisterCore(root, new Dictionary<Shader, PreviewMonoShaderContract>(), pairedParticleCapture,
                new Dictionary<Shader, ShaderConversionReport>(), false,
                materials.Where(pair => pair.Value.Contracts.All(contract => contract.PreparedNamedCaptureMaterial == null))
                    .ToDictionary(pair => pair.Key, pair => pair.Value), preparedCaptureArrays: namedCaptureArrays.Count == 0 ? null : namedCaptureArrays,
                allocatedRegistration: value => { value.CaptureSharedCurrentSourceScope(sourceScope); allocated?.Invoke(value); },
                sharedCurrentFailure: failure, preparedCurrentRenderers: selectedRenderers,
                enableDiagnosticNativeSkinnedPerDraw: hasNativeAuthoredSkinnedOwner, preparedPublishedArrays: publishedCurrentArrays,
                inheritOriginalNativeVertexInputs: pairedParticleCapture);
            registration.InitializeNativeAuthoredCamera();
            registration.SetPreparedValidationState(sourceScope.Validation);
            return registration;
        }
        internal static void RequireSharedCurrentForwardRole(PreviewMonoShaderContract contract)
        {
            if (contract.PreparedNamedCaptureMaterial == null && contract.NativeAuthoredCamera == null
                && contract.CurrentUrpForward?.UsesUnshadowedCurrentInputs != true)
                throw new NotSupportedException("The shared service accepts only its sealed native-authored or structural unshadowed current-forward role.");
        }
        internal bool QuarantineSharedCurrentBinding(PreviewMonoBindings binding, Exception failure)
        {
            var registration = registrations.FirstOrDefault(value => value.IsSharedCurrentForward && value.ContainsBinding(binding));
            if (registration == null) return false;
            registration.QuarantineSharedCurrentForward(failure); return true;
        }
        internal bool IsQuarantinedCurrentBinding(PreviewMonoBindings binding)
        {
            if (sharedCurrentForwardMask == 0) return false;
            foreach (var registration in registrations)
                if (registration.IsQuarantinedSharedCurrentForward && registration.ContainsBinding(binding)) return true;
            return false;
        }
        internal bool HasSharedCurrentForward => sharedCurrentForwardMask != 0;
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        internal Action<PreviewMonoShaderRegistration, Exception> SharedCurrentFailure;
        internal bool IndexSharedSources(HashSet<Renderer> index)
        {
            if (!IsSharedCurrentForward || sharedCurrentSourceScope == null) return false;
            foreach (var renderer in sharedCurrentSourceScope.Renderers) index.Add(renderer);
            foreach (var draw in draws)
            {
                var helper = draw.Bindings?.NativeReflectionInputs?.Renderer;
                if (helper) index.Add(helper);
            }
            return true;
        }

        private Exception sharedCurrentError;
        internal bool IsSharedCurrentForward => SharedCurrentFailure != null;
        internal bool IsQuarantinedSharedCurrentForward => sharedCurrentError != null;
        private bool sharedStaticRetirementRequested;
        internal bool CleanupRequested => disposed || meshlessRetirementRequested || sharedStaticRetirementRequested;
        internal bool ContainsBinding(PreviewMonoBindings binding) => bindings.Contains(binding);
        internal bool CoversSharedCurrentSource(Renderer renderer)
            => states.Any(state => state.Renderer == renderer)
                || meshlessStaticSources.Any(source => source.Renderer == renderer)
                || renderer is MeshRenderer meshRenderer && emptyMeshRenderers.TryGetValue(meshRenderer, out var mesh)
                    && mesh && meshRenderer.GetComponent<MeshFilter>()?.sharedMesh == mesh && IsEmptyMesh(mesh);
        internal IEnumerable<MeshRenderer> SharedCurrentEmptySources => emptyMeshRenderers.Keys;
        internal void QuarantineSharedCurrentForward(Exception failure)
        {
            if (!IsSharedCurrentForward) throw new InvalidOperationException("This registration has no shared current-forward owner.");
            if (sharedCurrentError == null) { sharedCurrentError = failure; error = failure.Message; SharedCurrentFailure(this, failure); }
            MaintainSharedCurrentSuppression();
        }
        internal void MaintainSharedCurrentSuppression()
        {
            foreach (var state in states)
                if (state.NullableStatic != null)
                {
                    if (sharedCurrentError != null || sharedStaticRetirementRequested) state.NullableStatic.SuspendBeforeCull();
                    else state.NullableStatic.MaintainPreparedCameraSuppression();
                }
                else if (state.CurrentPublication != null) state.CurrentPublication.MaintainSuppression(sharedCurrentError != null || sharedStaticRetirementRequested);
                else if (state.Renderer) state.Renderer.forceRenderingOff = true;
            foreach (var renderer in emptyMeshRenderers.Keys) if (renderer) renderer.forceRenderingOff = true;
            foreach (var source in meshlessStaticSources) source.MaintainSuppression();
            if (sharedCurrentError != null)
                foreach (var binding in bindings)
                    if (binding.NativeReflectionInputs?.Renderer) binding.NativeReflectionInputs.Renderer.forceRenderingOff = true;
        }
    }
}
