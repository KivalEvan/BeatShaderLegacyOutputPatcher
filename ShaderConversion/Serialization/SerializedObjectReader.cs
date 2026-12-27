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
            AssetsFileInstance assets, AssetFileInfo info)
        {
            if (info.IsReplacerPreviewable)
                return manager.GetBaseField(assets, info);

            var template = manager.GetTemplateBaseField(assets, info);
            var references = manager.GetRefTypeManager(assets);
            var file = assets.file;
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
                return template.MakeValue(new AssetsFileReader(snapshot), 0L, references);
        }
    }
}
