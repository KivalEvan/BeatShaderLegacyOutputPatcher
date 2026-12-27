using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using static ShaderConversion.Unity.UrpMaterialFallbackMetadata;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedUrpMaterialFallbackBundle
    {
        private static PreparedUrpMaterialFallbackBundle PrepareGraph(PreparedCurrentUrpForwardBundle source,
            byte[] pack, string stockHash, byte[] optionalPack, string optionalHash, UrpMaterialFallbackPolicy policy, CancellationToken token)
        {
            var graph = source.Source.Graph;
            var data = source.GraphContentPlan.Data;
            if (graph == null || Hash(data.ConsumerBytes) != source.NativeLoadSha256 || Hash(data.SharedBytes) != data.SharedSha256)
                throw new InvalidDataException("Fallback graph differs from its final prepared ContentFile identity.");
            var consumer = OriginalContentArchive.Read(data.ConsumerBytes, 512 * 1024 * 1024, 4096);
            var shared = OriginalContentArchive.Read(data.SharedBytes, checked(512 * 1024 * 1024 - consumer.Sum(member => member.Bytes.Length)),
                4096 - consumer.Count, true);
            var raw = consumer.ToDictionary(member => (OriginalArchiveRole.Consumer, member.Name));
            foreach (var member in shared) raw.Add((OriginalArchiveRole.SharedOriginal, member.Name), member);
            var members = data.Files.ToDictionary(member => member.Id, StringComparer.Ordinal);
            var originalObjects = graph.Members.SelectMany(member => member.Objects.Select(value => (member.MemberId, value)))
                .ToDictionary(value => (value.MemberId, value.value.PathId), value => value.value);
            var originalShaders = graph.Shaders.ToDictionary(shader => (shader.MemberId, shader.PathId));
            var files = new Dictionary<string, (AssetsFileInstance file, Dictionary<long, AssetFileInfo> objects)>(StringComparer.Ordinal);
            var trees = new Dictionary<(string member, long id), (AssetTypeValueField tree, string hash)>();
            var recipes = new List<PreparedUrpMaterialFallbackMaterial>();
            var failures = new List<UrpMaterialFallbackFailure>();
            var images = new FallbackBaseImageProof();
            var manager = new AssetsManager();
            try
            {
                foreach (var owner in source.Source.NativeReports.SelectMany(source.Source.NativeMaterialOwners))
                {
                    token.ThrowIfCancellationRequested();
                    var material = Read(owner.Material);
                    var shader = Read(owner.Shader);
                    try
                    {
                        // The source inventory authenticated the complete Material PPtr, including nonlocal Shader owners.
                        // The existing surface reader still requires a local base Texture2D; no external resource is inferred.
                        var objects = members[owner.Material.MemberId].Objects;
                        recipes.Add(ReadMaterial(owner.Material.MemberName, owner.Material.PathId, owner.Report, material.hash, shader.hash,
                            material.tree, shader.tree, id => objects.TryGetValue(id, out int cls) ? cls : 0, optionalPack != null, policy, owner,
                            stockHash: stockHash, images: images));
                    }
                    catch (NotSupportedException failure)
                    { failures.Add(new UrpMaterialFallbackFailure(owner.Material.MemberName, owner.Material.PathId, failure.Message)); }
                }
            }
            finally { manager.UnloadAll(); }
            // A graph already owns exact member/PathID getters. Never add an AssetBundle container or address catalog to it.
            return Complete(source, pack, stockHash, optionalPack, optionalHash, policy, recipes, failures, token);

            (AssetTypeValueField tree, string hash) Read(PreparedSourceObjectIdentity identity)
            {
                var key = (identity.MemberId, identity.PathId);
                if (trees.TryGetValue(key, out var cached)) return cached;
                if (!members.TryGetValue(identity.MemberId, out var member) || member.Name != identity.MemberName
                    || !member.Objects.TryGetValue(identity.PathId, out int cls) || cls != identity.ClassId
                    || !originalObjects.TryGetValue(key, out var original) || original.ClassId != identity.ClassId)
                    throw new InvalidDataException("Fallback graph object differs from its retained original member/class receipt.");
                if (!files.TryGetValue(identity.MemberId, out var loaded))
                {
                    var file = manager.LoadAssetsFile(new MemoryStream(raw[(member.Role, member.Name)].Bytes, false), identity.MemberId, false);
                    loaded = (file, file.file.AssetInfos.ToDictionary(info => info.PathId));
                    files.Add(identity.MemberId, loaded);
                }
                if (!loaded.objects.TryGetValue(identity.PathId, out var info) || info.GetTypeId(loaded.file.file) != identity.ClassId)
                    throw new InvalidDataException("Fallback graph object is absent from its final prepared member.");
                var tree = manager.GetBaseField(loaded.file, info);
                var bytes = ObjectBytes(loaded.file, info);
                string hash = Hash(bytes);
                string expected = identity.ClassId == 48 ? originalShaders[key].OutputPayloadSha256 : original.AfterSha256;
                if (hash != expected || !tree.WriteToByteArray(loaded.file.file.Header.Endianness).SequenceEqual(bytes))
                    throw new InvalidDataException("Fallback graph source payload differs from its exact original object receipt.");
                if (identity.ClassId == 48 && !ShaderSerializationSchema.TryRead(tree, out _))
                    throw new InvalidDataException("Fallback original graph Shader schema cannot be authenticated.");
                trees.Add(key, (tree, hash));
                return (tree, hash);
            }
        }
    }
}
