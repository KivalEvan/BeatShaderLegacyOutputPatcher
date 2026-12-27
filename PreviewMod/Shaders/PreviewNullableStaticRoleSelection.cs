using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        internal static IReadOnlyList<PreviewNativeParticleRoleRequest> SelectGraphNullableStaticRoles(OriginalUnadmittedShaderGraphResult graph, string assetAddress)
            => SelectGraphNullableStaticRoles(graph, assetAddress, false);

        // Preparation is separate until a complete stock native-list/capture owner
        // can retain original array/null/overlay and first-use queue semantics.
        internal static IReadOnlyList<PreviewNativeParticleRoleRequest> SelectGraphNullableStaticCaptureRoles(OriginalUnadmittedShaderGraphResult graph, string assetAddress)
            => SelectGraphNullableStaticRoles(graph, assetAddress, true);

        private static IReadOnlyList<PreviewNativeParticleRoleRequest> SelectGraphNullableStaticRoles(OriginalUnadmittedShaderGraphResult graph, string assetAddress, bool captures)
            => ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                var stack = new Stack<SerializedAsset>();
                stack.Push(FindTransform(manager, members, FindAsset(members[selection.MemberName], selection.PathId)));
                var visited = new HashSet<AssetIdentity>(); var result = new List<PreviewNativeParticleRoleRequest>();
                var reports = IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray());
                var supported = new Dictionary<ShaderConversionReport, bool>();
                var captureFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
                var snapshots = new Dictionary<byte[], PreviewMaterialArtifactSnapshot>();
                while (stack.Count != 0)
                {
                    var transform = stack.Pop();
                    if (!visited.Add(transform.Identity)) throw new InvalidDataException("Nullable static source Transform graph contains a cycle or duplicate.");
                    var go = Resolve(members, transform.Member, ReadPointer(Field(transform.Tree, "m_GameObject")), false);
                    var tree = GetBaseField(manager, go.Member, go.Info);
                    var components = ArrayItems(Field(tree, "m_Component")).Select(component => ReadPointer(Field(component, "component")))
                        .Where(pointer => pointer.PathId != 0).Select(pointer => Resolve(members, go.Member, pointer, false)).ToArray();
                    var filters = components.Where(component => component.Info.GetTypeId(component.Member.Assets.file) == (int)AssetClassID.MeshFilter).ToArray();
                    foreach (var renderer in components.Where(component => component.Info.GetTypeId(component.Member.Assets.file) == (int)AssetClassID.MeshRenderer))
                    {
                        if (filters.Length != 1) continue;
                        var meshPointer = ReadPointer(Field(GetBaseField(manager, filters[0].Member, filters[0].Info), "m_Mesh"));
                        if (meshPointer.PathId == 0) continue;
                        RequireType(Resolve(members, filters[0].Member, meshPointer, false), AssetClassID.Mesh, "nullable static Mesh");
                        var slots = ArrayItems(Field(GetBaseField(manager, renderer.Member, renderer.Info), "m_Materials"));
                        if (!slots.Any(slot => ReadPointer(slot).PathId == 0) || slots.All(slot => ReadPointer(slot).PathId == 0)) continue;
                        var roles = new List<PreviewNativeParticleRoleRequest>(); bool complete = true, hasCapture = false;
                        for (int slot = 0; slot < slots.Count; slot++)
                        {
                            var pointer = ReadPointer(slots[slot]);
                            if (pointer.PathId == 0)
                            {
                                if (pointer.FileId != 0) throw new InvalidDataException("A nullable static slot has a malformed nonlocal null pointer.");
                                continue;
                            }
                            var material = Resolve(members, renderer.Member, pointer, false); RequireType(material, AssetClassID.Material, "nullable static Material");
                            var shaderPointer = ReadPointer(Field(GetBaseField(manager, material.Member, material.Info), "m_Shader"));
                            if (shaderPointer.PathId == 0) { complete = false; break; }
                            var shader = Resolve(members, material.Member, shaderPointer, false);
                            if (!reports.TryGetValue(shader.Member.Name, out var file) || !file.TryGetValue(shader.Info.PathId, out var report)) { complete = false; break; }
                            if (!supported.TryGetValue(report, out bool eligible))
                            {
                                var member = graph.Members.Single(value => value.OutputName == report.SerializedFile);
                                var bytes = member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
                                if (!snapshots.TryGetValue(bytes, out var snapshot)) snapshots.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                                if (PreviewCameraCaptureArtifact.DeclaresCapture(report))
                                {
                                    PreviewMaterialPassFamily captureFamily = null;
                                    eligible = captures && snapshot.TryReadNativeNullableStaticCaptureFamily(report, out captureFamily);
                                    if (eligible) captureFamilies.Add(report, captureFamily);
                                }
                                else eligible = snapshot.TryReadNativeNullableStaticMaterialGroupsFamily(report, out var family);
                                supported.Add(report, eligible);
                            }
                            if (!eligible) { complete = false; break; }
                            var nullSlots = Enumerable.Range(0, slots.Count).Where(index => ReadPointer(slots[index]).PathId == 0);
                            if (captureFamilies.TryGetValue(report, out var selectedCapture))
                            {
                                hasCapture = true;
                                roles.Add(new PreviewNativeParticleRoleRequest(renderer.Member.Name, renderer.Info.PathId, slot, material.Member.Name,
                                    material.Info.PathId, report, slots.Count, nullSlots, selectedCapture));
                            }
                            else roles.Add(new PreviewNativeParticleRoleRequest(renderer.Member.Name, renderer.Info.PathId, slot, material.Member.Name,
                                material.Info.PathId, report, slots.Count, nullSlots));
                        }
                        if (complete && (!captures || hasCapture)) result.AddRange(roles);
                    }
                    foreach (var childPointer in ArrayItems(Field(transform.Tree, "m_Children")))
                    {
                        var child = Resolve(members, transform.Member, ReadPointer(childPointer), false);
                        RequireTransformType(child, "nullable static child Transform"); child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, transform); stack.Push(child);
                    }
                }
                return (IReadOnlyList<PreviewNativeParticleRoleRequest>)result.AsReadOnly();
            });
    }
}
