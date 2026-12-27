using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    internal static class PreviewControlFile
    {
        private const int DefaultControlFileMaximumBytes = 4096;
        internal static JObject Read(string path, int maximumBytes = DefaultControlFileMaximumBytes)
        {
            // Keep the bound even if an editor replaces or grows the file after the size check.
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bytes = new byte[maximumBytes + 1];
                var length = 0;
                while (length < bytes.Length)
                {
                    var count = stream.Read(bytes, length, bytes.Length - length);
                    if (count == 0) break;
                    length += count;
                }
                if (length > maximumBytes) throw new InvalidDataException(Path.GetFileName(path) + " exceeds " + maximumBytes / 1024 + " KiB.");
                var input = new UTF8Encoding(false, true).GetString(bytes, 0, length).TrimStart('\uFEFF');
                return JObject.Parse(input, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            }
        }
    }
}
