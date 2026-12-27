using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        /// <summary>For model-only hosts, detach one independent screen overlay from a private copy of
        /// the original archive. Reconvert the copy before loading. No objects or scripts are removed.</summary>
        /// <remarks>Returns null unless the exact source proof identifies an isolated UI branch.
        /// The caller must keep source immutable during this call.</remarks>
        public static byte[] TryDetachScreenOverlay(byte[] source, AnimatorTransformProof proof, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (proof == null || proof.Prefabs.Count != 1 || !proof.Prefabs[0].ScreenOverlay.HasValue)
                return null;
            var (parent, root, objects) = proof.Prefabs[0].ScreenOverlay.Value;
            var limits = new BundleConversionOptions();
            if (source == null || source.Length > limits.MaximumInputBytes || Hash(source) != proof.SourceSha256) return null;
            var manager = new AssetsManager();
            var check = new AssetsManager();
            try
            {
                var bundle = Load(manager, source, "model.bundle", limits, token);
                var expected = Capture(manager, bundle, token);
                int index = expected.FindIndex(m => m.Name == proof.Prefabs[0].SerializedFile);
                if (index < 0 || expected.Count(m => m.Objects != null) != 1) return null;
                var assets = ReadAssetsFile(manager, bundle, index);
                var file = assets.file;
                var templates = new Dictionary<int, AssetTypeTemplateField>();
                var scratch = new byte[StreamBufferSizeBytes];
                int links = 0;
                foreach (var info in file.AssetInfos)
                {
                    token.ThrowIfCancellationRequested();
                    if (objects.Contains(info.PathId)) continue;
                    if (!templates.TryGetValue(info.TypeIdOrIndex, out var template))
                    {
                        template = new AssetTypeTemplateField();
                        template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                        templates.Add(info.TypeIdOrIndex, template);
                    }
                    bool shared = false;
                    BundleScriptStripper.Scan(template, expected[index].Objects[info.PathId].Payload, file.Header.Endianness,
                        file.Metadata.Externals.Count, token, (external, id, offset, field, type) =>
                        {
                            if (external != 0 || !objects.Contains(id)) return;
                            if (info.PathId == parent && id == root && field.StartsWith("/m_Children/", StringComparison.Ordinal)) links++;
                            else if (info.GetTypeId(file) != (int)AssetClassID.AssetBundle
                                || !field.StartsWith("/m_PreloadTable/", StringComparison.Ordinal)) shared = true;
                        });
                    if (shared) return null;
                }
                if (links != 1) return null;
                foreach (var info in file.AssetInfos)
                {
                    var record = expected[index].Objects[info.PathId];
                    if (info.PathId != parent && info.PathId != root)
                    {
                        info.Replacer = new BundleScriptStripper.BorrowedObjectReplacer(record.Payload, scratch, token);
                        continue;
                    }
                    var tree = manager.GetBaseField(assets, info);
                    if (!record.Payload.Copy().SequenceEqual(tree.WriteToByteArray(file.Header.Endianness))) return null;
                    if (info.PathId == parent)
                    {
                        var children = tree["m_Children"]["Array"].Children;
                        if (children.RemoveAll(item => item["m_PathID"].AsLong == root && item["m_FileID"].AsInt == 0) != 1) return null;
                    }
                    else tree["m_Father"]["m_PathID"].AsLong = 0;
                    var bytes = tree.WriteToByteArray(file.Header.Endianness);
                    record.Payload = BundleScriptStripper.ObjectSpan.FromBytes(bytes);
                    info.SetNewData(bytes);
                }
                bundle.file.BlockAndDirInfo.DirectoryInfos[index].SetNewData(file);
                var output = BundleScriptStripper.WriteConvertedBundle(bundle.file, (int)Math.Min(int.MaxValue, limits.MaximumDecompressedBundleBytes), limits.MaximumInputBytes, token);
                var verified = Load(check, output, "model-copy.bundle", limits, token);
                Verify(expected, Capture(check, verified, token), new Dictionary<string, Dictionary<long, ShaderRewrite>>(),
                    check, verified, token, out _);
                return output;
            }
            catch (InvalidDataException) { return null; }
            catch (BundleRejected) { return null; }
            finally { check.UnloadAll(true); manager.UnloadAll(true); }
        }
    }
}
