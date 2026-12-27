using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using K4os.Compression.LZ4;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Private projection delivery only. Retains the verified header convention and exact member paths/flags/order.
    internal static class OriginalPreviewArchiveWriter
    {
        private const int BlockBytes = 128 * 1024;

        internal static byte[] Write(byte[] original, List<OriginalContentArchive.Member> members,
            int maximumBytes, int maximumExpanded, int maximumMembers)
            => Write(original, members, maximumBytes, maximumExpanded, maximumMembers, false);

        internal static byte[] Write(byte[] original, List<OriginalContentArchive.Member> members,
            int maximumBytes, int maximumExpanded, int maximumMembers, bool optionalResourceBudget)
        {
            OriginalContentArchive.Require(maximumBytes > 0, "Projection output has no remaining byte budget.");
            long expandedBytes = members.Sum(member => (long)member.Bytes.Length);
            Budget(expandedBytes <= maximumExpanded,
                "Shared projection exceeds the remaining archive/expanded pair budget.", optionalResourceBudget);
            int versionAt = EndString(original, 0), prefix = versionAt + 4;
            prefix = EndString(original, prefix); prefix = EndString(original, prefix);
            OriginalContentArchive.Require(prefix <= original.Length - 20, "Truncated projection archive header.");
            uint flags = (uint)((original[prefix + 16] << 24) | (original[prefix + 17] << 16) | (original[prefix + 18] << 8) | original[prefix + 19]);
            uint version = (uint)((original[versionAt] << 24) | (original[versionAt + 1] << 16) | (original[versionAt + 2] << 8) | original[versionAt + 3]);
            OriginalContentArchive.Require(OriginalContentArchive.SupportsConvention(version, flags),
                "Unsupported projection archive convention.");
            int infoMode = (int)(flags & 0x3f);
            bool directoryAtEnd = (flags & 0x80) != 0;
            var blocks = new List<(int expanded, int packed)>();
            byte[] result;
            try
            {
                using var output = new BundleScriptStripper.LimitedStream(maximumBytes, "Projection archive", reuseChunks: true);
                output.Write(original, 0, prefix); Number(output, 0, 8); Number(output, 0, 4); Number(output, 0, 4); Number(output, flags, 4);
                if (version >= 7)
                    while ((output.Position & 15) != 0) output.WriteByte(0);
                int dataStart = checked((int)output.Position);
                WritePayload(output, members, blocks, expandedBytes, infoMode != 0);
                byte[] info;
                using (var directory = new OriginalPreviewBoundedStream(32 * 1024 * 1024, optionalResourceBudget))
                {
                    directory.Write(new byte[16], 0, 16); Number(directory, blocks.Count, 4);
                    foreach (var block in blocks) { Number(directory, block.expanded, 4); Number(directory, block.packed, 4); Number(directory, block.packed < block.expanded ? 2 : 0, 2); }
                    Number(directory, members.Count, 4); long offset = 0;
                    foreach (var member in members)
                    {
                        Number(directory, offset, 8); Number(directory, member.Bytes.Length, 8); Number(directory, member.Flags, 4);
                        var name = System.Text.Encoding.UTF8.GetBytes(member.Name); directory.Write(name, 0, name.Length); directory.WriteByte(0);
                        offset += member.Bytes.Length;
                    }
                    info = directory.ToArray();
                }
                var encodedInfo = infoMode == 0 ? info : new byte[LZ4Codec.MaximumOutputSize(info.Length)];
                int infoSize = infoMode == 0 ? info.Length : LZ4Codec.Encode(info, 0, info.Length, encodedInfo, 0, encodedInfo.Length,
                    infoMode == 3 ? LZ4Level.L09_HC : LZ4Level.L00_FAST);
                OriginalContentArchive.Require(infoSize > 0, "Cannot encode projected archive directory.");
                int padding = (flags & 0x200) == 0 ? 0 : (16 - ((dataStart + infoSize) & 15)) & 15;
                long payloadEnd = output.Length, total = payloadEnd + infoSize + padding;
                Budget(total <= maximumBytes, "Projection output exceeds its byte budget.", optionalResourceBudget);
                output.Position = prefix;
                Number(output, total, 8); Number(output, infoSize, 4); Number(output, info.Length, 4);
                if (directoryAtEnd)
                {
                    output.Position = payloadEnd;
                    output.Write(encodedInfo, 0, infoSize);
                    for (int i = 0; i < padding; i++) output.WriteByte(0);
                    result = output.ToArray();
                }
                else
                {
                    result = new byte[checked((int)total)];
                    output.CopyRange(0, result, 0, dataStart);
                    Buffer.BlockCopy(encodedInfo, 0, result, dataStart, infoSize);
                    output.CopyRange(dataStart, result, dataStart + infoSize + padding, checked((int)payloadEnd - dataStart));
                }
            }
            catch (ConversionOutputLimitException)
            {
                if (optionalResourceBudget) throw new NotSupportedException("Projection output exceeds its byte budget.");
                throw new InvalidDataException("Projection output exceeds its byte budget.");
            }
            OriginalContentArchive.VerifyMembers(result, maximumExpanded, maximumMembers, members);
            return result;
        }

        private static void WritePayload(Stream output, IReadOnlyList<OriginalContentArchive.Member> members,
            List<(int expanded, int packed)> blocks, long expandedBytes, bool compress)
        {
            const int parallelThreshold = 4 * 1024 * 1024;
            int workers = compress && expandedBytes >= parallelThreshold
                ? Math.Min(Environment.ProcessorCount, 4) : 1;
            var batch = new PayloadBlock[workers == 1 ? 1 : workers * 4];
            int packedCapacity = compress ? LZ4Codec.MaximumOutputSize(BlockBytes) : 0;
            for (int i = 0; i < batch.Length; i++) batch[i] = new PayloadBlock(packedCapacity);
            var options = new ParallelOptions { MaxDegreeOfParallelism = workers };
            int queued = 0, buffered = 0;

            foreach (var member in members)
            {
                for (int at = 0; at < member.Bytes.Length;)
                {
                    int remaining = member.Bytes.Length - at;
                    if (buffered == 0 && remaining >= BlockBytes)
                    {
                        Queue(member.Bytes, at, BlockBytes);
                        at += BlockBytes;
                        continue;
                    }
                    var block = batch[queued];
                    if (block.CrossMember == null) block.CrossMember = new byte[BlockBytes];
                    int count = Math.Min(BlockBytes - buffered, remaining);
                    Buffer.BlockCopy(member.Bytes, at, block.CrossMember, buffered, count);
                    at += count;
                    buffered += count;
                    if (buffered == BlockBytes)
                    {
                        Queue(block.CrossMember, 0, buffered);
                        buffered = 0;
                    }
                }
            }
            if (buffered != 0) Queue(batch[queued].CrossMember, 0, buffered);
            if (queued != 0) Flush();

            void Queue(byte[] source, int offset, int size)
            {
                var block = batch[queued++];
                block.Source = source;
                block.Offset = offset;
                block.Size = size;
                if (queued == batch.Length) Flush();
            }

            void Encode(int worker)
            {
                for (int i = worker; i < queued; i += workers)
                {
                    var block = batch[i];
                    block.PackedSize = LZ4Codec.Encode(block.Source, block.Offset, block.Size, block.Packed,
                        0, block.Packed.Length, LZ4Level.L00_FAST);
                }
            }

            void Flush()
            {
                if (compress)
                {
                    if (workers == 1) Encode(0);
                    else Parallel.For(0, workers, options, Encode);
                }
                // Independent blocks retain their exact original boundaries and write order.
                for (int i = 0; i < queued; i++)
                {
                    var block = batch[i];
                    // Unity can read equal-size blocks as raw even when LZ4 is declared.
                    bool packed = compress && block.PackedSize < block.Size;
                    int count = packed ? block.PackedSize : block.Size;
                    OriginalContentArchive.Require(count > 0, "Cannot encode projected archive block.");
                    output.Write(packed ? block.Packed : block.Source, packed ? 0 : block.Offset, count);
                    blocks.Add((block.Size, count));
                }
                queued = 0;
            }
        }

        private sealed class PayloadBlock
        {
            internal readonly byte[] Packed;
            internal byte[] Source, CrossMember;
            internal int Offset, Size, PackedSize;
            internal PayloadBlock(int capacity) { Packed = capacity == 0 ? Array.Empty<byte>() : new byte[capacity]; }
        }

        internal static void Budget(bool withinBudget, string message, bool optionalResourceBudget)
        {
            if (!withinBudget && optionalResourceBudget) throw new NotSupportedException(message);
            OriginalContentArchive.Require(withinBudget, message);
        }

        private static int EndString(byte[] bytes, int at)
        { int start = at; while (at < bytes.Length && at - start <= 4096 && bytes[at] != 0) at++;
            OriginalContentArchive.Require(at < bytes.Length && at - start <= 4096, "Invalid projection archive header string."); return at + 1; }
        private static void Number(Stream stream, long value, int width) => OriginalSharedSerializedProjection.Number(stream, value, width, true);
    }

    internal sealed class OriginalPreviewBoundedStream : MemoryStream
    {
        private readonly int maximum;
        private readonly bool optionalResourceBudget;
        internal OriginalPreviewBoundedStream(int maximum) : this(maximum, false) { }
        internal OriginalPreviewBoundedStream(int maximum, bool optionalResourceBudget)
        { OriginalContentArchive.Require(maximum > 0, "Projection output has no remaining byte budget."); this.maximum = maximum; this.optionalResourceBudget = optionalResourceBudget; }
        private void Reserve(int count)
        {
            OriginalContentArchive.Require(count >= 0, "Projection output count is invalid.");
            OriginalPreviewArchiveWriter.Budget(Position <= maximum - (long)count, "Projection output exceeds its byte budget.", optionalResourceBudget);
            int required = checked((int)Position + count);
            if (required > Capacity) Capacity = (int)Math.Min(maximum, Math.Max((long)required, Math.Max(256L, Capacity * 2L)));
        }
        public override void Write(byte[] buffer, int offset, int count) { Reserve(count); base.Write(buffer, offset, count); }
        public override void WriteByte(byte value) { Reserve(1); base.WriteByte(value); }
        public override void SetLength(long value)
        { OriginalContentArchive.Require(value >= 0, "Projection output length is invalid.");
            OriginalPreviewArchiveWriter.Budget(value <= maximum, "Projection output length exceeds its byte budget.", optionalResourceBudget); base.SetLength(value); }
    }
}
