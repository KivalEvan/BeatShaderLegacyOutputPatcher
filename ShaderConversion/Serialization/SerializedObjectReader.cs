using System.Collections.Generic;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    internal static class SerializedObjectReader
    {
        // AssetsTools.NET 3.0.5 GetBaseField allocates an 80 KiB transfer buffer per
        // object. Read into the bounded snapshot directly, retaining object-relative
        // alignment and releasing the shared reader before interpreting the tree.
        internal static AssetTypeValueField ReadObjectTree(this AssetsManager manager,
            AssetsFileInstance assets, AssetFileInfo info, Dictionary<int, AssetTypeTemplateField> memberTemplates = null,
            bool verifyProgramsOnly = false)
        {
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
                if (verifyProgramsOnly && !file.Header.Endianness)
                {
                    var table = ShaderVerificationReader.TryReadProgramTable(template, reader, references, bytes);
                    if (table != null) return table;
                }
                return template.MakeValue(reader, 0L, references);
            }
        }
    }
}
