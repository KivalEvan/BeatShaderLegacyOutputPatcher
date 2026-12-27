using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>Prepares supplied original serialized members as genuine format22 storage, entirely in memory.</summary>
    /// <remarks>This experimental API preserves original schemas, programs and the complete data region. It performs
    /// no filesystem/native/Unity access, discovery, dependency binding, shader conversion or runtime admission.</remarks>
    public static class OriginalDependencyPreparer
    {
        /// <summary>Snapshots original bytes and qualified records, prepares storage, and returns output only after preservation checks.</summary>
        /// <param name="request">Original bytes/provenance and optional qualified missing-tree records. Do not modify any buffers/lists during this call.</param>
        /// <param name="limits">Positive aggregate input, output and object budgets, copied before input allocation, or null for defaults.</param>
        /// <param name="cancellationToken">Cancellation checked between snapshots, types, nodes, objects, writing and preservation.
        /// An individual hash or the final embedded-tree library parse is not interruptible.</param>
        /// <returns>New caller-owned genuine format22 bytes and read-only exact preparation/preservation receipts.</returns>
        /// <exception cref="ArgumentNullException">Request or original bytes are null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource budget is not positive.</exception>
        /// <exception cref="InvalidDataException">Malformed data/text, wrong provenance/record identity, missing/duplicate/unused records,
        /// unsupported padding or tree schema, exceeded budgets, or failed preservation. No output is returned.</exception>
        /// <exception cref="NotSupportedException">Storage format, endian/reserved header or absent-field contract is outside the supported scope.</exception>
        /// <exception cref="OperationCanceledException">Cancellation is requested. No partial output is returned.</exception>
        /// <remarks>Concurrent calls own independent snapshots and readers. Formats17/21 convert through grounded raw-span
        /// envelope changes, not relabeling. Format17 requires embedded trees. Original pre-data padding is retained;
        /// up to fifteen zero bytes may follow it to align the prepared data origin without changing object-relative offsets.
        /// Format21 can restore all missing trees only through ordinal-bound, prefix-exact, qualified records with actual empty
        /// native dependency vectors. Existing embedded trees cannot be overridden. Supported prepared22 copies exactly.
        /// Reference-type schemas, no-tree17/22, format18, big endian and nonzero reserved headers reject. Hashes establish
        /// identity, not authentic lineage, dependency closure, native assignability/lifetimes, Shader execution, URP/SPI or recovery.</remarks>
        public static OriginalDependencyPreparation Prepare(OriginalDependencyPreparationRequest request,
            OriginalDependencyPreparationLimits limits = null, CancellationToken cancellationToken = default)
            => PrepareCore(request, limits, cancellationToken, true);

        // The conversion coordinator owns these detached/snapshotted buffers until packaging ends.
        // Keep the public copy contract; avoid cloning that private snapshot a second time.
        internal static OriginalDependencyPreparation PrepareOwnedSnapshot(OriginalDependencyPreparationRequest request,
            OriginalDependencyPreparationLimits limits, CancellationToken cancellationToken)
            => PrepareCore(request, limits, cancellationToken, false);

        private static OriginalDependencyPreparation PrepareCore(OriginalDependencyPreparationRequest request,
            OriginalDependencyPreparationLimits limits, CancellationToken cancellationToken, bool snapshotBytes)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Bytes == null) throw new ArgumentNullException(nameof(request.Bytes));
            var budget = SnapshotLimits(limits);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var snapshot = Snapshot(request, budget, cancellationToken, snapshotBytes);
                byte[] input = snapshot.Bytes;
                var source = new OriginalSerializedPreparationLayout(input, budget.MaximumObjects, cancellationToken);
                var supplied = BindTrees(source, snapshot.TypeTrees, cancellationToken);
                var spans = new List<OriginalPreparationSpanRecord>();
                var types = new List<OriginalPreparationTypeRecord>();
                byte[] output;
                if (source.Format == 22)
                {
                    output = (byte[])input.Clone();
                    spans.Add(Span("Copied", input, 0, input.Length, output, 0, output.Length));
                    foreach (var type in source.Types) types.Add(TypeReceipt(source, type, type.Start, type.End - type.Start, output, null));
                }
                else output = Write(source, supplied, budget, spans, types, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                using (var prepared = new PreparedSerializedFile(output, new OriginalDependencyPackageLimits { MaximumObjectsPerMember = budget.MaximumObjects }))
                {
                    Require(prepared.File.Metadata.UnityVersion == source.UnityVersion && prepared.File.Metadata.TargetPlatform == source.Platform &&
                        prepared.File.Metadata.TypeTreeTypes.Count == source.Types.Count && prepared.Objects.Count == source.Objects.Count,
                        "Prepared format22 changed original version, platform or table counts.");
                    Require(output.Length - prepared.DataOffset == input.Length - source.DataOffset &&
                        OriginalDependencyPackageBuilder.EqualSpan(input, source.DataOffset, output, prepared.DataOffset, input.Length - source.DataOffset),
                        "Preparation changed the complete original data region, including gaps/tail.");
                    var objects = new List<OriginalObjectPreservationRecord>();
                    for (int i = 0; i < source.Objects.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested(); var a = source.Objects[i]; var b = prepared.Objects[i];
                        Require(a.Id == b.Id && a.Offset == b.Offset && a.Size == b.Size && a.TypeIndex == b.TypeIndex && source.Types[a.TypeIndex].ClassId == b.ClassId,
                            "Prepared object table changed original ID/order/type/relative offset/size.");
                        string hash = OriginalDependencyPackageBuilder.Hash(input, checked(source.DataOffset + (int)a.Offset), (int)a.Size);
                        Require(hash == OriginalDependencyPackageBuilder.Hash(output, b.Start, (int)b.Size), "Prepared raw object payload changed.");
                        objects.Add(new OriginalObjectPreservationRecord { PathId = a.Id, ClassId = b.ClassId, TypeIndex = a.TypeIndex,
                            BeforeOffset = a.Offset, AfterOffset = b.Offset, BeforeBytes = a.Size, AfterBytes = b.Size,
                            BeforeSha256 = hash, AfterSha256 = hash, RawExact = true });
                    }
                    VerifySpans(input, output, spans, cancellationToken);
                    var result = new OriginalDependencyPreparation { SerializedBytes = output, SourceSha256 = Hash(input), OutputSha256 = Hash(output),
                        SourceProvenanceAssertion = snapshot.Provenance.Assertion, SourceFormat = source.Format, OutputFormat = 22,
                        UnityVersion = source.UnityVersion, TargetPlatform = source.Platform, SourceHeaderHex = Hex(input, 0, source.HeaderBytes),
                        OutputHeaderHex = Hex(output, 0, 48), SourceMetadataBytes = source.MetadataBytes,
                        OutputMetadataBytes = (int)prepared.File.Header.MetadataSize, SourceDataOffset = source.DataOffset,
                        OutputDataOffset = prepared.DataOffset, DataRegionBytes = input.Length - source.DataOffset,
                        DataRegionSha256 = OriginalDependencyPackageBuilder.Hash(input, source.DataOffset, input.Length - source.DataOffset),
                        Types = types.AsReadOnly(), Objects = objects.AsReadOnly(), Gaps = Gaps(source, prepared.DataOffset).AsReadOnly(), Spans = spans.AsReadOnly() };
                    cancellationToken.ThrowIfCancellationRequested(); return result;
                }
            }
            catch (Exception e) when (e is DecoderFallbackException || e is EncoderFallbackException || e is EndOfStreamException ||
                e is OverflowException || e is ArgumentException || e is IndexOutOfRangeException)
            { throw new InvalidDataException("Original dependency preparation failed input/schema validation: " + e.Message, e); }
        }

        private static OriginalDependencyPreparationLimits SnapshotLimits(OriginalDependencyPreparationLimits source)
        {
            source = source ?? new OriginalDependencyPreparationLimits();
            var result = new OriginalDependencyPreparationLimits { MaximumInputBytes = source.MaximumInputBytes,
                MaximumOutputBytes = source.MaximumOutputBytes, MaximumObjects = source.MaximumObjects };
            if (result.MaximumInputBytes <= 0 || result.MaximumOutputBytes <= 0 || result.MaximumObjects <= 0)
                throw new ArgumentOutOfRangeException("limits", "All preparation budgets must be positive.");
            return result;
        }
        private static OriginalDependencyPreparationRequest Snapshot(OriginalDependencyPreparationRequest request,
            OriginalDependencyPreparationLimits budget, CancellationToken token, bool snapshotBytes)
        {
            Provenance(request.Provenance, "Original member");
            int count = request.TypeTrees?.Count ?? 0; Require(count <= 1024, "Supplied record count exceeds the type limit.");
            long size = request.Bytes.Length;
            var records = new List<OriginalTypeTreeRecord>(count);
            for (int i = 0; i < count; i++)
            {
                var r = request.TypeTrees[i]; Require(r != null && r.Bytes != null, "Null supplied type record/bytes.");
                Provenance(r.Provenance, "Supplied type record"); Text(r.UnityVersion, "Record's qualified original Unity version");
                size += r.Bytes.Length; Require(size <= budget.MaximumInputBytes, "Aggregate source/record bytes exceed MaximumInputBytes.");
                records.Add(r);
            }
            Require(size <= budget.MaximumInputBytes && request.Bytes.Length <= budget.MaximumOutputBytes, "Original bytes exceed input/output budgets.");
            byte[] source = snapshotBytes ? (byte[])request.Bytes.Clone() : request.Bytes; Require(EqualHash(Hash(source), request.Provenance.Sha256), "Original member bytes do not match their provenance hash.");
            var snapshots = new List<OriginalTypeTreeRecord>(count);
            foreach (var r in records)
            {
                token.ThrowIfCancellationRequested(); byte[] data = snapshotBytes ? (byte[])r.Bytes.Clone() : r.Bytes;
                Require(EqualHash(Hash(data), r.Provenance.Sha256), "Supplied tree record does not match its provenance hash at ordinal " + r.TypeIndex + ".");
                snapshots.Add(new OriginalTypeTreeRecord(r.TypeIndex, r.SourceFormat, r.UnityVersion, r.TargetPlatform, data, r.Provenance));
            }
            return new OriginalDependencyPreparationRequest(source, request.Provenance, snapshots.AsReadOnly());
        }

        private static Dictionary<int, OriginalTypeTreeRecord> BindTrees(OriginalSerializedPreparationLayout source,
            IReadOnlyList<OriginalTypeTreeRecord> records, CancellationToken token)
        {
            var result = new Dictionary<int, OriginalTypeTreeRecord>();
            Require(!source.Trees || records.Count == 0, "Existing embedded trees are authoritative; supplied records are unused and cannot override them.");
            foreach (var record in records)
            {
                token.ThrowIfCancellationRequested();
                Require(record.TypeIndex >= 0 && record.TypeIndex < source.Types.Count, "Supplied record has an unused/out-of-range original ordinal.");
                Require(!result.ContainsKey(record.TypeIndex), "Duplicate/ambiguous supplied record for original type ordinal " + record.TypeIndex + ".");
                Require(record.SourceFormat == source.Format && record.UnityVersion == source.UnityVersion && record.TargetPlatform == source.Platform,
                    "Supplied record qualification differs from the actual original format/version/platform.");
                var original = source.Types[record.TypeIndex]; int prefixBytes = original.PrefixEnd - original.Start;
                Require(record.Bytes.Length >= prefixBytes && OriginalDependencyPackageBuilder.EqualSpan(source.Raw, original.Start, record.Bytes, 0, prefixBytes),
                    "Supplied type record does not match the complete authoritative original prefix, including flags/script index/script ID/type hash.");
                var c = new WireCursor(record.Bytes, 0, record.Bytes.Length, false);
                var parsed = OriginalSerializedPreparationLayout.ReadType(c, record.SourceFormat, true, token);
                Require(c.Position == c.End, "Supplied type record contains unaccounted/trailing bytes.");
                Require(parsed.PrefixEnd == prefixBytes, "Supplied record prefix interpretation differs from the original.");
                Require(parsed.Dependencies == 0, "Restoring a nonempty native dependency vector needs an original ordinal-mapping contract; this increment refuses it rather than guessing.");
                result.Add(record.TypeIndex, record);
            }
            Require(source.Trees || result.Count == source.Types.Count, "Every missing original type tree needs exactly one explicit qualified record.");
            return result;
        }

        private static byte[] Write(OriginalSerializedPreparationLayout source, Dictionary<int, OriginalTypeTreeRecord> supplied,
            OriginalDependencyPreparationLimits budget, List<OriginalPreparationSpanRecord> spans, List<OriginalPreparationTypeRecord> typeReceipts,
            CancellationToken token)
        {
            long treeGrowth = source.Format == 17 ? source.Types.Sum(t => t.NodeCount * 8L + 4) :
                supplied.Sum(p => p.Value.Bytes.Length - (long)(source.Types[p.Key].PrefixEnd - source.Types[p.Key].Start));
            int oldAlignment = source.TableStart - source.ObjectCountOffset - 4;
            int neededAlignment = source.Objects.Count == 0 ? 0 : (int)((4 - ((source.ObjectCountOffset - source.HeaderBytes + 4L + treeGrowth) & 3)) & 3);
            Require(neededAlignment >= oldAlignment, "New object-table alignment cannot retain every original alignment byte; unsupported preservation contract.");
            int addedAlignment = neededAlignment - oldAlignment;
            long metadataBytes = source.MetadataBytes + treeGrowth + addedAlignment + source.Objects.Count * 4L + (source.Format == 17 ? 4 : 0);
            Require(metadataBytes <= 32 * 1024 * 1024, "Prepared metadata exceeds 32 MiB before allocation.");
            int originalPadding = source.DataOffset - source.MetadataEnd;
            long dataOffset = 48 + metadataBytes + originalPadding;
            int extraPadding = (int)((16 - (dataOffset & 15)) & 15);
            dataOffset += extraPadding;
            long outputBytes = dataOffset + source.Raw.Length - source.DataOffset;
            Require(outputBytes <= budget.MaximumOutputBytes && outputBytes <= int.MaxValue, "Prepared member exceeds MaximumOutputBytes before allocation.");
            byte[] output = new byte[(int)outputBytes]; int cursor = 48;
            byte[] input = source.Raw;

            Copy(source.HeaderBytes, source.TreeFlagOffset - source.HeaderBytes);
            int flagAt = cursor; Copy(source.TreeFlagOffset, 1);
            if (!source.Trees)
            {
                output[flagAt] = 1;
                spans[spans.Count - 1] = Span("TreeFlag", input, source.TreeFlagOffset, 1, output, flagAt, 1);
            }
            Copy(source.TreeFlagOffset + 1, source.TypesStart - source.TreeFlagOffset - 1);
            foreach (var type in source.Types)
            {
                token.ThrowIfCancellationRequested(); int start = cursor; OriginalTypeTreeRecord record = null;
                if (source.Format == 17)
                {
                    Copy(type.Start, type.NodesStart - type.Start);
                    // BlobReadV17AndPrior copies each original24 and explicitly clears its trailing UInt64.
                    for (int n = 0; n < type.NodeCount; n++)
                    { if ((n & 1023) == 0) token.ThrowIfCancellationRequested(); Copy(type.NodesStart + n * 24, 24); Zeros(8, "NodeReferenceHash"); }
                    Copy(type.StringsStart, type.StringBytes);
                    // Native type construction/read branches retain an empty dependency vector below21.
                    Zeros(4, "TypeDependencies");
                }
                else
                {
                    Copy(type.Start, type.End - type.Start);
                    if (supplied.TryGetValue(type.Index, out record))
                    {
                        int prefix = type.PrefixEnd - type.Start; int count = record.Bytes.Length - prefix; int at = cursor;
                        Buffer.BlockCopy(record.Bytes, prefix, output, cursor, count); cursor += count;
                        spans.Add(new OriginalPreparationSpanRecord { Operation = "TreeInsertion", SourceOffset = -1, OutputOffset = at,
                            OutputBytes = count, OutputSha256 = OriginalDependencyPackageBuilder.Hash(output, at, count) });
                    }
                }
                typeReceipts.Add(TypeReceipt(source, type, start, cursor - start, output, record));
            }
            Copy(source.ObjectCountOffset, 4 + oldAlignment); Zeros(addedAlignment, "MetadataAlignment");
            foreach (var row in source.Objects)
            {
                token.ThrowIfCancellationRequested(); Copy(row.Start, 8); int at = cursor;
                PreparedSerializedFile.Put(output, cursor, row.Offset, 8, false); cursor += 8;
                spans.Add(Span("ObjectOffsetWidening", input, row.Start + 8, 4, output, at, 8)); Copy(row.Start + 12, 8);
            }
            Copy(source.TableEnd, source.ExternalEnd - source.TableEnd);
            if (source.Format == 17) Zeros(4, "ReferenceTypes"); // Native file constructor/old read retain an empty array below20.
            Copy(source.ExternalEnd, source.MetadataEnd - source.ExternalEnd);
            Require(cursor == 48 + metadataBytes, "Preparation metadata-size calculation differs from exact span emission.");
            Copy(source.MetadataEnd, originalPadding); Zeros(extraPadding, "DataAlignment");
            Require(cursor == dataOffset, "Prepared data origin differs from bounded calculation.");
            Copy(source.DataOffset, source.Raw.Length - source.DataOffset);
            // Grounded LE extended header: no source version/schema is invented or changed.
            PreparedSerializedFile.Put(output, 8, 22, 4, true); Buffer.BlockCopy(input, 16, output, 16, 4);
            PreparedSerializedFile.Put(output, 20, metadataBytes, 4, true); PreparedSerializedFile.Put(output, 24, outputBytes, 8, true);
            PreparedSerializedFile.Put(output, 32, dataOffset, 8, true);
            spans.Insert(0, Span("Header", input, 0, source.HeaderBytes, output, 0, 48));
            return output;

            void Copy(int start, int count)
            {
                if (count == 0) return;
                int at = cursor; Buffer.BlockCopy(input, start, output, cursor, count); cursor += count;
                spans.Add(Span("Copied", input, start, count, output, at, count));
            }
            void Zeros(int count, string operation)
            {
                if (count == 0) return;
                int at = cursor; cursor += count;
                spans.Add(new OriginalPreparationSpanRecord { Operation = operation, SourceOffset = -1, OutputOffset = at,
                    OutputBytes = count, OutputSha256 = OriginalDependencyPackageBuilder.Hash(output, at, count) });
            }
        }

        private static OriginalPreparationTypeRecord TypeReceipt(OriginalSerializedPreparationLayout source,
            OriginalSerializedPreparationLayout.TypeRow type, int at, int size, byte[] output, OriginalTypeTreeRecord supplied) =>
            new OriginalPreparationTypeRecord { TypeIndex = type.Index, ClassId = type.ClassId, IsStripped = type.IsStripped,
                ScriptTypeIndex = type.ScriptIndex, ScriptIdHex = type.ScriptId, TypeHashHex = type.TypeHash,
                SourceOffset = type.Start, SourceBytes = type.End - type.Start, OutputOffset = at, OutputBytes = size,
                OriginalPrefixSha256 = OriginalDependencyPackageBuilder.Hash(source.Raw, type.Start, type.PrefixEnd - type.Start),
                SourceSha256 = OriginalDependencyPackageBuilder.Hash(source.Raw, type.Start, type.End - type.Start),
                OutputSha256 = OriginalDependencyPackageBuilder.Hash(output, at, size), TreeInserted = supplied != null,
                SuppliedRecordSha256 = supplied == null ? null : Hash(supplied.Bytes), SuppliedRecordAssertion = supplied?.Provenance.Assertion };
        private static OriginalPreparationSpanRecord Span(string operation, byte[] source, int sourceAt, int sourceSize, byte[] output, int outputAt, int outputSize) =>
            new OriginalPreparationSpanRecord { Operation = operation, SourceOffset = sourceAt, SourceBytes = sourceSize,
                OutputOffset = outputAt, OutputBytes = outputSize, SourceSha256 = OriginalDependencyPackageBuilder.Hash(source, sourceAt, sourceSize),
                OutputSha256 = OriginalDependencyPackageBuilder.Hash(output, outputAt, outputSize) };
        private static void VerifySpans(byte[] input, byte[] output, List<OriginalPreparationSpanRecord> spans, CancellationToken token)
        {
            int cursor = 0;
            foreach (var span in spans)
            {
                token.ThrowIfCancellationRequested();
                Require(span.OutputOffset == cursor && span.OutputSha256 == OriginalDependencyPackageBuilder.Hash(output, span.OutputOffset, span.OutputBytes),
                    "Preparation spans do not cover the exact output in order."); cursor += span.OutputBytes;
                if (span.Operation == "Copied") Require(span.SourceBytes == span.OutputBytes &&
                    OriginalDependencyPackageBuilder.EqualSpan(input, span.SourceOffset, output, span.OutputOffset, span.SourceBytes), "Protected copied envelope/data span differs.");
            }
            Require(cursor == output.Length, "Preparation span receipt omitted output bytes.");
        }
        private static List<OriginalGapPreservationRecord> Gaps(OriginalSerializedPreparationLayout source, int outputDataOffset)
        {
            var result = new List<OriginalGapPreservationRecord>(); int cursor = source.DataOffset;
            foreach (var row in source.Objects.OrderBy(o => o.Offset))
            {
                int start = checked(source.DataOffset + (int)row.Offset);
                result.Add(new OriginalGapPreservationRecord { BeforeOffset = cursor, AfterOffset = outputDataOffset + cursor - source.DataOffset,
                    Bytes = start - cursor, Sha256 = OriginalDependencyPackageBuilder.Hash(source.Raw, cursor, start - cursor) }); cursor = checked(start + (int)row.Size);
            }
            result.Add(new OriginalGapPreservationRecord { BeforeOffset = cursor, AfterOffset = outputDataOffset + cursor - source.DataOffset,
                Bytes = source.Raw.Length - cursor, Sha256 = OriginalDependencyPackageBuilder.Hash(source.Raw, cursor, source.Raw.Length - cursor) }); return result;
        }
        private static void Provenance(OriginalMemberProvenance p, string label)
        {
            Require(p != null, label + " provenance is required."); Text(p.Assertion, label + " lineage assertion");
            Require(p.Sha256 != null && p.Sha256.Length == 64 && p.Sha256.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')),
                label + " provenance requires a complete SHA-256 hexadecimal hash.");
        }
        private static void Text(string value, string label)
        { Require(!string.IsNullOrWhiteSpace(value) && value.Length <= 4096 && !value.Any(char.IsControl), label + " is missing, oversized or contains control text."); WireCursor.Utf8.GetByteCount(value); }
        private static string Hash(byte[] data) => OriginalDependencyPackageBuilder.Hash(data);
        private static string Hex(byte[] data, int start, int size) => OriginalDependencyPackageBuilder.Hex(data, start, size);
        private static bool EqualHash(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static void Require(bool condition, string message) => PreparedSerializedFile.Require(condition, message);
    }
}
