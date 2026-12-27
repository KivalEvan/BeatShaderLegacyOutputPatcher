using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using K4os.Compression.LZ4;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    // Bounded original container writer. Serialized metadata and payloads never enter a serializer here.
    internal static class OriginalUnityFsArchive
    {
        internal sealed class Member
        {
            internal readonly string Name;
            internal readonly uint Flags;
            internal readonly byte[] Bytes;
            internal readonly string FinalizedSha256;
            internal Member(string name, uint flags, byte[] bytes) : this(name, flags, bytes, null) { }
            // Packaging supplies this digest only after its exact private output receives a preservation receipt.
            internal Member(string name, uint flags, byte[] bytes, string finalizedSha256)
            { Name = name; Flags = flags; Bytes = bytes; FinalizedSha256 = finalizedSha256; }
        }
        private sealed class Block
        {
            internal int Expanded, Packed;
            internal int Mode => Packed < Expanded ? 2 : 0;
        }

        // A receipt owns its exact verified buffer until a single transfer. No caller can
        // mutate that buffer and then reuse its verification. Public/untrusted bytes still
        // go through the complete archive reader; this is only the writer's private output.
        internal sealed class VerifiedOutput : IDisposable
        {
            private byte[] bytes;
            private readonly (string Name, uint Flags, int Length)[] membership;
            private readonly long expandedBytes;
            internal const int VerifierVersion = 1;
            internal OriginalArchiveConvention Convention { get; }
            internal int Length { get; }

            private VerifiedOutput(byte[] bytes, OriginalArchiveConvention convention, List<Member> members)
            {
                this.bytes = bytes; Convention = convention; Length = bytes.Length;
                membership = members.Select(m => (m.Name, m.Flags, m.Bytes.Length)).ToArray();
                expandedBytes = membership.Sum(m => (long)m.Length);
            }

            internal static VerifiedOutput Write(OriginalArchiveConvention convention, List<Member> members,
                int maximumBytes, CancellationToken token)
                => new VerifiedOutput(OriginalUnityFsArchive.Write(convention, members, maximumBytes, token), convention, members);

            internal byte[] Consume(int maximumExpanded, int maximumMembers, CancellationToken token)
            {
                if (bytes == null) throw new InvalidOperationException("Verified archive output has already been transferred or disposed.");
                token.ThrowIfCancellationRequested();
                // Complete verification used the exact expanded size/member count. Only
                // the consuming graph's possibly tighter limits remain to be checked.
                Require(expandedBytes <= maximumExpanded, "Archive exceeds expanded byte bounds or packed source ranges.");
                Require(membership.Length <= maximumMembers, "Invalid or oversized directory member count.");
                ConversionMeasurements.Add("verification.archive.receipts-consumed");
                byte[] output = bytes; bytes = null;
                return output;
            }

            public void Dispose() => bytes = null;
        }

        internal static VerifiedOutput WriteVerified(OriginalArchiveConvention convention, List<Member> members,
            int maximumBytes, CancellationToken token) => VerifiedOutput.Write(convention, members, maximumBytes, token);

        // Graph preparation owns the finalized bound members already. Keep those private
        // owners across writing instead of extracting another member set from their archive.
        // The pair is scoped outside preparation so partial writes/construction failures retire it.
        internal sealed class PreparedInputs : IDisposable
        {
            private sealed class Input
            {
                internal byte[] Archive;
                internal List<Member> Members;
                internal OriginalArchiveConvention Convention;
                internal string ArchiveHash;
                internal (string Name, uint Flags, int Length, string Hash)[] Identity;
            }

            private Input shared, consumer;
            private bool disposed, sharedWritten, consumerWritten;

            internal byte[] Write(OriginalArchiveRole role, OriginalArchiveConvention convention, List<Member> members,
                int maximumBytes, CancellationToken token)
                => Write(role, convention, members, maximumBytes, token, out _);

            internal byte[] Write(OriginalArchiveRole role, OriginalArchiveConvention convention, List<Member> members,
                int maximumBytes, CancellationToken token, out string archiveHash)
            {
                Open();
                Require(role == OriginalArchiveRole.SharedOriginal || role == OriginalArchiveRole.Consumer,
                    "Unknown prepared archive role.");
                Require(!(role == OriginalArchiveRole.SharedOriginal ? sharedWritten : consumerWritten),
                    "Prepared archive role has already been written.");
                byte[] archive = OriginalUnityFsArchive.Write(convention, members, maximumBytes, token);
                var input = new Input { Archive = archive, Members = new List<Member>(members), Convention = convention,
                    ArchiveHash = OriginalDependencyPackageBuilder.Hash(archive),
                    Identity = members.Select(m => (m.Name, m.Flags, m.Bytes.Length,
                        m.FinalizedSha256 ?? OriginalDependencyPackageBuilder.Hash(m.Bytes))).ToArray() };
                if (role == OriginalArchiveRole.SharedOriginal) { shared = input; sharedWritten = true; }
                else { consumer = input; consumerWritten = true; }
                archiveHash = input.ArchiveHash;
                return archive;
            }

            internal List<Member> Consume(OriginalArchiveRole role, byte[] archive, int maximumExpanded, int maximumMembers,
                CancellationToken token, out OriginalArchiveConvention convention, out string archiveHash)
            {
                Open();
                var input = role == OriginalArchiveRole.SharedOriginal ? shared
                    : role == OriginalArchiveRole.Consumer ? consumer : null;
                if (input == null) throw new InvalidOperationException("Prepared archive input has already been transferred or is unavailable.");
                token.ThrowIfCancellationRequested();
                Require(ReferenceEquals(archive, input.Archive)
                    && OriginalConversionInput.SameHash(OriginalDependencyPackageBuilder.Hash(archive), input.ArchiveHash),
                    "Prepared archive bytes changed before ownership transfer.");
                long expanded = input.Identity.Sum(m => (long)m.Length);
                Require(expanded <= maximumExpanded, "Archive exceeds expanded byte bounds or packed source ranges.");
                Require(input.Identity.Length <= maximumMembers, "Invalid or oversized directory member count.");
                Require(input.Members.Count == input.Identity.Length, "Prepared archive membership changed before ownership transfer.");
                for (int i = 0; i < input.Identity.Length; i++)
                {
                    token.ThrowIfCancellationRequested(); var expected = input.Identity[i]; var member = input.Members[i];
                    Require(member.Name == expected.Name && member.Flags == expected.Flags && member.Bytes.Length == expected.Length
                        && OriginalConversionInput.SameHash(OriginalDependencyPackageBuilder.Hash(member.Bytes), expected.Hash),
                        "Prepared archive member bytes or identity changed before ownership transfer.");
                }
                convention = input.Convention; archiveHash = input.ArchiveHash;
                var output = input.Members;
                if (role == OriginalArchiveRole.SharedOriginal) shared = null;
                else consumer = null;
                input.Archive = null; input.Members = null; input.Identity = null; input.Convention = null;
                ConversionMeasurements.Add("preparation.bound-archive.receipts-consumed");
                ConversionMeasurements.Add("preparation.bound-archive.reused-members", output.Count);
                ConversionMeasurements.Add("preparation.bound-archive.reused-member-bytes", expanded);
                return output;
            }

            private void Open()
            { if (disposed) throw new ObjectDisposedException(nameof(PreparedInputs)); }

            public void Dispose()
            {
                disposed = true;
                Clear(shared); Clear(consumer);
                shared = null; consumer = null;
            }

            private static void Clear(Input input)
            {
                if (input == null) return;
                input.Archive = null; input.Members = null; input.Identity = null; input.Convention = null;
            }
        }

        internal static bool SupportsConvention(uint version, uint flags)
            => version >= 6 && version <= 8 &&
               (flags == 64 || flags == 67 || flags == 194 || flags == 195 || version >= 7 && flags == 579);

        internal static byte[] Write(OriginalArchiveConvention convention, List<Member> members, int maximumBytes, CancellationToken token)
        {
            using var measurement = ConversionMeasurements.BeginSpan("packaging.graph-archive-write");
            ConversionMeasurements.Add("serialization.archive.attempts");

            if (convention == null) throw new ArgumentNullException(nameof(convention));
            if (!SupportsConvention(convention.Version, convention.DataFlags))
                throw new NotSupportedException("The archive writer supports UnityFS6-8 flags64/67/194/195 and UnityFS7-8 flags579 conventions only.");
            int infoMode = (int)(convention.DataFlags & 0x3f);
            Require(maximumBytes > 0, "No remaining output-archive byte budget.");
            Require(members.Count == 0 || members.Sum(m => (long)m.Bytes.Length) > 0,
                "Archives with members must contain nonempty member data.");
            byte[] compressed = new byte[LZ4Codec.MaximumOutputSize(128 * 1024)];
            byte[] blockInput = new byte[128 * 1024];
            var blocks = new List<Block>();
            // Measure the same independent blocks first, retaining no packed payload.
            // The final archive owns one exact buffer instead of growing storage plus a copy.
            using (var header = new BoundedMemoryStream(maximumBytes))
            {
                String(header, "UnityFS"); Number(header, convention.Version, 4);
                String(header, convention.GenerationVersion); String(header, convention.EngineVersion);
                int sizesAt = (int)header.Position;
                Number(header, 0, 8); Number(header, 0, 4); Number(header, 0, 4); Number(header, convention.DataFlags, 4);
                if (convention.Version >= 7)
                    while ((header.Position & 15) != 0) header.WriteByte(0);
                int dataStart = (int)header.Position;
                long logicalBytes = dataStart;
                VisitBlocks((size) =>
                {
                    int packed = infoMode == 0 ? size : Encode(size);
                    Reserve(packed); blocks.Add(new Block { Expanded = size, Packed = packed });
                });
                token.ThrowIfCancellationRequested();
                int dataBytes = checked((int)(logicalBytes - dataStart));
                byte[] info;
                using (var directory = new BoundedMemoryStream(32 * 1024 * 1024))
                {
                    directory.Write(new byte[16], 0, 16); Number(directory, blocks.Count, 4);
                    foreach (var b in blocks) { Number(directory, b.Expanded, 4); Number(directory, b.Packed, 4); Number(directory, b.Mode, 2); }
                    Number(directory, members.Count, 4); long offset = 0;
                    foreach (var member in members)
                    {
                        Number(directory, offset, 8); Number(directory, member.Bytes.Length, 8); Number(directory, member.Flags, 4);
                        String(directory, member.Name); offset = checked(offset + member.Bytes.Length);
                    }
                    info = directory.ToArray();
                }
                // Retain the existing directory compression allowance before encoding.
                int infoMaximum = infoMode == 0 ? info.Length : LZ4Codec.MaximumOutputSize(info.Length);
                Require(infoMaximum <= maximumBytes - logicalBytes, "Archive directory compression allowance exceeds remaining output budget.");
                byte[] encodedInfo = infoMode == 0 ? info : new byte[infoMaximum];
                int infoSize = infoMode == 0 ? info.Length : LZ4Codec.Encode(info, 0, info.Length, encodedInfo, 0, encodedInfo.Length,
                    infoMode == 3 ? LZ4Level.L09_HC : LZ4Level.L00_FAST);
                Require(infoSize > 0, "LZ4 failed to encode the archive directory."); Reserve(infoSize);
                int padding = (convention.DataFlags & 0x200) == 0 ? 0 : (16 - ((dataStart + infoSize) & 15)) & 15;
                Reserve(padding);
                int sizeTotal = checked((int)logicalBytes);
                header.Position = sizesAt;
                Number(header, sizeTotal, 8); Number(header, infoSize, 4); Number(header, info.Length, 4);
                token.ThrowIfCancellationRequested();
                byte[] packedOutput = new byte[sizeTotal];
                byte[] headerBytes = header.ToArray();
                Buffer.BlockCopy(headerBytes, 0, packedOutput, 0, headerBytes.Length);
                bool directoryAtEnd = (convention.DataFlags & 0x80) != 0;
                int infoAt = directoryAtEnd ? checked(dataStart + dataBytes) : dataStart;
                int payloadAt = directoryAtEnd ? dataStart : checked(dataStart + infoSize + padding);
                Buffer.BlockCopy(encodedInfo, 0, packedOutput, infoAt, infoSize);
                int blockIndex = 0, outputAt = payloadAt;
                VisitBlocks((size) =>
                {
                    Require(blockIndex < blocks.Count, "Archive block layout changed between encoding passes.");
                    var planned = blocks[blockIndex++];
                    int packed = infoMode == 0 ? size : Encode(size);
                    Require(planned.Expanded == size && planned.Packed == packed,
                        "Archive block encoding changed between passes.");
                    Buffer.BlockCopy(planned.Mode == 0 ? blockInput : compressed, 0, packedOutput, outputAt, packed);
                    outputAt = checked(outputAt + packed);
                });
                Require(blockIndex == blocks.Count && outputAt == checked(payloadAt + dataBytes),
                    "Archive payload length changed between encoding passes.");
                token.ThrowIfCancellationRequested(); Verify(packedOutput, convention, members, token);
                return packedOutput;

                void Reserve(int count)
                {
                    Require(count >= 0 && logicalBytes <= maximumBytes - (long)count, "Archive output exceeds configured byte limit.");
                    logicalBytes = checked(logicalBytes + count);
                }
            }

            int Encode(int size)
            {
                int packed = LZ4Codec.Encode(blockInput, 0, size, compressed, 0, compressed.Length, LZ4Level.L00_FAST);
                Require(packed > 0, "LZ4 failed to encode a bounded archive block.");
                // Unity treats equal-size payload blocks as raw. Keep the directory in sync.
                return Math.Min(packed, size);
            }

            void VisitBlocks(Action<int> emit)
            {
                int buffered = 0;
                foreach (var member in members)
                    for (int at = 0; at < member.Bytes.Length;)
                    {
                        token.ThrowIfCancellationRequested(); int size = Math.Min(blockInput.Length - buffered, member.Bytes.Length - at);
                        Buffer.BlockCopy(member.Bytes, at, blockInput, buffered, size); buffered += size; at += size;
                        if (buffered == blockInput.Length) { emit(buffered); buffered = 0; }
                    }
                if (buffered != 0) emit(buffered);
            }
        }

        private static void Verify(byte[] bytes, OriginalArchiveConvention convention, List<Member> members, CancellationToken token)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preservation.writer-output-verification");

            var bundle = new AssetBundleFile();
            try
            {
                bundle.Read(new AssetsFileReader(new MemoryStream(bytes, false)));
                Require(bundle.Header.Signature == "UnityFS" && bundle.Header.Version == convention.Version &&
                    bundle.Header.GenerationVersion == convention.GenerationVersion && bundle.Header.EngineVersion == convention.EngineVersion &&
                    (uint)bundle.Header.FileStreamHeader.Flags == convention.DataFlags && bundle.Header.FileStreamHeader.TotalFileSize == bytes.Length,
                    "Emitted archive header differs from explicit original convention.");
                long expandedSize = members.Sum(m => (long)m.Bytes.Length);
                Require(bundle.BlockAndDirInfo.BlockInfos.Sum(b => (long)b.DecompressedSize) == expandedSize,
                    "Archive block expanded length differs from supplied membership.");
                Require(expandedSize <= int.MaxValue - 32 * 1024 * 1024, "Archive expanded verification exceeds supported in-memory size.");
                // Preserve the pinned header/directory interpretation. Compare complete member bytes
                // with bounded block scratch rather than its allocating per-read extraction path.
                Require(!bundle.DataIsCompressed, "Emitted archive unexpectedly requires whole-archive decompression.");
                var dirs = bundle.BlockAndDirInfo.DirectoryInfos;
                Require(dirs.Count == members.Count, "Archive extraction changed membership.");
                for (int i = 0; i < members.Count; i++)
                {
                    token.ThrowIfCancellationRequested(); var expected = members[i]; var dir = dirs[i];
                    Require(dir.Name == expected.Name && dir.Flags == expected.Flags, "Archive extraction changed member name/flags/order.");
                    bundle.GetFileRange(i, out long offset, out long length);
                    Require(length == expected.Bytes.Length, "Archive extraction changed member length.");
                    bundle.DataReader.Position = offset;

                }
                try { OriginalConversionArchiveReader.VerifyMembers(bytes, checked((int)expandedSize), members.Count, members, token); }
                catch (ShaderValidationException error) when (error.Failure == ShaderValidationFailure.Preservation)
                { throw new InvalidDataException("Reopened archive failed exact member extraction.", error); }

            }
            finally
            {
                // The pinned Close() dereferences readers even after an unsuccessful Read().
                bundle.DataReader?.Dispose(); bundle.Reader?.Dispose();
            }
        }

        private static void Number(Stream stream, long value, int width)
        { byte[] data = new byte[width]; PreparedSerializedFile.Put(data, 0, value, width, true); stream.Write(data, 0, width); }
        private static void String(Stream stream, string value)
        { byte[] data = WireCursor.Utf8.GetBytes(value); stream.Write(data, 0, data.Length); stream.WriteByte(0); }
        private static void Require(bool condition, string message) => PreparedSerializedFile.Require(condition, message);

        private sealed class BoundedMemoryStream : MemoryStream
        {
            private readonly int maximum;
            internal BoundedMemoryStream(int maximum) { this.maximum = maximum; }
            private void Reserve(int count)
            {
                Require(count >= 0 && Position <= maximum - (long)count, "Archive output exceeds configured byte limit.");
                int required = checked((int)Position + count);
                if (required > Capacity) Capacity = (int)Math.Min(maximum, Math.Max((long)required, Math.Max(256L, Capacity * 2L)));
            }
            public override void Write(byte[] buffer, int offset, int count) { Reserve(count); base.Write(buffer, offset, count); }
            public override void WriteByte(byte value) { Reserve(1); base.WriteByte(value); }
            public override void SetLength(long value)
            {
                Require(value >= 0 && value <= maximum, "Archive output length exceeds configured limit.");
                if (value > Capacity) Capacity = (int)value;
                base.SetLength(value);
            }
        }
    }
}
