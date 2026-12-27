using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ShaderConversion.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    internal sealed class PreviewPreparedGraphRuntime : IDisposable
    {
        internal const uint RenderingLayerBit = 0x20000000;
        private readonly GameNativeShaderResources resources = new GameNativeShaderResources();
        private readonly LegacyShaderRuntimeHost host;
        private readonly LegacyShaderRuntimeHost.Client client;
        private LegacyShaderRuntimeHost.PreparedCameraSet cameras;
        private readonly List<PreviewPreparedGraphRegistration> roots = new List<PreviewPreparedGraphRegistration>();
        private readonly Dictionary<Camera, LegacyShaderRuntimeHost.PreparedCameraSetAttachment> views = new Dictionary<Camera, LegacyShaderRuntimeHost.PreparedCameraSetAttachment>();
        private readonly Dictionary<Camera, CameraAdmissionFailure> cameraErrors = new Dictionary<Camera, CameraAdmissionFailure>();
        private readonly List<Camera> remove = new List<Camera>();
        private Camera[] observed = Array.Empty<Camera>();
        private int cameraFrame = -1;
        private bool closing, released;

        private readonly struct CameraAdmissionFailure
        {
            internal readonly string Error;
            private readonly ScriptableRenderer renderer;
            private readonly bool eligible, forcedDepthPriming;
            internal CameraAdmissionFailure(Camera camera, string error)
            {
                Error = error;
                var settings = camera.GetComponent<UniversalAdditionalCameraData>();
                eligible = settings && settings.renderType == CameraRenderType.Base && !settings.allowXRRendering
                    && !camera.allowDynamicResolution && camera.rect == new Rect(0, 0, 1, 1);
                renderer = eligible ? settings.scriptableRenderer : null;
                forcedDepthPriming = renderer is UniversalRenderer universal && universal.depthPrimingMode == DepthPrimingMode.Forced;
            }
            internal bool Matches(Camera camera)
            {
                var current = new CameraAdmissionFailure(camera, null);
                return eligible == current.eligible && ReferenceEquals(renderer, current.renderer)
                    && forcedDepthPriming == current.forcedDepthPriming;
            }
        }

        internal PreviewPreparedGraphRuntime()
        {
            host = new LegacyShaderRuntimeHost(RenderingLayerBit, resources);
            client = host.CreateClient("AssetBundlePreview prepared graphs");
        }
        internal bool IsReleased => released;
        internal bool HasBorrowedRootDrain => roots.Any(root => root.IsRetiring && !root.IsReleased);
        internal void Prepare(Camera camera)
        {
            if (closing) throw new ObjectDisposedException(nameof(PreviewPreparedGraphRuntime));
            if (cameras != null && cameras.PrimaryCamera != camera)
                throw new InvalidOperationException("Retire the prepared preview cameras before changing their primary camera.");
            if (cameras == null) cameras = client.CreatePreparedCameraSet(camera);
        }
        internal PreviewPreparedGraphRegistration Register(GameObject root, LoadedCurrentUrpForwardBundle bundle,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> copies, PreviewLoadedBundle loaded)
        {
            var owner = roots.SingleOrDefault(value => value.Root == root && !value.IsRetiring);
            if (owner == null) { owner = new PreviewPreparedGraphRegistration(root, bundle); roots.Add(owner); }
            try
            {
                SynchronizeCameras(true);
                if (owner.HasPreparedFallback) owner.RegisterPrepared(cameras, client);
                else owner.Initialize(cameras, resources, copies);
                owner.RegisterVertexOffscreen(loaded, cameras.PrimaryCamera, client);
                return owner;
            }
            catch { owner.Dispose(); throw; }
        }
        internal PreviewPreparedGraphRegistration PrepareFallback(GameObject root, LoadedCurrentUrpForwardBundle bundle,
            LoadedUrpMaterialFallbackBundle fallback, IReadOnlyDictionary<Renderer, bool> authored)
        {
            if (roots.Any(value => value.Root == root)) throw new InvalidOperationException("This preview root already has a prepared owner.");
            var owner = new PreviewPreparedGraphRegistration(root, bundle);
            roots.Add(owner);
            try { owner.PrepareFallback(fallback, resources, authored); return owner; }
            catch { owner.Dispose(); throw; }
        }
        private bool Observed(Camera camera)
        {
            if (!camera || !camera.isActiveAndEnabled) return false;
            for (int index = 0; index < CameraCount; index++) if (observed[index] == camera) return true;
            return false;
        }
        private int CameraCount;
        private bool Visible(Camera camera)
        {
            if (!camera) return false;
            int mask = camera.cullingMask;
            foreach (var root in roots)
            {
                if (root.IsRetiring) continue;
                foreach (var renderer in root.Renderers)
                    if (renderer && (mask & (1 << renderer.gameObject.layer)) != 0) return true;
            }
            return false;
        }
        private void SynchronizeCameras(bool force = false)
        {
            if (cameras == null || closing || !force && cameraFrame == Time.frameCount) return;
            cameraFrame = Time.frameCount;
            int count = Camera.allCamerasCount;
            if (observed.Length < count) observed = new Camera[count];
            CameraCount = Camera.GetAllCameras(observed);
            remove.Clear();
            foreach (var pair in views)
                if (!Observed(pair.Key) || !Visible(pair.Key) || pair.Value.RequiresReattachment)
                {
                    pair.Value.Dispose();
                    if (!pair.Value.HasPendingCleanup) remove.Add(pair.Key);
                }
            foreach (var camera in remove) views.Remove(camera);
            remove.Clear();
            foreach (var pair in cameraErrors)
                if (!Observed(pair.Key) || !Visible(pair.Key)
                    || !pair.Value.Matches(pair.Key) && !cameras.IsCameraCleanupPending(pair.Key)) remove.Add(pair.Key);
            foreach (var camera in remove) cameraErrors.Remove(camera);
            for (int index = 0; index < CameraCount; index++)
            {
                var camera = observed[index];
                if (!camera || camera == cameras.PrimaryCamera || !camera.gameObject.scene.IsValid()
                    || !Visible(camera) || views.ContainsKey(camera) || cameraErrors.ContainsKey(camera)) continue;
                if (cameras.IsCameraCleanupPending(camera)) continue;
                try { views.Add(camera, cameras.Attach(camera)); }
                catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
                { cameraErrors[camera] = new CameraAdmissionFailure(camera, error.Message); }
            }
        }
        internal void Pump()
        {
            if (released) return;
            if (!closing) SynchronizeCameras();
            foreach (var root in roots) root.Pump();
            roots.RemoveAll(root => root.IsReleased);
            if (!closing) return;
            cameras?.Dispose(); client.Dispose(); host.Dispose();
            if (roots.Count == 0 && client.IsDisposed && !host.HasPendingCleanup)
            { resources.Dispose(); released = true; }
        }
        internal JObject Capture() => new JObject
        {
            ["cameras"] = cameras == null ? null : JObject.FromObject(cameras.GetDiagnostics()),
            ["cameraErrors"] = new JArray(cameraErrors.Select(pair => new JObject
                { ["camera"] = pair.Key ? pair.Key.GetInstanceID() : 0, ["error"] = pair.Value.Error })),
            ["closing"] = closing, ["released"] = released
        };
        public void Dispose()
        {
            if (closing) return;
            closing = true;
            foreach (var root in roots) root.Dispose();
        }
    }

    internal sealed class PreviewPreparedGraphRegistration : IDisposable
    {
        private readonly GameObject root;
        private readonly LoadedCurrentUrpForwardBundle bundle;
        private readonly List<IDisposable> copies = new List<IDisposable>();
        private readonly List<NativeUrpMaterialMappingReceipt> mappings = new List<NativeUrpMaterialMappingReceipt>();
        private readonly Dictionary<int, string> mappingFailures = new Dictionary<int, string>();
        private PreparedRootCompatibilityBinding binding;
        private JArray sourceGroups = new JArray();
        private LoadedUrpMaterialFallbackBundle fallback;
        private Dictionary<Renderer, bool> authored;
        private PreparedRootCompatibilityRegistration registration;
        private PreviewVertexOffscreenRegistration vertexOffscreen;
        private string vertexOffscreenHold;
        private GameObject planningParent;
        private bool retiring, released, destructionRequested;
        internal readonly Renderer[] Renderers;
        internal GameObject Root => root;
        internal bool HasPreparedFallback => binding != null;
        internal PreviewPreparedGraphRegistration(GameObject root, LoadedCurrentUrpForwardBundle bundle)
        { this.root = root; this.bundle = bundle; Renderers = root.GetComponentsInChildren<Renderer>(true); }
        internal bool IsRetiring => retiring;
        internal bool IsReleased => released;
        internal bool IsReady => !retiring && registration?.IsReady == true && (vertexOffscreen == null || vertexOffscreen.IsReady);
        internal string Error => registration?.Error ?? (registration != null && registration.GroupStates.Count != 0
            && registration.GroupStates.All(group => group.Outcome == PreparedCompatibilityOutcome.Blocked)
                ? "All prepared renderer groups are blocked: " + string.Join("; ", registration.GroupStates.Select(group => group.Reason).Distinct()) : null);
        internal int BoundFrameCount => registration?.BoundFrameCount ?? 0;
        internal int AppliedMaterialCount => registration?.AppliedMaterialCount ?? 0;
        internal int PassRendererCount => registration?.CurrentForwardPassRendererCount ?? 0;
        internal void Initialize(LegacyShaderRuntimeHost.PreparedCameraSet cameras, INativeShaderResources resources,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> colors)
        {
            var materials = new HashSet<Material>(Renderers.SelectMany(renderer => renderer.sharedMaterials));
            if (colors != null)
                foreach (var pair in colors)
                    if (materials.Contains(pair.Key))
                    {
                        var association = bundle.RetainCameraMaterialCopy(pair.Value.Original, pair.Value.Material);
                        if (association != null) copies.Add(association);
                    }
            planningParent = new GameObject("AssetBundlePreview.PreparedSource");
            planningParent.SetActive(false);
            var cache = Object.Instantiate(root, planningParent.transform, false);
            var recipe = bundle.PrepareRootCompatibility(root, resources, ownedInactivePlanningCache: cache);
            CaptureSourceGroups(recipe);
            var binding = recipe.Bind(root, PreparedCompatibilityCohort.PreparedCameraSet);
            var forceOff = Renderers.ToDictionary(renderer => renderer, renderer => renderer.forceRenderingOff);
            registration = cameras.RegisterCompatibility(binding, forceOff, acquired: owner => registration = owner);
        }
        internal void PrepareFallback(LoadedUrpMaterialFallbackBundle fallback, INativeShaderResources resources,
            IReadOnlyDictionary<Renderer, bool> forceOff)
        {
            this.fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
            if (forceOff == null || forceOff.Count != Renderers.Length || Renderers.Any(renderer => !forceOff.ContainsKey(renderer)))
                throw new ArgumentException("Supply the complete authored renderer suppression state.", nameof(forceOff));
            authored = forceOff.ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var renderer in Renderers) renderer.forceRenderingOff = true;
            planningParent = new GameObject("AssetBundlePreview.PreparedFallbackSource");
            planningParent.SetActive(false);
            var source = Object.Instantiate(root, planningParent.transform, false);
            var sourceRenderers = source.GetComponentsInChildren<Renderer>(true);
            if (sourceRenderers.Length != Renderers.Length) throw new InvalidOperationException("The inactive source clone lost renderer membership.");
            for (int index = 0; index < sourceRenderers.Length; index++) sourceRenderers[index].forceRenderingOff = authored[Renderers[index]];
            var cache = Object.Instantiate(source, planningParent.transform, false);
            var recipe = bundle.PrepareRootCompatibility(source, resources, fallback, cache);
            CaptureSourceGroups(recipe);
            var replacements = new Dictionary<Material, NativeUrpMaterialMappingReceipt>();
            foreach (var group in recipe.Groups)
            {
                if (!recipe.RequiresFallback(group, PreparedCompatibilityCohort.PreparedCameraSet)) continue;
                try
                {
                    var targets = new HashSet<Material>(recipe.GetFallbackMaterials(group, PreparedCompatibilityCohort.PreparedCameraSet));
                    foreach (var material in targets)
                        if (!replacements.ContainsKey(material))
                        {
                            var mapping = fallback.CreateMaterial(material, UrpMaterialFallbackTint.CallerOwned);
                            mappings.Add(mapping); replacements.Add(material, mapping);
                        }
                    // Resolve both complete arrays before changing either owner. A failed group retains its original slots.
                    var actual = recipe.ResolveRenderers(root, group);
                    var projected = recipe.ResolveRenderers(cache, group);
                    foreach (var renderer in actual.Concat(projected))
                        renderer.sharedMaterials = renderer.sharedMaterials.Select(material => targets.Contains(material)
                            ? replacements[material].Copy : material).ToArray();
                }
                catch (NotSupportedException failure) { mappingFailures.Add(group.Id, failure.Message); }
            }
            binding = recipe.Bind(root, PreparedCompatibilityCohort.PreparedCameraSet, cache);
        }
        private void CaptureSourceGroups(PreparedRootCompatibilityPlan recipe)
        {
            sourceGroups = new JArray(recipe.Groups.Select(group => new JObject
            {
                ["groupId"] = group.Id, ["dependency"] = group.Dependency,
                ["renderers"] = new JArray(recipe.GetSourceRenderers(group).Select(renderer => renderer.name)),
                ["holds"] = new JArray(group.Holds.Select(hold => new JObject
                { ["cohort"] = hold.Key.ToString(), ["reason"] = hold.Value })),
                ["availableInputStrategies"] = JArray.FromObject(group.AvailableInputStrategies)
            }));
        }
        internal void AssociateColorCopy(Material source, Material copy)
        {
            if (retiring || binding == null || registration != null)
                throw new InvalidOperationException("Associate a prepared color copy at its creation boundary before registration.");
            binding.RetainCallerColorCopy(source, copy);
            var association = fallback.TryGetMapping(source, out _)
                ? fallback.RetainCallerColorCopy(source, copy, UrpMaterialFallbackTint.CallerOwned)
                : bundle.RetainCameraMaterialCopy(source, copy);
            if (association != null) copies.Add(association);
        }
        internal void RegisterPrepared(LegacyShaderRuntimeHost.PreparedCameraSet cameras, LegacyShaderRuntimeHost.Client client)
        {
            binding.PrepareForRegistration();
            if (binding.HasOriginalGroups)
                registration = cameras.RegisterCompatibility(binding, authored, acquired: owner => registration = owner);
            else registration = client.RegisterNativeCompatibility(binding, authored, acquired: owner => registration = owner);
        }
        internal void RegisterVertexOffscreen(PreviewLoadedBundle loaded, Camera display, LegacyShaderRuntimeHost.Client client)
        {
            if (loaded.VertexOffscreen == null) return;
            try { vertexOffscreen = new PreviewVertexOffscreenRegistration(root, loaded, display, client); }
            catch (Exception failure) when (failure is NotSupportedException || failure is InvalidOperationException || failure is ArgumentException)
            { vertexOffscreenHold = failure.Message; }
        }
        internal void Pump()
        {
            if (released) return;
            if (!retiring)
            {
                vertexOffscreen?.SetVisible(root && root.activeInHierarchy);
                registration?.MaintainOwnedSuppression();
                if (registration?.IsDisposed == true) retiring = true;
            }
            if (!retiring) return;
            registration?.Dispose();
            if (vertexOffscreen != null && !vertexOffscreen.PumpRetirement()) return;
            vertexOffscreen = null;
            if (registration != null && (!registration.IsDisposed || registration.HasPendingCleanup)) return;
            if (!destructionRequested)
            {
                foreach (var copy in copies) copy.Dispose();
                copies.Clear();
                foreach (var mapping in mappings) { mapping.Dispose(); if (mapping.Copy) Object.Destroy(mapping.Copy); }
                if (planningParent) Object.Destroy(planningParent);
                destructionRequested = true;
            }
            if (!planningParent && mappings.All(mapping => !mapping.Copy)) released = true;
        }
        internal JObject Capture() => new JObject
        {
            ["ready"] = IsReady, ["error"] = Error, ["boundFrameCount"] = BoundFrameCount,
            ["appliedMaterialCount"] = AppliedMaterialCount, ["legacyPassRendererCount"] = PassRendererCount,
            ["controlledPreviewInputs"] = true, ["preparedGraph"] = true,
            ["vertexOffscreen"] = vertexOffscreen?.Capture() ?? (vertexOffscreenHold == null ? null
                : new JObject { ["status"] = "held", ["reason"] = vertexOffscreenHold }),
            ["groups"] = registration == null ? new JArray() : JArray.FromObject(registration.GroupStates),
            ["sourceGroups"] = sourceGroups.DeepClone(),
            ["mappingFailures"] = new JArray(mappingFailures.Select(pair => new JObject { ["groupId"] = pair.Key, ["reason"] = pair.Value })),
            ["retiring"] = retiring, ["released"] = released
        };
        public void Dispose() { retiring = true; vertexOffscreen?.SetVisible(false); registration?.Dispose(); }
    }
}
