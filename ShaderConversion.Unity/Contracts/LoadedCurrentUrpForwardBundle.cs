using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Exact native owners loaded from one prepared current-forward bundle's final bytes.</summary>
    /// <remarks>The caller owns the bundle and all returned native assets. Retain them until every registration and its deferred
    /// cleanup drain. This receipt neither loads assets nor changes ordinary whole-result admission.</remarks>
    public sealed partial class LoadedCurrentUrpForwardBundle : IDisposable
    {
        private readonly int ownerThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private readonly Dictionary<Material, PreparedCurrentUrpForwardMaterial> materialOwners = new Dictionary<Material, PreparedCurrentUrpForwardMaterial>();
        private readonly Dictionary<Material, LoadedRetainedCameraMaterial> retainedOwners = new Dictionary<Material, LoadedRetainedCameraMaterial>();
        private readonly Dictionary<Material, RetainedCameraMaterialAssociation> retainedCopies = new Dictionary<Material, RetainedCameraMaterialAssociation>();
        private readonly Dictionary<Material, LoadedNativeAuthoredCameraMaterial> nativeAuthoredOwners = new Dictionary<Material, LoadedNativeAuthoredCameraMaterial>();
        private readonly Dictionary<Material, NativeAuthoredCameraMaterialAssociation> nativeAuthoredCopies = new Dictionary<Material, NativeAuthoredCameraMaterialAssociation>();
        private readonly Dictionary<Material, LoadedNamedCaptureMaterial> namedCaptureOwners = new Dictionary<Material, LoadedNamedCaptureMaterial>();
        private readonly Dictionary<Material, NamedCaptureMaterialColorAssociation> namedCaptureCopies = new Dictionary<Material, NamedCaptureMaterialColorAssociation>();
        private readonly PreviewNativeVertexInputInheritance captureVertexInputs = new PreviewNativeVertexInputInheritance();
        private readonly Dictionary<(string, long), Object> objects = new Dictionary<(string, long), Object>();
        private readonly Dictionary<ShaderConversionReport, LoadedPreparedMonoCameraShader> monoCameraShaders = new Dictionary<ShaderConversionReport, LoadedPreparedMonoCameraShader>();
        private readonly Shader[] nativeShaderKeys;
        private readonly HashSet<Material> heldSourceMaterials;
        private readonly HashSet<Material> heldGrabPassMaterials;
        /// <summary>Whether this exact held Material needs isolation because its Shader declares a native GrabPass or has an unknown layout.</summary>
        /// <remarks>A negative result does not establish compatibility of the Material or its other passes.</remarks>
        public bool RequiresNativeGrabPassIsolation(Material material)
        { CheckOwnerThread(); return heldGrabPassMaterials != null && heldGrabPassMaterials.Contains(material); }

        internal bool HasHeldSourceMaterials => heldSourceMaterials != null;
        /// <summary>Whether this exact native Material refers to a retained unconverted Shader in the source receipt.</summary>
        public bool IsHeldSourceMaterial(Material material)
        { CheckOwnerThread(); return heldSourceMaterials != null && heldSourceMaterials.Contains(material); }
        /// <summary>The complete preparation receipt retained for the lifetime of these native objects.</summary>
        public PreparedCurrentUrpForwardBundle Prepared { get; }
        /// <summary>Complete source Shader-to-report associations; changed capture carriers retain historical report lineage.
        /// Private camera-role Shaders are separate addressed owners.</summary>
        public IReadOnlyDictionary<Shader, ShaderConversionReport> ShaderReports { get; }
        /// <summary>SHA-256 of the exact final bytes loaded by Unity, separate from the original conversion output.</summary>
        public string NativeLoadSha256 => CaptureLoadPlan?.ConsumerSha256 ?? Prepared.NativeLoadSha256;
        /// <summary>Actual loaded shared archive hash for a graph, or null for a standalone bundle.</summary>
        public string NativeSharedLoadSha256 => CaptureLoadPlan?.SharedSha256 ?? Prepared.GraphContentPlan?.SharedSha256;
        /// <summary>Distinct capture-load receipt, including changed carrier payloads and pass mapping; null for unchanged loading.</summary>
        public OriginalPreparedGraphCaptureLoadPlan CaptureLoadPlan { get; }

        /// <summary>Binds exact catalog getters after the caller loads Prepared.CopyNativeBytes().</summary>
        /// <param name="prepared">The CPU preparation receipt describing the exact final native bytes.</param>
        /// <param name="shaderReports">Complete original catalog Shader/report associations, never a selected subset.</param>
        /// <param name="addressedObjects">Every NativeObjectAddresses entry resolved by its exact AssetAddress and expected class.</param>
        public LoadedCurrentUrpForwardBundle(PreparedCurrentUrpForwardBundle prepared,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, IReadOnlyDictionary<string, Object> addressedObjects)
            : this(prepared, shaderReports, addressedObjects, new Dictionary<string, Texture2D>()) { }

        /// <summary>Binds the ordinary native objects and every separately cataloged original/private particle texture input.</summary>
        public LoadedCurrentUrpForwardBundle(PreparedCurrentUrpForwardBundle prepared,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, IReadOnlyDictionary<string, Object> addressedObjects,
            IReadOnlyDictionary<string, Texture2D> particleTextureObjects)
            : this(prepared, shaderReports, addressedObjects, particleTextureObjects, null) { }

        private LoadedCurrentUrpForwardBundle(PreparedCurrentUrpForwardBundle prepared,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, IReadOnlyDictionary<string, Object> addressedObjects,
            IReadOnlyDictionary<string, Texture2D> particleTextureObjects, OriginalContentLease graphLease,
            OriginalPreparedGraphCaptureLoadPlan captureLoadPlan = null)
        {
            Prepared = prepared ?? throw new ArgumentNullException(nameof(prepared));
            this.graphLease = graphLease;
            CaptureLoadPlan = captureLoadPlan;
            if ((prepared.Source.Graph != null) != (graphLease != null))
                throw new ArgumentException("Bind a prepared dependency graph through its exact live ContentFile lease.", nameof(prepared));
            BindParticleShapeTextureInputs(prepared, particleTextureObjects);
            if (shaderReports == null || addressedObjects == null) throw new ArgumentNullException();
            var map = new Dictionary<Shader, ShaderConversionReport>();
            var reports = new HashSet<ShaderConversionReport>();
            foreach (var pair in shaderReports)
            {
                if (!pair.Key || pair.Value == null || !prepared.Source.NativeReports.Any(report => ReferenceEquals(report, pair.Value))
                    || !reports.Add(pair.Value)) throw new ArgumentException("The complete original native Shader map differs from its prepared conversion.");
                map.Add(pair.Key, pair.Value);
            }
            if (map.Count != prepared.Source.NativeReports.Count) throw new ArgumentException("The complete original Shader catalog is required.");
            ShaderReports = new ReadOnlyDictionary<Shader, ShaderConversionReport>(map);
            nativeShaderKeys = map.Keys.ToArray();
            if (addressedObjects.Count != prepared.NativeObjectAddresses.Count) throw new ArgumentException("Resolve every exact additional object address.");
            foreach (var entry in prepared.NativeObjectAddresses)
            {
                if (!addressedObjects.TryGetValue(entry.AssetAddress, out var value) || !value
                    || (entry.Identity.ObjectClass == ConvertedAddressObjectClass.Material ? !(value is Material) : !(value is Shader)))
                    throw new ArgumentException("An exact additional object address has no live native object of its reported class.");
                objects.Add((entry.Identity.SerializedFile, entry.Identity.PathId), value);
            }
            if (prepared.ShaderCatalog?.HeldMaterials.Count > 0)
            {
                heldSourceMaterials = new HashSet<Material>();
                foreach (var entry in prepared.ShaderCatalog.HeldMaterials)
                {
                    if (!(Get(entry.Identity.SerializedFile, entry.Identity.PathId) is Material held) || !heldSourceMaterials.Add(held))
                        throw new ArgumentException("Held Material addresses must identify distinct native owners.", nameof(addressedObjects));
                    if (entry.Identity.NeedsGrabPassIsolation)
                        (heldGrabPassMaterials ??= new HashSet<Material>()).Add(held);
                }
            }
            if (graphLease != null)
                foreach (var pair in map)
                {
                    var identity = prepared.Source.Shader(pair.Value);
                    objects.Add((identity.MemberId, identity.PathId), pair.Key);
                }
            foreach (var material in prepared.Materials)
            {
                var source = Get(material.MaterialMemberId, material.MaterialPathId) as Material;
                var original = Get(material.ShaderMemberId, material.Report.ShaderPathId) as Shader;
                var projection = Get(material.ShaderMemberId, material.Artifact.PrivateShaderPathId) as Shader;
                if (!source || !original || !projection || source.shader != original || original == projection
                    || !map.TryGetValue(original, out var report) || !ReferenceEquals(report, material.Report))
                    throw new ArgumentException("Prepared Material/original/private Shader getters differ from the complete native owner receipt.");
                materialOwners.Add(source, material);
            }
            foreach (var material in prepared.RetainedCameraMaterials)
            {
                var owner = new LoadedRetainedCameraMaterial(this, material);
                retainedOwners.Add(owner.Source, owner);
            }
            foreach (var material in prepared.NativeAuthoredCameraMaterials)
            {
                var owner = new LoadedNativeAuthoredCameraMaterial(this, material);
                nativeAuthoredOwners.Add(owner.Source, owner);
            }
            foreach (var material in prepared.NamedCaptureMaterials)
            {
                var owner = new LoadedNamedCaptureMaterial(this, material);
                namedCaptureOwners.Add(owner.Source, owner);
            }
            InitializeParticleTrailMaterials();
            foreach (var pair in prepared.MonoCameraCompanions)
                monoCameraShaders.Add(pair.Key, new LoadedPreparedMonoCameraShader(this, pair.Value));
        }

        /// <summary>Restores the shader's direction on newly loaded, consumer-owned materials with a zero XYZ vector.</summary>
        /// <remarks>Opt in once before publishing the prefab or creating material copies. This edits shared materials.
        /// Only use on an exclusively owned hierarchy where no provider supplies the direction. Preserves W and
        /// leaves property blocks untouched. The return value counts changed materials, not renderer slots.</remarks>
        public int RestoreZeroDirections(GameObject prefab)
        {
            CheckOwnerThread();
            RequireNativeObjectsAvailable();
            if (!prefab) throw new ArgumentNullException(nameof(prefab));
            foreach (var shader in nativeShaderKeys)
                if (shader && ShaderReports[shader].NormalizedDirectionProperty != null) return Restore();
            return 0;

            int Restore()
            {
                var slots = new List<Material>();
                var seen = new HashSet<Material>();
                int count = 0;
                foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
                {
                    renderer.GetSharedMaterials(slots);
                    foreach (var material in slots)
                    {
                        if (!material || !seen.Add(material)) continue;
                        var shader = material.shader;
                        if (!shader || !ShaderReports.TryGetValue(shader, out var report)) continue;
                        var name = report.NormalizedDirectionProperty;
                        if (name == null) continue;
                        int index = shader.FindPropertyIndex(name);
                        if (index < 0 || shader.GetPropertyType(index) != UnityEngine.Rendering.ShaderPropertyType.Vector) continue;
                        var current = material.GetVector(name);
                        if (current.x != 0 || current.y != 0 || current.z != 0) continue;
                        var direction = shader.GetPropertyDefaultVectorValue(index);
                        direction.w = current.w;
                        float lengthSquared = direction.x * direction.x + direction.y * direction.y + direction.z * direction.z;
                        if (!(lengthSquared > 0) || float.IsInfinity(lengthSquared)) continue;
                        material.SetVector(name, direction);
                        count++;
                    }
                }
                return count;
            }
        }

        internal IReadOnlyDictionary<Shader, ShaderConversionReport> GetLiveShaderReportsForInventory()
        {
            CheckOwnerThread();
            RequireNativeObjectsAvailable();
            // The catalog is immutable after construction. Only native liveness can change between clones.
            foreach (var shader in nativeShaderKeys)
                if (!shader)
                    throw new NotSupportedException("Owned-root admission requires one live native Shader per exact owning conversion report.");
            return ShaderReports;
        }

        // Cold context lookup only. Every Shader uses the existing final-archive owning getter.
        internal bool TryGetMonoCameraCompanion(Material source, out LoadedPreparedMonoCameraMaterial companion, out string reason)
        {
            CheckOwnerThread(); companion = null;
            if (!source) throw new ArgumentNullException(nameof(source));
            if (materialOwners.TryGetValue(source, out var current))
                return FindMonoCameraCompanion(source, current.Report, current.MaterialMemberId, current.MaterialPathId, current.Artifact, null, null, out companion, out reason);
            if (nativeAuthoredOwners.TryGetValue(source, out var native))
                return FindMonoCameraCompanion(source, native.Prepared.Report, native.Prepared.MaterialMemberId, native.Prepared.MaterialPathId, native.Prepared.CameraArtifact,
                    native, null, out companion, out reason);
            if (nativeAuthoredCopies.TryGetValue(source, out var association))
            {
                association.Validate(); native = association.Owner;
                return FindMonoCameraCompanion(source, native.Prepared.Report, native.Prepared.MaterialMemberId, native.Prepared.MaterialPathId, native.Prepared.CameraArtifact,
                    native, association, out companion, out reason);
            }
            if (namedCaptureOwners.TryGetValue(source, out var capture))
                return FindMonoCameraCompanion(source, capture.Prepared.Report, capture.Prepared.MaterialMemberId, capture.Prepared.MaterialPathId,
                    capture.Prepared.Shader, null, null, out companion, out reason, capture, null);
            if (namedCaptureCopies.TryGetValue(source, out var captureCopy))
            {
                captureCopy.Validate(); capture = captureCopy.Owner;
                return FindMonoCameraCompanion(source, capture.Prepared.Report, capture.Prepared.MaterialMemberId, capture.Prepared.MaterialPathId,
                    capture.Prepared.Shader, null, null, out companion, out reason, capture, captureCopy);
            }
            reason = "The mono companion requires an exact loaded prepared native/current-forward or named-capture source, or its admitted caller copy.";
            return false;
        }
        private bool FindMonoCameraCompanion(Material source, ShaderConversionReport report, string materialMember, long materialId, object sourceRole,
            LoadedNativeAuthoredCameraMaterial nativeOwner, NativeAuthoredCameraMaterialAssociation copy,
            out LoadedPreparedMonoCameraMaterial companion, out string reason,
            LoadedNamedCaptureMaterial captureOwner = null, NamedCaptureMaterialColorAssociation captureCopy = null)
        {
            companion = null;
            if (!monoCameraShaders.TryGetValue(report, out var shader))
            {
                reason = Prepared.MonoCameraPreparationFailures.TryGetValue(report, out var failure) ? failure
                    : "No direct-static mono companion was requested or prepared for this exact report.";
                return false;
            }
            if (sourceRole == null || !ReferenceEquals(shader.Prepared.SourceRole, sourceRole))
                throw new NotSupportedException("The mono companion belongs to another exact prepared source role.");
            companion = new LoadedPreparedMonoCameraMaterial(shader, source, materialId, nativeOwner, copy, materialMember, captureOwner, captureCopy);
            reason = null; return true;
        }

        internal Object Get(string member, long pathId)
        {
            CheckOwnerThread();
            if (graphRetirements == 0) RequireNativeObjectsAvailable();
            if (!objects.TryGetValue((member, pathId), out var value) && graphLease != null)
            {
                RequireNativeObjectsAvailable();
                value = graphLease.GetObject(member, pathId);
                if (value) objects.Add((member, pathId), value);
            }
            if (!value)
                throw new NotSupportedException("A prepared native Material/Shader owner was released before its registration.");
            return value;
        }

        /// <summary>Borrows exact creation-boundary provenance for prepared camera sources, including ordinary optional AudioLink;
        /// returns null when the source has no eligible material-copy role.</summary>
        /// <remarks>Call immediately at new Material(source), before recoloring. Native-authored, URP named-capture, retained-stock depth and ordinary optional AudioLink caller copies follow only _Color
        /// through existing per-frame refresh; other values/features remain unchanged. Retained-role and ordinary particle-trail sources stay frozen while registered;
        /// change particle tint before admission or use the stock registration's UpdateOwnedColor during active ownership.
        /// Dispose after registration and deferred native cleanup, immediately before destroying the caller copy.</remarks>
        public IDisposable RetainCameraMaterialCopy(Material originalSource, Material ownedCopy)
        {
            CheckOwnerThread();
            if (!originalSource || !ownedCopy || originalSource == ownedCopy) throw new ArgumentException("A distinct live source/copy pair is required.");
            if (originalSource.shader && ShaderReports.TryGetValue(originalSource.shader, out var audioReport)
                && (Prepared.OrdinaryCameraShaders.TryGetValue(audioReport, out var audioProjection) && audioProjection.OptionalAudio != null
                    && OwnsOptionalOrdinaryAudioMaterial(audioProjection.OptionalAudio, originalSource)
                    || Prepared.RetainedStockCameraShaders.TryGetValue(audioReport, out var stock) && stock.OptionalAudio != null
                    && OwnsOptionalOrdinaryAudioMaterial(stock.OptionalAudio, originalSource)))
            {
                if (ContainsPreparedMaterial(ownedCopy))
                    throw new InvalidOperationException("This Material already has a prepared source/copy association.");
                var copy = new OrdinaryOptionalAudioMaterialCopy(originalSource, ownedCopy, () => ordinaryAudioCopies.Remove(ownedCopy));
                ordinaryAudioCopies.Add(ownedCopy, copy);
                return copy;
            }
            if (materialOwners.TryGetValue(originalSource, out var currentOwner))
            {
                if (ContainsPreparedMaterial(ownedCopy)) throw new InvalidOperationException("This Material already has a prepared association.");
                var association = new CurrentUrpForwardMaterialAssociation(new LoadedRetainedCurrentMaterial(this, currentOwner), ownedCopy,
                    () => currentCopies.Remove(ownedCopy));
                currentCopies.Add(ownedCopy, association); return association;
            }
            if (currentCopies.ContainsKey(originalSource) || originalSource.shader
                && ShaderReports.TryGetValue(originalSource.shader, out var currentReport)
                && Prepared.Materials.Any(owner => ReferenceEquals(owner.Report, currentReport)))
                throw new ArgumentException("A current-forward copy must name its exact addressed original, before recoloring.");
            if (nativeAuthoredOwners.TryGetValue(originalSource, out var nativeOwner))
            {
                if (ContainsPreparedMaterial(ownedCopy))
                    throw new InvalidOperationException("This Material already has a prepared source/copy association.");
                var copy = new NativeAuthoredCameraMaterialAssociation(nativeOwner, ownedCopy, () => nativeAuthoredCopies.Remove(ownedCopy));
                nativeAuthoredCopies.Add(ownedCopy, copy);
                return copy;
            }
            if (namedCaptureOwners.TryGetValue(originalSource, out var captureOwner)
                && captureOwner.Prepared.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture)
            {
                if (ContainsPreparedMaterial(ownedCopy))
                    throw new InvalidOperationException("This Material already has a prepared source/copy association.");
                var copy = new NamedCaptureMaterialColorAssociation(captureOwner, ownedCopy, () => namedCaptureCopies.Remove(ownedCopy));
                namedCaptureCopies.Add(ownedCopy, copy);
                return copy;
            }
            if (namedCaptureCopies.ContainsKey(originalSource) || originalSource.shader
                && ShaderReports.TryGetValue(originalSource.shader, out var captureReport)
                && Prepared.NamedCaptureMaterials.Any(owner => owner.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                    && ReferenceEquals(owner.Report, captureReport)))
                throw new ArgumentException("A URP named-capture caller copy must name its exact original loaded Material, not another clone or a same-Shader alias.");
            if (nativeAuthoredCopies.ContainsKey(originalSource) || originalSource.shader
                && ShaderReports.TryGetValue(originalSource.shader, out var nativeReport)
                && Prepared.NativeAuthoredCameraMaterials.Any(owner => ReferenceEquals(owner.Report, nativeReport))
                && !objects.ContainsValue(originalSource))
                throw new ArgumentException("A native-authored camera copy must name its exact original loaded source, not another clone.");
            if (!retainedOwners.ContainsKey(originalSource))
            {
                if (retainedCopies.ContainsKey(originalSource) || originalSource.shader
                    && ShaderReports.TryGetValue(originalSource.shader, out var report)
                    && Prepared.RetainedCameraMaterials.Any(owner => ReferenceEquals(owner.Report, report)))
                    throw new ArgumentException("A retained-camera copy must name its exact original loaded source, not another clone.");
                return RetainParticleTrailMaterialCopy(originalSource, ownedCopy) ?? RetainRetainedStockDepthMaterialCopy(originalSource, ownedCopy);
            }
            return AssociateRetainedCameraMaterialCopy(originalSource, ownedCopy);
        }

        /// <summary>Associates an actual caller-created copy at its creation boundary with one exact retained-camera source Material.</summary>
        /// <remarks>Call immediately after new Material(source), before recoloring. Only _Color may change before registration; tint is frozen during active use. Mutation requires drain and registration again.
        /// This receipt borrows both Materials; dispose after all registrations and deferred submission copies drain, before destroying the clone.
        /// Duplicate, mutated or released associations reject. Standard/current-engine roles are not admitted by this API.</remarks>
        public RetainedCameraMaterialAssociation AssociateRetainedCameraMaterialCopy(Material source, Material copy)
        {
            CheckOwnerThread();
            if (!source || !copy || source == copy || !retainedOwners.TryGetValue(source, out var owner))
                throw new ArgumentException("An exact original retained-camera source and a distinct live caller-owned copy are required.");
            if (ContainsPreparedMaterial(copy))
                throw new InvalidOperationException("This Material already has a prepared source/copy association.");
            var association = new RetainedCameraMaterialAssociation(owner, copy, () => retainedCopies.Remove(copy));
            retainedCopies.Add(copy, association);
            return association;
        }

        private bool ContainsPreparedMaterial(Material material) => materialOwners.ContainsKey(material) || currentCopies.ContainsKey(material) || retainedOwners.ContainsKey(material)
            || retainedCopies.ContainsKey(material) || nativeAuthoredOwners.ContainsKey(material) || nativeAuthoredCopies.ContainsKey(material)
            || namedCaptureOwners.ContainsKey(material) || namedCaptureCopies.ContainsKey(material)
            || retainedStockDepthCopies.ContainsKey(material)
            || particleTrailMaterials.ContainsKey(material) || particleTrailCopies.ContainsKey(material) || ordinaryAudioCopies.ContainsKey(material);

        private void CheckOwnerThread()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != ownerThread)
                throw new InvalidOperationException("Use prepared native owners on their creating Unity thread.");
        }

        /// <summary>True when every non-null slot has an exact prepared shared-camera original or admitted copy owner.</summary>
        /// <remarks>Use with the consumer's below-root activity policy for suppression/reservation ownership.
        /// This classifies ownership only; it does not establish current-frame lighting or geometry support.</remarks>
        public bool IsPreparedCurrentForwardRenderer(Renderer renderer)
        {
            if (!renderer) return false;
            using var lease = UnityEngine.Rendering.ListPool<Material>.Get(out var materials);
            renderer.GetSharedMaterials(materials);
            bool selected = false;
            foreach (var material in materials)
            {
                if (!material) continue;
                ShaderConversionReport expected;
                if (materialOwners.TryGetValue(material, out var owner)) expected = owner.Report;
                else if (nativeAuthoredOwners.TryGetValue(material, out var nativeOwner)) expected = nativeOwner.Prepared.Report;
                else if (namedCaptureOwners.TryGetValue(material, out var captureOwner)) expected = captureOwner.Prepared.Report;
                else if (namedCaptureCopies.TryGetValue(material, out var captureCopy)) expected = captureCopy.Owner.Prepared.Report;
                else if (nativeAuthoredCopies.TryGetValue(material, out var nativeCopy)) expected = nativeCopy.Owner.Prepared.Report;
                else return false;
                if (!material.shader || !ShaderReports.TryGetValue(material.shader, out var report) || !ReferenceEquals(report, expected)) return false;
                selected = true;
            }
            return selected;
        }

        /// <summary>Checks all current root slots and declared non-renderer Materials without mutating those owners.</summary>
        public bool CanSupportOwnedRoot(GameObject root, INativeShaderResources nativeResources, out string reason,
            IEnumerable<Material> additionalMaterials = null)
            => CanSupportOwnedRoot(root, nativeResources, out reason, PreparedInactiveDescendantPolicy.RequireAllRenderers, additionalMaterials);

        /// <summary>Checks exact selected owners with an explicit inactive-descendant suppression policy.</summary>
        /// <remarks>Deferral supplies no Shader inputs or deferred draws. Descriptor Materials retain their complete selected-role obligations.</remarks>
        public bool CanSupportOwnedRoot(GameObject root, INativeShaderResources nativeResources, out string reason,
            PreparedInactiveDescendantPolicy policy, IEnumerable<Material> additionalMaterials = null)
        {
            try { CreatePlan(root, nativeResources, additionalMaterials, policy); reason = null; return true; }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
            catch (System.IO.InvalidDataException failure) { reason = failure.Message; return false; }
        }

        /// <summary>Checks exact prepared roles with a separate explicit transparent scheduling policy.</summary>
        public bool CanSupportOwnedRoot(GameObject root, INativeShaderResources nativeResources, out string reason,
            PreparedInactiveDescendantPolicy policy, PreparedCurrentTransparencyPolicy transparencyPolicy,
            IEnumerable<Material> additionalMaterials = null)
        {
            try { CreatePlan(root, nativeResources, additionalMaterials, policy, transparencyPolicy); reason = null; return true; }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
            catch (System.IO.InvalidDataException failure) { reason = failure.Message; return false; }
        }

        internal PreparedForwardRootPlan CreatePlan(GameObject root, INativeShaderResources nativeResources,
            IEnumerable<Material> additionalMaterials = null, PreparedInactiveDescendantPolicy policy = PreparedInactiveDescendantPolicy.RequireAllRenderers,
            PreparedCurrentTransparencyPolicy transparencyPolicy = PreparedCurrentTransparencyPolicy.RequireOpaque,
            PreparedRendererGroupSelection rendererGroup = null,
            PreparedDormantTransformPolicy dormantTransformPolicy = PreparedDormantTransformPolicy.Fixed,
            bool allowPairedParticleCapture = false)
        {
            if (policy != PreparedInactiveDescendantPolicy.RequireAllRenderers && policy != PreparedInactiveDescendantPolicy.DeferStaticMeshRenderers
                && policy != PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers)
                throw new ArgumentOutOfRangeException(nameof(policy));
            if (transparencyPolicy != PreparedCurrentTransparencyPolicy.RequireOpaque
                && transparencyPolicy != PreparedCurrentTransparencyPolicy.StockPremultipliedStatic
                && transparencyPolicy != PreparedCurrentTransparencyPolicy.StockPremultipliedStaticAndSkinned)
                throw new ArgumentOutOfRangeException(nameof(transparencyPolicy));
            if (!root) throw new ArgumentNullException(nameof(root));
            var dormant = new PreparedDormantStaticScope(root, dormantTransformPolicy);
            var planRenderers = rendererGroup == null ? root.GetComponentsInChildren<Renderer>(true) : rendererGroup.CaptureRenderers();
            if (policy != PreparedInactiveDescendantPolicy.RequireAllRenderers)
                foreach (var renderer in planRenderers)
                    dormant.TryCapture(renderer, ShaderReports,
                        allowDisabledRenderer: policy == PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers,
                        allowEmptyGeometry: policy == PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers);
            var drawingBodies = new Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody>();
            foreach (var particle in planRenderers.OfType<ParticleSystemRenderer>())
            {
                var system = particle.GetComponent<ParticleSystem>(); var slots = particle.sharedMaterials;
                bool cameraBillboardMode = PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(particle.renderMode);
                bool bodyMode = cameraBillboardMode || PreviewNativeParticleProfiles.IsOrdinaryBodyMode(particle.renderMode);
                if (particle.GetType() == typeof(ParticleSystemRenderer) && system && !system.trails.enabled && bodyMode
                    && (slots.Length == 1 && slots[0] && slots[0].shader
                        || slots.Length == 2 && PreviewNativeParticleProfiles.HasDormantOrdinaryBodyTrail(particle, system, slots, cameraBillboardMode)))
                    drawingBodies.Add(particle, new PreparedDrawingParticleBody(root, particle, root.scene.IsValid(),
                        slots, slots, allowOrdinaryModes: !cameraBillboardMode, allowCameraBillboardModes: cameraBillboardMode));
            }
            var scope = OwnedRootShaderScope.Capture(root, Prepared.Source, ShaderReports, additionalMaterials,
                rendererGroup: rendererGroup, drawingParticleBodies: drawingBodies, dormant: dormant);
            var legacy = new HashSet<ShaderConversionReport>();
            var current = new Dictionary<Material, PreviewMaterialPassSet>();
            var currentRenderers = new HashSet<Renderer>();
            var captureArrays = new Dictionary<Renderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>>();
            PreparedMixedStaticProjection mixedProjection = null;
            PreparedNativeOverlays overlays = null;
            var publishedCurrentArrays = new Dictionary<Renderer, PreparedCurrentRendererArrayOwner>();
            var retained = new Dictionary<Material, RetainedCameraMaterialUse>();
            var support = new Dictionary<ShaderConversionReport, bool>();
            var supportReasons = new Dictionary<ShaderConversionReport, string>();
            Dictionary<ShaderConversionReport, PreparedOrdinaryCameraShader> companions = null;
            // A mixed skin has one owner. Qualify private ordinary slots only alongside
            // a complete current publication; never publish a subset of this array.
            bool singleSkin = transparencyPolicy == PreparedCurrentTransparencyPolicy.StockPremultipliedStaticAndSkinned
                && scope.Renderers.Length == 1 && scope.Renderers[0] is SkinnedMeshRenderer && additionalMaterials == null;
            ParticleSystemRenderer pairedParticleCapture = null;
            foreach (var renderer in scope.Renderers)
            {
                if (dormant.Contains(renderer)) continue;
                var originalSlots = renderer.sharedMaterials;
                if (allowPairedParticleCapture && scope.IsRendererGroup && scope.Renderers.Length == 1
                    && renderer is ParticleSystemRenderer captureParticle && drawingBodies.ContainsKey(captureParticle)
                    // This depth route owns Billboard bodies only. Never reopen the shader archive
                    // on a Mesh body (including the live clone with gameplay collection disabled).
                    && captureParticle.renderMode == ParticleSystemRenderMode.Billboard
                    && originalSlots.Length == 1 && TryGetPairedParticleCapture(originalSlots[0], out var pairedCapture))
                {
                    PreviewMonoShaderRegistration.ValidatePreparedPairedParticleCapture(captureParticle, originalSlots, pairedCapture);
                    current.Add(originalSlots[0], pairedCapture);
                    currentRenderers.Add(renderer);
                    pairedParticleCapture = captureParticle;
                    continue;
                }
                var selectedMaterials = renderer is ParticleSystemRenderer particle && drawingBodies.ContainsKey(particle)
                    ? new[] { originalSlots[0] } : originalSlots;
                bool legacyUse = false, currentUse = false, currentLineDepth = false;
                bool nativeUse = false, engineUse = false, transparentStock = false, orderedPrimary = false;
                foreach (var material in selectedMaterials)
                {
                    if (!material) continue;
                    if (!Select(material)) { legacyUse = true; continue; }
                    currentUse = true;
                    foreach (var contract in current[material].Contracts)
                    {
                        currentLineDepth |= contract.CurrentMonoLineDepth != null;
                        nativeUse |= contract.NativeAuthoredCamera != null;
                        orderedPrimary |= contract.NativeAuthoredCamera?.IsOrderedPrimaryFamily == true;
                        engineUse |= contract.CurrentUrpForward != null;
                        transparentStock |= contract.CurrentUrpForward?.UsesTransparentStock == true;
                    }
                }
                if (orderedPrimary)
                {
                    var filter = renderer ? renderer.GetComponent<MeshFilter>() : null; var mesh = filter ? filter.sharedMesh : null;
                    if (legacyUse || renderer.GetType() != typeof(MeshRenderer) || originalSlots.Length != 1 || selectedMaterials.Length != 1
                        || !mesh || mesh.subMeshCount != 1 || renderer.HasPropertyBlock() || renderer.isPartOfStaticBatch
                        || ((MeshRenderer)renderer).additionalVertexStreams)
                        throw new NotSupportedException("An ordered primary family requires the complete unchanged one-slot, one-submesh static owner; array partitioning remains held.");
                }
                if (currentLineDepth)
                {
                    var materials = selectedMaterials;
                    if (!(renderer is LineRenderer line) || renderer.GetType() != typeof(LineRenderer) || materials.Length != 1
                        || !materials[0] || !current.TryGetValue(materials[0], out var selected) || selected.Contracts.Length != 1
                        || selected.Contracts[0].CurrentMonoLineDepth == null)
                        throw new NotSupportedException("Prepared current MONO depth requires its exact complete one-slot native LineRenderer; other geometry producers remain held.");
                    selected.Contracts[0].CurrentMonoLineDepth.RequireRenderer(line, selected.Contracts[0], materials[0]);
                    currentRenderers.Add(renderer); continue;
                }
                // A skinned mesh cannot be split into static proxies. Keep ordinary slots
                // intact and publish all qualified current slots on the original renderer.
                if (engineUse && renderer is SkinnedMeshRenderer publishedRenderer
                    && transparencyPolicy == PreparedCurrentTransparencyPolicy.StockPremultipliedStaticAndSkinned)
                {
                    publishedCurrentArrays.Add(publishedRenderer, new PreparedCurrentRendererArrayOwner(scope, publishedRenderer,
                        current, opaqueSkinned: !transparentStock));
                    currentRenderers.Add(renderer); continue;
                }
                if (transparentStock && !(renderer is MeshRenderer))
                    throw new NotSupportedException("StockPremultipliedStatic requires its exact original static MeshRenderer; no skinned or other geometry producer is granted.");
                if (!currentUse && renderer is MeshRenderer && selectedMaterials.Length > 1
                    && Prepared.Source.NativeUrpCameraProofs.Count != 0
                    && PreparedNativeUrpCameraSlots.UsesBothQueues(selectedMaterials)
                    && NativeStockDomain.Read().NeedsTransparentOverlay(renderer))
                {
                    // All-native arrays keep their opaque slots under URP on the
                    // original renderer. Only out-of-mask transparent slots need
                    // a private pass, without partitioning or cloning the mesh.
                    bool nativeArray = true;
                    foreach (var material in selectedMaterials)
                        if (!ShaderReports.TryGetValue(material.shader, out var report)
                            || !Prepared.Source.NativeUrpCameraProofs.ContainsKey(report))
                        { nativeArray = false; break; }
                    if (nativeArray)
                    {
                        overlays ??= new PreparedNativeOverlays();
                        foreach (var material in selectedMaterials)
                            if (material.renderQueue > UnityEngine.Rendering.RenderQueueRange.opaque.upperBound)
                                overlays.Select(material, this);
                        overlays.Bind(renderer);
                    }
                }
                if (currentUse && (legacyUse || nativeUse && engineUse))
                {
                    if (renderer is SkinnedMeshRenderer)
                        throw new NotSupportedException("Prepared native-authored skinned owners require exact current ownership of every original Material slot; mixed renderer roles remain held.");
                    if (mixedProjection == null) mixedProjection = new PreparedMixedStaticProjection(scope, this, overlays ??= new PreparedNativeOverlays());
                    mixedProjection.Capture(renderer, selectedMaterials, current);
                    currentRenderers.Add(renderer);
                    continue;
                }
                if (currentUse)
                {
                    var materials = selectedMaterials;
                    if (materials.Any(material => material && current.TryGetValue(material, out var capture)
                        && capture.Contracts.Any(contract => contract.PreparedNamedCaptureMaterial != null)))
                    {
                        if (allowPairedParticleCapture && Prepared.InputPolicy.AllowNamedParticleCapture && scope.IsRendererGroup
                            && scope.Renderers.Length == 1 && renderer is ParticleSystemRenderer particleBody
                            && drawingBodies.TryGetValue(particleBody, out var body) && originalSlots.Length == 1)
                        {
                            var selected = current[materials[0]];
                            var prepared = PreparedNamedCaptureSlot.Bind(scope, particleBody, materials, 0, selected,
                                Prepared.Source.Archive(selected.Contracts[0].Report).NativeInput.Archive,
                                captureVertexInputs, body);
                            captureArrays.Add(renderer, new Dictionary<int, PreviewMaterialPassSet> { [0] = prepared });
                            currentRenderers.Add(renderer);
                            continue;
                        }
                        if (!(renderer is MeshRenderer staticRenderer) || renderer.GetType() != typeof(MeshRenderer))
                            throw new NotSupportedException("Prepared named capture requires a static MeshRenderer. The source uses "
                                + renderer.GetType().Name + " and needs a separate geometry producer.");
                        bool nativeUrp = materials.Where(material => material && current.TryGetValue(material, out var selected)
                                && selected.Contracts.Any(contract => contract.PreparedNamedCaptureMaterial != null))
                            .All(material => current[material].Contracts[0].PreparedNamedCaptureMaterial.Prepared.Shader.SceneColorSource
                                == PreviewSceneColorSource.UrpOpaqueTexture);
                        if (materials.Any(material => !ReferenceEquals(material, null) && (!material
                                || !current.TryGetValue(material, out var selected) || selected.Contracts.Length != 1
                                || selected.Contracts[0].PreparedNamedCaptureMaterial == null
                                    && (!nativeUrp || selected.Contracts[0].NativeAuthoredCamera == null))))
                            throw new NotSupportedException("Prepared named capture requires every non-null slot of its exact complete static array; other roles need individually proved native URP companions.");
                        var slots = new Dictionary<int, PreviewMaterialPassSet>();
                        for (int slot = 0; slot < materials.Length; slot++)
                            if (materials[slot] && current[materials[slot]].Contracts[0].PreparedNamedCaptureMaterial != null)
                                slots.Add(slot, PreparedNamedCaptureSlot.Bind(scope, staticRenderer, materials, slot,
                                    current[materials[slot]], Prepared.Source.Archive(current[materials[slot]].Contracts[0].Report).NativeInput.Archive,
                                    captureVertexInputs));
                        var captureSlot = slots.Values.First().Contracts[0].PreparedNamedCaptureSlot;
                        for (int slot = 0; slot < materials.Length; slot++)
                            if (materials[slot] && !slots.ContainsKey(slot))
                                slots.Add(slot, PreparedNativeStaticSlot.Bind(scope, staticRenderer, materials, slot,
                                    current[materials[slot]], Prepared.Source.Archive(current[materials[slot]].Contracts[0].Report).NativeInput.Archive,
                                    captureSlot, captureVertexInputs));
                        captureArrays.Add(staticRenderer, slots);
                    }
                    if (renderer is SkinnedMeshRenderer skinned)
                        RequirePreparedNativeAuthoredSkinnedRenderer(skinned, current);
                    else if (!(renderer is MeshRenderer))
                        throw new NotSupportedException("Prepared current-forward owners require their exact original static MeshRenderer, except for the separately qualified native-authored skinned route.");
                    currentRenderers.Add(renderer);
                }
            }
            if (additionalMaterials != null) foreach (var material in additionalMaterials) if (material) Select(material);
            var selectedLegacy = Prepared.Source.Reports.Where(legacy.Contains).ToArray();
            var roles = retained.Values.Select(use => use.Owner.Owner.Artifact.Proof).Distinct().ToDictionary(role => role.Report);
            if (companions != null && (publishedCurrentArrays.Count != 1 || !publishedCurrentArrays[scope.Renderers[0]].PublishesOpaque))
                throw new NotSupportedException("Ordinary companion passes require a complete opaque current skinned publication.");
            if (!SupportContract.ValidateReports(selectedLegacy, out var reason, nativeResources, retainedCameraRoles: roles, ordinaryCameraShaders: companions)) throw new NotSupportedException(reason);
            if (current.Any(pair => pair.Value.Contracts.Any(contract => contract.PreparedNamedCaptureMaterial != null)
                && !captureArrays.Values.Any(slots => slots.Values.Any(selected => selected.Source == pair.Key))))
                throw new NotSupportedException("A prepared capture Material has no complete selected static array; non-renderer/descriptor delivery remains held.");
            if (current.Any(pair => pair.Value.Contracts.Any(contract => contract.CurrentMonoLineDepth != null)
                && !currentRenderers.Any(renderer => renderer is LineRenderer && renderer.sharedMaterial == pair.Key)))
                throw new NotSupportedException("A prepared current MONO depth Material has no exact selected native LineRenderer owner.");
            return new PreparedForwardRootPlan(scope, selectedLegacy, current, currentRenderers, retained, dormant, captureArrays, mixedProjection, publishedCurrentArrays)
                { SourceBundle = this, PairedParticleCapture = pairedParticleCapture, OrdinaryCompanions = companions,
                    NativeOverlays = overlays?.HasSlots == true ? overlays : null };

            bool Select(Material source)
            {
                if (!source.shader || !ShaderReports.TryGetValue(source.shader, out var report))
                    throw new NotSupportedException("A prepared owner selects a Material without an exact original conversion report. Material '"
                        + source.name + "'#" + source.GetInstanceID() + ", Shader '" + (source.shader ? source.shader.name : "<missing>")
                        + "'#" + (source.shader ? source.shader.GetInstanceID() : 0) + ", nativeLoad=" + NativeLoadSha256 + ".");
                if (!support.TryGetValue(report, out bool ordinary))
                {
                    ordinary = SupportContract.ValidateReports(new[] { report }, out var supportReason, nativeResources);
                    if (!ordinary && singleSkin && Prepared.OrdinaryCameraShaders.TryGetValue(report, out var projection)
                        && projection.ExcludesCubemap && projection.PassCount == 1 && projection.NonInstancedDraw == null
                        && projection.OptionalAudio == null)
                    {
                        RequirePreparedOrdinaryCameraSetReport(report);
                        (companions ??= new Dictionary<ShaderConversionReport, PreparedOrdinaryCameraShader>()).Add(report, projection);
                        ordinary = true;
                    }
                    support.Add(report, ordinary);
                    supportReasons.Add(report, supportReason);
                }
                if (ordinary)
                {
                    if (companions?.ContainsKey(report) == true) LoadedOrdinaryCameraShader.RequireOrdinaryView(source);
                    legacy.Add(report); return false;
                }
                if (retained.ContainsKey(source)) return false;
                RetainedCameraMaterialUse camera = null;
                if (retainedOwners.TryGetValue(source, out var retainedOwner))
                    camera = new RetainedCameraMaterialUse(retainedOwner, source, null);
                else if (retainedCopies.TryGetValue(source, out var association))
                    camera = new RetainedCameraMaterialUse(association.Owner, source, association);
                if (camera != null)
                {
                    camera.Validate(); retained.Add(source, camera); legacy.Add(report); return false;
                }
                if (current.ContainsKey(source)) return true;
                if (report.RuntimeRequirements.Any(static requirement => requirement.Kind == "RetainedStereoCubemapSelection"))
                    LoadedOrdinaryCameraShader.RequireOrdinaryView(source);
                if (namedCaptureOwners.TryGetValue(source, out var captureOwner))
                { current.Add(source, captureOwner.Resolve()); return true; }
                if (namedCaptureCopies.TryGetValue(source, out var captureCopy))
                { current.Add(source, captureCopy.Owner.Resolve(source, captureCopy)); return true; }
                if (nativeAuthoredOwners.TryGetValue(source, out var nativeOwner))
                {
                    current.Add(source, nativeOwner.Resolve(source, null));
                    return true;
                }
                if (nativeAuthoredCopies.TryGetValue(source, out var nativeCopy))
                {
                    current.Add(source, nativeCopy.Owner.Resolve(source, nativeCopy));
                    return true;
                }
                if (!materialOwners.TryGetValue(source, out var owner) || !ReferenceEquals(owner.Report, report))
                {
                    if (!Prepared.PreparationFailures.TryGetValue(report, out var failure) || string.IsNullOrEmpty(failure))
                        failure = supportReasons[report];
                    var captureSources = namedCaptureOwners.Values.Where(value => ReferenceEquals(value.Prepared.Report, report))
                        .Select(value => value.Prepared.MaterialPathId + "=>" + (value.Source ? value.Source.GetInstanceID() : 0));
                    var nativeSources = nativeAuthoredOwners.Values.Where(value => ReferenceEquals(value.Prepared.Report, report))
                        .Select(value => value.Prepared.MaterialPathId + "=>" + (value.Source ? value.Source.GetInstanceID() : 0));
                    throw new NotSupportedException("The selected non-legacy Material has no exact prepared current-forward owner. Material '"
                        + source.name + "'#" + source.GetInstanceID() + ", Shader '" + source.shader.name + "'#" + source.shader.GetInstanceID()
                        + ", report=" + report.SerializedFile + ":" + report.ShaderPathId + ", nativeLoad=" + NativeLoadSha256
                        + ", named-capture originals [MaterialPathID=>nativeID]=[" + string.Join(",", captureSources)
                        + "], native-camera originals=[" + string.Join(",", nativeSources) + "]. " + failure);
                }
                var reader = owner.Artifact.ReadMaterialFamily();
                bool transparent = transparencyPolicy != PreparedCurrentTransparencyPolicy.RequireOpaque
                    && source.renderQueue > UnityEngine.Rendering.RenderQueueRange.opaque.upperBound;
                var family = Prepared.Source.Graph != null
                    ? reader.ResolvePreparedGraph(source, Prepared.Source, owner.SourceOwner, Get, transparent)
                    : transparent ? reader.ResolveTransparentStock(source, owner.MaterialPathId, id => Get(owner.MaterialMemberId, id))
                        : reader.Resolve(source, owner.MaterialPathId, id => Get(owner.MaterialMemberId, id));
                foreach (var contract in family.Contracts)
                {
                    PreviewMonoShaderRuntime.RequireSharedCurrentForwardRole(contract);
                    contract.CurrentUrpForward.ApplyLightingPolicy(Prepared.InputPolicy);
                }
                current.Add(source, family);
                return true;
            }
        }

        internal static void RequirePreparedNativeAuthoredSkinnedRenderer(SkinnedMeshRenderer renderer,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> current)
        {
            if (!renderer || renderer.GetType() != typeof(SkinnedMeshRenderer) || current == null)
                throw new NotSupportedException("The native-authored skinned route requires the exact original SkinnedMeshRenderer and selected Material owners.");
            var mesh = renderer.sharedMesh;
            PreviewMonoShaderRegistration.ValidateSkinnedProfile(renderer, mesh);
            var materials = renderer.sharedMaterials;
            if (materials.Length < mesh.subMeshCount || materials.Any(material => !material || !material.shader
                || material.enableInstancing || !current.TryGetValue(material, out var passes) || passes == null
                || passes.Source != material || passes.Contracts.Length != 1
                || !PreviewMonoBindings.CanUsePreparedNativeAuthoredSkinnedLayout(passes.Contracts[0])))
                throw new NotSupportedException("Native-authored skinned submission requires a complete exact per-slot NativeAuthoredCamera family and its qualified native UnityPerDraw prefix.");
            foreach (var material in materials)
                current[material].Contracts[0].NativeAuthoredCamera.Validate(current[material].Contracts[0], material);
        }
    }

    internal enum PreparedForwardRootPlanKind { Selected, OrdinaryCameraSet, PreparedCameraSet }

    internal sealed class PreparedForwardRootPlan
    {
        internal OwnedRootShaderScope Scope { get; private set; }
        internal readonly ShaderConversionReport[] LegacyReports;
        internal readonly Dictionary<Material, PreviewMaterialPassSet> CurrentMaterials;
        internal readonly HashSet<Renderer> CurrentRenderers;
        internal readonly Dictionary<Material, RetainedCameraMaterialUse> RetainedCameraMaterials;
        internal readonly PreparedDormantStaticScope DormantStaticDescendants;
        internal readonly IReadOnlyDictionary<Renderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> NamedCaptureArrays;
        internal readonly PreparedMixedStaticProjection MixedStaticProjection;
        internal PreparedNativeOverlays NativeOverlays;
        internal readonly Dictionary<Renderer, PreparedCurrentRendererArrayOwner> PublishedCurrentArrays;
        internal Action<Exception> Failure;
        internal bool IsPreparedCameraSetPlan;
        internal LoadedCurrentUrpForwardBundle SourceBundle;
        internal PreparedForwardRootPlanKind Kind;
        internal IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> PreparedCameraRoles;
        internal string PreparedMonoViewHold;
        internal bool UsesOptionalOrdinaryAudio;
        internal IReadOnlyList<CameraAuxiliaryPassOmission> OrdinaryCameraPassOmissions = Array.Empty<CameraAuxiliaryPassOmission>();
        internal ParticleSystemRenderer PairedParticleCapture;
        private bool rendererGroupRegistrationStarted;
        internal void ClaimRendererGroup(LoadedCurrentUrpForwardBundle bundle, GameObject root, PreparedForwardRootPlanKind kind)
        {
            if (!Scope.IsRendererGroup || rendererGroupRegistrationStarted || !ReferenceEquals(SourceBundle, bundle)
                || !ReferenceEquals(Scope.Root, root) || Kind != kind)
                throw new NotSupportedException("A renderer-group registration requires one fresh exact instance-bound bundle plan.");
            Scope.ValidateRendererGroupAdmission();
            rendererGroupRegistrationStarted = true;
        }
        internal PreparedForwardRootPlan(OwnedRootShaderScope scope, ShaderConversionReport[] legacy,
            Dictionary<Material, PreviewMaterialPassSet> current, HashSet<Renderer> currentRenderers,
            Dictionary<Material, RetainedCameraMaterialUse> retained, PreparedDormantStaticScope dormant,
            IReadOnlyDictionary<Renderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> namedCaptureArrays,
            PreparedMixedStaticProjection mixedProjection,
            Dictionary<Renderer, PreparedCurrentRendererArrayOwner> publishedCurrentArrays)
        { Scope = scope; LegacyReports = legacy; CurrentMaterials = current; CurrentRenderers = currentRenderers; RetainedCameraMaterials = retained; DormantStaticDescendants = dormant; NamedCaptureArrays = namedCaptureArrays; MixedStaticProjection = mixedProjection; PublishedCurrentArrays = publishedCurrentArrays;
            RetainedCameraRoles = retained.Values.Select(use => use.Owner.Owner.Artifact.Proof).Distinct().ToDictionary(role => role.Report); }
        internal IReadOnlyDictionary<Renderer, bool> ApplyMixedProjection(BundleConversionResult conversion,
            IReadOnlyDictionary<Renderer, bool> authoredForceOff, uint bit, Action<Object> destroy)
        {
            if (conversion == null || (Scope.PreparedSource != null
                ? !ReferenceEquals(Scope.PreparedSource.Conversion, conversion) : !ReferenceEquals(Scope.SourceIdentity, conversion)))
                throw new NotSupportedException("A projected root requires its exact genuine source conversion.");
            return ApplyMixedProjectionCore(authoredForceOff, bit, destroy, () => Scope.RecaptureForProjection(conversion));
        }
        internal IReadOnlyDictionary<Renderer, bool> ApplyMixedProjection(PreparedBundleSource source,
            IReadOnlyDictionary<Renderer, bool> authoredForceOff, uint bit, Action<Object> destroy)
        {
            if (source == null || !ReferenceEquals(Scope.SourceIdentity, source.Identity))
                throw new NotSupportedException("A projected root requires its exact prepared source identity.");
            return ApplyMixedProjectionCore(authoredForceOff, bit, destroy, () => Scope.RecaptureForProjection(source));
        }
        private IReadOnlyDictionary<Renderer, bool> ApplyMixedProjectionCore(
            IReadOnlyDictionary<Renderer, bool> authoredForceOff, uint bit, Action<Object> destroy, Func<OwnedRootShaderScope> recapture)
        {
            if (MixedStaticProjection == null) return authoredForceOff;
            var flags = MixedStaticProjection.Apply(authoredForceOff, bit, destroy);
            CurrentRenderers.RemoveWhere(renderer => MixedStaticProjection.ContainsSource(renderer));
            foreach (var renderer in MixedStaticProjection.CurrentProxies) CurrentRenderers.Add(renderer);
            Scope = recapture();
            MixedStaticProjection.BindExecutionScope(Scope);
            foreach (var publication in PublishedCurrentArrays.Values) publication.BindExecutionScope(Scope);
            return flags;
        }
        internal readonly IReadOnlyDictionary<ShaderConversionReport, RetainedCameraRoleProof> RetainedCameraRoles;
        internal IReadOnlyDictionary<ShaderConversionReport, PreparedOrdinaryCameraShader> OrdinaryCompanions;
        internal IReadOnlyList<RuntimeBufferPlan> Plans(ShaderConversionReport report)
            => RetainedCameraRoles.TryGetValue(report, out var role) ? role.CameraBufferPlans : SupportContract.ActiveOrdinaryReport(report, OrdinaryCompanions).RuntimeBufferPlans;
        internal IReadOnlyList<ShaderRuntimeRequirement> Requirements(ShaderConversionReport report)
            => RetainedCameraRoles.TryGetValue(report, out var role) ? role.CameraRequirements : SupportContract.ActiveOrdinaryReport(report, OrdinaryCompanions).RuntimeRequirements;
        internal bool LegacyInputsNeedFrames => LegacyReports.Any(report => report.RuntimeRequirements.Count != 0 || report.RuntimeBufferPlans.Count != 0);
        internal bool LegacyNeedsFrames => DormantStaticDescendants.Count != 0 || NativeOverlays != null || LegacyInputsNeedFrames;
    }
}
