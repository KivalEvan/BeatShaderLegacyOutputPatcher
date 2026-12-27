using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Unity;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    // One-shot framing of isolated static clones; renderer culling bounds and source assets remain authored.
    internal sealed class PreviewSkinnedGeometryFraming
    {
        private const int MaximumVertices = 131072;
        private const ulong MaximumIndices = 1048576;
        private const int MaximumSkinnedRenderers = 256;
        private const int MaximumBonesPerRenderer = 512;
        private const int MaximumTotalBones = 2048;
        private const int MaximumSlotsPerRenderer = 32;
        private const int MaximumTotalSlots = 4096;
        private readonly GameObject root;
        private readonly Owner[] owners;
        private readonly JObject diagnostics;
        private bool consumed;
        private sealed class Owner
        {
            internal SkinnedMeshRenderer Renderer, Source;
            internal Mesh Mesh;
            internal Transform RootBone, SourceRootBone;
            internal Transform[] Bones, SourceBones;
            internal Material[] SourceMaterials, RegisteredMaterials;
            internal Shader[] Shaders;
            internal UndisplacedShaderGeometryProof[] Proofs;
            internal ShaderConversionReport[] Reports;
            internal TransformState[] Transforms;
            internal int[] SourceCrcs, RegisteredCrcs;
            internal float[] BlendWeights, SourceBlendWeights;
            internal Bounds LocalBounds, SourceLocalBounds, MeshBounds;
            internal int VertexCount, SubMeshCount;
            internal bool Enabled, Active;
            internal Matrix4x4 Matrix;
        }
        private sealed class TransformState
        {
            private readonly Transform transform, parent;
            private readonly Vector3 position, scale;
            private readonly Quaternion rotation;
            internal TransformState(Transform transform)
            { this.transform = transform; parent = transform.parent; position = transform.localPosition;
                scale = transform.localScale; rotation = transform.localRotation; }
            internal bool Valid => transform && transform.parent == parent && transform.localPosition.Equals(position)
                && transform.localScale.Equals(scale) && transform.localRotation.Equals(rotation);
        }
        private PreviewSkinnedGeometryFraming(GameObject root, IEnumerable<Owner> owners, JObject diagnostics)
        { this.root = root; this.owners = owners.ToArray(); this.diagnostics = diagnostics; }

        internal static PreviewSkinnedGeometryFraming Prepare(GameObject root, GameObject sourcePrefab,
            IReadOnlyDictionary<Renderer, Renderer> origins, IReadOnlyDictionary<Shader, ShaderConversionReport> identities,
            IReadOnlyDictionary<ShaderConversionReport, UndisplacedShaderGeometryProof> proofs,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> colorCopies, JObject diagnostics)
        {
            var result = new JObject { ["basis"] = "AuthoredRendererBounds", ["applied"] = false };
            diagnostics["geometryFraming"] = result;
            if (root && NonRigidReason(root) is string producerReason)
            { result["unavailable"] = producerReason; return null; }
            if (!root || !sourcePrefab || origins == null || !IsIsolated(root)
                || (bool?)diagnostics["staticIsolation"]?["removalComplete"] != true) return null;
            var candidates = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
            long vertexBudget = 0; int boneBudget = 0, slotBudget = 0; ulong indexBudget = 0;
            bool budgetExceeded = candidates.Length > MaximumSkinnedRenderers;
            foreach (var renderer in candidates)
            {
                var mesh = renderer.sharedMesh; if (!mesh) continue;
                vertexBudget += mesh.vertexCount; boneBudget += mesh.bindposeCount; slotBudget += mesh.subMeshCount;
                if (mesh.vertexCount > MaximumVertices || mesh.bindposeCount > MaximumBonesPerRenderer || mesh.subMeshCount > MaximumSlotsPerRenderer
                    || vertexBudget > MaximumVertices || boneBudget > MaximumTotalBones || slotBudget > MaximumTotalSlots) { budgetExceeded = true; break; }
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                { indexBudget += mesh.GetIndexCount(submesh); if (indexBudget > MaximumIndices) { budgetExceeded = true; break; } }
                if (budgetExceeded) break;
            }
            result["budget"] = new JObject { ["maximumTotalVertices"] = MaximumVertices, ["maximumTotalIndices"] = (long)MaximumIndices,
                ["maximumRenderers"] = MaximumSkinnedRenderers, ["maximumTotalBones"] = MaximumTotalBones, ["maximumBonesPerRenderer"] = MaximumBonesPerRenderer,
                ["maximumTotalSlots"] = MaximumTotalSlots, ["maximumSlotsPerRenderer"] = MaximumSlotsPerRenderer };
            if (budgetExceeded)
            { result["unavailable"] = "Current skin framing exceeds its bounded one-shot geometry budget; all authored renderer bounds retained."; return null; }
            var owners = new List<Owner>();
            foreach (var renderer in candidates)
            {
                if (!origins.TryGetValue(renderer, out var original) || !(original is SkinnedMeshRenderer source)
                    || renderer.HasPropertyBlock() || source.HasPropertyBlock()
                    || !renderer.sharedMesh || renderer.sharedMesh != source.sharedMesh
                    || renderer.sharedMesh.vertexCount <= 0 || renderer.sharedMesh.vertexCount > MaximumVertices
                    || !Corresponds(sourcePrefab.transform, root.transform, source.transform, renderer.transform)) continue;
                var materials = renderer.sharedMaterials; var sourceMaterials = source.sharedMaterials;
                var bones = renderer.bones; var sourceBones = source.bones;
                if (materials.Length > MaximumSlotsPerRenderer || bones.Length > MaximumBonesPerRenderer || materials.Length != renderer.sharedMesh.subMeshCount || materials.Length != sourceMaterials.Length || materials.Length == 0
                    || bones.Length != sourceBones.Length || bones.Length != renderer.sharedMesh.bindposeCount
                    || !Corresponds(sourcePrefab.transform, root.transform, source.rootBone, renderer.rootBone)
                    || bones.Where((bone, index) => !Corresponds(sourcePrefab.transform, root.transform, sourceBones[index], bone)).Any()) continue;
                var reports = new List<ShaderConversionReport>(); var certificates = new List<UndisplacedShaderGeometryProof>();
                bool qualified = true;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    var material = materials[slot]; var sourceMaterial = sourceMaterials[slot];
                    PreviewMaterialColorCopy copy = null; if (material) colorCopies?.TryGetValue(material, out copy);
                    if (!material || !sourceMaterial || !material.shader || !sourceMaterial.shader || (copy?.Original ?? material) != sourceMaterial
                        || copy != null && copy.Material != material || material.shader != sourceMaterial.shader
                        || !identities.TryGetValue(material.shader, out var report) || !proofs.TryGetValue(report, out var proof) || proof == null || !proof.Matches(report))
                    { qualified = false; break; }
                    reports.Add(report); certificates.Add(proof);
                }
                if (!qualified) continue;
                var transforms = bones.Concat(new[] { renderer.transform, renderer.rootBone, root.transform }).Where(t => t)
                    .SelectMany(t => Ancestors(t, root.transform)).Distinct()
                    .Concat(sourceBones.Concat(new[] { source.transform, source.rootBone, sourcePrefab.transform }).Where(t => t)
                        .SelectMany(t => Ancestors(t, sourcePrefab.transform))).Distinct().Select(t => new TransformState(t)).ToArray();
                owners.Add(new Owner { Renderer = renderer, Source = source, Mesh = renderer.sharedMesh,
                    RootBone = renderer.rootBone, SourceRootBone = source.rootBone, Bones = bones, SourceBones = sourceBones, SourceMaterials = sourceMaterials,
                    Shaders = materials.Select(m => m.shader).ToArray(), Proofs = certificates.ToArray(), Reports = reports.ToArray(),
                    Transforms = transforms,
                    SourceCrcs = sourceMaterials.Select(m => m.ComputeCRC()).ToArray(), BlendWeights = BlendWeights(renderer), SourceBlendWeights = BlendWeights(source),
                    LocalBounds = renderer.localBounds, SourceLocalBounds = source.localBounds, MeshBounds = renderer.sharedMesh.bounds,
                    VertexCount = renderer.sharedMesh.vertexCount, SubMeshCount = renderer.sharedMesh.subMeshCount, Enabled = renderer.enabled, Active = renderer.gameObject.activeInHierarchy });
            }
            result["qualifiedSkinnedRendererCount"] = owners.Count;
            return owners.Count == 0 ? null : new PreviewSkinnedGeometryFraming(root, owners, result);
        }
        internal void ConfirmRegisteredOwners()
        {
            foreach (var owner in owners)
            {
                // Registration is synchronous on Unity's thread. Only its same-slot, same-Shader copies may replace the already proved source slots.
                if (!Valid(owner, false)) continue;
                var materials = owner.Renderer.sharedMaterials;
                if (materials.Length != owner.Shaders.Length || materials.Where((m, i) => !m || m.shader != owner.Shaders[i]).Any()) continue;
                owner.RegisteredMaterials = materials;
                owner.RegisteredCrcs = materials.Select(m => m.ComputeCRC()).ToArray();
            }
            diagnostics["registeredSkinnedRendererCount"] = owners.Count(owner => owner.RegisteredMaterials != null);
        }
        internal bool TryFit(Transform wrapper, float size, Vector3 target, out Bounds framed)
        {
            framed = default(Bounds);
            if (consumed || !root || !wrapper || !root.transform.IsChildOf(wrapper) || !IsIsolated(root)) return false;
            if (NonRigidReason(root) is string producerReason)
            { diagnostics["unavailable"] = producerReason; return false; }
            consumed = true; diagnostics["consumed"] = true;
            var localBounds = new Dictionary<Renderer, Bounds>(); var receipts = new JArray();
            foreach (var owner in owners)
            {
                if (owner.RegisteredMaterials == null || !Valid(owner, true)) continue;
                var temporary = new Mesh { name = "Preview current skin framing", hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    owner.Matrix = owner.Renderer.localToWorldMatrix;
                    var toWrapper = wrapper.worldToLocalMatrix;
                    if (!Finite(owner.Matrix) || !Finite(toWrapper) || !Finite(wrapper.localToWorldMatrix.determinant)
                        || wrapper.localToWorldMatrix.determinant == 0) continue;
                    // Unity's true overload compensates renderer scale. Apply localToWorld once to those renderer-local positions.
                    owner.Renderer.BakeMesh(temporary, true);
                    if (temporary.vertexCount != owner.Mesh.vertexCount || temporary.vertexCount > MaximumVertices)
                    { diagnostics["unavailable"] = "BakeMesh count differs from its bounded exact source owner; all authored renderer bounds retained."; return false; }
                    var vertices = new List<Vector3>(temporary.vertexCount); temporary.GetVertices(vertices);
                    if (vertices.Count == 0 || vertices.Count != temporary.vertexCount) continue;
                    var bounds = new Bounds(); bool finite = true;
                    for (int index = 0; index < vertices.Count; index++)
                    {
                        var point = toWrapper.MultiplyPoint3x4(owner.Matrix.MultiplyPoint3x4(vertices[index]));
                        if (!Finite(vertices[index]) || !Finite(point)) { finite = false; break; }
                        if (index == 0) bounds = new Bounds(point, Vector3.zero); else bounds.Encapsulate(point);
                    }
                    if (!finite || !Valid(owner, true) || !owner.Renderer.localToWorldMatrix.Equals(owner.Matrix)) continue;
                    localBounds.Add(owner.Renderer, bounds);
                    receipts.Add(new JObject { ["rendererId"] = owner.Renderer.GetInstanceID(), ["meshId"] = owner.Mesh.GetInstanceID(),
                        ["vertexCount"] = vertices.Count, ["slotCount"] = owner.Shaders.Length,
                        ["programIdentities"] = new JArray(owner.Proofs.SelectMany(p => p.ProgramIdentities).Distinct()),
                        ["wrapperLocalBounds"] = Info(bounds) });
                }
                catch (UnityException failure)
                { diagnostics["error"] = "Optional current-skin readback failed: " + failure.Message; return false; }
                finally { Object.Destroy(temporary); }
            }
            diagnostics["capturedSkinnedRendererCount"] = localBounds.Count;
            if (localBounds.Count == 0) return false;
            var before = PreviewBounds.Active(root, localBounds, wrapper);
            float dimension = Mathf.Max(before.size.x, Mathf.Max(before.size.y, before.size.z));
            float factor = size / dimension;
            if (!Finite(factor) || factor <= 0 || !Finite(target)) return false;
            var position = wrapper.localPosition; var scale = wrapper.localScale; bool applied = false;
            try
            {
                wrapper.localScale *= factor;
                if (!Finite(wrapper.localScale)) return false;
                var scaled = PreviewBounds.Active(root, localBounds, wrapper);
                var nextPosition = wrapper.position + target - scaled.center;
                if (!Finite(nextPosition)) return false;
                wrapper.position = nextPosition;
                framed = PreviewBounds.Active(root, localBounds, wrapper);
                if (!Finite(framed.center) || !Finite(framed.size)) return false;
                diagnostics["basis"] = "CertifiedCurrentSkinnedGeometryWithAuthoredOtherRendererBounds";
                diagnostics["applied"] = true; diagnostics["bakeMeshUseScale"] = true;
                diagnostics["boundsBeforeRefit"] = Info(before); diagnostics["boundsAfterRefit"] = Info(framed);
                diagnostics["owners"] = receipts;
                applied = true; return true;
            }
            finally { if (!applied) { wrapper.localPosition = position; wrapper.localScale = scale; } }
        }
        private bool Valid(Owner owner, bool registered)
        {
            if (!root || !IsIsolated(root) || NonRigidReason(root) != null || !owner.Renderer || !owner.Source || !owner.Mesh
                || owner.Renderer.HasPropertyBlock() || owner.Source.HasPropertyBlock()
                || owner.Renderer.sharedMesh != owner.Mesh || owner.Source.sharedMesh != owner.Mesh
                || owner.Renderer.rootBone != owner.RootBone || owner.Source.rootBone != owner.SourceRootBone || owner.Renderer.enabled != owner.Enabled
                || owner.Renderer.gameObject.activeInHierarchy != owner.Active || !owner.Renderer.localBounds.Equals(owner.LocalBounds)
                || !owner.Renderer.bones.SequenceEqual(owner.Bones) || !owner.Source.bones.SequenceEqual(owner.SourceBones)
                || !owner.Source.sharedMaterials.SequenceEqual(owner.SourceMaterials) || !BlendWeights(owner.Renderer).SequenceEqual(owner.BlendWeights)
                || !BlendWeights(owner.Source).SequenceEqual(owner.SourceBlendWeights)
                || !owner.Source.localBounds.Equals(owner.SourceLocalBounds) || !owner.Mesh.bounds.Equals(owner.MeshBounds)
                || owner.Mesh.vertexCount != owner.VertexCount || owner.Mesh.subMeshCount != owner.SubMeshCount) return false;
            if (owner.Transforms.Any(state => !state.Valid)) return false;
            for (int slot = 0; slot < owner.SourceMaterials.Length; slot++)
                if (!owner.SourceMaterials[slot] || !owner.Shaders[slot] || owner.SourceMaterials[slot].shader != owner.Shaders[slot]
                    || owner.SourceMaterials[slot].ComputeCRC() != owner.SourceCrcs[slot] || !owner.Proofs[slot].Matches(owner.Reports[slot])) return false;
            if (!registered) return true;
            var materials = owner.Renderer.sharedMaterials;
            return materials.SequenceEqual(owner.RegisteredMaterials) && materials.Select((m, i) => m && m.shader == owner.Shaders[i]
                && m.ComputeCRC() == owner.RegisteredCrcs[i]).All(value => value);
        }
        private static string NonRigidReason(GameObject root)
        {
            if (root.GetComponentsInChildren<ParticleSystem>(true).Any(system => system.gameObject.activeInHierarchy
                && (system.isPlaying || system.particleCount != 0)))
                return "Playing or live particle geometry cannot be moved by a late wrapper refit; authored renderer bounds retained.";
            if (root.GetComponentsInChildren<LineRenderer>(true).Any(line => line.enabled && line.gameObject.activeInHierarchy
                && line.useWorldSpace && line.positionCount != 0))
                return "World-space line geometry is not rigidly owned by the wrapper; authored renderer bounds retained.";
            // Native TrailRenderer history is in world space, including retained points after emission stops.
            if (root.GetComponentsInChildren<TrailRenderer>(true).Any(trail => trail.enabled && trail.gameObject.activeInHierarchy
                && (trail.emitting || trail.positionCount != 0)))
                return "Emitting or retained world-space trail geometry cannot be refitted with the wrapper; authored renderer bounds retained.";
            return null;
        }
        private static bool IsIsolated(GameObject root) => !root.GetComponentsInChildren<Behaviour>(true).Any(b => b && b.enabled)
            && !root.GetComponentsInChildren<Cloth>(true).Any(c => c.enabled)
            && !root.GetComponentsInChildren<Rigidbody>(true).Any(body => !body.isKinematic || body.detectCollisions);
        private static float[] BlendWeights(SkinnedMeshRenderer renderer) => Enumerable.Range(0, renderer.sharedMesh.blendShapeCount)
            .Select(renderer.GetBlendShapeWeight).ToArray();
        private static IEnumerable<Transform> Ancestors(Transform value, Transform root)
        { for (var current = value; current; current = current.parent) { yield return current; if (current == root) yield break; } }
        private static bool Corresponds(Transform sourceRoot, Transform cloneRoot, Transform source, Transform clone)
        {
            if (!source || !clone) return !source && !clone;
            var path = new Stack<int>(); var current = source;
            while (current != sourceRoot) { if (!current.parent) return false; path.Push(current.GetSiblingIndex()); current = current.parent; }
            current = cloneRoot;
            foreach (int index in path) { if (!current || index >= current.childCount) return false; current = current.GetChild(index); }
            return current == clone;
        }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        private static bool Finite(Matrix4x4 value) { for (int i = 0; i < 16; i++) if (!Finite(value[i])) return false; return true; }
        internal static JObject Info(Bounds value) => new JObject { ["center"] = new JArray(value.center.x, value.center.y, value.center.z),
            ["size"] = new JArray(value.size.x, value.size.y, value.size.z) };
    }
}
