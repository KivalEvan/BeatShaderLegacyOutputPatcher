using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    // Shared preparation stops before Shader conversion and retains diagnostic locations.
    internal sealed class OriginalConversionPreparation
    {
        // A call-local bridge for consumers that already require metadata before graph binding.
        // Only this constructor creates the detached inputs and genuine preparation receipts.
        // The graph revalidates this private owner's archive and detached members before reuse.
        // Public input validation and final artifact verification are unchanged.
        internal sealed class OwnedConsumerPreparation : IDisposable
        {
            private sealed class Entry
            {
                internal OriginalDependencyPreparation Preparation;
                internal byte[] Prefix;
                internal int SourceDataOffset, SourceBytes, OutputBytes, Objects;
                internal string SourceHash;
            }
            internal OriginalConversionArchiveReader Reader { get; private set; }
            private readonly Dictionary<int, Entry> prepared = new Dictionary<int, Entry>();
            private readonly string archiveHash;
            private readonly int expandedBytes;
            private (string Name, uint Flags, int Offset, int Length, string Hash)[] membership;
            private byte[] archive;

            internal OwnedConsumerPreparation(byte[] archive, int maximumExpanded, int maximumMembers, CancellationToken token)
                : this(archive, maximumExpanded, maximumMembers, token, null) { }

            internal OwnedConsumerPreparation(byte[] archive, int maximumExpanded, int maximumMembers, CancellationToken token,
                uint? expectedContentCrc32)
            {
                token.ThrowIfCancellationRequested();
                this.archive = archive;
                archiveHash = Hash(archive);
                Reader = expectedContentCrc32.HasValue
                    ? OriginalConversionArchiveReader.ReadWithContentCrc32(archive, maximumExpanded, maximumMembers,
                        expectedContentCrc32.Value, token)
                    : new OriginalConversionArchiveReader(archive, maximumExpanded, maximumMembers, token);
                expandedBytes = Reader.ExpandedBytes;
                membership = new (string, uint, int, int, string)[Reader.Members.Count];
                for (int i = 0; i < Reader.Members.Count; i++)
                {
                    token.ThrowIfCancellationRequested(); var member = Reader.Members[i];
                    string memberHash = Hash(member.Bytes);
                    membership[i] = (member.Name, member.Flags, Reader.MemberOffsets[i], member.Bytes.Length, memberHash);
                    if ((member.Flags & 4) == 0) continue;
                    var p = OriginalDependencyPreparer.PrepareOwnedSnapshot(new OriginalDependencyPreparationRequest(member.Bytes,
                        new OriginalMemberProvenance("Detached original consumer member for metadata validation.", memberHash)), null, token);
                    prepared.Add(i, new Entry { Preparation = p,
                        Prefix = PreparedSerializedFile.Slice(p.SerializedBytes, 0, p.OutputDataOffset),
                        SourceDataOffset = p.SourceDataOffset, SourceBytes = member.Bytes.Length, OutputBytes = p.SerializedBytes.Length,
                        Objects = p.Objects.Count, SourceHash = p.SourceSha256 });
                }
            }

            // The private preview source also owns the fallback buffer. Borrow only that
            // exact immutable owner; public graph calls retain their defensive snapshot.
            internal byte[] BorrowArchiveSnapshot(byte[] source, OriginalMemberProvenance provenance, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Require(Reader != null && ReferenceEquals(source, archive),
                    "Owned consumer snapshot requires its live original archive owner.");
                Require(provenance != null && OriginalConversionInput.SameHash(Hash(source), archiveHash)
                    && OriginalConversionInput.SameHash(provenance.Sha256, archiveHash),
                    "Original input bytes differ from their supplied provenance SHA-256.");
                return archive;
            }

            internal byte[] PreparedBytes(int index)
            {
                Require(Reader != null && prepared.ContainsKey(index), "Owned serialized consumer preparation is unavailable.");
                return prepared[index].Preparation.SerializedBytes;
            }

            internal OriginalConversionArchiveReader ValidateArchive(byte[] snapshot, int maximumExpanded, int maximumMembers, CancellationToken token)
            {
                using var measurement = ConversionMeasurements.BeginSpan("preservation.owned-consumer-revalidation");
                ConversionMeasurements.Add("verification.owned-consumer-revalidation.attempts");
                token.ThrowIfCancellationRequested();
                Require(Reader != null, "Owned consumer preparation is no longer available.");
                Require(OriginalConversionInput.SameHash(Hash(snapshot), archiveHash), "Owned consumer preparation belongs to a different source archive.");
                // The complete reader already proved every header, codec and range in these
                // exact private source bytes. Recheck its detached result instead of decoding
                // the same archive again; include unassigned block data in the tighter budget.
                Require(expandedBytes <= maximumExpanded, "Archive exceeds expanded byte bounds or packed source ranges.");
                Require(membership.Length <= maximumMembers, "Invalid or oversized directory member count.");
                ShaderFields.RequirePreserved(Reader.Members.Count == membership.Length,
                    "Final artifact archive reparse differs from verified complete membership");
                for (int i = 0; i < membership.Length; i++)
                {
                    token.ThrowIfCancellationRequested(); var expected = membership[i]; var member = Reader.Members[i];
                    ShaderFields.RequirePreserved(member != null && member.Name == expected.Name && member.Flags == expected.Flags
                        && member.Bytes.Length == expected.Length
                        && OriginalConversionInput.SameHash(Hash(member.Bytes), expected.Hash),
                        "Final artifact archive reparse differs from verified complete membership");
                }
                Require(Reader.MemberOffsets.Length == membership.Length,
                    "Owned consumer preparation archive convention or member ranges changed.");
                for (int i = 0; i < membership.Length; i++)
                    Require(Reader.MemberOffsets[i] == membership[i].Offset,
                        "Owned consumer preparation archive convention or member ranges changed.");
                token.ThrowIfCancellationRequested();
                ConversionMeasurements.Add("verification.owned-consumer-revalidation.members", membership.Length);
                ConversionMeasurements.Add("verification.owned-consumer-revalidation.expanded-bytes", expandedBytes);
                return Reader;
            }

            internal OriginalDependencyPreparation Reuse(int index, OriginalDependencyPreparationRequest source,
                OriginalDependencyPreparationLimits limits, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Require(Reader != null && prepared.ContainsKey(index), "Owned serialized consumer preparation is unavailable.");
                var e = prepared[index]; var p = e.Preparation;
                Require(ReferenceEquals(source.Bytes, Reader.Members[index].Bytes)
                    && (source.TypeTrees == null || source.TypeTrees.Count == 0)
                    && source.Bytes.Length == e.SourceBytes && p.SerializedBytes.Length == e.OutputBytes
                    && OriginalConversionInput.SameHash(source.Provenance.Sha256, e.SourceHash),
                    "Owned consumer preparation source, provenance or supplied trees changed.");
                Require(e.SourceBytes <= limits.MaximumInputBytes && e.OutputBytes <= limits.MaximumOutputBytes
                    && e.Objects <= limits.MaximumObjects, "Owned consumer preparation exceeds the graph preparation budgets.");
                Require(OriginalDependencyPackageBuilder.EqualSpan(p.SerializedBytes, 0, e.Prefix, 0, e.Prefix.Length)
                    && p.SerializedBytes.Length - e.Prefix.Length == source.Bytes.Length - e.SourceDataOffset
                    && OriginalDependencyPackageBuilder.EqualSpan(source.Bytes, e.SourceDataOffset, p.SerializedBytes, e.Prefix.Length,
                        source.Bytes.Length - e.SourceDataOffset), "Owned consumer preparation bytes changed after validation.");
                return p;
            }

            public void Dispose()
            {
                archive = null;
                Reader = null;
                membership = null;
                prepared.Clear();
            }
        }

        internal string Stage = "Snapshot", MemberId, MemberName;
        internal OriginalArchiveRole? Role;
        internal OriginalArchiveConvention ConsumerConvention;

        internal OriginalDependencyPackage Build(OriginalDependencyConversionRequest r, OriginalDependencyConversionOptions o,
            OriginalDependencyConversionResult result, CancellationToken token, OwnedConsumerPreparation owned = null)
            => Build(r, o, result, token, owned, null);

        internal OriginalDependencyPackage Build(OriginalDependencyConversionRequest r, OriginalDependencyConversionOptions o,
            OriginalDependencyConversionResult result, CancellationToken token, OwnedConsumerPreparation owned,
            OriginalUnityFsArchive.PreparedInputs preparedInputs)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preparation.dependency-package");

            Stage = "Extract"; Role = OriginalArchiveRole.Consumer;
            long sharedSourceBytes = r.SharedResources.Sum(m => (long)m.Source.Bytes.Length);
            Require(sharedSourceBytes < o.MaximumExpandedBytes, "Original shared bytes exhaust MaximumExpandedBytes before consumer decompression.");
            var original = owned == null
                ? new OriginalConversionArchiveReader(r.ConsumerArchiveBytes, o.MaximumExpandedBytes - (int)sharedSourceBytes, o.MaximumMembers - r.SharedResources.Count, token)
                : owned.ValidateArchive(r.ConsumerArchiveBytes, o.MaximumExpandedBytes - (int)sharedSourceBytes, o.MaximumMembers - r.SharedResources.Count, token);
            ConsumerConvention = new OriginalArchiveConvention(original.Version, original.Generation, original.Engine, original.Flags,
                r.ConsumerNamespace, r.ConsumerMountPrefix);
            var maps = Mapping(r.ConsumerMembers, original);
            var sourceHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var shared in r.SharedResources)
            {
                Require(shared.Id != null && !sourceHashes.ContainsKey(shared.Id), "Duplicate/null source member key.");
                sourceHashes.Add(shared.Id, shared.Source.Provenance.Sha256);
            }
            foreach (var map in maps)
            {
                Require(map.Id != null && !sourceHashes.ContainsKey(map.Id), "Duplicate/null consumer member key.");
                sourceHashes.Add(map.Id, Hash(original.Members[map.DirectoryIndex].Bytes));
            }
            Stage = "SourceBinding";
            foreach (var binding in r.Externals)
                Require(binding.TargetMemberId != null && r.SharedResources.Any(m => m.Id == binding.TargetMemberId) &&
                    OriginalConversionInput.SameHash(binding.TargetSourceSha256, sourceHashes[binding.TargetMemberId]),
                    "External binding target does not match an explicitly supplied ORIGINAL shared source hash.");
            Stage = "Prepare";
            var members = new List<OriginalPackageMember>(); var records = new List<OriginalConversionMemberRecord>(); long expanded = 0;
            foreach (var shared in r.SharedResources)
            {
                Role = OriginalArchiveRole.SharedOriginal; MemberId = shared.Id;
                Add(shared.Id, shared.OriginalName, shared.OutputName, shared.Flags, OriginalMemberKind.Serialized, shared.Source);
            }
            foreach (var map in maps)
            {
                Role = OriginalArchiveRole.Consumer; MemberId = map.Id;
                var raw = original.Members[map.DirectoryIndex];
                Add(map.Id, raw.Name, map.OutputName, raw.Flags, map.Kind, new OriginalDependencyPreparationRequest(raw.Bytes,
                    new OriginalMemberProvenance("Original consumer member extracted from verified parent " + result.ConsumerSourceSha256,
                        sourceHashes[map.Id]), map.TypeTrees), map.DirectoryIndex);
            }
            result.Members = records.AsReadOnly();
            var preparedById = members.ToDictionary(m => m.Id, StringComparer.Ordinal);
            var bindingHashes = new List<OriginalConversionBindingRecord>();
            var bindings = r.Externals.Select(b => {
                string hash = preparedById[b.TargetMemberId].Provenance.Sha256;
                bindingHashes.Add(new OriginalConversionBindingRecord { SourceMemberId = b.SourceMemberId, ExternalIndex = b.ExternalIndex,
                    TargetMemberId = b.TargetMemberId, OriginalTargetSha256 = sourceHashes[b.TargetMemberId], PreparedTargetSha256 = hash });
                return new OriginalExternalBinding(b.SourceMemberId, b.ExternalIndex, b.Expected, b.TargetMemberId, hash, b.Targets, b.ScopeGuidToZero);
            }).ToList();
            result.BindingHashes = bindingHashes.AsReadOnly();
            Stage = "Bind"; MemberId = null; MemberName = null; Role = null;
            owned?.Dispose();
            var package = OriginalDependencyPackageBuilder.BuildOwnedSnapshot(new OriginalDependencyPackageRequest(members, bindings,
                r.Streams, r.SharedConvention, ConsumerConvention, o.PreserveFontsExcluded, o.PreserveFontRecords), OriginalConversionInput.PackageLimits(o), token,
                preparedInputs);
            result.BoundMembers = package.Members; result.BoundExternals = package.Externals; result.BoundStreams = package.Streams;
            result.BindingStorageEdits = package.StorageEdits;
            result.fontRecordsPolicySelected = package.FontRecordsPreserved;
            result.FontTypeExclusions = package.FontTypeExclusions; result.FontExcludedObjects = package.FontExcludedObjects;
            foreach (var record in records) record.BoundSha256 = package.Members.Single(m => m.MemberId == record.MemberId).AfterSha256;
            return package;

            void Add(string id, string name, string outputName, uint flags, OriginalMemberKind kind, OriginalDependencyPreparationRequest source, int? consumerIndex = null)
            {
                MemberName = name;
                token.ThrowIfCancellationRequested();
                Require(((flags & 4) != 0) == (kind == OriginalMemberKind.Serialized) && Enum.IsDefined(typeof(OriginalMemberKind), kind), "Mapped kind disagrees with actual serialized flag.");
                OriginalDependencyPreparation preparation = null; byte[] bytes = source.Bytes;
                if (kind == OriginalMemberKind.Serialized)
                {
                    var limits = new OriginalDependencyPreparationLimits {
                        MaximumInputBytes = o.MaximumInputBytes, MaximumOutputBytes = checked(o.MaximumExpandedBytes - (int)expanded),
                        MaximumObjects = o.MaximumObjectsPerMember };
                    preparation = owned != null && consumerIndex.HasValue ? owned.Reuse(consumerIndex.Value, source, limits, token)
                        : OriginalDependencyPreparer.PrepareOwnedSnapshot(source, limits, token);
                    bytes = preparation.SerializedBytes;
                }
                else Require(source.TypeTrees == null || source.TypeTrees.Count == 0, "Nonserialized original member has unused type records.");
                expanded += bytes.Length; Require(expanded <= o.MaximumExpandedBytes, "Prepared aggregate membership exceeds MaximumExpandedBytes.");
                // Each branch already hashed these exact bytes: prepared output or unchanged extracted data.
                string hash = preparation == null ? sourceHashes[id] : preparation.OutputSha256;
                members.Add(new OriginalPackageMember(id, name, outputName, Role.Value, kind, flags, bytes,
                    new OriginalMemberProvenance(source.Provenance.Assertion, hash)));
                records.Add(new OriginalConversionMemberRecord { MemberId = id, OriginalName = name, OutputName = outputName, Archive = Role.Value,
                    Flags = flags, SourceProvenanceAssertion = source.Provenance.Assertion, SourceSha256 = sourceHashes[id], PreparedSha256 = hash,
                    Preparation = preparation == null ? null : PreparationReceipt(preparation),
                    Objects = new List<OriginalObjectPreservationRecord>().AsReadOnly(), Gaps = new List<OriginalGapPreservationRecord>().AsReadOnly() });
            }
        }

        private static List<OriginalConsumerMember> Mapping(IReadOnlyList<OriginalConsumerMember> mappings, OriginalConversionArchiveReader original)
        {
            Require(mappings.Count == original.Members.Count, "Consumer mapping must include every original directory entry exactly once.");
            var result = new OriginalConsumerMember[mappings.Count];
            foreach (var m in mappings)
            {
                Require(m.DirectoryIndex >= 0 && m.DirectoryIndex < result.Length && result[m.DirectoryIndex] == null,
                    "Extra/duplicate/ambiguous consumer directory mapping.");
                var dir = original.Members[m.DirectoryIndex];
                Require(dir.Name == m.OriginalName && dir.Flags == m.Flags, "Consumer mapping differs from exact original directory identity.");
                result[m.DirectoryIndex] = m;
            }
            return result.ToList();
        }
        private static OriginalConversionPreparationRecord PreparationReceipt(OriginalDependencyPreparation p) => new OriginalConversionPreparationRecord {
            SourceFormat = p.SourceFormat, UnityVersion = p.UnityVersion, TargetPlatform = p.TargetPlatform, SourceHeaderHex = p.SourceHeaderHex,
            OutputHeaderHex = p.OutputHeaderHex, SourceDataOffset = p.SourceDataOffset, OutputDataOffset = p.OutputDataOffset,
            DataRegionBytes = p.DataRegionBytes, DataRegionSha256 = p.DataRegionSha256, Types = p.Types, Spans = p.Spans, Objects = p.Objects, Gaps = p.Gaps };
        private static string Hash(byte[] bytes) => OriginalDependencyPackageBuilder.Hash(bytes);
        private static void Require(bool value, string message) => PreparedSerializedFile.Require(value, message);
    }
}
