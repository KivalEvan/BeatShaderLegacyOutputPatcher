using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    // Opt-in audit transport only. Metadata selection remains FolderDiscovery's reader.
    internal sealed class FolderAuditControl
    {
        internal sealed class Source
        {
            internal string Path, Folder, HoldReason, HoldSourceSha256;
            internal bool InventoryOnly;
        }

        internal const int LogicalPageSize = 16;
        internal const int MaximumBatchItems = 32;
        private const int MaximumManifestBytes = 16 * 1024 * 1024;

        internal string ManifestPath, ManifestSha256, Id, RequestId;
        internal int Offset, Count;
        internal bool AllowTagOnlyConsumerIdentity, FitSaberPairCards, NormalizeDiagnostics;
        internal Source[] Sources;

        internal static FolderAuditControl Read(string directory, string gameDirectory, FolderAuditControl previous)
        {
            var path = System.IO.Path.Combine(directory, "folder-audit.json");
            if (!File.Exists(path)) return null;
            var control = PreviewControlFile.Read(path);
            Fields(control, "manifestPath", "manifestSha256", "requestId", "offset", "count", "allowTagOnlyConsumerIdentity", "fitSaberPairCards", "diagnosticFormat");
            var result = new FolderAuditControl
            {
                ManifestPath = Text(control, "manifestPath"), ManifestSha256 = HashText(control, "manifestSha256"),
                RequestId = Text(control, "requestId"),
                Offset = Integer(control, "offset", 0, LogicalPageSize - 1),
                Count = Integer(control, "count", 1, MaximumBatchItems),
                AllowTagOnlyConsumerIdentity = Boolean(control, "allowTagOnlyConsumerIdentity"),
                FitSaberPairCards = Boolean(control, "fitSaberPairCards"),
                NormalizeDiagnostics = PreviewDiagnosticEvidence.ReadOption(control)
            };
            if (!Regex.IsMatch(result.RequestId, @"\A[A-Za-z0-9_-]{1,16}\z"))
                throw new InvalidDataException("Audit requestId must be 1–16 safe ASCII characters.");
            result.ManifestPath = System.IO.Path.GetFullPath(result.ManifestPath);
            if (previous != null && previous.ManifestPath == result.ManifestPath && previous.ManifestSha256 == result.ManifestSha256)
            {
                result.Id = previous.Id; result.Sources = previous.Sources; return result;
            }
            if (new FileInfo(result.ManifestPath).Length > MaximumManifestBytes)
                throw new InvalidDataException("Audit manifest exceeds16MiB.");
            var bytes = File.ReadAllBytes(result.ManifestPath);
            string actual;
            using (var sha = SHA256.Create()) actual = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            if (bytes.Length > MaximumManifestBytes || actual != result.ManifestSha256)
                throw new InvalidDataException("Audit manifest bytes differ from the requested SHA256.");
            var manifest = JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Fields(manifest, "schema", "id", "pageSize", "files");
            if (Integer(manifest, "schema", 1, 1) != 1 || Integer(manifest, "pageSize", LogicalPageSize, LogicalPageSize) != LogicalPageSize)
                throw new InvalidDataException("Unsupported audit manifest schema/logical page size.");
            result.Id = Text(manifest, "id");
            if (!Regex.IsMatch(result.Id, @"\A[a-f0-9]{12}\z")) throw new InvalidDataException("Audit id must be12 lowercase hexadecimal characters.");
            if (!(manifest["files"] is JArray files) || files.Count == 0)
                throw new InvalidDataException("Audit files must be a nonempty array.");
            var folders = new[] { "CustomNotes", "CustomSabers", "CustomPlatforms", "CustomAvatars", "CustomWalls" };
            result.Sources = files.Cast<JObject>().Select(row =>
            {
                Fields(row, "path", "folder", "inventoryOnly", "holdReason", "holdSourceSha256");
                var source = new Source { Path = Text(row, "path"), Folder = Text(row, "folder") };
                if (!folders.Contains(source.Folder) || System.IO.Path.GetDirectoryName(source.Path) != System.IO.Path.Combine(gameDirectory, source.Folder))
                    throw new InvalidDataException("Audit source must retain an exact direct child path in a supported custom folder.");
                if (row["inventoryOnly"]?.Type != JTokenType.Boolean) throw new InvalidDataException("Audit inventoryOnly must be a boolean.");
                source.InventoryOnly = (bool)row["inventoryOnly"];
                if (row["holdReason"] != null)
                {
                    source.HoldReason = Text(row, "holdReason"); source.HoldSourceSha256 = HashText(row, "holdSourceSha256");
                    if (source.InventoryOnly) throw new InvalidDataException("An inventory-only source cannot carry a native audit hold.");
                }
                else if (row["holdSourceSha256"] != null) throw new InvalidDataException("A hold SHA256 requires its reason.");
                return source;
            }).ToArray();
            if (result.Sources.Select(source => source.Path).Distinct(StringComparer.Ordinal).Count() != result.Sources.Length
                || !result.Sources.Select(source => source.Path).SequenceEqual(result.Sources.OrderBy(source => source.Folder, StringComparer.Ordinal)
                    .ThenBy(source => source.Path, StringComparer.Ordinal).Select(source => source.Path)))
                throw new InvalidDataException("Audit paths must be unique and retain folder/path ordinal ordering.");
            return result;
        }

        internal string GalleryId(int page) => $"audit-{Id}-p{page:D3}-o{Offset:D2}-n{Count:D2}-{RequestId}";
        private static void Fields(JObject value, params string[] allowed)
        { if (value.Properties().Any(property => !allowed.Contains(property.Name))) throw new InvalidDataException("Unknown audit field."); }
        private static string Text(JObject value, string name)
        { if (value[name]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)value[name])) throw new InvalidDataException("Missing audit string: " + name); return (string)value[name]; }
        private static string HashText(JObject value, string name)
        { var text = Text(value, name); if (!Regex.IsMatch(text, @"\A[a-f0-9]{64}\z")) throw new InvalidDataException("Invalid audit SHA256: " + name); return text; }
        private static bool Boolean(JObject value, string name)
        { if (value[name] == null) return false; if (value[name].Type != JTokenType.Boolean) throw new InvalidDataException("Audit " + name + " must be a boolean."); return (bool)value[name]; }
        private static int Integer(JObject value, string name, int minimum, int maximum)
        { if (value[name]?.Type != JTokenType.Integer || (double)value[name] < minimum || (double)value[name] > maximum) throw new InvalidDataException("Invalid audit integer: " + name); return (int)value[name]; }
    }
}
