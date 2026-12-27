using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Suppression/ownership only. No deferred Shader role or input producer is fulfilled here.
    internal sealed class PreparedDormantStaticScope
    {
        internal enum DeferralCause { InactiveDescendant, DisabledRenderer, EmptyGeometry, UnassignedMesh }
        private readonly GameObject root;
        private readonly PreparedDormantTransformPolicy transformPolicy;
        private readonly Dictionary<Renderer, Entry> entries = new Dictionary<Renderer, Entry>();
        private readonly Dictionary<Mesh, MeshState> meshes = new Dictionary<Mesh, MeshState>();
        private readonly Dictionary<Material, MaterialState> materials = new Dictionary<Material, MaterialState>();
        private readonly Dictionary<Transform, TransformState> transforms = new Dictionary<Transform, TransformState>();
        private readonly List<Material> scratchMaterials = new List<Material>();
        private uint reservedBit;
        private bool applied, retired, retirementRequested;
        private string rejection;
        private int beforeCullCount, lastBeforeCullFrame = -1, lastServiceFrame = -1;
        internal PreparedDormantStaticScope(GameObject root) : this(root, PreparedDormantTransformPolicy.Fixed) { }
        internal PreparedDormantStaticScope(GameObject root, PreparedDormantTransformPolicy transformPolicy)
        { this.root = root; this.transformPolicy = transformPolicy; }
        internal int Count => entries.Count;
        internal bool HasPendingRestoration => applied && !retired && retirementRequested;
        internal bool Contains(Renderer renderer) => entries.ContainsKey(renderer);
        internal bool ContainsNonemptyMesh(Renderer renderer)
            => entries.TryGetValue(renderer, out var entry) && entry.Mesh != null && !IsEmptyMesh(entry.Mesh);
        internal bool OwnsSuppressed(Renderer renderer) => applied && !retired && root && entries.TryGetValue(renderer, out var entry)
            && entry.Renderer && entry.Renderer.forceRenderingOff && entry.StillNonDrawing(root.transform);

        internal bool TryCapture(Renderer candidate, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping, bool allowDisabledRenderer,
            bool allowEmptyGeometry = false)
        {
            if (applied || retired) throw new InvalidOperationException("Dormant descendant preparation is already sealed.");
            if (!root || !candidate) return false;
            var meshRenderer = candidate as MeshRenderer;
            var trailRenderer = candidate as TrailRenderer;
            if (meshRenderer == null && trailRenderer == null) return false;
            var chain = new List<Transform>(); var current = candidate.transform;
            while (current && current != root.transform) { chain.Add(current); current = current.parent; }
            if (!current || chain.Count == 0) return false;
            bool inactiveDescendant = chain.Any(node => !node.gameObject.activeSelf);
            MeshFilter filter = null; Mesh mesh = null;
            if (meshRenderer != null)
            {
                filter = meshRenderer.GetComponent<MeshFilter>(); mesh = filter ? filter.sharedMesh : null;
                // A live MeshFilter with no Mesh is a valid non-drawing owner. A
                // missing filter or destroyed Unity object cannot prove this role.
                if (!filter || !mesh && !(allowEmptyGeometry && ReferenceEquals(mesh, null))
                    || meshRenderer.additionalVertexStreams || meshRenderer.enlightenVertexStream) return false;
            }
            else if (!inactiveDescendant) return false;
            // Suppression-only TrailRenderers do not consume property overrides and are
            // never drawn; live trails report HasPropertyBlock() true even with built-in Shaders.
            if (candidate.GetComponent<TextMesh>() || candidate.isPartOfStaticBatch || candidate.GetComponentInParent<LODGroup>()
                || candidate.GetComponentInParent<SortingGroup>() || meshRenderer != null && candidate.HasPropertyBlock()) return false;
            DeferralCause cause;
            if (meshRenderer != null && ReferenceEquals(mesh, null)) cause = DeferralCause.UnassignedMesh;
            else if (inactiveDescendant) cause = DeferralCause.InactiveDescendant;
            else if (meshRenderer != null && allowDisabledRenderer && !candidate.enabled) cause = DeferralCause.DisabledRenderer;
            else if (meshRenderer != null && allowEmptyGeometry && IsEmptyMesh(mesh)) cause = DeferralCause.EmptyGeometry;
            else return false;
            var slots = candidate.sharedMaterials;
            if (slots.Length == 0) return false;
            if (meshRenderer != null)
            {
                if (mesh && slots.Length < mesh.subMeshCount || slots.Any(material => !material || !material.shader
                    || !mapping.TryGetValue(material.shader, out var report) || report == null)) return false;
            }
            else if (slots.Any(material => !material || !material.shader)) return false;
            // An inactive TrailRenderer is suppression-only; a built-in or otherwise
            // unmapped Shader stays pinned by identity without claiming a report.
            var reports = slots.Select(material => mapping.TryGetValue(material.shader, out var report) ? report : null)
                .Where(report => report != null).ToArray();
            if (mesh != null && !meshes.ContainsKey(mesh)) meshes.Add(mesh, new MeshState(mesh));
            for (int index = 0; index < slots.Length; index++)
                if (!materials.ContainsKey(slots[index])) materials.Add(slots[index], new MaterialState(slots[index]));
            bool requireExactTransform = transformPolicy == PreparedDormantTransformPolicy.Fixed && cause != DeferralCause.EmptyGeometry;
            foreach (var node in chain)
            {
                if (!transforms.TryGetValue(node, out var state))
                    transforms.Add(node, new TransformState(node, requireExactTransform));
                else if (requireExactTransform) state.RequireExactTransform();
            }
            entries.Add(candidate, new Entry(candidate, meshRenderer, filter, mesh, slots, reports, chain.ToArray(), cause));
            return true;
        }

        private static bool IsEmptyMesh(Mesh mesh)
        {
            if (!mesh || mesh.vertexCount != 0) return false;
            for (int index = 0; index < mesh.subMeshCount; index++) if (mesh.GetIndexCount(index) != 0) return false;
            return true;
        }

        internal void Apply(IReadOnlyDictionary<Renderer, bool> authoredForceOff, uint bit)
        {
            if (applied || retired) throw new InvalidOperationException("Dormant descendant suppression was already applied or retired.");
            if (!root || !root.scene.IsValid()) throw new NotSupportedException("Dormant suppression requires a genuine owned scene clone.");
            if (authoredForceOff == null) throw new ArgumentNullException(nameof(authoredForceOff));
            reservedBit = bit; ValidateSources(false);
            foreach (var entry in entries.Values)
            {
                if (!authoredForceOff.ContainsKey(entry.Renderer) || entry.Renderer.forceRenderingOff != entry.PreparedForceOff)
                    throw new NotSupportedException("Dormant descendant visibility changed before ownership was applied.");
                entry.AuthoredForceOff = authoredForceOff[entry.Renderer];
            }
            applied = true;
            foreach (var entry in entries.Values) entry.Renderer.forceRenderingOff = true;
        }

        internal void MaintainSuppression()
        {
            if (!applied || retired) return;
            foreach (var entry in entries.Values) if (entry.Renderer) entry.Renderer.forceRenderingOff = true;
        }

        internal void Validate(bool beforeNativeCull) => Validate(beforeNativeCull, structural: true);

        internal void Validate(bool beforeNativeCull, bool structural)
        {
            if (entries.Count == 0) return;
            try
            {
                if (rejection != null) throw new NotSupportedException(rejection);
                if (!applied || retired) throw new NotSupportedException("Dormant descendant suppression is not owned by this registration.");
                if (structural) ValidateSources(true);
                else
                {
                    if (!root) throw new NotSupportedException("The dormant descendant root was destroyed before retirement.");
                    foreach (var state in transforms.Values) state.ValidateActivity();
                    foreach (var entry in entries.Values) entry.ValidateNonDrawing(root.transform);
                }
                if (beforeNativeCull) { beforeCullCount++; lastBeforeCullFrame = Time.frameCount; }
                else lastServiceFrame = Time.frameCount;
            }
            catch (NotSupportedException failure)
            {
                if (rejection == null) rejection = failure.Message;
                MaintainSuppression();
                throw;
            }
        }

        private void ValidateSources(bool requireSuppression)
        {
            if (!root) throw new NotSupportedException("The dormant descendant root was destroyed before retirement.");
            foreach (var state in transforms.Values) state.Validate();
            foreach (var state in meshes.Values) state.Validate();
            foreach (var state in materials.Values) state.Validate();
            foreach (var entry in entries.Values) entry.Validate(root.transform, reservedBit, requireSuppression, scratchMaterials);
        }

        internal void RequireSafeRetirement()
        {
            if (retired || !applied) return;
            retirementRequested = true;
            foreach (var entry in entries.Values)
                if (entry.Renderer && (!root || !entry.WithinRoot(root.transform)
                    || root.activeInHierarchy && !entry.StillNonDrawing(root.transform)))
                {
                    if (rejection == null) rejection = "A deferred renderer remains activated or detached during retirement; restore safe inactivity/ownership or destroy it before retrying cleanup.";
                    MaintainSuppression();
                    throw new NotSupportedException(rejection);
                }
        }

        internal void Retire()
        {
            if (retired) return;
            RequireSafeRetirement();
            if (applied)
                foreach (var entry in entries.Values)
                    if (entry.Renderer && entry.Renderer.forceRenderingOff) entry.Renderer.forceRenderingOff = entry.AuthoredForceOff;
            retired = true;
        }

        internal IReadOnlyList<IReadOnlyDictionary<string, object>> Diagnostics()
            => entries.Values.Select(entry => (IReadOnlyDictionary<string, object>)new Dictionary<string, object>
            {
                ["RendererId"] = entry.Renderer ? entry.Renderer.GetInstanceID() : 0,
                ["MeshId"] = entry.Mesh ? entry.Mesh.GetInstanceID() : 0,
                ["VertexCount"] = entry.Mesh ? entry.Mesh.vertexCount : -1,
                ["SubmeshCount"] = entry.Mesh ? entry.Mesh.subMeshCount : -1,
                ["IndexCounts"] = entry.Mesh ? Enumerable.Range(0, entry.Mesh.subMeshCount).Select(index => entry.Mesh.GetIndexCount(index)).ToArray() : Array.Empty<uint>(),
                ["MaterialIds"] = entry.Materials.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["ShaderPathIds"] = entry.Reports.Select(report => report.ShaderPathId).ToArray(),
                ["SerializedFiles"] = entry.Reports.Select(report => report.SerializedFile).ToArray(),
                ["InactiveAncestorIds"] = entry.Ancestors.Where(node => node && !node.gameObject.activeSelf).Select(node => node.GetInstanceID()).ToArray(),
                ["RecordedInactiveAncestorIds"] = entry.InactiveIds,
                ["DeferralCause"] = entry.Cause.ToString(),
                ["LocalTransformPolicy"] = transformPolicy.ToString(),
                ["OriginalRendererEnabled"] = entry.Enabled,
                ["CurrentRendererEnabled"] = entry.Renderer && entry.Renderer.enabled,
                ["BeforeNativeCullValidationCount"] = beforeCullCount, ["LastBeforeNativeCullFrame"] = lastBeforeCullFrame,
                ["LastServiceValidationFrame"] = lastServiceFrame,
                ["Suppressed"] = entry.Renderer && entry.Renderer.forceRenderingOff,
                ["Rejection"] = rejection, ["PendingRestoration"] = HasPendingRestoration, ["DeferredDrawSupplied"] = false, ["CompleteOriginalShaderFulfilled"] = false,
                ["FullReportRequirementsPreserved"] = true,
                ["DeferredRoles"] = entry.Reports.Distinct().Select(report => new
                    { report.SerializedFile, report.ShaderPathId, RequirementCount = report.RuntimeRequirements.Count,
                        BufferPlanCount = report.RuntimeBufferPlans.Count,
                        UnfulfilledKinds = report.RuntimeRequirements.Select(requirement => requirement.Kind).Distinct(StringComparer.Ordinal).ToArray() }).ToArray(),
                ["ImmutableMeshDataOwnershipRequired"] = true, ["MeshByteEditsObserved"] = false
            }).ToArray();

        private sealed class Entry
        {
            internal readonly Renderer Renderer;
            private readonly MeshRenderer meshRenderer;
            internal readonly Mesh Mesh;
            internal readonly Material[] Materials;
            internal readonly ShaderConversionReport[] Reports;
            internal readonly Transform[] Ancestors;
            internal readonly int[] InactiveIds;
            internal readonly bool PreparedForceOff;
            internal readonly bool Enabled;
            internal readonly DeferralCause Cause;
            internal bool AuthoredForceOff;
            private readonly MeshFilter filter;
            private readonly bool receives, occlusion;
            private readonly ShadowCastingMode casting;
            private readonly LightProbeUsage probes;
            private readonly ReflectionProbeUsage reflections;
            private readonly MotionVectorGenerationMode motion;
            private readonly Transform anchor;
            private readonly GameObject proxy;
            private readonly int layer, lightmap, realtimeLightmap, sortingLayer, sortingOrder, priority;
            private readonly uint mask;
            private readonly Bounds localBounds;
            private readonly Vector4 lightmapScale, realtimeScale;
            internal Entry(Renderer renderer, MeshRenderer meshRenderer, MeshFilter filter, Mesh mesh, Material[] slots, ShaderConversionReport[] reports, Transform[] ancestors, DeferralCause cause)
            {
                Renderer = renderer; this.meshRenderer = meshRenderer; this.filter = filter; Mesh = mesh; Materials = slots; Reports = reports; Ancestors = ancestors;
                InactiveIds = ancestors.Where(node => !node.gameObject.activeSelf).Select(node => node.GetInstanceID()).ToArray();
                PreparedForceOff = renderer.forceRenderingOff; Enabled = renderer.enabled; Cause = cause; receives = renderer.receiveShadows;
                casting = renderer.shadowCastingMode; probes = renderer.lightProbeUsage; reflections = renderer.reflectionProbeUsage;
                motion = renderer.motionVectorGenerationMode; occlusion = renderer.allowOcclusionWhenDynamic;
                anchor = renderer.probeAnchor; proxy = renderer.lightProbeProxyVolumeOverride;
                layer = renderer.gameObject.layer; mask = renderer.renderingLayerMask; localBounds = renderer.localBounds;
                lightmap = renderer.lightmapIndex; realtimeLightmap = renderer.realtimeLightmapIndex;
                lightmapScale = renderer.lightmapScaleOffset; realtimeScale = renderer.realtimeLightmapScaleOffset;
                sortingLayer = renderer.sortingLayerID; sortingOrder = renderer.sortingOrder; priority = renderer.rendererPriority;
            }
            internal bool WithinRoot(Transform root)
            {
                var current = Renderer ? Renderer.transform : null;
                while (current && current != root) current = current.parent;
                return current;
            }
            internal bool StillNonDrawing(Transform root)
            {
                var current = Renderer ? Renderer.transform : null; bool inactive = false;
                while (current && current != root) { inactive |= !current.gameObject.activeSelf; current = current.parent; }
                if (!current) return false;
                switch (Cause)
                {
                    case DeferralCause.InactiveDescendant: return inactive;
                    case DeferralCause.DisabledRenderer: return !Renderer.enabled;
                    case DeferralCause.UnassignedMesh:
                        return filter && Renderer.GetComponent<MeshFilter>() == filter && ReferenceEquals(filter.sharedMesh, null)
                            && !meshRenderer.additionalVertexStreams && !meshRenderer.enlightenVertexStream;
                    case DeferralCause.EmptyGeometry:
                        // Geometry can grow on the same Mesh between admission and culling.
                        // This live non-drawing boundary also applies under AdmissionOnly.
                        return filter && Renderer.GetComponent<MeshFilter>() == filter && filter.sharedMesh == Mesh && IsEmptyMesh(Mesh);
                    default: return false;
                }
            }
            internal void ValidateNonDrawing(Transform root)
            {
                if (!Renderer || Renderer.enabled != Enabled || !StillNonDrawing(root) || !Renderer.forceRenderingOff)
                    throw new NotSupportedException("A deferred static renderer became drawing, changed its Mesh owner, left its root or lost suppression; hold and re-register the root.");
            }
            internal void Validate(Transform root, uint bit, bool suppressed, List<Material> scratch)
            {
                if (!Renderer || meshRenderer != null && Cause != DeferralCause.UnassignedMesh
                        && (!filter || !Mesh || Renderer.GetComponent<MeshFilter>() != filter || filter.sharedMesh != Mesh)
                    || meshRenderer == null && Renderer.GetType() != typeof(TrailRenderer)
                    || !StillNonDrawing(root) || Renderer.transform != Ancestors[0]
                    || Ancestors[Ancestors.Length - 1].parent != root || Renderer.enabled != Enabled
                    || Renderer.receiveShadows != receives || Renderer.shadowCastingMode != casting || Renderer.lightProbeUsage != probes
                    || Renderer.reflectionProbeUsage != reflections || Renderer.motionVectorGenerationMode != motion
                    || Renderer.allowOcclusionWhenDynamic != occlusion || Renderer.probeAnchor != anchor || Renderer.lightProbeProxyVolumeOverride != proxy
                    || Renderer.gameObject.layer != layer || (Renderer.renderingLayerMask & ~bit) != (mask & ~bit)
                    // TrailRenderer derives its local bounds from the live trail geometry, not authored identity.
                    || meshRenderer != null && !Same(Renderer.localBounds, localBounds)
                    || Renderer.lightmapIndex != lightmap || Renderer.realtimeLightmapIndex != realtimeLightmap
                    || !Same(Renderer.lightmapScaleOffset, lightmapScale) || !Same(Renderer.realtimeLightmapScaleOffset, realtimeScale)
                    || Renderer.sortingLayerID != sortingLayer || Renderer.sortingOrder != sortingOrder || Renderer.rendererPriority != priority
                    || meshRenderer != null && (meshRenderer.additionalVertexStreams || meshRenderer.enlightenVertexStream)
                    || Renderer.isPartOfStaticBatch || meshRenderer != null && Renderer.HasPropertyBlock()
                    || Renderer.GetComponent<TextMesh>() || Renderer.GetComponentInParent<LODGroup>() || Renderer.GetComponentInParent<SortingGroup>()
                    || suppressed && !Renderer.forceRenderingOff)
                    throw new NotSupportedException("A deferred static descendant activated or changed its original ownership, mesh, flags or hierarchy; hold and re-register the root.");
                Renderer.GetSharedMaterials(scratch);
                if (!scratch.SequenceEqual(Materials)) throw new NotSupportedException("A deferred static descendant changed its complete original Material slots.");
            }
        }

        private sealed class TransformState
        {
            private readonly Transform value, parent;
            private readonly bool active;
            private readonly Vector3 position, scale;
            private readonly Quaternion rotation;
            private bool requireExactTransform;
            internal TransformState(Transform value, bool requireExactTransform)
            { this.value = value; this.requireExactTransform = requireExactTransform; parent = value.parent; active = value.gameObject.activeSelf; position = value.localPosition; rotation = value.localRotation; scale = value.localScale; }
            internal void RequireExactTransform() => requireExactTransform = true;
            internal void ValidateActivity()
            {
                if (!value || value.parent != parent || value.gameObject.activeSelf != active)
                    throw new NotSupportedException("A deferred descendant's owned ancestry or activeSelf state changed; hold and re-register the root.");
            }
            internal void Validate()
            {
                if (!value || value.parent != parent || value.gameObject.activeSelf != active
                    || requireExactTransform && (!Same(value.localPosition, position) || !Same(value.localScale, scale) || !Same(value.localRotation, rotation)))
                    throw new NotSupportedException("A deferred descendant's below-root transform or activeSelf state changed; hold and re-register the root.");
            }
        }

        private sealed class MeshState
        {
            private readonly Mesh mesh;
            private readonly int vertices, buffers, lods;
            private readonly IndexFormat indexFormat;
            private readonly Bounds bounds;
            private readonly VertexAttributeDescriptor[] attributes;
            private readonly int[] offsets, strides;
            private readonly SubMeshDescriptor[] submeshes;
            internal MeshState(Mesh mesh)
            {
                this.mesh = mesh; vertices = mesh.vertexCount; buffers = mesh.vertexBufferCount; lods = mesh.lodCount; indexFormat = mesh.indexFormat; bounds = mesh.bounds;
                attributes = mesh.GetVertexAttributes(); offsets = attributes.Select(attribute => mesh.GetVertexAttributeOffset(attribute.attribute)).ToArray();
                strides = Enumerable.Range(0, buffers).Select(mesh.GetVertexBufferStride).ToArray();
                submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray();
            }
            internal void Validate()
            {
                if (!mesh || mesh.vertexCount != vertices || mesh.vertexBufferCount != buffers || mesh.lodCount != lods || mesh.indexFormat != indexFormat
                    || mesh.vertexAttributeCount != attributes.Length || mesh.subMeshCount != submeshes.Length || !Same(mesh.bounds, bounds))
                    throw new NotSupportedException("A deferred source Mesh changed its exact native descriptors.");
                for (int index = 0; index < attributes.Length; index++)
                {
                    var attribute = attributes[index];
                    if (!mesh.HasVertexAttribute(attribute.attribute) || mesh.GetVertexAttributeDimension(attribute.attribute) != attribute.dimension
                        || mesh.GetVertexAttributeFormat(attribute.attribute) != attribute.format || mesh.GetVertexAttributeStream(attribute.attribute) != attribute.stream
                        || mesh.GetVertexAttributeOffset(attribute.attribute) != offsets[index])
                        throw new NotSupportedException("A deferred source Mesh changed its original vertex channel layout.");
                }
                for (int index = 0; index < buffers; index++)
                    if (mesh.GetVertexBufferStride(index) != strides[index]) throw new NotSupportedException("A deferred source Mesh changed its vertex stream stride.");
                for (int index = 0; index < submeshes.Length; index++)
                {
                    var actual = mesh.GetSubMesh(index); var expected = submeshes[index];
                    if (actual.indexStart != expected.indexStart || actual.indexCount != expected.indexCount || actual.baseVertex != expected.baseVertex
                        || actual.firstVertex != expected.firstVertex || actual.vertexCount != expected.vertexCount || actual.topology != expected.topology
                        || !Same(actual.bounds, expected.bounds)) throw new NotSupportedException("A deferred source Mesh changed its original submesh descriptors.");
                }
            }
        }

        private sealed class MaterialState
        {
            private readonly Material material;
            private readonly Shader shader;
            private readonly bool instancing, doubleSided;
            private readonly MaterialGlobalIlluminationFlags gi;
            private readonly int queue;
            private readonly string[] keywords, globals, passes;
            private readonly bool[] keywordStates, globalStates, passStates;
            internal MaterialState(Material material)
            {
                this.material = material; shader = material.shader; instancing = material.enableInstancing; doubleSided = material.doubleSidedGI;
                gi = material.globalIlluminationFlags; queue = material.renderQueue;
                var declared = shader.keywordSpace.keywords;
                keywords = declared.Select(keyword => keyword.name).ToArray(); keywordStates = keywords.Select(material.IsKeywordEnabled).ToArray();
                globals = declared.Where(keyword => keyword.isOverridable && keyword.type == ShaderKeywordType.UserDefined
                    && keyword.name != "UNITY_SINGLE_PASS_STEREO" && keyword.name != "STEREO_INSTANCING_ON" && keyword.name != "STEREO_MULTIVIEW_ON")
                    .Select(keyword => keyword.name).ToArray(); globalStates = globals.Select(Shader.IsKeywordEnabled).ToArray();
                var names = new List<string>(); var mode = new ShaderTagId("LightMode");
                for (int sub = 0; sub < shader.subshaderCount; sub++)
                    for (int pass = 0; pass < shader.GetPassCountInSubshader(sub); pass++) names.Add(shader.FindPassTagValue(sub, pass, mode).name);
                passes = names.Concat(Enumerable.Range(0, material.passCount).Select(material.GetPassName)).Distinct(StringComparer.Ordinal).ToArray();
                passStates = passes.Select(material.GetShaderPassEnabled).ToArray();
            }
            internal void Validate()
            {
                if (!material || !shader || material.shader != shader || material.enableInstancing != instancing || material.doubleSidedGI != doubleSided
                    || material.globalIlluminationFlags != gi || material.renderQueue != queue)
                    throw new NotSupportedException("A deferred Material changed its original Shader or render policy.");
                for (int index = 0; index < keywords.Length; index++)
                    if (material.IsKeywordEnabled(keywords[index]) != keywordStates[index]) throw new NotSupportedException("A deferred Material changed an authored feature selector: " + keywords[index] + ".");
                for (int index = 0; index < globals.Length; index++)
                    if (Shader.IsKeywordEnabled(globals[index]) != globalStates[index]) throw new NotSupportedException("A deferred source changed an authored global feature selector: " + globals[index] + ".");
                for (int index = 0; index < passes.Length; index++)
                    if (material.GetShaderPassEnabled(passes[index]) != passStates[index]) throw new NotSupportedException("A deferred Material changed an original pass selector: " + passes[index] + ".");
            }
        }

        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Integer; }
        private static bool Same(float first, float second) => new Word { Float = first }.Integer == new Word { Float = second }.Integer;
        private static bool Same(Vector3 first, Vector3 second) => Same(first.x, second.x) && Same(first.y, second.y) && Same(first.z, second.z);
        private static bool Same(Vector4 first, Vector4 second) => Same(first.x, second.x) && Same(first.y, second.y) && Same(first.z, second.z) && Same(first.w, second.w);
        private static bool Same(Quaternion first, Quaternion second) => Same(first.x, second.x) && Same(first.y, second.y) && Same(first.z, second.z) && Same(first.w, second.w);
        private static bool Same(Bounds first, Bounds second) => Same(first.center, second.center) && Same(first.extents, second.extents);

    }
}
