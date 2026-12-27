using System;
using ShaderConversion.Core;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    internal sealed class PreviewModel
    {
        private const float ComponentIsolationTimeoutSeconds = 10f;
        internal GameObject Root { get; }
        internal IReadOnlyDictionary<Renderer, Renderer> SourceRendererOrigins { get; }
        private readonly Transform[] mounts;
        private readonly Component[] pendingRemoval;
        private readonly bool isolateOwnedDisplayCameras;
        private PreviewNoGeometryParticleActivation[] activationMaterials;
        private PreviewNoGeometryParticleActivation[] pendingCanonicalizations = Array.Empty<PreviewNoGeometryParticleActivation>();
        private readonly Dictionary<ParticleSystemRenderer, PreviewNoGeometryParticleActivationCertificate> noGeometryParticleActivations = new Dictionary<ParticleSystemRenderer, PreviewNoGeometryParticleActivationCertificate>();
        internal IReadOnlyDictionary<ParticleSystemRenderer, PreviewNoGeometryParticleActivationCertificate> NoGeometryParticleActivations => noGeometryParticleActivations;
        internal bool HasPendingNoGeometryCanonicalization => pendingCanonicalizations.Length != 0;

        private PreviewModel(GameObject root, Transform[] mounts, Component[] pendingRemoval = null,
            IReadOnlyDictionary<Renderer, Renderer> sourceRendererOrigins = null, bool isolateOwnedDisplayCameras = false)
        {
            Root = root;
            this.mounts = mounts;
            this.pendingRemoval = pendingRemoval ?? new Component[0];
            SourceRendererOrigins = sourceRendererOrigins;
            this.isolateOwnedDisplayCameras = isolateOwnedDisplayCameras;
            activationMaterials = PreviewNoGeometryParticleActivation.Capture(sourceRendererOrigins);
        }

        internal static PreviewModel Create(GameObject prefab, PreviewRequest request, Transform parent, JObject diagnostics)
        {
            if (request.Kind == PreviewKind.Asset && PreviewKinds.FromPrefabName(prefab.name) != PreviewKind.Asset)
                throw new InvalidDataException("This prefab needs its platform, avatar, or wall previewKind so its scene behavior is isolated before activation.");
            if (request.Kind == PreviewKind.Asset && (parent == null || parent.gameObject.activeInHierarchy))
                throw new InvalidOperationException("Asset preview construction requires an inactive owned parent before cloning.");
            diagnostics["previewKind"] = PreviewKinds.Name(request.Kind);
            var parts = request.SelectPrefabParts(prefab);
            diagnostics["saberPair"] = request.SaberPair;
            diagnostics["sourcePrefabPose"] = PreviewDiagnostics.Pose(prefab.transform);
            diagnostics["prefabMissingScriptCount"] = PreviewDiagnostics.MissingScripts(prefab);
            diagnostics["childMissingScriptCount"] = parts.Sum(part => PreviewDiagnostics.MissingScripts(part.gameObject));
            CaptureSourceParticleMaterials(parts, diagnostics, "source-before-diagnostics");
            diagnostics["sourceRenderers"] = new JArray(parts.SelectMany(part => PreviewDiagnostics.Renderers(part.gameObject)));
            CaptureSourceParticleMaterials(parts, diagnostics, "source-after-renderer-diagnostics");
            if (request.Kind != PreviewKind.Asset)
            {
                if (parent == null || parent.gameObject.activeInHierarchy)
                    throw new InvalidOperationException("Static preview construction requires an inactive owned parent. No source objects were instantiated.");
                return request.Kind == PreviewKind.Wall ? CreateWall(prefab, request, parent, diagnostics)
                    : CreateStaticHierarchy(prefab, parent, diagnostics);
            }
            if (!request.SaberPair)
            {
                diagnostics["sourceChildPose"] = PreviewDiagnostics.Pose(parts[0]);
                CaptureSourceParticleMaterials(parts, diagnostics, "source-before-instantiate");
                var clone = Clone(parts[0], parent);
                var origins = new Dictionary<Renderer, Renderer>(); RecordRendererOrigins(parts[0], clone.transform, origins, diagnostics);
                return new PreviewModel(clone, null, sourceRendererOrigins: origins, isolateOwnedDisplayCameras: true);
            }

            diagnostics["sourceSaberParts"] = new JArray(parts.Select(part => new JObject
            {
                ["name"] = part.name, ["pose"] = PreviewDiagnostics.Pose(part),
                ["renderers"] = PreviewDiagnostics.Renderers(part.gameObject)
            }));
            CaptureSourceParticleMaterials(parts, diagnostics, "source-after-saber-diagnostics");
            var root = new GameObject("Saber pair");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = Vector3.back * 0.5f;
            var mounts = new Transform[parts.Length];
            var rendererOrigins = new Dictionary<Renderer, Renderer>();
            for (var index = 0; index < parts.Length; index++)
            {
                var mount = new GameObject(parts[index].name + " preview mount").transform;
                mount.SetParent(root.transform, false);
                // Position the two grips independently before activation, so world-space particles start at the final pose.
                mount.localPosition = -parts[index].localPosition + Vector3.right * (index == 0 ? -0.2f : 0.2f);
                CaptureSourceParticleMaterials(new[] { parts[index] }, diagnostics, "source-before-instantiate");
                var instance = Clone(parts[index], mount);
                RecordRendererOrigins(parts[index], instance.transform, rendererOrigins, diagnostics);
                instance.transform.localScale = Vector3.one;
                mounts[index] = mount;
            }
            diagnostics["saberPlacement"] = "Separate LeftSaber and RightSaber roots at unit local scale, with grips 0.4 meters apart. Preview mounts cancel editor positions. Descendant transforms and materials are unchanged. Container siblings are not spawned; no bounds-based scaling or centering is applied.";
            return new PreviewModel(root, mounts, sourceRendererOrigins: rendererOrigins, isolateOwnedDisplayCameras: true);
        }

        private static void RecordRendererOrigins(Transform source, Transform clone, Dictionary<Renderer, Renderer> origins, JObject diagnostics)
        {
            // Capture component/slot identity while the clone is still inactive, before native animation can assign another stored Material.
            var candidates = new HashSet<Renderer>(source.GetComponentsInChildren<Renderer>(true));
            if (candidates.Count != 0) RecordRendererOrigins(source, clone, origins, candidates, diagnostics);
        }

        private static void RecordRendererOrigins(Transform source, Transform clone, Dictionary<Renderer, Renderer> origins,
            ISet<Renderer> candidates, JObject diagnostics)
        {
            var original = source.GetComponents<Renderer>(); var copied = clone.GetComponents<Renderer>();
            if (original.Length != copied.Length || source.childCount != clone.childCount)
                throw new InvalidDataException("Original/clone component or child order differs while recording renderer provenance.");
            for (int index = 0; index < original.Length; index++)
            {
                if (!candidates.Contains(original[index])) continue;
                var originalMaterials = original[index].sharedMaterials;
                var copiedMaterials = copied[index].sharedMaterials;
                if (original[index] is ParticleSystemRenderer sourceParticle && IsNoGeometryParticle(sourceParticle))
                    PreviewDiagnostics.CaptureNoGeometryParticleMaterials(diagnostics, "inactive-provenance", sourceParticle,
                        copied[index] as ParticleSystemRenderer, originalMaterials, copiedMaterials);
                if (original[index].GetType() != copied[index].GetType()
                    || !originalMaterials.SequenceEqual(copiedMaterials)
                    || original[index].enabled != copied[index].enabled || source.gameObject.activeSelf != clone.gameObject.activeSelf)
                    throw new InvalidDataException("Original/clone renderer or Material identity differs at instantiation.");
                origins.Add(copied[index], original[index]);
            }
            for (int index = 0; index < source.childCount; index++)
                RecordRendererOrigins(source.GetChild(index), clone.GetChild(index), origins, candidates, diagnostics);
        }

        private static bool IsNoGeometryParticle(ParticleSystemRenderer renderer)
        {
            var system = renderer.GetComponent<ParticleSystem>();
            return renderer.renderMode == ParticleSystemRenderMode.None && system && !system.trails.enabled;
        }

        private static void CaptureSourceParticleMaterials(IEnumerable<Transform> sources, JObject diagnostics, string stage)
        {
            foreach (var particle in sources.SelectMany(source => source.GetComponentsInChildren<ParticleSystemRenderer>(true)).Where(IsNoGeometryParticle))
                PreviewDiagnostics.CaptureNoGeometryParticleMaterials(diagnostics, stage, particle);
        }

        internal void CaptureNoGeometryParticleMaterials(JObject diagnostics, string stage)
        {
            if (SourceRendererOrigins == null) return;
            foreach (var pair in SourceRendererOrigins)
                if (pair.Value is ParticleSystemRenderer source && IsNoGeometryParticle(source) && pair.Key is ParticleSystemRenderer clone)
                    PreviewDiagnostics.CaptureNoGeometryParticleMaterials(diagnostics, stage, source, clone);
        }

        internal void ActivateOwnedClone(GameObject activationRoot, JObject diagnostics, bool deferNoGeometryCanonicalization = false)
        {
            var owners = activationMaterials ?? Array.Empty<PreviewNoGeometryParticleActivation>();
            activationMaterials = null;
            DiscardPendingNoGeometryCanonicalization();
            var pending = new List<PreviewNoGeometryParticleActivation>();
            bool ownedInactiveRoot = activationRoot && Root && !activationRoot.activeSelf && !activationRoot.activeInHierarchy
                && Root.transform.IsChildOf(activationRoot.transform)
                && (!activationRoot.transform.parent || activationRoot.transform.parent.gameObject.activeInHierarchy);
            if (!ownedInactiveRoot)
                throw new InvalidOperationException("Owned preview activation requires its clone beneath an inactive owned root whose parent chain is active.");
            if (isolateOwnedDisplayCameras) PrepareOwnedDisplayCameras(activationRoot, diagnostics);
            var prepared = owners.Where(owner => owner.TryPrepare(activationRoot)).ToArray();
            CaptureNoGeometryParticleMaterials(diagnostics, "before-native-activation");
            int frame = Time.frameCount;
            activationRoot.SetActive(true);
            CaptureNoGeometryParticleMaterials(diagnostics, "after-native-activation");
            if (Time.frameCount == frame)
            {
                foreach (var owner in prepared)
                {
                    var certificate = owner.TryCertify(activationRoot, Root, frame);
                    if (certificate != null) noGeometryParticleActivations.Add(certificate.Renderer, certificate);
                    else if (deferNoGeometryCanonicalization && owner.TryDeferCanonicalization(activationRoot, frame)) pending.Add(owner);
                }
            }
            pendingCanonicalizations = pending.ToArray();
            foreach (var owner in owners) owner.RecordDiscovery(diagnostics);
            diagnostics["noGeometryParticleActivationCertificates"] = new JArray(noGeometryParticleActivations.Values.Select(certificate => certificate.Diagnostics()));
            CaptureNoGeometryParticleMaterials(diagnostics, "after-native-activation-provenance");
        }

        private void PrepareOwnedDisplayCameras(GameObject activationRoot, JObject diagnostics)
        {
            var cameras = Root.GetComponentsInChildren<Camera>(true);
            var records = new JArray();
            var suppress = new List<(Camera camera, JObject record)>();
            var renderTextureProducers = new List<Camera>();
            foreach (var camera in cameras)
            {
                bool authoredActive = camera.enabled && IsAuthoredActive(camera.transform, activationRoot.transform);
                var targetTexture = camera.targetTexture;
                var record = new JObject
                {
                    ["path"] = PreviewDiagnostics.Path(camera.transform),
                    ["instanceId"] = camera.GetInstanceID(),
                    ["originalEnabled"] = camera.enabled,
                    ["cullingMask"] = camera.cullingMask,
                    ["targetTexture"] = targetTexture == null ? null : new JObject
                    {
                        ["instanceId"] = targetTexture.GetInstanceID(), ["name"] = targetTexture.name,
                        ["width"] = targetTexture.width, ["height"] = targetTexture.height,
                        ["format"] = targetTexture.format.ToString()
                    },
                    ["wouldBecomeActive"] = authoredActive,
                    ["suppressedBeforeActivation"] = false
                };
                records.Add(record);
                if (!authoredActive) continue;
                if (targetTexture != null)
                {
                    renderTextureProducers.Add(camera);
                    continue;
                }
                suppress.Add((camera, record));
            }
            diagnostics["ownedCloneCameras"] = records;
            if (renderTextureProducers.Count != 0)
            {
                var producers = string.Join("; ", renderTextureProducers.Select(camera => "'" + PreviewDiagnostics.Path(camera.transform)
                    + "' -> RenderTexture '" + camera.targetTexture.name + "'"));
                throw new InvalidDataException("Active source camera render-texture producer(s) are unqualified: " + producers
                    + ". Preview activation is blocked.");
            }
            foreach (var item in suppress)
            {
                item.camera.enabled = false;
                item.record["suppressedBeforeActivation"] = true;
            }
        }

        private bool IsAuthoredActive(Transform cameraTransform, Transform activationRoot)
        {
            for (var current = cameraTransform; current != null; current = current.parent)
            {
                if (current == activationRoot) return true;
                if (!current.gameObject.activeSelf) return false;
            }
            throw new InvalidDataException("A camera is outside the owned preview activation hierarchy.");
        }

        // Only the gallery's existing settle can consume these witnesses, before any Material handoff.
        internal void CompleteNoGeometryParticleSettle(GameObject activationRoot, JObject diagnostics)
        {
            var pending = pendingCanonicalizations;
            pendingCanonicalizations = Array.Empty<PreviewNoGeometryParticleActivation>();
            if (pending.Length == 0) return;
            try
            {
                foreach (var owner in pending)
                {
                    var certificate = owner.TryCertifyAfterSettle(activationRoot, Root);
                    if (certificate != null) noGeometryParticleActivations.Add(certificate.Renderer, certificate);
                    owner.RecordDiscovery(diagnostics);
                }
                diagnostics["noGeometryParticleActivationCertificates"] = new JArray(noGeometryParticleActivations.Values.Select(certificate => certificate.Diagnostics()));
            }
            finally { foreach (var owner in pending) owner.DiscardPendingCanonicalization(); }
        }

        internal void DiscardPendingNoGeometryCanonicalization()
        {
            activationMaterials = null;
            foreach (var owner in pendingCanonicalizations) owner.DiscardPendingCanonicalization();
            pendingCanonicalizations = Array.Empty<PreviewNoGeometryParticleActivation>();
        }

        private static PreviewModel CreateStaticHierarchy(GameObject prefab, Transform parent, JObject diagnostics)
        {
            // Supplying the inactive parent to Instantiate prevents Awake/OnEnable.
            // Disabling a MonoBehaviour alone would NOT prevent its Awake at activation.
            var clone = Clone(prefab.transform, parent);
            var rendererOrigins = new Dictionary<Renderer, Renderer>();
            RecordRendererOrigins(prefab.transform, clone.transform, rendererOrigins, diagnostics);
            var scripts = clone.GetComponentsInChildren<MonoBehaviour>(true).Where(script => script != null).ToArray();
            var removed = new JArray();
            foreach (var script in scripts)
            {
                removed.Add(new JObject { ["path"] = PreviewDiagnostics.Path(script.transform), ["type"] = script.GetType().FullName });
                Object.Destroy(script);
            }
            var disabled = new JArray();
            foreach (var behaviour in clone.GetComponentsInChildren<Behaviour>(true).Where(behaviour => behaviour != null && !(behaviour is MonoBehaviour)))
            {
                disabled.Add(new JObject { ["path"] = PreviewDiagnostics.Path(behaviour.transform), ["type"] = behaviour.GetType().FullName,
                    ["wasEnabled"] = behaviour.enabled });
                behaviour.enabled = false;
            }
            var particles = clone.GetComponentsInChildren<ParticleSystem>(true);
            var preservedParticles = new JArray();
            foreach (var particle in particles)
            {
                if (PreviewCherryParticleProbe.PreserveEmitter(particle, diagnostics))
                {
                    preservedParticles.Add(new JObject { ["path"] = PreviewDiagnostics.Path(particle.transform),
                        ["playOnAwake"] = particle.main.playOnAwake, ["stopAction"] = particle.main.stopAction.ToString(),
                        ["scope"] = "Temporary exact-source FPFC native mesh-particle delivery probe; authored simulation retained" });
                    continue;
                }
                var main = particle.main;
                main.playOnAwake = false;
                // Authored stop actions can destroy the clone or invoke a script
                // callback while deferred script removal is still pending.
                main.stopAction = ParticleSystemStopAction.None;
                particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            var cloths = clone.GetComponentsInChildren<Cloth>(true);
            foreach (var cloth in cloths) cloth.enabled = false;
            diagnostics["staticIsolation"] = new JObject
            {
                ["removedScripts"] = removed, ["removedScriptCount"] = scripts.Length,
                ["disabledNativeBehaviours"] = disabled, ["disabledNativeBehaviourCount"] = disabled.Count,
                ["stoppedParticleSystemCount"] = particles.Length - preservedParticles.Count, ["removalComplete"] = false,
                ["fpfcNativeMeshParticleProbeEmitters"] = preservedParticles,
                ["disabledClothCount"] = cloths.Length,
                ["limitations"] = preservedParticles.Count == 0
                    ? "Authored static hierarchy only. No tracking, IK, animation, audio, lights, cameras, reflection probes, platform events, cloth simulation or particle playback. Source assets are unchanged. This is not an arbitrary-code sandbox."
                    : "Temporary exact-source FPFC probe retains the listed native mesh-particle emitters and authored playback. Other static isolation remains in place. Source assets are unchanged. Native geometry delivery is unverified."
            };
            return new PreviewModel(clone, null, scripts, rendererOrigins);
        }

        private static PreviewModel CreateWall(GameObject prefab, PreviewRequest request, Transform parent, JObject diagnostics)
        {
            var resolvedPath = diagnostics["wallRendererPath"] as JArray;
            var material = PreviewWallMaterial.Select(prefab, resolvedPath == null ? request.WallRendererPath
                : resolvedPath.Select(index => (int)index).ToArray(), diagnostics);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            // CreatePrimitive has no inactive/parent overload. It adds only built-in
            // components; deactivate it immediately, with no yield or frame exposure.
            cube.SetActive(false);
            try
            {
                cube.transform.SetParent(parent, false);
                cube.name = "Wall material cube";
                cube.GetComponent<Renderer>().sharedMaterial = material;
                var collider = cube.GetComponent<Collider>();
                if (collider != null) { collider.enabled = false; Object.Destroy(collider); }
                diagnostics["wallCube"] = new JObject { ["primitive"] = "Unity Cube", ["originalSharedMaterialAssigned"] = true,
                    ["materialInstanceId"] = material.GetInstanceID(), ["sourceHolderSpawned"] = false, ["colliderRemoved"] = false };
                cube.SetActive(true); // The owned ancestor is still inactive.
                return new PreviewModel(cube, null, collider == null ? null : new Component[] { collider });
            }
            catch { Object.Destroy(cube); throw; }
        }

        internal IEnumerator WaitForPreparation(JObject diagnostics)
        {
            if ((diagnostics["staticIsolation"] != null || diagnostics["wallCube"] != null) && Root != null && Root.activeInHierarchy)
                throw new InvalidOperationException("Static preview activated before its preparation completed.");
            var deadline = Time.realtimeSinceStartup + ComponentIsolationTimeoutSeconds;
            while (pendingRemoval.Any(component => component != null))
            {
                if (Root == null) throw new OperationCanceledException("The inactive preview was removed during component isolation.");
                if (Root.activeInHierarchy) throw new InvalidOperationException("Preview activated before component isolation completed.");
                if (Time.realtimeSinceStartup >= deadline)
                    throw new TimeoutException("Unity did not remove the preview components within 10 seconds. The preview remains inactive; retry after the scene resumes.");
                yield return null;
            }
            if (diagnostics["staticIsolation"] is JObject isolation) isolation["removalComplete"] = true;
            if (diagnostics["wallCube"] is JObject wall) wall["colliderRemoved"] = true;
        }

        internal void CaptureSaberParts(JObject diagnostics)
        {
            if (mounts == null) return;
            diagnostics["saberPreviewParts"] = new JArray(mounts.Select(mount => new JObject
            {
                ["name"] = mount.GetChild(0).name, ["mountPose"] = PreviewDiagnostics.Pose(mount),
                ["rootPose"] = PreviewDiagnostics.Pose(mount.GetChild(0))
            }));
        }

        private static GameObject Clone(Transform source, Transform parent)
        {
            using var measurement = ConversionMeasurements.BeginSpan("native.instantiate");

            var instance = Object.Instantiate(source.gameObject, parent, false);
            instance.transform.localPosition = source.localPosition;
            instance.transform.localRotation = source.localRotation;
            instance.transform.localScale = source.localScale;
            return instance;
        }
    }
}
