using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using ShaderConversion.Unity;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    // Native activation can collapse a None/disabled-trails renderer to its body slot.
    // Keep the complete inactive source/clone witness; never infer a missing slot value.
    internal sealed class PreviewNoGeometryParticleActivation
    {
        private readonly ParticleSystemRenderer source;
        private readonly ParticleSystemRenderer clone;
        private readonly ParticleSystem cloneSystem;
        private readonly Material[] materials;
        private readonly Shader[] shaders;
        private readonly bool originalBodyInstancing;
        private readonly State sourceState;
        private readonly bool cloneEnabled, cloneAuthoredForceOff;
        private State beforeActivation;
        private GameObject pendingActivationRoot;
        private int pendingActivationFrame = -1;

        internal string DeclineReason { get; private set; }

        private PreviewNoGeometryParticleActivation(ParticleSystemRenderer source, ParticleSystemRenderer clone, Material[] materials)
        {
            this.source = source;
            this.clone = clone;
            this.materials = materials;
            originalBodyInstancing = materials.Length != 0 && materials[0] && materials[0].enableInstancing;
            shaders = new Shader[materials.Length];
            for (int slot = 0; slot < materials.Length; slot++)
            {
                if (ReferenceEquals(materials[slot], null)) continue;
                if (!materials[slot]) { DeclineReason = "inactive-source-Material-destroyed"; return; }
                shaders[slot] = materials[slot].shader;
                if (!ReferenceEquals(shaders[slot], null) && !shaders[slot])
                { DeclineReason = "inactive-source-Shader-destroyed"; return; }
            }
            cloneSystem = clone ? clone.GetComponent<ParticleSystem>() : null;
            if (!clone || !cloneSystem || clone.renderMode != ParticleSystemRenderMode.None || cloneSystem.trails.enabled
                || clone.gameObject.activeInHierarchy || clone.enabled != source.enabled || !MatchesMaterials(clone.sharedMaterials))
            { DeclineReason = "inactive-clone-owner-or-array-unavailable"; return; }
            sourceState = new State(source);
            cloneEnabled = clone.enabled;
            cloneAuthoredForceOff = clone.forceRenderingOff;
            DeclineReason = sourceState.UnavailableReason;
        }

        internal static PreviewNoGeometryParticleActivation[] Capture(IReadOnlyDictionary<Renderer, Renderer> origins)
        {
            if (origins == null) return Array.Empty<PreviewNoGeometryParticleActivation>();
            var result = new List<PreviewNoGeometryParticleActivation>();
            foreach (var pair in origins)
            {
                if (!(pair.Value is ParticleSystemRenderer source) || !source) continue;
                var system = source.GetComponent<ParticleSystem>();
                if (source.renderMode != ParticleSystemRenderMode.None || !system || system.trails.enabled) continue;
                var materials = source.sharedMaterials;
                if (materials.Length <= 1) continue;
                result.Add(new PreviewNoGeometryParticleActivation(source, pair.Key as ParticleSystemRenderer, materials));
            }
            return result.ToArray();
        }

        internal bool TryPrepare(GameObject activationRoot)
        {
            DiscardPendingCanonicalization();
            beforeActivation = null;
            if (!MatchesSource() || !clone || !cloneSystem || clone.GetComponent<ParticleSystem>() != cloneSystem
                || clone.renderMode != ParticleSystemRenderMode.None || cloneSystem.trails.enabled
                || clone.enabled != cloneEnabled || clone.gameObject.activeInHierarchy
                || !clone.transform.IsChildOf(activationRoot.transform) || !MatchesMaterials(clone.sharedMaterials))
            { DeclineReason = DeclineReason ?? "pre-activation-source-clone-witness-unavailable"; return false; }
            var state = new State(clone);
            if (state.UnavailableReason != null) { DeclineReason = state.UnavailableReason; return false; }
            beforeActivation = state;
            DeclineReason = null;
            return true;
        }

        internal PreviewNoGeometryParticleActivationCertificate TryCertify(GameObject activationRoot, GameObject modelRoot, int frame)
        {
            if (Time.frameCount != frame || !clone || beforeActivation == null)
            { DeclineReason = "synchronous-pre-activation-witness-unavailable"; return null; }
            var current = clone.sharedMaterials;
            if (MatchesMaterials(current)) { DeclineReason = "array-unchanged"; return null; }
            if (!MatchesSource() || !beforeActivation.Matches(activationRoot))
            { DeclineReason = "activation-source-clone-state-changed"; return null; }
            if (current.Length != 1 || !Exact(current[0], materials[0]))
            { DeclineReason = "not-the-sole-original-body-slot-transition"; return null; }
            DeclineReason = null;
            return new PreviewNoGeometryParticleActivationCertificate(this, source, clone, activationRoot, modelRoot, frame, materials.Length);
        }

        internal bool TryDeferCanonicalization(GameObject activationRoot, int frame)
        {
            if (Time.frameCount != frame || DeclineReason != "array-unchanged" || beforeActivation == null
                || materials.Length != 2 || !materials[0] || !shaders[0] || !ReferenceEquals(materials[1], null)
                || materials[0].enableInstancing != originalBodyInstancing
                || !MatchesSource() || !beforeActivation.Matches(activationRoot) || !MatchesMaterials(clone.sharedMaterials)) return false;
            pendingActivationRoot = activationRoot; pendingActivationFrame = frame;
            return true;
        }

        internal PreviewNoGeometryParticleActivationCertificate TryCertifyAfterSettle(GameObject activationRoot, GameObject modelRoot)
        {
            var expectedRoot = pendingActivationRoot; int frame = pendingActivationFrame;
            DiscardPendingCanonicalization();
            if (!expectedRoot || activationRoot != expectedRoot || !modelRoot || !modelRoot.transform.IsChildOf(activationRoot.transform)
                || Time.frameCount <= frame || !clone || beforeActivation == null)
            { DeclineReason = "late-activation-witness-unavailable"; return null; }
            var current = clone.sharedMaterials;
            if (MatchesMaterials(current)) { DeclineReason = "array-unchanged"; return null; }
            if (!MatchesSource() || !beforeActivation.Matches(activationRoot) || materials[0].enableInstancing != originalBodyInstancing)
            { DeclineReason = "late-activation-source-clone-state-changed"; return null; }
            if (materials.Length != 2 || !materials[0] || !shaders[0] || !ReferenceEquals(materials[1], null)
                || current.Length != 1 || !Exact(current[0], materials[0]))
            { DeclineReason = "not-the-original-body-and-null-trail-transition"; return null; }
            DeclineReason = null;
            return new PreviewNoGeometryParticleActivationCertificate(this, source, clone, activationRoot, modelRoot,
                frame, materials.Length, Time.frameCount);
        }

        internal void DiscardPendingCanonicalization()
        { pendingActivationRoot = null; pendingActivationFrame = -1; }

        internal void RequireCurrent(GameObject root, GameObject activationRoot, ParticleSystemRenderer original,
            ParticleSystemRenderer current, Material[] sourceSlots, Material[] currentSlots, bool lateCanonicalization = false)
        {
            Require(source == original && clone == current && root && activationRoot && root.transform.IsChildOf(activationRoot.transform)
                && MatchesSource() && MatchesMaterials(sourceSlots) && currentSlots.Length == 1
                && (!lateCanonicalization || materials[0].enableInstancing == originalBodyInstancing)
                && beforeActivation != null && beforeActivation.MatchesCritical(activationRoot, cloneAuthoredForceOff),
                "A native no-geometry activation certificate lost its exact live source, ParticleSystem, root, array or geometry lineage.");
            Require(ReferenceEquals(currentSlots[0], null) || currentSlots[0] && Exact(currentSlots[0].shader, shaders[0]),
                "A certified native no-geometry body slot changed its exact original Shader owner.");
        }

        internal void RecordDiscovery(JObject diagnostics)
        {
            if (DeclineReason == null || DeclineReason == "array-unchanged") return;
            if (!(diagnostics["noGeometryParticleActivationDeclines"] is JArray declines))
                diagnostics["noGeometryParticleActivationDeclines"] = declines = new JArray();
            declines.Add(new JObject { ["sourceRendererId"] = source ? source.GetInstanceID() : 0,
                ["cloneRendererId"] = clone ? clone.GetInstanceID() : 0, ["originalSlotCount"] = materials.Length,
                ["reason"] = DeclineReason, ["authority"] = "Existing activation and strict Compatibility validation remain authoritative; no provenance certificate was issued." });
        }

        private bool MatchesSource()
            => sourceState != null && sourceState.Matches(null) && MatchesMaterials(source.sharedMaterials);

        private bool MatchesMaterials(Material[] current)
        {
            if (current.Length != materials.Length) return false;
            for (int slot = 0; slot < materials.Length; slot++)
                if (!Exact(current[slot], materials[slot])
                    || !ReferenceEquals(materials[slot], null) && !Exact(materials[slot].shader, shaders[slot])) return false;
            return true;
        }

        private static bool Exact(Object current, Object expected)
            => ReferenceEquals(current, null) || ReferenceEquals(expected, null)
                ? ReferenceEquals(current, expected) : current && expected && current == expected;

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }

        private sealed class State
        {
            internal string UnavailableReason { get; }
            private readonly ParticleSystemRenderer renderer;
            private readonly ParticleSystem system;
            private readonly (string Name, object Value)[] settings;
            private readonly Mesh[] meshes;
            private readonly float[] meshWeights;
            private readonly ParticleSystemVertexStream[] streams, trailStreams;
            private readonly Ancestor[] ancestors;

            internal State(ParticleSystemRenderer renderer)
            {
                this.renderer = renderer;
                system = renderer.GetComponent<ParticleSystem>();
                if (!renderer || !system || renderer.renderMode != ParticleSystemRenderMode.None || system.trails.enabled)
                { UnavailableReason = "not-an-unchanged-None-disabled-trails-owner"; return; }
                settings = Settings();
                meshes = new Mesh[renderer.meshCount];
                meshWeights = new float[renderer.meshCount];
                int meshCount = renderer.GetMeshes(meshes); int weightCount = renderer.GetMeshWeightings(meshWeights);
                if (meshCount != meshes.Length || weightCount != meshWeights.Length)
                {
                    UnavailableReason = "incomplete-native-mesh-table: expected " + meshes.Length
                        + " meshes/weights, observed " + meshCount + "/" + weightCount;
                    return;
                }
                var body = new List<ParticleSystemVertexStream>(); var trail = new List<ParticleSystemVertexStream>();
                renderer.GetActiveVertexStreams(body); renderer.GetActiveTrailVertexStreams(trail);
                streams = body.ToArray(); trailStreams = trail.ToArray();
                var nodes = new List<Ancestor>();
                for (var transform = renderer.transform; transform != null; transform = transform.parent) nodes.Add(new Ancestor(transform));
                ancestors = nodes.ToArray();
            }

            internal bool Matches(GameObject activatedRoot)
            {
                if (UnavailableReason != null || !renderer || !system || renderer.GetComponent<ParticleSystem>() != system) return false;
                var current = Settings();
                if (current.Length != settings.Length) return false;
                for (int index = 0; index < settings.Length; index++)
                    if (current[index].Name != settings[index].Name || !SameSetting(current[index].Value, settings[index].Value)) return false;
                var currentMeshes = new Mesh[renderer.meshCount]; var weights = new float[renderer.meshCount];
                if (currentMeshes.Length != meshes.Length || renderer.GetMeshes(currentMeshes) != meshes.Length
                    || !currentMeshes.Zip(meshes, (a, b) => Exact(a, b)).All(equal => equal)
                    || renderer.GetMeshWeightings(weights) != meshWeights.Length || !weights.SequenceEqual(meshWeights)) return false;
                var body = new List<ParticleSystemVertexStream>(); var trail = new List<ParticleSystemVertexStream>();
                renderer.GetActiveVertexStreams(body); renderer.GetActiveTrailVertexStreams(trail);
                if (!body.SequenceEqual(streams) || !trail.SequenceEqual(trailStreams)) return false;
                int rootIndex = activatedRoot ? Array.FindIndex(ancestors, node => node.Transform == activatedRoot.transform) : -1;
                if (activatedRoot && rootIndex < 0) return false;
                for (int index = 0; index < ancestors.Length; index++)
                {
                    bool activeSelf = index == rootIndex || ancestors[index].ActiveSelf;
                    bool activeInHierarchy = rootIndex >= index
                        ? ancestors.Skip(index).All(node => node.Transform == activatedRoot.transform || node.ActiveSelf)
                        : ancestors[index].ActiveInHierarchy;
                    if (!ancestors[index].Matches(activeSelf, activeInHierarchy)) return false;
                }
                return true;
            }

            internal bool MatchesCritical(GameObject activationRoot, bool authoredForceOff)
            {
                if (UnavailableReason != null || !renderer || !system || renderer.GetComponent<ParticleSystem>() != system
                    || renderer.renderMode != ParticleSystemRenderMode.None || system.trails.enabled
                    || renderer.forceRenderingOff != authoredForceOff) return false;
                if (!ancestors.Any(node => node.Transform == activationRoot.transform)) return false;
                return ancestors.All(node => node.MatchesIdentity());
            }

            private (string Name, object Value)[] Settings()
            {
                var main = system.main; var trails = system.trails;
                return new (string, object)[]
                {
                    (nameof(renderer.renderMode), renderer.renderMode),
                    (nameof(renderer.alignment), renderer.alignment),
                    (nameof(renderer.sortMode), renderer.sortMode),
                    (nameof(renderer.enabled), renderer.enabled),
                    (nameof(renderer.forceRenderingOff), renderer.forceRenderingOff),
                    (nameof(renderer.sortingLayerID), renderer.sortingLayerID),
                    (nameof(renderer.sortingOrder), renderer.sortingOrder),
                    (nameof(renderer.rendererPriority), renderer.rendererPriority),
                    (nameof(renderer.renderingLayerMask), renderer.renderingLayerMask),
                    (nameof(renderer.shadowCastingMode), renderer.shadowCastingMode),
                    (nameof(renderer.receiveShadows), renderer.receiveShadows),
                    (nameof(renderer.lightProbeUsage), renderer.lightProbeUsage),
                    (nameof(renderer.reflectionProbeUsage), renderer.reflectionProbeUsage),
                    (nameof(renderer.probeAnchor), renderer.probeAnchor),
                    (nameof(renderer.lightProbeProxyVolumeOverride), renderer.lightProbeProxyVolumeOverride),
                    (nameof(renderer.motionVectorGenerationMode), renderer.motionVectorGenerationMode),
                    (nameof(renderer.allowOcclusionWhenDynamic), renderer.allowOcclusionWhenDynamic),
                    (nameof(renderer.enableGPUInstancing), renderer.enableGPUInstancing),
                    (nameof(renderer.meshDistribution), renderer.meshDistribution),
                    (nameof(renderer.lengthScale), renderer.lengthScale),
                    (nameof(renderer.velocityScale), renderer.velocityScale),
                    (nameof(renderer.cameraVelocityScale), renderer.cameraVelocityScale),
                    (nameof(renderer.normalDirection), renderer.normalDirection),
                    (nameof(renderer.shadowBias), renderer.shadowBias),
                    (nameof(renderer.minParticleSize), renderer.minParticleSize),
                    (nameof(renderer.maxParticleSize), renderer.maxParticleSize),
                    (nameof(renderer.pivot), renderer.pivot),
                    (nameof(renderer.flip), renderer.flip),
                    (nameof(renderer.maskInteraction), renderer.maskInteraction),
                    (nameof(renderer.allowRoll), renderer.allowRoll),
                    (nameof(renderer.freeformStretching), renderer.freeformStretching),
                    (nameof(renderer.rotateWithStretchDirection), renderer.rotateWithStretchDirection),
                    ("main." + nameof(main.simulationSpace), main.simulationSpace),
                    ("main." + nameof(main.customSimulationSpace), main.customSimulationSpace),
                    ("main." + nameof(main.scalingMode), main.scalingMode),
                    ("main." + nameof(main.playOnAwake), main.playOnAwake),
                    ("main." + nameof(main.loop), main.loop),
                    ("main." + nameof(main.duration), main.duration),
                    ("main." + nameof(main.simulationSpeed), main.simulationSpeed),
                    ("main." + nameof(main.useUnscaledTime), main.useUnscaledTime),
                    ("main." + nameof(main.prewarm), main.prewarm),
                    ("main." + nameof(main.stopAction), main.stopAction),
                    ("main." + nameof(main.cullingMode), main.cullingMode),
                    ("main." + nameof(main.maxParticles), main.maxParticles),
                    ("main." + nameof(main.emitterVelocityMode), main.emitterVelocityMode),
                    ("trails." + nameof(trails.enabled), trails.enabled),
                    ("trails." + nameof(trails.mode), trails.mode),
                    ("trails." + nameof(trails.generateLightingData), trails.generateLightingData),
                };
            }

            private static bool SameSetting(object current, object expected)
                => current is Object || expected is Object ? Exact(current as Object, expected as Object) : Equals(current, expected);
        }

        private sealed class Ancestor
        {
            internal readonly Transform Transform;
            internal readonly bool ActiveSelf, ActiveInHierarchy;
            private readonly Transform parent;
            private readonly Vector3 position, scale;
            private readonly Quaternion rotation;
            private readonly int layer;

            internal Ancestor(Transform transform)
            {
                Transform = transform; parent = transform.parent;
                ActiveSelf = transform.gameObject.activeSelf; ActiveInHierarchy = transform.gameObject.activeInHierarchy;
                position = transform.localPosition; rotation = transform.localRotation; scale = transform.localScale;
                layer = transform.gameObject.layer;
            }

            internal bool MatchesIdentity() => Transform && Exact(Transform.parent, parent);

            internal bool Matches(bool activeSelf, bool activeInHierarchy)
                => Transform && Exact(Transform.parent, parent) && Transform.gameObject.activeSelf == activeSelf
                    && Transform.gameObject.activeInHierarchy == activeInHierarchy && Transform.gameObject.layer == layer
                    && Transform.localPosition.Equals(position) && Transform.localRotation.Equals(rotation) && Transform.localScale.Equals(scale);
        }
    }

    internal sealed class PreviewNoGeometryParticleActivationCertificate
    {
        private readonly PreviewNoGeometryParticleActivation witness;
        private readonly ParticleSystemRenderer source, clone;
        private readonly GameObject activationRoot, modelRoot;
        private readonly Transform activationParent;
        private readonly int frame, originalSlotCount, observationFrame;
        private int registrationCount;
        internal ParticleSystemRenderer Renderer => clone;

        internal PreviewNoGeometryParticleActivationCertificate(PreviewNoGeometryParticleActivation witness,
            ParticleSystemRenderer source, ParticleSystemRenderer clone, GameObject activationRoot, GameObject modelRoot,
            int frame, int originalSlotCount, int? observationFrame = null)
        {
            this.witness = witness; this.source = source; this.clone = clone; this.activationRoot = activationRoot;
            this.modelRoot = modelRoot; activationParent = activationRoot.transform.parent;
            this.frame = frame; this.originalSlotCount = originalSlotCount;
            this.observationFrame = observationFrame ?? frame;
        }

        internal void RequireCurrent(GameObject root, ParticleSystemRenderer original, ParticleSystemRenderer current,
            Material[] sourceSlots, Material[] currentSlots)
        {
            if (root != modelRoot || !activationRoot || activationRoot.transform.parent != activationParent)
                throw new InvalidDataException("A native no-geometry activation certificate changed its exact owned preview root.");
            witness.RequireCurrent(root, activationRoot, original, current, sourceSlots, currentSlots, observationFrame != frame);
        }

        internal void RequireRuntimeOwner(PreviewMonoShaderRegistration registration)
        {
            if (registration == null || registration.Error != null)
                throw new NotSupportedException("Certified native activation requires its actual controlled no-geometry runtime owner.");
            var diagnostics = registration.GetDiagnostics();
            if (!diagnostics.TryGetValue("NativeNoGeometryParticleOwners", out var value)
                || !(value is IEnumerable<IReadOnlyDictionary<string, object>> owners))
                throw new NotSupportedException("The runtime does not expose its installed native no-geometry particle owners.");
            var matching = owners.Where(owner => owner.TryGetValue("RendererId", out var id)
                && id is int rendererId && clone && rendererId == clone.GetInstanceID()).ToArray();
            if (matching.Length != 1 || !matching[0].TryGetValue("OriginalMaterialSlotCount", out var slots) || !(slots is int count) || count != 1
                || !matching[0].TryGetValue("BodyMode", out var mode) || !Equals(mode, "None")
                || !matching[0].TryGetValue("TrailsEnabled", out var trails) || !Equals(trails, false)
                || !matching[0].TryGetValue("DrawsSupplied", out var draws) || !Equals(draws, 0)
                || !matching[0].TryGetValue("Failure", out var failure) || failure != null)
                throw new NotSupportedException("Certified native activation did not install exactly its own live one-slot no-geometry runtime owner.");
            registrationCount++;
        }

        internal JObject Diagnostics() => new JObject
        {
            ["sourceRendererId"] = source ? source.GetInstanceID() : 0, ["cloneRendererId"] = clone ? clone.GetInstanceID() : 0,
            ["activationRootId"] = activationRoot ? activationRoot.GetInstanceID() : 0,
            ["modelRootId"] = modelRoot ? modelRoot.GetInstanceID() : 0, ["activationFrame"] = frame,
            ["observationFrame"] = observationFrame,
            ["originalMaterialSlotCount"] = originalSlotCount, ["nativeMaterialSlotCount"] = 1,
            ["runtimeRegistrationCount"] = registrationCount, ["mutationPerformed"] = false,
            ["lineage"] = observationFrame == frame
                ? "Exact complete inactive source/clone array -> synchronous native sole-original-body slot; full source/tail objects retained; opaque blocks and Animator remain native."
                : "Exact complete inactive body/null-trail array -> later native sole-original-body slot during owned settle; source array, simulation and Lights retained without mutation."
        };
    }

}
