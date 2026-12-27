using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>How a material slot in a mixed renderer was classified during preparation.</summary>
    public enum PreparedPartitionMaterialRole
    {
        /// <summary>The converted shader passes the ordinary contract without extra inputs or buffer plans.</summary>
        Ordinary,
        /// <summary>The material has a prepared camera path using its authored program.</summary>
        NativeAuthored,
        /// <summary>The material belongs to a prepared current URP forward pass.</summary>
        CurrentEngine
    }

    /// <summary>One material and its shader in the original renderer array.</summary>
    public sealed class PreparedPartitionMaterialSlot
    {
        internal PreparedPartitionMaterialSlot(int slot, PreparedMaterialSourceOwner owner, PreparedPartitionMaterialRole role)
        { Slot = slot; Owner = owner; Role = role; }
        internal PreparedMaterialSourceOwner Owner { get; }
        /// <summary>Zero-based material index, paired with the submesh at the same index.</summary>
        public int Slot { get; }
        /// <summary>Graph member containing the serialized material.</summary>
        public string MaterialMemberId => Owner.Material.MemberId;
        /// <summary>Original archive entry name of the material's serialized file.</summary>
        public string MaterialMemberName => Owner.Material.MemberName;
        /// <summary>Material object ID within <see cref="MaterialMemberId"/>.</summary>
        public long MaterialPathId => Owner.Material.PathId;
        /// <summary>Graph member targeted by the material's shader reference.</summary>
        public string ShaderMemberId => Owner.Shader.MemberId;
        /// <summary>Shader object ID within <see cref="ShaderMemberId"/>.</summary>
        public long ShaderPathId => Owner.Shader.PathId;
        /// <summary>Conversion report for that exact shader object.</summary>
        public ShaderConversionReport Report => Owner.Report;
        /// <summary>Prepared rendering route for this slot.</summary>
        public PreparedPartitionMaterialRole Role { get; }
    }

    /// <summary>One static renderer that references a candidate mesh through its MeshFilter.</summary>
    public sealed class PreparedPartitionMeshUser
    {
        internal PreparedPartitionMeshUser(string rootMember, long root, string member, string name,
            long gameObject, long renderer, long filter, int[] childPath, string gameObjectHash,
            string rendererHash, string filterHash, PreparedPartitionMaterialSlot[] slots)
        {
            PrefabMemberId = rootMember; PrefabPathId = root; MemberId = member; SerializedFile = name;
            GameObjectPathId = gameObject; RendererPathId = renderer; MeshFilterPathId = filter;
            ChildIndexPath = Array.AsReadOnly((int[])childPath.Clone());
            GameObjectPayloadSha256 = gameObjectHash; RendererPayloadSha256 = rendererHash; MeshFilterPayloadSha256 = filterHash;
            Slots = Array.AsReadOnly((PreparedPartitionMaterialSlot[])slots.Clone());
        }
        /// <summary>Graph member containing the root prefab.</summary>
        public string PrefabMemberId { get; }
        /// <summary>Root prefab object ID within <see cref="PrefabMemberId"/>.</summary>
        public long PrefabPathId { get; }
        /// <summary>Graph member containing this GameObject and both components.</summary>
        public string MemberId { get; }
        /// <summary>Archive entry name of the file containing this renderer.</summary>
        public string SerializedFile { get; }
        /// <summary>Local object ID of the GameObject that owns the renderer and filter.</summary>
        public long GameObjectPathId { get; }
        /// <summary>Original MeshRenderer object ID within <see cref="MemberId"/>.</summary>
        public long RendererPathId { get; }
        /// <summary>Object ID of the filter carrying the mesh reference.</summary>
        public long MeshFilterPathId { get; }
        /// <summary>Ordered child indices from the prefab root to the owning transform.</summary>
        public IReadOnlyList<int> ChildIndexPath { get; }
        /// <summary>Digest of the original serialized GameObject bytes.</summary>
        public string GameObjectPayloadSha256 { get; }
        /// <summary>Digest of the renderer bytes, including the ordered material references.</summary>
        public string RendererPayloadSha256 { get; }
        /// <summary>Digest of the serialized filter before any mesh reference changes.</summary>
        public string MeshFilterPayloadSha256 { get; }
        /// <summary>Complete material array in source order, with one entry per submesh.</summary>
        public IReadOnlyList<PreparedPartitionMaterialSlot> Slots { get; }
        /// <summary>Always true. Consumers must still validate the live renderer and its geometry.</summary>
        public bool RuntimeQualificationRequired => true;
    }

    /// <summary>A byte range in an archive resource referenced by the original mesh.</summary>
    public sealed class PreparedPartitionMeshResource
    {
        internal PreparedPartitionMeshResource(string field, string path, ulong offset, uint size,
            string member, string name, string memberHash, string rangeHash)
        { Field = field; Path = path; Offset = offset; Size = size; MemberId = member; MemberName = name;
            MemberSha256 = memberHash; RangeSha256 = rangeHash; }
        /// <summary>Serialized field that contains the stream reference.</summary>
        public string Field { get; }
        /// <summary>Resource path stored in the source field.</summary>
        public string Path { get; }
        /// <summary>Starting byte offset in the resolved resource.</summary>
        public ulong Offset { get; }
        /// <summary>Number of bytes referenced from <see cref="Offset"/>.</summary>
        public uint Size { get; }
        /// <summary>Graph member to which the stream path resolved.</summary>
        public string MemberId { get; }
        /// <summary>Archive entry name of the resolved resource.</summary>
        public string MemberName { get; }
        /// <summary>Digest of the complete resource member.</summary>
        public string MemberSha256 { get; }
        /// <summary>Digest of just the referenced byte range.</summary>
        public string RangeSha256 { get; }
    }

    /// <summary>Source-authenticated raw bytes for one native vertex stream; no attribute values are generated.</summary>
    public sealed class PreparedPartitionMeshVertexStream
    {
        internal PreparedPartitionMeshVertexStream(int stream, int stride, int byteCount, string sha256)
        { Stream = stream; Stride = stride; ByteCount = byteCount; Sha256 = sha256; }
        /// <summary>Native vertex-buffer stream ordinal.</summary>
        public int Stream { get; }
        /// <summary>Source bytes per vertex in this stream.</summary>
        public int Stride { get; }
        /// <summary>Complete stream byte count, excluding alignment between separate streams.</summary>
        public int ByteCount { get; }
        /// <summary>SHA-256 of every source byte within this stream, including per-vertex padding.</summary>
        public string Sha256 { get; }
    }

    /// <summary>One append-only readable copy for eligible exact static-array users; no native admission.</summary>
    public sealed partial class PreparedReadablePartitionMesh
    {
        private readonly byte[] payload;
        internal PreparedReadablePartitionMesh(PreparedBundleSource source, PreparedBundleArchiveKind archive,
            string member, string name, long original, long added, int type, string typeHash, string sourceHash,
            byte[] payload, bool bigEndian, PreparedPartitionMeshUser[] users, PreparedPartitionMeshResource[] resources,
            int submeshes, long vertices, PreparedPartitionMeshVertexStream[] vertexStreams)
        {
            Source = source; ArchiveKind = archive; MemberId = member; SerializedFile = name;
            OriginalMeshPathId = original; PrivateMeshPathId = added; TypeIndex = type; SourceTypeRecordSha256 = typeHash;
            OriginalPayloadSha256 = sourceHash; this.payload = (byte[])payload.Clone();
            PrivatePayloadSha256 = PreviewCameraCaptureArtifact.Hash(payload); BigEndian = bigEndian;
            Users = Array.AsReadOnly((PreparedPartitionMeshUser[])users.Clone());
            Resources = Array.AsReadOnly((PreparedPartitionMeshResource[])resources.Clone());
            VertexStreams = Array.AsReadOnly((PreparedPartitionMeshVertexStream[])vertexStreams.Clone());
            SubmeshCount = submeshes; VertexCount = vertices;
        }
        internal PreparedBundleSource Source { get; }
        internal PreparedBundleArchiveKind ArchiveKind { get; }
        internal bool BigEndian { get; }
        internal int TypeIndex { get; }
        /// <summary>Graph member that owns both mesh identities.</summary>
        public string MemberId { get; }
        /// <summary>Archive entry name for that serialized member.</summary>
        public string SerializedFile { get; }
        /// <summary>Existing mesh object ID retained by the original filters.</summary>
        public long OriginalMeshPathId { get; }
        /// <summary>Distinct object ID reserved for the readable copy in the same member.</summary>
        public long PrivateMeshPathId { get; }
        /// <summary>Digest of the original mesh type record used to interpret the payload.</summary>
        public string SourceTypeRecordSha256 { get; }
        /// <summary>Digest of the serialized mesh before projection.</summary>
        public string OriginalPayloadSha256 { get; }
        /// <summary>Digest of the projected mesh with inline vertex storage.</summary>
        public string PrivatePayloadSha256 { get; }
        /// <summary>Static renderers qualified for this copy during source inspection.</summary>
        public IReadOnlyList<PreparedPartitionMeshUser> Users { get; }
        /// <summary>Resource ranges used to verify the original streamed data.</summary>
        public IReadOnlyList<PreparedPartitionMeshResource> Resources { get; }
        /// <summary>Ordered source byte hashes, including any zero-length native stream slots.</summary>
        public IReadOnlyList<PreparedPartitionMeshVertexStream> VertexStreams { get; }
        /// <summary>True only for the source-replayed private inline vertex-storage projection.</summary>
        public bool MaterializesVertexData => true;
        /// <summary>Number of source submeshes matched to each user's material slots.</summary>
        public int SubmeshCount { get; }
        /// <summary>Vertex count from the original mesh.</summary>
        public long VertexCount { get; }
        /// <summary>Size of the private serialized object in bytes.</summary>
        public int PrivateSerializedBytes => payload.Length;
        /// <summary>Sum of the byte counts of all referenced ranges.</summary>
        public long ReferencedStreamBytes => Resources.Sum(resource => (long)resource.Size);
        /// <summary>Always false. This record verifies the copy only. Each live use requires separate qualification.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal byte[] Snapshot => payload;
        internal byte[] CopyPayload() => (byte[])payload.Clone();
        internal bool OwnsPublishedPlan(OriginalPreparedGraphContentPlan plan)
            => plan != null && ReferenceEquals(plan.Source, Source)
                && plan.PartitionMeshes.Any(mesh => ReferenceEquals(mesh, this));

        internal void ValidateSourceMember(PreparedBundleSource source, byte[] memberBytes, OriginalContentPlanLimits limits,
            CancellationToken token = default, Func<string, byte[]> originalResource = null)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(source, Source)) throw new InvalidDataException("Readable Mesh belongs to another prepared source.");
            var member = source.ContentPlan.Members.Single(value => value.Id == MemberId);
            if (member.Name != SerializedFile || !member.Serialized || !member.Objects.TryGetValue(OriginalMeshPathId, out int cls)
                || cls != 43 || member.Objects.ContainsKey(PrivateMeshPathId)
                || OriginalSharedSerializedProjection.ReadableMeshSourceTypeSha256(memberBytes, OriginalMeshPathId, limits) != SourceTypeRecordSha256)
                throw new InvalidDataException("Readable Mesh lost its original retained member, class, type or unused private identity.");
            var file = new AssetsFile();
            try
            {
                file.Read(new MemoryStream(memberBytes, false));
                var info = file.GetAssetsOfType(AssetClassID.Mesh).Single(value => value.PathId == OriginalMeshPathId);
                var original = PreviewNativeSchedulingArtifact.ReadObject(file, info);
                if (info.TypeIdOrIndex != TypeIndex || file.Header.Endianness != BigEndian
                    || PreviewCameraCaptureArtifact.Hash(original) != OriginalPayloadSha256)
                    throw new InvalidDataException("Readable Mesh lost its exact original payload/schema.");
                var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                var storage = ReadVertexStorage(source, MemberId, OriginalMeshPathId, template, original, BigEndian,
                    Resources, limits, originalResource ?? ReplayResourceReader(source, limits, token), token);
                OriginalReadableMeshProjection.ValidateInline(template, original, payload, BigEndian, storage,
                    limits.MaximumExpandedBytes, limits.MaximumFieldsPerObject, token);
                var replay = storage.Streams;
                if (replay.Length != VertexStreams.Count || replay.Where((stream, index) =>
                    stream.Stream != VertexStreams[index].Stream || stream.Stride != VertexStreams[index].Stride
                    || stream.ByteCount != VertexStreams[index].ByteCount || stream.Sha256 != VertexStreams[index].Sha256).Any())
                    throw new InvalidDataException("Readable Mesh vertex receipts differ from their exact source byte replay.");
            }
            finally { file.Reader?.Dispose(); }
        }
    }

    /// <summary>A reason one renderer could not use a private readable mesh.</summary>
    public sealed class PreparedPartitionMeshFinding
    {
        internal PreparedPartitionMeshFinding(string member, long renderer, string reason)
        { MemberId = member; RendererPathId = renderer; Reason = reason; }
        /// <summary>Graph member containing the affected renderer.</summary>
        public string MemberId { get; }
        /// <summary>Renderer object ID within that member.</summary>
        public long RendererPathId { get; }
        /// <summary>Diagnostic explaining which preparation requirement failed.</summary>
        public string Reason { get; }
    }
}
