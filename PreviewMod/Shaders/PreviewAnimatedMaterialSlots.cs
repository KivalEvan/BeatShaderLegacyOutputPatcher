using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShaderConversion.Unity;
using UnityEngine;
using UnityEngine.Rendering;

namespace AssetBundlePreview
{
    // A host lifecycle for the already decoded finite slot-zero PPtr closure. Native
    // animation remains the writer; this never supplies a candidate by name or value.
    internal sealed class PreviewAnimatedMaterialSlots
    {
        private sealed class Slot
        {
            internal MeshRenderer Renderer, Source;
            internal MeshFilter Filter, SourceFilter;
            internal Mesh Mesh;
            internal Material Expected;
            internal Material[] SourceMaterials, Candidates;
            internal Shader[] Shaders;
            internal PreviewShaderIdentity.AnimatedMaterialSource[] Sources;
            internal VertexAttributeDescriptor[] Attributes;
            internal int[] Offsets, Strides;
            internal SubMeshDescriptor[] Submeshes;
            internal int VertexCount;
            internal IndexFormat IndexFormat;
            internal Color? Tint;
            internal readonly Dictionary<Material, Material> TintCopies = new Dictionary<Material, Material>();
            internal readonly List<Action> Witnesses = new List<Action>();
        }
        private readonly GameObject root, sourcePrefab;
        private readonly Func<string, long, UnityEngine.Object> getObject;
        private readonly Dictionary<Material, PreviewMaterialColorCopy> copies;
        private readonly ICollection<Material> ownedMaterials;
        private readonly Slot[] slots;
        private readonly Dictionary<Renderer, bool> suspendedVisibility = new Dictionary<Renderer, bool>();

        internal PreviewAnimatedMaterialSlots(GameObject root, GameObject sourcePrefab,
            PreviewShaderIdentity.AnimatedMaterialSource[] sources, IReadOnlyDictionary<Renderer, Renderer> origins,
            Func<string, long, UnityEngine.Object> getObject, Dictionary<Material, PreviewMaterialColorCopy> copies,
            ICollection<Material> ownedMaterials)
        {
            this.root = root; this.sourcePrefab = sourcePrefab; this.getObject = getObject;
            this.copies = copies; this.ownedMaterials = ownedMaterials;
            var selected = new List<Slot>();
            foreach (var group in sources.GroupBy(value => value.Renderer))
            {
                var metadata = group.ToArray();
                var source = Follow(sourcePrefab.transform, metadata[0].RendererPath).GetComponent<MeshRenderer>();
                foreach (var pair in origins.Where(pair => pair.Value == source))
                {
                    var renderer = pair.Key as MeshRenderer;
                    var filter = renderer ? renderer.GetComponent<MeshFilter>() : null;
                    var sourceFilter = source ? source.GetComponent<MeshFilter>() : null;
                    var mesh = filter ? filter.sharedMesh : null;
                    if (!renderer || !sourceFilter || !mesh || sourceFilter.sharedMesh != mesh
                        || renderer.sharedMaterials.Length != 1 || source.sharedMaterials.Length != 1)
                        throw new InvalidDataException("Animated Material lifecycle requires exact source/clone single-slot static Mesh ownership.");
                    var candidates = metadata.Select(value => getObject(value.MaterialMemberId, value.Material.PathId) as Material).ToArray();
                    if (candidates.Any(value => !value || !value.shader))
                        throw new InvalidDataException("Animated Material candidate getter did not retain every exact native source Material and Shader.");
                    var current = renderer.sharedMaterial;
                    PreviewMaterialColorCopy copy = null;
                    copies.TryGetValue(current, out copy);
                    if (!candidates.Contains(copy?.Original ?? current))
                        throw new InvalidDataException("Initial animated slot is outside its exact source PPtr closure.");
                    var slot = new Slot { Renderer = renderer, Source = source, Filter = filter, SourceFilter = sourceFilter, Mesh = mesh,
                        Expected = current, Sources = metadata, Candidates = candidates, Shaders = candidates.Select(value => value.shader).ToArray(),
                        SourceMaterials = source.sharedMaterials, Attributes = mesh.GetVertexAttributes(), VertexCount = mesh.vertexCount,
                        IndexFormat = mesh.indexFormat, Strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray(),
                        Submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray(),
                        Tint = copy == null ? (Color?)null : copy.Material.GetColor("_Color") };
                    slot.Offsets = slot.Attributes.Select(value => mesh.GetVertexAttributeOffset(value.attribute)).ToArray();
                    if (copy != null) slot.TintCopies.Add(copy.Original, current);
                    foreach (var value in metadata)
                    {
                        var sourceAnimator = Follow(sourcePrefab.transform, value.AnimatorPath).GetComponent<Animator>();
                        var cloneAnimatorTransform = renderer.transform;
                        for (int index = value.RendererPath.Length; index > value.AnimatorPath.Length; index--)
                            cloneAnimatorTransform = cloneAnimatorTransform ? cloneAnimatorTransform.parent : null;
                        var cloneAnimator = cloneAnimatorTransform ? cloneAnimatorTransform.GetComponent<Animator>() : null;
                        var controller = getObject(value.ControllerMemberId, value.Controller.PathId) as RuntimeAnimatorController;
                        var clip = getObject(value.ClipMemberId, value.Clip.PathId) as AnimationClip;
                        bool enabled = sourceAnimator && sourceAnimator.enabled;
                        var controllerClips = controller ? controller.animationClips : Array.Empty<AnimationClip>();
                        var relativePath = value.RendererPath.Skip(value.AnimatorPath.Length).ToArray();
                        slot.Witnesses.Add(() =>
                        {
                            if (!sourceAnimator || !cloneAnimator || !controller || !clip
                                || sourceAnimator.GetComponents<Animator>().Length != 1 || cloneAnimator.GetComponents<Animator>().Length != 1
                                || Follow(sourcePrefab.transform, value.AnimatorPath) != sourceAnimator.transform
                                || Follow(cloneAnimator.transform, relativePath) != renderer.transform
                                || cloneAnimator.transform != root.transform && !cloneAnimator.transform.IsChildOf(root.transform)
                                || sourceAnimator.enabled != enabled || cloneAnimator.enabled != enabled
                                || getObject(value.AnimatorMemberId, value.Animator.PathId) != sourceAnimator
                                || getObject(value.ControllerMemberId, value.Controller.PathId) != controller
                                || getObject(value.ClipMemberId, value.Clip.PathId) != clip
                                || sourceAnimator.runtimeAnimatorController != controller || cloneAnimator.runtimeAnimatorController != controller
                                || !controllerClips.Contains(clip) || !controller.animationClips.SequenceEqual(controllerClips))
                                throw new InvalidDataException("Animated Material lifecycle lost its exact source/controller/clip or clone Animator provenance.");
                        });
                    }
                    selected.Add(slot);
                }
            }
            slots = selected.ToArray();
            Validate();
        }

        private void Validate()
        {
            if (!root || !sourcePrefab) throw new InvalidDataException("Animated Material lifecycle source ownership expired.");
            foreach (var slot in slots)
            {
                var mesh = slot.Mesh;
                if (!slot.Renderer || !slot.Source || !slot.Filter || !slot.SourceFilter || !mesh
                    || slot.Renderer.transform != root.transform && !slot.Renderer.transform.IsChildOf(root.transform)
                    || Follow(sourcePrefab.transform, slot.Sources[0].RendererPath).GetComponent<MeshRenderer>() != slot.Source
                    || getObject(slot.Sources[0].RendererMemberId, slot.Sources[0].Renderer.PathId) != slot.Source
                    || slot.Renderer.GetComponent<MeshFilter>() != slot.Filter || slot.Source.GetComponent<MeshFilter>() != slot.SourceFilter
                    || slot.Filter.sharedMesh != mesh || slot.SourceFilter.sharedMesh != mesh
                    || !slot.Source.sharedMaterials.SequenceEqual(slot.SourceMaterials)
                    || slot.Renderer.additionalVertexStreams || slot.Source.additionalVertexStreams
                    || slot.Renderer.enlightenVertexStream || slot.Source.enlightenVertexStream
                    || mesh.vertexCount != slot.VertexCount || mesh.indexFormat != slot.IndexFormat
                    || mesh.subMeshCount != slot.Submeshes.Length || mesh.vertexBufferCount != slot.Strides.Length
                    || !mesh.GetVertexAttributes().SequenceEqual(slot.Attributes))
                    throw new InvalidDataException("Animated Material lifecycle changed exact source/clone Renderer, Mesh or schema.");
                for (int index = 0; index < slot.Attributes.Length; index++)
                    if (mesh.GetVertexAttributeOffset(slot.Attributes[index].attribute) != slot.Offsets[index])
                        throw new InvalidDataException("Animated Material lifecycle changed an original attribute offset.");
                for (int index = 0; index < slot.Strides.Length; index++)
                    if (mesh.GetVertexBufferStride(index) != slot.Strides[index])
                        throw new InvalidDataException("Animated Material lifecycle changed an original vertex-buffer stride.");
                for (int index = 0; index < slot.Submeshes.Length; index++)
                    if (!mesh.GetSubMesh(index).Equals(slot.Submeshes[index]))
                        throw new InvalidDataException("Animated Material lifecycle changed an original submesh descriptor.");
                for (int index = 0; index < slot.Sources.Length; index++)
                {
                    var source = slot.Sources[index];
                    if (getObject(source.MaterialMemberId, source.Material.PathId) != slot.Candidates[index]
                        || getObject(source.ShaderMemberId, source.Shader.PathId) != slot.Shaders[index]
                        || slot.Candidates[index].shader != slot.Shaders[index])
                        throw new InvalidDataException("Animated Material lifecycle lost an exact native Material/Shader candidate getter.");
                }
                foreach (var witness in slot.Witnesses) witness();
            }
        }

        internal PreviewShaderRegistration Refresh(PreviewShaderRegistration previous, Func<PreviewShaderRegistration> register)
        {
            PreviewShaderRegistration next = null;
            try
            {
                Dictionary<MeshRenderer, Material> changed = null;
                Dictionary<Slot, Material> observed = null;
                foreach (var slot in slots)
                {
                    if (!slot.Renderer) throw new InvalidDataException("Animated Material Renderer ownership expired.");
                    // The submission guards still check the complete current array. Only
                    // a changed first slot needs the more expensive transition proof here.
                    if (slot.Renderer.sharedMaterial == slot.Expected) continue;
                    var materials = slot.Renderer.sharedMaterials;
                    if (materials.Length != 1 || !materials[0]) throw new InvalidDataException("Animated Material changed its complete single-slot array.");
                    if (!slot.Candidates.Contains(materials[0])) throw new InvalidDataException("Animated Material selected a foreign Material outside its compiled source PPtr closure.");
                    if (changed == null) { changed = new Dictionary<MeshRenderer, Material>(); observed = new Dictionary<Slot, Material>(); }
                    changed.Add(slot.Renderer, slot.Expected); observed.Add(slot, materials[0]);
                }
                if (changed == null) return null;
                Validate();
                previous.ValidateStaticMaterialReplacement(changed);
                var desired = new Dictionary<Slot, Material>();
                foreach (var pair in observed)
                {
                    var slot = pair.Key; var material = pair.Value;
                    desired.Add(slot, material);
                    if (slot.Tint.HasValue && material.HasProperty("_Color"))
                    {
                        if (!slot.TintCopies.TryGetValue(material, out var tinted))
                        {
                            if (ownedMaterials == null) throw new InvalidDataException("Animated tint copies require the host's retained Material ownership list.");
                            var copy = PreviewMaterialColorCopy.Create(material, slot.Tint.Value);
                            ownedMaterials.Add(copy.Material); copies.Add(copy.Material, copy);
                            slot.TintCopies.Add(material, tinted = copy.Material);
                        }
                        desired[slot] = tinted;
                    }
                }
                // Native PPtr evaluation can write the same raw source every frame. An
                // existing exact tint copy needs reassignment, not a new pass lifetime.
                bool replace = desired.Any(pair => pair.Value != pair.Key.Expected);
                if (replace) previous.Dispose();
                foreach (var pair in desired)
                {
                    if (pair.Key.Renderer.sharedMaterial != observed[pair.Key])
                        throw new InvalidDataException("Animated slot changed during registration retirement.");
                    if (pair.Value != observed[pair.Key]) pair.Key.Renderer.sharedMaterial = pair.Value;
                }
                if (!replace) return null;
                next = register();
                if (next == null) throw new InvalidDataException("Animated Material transition produced no complete runtime registration.");
                Validate();
                foreach (var pair in desired)
                {
                    if (pair.Key.Renderer.sharedMaterial != pair.Value)
                        throw new InvalidDataException("Animated slot changed after current registration preparation.");
                    pair.Key.Expected = pair.Value;
                }
                return next;
            }
            catch
            {
                // Retiring releases queued private users through the existing runtime.
                // Suppression is restored only if our exact flag remains present at release.
                next?.Dispose();
                previous.Dispose();
                foreach (var renderer in root ? root.GetComponentsInChildren<Renderer>(true) : Array.Empty<Renderer>())
                {
                    if (!suspendedVisibility.ContainsKey(renderer)) suspendedVisibility.Add(renderer, renderer.forceRenderingOff);
                    renderer.forceRenderingOff = true;
                }
                throw;
            }
        }

        internal void Release()
        {
            foreach (var pair in suspendedVisibility)
                if (pair.Key && pair.Key.forceRenderingOff) pair.Key.forceRenderingOff = pair.Value;
            suspendedVisibility.Clear();
        }

        private static Transform Follow(Transform root, int[] path)
        {
            foreach (int index in path)
            {
                if (!root || index < 0 || index >= root.childCount) throw new InvalidDataException("Animated Material source hierarchy changed.");
                root = root.GetChild(index);
            }
            return root;
        }
    }
}
