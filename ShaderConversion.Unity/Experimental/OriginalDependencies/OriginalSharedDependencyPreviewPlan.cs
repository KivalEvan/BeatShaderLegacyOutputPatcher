using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Exact identity and payload/type lineage for one retained serialized object.</summary>
    public sealed class OriginalSharedObjectProjection
    {
        internal OriginalSharedObjectProjection(long id, int cls, string payloadHash, string typeHash, int originalType, int projectedType)
        { PathId = id; ClassId = cls; PayloadSha256 = payloadHash; TypeSha256 = typeHash; OriginalTypeIndex = originalType; ProjectedTypeIndex = projectedType; }
        /// <summary>Unchanged signed original object ID.</summary>
        public long PathId { get; }
        /// <summary>Unchanged original serialized class.</summary>
        public int ClassId { get; }
        /// <summary>SHA-256 of the byte-exact final graph payload retained by the projection.</summary>
        public string PayloadSha256 { get; }
        /// <summary>SHA-256 of the byte-exact original embedded type record.</summary>
        public string TypeSha256 { get; }
        /// <summary>Type table index in the complete verified graph artifact.</summary>
        public int OriginalTypeIndex { get; }
        /// <summary>Reindexed type table index in the projected file; the type record itself is unchanged.</summary>
        public int ProjectedTypeIndex { get; }
    }

    /// <summary>Immutable lineage of one shared serialized member projected from a complete verified graph.</summary>
    public sealed class OriginalSharedMemberProjection
    {
        internal OriginalSharedMemberProjection(string id, string name, string originalHash, string projectedHash,
            int originalCount, OriginalSharedObjectProjection[] retained)
        { MemberId = id; MemberName = name; OriginalSha256 = originalHash; ProjectedSha256 = projectedHash;
            OriginalObjectCount = originalCount; RetainedObjects = Array.AsReadOnly(retained); }
        /// <summary>Unchanged graph member binding key.</summary>
        public string MemberId { get; }
        /// <summary>Unchanged native member path.</summary>
        public string MemberName { get; }
        /// <summary>SHA-256 of the complete final graph member before projection.</summary>
        public string OriginalSha256 { get; }
        /// <summary>SHA-256 of the projected serialized member.</summary>
        public string ProjectedSha256 { get; }
        /// <summary>Complete original graph member object count.</summary>
        public int OriginalObjectCount { get; }
        /// <summary>Retained objects in unchanged original object-table order.</summary>
        public IReadOnlyList<OriginalSharedObjectProjection> RetainedObjects { get; }
        /// <summary>Objects excluded because no required target or recursive pointer reaches them.</summary>
        public int OmittedObjectCount => OriginalObjectCount - RetainedObjects.Count;
    }

    /// <summary>Separate controlled-preview plan retaining the complete consumer and only required shared dependency objects.</summary>
    /// <remarks>The full graph is verified first. Every consumer external target, required shared Shader and recursive retained
    /// PPtr target is retained with original IDs, embedded type records and final graph payload bytes. Unrelated shared objects
    /// and their unused type/script metadata are omitted; this is never complete shared resource preservation or runtime admission.
    /// Its loader overload additionally closes exact issued virtual content/verified stream cache keys before unmount.
    /// Native execution and visual correctness remain unverified. Borrowed source objects live until the lease is released.</remarks>
    public sealed class OriginalSharedDependencyPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalSharedDependencyPreviewPlan(OriginalContentPlanData data, string fullSharedHash, OriginalSharedMemberProjection[] members)
        { Data = data; OriginalFullSharedSha256 = fullSharedHash; SharedMembers = Array.AsReadOnly(members); }
        /// <summary>Always false. Projection never grants production runtime admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Always true; all consumer artifact bytes, members and streams remain unchanged.</summary>
        public bool PreservesCompleteConsumer => true;
        /// <summary>Always false; this plan explicitly projects shared resources.</summary>
        public bool PreservesCompleteSharedResources => false;
        /// <summary>SHA-256 of the unchanged private complete consumer snapshot.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the complete verified graph shared artifact before projection.</summary>
        public string OriginalFullSharedSha256 { get; }
        /// <summary>SHA-256 of the projected shared archive actually supplied to the native loader.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Per-member hashes, object counts and byte-exact retained object/type lineage.</summary>
        public IReadOnlyList<OriginalSharedMemberProjection> SharedMembers { get; }
        /// <summary>Total number of retained shared objects.</summary>
        public int RetainedSharedObjectCount => SharedMembers.Sum(m => m.RetainedObjects.Count);
        /// <summary>Total number of omitted unrelated shared objects.</summary>
        public int OmittedSharedObjectCount => SharedMembers.Sum(m => m.OmittedObjectCount);
        /// <summary>Original serialized consumer member names used for exclusive native AssetBundle ownership.</summary>
        public IReadOnlyList<string> ConsumerMemberNames => Array.AsReadOnly(Data.Members
            .Where(member => member.Role == OriginalArchiveRole.Consumer && member.Serialized).Select(member => member.Name).ToArray());
        /// <summary>Exact owning consumer member key.</summary>
        public string ConsumerMemberId => Data.ConsumerMemberId;
        /// <summary>Unchanged original m_Container address.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Unchanged original local GameObject ID, or zero for a material-only plan.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Serialized member keys in dependency-first native load order.</summary>
        public IReadOnlyList<string> LoadOrder => Data.LoadOrder;
        /// <summary>Complete archive member count, including all retained consumer streams.</summary>
        public int MemberCount => Data.Members.Length;
        /// <summary>Shared mount prefix, or null when no shared archive is mounted and no explicit prefix was supplied.</summary>
        public string SharedMountPrefix => Data.SharedPrefix;
        /// <summary>Consumer mount prefix checked against every available original stream receipt.</summary>
        public string ConsumerMountPrefix => Data.ConsumerPrefix;
        /// <summary>Returns an independent copy of the complete unchanged consumer snapshot for managed preflight.</summary>
        /// <returns>Caller-owned bytes; editing them cannot alter this plan or its native load snapshot.</returns>
        public byte[] CopyConsumerArtifactBytes() => (byte[])Data.ConsumerBytes.Clone();
        /// <summary>Returns an independent copy of the projected shared bytes for managed preflight or diagnostics.</summary>
        /// <returns>Caller-owned bytes; editing them cannot alter this plan or its native load snapshot.</returns>
        public byte[] CopySharedArtifactBytes() => (byte[])Data.SharedBytes.Clone();

        /// <summary>Verifies the full graph, then creates and independently reparses the required shared dependency projection.</summary>
        /// <param name="graph">Complete unedited unadmitted graph; do not mutate it during creation.</param>
        /// <param name="consumerMemberId">Exact owning consumer member key.</param>
        /// <param name="containerAddress">Exact original container address selecting a local GameObject.</param>
        /// <param name="limits">Positive inspection/output budgets; null uses established load-plan defaults.</param>
        /// <param name="sharedMountPrefix">Optional explicit safe relative mount contract, checked against all binding receipts.</param>
        /// <param name="consumerMountPrefix">Optional explicit safe relative mount contract, checked against all stream receipts.</param>
        /// <returns>An immutable private snapshot; no native handles or files are created.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A budget is not positive.</exception>
        /// <exception cref="System.IO.InvalidDataException">Full graph, retained target, payload, schema, pointer or projection lineage is inconsistent.</exception>
        /// <exception cref="NotSupportedException">Required metadata/topology cannot be projected without guessing or rewriting object payloads.</exception>
        public static OriginalSharedDependencyPreviewPlan Create(OriginalUnadmittedShaderGraphResult graph, string consumerMemberId,
            string containerAddress, OriginalContentPlanLimits limits = null, string sharedMountPrefix = null, string consumerMountPrefix = null)
        {
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits);
            var complete = OriginalGraphPreviewPlan.Create(graph, consumerMemberId, containerAddress, budgets, sharedMountPrefix, consumerMountPrefix).Data;
            return Project(graph, complete, budgets);
        }

        /// <summary>Projects a complete graph using the unique original local GameObject at an authored address.</summary>
        /// <remarks>Searches all verified consumer members, distinguishing a local GameObject from other object classes at the same address.
        /// Returns null when the address has no unique GameObject. Invalid pointers or inconsistent graph evidence throw.
        /// This method supplies a managed plan. Native input and draw qualification still belong to the consumer.</remarks>
        public static OriginalSharedDependencyPreviewPlan CreateForAddress(OriginalUnadmittedShaderGraphResult graph, string containerAddress,
            OriginalContentPlanLimits limits = null, string sharedMountPrefix = null, string consumerMountPrefix = null)
            => CreateForTypedAddress(graph, containerAddress, limits, sharedMountPrefix, consumerMountPrefix, 1);

        /// <summary>Projects a complete graph from a unique original local Material address without selecting a prefab.</summary>
        /// <remarks>Use the exact typed content catalog for native Material lookup. The same graph, original payload,
        /// external-reference and stream checks still apply. This does not grant fullscreen pass or native capture admission.</remarks>
        public static OriginalSharedDependencyPreviewPlan CreateForMaterialAddress(OriginalUnadmittedShaderGraphResult graph, string containerAddress,
            OriginalContentPlanLimits limits = null, string sharedMountPrefix = null, string consumerMountPrefix = null)
            => CreateForTypedAddress(graph, containerAddress, limits, sharedMountPrefix, consumerMountPrefix, 21);

        private static OriginalSharedDependencyPreviewPlan CreateForTypedAddress(OriginalUnadmittedShaderGraphResult graph, string containerAddress,
            OriginalContentPlanLimits limits, string sharedMountPrefix, string consumerMountPrefix, int anchorClass)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (string.IsNullOrEmpty(containerAddress)) throw new ArgumentException("Supply an exact original container address.", nameof(containerAddress));
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits);
            var complete = OriginalGraphPreviewPlan.Verify(graph, null, containerAddress, budgets, sharedMountPrefix, consumerMountPrefix, anchorClass);
            return complete == null ? null : Project(graph, complete, budgets);
        }

        private static OriginalSharedDependencyPreviewPlan Project(OriginalUnadmittedShaderGraphResult graph,
            OriginalContentPlanData complete, OriginalContentPlanLimits budgets)
        {
            var byId = complete.Members.ToDictionary(m => m.Id, StringComparer.Ordinal);
            var selected = complete.Files.Where(m => m.Role == OriginalArchiveRole.SharedOriginal)
                .ToDictionary(m => m.Id, m => new HashSet<long>(), StringComparer.Ordinal);
            var queue = new Queue<(string member, long id)>();
            void Retain(string member, long id)
            {
                OriginalContentArchive.Require(id != 0 && byId.TryGetValue(member, out var target) && target.Serialized &&
                    target.Role == OriginalArchiveRole.SharedOriginal && target.Objects.ContainsKey(id), "A required shared target is absent or ambiguous.");
                if (selected[member].Add(id)) queue.Enqueue((member, id));
            }
            // All consumer content is retained, so preload-only and non-renderer references are also required roots.
            foreach (var pointer in graph.Pointers.Where(p => byId[p.SourceMemberId].Role == OriginalArchiveRole.Consumer &&
                byId[p.TargetMemberId].Role == OriginalArchiveRole.SharedOriginal)) Retain(pointer.TargetMemberId, pointer.PathId);
            foreach (var binding in graph.Externals)
                foreach (var target in binding.Targets) Retain(binding.TargetMemberId, target.PathId);
            foreach (var shader in graph.Shaders.Where(s => s.Disposition == OriginalGraphShaderDisposition.Required && selected.ContainsKey(s.MemberId)))
                Retain(shader.MemberId, shader.PathId);
            var outgoing = graph.Pointers.GroupBy(p => (p.SourceMemberId, p.OwnerPathId)).ToDictionary(g => g.Key, g => g.ToArray());
            while (queue.Count != 0)
            {
                var owner = queue.Dequeue();
                if (outgoing.TryGetValue(owner, out var pointers))
                    foreach (var pointer in pointers) Retain(pointer.TargetMemberId, pointer.PathId);
            }

            var sharedFiles = complete.Members.Where(m => m.Role == OriginalArchiveRole.SharedOriginal).ToArray();
            // Full graph verification already checked the exact zero-block directory and empty receipts.
            // With no shared members, projection is the unchanged private artifact snapshot.
            if (sharedFiles.Length == 0)
                return new OriginalSharedDependencyPreviewPlan(complete, complete.SharedSha256, Array.Empty<OriginalSharedMemberProjection>());
            var raw = OriginalContentArchive.Read(complete.SharedBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            var projected = new List<OriginalSharedMemberProjection>();
            for (int i = 0; i < sharedFiles.Length; i++)
            {
                var member = sharedFiles[i];
                if (!member.Serialized)
                    throw new NotSupportedException("Opaque shared members cannot be certified as unrelated by the supported pointer/stream topology.");
                var expectedPointers = graph.Pointers.Where(p => p.SourceMemberId == member.Id && selected[member.Id].Contains(p.OwnerPathId)).ToArray();
                string originalHash = OriginalContentLoadPlan.Hash(raw[i].Bytes);
                raw[i].Bytes = OriginalSharedSerializedProjection.Create(raw[i].Bytes, selected[member.Id], expectedPointers,
                    byId, budgets, out var objects);
                projected.Add(new OriginalSharedMemberProjection(member.Id, member.Name,
                    originalHash,
                    OriginalContentLoadPlan.Hash(raw[i].Bytes), member.Objects.Count, objects));
            }
            byte[] shared = OriginalPreviewArchiveWriter.Write(complete.SharedBytes, raw,
                checked(budgets.MaximumArchiveBytes - complete.ConsumerBytes.Length),
                checked(budgets.MaximumExpandedBytes - (int)complete.Members.Where(m => m.Role == OriginalArchiveRole.Consumer).Sum(m => (long)m.Bytes)),
                budgets.MaximumMembers);
            var projectedById = projected.ToDictionary(m => m.MemberId, StringComparer.Ordinal);
            var members = complete.Members.Select(m => new OriginalContentLoadPlan.Member {
                Id = m.Id, Name = m.Name, Role = m.Role, Serialized = m.Serialized,
                Bytes = m.Role == OriginalArchiveRole.SharedOriginal ? (ulong)raw[Array.IndexOf(sharedFiles, m)].Bytes.Length : m.Bytes,
                Objects = !m.Serialized ? null : m.Role == OriginalArchiveRole.SharedOriginal
                    ? projectedById[m.Id].RetainedObjects.ToDictionary(o => o.PathId, o => o.ClassId) : new Dictionary<long, int>(m.Objects),
                Dependencies = (string[])m.Dependencies.Clone()
            }).ToArray();
            var data = new OriginalContentPlanData(complete.ConsumerBytes, shared, members, complete.ConsumerSha256,
                OriginalContentLoadPlan.Hash(shared), complete.SharedPrefix, complete.ConsumerPrefix,
                complete.ConsumerMemberId, complete.ContainerAddress, complete.PrefabPathId, complete.StreamReads);
            return new OriginalSharedDependencyPreviewPlan(data, complete.SharedSha256, projected.ToArray());
        }
    }
}
