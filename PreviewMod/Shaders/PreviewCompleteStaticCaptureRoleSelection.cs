using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using UnityEngine.Rendering;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        // Expand a positively proved nullable capture seed to every source consumer
        // of its named resource and, for opaque capture, the native opaque source
        // domain. A failing slot declines the complete closure.
        internal static IReadOnlyList<PreviewNativeParticleRoleRequest> SelectGraphCompleteStaticCaptureRoles(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress)
        {
            var seeds = SelectGraphNullableStaticCaptureRoles(graph, assetAddress);
            if (seeds.Count == 0) return Array.Empty<PreviewNativeParticleRoleRequest>();
            return ReadGraph(graph, (manager, members) =>
            {
                var reports = IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray());
                var families = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
                var captures = new Dictionary<ShaderConversionReport, PreviewCameraCapturePlan>();
                var snapshots = new Dictionary<byte[], PreviewMaterialArtifactSnapshot>();
                byte[] Bytes(ShaderConversionReport report)
                {
                    var member = graph.Members.Single(value => value.OutputName == report.SerializedFile);
                    return member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
                }
                PreviewCameraCapturePlan Capture(ShaderConversionReport report)
                {
                    if (!PreviewCameraCaptureArtifact.DeclaresCapture(report)) return null;
                    if (!captures.TryGetValue(report, out var capture))
                    {
                        capture = PreviewMonoShaderContract.ReadCameraCapture(Bytes(report), report).CameraCapture;
                        if (capture == null)
                            throw new NotSupportedException("A complete static capture array lost its exact capture resource.");
                        captures.Add(report, capture);
                    }
                    return capture;
                }
                var names = new HashSet<Tuple<string, int>>(seeds.Where(role => PreviewCameraCaptureArtifact.DeclaresCapture(role.Report))
                    .Select(role => Capture(role.Report)).Select(capture => Tuple.Create(capture.TextureName, capture.TextureDimension)));
                var sourceQueues = new Dictionary<AssetIdentity, int>();
                int SourceQueue(SerializedAsset material, SerializedAsset shader)
                {
                    if (sourceQueues.TryGetValue(material.Identity, out int queue)) return queue;
                    var materialTree = GetBaseField(manager, material.Member, material.Info);
                    queue = Field(materialTree, "m_CustomRenderQueue").AsInt;
                    if (queue == -1)
                    {
                        var shaderTree = GetBaseField(manager, shader.Member, shader.Info);
                        var subs = ArrayItems(Field(Field(shaderTree, "m_ParsedForm"), "m_SubShaders"));
                        if (subs.Count != 1) throw new NotSupportedException("Opaque capture discovery requires one exact source subshader for an inherited queue.");
                        var tags = ArrayItems(Field(Field(subs[0], "m_Tags"), "tags"))
                            .Where(pair => Field(pair, "first").AsString.Equals("Queue", StringComparison.OrdinalIgnoreCase)).ToArray();
                        if (tags.Length > 1) throw new InvalidDataException("A source Shader has ambiguous Queue tags.");
                        queue = tags.Length == 0 ? (int)RenderQueue.Geometry : ReadSourceRenderQueueTag(Field(tags[0], "second").AsString);
                    }
                    if (queue < 0 || queue > 5000) throw new NotSupportedException("A source queue is outside Unity's supported queue range.");
                    sourceQueues.Add(material.Identity, queue); return queue;
                }
                bool opaqueCapture = seeds.Where(role => PreviewCameraCaptureArtifact.DeclaresCapture(role.Report)).Any(role =>
                {
                    var material = FindAsset(members[role.MaterialFile], role.MaterialPathId);
                    var shader = Resolve(members, material.Member, ReadPointer(Field(GetBaseField(manager, material.Member, material.Info), "m_Shader")), false);
                    return SourceQueue(material, shader) <= (int)RenderQueue.GeometryLast;
                });
                PreviewMaterialPassFamily Family(ShaderConversionReport report)
                {
                    if (families.TryGetValue(report, out var family)) return family;
                    var bytes = Bytes(report);
                    if (!snapshots.TryGetValue(bytes, out var snapshot)) snapshots.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                    bool supported = PreviewCameraCaptureArtifact.DeclaresCapture(report)
                        ? snapshot.TryReadNativeNullableStaticCaptureFamily(report, out family)
                        : snapshot.TryReadNativeNullableStaticMaterialGroupsFamily(report, out family);
                    if (!supported)
                        throw new NotSupportedException("A complete named capture consumer array has an unproved native Material-group or camera-pass ABI: " + report.ShaderName + ".");
                    families.Add(report, family); return family;
                }
                var namedSources = new Dictionary<AssetIdentity, string[]>();
                bool ConsumesSelectedName(SerializedAsset shader)
                {
                    if (!namedSources.TryGetValue(shader.Identity, out var authoredNames))
                    {
                        var shaderTree = GetBaseField(manager, shader.Member, shader.Info);
                        authoredNames = ArrayItems(Field(Field(shaderTree, "m_ParsedForm"), "m_SubShaders"))
                            .SelectMany(sub => ArrayItems(Field(sub, "m_Passes"))).Where(pass => Field(pass, "m_Type").AsInt == 2)
                            .Select(pass => Field(pass, "m_TextureName").AsString).Where(name => !string.IsNullOrEmpty(name)).ToArray();
                        namedSources.Add(shader.Identity, authoredNames);
                    }
                    return authoredNames.Any(name => names.Any(key => key.Item1 == name));
                }
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                var stack = new Stack<SerializedAsset>();
                stack.Push(FindTransform(manager, members, FindAsset(members[selection.MemberName], selection.PathId)));
                var visited = new HashSet<AssetIdentity>(); var result = new List<PreviewNativeParticleRoleRequest>();
                while (stack.Count != 0)
                {
                    var transform = stack.Pop();
                    if (!visited.Add(transform.Identity)) throw new InvalidDataException("Complete capture source Transform graph contains a cycle or duplicate.");
                    var go = Resolve(members, transform.Member, ReadPointer(Field(transform.Tree, "m_GameObject")), false);
                    var tree = GetBaseField(manager, go.Member, go.Info);
                    var components = ArrayItems(Field(tree, "m_Component")).Select(component => ReadPointer(Field(component, "component")))
                        .Where(pointer => pointer.PathId != 0).Select(pointer => Resolve(members, go.Member, pointer, false)).ToArray();
                    foreach (var renderer in components)
                    {
                        var rendererTree = GetBaseField(manager, renderer.Member, renderer.Info);
                        if (!rendererTree.Children.Any(child => child.FieldName == "m_Materials")) continue;
                        var slots = ArrayItems(Field(rendererTree, "m_Materials"));
                        var materials = new SerializedAsset[slots.Count]; var slotReports = new ShaderConversionReport[slots.Count];
                        bool affected = false;
                        for (int slot = 0; slot < slots.Count; slot++)
                        {
                            var pointer = ReadPointer(slots[slot]);
                            if (pointer.PathId == 0)
                            {
                                if (pointer.FileId != 0) throw new InvalidDataException("A complete capture array has a malformed nonlocal null pointer.");
                                continue;
                            }
                            var material = Resolve(members, renderer.Member, pointer, false); RequireType(material, AssetClassID.Material, "complete capture Material");
                            materials[slot] = material;
                            var shaderPointer = ReadPointer(Field(GetBaseField(manager, material.Member, material.Info), "m_Shader"));
                            if (shaderPointer.PathId == 0) continue;
                            var shader = Resolve(members, material.Member, shaderPointer, false);
                            RequireType(shader, AssetClassID.Shader, "complete capture Shader");
                            // Source discovery precedes report eligibility: a missing report
                            // must not silently erase another consumer of the named resource.
                            affected |= ConsumesSelectedName(shader);
                            affected |= opaqueCapture && SourceQueue(material, shader) <= (int)RenderQueue.GeometryLast;
                            if (reports.TryGetValue(shader.Member.Name, out var file) && file.TryGetValue(shader.Info.PathId, out var report))
                                slotReports[slot] = report;
                        }
                        if (!affected) continue;
                        if (renderer.Info.GetTypeId(renderer.Member.Assets.file) != (int)AssetClassID.MeshRenderer)
                            throw new NotSupportedException("A named capture or its opaque source domain has a consumer outside the complete static MeshRenderer owner.");
                        var filters = components.Where(component => component.Info.GetTypeId(component.Member.Assets.file) == (int)AssetClassID.MeshFilter).ToArray();
                        if (filters.Length != 1) throw new NotSupportedException("A complete capture array has no unique original MeshFilter.");
                        var meshPointer = ReadPointer(Field(GetBaseField(manager, filters[0].Member, filters[0].Info), "m_Mesh"));
                        if (meshPointer.PathId == 0) throw new NotSupportedException("A complete capture array has no original Mesh owner.");
                        RequireType(Resolve(members, filters[0].Member, meshPointer, false), AssetClassID.Mesh, "complete capture Mesh");
                        var nulls = Enumerable.Range(0, slots.Count).Where(slot => materials[slot] == null).ToArray();
                        for (int slot = 0; slot < slots.Count; slot++)
                        {
                            if (materials[slot] == null) continue;
                            var report = slotReports[slot];
                            if (report == null) throw new NotSupportedException("A complete capture array has a non-null slot without its exact converted Shader report.");
                            var family = Family(report); var capture = PreviewCameraCaptureArtifact.DeclaresCapture(report) ? Capture(report) : null;
                            if (capture != null && !names.Contains(Tuple.Create(capture.TextureName, capture.TextureDimension)))
                                throw new NotSupportedException("One complete native capture array crosses another named resource domain.");
                            result.Add(PreviewNativeParticleRoleRequest.ForCompleteStaticCaptureArray(renderer.Member.Name, renderer.Info.PathId,
                                slot, materials[slot].Member.Name, materials[slot].Info.PathId, report, slots.Count, nulls,
                                capture == null ? null : family));
                        }
                    }
                    foreach (var pointer in ArrayItems(Field(transform.Tree, "m_Children")))
                    {
                        var child = Resolve(members, transform.Member, ReadPointer(pointer), false);
                        RequireTransformType(child, "complete capture child Transform"); child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, transform); stack.Push(child);
                    }
                }
                if (!seeds.All(seed => result.Any(role => role.RendererFile == seed.RendererFile && role.RendererPathId == seed.RendererPathId && role.Slot == seed.Slot)))
                    throw new InvalidDataException("The complete named capture closure omitted a source seed role.");
                return (IReadOnlyList<PreviewNativeParticleRoleRequest>)result.AsReadOnly();
            });
        }

        private static int ReadSourceRenderQueueTag(string tag)
        {
            string value = tag.Trim(); int split = value.IndexOfAny(new[] { '+', '-' });
            string name = split < 0 ? value : value.Substring(0, split).Trim();
            int offset = 0;
            if (split >= 0 && !int.TryParse(value.Substring(split), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out offset))
                throw new NotSupportedException("A source Queue tag has an unsupported offset: " + tag + ".");
            int basis;
            if (name.Equals("Background", StringComparison.OrdinalIgnoreCase)) basis = (int)RenderQueue.Background;
            else if (name.Equals("Geometry", StringComparison.OrdinalIgnoreCase)) basis = (int)RenderQueue.Geometry;
            else if (name.Equals("AlphaTest", StringComparison.OrdinalIgnoreCase)) basis = (int)RenderQueue.AlphaTest;
            else if (name.Equals("Transparent", StringComparison.OrdinalIgnoreCase)) basis = (int)RenderQueue.Transparent;
            else if (name.Equals("Overlay", StringComparison.OrdinalIgnoreCase)) basis = (int)RenderQueue.Overlay;
            else throw new NotSupportedException("A source Queue tag has an unsupported named queue: " + tag + ".");
            long result = (long)basis + offset;
            if (result < 0 || result > 5000) throw new NotSupportedException("A source Queue tag is outside Unity's supported queue range.");
            return (int)result;
        }
    }
}
