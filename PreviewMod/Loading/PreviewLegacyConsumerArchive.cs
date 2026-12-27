using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace AssetBundlePreview
{
    internal static class PreviewLegacyConsumerArchive
    {
        internal sealed class Result
        {
            internal byte[] Bytes;
            internal string Sha256;
            internal int StreamPathCount;
        }
        internal static Result Create(byte[] bytes, string expectedConsumerSha256, CancellationToken token)
        {
            var result = ShaderConversion.Unity.PreviewNativeConsumerArchive.Create(bytes, expectedConsumerSha256, token);
            return new Result { Bytes = result.CopyBytes(), Sha256 = result.Sha256, StreamPathCount = result.StreamPathCount };
        }
        internal static string Hash(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false)) return Hash(stream);
        }
        internal static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
