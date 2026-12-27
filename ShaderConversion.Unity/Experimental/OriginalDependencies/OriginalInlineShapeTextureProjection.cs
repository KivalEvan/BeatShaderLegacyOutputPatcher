using System;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Only the private Texture2D's storage location and readability may differ from its authentic source.
    internal static class OriginalInlineShapeTextureProjection
    {
        internal const int Bc1Format = 10;
        internal static byte[] Create(AssetTypeTemplateField template, byte[] source, byte[] resource,
            int offset, int count, bool bigEndian, int maximumBytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var original = Read(template, source, bigEndian, maximumBytes, optionalSource: true);
            var projected = original.Clone();
            var image = ImageArray(projected);
            Require(offset >= 0 && count > 0 && offset <= resource.Length - count,
                "Private inline Shape input exceeds its authenticated resource span.");
            if (count > maximumBytes)
                throw new NotSupportedException("Private inline Shape input exceeds the expanded byte budget.");
            var encoded = new byte[count];
            Buffer.BlockCopy(resource, offset, encoded, 0, count);
            image.AsByteArray = encoded;
            Field(projected, "m_IsReadable").AsBool = true;
            var stream = Field(projected, "m_StreamData");
            Zero(Field(stream, "offset")); Zero(Field(stream, "size")); Field(stream, "path").AsString = "";
            byte[] result = Write(projected, bigEndian, maximumBytes);
            token.ThrowIfCancellationRequested();
            return result;
        }

        internal static byte[] Validate(AssetTypeTemplateField template, byte[] source, byte[] projected,
            bool bigEndian, int maximumBytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var original = Read(template, source, bigEndian, maximumBytes);
            var copy = Read(template, projected, bigEndian, maximumBytes);
            var sourceImage = ImageArray(original); var copyImage = ImageArray(copy);
            var sourceStream = Field(original, "m_StreamData"); var copyStream = Field(copy, "m_StreamData");
            var sourceReadable = Field(original, "m_IsReadable"); var copyReadable = Field(copy, "m_IsReadable");
            Require(sourceReadable.TemplateField.ValueType == AssetValueType.Bool
                && copyReadable.TemplateField.ValueType == AssetValueType.Bool && !sourceReadable.AsBool && copyReadable.AsBool
                && sourceImage.AsByteArray.Length == 0 && Field(sourceStream, "path").AsString.Length != 0,
                "Private inline Shape input lost its authentic unreadable external source.");
            byte[] encoded = copyImage.AsByteArray;
            Require(encoded.Length > 0 && Number(Field(sourceStream, "size")) == (ulong)encoded.Length
                && Number(Field(original, "m_CompleteImageSize")) == (ulong)encoded.Length
                && Number(Field(original, "m_TextureFormat")) == Bc1Format
                && Number(Field(original, "m_ImageCount")) == 1 && Number(Field(original, "m_TextureDimension")) == 2
                && !Field(original, "m_StreamingMipmaps").AsBool,
                "Private inline Shape input is not the complete declared non-streaming BC1 image.");
            int width = checked((int)Number(Field(original, "m_Width"))), height = checked((int)Number(Field(original, "m_Height")));
            Require(width > 0 && height > 0, "Private inline Shape input has invalid dimensions.");
            long bytes = 0; int mips = 0;
            for (int w = width, h = height; ; w = Math.Max(1, w / 2), h = Math.Max(1, h / 2))
            {
                bytes = checked(bytes + Math.Max(1L, (w + 3L) / 4) * Math.Max(1L, (h + 3L) / 4) * 8); mips++;
                if (w == 1 && h == 1) break;
            }
            Require(bytes == encoded.Length && Number(Field(original, "m_MipCount")) == (ulong)mips
                && Number(Field(copyStream, "offset")) == 0 && Number(Field(copyStream, "size")) == 0
                && Field(copyStream, "path").AsString == "",
                "Private inline Shape input lost its exact mip chain or retained external storage.");
            Replace(copy, "m_IsReadable", sourceReadable);
            Replace(copy, "image data", Field(original, "image data"));
            foreach (string name in new[] { "offset", "size", "path" }) Replace(copyStream, name, Field(sourceStream, name));
            Require(Write(copy, bigEndian, maximumBytes).SequenceEqual(source),
                "Private inline Shape input changed metadata outside readability, inline bytes and the three stream fields.");
            token.ThrowIfCancellationRequested();
            return encoded;
        }

        private static AssetTypeValueField Read(AssetTypeTemplateField template, byte[] bytes, bool bigEndian,
            int maximumBytes, bool optionalSource = false)
        {
            using (var reader = new AssetsFileReader(new MemoryStream(bytes, false)) { BigEndian = bigEndian })
            {
                var tree = template.MakeValue(reader);
                bool exact = reader.Position == bytes.Length && Write(tree, bigEndian, maximumBytes).SequenceEqual(bytes);
                if (!exact && optionalSource)
                    throw new NotSupportedException("The authentic Texture2D cannot round-trip its exact embedded schema.");
                Require(exact, "Private inline Shape input cannot round-trip its authentic Texture2D schema.");
                return tree;
            }
        }
        private static byte[] Write(AssetTypeValueField tree, bool bigEndian, int maximumBytes)
        {
            using (var output = new OriginalPreviewBoundedStream(maximumBytes, optionalResourceBudget: true))
            {
                using (var writer = new AssetsFileWriter(output) { BigEndian = bigEndian }) tree.Write(writer);
                return output.ToArray();
            }
        }
        private static AssetTypeValueField ImageArray(AssetTypeValueField tree)
        {
            var image = Field(tree, "image data");
            var array = image.Value != null && image.Value.ValueType == AssetValueType.ByteArray || image.TemplateField.IsArray
                ? image : Field(image, "Array");
            if (array.Value == null || array.Value.ValueType != AssetValueType.ByteArray)
                throw new NotSupportedException("The authentic inline Texture2D image array is outside the exact byte-array writer profile.");
            return array;
        }
        private static AssetTypeValueField Field(AssetTypeValueField tree, string name)
        {
            var matches = tree.Children.Where(child => child.TemplateField.Name == name).ToArray();
            if (matches.Length != 1) throw new NotSupportedException("The authentic Texture2D field is absent or ambiguous: " + name + ".");
            return matches[0];
        }
        private static void Replace(AssetTypeValueField parent, string name, AssetTypeValueField source)
        { var target = Field(parent, name); parent.Children[parent.Children.IndexOf(target)] = source.Clone(); }
        private static ulong Number(AssetTypeValueField field)
        {
            switch (field.TemplateField.ValueType)
            {
                case AssetValueType.UInt64: return field.AsULong;
                case AssetValueType.UInt32: return field.AsUInt;
                case AssetValueType.Int32: Require(field.AsInt >= 0, "Private inline Shape input has a negative metadata word."); return (uint)field.AsInt;
                default: throw new NotSupportedException("The authentic Texture2D integer width is unsupported.");
            }
        }
        private static void Zero(AssetTypeValueField field)
        {
            switch (field.TemplateField.ValueType)
            {
                case AssetValueType.UInt64: field.AsULong = 0; break;
                case AssetValueType.UInt32: field.AsUInt = 0; break;
                case AssetValueType.Int32: field.AsInt = 0; break;
                default: throw new NotSupportedException("The authentic Texture2D stream integer width is unsupported.");
            }
        }
        private static void Require(bool condition, string message) => OriginalContentArchive.Require(condition, message);
    }
}
