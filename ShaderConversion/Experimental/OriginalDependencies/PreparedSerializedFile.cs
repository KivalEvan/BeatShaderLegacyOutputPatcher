using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    // No serialized-file writer is used: original header, metadata, padding, objects and gaps are raw spans.
    internal sealed class PreparedSerializedFile : IDisposable
    {
        internal sealed class ObjectRow
        {
            internal long Id;
            internal int TableOffset, TypeIndex, ClassId, Start;
            internal long Offset;
            internal uint Size;
        }
        internal sealed class ExternalRow
        {
            internal int GuidOffset;
            internal OriginalExternalIdentity Identity;
        }
        internal sealed class Pointer
        {
            internal long Owner, PathId;
            internal int FileIndex;
            internal string Field, TargetType;
        }
        internal sealed class StreamReference
        {
            internal ObjectRow Owner;
            internal string Field, Path;
            internal ulong Offset;
            internal uint Size;
            internal int StringStart, StringEnd;
        }
        internal readonly byte[] Raw;
        internal readonly AssetsFile File;
        internal readonly List<ObjectRow> Objects = new List<ObjectRow>();
        internal readonly List<ExternalRow> Externals = new List<ExternalRow>();
        internal readonly List<Pointer> Pointers = new List<Pointer>();
        internal readonly List<StreamReference> Streams = new List<StreamReference>();
        internal readonly Dictionary<long, ObjectRow> ById = new Dictionary<long, ObjectRow>();
        internal readonly int DataOffset;
        internal readonly bool BigEndian;
        private readonly AssetTypeTemplateField[] templates;

        internal PreparedSerializedFile(byte[] raw, OriginalDependencyPackageLimits limits)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preparation.serialized-member-parse");
            ConversionMeasurements.Add("parse.serialized-member.attempts");
            ConversionMeasurements.Add("parse.serialized-member.input-bytes", raw?.LongLength ?? 0);

            Raw = raw;
            var header = new WireCursor(raw, 0, raw.Length, true);
            header.Skip(8);
            if (header.U32() != 22) throw new NotSupportedException("Only already prepared genuine serialized format 22 is supported; formats 17/21 are not restored or relabeled.");
            header.Skip(4);
            var endian = header.Byte();
            Require(endian <= 1, "Invalid serialized endianness.");
            BigEndian = endian == 1;
            header.Skip(3);
            uint metadataSize = header.U32();
            Require(header.I64() == raw.Length, "Serialized declared file size differs from supplied bytes.");
            long dataOffset = header.I64();
            header.Skip(8);
            Require(metadataSize <= 32 * 1024 * 1024 && metadataSize <= raw.Length - 48,
                "Serialized metadata is truncated or exceeds 32 MiB.");
            Require(dataOffset >= 48L + metadataSize && dataOffset <= raw.Length, "Invalid serialized data offset.");
            DataOffset = (int)dataOffset;
            var c = new WireCursor(raw, 48, checked(48 + (int)metadataSize), BigEndian);
            string version = c.String();
            Require(!string.IsNullOrWhiteSpace(version), "Missing original inner Unity version.");
            uint platform = c.U32();
            Require(c.Byte() == 1, "Authentic embedded type trees are required; no schema reconstruction is performed.");
            int typeCount = c.Count(1024, 25, "type");
            for (int i = 0; i < typeCount; i++) ReadType(c);
            int count = c.Count(limits.MaximumObjectsPerMember, 24, "object");
            for (int i = 0; i < count; i++)
            {
                c.Align(4);
                var row = new ObjectRow { TableOffset = c.Position, Id = c.I64(), Offset = c.I64(), Size = c.U32(), TypeIndex = c.I32() };
                Require(row.Id != 0 && !ById.ContainsKey(row.Id), "Null or duplicate object ID " + row.Id + ".");
                Require(row.TypeIndex >= 0 && row.TypeIndex < typeCount, "Invalid object type index for " + row.Id + ".");
                Require(row.Offset >= 0 && row.Offset <= raw.Length - DataOffset && row.Size <= raw.Length - DataOffset - row.Offset,
                    "Object range outside supplied serialized bytes: " + row.Id + ".");
                row.Start = checked(DataOffset + (int)row.Offset);
                Objects.Add(row); ById.Add(row.Id, row);
            }
            int end = DataOffset;
            foreach (var row in Objects.OrderBy(o => o.Offset))
            { Require(row.Start >= end, "Overlapping object payloads."); end = checked(row.Start + (int)row.Size); }
            int scripts = c.Count(limits.MaximumObjectsPerMember, 12, "script reference");
            for (int i = 0; i < scripts; i++) { c.Skip(4); c.Align(4); c.Skip(8); }
            int externals = c.Count(4096, 22, "external");
            for (int i = 0; i < externals; i++)
            {
                string temporary = c.String(); int guid = c.Position; c.Skip(16);
                int type = c.I32(); string path = c.String();
                Externals.Add(new ExternalRow { GuidOffset = guid, Identity = new OriginalExternalIdentity(temporary,
                    OriginalDependencyPackageBuilder.Hex(raw, guid, 16), type, path) });
            }
            Require(c.I32() == 0, "Reference-type/managed-reference schemas are unsupported in this increment.");
            c.String();
            Require(c.Position == c.End, "Unaccounted serialized metadata; refusing writer normalization or guessed schema.");
            File = new AssetsFile();
            try
            {
                File.Read(new MemoryStream(raw, false));
                Require(File.Header.Version == 22 && File.Header.Endianness == BigEndian && File.Header.DataOffset == DataOffset &&
                    File.Metadata.UnityVersion == version && File.Metadata.TargetPlatform == platform && File.Metadata.TypeTreeEnabled &&
                    File.AssetInfos.Count == Objects.Count && File.Metadata.Externals.Count == Externals.Count,
                    "Embedded reader and bounded wire scan disagree.");
                templates = new AssetTypeTemplateField[typeCount];
                for (int i = 0; i < typeCount; i++)
                { templates[i] = new AssetTypeTemplateField(); templates[i].FromTypeTree(File.Metadata.TypeTreeTypes[i]); ValidateTemplate(templates[i]); }
                for (int i = 0; i < Objects.Count; i++)
                {
                    var row = Objects[i]; var info = File.AssetInfos[i]; row.ClassId = info.GetTypeId(File);
                    Require(info.PathId == row.Id && info.ByteOffset == row.Offset && info.ByteSize == row.Size && info.TypeIdOrIndex == row.TypeIndex,
                        "Object table interpretations disagree.");
                }
                for (int i = 0; i < Externals.Count; i++)
                { var e = File.Metadata.Externals[i]; Require(e.OriginalPathName == Externals[i].Identity.Path && (int)e.Type == Externals[i].Identity.Type, "External wire interpretation differs."); }
            }
            catch { File.Reader?.Dispose(); throw; }
        }

        private static void ReadType(WireCursor c)
        {
            int classId = c.I32(); Require(c.Byte() <= 1, "Invalid stripped-type flag."); c.Skip(2);
            if (classId == 114) c.Skip(16);
            c.Skip(16);
            int nodes = c.Count(65536, 32, "type-tree node"); int strings = c.I32();
            Require(nodes > 0 && strings >= 0 && strings <= c.End - c.Position - (long)nodes * 32, "Missing or truncated embedded tree.");
            int nodeStart = c.Position; int priorLevel = 0;
            for (int n = 0; n < nodes; n++)
            {
                c.Skip(2); int level = c.Byte(); c.Skip(29);
                Require((n == 0 ? level == 0 : level > 0 && level <= priorLevel + 1) && level <= 64, "Unsupported/malformed type-tree depth.");
                priorLevel = level;
            }
            int stringStart = c.Position;
            c.Skip(strings);
            // Local string offsets must terminate inside the original string buffer before library parsing.
            var offsets = new WireCursor(c.Bytes, nodeStart, stringStart, c.BigEndian);
            for (int n = 0; n < nodes; n++)
            {
                offsets.Skip(4);
                for (int j = 0; j < 2; j++)
                {
                    uint offset = offsets.U32();
                    if ((offset & 0x80000000) != 0) continue; // pinned library's Unity common-string table
                    Require(offset < strings, "Type-tree local string offset outside buffer.");
                    int at = stringStart + (int)offset;
                    while (at < stringStart + strings && at - stringStart - (int)offset <= 4096 && c.Bytes[at] != 0) at++;
                    Require(at < stringStart + strings, "Unterminated type-tree local string.");
                    Require(at - stringStart - (int)offset <= 4096, "Type-tree identity string exceeds 4096 bytes.");
                }
                offsets.Skip(20);
            }
            int dependencies = c.Count(65536, 4, "type dependency"); c.Skip(checked(dependencies * 4));
        }

        private static void ValidateTemplate(AssetTypeTemplateField t)
        {
            Require(!string.IsNullOrEmpty(t.Type) && !string.IsNullOrEmpty(t.Name), "Invalid type-tree field identity.");
            if (t.IsArray)
                Require(t.Children.Count == 2 && (t.Children[0].ValueType == AssetValueType.Int32 || t.Children[0].ValueType == AssetValueType.UInt32), "Unsupported array schema.");
            if (t.ValueType == AssetValueType.String) Require(t.Children.Count != 0, "Unsupported string schema.");
            foreach (var child in t.Children) ValidateTemplate(child);
        }

        internal void ScanReferences(OriginalDependencyPackageLimits limits, CancellationToken token)
        {
            foreach (var row in Objects)
            {
                token.ThrowIfCancellationRequested();
                string resourceField = row.ClassId == 83 ? "m_Resource" : row.ClassId == 329 ? "m_ExternalResources" : null;
                string resourceOwner = row.ClassId == 83 ? "AudioClip" : "VideoClip";
                if (resourceField != null && templates[row.TypeIndex].Children.Any(child => child.Name == resourceField))
                    Require(ObjectType(row) == resourceOwner && templates[row.TypeIndex].Children.Count(child => child.Name == resourceField) == 1
                        && templates[row.TypeIndex].Children.Single(child => child.Name == resourceField).Type == "StreamedResource",
                        resourceOwner + " requires its authentic root " + resourceField + " StreamedResource schema.");
                var c = new WireCursor(Raw, row.Start, checked(row.Start + (int)row.Size), BigEndian, row.Start);
                int budget = limits.MaximumFieldsPerObject;
                Scan(templates[row.TypeIndex], c, row, new StringBuilder(), ref budget, token);
                Require(c.Position == c.End, "Embedded tree did not consume entire object " + row.Id + "; unsupported schema or trailing payload.");
            }
        }

        // Materialize paths only for retained references or failures; scalar visits share the path buffer.
        private void Scan(AssetTypeTemplateField t, WireCursor c, ObjectRow owner, StringBuilder field, ref int budget, CancellationToken token)
        {
            if (--budget < 0) throw new InvalidDataException("Object field/array budget exceeded at " + owner.Id + ".");
            if ((budget & 4095) == 0) token.ThrowIfCancellationRequested();
            if (t.Type.StartsWith("PPtr<", StringComparison.Ordinal))
            {
                if (!(t.Children.Count == 2 && t.Children[0].Name == "m_FileID" && t.Children[0].ValueType == AssetValueType.Int32 &&
                    t.Children[1].Name == "m_PathID" && t.Children[1].ValueType == AssetValueType.Int64))
                    throw new InvalidDataException("Unsupported pointer schema at " + field + ".");
                int fileIndex = c.I32(); Align(t.Children[0], c); long id = c.I64(); Align(t.Children[1], c);
                if (fileIndex < 0 || fileIndex > Externals.Count)
                    throw new InvalidDataException("Pointer external index outside original table at " + owner.Id + field + ".");
                Require(t.Type.EndsWith(">", StringComparison.Ordinal), "Malformed pointer type identity.");
                if (id != 0) Pointers.Add(new Pointer { Owner = owner.Id, FileIndex = fileIndex, PathId = id, Field = field.ToString(),
                    TargetType = t.Type.Substring(5, t.Type.Length - 6) });
            }
            else if (t.Type == "StreamingInfo")
            {
                if (!(t.Children.Count == 3 && t.Children[0].Name == "offset" && t.Children[1].Name == "size" && t.Children[2].Name == "path" &&
                    (t.Children[0].ValueType == AssetValueType.UInt32 || t.Children[0].ValueType == AssetValueType.UInt64) &&
                    t.Children[1].ValueType == AssetValueType.UInt32 && t.Children[2].ValueType == AssetValueType.String))
                    throw new InvalidDataException("Unsupported StreamingInfo schema at " + field + ".");
                ulong offset = t.Children[0].ValueType == AssetValueType.UInt64 ? c.U64() : c.U32(); Align(t.Children[0], c);
                uint size = c.U32(); Align(t.Children[1], c);
                int start = c.Position - owner.Start;
                string path = c.AlignedString(); int end = c.Position - owner.Start;
                if (path.Length != 0 || size != 0)
                    Streams.Add(new StreamReference { Owner = owner, Field = field.ToString().TrimStart('/') + ".path", Path = path,
                        Offset = offset, Size = size, StringStart = start, StringEnd = end });
            }
            else if (t.Type == "StreamedResource")
            {
                Require(((owner.ClassId == 83 && ObjectType(owner) == "AudioClip" && field.ToString() == "/m_Resource")
                        || (owner.ClassId == 329 && ObjectType(owner) == "VideoClip" && field.ToString() == "/m_ExternalResources"))
                    && !t.IsArray && t.Children.Count == 3 && t.Children[0].Name == "m_Source" && t.Children[0].Type == "string"
                    && t.Children[0].ValueType == AssetValueType.String && !t.Children[0].IsArray
                    && t.Children[1].Name == "m_Offset" && t.Children[1].ValueType == AssetValueType.UInt64
                    && !t.Children[1].IsArray && t.Children[1].Children.Count == 0
                    && t.Children[2].Name == "m_Size" && t.Children[2].ValueType == AssetValueType.UInt64
                    && !t.Children[2].IsArray && t.Children[2].Children.Count == 0,
                    "Unsupported StreamedResource owner or schema at " + field + ".");
                int start = c.Position - owner.Start;
                string path = c.AlignedString(); int end = c.Position - owner.Start; Align(t.Children[0], c);
                ulong offset = c.U64(); Align(t.Children[1], c);
                ulong length = c.U64(); Align(t.Children[2], c);
                Require(length <= uint.MaxValue, "StreamedResource length exceeds the bounded UInt32 stream binding profile.");
                uint size = checked((uint)length);
                if (path.Length != 0 || size != 0)
                    Streams.Add(new StreamReference { Owner = owner, Field = field.ToString().TrimStart('/') + ".m_Source", Path = path,
                        Offset = offset, Size = size, StringStart = start, StringEnd = end });
            }
            else if (t.IsArray)
            {
                int count = c.I32();
                if (count < 0) throw new InvalidDataException("Negative array count at " + owner.Id + field + ".");
                var element = t.Children[1]; int width = ReferenceFreeWidth(element);
                if (width != 0)
                    c.Skip(checked((long)count * width));
                else
                {
                    if (count > budget) throw new InvalidDataException("Array count exceeds field budget at " + owner.Id + field + ".");
                    for (int i = 0; i < count; i++)
                    {
                        int length = field.Length; field.Append('/').Append(i);
                        Scan(element, c, owner, field, ref budget, token); field.Length = length;
                    }
                }
            }
            else if (t.ValueType == AssetValueType.String)
            { int size = c.I32(); c.Skip(size); c.Align(4); }
            else if (t.ValueType == AssetValueType.None)
            {
                if (t.Children.Count == 0) throw new InvalidDataException("Unsupported zero-width field at " + owner.Id + field + ".");
                foreach (var child in t.Children)
                {
                    int length = field.Length; field.Append('/').Append(child.Name);
                    Scan(child, c, owner, field, ref budget, token); field.Length = length;
                }
            }
            else
            {
                int width = PrimitiveWidth(t.ValueType);
                if (width == 0 || t.Children.Count != 0)
                    throw new InvalidDataException("Unsupported field type " + t.Type + " at " + owner.Id + field + ".");
                c.Skip(width);
            }
            Align(t, c);
        }

        // Fixed mesh values contain no pointers or stream paths. Advance over
        // their exact byte span without spending the reference traversal budget.
        private static int ReferenceFreeWidth(AssetTypeTemplateField field)
        {
            if (field.IsAligned || field.IsArray || field.Type.StartsWith("PPtr<", StringComparison.Ordinal)) return 0;
            if (field.ValueType != AssetValueType.None)
                return field.Children.Count == 0 ? PrimitiveWidth(field.ValueType) : 0;
            if (field.Children.Count == 0) return 0;
            int width = 0;
            foreach (var child in field.Children)
            {
                int childWidth = ReferenceFreeWidth(child);
                if (childWidth == 0) return 0;
                width = checked(width + childWidth);
            }
            return width;
        }

        private static int PrimitiveWidth(AssetValueType value)
        {
            switch (value)
            {
                case AssetValueType.Int8: case AssetValueType.UInt8: case AssetValueType.Bool: return 1;
                case AssetValueType.Int16: case AssetValueType.UInt16: return 2;
                case AssetValueType.Int32: case AssetValueType.UInt32: case AssetValueType.Float: return 4;
                case AssetValueType.Int64: case AssetValueType.UInt64: case AssetValueType.Double: return 8;
                default: return 0;
            }
        }
        private static void Align(AssetTypeTemplateField t, WireCursor c) { if (t.IsAligned) c.Align(4); }

        internal string ObjectType(ObjectRow row) => templates[row.TypeIndex].Type;

        internal static bool IsSupportedStreamOwner(int classId, string objectType, string field) =>
            field == "m_Resource.m_Source" && classId == 83 && objectType == "AudioClip"
                || field == "m_ExternalResources.m_Source" && classId == 329 && objectType == "VideoClip" || field == "m_StreamData.path"
                && ((classId == 28 && objectType == "Texture2D") || (classId == 43 && objectType == "Mesh")
                    || (classId == 89 && objectType == "Cubemap") || (classId == 187 && objectType == "Texture2DArray"));

        internal byte[] Rebase(StreamReference stream, string newPath)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preparation.stream-path-rebase");
            ConversionMeasurements.Add("serialization.stream-owner-rebase.attempts");

            var row = stream.Owner;
            Require(IsSupportedStreamOwner(row.ClassId, ObjectType(row), stream.Field) &&
                stream.StringStart >= 0 && stream.StringEnd >= stream.StringStart && stream.StringEnd <= row.Size,
                "Only an exact supported Texture/Mesh m_StreamData.path, AudioClip m_Resource.m_Source or VideoClip m_ExternalResources.m_Source can be rebased; object " + row.Id + ".");
            byte[] original = Slice(Raw, row.Start, (int)row.Size);
            AssetTypeValueField value;
            using (var r = new AssetsFileReader(new MemoryStream(original, false)) { BigEndian = BigEndian })
            {
                value = templates[row.TypeIndex].MakeValue(r);
                Require(r.Position == original.Length && value.WriteToByteArray(BigEndian).SequenceEqual(original),
                    "Original owning object's embedded tree cannot round-trip exactly: " + row.Id + ".");
            }
            byte[] encoded = WireCursor.Utf8.GetBytes(newPath);
            int stringEnd = checked((stream.StringStart + 4 + encoded.Length + 3) & ~3);
            int suffixLength = checked((int)row.Size - stream.StringEnd);
            int length = checked(stringEnd + suffixLength);
            byte[] changed = new byte[length];
            Buffer.BlockCopy(original, 0, changed, 0, stream.StringStart);
            Put(changed, stream.StringStart, encoded.Length, 4, BigEndian);
            Buffer.BlockCopy(encoded, 0, changed, stream.StringStart + 4, encoded.Length);
            Buffer.BlockCopy(original, stream.StringEnd, changed, stringEnd, suffixLength);
            int separator = stream.Field.IndexOf('.');
            value[stream.Field.Substring(0, separator)][stream.Field.Substring(separator + 1)].AsString = newPath;
            Require(value.WriteToByteArray(BigEndian).SequenceEqual(changed), "Allowed path delta differs from exact raw-span edit.");
            using (var r = new AssetsFileReader(new MemoryStream(changed, false)) { BigEndian = BigEndian })
            {
                var reopened = templates[row.TypeIndex].MakeValue(r);
                Require(r.Position == changed.Length && reopened.WriteToByteArray(BigEndian).SequenceEqual(changed), "Edited owning object failed exact embedded-tree round-trip.");
            }
            return changed;
        }

        internal byte[] CopyWithEdits(string memberId, IDictionary<int, bool> scopeGuids, IDictionary<long, byte[]> payloads,
            int maximumBytes, List<OriginalStorageEditRecord> storage, List<OriginalGapPreservationRecord> gaps)
        {
            using var measurement = ConversionMeasurements.BeginSpan("packaging.serialized-member-edits");
            ConversionMeasurements.Add("serialization.serialized-member.attempts");

            return ApplyEdits(memberId, scopeGuids, payloads, maximumBytes, storage, gaps, null);
        }

        // Only the graph's private produced members use adoption. Compare the complete
        // canonical splice, including its finalized prefix, before returning those bytes.
        internal byte[] VerifyAndAdoptEdits(string memberId, IDictionary<int, bool> scopeGuids, IDictionary<long, byte[]> payloads,
            int maximumBytes, List<OriginalStorageEditRecord> storage, List<OriginalGapPreservationRecord> gaps, byte[] candidate)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            using var measurement = ConversionMeasurements.BeginSpan("preservation.serialized-member-adoption");
            ConversionMeasurements.Add("verification.serialized-member-adoption.attempts");
            byte[] output = ApplyEdits(memberId, scopeGuids, payloads, maximumBytes, storage, gaps, candidate);
            ConversionMeasurements.Add("verification.serialized-member-adoptions");
            ConversionMeasurements.Add("verification.serialized-member.adopted-bytes", output.Length);
            return output;
        }

        private byte[] ApplyEdits(string memberId, IDictionary<int, bool> scopeGuids, IDictionary<long, byte[]> payloads,
            int maximumBytes, List<OriginalStorageEditRecord> storage, List<OriginalGapPreservationRecord> gaps, byte[] candidate)
        {
            byte[] prefix = Slice(Raw, 0, DataOffset);
            foreach (var e in scopeGuids) if (e.Value) Array.Clear(prefix, Externals[e.Key - 1].GuidOffset, 16);
            if (payloads.Count == 0)
            {
                byte[] copy = candidate;
                if (copy == null)
                {
                    copy = (byte[])Raw.Clone(); Buffer.BlockCopy(prefix, 0, copy, 0, prefix.Length);
                    ConversionMeasurements.Add("allocation.serialized-member.output-buffers");
                    ConversionMeasurements.Add("allocation.serialized-member.output-buffer-bytes", copy.Length);
                }
                else Require(copy.Length == Raw.Length && OriginalDependencyPackageBuilder.EqualSpan(prefix, 0, copy, 0, prefix.Length)
                    && OriginalDependencyPackageBuilder.EqualSpan(Raw, DataOffset, copy, DataOffset, Raw.Length - DataOffset),
                    "Privately produced member differs from its canonical splice.");
                RecordUnchangedGaps(gaps); return copy;
            }
            // Preserve each entire original gap. Separate alignment zeros maintain original eight-byte object storage.
            long expectedSize = Raw.Length;
            foreach (var row in Objects)
            {
                Require(row.Offset % 8 == 0, "Path-length changes require original eight-byte object alignment.");
                if (payloads.TryGetValue(row.Id, out var changed)) expectedSize += changed.Length - (long)row.Size;
            }
            Require(expectedSize >= DataOffset && expectedSize + Objects.Count * 7L <= maximumBytes, "Edited serialized member exceeds expanded-output budget.");
            var ordered = Objects.OrderBy(o => o.Offset).ToArray();
            long finalSize = DataOffset; int sourceCursor = DataOffset;
            checked
            {
                foreach (var row in ordered)
                {
                    finalSize += row.Start - sourceCursor;
                    finalSize += (8 - ((finalSize - DataOffset) & 7)) & 7;
                    finalSize += payloads.TryGetValue(row.Id, out var payload) ? payload.Length : row.Size;
                    sourceCursor = row.Start + (int)row.Size;
                }
                finalSize += Raw.Length - sourceCursor;
            }
            Require(finalSize <= maximumBytes && finalSize <= int.MaxValue, "Edited member exceeds expanded-output limit.");
            // The complete layout is known before writing. Keep one exact owned output rather
            // than a growing capacity-sized backing array followed by another full copy.
            Require(candidate == null || candidate.Length == finalSize, "Privately produced member differs from its canonical splice.");
            var bytes = candidate ?? new byte[(int)finalSize];
            if (candidate == null)
            {
                ConversionMeasurements.Add("allocation.serialized-member.output-buffers");
                ConversionMeasurements.Add("allocation.serialized-member.output-buffer-bytes", bytes.Length);
            }
            var output = new EditedOutput(bytes, candidate != null);
            if (candidate == null) output.Write(prefix, 0, prefix.Length);
            else output.Position = prefix.Length;
            int cursor = DataOffset;
            foreach (var row in ordered)
            {
                int gapSize = row.Start - cursor; int gapStart = (int)output.Position;
                output.Write(Raw, cursor, gapSize);
                int added = (int)((8 - ((output.Position - DataOffset) & 7)) & 7);
                for (int i = 0; i < added; i++) output.WriteByte(0);
                gaps.Add(new OriginalGapPreservationRecord { BeforeOffset = cursor, AfterOffset = gapStart, Bytes = gapSize,
                    Sha256 = OriginalDependencyPackageBuilder.Hash(Raw, cursor, gapSize), AddedAlignmentBytes = added });
                long offset = output.Position - DataOffset;
                byte[] payload = payloads.TryGetValue(row.Id, out var p) ? p : null;
                int size = payload == null ? (int)row.Size : payload.Length;
                Edit(prefix, row.TableOffset + 8, offset, 8, BigEndian, memberId, "object[" + row.Id + "].offset", storage);
                Edit(prefix, row.TableOffset + 16, size, 4, BigEndian, memberId, "object[" + row.Id + "].size", storage);
                if (payload == null) output.Write(Raw, row.Start, size); else output.Write(payload, 0, size);
                cursor = checked(row.Start + (int)row.Size);
            }
            int tailStart = (int)output.Position; output.Write(Raw, cursor, Raw.Length - cursor);
            gaps.Add(new OriginalGapPreservationRecord { BeforeOffset = cursor, AfterOffset = tailStart, Bytes = Raw.Length - cursor,
                Sha256 = OriginalDependencyPackageBuilder.Hash(Raw, cursor, Raw.Length - cursor) });
            Require(output.Position == finalSize, "Edited member differs from its planned layout.");
            Edit(prefix, 24, output.Length, 8, true, memberId, "header.fileSize", storage);
            output.Position = 0; output.Write(prefix, 0, prefix.Length);
            return bytes;
        }

        private sealed class EditedOutput
        {
            private readonly byte[] bytes;
            private readonly bool compare;
            internal int Position;
            internal int Length => bytes.Length;
            internal EditedOutput(byte[] bytes, bool compare) { this.bytes = bytes; this.compare = compare; }
            internal void Write(byte[] source, int start, int count)
            {
                if (compare) Require(OriginalDependencyPackageBuilder.EqualSpan(source, start, bytes, Position, count),
                    "Privately produced member differs from its canonical splice.");
                else Buffer.BlockCopy(source, start, bytes, Position, count);
                Position += count;
            }
            internal void WriteByte(byte value)
            {
                if (compare) Require(bytes[Position] == value, "Privately produced member differs from its canonical splice.");
                else bytes[Position] = value;
                Position++;
            }
        }

        private void RecordUnchangedGaps(List<OriginalGapPreservationRecord> gaps)
        {
            int cursor = DataOffset;
            foreach (var row in Objects.OrderBy(o => o.Offset))
            {
                gaps.Add(new OriginalGapPreservationRecord { BeforeOffset = cursor, AfterOffset = cursor, Bytes = row.Start - cursor,
                    Sha256 = OriginalDependencyPackageBuilder.Hash(Raw, cursor, row.Start - cursor) }); cursor = checked(row.Start + (int)row.Size);
            }
            gaps.Add(new OriginalGapPreservationRecord { BeforeOffset = cursor, AfterOffset = cursor, Bytes = Raw.Length - cursor,
                Sha256 = OriginalDependencyPackageBuilder.Hash(Raw, cursor, Raw.Length - cursor) });
        }

        private static void Edit(byte[] prefix, int at, long value, int width, bool bigEndian, string id, string field, List<OriginalStorageEditRecord> records)
        {
            string before = OriginalDependencyPackageBuilder.Hex(prefix, at, width);
            Put(prefix, at, value, width, bigEndian); string after = OriginalDependencyPackageBuilder.Hex(prefix, at, width);
            if (before != after) records.Add(new OriginalStorageEditRecord { MemberId = id, Field = field, Offset = at, BeforeHex = before, AfterHex = after });
        }
        internal static void Put(byte[] data, int at, long value, int width, bool bigEndian)
        { for (int i = 0; i < width; i++) data[at + (bigEndian ? width - i - 1 : i)] = (byte)((ulong)value >> (i * 8)); }
        internal static byte[] Slice(byte[] data, int at, int size)
        { byte[] result = new byte[size]; Buffer.BlockCopy(data, at, result, 0, size); return result; }
        internal static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
        public void Dispose() { File.Reader?.Dispose(); }
    }

    internal sealed class WireCursor
    {
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal readonly byte[] Bytes;
        internal readonly int End;
        internal readonly bool BigEndian;
        internal int Position;
        private readonly int alignmentOrigin;
        internal WireCursor(byte[] data, int start, int end, bool bigEndian, int alignmentOrigin = 0)
        { Bytes = data; Position = start; End = end; BigEndian = bigEndian; this.alignmentOrigin = alignmentOrigin; }
        internal void Skip(long count)
        { PreparedSerializedFile.Require(count >= 0 && count <= End - Position, "Truncated or overflowing serialized span."); Position += (int)count; }
        internal byte Byte() { Skip(1); return Bytes[Position - 1]; }
        internal ulong U64() { return Number(8); }
        internal long I64() { return unchecked((long)Number(8)); }
        internal uint U32() { return (uint)Number(4); }
        internal int I32() { return unchecked((int)Number(4)); }
        private ulong Number(int size)
        {
            int start = Position; Skip(size); ulong value = 0;
            for (int i = 0; i < size; i++) value = (value << 8) | Bytes[start + (BigEndian ? i : size - i - 1)];
            return value;
        }
        internal void Align(int size) { Skip((size - ((Position - alignmentOrigin) % size)) % size); }
        internal int Count(int maximum, int minimumBytes, string kind)
        { int count = I32(); PreparedSerializedFile.Require(count >= 0 && count <= maximum && count <= (End - Position) / minimumBytes, "Invalid or oversized " + kind + " count."); return count; }
        internal string String()
        {
            int start = Position;
            while (Byte() != 0) PreparedSerializedFile.Require(Position - start < 4096, "Metadata identity string exceeds 4096 bytes.");
            PreparedSerializedFile.Require(Position - start <= 4096, "Metadata identity string exceeds 4096 bytes.");
            return Utf8.GetString(Bytes, start, Position - start - 1);
        }
        internal string AlignedString()
        { int count = I32(); PreparedSerializedFile.Require(count >= 0 && count <= 4096, "Stream path exceeds 4096 bytes.");
            int start = Position; Skip(count); string text = Utf8.GetString(Bytes, start, count); Align(4); return text; }
    }
}
