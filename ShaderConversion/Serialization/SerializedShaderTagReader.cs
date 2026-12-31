using System;
using System.Collections.Generic;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class SerializedShaderTagReader
    {
        private enum Part { Shader, ParsedForm, SubShaders, SubShader, Passes, Pass, PassState, SubShaderTags, PassTags }

        // The caller publishes the collected keys only after a complete, bounded read.
        internal static bool TryRead(AssetsManager manager, AssetsFileInstance assets, AssetFileInfo info, List<string> keys)
        {
            var file = assets.file;
            if (info.Replacer != null || file.Header.Version < 16 || file.Header.Endianness || !BitConverter.IsLittleEndian)
                return false;

            var template = manager.GetTemplateBaseField(assets, info);
            try
            {
                if (template == null || ShaderSerializationSchema.Recognize(template) == null) return false;
            }
            catch (ShaderValidationException) { return false; }

            var references = manager.GetRefTypeManager(assets);
            byte[] bytes;
            try
            {
                lock (assets.LockReader)
                    bytes = BundleScriptStripper.ObjectSpan.Read(file, info).Copy();
            }
            catch (IOException) { return false; }
            catch (InvalidDataException) { return false; }

            using var snapshot = new MemoryStream(bytes, writable: false);
            var reader = new AssetsFileReader(snapshot);
            var passKeys = new List<string>();
            int offset = 0;
            try { return Visit(template, Part.Shader) && offset == bytes.Length; }
            catch (ShaderValidationException) { return false; }

            bool Visit(AssetTypeTemplateField field, Part part)
            {
                switch (part)
                {
                    case Part.Shader: return VisitFields(field, "m_ParsedForm", Part.ParsedForm);
                    case Part.ParsedForm: return VisitFields(field, "m_SubShaders", Part.SubShaders);
                    case Part.SubShaders: return VisitFields(field, "Array", Part.SubShader);
                    case Part.Passes: return VisitFields(field, "Array", Part.Pass);
                    case Part.Pass: return VisitFields(field, "m_State", Part.PassState);
                    case Part.PassState: return VisitFields(field, "m_Tags", Part.PassTags);
                    case Part.SubShader:
                        if (!VisitFields(field, "m_Tags", Part.SubShaderTags, "m_Passes", Part.Passes)) return false;
                        // The value-tree inventory visits subshader keys before pass keys, in either serialized field order.
                        keys.AddRange(passKeys);
                        passKeys.Clear();
                        return true;
                    case Part.SubShaderTags: return ReadTags(field, keys);
                    case Part.PassTags: return ReadTags(field, passKeys);
                    default: return false;
                }
            }

            bool VisitFields(AssetTypeTemplateField field, string name, Part part,
                string otherName = null, Part otherPart = default)
            {
                if (field.IsArray || field.ValueType != AssetValueType.None) return false;
                bool found = false, otherFound = otherName == null;
                foreach (var child in field.Children)
                {
                    if (child.Name == name)
                    {
                        if (found || !(name == "Array" ? VisitArray(child, part) : Visit(child, part))) return false;
                        found = true;
                    }
                    else if (child.Name == otherName)
                    {
                        if (otherFound || !Visit(child, otherPart)) return false;
                        otherFound = true;
                    }
                    else if (!SerializedObjectReader.SkipField(child, bytes, ref offset)) return false;
                }
                return found && otherFound && Align(field);
            }

            bool VisitArray(AssetTypeTemplateField field, Part element)
            {
                if (!field.IsArray || field.ValueType != AssetValueType.Array || field.Children.Count != 2
                    || field.Children[0].ValueType is not (AssetValueType.Int32 or AssetValueType.UInt32)
                    || bytes.Length - offset < sizeof(int)) return false;
                int count = BitConverter.ToInt32(bytes, offset);
                offset += sizeof(int);
                if (count < 0 || count > bytes.Length - offset) return false;
                for (int i = 0; i < count; i++)
                    if (!Visit(field.Children[1], element)) return false;
                return Align(field);
            }

            bool ReadTags(AssetTypeTemplateField field, List<string> destination)
            {
                int start = offset;
                if (!SerializedObjectReader.SkipField(field, bytes, ref offset)) return false;
                var tags = field.MakeValue(reader, start, references);
                if (reader.Position != offset) return false;
                foreach (var pair in Items(tags, "tags")) destination.Add(Text(pair, "first"));
                return true;
            }

            bool Align(AssetTypeTemplateField field)
            {
                if (field.IsAligned) offset = (offset + 3) & ~3;
                return (uint)offset <= bytes.Length;
            }
        }
    }
}
