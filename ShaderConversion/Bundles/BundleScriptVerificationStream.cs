using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using K4os.Compression.LZ4;

namespace ShaderConversion
{
    // Owned output uses this reader directly. Inputs first require the strict structural
    // profile below; every other convention retains the pinned source reader.
    // Fixed reusable blocks avoid per-block MemoryStream/decoder arrays.
    internal sealed class BundleScriptVerificationStream : Stream
    {
        private const int BlockBytes = 128 * 1024;
        private const int CanonicalArchiveFlags = 67;
        private const int FastCompressedBlockFlags = 2;
        private const int CanonicalCompressedBlockFlags = 3;
        private const uint SerializedFileMemberFlag = 4u;
        private byte[] source, decoded = new byte[BlockBytes];
        private readonly int[] offsets, packedSizes, expandedSizes;
        private readonly bool[] compressed;
        private readonly long length;
        private readonly CancellationToken token;
        private long position;
        private int cachedBlock = -1;
        private bool disposed;

        // The pinned parser already decoded the header/directory. This selects only independent
        // 128KiB raw/LZ4 blocks with exact physical coverage and bounded disjoint members. It does
        // not replace member/schema checks or catch malformed data/cancellation as a fallback.
        internal static BundleScriptVerificationStream TryForCanonicalSource(byte[] source, AssetBundleFile bundle,
            long maximumExpandedBytes, CancellationToken token, bool ownedOutput = false)
            => TryForSource(source, bundle, maximumExpandedBytes, token, allowFastBlocks: false, ownedOutput: ownedOutput);

        internal static BundleScriptVerificationStream TryForCatalogSource(byte[] source, AssetBundleFile bundle,
            long maximumExpandedBytes, CancellationToken token)
            => TryForSource(source, bundle, maximumExpandedBytes, token, allowFastBlocks: true);

        // The converter preserves the wrapper version. Only its own repacked v8 output
        // qualifies here, under the same block and directory checks as v6 and v7.
        private static bool SupportsVersion(uint version, bool ownedOutput)
            => version == 6 || version == 7 || (ownedOutput && version == 8);

        private static BundleScriptVerificationStream TryForSource(byte[] source, AssetBundleFile bundle,
            long maximumExpandedBytes, CancellationToken token, bool allowFastBlocks, bool ownedOutput = false)
        {
            token.ThrowIfCancellationRequested(); var header = bundle.Header;
            if (header.Signature != "UnityFS" || !SupportsVersion(header.Version, ownedOutput)
                || (uint)header.FileStreamHeader.Flags != CanonicalArchiveFlags) return null;
            Require(header.FileStreamHeader.TotalFileSize == source.LongLength, "Invalid owned verification archive convention.");
            long at = header.GetFileDataOffset(), expanded = 0;
            Require(at >= 0 && at <= source.LongLength, "Invalid owned verification data offset.");
            var blocks = bundle.BlockAndDirInfo.BlockInfos;
            Require(blocks != null, "Invalid owned verification block count.");
            bool qualified = true;
            for (int i = 0; i < blocks.Length; i++)
            {
                token.ThrowIfCancellationRequested(); var block = blocks[i];
                Require(block != null && block.CompressedSize <= source.LongLength - at, "Truncated owned verification block range.");
                at += block.CompressedSize; expanded += block.DecompressedSize;
                Require(expanded <= maximumExpandedBytes, "Owned verification data exceeds the expanded byte limit.");
                if (!SupportsBlock(block, i == blocks.Length - 1, allowFastBlocks)) qualified = false;
                if (block.Flags == 0)
                    Require(block.CompressedSize == block.DecompressedSize, "Invalid owned verification block layout.");
                if (block.DecompressedSize > 0)
                    Require(block.CompressedSize > 0, "Invalid owned verification block layout.");
            }
            Require(at == source.LongLength, "Unaccounted owned verification data bytes.");
            long end = 0; var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in bundle.BlockAndDirInfo.DirectoryInfos.OrderBy(m => m.Offset))
            {
                token.ThrowIfCancellationRequested();
                Require(member.Offset >= 0 && member.DecompressedSize >= 0 && member.Offset <= expanded
                    && member.DecompressedSize <= expanded - member.Offset,
                    "Bundle member '" + member.Name + "': Member range lies outside bundle data.");
                Require(names.Add(member.Name), "Duplicate archive member identity.");
                if ((member.Flags & ~SerializedFileMemberFlag) != 0 || (member.DecompressedSize > 0 && member.Offset < end)) qualified = false;
                if (member.DecompressedSize > 0) end = Math.Max(end, member.Offset + member.DecompressedSize);
            }
            // Aliased or noncanonical member/block conventions keep their original source path.
            return qualified ? new BundleScriptVerificationStream(source, bundle, maximumExpandedBytes, token, allowFastBlocks, ownedOutput) : null;
        }

        internal BundleScriptVerificationStream(byte[] source, AssetBundleFile bundle, long maximumExpandedBytes, CancellationToken token)
            : this(source, bundle, maximumExpandedBytes, token, allowFastBlocks: false) { }

        private BundleScriptVerificationStream(byte[] source, AssetBundleFile bundle, long maximumExpandedBytes,
            CancellationToken token, bool allowFastBlocks, bool ownedOutput = false)
        {
            this.source = source; this.token = token;
            var header = bundle.Header;
            Require(header.Signature == "UnityFS" && SupportsVersion(header.Version, ownedOutput)
                && (uint)header.FileStreamHeader.Flags == CanonicalArchiveFlags && header.FileStreamHeader.TotalFileSize == source.LongLength,
                "Invalid owned verification archive convention.");
            long at = header.GetFileDataOffset();
            Require(at >= 0 && at <= source.LongLength, "Invalid owned verification data offset.");
            var blocks = bundle.BlockAndDirInfo.BlockInfos;
            Require(blocks != null && blocks.LongLength <= maximumExpandedBytes / BlockBytes + 1,
                "Invalid owned verification block count.");
            offsets = new int[blocks.Length]; packedSizes = new int[blocks.Length];
            expandedSizes = new int[blocks.Length]; compressed = new bool[blocks.Length];
            long expanded = 0;
            for (int i = 0; i < blocks.Length; i++)
            {
                token.ThrowIfCancellationRequested(); var block = blocks[i];
                Require(block != null && SupportsBlock(block, i == blocks.Length - 1, allowFastBlocks)
                    && block.CompressedSize > 0
                    && (block.Flags != 0 || block.CompressedSize == block.DecompressedSize),
                    "Invalid owned verification block layout.");
                Require(block.CompressedSize <= source.LongLength - at, "Truncated owned verification block range.");
                offsets[i] = checked((int)at); packedSizes[i] = (int)block.CompressedSize;
                expandedSizes[i] = (int)block.DecompressedSize; compressed[i] = block.Flags != 0;
                at += block.CompressedSize; expanded += block.DecompressedSize;
                Require(expanded <= maximumExpandedBytes, "Owned verification data exceeds the expanded byte limit.");
            }
            Require(at == source.LongLength, "Unaccounted owned verification data bytes.");
            length = expanded;
        }

        private static bool SupportsBlock(AssetBundleBlockInfo block, bool last, bool allowFastBlocks)
        {
            if (block.DecompressedSize == 0 || block.DecompressedSize > BlockBytes
                || !last && block.DecompressedSize != BlockBytes) return false;
            if (block.Flags == 0 || block.Flags == CanonicalCompressedBlockFlags)
                return block.CompressedSize <= block.DecompressedSize;
            // Private catalog inputs can use independent FAST blocks even when packed bytes expand slightly.
            return allowFastBlocks && block.Flags == FastCompressedBlockFlags
                && block.CompressedSize <= LZ4Codec.MaximumOutputSize((int)block.DecompressedSize);
        }

        public override bool CanRead => !disposed;
        public override bool CanSeek => !disposed;
        public override bool CanWrite => false;
        public override long Length { get { Open(); return length; } }
        public override long Position
        {
            get { Open(); return position; }
            set { Open(); if (value < 0 || value > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(value)); position = value; }
        }
        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidDataException(message); }
        private void Open() { if (disposed) throw new ObjectDisposedException(nameof(BundleScriptVerificationStream)); }
        private void LoadBlock(int index)
        {
            token.ThrowIfCancellationRequested(); if (cachedBlock == index) return;
            if (compressed[index])
                Require(LZ4Codec.Decode(source, offsets[index], packedSizes[index], decoded, 0, expandedSizes[index]) == expandedSizes[index],
                    "Owned verification block did not decode to its exact declared length.");
            else Buffer.BlockCopy(source, offsets[index], decoded, 0, expandedSizes[index]);
            cachedBlock = index;
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Open();
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
            int total = 0;
            while (total < count && position < length)
            {
                int index = (int)(position / BlockBytes), at = (int)(position % BlockBytes);
                LoadBlock(index); int size = Math.Min(count - total, expandedSizes[index] - at);
                Buffer.BlockCopy(decoded, at, buffer, offset + total, size); position += size; total += size;
            }
            return total;
        }
        public override int ReadByte()
        {
            Open(); if (position >= length) return -1;
            int index = (int)(position / BlockBytes), at = (int)(position % BlockBytes);
            LoadBlock(index); position++; return decoded[at];
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            Open(); long next;
            switch (origin)
            {
                case SeekOrigin.Begin: next = offset; break;
                case SeekOrigin.Current: next = checked(position + offset); break;
                case SeekOrigin.End: next = checked(length + offset); break;
                default: throw new ArgumentException("Invalid seek origin.", nameof(origin));
            }
            if (next < 0) throw new IOException("Cannot seek before the beginning of the stream.");
            Position = next; return position;
        }
        public override void Flush() { Open(); }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        { disposed = true; source = null; decoded = null; base.Dispose(disposing); }
    }
}
