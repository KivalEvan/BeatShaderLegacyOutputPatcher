using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using UnityEngine;
using Unity.Collections;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Single-submesh overlays share their original mesh. One-to-one multi-submesh slots
    // use owned descriptor subsets so compacted material arrays keep their original geometry.
    internal sealed class MixedMaterialPartition
    {
        // Keep GPUDriven optional. Bind the exact enum once, then read the live setting without boxing.
        private static readonly Func<UniversalRenderPipelineAsset, bool> DrawerDisabled = BindDrawerCheck();
        private static Func<UniversalRenderPipelineAsset, bool> BindDrawerCheck()
        {
            var property = typeof(UniversalRenderPipelineAsset).GetProperty("gpuResidentDrawerMode");
            var type = property?.PropertyType;
            if (type == null || !type.IsEnum || type.FullName != "UnityEngine.Rendering.GPUResidentDrawerMode"
                || !Enum.IsDefined(type, "Disabled")) return null;
            var disabled = Enum.Parse(type, "Disabled");
            if (disabled.ToString() != "Disabled") return null;
            var asset = Expression.Parameter(typeof(UniversalRenderPipelineAsset));
            var test = Expression.Equal(Expression.Property(asset, property), Expression.Constant(disabled, type));
            return Expression.Lambda<Func<UniversalRenderPipelineAsset, bool>>(test, asset).Compile();
        }
        private readonly MeshRenderer source;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly SubMeshDescriptor[] submeshes, retainedSubmeshes, routedSubmeshes;
        private readonly VertexAttributeDescriptor[] vertexLayout;
        private readonly int[] vertexStrides, vertexOffsets;
        private readonly int vertexCount;
        private readonly IndexFormat indexFormat;
        private readonly Bounds meshBounds;
        private Mesh retainedMesh, routedMesh;
        private bool sourceMeshAssigned;
        private long clonedStreamBytes;
        private bool clonedStreamsVerified;
        private readonly uint reservedBit;
        private PreparedRegistrationValidation preparedValidation;
        internal void SetPreparedValidationState(PreparedRegistrationValidation validation) => preparedValidation = validation;
        private readonly Action<Object> destroyOwnedObject;
        private readonly Material[] originals;
        private readonly int[] routedIndices;
        private readonly int[] retainedIndices;
        private readonly Dictionary<Material, Shader> shaders = new Dictionary<Material, Shader>();
        private readonly Dictionary<Material, int> queuesAtCull = new Dictionary<Material, int>();
        private readonly List<Material> scratch = new List<Material>();
        private readonly int sourceId, meshId;
        private Material[] retained, routed;
        private GameObject child;
        private MeshFilter childFilter;
        private bool sourceAssigned;
        private bool activeAtCull;
        private Matrix4x4 matrixAtCull;
        private int lastValidationFrame = -1, lastSubmissionFrame = -1;
        private long submissionCandidates;

        internal MeshRenderer Source => source;
        internal MeshRenderer Proxy { get; private set; }
        internal int ConvertedSlotCount => routedIndices.Length;
        internal int RetainedSlotCount => retainedIndices.Length;
        internal bool Active => child && child.activeInHierarchy && Proxy && Proxy.enabled && !Proxy.forceRenderingOff;

        internal MixedMaterialPartition(Renderer renderer, Material[] materials, ISet<Shader> forwardShaders, uint reservedBit, Action<Object> destroyOwnedObject)
        {
            this.destroyOwnedObject = destroyOwnedObject ?? throw new ArgumentNullException(nameof(destroyOwnedObject));
            source = renderer as MeshRenderer;
            filter = source ? source.GetComponent<MeshFilter>() : null;
            mesh = filter ? filter.sharedMesh : null;
            this.reservedBit = reservedBit;
            originals = materials;
            routedIndices = Enumerable.Range(0, materials.Length).Where(i => materials[i] && forwardShaders.Contains(materials[i].shader)).ToArray();
            retainedIndices = Enumerable.Range(0, materials.Length).Where(i => !materials[i] || !forwardShaders.Contains(materials[i].shader)).ToArray();
            ValidateProfile();
            if (routedIndices.Length == 0 || retainedIndices.Length == 0 || materials.Any(m => !m || !m.shader || m.enableInstancing))
                throw new NotSupportedException("Mixed routing requires non-null material slots without material instancing, and both routed and retained slots.");
            sourceId = source.GetInstanceID(); meshId = mesh.GetInstanceID();
            if (mesh.subMeshCount > 1)
            {
                submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray();
                retainedSubmeshes = retainedIndices.Select(i => submeshes[i]).ToArray();
                routedSubmeshes = routedIndices.Select(i => submeshes[i]).ToArray();
                vertexLayout = mesh.GetVertexAttributes();
                vertexOffsets = vertexLayout.Select(a => mesh.GetVertexAttributeOffset(a.attribute)).ToArray();
                vertexStrides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
                vertexCount = mesh.vertexCount; indexFormat = mesh.indexFormat; meshBounds = mesh.bounds;
            }
        }

        internal static void ValidatePipeline()
        {
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (!asset || asset.supportsDynamicBatching || DrawerDisabled == null || !DrawerDisabled(asset))
                throw new NotSupportedException("Mixed routing requires native MeshRenderer lists with dynamic batching and GPU Resident Drawer disabled. The adapter does not change pipeline settings.");
        }

        private void ValidateProfile()
        {
            if (!source || !filter || !mesh || filter.sharedMesh != (sourceMeshAssigned ? retainedMesh : mesh) || mesh.lodCount > 1
                || !HasSupportedMeshShape() || source.isPartOfStaticBatch || source.gameObject.isStatic
                || source.staticShadowCaster || source.LODGroup || source.GetComponentInParent<LODGroup>()
                || source.GetComponentInParent<SortingGroup>() || source.sortingLayerID != 0 || source.sortingOrder != 0 || source.rendererPriority != 0
                || source.additionalVertexStreams || source.enlightenVertexStream || source.HasPropertyBlock()
                || source.lightmapIndex >= 0 || source.realtimeLightmapIndex >= 0 || source.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                throw new NotSupportedException("Mixed routing requires an unchanged, non-static triangle MeshRenderer with one submesh or readable one-to-one material/submesh slots, without mesh LODs, batching, LOD/sorting groups, custom sorting, lightmaps, additional streams, ShadowsOnly mode, or property blocks. Unregister before changing its profile.");
            if (submeshes != null)
            {
                ValidateMeshMetadata(mesh, submeshes);
                if (sourceMeshAssigned) ValidateMeshMetadata(retainedMesh, retainedSubmeshes);
            }
            if ((source.renderingLayerMask & reservedBit) != 0)
                throw new NotSupportedException("A mixed source renderer must not contain the reserved routing bit: its unchanged ForwardBase slots must remain outside the compatibility list.");
        }

        private bool HasSupportedMeshShape()
        {
            if (mesh.subMeshCount < 1 || (mesh.subMeshCount != 1 && (mesh.subMeshCount != originals.Length || !mesh.isReadable))) return false;
            for (int i = 0; i < mesh.subMeshCount; i++) if (mesh.GetTopology(i) != MeshTopology.Triangles) return false;
            return true;
        }

        internal void Apply(IReadOnlyDictionary<Material, Material> copies)
        {
            retained = retainedIndices.Select(i => copies.TryGetValue(originals[i], out var copy) ? copy : originals[i]).ToArray();
            routed = routedIndices.Select(i => copies.TryGetValue(originals[i], out var copy) ? copy : originals[i]).ToArray();
            foreach (var material in originals) shaders[material] = material.shader;
            foreach (var material in retained.Concat(routed)) shaders[material] = material.shader;
            child = new GameObject("Legacy shader material partition") { hideFlags = HideFlags.DontSave };
            child.SetActive(false);
            child.transform.SetParent(source.transform, false);
            child.transform.localPosition = Vector3.zero;
            child.transform.localRotation = Quaternion.identity;
            child.transform.localScale = Vector3.one;
            childFilter = child.AddComponent<MeshFilter>(); childFilter.sharedMesh = submeshes == null ? mesh : null;
            Proxy = child.AddComponent<MeshRenderer>(); Proxy.enabled = false;
            Proxy.sharedMaterials = routed;
            // Parenting can invoke consumer OnTransformChildrenChanged callbacks. Do not
            // overwrite an array or identity changed by that callback during application.
            ValidateProfile(); ValidateMaterials();
            if (!MaterialsEqual(source, originals))
                throw new NotSupportedException("The consumer changed a mixed source material array during child creation. Registration preserved that replacement array.");
            // Snapshot after parenting callbacks so accepted geometry is the current source.
            if (submeshes != null)
            {
                retainedMesh = CloneSubset(retainedSubmeshes);
                routedMesh = CloneSubset(routedSubmeshes);
                ValidateMeshMetadata(mesh, submeshes);
                VerifyClonedStreams();
            }
            if (routedMesh) childFilter.sharedMesh = routedMesh;
            // Mark ownership before the setter so rollback can inspect even a failed assignment.
            if (retainedMesh)
            {
                sourceMeshAssigned = true;
                filter.sharedMesh = retainedMesh;
            }
            sourceAssigned = true;
            source.sharedMaterials = retained;
            // Remain disabled until the target camera's pre-cull callback synchronizes state.
        }

        internal void ValidateOwnership()
        {
            if (preparedValidation?.RequiresStructuralValidation == false)
            {
                if (!source || !Proxy || !child)
                    throw new NotSupportedException("A registered mixed partition owner was released before retirement.");
                return;
            }
            ValidateProfile();
            if (!sourceAssigned || !child || !Proxy || !childFilter || childFilter.sharedMesh != (routedMesh ? routedMesh : mesh)
                || child.transform.parent != source.transform || !child.transform.localPosition.Equals(Vector3.zero)
                || !child.transform.localRotation.Equals(Quaternion.identity) || !child.transform.localScale.Equals(Vector3.one)
                || !MaterialsEqual(source, retained) || !MaterialsEqual(Proxy, routed) || Proxy.HasPropertyBlock()
                || Proxy.additionalVertexStreams || Proxy.enlightenVertexStream || Proxy.isPartOfStaticBatch
                || child.isStatic || Proxy.staticShadowCaster || Proxy.LODGroup
                || Proxy.sortingLayerID != 0 || Proxy.sortingOrder != 0 || Proxy.rendererPriority != 0
                || Proxy.lightmapIndex >= 0 || Proxy.realtimeLightmapIndex >= 0)
                throw new NotSupportedException("Mixed renderer partition ownership changed. Unregister before changing materials, mesh identity, property blocks, or the owned child.");
            if (submeshes != null) ValidateMeshMetadata(routedMesh, routedSubmeshes);
            ValidateMaterials();
        }

        private Mesh CloneSubset(SubMeshDescriptor[] descriptors)
        {
            var clone = Object.Instantiate(mesh);
            try
            {
                clone.hideFlags = HideFlags.HideAndDontSave;
                // SetSubMeshes replaces only descriptors. Reducing subMeshCount first
                // truncates the index buffer and can discard a selected later submesh.
                clone.SetSubMeshes(descriptors, MeshUpdateFlags.DontRecalculateBounds);
                ValidateMeshMetadata(clone, descriptors);
                return clone;
            }
            catch { destroyOwnedObject(clone); throw; }
        }

        private void ValidateMeshMetadata(Mesh candidate, SubMeshDescriptor[] expected)
        {
            if (!candidate || !candidate.isReadable || candidate.lodCount > 1 || candidate.subMeshCount != expected.Length
                || candidate.vertexCount != vertexCount || candidate.indexFormat != indexFormat || !candidate.bounds.Equals(meshBounds)
                || candidate.vertexAttributeCount != vertexLayout.Length || candidate.vertexBufferCount != vertexStrides.Length)
                throw new NotSupportedException("Mixed submesh partition mesh identity, descriptors or stream layout changed. Unregister before changing a registered mesh.");
            for (int i = 0; i < expected.Length; i++)
                if (!candidate.GetSubMesh(i).Equals(expected[i]))
                    throw new NotSupportedException("Mixed submesh partition no longer maps each original material slot to its exact submesh descriptor.");
            for (int i = 0; i < vertexLayout.Length; i++)
            {
                var attribute = vertexLayout[i];
                if (!candidate.HasVertexAttribute(attribute.attribute)
                    || candidate.GetVertexAttributeFormat(attribute.attribute) != attribute.format
                    || candidate.GetVertexAttributeDimension(attribute.attribute) != attribute.dimension
                    || candidate.GetVertexAttributeStream(attribute.attribute) != attribute.stream
                    || candidate.GetVertexAttributeOffset(attribute.attribute) != vertexOffsets[i])
                    throw new NotSupportedException("Mixed submesh partition vertex layout changed.");
            }
            for (int i = 0; i < vertexStrides.Length; i++)
                if (candidate.GetVertexBufferStride(i) != vertexStrides[i])
                    throw new NotSupportedException("Mixed submesh partition vertex stream stride changed.");
        }

        private void VerifyClonedStreams()
        {
            // Read-only native views verify CPU stream bytes after descriptor replacement;
            // they are not GPU readbacks. No stream is decoded, rewritten, or retained.
            using (var data = Mesh.AcquireReadOnlyMeshData(new[] { mesh, retainedMesh, routedMesh }))
            {
                var indices = data[0].GetIndexData<byte>();
                clonedStreamBytes = indices.Length;
                for (int copy = 1; copy < data.Length; copy++)
                {
                    if (!BytesEqual(indices, data[copy].GetIndexData<byte>()))
                        throw new NotSupportedException("Mixed submesh partition cloning changed the original index buffer.");
                    for (int stream = 0; stream < vertexStrides.Length; stream++)
                    {
                        var vertices = data[0].GetVertexData<byte>(stream);
                        if (!BytesEqual(vertices, data[copy].GetVertexData<byte>(stream)))
                            throw new NotSupportedException("Mixed submesh partition cloning changed an original vertex stream.");
                        if (copy == 1) clonedStreamBytes += vertices.Length;
                    }
                }
                clonedStreamBytes *= 2;
            }
            clonedStreamsVerified = true;
        }

        private static bool BytesEqual(NativeArray<byte> expected, NativeArray<byte> actual)
        {
            if (expected.Length != actual.Length) return false;
            for (int i = 0; i < expected.Length; i++) if (expected[i] != actual[i]) return false;
            return true;
        }

        private void ValidateMaterials()
        {
            foreach (var pair in shaders)
                if (!pair.Key || pair.Key.shader != pair.Value || pair.Key.enableInstancing)
                    throw new NotSupportedException("A mixed partition material/Shader identity or instancing state changed. Unregister and establish its verified report association again.");
            foreach (var material in routed)
                if (!material.shader.isSupported || !material.IsKeywordEnabled(SupportContract.Keyword))
                    throw new NotSupportedException("A routed mixed material has no enabled supported compatibility program.");
        }

        internal void Synchronize()
        {
            child.layer = source.gameObject.layer;
            Proxy.renderingLayerMask = source.renderingLayerMask | reservedBit;
            Proxy.shadowCastingMode = source.shadowCastingMode;
            Proxy.receiveShadows = source.receiveShadows;
            Proxy.motionVectorGenerationMode = source.motionVectorGenerationMode;
            Proxy.lightProbeUsage = source.lightProbeUsage;
            Proxy.reflectionProbeUsage = source.reflectionProbeUsage;
            Proxy.probeAnchor = source.probeAnchor;
            Proxy.lightProbeProxyVolumeOverride = source.lightProbeProxyVolumeOverride;
            Proxy.allowOcclusionWhenDynamic = source.allowOcclusionWhenDynamic;
            Proxy.forceMeshLod = source.forceMeshLod;
            Proxy.meshLodSelectionBias = source.meshLodSelectionBias;
            Proxy.SetShaderUserValue(source.GetShaderUserValue());
            Proxy.localBounds = source.localBounds;
            Proxy.bounds = source.bounds;
            Proxy.forceRenderingOff = source.forceRenderingOff;
            Proxy.enabled = source.enabled;
            matrixAtCull = source.localToWorldMatrix;
            activeAtCull = source.gameObject.activeInHierarchy;
            foreach (var material in shaders.Keys) queuesAtCull[material] = material.renderQueue;
            child.SetActive(true);
            lastValidationFrame = Time.frameCount;
        }

        internal void ValidateSynchronized()
        {
            if (preparedValidation?.RequiresStructuralValidation == false)
            {
                if (lastValidationFrame != Time.frameCount || !Proxy || !child)
                    throw new NotSupportedException("Mixed partition inputs have no live current-camera preparation.");
                return;
            }
            ValidateOwnership();
            foreach (var queue in queuesAtCull)
                if (queue.Key.renderQueue != queue.Value)
                    throw new NotSupportedException("A mixed material render queue changed after camera preparation. Unregister or update it before native culling, not during rendering.");
            if (lastValidationFrame != Time.frameCount || !child.activeSelf || child.layer != source.gameObject.layer
                || source.gameObject.activeInHierarchy != activeAtCull
                || !source.localToWorldMatrix.Equals(matrixAtCull) || !Proxy.bounds.Equals(source.bounds) || !Proxy.localBounds.Equals(source.localBounds)
                || Proxy.enabled != source.enabled || Proxy.forceRenderingOff != source.forceRenderingOff
                || Proxy.renderingLayerMask != (source.renderingLayerMask | reservedBit)
                || Proxy.shadowCastingMode != source.shadowCastingMode || Proxy.receiveShadows != source.receiveShadows
                || Proxy.motionVectorGenerationMode != source.motionVectorGenerationMode || Proxy.lightProbeUsage != source.lightProbeUsage
                || Proxy.reflectionProbeUsage != source.reflectionProbeUsage || Proxy.probeAnchor != source.probeAnchor
                || Proxy.lightProbeProxyVolumeOverride != source.lightProbeProxyVolumeOverride
                || Proxy.allowOcclusionWhenDynamic != source.allowOcclusionWhenDynamic || Proxy.forceMeshLod != source.forceMeshLod
                || Proxy.meshLodSelectionBias != source.meshLodSelectionBias || Proxy.GetShaderUserValue() != source.GetShaderUserValue())
                throw new NotSupportedException("Mixed renderer state changed after camera preparation, or the pre-cull callback did not run. No compatibility list can be submitted with stale partition state.");
        }

        internal void Disable()
        {
            if (Proxy) Proxy.enabled = false;
            if (child) child.SetActive(false);
        }

        internal void RecordSubmission(bool transparent)
        {
            lastSubmissionFrame = Time.frameCount;
            if (!Active) return;
            int candidates = 0;
            int opaqueUpperBound = RenderQueueRange.opaque.upperBound;
            foreach (var material in routed)
                if ((material.renderQueue > opaqueUpperBound) == transparent) candidates++;
            submissionCandidates += candidates;
        }

        internal string Restore()
        {
            // Destroy is deferred. Stop all possible draws before releasing any material copies.
            Disable();
            if (Proxy) { Proxy.sharedMaterials = new Material[0]; Proxy.renderingLayerMask = 0; }
            if (childFilter) childFilter.sharedMesh = null;
            destroyOwnedObject(child);
            string conflict = null;
            if (sourceAssigned && source)
            {
                if (MaterialsEqual(source, retained)) source.sharedMaterials = originals;
                else if (!MaterialsEqual(source, originals))
                    conflict = "Mixed source renderer " + sourceId + " changed its owned material array. Cleanup preserved the consumer's replacement array rather than overwriting it.";
            }
            if (sourceMeshAssigned && filter)
            {
                if (filter.sharedMesh == retainedMesh) filter.sharedMesh = mesh;
                else if (filter.sharedMesh != mesh)
                    conflict = (conflict == null ? "" : conflict + " ") + "Mixed source renderer " + sourceId
                        + " changed its owned mesh assignment. Cleanup preserved the consumer's replacement mesh rather than overwriting it.";
            }
            sourceAssigned = false; sourceMeshAssigned = false;
            destroyOwnedObject(retainedMesh);
            destroyOwnedObject(routedMesh);
            retainedMesh = null; routedMesh = null;
            return conflict;
        }

        private bool MaterialsEqual(Renderer renderer, Material[] expected)
        {
            if (!renderer || expected == null) return false;
            renderer.GetSharedMaterials(scratch);
            return scratch.SequenceEqual(expected);
        }

        private static IReadOnlyDictionary<string, object> Describe(SubMeshDescriptor descriptor) => new Dictionary<string, object>
        {
            ["IndexStart"] = descriptor.indexStart, ["IndexCount"] = descriptor.indexCount, ["BaseVertex"] = descriptor.baseVertex,
            ["FirstVertex"] = descriptor.firstVertex, ["VertexCount"] = descriptor.vertexCount, ["Topology"] = descriptor.topology.ToString(),
            ["BoundsCenter"] = new[] { descriptor.bounds.center.x, descriptor.bounds.center.y, descriptor.bounds.center.z },
            ["BoundsExtents"] = new[] { descriptor.bounds.extents.x, descriptor.bounds.extents.y, descriptor.bounds.extents.z }
        };

        internal IReadOnlyDictionary<string, object> Capture()
        {
            var slots = Enumerable.Range(0, originals.Length).Select(i =>
            {
                int routedIndex = Array.IndexOf(routedIndices, i);
                bool isRouted = routedIndex >= 0;
                int index = isRouted ? routedIndex : Array.IndexOf(retainedIndices, i);
                var assigned = isRouted ? routed : retained;
                var material = assigned == null ? originals[i] : assigned[index];
                return new Dictionary<string, object>
                {
                    ["OriginalSlotIndex"] = i, ["PartitionSlotIndex"] = index, ["SubmeshIndex"] = submeshes == null ? 0 : i,
                    ["OriginalSubmeshDescriptor"] = submeshes == null ? null : Describe(submeshes[i]),
                    ["PartitionSubmeshIndex"] = submeshes == null ? 0 : index,
                    ["Route"] = isRouted ? "NativeForwardBaseRendererList" : "RetainedStock",
                    ["RendererInstanceId"] = isRouted ? (Proxy ? Proxy.GetInstanceID() : 0) : sourceId,
                    ["OriginalMaterialInstanceId"] = originals[i] ? originals[i].GetInstanceID() : 0,
                    ["AssignedMaterialInstanceId"] = material ? material.GetInstanceID() : 0,
                    ["ShaderInstanceId"] = material && material.shader ? material.shader.GetInstanceID() : 0
                };
            }).ToArray();
            return new Dictionary<string, object>
            {
                ["SourceRendererInstanceId"] = sourceId, ["ProxyRendererInstanceId"] = Proxy ? Proxy.GetInstanceID() : 0,
                ["BorrowedMeshInstanceId"] = meshId, ["SubmeshCount"] = mesh ? mesh.subMeshCount : 0,
                ["GeometryLifetimePolicy"] = submeshes == null ? "BorrowedSingleSubmesh" : "ImmutableSnapshotUnregisterBeforeVertexOrIndexWrites",
                ["StreamContentsCheckedPerFrame"] = false,
                ["MeshMetadataCheckedPerFrame"] = submeshes != null,
                ["MeshPartitionMode"] = submeshes == null ? "SingleSubmeshOverlay" : "OneToOneSubmeshDescriptors",
                ["RetainedMeshInstanceId"] = retainedMesh ? retainedMesh.GetInstanceID() : meshId,
                ["RoutedMeshInstanceId"] = routedMesh ? routedMesh.GetInstanceID() : meshId,
                ["ClonedVertexAndIndexStreamBytes"] = clonedStreamBytes,
                ["ClonedStreamBytesVerifiedAtRegistration"] = clonedStreamsVerified,
                ["StreamVerificationScope"] = submeshes == null ? "BorrowedMeshNoCopy" : "CpuMeshDataAtRegistration",
                ["ConvertedSlotCount"] = ConvertedSlotCount, ["RetainedSlotCount"] = RetainedSlotCount,
                ["Active"] = Active, ["OwnedSlotArraysIntact"] = MaterialsEqual(source, retained) && MaterialsEqual(Proxy, routed),
                ["LastPreCullValidationFrame"] = lastValidationFrame, ["LastRendererListSubmissionFrame"] = lastSubmissionFrame,
                ["RendererListSlotCandidates"] = submissionCandidates, ["NativeDrawCountVerified"] = false, ["Slots"] = slots
            };
        }
    }
}
