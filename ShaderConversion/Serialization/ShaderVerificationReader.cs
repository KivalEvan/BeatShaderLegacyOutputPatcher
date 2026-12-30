using System;
using System.Collections.Generic;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Only for re-reading our own serialized output. The nonempty, single-platform
    // editor path in ShaderProgramLayout needs the table but no parsed pass values.
    // Anything requiring associations or a proof of absence needs the full tree.
    internal static class ShaderVerificationReader
    {
        internal static AssetTypeValueField TryReadProgramTable(AssetTypeTemplateField template,
            AssetsFileReader reader, RefTypeManager references, byte[] bytes)
        {
            var schema = ShaderSerializationSchema.Recognize(template);
            if (schema == null || schema.IsPlayer || !BitConverter.IsLittleEndian) return null;

            var tree = new AssetTypeValueField
            {
                TemplateField = template, Children = new List<AssetTypeValueField>(template.Children.Count)
            };
            foreach (var field in template.Children)
            {
                if (field.Name != "m_ParsedForm")
                {
                    tree.Children.Add(field.MakeValue(reader, references));
                    continue;
                }

                int offset = checked((int)reader.Position);
                if (!Skip(field, bytes, ref offset)) return null;
                reader.Position = offset;
                tree.Children.Add(new AssetTypeValueField { TemplateField = field, Children = new List<AssetTypeValueField>() });
            }
            if (template.IsAligned) reader.Align();
            if (reader.Position != bytes.Length) return null;

            var platforms = Items(tree, "platforms");
            if (platforms.Count != 1 || Number(platforms[0]) != 4) return null;
            var lengths = Items(tree, "decompressedLengths");
            if (lengths.Count != 1) return null;
            var length = lengths[0];
            if (schema.EntrySize != 8)
            {
                var segments = ShaderFields.Array(length).Children;
                if (segments.Count != 1) return null;
                length = segments[0];
            }
            return Number(length) > 4 ? tree : null;
        }

        // Follow AssetsTools.NET 3.0.5 ReadType with object-relative alignment.
        // Walk even the skipped arrays to check their bounds without allocating
        // value fields. Return to the normal reader for any unfamiliar encoding.
        private static bool Skip(AssetTypeTemplateField field, byte[] bytes, ref int offset)
        {
            var type = field.ValueType;
            if (field.IsArray || type == AssetValueType.String)
            {
                if (field.IsArray && (field.Children.Count != 2 ||
                    field.Children[0].ValueType is not (AssetValueType.Int32 or AssetValueType.UInt32))) return false;
                if (bytes.Length - offset < 4) return false;
                int count = BitConverter.ToInt32(bytes, offset);
                offset += 4;
                if (count < 0 || count > bytes.Length - offset) return false;
                if (type == AssetValueType.String || type == AssetValueType.ByteArray)
                    offset += count;
                else
                    for (int i = 0; i < count; ++i)
                        if (!Skip(field.Children[1], bytes, ref offset)) return false;
            }
            else if (type == AssetValueType.None)
            {
                foreach (var child in field.Children)
                    if (!Skip(child, bytes, ref offset)) return false;
            }
            else
            {
                int width = type switch
                {
                    AssetValueType.Int8 or AssetValueType.UInt8 or AssetValueType.Bool => 1,
                    AssetValueType.Int16 or AssetValueType.UInt16 => 2,
                    AssetValueType.Int32 or AssetValueType.UInt32 or AssetValueType.Float => 4,
                    AssetValueType.Int64 or AssetValueType.UInt64 or AssetValueType.Double => 8,
                    _ => 0
                };
                if (width == 0 || field.Children.Count != 0 || bytes.Length - offset < width) return false;
                offset += width;
            }
            if (field.IsAligned || type == AssetValueType.String) offset = (offset + 3) & ~3;
            return (uint)offset <= bytes.Length;
        }
    }
}
