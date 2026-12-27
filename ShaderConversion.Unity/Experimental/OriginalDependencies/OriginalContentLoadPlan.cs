using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Offline budgets for one pair or graph-qualification snapshot; these are not whole-process memory limits.</summary>
    public sealed class OriginalContentPlanLimits
    {
        /// <summary>Maximum aggregate compressed archive bytes, default 512 MiB.</summary>
        public int MaximumArchiveBytes { get; set; } = 512 * 1024 * 1024;
        /// <summary>Maximum aggregate expanded member bytes, default 512 MiB.</summary>
        public int MaximumExpandedBytes { get; set; } = 512 * 1024 * 1024;
        /// <summary>Maximum aggregate members, default 1024.</summary>
        public int MaximumMembers { get; set; } = 1024;
        /// <summary>Maximum objects in each serialized member, default 65536.</summary>
        public int MaximumObjectsPerMember { get; set; } = 65536;
        /// <summary>Maximum visited tree fields/complex-array elements per inspected object; fixed unaligned pointer/stream-free arrays use bounded raw spans. Default two million.</summary>
        public int MaximumFieldsPerObject { get; set; } = 2000000;
    }

    /// <summary>Immutable, byte-bound load-only plan derived from a released conversion pair, not caller dependency arrays.</summary>
    /// <remarks>Does not authorize renderer registration, fulfill runtime requirements, recover scripts or Fonts, or qualify
    /// unsupported Shaders. Create performs managed inspection only. Do not mutate the result or limits during Create.</remarks>
    public sealed class OriginalContentLoadPlan
    {
        internal sealed class Member
        {
            internal string Id, Name;
            internal OriginalArchiveRole Role;
            internal ulong Bytes;
            internal bool Serialized;
            internal Dictionary<long, int> Objects;
            internal List<(long Clip, uint Path)> ActivationBindings;
            internal string[] Dependencies = Array.Empty<string>();
        }
        private sealed class StreamIdentity
        {
            internal string MemberId, Field, Path;
            internal long ObjectId;
            internal ulong Offset;
            internal uint Size;
        }
        internal readonly OriginalContentPlanData Data;
        internal Member[] Members => Data.Members;
        internal Member[] Files => Data.Files;
        internal string SharedPrefix => Data.SharedPrefix;
        internal string ConsumerPrefix => Data.ConsumerPrefix;
        /// <summary>SHA-256 of the immutable consumer snapshot.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the immutable shared snapshot.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Owning serialized consumer member key for the selected original container entry.</summary>
        public string ConsumerMemberId => Data.ConsumerMemberId;
        /// <summary>Exact original m_Container key; no name-based Shader or prefab guessing occurs.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Original local GameObject PathID, validated against the owning file and m_Container.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Serialized member keys in dependency-first load order.</summary>
        public IReadOnlyList<string> LoadOrder => Data.LoadOrder;
        /// <summary>Complete archive member count including streams and opaque members.</summary>
        public int MemberCount => Data.Members.Length;
        /// <summary>Exact shared mount prefix, or null when there is no shared archive to mount and no explicit prefix was supplied.</summary>
        public string SharedMountPrefix => Data.SharedPrefix;
        /// <summary>Exact consumer mount prefix derived from the conversion's address receipts.</summary>
        public string ConsumerMountPrefix => Data.ConsumerPrefix;
        /// <summary>Returns dependency member keys in this owning file's original external-table ordinal order.</summary>
        /// <exception cref="ArgumentException">The key is not a serialized member in this plan.</exception>
        public IReadOnlyList<string> GetDependencyMemberIds(string memberId) => Data.GetDependencyMemberIds(memberId);

        private OriginalContentLoadPlan(OriginalContentPlanData data) { Data = data; }

        /// <summary>Snapshots and verifies the final pair, complete membership, ordinal bindings, stream joins and a local original container GameObject.</summary>
        /// <param name="result">Actual released result; rejection and mutated bytes/receipts are refused.</param>
        /// <param name="consumerMemberId">Exact owning consumer member key.</param>
        /// <param name="containerAddress">Exact m_Container address whose local target is an original GameObject.</param>
        /// <param name="limits">Positive managed inspection budgets; null uses defaults.</param>
        /// <returns>A load-only plan with independent private byte snapshots.</returns>
        /// <exception cref="InvalidDataException">Incomplete, changed or inconsistent release evidence or selected container identity.</exception>
        /// <exception cref="NotSupportedException">Unsupported reference topology or missing address-prefix receipts.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource budget is not positive.</exception>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        public static OriginalContentLoadPlan Create(OriginalDependencyConversionResult result, string consumerMemberId,
            string containerAddress, OriginalContentPlanLimits limits = null)
        {
            if (result == null || consumerMemberId == null || containerAddress == null) throw new ArgumentNullException();
            var o = SnapshotLimits(limits);
            Require(result.HasOutput && result.ConvertedShaderCount > 0 && result.Members != null && result.BoundExternals != null && result.BoundStreams != null,
                "Only a released atomic pair with complete receipts can form a load plan.");
            return new OriginalContentLoadPlan(Verify(result.ConsumerArchiveBytes, result.SharedArchiveBytes,
                result.ConsumerOutputSha256, result.SharedOutputSha256, result.Members, result.BoundExternals, result.BoundStreams,
                consumerMemberId, containerAddress, o));
        }

        internal static OriginalContentPlanLimits SnapshotLimits(OriginalContentPlanLimits limits)
        {
            var o = limits ?? new OriginalContentPlanLimits();
            var copy = new OriginalContentPlanLimits { MaximumArchiveBytes = o.MaximumArchiveBytes, MaximumExpandedBytes = o.MaximumExpandedBytes,
                MaximumMembers = o.MaximumMembers, MaximumObjectsPerMember = o.MaximumObjectsPerMember, MaximumFieldsPerObject = o.MaximumFieldsPerObject };
            if (copy.MaximumArchiveBytes <= 0 || copy.MaximumExpandedBytes <= 0 || copy.MaximumMembers <= 0 ||
                copy.MaximumObjectsPerMember <= 0 || copy.MaximumFieldsPerObject <= 0) throw new ArgumentOutOfRangeException(nameof(limits));
            return copy;
        }

        internal static OriginalContentPlanData Verify(byte[] consumerInput, byte[] sharedInput, string consumerHash, string sharedHash,
            IReadOnlyList<OriginalConversionMemberRecord> memberReceipts, IReadOnlyList<OriginalExternalBindingRecord> externalReceipts,
            IReadOnlyList<OriginalStreamBindingRecord> streamReceipts, string consumerMemberId, string containerAddress,
            OriginalContentPlanLimits o, OriginalGraphLoadQualificationValidation graph = null,
            string explicitSharedPrefix = null, string explicitConsumerPrefix = null, int anchorClass = 1)
        {
            int archiveCap = o.MaximumArchiveBytes, expandedCap = o.MaximumExpandedBytes,
                memberCap = o.MaximumMembers, objectCap = o.MaximumObjectsPerMember, fieldCap = o.MaximumFieldsPerObject;
            Require((long)consumerInput.Length + sharedInput.Length <= archiveCap, "Archive-pair byte budget exceeded.");
            byte[] consumer = (byte[])consumerInput.Clone(), shared = (byte[])sharedInput.Clone();
            Require(Hash(consumer) == consumerHash && Hash(shared) == sharedHash, "Released archive hashes no longer match the byte snapshots.");
            var receipts = memberReceipts.ToArray(); var externals = externalReceipts.ToArray(); var streams = streamReceipts.ToArray();
            Require(receipts.Length > 0 && receipts.Length <= memberCap && receipts.All(r => r != null && !string.IsNullOrEmpty(r.MemberId)) &&
                receipts.Select(r => r.MemberId).Distinct(StringComparer.Ordinal).Count() == receipts.Length, "Incomplete/duplicate member receipts.");
            var raw = new Dictionary<string, OriginalContentArchive.Member>(StringComparer.Ordinal); var members = new List<Member>();
            var actualStreams = new List<StreamIdentity>(); long expanded = 0;
            foreach (var role in new[] { OriginalArchiveRole.SharedOriginal, OriginalArchiveRole.Consumer })
            {
                var expected = receipts.Where(r => r.Archive == role).ToArray();
                var actual = OriginalContentArchive.Read(role == OriginalArchiveRole.Consumer ? consumer : shared,
                    checked(expandedCap - (int)expanded), memberCap,
                    allowEmpty: role == OriginalArchiveRole.SharedOriginal && expected.Length == 0);
                Require(actual.Count == expected.Length, "Archive membership differs from the complete release receipts.");
                for (int i = 0; i < expected.Length; i++)
                {
                    var r = expected[i]; var a = actual[i]; SafeRelative(a.Name);
                    Require(a.Name == r.OutputName && a.Flags == r.Flags && Hash(a.Bytes) == r.ConvertedSha256, "Final member name, flags, order or hash changed.");
                    expanded += a.Bytes.Length; Require(expanded <= expandedCap, "Expanded pair byte budget exceeded.");
                    var m = new Member { Id = r.MemberId, Name = a.Name, Role = role, Bytes = (ulong)a.Bytes.Length, Serialized = (a.Flags & 4) != 0 };
                    if (m.Serialized)
                    {
                        Require(r.Preparation != null && r.Objects != null && r.Objects.Count <= objectCap, "Missing or oversized serialized release evidence.");
                        Require(r.Objects.All(x => x != null && x.PathId != 0) && r.Objects.Select(x => x.PathId).Distinct().Count() == r.Objects.Count,
                            "Null or duplicate final object identity receipts.");
                        m.Objects = r.Objects.ToDictionary(x => x.PathId, x => x.ClassId);
                        var objects = r.Objects.ToDictionary(x => x.PathId);
                        using (var f = Open(a.Bytes))
                        {
                            Require(f.AssetInfos.Count == r.Objects.Count && f.AssetInfos.Count <= objectCap, "Object membership changed.");
                            Require(f.Metadata.UnityVersion == r.Preparation.UnityVersion && f.Metadata.TargetPlatform == r.Preparation.TargetPlatform,
                                "Final member authoring version/target differs from its preparation receipt.");
                            foreach (var ob in f.AssetInfos)
                            {
                                Require(m.Objects.TryGetValue(ob.PathId, out int cls) && cls == ob.GetTypeId(f) &&
                                    Hash(a.Bytes, checked((int)(f.Header.DataOffset + ob.ByteOffset)), checked((int)ob.ByteSize)) == objects[ob.PathId].AfterSha256,
                                    "Final object identity/class/payload differs from its receipt.");
                                graph?.InspectObject(r, objects[ob.PathId]);
                                if (graph == null && cls != 28 && cls != 43 && cls != 83 && cls != 89 && cls != 187 && cls != 329) continue;
                                var template = new AssetTypeTemplateField(); template.FromTypeTree(f.Metadata.TypeTreeTypes[ob.TypeIdOrIndex]);
                                try
                                {
                                    OriginalContentStreamReader.Scan(a.Bytes, checked((int)(f.Header.DataOffset + ob.ByteOffset)), checked((int)ob.ByteSize),
                                        f.Header.Endianness, template, cls, fieldCap, (field, path, offset, size) => {
                                            Require(IsSupportedStreamOwner(cls, template.Type, field), "Unsupported stream owner class/type tree/field.");
                                            if (role == OriginalArchiveRole.SharedOriginal) throw new NotSupportedException("Shared members with nonempty resource streams are unsupported.");
                                            actualStreams.Add(new StreamIdentity { MemberId = m.Id, ObjectId = ob.PathId, Field = field, Path = path, Offset = offset, Size = size });
                                        }, graph == null ? (Action<string, string, int, long>)null :
                                            (field, type, fileId, pathId) => {
                                                Require(fileId >= 0 && fileId <= f.Metadata.Externals.Count, "Final pointer ordinal is outside its owning external table.");
                                                graph.InspectPointer(m.Id, ob.PathId, cls, field, type, fileId, pathId);
                                            });
                                }
                                catch (InvalidDataException exception)
                                {
                                    throw new InvalidDataException("Cannot verify final member '" + m.Id + "', object "
                                        + ob.PathId + " (class " + cls + "): " + exception.Message, exception);
                                }
                            }
                            var bindings = externals.Where(e => e != null && e.SourceMemberId == m.Id).OrderBy(e => e.ExternalIndex).ToArray();
                            if (role == OriginalArchiveRole.SharedOriginal && f.Metadata.Externals.Count != 0)
                                throw new NotSupportedException("Shared members with external dependencies are unsupported.");
                            Require(bindings.Length == f.Metadata.Externals.Count, "Every external table ordinal requires exactly one receipt.");
                            m.Dependencies = new string[bindings.Length];
                            for (int e = 0; e < bindings.Length; e++)
                            {
                                var b = bindings[e]; var wire = f.Metadata.Externals[e];
                                Require(b.ExternalIndex == e + 1 && b.After != null && b.After.Path == wire.OriginalPathName &&
                                    b.After.Type == (int)wire.Type && b.After.TemporaryName == wire.VirtualAssetPathName,
                                    "External receipt differs from its original table ordinal/path/class.");
                                if (!wire.Guid.IsEmpty || b.After.GuidHex != new string('0', 32) || b.After.Type != 0 || b.After.TemporaryName != "")
                                    throw new NotSupportedException("Only explicit zero-GUID, type-zero relative source dependencies are supported.");
                                m.Dependencies[e] = b.TargetMemberId;
                            }
                        }
                    }
                    else Require(r.Preparation == null && (r.Objects == null || r.Objects.Count == 0), "Nonserialized member has object receipts.");
                    members.Add(m); raw.Add(m.Id, a);
                }
            }
            Require(members.Count == receipts.Length, "Unknown archive role in release receipts.");
            Require(actualStreams.Count == streams.Length && streams.All(s => s != null && actualStreams.Count(a => a.MemberId == s.SourceMemberId && a.ObjectId == s.ObjectPathId) == 1) &&
                streams.Select(s => s.SourceMemberId + "/" + s.ObjectPathId).Distinct(StringComparer.Ordinal).Count() == streams.Length,
                "Every nonempty original stream requires exactly one owning receipt.");
            var byId = members.ToDictionary(m => m.Id, StringComparer.Ordinal);
            if (explicitSharedPrefix != null) SafeRelative(explicitSharedPrefix);
            if (explicitConsumerPrefix != null) SafeRelative(explicitConsumerPrefix);
            string sharedPrefix = explicitSharedPrefix, consumerPrefix = explicitConsumerPrefix;
            foreach (var e in externals)
            {
                Require(e != null && byId.TryGetValue(e.SourceMemberId, out var source) && source.Role == OriginalArchiveRole.Consumer && source.Serialized &&
                    byId.TryGetValue(e.TargetMemberId, out var target) && target.Role == OriginalArchiveRole.SharedOriginal && target.Serialized,
                    "Only consumer-to-shared serialized dependencies are supported.");
                var destination = byId[e.TargetMemberId]; SafeRelative(e.After.Path);
                Require(e.TargetSha256 == receipts.Single(r => r.MemberId == destination.Id).PreparedSha256 &&
                    e.After.Path == destination.Name && e.Targets != null && e.Targets.All(t => t != null && destination.Objects.TryGetValue(t.PathId, out int cls) && cls == t.ClassId),
                    "Dependency path or target object/class does not match its owning shared member.");
                MergePrefix(ref sharedPrefix, Prefix(e.DestinationAddress, destination.Name));
            }
            foreach (var s in streams)
            {
                Require(s != null && byId.TryGetValue(s.SourceMemberId, out var owner) && owner.Role == OriginalArchiveRole.Consumer && owner.Serialized &&
                    byId.TryGetValue(s.TargetMemberId, out var target) && target.Role == OriginalArchiveRole.Consumer && !target.Serialized,
                    "Unsupported stream owner/destination topology.");
                var source = byId[s.SourceMemberId]; var dest = byId[s.TargetMemberId];
                Require(source.Objects.TryGetValue(s.ObjectPathId, out int cls) && cls == s.ClassId
                    && (cls == 83 ? s.Field == "m_Resource.m_Source" : cls == 329 ? s.Field == "m_ExternalResources.m_Source"
                        : (cls == 28 || cls == 43 || cls == 89 || cls == 187) && s.Field == "m_StreamData.path"),
                    "Stream owner identity/class/field changed.");
                SafeRelative(s.AfterPath);
                int slash = source.Name.LastIndexOf('/');
                Require((slash < 0 ? "" : source.Name.Substring(0, slash + 1)) + s.AfterPath == dest.Name &&
                    s.Offset <= dest.Bytes && s.Size <= dest.Bytes - s.Offset && receipts.Single(r => r.MemberId == dest.Id).ConvertedSha256 == s.TargetSha256 &&
                    Hash(raw[dest.Id].Bytes, checked((int)s.Offset), checked((int)s.Size)) == s.RangeSha256,
                    "Stream join/range/hash differs from its receipt.");
                var value = actualStreams.Single(a => a.MemberId == source.Id && a.ObjectId == s.ObjectPathId);
                Require(value.Field == s.Field && value.Path == s.AfterPath && value.Offset == s.Offset && value.Size == s.Size, "Final resource stream differs from the bound typed receipt.");
                MergePrefix(ref consumerPrefix, Prefix(s.DestinationAddress, dest.Name));
            }
            graph?.Complete(byId, externals);
            if (consumerPrefix == null || sharedPrefix == null && members.Any(member => member.Role == OriginalArchiveRole.SharedOriginal))
                throw new NotSupportedException("A mounted archive lacks an address receipt or an explicit backend mount prefix.");
            string anchorType = anchorClass == 1 ? "GameObject" : "Material";
            if (consumerMemberId == null)
            {
                // Address-only callers resolve across this verified archive, not a second decode or a display name.
                int matches = 0;
                foreach (var member in members)
                {
                    if (member.Role != OriginalArchiveRole.Consumer || !member.Serialized || !member.Objects.ContainsValue(142)) continue;
                    VisitContainer(raw[member.Id].Bytes, (name, fileId, pathId) =>
                    {
                        if (!string.Equals(name, containerAddress, StringComparison.Ordinal)) return;
                        if (fileId != 0 || pathId == 0 || !member.Objects.TryGetValue(pathId, out int cls))
                            throw new InvalidDataException("Container address has an external, null or unresolved target; unique local " + anchorType + " selection is unproved.");
                        if (cls != anchorClass) return;
                        matches++;
                        consumerMemberId = member.Id;
                    }, requireSingleOwner: false);
                }
                if (matches != 1) return null;
            }
            Require(byId.TryGetValue(consumerMemberId, out var selected) && selected.Role == OriginalArchiveRole.Consumer && selected.Serialized,
                "The selected owning consumer member is absent.");
            long anchor = SelectContainer(raw[consumerMemberId].Bytes, containerAddress, selected.Objects, anchorClass);
            Require(receipts.Single(r => r.MemberId == consumerMemberId).Objects.Where(o => o.ClassId == 142 || o.PathId == anchor)
                .All(o => o.RawExact && o.BeforeSha256 == o.AfterSha256), "The selected original container/" + anchorType + " payload was changed.");
            return new OriginalContentPlanData(consumer, shared, members.ToArray(), consumerHash, sharedHash,
                sharedPrefix, consumerPrefix, consumerMemberId, containerAddress, anchorClass == 1 ? anchor : 0,
                actualStreams.GroupBy(s => (s.MemberId, s.Path)).Select(g =>
                    new OriginalContentPlanData.StreamRead(g.Key.MemberId, g.Key.Path)).ToArray());
        }

        private static bool IsSupportedStreamOwner(int classId, string objectType, string field) =>
            field == "m_Resource.m_Source" && classId == 83 && objectType == "AudioClip"
                || field == "m_ExternalResources.m_Source" && classId == 329 && objectType == "VideoClip" || field == "m_StreamData.path"
                && ((classId == 28 && objectType == "Texture2D") || (classId == 43 && objectType == "Mesh")
                    || (classId == 89 && objectType == "Cubemap") || (classId == 187 && objectType == "Texture2DArray"));

        internal static long SelectContainer(byte[] bytes, string address, Dictionary<long, int> objects, int anchorClass = 1)
        {
            bool valid = true;
            int matches = 0;
            long selected = 0;
            VisitContainer(bytes, (name, fileId, pathId) =>
            {
                if (!string.Equals(name, address, StringComparison.Ordinal)) return;
                if (fileId != 0 || pathId == 0 || !objects.TryGetValue(pathId, out int type)) valid = false;
                else if (type == anchorClass) { matches++; selected = pathId; }
            });
            string anchorType = anchorClass == 1 ? "GameObject" : "Material";
            Require(valid, "Container address has an external, null or unresolved target; unique local " + anchorType + " selection is unproved.");
            Require(matches == 1, "Container selection has no unique local original " + anchorType + " at the exact address.");
            return selected;
        }

        internal static void VisitContainer(byte[] bytes, Action<string, int, long> visit, bool requireSingleOwner = true)
        {
            using (var file = Open(bytes))
            {
                var bundles = file.AssetInfos.Where(o => o.GetTypeId(file) == 142).ToArray();
                Require(!requireSingleOwner || bundles.Length == 1, "Expected one original AssetBundle container in the owning consumer member.");
                foreach (var bundle in bundles)
                foreach (var entry in ReadObject(file, bundle.PathId)["m_Container"]["Array"].Children)
                {
                    var pointer = entry["second"]["asset"];
                    visit(entry["first"].AsString, pointer["m_FileID"].AsInt, pointer["m_PathID"].AsLong);
                }
            }
        }

        private sealed class ReadOnlySerializedFile : AssetsFile, IDisposable
        {
            public void Dispose() => Reader?.Dispose();
        }
        private static ReadOnlySerializedFile Open(byte[] bytes)
        {
            var f = new ReadOnlySerializedFile();
            try
            {
                f.Read(new MemoryStream(bytes, false));
                Require(f.Header.Version == 22 && f.Header.FileSize == bytes.Length && f.Metadata.TypeTreeEnabled, "Expected final prepared format22 with authentic embedded trees.");
                return f;
            }
            catch { f.Reader?.Dispose(); throw; }
        }
        private static AssetTypeValueField ReadObject(AssetsFile file, long id)
        {
            var info = file.AssetInfos.Single(o => o.PathId == id);
            var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
            return template.MakeValue(file.Reader, file.Header.DataOffset + info.ByteOffset);
        }
        private static string Prefix(string address, string member)
        {
            Require(address != null && address.StartsWith("ns:/", StringComparison.Ordinal) && address.EndsWith("/" + member, StringComparison.Ordinal), "Invalid storage-address receipt.");
            int slash = address.IndexOf('/', 4);
            Require(slash > 4, "Missing storage namespace.");
            string prefix = address.Substring(slash + 1, address.Length - member.Length - slash - 2); SafeRelative(prefix);
            return prefix;
        }
        private static void MergePrefix(ref string prefix, string candidate)
        {
            Require(prefix == null || prefix == candidate, "An archive has inconsistent mount-prefix receipts."); prefix = candidate;
        }
        internal static void SafeRelative(string path)
        {
            Require(!string.IsNullOrEmpty(path) && path.IndexOfAny(new[] { '\\', ':', '\0' }) < 0 &&
                path.Split('/').All(p => p.Length != 0 && p != "." && p != ".."), "Only exact safe relative native member/reference paths are supported.");
        }
        internal static string Hash(byte[] bytes, int offset = 0, int? count = null)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes, offset, count ?? bytes.Length)).Replace("-", "").ToLowerInvariant();
        }
        private static void Require(bool value, string reason) => OriginalContentArchive.Require(value, reason);
    }
}
