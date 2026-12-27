using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Owns array identity and reversible native carrier state only. Admission and a
    // whole-renderer scheduler must separately prove null/default and pass ordering.
    // Carriers are borrowed binding copies and remain alive until after Retire.
    internal sealed class PreviewNativeNullableStaticOwner : IOwnedMaterialArrayPublication
    {
        private readonly GameObject root;
        private readonly Renderer renderer;
        private readonly PreparedNamedParticleCapture particle;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly Material[] originals, nativeMaterials;
        private readonly Shader[] originalShaders;
        private readonly Shader[] nativeShaders;
        private OwnedRootShaderScope sharedSourceScope;
        private bool sharedRetirementRequested;
        internal GameObject SourceRoot => root;
        internal Renderer SourceRenderer => renderer;
        private readonly int[] queues, nativeQueues;
        private readonly Action validateSource, validateNativePasses;
        private readonly uint originalLayers;
        private readonly bool originalForceOff;
        private readonly int submeshCount;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly SubMeshDescriptor[] submeshes;
        private readonly List<Material> currentMaterials = new List<Material>();
        private readonly List<Material> scanMaterials = new List<Material>();
        private readonly Material[] changedNativeMaterials;
        private readonly List<VertexAttributeDescriptor> currentAttributes = new List<VertexAttributeDescriptor>();
        private readonly int vertexCount;
        private readonly IndexFormat indexFormat;
        private readonly Transform[] captureAncestors;
        private readonly Transform captureRootParent;
        private bool applied, retired, suppressionOwned;
        private Camera preparedCamera;
        internal bool PreparedCameraSuppressed { get; private set; }
        internal int PreparedPrimaryCulls { get; private set; }
        internal int PreparedOtherCulls { get; private set; }
        internal int PreparedCameraId => preparedCamera ? preparedCamera.GetInstanceID() : 0;

        internal PreviewNativeNullableStaticOwner(GameObject root, Renderer renderer,
            IReadOnlyDictionary<int, Material> carriers, Action validateSource, Action validateNativePasses,
            bool retainCaptureAncestry = false, bool requireNullable = true, IReadOnlyCollection<int> urpSceneColorSlots = null,
            IReadOnlyDictionary<int, PreparedNativeStaticSlot> nativeUntaggedSlots = null, PreparedNamedParticleCapture particle = null)
        {
            if (!root || !renderer || carriers == null || carriers.Count == 0 || validateSource == null || validateNativePasses == null)
                throw new ArgumentException("Exact nullable static owner, source proof, native pass proof and carriers are required.");
            this.root = root; this.renderer = renderer;
            this.validateSource = validateSource; this.validateNativePasses = validateNativePasses;
            this.particle = particle;
            filter = renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
            mesh = filter ? filter.sharedMesh : particle?.Primary;
            originals = renderer.sharedMaterials;
            if (particle == null && !mesh || requireNullable && !originals.Any(material => ReferenceEquals(material, null))
                || originals.Any(material => !ReferenceEquals(material, null) && (!material || !material.shader)))
                throw new NotSupportedException("Native nullable ownership requires a genuine null array entry and original live static Mesh/Material owners.");
            originalForceOff = renderer.forceRenderingOff; originalLayers = renderer.renderingLayerMask;
            originalShaders = originals.Select(material => material ? material.shader : null).ToArray();
            queues = originals.Select(material => material ? material.renderQueue : 0).ToArray();
            var sceneColorSlots = new HashSet<int>(urpSceneColorSlots ?? Array.Empty<int>());
            if (sceneColorSlots.Any(slot => !carriers.ContainsKey(slot)))
                throw new ArgumentException("URP scene-color queues require exact selected carrier slots.", nameof(urpSceneColorSlots));
            nativeQueues = queues.Select((queue, slot) => sceneColorSlots.Contains(slot) ? Math.Max(queue, RenderQueueRange.transparent.lowerBound) : queue).ToArray();
            nativeMaterials = (Material[])originals.Clone(); var nativeCarriers = new HashSet<Material>();
            foreach (var pair in carriers)
            {
                if (pair.Key < 0 || pair.Key >= originals.Length || !originals[pair.Key] || !pair.Value || !pair.Value.shader
                    || pair.Value == originals[pair.Key]
                    || pair.Value.renderQueue != nativeQueues[pair.Key] || nativeCarriers.Contains(pair.Value))
                    throw new NotSupportedException("A private native carrier does not match one exact non-null original slot.");
                if (pair.Value.shader == originalShaders[pair.Key])
                {
                    if (nativeUntaggedSlots == null || !nativeUntaggedSlots.TryGetValue(pair.Key, out var proof)
                        || proof.Renderer != renderer || proof.Slot != pair.Key || proof.Source != originals[pair.Key])
                        throw new NotSupportedException("An unchanged native Shader carrier needs its exact prepared untagged slot authority.");
                    proof.ValidateCarrier(pair.Value);
                }
                nativeMaterials[pair.Key] = pair.Value; nativeCarriers.Add(pair.Value);
            }
            nativeShaders = nativeMaterials.Select(material => material ? material.shader : null).ToArray();
            var changed = new List<Material>();
            for (int slot = 0; slot < nativeMaterials.Length; slot++)
                if (!ReferenceEquals(nativeMaterials[slot], originals[slot])) changed.Add(nativeMaterials[slot]);
            changedNativeMaterials = changed.ToArray();
            if (particle == null)
            {
                submeshCount = mesh.subMeshCount; attributes = mesh.GetVertexAttributes();
                submeshes = Enumerable.Range(0, submeshCount).Select(mesh.GetSubMesh).ToArray();
                vertexCount = mesh.vertexCount; indexFormat = mesh.indexFormat;
            }
            if (retainCaptureAncestry)
            {
                var chain = new List<Transform>(); var current = renderer.transform;
                while (current && current != root.transform) { chain.Add(current); current = current.parent; }
                if (current != root.transform) throw new NotSupportedException("Nullable capture source ancestry is outside its complete root.");
                chain.Add(current); captureAncestors = chain.ToArray(); captureRootParent = root.transform.parent;
            }
            Validate();
        }

        internal void BindSharedSource(OwnedRootShaderScope scope)
        {
            if (scope == null || sharedSourceScope != null || applied || retired)
                throw new InvalidOperationException("Bind one exact finalized shared source before native publication.");
            Validate(); scope.BindNativeMaterialPublication(this); sharedSourceScope = scope;
        }
        GameObject IOwnedMaterialArrayPublication.SourceRoot => SourceRoot;
        Renderer IOwnedMaterialArrayPublication.SourceRenderer => SourceRenderer;
        bool IOwnedMaterialArrayPublication.MatchesOriginalArray(Material[] materials, Shader[] shaders) => MatchesOriginalArray(materials, shaders);
        bool IOwnedMaterialArrayPublication.MatchesOriginalMaterials(IReadOnlyList<Material> materials)
            => materials != null && materials.Count == originals.Length && !materials.Where((material, slot) => !ReferenceEquals(material, originals[slot])).Any();
        void IOwnedMaterialArrayPublication.ValidatePublishedArray(IReadOnlyList<Material> materials, bool retirement) => ValidatePublishedArray(materials, retirement);
        internal bool MatchesOriginalArray(Material[] materials, Shader[] shaders)
            => materials != null && shaders != null && materials.Length == originals.Length && shaders.Length == originalShaders.Length
                && materials.Where((material, slot) => !ReferenceEquals(material, originals[slot]) || shaders[slot] != originalShaders[slot]).Count() == 0;
        internal void ValidatePublishedArray(IReadOnlyList<Material> materials, bool retirement)
        {
            if (!retirement && sharedSourceScope?.Validation.RequiresStructuralValidation == false) return;
            var expected = applied ? nativeMaterials : originals;
            var expectedShaders = applied ? nativeShaders : originalShaders;
            bool restored = retirement && sharedRetirementRequested && materials.Count == originals.Length
                && !materials.Where((material, slot) => !ReferenceEquals(material, originals[slot])).Any();
            if (restored) { expected = originals; expectedShaders = originalShaders; }
            if (retired || materials.Count != expected.Length || materials.Where((material, slot) =>
                !ReferenceEquals(material, expected[slot]) || !ReferenceEquals(material, null)
                    && (!material || !expectedShaders[slot] || material.shader != expectedShaders[slot])).Any())
                throw new NotSupportedException("The exact shared native array publication or Shader identity changed.");
        }

        internal void Apply()
        {
            if (applied || retired) throw new InvalidOperationException("Nullable native state can be applied once.");
            Validate();
            particle?.Publish();
            try
            {
                renderer.sharedMaterials = (Material[])nativeMaterials.Clone();
                applied = true;
            }
            catch { particle?.Restore(); throw; }
        }

        internal void Validate()
        {
            if (retired) throw new ObjectDisposedException(nameof(PreviewNativeNullableStaticOwner));
            if (sharedSourceScope?.Validation.RequiresStructuralValidation == false) return;
            if (!root || !renderer || !MatchesGeometry()
                || renderer.transform != root.transform && !renderer.transform.IsChildOf(root.transform)
                || !MatchesCurrentMaterials(applied ? nativeMaterials : originals)
                || renderer.renderingLayerMask != originalLayers
                || renderer.forceRenderingOff != (originalForceOff || PreparedCameraSuppressed))
                throw new NotSupportedException("Nullable native Mesh, complete Material array, suppression or layer ownership changed.");
            for (int slot = 0; slot < originals.Length; slot++)
            {
                var source = originals[slot];
                if (ReferenceEquals(source, null)) continue;
                if (!source || source.shader != originalShaders[slot] || source.renderQueue != queues[slot]
                    || !nativeMaterials[slot] || nativeMaterials[slot].renderQueue != nativeQueues[slot])
                    throw new NotSupportedException("Nullable native source Material/Shader or effective queue changed; re-register before culling.");
            }
            if (captureAncestors != null)
                for (int index = 0; index < captureAncestors.Length; index++)
                {
                    if (!captureAncestors[index] || index + 1 < captureAncestors.Length
                        && captureAncestors[index].parent != captureAncestors[index + 1]
                        || index + 1 == captureAncestors.Length && sharedSourceScope == null
                            && captureAncestors[index].parent != captureRootParent)
                        throw new NotSupportedException("Nullable capture source ancestry changed before culling or submission.");
                }
            try { validateSource(); validateNativePasses(); }
            catch (Exception error) when (error is IOException || error is InvalidOperationException || error is ArgumentException)
            { throw new NotSupportedException("Nullable native source/getter or pass authority is no longer available.", error); }
        }

        private bool MatchesCurrentMaterials(Material[] expected)
        {
            try
            {
                renderer.GetSharedMaterials(currentMaterials);
                if (currentMaterials.Count != expected.Length) return false;
                for (int slot = 0; slot < expected.Length; slot++)
                    if (!EqualityComparer<Material>.Default.Equals(currentMaterials[slot], expected[slot])) return false;
                return true;
            }
            finally { currentMaterials.Clear(); }
        }

        // Particle geometry is generated by Unity. The source callback checks
        // every mesh and stream on admission, structural changes and retirement.
        private bool MatchesGeometry()
            => particle != null || filter && mesh && renderer.GetComponent<MeshFilter>() == filter && filter.sharedMesh == mesh
                && mesh.subMeshCount == submeshCount && mesh.vertexCount == vertexCount && mesh.indexFormat == indexFormat
                && MatchesCurrentAttributes() && MatchesCurrentSubmeshes();

        private bool MatchesCurrentAttributes()
        {
            try
            {
                mesh.GetVertexAttributes(currentAttributes);
                if (currentAttributes.Count != attributes.Length) return false;
                for (int index = 0; index < attributes.Length; index++)
                    if (!EqualityComparer<VertexAttributeDescriptor>.Default.Equals(currentAttributes[index], attributes[index])) return false;
                return true;
            }
            finally { currentAttributes.Clear(); }
        }

        private bool MatchesCurrentSubmeshes()
        {
            for (int index = 0; index < submeshCount; index++)
                if (!EqualityComparer<SubMeshDescriptor>.Default.Equals(mesh.GetSubMesh(index), submeshes[index])) return false;
            return true;
        }

        internal void BindPreparedCamera(Camera camera)
        {
            if (!camera || sharedSourceScope == null || !applied || retired)
                throw new NotSupportedException("Prepared native publication needs its live primary camera and applied shared source owner.");
            if (!ReferenceEquals(preparedCamera, null))
            {
                if (preparedCamera != camera) throw new NotSupportedException("A prepared native publication cannot change primary camera.");
                return;
            }
            Validate(); preparedCamera = camera;
            PreparedCameraSuppressed = true; suppressionOwned = true; renderer.forceRenderingOff = true;
        }

        internal void PrepareCameraVisibility(Camera camera, bool orderedCull)
        {
            if (ReferenceEquals(preparedCamera, null)) return;
            if (!orderedCull)
            {
                SuspendBeforeCull();
                throw new NotSupportedException("Prepared native capture publication requires an ordered non-nested camera cull in its active render context.");
            }
            if (!preparedCamera || !renderer || renderer.forceRenderingOff != (originalForceOff || PreparedCameraSuppressed))
                throw new NotSupportedException("Prepared native camera ownership or suppression changed before culling.");
            bool suppress = camera != preparedCamera;
            if (suppress) PreparedOtherCulls++; else PreparedPrimaryCulls++;
            if (suppress == PreparedCameraSuppressed) return;
            PreparedCameraSuppressed = suppress;
            renderer.forceRenderingOff = originalForceOff || suppress;
        }

        internal void MaintainPreparedCameraSuppression()
        {
            if (applied && !retired && PreparedCameraSuppressed && renderer && !renderer.forceRenderingOff) renderer.forceRenderingOff = true;
        }

        internal void SuppressPreparedCameraPublication()
        {
            if (ReferenceEquals(preparedCamera, null)) return;
            if (PreparedCameraSuppressed) MaintainPreparedCameraSuppression();
            else SuspendBeforeCull();
        }

        internal void SuspendBeforeCull()
        {
            if (!applied || retired || !renderer) return;
            if (sharedSourceScope != null || renderer.forceRenderingOff == originalForceOff)
            {
                suppressionOwned = true;
                if (!ReferenceEquals(preparedCamera, null)) PreparedCameraSuppressed = true;
                renderer.forceRenderingOff = true;
            }
        }

        internal void RequireSafeSharedRetirement()
        {
            if (retired || sharedSourceScope == null) return;
            sharedSourceScope.Validation.BeginRetirement();
            sharedRetirementRequested = true; SuspendBeforeCull();
            if (!renderer) return;
            sharedSourceScope.ValidateForRetirement();
            if (!root || !MatchesGeometry() || renderer.transform != root.transform && !renderer.transform.IsChildOf(root.transform)
                || renderer.renderingLayerMask != originalLayers)
                throw new NotSupportedException("Shared native capture retirement requires restored source geometry/membership or its destroyed Renderer.");
            var materials = renderer.sharedMaterials;
            if (!materials.SequenceEqual(originals) && !materials.SequenceEqual(nativeMaterials))
                throw new NotSupportedException("Shared native capture retirement requires its exact source or published complete array.");
            validateSource(); validateNativePasses();
            if (changedNativeMaterials.Length != 0)
            {
                if (RendererEscapeAuditScope.Active)
                {
                    for (int copy = 0; copy < changedNativeMaterials.Length; copy++)
                        if (RendererEscapeAuditScope.IsEscaped(changedNativeMaterials[copy], renderer))
                            throw new NotSupportedException("A shared native capture carrier moved to another Renderer; retain its suppression and leases until that consumer is removed.");
                }
                else
                {
                    foreach (var candidate in Resources.FindObjectsOfTypeAll<Renderer>())
                    {
                        if (!candidate || candidate == renderer) continue;
                        scanMaterials.Clear();
                        candidate.GetSharedMaterials(scanMaterials);
                        bool escaped = false;
                        for (int copy = 0; copy < changedNativeMaterials.Length && !escaped; copy++)
                            for (int slot = 0; slot < scanMaterials.Count; slot++)
                                if (EqualityComparer<Material>.Default.Equals(scanMaterials[slot], changedNativeMaterials[copy]))
                                { escaped = true; break; }
                        if (escaped)
                            throw new NotSupportedException("A shared native capture carrier moved to another Renderer; retain its suppression and leases until that consumer is removed.");
                    }
                }
            }
        }

        internal void Retire()
        {
            if (retired) return;
            if (sharedSourceScope != null)
            {
                RequireSafeSharedRetirement();
                if (applied && renderer)
                {
                    if (!renderer.sharedMaterials.SequenceEqual(originals)) renderer.sharedMaterials = (Material[])originals.Clone();
                    particle?.Restore();
                    sharedSourceScope.UnbindNativeMaterialPublication(this); retired = true;
                    if (suppressionOwned && renderer.forceRenderingOff) renderer.forceRenderingOff = originalForceOff;
                }
                else { sharedSourceScope.UnbindNativeMaterialPublication(this); retired = true; }
                return;
            }
            retired = true;
            if (!applied || !renderer) return;
            var current = renderer.sharedMaterials;
            bool changed = RestoreOwnedMaterials(current, nativeMaterials, originals);
            if (changed) renderer.sharedMaterials = current;
            particle?.Restore();
            if (suppressionOwned && renderer.forceRenderingOff) renderer.forceRenderingOff = originalForceOff;
        }

        // A carrier moved to another slot is foreign state. Restore only the exact
        // reference this owner published at the same original array index.
        private static bool RestoreOwnedMaterials(Material[] current, Material[] owned, Material[] source)
        {
            bool changed = false;
            for (int slot = 0; slot < current.Length && slot < owned.Length; slot++)
            {
                if (ReferenceEquals(owned[slot], source[slot]) || !ReferenceEquals(current[slot], owned[slot])) continue;
                current[slot] = source[slot]; changed = true;
            }
            return changed;
        }
    }
}
