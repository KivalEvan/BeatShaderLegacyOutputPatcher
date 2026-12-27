using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    internal sealed class CaptureRendererEdit
    {
        internal readonly string Before, After;
        internal readonly long Renderer;
        internal readonly OriginalGraphPointerOccurrence[] Components;

        internal CaptureRendererEdit(string before, string after, long renderer, OriginalGraphPointerOccurrence[] components)
        { Before = before; After = after; Renderer = renderer; Components = components; }
    }

    // Opt-in only. An omitted component and its exclusive dependencies never reach Unity.
    internal sealed class CaptureRendererIsolation
    {
        private readonly OriginalUnadmittedShaderGraphResult graph;
        private readonly ILookup<(string, long), OriginalGraphPointerOccurrence> edges;
        private readonly Dictionary<(string, long), string> holds;
        private readonly Dictionary<OriginalGraphPointerOccurrence, string> pending = new Dictionary<OriginalGraphPointerOccurrence, string>();
        private readonly HashSet<OriginalGraphPointerOccurrence> removed = new HashSet<OriginalGraphPointerOccurrence>();
        private ILookup<(string, long), OriginalGraphPointerOccurrence> incoming;

        internal CaptureRendererIsolation(OriginalUnadmittedShaderGraphResult graph,
            ILookup<(string, long), OriginalGraphPointerOccurrence> edges, Dictionary<(string, long), string> holds)
        { this.graph = graph; this.edges = edges; this.holds = holds; }

        internal bool Empty => removed.Count == 0;
        internal bool IsHeld(OriginalGraphPointerOccurrence edge) => pending.ContainsKey(edge);
        internal bool Omitted(OriginalGraphPointerOccurrence edge) => removed.Contains(edge);

        internal bool TrySelect(HashSet<(string, long)> visited)
        {
            pending.Clear();
            incoming ??= graph.Pointers.Where(p => !p.RetentionOnlyPreload).ToLookup(p => (p.TargetMemberId, p.PathId));
            bool otherMesh = false;
            foreach (var id in visited)
            {
                var links = edges[id];
                var material = links.FirstOrDefault(p => p.OwnerClassId == 23 && p.TargetClassId == 21
                    && p.Field == "/m_Materials/Array/0");
                if (material == null) continue;
                var shader = edges[(material.TargetMemberId, material.PathId)].FirstOrDefault(p => p.Field == "/m_Shader" && p.TargetClassId == 48);
                if (shader == null) continue;
                if (!holds.TryGetValue((shader.TargetMemberId, shader.PathId), out string reason))
                {
                    if (!otherMesh)
                    {
                        var owner = links.FirstOrDefault(p => p.Field == "/m_GameObject" && p.FileId == 0);
                        otherMesh = owner != null && edges[(owner.TargetMemberId, owner.PathId)].Any(p => p.TargetClassId == 33
                            && edges[(p.TargetMemberId, p.PathId)].Any(m => m.Field == "/m_Mesh" && m.TargetClassId == 43));
                    }
                    continue;
                }
                // Accept one renderer slot, one local back-reference and no other live consumers.
                var references = incoming[id];
                if (links.Count() != 2 || references.Count() != 1) continue;
                var edge = references.First();
                if (edge.FileId != 0 || edge.OwnerClassId != 1 || edge.LiteralTargetType != "Component"
                    || !links.Any(p => p.Field == "/m_GameObject" && p.FileId == 0 && p.PathId == edge.OwnerPathId)
                    || edges[(edge.SourceMemberId, edge.OwnerPathId)].Count(p => p.TargetClassId == 23) != 1) continue;
                pending.Add(edge, reason);
            }
            return otherMesh && pending.Count != 0;
        }

        internal void Retain(string address, List<string> diagnostics)
        {
            foreach (var pair in pending.OrderBy(p => p.Key.SourceMemberId, StringComparer.Ordinal).ThenBy(p => p.Key.PathId))
            {
                var edge = pair.Key;
                removed.Add(edge);
                diagnostics.Add($"{address}: MeshRenderer {edge.SourceMemberId}/{edge.PathId} omitted. {pair.Value}");
            }
        }

        internal Dictionary<long, byte[]> Project(string member, byte[] bytes, OriginalGraphPointerOccurrence[] pointers,
            out Dictionary<long, CaptureRendererEdit> lineage)
        {
            lineage = null;
            if (Empty) return null;
            var edits = new Dictionary<long, byte[]>();
            var file = new AssetsFile();
            try
            {
                foreach (var edge in removed)
                {
                    if (edge.SourceMemberId != member) continue;
                    if (edits.Count == 0) file.Read(new MemoryStream(bytes, false));
                    var renderer = file.GetAssetInfo(edge.PathId);
                    var rendererTemplate = new AssetTypeTemplateField();
                    rendererTemplate.FromTypeTree(file.Metadata.TypeTreeTypes[renderer.TypeIdOrIndex]);
                    var rendererTree = rendererTemplate.MakeValue(file.Reader, file.Header.DataOffset + renderer.ByteOffset);
                    var materials = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(rendererTree, "m_Materials"), "Array");
                    OriginalContentArchive.Require(renderer.GetTypeId(file) == 23 && materials.Children.Count == 1,
                        "Renderer isolation requires exactly one serialized material slot.");
                    var info = file.GetAssetInfo(edge.OwnerPathId);
                    var template = new AssetTypeTemplateField();
                    template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                    var tree = template.MakeValue(file.Reader, file.Header.DataOffset + info.ByteOffset);
                    var array = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_Component"), "Array");
                    int index = array.Children.FindIndex(item => PreviewMonoShaderContract.Get(
                        PreviewMonoShaderContract.Get(item, "component"), "m_PathID").AsLong == edge.PathId);
                    OriginalContentArchive.Require(info.GetTypeId(file) == 1 && index > 0 && edge.Field == Component(index)
                        && tree.WriteToByteArray(file.Header.Endianness).AsSpan().SequenceEqual(
                            bytes.AsSpan(checked((int)(file.Header.DataOffset + info.ByteOffset)), checked((int)info.ByteSize))),
                        "Renderer isolation requires the exact serialized GameObject and component index.");
                    // Later components move one index. Rebase only their field paths, never their PPtr identities.
                    for (int i = index + 1; i < array.Children.Count; i++)
                    {
                        string field = Component(i);
                        int slot = Array.FindIndex(pointers, p => p.OwnerPathId == edge.OwnerPathId && p.Field == field);
                        OriginalContentArchive.Require(slot >= 0, "A following component lacks a graph pointer receipt.");
                        var p = pointers[slot];
                        pointers[slot] = new OriginalGraphPointerOccurrence {
                            SourceMemberId = p.SourceMemberId, OwnerPathId = p.OwnerPathId, OwnerClassId = p.OwnerClassId,
                            Field = Component(i - 1), LiteralTargetType = p.LiteralTargetType, FileId = p.FileId,
                            PathId = p.PathId, TargetMemberId = p.TargetMemberId, TargetClassId = p.TargetClassId
                        };
                    }
                    array.Children.RemoveAt(index);
                    array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                    var payload = tree.WriteToByteArray(file.Header.Endianness);
                    edits.Add(info.PathId, payload);
                    lineage ??= new Dictionary<long, CaptureRendererEdit>();
                    lineage.Add(info.PathId, new CaptureRendererEdit(OriginalContentLoadPlan.Hash(bytes,
                        checked((int)(file.Header.DataOffset + info.ByteOffset)), checked((int)info.ByteSize)),
                        OriginalContentLoadPlan.Hash(payload), edge.PathId, pointers.Where(p => p.OwnerPathId == info.PathId).ToArray()));
                }
            }
            finally { if (file.Reader != null) file.Close(); }
            return edits;
        }
        private static string Component(int index) => "/m_Component/Array/" + index + "/component";
    }
}
