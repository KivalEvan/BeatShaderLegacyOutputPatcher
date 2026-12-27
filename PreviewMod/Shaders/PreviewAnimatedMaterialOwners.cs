using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        internal sealed class AnimatedMaterialSource
        {
            internal AssetIdentity Material, Shader, Animator, Controller, Clip, Renderer;
            internal string MaterialMemberId, ShaderMemberId, AnimatorMemberId, ControllerMemberId, ClipMemberId, RendererMemberId;
            internal int[] AnimatorPath, RendererPath;
        }

        private sealed class AnimationNode
        {
            internal SerializedAsset Transform, GameObject;
            internal int[] Path;
            internal AnimationNode[] Children;
        }

        // Only native Animator -> AnimatorController -> compiled single-renderer Material-PPtr clips.
        // Multiple PPtr bindings cannot associate a global mapping table with one renderer without decoding each curve.
        internal static AnimatedMaterialSource[] ReadAnimatedMaterialSources(OriginalUnadmittedShaderGraphResult graph, string address)
            => ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, address);
                var visited = new HashSet<AssetIdentity>();
                var nodes = new List<AnimationNode>();
                AnimationNode ReadNode(SerializedAsset transform, int[] path)
                {
                    if (!visited.Add(transform.Identity)) throw new InvalidDataException("Animated Material source hierarchy has a cycle or duplicate child.");
                    transform.Tree = GetBaseField(manager, transform.Member, transform.Info);
                    var go = Resolve(members, transform.Member, ReadPointer(Field(transform.Tree, "m_GameObject")), false);
                    RequireType(go, AssetClassID.GameObject, "animated Material Transform owner");
                    go.Tree = GetBaseField(manager, go.Member, go.Info);
                    var node = new AnimationNode { Transform = transform, GameObject = go, Path = path };
                    nodes.Add(node);
                    node.Children = ArrayItems(Field(transform.Tree, "m_Children")).Select((pointer, index) =>
                    {
                        var child = Resolve(members, transform.Member, ReadPointer(pointer), false);
                        RequireTransformType(child, "animated Material child"); child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, transform);
                        return ReadNode(child, path.Concat(new[] { index }).ToArray());
                    }).ToArray();
                    return node;
                }
                ReadNode(FindTransform(manager, members, FindAsset(members[selection.MemberName], selection.PathId)), Array.Empty<int>());
                var result = new List<AnimatedMaterialSource>();
                foreach (var node in nodes)
                {
                    var animators = Components(node).Where(asset => asset.Info.GetTypeId(asset.Member.Assets.file) == (int)AssetClassID.Animator).ToArray();
                    if (animators.Length == 0) continue;
                    if (animators.Length != 1) throw new NotSupportedException("Animated Material source requires one native Animator per GameObject.");
                    var animator = animators[0]; var animatorTree = GetBaseField(manager, animator.Member, animator.Info);
                    var pointer = ReadPointer(Field(animatorTree, "m_Controller"));
                    if (pointer.PathId == 0) continue;
                    var controller = Resolve(members, animator.Member, pointer, false);
                    RequireType(controller, AssetClassID.AnimatorController, "animated Material native controller");
                    var controllerTree = GetBaseField(manager, controller.Member, controller.Info);
                    foreach (var clipPointer in ArrayItems(Field(controllerTree, "m_AnimationClips")))
                    {
                        var clip = Resolve(members, controller.Member, ReadPointer(clipPointer), false);
                        RequireType(clip, AssetClassID.AnimationClip, "animated Material controller clip");
                        var clipTree = GetBaseField(manager, clip.Member, clip.Info);
                        var constant = Field(clipTree, "m_ClipBindingConstant");
                        var mappings = ArrayItems(Field(constant, "pptrCurveMapping"));
                        if (mappings.Count == 0) continue;
                        var materialAssets = mappings.Select(value => Resolve(members, clip.Member, ReadPointer(value), false)).ToArray();
                        if (!materialAssets.Any(asset => asset.Info.GetTypeId(asset.Member.Assets.file) == (int)AssetClassID.Material)) continue;
                        if (Field(clipTree, "m_Legacy").AsBool || Field(clipTree, "m_Compressed").AsBool
                            || ArrayItems(Field(clipTree, "m_PPtrCurves")).Count != 0)
                            throw new NotSupportedException("Animated Material source requires its compiled, non-legacy, non-compressed native clip bindings.");
                        var bindings = ArrayItems(Field(constant, "genericBindings")).Where(binding => Field(binding, "isPPtrCurve").AsInt != 0).ToArray();
                        if (bindings.Length != 1 || Field(bindings[0], "typeID").AsInt != (int)AssetClassID.MeshRenderer
                            || Field(bindings[0], "customType").AsInt != 21 || Field(bindings[0], "attribute").AsUInt != 0
                            || Field(bindings[0], "isPPtrCurve").AsInt != 1
                            || ReadPointer(Field(bindings[0], "script")).PathId != 0
                            || ReadPointer(Field(bindings[0], "script")).FileId != 0)
                            throw new NotSupportedException("Animated Material source requires one compiled native MeshRenderer slot-zero PPtr binding; other binding topologies remain unqualified.");
                        foreach (var material in materialAssets) RequireType(material, AssetClassID.Material, "animated Material PPtr target");
                        uint pathHash = Field(bindings[0], "path").AsUInt;
                        var targets = Descendants(node, "").Where(pair => AnimationPathHash(pair.Item2) == pathHash).Select(pair => pair.Item1).ToArray();
                        if (targets.Length != 1) throw new InvalidDataException("Animated Material binding has no unique source Transform path.");
                        var renderers = Components(targets[0]).Where(asset => asset.Info.GetTypeId(asset.Member.Assets.file) == (int)AssetClassID.MeshRenderer).ToArray();
                        if (renderers.Length != 1) throw new InvalidDataException("Animated Material binding has no unique source MeshRenderer.");
                        var renderer = renderers[0]; var rendererTree = GetBaseField(manager, renderer.Member, renderer.Info);
                        if (ArrayItems(Field(rendererTree, "m_Materials")).Count != 1)
                            throw new NotSupportedException("Animated Material source slot-zero binding requires one original MeshRenderer Material slot.");
                        foreach (var material in materialAssets)
                        {
                            var materialTree = GetBaseField(manager, material.Member, material.Info);
                            var shader = Resolve(members, material.Member, ReadPointer(Field(materialTree, "m_Shader")), false);
                            RequireType(shader, AssetClassID.Shader, "animated Material Shader");
                            result.Add(new AnimatedMaterialSource { Material = material.Identity, Shader = shader.Identity,
                                Animator = animator.Identity, Controller = controller.Identity, Clip = clip.Identity, Renderer = renderer.Identity,
                                MaterialMemberId = material.Member.MemberId, ShaderMemberId = shader.Member.MemberId,
                                AnimatorMemberId = animator.Member.MemberId, ControllerMemberId = controller.Member.MemberId, ClipMemberId = clip.Member.MemberId, RendererMemberId = renderer.Member.MemberId,
                                AnimatorPath = node.Path, RendererPath = targets[0].Path });
                        }
                    }
                }
                return result.ToArray();

                IEnumerable<SerializedAsset> Components(AnimationNode node)
                {
                    foreach (var component in ArrayItems(Field(node.GameObject.Tree, "m_Component")))
                    {
                        var componentPointer = ReadPointer(Field(component, "component"));
                        if (componentPointer.PathId == 0) continue;
                        var asset = Resolve(members, node.GameObject.Member, componentPointer, false);
                        var tree = GetBaseField(manager, asset.Member, asset.Info);
                        if (!Resolve(members, asset.Member, ReadPointer(Field(tree, "m_GameObject")), false).Identity.Equals(node.GameObject.Identity))
                            throw new InvalidDataException("Animated Material component points to another source GameObject.");
                        yield return asset;
                    }
                }
            });

        private static IEnumerable<Tuple<AnimationNode, string>> Descendants(AnimationNode node, string path)
        {
            yield return Tuple.Create(node, path);
            foreach (var child in node.Children)
            {
                string name = Text(Field(child.GameObject.Tree, "m_Name"));
                if (name.Contains("/")) throw new NotSupportedException("Animated Material binding paths containing a name separator are ambiguous.");
                foreach (var descendant in Descendants(child, path.Length == 0 ? name : path + "/" + name)) yield return descendant;
            }
        }

        private static uint AnimationPathHash(string path)
        {
            uint crc = uint.MaxValue;
            foreach (byte value in Encoding.UTF8.GetBytes(path))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            return ~crc;
        }

        internal static Func<long, UnityEngine.Object> MapAnimatedMaterialOwner(GameObject sourcePrefab, GameObject root,
            IReadOnlyDictionary<Renderer, Renderer> origins, AnimatedMaterialSource[] sources, Material original, Material current,
            ShaderConversionReport report, Func<string, long, UnityEngine.Object> getObject,
            IDictionary<Material, AssetIdentity> materialOwners, JObject diagnostics)
        {
            if (!sourcePrefab || !root || !original || !current || origins == null || getObject == null)
                throw new InvalidDataException("Animated Material ownership requires its source prefab, captured clone origins and native lease getter.");
            var candidates = sources.Where(source => source.Shader.File == report.SerializedFile && source.Shader.PathId == report.ShaderPathId
                && getObject(source.MaterialMemberId, source.Material.PathId) == original).ToArray();
            var owners = candidates.Select(source => source.Material).Distinct().ToArray();
            if (owners.Length != 1 || materialOwners.Any(pair => pair.Value.Equals(owners[0]) && pair.Key != original))
                throw new InvalidDataException("Animated Material has no unique exact stored source owner.");
            var uses = root.GetComponentsInChildren<Renderer>(true).SelectMany(renderer => renderer.sharedMaterials
                .Select((material, slot) => new { renderer, material, slot })).Where(use => use.material == current).ToArray();
            if (uses.Length == 0) throw new InvalidDataException("Animated Material has no current controlled clone slot.");
            var witnesses = new List<Action>();
            foreach (var use in uses)
            {
                if (use.slot != 0 || !(use.renderer is MeshRenderer) || !origins.TryGetValue(use.renderer, out var sourceRenderer))
                    throw new InvalidDataException("Animated Material use lacks its captured source-to-clone MeshRenderer slot origin.");
                var matching = candidates.Where(source => Follow(sourcePrefab.transform, source.RendererPath).GetComponent<MeshRenderer>() == sourceRenderer).ToArray();
                if (matching.Length == 0) throw new InvalidDataException("Animated Material is used by a foreign source renderer.");
                foreach (var source in matching)
                {
                    var sourceAnimatorTransform = Follow(sourcePrefab.transform, source.AnimatorPath);
                    var sourceAnimators = sourceAnimatorTransform.GetComponents<Animator>();
                    var cloneAnimatorTransform = use.renderer.transform;
                    for (int index = source.RendererPath.Length; index > source.AnimatorPath.Length; index--) cloneAnimatorTransform = cloneAnimatorTransform.parent;
                    var cloneAnimators = cloneAnimatorTransform ? cloneAnimatorTransform.GetComponents<Animator>() : Array.Empty<Animator>();
                    if (sourceAnimators.Length != 1 || cloneAnimators.Length != 1)
                        throw new InvalidDataException("Animated Material source/clone Animator origin is ambiguous.");
                    var sourceAnimator = sourceAnimators[0]; var cloneAnimator = cloneAnimators[0];
                    var relativeRendererPath = source.RendererPath.Skip(source.AnimatorPath.Length).ToArray();
                    bool sourceAnimatorEnabled = sourceAnimator.enabled;
                    if (cloneAnimator.enabled != sourceAnimatorEnabled)
                        throw new InvalidDataException("Animated Material clone changed the original native Animator enabled state.");
                    var controller = getObject(source.ControllerMemberId, source.Controller.PathId) as RuntimeAnimatorController;
                    var clip = getObject(source.ClipMemberId, source.Clip.PathId) as AnimationClip;
                    void Validate()
                    {
                        if (!sourcePrefab || !root || !sourceRenderer || !use.renderer || !sourceAnimator || !cloneAnimator || !controller || !clip
                            || use.renderer.transform != root.transform && !use.renderer.transform.IsChildOf(root.transform)
                            || Follow(sourcePrefab.transform, source.RendererPath).GetComponent<MeshRenderer>() != sourceRenderer
                            || Follow(sourcePrefab.transform, source.AnimatorPath) != sourceAnimator.transform
                            || !sourceRenderer.transform.IsChildOf(sourceAnimator.transform)
                            || cloneAnimator.transform != root.transform && !cloneAnimator.transform.IsChildOf(root.transform)
                            || Follow(cloneAnimator.transform, relativeRendererPath) != use.renderer.transform
                            || sourceAnimator.enabled != sourceAnimatorEnabled || cloneAnimator.enabled != sourceAnimatorEnabled
                            || getObject(source.AnimatorMemberId, source.Animator.PathId) != sourceAnimator
                            || getObject(source.ControllerMemberId, source.Controller.PathId) != controller
                            || getObject(source.ClipMemberId, source.Clip.PathId) != clip
                            || sourceAnimator.runtimeAnimatorController != controller || cloneAnimator.runtimeAnimatorController != controller
                            || !controller.animationClips.Contains(clip)
                            || getObject(source.MaterialMemberId, source.Material.PathId) != original
                            || getObject(source.ShaderMemberId, source.Shader.PathId) != original.shader || original.shader != current.shader)
                            throw new InvalidDataException("Animated Material lost its exact source/controller/clip/Material/Shader or clone renderer provenance.");
                    }
                    Validate(); witnesses.Add(Validate);
                }
            }
            materialOwners.Add(original, owners[0]);
            if (!(diagnostics["animatedMaterialOwners"] is JArray entries)) diagnostics["animatedMaterialOwners"] = entries = new JArray();
            entries.Add(new JObject { ["serializedFile"] = owners[0].File, ["materialPathId"] = owners[0].PathId,
                ["nativeMaterialId"] = original.GetInstanceID(), ["cloneRendererIds"] = new JArray(uses.Select(use => use.renderer.GetInstanceID())),
                ["sourceClipPathIds"] = new JArray(candidates.Select(source => source.Clip.PathId).Distinct()),
                ["scope"] = "Exact selected-prefab Animator/controller/clip PPtrs and source-clone renderer origins; native lease getter identity. Existing owned runtime rejects subsequent slot drift." });
            return pathId =>
            {
                foreach (var validate in witnesses) validate();
                return getObject(candidates[0].MaterialMemberId, pathId);
            };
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
