using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    // Cold eligibility only. Native renderer flags, material selectors and actual
    // readable/private metadata are independently qualified when the user is bound.
    internal sealed class PreparedPartitionMeshPreparation : IDisposable
    {
        private readonly PreparedBundleSource source;
        private readonly OriginalContentPlanLimits limits;
        private readonly CancellationToken token;
        private readonly Dictionary<string, File> files = new Dictionary<string, File>(StringComparer.Ordinal);
        private readonly Dictionary<PreparedBundleArchiveKind, List<OriginalContentArchive.Member>> originals
            = new Dictionary<PreparedBundleArchiveKind, List<OriginalContentArchive.Member>>();
        private readonly Dictionary<(string member, long id), PreparedMaterialSourceOwner> materialOwners;
        private readonly Dictionary<(string member, long id), PreparedPartitionMaterialRole> roles;
        private readonly Dictionary<(string member, long id), List<PreparedPartitionMeshUser>> users
            = new Dictionary<(string member, long id), List<PreparedPartitionMeshUser>>();
        private readonly Dictionary<(string member, long id), OriginalReadableMeshProjection.Info> meshMetadata
            = new Dictionary<(string member, long id), OriginalReadableMeshProjection.Info>();
        private readonly Dictionary<(string member, long id), OriginalGraphPointerOccurrence[]> edges;
        private readonly Dictionary<(string member, long id), CaptureRendererEdit> rendererEdits;
        private readonly List<PreparedPartitionMeshFinding> findings = new List<PreparedPartitionMeshFinding>();

        private PreparedPartitionMeshPreparation(PreparedBundleSource source, OriginalContentPlanLimits limits,
            IEnumerable<PreparedCurrentUrpForwardMaterial> current, IEnumerable<PreparedNativeAuthoredCameraMaterial> native,
            CancellationToken token)
        {
            this.source = source; this.limits = limits; this.token = token;
            materialOwners = source.NativeReports.SelectMany(source.NativeMaterialOwners)
                .ToDictionary(owner => (owner.Material.MemberId, owner.Material.PathId));
            roles = new Dictionary<(string member, long id), PreparedPartitionMaterialRole>();
            foreach (var owner in current)
                if (owner.SourceOwner != null) roles.Add((owner.MaterialMemberId, owner.MaterialPathId), PreparedPartitionMaterialRole.CurrentEngine);
            foreach (var owner in native)
                if (owner.SourceOwner != null && owner.CurrentMonoLineDepth == null
                    && (owner.CameraArtifact == null || owner.CameraArtifact.ExecutionPassCount == 1))
                    roles.Add((owner.MaterialMemberId, owner.MaterialPathId), PreparedPartitionMaterialRole.NativeAuthored);
            edges = source.Graph.Pointers.GroupBy(edge => (edge.SourceMemberId, edge.OwnerPathId))
                .ToDictionary(group => group.Key, group => group.ToArray());
            if (source.ContentPlanIdentity is OriginalSelectedPrefabPreviewPlan selected)
                foreach (var member in selected.Members)
                {
                    if (member.RendererEdits == null) continue;
                    rendererEdits ??= new Dictionary<(string, long), CaptureRendererEdit>();
                    foreach (var edit in member.RendererEdits)
                    {
                        var key = (member.MemberId, edit.Key);
                        rendererEdits.Add(key, edit.Value);
                        edges[key] = edit.Value.Components;
                    }
                }
            try
            {
                foreach (var archive in source.Archives)
                {
                    var raw = OriginalContentArchive.Read(archive.NativeInput.Snapshot, limits.MaximumExpandedBytes,
                        limits.MaximumMembers, archive.Kind == PreparedBundleArchiveKind.SharedOriginal);
                    originals.Add(archive.Kind, raw);
                    foreach (var member in source.ContentPlan.Files.Where(member => PreparedBundleSource.ArchiveKind(member.Role) == archive.Kind))
                    {
                        var bytes = raw.Single(value => value.Name == member.Name).Bytes;
                        var file = new File(member, bytes);
                        try { files.Add(member.Id, file); }
                        catch { file.Dispose(); throw; }
                    }
                }
            }
            catch { Dispose(); throw; }
        }

        internal static IReadOnlyList<PreparedReadablePartitionMesh> Prepare(PreparedBundleSource source,
            IDictionary<PreparedBundleArchiveKind, byte[]> archives, IEnumerable<PreparedCurrentUrpForwardMaterial> current,
            IEnumerable<PreparedNativeAuthoredCameraMaterial> native, out IReadOnlyList<PreparedPartitionMeshFinding> findings,
            CancellationToken token = default)
        {
            findings = Array.AsReadOnly(Array.Empty<PreparedPartitionMeshFinding>());
            if (source.Graph == null || !current.Any() && !native.Any()) return Array.AsReadOnly(Array.Empty<PreparedReadablePartitionMesh>());
            using var span = ConversionMeasurements.BeginSpan("preparation.preview-readable-partition-meshes");
            var limits = OriginalContentLoadPlan.SnapshotLimits(null);
            using (var preparation = new PreparedPartitionMeshPreparation(source, limits, current, native, token))
            {
                try { preparation.ReadSelectedHierarchy(); }
                catch (NotSupportedException failure)
                { preparation.findings.Add(new PreparedPartitionMeshFinding(source.ContentPlan.ConsumerMemberId, 0, failure.Message)); }
                var result = preparation.Append(archives);
                findings = Array.AsReadOnly(preparation.findings.ToArray());
                return Array.AsReadOnly(result);
            }
        }

        private void ReadSelectedHierarchy()
        {
            var root = (source.ContentPlan.ConsumerMemberId, source.ContentPlan.PrefabPathId);
            var rootTransforms = Components(root).Where(edge => edge.TargetClassId == 4).ToArray();
            if (rootTransforms.Length != 1)
            {
                findings.Add(new PreparedPartitionMeshFinding(root.Item1, 0,
                    "Readable partition candidates require the selected prefab's exact sole Transform hierarchy."));
                return;
            }
            var visited = new HashSet<(string member, long id)>();
            var pending = new Stack<(OriginalGraphPointerOccurrence edge, int[] path)>();
            pending.Push((rootTransforms[0], Array.Empty<int>()));
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                var node = pending.Pop();
                var transform = Target(node.edge, 4);
                if (!visited.Add(transform))
                    throw new InvalidDataException("Selected Transform hierarchy is cyclic or duplicated.");
                var tree = Tree(transform, 4);
                var go = Target(Pointer(transform, tree["m_GameObject"], "/m_GameObject", 1), 1);
                if (node.path.Length == 0 && go != root)
                    throw new InvalidDataException("Selected prefab Transform does not own the exact selected root GameObject.");
                ReadUser(go, node.path);
                var children = Items(tree, "m_Children");
                for (int index = children.Count - 1; index >= 0; index--)
                {
                    var childEdge = Pointer(transform, children[index], "/m_Children/Array/" + index, 4);
                    var child = Target(childEdge, 4);
                    var childTree = Tree(child, 4);
                    var parent = Target(Pointer(child, childTree["m_Father"], "/m_Father", 4), 4);
                    if (parent != transform) throw new InvalidDataException("Selected Transform child/father ownership disagrees.");
                    pending.Push((childEdge, node.path.Concat(new[] { index }).ToArray()));
                }
            }
        }

        private void ReadUser((string member, long id) go, int[] path)
        {
            var components = Components(go);
            var renderers = components.Where(edge => edge.TargetClassId == 23).ToArray();
            var filters = components.Where(edge => edge.TargetClassId == 33).ToArray();
            if (renderers.Length == 0 || filters.Length == 0) return;
            if (renderers.Length != 1 || filters.Length != 1) return;
            var renderer = Target(renderers[0], 23); var filter = Target(filters[0], 33);
            if (renderer.member != go.member || filter.member != go.member) return;
            var rendererTree = Tree(renderer, 23); var filterTree = Tree(filter, 33);
            if (Target(Pointer(renderer, rendererTree["m_GameObject"], "/m_GameObject", 1), 1) != go
                || Target(Pointer(filter, filterTree["m_GameObject"], "/m_GameObject", 1), 1) != go)
                throw new InvalidDataException("Selected static components do not own their exact GameObject.");
            var materials = Items(rendererTree, "m_Materials");
            if (materials.Count < 2) return;
            var slots = new List<PreparedPartitionMaterialSlot>();
            for (int slot = 0; slot < materials.Count; slot++)
            {
                if (materials[slot]["m_PathID"].AsLong == 0) return;
                var material = Target(Pointer(renderer, materials[slot], "/m_Materials/Array/" + slot, 21), 21);
                if (!materialOwners.TryGetValue(material, out var owner)) return;
                PreparedPartitionMaterialRole role;
                if (owner.Report.RuntimeRequirements.Count == 0 && owner.Report.RuntimeBufferPlans.Count == 0
                    && SupportContract.ValidateReports(new[] { owner.Report }, out _)) role = PreparedPartitionMaterialRole.Ordinary;
                else if (!roles.TryGetValue(material, out role)) return;
                slots.Add(new PreparedPartitionMaterialSlot(slot, owner, role));
            }
            bool ordinary = slots.Any(slot => slot.Role == PreparedPartitionMaterialRole.Ordinary);
            bool native = slots.Any(slot => slot.Role == PreparedPartitionMaterialRole.NativeAuthored);
            bool engine = slots.Any(slot => slot.Role == PreparedPartitionMaterialRole.CurrentEngine);
            if (!(ordinary && (native || engine) || native && engine)) return;
            try
            {
                var mesh = Target(Pointer(filter, filterTree["m_Mesh"], "/m_Mesh", 43), 43);
                var metadata = ReadMesh(mesh);
                if (metadata.IsReadable) return;
                if (metadata.SubmeshCount != slots.Count)
                    throw new NotSupportedException("Readable partition candidates require exact one-to-one submeshes and complete Material slots; native topology remains separately qualified.");
                var user = new PreparedPartitionMeshUser(source.ContentPlan.ConsumerMemberId, source.ContentPlan.PrefabPathId,
                    go.member, files[go.member].Member.Name, go.id, renderer.id, filter.id, path,
                    PayloadHash(go), PayloadHash(renderer), PayloadHash(filter), slots.ToArray());
                if (!users.TryGetValue(mesh, out var list)) users.Add(mesh, list = new List<PreparedPartitionMeshUser>());
                list.Add(user);
            }
            catch (NotSupportedException failure)
            { findings.Add(new PreparedPartitionMeshFinding(renderer.member, renderer.id, failure.Message)); }
        }

        private PreparedReadablePartitionMesh[] Append(IDictionary<PreparedBundleArchiveKind, byte[]> archives)
        {
            var result = new List<PreparedReadablePartitionMesh>();
            foreach (var group in users.GroupBy(pair => PreparedBundleSource.ArchiveKind(files[pair.Key.member].Member.Role)))
            {
                token.ThrowIfCancellationRequested();
                byte[] before = archives[group.Key];
                var raw = OriginalContentArchive.Read(before, limits.MaximumExpandedBytes, limits.MaximumMembers,
                    group.Key == PreparedBundleArchiveKind.SharedOriginal);
                foreach (var memberGroup in group.GroupBy(pair => pair.Key.member))
                {
                    var file = files[memberGroup.Key]; var member = raw.Single(value => value.Name == file.Member.Name);
                    var finalFile = new AssetsFile();
                    var additions = new List<PreparedReadablePartitionMesh>();
                    try
                    {
                        finalFile.Read(new MemoryStream(member.Bytes, false));
                        var occupied = new HashSet<long>(finalFile.AssetInfos.Select(info => info.PathId));
                        foreach (var pair in memberGroup)
                        {
                            token.ThrowIfCancellationRequested();
                            var info = file.Info(pair.Key.id, 43); var original = file.Payload(info);
                            if (!PreviewNativeSchedulingArtifact.ReadObject(finalFile, finalFile.AssetInfos.Single(value => value.PathId == info.PathId)).SequenceEqual(original))
                                throw new InvalidDataException("Shader preparation changed a source Mesh before readable projection.");
                            var template = file.Template(info);
                            byte[] payload;
                            PreparedPartitionMeshResource[] resources;
                            PreparedPartitionMeshVertexStream[] vertexStreams;
                            try
                            {
                                resources = Resources(pair.Key, original, template);
                                var storage = PreparedReadablePartitionMesh.ReadVertexStorage(source, pair.Key.member, pair.Key.id,
                                    template, original, file.Assets.Header.Endianness, resources, limits, memberId => {
                                        var target = source.ContentPlan.Members.Single(value => value.Id == memberId);
                                        return originals[PreparedBundleSource.ArchiveKind(target.Role)].Single(value => value.Name == target.Name).Bytes;
                                    }, token);
                                payload = OriginalReadableMeshProjection.CreateInline(template, original, file.Assets.Header.Endianness,
                                    storage, limits.MaximumExpandedBytes, limits.MaximumFieldsPerObject, token);
                                vertexStreams = storage.Streams;
                            }
                            catch (NotSupportedException failure)
                            {
                                foreach (var user in pair.Value) findings.Add(new PreparedPartitionMeshFinding(user.MemberId, user.RendererPathId, failure.Message));
                                continue;
                            }
                            long id = OriginalPrivateObjectIdentity.Allocate(occupied);
                            var metadata = ReadMesh(pair.Key);
                            var artifact = new PreparedReadablePartitionMesh(source, group.Key, file.Member.Id, file.Member.Name,
                                info.PathId, id, info.TypeIdOrIndex,
                                OriginalSharedSerializedProjection.ReadableMeshSourceTypeSha256(file.Bytes, info.PathId, limits),
                                PreviewCameraCaptureArtifact.Hash(original), payload, file.Assets.Header.Endianness,
                                pair.Value.ToArray(), resources, metadata.SubmeshCount, metadata.VertexCount, vertexStreams);
                            result.Add(artifact);
                            additions.Add(artifact);
                        }
                    }
                    finally { finalFile.Reader?.Dispose(); }
                    if (additions.Count != 0)
                        member.Bytes = OriginalSharedSerializedProjection.AppendVerifiedReadableMeshes(member.Bytes, source, file.Member.Id,
                            additions, limits, token, memberId => {
                                var target = source.ContentPlan.Members.Single(value => value.Id == memberId);
                                return originals[PreparedBundleSource.ArchiveKind(target.Role)].Single(value => value.Name == target.Name).Bytes;
                            });
                }
                archives[group.Key] = OriginalPreviewArchiveWriter.Write(before, raw, limits.MaximumArchiveBytes,
                    limits.MaximumExpandedBytes, limits.MaximumMembers, optionalResourceBudget: true);
            }
            return result.ToArray();
        }

        private PreparedPartitionMeshResource[] Resources((string member, long id) mesh, byte[] payload, AssetTypeTemplateField template)
        {
            var file = files[mesh.member]; var result = new List<PreparedPartitionMeshResource>();
            var expected = source.Graph.Streams.Where(stream => stream.SourceMemberId == mesh.member && stream.ObjectPathId == mesh.id).ToArray();
            OriginalContentStreamReader.Scan(payload, 0, payload.Length, file.Assets.Header.Endianness, template, 43,
                limits.MaximumFieldsPerObject, (field, path, offset, size) => {
                    var matches = expected.Where(stream => stream.ClassId == 43 && stream.Field == field && stream.AfterPath == path
                        && stream.Offset == offset && stream.Size == size).ToArray();
                    if (matches.Length != 1) throw new InvalidDataException("Readable Mesh lacks its exact original stream occurrence.");
                    var receipt = matches[0]; var target = source.ContentPlan.Members.Single(member => member.Id == receipt.TargetMemberId);
                    var archive = PreparedBundleSource.ArchiveKind(target.Role);
                    var bytes = originals[archive].Single(member => member.Name == target.Name).Bytes;
                    int slash = file.Member.Name.LastIndexOf('/');
                    if (target.Serialized || (slash < 0 ? "" : file.Member.Name.Substring(0, slash + 1)) + path != target.Name
                        || offset > (ulong)bytes.Length || size > (ulong)bytes.Length - offset
                        || PreviewCameraCaptureArtifact.Hash(bytes) != receipt.TargetSha256
                        || OriginalContentLoadPlan.Hash(bytes, checked((int)offset), checked((int)size)) != receipt.RangeSha256
                        || !source.ContentPlan.StreamReads.Any(read => read.OwnerMemberId == mesh.member && read.RelativePath == path))
                        throw new InvalidDataException("Readable Mesh resource is outside its unchanged closed source member/range/read receipts.");
                    result.Add(new PreparedPartitionMeshResource(field, path, offset, size, target.Id, target.Name,
                        receipt.TargetSha256, receipt.RangeSha256));
                });
            if (result.Count != expected.Length) throw new InvalidDataException("Readable Mesh stream occurrence coverage is incomplete.");
            return result.ToArray();
        }

        private OriginalGraphPointerOccurrence[] Components((string member, long id) go)
        {
            Tree(go, 1);
            return Outgoing(go).Where(edge => edge.Field.StartsWith("/m_Component/", StringComparison.Ordinal)).ToArray();
        }
        private OriginalGraphPointerOccurrence[] Outgoing((string member, long id) owner)
            => edges.TryGetValue(owner, out var result) ? result : Array.Empty<OriginalGraphPointerOccurrence>();
        private OriginalGraphPointerOccurrence Pointer((string member, long id) owner, AssetTypeValueField value, string field, int targetClass)
        {
            if (value.IsDummy || value["m_FileID"].IsDummy || value["m_PathID"].IsDummy)
                throw new NotSupportedException("Readable Mesh user lacks an authentic pointer field: " + field);
            int ordinal = value["m_FileID"].AsInt; long id = value["m_PathID"].AsLong;
            var matches = Outgoing(owner).Where(edge => edge.Field == field && edge.FileId == ordinal && edge.PathId == id
                && edge.TargetClassId == targetClass).ToArray();
            if (matches.Length != 1) throw new NotSupportedException("Readable Mesh user lacks its exact typed graph pointer: " + field);
            Target(matches[0], targetClass); return matches[0];
        }
        private (string member, long id) Target(OriginalGraphPointerOccurrence edge, int cls)
        {
            if (!files.TryGetValue(edge.SourceMemberId, out var owner)
                || owner.Assets.Metadata.Externals.Count != owner.Member.Dependencies.Length || edge.FileId < 0
                || edge.FileId > owner.Member.Dependencies.Length || edge.TargetClassId != cls)
                throw new InvalidDataException("Readable Mesh user has an unowned source/external ordinal.");
            string target = edge.FileId == 0 ? owner.Member.Id : owner.Member.Dependencies[edge.FileId - 1];
            if (target != edge.TargetMemberId || !files.TryGetValue(target, out var file)
                || !file.Member.Objects.TryGetValue(edge.PathId, out int actual) || actual != cls)
                throw new InvalidDataException("Readable Mesh user points outside the retained original closure.");
            file.Info(edge.PathId, cls); return (target, edge.PathId);
        }
        private AssetTypeValueField Tree((string member, long id) key, int cls)
        {
            var file = files[key.member]; var info = file.Info(key.id, cls); var payload = file.Payload(info);
            RequireOriginalPayload(key, cls, payload);
            using (var reader = new AssetsFileReader(new MemoryStream(payload, false)) { BigEndian = file.Assets.Header.Endianness })
            {
                var tree = file.Template(info).MakeValue(reader);
                if (reader.Position != payload.Length || !tree.WriteToByteArray(file.Assets.Header.Endianness).SequenceEqual(payload))
                    throw new NotSupportedException("Readable Mesh user cannot replay its exact embedded schema.");
                return tree;
            }
        }
        private OriginalReadableMeshProjection.Info ReadMesh((string member, long id) key)
        {
            if (meshMetadata.TryGetValue(key, out var metadata)) return metadata;
            var file = files[key.member]; var info = file.Info(key.id, 43); var payload = file.Payload(info);
            RequireOriginalPayload(key, 43, payload);
            metadata = OriginalReadableMeshProjection.Inspect(file.Template(info), payload, file.Assets.Header.Endianness,
                limits.MaximumExpandedBytes, limits.MaximumFieldsPerObject, token);
            meshMetadata.Add(key, metadata); return metadata;
        }
        private void RequireOriginalPayload((string member, long id) key, int cls, byte[] payload)
        {
            var original = source.Graph.Members.Single(member => member.MemberId == key.member).Objects.Single(value => value.PathId == key.id);
            string expected = original.AfterSha256;
            if (cls == 1 && rendererEdits != null && rendererEdits.TryGetValue(key, out var edit) && edit.Before == expected)
                expected = edit.After;
            if (original.ClassId != cls || expected != PreviewCameraCaptureArtifact.Hash(payload))
                throw new InvalidDataException("Readable Mesh user/source payload differs from its complete original graph receipt.");
        }
        private string PayloadHash((string member, long id) key)
            => PreviewCameraCaptureArtifact.Hash(files[key.member].Payload(files[key.member].Info(key.id, files[key.member].Member.Objects[key.id])));
        private static List<AssetTypeValueField> Items(AssetTypeValueField tree, string field)
        {
            var value = tree[field];
            if (value.IsDummy || value["Array"].IsDummy) throw new NotSupportedException("Readable Mesh candidate lacks array " + field + ".");
            return value["Array"].Children;
        }
        public void Dispose() { foreach (var file in files.Values) file.Dispose(); }
        private sealed class File : IDisposable
        {
            internal readonly OriginalContentLoadPlan.Member Member;
            internal readonly byte[] Bytes;
            internal readonly AssetsFile Assets = new AssetsFile();
            internal File(OriginalContentLoadPlan.Member member, byte[] bytes)
            {
                Member = member; Bytes = bytes;
                try
                {
                    Assets.Read(new MemoryStream(bytes, false));
                }
                catch { Dispose(); throw; }
            }
            internal AssetFileInfo Info(long id, int cls)
            {
                if (!Assets.Metadata.TypeTreeEnabled)
                    throw new NotSupportedException("Readable partition preparation requires authentic embedded schemas for its users and Mesh.");
                var info = Assets.AssetInfos.Single(value => value.PathId == id);
                if (info.GetTypeId(Assets) != cls) throw new InvalidDataException("Readable Mesh graph/object class differs.");
                return info;
            }
            internal byte[] Payload(AssetFileInfo info) => PreviewNativeSchedulingArtifact.ReadObject(Assets, info);
            internal AssetTypeTemplateField Template(AssetFileInfo info)
            { var template = new AssetTypeTemplateField(); template.FromTypeTree(Assets.Metadata.TypeTreeTypes[info.TypeIdOrIndex]); return template; }
            public void Dispose() => Assets.Reader?.Dispose();
        }
    }
}
