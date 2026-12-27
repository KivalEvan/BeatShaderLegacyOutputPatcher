using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Rendering;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        internal sealed class StaticMeshInputSource
        {
            internal VertexAttribute MissingAttribute;
            internal AssetIdentity Renderer, Filter, Mesh;
            internal string RendererMemberId, FilterMemberId, MeshMemberId;
            internal int[] Path, Offsets;
            internal int VertexCount, SubmeshCount, IndexFormat;
            internal uint[] IndexCounts;
            internal AssetIdentity?[] Materials;
            internal VertexAttributeDescriptor[] Attributes;
        }

        // Source metadata supplies absence and schema; live Mesh state alone cannot prove authored absence.
        internal static StaticMeshInputSource[] ReadStaticNormalSources(OriginalUnadmittedShaderGraphResult graph, string address)
            => ReadStaticMeshInputSources(graph, address, VertexAttribute.Normal);

        internal static StaticMeshInputSource[] ReadStaticTangentSources(OriginalUnadmittedShaderGraphResult graph, string address)
            => ReadStaticMeshInputSources(graph, address, VertexAttribute.Tangent);

        private static StaticMeshInputSource[] ReadStaticMeshInputSources(OriginalUnadmittedShaderGraphResult graph, string address,
            VertexAttribute missingAttribute)
        {
            if (missingAttribute != VertexAttribute.Normal && missingAttribute != VertexAttribute.Tangent)
                throw new ArgumentOutOfRangeException(nameof(missingAttribute));
            return ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, address);
                var root = FindTransform(manager, members, FindAsset(members[selection.MemberName], selection.PathId));
                var stack = new Stack<(SerializedAsset transform, int[] path)>();
                stack.Push((root, Array.Empty<int>()));
                var visited = new HashSet<AssetIdentity>();
                var result = new List<StaticMeshInputSource>();
                while (stack.Count != 0)
                {
                    var node = stack.Pop();
                    if (!visited.Add(node.transform.Identity)) throw new InvalidDataException("Static input source hierarchy has a cycle or duplicate child.");
                    node.transform.Tree = GetBaseField(manager, node.transform.Member, node.transform.Info);
                    var go = Resolve(members, node.transform.Member, ReadPointer(Field(node.transform.Tree, "m_GameObject")), false);
                    RequireType(go, AssetClassID.GameObject, "static input source GameObject");
                    var components = ArrayItems(Field(GetBaseField(manager, go.Member, go.Info), "m_Component"))
                        .Select(component => ReadPointer(Field(component, "component"))).Where(pointer => pointer.PathId != 0)
                        .Select(pointer => Resolve(members, go.Member, pointer, false)).ToArray();
                    var renderers = components.Where(component => component.Info.GetTypeId(component.Member.Assets.file) == (int)AssetClassID.MeshRenderer).ToArray();
                    var filters = components.Where(component => component.Info.GetTypeId(component.Member.Assets.file) == (int)AssetClassID.MeshFilter).ToArray();
                    if (renderers.Length == 1 && filters.Length == 1)
                    {
                        var renderer = renderers[0]; var filter = filters[0];
                        var rendererTree = GetBaseField(manager, renderer.Member, renderer.Info);
                        var filterTree = GetBaseField(manager, filter.Member, filter.Info);
                        if (!Resolve(members, renderer.Member, ReadPointer(Field(rendererTree, "m_GameObject")), false).Identity.Equals(go.Identity)
                            || !Resolve(members, filter.Member, ReadPointer(Field(filterTree, "m_GameObject")), false).Identity.Equals(go.Identity))
                            throw new InvalidDataException("Static input source components select another GameObject.");
                        var meshPointer = ReadPointer(Field(filterTree, "m_Mesh"));
                        bool NullPointer(AssetTypeValueField value)
                        {
                            var pointer = ReadPointer(value);
                            return pointer.PathId == 0 && pointer.FileId == 0;
                        }
                        bool noAdditionalStreams = NullPointer(Field(rendererTree, "m_AdditionalVertexStreams"))
                            && (!rendererTree.Children.Any(field => field.FieldName == "m_EnlightenVertexStream")
                                || NullPointer(Field(rendererTree, "m_EnlightenVertexStream")));
                        var batch = Field(rendererTree, "m_StaticBatchInfo");
                        if (meshPointer.PathId != 0 && noAdditionalStreams && NullPointer(Field(rendererTree, "m_StaticBatchRoot"))
                            && Field(batch, "firstSubMesh").AsInt == 0 && Field(batch, "subMeshCount").AsInt == 0)
                        {
                            var mesh = Resolve(members, filter.Member, meshPointer, false);
                            RequireType(mesh, AssetClassID.Mesh, "static input source Mesh");
                            var tree = GetBaseField(manager, mesh.Member, mesh.Info);
                            var vertex = Field(tree, "m_VertexData");
                            var channels = ArrayItems(Field(vertex, "m_Channels"));
                            var compressed = Field(tree, "m_CompressedMesh");
                            bool normal = missingAttribute == VertexAttribute.Normal;
                            bool noStreamedTangent = normal || tree.Children.Any(field => field.FieldName == "m_StreamData")
                                && string.IsNullOrEmpty(Field(Field(tree, "m_StreamData"), "path").AsString)
                                && Field(Field(tree, "m_StreamData"), "size").AsUInt == 0;
                            if (channels.Count == 14 && Field(channels[(int)missingAttribute], "dimension").AsInt == 0
                                && Field(Field(compressed, normal ? "m_Normals" : "m_Tangents"), "m_NumItems").AsUInt == 0
                                && Field(Field(compressed, normal ? "m_NormalSigns" : "m_TangentSigns"), "m_NumItems").AsUInt == 0
                                && noStreamedTangent)
                            {
                                var attributes = new List<VertexAttributeDescriptor>(); var offsets = new List<int>(); bool supported = true;
                                for (int channel = 0; channel < channels.Count; channel++)
                                {
                                    int dimension = Field(channels[channel], "dimension").AsInt;
                                    if (dimension == 0) continue;
                                    int format = Field(channels[channel], "format").AsInt;
                                    int stream = Field(channels[channel], "stream").AsInt;
                                    if (dimension < 1 || dimension > 4 || stream < 0 || stream > 3
                                        || !Enum.IsDefined(typeof(VertexAttributeFormat), format)) { supported = false; break; }
                                    attributes.Add(new VertexAttributeDescriptor((VertexAttribute)channel, (VertexAttributeFormat)format, dimension, stream));
                                    offsets.Add(Field(channels[channel], "offset").AsInt);
                                }
                                var submeshes = ArrayItems(Field(tree, "m_SubMeshes"));
                                uint vertices = Field(vertex, "m_VertexCount").AsUInt;
                                int indexFormat = Field(tree, "m_IndexFormat").AsInt;
                                if (supported && vertices > 0 && vertices <= int.MaxValue && attributes.Count != 0
                                    && (indexFormat == 0 || indexFormat == 1) && submeshes.Count != 0
                                    && submeshes.All(submesh => Field(submesh, "topology").AsInt == 0))
                                    result.Add(new StaticMeshInputSource { MissingAttribute = missingAttribute, Renderer = renderer.Identity, Filter = filter.Identity, Mesh = mesh.Identity,
                                        RendererMemberId = renderer.Member.MemberId, FilterMemberId = filter.Member.MemberId, MeshMemberId = mesh.Member.MemberId,
                                        Path = node.path, Attributes = attributes.ToArray(), Offsets = offsets.ToArray(), VertexCount = (int)vertices,
                                        SubmeshCount = submeshes.Count, IndexFormat = indexFormat,
                                        IndexCounts = submeshes.Select(submesh => Field(submesh, "indexCount").AsUInt).ToArray(),
                                        Materials = ArrayItems(Field(rendererTree, "m_Materials")).Select(value =>
                                        {
                                            var pointer = ReadPointer(value);
                                            if (pointer.PathId == 0) return (AssetIdentity?)null;
                                            var material = Resolve(members, renderer.Member, pointer, false);
                                            RequireType(material, AssetClassID.Material, "static input source Material slot");
                                            return (AssetIdentity?)material.Identity;
                                        }).ToArray() });
                            }
                        }
                    }
                    var children = ArrayItems(Field(node.transform.Tree, "m_Children"));
                    for (int index = children.Count - 1; index >= 0; index--)
                    {
                        var child = Resolve(members, node.transform.Member, ReadPointer(children[index]), false);
                        RequireTransformType(child, "static input source child"); child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, node.transform);
                        stack.Push((child, node.path.Concat(new[] { index }).ToArray()));
                    }
                }
                return result.ToArray();
            });
        }

        internal static Func<MeshRenderer, Mesh, int, bool> MapStaticNormalSources(GameObject sourcePrefab, GameObject root,
            IReadOnlyDictionary<Renderer, Renderer> origins, StaticMeshInputSource[] sources, MeshRenderer[] consumers,
            Material current, AssetIdentity materialOwner, AnimatedMaterialSource[] animatedSources, bool retainsAnimatedOwner,
            Func<string, long, UnityEngine.Object> getObject, out Action validateSource)
            => MapStaticMeshInputSources(sourcePrefab, root, origins, sources, consumers, current, materialOwner, animatedSources,
                retainsAnimatedOwner, getObject, VertexAttribute.Normal, out validateSource);

        internal static Func<MeshRenderer, Mesh, int, bool> MapStaticTangentSources(GameObject sourcePrefab, GameObject root,
            IReadOnlyDictionary<Renderer, Renderer> origins, StaticMeshInputSource[] sources, MeshRenderer[] consumers,
            Material current, AssetIdentity materialOwner, AnimatedMaterialSource[] animatedSources, bool retainsAnimatedOwner,
            Func<string, long, UnityEngine.Object> getObject, out Action validateSource)
            => MapStaticMeshInputSources(sourcePrefab, root, origins, sources, consumers, current, materialOwner, animatedSources,
                retainsAnimatedOwner, getObject, VertexAttribute.Tangent, out validateSource);

        private static Func<MeshRenderer, Mesh, int, bool> MapStaticMeshInputSources(GameObject sourcePrefab, GameObject root,
            IReadOnlyDictionary<Renderer, Renderer> origins, StaticMeshInputSource[] sources, MeshRenderer[] consumers,
            Material current, AssetIdentity materialOwner, AnimatedMaterialSource[] animatedSources, bool retainsAnimatedOwner,
            Func<string, long, UnityEngine.Object> getObject, VertexAttribute missingAttribute, out Action validateSource)
        {
            if (!sourcePrefab || !root || !current || origins == null || sources == null || getObject == null)
                throw new InvalidDataException("Static inherited inputs require exact source and clone graph ownership.");
            var witnesses = new List<(MeshRenderer clone, MeshFilter cloneFilter, MeshRenderer source, MeshFilter sourceFilter, Mesh mesh,
                StaticMeshInputSource metadata, int[] slots, int[] strides, SubMeshDescriptor[] submeshes, string animatedMaterialCandidates)>();
            foreach (var clone in consumers)
            {
                var cloneFilter = clone.GetComponent<MeshFilter>(); var mesh = cloneFilter ? cloneFilter.sharedMesh : null;
                if (!mesh || mesh.vertexCount == 0 || mesh.HasVertexAttribute(missingAttribute)) continue;
                if (!origins.TryGetValue(clone, out var origin) || !(origin is MeshRenderer source))
                    throw new InvalidDataException("Static inherited inputs lack the captured source Renderer origin.");
                var matches = sources.Where(candidate => candidate.MissingAttribute == missingAttribute
                    && getObject(candidate.RendererMemberId, candidate.Renderer.PathId) == source).ToArray();
                if (matches.Length != 1) throw new InvalidDataException("Static missing " + missingAttribute + " has no unique exact serialized source Mesh absence.");
                var metadata = matches[0];
                var sourceFilter = getObject(metadata.FilterMemberId, metadata.Filter.PathId) as MeshFilter;
                var slots = clone.sharedMaterials.Select((material, slot) => new { material, slot })
                    .Where(use => use.material == current).Select(use => use.slot).ToArray();
                if (slots.Length == 0 || slots.Any(slot => !OwnsStaticMeshInputMaterialSlot(metadata, slot, materialOwner, animatedSources, retainsAnimatedOwner)))
                    throw new InvalidDataException("Static inherited inputs lack an exact serialized or retained animated Material slot owner.");
                var strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
                var submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray();
                var animatedMaterialCandidates = string.Join(",", (animatedSources ?? Array.Empty<AnimatedMaterialSource>())
                    .Where(candidate => candidate.Renderer.Equals(metadata.Renderer))
                    .Select(candidate => candidate.MaterialMemberId + ":" + candidate.Material.PathId).Distinct());
                witnesses.Add((clone, cloneFilter, source, sourceFilter, mesh, metadata, slots, strides, submeshes, animatedMaterialCandidates));
            }
            if (witnesses.Count == 0) throw new InvalidDataException("Static inherited inputs have no exact absent-" + missingAttribute + " consumer.");
            void Validate(string phase)
            {
                if (!sourcePrefab || !root || !current) throw new InvalidDataException("Static inherited input ownership expired.");
                foreach (var witness in witnesses)
                {
                    var data = witness.metadata; var mesh = witness.mesh;
                    if (data.MissingAttribute != missingAttribute || !witness.clone || !witness.cloneFilter || !witness.source || !witness.sourceFilter || !mesh
                        || witness.clone.transform != root.transform && !witness.clone.transform.IsChildOf(root.transform)
                        || !origins.TryGetValue(witness.clone, out var origin) || origin != witness.source
                        || Follow(sourcePrefab.transform, data.Path).GetComponent<MeshRenderer>() != witness.source
                        || getObject(data.RendererMemberId, data.Renderer.PathId) != witness.source
                        || getObject(data.FilterMemberId, data.Filter.PathId) != witness.sourceFilter
                        || getObject(data.MeshMemberId, data.Mesh.PathId) != mesh
                        || witness.source.GetComponent<MeshFilter>() != witness.sourceFilter || witness.clone.GetComponent<MeshFilter>() != witness.cloneFilter
                        || witness.sourceFilter.sharedMesh != mesh || witness.cloneFilter.sharedMesh != mesh
                        || witness.source.additionalVertexStreams || witness.clone.additionalVertexStreams
                        || witness.source.enlightenVertexStream || witness.clone.enlightenVertexStream
                        || mesh.vertexCount != data.VertexCount || mesh.subMeshCount != data.SubmeshCount || (int)mesh.indexFormat != data.IndexFormat
                        || mesh.vertexBufferCount != witness.strides.Length
                        || mesh.HasVertexAttribute(missingAttribute) || !mesh.GetVertexAttributes().SequenceEqual(data.Attributes))
                        throw new InvalidDataException("Static inherited inputs lost exact source/clone Mesh identity or serialized schema.");
                    var materials = witness.clone.sharedMaterials;
                    if (materials.Length != data.Materials.Length || witness.slots.Any(slot => slot >= materials.Length || materials[slot] != current))
                        throw new InvalidDataException("Static inherited inputs changed an exact original Material slot."
                            + $" Phase={phase}, frame={Time.frameCount}, cloneRendererId={witness.clone.GetInstanceID()}, sourceRendererPathId={data.Renderer.PathId}, meshId={mesh.GetInstanceID()}."
                            + $" ExpectedCurrentMaterialId={current.GetInstanceID()}, storedMaterialOwnerPathId={materialOwner.PathId}, ownedSlots=[{string.Join(",", witness.slots)}], expectedSlotCount={data.Materials.Length}, observedSlotCount={materials.Length}."
                            + $" ObservedMaterials=[{string.Join(",", materials.Select((material, slot) =>
                            {
                                var shader = material ? material.shader : null;
                                return slot + ":MaterialId=" + (material ? material.GetInstanceID() : 0) + ",Name='" + (material ? material.name : "<null>")
                                    + "',ShaderId=" + (shader ? shader.GetInstanceID() : 0) + ",ShaderName='" + (shader ? shader.name : "<null>") + "'";
                            }))}], serializedSlotPathIds=[{string.Join(",", data.Materials.Select(material => material.HasValue ? material.Value.PathId : 0))}], compiledAnimatedMaterialCandidates=[{witness.animatedMaterialCandidates}].");
                    for (int index = 0; index < data.Attributes.Length; index++)
                        if (mesh.GetVertexAttributeOffset(data.Attributes[index].attribute) != data.Offsets[index])
                            throw new InvalidDataException("Static inherited inputs changed an original attribute offset.");
                    for (int index = 0; index < witness.strides.Length; index++)
                        if (mesh.GetVertexBufferStride(index) != witness.strides[index])
                            throw new InvalidDataException("Static inherited inputs changed an original vertex-buffer stride.");
                    for (int index = 0; index < data.SubmeshCount; index++)
                        if (mesh.GetTopology(index) != MeshTopology.Triangles || mesh.GetIndexCount(index) != data.IndexCounts[index]
                            || !mesh.GetSubMesh(index).Equals(witness.submeshes[index]))
                            throw new InvalidDataException("Static inherited inputs changed an original submesh schema.");
                }
            }
            Validate("source-map"); validateSource = () => Validate("source-owning-getter");
            return (renderer, mesh, slot) =>
            {
                Validate("static-input-owner");
                return witnesses.Any(witness => witness.clone == renderer && witness.mesh == mesh && witness.slots.Contains(slot))
                    && slot >= 0 && slot < mesh.subMeshCount && slot < renderer.sharedMaterials.Length && renderer.sharedMaterials[slot] == current;
            };
        }

        internal static bool OwnsStaticMeshInputMaterialSlot(StaticMeshInputSource source, int slot, AssetIdentity materialOwner,
            AnimatedMaterialSource[] animatedSources, bool retainsAnimatedOwner)
            => slot >= 0 && slot < source.Materials.Length
                && (source.Materials[slot].HasValue && source.Materials[slot].Value.Equals(materialOwner)
                    || retainsAnimatedOwner && slot == 0 && animatedSources != null && animatedSources.Any(animation =>
                        animation.Material.Equals(materialOwner) && animation.Renderer.Equals(source.Renderer)));
    }
}
