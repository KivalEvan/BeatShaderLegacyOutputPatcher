using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using K4os.Compression.LZ4;
using AssetsTools.NET;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    // Unlike the writer's trusted-output verifier, this reader validates arbitrary caller directory/block counts
    // and aggregate decompression budgets before allocating member buffers or entering a library metadata reader.
    internal sealed class OriginalConversionArchiveReader
    {
        internal readonly string Generation, Engine;
        internal readonly uint Version, Flags;
        internal readonly int ExpandedBytes;
        internal readonly int[] MemberOffsets;
        private readonly Stream unpackedArchive;
        internal readonly List<OriginalUnityFsArchive.Member> Members = new List<OriginalUnityFsArchive.Member>();

        internal OriginalConversionArchiveReader(byte[] input, int maximumExpanded, int maximumMembers, CancellationToken token)
            : this(input, maximumExpanded, maximumMembers, token, null) { }

        internal static OriginalConversionArchiveReader FromPreparedInput(OriginalUnityFsArchive.PreparedInputs inputs,
            OriginalArchiveRole role, byte[] archive, int maximumExpanded, int maximumMembers, CancellationToken token,
            out string archiveHash)
        {
            var members = inputs.Consume(role, archive, maximumExpanded, maximumMembers, token, out var convention, out archiveHash);
            return new OriginalConversionArchiveReader(convention, members);
        }

        private OriginalConversionArchiveReader(OriginalArchiveConvention convention, List<OriginalUnityFsArchive.Member> members)
        {
            Version = convention.Version; Flags = convention.DataFlags;
            Generation = convention.GenerationVersion; Engine = convention.EngineVersion;
            MemberOffsets = new int[members.Count]; int offset = 0;
            for (int i = 0; i < members.Count; i++)
            { MemberOffsets[i] = offset; offset = checked(offset + members[i].Bytes.Length); }
            ExpandedBytes = offset;
            Members.AddRange(members);
        }

        internal static void VerifyMembers(byte[] input, int maximumExpanded, int maximumMembers,
            IReadOnlyList<OriginalUnityFsArchive.Member> expected, CancellationToken token)
        {
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            new OriginalConversionArchiveReader(input, maximumExpanded, maximumMembers, token, expected);
        }

        internal static void VerifySourceMembers(byte[] input, int maximumExpanded, int maximumMembers,
            OriginalConversionArchiveReader expected, CancellationToken token)
        {
            var actual = new OriginalConversionArchiveReader(input, maximumExpanded, maximumMembers, token, expected.Members);
            Require(actual.Version == expected.Version && actual.Flags == expected.Flags && actual.Generation == expected.Generation
                && actual.Engine == expected.Engine && actual.MemberOffsets.SequenceEqual(expected.MemberOffsets),
                "Owned consumer preparation archive convention or member ranges changed.");
        }

        internal static uint ComputeContentCrc32(byte[] input, int maximumExpanded, int maximumMembers, CancellationToken token)
        {
            var checksum = new BundleContentChecksum.Accumulator(token);
            new OriginalConversionArchiveReader(input, maximumExpanded, maximumMembers, token, null, checksum);
            return checksum.Value;
        }

        internal static OriginalConversionArchiveReader ReadWithContentCrc32(byte[] input, int maximumExpanded,
            int maximumMembers, uint expectedCrc32, CancellationToken token)
        {
            var checksum = new BundleContentChecksum.Accumulator(token);
            var archive = new OriginalConversionArchiveReader(input, maximumExpanded, maximumMembers, token, null, checksum,
                retainMembers: true);
            Require(checksum.Value == expectedCrc32, "Original archive content CRC-32 differs from the supplied checksum.");
            return archive;
        }

        // The ordinary loader already uses a lazy reader for LZ4 and needs no expanded copy.
        // For LZMA, keep the bytes that CRC verification must decode for the eager load.
        internal static Stream VerifyContentCrc32ForLoad(byte[] input, int maximumExpanded, int maximumMembers,
            uint expectedCrc32, CancellationToken token)
        {
            var checksum = new BundleContentChecksum.Accumulator(token);
            var archive = new OriginalConversionArchiveReader(input, maximumExpanded, maximumMembers, token, null, checksum,
                expectedLoadCrc32: expectedCrc32);
            return archive.unpackedArchive;
        }

        private OriginalConversionArchiveReader(byte[] input, int maximumExpanded, int maximumMembers, CancellationToken token,
            IReadOnlyList<OriginalUnityFsArchive.Member> expected, BundleContentChecksum.Accumulator checksum = null,
            bool retainMembers = false, uint? expectedLoadCrc32 = null)
        {
            bool checksumOnly = checksum != null && !retainMembers;
            using var measurement = ConversionMeasurements.BeginSpan(checksumOnly ? "checksum.archive-read"
                : expected == null ? "preparation.archive-read" : "preservation.archive-read");
            ConversionMeasurements.Add("parse.archive.attempts");
            ConversionMeasurements.Add("parse.archive.input-bytes", input?.LongLength ?? 0);
            if (expected != null) ConversionMeasurements.Add("verification.archive.complete-attempts");

            var h = new WireCursor(input, 0, input.Length, true);
            Require(h.String() == "UnityFS", "Only actual UnityFS consumer input is supported.");
            Version = h.U32(); Generation = h.String(); Engine = h.String();
            Require(h.I64() == input.Length, "Archive declared size differs from supplied bytes.");
            uint packedInfo = h.U32(), expandedInfo = h.U32(); Flags = h.U32();
            // An inline raw-LZMA directory can be decoded for a CRC without promising
            // to reproduce its storage convention in a rewritten original-pair archive.
            bool checksumInlineLzma = checksumOnly && Version >= 6 && Version <= 8 && Flags == 0x41;
            if (!checksumInlineLzma && !OriginalUnityFsArchive.SupportsConvention(Version, Flags))
                throw new NotSupportedException("Original-pair conversion supports UnityFS6-8 flags64/67/194/195 and UnityFS7-8 flags579 outer storage only; actual input header conventions are not changed.");
            if (Version >= 7) h.Align(16);
            Require(expandedInfo >= 24 && expandedInfo <= 32 * 1024 * 1024 && packedInfo > 0 && packedInfo <= input.Length - h.Position,
                "Invalid or oversized archive directory metadata.");
            bool infoAtEnd = (Flags & 0x80) != 0;
            int infoAt = infoAtEnd ? input.Length - (int)packedInfo : h.Position;
            int dataAt = infoAtEnd ? h.Position : checked(h.Position + (int)packedInfo);
            if ((Flags & 0x200) != 0) dataAt = checked((dataAt + 15) & ~15);
            int dataEnd = infoAtEnd ? infoAt : input.Length;
            Require(dataAt <= dataEnd, "Archive alignment exceeds the supplied data range.");
            token.ThrowIfCancellationRequested();
            uint directoryMode = Flags & 0x3f;
            // This raw stream starts with an empty history, so no valid back-reference
            // can need a window larger than the whole expanded directory.
            uint? directoryDictionary = directoryMode == 1
                ? Math.Min(ValidateLzma(input, infoAt, (int)packedInfo), expandedInfo) : (uint?)null;
            var info = new byte[(int)expandedInfo];
            if (directoryMode == 0)
            {
                Require(packedInfo == expandedInfo, "Uncompressed archive directory sizes differ.");
                Buffer.BlockCopy(input, infoAt, info, 0, info.Length);
            }
            else if (directoryDictionary.HasValue)
                DecodeLzma(input, infoAt, (int)packedInfo, info, 0, info.Length, token, directoryDictionary);
            else Require(LZ4Codec.Decode(input, infoAt, (int)packedInfo, info, 0, info.Length) == info.Length,
                "Archive directory decompression did not produce its exact declared bytes.");
            ConversionMeasurements.Add(directoryMode == 0 ? "copy.archive-directory.bytes" : "decompression.directory.decoded-bytes", info.LongLength);
            if (directoryMode != 0) ConversionMeasurements.Add("decompression.directory.operations");
            var c = new WireCursor(info, 0, info.Length, true); c.Skip(16);
            int blockCount = c.Count(1048576, 10, "archive block");
            var blocks = new List<Block>(blockCount); long expanded = 0, packed = 0;
            for (int i = 0; i < blockCount; i++)
            {
                token.ThrowIfCancellationRequested(); uint size = c.U32(), compressed = c.U32();
                int flags = (c.Byte() << 8) | c.Byte(); int mode = flags & 0x3f;
                Require(size > 0 && compressed > 0 && (flags & ~0x7f) == 0 && mode <= 3, "Unsupported/invalid archive data block encoding.");
                Require(mode != 0 || compressed == size, "Uncompressed block sizes differ.");
                expanded += size; packed += compressed;
                Require(expanded <= maximumExpanded && packed <= dataEnd - dataAt, "Archive exceeds expanded byte bounds or packed source ranges.");
                blocks.Add(new Block { Size = (int)size, Packed = (int)compressed, Mode = mode });
            }
            Require(packed == dataEnd - dataAt, "Unaccounted archive bytes between header, blocks and directory.");
            ExpandedBytes = checked((int)expanded);
            int count = c.Count(maximumMembers, 21, "directory member");
            Require(count != 0 || expanded == 0, "An empty archive cannot contain unassigned block data.");
            var dirs = new List<Directory>(count); var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested(); long offset = c.I64(), size = c.I64(); uint flags = c.U32(); string name = c.String();
                Require(names.Add(name) && offset >= 0 && size >= 0 && offset <= expanded && size <= expanded - offset,
                    "Duplicate directory name or invalid member range.");
                dirs.Add(new Directory { Offset = (int)offset, Size = (int)size, Flags = flags, Name = name });
            }
            Require(c.Position == c.End, "Unaccounted archive directory bytes.");
            MemberOffsets = dirs.Select(dir => dir.Offset).ToArray();
            var orderedDirs = dirs.OrderBy(d => d.Offset).ToArray();
            long end = 0;
            foreach (var dir in orderedDirs)
            { Require(dir.Offset >= end, "Original directory member ranges overlap."); end = dir.Offset + (long)dir.Size; }
            token.ThrowIfCancellationRequested();
            int packedAt = dataAt;
            foreach (var block in blocks)
            {
                if (block.Mode == 1) ValidateLzma(input, packedAt, block.Packed);
                packedAt += block.Packed;
            }
            if (expected != null)
            {
                VerifyData(input, dataAt, blocks, dirs, expected, token);
                return;
            }
            // Counts, compressed ranges and aggregate limits are proven before these allocations.
            // Decoded members are detached, as before; no second full expanded archive is retained.
            if (checksum == null || retainMembers)
            {
                foreach (var dir in dirs)
                {
                    token.ThrowIfCancellationRequested(); dir.Bytes = new byte[dir.Size];
                    Members.Add(new OriginalUnityFsArchive.Member(dir.Name, dir.Flags, dir.Bytes));
                    ConversionMeasurements.Add("allocation.archive-member.buffers");
                    ConversionMeasurements.Add("allocation.archive-member.bytes", dir.Size);
                }
            }
            var scratchBytes = blocks.Where(block => block.Mode >= 2).Select(block => block.Size).DefaultIfEmpty(0).Max();
            byte[] scratch = new byte[scratchBytes];
            // AssetsTools.NET eagerly unpacks archives whose first compressed block is LZMA.
            // Its header offsets use character counts, so retain its existing path for non-ASCII headers.
            bool retainUnpacked = expectedLoadCrc32.HasValue && blocks.FirstOrDefault(block => block.Mode != 0)?.Mode == 1
                && Generation.All(ch => ch <= 127) && Engine.All(ch => ch <= 127);
            using var unpacked = retainUnpacked
                ? new BundleScriptStripper.LimitedStream(h.Position + info.Length + 15L + ExpandedBytes) : null;
            using var writer = unpacked != null ? new AssetsFileWriter(unpacked) : null;
            if (writer != null) WriteUnpackedHeader(writer, info, blockCount);
            var output = new MemberOutput(orderedDirs, ExpandedBytes, checksum, unpacked);
            int sourceAt = dataAt;
            foreach (var block in blocks)
            {
                token.ThrowIfCancellationRequested();
                ConversionMeasurements.Add(block.Mode == 0 ? "copy.archive-block.operations" : "decompression.block.attempts");
                ConversionMeasurements.Add(block.Mode == 0 ? "copy.archive-block.bytes" : "decompression.block.attempted-expanded-bytes", block.Size);
                if (block.Mode == 0) output.Write(input, sourceAt, block.Size);
                else if (block.Mode == 1) DecodeLzma(input, sourceAt, block.Packed, output, block.Size, token);
                else
                {
                    Require(LZ4Codec.Decode(input, sourceAt, block.Packed, scratch, 0, block.Size) == block.Size,
                        "Archive data block decompression did not produce its exact declared bytes.");
                    output.Write(scratch, 0, block.Size);
                }
                sourceAt += block.Packed;
            }
            if (expectedLoadCrc32.HasValue)
            {
                Require(checksum.Value == expectedLoadCrc32.Value, "Source bundle CRC mismatch");
                unpackedArchive = unpacked?.OpenRead();
            }
        }

        private void WriteUnpackedHeader(AssetsFileWriter writer, byte[] info, int blockCount)
        {
            // Retain the original directory order and ranges. Only the block storage changes.
            Array.Clear(info, 0, 16);
            for (int i = 0; i < blockCount; i++)
            {
                int at = 20 + i * 10;
                Buffer.BlockCopy(info, at, info, at + 4, 4);
                info[at + 9] &= 0xc0;
            }
            var storage = new AssetBundleFSHeader
            {
                Flags = AssetBundleFSHeaderFlags.HasDirectoryInfo |
                    ((AssetBundleFSHeaderFlags)Flags & AssetBundleFSHeaderFlags.BlockInfoNeedPaddingAtStart),
                CompressedSize = (uint)info.Length,
                DecompressedSize = (uint)info.Length
            };
            var header = new AssetBundleHeader
            {
                Signature = "UnityFS",
                Version = Version,
                GenerationVersion = Generation,
                EngineVersion = Engine,
                FileStreamHeader = storage
            };
            long dataAt = header.GetFileDataOffset();
            storage.TotalFileSize = dataAt + ExpandedBytes;
            writer.BigEndian = true;
            header.Write(writer);
            if (Version >= 7) writer.Align16();
            writer.Write(info);
            if ((Flags & 0x200) != 0) writer.Align16();
            Require(writer.Position == dataAt, "Invalid uncompressed archive data offset.");
        }

        private sealed class MemberOutput : Stream
        {
            private readonly Directory[] members;
            private readonly int length;
            private readonly BundleContentChecksum.Accumulator checksum;
            private readonly Stream expandedArchive;
            private int position, next;
            internal MemberOutput(Directory[] members, int length, BundleContentChecksum.Accumulator checksum, Stream expandedArchive)
            { this.members = members; this.length = length; this.checksum = checksum; this.expandedArchive = expandedArchive; }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => length;
            public override long Position { get => position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count)
            {
                if (position > length - (long)count) throw new NotSupportedException("Memory stream is not expandable.");
                expandedArchive?.Write(buffer, offset, count);
                int end = position + count;
                while (position < end)
                {
                    while (next < members.Length && position >= members[next].Offset + members[next].Size) next++;
                    if (next == members.Length) { position = end; return; }
                    var member = members[next];
                    if (position < member.Offset)
                    {
                        int skip = Math.Min(end, member.Offset) - position; position += skip; offset += skip;
                        continue;
                    }
                    int size = Math.Min(end, member.Offset + member.Size) - position;
                    checksum?.Append(buffer, offset, size);
                    if (member.Bytes != null)
                    {
                        ConversionMeasurements.Add("copy.archive-member.operations");
                        ConversionMeasurements.Add("copy.archive-member.bytes", size);
                        Buffer.BlockCopy(buffer, offset, member.Bytes, position - member.Offset, size);
                    }
                    position += size; offset += size;
                }
            }
        }

        // Final artifacts need exact extraction proof, not another owned copy of every member.
        // Keep the same untrusted-header/range/codec validation, then compare one decoded block at a time.
        private static void VerifyData(byte[] input, int sourceAt, List<Block> blocks, List<Directory> dirs,
            IReadOnlyList<OriginalUnityFsArchive.Member> expected, CancellationToken token)
        {
            bool equal = dirs.Count == expected.Count;
            for (int i = 0; i < dirs.Count; i++)
                equal &= i < expected.Count && dirs[i].Name == expected[i].Name
                    && dirs[i].Flags == expected[i].Flags && dirs[i].Size == expected[i].Bytes.Length;
            byte[] data = new byte[blocks.Count == 0 ? 0 : blocks.Max(block => block.Size)];
            int expandedAt = 0;
            foreach (var block in blocks)
            {
                token.ThrowIfCancellationRequested();
                ConversionMeasurements.Add(block.Mode == 0 ? "copy.archive-block.operations" : "decompression.block.attempts");
                ConversionMeasurements.Add(block.Mode == 0 ? "copy.archive-block.bytes" : "decompression.block.attempted-expanded-bytes", block.Size);
                if (block.Mode == 0) Buffer.BlockCopy(input, sourceAt, data, 0, block.Size);
                else if (block.Mode == 1) DecodeLzma(input, sourceAt, block.Packed, data, 0, block.Size, token);
                else Require(LZ4Codec.Decode(input, sourceAt, block.Packed, data, 0, block.Size) == block.Size,
                    "Archive data block decompression did not produce its exact declared bytes.");
                for (int i = 0; i < dirs.Count; i++)
                {
                    var dir = dirs[i]; int start = Math.Max(expandedAt, dir.Offset);
                    int end = Math.Min(expandedAt + block.Size, dir.Offset + dir.Size);
                    if (start >= end || i >= expected.Count || dir.Size != expected[i].Bytes.Length) continue;
                    equal &= OriginalDependencyPackageBuilder.EqualSpan(expected[i].Bytes, start - dir.Offset,
                        data, start - expandedAt, end - start);
                }
                sourceAt += block.Packed; expandedAt += block.Size;
            }
            ShaderFields.RequirePreserved(equal, "Final artifact archive reparse differs from verified complete membership");
        }

        private sealed class Block { internal int Size, Packed, Mode; }
        private sealed class Directory { internal int Offset, Size; internal uint Flags; internal string Name; internal byte[] Bytes; }
        private static uint ValidateLzma(byte[] input, int at, int packed)
        {
            Require(packed >= 10 && input[at] < 225, "Truncated or invalid raw UnityFS LZMA properties.");
            uint dictionary = (uint)(input[at + 1] | input[at + 2] << 8 | input[at + 3] << 16 | input[at + 4] << 24);
            Require(dictionary <= 64 * 1024 * 1024, "LZMA dictionary exceeds the fixed 64 MiB codec memory bound.");
            int lc = input[at] % 9, lp = input[at] / 9 % 5;
            Require(lc + lp <= 8, "LZMA literal model exceeds this reader's bounded codec profile.");
            return dictionary;
        }
        private static void DecodeLzma(byte[] input, int at, int packed, byte[] output, int outputAt, int size, CancellationToken token,
            uint? dictionarySize = null)
        {
            using (var target = new MemoryStream(output, outputAt, size, true)) DecodeLzma(input, at, packed, target, size, token, dictionarySize);
        }
        private static void DecodeLzma(byte[] input, int at, int packed, Stream output, int size, CancellationToken token,
            uint? dictionarySize = null)
        {
            // The bundled 3.0.5 SevenZip API consumes five properties followed by a raw stream, not the .lzma size header.
            if (!dictionarySize.HasValue && NativeLzma.Available)
            {
                using var block = new MemoryStream(input, at, packed, false);
                if (NativeLzma.TryDecode(block, packed, output, size, token)) return;
            }
            var decoder = new SevenZip.Compression.LZMA.Decoder();
            var properties = PreparedSerializedFile.Slice(input, at, 5);
            if (dictionarySize.HasValue) PreparedSerializedFile.Put(properties, 1, dictionarySize.Value, 4, false);
            decoder.SetDecoderProperties(properties);
            long start = output.Position;
            try
            {
                using (var source = new LzmaInput(input, at + 5, packed - 5, token))
                {
                    decoder.Code(source, output, packed - 5, size, null);
                    Require(output.Position - start == size, "LZMA block did not produce its exact declared size.");
                }
            }
            // These two codec error types are internal in the pinned package; do not swallow arbitrary decoder failures.
            catch (Exception e) when (e.GetType().FullName == "SevenZip.DataErrorException" ||
                e.GetType().FullName == "SevenZip.InvalidParamException" || e is NotSupportedException)
            { throw new InvalidDataException("Invalid or overflowing raw UnityFS LZMA block.", e); }
        }
        private sealed class LzmaInput : MemoryStream
        {
            private readonly CancellationToken token;
            private int reads;
            internal LzmaInput(byte[] input, int at, int size, CancellationToken token) : base(input, at, size, false) { this.token = token; }
            public override int ReadByte()
            {
                if ((reads++ & 65535) == 0) token.ThrowIfCancellationRequested();
                int value = base.ReadByte(); if (value < 0) throw new EndOfStreamException("Truncated LZMA block."); return value;
            }
        }
        private static void Require(bool value, string message) => PreparedSerializedFile.Require(value, message);
    }
}
