using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using UnityEngine;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        internal static IReadOnlyList<PreviewNativeParticleRoleRequest> SelectGraphParticleRoles(OriginalUnadmittedShaderGraphResult graph, string assetAddress)
            => ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                var stack = new Stack<SerializedAsset>();
                stack.Push(FindTransform(manager, members, FindAsset(members[selection.MemberName], selection.PathId)));
                var visited = new HashSet<AssetIdentity>(); var result = new List<PreviewNativeParticleRoleRequest>();
                var oldProfiles = new Dictionary<ShaderConversionReport, int>();
                int OldProfile(ShaderConversionReport report)
                {
                    if (oldProfiles.TryGetValue(report, out var cached)) return cached;
                    var member = graph.Members.Single(value => value.OutputName == report.SerializedFile);
                    var bytes = member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
                    int result = 0;
                    try { PreviewMonoShaderContract.ReadBillboardParticleBodyTrailFeatureFamily(bytes, report); result = 2; }
                    catch (NotSupportedException)
                    {
                        try { PreviewMonoShaderContract.ReadBillboardParticleBodyTrailCompanionFeatureFamily(bytes, report); result = 1; }
                        catch (NotSupportedException) { }
                    }
                    oldProfiles.Add(report, result); return result;
                }
                var reports = IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray());
                while (stack.Count != 0)
                {
                    var transform = stack.Pop();
                    if (!visited.Add(transform.Identity)) throw new InvalidDataException("Particle role source Transform graph contains a cycle or duplicate.");
                    var go = Resolve(members, transform.Member, ReadPointer(Field(transform.Tree, "m_GameObject")), false);
                    var tree = GetBaseField(manager, go.Member, go.Info);
                    foreach (var component in ArrayItems(Field(tree, "m_Component")))
                    {
                        var pointer = ReadPointer(Field(component, "component")); if (pointer.PathId == 0) continue;
                        var renderer = Resolve(members, go.Member, pointer, false);
                        if (renderer.Info.GetTypeId(renderer.Member.Assets.file) != (int)AssetClassID.ParticleSystemRenderer) continue;
                        var rendererTree = GetBaseField(manager, renderer.Member, renderer.Info);
                        var slots = ArrayItems(Field(rendererTree, "m_Materials"));
                        var mode = (ParticleSystemRenderMode)Field(rendererTree, "m_RenderMode").AsInt;
                        if ((mode != ParticleSystemRenderMode.Billboard && mode != ParticleSystemRenderMode.Mesh) || slots.Count != 2
                            || !HasEnabledParticleTrails(manager, members, go.Member, tree)) continue;
                        var alignment = (ParticleSystemRenderSpace)Field(rendererTree, "m_RenderAlignment").AsInt;
                        var roles = new List<PreviewNativeParticleRoleRequest>();
                        for (int slot = 0; slot < 2; slot++)
                        {
                            var materialPointer = ReadPointer(slots[slot]); if (materialPointer.PathId == 0) break;
                            var material = Resolve(members, renderer.Member, materialPointer, false);
                            RequireType(material, AssetClassID.Material, "particle role Material");
                            var materialTree = GetBaseField(manager, material.Member, material.Info);
                            var shaderPointer = ReadPointer(Field(materialTree, "m_Shader")); if (shaderPointer.PathId == 0) break;
                            var shader = Resolve(members, material.Member, shaderPointer, false);
                            if (!reports.TryGetValue(shader.Member.Name, out var file) || !file.TryGetValue(shader.Info.PathId, out var report)) break;
                            roles.Add(new PreviewNativeParticleRoleRequest(renderer.Member.Name, renderer.Info.PathId, slot, material.Member.Name, material.Info.PathId, report));
                        }
                        if (roles.Count != 2) continue;
                        // The legacy pair owner qualifies only View-aligned Billboards.
                        // Other source alignments retain native geometry through exact roles.
                        bool capture = roles.Any(role => PreviewCameraCaptureArtifact.DeclaresCapture(role.Report));
                        bool oldOwner = !capture && mode == ParticleSystemRenderMode.Billboard && alignment == ParticleSystemRenderSpace.View
                            && roles.All(role => OldProfile(role.Report) != 0) && roles.Any(role => OldProfile(role.Report) == 2);
                        if (!oldOwner) result.AddRange(roles);
                    }
                    foreach (var childPointer in ArrayItems(Field(transform.Tree, "m_Children")))
                    {
                        var child = Resolve(members, transform.Member, ReadPointer(childPointer), false);
                        RequireTransformType(child, "particle role child Transform"); child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, transform); stack.Push(child);
                    }
                }
                return (IReadOnlyList<PreviewNativeParticleRoleRequest>)result.AsReadOnly();
            });
    }
}
