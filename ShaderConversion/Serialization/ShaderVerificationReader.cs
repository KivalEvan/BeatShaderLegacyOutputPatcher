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
                if (!SerializedObjectReader.SkipField(field, bytes, ref offset)) return null;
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
    }
}
