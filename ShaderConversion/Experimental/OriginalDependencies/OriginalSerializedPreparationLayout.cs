using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    // Preparation needs source-width spans, not a canonical metadata writer. Reuse the package cursor and
    // final format22 validator; this scan only locates bounded source records and their format-dependent widths.
    internal sealed class OriginalSerializedPreparationLayout
    {
        internal sealed class TypeRow
        {
            internal int Index, ClassId, Start, PrefixEnd, End, NodesStart, NodeCount, StringsStart, StringBytes, Dependencies;
            internal bool IsStripped;
            internal short ScriptIndex;
            internal string ScriptId, TypeHash;
        }
        internal sealed class ObjectRow
        {
            internal long Id, Offset;
            internal uint Size;
            internal int TypeIndex, Start;
        }
        internal readonly byte[] Raw;
        internal readonly uint Format, Platform;
        internal readonly int HeaderBytes, MetadataBytes, MetadataEnd, DataOffset, TreeFlagOffset, TypesStart,
            ObjectCountOffset, TableStart, TableEnd, ExternalEnd;
        internal readonly bool Trees;
        internal readonly string UnityVersion;
        internal readonly List<TypeRow> Types = new List<TypeRow>();
        internal readonly List<ObjectRow> Objects = new List<ObjectRow>();

        internal OriginalSerializedPreparationLayout(byte[] raw, int maximumObjects, CancellationToken token)
        {
            Raw = raw;
            var h = new WireCursor(raw, 0, raw.Length, true);
            uint metadata = h.U32(), size = h.U32(); Format = h.U32(); uint offset = h.U32();
            if (Format != 17 && Format != 21 && Format != 22)
                throw new NotSupportedException("Preparation supports embedded-tree format17, format21, and prepared format22 only; format18 and other storage contracts are not inferred.");
            byte endian = h.Byte(); Require(endian <= 1, "Invalid original serialized endian flag.");
            Supported(endian == 0, "Preparation supports only the grounded little-endian header contract.");
            for (int i = 0; i < 3; i++) Supported(h.Byte() == 0, "Nonzero reserved header storage is not grounded for preparation.");
            HeaderBytes = Format == 22 ? 48 : 20;
            if (Format == 22)
            {
                Require(metadata == 0 && size == 0 && offset == 0, "Unsupported noncanonical leading format22 header fields.");
                metadata = h.U32(); long extendedSize = h.I64(), extendedOffset = h.I64();
                Require(extendedSize == raw.Length && extendedOffset >= 0 && extendedOffset <= raw.Length, "Invalid extended serialized header bounds.");
                offset = (uint)extendedOffset;
                for (int i = 0; i < 8; i++) Supported(h.Byte() == 0, "Nonzero extended reserved header storage is unsupported.");
            }
            else Require(size == raw.Length, "Original serialized declared size differs from supplied bytes.");
            Require(metadata <= 32 * 1024 * 1024 && metadata <= raw.Length - HeaderBytes, "Serialized metadata exceeds its source or the 32 MiB limit.");
            MetadataBytes = (int)metadata; MetadataEnd = HeaderBytes + MetadataBytes;
            Require(offset >= MetadataEnd && offset <= raw.Length, "Original data offset overlaps metadata or lies outside input.");
            DataOffset = (int)offset;
            var c = new WireCursor(raw, HeaderBytes, MetadataEnd, false);
            UnityVersion = c.String(); Require(!string.IsNullOrWhiteSpace(UnityVersion), "Original inner Unity version is missing.");
            Platform = c.U32(); TreeFlagOffset = c.Position;
            byte treeFlag = c.Byte(); Require(treeFlag <= 1, "Invalid original stored-tree flag."); Trees = treeFlag == 1;
            Supported(Trees || Format == 21, "Only format21 missing trees can be restored; no-tree17/22 restoration is unsupported.");
            int count = c.Count(1024, 23, "type"); TypesStart = c.Position;
            for (int i = 0; i < count; i++) { token.ThrowIfCancellationRequested(); var row = ReadType(c, Format, Trees, token); row.Index = i; Types.Add(row); }
            ObjectCountOffset = c.Position;
            int objectCount = c.Count(maximumObjects, Format == 22 ? 24 : 20, "object");
            // With no rows there is no object-table alignment field to add or consume.
            if (objectCount != 0) c.Align(4);
            TableStart = c.Position;
            var ids = new HashSet<long>();
            for (int i = 0; i < objectCount; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                var row = new ObjectRow { Start = c.Position, Id = c.I64(), Offset = Format == 22 ? c.I64() : c.U32(), Size = c.U32(), TypeIndex = c.I32() };
                Require(row.Id != 0 && ids.Add(row.Id), "Null or duplicate original object ID " + row.Id + ".");
                Require(row.TypeIndex >= 0 && row.TypeIndex < Types.Count, "Original object type ordinal is outside its table.");
                Require(row.Offset >= 0 && row.Offset <= raw.Length - DataOffset && row.Size <= raw.Length - DataOffset - row.Offset,
                    "Original object range lies outside the entire supplied data region.");
                Objects.Add(row);
            }
            long priorEnd = 0;
            foreach (var row in Objects.OrderBy(o => o.Offset))
            { Require(row.Offset >= priorEnd, "Original object payload ranges overlap."); priorEnd = row.Offset + row.Size; }
            TableEnd = c.Position;
            int scripts = c.Count(maximumObjects, 12, "script reference");
            for (int i = 0; i < scripts; i++) { c.Skip(4); c.Align(4); c.Skip(8); }
            int externals = c.Count(4096, 22, "external reference");
            for (int i = 0; i < externals; i++) { c.String(); c.Skip(20); c.String(); }
            ExternalEnd = c.Position;
            if (Format >= 20) Require(c.I32() == 0, "Reference-type schemas are unsupported by the prepared-member package contract; no reference types are dropped.");
            c.String(); Require(c.Position == MetadataEnd, "Unaccounted original metadata; preparation refuses normalization or guessed fields.");
        }

        internal static TypeRow ReadType(WireCursor c, uint format, bool trees, CancellationToken token)
        {
            var row = new TypeRow { Start = c.Position, ClassId = c.I32() };
            byte stripped = c.Byte(); Require(stripped <= 1, "Invalid original stripped-type flag."); row.IsStripped = stripped == 1;
            int scriptAt = c.Position; c.Skip(2);
            row.ScriptIndex = unchecked((short)(c.Bytes[scriptAt] | c.Bytes[scriptAt + 1] << 8));
            if (row.ClassId == 114)
            { row.ScriptId = OriginalDependencyPackageBuilder.Hex(c.Bytes, c.Position, 16); c.Skip(16); }
            row.TypeHash = OriginalDependencyPackageBuilder.Hex(c.Bytes, c.Position, 16); c.Skip(16); row.PrefixEnd = c.Position;
            if (trees)
            {
                int width = format == 17 ? 24 : 32;
                row.NodeCount = c.Count(65536, width, "type-tree node"); row.StringBytes = c.I32(); row.NodesStart = c.Position;
                Require(row.NodeCount > 0 && row.StringBytes >= 0 && row.StringBytes <= c.End - c.Position - (long)row.NodeCount * width,
                    "Missing or truncated original/supplied tree node/string storage.");
                if (format == 17)
                    for (int n = 0; n < row.NodeCount; n++)
                    {
                        if ((n & 1023) == 0) token.ThrowIfCancellationRequested();
                        Require(c.Bytes[row.NodesStart + n * 24 + 3] <= 1, "Format17 node byte3 requires native boolean normalization; refusing to change original flag meaning.");
                    }
                c.Skip((long)row.NodeCount * width); row.StringsStart = c.Position; c.Skip(row.StringBytes);
                if (format >= 21) { row.Dependencies = c.Count(65536, 4, "type dependency"); c.Skip((long)row.Dependencies * 4); }
            }
            row.End = c.Position; return row;
        }

        private static void Require(bool condition, string message) => PreparedSerializedFile.Require(condition, message);
        private static void Supported(bool condition, string message) { if (!condition) throw new NotSupportedException(message); }
    }
}
