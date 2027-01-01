using System;
using System.Collections.Generic;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    internal static class SerializedObjectReader
    {
        private enum ReadMode { Full, ShaderProgramTable, ComponentOwner, NativeAnimationClip }

        internal static AssetTypeValueField ReadObjectTree(this AssetsManager manager,
            AssetsFileInstance assets, AssetFileInfo info, Dictionary<int, AssetTypeTemplateField> memberTemplates = null,
            bool verifyProgramsOnly = false)
            => Read(manager, assets, info, memberTemplates,
                verifyProgramsOnly ? ReadMode.ShaderProgramTable : ReadMode.Full, out _, out _);

        // Return the owner field on a selective read. On fallback, return null and
        // supply the complete component for the caller's ordinary tree cache.
        internal static AssetTypeValueField ReadComponentOwner(this AssetsManager manager,
            AssetsFileInstance assets, AssetFileInfo info, Dictionary<int, AssetTypeTemplateField> memberTemplates,
            out AssetTypeValueField fullTree)
        {
            fullTree = Read(manager, assets, info, memberTemplates, ReadMode.ComponentOwner, out var owner, out _);
            return owner;
        }

        // A nonempty streamedWords segment belongs to the proof-only tree returned here.
        internal static AssetTypeValueField ReadNativeAnimationClip(this AssetsManager manager,
            AssetsFileInstance assets, AssetFileInfo info, Dictionary<int, AssetTypeTemplateField> memberTemplates,
            out ArraySegment<byte> streamedWords)
            => Read(manager, assets, info, memberTemplates, ReadMode.NativeAnimationClip, out _, out streamedWords);

        // AssetsTools.NET 3.0.5 GetBaseField allocates an 80 KiB transfer buffer per
        // object. Read into the bounded snapshot directly, retaining object-relative
        // alignment and releasing the shared reader before interpreting the tree.
        private static AssetTypeValueField Read(AssetsManager manager, AssetsFileInstance assets, AssetFileInfo info,
            Dictionary<int, AssetTypeTemplateField> memberTemplates, ReadMode mode, out AssetTypeValueField owner,
            out ArraySegment<byte> streamedWords)
        {
            owner = null;
            streamedWords = default;
            if (info.IsReplacerPreviewable)
                return manager.GetBaseField(assets, info);

            var file = assets.file;
            AssetTypeTemplateField template;
            // TypeIdOrIndex identifies a type tree only from format 16 onward. Script
            // templates can depend on the object's m_Script, including legacy negative IDs.
            if (memberTemplates != null && file.Header.Version >= 16 && info.Replacer == null
                && info.TypeId >= 0 && info.TypeId != (int)AssetClassID.MonoBehaviour)
            {
                if (!memberTemplates.TryGetValue(info.TypeIdOrIndex, out template))
                {
                    template = manager.GetTemplateBaseField(assets, info);
                    if (template != null) memberTemplates.Add(info.TypeIdOrIndex, template);
                }
            }
            else
            {
                template = manager.GetTemplateBaseField(assets, info);
            }
            var references = manager.GetRefTypeManager(assets);
            long start = info.GetAbsoluteByteOffset(file);
            int length = checked((int)info.ByteSize);
            byte[] bytes;
            lock (assets.LockReader)
            {
                var stream = file.Reader.BaseStream;
                if (start < 0 || start > stream.Length - length)
                    throw new EndOfStreamException("Serialized object extends beyond the member.");
                bytes = new byte[length];
                file.Reader.Position = start;
                for (int offset = 0; offset < length;)
                {
                    int read = stream.Read(bytes, offset, length - offset);
                    if (read == 0) throw new EndOfStreamException("Truncated serialized object.");
                    offset += read;
                }
            }
            using (var snapshot = new MemoryStream(bytes, writable: false))
            {
                var reader = new AssetsFileReader(snapshot);
                if (mode == ReadMode.ShaderProgramTable && !file.Header.Endianness)
                {
                    var table = ShaderVerificationReader.TryReadProgramTable(template, reader, references, bytes);
                    if (table != null) return table;
                }
                else if (mode == ReadMode.ComponentOwner && !file.Header.Endianness && BitConverter.IsLittleEndian
                    && HasOwnerLayout(template, bytes))
                {
                    owner = template.Children[0].MakeValue(reader, references);
                    return null;
                }
                else if (mode == ReadMode.NativeAnimationClip && !file.Header.Endianness && BitConverter.IsLittleEndian
                    && template.Type == "AnimationClip")
                {
                    var clip = StreamedAnimationClipReader.Read(template, reader, references, bytes, out streamedWords);
                    if (clip != null) return clip;
                }
                return template.MakeValue(reader, 0L, references);
            }
        }

        // A leading local or external PPtr is enough to check ownership. Validate
        // the remaining layout too, or malformed components could qualify a prefab.
        private static bool HasOwnerLayout(AssetTypeTemplateField root, byte[] bytes)
        {
            if (root.IsArray || root.ValueType != AssetValueType.None || root.Children.Count < 2) return false;
            var owner = root.Children[0];
            if (owner.Name != "m_GameObject" || owner.Type != "PPtr<GameObject>" || owner.IsArray
                || owner.ValueType != AssetValueType.None || owner.Children.Count != 2
                || owner.Children[0].Name != "m_FileID" || owner.Children[0].ValueType != AssetValueType.Int32
                || owner.Children[1].Name != "m_PathID" || owner.Children[1].ValueType != AssetValueType.Int64)
                return false;
            int offset = 0;
            return SkipField(root, bytes, ref offset) && offset == bytes.Length;
        }

        // Follow AssetsTools.NET 3.0.5 ReadType with object-relative alignment.
        // Walk even the skipped arrays to check their bounds without allocating
        // value fields. Return to the normal reader for any unfamiliar encoding.
        internal static bool SkipField(AssetTypeTemplateField field, byte[] bytes, ref int offset)
        {
            var type = field.ValueType;
            if (field.IsArray || type == AssetValueType.String)
            {
                if (field.IsArray && (type is not (AssetValueType.Array or AssetValueType.ByteArray)
                    || field.Children.Count != 2 ||
                    field.Children[0].ValueType is not (AssetValueType.Int32 or AssetValueType.UInt32))) return false;
                if (bytes.Length - offset < 4) return false;
                int count = BitConverter.ToInt32(bytes, offset);
                offset += 4;
                if (count < 0 || count > bytes.Length - offset) return false;
                if (type == AssetValueType.String || type == AssetValueType.ByteArray)
                    offset += count;
                else
                    for (int i = 0; i < count; ++i)
                        if (!SkipField(field.Children[1], bytes, ref offset)) return false;
            }
            else if (type == AssetValueType.None)
            {
                if (field.Children.Count == 0) return false;
                foreach (var child in field.Children)
                    if (!SkipField(child, bytes, ref offset)) return false;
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
