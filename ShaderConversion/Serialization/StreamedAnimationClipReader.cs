using System;
using System.Collections.Generic;
using AssetsTools.NET;

namespace ShaderConversion
{
    internal static class StreamedAnimationClipReader
    {
        private const int MinimumStreamedWords = 1024;
        private static readonly string[] StreamedArrayPath = { "m_MuscleClip", "m_Clip", "data", "m_StreamedClip", "data", "Array" };

        internal static AssetTypeValueField Read(AssetTypeTemplateField template, AssetsFileReader reader,
            RefTypeManager references, byte[] bytes, out ArraySegment<byte> streamedWords)
        {
            streamedWords = default;
            var clip = ReadField(template, reader, references, bytes, 0, ref streamedWords);
            if (streamedWords.Array == null || reader.Position == bytes.Length) return clip;

            // Keep the ordinary reader's behavior for layouts with trailing padding or unread data.
            streamedWords = default;
            return null;
        }

        private static AssetTypeValueField ReadField(AssetTypeTemplateField field, AssetsFileReader reader,
            RefTypeManager references, byte[] bytes, int depth, ref ArraySegment<byte> streamedWords)
        {
            if (depth == StreamedArrayPath.Length)
            {
                if (IsStreamedWordArray(field) && reader.Position <= bytes.Length - sizeof(int)
                    && (reader.Position & 3) == 0)
                {
                    int offset = (int)reader.Position;
                    int count = BitConverter.ToInt32(bytes, offset);
                    offset += sizeof(int);
                    if (count >= MinimumStreamedWords && count <= (bytes.Length - offset) / sizeof(uint))
                    {
                        int length = count * sizeof(uint);
                        reader.Position = offset + length;
                        if (field.IsAligned) reader.Align();
                        streamedWords = new ArraySegment<byte>(bytes, offset, length);
                        return new AssetTypeValueField
                        {
                            TemplateField = field,
                            Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(count)),
                            Children = new List<AssetTypeValueField>()
                        };
                    }
                }
                return field.MakeValue(reader, references);
            }

            if (field.IsArray || field.ValueType != AssetValueType.None || field.Type == null
                || field.Type.StartsWith("PPtr<", StringComparison.Ordinal)) return field.MakeValue(reader, references);

            AssetTypeTemplateField projectedChild = null;
            string childName = StreamedArrayPath[depth];
            foreach (var child in field.Children)
            {
                if (child.Name != childName) continue;
                if (projectedChild != null) return field.MakeValue(reader, references);
                projectedChild = child;
            }
            if (projectedChild == null) return field.MakeValue(reader, references);

            // Match AssetsTools.NET's compound field read and object-relative alignment.
            // Leave every sibling to the regular deserializer, including pointer fields.
            var children = new List<AssetTypeValueField>(field.Children.Count);
            foreach (var child in field.Children)
                children.Add(ReferenceEquals(child, projectedChild)
                    ? ReadField(child, reader, references, bytes, depth + 1, ref streamedWords)
                    : child.MakeValue(reader, references));
            if (field.IsAligned) reader.Align();
            return new AssetTypeValueField { TemplateField = field, Children = children };
        }

        private static bool IsStreamedWordArray(AssetTypeTemplateField field)
        {
            if (field.Type != "Array" || !field.IsArray || field.ValueType != AssetValueType.Array
                || field.Children.Count != 2) return false;
            var size = field.Children[0];
            var word = field.Children[1];
            return size.Name == "size" && size.ValueType == AssetValueType.Int32 && !size.IsArray && size.Children.Count == 0
                && word.Name == "data" && word.Type == "unsigned int" && word.ValueType == AssetValueType.UInt32
                && !word.IsArray && !word.IsAligned && word.Children.Count == 0;
        }
    }
}
