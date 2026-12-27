using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Owns exact nonparticipating body0 and source-null Sprite occurrences without supplying their Shader inputs or draws.</summary>
    /// <remarks>Explicit diagnostic handoff only. The caller must close every selected source Shader consumer, including unconverted
    /// owners, and map exact original native Material/Shader getters. A body0 use requires None mode and a successful
    /// existing native trail1 registration. Source-null Sprite uses require their separate literal-reference and owner proof.
    /// Retain borrowed source owners until registration release. Re-register after activity,
    /// enabled state, ancestry, slots, Shader, render mode or trail-enabled state changes. An explicitly allowed orphan
    /// CanvasRenderer must retain its exact ancestry without a Canvas on itself or any parent, including inactive parents.</remarks>
    public sealed partial class PreviewNonParticipatingShaderInputs
    {
        /// <summary>Exact serialized identity of a source Shader; no conversion or executable capability is implied.</summary>
        public sealed class SourceIdentity
        {
            /// <summary>Exact serialized owning member.</summary>
            public string SerializedFile { get; }
            /// <summary>Original signed Shader path ID.</summary>
            public long ShaderPathId { get; }
            /// <summary>Creates a source identity without associating a conversion report.</summary>
            /// <param name="serializedFile">Exact serialized member name.</param>
            /// <param name="shaderPathId">Nonzero original Shader object ID.</param>
            /// <exception cref="ArgumentException">The identity is empty.</exception>
            public SourceIdentity(string serializedFile, long shaderPathId)
            {
                if (string.IsNullOrEmpty(serializedFile) || shaderPathId == 0) throw new ArgumentException("An exact source Shader identity is required.");
                SerializedFile = serializedFile; ShaderPathId = shaderPathId;
            }
        }
        /// <summary>Exact original Material whose serialized Shader pointer is null; the opaque native getter is not a Shader identity.</summary>
        public sealed class SourceNullMaterialIdentity
        {
            /// <summary>Exact serialized owning member.</summary>
            public string SerializedFile { get; }
            /// <summary>Original nonzero Material path ID.</summary>
            public long MaterialPathId { get; }
            /// <summary>Creates an identity only after every incoming source use is proved to be None-mode body0.</summary>
            /// <param name="serializedFile">Exact serialized member name.</param>
            /// <param name="materialPathId">Original Material object ID with Shader PPtr(0,0).</param>
            public SourceNullMaterialIdentity(string serializedFile, long materialPathId)
            {
                if (string.IsNullOrEmpty(serializedFile) || materialPathId == 0) throw new ArgumentException("An exact source-null Material identity is required.");
                SerializedFile = serializedFile; MaterialPathId = materialPathId;
            }
        }
        private sealed class BodyOwner
        {
            internal ParticleSystemRenderer Renderer;
            internal ParticleSystem Particle;
            internal Material[] Originals, ExpectedSlots;
            internal Shader[] Shaders;
            internal bool[] Instancing, Activity;
            internal Transform[] Ancestors;
            internal bool Enabled, ExpectedTrailInstancing, SourceNull, GpuInstancing, TrailLighting;
            internal ParticleSystemTrailMode TrailMode;
            internal ParticleSystemRenderSpace Alignment;
            internal ParticleSystemVertexStream[] BodyStreams, TrailStreams;
            internal Shader ExpectedTrailShader;
            internal PreviewMaterialColorCopy BodyColorCopy;
            internal readonly List<Material> CurrentSlots = new List<Material>();
            internal readonly List<ParticleSystemVertexStream> CurrentBodyStreams = new List<ParticleSystemVertexStream>();
            internal readonly List<ParticleSystemVertexStream> CurrentTrailStreams = new List<ParticleSystemVertexStream>();
        }
        private sealed class Suppression
        {
            internal Renderer Renderer;
            internal bool Original, Owns;
        }
        private sealed class OrphanCanvasOwner
        {
            internal UnityEngine.CanvasRenderer Renderer;
            internal Transform[] Ancestors;
            internal int AncestorChecks = 1, AncestorCanvasIdAtCapture, LastAncestorCanvasId;
        }
        private sealed class CanvasSuppression
        {
            internal UnityEngine.CanvasRenderer Renderer;
            internal bool Original, Owns;
        }
        private readonly GameObject root;
        private readonly Transform rootParent;
        private readonly Dictionary<Shader, SourceIdentity> identities;
        private readonly Dictionary<Material, SourceNullMaterialIdentity> sourceNullMaterials;
        private readonly BodyOwner[] bodies;
        private readonly Dictionary<Renderer, BodyOwner> bodyOwners;
        private readonly Dictionary<UnityEngine.CanvasRenderer, OrphanCanvasOwner> orphanCanvases;
        private readonly List<Renderer> currentRenderers = new List<Renderer>();
        private readonly List<Material> currentMaterials = new List<Material>();
        private readonly List<CanvasRenderer> currentCanvases = new List<CanvasRenderer>();
        private readonly Dictionary<Renderer, Suppression> failedConsumers = new Dictionary<Renderer, Suppression>();
        private readonly Dictionary<UnityEngine.CanvasRenderer, CanvasSuppression> failedCanvases = new Dictionary<UnityEngine.CanvasRenderer, CanvasSuppression>();
        private bool consumed;
        private string failure;
        private IReadOnlyDictionary<string, object> bodyOwnerFailure;

        private PreviewNonParticipatingShaderInputs(GameObject root, Dictionary<Shader, SourceIdentity> identities, BodyOwner[] bodies,
            OrphanCanvasOwner[] orphanCanvases, Dictionary<Material, SourceNullMaterialIdentity> sourceNullMaterials,
            SourceNullSpriteOwner[] sourceNullSprites = null)
        {
            this.root = root; rootParent = root.transform.parent; this.identities = identities; this.bodies = bodies;
            this.sourceNullMaterials = sourceNullMaterials;
            this.sourceNullSprites = (sourceNullSprites ?? Array.Empty<SourceNullSpriteOwner>()).ToDictionary(owner => (Renderer)owner.Renderer);
            bodyOwners = bodies.ToDictionary(body => (Renderer)body.Renderer);
            this.orphanCanvases = orphanCanvases.ToDictionary(owner => owner.Renderer);
        }

        /// <summary>Closes current native consumers with the existing strict CanvasRenderer policy.</summary>
        /// <param name="root">Active complete borrowed preview clone.</param>
        /// <param name="sourceProvedIdentities">Complete exact source Shader identities whose uses are nonparticipating body0.</param>
        /// <param name="originalMaterials">Exact original source Material/Shader getters.</param>
        /// <param name="materialColorCopies">Optional existing exact color-copy witnesses.</param>
        /// <returns>A single-use handoff that rejects every CanvasRenderer.</returns>
        /// <exception cref="ArgumentException">A map is null, empty, invalid or unused.</exception>
        /// <exception cref="NotSupportedException">A current consumer lacks the exact existing nonparticipating-body contract.</exception>
        public static PreviewNonParticipatingShaderInputs Create(GameObject root,
            IReadOnlyDictionary<Shader, SourceIdentity> sourceProvedIdentities, IReadOnlyDictionary<Material, Shader> originalMaterials,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies = null)
            => Create(root, sourceProvedIdentities, originalMaterials, materialColorCopies, allowOrphanCanvasRenderers: false);

        /// <summary>Closes current native consumers before any owned Material copies are assigned, with explicit orphan CanvasRenderer opt-in.</summary>
        /// <remarks>The matching registration suppresses changed draw-capable Canvas scope with cull until retirement.
        /// Retirement restores only continuously owned cull state; UI Materials, pop state and geometry remain borrowed and untouched.</remarks>
        /// <param name="root">Active complete borrowed preview clone.</param>
        /// <param name="sourceProvedIdentities">Exact native Shader/source identities whose complete selected source consumer sets are nonparticipating body0.</param>
        /// <param name="originalMaterials">Exact original source Material/Shader getters, including all selected body owners.</param>
        /// <param name="materialColorCopies">Optional existing exact preview color-copy witnesses; arbitrary replacement Materials remain unsupported.</param>
        /// <param name="allowOrphanCanvasRenderers">Explicitly allow captured CanvasRenderers only when no Canvas exists on themselves
        /// or any parent, including inactive parents. No UI Material, pop state, inputs or geometry are modified or qualified.</param>
        /// <returns>A single-use handoff without modifying source Materials, programs, flags, streams or geometry.</returns>
        /// <exception cref="ArgumentException">A map is null, empty, invalid or unused.</exception>
        /// <exception cref="NotSupportedException">A current use participates, has a replacement Material, or lacks complete None-mode trail ownership.</exception>
        public static PreviewNonParticipatingShaderInputs Create(GameObject root,
            IReadOnlyDictionary<Shader, SourceIdentity> sourceProvedIdentities, IReadOnlyDictionary<Material, Shader> originalMaterials,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies, bool allowOrphanCanvasRenderers)
            => Create(root, sourceProvedIdentities, originalMaterials, materialColorCopies, allowOrphanCanvasRenderers, null);

        /// <summary>Closes exact source-null Material body0 uses alongside source Shader body0 uses.</summary>
        /// <param name="root">Active complete borrowed preview clone.</param>
        /// <param name="sourceProvedIdentities">Closed source Shader identities, possibly empty.</param>
        /// <param name="originalMaterials">Exact original Material keys and observed native Shader getters, including null getters.</param>
        /// <param name="materialColorCopies">Existing color-copy witnesses; source-null Materials cannot be replaced.</param>
        /// <param name="allowOrphanCanvasRenderers">Existing explicit orphan CanvasRenderer policy.</param>
        /// <param name="sourceNullMaterials">Exact source Material identities with Shader PPtr(0,0), after serialized incoming-use closure
        /// and exact source-to-clone renderer/slot validation. Shared native error Shader getters confer no ownership.</param>
        /// <returns>A single-use handoff requiring the existing qualified native trail registration.</returns>
        /// <exception cref="ArgumentException">Ownership is empty, invalid or unused.</exception>
        /// <exception cref="NotSupportedException">An original Material participates or its complete native None/trail owner changed.</exception>
        public static PreviewNonParticipatingShaderInputs Create(GameObject root,
            IReadOnlyDictionary<Shader, SourceIdentity> sourceProvedIdentities, IReadOnlyDictionary<Material, Shader> originalMaterials,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies, bool allowOrphanCanvasRenderers,
            IReadOnlyDictionary<Material, SourceNullMaterialIdentity> sourceNullMaterials)
        {
            if (!root || !root.activeInHierarchy || sourceProvedIdentities == null
                || sourceProvedIdentities.Count == 0 && (sourceNullMaterials == null || sourceNullMaterials.Count == 0) || originalMaterials == null)
                throw new ArgumentException("Nonparticipating body demand requires an active complete root and exact non-empty source ownership.");
            var identities = sourceProvedIdentities.ToDictionary(pair => pair.Key, pair => pair.Value);
            var nullMaterials = sourceNullMaterials?.ToDictionary(pair => pair.Key, pair => pair.Value)
                ?? new Dictionary<Material, SourceNullMaterialIdentity>();
            if (nullMaterials.Any(pair => !pair.Key || pair.Value == null)) throw new ArgumentException("Exact live source-null Material owners are required.");
            if (identities.Any(pair => !pair.Key || pair.Value == null)) throw new ArgumentException("Exact live source Shader identities are required.");
            var canvases = root.GetComponentsInChildren<UnityEngine.CanvasRenderer>(true);
            if (!allowOrphanCanvasRenderers && canvases.Length != 0)
                throw new NotSupportedException("Nonparticipating body ownership cannot close CanvasRenderer consumers.");
            var orphanCanvases = canvases.Select(canvas =>
            {
                // CanvasRenderer submits UI only through a Canvas. Include inactive parents
                // so later activation cannot expose a previously accepted UI draw owner.
                var ancestorCanvas = canvas.GetComponentInParent<UnityEngine.Canvas>(true);
                if (ancestorCanvas)
                    throw new NotSupportedException("Nonparticipating body ownership cannot include a CanvasRenderer attached to a Canvas.");
                var ancestors = new List<Transform>();
                for (var current = canvas.transform; current; current = current.parent)
                { ancestors.Add(current); if (current == root.transform) break; }
                if (ancestors.Last() != root.transform) throw new NotSupportedException("An orphan CanvasRenderer left the registered root.");
                return new OrphanCanvasOwner { Renderer = canvas, Ancestors = ancestors.ToArray(),
                    AncestorCanvasIdAtCapture = ancestorCanvas ? ancestorCanvas.GetInstanceID() : 0 };
            }).ToArray();
            var used = new HashSet<Shader>(); var usedNullMaterials = new HashSet<Material>(); var bodies = new List<BodyOwner>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                var selected = slots.Select((material, slot) => new { material, slot })
                    .Where(use => use.material && (nullMaterials.ContainsKey(use.material) || use.material.shader && identities.ContainsKey(use.material.shader))).ToArray();
                if (selected.Length == 0) continue;
                PreviewMaterialColorCopy bodyColorCopy = null;
                if (slots.Length != 0 && slots[0] && materialColorCopies != null && materialColorCopies.TryGetValue(slots[0], out bodyColorCopy))
                {
                    if (bodyColorCopy == null || bodyColorCopy.Material != slots[0]) throw new NotSupportedException("A body color copy lacks its exact Material witness.");
                    bodyColorCopy.Validate();
                }
                bool sourceNull = slots.Length != 0 && slots[0] && nullMaterials.ContainsKey(slots[0]);
                if (sourceNull && bodyColorCopy != null) throw new NotSupportedException("A color copy cannot inherit an original source-null Material body0 certificate.");
                if (sourceNull && (!renderer.enabled || !renderer.gameObject.activeInHierarchy))
                    throw new NotSupportedException("A source-null body0 certificate requires an enabled active owner; existing whole-renderer dormancy remains separate.");
                var originalBody = bodyColorCopy?.Original ?? slots.ElementAtOrDefault(0);
                if (!(renderer is ParticleSystemRenderer particleRenderer) || selected.Any(use => use.slot != 0)
                    || slots.Length != 2 || !slots[0] || !sourceNull && !slots[0].shader || !slots[1] || !slots[1].shader
                    || !originalBody || !originalMaterials.TryGetValue(originalBody, out var shader) || shader != slots[0].shader)
                    throw new NotSupportedException("A source-deferred Shader has a participating, unsupported or replacement native Material consumer.");
                var particle = renderer.GetComponent<ParticleSystem>();
                if (particleRenderer.renderMode != ParticleSystemRenderMode.None || !particle || !particle.trails.enabled
                    || particleRenderer.sharedMaterial != slots[0] || particleRenderer.trailMaterial != slots[1])
                    throw new NotSupportedException("A source-deferred Shader must remain exact body0 of a complete None-mode enabled-trail native owner.");
                var ancestors = new List<Transform>();
                for (var current = renderer.transform; current; current = current.parent)
                { ancestors.Add(current); if (current == root.transform) break; }
                if (ancestors.Last() != root.transform) throw new NotSupportedException("A source-deferred body owner left the registered root.");
                var bodyStreams = new List<ParticleSystemVertexStream>(); var trailStreams = new List<ParticleSystemVertexStream>();
                if (sourceNull) { particleRenderer.GetActiveVertexStreams(bodyStreams); particleRenderer.GetActiveTrailVertexStreams(trailStreams); }
                bodies.Add(new BodyOwner { Renderer = particleRenderer, Particle = particle, Originals = slots,
                    SourceNull = sourceNull, GpuInstancing = particleRenderer.enableGPUInstancing, Alignment = particleRenderer.alignment,
                    TrailMode = particle.trails.mode, TrailLighting = particle.trails.generateLightingData,
                    BodyStreams = bodyStreams.ToArray(), TrailStreams = trailStreams.ToArray(),
                    ExpectedSlots = slots, ExpectedTrailShader = slots[1].shader, ExpectedTrailInstancing = slots[1].enableInstancing,
                    Shaders = slots.Select(material => material.shader).ToArray(),
                    Instancing = slots.Select(material => material.enableInstancing).ToArray(), Ancestors = ancestors.ToArray(),
                    Activity = ancestors.Select(ancestor => ancestor.gameObject.activeSelf).ToArray(), Enabled = renderer.enabled, BodyColorCopy = bodyColorCopy });
                if (sourceNull) usedNullMaterials.Add(slots[0]);
                else used.Add(slots[0].shader);
            }
            if (identities.Keys.Any(shader => !used.Contains(shader))) throw new ArgumentException("A source-deferred Shader has no exact current clone body use.");
            if (nullMaterials.Keys.Any(material => !usedNullMaterials.Contains(material))) throw new ArgumentException("A source-null Material has no exact current clone body0 use.");
            return new PreviewNonParticipatingShaderInputs(root, identities, bodies.ToArray(), orphanCanvases, nullMaterials);
        }

        /// <summary>Whether this exact native Shader belongs to the closed nonparticipating body set.</summary>
        /// <param name="shader">Exact borrowed Shader identity.</param>
        /// <returns>True only for the source/native closed set.</returns>
        public bool ContainsShader(Shader shader) => shader && identities.ContainsKey(shader);

        /// <summary>Checks the exact current renderer/body/trail tuple against this source-proven unused-body certificate.</summary>
        /// <param name="renderer">Original selected clone renderer.</param>
        /// <param name="body">Unchanged original body0 Material.</param>
        /// <param name="trail">Unchanged original enabled trail1 Material.</param>
        /// <returns>True only for the captured tuple after revalidating its role, ancestry, native getters and source identities.</returns>
        /// <exception cref="NotSupportedException">The captured owner changed before registration.</exception>
        public bool OwnsBodyTrail(Renderer renderer, Material body, Material trail)
        {
            if (!renderer || !bodyOwners.TryGetValue(renderer, out var owner) || owner.Originals.Length != 2
                || owner.Originals[0] != body || owner.Originals[1] != trail) return false;
            ValidateBody(owner);
            return true;
        }

        internal bool ContainsSourceNullMaterial(Material material) => material && sourceNullMaterials.ContainsKey(material);
        /// <summary>Checks one exact certified source-null Material body0 occurrence and its current borrowed state.</summary>
        /// <param name="renderer">Exact original cloned renderer.</param>
        /// <param name="material">Exact source Material key; a shared Shader getter confers no ownership.</param>
        /// <returns>True only for this handoff's captured None-mode body0 occurrence.</returns>
        /// <exception cref="NotSupportedException">A captured owner changed its original state and must be re-registered.</exception>
        public bool OwnsSourceNullBody(Renderer renderer, Material material)
        {
            if (!material || !sourceNullMaterials.ContainsKey(material) || !bodyOwners.TryGetValue(renderer, out var body)
                || !body.SourceNull || body.Originals[0] != material) return false;
            ValidateBody(body); return true;
        }

        internal void ValidatePending(GameObject expectedRoot)
        {
            if (consumed || expectedRoot != root) throw new NotSupportedException("Nonparticipating body ownership was consumed or changed its root.");
            ValidateClosure(false);
            foreach (var canvas in orphanCanvases.Values) ValidateOrphanCanvas(canvas);
            foreach (var body in bodies) ValidateBody(body);
            foreach (var sprite in sourceNullSprites.Values) sprite.Validate();
        }
        private void ValidateOrphanCanvas(OrphanCanvasOwner owner)
        {
            if (!owner.Renderer) throw new NotSupportedException("An original orphan CanvasRenderer was destroyed; re-register the complete clone.");
            var canvas = owner.Renderer.GetComponentInParent<UnityEngine.Canvas>(true);
            owner.AncestorChecks++; owner.LastAncestorCanvasId = canvas ? canvas.GetInstanceID() : 0;
            if (canvas) throw new NotSupportedException("An original orphan CanvasRenderer gained a Canvas on itself or a parent; re-register before drawing.");
            if (!root || owner.Ancestors.Last() != root.transform)
                throw new NotSupportedException("An original orphan CanvasRenderer lost its registration root.");
            for (int index = 0; index < owner.Ancestors.Length; index++)
                if (!owner.Ancestors[index] || (index + 1 < owner.Ancestors.Length
                    && owner.Ancestors[index].parent != owner.Ancestors[index + 1]))
                    throw new NotSupportedException("An original orphan CanvasRenderer changed its renderer-to-root ancestry; re-register the complete clone.");
        }
        private void SuppressFailedCanvas(UnityEngine.CanvasRenderer renderer)
        {
            if (!renderer) return;
            if (!failedCanvases.TryGetValue(renderer, out var suppression))
            {
                suppression = new CanvasSuppression { Renderer = renderer, Original = renderer.cull, Owns = !renderer.cull };
                failedCanvases.Add(renderer, suppression);
            }
            else if (!renderer.cull) suppression.Owns = false;
            renderer.cull = true;
        }
        private void ValidateBody(BodyOwner body)
        {
            body.BodyColorCopy?.Validate();
            if (!root || !root.activeInHierarchy || !ReferenceEquals(rootParent, null) && !rootParent || root.transform.parent != rootParent || !body.Renderer || !body.Particle
                || body.Renderer.enabled != body.Enabled || body.Renderer.GetComponent<ParticleSystem>() != body.Particle
                || body.Renderer.renderMode != ParticleSystemRenderMode.None || !body.Particle.trails.enabled)
                throw new NotSupportedException("Nonparticipating native body0 changed its root, enabled state, None mode or enabled trail owner; re-register before drawing.");
            body.CurrentSlots.Clear(); body.Renderer.GetSharedMaterials(body.CurrentSlots);
            Material currentBody = null, currentTrail = null;
            Shader currentTrailShader = null;
            bool currentTrailInstancing = false;
            int failedPredicate = -1;
            if (!body.CurrentSlots.SequenceEqual(body.ExpectedSlots)) failedPredicate = 0;
            else if ((currentBody = body.Renderer.sharedMaterial) != body.ExpectedSlots[0]) failedPredicate = 1;
            else if ((currentTrail = body.Renderer.trailMaterial) != body.ExpectedSlots[1]) failedPredicate = 2;
            else if (!body.ExpectedTrailShader) failedPredicate = 3;
            else if (!body.ExpectedSlots[1]) failedPredicate = 4;
            else if ((currentTrailShader = body.ExpectedSlots[1].shader) != body.ExpectedTrailShader) failedPredicate = 5;
            else if ((currentTrailInstancing = body.ExpectedSlots[1].enableInstancing) != body.ExpectedTrailInstancing) failedPredicate = 6;
            if (failedPredicate != -1)
                throw BodyOwnerMismatch(body, failedPredicate, currentBody, currentTrail, currentTrailShader, currentTrailInstancing);
            for (int slot = 0; slot < body.Originals.Length; slot++)
                if (!body.Originals[slot] || !(body.SourceNull && slot == 0 && ReferenceEquals(body.Shaders[slot], null)) && !body.Shaders[slot] || body.Originals[slot].shader != body.Shaders[slot]
                    || body.Originals[slot].enableInstancing != body.Instancing[slot])
                    throw new NotSupportedException("Nonparticipating native body/trail source Material or Shader changed; replacement state is preserved.");
            if (body.SourceNull)
            {
                body.CurrentBodyStreams.Clear(); body.CurrentTrailStreams.Clear();
                body.Renderer.GetActiveVertexStreams(body.CurrentBodyStreams); body.Renderer.GetActiveTrailVertexStreams(body.CurrentTrailStreams);
                if (body.Renderer.enableGPUInstancing != body.GpuInstancing || body.Renderer.alignment != body.Alignment
                    || body.Particle.trails.mode != body.TrailMode || body.Particle.trails.generateLightingData != body.TrailLighting
                    || !body.CurrentBodyStreams.SequenceEqual(body.BodyStreams) || !body.CurrentTrailStreams.SequenceEqual(body.TrailStreams))
                    throw new NotSupportedException("A nonparticipating source-null body0 changed its original GPU, alignment, trail module or stream recipe.");
            }
            for (int index = 0; index < body.Ancestors.Length; index++)
                if (!body.Ancestors[index] || body.Ancestors[index].gameObject.activeSelf != body.Activity[index]
                    || (index + 1 < body.Ancestors.Length && body.Ancestors[index].parent != body.Ancestors[index + 1]))
                    throw new NotSupportedException("Nonparticipating native body0 changed its original ancestry or activation.");
        }

        private NotSupportedException BodyOwnerMismatch(BodyOwner body, int predicate, Material currentBody,
            Material currentTrail, Shader currentTrailShader, bool currentTrailInstancing)
        {
            // Keep only scalar observations captured before cleanup. Later predicates
            // remain unobserved when the original short-circuit guard did not reach them.
            var snapshot = new Dictionary<string, object>
            {
                ["Predicate"] = new[] { "completeSlots", "bodyGetter", "trailGetter", "expectedTrailShaderMissing",
                    "expectedTrailMaterialMissing", "expectedTrailShader", "expectedTrailInstancing" }[predicate],
                ["RendererId"] = NativeObjectId(body.Renderer), ["RootId"] = NativeObjectId(root),
                ["RegistrationHandoffConsumed"] = consumed,
                ["OwnedTrailExpected"] = !ReferenceEquals(body.ExpectedSlots, body.Originals),
                ["OriginalSlotIds"] = body.Originals.Select(NativeObjectId).ToArray(),
                ["OriginalShaderIds"] = body.Shaders.Select(NativeObjectId).ToArray(),
                ["OriginalInstancing"] = (bool[])body.Instancing.Clone(),
                ["CurrentSlotIds"] = body.CurrentSlots.Select(NativeObjectId).ToArray(),
                ["ExpectedSlotIds"] = body.ExpectedSlots.Select(NativeObjectId).ToArray(),
                ["ExpectedTrailShaderId"] = NativeObjectId(body.ExpectedTrailShader),
                ["ExpectedTrailInstancing"] = body.ExpectedTrailInstancing,
                ["BodyGetterObserved"] = predicate >= 1,
                ["CurrentBodyGetterId"] = predicate >= 1 ? (object)NativeObjectId(currentBody) : null,
                ["TrailGetterObserved"] = predicate >= 2,
                ["CurrentTrailGetterId"] = predicate >= 2 ? (object)NativeObjectId(currentTrail) : null,
                ["TrailShaderObserved"] = predicate >= 5,
                ["CurrentExpectedTrailShaderId"] = predicate >= 5 ? (object)NativeObjectId(currentTrailShader) : null,
                ["TrailInstancingObserved"] = predicate >= 6,
                ["CurrentExpectedTrailInstancing"] = predicate >= 6 ? (object)currentTrailInstancing : null
            };
            bodyOwnerFailure = bodyOwnerFailure ?? snapshot;
            var error = new NotSupportedException("Nonparticipating native body0 changed its root, enabled state, complete slots, None mode or enabled trail owner; re-register before drawing.");
            error.Data[nameof(PreviewNonParticipatingShaderInputs) + ".BodyOwnerFailure"] = snapshot;
            return error;
        }

        private static int NativeObjectId(UnityEngine.Object value) => value ? value.GetInstanceID() : 0;
        private void SuppressFailedConsumer(Renderer renderer)
        {
            if (!renderer) return;
            if (!failedConsumers.TryGetValue(renderer, out var suppression))
            {
                suppression = new Suppression { Renderer = renderer, Original = renderer.forceRenderingOff, Owns = !renderer.forceRenderingOff };
                failedConsumers.Add(renderer, suppression);
            }
            else if (!renderer.forceRenderingOff) suppression.Owns = false;
            // A changed clone consumer cannot submit the unqualified body Shader before native Cull.
            renderer.forceRenderingOff = true;
        }
        private void ValidateClosure(bool suppressFailures)
        {
            if (!root || !root.activeInHierarchy || !ReferenceEquals(rootParent, null) && !rootParent || root.transform.parent != rootParent)
                throw new NotSupportedException("Nonparticipating body inputs changed their original active root.");
            currentCanvases.Clear(); root.GetComponentsInChildren(true, currentCanvases);
            bool canvasScopeChanged = currentCanvases.Count != orphanCanvases.Count || currentCanvases.Any(canvas => !orphanCanvases.ContainsKey(canvas));
            if (canvasScopeChanged)
            {
                if (suppressFailures)
                    foreach (var canvas in currentCanvases.Where(canvas => !orphanCanvases.ContainsKey(canvas)))
                        if (canvas.GetComponentInParent<UnityEngine.Canvas>(true)) SuppressFailedCanvas(canvas);
            }
            currentRenderers.Clear(); root.GetComponentsInChildren(true, currentRenderers); bool escaped = false;
            foreach (var renderer in currentRenderers)
            {
                currentMaterials.Clear(); renderer.GetSharedMaterials(currentMaterials);
                for (int slot = 0; slot < currentMaterials.Count; slot++)
                {
                    var material = currentMaterials[slot];
                    if (!material || !sourceNullMaterials.ContainsKey(material) && (!material.shader || !identities.ContainsKey(material.shader))) continue;
                    if (slot == 0 && bodyOwners.TryGetValue(renderer, out var owner) && owner.Originals[0] == material && owner.Shaders[0] == material.shader) continue;
                    escaped = true; if (suppressFailures) SuppressFailedConsumer(renderer);
                }
            }
            if (canvasScopeChanged) throw new NotSupportedException("Nonparticipating body ownership changed its exact orphan CanvasRenderer set; re-register the complete clone.");
            if (escaped) throw new NotSupportedException("A source-deferred Shader gained a native consumer outside its exact closed body0 owners.");
        }
        internal void ValidateBodies()
        {
            NotSupportedException first = failure == null ? null : new NotSupportedException(failure);
            try { ValidateClosure(true); } catch (NotSupportedException error) { first = first ?? error; }
            foreach (var canvas in orphanCanvases.Values)
                try { ValidateOrphanCanvas(canvas); }
                catch (NotSupportedException error)
                {
                    if (canvas.LastAncestorCanvasId != 0) SuppressFailedCanvas(canvas.Renderer);
                    first = first ?? error;
                }
            foreach (var sprite in sourceNullSprites.Values)
                try { sprite.Validate(); }
                catch (NotSupportedException error)
                {
                    if (sprite.Renderer)
                        foreach (var renderer in sprite.Renderer.GetComponents<Renderer>()) SuppressFailedConsumer(renderer);
                    first = first ?? error;
                }
            foreach (var body in bodies)
                try { ValidateBody(body); }
                catch (NotSupportedException error) { SuppressFailedConsumer(body.Renderer); first = first ?? error; }
            foreach (var suppression in failedConsumers.Values)
                if (suppression.Renderer && !suppression.Renderer.forceRenderingOff)
                { suppression.Owns = false; suppression.Renderer.forceRenderingOff = true; }
            foreach (var suppression in failedCanvases.Values)
                if (suppression.Renderer && !suppression.Renderer.cull)
                { suppression.Owns = false; suppression.Renderer.cull = true; }
            if (first != null) { failure = failure ?? first.Message; throw first; }
        }
        internal void RequireRegistration(PreviewMonoShaderRegistration registration)
        {
            if (consumed || registration == null) throw new NotSupportedException("Nonparticipating body inputs need one complete existing native trail registration.");
            foreach (var body in bodies)
            {
                var trail = registration.RequireNonParticipatingBody(root, body.Renderer, body.Particle, body.Originals, body.Shaders[0]);
                body.ExpectedSlots = new[] { body.Originals[0], trail };
                body.ExpectedTrailShader = trail.shader; body.ExpectedTrailInstancing = trail.enableInstancing;
            }
            foreach (var sprite in sourceNullSprites.Values)
                if (!registration.OwnsSourceNullSprite(root, sprite.Renderer))
                    throw new NotSupportedException("A source-null Sprite owner did not retain its exact no-draw registration.");
            consumed = true; ValidateBodies();
        }
        internal void Retire()
        {
            foreach (var suppression in failedConsumers.Values)
                if (suppression.Owns && suppression.Renderer && suppression.Renderer.forceRenderingOff)
                    suppression.Renderer.forceRenderingOff = suppression.Original;
            failedConsumers.Clear();
            foreach (var suppression in failedCanvases.Values)
                if (suppression.Owns && suppression.Renderer && suppression.Renderer.cull)
                    suppression.Renderer.cull = suppression.Original;
            failedCanvases.Clear();
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SourceOwners"] = identities.Select(pair => new { ShaderId = pair.Key ? pair.Key.GetInstanceID() : 0, pair.Value.SerializedFile, pair.Value.ShaderPathId }).ToArray(),
            ["SourceNullMaterials"] = sourceNullMaterials.Select(pair => new { MaterialId = pair.Key ? pair.Key.GetInstanceID() : 0,
                pair.Value.SerializedFile, pair.Value.MaterialPathId, SerializedShaderFileId = 0, SerializedShaderPathId = 0 }).ToArray(),
            ["DormantParticleBodies"] = bodies.Select(body => new { body.SourceNull, RendererId = body.Renderer ? body.Renderer.GetInstanceID() : 0,
                BodyMaterialId = body.Originals[0] ? body.Originals[0].GetInstanceID() : 0, SourceShaderId = body.Shaders[0] ? body.Shaders[0].GetInstanceID() : 0 }).ToArray(),
            ["OrphanCanvasRenderers"] = orphanCanvases.Values.Select(owner => new { CanvasRendererId = owner.Renderer ? owner.Renderer.GetInstanceID() : 0,
                OriginalAncestorIds = owner.Ancestors.Select(ancestor => ancestor ? ancestor.GetInstanceID() : 0).ToArray(),
                owner.AncestorCanvasIdAtCapture, IncludesInactiveParents = true, owner.AncestorChecks, owner.LastAncestorCanvasId }).ToArray(),
            ["SourceNullSprites"] = sourceNullSprites.Values.Select(sprite => sprite.Diagnostics()).ToArray(),
            ["BodyOwnerFailure"] = bodyOwnerFailure,
            ["InputsOrDrawsSupplied"] = false, ["Error"] = failure,
            ["Policy"] = "Exact source/current native consumer closure only. Original None-mode body0 Material and Shader remain untouched; existing qualified native trail registration owns slot1 and teardown. Activity, enabled state, source owners, slots, mode, trail state and ancestry drift reject before native Cull. Explicit orphan CanvasRenderers retain exact ancestry and no Canvas on themselves or any parent, including inactive parents; no Material/pop state or geometry is inferred. Changed draw-capable Canvas scope owns reversible cull suppression. No stream, input value or executable capability is supplied."
        };
    }
}
