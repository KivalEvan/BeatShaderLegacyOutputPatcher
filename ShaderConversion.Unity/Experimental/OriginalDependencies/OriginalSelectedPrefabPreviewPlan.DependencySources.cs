using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    public sealed partial class OriginalSelectedPrefabPreviewPlan
    {
        // Preserve every original root occurrence without interpreting fallback or
        // UsePass names. This supplies neither native linking nor pass composition.
        private static IReadOnlyDictionary<(string member, long id), (string hash, bool fallback)> ReadReferencedShaderSources(
            OriginalUnadmittedShaderGraphResult graph,
            IEnumerable<(string member, byte[] bytes, HashSet<long> selected, Dictionary<long, int> objects)> members)
        {
            var shaders = new Dictionary<(string member, long id), (bool fallback, bool usePass, string hash, (int fileId, long pathId)[] roots)>();
            var records = graph.Shaders.ToDictionary(shader => (shader.MemberId, shader.PathId));
            foreach (var member in members)
            {
                if (!member.selected.Any(id => member.objects[id] == 48)) continue;
                var file = new AssetsFile();
                try
                {
                    file.Read(new MemoryStream(member.bytes, false));
                    foreach (var info in file.AssetInfos.Where(info => member.selected.Contains(info.PathId) && member.objects[info.PathId] == 48))
                    {
                        var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                        var tree = template.MakeValue(file.Reader, file.Header.DataOffset + info.ByteOffset);
                        string hash = OriginalContentLoadPlan.Hash(tree.WriteToByteArray(file.Header.Endianness));
                        OriginalContentArchive.Require(records.TryGetValue((member.member, info.PathId), out var record)
                            && record.OutputPayloadSha256 == hash, "Retained dependency source differs from its exact graph Shader payload.");
                        var form = Get(tree, "m_ParsedForm");
                        var roots = Items(tree, "m_Dependencies");
                        bool usePass = Items(form, "m_SubShaders").SelectMany(sub => Items(sub, "m_Passes"))
                            .Any(pass => Number(pass, "m_Type") == 1);
                        shaders.Add((member.member, info.PathId), (Get(form, "m_FallbackName").AsString.Length != 0, usePass, hash,
                            roots.Select(root => (Number(root, "m_FileID"), Get(root, "m_PathID").AsLong)).ToArray()));
                    }
                }
                finally { file.Reader?.Dispose(); }
            }
            var dependencies = graph.Pointers.Where(pointer => pointer.OwnerClassId == 48 && pointer.TargetClassId == 48
                && pointer.LiteralTargetType == "Shader" && pointer.Field.StartsWith("/m_Dependencies/Array/", StringComparison.Ordinal))
                .GroupBy(pointer => (pointer.SourceMemberId, pointer.OwnerPathId)).ToDictionary(group => group.Key, group => group.ToArray());
            var qualified = new Dictionary<(string member, long id), (string hash, bool fallback)>();
            foreach (var owner in shaders.Where(shader => shader.Value.fallback || shader.Value.usePass))
            {
                var stored = owner.Value.roots;
                if (stored.Length == 0 || !dependencies.TryGetValue(owner.Key, out var roots) || roots.Length != stored.Length) continue;
                bool complete = true;
                for (int index = 0; index < stored.Length; index++)
                {
                    var occurrences = roots.Where(root => root.Field == "/m_Dependencies/Array/" + index).ToArray();
                    if (occurrences.Length != 1 || occurrences[0].FileId != stored[index].fileId || occurrences[0].PathId != stored[index].pathId
                        || !shaders.ContainsKey((occurrences[0].TargetMemberId, occurrences[0].PathId))) { complete = false; break; }
                }
                if (complete) qualified.Add(owner.Key, (owner.Value.hash, owner.Value.fallback));
            }
            return qualified;
        }
    }
}
