using System;
using System.IO;
using AssetsTools.NET;

namespace ShaderConversion
{
    // Unity archive nodes carry SerializedFile = 1 << 2. Content heuristics can mistake
    // arbitrary streamed mesh/texture bytes for a header (including an ASCII engine version).
    internal static class SerializedMemberValidation
    {
        private const int SerializedFileMemberFlag = 4;
        private const int MinimumSerializedHeaderSizeBytes = 20;
        private const int HeaderEndiannessOffsetBytes = 16;
        private const int MinimumSupportedFormatVersion = 13;
        private const int MaximumSupportedFormatVersion = 22;
        private const int MinimumTypeMetadataSizeBytes = 20;
        private const int MinimumObjectMetadataSizeBytes = 16;
        private const int MinimumScriptReferenceSizeBytes = 12;
        private const int MinimumExternalReferenceSizeBytes = 22;
        private const int MonoBehaviourClassId = 114;
        private const int SerializedHashSizeBytes = 16;
        private const int LegacyTypeTreeNodeSizeBytes = 24;
        private const int ExtendedTypeTreeNodeSizeBytes = 32;

        internal static bool IsSerializedFile(AssetBundleFile bundle, int index) =>
            (bundle.BlockAndDirInfo.DirectoryInfos[index].Flags & SerializedFileMemberFlag) != 0;

        // Scan counts/ranges without allocations before AssetsTools.NET allocates metadata lists.
        // The layout matches the bundled 3.0.5 reader; later formats require explicit support.
        internal static void Validate(AssetBundleFile bundle, int index)
        {
            var member = bundle.BlockAndDirInfo.DirectoryInfos[index];
            bundle.GetFileRange(index, out var start, out var size);
            var reader = bundle.DataReader;
            var savedPosition = reader.Position;
            var savedEndian = reader.BigEndian;
            try
            {
                Require(start >= 0 && size >= 0 && start <= reader.BaseStream.Length && size <= reader.BaseStream.Length - start,
                    "Member range lies outside bundle data.");
                if (!IsSerializedFile(bundle, index)) return;
                Require(size >= MinimumSerializedHeaderSizeBytes, "Serialized header is truncated.");
                reader.Position = start + HeaderEndiannessOffsetBytes;
                Require(reader.ReadByte() <= 1, "Invalid serialized header endianness.");
                reader.Position = start;
                var header = new AssetsFileHeader();
                header.Read(reader);
                if (header.Version < MinimumSupportedFormatVersion || header.Version > MaximumSupportedFormatVersion)
                    throw new UnsupportedFormatException("Bundle member '" + member.Name + "': unsupported serialized format version " + header.Version + "; supported versions are 13–22.");
                Require(header.FileSize == size, "Serialized header size does not match its archive member.");
                Require(header.MetadataSize >= 0 && header.GetSize() <= size && header.MetadataSize <= size - header.GetSize(),
                    "Serialized metadata range is invalid.");
                var end = start + header.GetSize() + header.MetadataSize;
                Require(header.DataOffset >= header.GetSize() + header.MetadataSize && header.DataOffset <= size,
                    "Serialized data offset overlaps metadata or lies outside its member.");
                var cursor = new MetadataCursor(reader, start, end);
                cursor.String(); // engine version
                cursor.Skip(4); // platform
                var typeTreeEnabled = cursor.Boolean();
                var typeCount = cursor.Count(MinimumTypeMetadataSizeBytes, "type");
                for (var i = 0; i < typeCount; i++) cursor.Type(header.Version, typeTreeEnabled, false);
                var objectCount = cursor.Count(MinimumObjectMetadataSizeBytes, "object");
                for (var i = 0; i < objectCount; i++)
                {
                    cursor.Align();
                    cursor.Skip(header.Version >= 14 ? 8 : 4); // path ID
                    var offset = header.Version >= 22 ? cursor.Int64() : cursor.UInt32();
                    var objectSize = cursor.UInt32();
                    var typeIndex = cursor.Int32();
                    Require(header.Version < 16 || (typeIndex >= 0 && typeIndex < typeCount), "Object type index is invalid.");
                    Require(offset >= 0 && offset <= size - header.DataOffset && objectSize <= size - header.DataOffset - offset,
                        "Serialized object range is invalid.");
                    if (header.Version <= 15) cursor.Skip(2);
                    if (header.Version <= 16) cursor.Skip(2);
                    if (header.Version >= 15 && header.Version <= 16) cursor.Skip(1);
                }
                var scripts = cursor.Count(MinimumScriptReferenceSizeBytes, "script reference");
                for (var i = 0; i < scripts; i++) { cursor.Skip(4); cursor.Align(); cursor.Skip(8); }
                var externals = cursor.Count(MinimumExternalReferenceSizeBytes, "external reference");
                for (var i = 0; i < externals; i++) { cursor.String(); cursor.Skip(20); cursor.String(); }
                if (header.Version >= 20)
                {
                    var references = cursor.Count(MinimumTypeMetadataSizeBytes, "reference type");
                    for (var i = 0; i < references; i++) cursor.Type(header.Version, typeTreeEnabled, true);
                }
                cursor.String(); // user information
            }
            catch (Exception exception) when (exception is InvalidDataException || exception is EndOfStreamException)
            { throw new InvalidDataException("Bundle member '" + member.Name + "': " + exception.Message, exception); }
            finally { reader.Position = savedPosition; reader.BigEndian = savedEndian; }
        }

        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidDataException(message); }

        internal sealed class UnsupportedFormatException : Exception
        {
            internal UnsupportedFormatException(string message) : base(message) { }
        }

        private sealed class MetadataCursor
        {
            private readonly AssetsFileReader reader;
            private readonly long start;
            private readonly long end;
            internal MetadataCursor(AssetsFileReader reader, long start, long end)
            { this.reader = reader; this.start = start; this.end = end; }
            internal void Skip(long size)
            { Require(size >= 0 && reader.Position <= end && size <= end - reader.Position, "Truncated serialized metadata."); reader.Position += size; }
            internal int Int32() { Skip(4); reader.Position -= 4; return reader.ReadInt32(); }
            internal uint UInt32() { Skip(4); reader.Position -= 4; return reader.ReadUInt32(); }
            internal long Int64() { Skip(8); reader.Position -= 8; return reader.ReadInt64(); }
            internal bool Boolean()
            {
                Skip(1); reader.Position--;
                var value = reader.ReadByte();
                Require(value <= 1, "Invalid serialized boolean.");
                return value != 0;
            }
            internal int Count(int minimumSize, string kind)
            {
                var count = Int32();
                Require(count >= 0 && count <= (end - reader.Position) / minimumSize, "Invalid " + kind + " count " + count + ".");
                return count;
            }
            internal void Align() => Skip((4 - ((reader.Position - start) & 3)) & 3);
            internal void String()
            {
                while (true) { Skip(1); reader.Position--; if (reader.ReadByte() == 0) return; }
            }
            internal void Type(uint version, bool treeEnabled, bool reference)
            {
                var classId = Int32();
                if (version >= 16) Boolean();
                ushort scriptIndex = ushort.MaxValue;
                if (version >= 17) { Skip(2); reader.Position -= 2; scriptIndex = reader.ReadUInt16(); }
                if ((version < 17 && classId < 0) || (version >= 17 && classId == MonoBehaviourClassId) || (reference && scriptIndex != ushort.MaxValue)) Skip(SerializedHashSizeBytes);
                Skip(SerializedHashSizeBytes); // type hash
                if (!treeEnabled) return;
                var nodes = Count(version >= 18 ? ExtendedTypeTreeNodeSizeBytes : LegacyTypeTreeNodeSizeBytes, "type tree node");
                var strings = Int32();
                Skip((long)nodes * (version >= 18 ? ExtendedTypeTreeNodeSizeBytes : LegacyTypeTreeNodeSizeBytes));
                Skip(strings);
                if (version < 21) return;
                if (reference) { String(); String(); String(); }
                else { var dependencies = Count(4, "type dependency"); Skip((long)dependencies * 4); }
            }
        }
    }
}
