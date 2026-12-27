using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using K4os.Compression.LZ4;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Reads the exact bounded UnityFS6-8 conventions emitted by OriginalUnityFsArchive.
    // No payload edit, asset writer, type reconstruction, or native allocation occurs here.
    internal static class OriginalContentArchive
    {
        internal sealed class Member
        {
            internal string Name;
            internal uint Flags;
            internal byte[] Bytes;
        }

        internal static bool SupportsConvention(ulong version, ulong flags)
            => version >= 6 && version <= 8 &&
               (flags == 64 || flags == 67 || flags == 194 || flags == 195 || version >= 7 && flags == 579);

        internal static List<Member> Read(byte[] bytes, int maximumExpanded, int maximumMembers, bool allowEmpty = false)
            => ReadCore(bytes, maximumExpanded, maximumMembers, allowEmpty, null);

        internal static List<Member> ReadDirectory(byte[] bytes, int maximumExpanded, int maximumMembers)
            => ReadCore(bytes, maximumExpanded, maximumMembers, false, null, directoryOnly: true);

        internal static void VerifyMembers(byte[] bytes, int maximumExpanded, int maximumMembers, IReadOnlyList<Member> expected)
        {
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            ReadCore(bytes, maximumExpanded, maximumMembers, false, expected);
        }

        private static List<Member> ReadCore(byte[] bytes, int maximumExpanded, int maximumMembers, bool allowEmpty,
            IReadOnlyList<Member> expected, bool directoryOnly = false)
        {
            var header = new Cursor(bytes);
            Require(header.Text() == "UnityFS", "Unsupported final archive convention.");
            ulong version = header.Number(4);
            Require(version >= 6 && version <= 8, "Unsupported final archive convention.");
            header.Text(); header.Text();
            Require(header.Number(8) == (ulong)bytes.Length, "Archive size mismatch.");
            int packedInfo = checked((int)header.Number(4)), expandedInfo = checked((int)header.Number(4));
            ulong flags = header.Number(4);
            Require(SupportsConvention(version, flags), "Unsupported final archive flags.");
            if (version >= 7)
                while ((header.At & 15) != 0)
                    Require(header.Number(1) == 0, "Invalid final archive header padding.");
            Require(expandedInfo >= 24 && expandedInfo <= 32 * 1024 * 1024 && packedInfo > 0 && packedInfo <= bytes.Length - header.At,
                "Invalid archive metadata bounds.");
            bool directoryAtEnd = (flags & 0x80) != 0;
            int infoAt = directoryAtEnd ? bytes.Length - packedInfo : header.At;
            int dataAt = directoryAtEnd ? header.At : checked(header.At + packedInfo);
            int dataEnd = directoryAtEnd ? infoAt : bytes.Length;
            if ((flags & 0x200) != 0)
                while ((dataAt & 15) != 0)
                {
                    Require(dataAt < dataEnd && bytes[dataAt] == 0, "Invalid final archive data padding.");
                    dataAt++;
                }
            var info = new byte[expandedInfo];
            if ((flags & 0x3f) == 0)
            {
                Require(packedInfo == expandedInfo, "Uncompressed final archive directory sizes differ.");
                Buffer.BlockCopy(bytes, infoAt, info, 0, info.Length);
            }
            else Require(LZ4Codec.Decode(bytes, infoAt, packedInfo, info, 0, info.Length) == info.Length, "Invalid archive directory compression.");
            var cursor = new Cursor(info); cursor.Number(8); cursor.Number(8);
            int count = cursor.Count(1048576, 10);
            var sizes = directoryOnly ? null : new int[count];
            var packed = directoryOnly ? null : new int[count];
            var raw = directoryOnly ? null : new bool[count];
            long total = 0, compressedTotal = 0; int largestBlock = 0;
            for (int i = 0; i < count; i++)
            {
                int size = checked((int)cursor.Number(4)), packedSize = checked((int)cursor.Number(4));
                ulong blockFlags = cursor.Number(2);
                Require((blockFlags == 0 || blockFlags == 2 || blockFlags == 3) && size > 0 && size <= 128 * 1024 && packedSize > 0,
                    "Only bounded final-writer raw/LZ4/LZ4HC blocks are supported.");
                bool uncompressed = blockFlags == 0;
                Require(!uncompressed || packedSize == size, "Uncompressed final archive block sizes differ.");
                if (!directoryOnly)
                {
                    sizes[i] = size; packed[i] = packedSize; raw[i] = uncompressed;
                    largestBlock = Math.Max(largestBlock, size);
                }
                total += size; compressedTotal += packedSize;
                Require(total <= maximumExpanded && compressedTotal <= dataEnd - dataAt, "Expanded archive exceeds the load-plan budget.");
            }
            Require(compressedTotal == dataEnd - dataAt, "Unaccounted archive block bytes.");
            int members = cursor.Count(maximumMembers, 21);
            var result = new List<Member>(members); var offsets = new int[members]; var lengths = new int[members];
            var names = new HashSet<string>(StringComparer.Ordinal); long expectedOffset = 0;
            for (int i = 0; i < members; i++)
            {
                offsets[i] = checked((int)cursor.Number(8)); lengths[i] = checked((int)cursor.Number(8));
                var member = new Member { Flags = checked((uint)cursor.Number(4)), Name = cursor.Text() };
                Require(offsets[i] == expectedOffset && lengths[i] <= total - offsets[i] && names.Add(member.Name),
                    "Final archive membership is overlapping, incomplete, or duplicated.");
                expectedOffset += lengths[i]; result.Add(member);
            }
            Require(cursor.At == info.Length && expectedOffset == total, "Incomplete final archive directory.");
            Require(members > 0 || allowEmpty && count == 0 && total == 0 && info.Length == 24,
                "An empty archive requires an exact empty shared-member receipt.");
            if (directoryOnly) return result;
            // All source ranges, directory membership and expanded budgets are proven before decoding.
            // Ordinary reads retain detached member arrays; equality checks need only one bounded block.
            bool equal = expected == null || expected.Count == members;
            for (int i = 0; i < members; i++)
            {
                if (expected == null) result[i].Bytes = new byte[lengths[i]];
                else equal &= i < expected.Count && result[i].Name == expected[i].Name
                    && result[i].Flags == expected[i].Flags && lengths[i] == expected[i].Bytes.Length;
            }
            var block = new byte[largestBlock]; int at = dataAt, destination = 0, memberIndex = 0;
            for (int i = 0; i < count; i++)
            {
                if (raw[i]) Buffer.BlockCopy(bytes, at, block, 0, sizes[i]);
                else Require(LZ4Codec.Decode(bytes, at, packed[i], block, 0, sizes[i]) == sizes[i], "Invalid archive data compression.");
                int position = 0;
                while (position < sizes[i])
                {
                    while (memberIndex < members && destination == offsets[memberIndex] + lengths[memberIndex]) memberIndex++;
                    int size = Math.Min(sizes[i] - position, offsets[memberIndex] + lengths[memberIndex] - destination);
                    int memberAt = destination - offsets[memberIndex];
                    if (expected == null) Buffer.BlockCopy(block, position, result[memberIndex].Bytes, memberAt, size);
                    else if (memberIndex < expected.Count && lengths[memberIndex] == expected[memberIndex].Bytes.Length)
                        equal &= expected[memberIndex].Bytes.AsSpan(memberAt, size).SequenceEqual(block.AsSpan(position, size));
                    position += size; destination += size;
                }
                at += packed[i];
            }
            Require(equal, "Projected archive did not reopen with exact member paths, flags, order and payloads.");
            return result;
        }

        internal static void Require(bool condition, string reason)
        {
            if (!condition) throw new InvalidDataException(reason);
        }

        private sealed class Cursor
        {
            private readonly byte[] bytes;
            internal int At;
            internal Cursor(byte[] bytes) { this.bytes = bytes; }
            internal ulong Number(int width)
            {
                Require(At <= bytes.Length - width, "Truncated archive metadata.");
                ulong value = 0;
                for (int i = 0; i < width; i++) value = (value << 8) | bytes[At++];
                return value;
            }
            internal int Count(int maximum, int minimumBytes)
            {
                int value = checked((int)Number(4));
                Require(value <= maximum && value <= (bytes.Length - At) / minimumBytes, "Archive count exceeds bounds.");
                return value;
            }
            internal string Text()
            {
                int start = At;
                while (At < bytes.Length && At - start <= 4096 && bytes[At] != 0) At++;
                Require(At < bytes.Length && At - start <= 4096, "Invalid archive string.");
                return new UTF8Encoding(false, true).GetString(bytes, start, At++ - start);
            }
        }
    }
}
