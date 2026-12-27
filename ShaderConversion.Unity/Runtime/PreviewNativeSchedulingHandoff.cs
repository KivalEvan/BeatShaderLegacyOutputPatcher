using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Exact renderer ownership handoff for private native particle scheduling before Material copies are assigned.</summary>
    /// <remarks>Use on the creating Unity main thread outside rendering. Creation changes no renderer, Material or simulation state.
    /// Keep the root, source owners and Shaders alive until the resulting registration is released.</remarks>
    public sealed class PreviewNativeSchedulingHandoff
    {
        internal sealed class Entry
        {
            internal ParticleSystemRenderer Renderer;
            internal ParticleSystem Particle;
            internal Material Body, Trail;
            internal PreviewMonoShaderContract BodyContract, TrailContract;
            internal bool BillboardBodyAndTrail;
            internal PreviewNonParticipatingShaderInputs SourceNullBodies;
        }
        private readonly GameObject root;
        private readonly Entry[] entries;
        private readonly NativeTransparentOrderOwner[] transparentOrders;
        private PreviewNativeSchedulingHandoff(GameObject root, Entry[] entries, NativeTransparentOrderOwner[] transparentOrders = null)
        { this.root = root; this.entries = entries; this.transparentOrders = transparentOrders ?? Array.Empty<NativeTransparentOrderOwner>(); }

        internal sealed class NativeTransparentOrderOwner
        {
            private readonly GameObject sourceRoot, cloneRoot;
            private readonly Func<ParticleSystemRenderer, ParticleSystemRenderer> getSource;
            private readonly Entry entry;
            private readonly ParticleSystem sourceSystem;
            private readonly Material[] sourceMaterials, materials;
            private readonly Shader[] sourceShaders;
            private readonly bool[] sourceInstancing;
            private readonly PreviewMaterialColorCopy[] colorCopies;
            private readonly int[] queues;
            private readonly int sourceLayer, cloneLayer;
            private readonly uint sourceRenderingLayer;
            private string failure;
            internal readonly ParticleSystemRenderer Source;
            internal ParticleSystemRenderer Renderer => entry.Renderer;
            internal int SortingOrder { get; }

            internal NativeTransparentOrderOwner(GameObject sourceRoot, GameObject cloneRoot, Entry entry,
                Func<ParticleSystemRenderer, ParticleSystemRenderer> getSource,
                IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies)
            {
                this.sourceRoot = sourceRoot; this.cloneRoot = cloneRoot; this.entry = entry; this.getSource = getSource;
                Source = getSource(entry.Renderer);
                if (!Source || Source == entry.Renderer)
                    throw new NotSupportedException("Native transparent ordering requires distinct exact source and clone renderer getters.");
                sourceSystem = Source.GetComponent<ParticleSystem>(); sourceMaterials = Source.sharedMaterials;
                sourceShaders = sourceMaterials.Select(material => material ? material.shader : null).ToArray();
                sourceInstancing = sourceMaterials.Select(material => material && material.enableInstancing).ToArray();
                materials = new[] { entry.Body, entry.Trail };
                colorCopies = materials.Select(material => materialColorCopies != null
                    && materialColorCopies.TryGetValue(material, out var copy) ? copy : null).ToArray();
                queues = new[] { entry.Body.renderQueue, entry.Trail.renderQueue };
                SortingOrder = Source.sortingOrder; sourceLayer = Source.gameObject.layer; cloneLayer = entry.Renderer.gameObject.layer;
                sourceRenderingLayer = Source.renderingLayerMask;
                Validate();
            }

            internal void Validate()
            {
                if (failure != null) throw new NotSupportedException(failure);
                try { ValidateSource(); }
                catch (NotSupportedException error) { Reject(error.Message); }
            }

            internal void Reject(string reason)
            {
                failure = failure ?? reason;
                throw new NotSupportedException(failure);
            }

            private void ValidateSource()
            {
                if (!sourceRoot || !cloneRoot || sourceRoot == cloneRoot || !Source || !Renderer || !sourceSystem || !entry.Particle
                    || getSource(Renderer) != Source || Source.GetComponent<ParticleSystem>() != sourceSystem
                    || Renderer.GetComponent<ParticleSystem>() != entry.Particle
                    || Source.transform != sourceRoot.transform && !Source.transform.IsChildOf(sourceRoot.transform)
                    || Renderer.transform != cloneRoot.transform && !Renderer.transform.IsChildOf(cloneRoot.transform)
                    || !entry.BillboardBodyAndTrail || Source.renderMode != ParticleSystemRenderMode.Billboard
                    || Renderer.renderMode != ParticleSystemRenderMode.Billboard || !sourceSystem.trails.enabled || !entry.Particle.trails.enabled
                    || Source.alignment != ParticleSystemRenderSpace.View || Source.sortMode != ParticleSystemSortMode.None
                    || Source.sortingOrder != SortingOrder || Renderer.sortingOrder != SortingOrder
                    || Source.sortingLayerID != 0 || Renderer.sortingLayerID != 0 || Source.rendererPriority != 0 || Renderer.rendererPriority != 0
                    || Source.GetComponentInParent<UnityEngine.Rendering.SortingGroup>() || Renderer.GetComponentInParent<UnityEngine.Rendering.SortingGroup>()
                    || Source.gameObject.layer != sourceLayer || Renderer.gameObject.layer != cloneLayer || Source.renderingLayerMask != sourceRenderingLayer
                    || sourceMaterials.Length != 2 || !Source.sharedMaterials.SequenceEqual(sourceMaterials)
                    || entry.BodyContract.Capture != null || entry.TrailContract.Capture != null
                    || !MatchesBillboardSlot(entry.Body, entry.BodyContract) || !MatchesBillboardSlot(entry.Trail, entry.TrailContract))
                    throw new NotSupportedException("Native transparent Billboard ordering lost its exact source/clone order, layer, priority, pair or retained owner.");
                for (int slot = 0; slot < 2; slot++)
                {
                    colorCopies[slot]?.Validate();
                    if (!sourceMaterials[slot] || !sourceShaders[slot] || sourceMaterials[slot].shader != sourceShaders[slot]
                        || sourceMaterials[slot].enableInstancing != sourceInstancing[slot]
                        || (colorCopies[slot]?.Original ?? materials[slot]) != sourceMaterials[slot]
                        || colorCopies[slot] != null && colorCopies[slot].Material != materials[slot]
                        || sourceMaterials[slot].renderQueue != queues[slot] || materials[slot].renderQueue != queues[slot]
                        || queues[slot] <= 2500 || queues[slot] > 5000)
                        throw new NotSupportedException("Native Billboard ordering requires both exact original transparent Material queues and source Shader owners.");
                }
            }

            internal void ValidateCopies(Material[] copies)
            {
                Validate();
                if (copies == null || copies.Length != 2)
                    Reject("Native transparent Billboard ordering lost its complete owned Material pair.");
                for (int slot = 0; slot < 2; slot++)
                    if (!copies[slot] || copies[slot].renderQueue != queues[slot])
                        Reject("Native transparent Billboard ordering lost an owned pass Material or its exact original queue.");
            }

            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["SourceRendererId"] = Source.GetInstanceID(), ["CloneRendererId"] = Renderer.GetInstanceID(),
                ["OriginalSortingOrder"] = SortingOrder, ["SortingLayerId"] = 0, ["RendererPriority"] = 0,
                ["OriginalMaterialQueues"] = queues.ToArray(),
                ["Policy"] = "Explicit source/clone getter and retained lease. Original transparent queues and renderer order stay native. CommonTransparent RendererList sorting; source-equivalent pixels and tie ordering remain unverified."
            };
        }

        /// <summary>Retains authored nonzero order on exact transparent Billboard body/trail pairs.</summary>
        /// <param name="sourceRoot">Borrowed original prefab root from the retained loader.</param>
        /// <param name="getSourceRenderer">Exact Instantiate origin getter for a clone. Return null when the loader, source root or origin association expires.</param>
        /// <param name="materialColorCopies">Existing checked color-copy witnesses, or null. Other Material aliases reject.</param>
        /// <returns>A distinct handoff with source-bound order owners. Zero-order and None-mode entries keep their existing contracts.</returns>
        /// <exception cref="ArgumentNullException">The source root or getter is absent.</exception>
        /// <exception cref="NotSupportedException">An order owner, original pair, transparent queue or source association disagrees.</exception>
        /// <remarks>Call before registration on the creating Unity thread. The getter must establish retained loader ownership and exact clone provenance.
        /// Keep source and clone roots, Materials, Shaders and the loader alive through deferred registration release.
        /// Native RendererList sorting supplies the order. This method changes no renderer, block, Material, module or input value.
        /// Observed ownership or state drift latches rejection. Dispose the registration before creating a new owner.
        /// All old factories retain zero-order admission. Capture, custom layers, priorities and sorting groups remain unsupported.</remarks>
        public PreviewNativeSchedulingHandoff WithNativeTransparentBillboardOrder(GameObject sourceRoot,
            Func<ParticleSystemRenderer, ParticleSystemRenderer> getSourceRenderer,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies = null)
        {
            if (!sourceRoot || getSourceRenderer == null) throw new ArgumentNullException();
            if (transparentOrders.Length != 0) throw new NotSupportedException("Native Billboard order owners are already associated.");
            ValidatePending(root);
            var owners = entries.Where(entry => entry.BillboardBodyAndTrail && entry.Renderer.sortingOrder != 0)
                .Select(entry => new NativeTransparentOrderOwner(sourceRoot, root, entry, getSourceRenderer, materialColorCopies)).ToArray();
            return new PreviewNativeSchedulingHandoff(root, entries, owners);
        }

        internal NativeTransparentOrderOwner NativeTransparentOrder(Renderer renderer)
            => transparentOrders.SingleOrDefault(owner => owner.Renderer == renderer);
        /// <summary>Number of exact native emitters whose recorded slots must be registered.</summary>
        public int RendererCount => entries.Length;

        /// <summary>Snapshots the separate None-mode trail-only owner before either runtime changes renderer slots.</summary>
        /// <param name="root">Borrowed complete preview clone, unchanged through registration.</param>
        /// <param name="materialPasses">Exact original Material keys and receipt-associated private trail contracts.</param>
        /// <returns>A read-only ownership handoff; no renderer, Material or simulation state changes.</returns>
        /// <exception cref="NotSupportedException">A selected private Material has no exact original trail owner.</exception>
        public static PreviewNativeSchedulingHandoff Create(GameObject root, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => Create(root, materialPasses, null);

        private static PreviewNativeSchedulingHandoff Create(GameObject root, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            PreviewNonParticipatingShaderInputs nonParticipatingInputs)
        {
            nonParticipatingInputs?.ValidatePending(root);
            if (!root || materialPasses == null) throw new ArgumentNullException();
            var selected = materialPasses.Where(pair => pair.Value.Contracts.Any(contract =>
                contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail)).ToArray();
            var result = new List<Entry>();
            foreach (var renderer in root.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                var particle = renderer.GetComponent<ParticleSystem>();
                if (renderer.renderMode != ParticleSystemRenderMode.None || !particle || !particle.trails.enabled) continue;
                var slots = renderer.sharedMaterials;
                if (slots.Length != 2 || !slots[1] || !materialPasses.TryGetValue(slots[1], out var passes)
                    || !passes.Contracts.Any(contract => contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail)) continue;
                if (passes.Source != slots[1] || passes.Contracts.Length != 1 || !PreviewNativeParticleProfiles.TrailOnly(passes.Contracts[0]))
                    throw new NotSupportedException("A private native trail handoff requires one exact receipt-associated trail contract.");
                var entry = new Entry { Renderer = renderer, Particle = particle, Body = slots[0], Trail = slots[1], TrailContract = passes.Contracts[0],
                    SourceNullBodies = nonParticipatingInputs?.OwnsSourceNullBody(renderer, slots[0]) == true ? nonParticipatingInputs : null };
                ValidateEntry(root, entry);
                result.Add(entry);
            }
            foreach (var pair in selected)
                if (!result.Any(entry => !entry.BillboardBodyAndTrail && entry.Trail == pair.Key
                    && ReferenceEquals(entry.TrailContract, pair.Value.Contracts.Single())))
                    throw new NotSupportedException("A selected private native-trail Material has no qualified original None-mode trail slot; registration cannot succeed with zero selected draws.");
            return new PreviewNativeSchedulingHandoff(root, result.ToArray());
        }

        /// <summary>Snapshots every matching enabled-trail Billboard source owner.</summary>
        /// <param name="root">Complete borrowed preview clone.</param>
        /// <param name="materialPasses">Exact source Material keys and complete native slot contracts.</param>
        /// <returns>A source-preserving handoff requiring every selected Material to obtain an owner.</returns>
        public static PreviewNativeSchedulingHandoff CreateBillboardBodyAndTrail(GameObject root,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => CreateBillboardBodyAndTrail(root, materialPasses, null);

        /// <summary>Creates a separate ownership handoff for exact enabled-trail Billboard body/trail slot pairs.</summary>
        /// <param name="root">Borrowed complete preview clone, unchanged through registration.</param>
        /// <param name="materialPasses">Selector-resolved original Material keys; each pair has a private Billboard receipt and a receipt or qualified ForwardBase companion in its other slot.</param>
        /// <param name="selectedRenderers">Optional exact Billboard owners. Other uses of their original Materials retain their prior route.</param>
        /// <returns>A read-only handoff. Native draws use one owned RendererList per applicable phase; distinct source queue phases can separate the slots, preserving each source material's ordering.</returns>
        /// <exception cref="ArgumentNullException">The root or pass map is unavailable.</exception>
        /// <exception cref="NotSupportedException">A selected Material lacks an exact source Billboard pair and controlled registration.</exception>
        /// <remarks>Call on the creating Unity main thread outside rendering. Source streams, renderer state, owners and consumers are only snapshotted;
        /// original modules and slots are not changed. Keep the root, both original Materials and Shaders alive until registration release.</remarks>
        public static PreviewNativeSchedulingHandoff CreateBillboardBodyAndTrail(GameObject root,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyCollection<ParticleSystemRenderer> selectedRenderers)
        {
            if (!root || materialPasses == null) throw new ArgumentNullException();
            var requested = selectedRenderers == null ? null : new HashSet<ParticleSystemRenderer>(selectedRenderers);
            var selected = materialPasses.Where(pair => pair.Value.Contracts.Any(contract =>
                contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail)).ToArray();
            var result = new List<Entry>();
            foreach (var renderer in root.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                if (requested != null && !requested.Contains(renderer)) continue;
                var particle = renderer.GetComponent<ParticleSystem>();
                if (renderer.renderMode != ParticleSystemRenderMode.Billboard || !particle || !particle.trails.enabled) continue;
                var slots = renderer.sharedMaterials;
                if (slots.Length != 2 || !slots[0] || !slots[1]) continue;
                bool bodySelected = HasSelectedBodyTrailPass(slots[0], materialPasses);
                bool trailSelected = HasSelectedBodyTrailPass(slots[1], materialPasses);
                bool bodyPrivate = HasPrivateBodyTrailPass(slots[0], materialPasses);
                bool trailPrivate = HasPrivateBodyTrailPass(slots[1], materialPasses);
                if (!bodyPrivate && !trailPrivate) continue;
                if (!bodySelected || !trailSelected)
                    throw new NotSupportedException("A Billboard body-and-trail scheduling owner requires both active original Material slots.");
                var body = materialPasses[slots[0]];
                var trail = materialPasses[slots[1]];
                if (body.Source != slots[0] || trail.Source != slots[1] || body.Contracts.Length != 1 || trail.Contracts.Length != 1)
                    throw new NotSupportedException("Each Billboard body and trail slot requires one exact selector-resolved native contract.");
                var entry = new Entry { Renderer = renderer, Particle = particle, Body = slots[0], Trail = slots[1],
                    BodyContract = body.Contracts[0], TrailContract = trail.Contracts[0], BillboardBodyAndTrail = true };
                ValidateEntry(root, entry);
                result.Add(entry);
            }
            if (requested != null && requested.Any(renderer => !result.Any(entry => entry.Renderer == renderer)))
                throw new NotSupportedException("A selected Billboard renderer has no exact complete source slot pair under this root.");
            foreach (var pair in selected)
                if (pair.Value.Contracts.Length != 1 || !result.Any(entry => entry.BillboardBodyAndTrail
                    && (entry.Body == pair.Key && ReferenceEquals(entry.BodyContract, pair.Value.Contracts[0])
                        || entry.Trail == pair.Key && ReferenceEquals(entry.TrailContract, pair.Value.Contracts[0]))))
                    throw new NotSupportedException("A selected private Billboard body/trail Material has no exact active source slot pair; registration cannot succeed with zero selected draws.");
            return new PreviewNativeSchedulingHandoff(root, result.ToArray());
        }

        /// <summary>Combines every matching None-mode and Billboard native source owner.</summary>
        /// <param name="root">Complete borrowed preview clone.</param>
        /// <param name="materialPasses">Exact source Material keys and complete native slot contracts.</param>
        /// <returns>A read-only combined ownership handoff.</returns>
        public static PreviewNativeSchedulingHandoff CreateCombined(GameObject root,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => CreateCombined(root, materialPasses, null);

        /// <summary>Combines the existing None-mode trail owners and explicit Billboard body/trail owners for one preview.</summary>
        /// <param name="root">Borrowed complete preview clone, unchanged through registration.</param>
        /// <param name="materialPasses">Exact original Material keys and their receipt-associated owner-kind contracts.</param>
        /// <param name="selectedBillboardRenderers">Optional exact Billboard owner uses; unrelated original Material consumers retain their route.</param>
        /// <returns>A read-only handoff preserving each route's separate source owner and slot contract.</returns>
        /// <remarks>None/trail-only callers should keep using <see cref="Create(GameObject, IReadOnlyDictionary{Material, PreviewMaterialPassSet})"/>.
        /// The combined handoff does not change either route's pass tags or renderer ordering.</remarks>
        public static PreviewNativeSchedulingHandoff CreateCombined(GameObject root,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyCollection<ParticleSystemRenderer> selectedBillboardRenderers)
            => CreateCombined(root, materialPasses, selectedBillboardRenderers, null);

        /// <summary>Combines native scheduling with exact source-null Material body0 ownership.</summary>
        /// <param name="root">Complete borrowed preview clone.</param>
        /// <param name="materialPasses">Exact source trail and Billboard pass contracts.</param>
        /// <param name="selectedBillboardRenderers">Existing separate Billboard pair owners.</param>
        /// <param name="nonParticipatingInputs">Exact source/current source-null body0 certificate, or null. No Shader identity is inferred.</param>
        /// <returns>A read-only handoff retaining the original body Material and existing native trail route.</returns>
        public static PreviewNativeSchedulingHandoff CreateCombined(GameObject root,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyCollection<ParticleSystemRenderer> selectedBillboardRenderers, PreviewNonParticipatingShaderInputs nonParticipatingInputs)
        {
            if (!root || materialPasses == null) throw new ArgumentNullException();
            var trail = Create(root, materialPasses, nonParticipatingInputs);
            var billboard = CreateBillboardBodyAndTrail(root, materialPasses, selectedBillboardRenderers);
            if (trail.entries.Any(first => billboard.entries.Any(second => first.Renderer == second.Renderer)))
                throw new NotSupportedException("A renderer cannot be owned by two private native particle scheduling profiles.");
            return new PreviewNativeSchedulingHandoff(root, trail.entries.Concat(billboard.entries).ToArray());
        }

        private static bool HasSelectedBodyTrailPass(Material material,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => material && materialPasses.TryGetValue(material, out var passes) && passes.Source == material
                && passes.Contracts.Length == 1
                && (passes.Contracts[0].NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
                    || passes.Contracts[0].HasNativeBillboardBodyTrailCompanionProfile);

        private static bool HasPrivateBodyTrailPass(Material material,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => material && materialPasses.TryGetValue(material, out var passes) && passes.Source == material
                && passes.Contracts.Length == 1
                && passes.Contracts[0].NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail;

        private static bool MatchesBillboardSlot(Material material, PreviewMonoShaderContract contract)
        {
            if (!material || contract == null) return false;
            if (contract.IsSelectedBillboardCameraCompanion)
            {
                contract.MaterialPassSelection?.Validate(material);
                return contract.MatchesBillboardCameraCompanion(material);
            }
            if (contract.MaterialPassSelection?.Source != material) return false;
            contract.MaterialPassSelection.Validate(material);
            return contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
                    && material.shader == contract.NativeSchedulingSourceShader
                    && PreviewNativeParticleProfiles.BillboardBodyTrail(contract)
                    || contract.HasNativeBillboardBodyTrailCompanionProfile;
        }

        internal void ValidatePending(GameObject expectedRoot)
        {
            if (expectedRoot != root || !root) throw new NotSupportedException("The native particle handoff belongs to another or destroyed preview root.");
            foreach (var entry in entries) ValidateEntry(root, entry);
            foreach (var owner in transparentOrders) owner.Validate();
        }
        internal bool OwnsSoleActiveTrail(Renderer renderer)
            => entries.Any(entry => !entry.BillboardBodyAndTrail && entry.Renderer == renderer);
        internal bool OwnsBillboardBodyAndTrail(Renderer renderer)
            => entries.Any(entry => entry.BillboardBodyAndTrail && entry.Renderer == renderer);
        internal bool OwnsBillboardBodyAndTrail(Renderer renderer, int slot, Material material)
            => entries.Any(entry => entry.BillboardBodyAndTrail && entry.Renderer == renderer
                && (slot == 0 && entry.Body == material || slot == 1 && entry.Trail == material));

        /// <summary>Requires exact applied native draws for every selected emitter; otherwise the runtime must be disposed.</summary>
        /// <param name="registration">Newly applied controlled registration, before exposing the clone.</param>
        /// <exception cref="NotSupportedException">Any selected owner is absent or no longer matches its original slots.</exception>
        public void RequireRegistration(PreviewMonoShaderRegistration registration)
        {
            if (registration == null) throw new NotSupportedException("Selected private native particles have no controlled registration.");
            foreach (var entry in entries)
                if (entry.BillboardBodyAndTrail)
                    registration.RequireNativeSchedulingBillboardBodyAndTrail(root, entry.Renderer, entry.Particle,
                        entry.Body, entry.Trail, entry.BodyContract, entry.TrailContract);
                else registration.RequireNativeSchedulingTrail(root, entry.Renderer, entry.Particle,
                    entry.Body, entry.Trail, entry.TrailContract);
            foreach (var owner in transparentOrders) registration.RequireNativeTransparentOrder(root, owner);
        }

        private static void ValidateEntry(GameObject root, Entry entry)
        {
            var renderer = entry.Renderer;
            var bodyContract = entry.BodyContract;
            var trailContract = entry.TrailContract;
            bool billboardPair = entry.BillboardBodyAndTrail;
            if (!root || !renderer || !entry.Particle || renderer.GetComponent<ParticleSystem>() != entry.Particle
                || renderer.transform != root.transform && !renderer.transform.IsChildOf(root.transform)
                || (billboardPair ? renderer.renderMode != ParticleSystemRenderMode.Billboard : renderer.renderMode != ParticleSystemRenderMode.None)
                || !entry.Particle.trails.enabled
                || !ReferenceEquals(entry.Body, null) && (!entry.Body
                    || entry.SourceNullBodies == null && !entry.Body.shader
                    || entry.SourceNullBodies != null && !entry.SourceNullBodies.OwnsSourceNullBody(renderer, entry.Body))
                || !entry.Trail
                || billboardPair && (!MatchesBillboardSlot(entry.Body, bodyContract) || !MatchesBillboardSlot(entry.Trail, trailContract)
                    || bodyContract.NativeScheduling == null && trailContract.NativeScheduling == null)
                || !billboardPair && (entry.Trail.shader != trailContract?.NativeSchedulingSourceShader
                    || trailContract.NativeScheduling?.OwnerKind != PreviewNativeSchedulingOwnerKind.NoneModeTrail
                    || !PreviewNativeParticleProfiles.TrailOnly(trailContract))
                || !PreviewNativeParticleProfiles.MatchesMaterialSlots(renderer.sharedMaterials, new[] { entry.Body, entry.Trail }, trailsEnabled: true)
                || !PreviewNativeParticleProfiles.MatchesMaterialSlot(renderer.sharedMaterial, entry.Body) || renderer.trailMaterial != entry.Trail)
                throw new NotSupportedException("The exact native particle handoff lost its source emitter, slots, Shader getters or root ancestry before registration.");
        }
    }
}
