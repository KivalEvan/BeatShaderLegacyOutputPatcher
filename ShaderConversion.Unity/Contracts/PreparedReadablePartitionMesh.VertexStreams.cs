using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedReadablePartitionMesh
    {
        internal static PreparedPartitionMeshVertexStream[] ReadVertexStreams(PreparedBundleSource source,
            string memberId, long meshId, AssetTypeTemplateField template, byte[] original, bool bigEndian,
            IReadOnlyList<PreparedPartitionMeshResource> resources, OriginalContentPlanLimits limits,
            Func<string, byte[]> originalMember, CancellationToken token)
            => ReadVertexStorage(source, memberId, meshId, template, original, bigEndian, resources, limits, originalMember, token).Streams;

        internal static OriginalReadableMeshProjection.VertexStorage ReadVertexStorage(PreparedBundleSource source,
            string memberId, long meshId, AssetTypeTemplateField template, byte[] original, bool bigEndian,
            IReadOnlyList<PreparedPartitionMeshResource> resources, OriginalContentPlanLimits limits,
            Func<string, byte[]> originalMember, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var owner = source.ContentPlan.Members.Single(member => member.Id == memberId);
            var expected = source.Graph.Streams.Where(stream => stream.SourceMemberId == memberId && stream.ObjectPathId == meshId).ToArray();
            if (expected.Length != resources.Count || expected.Any(stream => resources.Count(resource =>
                stream.ClassId == 43 && stream.Field == resource.Field && stream.AfterPath == resource.Path
                && stream.Offset == resource.Offset && stream.Size == resource.Size && stream.TargetMemberId == resource.MemberId
                && stream.TargetSha256 == resource.MemberSha256 && stream.RangeSha256 == resource.RangeSha256) != 1))
                throw new InvalidDataException("Partition vertex streams lost their complete exact original resource occurrences.");
            return OriginalReadableMeshProjection.ReadVertexStorage(template, original, bigEndian,
                limits.MaximumExpandedBytes, limits.MaximumFieldsPerObject, (path, offset, size) => {
                    token.ThrowIfCancellationRequested();
                    var matches = resources.Where(resource => resource.Field == "m_StreamData.path" && resource.Path == path
                        && resource.Offset == offset && resource.Size == size).ToArray();
                    if (matches.Length != 1) throw new InvalidDataException("Partition vertex bytes have no exact original resource receipt.");
                    var receipt = matches[0];
                    var target = source.ContentPlan.Members.Single(member => member.Id == receipt.MemberId);
                    var bytes = originalMember(target.Id);
                    int slash = owner.Name.LastIndexOf('/');
                    if (target.Serialized || target.Name != receipt.MemberName
                        || (slash < 0 ? "" : owner.Name.Substring(0, slash + 1)) + path != target.Name
                        || target.Bytes != (ulong)bytes.Length || offset > (ulong)bytes.Length || size > (ulong)bytes.Length - offset
                        || OriginalReadableMeshProjection.HashVertexRange(bytes, 0, bytes.Length, token) != receipt.MemberSha256
                        || OriginalReadableMeshProjection.HashVertexRange(bytes, checked((int)offset), checked((int)size), token) != receipt.RangeSha256
                        || !source.ContentPlan.StreamReads.Any(read => read.OwnerMemberId == memberId && read.RelativePath == path))
                        throw new InvalidDataException("Partition vertex bytes are outside their authenticated original member/range/read receipts.");
                    return new ArraySegment<byte>(bytes, checked((int)offset), checked((int)size));
                }, token);
        }

        private static Func<string, byte[]> ReplayResourceReader(PreparedBundleSource source,
            OriginalContentPlanLimits limits, CancellationToken token)
        {
            var archives = new Dictionary<PreparedBundleArchiveKind, List<OriginalContentArchive.Member>>();
            return memberId => {
                token.ThrowIfCancellationRequested();
                var member = source.ContentPlan.Members.Single(value => value.Id == memberId);
                var kind = PreparedBundleSource.ArchiveKind(member.Role);
                if (!archives.TryGetValue(kind, out var raw))
                {
                    var archive = source.Archives.Single(value => value.Kind == kind);
                    raw = OriginalContentArchive.Read(archive.NativeInput.Snapshot, limits.MaximumExpandedBytes,
                        limits.MaximumMembers, kind == PreparedBundleArchiveKind.SharedOriginal);
                    archives.Add(kind, raw);
                    token.ThrowIfCancellationRequested();
                }
                return raw.Single(value => value.Name == member.Name).Bytes;
            };
        }
    }
}
