using System;
using System.Text;
using AssetsTools.NET;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Walk authentic final trees without expanding primitive arrays into managed value-field objects.
    // This establishes complete stream coverage, and optional graph pointer coverage, without materializing buffers.
    internal static class OriginalContentStreamReader
    {
        // Optional primitive-array observations use absolute source byte indices and an exclusive end,
        // after the complete count/width span has passed bounds checks.
        internal static void Scan(byte[] bytes, int offset, int size, bool bigEndian, AssetTypeTemplateField template,
            int ownerClassId, int fieldBudget, Action<string, string, ulong, uint> stream, Action<string, string, int, long> pointer = null,
            Action<string, AssetTypeTemplateField, int, int, int> primitiveArray = null,
            Action<string, AssetTypeTemplateField, int, int> primitiveScalar = null,
            Action<string, AssetTypeTemplateField, int, int> fieldSpan = null)
        {
            string resourceField = ownerClassId == 83 ? "m_Resource" : ownerClassId == 329 ? "m_ExternalResources" : null;
            string resourceOwner = ownerClassId == 83 ? "AudioClip" : "VideoClip";
            if (resourceField != null && template.Children.FindAll(child => child.Name == resourceField).Count != 0)
                OriginalContentArchive.Require(template.Type == resourceOwner && template.Children.FindAll(child => child.Name == resourceField).Count == 1
                    && template.Children.Find(child => child.Name == resourceField).Type == "StreamedResource",
                    "Final " + resourceOwner + " requires its authentic root " + resourceField + " StreamedResource schema.");
            var cursor = new Cursor(bytes, offset, size, bigEndian);
            Walk(template, cursor, ref fieldBudget, 0, stream, pointer, "", ownerClassId, template.Type, primitiveArray, primitiveScalar, fieldSpan);
            OriginalContentArchive.Require(cursor.At == cursor.End, "Authentic tree did not consume its complete final object.");
        }
        private static void Walk(AssetTypeTemplateField t, Cursor c, ref int budget, int depth, Action<string, string, ulong, uint> stream,
            Action<string, string, int, long> pointer, string field, int ownerClassId, string ownerType,
            Action<string, AssetTypeTemplateField, int, int, int> primitiveArray,
            Action<string, AssetTypeTemplateField, int, int> primitiveScalar,
            Action<string, AssetTypeTemplateField, int, int> fieldSpan)
        {
            int fieldStart = c.At;
            OriginalContentArchive.Require(--budget >= 0 && depth <= 64, "Final object exceeds the field/depth inspection budget.");
            if (pointer != null && t.Type.StartsWith("PPtr<", StringComparison.Ordinal))
            {
                OriginalContentArchive.Require(t.Type.EndsWith(">", StringComparison.Ordinal) && t.Children.Count == 2 &&
                    t.Children[0].Name == "m_FileID" && t.Children[0].ValueType == AssetValueType.Int32 &&
                    t.Children[1].Name == "m_PathID" && t.Children[1].ValueType == AssetValueType.Int64, "Unsupported final pointer schema.");
                int fileId = unchecked((int)c.Number(4)); Align(t.Children[0], c);
                long pathId = unchecked((long)c.Number(8)); Align(t.Children[1], c);
                pointer(field, t.Type.Substring(5, t.Type.Length - 6), fileId, pathId);
            }
            else if (t.Type == "StreamingInfo")
            {
                OriginalContentArchive.Require(t.Children.Count == 3 && t.Children[0].Name == "offset" && t.Children[1].Name == "size" &&
                    t.Children[2].Name == "path" && (t.Children[0].ValueType == AssetValueType.UInt32 || t.Children[0].ValueType == AssetValueType.UInt64) &&
                    t.Children[1].ValueType == AssetValueType.UInt32 && t.Children[2].ValueType == AssetValueType.String, "Unsupported final StreamingInfo schema.");
                ulong offset = c.Number(t.Children[0].ValueType == AssetValueType.UInt64 ? 8 : 4); Align(t.Children[0], c);
                uint size = checked((uint)c.Number(4)); Align(t.Children[1], c);
                string path = c.Path(); Align(t.Children[2], c);
                if (path.Length != 0 || size != 0)
                {
                    if (depth != 1 || t.Name != "m_StreamData") throw new NotSupportedException("Only original root m_StreamData stream references are supported.");
                    stream("m_StreamData.path", path, offset, size);
                }
            }
            else if (t.Type == "StreamedResource")
            {
                OriginalContentArchive.Require(depth == 1 && ((ownerClassId == 83 && ownerType == "AudioClip" && t.Name == "m_Resource")
                        || (ownerClassId == 329 && ownerType == "VideoClip" && t.Name == "m_ExternalResources"))
                    && !t.IsArray && t.Children.Count == 3 && t.Children[0].Name == "m_Source" && t.Children[0].Type == "string"
                    && t.Children[0].ValueType == AssetValueType.String && !t.Children[0].IsArray
                    && t.Children[1].Name == "m_Offset" && t.Children[1].ValueType == AssetValueType.UInt64
                    && !t.Children[1].IsArray && t.Children[1].Children.Count == 0
                    && t.Children[2].Name == "m_Size" && t.Children[2].ValueType == AssetValueType.UInt64
                    && !t.Children[2].IsArray && t.Children[2].Children.Count == 0,
                    "Unsupported final StreamedResource owner or schema.");
                string path = c.Path(); Align(t.Children[0], c);
                ulong offset = c.Number(8); Align(t.Children[1], c);
                ulong length = c.Number(8); Align(t.Children[2], c);
                OriginalContentArchive.Require(length <= uint.MaxValue, "Final StreamedResource length exceeds the bounded UInt32 stream binding profile.");
                uint size = checked((uint)length);
                if (path.Length != 0 || size != 0) stream(t.Name + ".m_Source", path, offset, size);
            }
            else if (t.IsArray)
            {
                OriginalContentArchive.Require(t.Children.Count == 2, "Unsupported final array schema.");
                int countAt = c.At;
                int count = checked((int)c.Number(4)); var element = t.Children[1]; int width = FixedWidth(element, depth + 1);
                // The serialized array size is also an authentic scalar template field.
                primitiveScalar?.Invoke(field + "/" + t.Children[0].Name, t.Children[0], countAt, c.At);
                if (width != 0)
                {
                    int firstData = c.At;
                    c.Skip(checked((long)count * width));
                    primitiveArray?.Invoke(field, element, firstData, c.At, count);
                }
                else
                {
                    OriginalContentArchive.Require(count <= budget, "Final complex array exceeds the field inspection budget.");
                    for (int i = 0; i < count; i++) Walk(element, c, ref budget, depth + 1, stream, pointer,
                        pointer == null && primitiveArray == null && primitiveScalar == null && fieldSpan == null ? "" : field + "/" + i,
                        ownerClassId, ownerType, primitiveArray, primitiveScalar, fieldSpan);
                }
            }
            else if (t.ValueType == AssetValueType.String) { c.Skip(checked((int)c.Number(4))); c.Align(); }
            else if (t.ValueType == AssetValueType.None)
            {
                OriginalContentArchive.Require(t.Children.Count != 0, "Unsupported final zero-width field.");
                foreach (var child in t.Children) Walk(child, c, ref budget, depth + 1, stream, pointer,
                    pointer == null && primitiveArray == null && primitiveScalar == null && fieldSpan == null ? "" : field + "/" + child.Name,
                    ownerClassId, ownerType, primitiveArray, primitiveScalar, fieldSpan);
            }
            else
            {
                int width = Width(t.ValueType);
                OriginalContentArchive.Require(width != 0 && t.Children.Count == 0, "Unsupported final primitive field.");
                int start = c.At; c.Skip(width);
                primitiveScalar?.Invoke(field, t, start, c.At);
            }
            Align(t, c);
            fieldSpan?.Invoke(field, t, fieldStart, c.At);
        }
        // Original meshes can contain large arrays of unaligned vectors and other fixed primitive
        // structs. Their raw spans carry no references to inspect; do not spend the field budget
        // visiting each scalar. Alignment, variable fields and every pointer/stream still use Walk.
        private static int FixedWidth(AssetTypeTemplateField type, int depth)
        {
            if (depth > 64 || type.IsAligned || type.IsArray || type.ValueType == AssetValueType.String
                || type.Type.StartsWith("PPtr<", StringComparison.Ordinal) || type.Type == "StreamingInfo") return 0;
            int primitive = Width(type.ValueType);
            if (primitive != 0) return type.Children.Count == 0 ? primitive : 0;
            if (type.ValueType != AssetValueType.None || type.Children.Count == 0) return 0;
            int width = 0;
            foreach (var child in type.Children)
            {
                int childWidth = FixedWidth(child, depth + 1);
                if (childWidth == 0) return 0;
                width = checked(width + childWidth);
            }
            return width;
        }
        private static int Width(AssetValueType type)
        {
            switch (type)
            {
                case AssetValueType.Int8: case AssetValueType.UInt8: case AssetValueType.Bool: return 1;
                case AssetValueType.Int16: case AssetValueType.UInt16: return 2;
                case AssetValueType.Int32: case AssetValueType.UInt32: case AssetValueType.Float: return 4;
                case AssetValueType.Int64: case AssetValueType.UInt64: case AssetValueType.Double: return 8;
                default: return 0;
            }
        }
        private static void Align(AssetTypeTemplateField t, Cursor c) { if (t.IsAligned) c.Align(); }
        private sealed class Cursor
        {
            private readonly byte[] bytes;
            private readonly int origin;
            private readonly bool bigEndian;
            internal int At;
            internal readonly int End;
            internal Cursor(byte[] bytes, int offset, int size, bool bigEndian)
            {
                this.bytes = bytes; At = origin = offset; End = checked(offset + size); this.bigEndian = bigEndian;
                OriginalContentArchive.Require(offset >= 0 && size >= 0 && End <= bytes.Length, "Final object is outside member bounds.");
            }
            internal void Skip(long count)
            {
                OriginalContentArchive.Require(count >= 0 && count <= End - At, "Truncated final object."); At += (int)count;
            }
            internal ulong Number(int width)
            {
                int start = At; Skip(width); ulong value = 0;
                for (int i = 0; i < width; i++) value = (value << 8) | bytes[start + (bigEndian ? i : width - i - 1)];
                return value;
            }
            internal void Align() => Skip((4 - ((At - origin) & 3)) & 3);
            internal string Path()
            {
                int length = checked((int)Number(4));
                OriginalContentArchive.Require(length <= 4096, "Stream path exceeds the bounded native join profile.");
                int start = At; Skip(length); string text = new UTF8Encoding(false, true).GetString(bytes, start, length); Align(); return text;
            }
        }
    }
}
