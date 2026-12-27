using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        // A converted local fallback can leak its keyword space and shadow passes into
        // a different, independently tagged primary. Isolate only the private load image.
        private static PreparationArchive IsolateAuthoredFallbacks(PreparationArchive source,
            IReadOnlyList<ShaderConversionReport> reports, CancellationToken token)
        {
            const int limit = 512 * 1024 * 1024;
            List<OriginalContentArchive.Member> members = null;
            Dictionary<string, List<ShaderConversionReport>> candidates = null;
            for (int i = 0; i < reports.Count; i++)
            {
                var report = reports[i];
                for (int j = 0; j < report.RuntimeRequirements.Count; j++)
                {
                    var primary = report.RuntimeRequirements[j].AuthoredSubshaderSelection;
                    if (primary == null || primary.DependencyRootCount < 2 || string.IsNullOrEmpty(primary.FallbackName)
                        || primary.AuthoredSubshaderCount != 1 || primary.AuthoredPasses.Count != 1
                        || primary.AuthoredPasses[0].SerializedType != 0 || primary.AuthoredPasses[0].StoredStages.Count != 2) continue;
                    candidates ??= new Dictionary<string, List<ShaderConversionReport>>(StringComparer.Ordinal);
                    if (!candidates.TryGetValue(report.SerializedFile, out var list))
                        candidates.Add(report.SerializedFile, list = new List<ShaderConversionReport>());
                    list.Add(report);
                }
            }
            if (candidates == null) return source;
            var manager = new AssetsManager();
            try
            {
                members = source.Read(limit, 4096);
                bool changed = false;
                foreach (var group in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var member = members.Single(m => m.Name == group.Key);
                    var assets = manager.LoadAssetsFile(new MemoryStream(member.Bytes, false), member.Name, false);
                    var file = assets.file;
                    var edits = new Dictionary<long, byte[]>();
                    foreach (var report in group.Value)
                    {
                        var primary = report.RuntimeRequirements.Single(r => r.AuthoredSubshaderSelection != null).AuthoredSubshaderSelection;
                        var info = file.GetAssetsOfType(AssetClassID.Shader).Single(s => s.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        var roots = Items(tree, "m_Dependencies");
                        if (!roots.Any(p => Number(p, "m_FileID") > 0)) continue;
                        var local = roots.Where(p => Number(p, "m_FileID") == 0).ToArray();
                        if (local.Length != 1) continue;
                        long id = Get(local[0], "m_PathID").AsLong;
                        if (id == info.PathId || !reports.Any(s => s.SerializedFile == group.Key && s.ShaderPathId == id
                            && s.ShaderName == primary.FallbackName && s.RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword"))) continue;
                        var form = Get(tree, "m_ParsedForm");
                        var fallback = Get(form, "m_FallbackName");
                        var subs = Items(form, "m_SubShaders");
                        bool endian = file.Header.Endianness;
                        if (fallback.AsString != primary.FallbackName || Items(form, "m_Dependencies").Count != 0
                            || PreviewCameraCaptureArtifact.Hash(Get(tree, "m_Dependencies").WriteToByteArray(endian)) != primary.DependenciesSha256
                            || subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1
                            || !Items(Get(subs[0], "m_Tags"), "tags").Any(t => Get(t, "first").AsString == primary.TagName
                                && Get(t, "second").AsString == primary.TagValue)) continue;
                        fallback.AsString = "";
                        var payload = tree.WriteToByteArray(endian);
                        fallback.AsString = primary.FallbackName;
                        if (!tree.WriteToByteArray(endian).AsSpan().SequenceEqual(OriginalPrivateShaderProjection.ReadObject(member.Bytes, file, info)))
                            continue;
                        edits.Add(info.PathId, payload);
                        info.SetNewData(payload);
                    }
                    if (edits.Count == 0) continue;
                    using var output = new OriginalPreviewBoundedStream(limit);
                    using (var writer = new AssetsFileWriter(output)) file.Write(writer);
                    var bytes = output.ToArray();
                    var check = manager.LoadAssetsFile(new MemoryStream(bytes, false), "verified-" + member.Name, false).file;
                    if (check.AssetInfos.Count != file.AssetInfos.Count) throw new InvalidDataException("Fallback isolation changed object count.");
                    var originals = file.AssetInfos.ToDictionary(o => o.PathId);
                    foreach (var item in check.AssetInfos)
                    {
                        var original = originals[item.PathId];
                        ReadOnlySpan<byte> expected = edits.TryGetValue(item.PathId, out var edit)
                            ? edit : OriginalPrivateShaderProjection.ReadObject(member.Bytes, file, original);
                        if (item.TypeId != original.TypeId || !OriginalPrivateShaderProjection.ReadObject(bytes, check, item).SequenceEqual(expected))
                            throw new InvalidDataException("Fallback isolation changed an unrelated object or Shader payload.");
                    }
                    member.Bytes = bytes;
                    changed = true;
                }
                return changed ? source.Write(members, limit, limit, 4096) : source;
            }
            finally { manager.UnloadAll(true); }
        }
    }
}
