using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AssetBundlePreview
{
    // Only the scanner task owns this state. No Unity object access or input mutation occurs here.
    internal sealed class FolderDiscovery : IDisposable
    {
        internal const int DefaultPageSize = 32;
        internal int PageSize { get; }
        private readonly string layout;
        internal const int MaximumFileBytes = 128 * 1024 * 1024;
        private const long MaximumDecodedBytes = 256L * 1024 * 1024;
        private const int MetadataInspectionBudgetMilliseconds = 250;
        private const int DirectoryEntriesPerScanSlice = 256;
        private const int MaximumOffPageMetadataItemsPerSlice = 2;
        private const int PeriodicBundleRevalidationIntervalSeconds = 30;
        private const int FailedBundleRetryIntervalSeconds = 10;
        private const int FolderInventoryWriterBufferCharacters = 65536;
        private const int MaximumPrefabHierarchyPathDepth = 128;
        private const int MaximumVisitedPrefabTransforms = 65536;

        private readonly string gameDirectory;
        private readonly string stateDirectory;
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly string[] folders = { "CustomNotes", "CustomSabers", "CustomPlatforms", "CustomAvatars", "CustomWalls" };
        private readonly Dictionary<string, string> folderStates = new Dictionary<string, string>();
        private readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        private IEnumerator<string> enumeration;
        private int folderIndex;
        private bool sweepStarted;
        private int scan;
        private bool initialSweepComplete;
        private long revision;
        private int page;
        private string pageError;
        private FolderAuditControl audit;

        private sealed class Entry
        {
            internal string Path, Folder, Stamp, Hash, BundleHash, ArchiveEntry, Error, State;
            internal GalleryItem Item;
            internal int ObservedScan;
            internal long ContentRevision;
            internal DateTime RetryAfter;
        }

        internal sealed class Snapshot
        {
            internal GalleryRequest Request;
            internal string Fingerprint;
            internal JObject Inventory;
            internal bool PageReady, MoreWork;
            internal bool ParsedMetadata;
            internal int RequestedPage;
            internal Dictionary<string, long> ContentRevisions, SelectedRevisions;
        }

        internal FolderDiscovery(string gameDirectory, string stateDirectory, int pageSize = DefaultPageSize, string layout = "arc")
        {
            this.gameDirectory = gameDirectory;
            this.stateDirectory = stateDirectory;
            PageSize = pageSize;
            this.layout = layout;
        }

        internal Snapshot Scan(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            scan++;
            var nextAudit = FolderAuditControl.Read(stateDirectory, gameDirectory, audit);
            if (nextAudit != null && PageSize != FolderAuditControl.LogicalPageSize)
                throw new InvalidDataException("Frozen folder audits require the original16-item logical page profile.");
            if (nextAudit?.FitSaberPairCards == true && layout != "compact")
                throw new InvalidDataException("fitSaberPairCards requires the compact gallery layout.");
            if (nextAudit?.ManifestSha256 != audit?.ManifestSha256)
            {
                enumeration?.Dispose(); enumeration = null; entries.Clear(); folderStates.Clear();
                sweepStarted = false; initialSweepComplete = false;
                if (nextAudit != null)
                {
                    foreach (var source in nextAudit.Sources)
                        entries.Add(source.Path, new Entry { Path = source.Path, Folder = source.Folder,
                            State = source.InventoryOnly ? "ignored" : "pending", ObservedScan = scan });
                    foreach (var folder in folders) folderStates[folder] = "frozen audit membership";
                    initialSweepComplete = true;
                }
            }
            audit = nextAudit;
            ReadPage();
            if (audit != null)
            {
                // Freeze membership, not source content. Observe and resolve only this
                // physical batch through the unchanged discovery/selection reader.
                var selected = SelectPage().Selected;
                foreach (var entry in selected) Observe(entry.Path, entry.Folder);
                var parsed = false;
                var auditBudget = Stopwatch.StartNew();
                foreach (var entry in selected.Where(CanInspect))
                {
                    if (auditBudget.ElapsedMilliseconds >= MetadataInspectionBudgetMilliseconds) break;
                    parsed |= Inspect(entry, token);
                }
                var frozen = SnapshotNow(); frozen.ParsedMetadata = parsed; return frozen;
            }
            // A rolling sweep bounds directory IO even for very large collections.
            var remaining = DirectoryEntriesPerScanSlice;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                if (!sweepStarted) { sweepStarted = true; seen.Clear(); folderIndex = 0; }
                if (folderIndex >= folders.Length)
                {
                    // Preserve known files in unreadable directories; disappearance is not established there.
                    foreach (var old in entries.Values.Where(entry => !seen.Contains(entry.Path)
                        && folderStates[entry.Folder] != "unreadable").ToArray()) entries.Remove(old.Path);
                    sweepStarted = false;
                    initialSweepComplete = true;
                    break;
                }
                var folder = folders[folderIndex];
                var directory = Path.Combine(gameDirectory, folder);
                try
                {
                    if (enumeration == null)
                    {
                        if (!Directory.Exists(directory))
                        {
                            // Directory.Exists also returns false for access failures; GetAttributes distinguishes them.
                            try { File.GetAttributes(directory); }
                            catch (DirectoryNotFoundException) { folderStates[folder] = "missing"; folderIndex++; continue; }
                            catch (FileNotFoundException) { folderStates[folder] = "missing"; folderIndex++; continue; }
                        }
                        enumeration = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly).GetEnumerator();
                        folderStates[folder] = "empty";
                    }
                    if (!enumeration.MoveNext()) { enumeration.Dispose(); enumeration = null; folderIndex++; continue; }
                    remaining--;
                    folderStates[folder] = "available";
                    var rawPath = enumeration.Current;
                    string path;
                    try { path = Path.GetFullPath(rawPath); }
                    catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException)
                    {
                        seen.Add(rawPath);
                        if (!entries.TryGetValue(rawPath, out var invalid))
                            entries.Add(rawPath, invalid = new Entry { Path = rawPath, Folder = folder });
                        MarkUnreadable(invalid, "Cannot use this filename on the game platform: " + exception.Message
                            + ". Check filename support and the game's launch locale; the original path is retained and the file is unchanged.");
                        continue;
                    }
                    // SnapshotNow deduplicates verified bundle bytes across directory links and copies.
                    if (!seen.Add(path)) continue;
                    Observe(path, folder);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException
                    || exception is ArgumentException || exception is NotSupportedException)
                {
                    folderStates[folder] = "unreadable";
                    enumeration?.Dispose(); enumeration = null; folderIndex++;
                    foreach (var entry in entries.Values.Where(entry => entry.Folder == folder))
                    {
                        MarkUnreadable(entry, "Cannot enumerate " + directory + ": " + exception.Message + ". Check directory permissions and filename support.");
                    }
                }
            }

            // Settle the first listing before clamping a requested page. Metadata uses the
            // very same ordering/deduplication as snapshots, not a separate global queue.
            var inspected = new HashSet<string>(StringComparer.Ordinal);
            var parsedMetadata = false;
            var budget = Stopwatch.StartNew();
            if (initialSweepComplete)
            {
                while (inspected.Count < PageSize && budget.ElapsedMilliseconds < MetadataInspectionBudgetMilliseconds)
                {
                    var entry = SelectPage().Selected.Where(candidate => !inspected.Contains(candidate.Path) && CanInspect(candidate))
                        .OrderBy(candidate => candidate.State == "pending" ? 0 : 1).ThenBy(candidate => candidate.RetryAfter).FirstOrDefault();
                    if (entry == null) break;
                    token.ThrowIfCancellationRequested();
                    parsedMetadata |= Inspect(entry, token);
                    inspected.Add(entry.Path);
                }
                // Off-page work stays serial and capped. A single parse can exceed the
                // soft time budget; size/decompression limits and cancellation still apply.
                foreach (var entry in entries.Values.Where(candidate => !inspected.Contains(candidate.Path) && CanInspect(candidate))
                    .OrderBy(candidate => candidate.State == "pending" ? 0 : 1).ThenBy(candidate => candidate.RetryAfter)
                    .ThenBy(candidate => candidate.Path, StringComparer.Ordinal).Take(MaximumOffPageMetadataItemsPerSlice).ToArray())
                {
                    if (budget.ElapsedMilliseconds >= MetadataInspectionBudgetMilliseconds) break;
                    token.ThrowIfCancellationRequested();
                    parsedMetadata |= Inspect(entry, token);
                }
            }
            var snapshot = SnapshotNow();
            snapshot.ParsedMetadata = parsedMetadata;
            return snapshot;
        }

        private bool CanInspect(Entry entry) => entry.State == "pending" && entry.ObservedScan < scan
            || (entry.State == "error" || entry.State == "ready" || entry.State == "ignored") && entry.RetryAfter <= DateTime.UtcNow;

        private static void MarkUnreadable(Entry entry, string error)
        {
            if (entry.State != "unreadable" || entry.Error != error) entry.ContentRevision++;
            entry.State = "unreadable"; entry.Item = null; entry.Error = error;
        }

        private void Observe(string path, string folder)
        {
            if (!entries.TryGetValue(path, out var entry))
            {
                entry = new Entry { Path = path, Folder = folder, State = "pending" };
                entries.Add(path, entry);
            }
            try
            {
                var info = new FileInfo(path);
                var stamp = info.Length + ":" + info.LastWriteTimeUtc.Ticks;
                if (entry.Stamp == stamp && entry.State != "unreadable") return;
                if (entry.Stamp != null || entry.State == "unreadable") entry.ContentRevision++;
                entry.Stamp = stamp; entry.ObservedScan = scan; entry.State = "pending";
                entry.Item = null; entry.Hash = null; entry.BundleHash = null; entry.ArchiveEntry = null;
                entry.Error = null;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException
                || exception is ArgumentException || exception is NotSupportedException)
            {
                MarkUnreadable(entry, "Cannot stat file: " + exception.Message + ". Check filename support, file permissions or finish copying it.");
            }
        }

        private bool Inspect(Entry entry, CancellationToken token)
        {
            var previousHash = entry.Hash;
            var previousState = entry.State;
            var previousItem = entry.Item;
            var previousBundleHash = entry.BundleHash;
            var previousArchiveEntry = entry.ArchiveEntry;
            var parsedMetadata = false;
            try
            {
                entry.Item = null;
                entry.Hash = null;
                entry.BundleHash = null;
                entry.ArchiveEntry = null;
                var info = new FileInfo(entry.Path);
                if (info.Length > MaximumFileBytes) throw new InvalidDataException("Bundle exceeds the preview's 128 MiB input limit. Use a smaller bundle.");
                var before = info.Length + ":" + info.LastWriteTimeUtc.Ticks;
                if (before != entry.Stamp) { Observe(entry.Path, entry.Folder); return false; }
                if (previousState == "ready" && previousItem != null && previousHash != null && previousBundleHash != null
                    && PreviewBundleSource.HashFile(entry.Path, MaximumFileBytes, token) == previousHash)
                {
                    info.Refresh();
                    if (entry.Stamp != info.Length + ":" + info.LastWriteTimeUtc.Ticks) { Observe(entry.Path, entry.Folder); return false; }
                    entry.Hash = previousHash; entry.BundleHash = previousBundleHash; entry.ArchiveEntry = previousArchiveEntry;
                    entry.Item = previousItem;
                    entry.RetryAfter = DateTime.UtcNow.AddSeconds(PeriodicBundleRevalidationIntervalSeconds);
                    return false;
                }
                var source = PreviewBundleSource.Read(entry.Path, MaximumFileBytes, token, entry.Folder == "CustomSabers");
                if (source == null)
                {
                    entry.State = "ignored"; entry.Error = "Not a UnityFS bundle or a .whacker package in CustomSabers.";
                    entry.RetryAfter = DateTime.UtcNow.AddSeconds(PeriodicBundleRevalidationIntervalSeconds); return false;
                }
                info.Refresh();
                if (entry.Stamp != info.Length + ":" + info.LastWriteTimeUtc.Ticks) { Observe(entry.Path, entry.Folder); return false; }
                entry.Hash = source.SourceSha256;
                entry.BundleHash = source.BundleSha256;
                entry.ArchiveEntry = source.ArchiveEntry;
                // Full content revalidation still detects same-size/timestamp replacements.
                // Identical bytes need no second metadata unpack or prefab traversal.
                if (previousState == "ready" && previousItem != null
                    && previousHash == entry.Hash && previousBundleHash == entry.BundleHash
                    && previousArchiveEntry == entry.ArchiveEntry) entry.Item = previousItem;
                else
                {
                    parsedMetadata = true;
                    entry.Item = ReadPrefab(source, entry.Path, token, kind: PreviewKinds.FromDiscoveredFile(entry.Path, entry.Folder));
                }
                entry.State = "ready"; entry.Error = null;
                // Periodic revalidation also catches replacements that preserve timestamps and size.
                entry.RetryAfter = DateTime.UtcNow.AddSeconds(PeriodicBundleRevalidationIntervalSeconds);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                entry.State = "error"; entry.Item = null; entry.Error = exception.Message + " Retried after 10 seconds or when the file changes.";
                entry.RetryAfter = DateTime.UtcNow.AddSeconds(FailedBundleRetryIntervalSeconds);
            }
            finally
            {
                if (previousState == "ready" && (entry.State != "ready" || previousHash != entry.Hash)) entry.ContentRevision++;
            }
            return parsedMetadata;
        }

        // Managed metadata only. Runtime loading uses this same resolver for package addresses;
        // its result is handed back to the Unity thread, never written into a scanner request.
        internal static GalleryItem ReadPrefab(PreviewBundleSource source, string path, CancellationToken token,
            string requestedAddress = null, PreviewKind kind = PreviewKind.Asset, int[] wallRendererPath = null)
        {
            var bytes = source.BundleBytes;
            if (source.IsWhacker && kind != PreviewKind.Asset)
                throw new InvalidDataException("Whacker packages support only saber-pair previews.");
            token.ThrowIfCancellationRequested();
            var manager = new AssetsManager();
            FileStream decodedReader = null;
            try
            {
                var header = new AssetBundleHeader();
                using (var reader = new AssetsFileReader(new MemoryStream(bytes, false))) header.Read(reader);
                if (header.Signature != "UnityFS" || header.Version != 6 && header.Version != 7 && header.Version != 8)
                    throw new InvalidDataException("Unsupported UnityFS header version.");
                if (header.FileStreamHeader.TotalFileSize != bytes.Length || header.FileStreamHeader.DecompressedSize > 32 * 1024 * 1024
                    || header.FileStreamHeader.CompressedSize > bytes.Length)
                    throw new InvalidDataException("Truncated/invalid UnityFS size or oversized directory metadata. Finish copying or replace this bundle.");
                var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "folder.bundle", false);
                long decoded = 0;
                foreach (var block in bundle.file.BlockAndDirInfo.BlockInfos)
                {
                    decoded += block.DecompressedSize;
                    if (decoded > MaximumDecodedBytes) throw new InvalidDataException("Bundle exceeds the preview's 256 MiB decompressed limit.");
                }
                if (bundle.file.DataIsCompressed)
                {
                    // LZMA requires a full decode; keep its potentially256MiB payload off
                    // the managed heap. Both handles share deletion and own this scratch file.
                    var temporary = Path.Combine(Path.GetTempPath(), "AssetBundlePreview.Metadata." + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var unpacked = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite,
                        FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose))
                    {
                        using (var writer = new AssetsFileWriter(unpacked))
                        {
                            bundle.file.Unpack(writer);
                            writer.Flush();
                            decodedReader = new FileStream(temporary, FileMode.Open, FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.DeleteOnClose);
                            bundle = manager.LoadBundleFile(decodedReader, "folder.unpacked", false);
                        }
                    }
                }
                var candidates = new List<Tuple<string, AssetsFileInstance, AssetFileInfo>>();
                for (var index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    // Archive SerializedFile = 1 << 2; resource bytes can resemble a header.
                    if ((bundle.file.BlockAndDirInfo.DirectoryInfos[index].Flags & 4) == 0) continue;
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    if (!assets.file.Metadata.TypeTreeEnabled) throw new InvalidDataException("Serialized type trees are required to discover prefab addresses.");
                    foreach (var container in assets.file.GetAssetsOfType(AssetClassID.AssetBundle))
                    foreach (var item in manager.GetBaseField(assets, container)["m_Container.Array"].Children)
                    {
                        var pointer = item[1]["asset"];
                        if (pointer["m_FileID"].AsInt != 0) throw new InvalidDataException("Container uses an external prefab pointer; select this bundle through explicit gallery mode.");
                        var target = assets.file.GetAssetInfo(pointer["m_PathID"].AsLong);
                        if (target != null && target.TypeId == (int)AssetClassID.GameObject)
                            candidates.Add(Tuple.Create(item[0].AsString, assets, target));
                    }
                }
                if (source.IsWhacker)
                {
                    candidates = candidates.Where(candidate => manager.GetBaseField(candidate.Item2, candidate.Item3)["m_Name"].AsString == "_Whacker").ToList();
                    if (candidates.Count != 1)
                        throw new InvalidDataException("A whacker PC bundle must contain exactly one _Whacker prefab address; found " + candidates.Count + ". Replace the missing or ambiguous prefab package.");
                }
                var expectedRoot = PreviewKinds.PrefabName(kind);
                if (expectedRoot != null)
                    candidates = candidates.Where(candidate => manager.GetBaseField(candidate.Item2, candidate.Item3)["m_Name"].AsString == expectedRoot).ToList();
                if (requestedAddress != null && !(source.IsWhacker && requestedAddress == "_Whacker"))
                {
                    var exact = candidates.Where(candidate => candidate.Item1 == requestedAddress).ToList();
                    // The direct .saber normal path also resolves its public short name to
                    // a canonical container address before serialized shader identity mapping.
                    candidates = PreviewKinds.IsShortAddress(requestedAddress) && !source.IsWhacker
                        ? candidates.Where(candidate => manager.GetBaseField(candidate.Item2, candidate.Item3)["m_Name"].AsString == requestedAddress).ToList()
                        : exact;
                }
                if (candidates.Count != 1)
                    throw new InvalidDataException("Expected one container GameObject address, found " + candidates.Count + ": "
                        + string.Join(", ", candidates.Select(candidate => candidate.Item1))
                        + (expectedRoot != null ? ". Expected " + expectedRoot + "; use its exact canonical assetAddress for an ambiguous export, or replace a missing-root bundle."
                            : source.IsWhacker ? ". A whacker PC bundle must contain one selected _Whacker prefab; use its exact address if ambiguous."
                            : ". Use explicit gallery mode to select an ambiguous prefab."));
                var selected = candidates[0];
                var root = manager.GetBaseField(selected.Item2, selected.Item3);
                var children = Children(manager, selected.Item2, root).ToArray();
                var names = children.Select(child => child["m_Name"].AsString).ToArray();
                var saber = kind == PreviewKind.Asset && names.Count(name => name == "LeftSaber") == 1 && names.Count(name => name == "RightSaber") == 1;
                if (source.IsWhacker && !saber)
                    throw new InvalidDataException("The _Whacker prefab must have exactly one direct LeftSaber and RightSaber child.");
                var note = kind == PreviewKind.Asset && !saber && names.Count(name => name == "NoteLeft") == 1;
                var request = new PreviewRequest
                {
                    Id = "folder-item", BundlePath = path, AssetAddress = selected.Item1, ExpectedSourceSha256 = source.SourceSha256,
                    ExpectedBundleSha256 = source.BundleSha256, ExpectedArchiveEntry = source.ArchiveEntry,
                    Kind = kind, SaberPair = saber, WholePrefab = kind != PreviewKind.Wall && !saber && !note, ChildName = note ? "NoteLeft" : null,
                    Scale = 1f, Distance = 3.5f, ConvertShaders = true,
                    RotationEuler = saber ? new Vector3(-90, 0, 0) : Vector3.zero, ColorTargets = new int[0][]
                };
                if (kind == PreviewKind.Wall)
                    request.WallRendererPath = ReadWallMaterial(manager, selected.Item2, root, wallRendererPath, token);
                if (note) ReadNoteColor(manager, selected.Item2, root, children.Single(child => child["m_Name"].AsString == "NoteLeft"), request);
                return new GalleryItem { Label = Path.GetFileNameWithoutExtension(path), Status = "SPI candidate", Preview = request };
            }
            finally
            {
                try { manager.UnloadAll(true); }
                finally { decodedReader?.Dispose(); }
            }
        }

        private static int[] ReadWallMaterial(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField root,
            int[] requestedPath, CancellationToken token)
        {
            var candidates = new List<Tuple<int[], AssetTypeValueField>>();
            var visited = new HashSet<long>();
            Action<AssetTypeValueField, int[], bool> visit = null;
            visit = (gameObject, path, parentActive) =>
            {
                token.ThrowIfCancellationRequested();
                var components = Components(manager, assets, gameObject).ToArray();
                var transform = components.Single(IsTransform);
                if (path.Length > MaximumPrefabHierarchyPathDepth || visited.Count >= MaximumVisitedPrefabTransforms || !visited.Add(transform["m_GameObject.m_PathID"].AsLong))
                    throw new InvalidDataException("Wall holder hierarchy is cyclic, too deep, or exceeds 65,536 objects.");
                var active = parentActive && gameObject["m_IsActive"].AsBool;
                var selected = requestedPath == null ? active : requestedPath.SequenceEqual(path);
                if (selected && string.Equals(gameObject["m_Name"].AsString, "Pixie", StringComparison.OrdinalIgnoreCase))
                    foreach (var renderer in components.Where(component => component.TypeName.EndsWith("Renderer", StringComparison.Ordinal)
                        && !component["m_Materials"].IsDummy))
                        candidates.Add(Tuple.Create(path, renderer));
                var index = 0;
                foreach (var child in Children(manager, assets, gameObject)) visit(child, path.Concat(new[] { index++ }).ToArray(), active);
            };
            visit(root, new int[0], true);
            if (candidates.Count != 1)
                throw new InvalidDataException("Wall preview requires exactly one selected Pixie Renderer, found " + candidates.Count
                    + ". Select its child-index wallRendererPath explicitly for an ambiguous or inactive Pixie, or repair the holder prefab.");
            var materials = candidates[0].Item2["m_Materials.Array"].Children;
            if (materials.Count == 0 || materials[0]["m_PathID"].AsLong == 0)
                throw new InvalidDataException("The selected Pixie Renderer has no first shared material. Assign a material in the source export.");
            if (materials[0]["m_FileID"].AsInt != 0 || Local(manager, assets, materials[0]).TypeName != "Material")
                throw new InvalidDataException("The selected Pixie first material must be a bundled Material, not an external or invalid pointer.");
            return candidates[0].Item1;
        }

        private static AssetTypeValueField Local(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField pointer)
        {
            if (pointer["m_FileID"].AsInt != 0) throw new InvalidDataException("External hierarchy/component pointer cannot be inspected; use explicit gallery mode.");
            var info = assets.file.GetAssetInfo(pointer["m_PathID"].AsLong);
            if (info == null) throw new InvalidDataException("Missing serialized hierarchy/component object.");
            return manager.GetBaseField(assets, info);
        }

        private static IEnumerable<AssetTypeValueField> Components(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField gameObject)
            => gameObject["m_Component.Array"].Children.Select(item => Local(manager, assets, item["component"]));

        private static bool IsTransform(AssetTypeValueField component)
            => component.TypeName == "Transform" || component.TypeName == "RectTransform";

        private static IEnumerable<AssetTypeValueField> Children(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField gameObject)
        {
            var transform = Components(manager, assets, gameObject).Single(IsTransform);
            return transform["m_Children.Array"].Children.Select(pointer => Local(manager, assets, Local(manager, assets, pointer)["m_GameObject"]));
        }

        private static Dictionary<string, AssetTypeValueField> Scripts(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField gameObject)
        {
            var result = new Dictionary<string, AssetTypeValueField>();
            foreach (var component in Components(manager, assets, gameObject).Where(field => field.TypeName == "MonoBehaviour"))
            {
                var script = Local(manager, assets, component["m_Script"]);
                if (script["m_Namespace"].AsString == "CustomNotes") result.Add(script["m_ClassName"].AsString, component);
            }
            return result;
        }

        private static void ReadNoteColor(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField root, AssetTypeValueField note, PreviewRequest request)
        {
            if (!Scripts(manager, assets, root).TryGetValue("NoteDescriptor", out var descriptor)) return;
            if (descriptor["UsesNoteColor"].IsDummy || !descriptor["UsesNoteColor"].AsBool) return;
            var strength = descriptor["NoteColorStrength"].IsDummy ? 1f : descriptor["NoteColorStrength"].AsFloat;
            if (float.IsNaN(strength) || float.IsInfinity(strength) || strength < 0) throw new InvalidDataException("NoteColorStrength must be finite and nonnegative.");
            var targets = new List<int[]>();
            var visited = new HashSet<long>();
            Action<AssetTypeValueField, int[]> visit = null;
            visit = (gameObject, path) =>
            {
                var transform = Components(manager, assets, gameObject).Single(IsTransform);
                if (path.Length > MaximumPrefabHierarchyPathDepth || !visited.Add(transform["m_GameObject.m_PathID"].AsLong))
                    throw new InvalidDataException("Cyclic or overly deep note hierarchy.");
                var fixedColor = Scripts(manager, assets, gameObject).ContainsKey("DisableNoteColorOnGameobject");
                if (!fixedColor && Components(manager, assets, gameObject).Any(component => component.TypeName == "MeshRenderer"
                    || component.TypeName == "SkinnedMeshRenderer" || component.TypeName == "ParticleSystemRenderer")) targets.Add(path);
                var index = 0;
                foreach (var child in Children(manager, assets, gameObject)) visit(child, path.Concat(new[] { index++ }).ToArray());
            };
            visit(note, new int[0]);
            request.NoteColor = new[] { 0.85f * strength, 0f, 0f, strength };
            request.ColorTargets = targets.ToArray();
        }

        private void ReadPage()
        {
            pageError = null;
            var path = Path.Combine(stateDirectory, "folder-page.json");
            if (!File.Exists(path)) { page = 0; return; }
            try
            {
                page = ParsePage(PreviewControlFile.Read(path));
            }
            catch (Exception exception) { pageError = "Cannot read folder-page.json: " + exception.Message + " Keeping the last valid page."; }
        }

        internal static int ParsePage(JObject json)
        {
            if (json.Count != 1 || json["page"]?.Type != JTokenType.Integer || (double)json["page"] < 0 || (double)json["page"] > int.MaxValue)
                throw new InvalidDataException("Use {\"page\": 0} with a nonnegative integer (zero-based page index).");
            return (int)json["page"];
        }

        private sealed class PageSelection
        {
            internal Entry[] Files, Ordered, Selected;
            internal Dictionary<string, string> DuplicateOf;
            internal int PageCount, EffectivePage;
        }

        private PageSelection SelectPage()
        {
            var files = entries.Values.Where(entry => audit != null || entry.State != "ignored")
                .OrderBy(entry => entry.Folder, StringComparer.Ordinal)
                .ThenBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
            var firstByHash = new Dictionary<string, Entry>(StringComparer.Ordinal);
            var duplicateOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in files)
            {
                // Only successful metadata inspection establishes identical asset bytes.
                // Pending and failed files retain their own diagnostic cards and retry paths.
                if (entry.State != "ready" || entry.Item == null || entry.Hash == null) continue;
                if (firstByHash.TryGetValue(entry.Hash, out var first)) duplicateOf.Add(entry.Path, first.Path);
                else firstByHash.Add(entry.Hash, entry);
            }
            var inventoryOnly = audit == null ? null : new HashSet<string>(audit.Sources.Where(source => source.InventoryOnly).Select(source => source.Path), StringComparer.Ordinal);
            var ordered = files.Where(entry => audit == null ? !duplicateOf.ContainsKey(entry.Path) : !inventoryOnly.Contains(entry.Path)).ToArray();
            var pageCount = (ordered.Length + PageSize - 1) / PageSize;
            var effectivePage = pageCount == 0 ? 0 : Math.Min(page, pageCount - 1);
            var startIndex = effectivePage * PageSize + (audit?.Offset ?? 0);
            var selected = audit == null
                ? ordered.Skip(effectivePage * PageSize).Take(PageSize).ToArray()
                : ordered.Skip(startIndex).Take(audit.Count).ToArray();
            return new PageSelection { Files = files, Ordered = ordered, Selected = selected,
                DuplicateOf = duplicateOf, PageCount = pageCount, EffectivePage = effectivePage };
        }

        private static string FileLabel(string path)
        {
            try { return Path.GetFileName(path); }
            catch (ArgumentException) { return path; }
        }

        private Snapshot SnapshotNow()
        {
            var selection = SelectPage();
            var files = selection.Files;
            var ordered = selection.Ordered;
            var selected = selection.Selected;
            var duplicateOf = selection.DuplicateOf;
            var pageCount = selection.PageCount;
            var effectivePage = selection.EffectivePage;
            var auditStartIndex = effectivePage * PageSize + (audit?.Offset ?? 0);
            var pageIndices = ordered.Select((entry, index) => new { entry.Path, Page = index / PageSize })
                .ToDictionary(value => value.Path, value => value.Page, StringComparer.Ordinal);
            var items = selected.Select(entry => SnapshotItem(entry.Item ?? new GalleryItem
            {
                Label = FileLabel(entry.Path), Status = entry.State == "pending" ? "Loading" : "error",
                DiscoveryPending = entry.State == "pending",
                DiscoveryError = entry.State == "pending" ? null : entry.Error ?? "Cannot inspect this file. Check the inventory and replace or repair it.",
                Preview = new PreviewRequest { BundlePath = entry.Path, AssetAddress = null, Scale = 1f, ColorTargets = new int[0][] }
            }, audit?.AllowTagOnlyConsumerIdentity ?? false)).ToArray();
            if (audit != null)
            {
                for (var index = 0; index < selected.Length; index++)
                {
                    var entry = selected[index]; var item = items[index];
                    var source = audit.Sources.Single(value => value.Path == entry.Path);
                    item.Audit = new JObject { ["sourceSha256"] = entry.Hash,
                        ["disposition"] = entry.State == "ignored" ? "inventory-only" : source.HoldReason != null ? "held" : duplicateOf.ContainsKey(entry.Path) ? "duplicate-rendered" : entry.State,
                        ["duplicateOf"] = duplicateOf.TryGetValue(entry.Path, out var original) ? original : null };
                    if (source.HoldReason != null)
                    {
                        item.DiscoveryPending = false; item.DiscoveryError = "Native audit hold: " + source.HoldReason;
                        item.Status = "Held"; item.Audit["holdSourceSha256"] = source.HoldSourceSha256;
                    }
                    else if (entry.State == "ignored")
                    {
                        item.InventoryOnly = true; item.DiscoveryPending = false; item.DiscoveryError = null;
                        item.Status = "Inventory only";
                    }
                }
            }
            var inventory = new JObject
            {
                ["mode"] = "folders", ["requestedPage"] = page, ["page"] = effectivePage, ["pageSize"] = PageSize, ["layout"] = layout,
                ["fitSaberPairCards"] = audit?.FitSaberPairCards == true,
                ["pageCount"] = pageCount, ["discoveredAssetCount"] = ordered.Length, ["discoveredFileCount"] = files.Length,
                ["duplicateFileCount"] = duplicateOf.Count, ["sweepComplete"] = !sweepStarted,
                ["pageError"] = pageError, ["pageControl"] = "Left/right arrows in the focused MainMenu select the previous/next page. folder-page.json also accepts {\"page\": N}; zero-based pages, clamped to the last page.",
                ["folders"] = JObject.FromObject(folderStates),
                ["folderRecovery"] = "Place bundles directly in CustomNotes, CustomSabers, CustomPlatforms, CustomAvatars, or CustomWalls. Whacker PC packages belong in CustomSabers. Discovery is nonrecursive. For unreadable folders, check permissions. Byte-identical sources appear once.",
                ["files"] = new JArray(entries.Values.OrderBy(entry => entry.Path, StringComparer.Ordinal).Select(entry => new JObject
                {
                    ["path"] = entry.Path, ["folder"] = entry.Folder, ["state"] = duplicateOf.ContainsKey(entry.Path) ? "duplicate" : entry.State, ["error"] = entry.Error,
                    ["sourceSha256"] = entry.Hash, ["assetAddress"] = entry.Item?.Preview.AssetAddress,
                    ["selectedBundleSha256"] = entry.BundleHash, ["archiveEntry"] = entry.ArchiveEntry,
                    ["previewKind"] = PreviewKinds.Name(entry.Item?.Preview.Kind ?? PreviewKinds.FromDiscoveredFile(entry.Path, entry.Folder)),
                    ["wallRendererPath"] = entry.Item?.Preview.WallRendererPath == null ? null : new JArray(entry.Item.Preview.WallRendererPath),
                    ["duplicateOf"] = duplicateOf.TryGetValue(entry.Path, out var original) ? original : null,
                    ["saberPair"] = entry.Item?.Preview.SaberPair, ["visiblePage"] = pageIndices.TryGetValue(entry.Path, out var index) ? (int?)index : null
                }))
            };
            if (audit != null)
            {
                var endPageIndex = selected.Length == 0 ? (int?)null : (auditStartIndex + selected.Length - 1) / PageSize;
                inventory["audit"] = new JObject
                {
                    ["id"] = audit.Id, ["manifestSha256"] = audit.ManifestSha256, ["requestId"] = audit.RequestId,
                    ["offset"] = audit.Offset, ["count"] = audit.Count, ["logicalPageSize"] = PageSize,
                    ["fitSaberPairCards"] = audit.FitSaberPairCards,
                    ["startIndex"] = auditStartIndex, ["endPageIndex"] = endPageIndex, ["selectedCount"] = selected.Length,
                    ["logicalItemCount"] = ordered.Skip(effectivePage * PageSize).Take(PageSize).Count(),
                    ["membershipFrozen"] = true, ["duplicatePolicy"] = "Paths retain fixed slots; exact duplicates are recorded and rendered independently. Ignored files are inventory-only."
                };
            }
            // Inventory-only changes on other pages do not cancel current-page loading.
            var fingerprint = (audit == null ? "" : audit.ManifestSha256 + ":" + audit.GalleryId(effectivePage)
                + (audit.AllowTagOnlyConsumerIdentity ? ":tag-only-consumer-identity" : "")
                + (audit.FitSaberPairCards ? ":fit-saber-pair-cards" : "")
                + (audit.NormalizeDiagnostics ? ":diagnostic-definitions" : "") + ":")
                + effectivePage + ":" + string.Join("|", selected.Select(entry => entry.Path + ":" + entry.Stamp + ":" + entry.Hash + ":" + entry.State + ":" + entry.Error));
            var compactAuditBatch32 = audit != null && PageSize == FolderAuditControl.LogicalPageSize
                && layout == "compact" && selected.Length > FolderAuditControl.LogicalPageSize;
            var compact16 = PageSize == FolderAuditControl.LogicalPageSize && layout == "compact" && !compactAuditBatch32;
            var request = new GalleryRequest { Id = audit?.GalleryId(effectivePage) ?? "live-folders-" + (++revision), Layout = layout,
                Radius = compact16 || compactAuditBatch32 ? 2f : 3.5f,
                SpacingDegrees = compactAuditBatch32 ? 10f : compact16 ? 24f : 12.5f,
                Size = compact16 || compactAuditBatch32 ? 0.28f : 0.65f,
                Columns = compactAuditBatch32 ? 6 : compact16 ? 4 : layout == "surround" ? 16 : 8,
                RowSpacing = compact16 || compactAuditBatch32 ? 0.36f : 1.1f,
                FitSaberPairCards = audit?.FitSaberPairCards == true,
                NormalizeDiagnostics = audit?.NormalizeDiagnostics == true, Items = items };
            var output = Path.Combine(stateDirectory, "folder-inventory.json");
            var temporary = output + ".tmp";
            using (var stream = new StreamWriter(temporary, false, new UTF8Encoding(false), FolderInventoryWriterBufferCharacters))
            using (var writer = new JsonTextWriter(stream) { Formatting = Formatting.Indented }) inventory.WriteTo(writer);
            if (File.Exists(output)) File.Replace(temporary, output, null); else File.Move(temporary, output);
            var pageReady = initialSweepComplete && !selected.Any(entry => entry.State == "pending");
            return new Snapshot { Request = initialSweepComplete ? request : null, Fingerprint = fingerprint, Inventory = inventory,
                PageReady = pageReady, MoreWork = !pageReady || sweepStarted, RequestedPage = page,
                ContentRevisions = entries.Values.ToDictionary(entry => entry.Path, entry => entry.ContentRevision, StringComparer.Ordinal),
                SelectedRevisions = selected.ToDictionary(entry => entry.Path, entry => entry.ContentRevision, StringComparer.Ordinal) };
        }

        private static GalleryItem SnapshotItem(GalleryItem item, bool allowTagOnlyConsumerIdentity) => new GalleryItem
        {
            Label = item.Label, Status = item.Status, DiscoveryError = item.DiscoveryError,
            DiscoveryPending = item.DiscoveryPending, InventoryOnly = item.InventoryOnly,
            Preview = item.Preview.Snapshot(allowTagOnlyConsumerIdentity),
            Audit = (JObject)item.Audit?.DeepClone()
        };

        public void Dispose() { enumeration?.Dispose(); enumeration = null; }
    }
}
