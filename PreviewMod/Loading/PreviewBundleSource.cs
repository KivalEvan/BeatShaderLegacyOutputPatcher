using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    // A read-only snapshot. Archive bytes never reach the converter or Unity.
    internal sealed class PreviewBundleSource
    {
        internal const int MaximumArchiveBytes = 128 * 1024 * 1024;
        internal const int MaximumEntryCount = 1024;
        internal const int MaximumManifestBytes = 64 * 1024;
        private const int PreviewSourceReadChunkBytes = 65536;
        private const int Sha256InputChunkBytes = 65536;
        internal byte[] BundleBytes { get; private set; }
        internal string SourceSha256 { get; private set; }
        internal string BundleSha256 { get; private set; }
        internal string ArchiveEntry { get; private set; }
        internal bool IsWhacker => ArchiveEntry != null;

        internal PreviewBundleSource ForPreview(byte[] bytes, CancellationToken token)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            return new PreviewBundleSource
            {
                SourceSha256 = SourceSha256, ArchiveEntry = ArchiveEntry,
                BundleBytes = bytes, BundleSha256 = Hash(bytes, token)
            };
        }

        internal static bool HasWhackerExtension(string path)
            => string.Equals(Path.GetExtension(path), ".whacker", StringComparison.OrdinalIgnoreCase);

        // Revalidate cached metadata without allocating another whole source or ZIP entry.
        // An identical complete archive also preserves its previously verified entry identity.
        internal static string HashFile(string path, int maximumBytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
            {
                if (stream.Length > maximumBytes) throw new InvalidDataException("Preview source exceeds the " + maximumBytes + " byte input limit.");
                var expectedLength = stream.Length;
                var buffer = new byte[Sha256InputChunkBytes];
                long total = 0;
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    total += count;
                    if (total > expectedLength) throw new IOException("Preview source changed while being read. Finish copying it and retry.");
                    sha.TransformBlock(buffer, 0, count, null, 0);
                }
                token.ThrowIfCancellationRequested();
                if (total != expectedLength) throw new EndOfStreamException("Preview source was truncated. Finish copying it and retry.");
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        // Null means an unrelated, non-UnityFS file, not a malformed supported input.
        internal static PreviewBundleSource Read(string path, int maximumBytes, CancellationToken token,
            bool allowWhacker = true, string expectedSourceSha256 = null,
            string expectedBundleSha256 = null, string expectedArchiveEntry = null)
        {
            token.ThrowIfCancellationRequested();
            var whacker = allowWhacker && HasWhackerExtension(path);
            var limit = whacker ? Math.Min(maximumBytes, MaximumArchiveBytes) : maximumBytes;
            var before = new FileInfo(path);
            var stamp = before.Length + ":" + before.LastWriteTimeUtc.Ticks;
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > limit) throw new InvalidDataException("Preview source exceeds the " + limit + " byte input limit.");
                var signature = new byte[8];
                var count = stream.Read(signature, 0, signature.Length);
                if (!IsUnityFs(signature) && !whacker)
                {
                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    if (extension == ".bloq" || extension == ".saber" || extension == ".bundle" || PreviewKinds.FromPath(path) != PreviewKind.Asset || count < 8)
                        throw new InvalidDataException("No complete UnityFS header. Finish copying the bundle or replace this malformed file.");
                    return null;
                }
                stream.Position = 0;
                bytes = ReadBounded(stream, stream.Length, limit, "Preview source", token);
            }
            before.Refresh();
            if (stamp != before.Length + ":" + before.LastWriteTimeUtc.Ticks)
                throw new IOException("Preview source changed while being read. Finish copying it and retry.");
            var sourceHash = Hash(bytes, token);
            if (expectedSourceSha256 != null && sourceHash != expectedSourceSha256)
                throw new IOException("Source changed after folder discovery. Waiting for a stable revision; finish copying this file.");
            var source = new PreviewBundleSource { SourceSha256 = sourceHash, BundleBytes = bytes, BundleSha256 = sourceHash };
            if (!IsUnityFs(bytes)) source.ReadWhacker(bytes, limit, token);
            if (expectedBundleSha256 != null && source.BundleSha256 != expectedBundleSha256
                || expectedArchiveEntry != null && source.ArchiveEntry != expectedArchiveEntry)
                throw new IOException("Selected PC bundle changed after discovery. Wait for a fresh folder scan and retry.");
            return source;
        }

        private void ReadWhacker(byte[] archiveBytes, int maximumBundleBytes, CancellationToken token)
        {
            try
            {
                using (var input = new MemoryStream(archiveBytes, false))
                using (var archive = new ZipArchive(input, ZipArchiveMode.Read))
                {
                    if (archive.Entries.Count > MaximumEntryCount)
                        throw new InvalidDataException("Archive exceeds the " + MaximumEntryCount + " entry limit.");
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    ZipArchiveEntry manifest = null;
                    foreach (var entry in archive.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!names.Add(entry.FullName)) throw new InvalidDataException("Duplicate ZIP entry names are not supported.");
                        if (!entry.FullName.EndsWith(".json", StringComparison.Ordinal)) continue;
                        if (manifest != null) throw new InvalidDataException("Multiple JSON manifests are ambiguous; provide exactly one .json entry.");
                        manifest = entry;
                    }
                    if (manifest == null) throw new InvalidDataException("Missing JSON manifest; provide exactly one .json entry.");
                    byte[] manifestBytes;
                    using (var stream = manifest.Open())
                        manifestBytes = ReadBounded(stream, manifest.Length, MaximumManifestBytes, "Whacker manifest", token);
                    JObject json;
                    using (var text = new StringReader(new UTF8Encoding(false, true).GetString(manifestBytes).TrimStart('\uFEFF')))
                    using (var reader = new JsonTextReader(text) { MaxDepth = 32, DateParseHandling = DateParseHandling.None })
                    {
                        json = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                        if (reader.Read()) throw new InvalidDataException("Manifest must contain only one JSON object.");
                    }
                    var config = json["config"];
                    if (config != null && config.Type != JTokenType.Object)
                        throw new InvalidDataException("Manifest config must be an object when supplied.");
                    var legacy = config?["isLegacy"];
                    if (legacy != null && legacy.Type != JTokenType.Boolean)
                        throw new InvalidDataException("Manifest config.isLegacy must be a boolean when supplied.");
                    if ((bool?)legacy == true) throw new InvalidDataException("Legacy whacker packages are not supported; use a non-legacy PC package.");
                    var descriptor = json["descriptor"];
                    if (descriptor != null && descriptor.Type != JTokenType.Null && descriptor.Type != JTokenType.Object)
                        throw new InvalidDataException("Manifest descriptor must be an object or null when supplied.");
                    var pc = json["pcFileName"];
                    if (pc?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)pc) || ((string)pc).IndexOf('\0') >= 0)
                        throw new InvalidDataException("Manifest pcFileName does not name a usable PC bundle. Obtain a package with PC content; Android content is not a fallback.");
                    // Exact, case-sensitive ZIP identity, not a filesystem path. Never extract.
                    var selected = archive.Entries.SingleOrDefault(entry => entry.FullName == (string)pc);
                    if (selected == null) throw new InvalidDataException("Manifest pcFileName has no exact ZIP entry. Obtain a complete PC package; Android content is not a fallback.");
                    using (var stream = selected.Open())
                        BundleBytes = ReadBounded(stream, selected.Length, maximumBundleBytes, "Selected PC bundle", token);
                    if (!IsUnityFs(BundleBytes)) throw new InvalidDataException("Selected PC entry has no complete UnityFS header; replace this malformed PC package.");
                    ArchiveEntry = selected.FullName;
                    BundleSha256 = Hash(BundleBytes, token);
                }
            }
            catch (Exception exception) when (exception is InvalidDataException || exception is JsonException
                || exception is DecoderFallbackException || exception is NotSupportedException)
            {
                throw new InvalidDataException("Cannot read .whacker package: " + exception.Message, exception);
            }
        }

        private static byte[] ReadBounded(Stream stream, long length, int maximumBytes, string role, CancellationToken token)
        {
            if (length < 0 || length > maximumBytes) throw new InvalidDataException(role + " exceeds its " + maximumBytes + " byte limit.");
            var bytes = new byte[checked((int)length)];
            var offset = 0;
            while (offset < bytes.Length)
            {
                token.ThrowIfCancellationRequested();
                var count = stream.Read(bytes, offset, Math.Min(PreviewSourceReadChunkBytes, bytes.Length - offset));
                if (count == 0) throw new EndOfStreamException(role + " was truncated. Finish copying it or replace the malformed file and retry.");
                offset += count;
            }
            token.ThrowIfCancellationRequested();
            if (stream.ReadByte() != -1) throw new InvalidDataException(role + " exceeds its declared length. Finish copying it or replace the malformed file and retry.");
            return bytes;
        }

        private static bool IsUnityFs(byte[] bytes)
            => bytes.Length >= 8 && bytes[0] == 'U' && bytes[1] == 'n' && bytes[2] == 'i' && bytes[3] == 't'
                && bytes[4] == 'y' && bytes[5] == 'F' && bytes[6] == 'S' && bytes[7] == 0;

        private static string Hash(byte[] bytes, CancellationToken token)
        {
            using (var sha = SHA256.Create())
            {
                for (var offset = 0; offset < bytes.Length; offset += Sha256InputChunkBytes)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(bytes, offset, Math.Min(Sha256InputChunkBytes, bytes.Length - offset), null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
