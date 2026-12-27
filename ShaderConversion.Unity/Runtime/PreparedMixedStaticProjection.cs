using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // A complete static slot projection. Original renderers, arrays and meshes remain
    // intact and suppressed; only owned descriptor subsets enter the existing kernels.
    internal sealed class PreparedMixedStaticProjection
    {
        private readonly OwnedRootShaderScope originalScope;
        private readonly LoadedCurrentUrpForwardBundle sourceBundle;
        private OwnedRootShaderScope executionScope;
        private readonly List<Entry> entries = new List<Entry>();
        private readonly List<Renderer> rootRenderers = new List<Renderer>();
        private readonly HashSet<Renderer> helpers = new HashSet<Renderer>();
        private readonly PreparedNativeOverlays overlays;
        private bool applied, retired;
        private uint bit;
        private Action<Object> destroy;
        internal bool IsRetired => retired;
        internal PreparedMixedStaticProjection(OwnedRootShaderScope scope, LoadedCurrentUrpForwardBundle sourceBundle, PreparedNativeOverlays overlays)
        { originalScope = scope; this.sourceBundle = sourceBundle; this.overlays = overlays; }
        internal bool ContainsSource(Renderer renderer) => entries.Any(entry => entry.Source == renderer);
        internal IEnumerable<Renderer> Proxies => entries.SelectMany(entry => entry.Parts).Select(part => (Renderer)part.Renderer);
        internal IEnumerable<Renderer> CurrentProxies => entries.SelectMany(entry => entry.Parts).Where(part => part.Current).Select(part => (Renderer)part.Renderer);

        internal void Capture(Renderer renderer, Material[] materials, IReadOnlyDictionary<Material, PreviewMaterialPassSet> current)
        {
            if (applied || retired) throw new InvalidOperationException("Static projection capture is sealed.");
            entries.Add(new Entry(this, originalScope, renderer, materials, current));
        }

        private void RegisterHelper(Renderer renderer)
        {
            if (!helpers.Add(renderer)) throw new NotSupportedException("A static slot helper has duplicate ownership.");
            originalScope.RegisterProjectionHelper(this, renderer);
        }

        internal IReadOnlyDictionary<Renderer, bool> Apply(IReadOnlyDictionary<Renderer, bool> authoredForceOff, uint bit, Action<Object> destroy)
        {
            if (applied || retired || !originalScope.Root || !originalScope.Root.scene.IsValid())
                throw new NotSupportedException("A static projection requires one genuine owned scene clone.");
            this.bit = bit; this.destroy = destroy ?? throw new ArgumentNullException(nameof(destroy));
            MixedMaterialPartition.ValidatePipeline();
            var flags = authoredForceOff.ToDictionary(pair => pair.Key, pair => pair.Value);
            applied = true;
            foreach (var entry in entries)
            {
                entry.Apply(bit, destroy, authoredForceOff[entry.Source]);
                foreach (var part in entry.Parts)
                {
                    flags.Add(part.Renderer, authoredForceOff[entry.Source]);
                }
            }
            ValidateMembership();
            return flags;
        }

        internal void BindExecutionScope(OwnedRootShaderScope scope)
        {
            if (!applied || retired || executionScope != null || scope == null || !ReferenceEquals(scope.Root, originalScope.Root)
                || scope.Mapping.Count != originalScope.Mapping.Count
                || originalScope.Mapping.Any(pair => !scope.Mapping.TryGetValue(pair.Key, out var report) || !ReferenceEquals(report, pair.Value))
                || scope.Renderers.Length != originalScope.Renderers.Length + helpers.Count
                || !scope.Renderers.Where(renderer => !helpers.Contains(renderer)).SequenceEqual(originalScope.Renderers)
                || helpers.Any(renderer => !scope.Renderers.Contains(renderer)))
                throw new NotSupportedException("A static projection needs its exact recaptured execution scope and complete original/helper identities.");
            executionScope = scope;
            foreach (var entry in entries)
                foreach (var part in entry.Parts)
                    if (part.Current) part.BindCompanionScope(scope);
        }

        private void ValidateMembership()
        {
            if (!originalScope.Root) throw new NotSupportedException("The projected source root was destroyed.");
            originalScope.Root.GetComponentsInChildren(true, rootRenderers);
            originalScope.FilterGroupInventory(rootRenderers);
            executionScope?.ExcludeValidatedCurrentForwardCompanions(rootRenderers);
            int originalIndex = 0;
            foreach (var renderer in rootRenderers)
            {
                if (helpers.Contains(renderer)) continue;
                if (originalIndex >= originalScope.Renderers.Length || renderer != originalScope.Renderers[originalIndex++])
                    throw new NotSupportedException("Static projection acquired an unknown renderer or changed original membership.");
            }
            if (originalIndex != originalScope.Renderers.Length)
                throw new NotSupportedException("Static projection lost an original renderer.");
            foreach (var helper in helpers)
                if (!helper || !rootRenderers.Contains(helper)) throw new NotSupportedException("Static projection lost an exact owned helper.");
        }

        internal void PrepareBeforeCull(bool exposeOrdinary)
        {
            if (!applied || retired) return;
            if ((executionScope ?? originalScope).Validation.RequiresStructuralValidation)
            {
                ValidateMembership();
                foreach (var entry in entries) entry.PrepareBeforeCull(bit, exposeOrdinary);
            }
            else foreach (var entry in entries) entry.UpdateBeforeCull(exposeOrdinary);
        }

        internal void ValidateServiceFrame()
        {
            if (!applied || retired) return;
            if ((executionScope ?? originalScope).Validation.RequiresStructuralValidation)
            {
                ValidateMembership();
                foreach (var entry in entries) entry.Validate(bit, service: true);
            }
            else foreach (var entry in entries) entry.RecordServiceFrame();
        }

        internal void MaintainSuppression(bool exposeOrdinary)
        {
            if (!applied || retired) return;
            foreach (var entry in entries) entry.MaintainSuppression(exposeOrdinary);
        }

        internal void Retire()
        {
            if (retired) return;
            // Keep the typed helper receipts through deferred destruction, including
            // retirement: an inactive helper is not permission to detach or replace it.
            executionScope?.ValidateCurrentForwardCompanionOwnership();
            // Do not release original content leases after an unowned mesh/array move.
            foreach (var entry in entries)
            {
                entry.ValidateSource(bit, permitDestroyed: true);
                if (executionScope != null) entry.ValidatePartsForRetirement(bit);
            }
            foreach (var entry in entries) entry.Retire(destroy);
            retired = true;
        }

        internal IReadOnlyList<IReadOnlyDictionary<string, object>> Diagnostics()
            => entries.Select(entry => entry.Diagnostics()).ToArray();

        private sealed class Entry
        {
            internal readonly MeshRenderer Source;
            internal readonly List<Part> Parts = new List<Part>();
            private readonly PreparedMixedStaticProjection projection;
            private readonly OwnedRootShaderScope scope;
            private readonly MeshFilter filter;
            private readonly Mesh mesh;
            private readonly Mesh copySource;
            private readonly bool borrowEntireMesh;
            private readonly LoadedReadablePartitionMeshInput readableInput;
            private readonly MeshSnapshot snapshot;
            private readonly Material[] materials;
            private readonly List<Material> sourceMaterials = new List<Material>();
            private readonly Shader[] shaders;
            private readonly bool[] instancing;
            private readonly int[] currentSlots, ordinarySlots, overlayQueues;
            private readonly bool privateOverlay;
            private readonly HashSet<int> nativeSlots;
            private readonly Transform parent;
            private readonly bool enabled, receives, occlusion;
            private readonly ShadowCastingMode casting;
            private readonly LightProbeUsage probes;
            private readonly ReflectionProbeUsage reflections;
            private readonly MotionVectorGenerationMode motion;
            private readonly Transform anchor;
            private readonly GameObject proxy;
            private readonly Bounds bounds;
            private readonly int layer;
            private readonly uint mask;
            private bool originalForceOff;
            private int beforeCullCount, lastBeforeCull = -1, lastService = -1;

            internal Entry(PreparedMixedStaticProjection projection, OwnedRootShaderScope scope, Renderer renderer, Material[] materials,
                IReadOnlyDictionary<Material, PreviewMaterialPassSet> current)
            {
                this.projection = projection;
                this.scope = scope; Source = renderer as MeshRenderer;
                filter = Source ? Source.GetComponent<MeshFilter>() : null; mesh = filter ? filter.sharedMesh : null;
                this.materials = (Material[])materials.Clone(); shaders = materials.Select(material => material ? material.shader : null).ToArray();
                instancing = materials.Select(material => material && material.enableInstancing).ToArray();
                currentSlots = Enumerable.Range(0, materials.Length).Where(slot => materials[slot] && current.ContainsKey(materials[slot])).ToArray();
                ordinarySlots = Enumerable.Range(0, materials.Length).Except(currentSlots).ToArray();
                if (!Source || Source.GetType() != typeof(MeshRenderer) || !filter || !mesh)
                    throw new NotSupportedException("Mixed static slots require their exact original MeshRenderer, MeshFilter and mesh.");
                int submeshCount = mesh.subMeshCount;
                if (submeshCount == 0 || currentSlots.Length == 0 || materials.Length < submeshCount)
                    throw new NotSupportedException("Mixed static slots require complete original Materials for each submesh and at least one current slot.");
                int opaqueLimit = RenderQueueRange.opaque.upperBound;
                if (materials.Length > submeshCount) overlayQueues = new int[materials.Length];
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    if (!materials[slot] || !shaders[slot])
                        throw new NotSupportedException("Mixed static slots require complete original Materials and Shaders.");
                    int queue = materials[slot].renderQueue;
                    if (overlayQueues != null) overlayQueues[slot] = queue;
                    if (queue > opaqueLimit && (overlayQueues == null || slot < submeshCount - 1))
                        throw new NotSupportedException("Only the final submesh overlay may include a transparent Material.");
                }
                if (overlayQueues != null)
                {
                    bool pair = materials.Length - submeshCount == 1;
                    if (pair && (overlayQueues[submeshCount - 1] > opaqueLimit) == (overlayQueues[submeshCount] > opaqueLimit))
                        throw new NotSupportedException("A mixed static overlay requires one opaque and one transparent slot on the final submesh.");
                    // An ordinary native tail has the same layer requirements at length one
                    // as at length N. Keep other two-slot profiles on their existing owners.
                    bool nativeTail = currentSlots[currentSlots.Length - 1] == submeshCount - 1
                        && overlayQueues[submeshCount - 1] <= opaqueLimit
                        && scope.Mapping.TryGetValue(shaders[submeshCount], out var firstOverlay)
                        && projection.sourceBundle.Prepared.Source.NativeUrpCameraProofs.ContainsKey(firstOverlay);
                    if (!pair || nativeTail)
                    {
                        int queue = overlayQueues[submeshCount];
                        if (!nativeTail || queue < RenderQueueRange.transparent.lowerBound || queue > RenderQueueRange.transparent.upperBound)
                            throw new NotSupportedException("Final-submesh overlays require a current opaque base and ordinary overlays in one transparent queue.");
                        for (int slot = submeshCount; slot < materials.Length; slot++)
                            if (overlayQueues[slot] != queue || !scope.Mapping.TryGetValue(shaders[slot], out var report)
                                || !projection.sourceBundle.Prepared.Source.NativeUrpCameraProofs.ContainsKey(report)
                                || !PreparedNativeUrpCameraSlots.MatchesShader(shaders[slot]))
                                throw new NotSupportedException("Final-submesh overlays require exact native URP proofs in one transparent queue.");
                        if (!NativeStockDomain.Read().Includes(Source, materials, submeshCount))
                        {
                            // The original mesh, submesh order and layer stay intact. Select only
                            // the transparent helper for the existing private camera color pass.
                            if (currentSlots.Length != submeshCount)
                                throw new NotSupportedException("Private overlays cannot share an ordinary helper with a separate opaque slot.");
                            privateOverlay = true;
                            for (int slot = submeshCount; slot < materials.Length; slot++)
                                projection.overlays.Select(materials[slot], projection.sourceBundle);
                        }
                    }
                }
                foreach (int slot in currentSlots)
                {
                    var selected = current[materials[slot]];
                    RequirePreparedStaticRole(selected, materials[slot]);
                    if (instancing[slot] && !selected.Contracts[0].HasRetainedInstancingCapabilityProfile)
                        throw new NotSupportedException("A mixed static source instancing flag requires its prepared non-object-instanced execution capability.");
                }
                if (ordinarySlots.Any(slot => instancing[slot] || materials[slot].shader.passCount != 1))
                    throw new NotSupportedException("Mixed static ordinary companions require their complete non-instanced sole native pass.");
                // Each helper draws the exact same sole submesh. Borrow the immutable
                // source mesh, as the legacy single-submesh partition already does.
                borrowEntireMesh = overlayQueues != null && submeshCount == 1;
                if (!borrowEntireMesh && !mesh.isReadable)
                    readableInput = projection.sourceBundle.BindReadablePartitionMesh(scope, Source, filter, mesh, materials);
                copySource = readableInput?.Readable ?? mesh;
                nativeSlots = new HashSet<int>(currentSlots.Where(slot => current[materials[slot]].Contracts[0].NativeAuthoredCamera != null));
                snapshot = new MeshSnapshot(mesh);
                snapshot.Validate(copySource, snapshot.Submeshes, requireReadable: !borrowEntireMesh);
                parent = Source.transform.parent; enabled = Source.enabled; receives = Source.receiveShadows; casting = Source.shadowCastingMode;
                probes = Source.lightProbeUsage; reflections = Source.reflectionProbeUsage; motion = Source.motionVectorGenerationMode;
                occlusion = Source.allowOcclusionWhenDynamic; anchor = Source.probeAnchor; proxy = Source.lightProbeProxyVolumeOverride;
                bounds = Source.localBounds; layer = Source.gameObject.layer; mask = Source.renderingLayerMask;
                ValidateSource(0, false);
            }

            private static void RequirePreparedStaticRole(PreviewMaterialPassSet selected, Material material)
            {
                if (selected == null || selected.Source != material || selected.Contracts.Length != 1)
                    throw new NotSupportedException("A mixed static prepared slot requires its exact complete single-pass Material role.");
                var contract = selected.Contracts[0];
                if (contract.CurrentUrpForward?.UsesUnshadowedCurrentInputs == true && contract.NativeAuthoredCamera == null) return;
                if (contract.NativeAuthoredCamera == null || contract.CurrentUrpForward != null || !contract.NativeRendererPropertyBlocks
                    || contract.PassIndex != 0 || contract.PrimaryPassCount != 1 || !contract.HasNonInstancedViewer
                    || contract.Capture != null || contract.CurrentMonoLineDepth != null || contract.NativeReflection != null
                    || contract.PublishedCurrentRendererSlot != null || contract.ParticleRole != null
                    || contract.PreparedNamedCaptureSlot != null || contract.NativeScheduling != null || contract.NativeVariantSelection != null
                    || contract.TriangleGeometryStage || contract.Tessellation != null
                    || contract.RetainsOriginalInstancingCapability && !contract.HasPreparedNativeCameraStaticCapability
                    || contract.OriginalSpiInstancedCamera != null)
                    throw new NotSupportedException("A mixed static prepared slot needs its typed unshadowed current-forward or complete non-instanced native-authored vertex/fragment role."
                        + $" Material '{material.name}', Shader '{material.shader.name}'; native={contract.NativeAuthoredCamera != null}, current={contract.CurrentUrpForward != null},"
                        + $" propertyBlocks={contract.NativeRendererPropertyBlocks}, pass={contract.PassIndex}/{contract.PrimaryPassCount}, nonInstanced={contract.HasNonInstancedViewer},"
                        + $" capture={contract.Capture != null}, lineDepth={contract.CurrentMonoLineDepth != null}, reflection={contract.NativeReflection != null},"
                        + $" skinned={contract.PublishedCurrentRendererSlot != null}, particle={contract.ParticleRole != null}, namedCaptureSlot={contract.PreparedNamedCaptureSlot != null},"
                        + $" scheduling={contract.NativeScheduling != null}, variantSelection={contract.NativeVariantSelection != null}, geometry={contract.TriangleGeometryStage},"
                        + $" tessellation={contract.Tessellation != null}, retainedInstancing={contract.RetainsOriginalInstancingCapability},"
                        + $" preparedStaticCapability={contract.HasPreparedNativeCameraStaticCapability}, instancedCamera={contract.OriginalSpiInstancedCamera != null}.");
                contract.NativeAuthoredCamera.Validate(contract, material);
            }

            internal void ValidateSource(uint bit, bool permitDestroyed)
            {
                if (permitDestroyed && !Source) return;
                if (Source) Source.GetSharedMaterials(sourceMaterials);
                if (!scope.Root || !Source || !filter || !mesh || Source.GetComponent<MeshFilter>() != filter || filter.sharedMesh != mesh
                    || !Source.transform.IsChildOf(scope.Root.transform) || Source.transform.parent != parent
                    || !sourceMaterials.SequenceEqual(materials) || Source.enabled != enabled || Source.gameObject.layer != layer
                    || Source.receiveShadows != receives || Source.shadowCastingMode != casting || Source.lightProbeUsage != probes
                    || Source.reflectionProbeUsage != reflections || Source.motionVectorGenerationMode != motion
                    || Source.allowOcclusionWhenDynamic != occlusion || Source.probeAnchor != anchor || Source.lightProbeProxyVolumeOverride != proxy
                    || !Source.localBounds.Equals(bounds) || (Source.renderingLayerMask & ~bit) != (mask & ~bit)
                    || Source.HasPropertyBlock() || Source.additionalVertexStreams || Source.enlightenVertexStream || Source.isPartOfStaticBatch
                    || Source.gameObject.isStatic || Source.staticShadowCaster || Source.LODGroup || Source.GetComponentInParent<LODGroup>()
                    || Source.GetComponentInParent<SortingGroup>() || Source.GetComponent<TextMesh>() || Source.sortingLayerID != 0 || Source.sortingOrder != 0 || Source.rendererPriority != 0
                    || Source.lightmapIndex >= 0 || Source.realtimeLightmapIndex >= 0 || casting == ShadowCastingMode.ShadowsOnly)
                    throw new NotSupportedException("A mixed static source changed its exact original array, geometry, hierarchy, renderer flags or nonreserved mask.");
                for (int slot = 0; slot < materials.Length; slot++)
                    if (!materials[slot] || !shaders[slot] || materials[slot].shader != shaders[slot] || materials[slot].enableInstancing != instancing[slot]
                        || (overlayQueues == null ? materials[slot].renderQueue > RenderQueueRange.opaque.upperBound
                            : materials[slot].renderQueue != overlayQueues[slot]) || !scope.Mapping.ContainsKey(shaders[slot]))
                        throw new NotSupportedException("A mixed static source lost its original Material/Shader/report owner or render queue policy.");
                readableInput?.Validate();
                snapshot.Validate(mesh, snapshot.Submeshes, requireReadable: !borrowEntireMesh && readableInput == null);
                if (readableInput != null) snapshot.Validate(copySource, snapshot.Submeshes);
            }

            internal void Apply(uint bit, Action<Object> destroy, bool authoredForceOff)
            {
                originalForceOff = authoredForceOff;
                ValidateSource(bit, false);
                Source.forceRenderingOff = true;
                if (ordinarySlots.Length != 0) Parts.Add(new Part(this, ordinarySlots, false, bit, destroy));
                if (privateOverlay) projection.overlays.Bind(Parts[0].Renderer);
                foreach (int slot in currentSlots) Parts.Add(new Part(this, new[] { slot }, true, bit, destroy));
            }

            internal void PrepareBeforeCull(uint bit, bool exposeOrdinary)
            {
                MaintainSuppression(exposeOrdinary);
                Validate(bit, false); beforeCullCount++; lastBeforeCull = Time.frameCount;
            }
            internal void UpdateBeforeCull(bool exposeOrdinary)
            {
                MaintainSuppression(exposeOrdinary); beforeCullCount++; lastBeforeCull = Time.frameCount;
            }
            internal void Validate(uint bit, bool service)
            {
                ValidateSource(bit, false);
                if (!Source.forceRenderingOff) throw new NotSupportedException("A mixed static source lost whole-source suppression.");
                foreach (var part in Parts) part.Validate(bit);
                if (service)
                    RecordServiceFrame();
            }
            internal void RecordServiceFrame()
            {
                if (lastBeforeCull != Time.frameCount) throw new NotSupportedException("Mixed static projection has no actual same-frame pre-cull witness.");
                lastService = Time.frameCount;
            }
            internal void MaintainSuppression(bool exposeOrdinary)
            {
                if (Source) Source.forceRenderingOff = true;
                foreach (var part in Parts)
                    if (part.Renderer && !part.Current) part.Renderer.forceRenderingOff = originalForceOff || !exposeOrdinary;
            }
            internal void ValidatePartsForRetirement(uint bit)
            {
                if (Source)
                {
                    foreach (var part in Parts) part.Validate(bit);
                }
                else if (Parts.Any(part => part.Renderer))
                    throw new NotSupportedException("A static helper survived outside its destroyed source; retain ownership until it is restored or destroyed.");
            }
            internal void Retire(Action<Object> destroy)
            {
                foreach (var part in Parts) part.Retire(destroy);
                if (Source && Source.forceRenderingOff) Source.forceRenderingOff = originalForceOff;
            }
            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["SourceRendererId"] = Source ? Source.GetInstanceID() : 0, ["OriginalMeshId"] = mesh ? mesh.GetInstanceID() : 0,
                ["OriginalMaterialIds"] = materials.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["OriginalShaderIds"] = shaders.Select(shader => shader ? shader.GetInstanceID() : 0).ToArray(),
                ["OriginalArraysAndMeshPreserved"] = Source && filter && filter.sharedMesh == mesh && Source.sharedMaterials.SequenceEqual(materials),
                ["ReadableInput"] = readableInput?.Diagnostics(),
                ["SourceSuppressed"] = Source && Source.forceRenderingOff,
                ["BeforeNativeCullValidationCount"] = beforeCullCount, ["LastBeforeNativeCullFrame"] = lastBeforeCull,
                ["LastServiceValidationFrame"] = lastService, ["SlotMapping"] = overlayQueues == null ? "OneToOneOriginalSubmeshDescriptors" : "FinalSubmeshCrossQueueOverlay",
                ["Parts"] = Parts.Select(part => part.Diagnostics()).ToArray(), ["PixelParityQualified"] = false
            };

            internal sealed class Part
            {
                private readonly Entry source;
                private readonly int[] slots, sourceSubmeshes;
                private readonly SubMeshDescriptor[] descriptors;
                private readonly Mesh subset;
                private readonly MeshFilter filter;
                private readonly GameObject child;
                internal readonly MeshRenderer Renderer;
                internal readonly bool Current;
                private readonly bool nativeAuthored;
                private readonly Material[] originals;
                private long verifiedBytes;
                private OwnedRootShaderScope companionScope;
                internal void BindCompanionScope(OwnedRootShaderScope scope)
                {
                    if (!Current || companionScope != null || scope == null || !scope.Renderers.Contains(Renderer))
                        throw new NotSupportedException("A current slot helper must retain its one exact execution scope.");
                    companionScope = scope;
                }
                internal Part(Entry source, int[] slots, bool current, uint bit, Action<Object> destroy)
                {
                    this.source = source; this.slots = slots; Current = current;
                    nativeAuthored = current && slots.Length == 1 && source.nativeSlots.Contains(slots[0]);
                    // Parts keep source slot order, with every extra Material drawing the final source submesh.
                    sourceSubmeshes = slots;
                    int last = slots.Length - 1;
                    int finalSubmesh = source.snapshot.Submeshes.Length - 1;
                    if (slots[last] > finalSubmesh)
                    {
                        sourceSubmeshes = (int[])slots.Clone();
                        for (int index = last; index >= 0 && slots[index] > finalSubmesh; index--)
                            sourceSubmeshes[index] = finalSubmesh;
                    }
                    // Keep the complete Material run with one final descriptor. Unity supplies the repeated draws.
                    int descriptorCount = sourceSubmeshes.Length;
                    while (descriptorCount > 1 && sourceSubmeshes[descriptorCount - 2] == sourceSubmeshes[descriptorCount - 1])
                        descriptorCount--;
                    descriptors = new SubMeshDescriptor[descriptorCount];
                    for (int index = 0; index < descriptorCount; index++) descriptors[index] = source.snapshot.Submeshes[sourceSubmeshes[index]];
                    originals = slots.Select(slot => source.materials[slot]).ToArray();
                    try
                    {
                        if (source.borrowEntireMesh)
                        {
                            if (descriptors.Length != 1 || sourceSubmeshes[0] != 0)
                                throw new NotSupportedException("A shared static overlay helper must use the one complete original submesh.");
                            subset = source.mesh;
                            source.snapshot.Validate(subset, descriptors, requireReadable: false);
                        }
                        else
                        {
                            subset = Object.Instantiate(source.copySource); subset.hideFlags = HideFlags.HideAndDontSave;
                            ValidateCopyBuffers();
                            subset.SetSubMeshes(descriptors, MeshUpdateFlags.DontRecalculateBounds);
                            source.snapshot.Validate(subset, descriptors); VerifyStreams();
                        }
                        child = new GameObject("Owned prepared static slot partition") { hideFlags = HideFlags.HideAndDontSave, layer = source.layer };
                        child.SetActive(false); child.transform.SetParent(source.Source.transform, false);
                        filter = child.AddComponent<MeshFilter>(); filter.sharedMesh = subset;
                        Renderer = child.AddComponent<MeshRenderer>(); Renderer.sharedMaterials = originals;
                        source.projection.RegisterHelper(Renderer);
                        Renderer.shadowCastingMode = source.casting; Renderer.receiveShadows = source.receives;
                        Renderer.motionVectorGenerationMode = source.motion; Renderer.lightProbeUsage = source.probes;
                        Renderer.reflectionProbeUsage = source.reflections; Renderer.probeAnchor = source.anchor;
                        Renderer.lightProbeProxyVolumeOverride = source.proxy; Renderer.allowOcclusionWhenDynamic = source.occlusion;
                        Renderer.renderingLayerMask = source.Source.renderingLayerMask & ~bit; Renderer.localBounds = source.bounds;
                        Renderer.forceMeshLod = source.Source.forceMeshLod; Renderer.meshLodSelectionBias = source.Source.meshLodSelectionBias;
                        Renderer.SetShaderUserValue(source.Source.GetShaderUserValue());
                        Renderer.enabled = source.enabled; Renderer.forceRenderingOff = true;
                        source.ValidateSource(bit, false); child.SetActive(true);
                    }
                    catch { Retire(destroy); throw; }
                }
                private void ValidateCopyBuffers()
                {
                    using (var data = Mesh.AcquireReadOnlyMeshData(new[] { source.copySource, subset }))
                    {
                        int sourceIndices = data[0].GetIndexData<byte>().Length;
                        int copiedIndices = data[1].GetIndexData<byte>().Length;
                        int elementBytes = source.copySource.indexFormat == IndexFormat.UInt16 ? 2 : 4;
                        var sourceVertices = Enumerable.Range(0, source.copySource.vertexBufferCount).Select(stream => data[0].GetVertexData<byte>(stream).Length).ToArray();
                        var copiedVertices = Enumerable.Range(0, subset.vertexBufferCount).Select(stream => data[1].GetVertexData<byte>(stream).Length).ToArray();
                        if (sourceIndices % elementBytes != 0 || sourceIndices != copiedIndices || !sourceVertices.SequenceEqual(copiedVertices)
                            || source.snapshot.Submeshes.Any(part => part.indexStart < 0 || part.indexCount < 0
                                || (long)part.indexStart + part.indexCount > sourceIndices / elementBytes))
                            throw new NotSupportedException("A static partition needs complete readable source and clone buffers before selecting submeshes."
                                + $" Source index bytes={sourceIndices}, clone index bytes={copiedIndices}, index element bytes={elementBytes},"
                                + $" source vertex bytes=[{string.Join(",", sourceVertices)}], clone vertex bytes=[{string.Join(",", copiedVertices)}].");
                    }
                }
                private void VerifyStreams()
                {
                    using (var data = Mesh.AcquireReadOnlyMeshData(new[] { source.copySource, subset }))
                    {
                        var indices = data[0].GetIndexData<byte>(); EqualBytes(indices, data[1].GetIndexData<byte>()); verifiedBytes = indices.Length;
                        for (int stream = 0; stream < source.copySource.vertexBufferCount; stream++)
                        {
                            var vertices = data[0].GetVertexData<byte>(stream); EqualBytes(vertices, data[1].GetVertexData<byte>(stream), stream); verifiedBytes += vertices.Length;
                        }
                    }
                }
                private static void EqualBytes(NativeArray<byte> expected, NativeArray<byte> actual, int stream = -1)
                {
                    if (expected.Length != 0 && !expected.IsCreated || actual.Length != 0 && !actual.IsCreated)
                        throw new NotSupportedException($"Static subset {(stream < 0 ? "index" : "vertex stream " + stream)} CPU data is unavailable:"
                            + $" source bytes={expected.Length}, source accessible={expected.IsCreated}, clone bytes={actual.Length}, clone accessible={actual.IsCreated}.");
                    if (expected.Length != actual.Length) throw new NotSupportedException("Static subset stream length differs from its original.");
                    for (int index = 0; index < expected.Length; index++) if (expected[index] != actual[index])
                        throw new NotSupportedException("Static subset changed original vertex/index bytes.");
                }
                internal void Validate(uint bit)
                {
                    if (Current && companionScope != null) companionScope.ValidateOnlyRegisteredCurrentForwardChildren(Renderer);
                    else if (child && child.transform.childCount != 0)
                        throw new NotSupportedException("A static slot helper acquired an unowned child.");
                    if (!child || !Renderer || !filter || filter.sharedMesh != subset || child.transform.parent != source.Source.transform
                        || !child.activeSelf || child.layer != source.layer
                        || !child.transform.localPosition.Equals(Vector3.zero) || !child.transform.localRotation.Equals(Quaternion.identity)
                        || !child.transform.localScale.Equals(Vector3.one) || !Renderer.localToWorldMatrix.Equals(source.Source.localToWorldMatrix)
                        || Renderer.enabled != source.enabled || Renderer.HasPropertyBlock() || Renderer.additionalVertexStreams || Renderer.enlightenVertexStream
                        || Renderer.isPartOfStaticBatch || Renderer.gameObject.isStatic || Renderer.staticShadowCaster || Renderer.LODGroup
                        || Renderer.shadowCastingMode != source.casting || Renderer.receiveShadows != source.receives
                        || Renderer.motionVectorGenerationMode != source.motion || Renderer.lightProbeUsage != source.probes
                        || Renderer.reflectionProbeUsage != source.reflections || Renderer.probeAnchor != source.anchor
                        || Renderer.lightProbeProxyVolumeOverride != source.proxy || Renderer.allowOcclusionWhenDynamic != source.occlusion
                        || Renderer.forceMeshLod != source.Source.forceMeshLod || Renderer.meshLodSelectionBias != source.Source.meshLodSelectionBias
                        || Renderer.GetShaderUserValue() != source.Source.GetShaderUserValue()
                        || !Renderer.localBounds.Equals(source.bounds) || Renderer.lightmapIndex >= 0 || Renderer.realtimeLightmapIndex >= 0
                        || (Renderer.renderingLayerMask & ~bit) != (source.mask & ~bit))
                        throw new NotSupportedException("An exact owned static slot helper changed its geometry, transform, flags or nonreserved mask.");
                    source.snapshot.Validate(subset, descriptors, requireReadable: !source.borrowEntireMesh);
                }
                internal void Retire(Action<Object> destroy)
                {
                    if (child) child.SetActive(false);
                    if (Renderer) { Renderer.forceRenderingOff = true; Renderer.sharedMaterials = Array.Empty<Material>(); }
                    if (filter) filter.sharedMesh = null;
                    if (destroy != null) { if (child) destroy(child); if (subset && !source.borrowEntireMesh) destroy(subset); }
                }
                internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
                {
                    ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0, ["MeshId"] = subset ? subset.GetInstanceID() : 0,
                    ["Route"] = !Current ? "OrdinaryCompatibility" : nativeAuthored ? "PreparedNativeAuthored" : "PreparedCurrentForward",
                    ["Enabled"] = Renderer && Renderer.enabled, ["ActiveInHierarchy"] = Renderer && Renderer.gameObject.activeInHierarchy,
                    ["ForceRenderingOff"] = Renderer && Renderer.forceRenderingOff, ["RenderingLayerMask"] = Renderer ? Renderer.renderingLayerMask : 0u,
                    ["OriginalSlotIndices"] = slots, ["OriginalSubmeshIndices"] = sourceSubmeshes,
                    ["ProjectionSlotIndices"] = Enumerable.Range(0, slots.Length).ToArray(),
                    ["OriginalMaterialIds"] = originals.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                    ["AssignedMaterialIds"] = Renderer ? Renderer.sharedMaterials.Select(material => material ? material.GetInstanceID() : 0).ToArray() : Array.Empty<int>(),
                    ["CopiedStreamBytesVerifiedAtRegistration"] = verifiedBytes, ["StreamContentsCheckedPerFrame"] = false,
                    ["VertexStreamVerification"] = source.borrowEntireMesh ? "BorrowedExactOriginalMesh" : "ReadableSourceBytes",
                    ["SourceWorldMatrixExact"] = Renderer && source.Source && Renderer.localToWorldMatrix.Equals(source.Source.localToWorldMatrix)
                };
            }
        }

        private sealed class MeshSnapshot
        {
            internal readonly SubMeshDescriptor[] Submeshes;
            private readonly VertexAttributeDescriptor[] attributes;
            private readonly int[] strides, offsets;
            private readonly int vertices;
            private readonly IndexFormat format;
            private readonly Bounds bounds;
            internal MeshSnapshot(Mesh mesh)
            {
                vertices = mesh.vertexCount; format = mesh.indexFormat; bounds = mesh.bounds;
                Submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray();
                if (mesh.lodCount > 1 || Submeshes.Any(submesh => submesh.topology != MeshTopology.Triangles))
                    throw new NotSupportedException("Mixed static projection requires original triangle submeshes without mesh LODs.");
                attributes = mesh.GetVertexAttributes(); offsets = attributes.Select(attribute => mesh.GetVertexAttributeOffset(attribute.attribute)).ToArray();
                strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
            }
            internal void Validate(Mesh mesh, SubMeshDescriptor[] descriptors, bool requireReadable = true)
            {
                if (!mesh || requireReadable && !mesh.isReadable || mesh.lodCount > 1 || mesh.vertexCount != vertices || mesh.indexFormat != format
                    || !mesh.bounds.Equals(bounds) || mesh.vertexBufferCount != strides.Length || mesh.vertexAttributeCount != attributes.Length
                    || mesh.subMeshCount != descriptors.Length)
                    throw new NotSupportedException("Mixed static projection lost its exact original mesh metadata.");
                for (int index = 0; index < descriptors.Length; index++) if (!mesh.GetSubMesh(index).Equals(descriptors[index]))
                    throw new NotSupportedException("Mixed static projection changed an original submesh descriptor.");
                for (int index = 0; index < attributes.Length; index++)
                {
                    var attribute = attributes[index];
                    if (!mesh.HasVertexAttribute(attribute.attribute) || mesh.GetVertexAttributeFormat(attribute.attribute) != attribute.format
                        || mesh.GetVertexAttributeDimension(attribute.attribute) != attribute.dimension || mesh.GetVertexAttributeStream(attribute.attribute) != attribute.stream
                        || mesh.GetVertexAttributeOffset(attribute.attribute) != offsets[index])
                        throw new NotSupportedException("Mixed static projection changed an original vertex channel.");
                }
                for (int stream = 0; stream < strides.Length; stream++) if (mesh.GetVertexBufferStride(stream) != strides[stream])
                    throw new NotSupportedException("Mixed static projection changed an original stream stride.");
            }
        }
    }
}
