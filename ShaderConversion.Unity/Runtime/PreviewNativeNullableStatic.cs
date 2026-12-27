using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Adds the loader's exact source Renderer/array/getter witness to certified nullable static slots; the witness is called before native culling and submission.</summary>
        public PreviewMaterialPassSet WithNullableStaticSourceOwner(Action validateSource)
        {
            if (validateSource == null) throw new ArgumentNullException(nameof(validateSource));
            validateSource();
            return new PreviewMaterialPassSet(Source, Contracts.Select(contract => contract.WithNullableSourceOwner(validateSource)).ToArray());
        }
    }
    public sealed partial class PreviewMonoShaderContract
    {
        internal Action NullableSourceOwnerValidation;
        internal PreviewMonoShaderContract WithNullableSourceOwner(Action validate)
        {
            if (!HasNativeStaticRole) throw new NotSupportedException("An exact nullable role association is required.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone(); copy.NullableSourceOwnerValidation = () => {
                validate();
                if (copy.NullableNativeMaterialGroups != null && !HasNullableNativeMaterialGroups(copy))
                    throw new NotSupportedException("Nullable native material-group provenance changed before submission.");
                if (copy.NullableOriginalSpsMaterialGroups != null && !HasNullableOriginalSpsMaterialGroups(copy))
                    throw new NotSupportedException("Nullable original-SPS material-group provenance changed before submission.");
                if (copy.NullableStaticCaptureGroups != null && !HasNullableStaticCaptureGroups(copy))
                    throw new NotSupportedException("Nullable capture material-group provenance changed before submission.");
            }; return copy;
        }
    }
    public sealed partial class PreviewMonoShaderRuntime
    {
        private PreviewNativeStockTagHandoff nullableStockTags;
        internal PreviewNativeStockTagHandoff ActiveNullableStockTags => nullableStockTags;
        private int nullableInputFrames, nullableLastInputFrame = -1;
        private int nullableSupplementalFrames, nullableLastSupplementalFrame = -1, nullableSupplementalLayers;
        internal PreviewNativeStockCapturePartition NullableTransparentSupplement => nullableStockTags?.NullableTransparentSupplement;
        internal void ObserveNullableTransparentSupplement(int layers)
        {
            if (nullableLastSupplementalFrame != Time.frameCount) nullableSupplementalFrames++;
            nullableLastSupplementalFrame = Time.frameCount;
            nullableSupplementalLayers = layers;
        }

        /// <summary>Retains complete nullable static arrays on native stock color lists using certified private noncapture camera carriers.</summary>
        /// <remarks>Explicit diagnostics only. Every non-null slot needs exact certified native Material-group passes and unchanged vertex-input certificates.
        /// Multiple original-SPS passes require at most one contributing selected pass and one existing binding covering all pass inputs.
        /// Every pass remains in the private Shader and is eligible through its own stock-list tag; no general multipass ordering is supplied.
        /// Null slots, submesh overlay choice, filtering, sorting and native per-object inputs remain owned by the existing stock list.
        /// No current capture/depth/bloom transient is accepted. Borrowed source owners must outlive deferred release; native drawing is not inferred from input preparation.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeNullableStaticSlots(GameObject root,
            PreviewIgnoredTextRendererRegistration ignoredTextOwners, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> nullableStaticSlots,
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
            if (nullableStaticSlots == null || nullableStaticSlots.Count == 0)
                throw new ArgumentException("Exact nullable static owner slots are required.", nameof(nullableStaticSlots));
            if (nullableStaticSlots.Values.SelectMany(slots => slots.Values).Any(selection => selection.Contracts.Any(contract => contract.ParticleRole?.Request.IsCompleteStaticCaptureArray == true)))
                throw new NotSupportedException("Complete static capture arrays require their distinct full-consumer registration API.");
            if (nullableStaticSlots.Values.SelectMany(slots => slots.Values).Any(selection => selection.Contracts.Any(contract => contract.Capture != null)))
                throw new NotSupportedException("The noncapture nullable API retains its strict input contract; named capture requires its separate complete native owner.");
            return RegisterNativeParticleScheduling(root, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports,
                nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw,
                enableGeneratedTrailLighting, false, inheritOriginalNativeVertexInputs, nonParticipatingInputs, ignoredTextOwners,
                staticMaterialSlots, particleRoles, nullableStaticSlots);
        }
        private void EnsureNullableStockTags(PreviewMonoShaderRegistration pending)
        {
            if (!pending.Draws.Any(draw => draw.NativeNullableStatic) && nullableCapturePartition == null) return;
            if (nullableStockTags == null)
            {
                var prepared = new PreviewNativeStockTagHandoff((UniversalRenderer)renderer);
                try { prepared.Apply(); nullableStockTags = prepared; }
                catch { prepared.Dispose(); throw; }
            }
            nullableStockTags.Validate(); EnsureNullableCapturePartition(pending); ValidateNullableStaticClosure(pending);
        }
        private void ReleaseUnusedNullableStockTags()
        {
            ReleaseUnusedNullableCapturePartition();
            if (registrations.Any(registration => registration.Draws.Any(draw => draw.NativeNullableStatic))) return;
            nullableStockTags?.Dispose(); nullableStockTags = null;
        }
        private readonly HashSet<Shader> nullableClosureShaders = new HashSet<Shader>();
        private readonly HashSet<Material> nullableClosureMaterials = new HashSet<Material>();
        private readonly Dictionary<Renderer, Material[]> nullableClosureOwners = new Dictionary<Renderer, Material[]>();
        private readonly Dictionary<Shader, bool> nullableClosureTags = new Dictionary<Shader, bool>();
        private readonly List<Material> nullableClosureSlots = new List<Material>();
        private void ValidateNullableStaticClosure(PreviewMonoShaderRegistration pending = null)
        {
            // Reuse storage while checking current native ownership on every gate.
            // Do not retain source/native object references between these checks.
            try
            {
                if (nullableCapturePartition != null) EnsureNullableCapturePartition(pending, false);
                foreach (var registration in registrations) AddNullableClosureOwner(registration);
                if (pending != null) AddNullableClosureOwner(pending);
                if (nullableClosureOwners.Count == 0) return;
                var lightMode = new ShaderTagId("LightMode");
                foreach (var candidate in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if (!candidate || !candidate.gameObject.scene.IsValid()) continue;
                    candidate.GetSharedMaterials(nullableClosureSlots);
                    ValidateNullableCaptureRenderer(candidate, nullableClosureSlots, pending);
                    for (int slot = 0; slot < nullableClosureSlots.Count; slot++)
                    {
                        var material = nullableClosureSlots[slot]; if (!material || !material.shader) continue;
                        var shader = material.shader;
                        if (!nullableClosureTags.TryGetValue(shader, out bool ownsCameraTag))
                        {
                            for (int pass = 0; pass < shader.passCount && !ownsCameraTag; pass++)
                                ownsCameraTag = PreviewNativeStockTagHandoff.IsCameraTag(shader.FindPassTagValue(pass, lightMode));
                            nullableClosureTags.Add(shader, ownsCameraTag);
                        }
                        if (!ownsCameraTag && !nullableClosureMaterials.Contains(material)) continue;
                        if (!nullableClosureShaders.Contains(shader) || !nullableClosureOwners.TryGetValue(candidate, out var expected)
                            || slot >= expected.Length || expected[slot] != material)
                            throw new NotSupportedException("A private nullable Shader has an uncontrolled native renderer/slot consumer.");
                    }
                }
            }
            finally
            {
                nullableClosureShaders.Clear(); nullableClosureMaterials.Clear(); nullableClosureOwners.Clear(); nullableClosureTags.Clear(); nullableClosureSlots.Clear();
            }
        }
        private void AddNullableClosureOwner(PreviewMonoShaderRegistration registration)
        {
            var draws = registration.ActiveDraws;
            if (draws == null) return;
            foreach (var draw in draws)
                if (draw.NativeNullableStatic)
                {
                    if (!draw.Renderer || !draw.Material || !draw.Material.shader)
                        throw new NotSupportedException("A nullable native carrier or Renderer was destroyed before its ownership gate.");
                    nullableClosureShaders.Add(draw.Material.shader);
                    if (draw.Bindings.Contract.PreparedNativeStaticSlot != null) nullableClosureMaterials.Add(draw.Material);
                    nullableClosureOwners[draw.Renderer] = draw.State.NativeCopies;
                }
        }
        internal bool HasNullableStockOwners => HasDraw(draw => draw.NativeNullableStatic);
        internal void PrepareNullableStockInputs(UniversalCameraData data, bool transparent, RenderPassEvent inputEvent,
            List<PreviewMonoShaderRegistration.Draw> destination)
        {
            if (nullableStockTags == null) throw new NotSupportedException("Native stock camera-tag owner was released.");
            if (RequiresStructuralValidation)
            {
                bool untagged = false;
                foreach (var registration in registrations)
                {
                    var draws = registration.ActiveDraws;
                    if (draws == null) continue;
                    foreach (var draw in draws)
                        if (draw.NativeNullableStatic && draw.Bindings.Contract.PreparedNativeStaticSlot != null
                            && (draw.Material.renderQueue > 2500) == transparent)
                        {
                            untagged = true;
                            break;
                        }
                    if (untagged) break;
                }
                if (!nullableStockTags.ValidateActivePass(transparent, inputEvent, transparent && HasNativeUrpSceneColor, untagged))
                    return;
            }
            // Native culling owns visibility. Prepare every active carrier in this source queue;
            // no CPU frustum or null/default queue interpretation participates.
            foreach (var registration in registrations)
            {
                var draws = registration.ActiveDraws;
                if (draws == null) continue;
                foreach (var draw in draws)
                {
                    if (draw.NativeNullableStatic && draw.Visible(data.camera) && (draw.Material.renderQueue > 2500) == transparent)
                        destination.Add(draw);
                }
            }
        }
        internal void NullableStockInputsPrepared(List<PreviewMonoShaderRegistration.Draw> prepared)
        {
            foreach (var draw in prepared) draw.State.NullableInputsPreparedFrame = Time.frameCount;
            if (nullableLastInputFrame != Time.frameCount) { nullableInputFrames++; nullableLastInputFrame = Time.frameCount; }
        }
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        private void PrepareNullableStatic(Renderer renderer, Material[] originals,
            IReadOnlyDictionary<int, PreviewMaterialPassSet> slots, bool diagnosticInputs)
        {
            PreparedNamedParticleCapture particle = null;
            if (renderer is ParticleSystemRenderer && slots != null && slots.Count == 1
                && slots.TryGetValue(0, out var body) && body.Contracts.Length == 1)
                particle = body.Contracts[0].PreparedNamedCaptureSlot?.ParticleBody;
            var filter = renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
            var mesh = filter ? filter.sharedMesh : particle?.Primary;
            void ValidateGeometry()
            {
                if (particle != null) particle.Validate();
                else if (renderer is MeshRenderer source) ValidateProfile(source, mesh, true, allowNativeNullableQuads: true);
                else throw new NotSupportedException("The selected native slot has no qualified geometry owner.");
            }
            ValidateGeometry();
            bool completeCaptureArray = slots != null && slots.Count != 0 && slots.Values.All(selection => selection != null
                && selection.Contracts.Length != 0 && selection.Contracts.All(contract => contract.HasCompleteNativeStaticArray));
            if (!completeCaptureArray && slots != null && slots.Values.Any(selection => selection?.Contracts.Any(contract => contract.HasCompleteNativeStaticArray) == true))
                throw new NotSupportedException("Complete native capture ownership cannot mix requested and omitted array roles.");
            if (!diagnosticInputs || slots == null || !completeCaptureArray && !originals.Any(material => ReferenceEquals(material, null))
                || slots.Count != originals.Count(material => !ReferenceEquals(material, null))
                || slots.Keys.Any(slot => slot < 0 || slot >= originals.Length || !originals[slot])
                || originals.Any(material => !ReferenceEquals(material, null) && (!material || !material.shader)))
                throw new NotSupportedException("Nullable stock ownership requires complete exact non-instanced non-null slot selections and retained genuine null slots.");
            var state = new RendererState { Renderer = renderer, Mesh = mesh, OriginalSubmeshCount = mesh ? mesh.subMeshCount : 0,
                Originals = originals, OriginalForceOff = renderer.forceRenderingOff, OriginalRenderingLayerMask = renderer.renderingLayerMask,
                Routed = slots.Keys.OrderBy(slot => slot).ToArray(), NativeCopies = (Material[])originals.Clone() };
            states.Add(state);
            var passStates = new Dictionary<Tuple<Material, string>, bool>();
            foreach (var pair in slots)
            {
                int slot = pair.Key; var selection = pair.Value;
                if (selection == null || selection.Source != originals[slot] || selection.Contracts.Length == 0
                    || selection.Contracts.Length > PreviewNativeStockTagHandoff.MaximumCameraPasses)
                    throw new NotSupportedException("Nullable stock slot needs its complete exact camera-pass selection.");
                foreach (var selected in selection.Contracts)
                {
                    if (originals[slot].enableInstancing)
                    {
                        if (selected.PreparedCaptureOrdinaryDispatch?.SupportsBinding(selected) != true)
                            throw new NotSupportedException("An enabled nullable source capability requires its exact prepared static capture dispatch.");
                        selected.PreparedCaptureOrdinaryDispatch.Validate(selected);
                    }
                    if (!selected.HasNativeStaticRole || selected.NativeStaticRoleSlot != slot || selected.NativeStaticRoleRenderer != renderer
                        || !(PreviewNativeStockTagHandoff.IsCameraTag(selected.NativeLightMode)
                            || selected.PreparedNativeStaticSlot?.Owns(selected) == true && selected.NativeLightMode.Length == 0) || selected.CurrentBloomFog
                        || selected.Tessellation != null || selected.CurrentCameraViewport0Diagnostic || selected.RequiresNativeGlobalArrayProvider
                        || selected.NativeVertexInputInheritance?.Matches(selected) != true || selected.NullableSourceOwnerValidation == null
                        || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(selected)
                        || !(selected.Capture == null
                            ? PreviewMonoShaderContract.IsNativeAuthoredMaterialGroups(selected) || PreviewMonoShaderContract.HasNullableNativeMaterialGroups(selected)
                                || PreviewMonoShaderContract.HasNullableOriginalSpsMaterialGroups(selected)
                            : PreviewMonoShaderContract.HasNullableStaticCaptureGroups(selected)))
                        throw new NotSupportedException("Nullable stock slot lost its exact native Material-group, separate capture proof or unchanged vertex-input authority.");
                    if (!owner.CanSupport(selected, out var reason)) throw new NotSupportedException(reason);
                    foreach (var mode in selected.NativeStaticSourceLightModes.Distinct(StringComparer.Ordinal))
                        passStates[Tuple.Create(originals[slot], mode)] = originals[slot].GetShaderPassEnabled(mode);
                }
                if (selection.Contracts.Length > 1 && (selection.Contracts.Any(selected => !PreviewMonoShaderContract.HasNullableOriginalSpsMaterialGroups(selected))
                    || !selection.Contracts[0].NullableOriginalSpsMaterialGroups.OrderIndependentSelection(selection.Contracts)
                    || selection.Contracts.Where((selected, ordinal) => selected.PassIndex != ordinal
                        || selected.NativeLightMode != PreviewNativeStockTagHandoff.CameraPassTag(ordinal)).Any()))
                    throw new NotSupportedException("Nullable multiple-pass stock delivery requires complete tags and at most one contributing selected pass.");
                var contract = selection.Contracts[selection.Contracts.Length == 1 ? 0 : PreviewNullableMaterialInputCarrier.Select(selection.Contracts)];
                var binding = new PreviewMonoBindings(originals[slot], contract, true, value => bindings.Add(value), nativeStaticRendererDraw: true,
                    nativeRendererCaptureDraw: contract.Capture != null);
                if (binding.RequiresCurrentSpsDepth || binding.RequiresCurrentScreenHeight)
                    throw new NotSupportedException("Stock carrier inputs cannot retain a transient camera texture without a declared stock consumer dependency.");
                state.NativeCopies[slot] = binding.Copy;
                draws.Add(new Draw { State = state, Slot = slot, Bindings = binding, NullablePassContracts = selection.Contracts });
            }
            ValidateStaticPropertyBlocks(state);
            state.NullableStatic = new PreviewNativeNullableStaticOwner(registeredRoot, renderer,
                slots.Keys.ToDictionary(slot => slot, slot => state.NativeCopies[slot]),
                () => { ValidateGeometry(); ValidateStaticPropertyBlocks(state); },
                () =>
                {
                    if (!RequiresStructuralValidation) return;
                    foreach (var draw in draws.Where(draw => draw.State == state))
                    {
                        bool skipPreparedCaptureSourceReceipt = draw.Bindings != null && draw.NullablePassContracts != null
                            && draw.NullablePassContracts.Length == 1
                            && draw.NullablePassContracts[0] != null
                            && ReferenceEquals(draw.NullablePassContracts[0], draw.Bindings.Contract)
                            && draw.NullablePassContracts[0].PreparedNamedCaptureSlot?.HasLiveNullableSourceOwnerValidationReceipt(draw.Bindings.Contract) == true;
                        foreach (var contract in draw.NullablePassContracts)
                        {
                            var tags = contract.NativeStaticRoleTags; var modes = contract.NativeStaticSourceLightModes;
                            if (!skipPreparedCaptureSourceReceipt) contract.NullableSourceOwnerValidation();
                            contract.PreparedNativeStaticSlot?.ValidateCarrier(draw.Material);
                            contract.MaterialPassSelection.Validate(draw.Source);
                            if (contract.NativeVertexInputInheritance?.Matches(contract) != true
                                || draw.Material.shader != contract.NativeStaticRoleShader || draw.Material.enableInstancing
                                || Enumerable.Range(0, tags.Count).Any(pass =>
                                    draw.Source.GetShaderPassEnabled(modes[pass]) != passStates[Tuple.Create(draw.Source, modes[pass])]
                                    || draw.Material.GetShaderPassEnabled(tags[pass]) != passStates[Tuple.Create(draw.Source, modes[pass])]))
                                throw new NotSupportedException("Nullable source selector, carrier or pass enablement changed before native culling.");
                        }
                        draw.Bindings.ValidateVariantInputs();
                    }
                }, retainCaptureAncestry: completeCaptureArray || slots.Values.Any(selection => selection.Contracts.Any(contract => contract.Capture != null)),
                requireNullable: !completeCaptureArray, particle: particle,
                urpSceneColorSlots: slots.Where(pair => pair.Value.Contracts.Any(contract => contract.UsesNativeUrpSceneColor)).Select(pair => pair.Key).ToArray(),
                nativeUntaggedSlots: slots.Where(pair => pair.Value.Contracts[0].PreparedNativeStaticSlot != null)
                    .ToDictionary(pair => pair.Key, pair => pair.Value.Contracts[0].PreparedNativeStaticSlot));
            if (IsSharedCurrentForward) state.NullableStatic.BindSharedSource(sharedCurrentSourceScope);
        }
    }
}
