using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRegistration
    {
        // Only the existing original-Shader camera-body route may retain this group.
        // Source ABI/selection proof belongs to the family; this witness owns delivery.
        internal sealed class OriginalSpsCameraBodyInputs
        {
            private readonly PreviewMonoShaderRegistration registration;
            private readonly RendererState state;
            private readonly PreviewMonoShaderContract contract;
            private readonly Material source, original;
            private readonly Shader shader;
            private readonly Func<long, UnityEngine.Object> getter;
            private readonly long ownerPathId;
            private readonly Material[] slots;
            private readonly Shader[] slotShaders;
            private readonly bool[] slotInstancing;
            private readonly Transform[] ancestry;
            private readonly ParticleSystemVertexStream[] bodyStreams, trailStreams;
            private readonly List<Material> currentSlots = new List<Material>();
            private readonly List<ParticleSystemVertexStream> currentStreams = new List<ParticleSystemVertexStream>();

            internal static bool SupportsContract(PreviewMonoShaderContract value)
                => value != null && value.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                    && value.OriginalSpsView && value.HasNonInstancedViewer && value.MaterialPassSelection != null
                    && value.StoredMaterialOwners != null && value.StoredMaterialOwners.Length != 0
                    && value.Capture == null && value.NativeVariantSelection == null && value.NativeScheduling == null
                    && value.NativeDepthProperty == null && value.ParticleRole == null && !value.NativeRendererPropertyBlocks
                    && !value.Original2021DiagnosticView && !value.CurrentCameraViewport0Diagnostic
                    && PreviewNativeParticleProfiles.CameraPass(value)
                    && PreviewMonoShaderContract.OriginalSpsNativeGlobalsShape(value.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals"));

            internal static OriginalSpsCameraBodyInputs TryCreate(PreviewMonoShaderRegistration registration,
                RendererState state, PreviewMonoShaderContract contract, bool diagnosticInputs)
            {
                if (!diagnosticInputs || !SupportsContract(contract) || registration == null || registration.disposed
                    || !registration.registeredRoot || state == null || !registration.states.Contains(state)
                    || !state.NativeParticleCameraPasses || state.NativeCaptureTrail || state.NativeMeshParticleProbe
                    || state.NativeTrailOnly || state.SkinnedRenderer || state.Mesh || !state.ParticleRenderer
                    || !PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(state.ParticleRenderer.renderMode)
                    || contract.OriginalSpsNativeMaterialGetter == null || !contract.OriginalSpsNativeMaterial
                    || !contract.OriginalSpsNativeMaterialShader) return null;
                return new OriginalSpsCameraBodyInputs(registration, state, contract);
            }

            private OriginalSpsCameraBodyInputs(PreviewMonoShaderRegistration registration, RendererState state,
                PreviewMonoShaderContract contract)
            {
                this.registration = registration; this.state = state; this.contract = contract;
                slots = (Material[])state.Originals.Clone();
                if (slots.Length < 1 || slots.Length > 2 || !slots[0] || !slots[0].shader)
                    throw new NotSupportedException("Original-SPS camera-body ownership requires its complete original body/trail array.");
                source = slots[0]; original = contract.NativeMaterialColorCopy?.Original ?? source; shader = source.shader;
                getter = contract.OriginalSpsNativeMaterialGetter;
                ownerPathId = contract.NativeMaterialOwner(source)
                    ?? throw new NotSupportedException("Original-SPS camera-body ownership has no selected stored Material.");
                slotShaders = slots.Select(material => material ? material.shader : null).ToArray();
                slotInstancing = slots.Select(material => material && material.enableInstancing).ToArray();
                bodyStreams = (ParticleSystemVertexStream[])state.OriginalParticleStreams.Clone();
                trailStreams = (ParticleSystemVertexStream[])state.OriginalTrailStreams.Clone();
                ancestry = ParticleAncestry(state.ParticleRenderer.transform, registration.registeredRoot.transform);
                Validate(source, contract);
            }

            internal void Validate(Material currentSource, PreviewMonoShaderContract currentContract)
            {
                if (registration.disposed || !registration.registeredRoot || !registration.states.Contains(state)
                    || !ReferenceEquals(currentContract, contract) || currentSource != source || !SupportsContract(contract)
                    || !source || !shader || source.shader != shader || source.enableInstancing
                    || !original || original.shader != shader || contract.OriginalSpsNativeMaterial != original
                    || contract.OriginalSpsNativeMaterialShader != shader
                    || !ReferenceEquals(getter, contract.OriginalSpsNativeMaterialGetter)
                    || !ReferenceEquals(getter(ownerPathId), original) || contract.NativeMaterialOwner(source) != ownerPathId
                    || !contract.StoredMaterialOwners.Contains(ownerPathId)
                    || !state.ParticleRenderer || state.Renderer != state.ParticleRenderer || !state.ParticleSystem
                    || state.ParticleRenderer.GetComponent<ParticleSystem>() != state.ParticleSystem
                    || !state.NativeParticleCameraPasses || state.NativeCaptureTrail || state.NativeMeshParticleProbe || state.NativeTrailOnly
                    || state.SkinnedRenderer || state.Mesh || state.OriginalTrailsEnabled || state.ParticleSystem.trails.enabled
                    || state.ParticleRenderer.renderMode != state.OriginalParticleRenderMode
                    || !PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(state.ParticleRenderer.renderMode)
                    || state.ParticleRenderer.alignment != state.OriginalParticleAlignment
                    || state.ParticleRenderer.enableGPUInstancing != state.OriginalGpuInstancing
                    || state.Renderer.renderingLayerMask != state.OriginalRenderingLayerMask
                    || state.Renderer.forceRenderingOff != (state.Applied || state.OriginalForceOff))
                    throw new NotSupportedException("Original-SPS camera-body source, stored getter, contract or native emitter ownership changed.");
                var transform = state.ParticleRenderer.transform;
                foreach (var ancestor in ancestry)
                {
                    if (!ancestor || transform != ancestor)
                        throw new NotSupportedException("Original-SPS camera-body ancestry changed before submission.");
                    transform = transform.parent;
                }
                if (ancestry.Length == 0 || ancestry[ancestry.Length - 1] != registration.registeredRoot.transform)
                    throw new NotSupportedException("Original-SPS camera-body registration root changed.");
                bool unconsumedBlendProbes = state.UnconsumedCameraBlendProbes
                    && state.ParticleRenderer.lightProbeUsage == state.OriginalLightProbeUsage
                    && PreviewNativeParticleProfiles.CameraPassDoesNotConsumeLightProbes(contract, source.HasProperty);
                bool unconsumedShadows = state.UnconsumedCameraShadows && NativeCameraSourceHasNoShadowPass(shader)
                    && PreviewNativeParticleProfiles.CameraPassHasNoShadowDemand(contract, source.HasProperty);
                ValidateParticleCameraProfile(state.ParticleRenderer, state.ParticleSystem, null,
                    allowUnconsumedBlendProbes: unconsumedBlendProbes, allowBodySortingOrder: true,
                    allowNativeParticleSort: true, allowUnconsumedShadows: unconsumedShadows, allowAxisBillboards: true);
                if (state.ParticleRenderer.lightProbeUsage != state.OriginalLightProbeUsage
                    || state.ParticleRenderer.sortingOrder != state.OriginalParticleSortingOrder
                    || state.ParticleRenderer.sortMode != state.OriginalCameraParticleSortMode
                    || state.ParticleRenderer.shadowCastingMode != state.OriginalCameraShadowCastingMode
                    || state.ParticleRenderer.receiveShadows != state.OriginalCameraReceiveShadows)
                    throw new NotSupportedException("Original-SPS camera-body native sorting/shadow/probe recipe changed.");
                currentSlots.Clear(); state.ParticleRenderer.GetSharedMaterials(currentSlots);
                if (currentSlots.Count != slots.Length || state.Originals.Length != slots.Length
                    || state.ParticleRenderer.sharedMaterial != source)
                    throw new NotSupportedException("Original-SPS camera-body complete body/trail array changed.");
                for (int slot = 0; slot < slots.Length; slot++)
                    if (currentSlots[slot] != slots[slot] || state.Originals[slot] != slots[slot] || (slots[slot]
                            ? slots[slot].shader != slotShaders[slot] || slots[slot].enableInstancing != slotInstancing[slot]
                            : !ReferenceEquals(slots[slot], null)))
                        throw new NotSupportedException("Original-SPS camera-body source slot/Shader/instancing changed.");
                currentStreams.Clear(); state.ParticleRenderer.GetActiveVertexStreams(currentStreams);
                if (!currentStreams.SequenceEqual(bodyStreams) || !state.OriginalParticleStreams.SequenceEqual(bodyStreams))
                    throw new NotSupportedException("Original-SPS camera-body original vertex streams changed.");
                currentStreams.Clear(); state.ParticleRenderer.GetActiveTrailVertexStreams(currentStreams);
                if (!currentStreams.SequenceEqual(trailStreams) || !state.OriginalTrailStreams.SequenceEqual(trailStreams))
                    throw new NotSupportedException("Original-SPS camera-body original dormant trail streams changed.");
                if (state.PropertyBlocks == null) throw new NotSupportedException("Original-SPS camera-body consumed-input block guard is unavailable.");
                state.PropertyBlocks.Validate(state.ParticleRenderer);
                contract.NativeMaterialColorCopy?.Validate();
                contract.MaterialPassSelection.Validate(source);
            }

            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["OriginalMaterialId"] = original.GetInstanceID(), ["CurrentMaterialId"] = source.GetInstanceID(),
                ["OriginalShaderId"] = shader.GetInstanceID(), ["StoredMaterialPathId"] = ownerPathId,
                ["RendererId"] = state.ParticleRenderer.GetInstanceID(), ["ParticleSystemId"] = state.ParticleSystem.GetInstanceID(),
                ["BodySlot"] = 0, ["CompleteOriginalMaterialIds"] = slots.Select(material => material ? (object)material.GetInstanceID() : null).ToArray(),
                ["OriginalShaderRetained"] = true, ["PrivateVariantShaderAllowed"] = false,
                ["Policy"] = "Original-SPS whole native Material group on the exact original-Shader native billboard camera body; stored getter, full slots, streams, consumed blocks and selection revalidated. No group words are read or uploaded; native word/GPU delivery requires target-player acceptance."
            };
        }
    }
}
