using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using K4os.Compression.LZ4;

namespace ShaderConversion
{
    /// <summary>Removes MonoBehaviour and MonoScript objects from owned copies of serialized Unity assets.</summary>
    /// <remarks>
    /// This in-memory utility does not access Unity APIs or the filesystem. It snapshots caller input before rewriting; the caller owns the returned copy, where destructive removals exist.
    /// </remarks>
    public static partial class BundleScriptStripper
    {
        private const int StreamBufferSizeBytes = 65536;
        private const int StreamComparisonBufferSizeBytes = 128 * 1024;
        private const int MaximumDirectoryMetadataSizeBytes = 32 * 1024 * 1024;
        // The writer budgets directory metadata and this fixed allowance beyond expanded object data.
        private const int AdditionalArchiveAllowanceBytes = 4096;
        private const int MaximumReferenceTraversalFields = 2000000;
        // Poll when the remaining field budget is a multiple of 4096.
        private const int ReferenceTraversalCancellationMask = 4095;
        private const int MeshRendererClassId = 23;
        private const int MeshFilterClassId = 33;
        private const int MonoBehaviourClassId = 114;
        private const int MonoScriptClassId = 115;
        private const int CanvasRendererClassId = 222;
        private const int RectTransformClassId = 224;
        private const int CanonicalArchiveFlags = 67;
        private const int CanonicalCompressedBlockFlags = 3;

        /// <summary>Contains the rewritten bytes and their report.</summary>
        public sealed class Result
        {
            /// <summary>New bundle or serialized-file bytes owned by this result.</summary>
            public byte[] BundleBytes { get; internal set; }
            /// <summary>Counts, identities, and preservation results for the rewritten data.</summary>
            public Report Report { get; internal set; }
        }

        /// <summary>Summarizes stripping and preservation checks for one complete input.</summary>
        public sealed class Report
        {
            /// <summary>Lowercase hexadecimal SHA-256 of the input snapshot.</summary>
            public string SourceSha256 { get; internal set; }
            /// <summary>Lowercase hexadecimal SHA-256 of the returned bytes.</summary>
            public string OutputSha256 { get; internal set; }
            /// <summary>Reports for serialized bundle members that were rewritten.</summary>
            public MemberReport[] Members { get; internal set; }
            /// <summary>True when preserved shader payload checks passed.</summary>
            public bool PreservedShaderPayloads { get; internal set; }
            /// <summary>True when non-serialized stream member checks passed.</summary>
            public bool PreservedStreamMembers { get; internal set; }
        }

        /// <summary>Summarizes removed script records and preserved objects for one serialized member.</summary>
        public sealed class MemberReport
        {
            /// <summary>Bundle member name, or <c>prepared.serialized</c> for <see cref="StripSerialized"/>.</summary>
            public string Member { get; internal set; }
            /// <summary>Unity version recorded in the serialized member.</summary>
            public string UnityVersion { get; internal set; }
            /// <summary>Sorted path IDs of removed local objects.</summary>
            public long[] RemovedPathIds { get; internal set; }
            /// <summary>Number of removed MonoBehaviour objects.</summary>
            public int MonoBehavioursRemoved { get; internal set; }
            /// <summary>Number of removed MonoScript objects.</summary>
            public int MonoScriptsRemoved { get; internal set; }
            /// <summary>Number of empty UI sinks excluded from an explicitly script-free shader projection.</summary>
            public int UnownedCanvasRenderersRemoved { get; internal set; }
            /// <summary>Number of GameObject component entries cleared because they pointed to removed objects.</summary>
            public int ComponentEntriesRemoved { get; internal set; }
            /// <summary>Number of object references cleared.</summary>
            public int ReferencesCleared { get; internal set; }
            /// <summary>Number of preload-table references cleared.</summary>
            public int PreloadReferencesCleared { get; internal set; }
            /// <summary>Number of serialized type records removed.</summary>
            public int SerializedTypesRemoved { get; internal set; }
            /// <summary>Number of script metadata entries removed.</summary>
            public int ScriptMetadataEntriesRemoved { get; internal set; }
            /// <summary>Number of unused reference-type metadata entries removed.</summary>
            public int UnusedReferenceTypesRemoved { get; internal set; }
            /// <summary>Number of serialized objects retained with their payloads verified.</summary>
            public int ObjectsPreserved { get; internal set; }
            /// <summary>Number of shader payloads retained with their payloads verified.</summary>
            public int ShaderPayloadsPreserved { get; internal set; }
        }
        private sealed class ExpectedObject
        {
            internal long Id;
            internal int ClassId;
            internal ObjectSpan Payload;
        }
        private sealed class Member
        {
            internal string Name;
            internal uint Flags;
            internal bool IsStream;
            internal AssetsFileInstance Assets;
            internal MemberReport Report;
            internal List<ExpectedObject> Objects;
            internal byte[][] Types, Externals;
        }

        // Exact external table paths select only caller-proven removed object IDs, never names or guessed class membership.
        /// <summary>Removes MonoBehaviour and MonoScript records from serialized members in a UnityFS bundle snapshot.</summary>
        /// <param name="bundleBytes">The caller-owned source bytes. The method clones them before processing.</param>
        /// <param name="maximumExpandedBytes">Maximum permitted total expanded bundle data, in bytes.</param>
        /// <param name="token">Cancellation token checked during bundle loading, rewriting, and verification.</param>
        /// <param name="externalRemovedIds">Optional map from exact external path names to caller-proven removed object IDs. Keys use ordinal, case-sensitive matching.</param>
        /// <returns>A newly allocated bundle copy owned by the caller, and its stripping report; the input array is never modified.</returns>
        /// <remarks>
        /// The optional external map and ID sets are snapshotted before rewriting. Local pointers are matched against MonoBehaviour and MonoScript IDs found in each serialized member. External pointers are considered removed only when both their exact external path and path ID appear in <paramref name="externalRemovedIds"/>. If an external pointer targets a script type but no caller-proven mapping is supplied, stripping fails rather than guessing.
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="bundleBytes"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumExpandedBytes"/> is outside the supported range.</exception>
        /// <exception cref="InvalidDataException">The bundle, serialized schema, pointer map, or output-preservation checks are invalid.</exception>
        /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
        public static Result Strip(byte[] bundleBytes, long maximumExpandedBytes, CancellationToken token,
            IReadOnlyDictionary<string, ISet<long>> externalRemovedIds = null)
        {
            CheckInput(bundleBytes, maximumExpandedBytes); token.ThrowIfCancellationRequested();
            return StripSnapshotCore((byte[])bundleBytes.Clone(), maximumExpandedBytes, token, externalRemovedIds);
        }

        /// <summary>Prepares an expressly script-free shader projection without empty CanvasRenderer sinks left by script removal.</summary>
        /// <remarks>Only one serialized member may participate in UI cleanup. Each removed CanvasRenderer has a closed
        /// serialized owner, no stored draw state, and no retaining edge except its component and bundle preload entries.
        /// Use only when the consumer will not populate Canvas meshes or materials and omitted UI is reported as degraded.</remarks>
        public static Result StripForShaderProjection(byte[] bundleBytes, long maximumExpandedBytes, CancellationToken token)
        {
            CheckInput(bundleBytes, maximumExpandedBytes);
            token.ThrowIfCancellationRequested();
            return StripSnapshotCore((byte[])bundleBytes.Clone(), maximumExpandedBytes, token, null, omitEmptyCanvas: true);
        }

        // Consumes an input snapshot whose ownership has already been transferred by the caller.
        internal static Result StripSnapshot(byte[] ownedSnapshot, long maximumExpandedBytes, CancellationToken token,
            IReadOnlyDictionary<string, ISet<long>> externalRemovedIds = null)
        {
            CheckInput(ownedSnapshot, maximumExpandedBytes); token.ThrowIfCancellationRequested();
            return StripSnapshotCore(ownedSnapshot, maximumExpandedBytes, token, externalRemovedIds);
        }

        private static Result StripSnapshotCore(byte[] ownedSnapshot, long maximumExpandedBytes, CancellationToken token,
            IReadOnlyDictionary<string, ISet<long>> externalRemovedIds, bool omitEmptyCanvas = false, List<WorldText> text = null)
        {
            var input = ownedSnapshot;
            var removed = SnapshotExternalIds(externalRemovedIds);
            var manager = new AssetsManager();
            var checkManager = new AssetsManager();
            try
            {
                var bundle = LoadBundle(manager, input, maximumExpandedBytes, token);
                var sourceHash = Hash(input);
                input = null; ownedSnapshot = null;
                var members = new List<Member>();
                var names = new HashSet<string>(StringComparer.Ordinal);
                int memberCount = bundle.file.BlockAndDirInfo.DirectoryInfos.Count;
                if (omitEmptyCanvas)
                {
                    int serializedCount = 0;
                    for (int i = 0; i < memberCount && serializedCount < 2; i++)
                        if (SerializedMemberValidation.IsSerializedFile(bundle.file, i)) serializedCount++;
                    omitEmptyCanvas = serializedCount == 1;
                }
                for (int i = 0; i < memberCount; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var d = bundle.file.BlockAndDirInfo.DirectoryInfos[i];
                    Require(names.Add(d.Name), "Duplicate archive member identity.");
                    var member = new Member { Name = d.Name, Flags = d.Flags }; members.Add(member);
                    if (!SerializedMemberValidation.IsSerializedFile(bundle.file, i)) member.IsStream = true;
                    else
                    {
                        member.Assets = manager.LoadAssetsFileFromBundle(bundle, i, false);
                        if (omitEmptyCanvas && text != null) CollectWorldText(member.Assets.file, text, token);
                        Rewrite(member, removed, token, omitEmptyCanvas);
                        d.SetNewData(member.Assets.file);
                    }
                }
                byte[] output = WriteBundle(bundle.file, maximumExpandedBytes, token);
                var reopened = LoadBundle(checkManager, output, maximumExpandedBytes, token);
                // Only the owned canonical output uses reusable decode buffers. Original source
                // loading retains its existing supported layouts and fallback behavior.
                var originalReader = reopened.file.DataReader;
                using (var verificationReader = new AssetsFileReader(new BundleScriptVerificationStream(output, reopened.file, maximumExpandedBytes, token)))
                {
                    try
                    {
                        reopened.file.DataReader = verificationReader;
                        Require(reopened.file.BlockAndDirInfo.DirectoryInfos.Count == members.Count, "Archive member count changed.");
                        for (int i = 0; i < members.Count; i++)
                        {
                            token.ThrowIfCancellationRequested(); var member = members[i]; var d = reopened.file.BlockAndDirInfo.DirectoryInfos[i];
                            Require(d.Name == member.Name && d.Flags == member.Flags, "Archive identity/flags changed.");
                            if (member.IsStream) VerifyStreamMember(bundle.file, reopened.file, i, token);
                            else Verify(member, checkManager.LoadAssetsFileFromBundle(reopened, i, false), removed, token);
                        }
                    }
                    finally { reopened.file.DataReader = originalReader; }
                }
                return MakeResult(sourceHash, output, members.Where(m => m.Report != null).Select(m => m.Report).ToArray());
            }
            finally { checkManager.UnloadAll(true); manager.UnloadAll(true); }
        }

        /// <summary>Removes MonoBehaviour and MonoScript records from one prepared serialized-file snapshot.</summary>
        /// <param name="preparedFileBytes">The caller-owned serialized-file bytes. The method clones them before processing.</param>
        /// <param name="maximumExpandedBytes">Maximum permitted serialized-file size, in bytes.</param>
        /// <param name="token">Cancellation token checked during rewriting and verification.</param>
        /// <param name="externalRemovedIds">Optional map from exact external path names to caller-proven removed object IDs. Keys use ordinal, case-sensitive matching.</param>
        /// <returns>A newly allocated serialized-file copy owned by the caller, and its stripping report; the input array is never modified.</returns>
        /// <remarks>
        /// The optional external map and ID sets are snapshotted before rewriting. Local pointers are matched against MonoBehaviour and MonoScript IDs in this file. External pointers are considered removed only when both their exact external path and path ID appear in <paramref name="externalRemovedIds"/>. If an external pointer targets a script type but no caller-proven mapping is supplied, stripping fails rather than guessing.
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="preparedFileBytes"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumExpandedBytes"/> is outside the supported range.</exception>
        /// <exception cref="InvalidDataException">The serialized schema, pointer map, or output-preservation checks are invalid.</exception>
        /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
        public static Result StripSerialized(byte[] preparedFileBytes, long maximumExpandedBytes, CancellationToken token,
            IReadOnlyDictionary<string, ISet<long>> externalRemovedIds = null)
        {
            CheckInput(preparedFileBytes, maximumExpandedBytes); token.ThrowIfCancellationRequested();
            Require(preparedFileBytes.LongLength <= maximumExpandedBytes, "Serialized input exceeds the expanded-byte limit.");
            var input = (byte[])preparedFileBytes.Clone(); ValidateSerialized(input);
            var removed = SnapshotExternalIds(externalRemovedIds);
            var manager = new AssetsManager(); var checkManager = new AssetsManager();
            try
            {
                var member = new Member { Name = "prepared.serialized", Assets = manager.LoadAssetsFile(new MemoryStream(input, false), "preview-script-strip.serialized", false) };
                Rewrite(member, removed, token);
                byte[] output;
                using (var stream = new LimitedStream(maximumExpandedBytes))
                { using (var writer = new AssetsFileWriter(stream)) member.Assets.file.Write(writer); output = stream.ToArray(); }
                ValidateSerialized(output);
                Verify(member, checkManager.LoadAssetsFile(new MemoryStream(output, false), "preview-script-strip.check", false), removed, token);
                return MakeResult(input, output, new[] { member.Report });
            }
            finally { checkManager.UnloadAll(true); manager.UnloadAll(true); }
        }

        private static Result MakeResult(byte[] input, byte[] output, MemberReport[] members)
            => MakeResult(Hash(input), output, members);
        private static Result MakeResult(string sourceHash, byte[] output, MemberReport[] members)
            => new Result { BundleBytes = output, Report = new Report { SourceSha256 = sourceHash, OutputSha256 = Hash(output),
                Members = members, PreservedShaderPayloads = true, PreservedStreamMembers = true } };

        private static Dictionary<string, HashSet<long>> SnapshotExternalIds(IReadOnlyDictionary<string, ISet<long>> input)
        {
            var result = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            if (input != null) foreach (var p in input)
            { Require(!string.IsNullOrEmpty(p.Key) && p.Value != null && !p.Value.Contains(0), "Invalid external removed-object map."); result.Add(p.Key, new HashSet<long>(p.Value)); }
            return result;
        }

        private static void Rewrite(Member member, Dictionary<string, HashSet<long>> externalRemoved, CancellationToken token,
            bool omitEmptyCanvas = false)
        {
            var file = member.Assets.file;
            Require(file.Header.Version >= 17 && file.Header.Version <= 22 && file.Metadata.TypeTreeEnabled,
                "Script stripping requires exact embedded type trees in serialized formats 17–22.");
            // The embedded tree and exact payload round-trip below establish the schema.
            // A calendar-version allowlist rejects compatible serialized files without adding proof.
            Require(!string.IsNullOrEmpty(file.Metadata.UnityVersion), "Serialized Unity version is absent.");
            var copyBuffer = new byte[StreamBufferSizeBytes];
            var infos = file.AssetInfos.ToArray();
            Require(infos.Select(i => i.PathId).Distinct().Count() == infos.Length, "Duplicate serialized object identity.");
            var localIds = new HashSet<long>(infos.Select(i => i.PathId));
            var removed = new HashSet<long>(infos.Where(i => IsScript(i.GetTypeId(file))).Select(i => i.PathId));
            int canvasCount = 0;
            if (omitEmptyCanvas && removed.Count != 0 && infos.Any(info => info.GetTypeId(file) == CanvasRendererClassId))
            {
                foreach (long id in FindClosedCanvasSinks(file, infos, removed, token))
                    if (removed.Add(id)) canvasCount++;
            }
            var report = new MemberReport { Member = member.Name, UnityVersion = file.Metadata.UnityVersion,
                RemovedPathIds = removed.OrderBy(id => id).ToArray(), MonoBehavioursRemoved = infos.Count(i => i.GetTypeId(file) == MonoBehaviourClassId),
                MonoScriptsRemoved = infos.Count(i => i.GetTypeId(file) == MonoScriptClassId), UnownedCanvasRenderersRemoved = canvasCount,
                ScriptMetadataEntriesRemoved = file.Metadata.ScriptTypes.Count };
            member.Report = report; member.Objects = new List<ExpectedObject>();
            bool Removed(int fileId, long id)
            {
                if (id == 0) return false;
                if (fileId == 0) return removed.Contains(id);
                Require(fileId > 0 && fileId <= file.Metadata.Externals.Count, "PPtr external index outside the retained table.");
                return externalRemoved.TryGetValue(file.Metadata.Externals[fileId - 1].PathName, out var ids) && ids.Contains(id);
            }
            foreach (var info in infos)
            {
                token.ThrowIfCancellationRequested(); int classId = info.GetTypeId(file);
                if (removed.Contains(info.PathId)) continue;
                var original = ObjectSpan.Read(file, info);
                byte[] bytes = null; bool changed = false;
                var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                if (classId == 1)
                {
                    bytes = original.Copy();
                    var value = ReadExactValue(file, template, bytes);
                    var array = ComponentArray(value);
                    var kept = new List<AssetTypeValueField>();
                    foreach (var entry in array.Children)
                    {
                        var pointer = entry["component"];
                        Require(pointer != null && !pointer.IsDummy && pointer.TemplateField.Type.StartsWith("PPtr<", StringComparison.Ordinal), "Unsupported GameObject component entry.");
                        if (Removed(pointer["m_FileID"].AsInt, pointer["m_PathID"].AsLong)) report.ComponentEntriesRemoved++;
                        else kept.Add(entry);
                    }
                    if (kept.Count != array.Children.Count)
                    { array.Children = kept; array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(kept.Count)); bytes = value.WriteToByteArray(file.Header.Endianness); changed = true; }
                }
                int changes = 0, preloads = 0;
                Scan(template, bytes == null ? original : ObjectSpan.FromBytes(bytes), file.Header.Endianness, file.Metadata.Externals.Count, token, (fileId, id, at, field, targetType) =>
                {
                    if (Removed(fileId, id))
                    {
                        if (classId == 48 || classId == 43 || classId == 21 || classId == 28 || classId == 89 || classId == 117)
                            throw new InvalidDataException("A protected Shader/mesh/material/texture payload references a removed script object; no payload rewrite is authorized.");
                        if (!changed) { bytes = bytes == null ? original.Copy() : (byte[])bytes.Clone(); changed = true; }
                        Array.Clear(bytes, at, 12); changes++; if (classId == 142 && field.Contains("/m_PreloadTable/")) preloads++;
                    }
                    else if (fileId == 0 && id != 0) Require(localIds.Contains(id), "Pre-existing dangling local pointer at object " + info.PathId + field + ".");
                    else if (fileId != 0 && id != 0 && (targetType == "MonoScript" || targetType == "MonoBehaviour"))
                        throw new InvalidDataException("A retained external script pointer has no caller-proven removed-target mapping: " + file.Metadata.Externals[fileId - 1].PathName + ".");
                });
                report.ReferencesCleared += changes; report.PreloadReferencesCleared += preloads;
                if (changed) info.SetNewData(bytes);
                else info.Replacer = new BorrowedObjectReplacer(original, copyBuffer, token);
                member.Objects.Add(new ExpectedObject { Id = info.PathId, ClassId = classId,
                    Payload = changed ? ObjectSpan.FromBytes(bytes) : original });
                report.ObjectsPreserved++; if (classId == 48) report.ShaderPayloadsPreserved++;
            }
            foreach (var info in infos.Where(i => removed.Contains(i.PathId))) file.Metadata.RemoveAssetInfo(info);
            var oldTypes = file.Metadata.TypeTreeTypes.ToArray(); var keptTypes = new List<TypeTreeType>(); var indices = new int[oldTypes.Length];
            for (int i = 0; i < oldTypes.Length; i++)
            {
                if (IsScript(oldTypes[i].TypeId)) { indices[i] = -1; report.SerializedTypesRemoved++; continue; }
                Require(oldTypes[i].ScriptTypeIndex == ushort.MaxValue, "A non-Mono serialized type still has a script index.");
                Require(oldTypes[i].TypeDependencies == null || oldTypes[i].TypeDependencies.Length == 0, "A retained non-Mono type requires managed reference-type metadata; exact cleanup is unsupported.");
                indices[i] = keptTypes.Count; keptTypes.Add(oldTypes[i]);
            }
            foreach (var info in file.AssetInfos)
            { Require(info.TypeIdOrIndex >= 0 && info.TypeIdOrIndex < indices.Length && indices[info.TypeIdOrIndex] >= 0, "Retained object references a removed serialized type."); info.TypeIdOrIndex = indices[info.TypeIdOrIndex]; }
            file.Metadata.TypeTreeTypes = keptTypes;
            file.Metadata.ScriptTypes.Clear(); report.UnusedReferenceTypesRemoved = file.Metadata.RefTypes?.Count ?? 0; file.Metadata.RefTypes?.Clear();
            member.Types = file.Metadata.TypeTreeTypes.Select(t => WriteType(t, file)).ToArray();
            member.Externals = file.Metadata.Externals.Select(WriteExternal).ToArray();
        }

        private static HashSet<long> FindClosedCanvasSinks(AssetsFile file, AssetFileInfo[] infos, HashSet<long> removedScripts,
            CancellationToken token)
        {
            var byId = infos.ToDictionary(info => info.PathId);
            var owners = new Dictionary<long, long>();
            AssetTypeTemplateField Template(AssetFileInfo info)
            {
                var template = new AssetTypeTemplateField();
                template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                return template;
            }
            foreach (var info in infos)
            {
                token.ThrowIfCancellationRequested();
                if (info.GetTypeId(file) != CanvasRendererClassId) continue;
                var template = Template(info);
                if (template.Children.Count != 2 || template.Children[0].Name != "m_GameObject"
                    || template.Children[0].Type != "PPtr<GameObject>" || template.Children[1].Name != "m_CullTransparentMesh"
                    || template.Children[1].ValueType != AssetValueType.Bool) continue;
                var value = ReadExactValue(file, template, ObjectSpan.Read(file, info).Copy());
                var ownerPointer = value["m_GameObject"];
                long owner = ownerPointer["m_PathID"].AsLong;
                if (ownerPointer["m_FileID"].AsInt != 0 || !byId.TryGetValue(owner, out var parent)
                    || parent.GetTypeId(file) != 1) continue;
                var components = ComponentArray(ReadExactValue(file, Template(parent), ObjectSpan.Read(file, parent).Copy()));
                int canvas = 0, transform = 0, script = 0, meshRenderer = 0, meshFilter = 0;
                bool closed = true;
                foreach (var entry in components.Children)
                {
                    var pointer = entry["component"];
                    if (pointer == null || pointer.IsDummy || !pointer.TemplateField.Type.StartsWith("PPtr<", StringComparison.Ordinal)
                        || pointer["m_FileID"].AsInt != 0 || !byId.TryGetValue(pointer["m_PathID"].AsLong, out var component))
                    { closed = false; break; }
                    int classId = component.GetTypeId(file);
                    if (component.PathId == info.PathId) canvas++;
                    else if (classId == RectTransformClassId) transform++;
                    else if (classId == MonoBehaviourClassId && removedScripts.Contains(component.PathId)) script++;
                    else if (classId == MeshRendererClassId || classId == MeshFilterClassId)
                    {
                        // Mesh drawing is independent of the Canvas sink. Keep the sibling and
                        // let the incoming-reference scan below reject any link back to the sink.
                        var sibling = ReadExactValue(file, Template(component), ObjectSpan.Read(file, component).Copy());
                        var parentPointer = sibling["m_GameObject"];
                        if (parentPointer.IsDummy || parentPointer["m_FileID"].AsInt != 0 || parentPointer["m_PathID"].AsLong != owner)
                        { closed = false; break; }
                        if (classId == MeshRendererClassId) meshRenderer++;
                        else meshFilter++;
                    }
                    else { closed = false; break; }
                }
                if (closed && canvas == 1 && transform == 1 && script != 0 && meshRenderer <= 1 && meshFilter <= 1)
                    owners.Add(info.PathId, owner);
            }
            // A script-free UI component is not necessarily unowned. Hold any
            // candidate named by another surviving object or an address entry.
            foreach (var info in infos)
            {
                if (owners.Count == 0) break;
                token.ThrowIfCancellationRequested();
                if (removedScripts.Contains(info.PathId)) continue;
                int classId = info.GetTypeId(file);
                Scan(Template(info), ObjectSpan.Read(file, info), file.Header.Endianness, file.Metadata.Externals.Count, token,
                    (fileId, id, at, field, target) =>
                    {
                        if (fileId == 0 && owners.TryGetValue(id, out var owner)
                            && !(info.PathId == owner && field.StartsWith("/m_Component/", StringComparison.Ordinal)
                                && field.EndsWith("/component", StringComparison.Ordinal))
                            && !(classId == 142 && field.StartsWith("/m_PreloadTable/", StringComparison.Ordinal)))
                            owners.Remove(id);
                    });
            }
            return new HashSet<long>(owners.Keys);
        }

        private static AssetTypeValueField ReadExactValue(AssetsFile file, AssetTypeTemplateField template, byte[] bytes)
        {
            using var reader = new AssetsFileReader(new MemoryStream(bytes, false)) { BigEndian = file.Header.Endianness };
            var value = template.MakeValue(reader);
            Require(reader.Position == bytes.Length && value.WriteToByteArray(file.Header.Endianness).SequenceEqual(bytes),
                "The serialized owner schema does not round-trip exactly.");
            return value;
        }

        private static AssetTypeValueField ComponentArray(AssetTypeValueField value)
        {
            var component = value["m_Component"];
            Require(component != null && !component.IsDummy, "GameObject component array is absent.");
            var array = component.TemplateField.IsArray ? component : component["Array"];
            Require(array != null && !array.IsDummy && array.TemplateField.IsArray, "Unsupported GameObject component array.");
            return array;
        }

        private static void Verify(Member member, AssetsFileInstance loaded, Dictionary<string, HashSet<long>> externalRemoved, CancellationToken token)
        {
            var file = loaded.file; var expected = member.Objects.ToDictionary(o => o.Id);
            Require(file.Metadata.UnityVersion == member.Report.UnityVersion && file.Metadata.ScriptTypes.Count == 0 && (file.Metadata.RefTypes?.Count ?? 0) == 0,
                "Script/reference metadata survived or serialized version changed.");
            Require(file.AssetInfos.Count == expected.Count && file.Metadata.TypeTreeTypes.All(t => !IsScript(t.TypeId) && t.ScriptTypeIndex == ushort.MaxValue), "Script object/type records survived.");
            Require(member.Types.Length == file.Metadata.TypeTreeTypes.Count && member.Types.Zip(file.Metadata.TypeTreeTypes.Select(t => WriteType(t, file)), (a, b) => a.SequenceEqual(b)).All(v => v), "Retained serialized type payloads changed.");
            Require(member.Externals.Length == file.Metadata.Externals.Count && member.Externals.Zip(file.Metadata.Externals.Select(WriteExternal), (a, b) => a.SequenceEqual(b)).All(v => v), "External bindings changed.");
            var left = new byte[StreamBufferSizeBytes]; var right = new byte[StreamBufferSizeBytes];
            foreach (var info in file.AssetInfos)
            {
                token.ThrowIfCancellationRequested();
                var payload = ObjectSpan.Read(file, info);
                Require(expected.TryGetValue(info.PathId, out var old) && info.GetTypeId(file) == old.ClassId
                    && old.Payload.Equal(payload, left, right, token), "Retained object identity/type/payload changed.");
                var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                Scan(template, payload, file.Header.Endianness, file.Metadata.Externals.Count, token, (fileId, id, at, field, targetType) =>
                {
                    if (id == 0) return;
                    if (fileId == 0) Require(expected.ContainsKey(id), "Dangling local reference remains after stripping.");
                    else Require(!externalRemoved.TryGetValue(file.Metadata.Externals[fileId - 1].PathName, out var ids) || !ids.Contains(id), "Removed external script reference remains.");
                });
            }
        }

        internal static void Scan(AssetTypeTemplateField template, ObjectSpan bytes, bool bigEndian, int externals, CancellationToken token,
            Action<int, long, int, string, string> pointer,
            Action<string, AssetTypeTemplateField, int, int> fieldSpan = null, bool optionalSchema = false)
        {
            var c = new Cursor(bytes, bigEndian); int budget = MaximumReferenceTraversalFields;
            var field = new StringBuilder();
            Visit(template); Require(c.Position == bytes.Length, "Embedded type tree did not consume the exact object payload.");
            void Visit(AssetTypeTemplateField t)
            {
                int fieldStart = c.Position;
                Schema(--budget >= 0, "Object reference traversal exceeds the bounded field budget."); if ((budget & ReferenceTraversalCancellationMask) == 0) token.ThrowIfCancellationRequested();
                if (t.Type.StartsWith("PPtr<", StringComparison.Ordinal))
                {
                    Schema(t.Type.EndsWith(">", StringComparison.Ordinal) && t.Children.Count == 2 && t.Children[0].Name == "m_FileID" && t.Children[0].ValueType == AssetValueType.Int32
                        && t.Children[1].Name == "m_PathID" && t.Children[1].ValueType == AssetValueType.Int64 && !t.Children[0].IsAligned && !t.Children[1].IsAligned, "Unsupported exact pointer schema.");
                    int at = c.Position, fileId = c.I32(); long id = c.I64(); Require(fileId >= 0 && fileId <= externals, "Pointer index outside external bindings.");
                    pointer(fileId, id, at, field.ToString(), t.Type.Substring(5, t.Type.Length - 6));
                }
                else if (t.IsArray)
                {
                    Schema(t.Children.Count == 2 && t.Children[0].ValueType == AssetValueType.Int32, "Unsupported array count schema.");
                    int count = c.I32(); Require(count >= 0, "Negative serialized array count.");
                    var element = t.Children[1]; int width = FixedWidth(element);
                    if (width != 0) c.Skip((long)count * width);
                    else
                    {
                        Schema(count <= budget, "Array exceeds the bounded reference traversal budget.");
                        for (int i = 0; i < count; i++)
                        {
                            int length = field.Length; field.Append('/').Append(i);
                            Visit(element); field.Length = length;
                        }
                    }
                }
                else if (t.ValueType == AssetValueType.String) { c.Skip(c.I32()); c.Align(); }
                else if (t.ValueType == AssetValueType.None)
                {
                    Schema(t.Children.Count > 0, "Unsupported zero-width serialized field.");
                    foreach (var child in t.Children)
                    {
                        int length = field.Length; field.Append('/').Append(child.Name);
                        Visit(child); field.Length = length;
                    }
                }
                else { int width = PrimitiveWidth(t.ValueType); Schema(width != 0 && t.Children.Count == 0, "Unsupported serialized primitive."); c.Skip(width); }
                if (t.IsAligned) c.Align();
                fieldSpan?.Invoke(field.ToString(), t, fieldStart, c.Position);
            }
            void Schema(bool supported, string message)
            {
                if (!supported && optionalSchema) throw new NotSupportedException(message);
                Require(supported, message);
            }
        }
        private static int FixedWidth(AssetTypeTemplateField t)
        {
            if (t.IsAligned || t.IsArray || t.Type.StartsWith("PPtr<", StringComparison.Ordinal)) return 0;
            if (t.ValueType != AssetValueType.None) return t.Children.Count == 0 ? PrimitiveWidth(t.ValueType) : 0;
            if (t.Children.Count == 0) return 0; int width = 0;
            foreach (var child in t.Children) { int n = FixedWidth(child); if (n == 0) return 0; width = checked(width + n); } return width;
        }
        private static int PrimitiveWidth(AssetValueType type)
        {
            switch (type)
            {
                case AssetValueType.Int8: case AssetValueType.UInt8: case AssetValueType.Bool: return 1;
                case AssetValueType.Int16: case AssetValueType.UInt16: return 2;
                case AssetValueType.Int32: case AssetValueType.UInt32: case AssetValueType.Float: return 4;
                case AssetValueType.Int64: case AssetValueType.UInt64: case AssetValueType.Double: return 8;
                default: return 0;
            }
        }

        private static BundleFileInstance LoadBundle(AssetsManager manager, byte[] bytes, long limit, CancellationToken token)
        {
            Require(bytes.Length >= 32 && bytes.Take(8).SequenceEqual(Encoding.ASCII.GetBytes("UnityFS\0")), "Only UnityFS preview bundles are supported.");
            using (var reader = new AssetsFileReader(new MemoryStream(bytes, false)))
            {
                var h = new AssetBundleHeader(); h.Read(reader);
                Require((h.Version == 6 || h.Version == 7 || h.Version == 8) && h.FileStreamHeader.TotalFileSize == bytes.Length
                    && h.FileStreamHeader.DecompressedSize <= MaximumDirectoryMetadataSizeBytes && h.FileStreamHeader.CompressedSize <= bytes.Length, "Invalid/unsupported UnityFS header.");
            }
            var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "preview-script-strip.bundle", false);
            long expanded = 0; foreach (var block in bundle.file.BlockAndDirInfo.BlockInfos) { expanded += block.DecompressedSize; Require(expanded <= limit, "Expanded bundle exceeds the preview script-strip limit."); }
            token.ThrowIfCancellationRequested();
            bundle = UnpackBundle(manager, bundle, limit, token);
            for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++) SerializedMemberValidation.Validate(bundle.file, i);
            return bundle;
        }
        // Call only before loading child assets. The returned reader owns any unpacked chunks;
        // borrowed object ranges keep that owner alive through writing and verification.
        internal static BundleFileInstance UnpackBundle(AssetsManager manager, BundleFileInstance bundle,
            long limit, CancellationToken token, string context = null)
        {
            if (bundle.file.DataIsCompressed)
            {
                var unpacked = OpenUnpackedArchive(bundle.file, limit, token, context);
                var compressed = bundle;
                bundle = manager.LoadBundleFile(unpacked, "preview-script-strip.unpacked", false);
                manager.UnloadBundleFile(compressed);
            }
            return bundle;
        }
        // The caller owns the exact-length read-only view after the private writer closes.
        internal static Stream OpenUnpackedArchive(AssetBundleFile bundle, long limit, CancellationToken token, string context = null)
        {
            token.ThrowIfCancellationRequested();
            var original = bundle.DataReader;
            // AssetsTools.NET 3.0.5's SegmentStream inherits allocating Stream.ReadByte. Buffer the
            // private view so the LZMA decoder can read bytes without an allocation per read.
            using (var buffered = new AssetsFileReader(new BufferedStream(new BorrowedReadStream(original.BaseStream), StreamBufferSizeBytes)))
            {
                try
                {
                    bundle.DataReader = buffered;
                    using (var stream = new LimitedStream(limit + MaximumDirectoryMetadataSizeBytes + AdditionalArchiveAllowanceBytes, context))
                    using (var writer = new AssetsFileWriter(stream))
                    {
                        if (!TryUnpackLzma(bundle, writer, token)) bundle.Unpack(writer);
                        return stream.OpenRead();
                    }
                }
                finally { bundle.DataReader = original; }
            }
        }

        // Keep AssetsTools.NET's mixed-block reader. For a single streamed LZMA block
        // publish the same unpacked wrapper directly into our bounded, chunked store.
        private static bool TryUnpackLzma(AssetBundleFile bundle, AssetsFileWriter writer, CancellationToken token)
        {
            var blocks = bundle.BlockAndDirInfo.BlockInfos;
            if (blocks.Length != 1 || blocks[0].GetCompressionType() != 1 || !NativeLzma.Available) return false;
            var block = blocks[0];
            var original = bundle.Header;
            var storage = new AssetBundleFSHeader
            {
                Flags = AssetBundleFSHeaderFlags.HasDirectoryInfo |
                    (original.FileStreamHeader.Flags & AssetBundleFSHeaderFlags.BlockInfoNeedPaddingAtStart),
                CompressedSize = original.FileStreamHeader.DecompressedSize,
                DecompressedSize = original.FileStreamHeader.DecompressedSize
            };
            var header = new AssetBundleHeader
            {
                Signature = original.Signature, Version = original.Version,
                GenerationVersion = original.GenerationVersion, EngineVersion = original.EngineVersion,
                FileStreamHeader = storage
            };
            long dataAt = header.GetFileDataOffset();
            storage.TotalFileSize = dataAt + block.DecompressedSize;
            var directory = new AssetBundleBlockAndDirInfo
            {
                BlockInfos = new[] { new AssetBundleBlockInfo
                {
                    CompressedSize = block.DecompressedSize, DecompressedSize = block.DecompressedSize,
                    Flags = (ushort)(block.Flags & ~63)
                } },
                DirectoryInfos = bundle.BlockAndDirInfo.DirectoryInfos
            };
            writer.BigEndian = true;
            header.Write(writer);
            if (header.Version >= 7) writer.Align16();
            directory.Write(writer);
            if ((storage.Flags & AssetBundleFSHeaderFlags.BlockInfoNeedPaddingAtStart) != 0) writer.Align16();
            bundle.DataReader.Position = 0;
            if (writer.Position == dataAt && NativeLzma.TryDecode(bundle.DataReader.BaseStream,
                block.CompressedSize, writer.BaseStream, block.DecompressedSize, token)) return true;
            writer.BaseStream.SetLength(0);
            writer.Position = 0;
            return false;
        }

        internal static byte[] WriteBundle(AssetBundleFile bundle, long limit, CancellationToken token, string context = null)
            => WriteBundleCore(bundle, limit + MaximumDirectoryMetadataSizeBytes + AdditionalArchiveAllowanceBytes, limit + MaximumDirectoryMetadataSizeBytes + AdditionalArchiveAllowanceBytes,
                token, context == null ? null : context + " write", context == null ? null : context + " pack", normalizeHeader: true);

        // Standalone conversion preserves the source wrapper version and its two independent
        // producer caps; preview stripping/updating retains the existing normalized wrapper.
        internal static byte[] WriteConvertedBundle(AssetBundleFile bundle, int? maximumUnpackedBytes, int? maximumPackedBytes, CancellationToken token)
            => WriteConvertedBundle(bundle, maximumUnpackedBytes, maximumPackedBytes, token, false);

        internal static byte[] WriteConvertedBundle(AssetBundleFile bundle, int? maximumUnpackedBytes, int? maximumPackedBytes, CancellationToken token,
            bool optionalResourceBudget)
            => WriteBundleCore(bundle, maximumUnpackedBytes ?? int.MaxValue, maximumPackedBytes ?? int.MaxValue, token,
                maximumUnpackedBytes.HasValue ? "Unpacked producer" : null,
                maximumPackedBytes.HasValue ? "Packed producer" : null, normalizeHeader: false, optionalResourceBudget: optionalResourceBudget);

        private static byte[] WriteBundleCore(AssetBundleFile bundle, long maximumUnpackedBytes, long maximumPackedBytes,
            CancellationToken token, string unpackedContext, string packedContext, bool normalizeHeader, bool optionalResourceBudget = false)
        {
            var unpacked = OpenWrittenBundle(bundle, maximumUnpackedBytes, unpackedContext, token);
            var raw = new AssetBundleFile();
            using var reader = new AssetsFileReader(unpacked);
            try
            {
                raw.Read(reader);
                // AssetsTools.NET 3.0.5 Pack emits UnityFS8 flags67, outside the pinned graph reader's conventions.
                // Only the existing preview/updater route uses its supported version6 wrapper.
                long dataOffset = raw.Header.GetFileDataOffset();
                if (normalizeHeader && raw.Header.Version == 8) raw.Header.Version = 6;
                return PackLz4Core(raw, maximumPackedBytes, token, packedContext, optionalResourceBudget,
                    unpacked as LimitedStream, dataOffset);
            }
            finally { raw.Close(); }
        }
        internal static Stream OpenWrittenBundle(AssetBundleFile bundle, long maximum, string context, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var stream = new LimitedStream(maximum, context, reuseChunks: true);
            using var writer = new AssetsFileWriter(stream);
            bundle.Write(writer);
            return stream.OpenRead();
        }

        // Preserve independent 128KiB LZ4 blocks, using the
        // existing codec and reusable buffers.
        private static byte[] PackLz4(AssetBundleFile raw, long maximum, CancellationToken token)
            => PackLz4Core(raw, maximum, token, null);
        internal static byte[] PackExpandedBundle(AssetBundleFile raw, long maximum, CancellationToken token)
            => PackLz4Core(raw, maximum, token, "Prepared bundle publication");

        private static byte[] PackLz4Core(AssetBundleFile raw, long maximum, CancellationToken token, string context,
            bool optionalResourceBudget = false, LimitedStream ownedSource = null, long dataOffset = 0)
        {
            token.ThrowIfCancellationRequested();
            const int blockBytes = 128 * 1024;
            var source = raw.DataReader.BaseStream; long dataBytes = source.Length;
            int count = checked((int)((dataBytes + blockBytes - 1) / blockBytes));
            var blocks = new AssetBundleBlockInfo[count];
            var directory = new AssetBundleBlockAndDirInfo { Hash = default(Hash128), BlockInfos = blocks,
                DirectoryInfos = raw.BlockAndDirInfo.DirectoryInfos };
            byte[] DirectoryBytes()
            {
                using (var stream = new LimitedStream(MaximumDirectoryMetadataSizeBytes, optionalResourceBudget ? "Particle resource directory" : null))
                { using (var writer = new AssetsFileWriter(stream)) { writer.BigEndian = true; directory.Write(writer); } return stream.ToArray(); }
            }
            var header = new AssetBundleHeader { Signature = raw.Header.Signature, Version = raw.Header.Version,
                GenerationVersion = raw.Header.GenerationVersion, EngineVersion = raw.Header.EngineVersion,
                FileStreamHeader = new AssetBundleFSHeader { Flags = (AssetBundleFSHeaderFlags)CanonicalArchiveFlags } };
            using (var scratch = new LimitedStream(maximum, context, reuseChunks: true))
            {
                int headerBytes;
                using (var writer = new AssetsFileWriter(new BorrowedWriteStream(scratch)))
                { header.Write(writer); if (header.Version >= 7) writer.Align16(); headerBytes = checked((int)writer.Position); }
                // Keep only payload in scratch; assemble the header/directory at exact final
                // positions without reserving unused space or invoking the legacy file-backed packer.
                scratch.SetLength(0); scratch.Position = 0;
                // A tight producer limit may require the previous HC ratio. Incompressible
                // blocks are stored raw, so the expanded payload bounds the fast path.
                bool tightLimit = dataBytes + headerBytes + LZ4Codec.MaximumOutputSize(MaximumDirectoryMetadataSizeBytes) > maximum;
                if (ownedSource != null && dataOffset >= 0 && dataOffset == ownedSource.Length - dataBytes)
                    WriteArchiveBlocksCore(source, scratch, blocks, blockBytes, token, tightLimit, ownedSource, dataOffset);
                else
                    WriteArchiveBlocks(source, scratch, blocks, blockBytes, token, tightLimit);
                var info = DirectoryBytes(); var encoded = new byte[LZ4Codec.MaximumOutputSize(info.Length)];
                int infoSize = LZ4Codec.Encode(info, 0, info.Length, encoded, 0, encoded.Length, LZ4Level.L09_HC);
                Require(infoSize > 0, "LZ4 archive directory encoding failed.");
                long payloadBytes = scratch.Length, sizeTotal = headerBytes + infoSize + payloadBytes;
                CheckOutputLimit(sizeTotal, maximum, context);
                var result = new byte[checked((int)sizeTotal)];
                header.FileStreamHeader.TotalFileSize = sizeTotal; header.FileStreamHeader.CompressedSize = (uint)infoSize;
                header.FileStreamHeader.DecompressedSize = (uint)info.Length;
                using (var writer = new AssetsFileWriter(new MemoryStream(result, true)))
                { header.Write(writer); if (header.Version >= 7) writer.Align16(); }
                Buffer.BlockCopy(encoded, 0, result, headerBytes, infoSize);
                scratch.CopyRange(0, result, headerBytes + infoSize, checked((int)payloadBytes));
                return result;
            }
        }

        private static void WriteArchiveBlocks(Stream source, Stream target, AssetBundleBlockInfo[] blocks,
            int blockBytes, CancellationToken token, bool highCompression)
            => WriteArchiveBlocksCore(source, target, blocks, blockBytes, token, highCompression, null, 0);

        private static void WriteArchiveBlocksCore(Stream source, Stream target, AssetBundleBlockInfo[] blocks,
            int blockBytes, CancellationToken token, bool highCompression, LimitedStream ownedSource, long dataOffset)
        {
            var level = highCompression ? LZ4Level.L09_HC : LZ4Level.L00_FAST;
            const int maximumWorkers = 4;
            const int blocksPerWorker = 4;
            const int parallelBlockThreshold = 32;
            int workers = blocks.Length < parallelBlockThreshold ? 1 : Math.Min(Environment.ProcessorCount, maximumWorkers);
            int batchSize = workers == 1 ? 1 : workers * blocksPerWorker;
            var batch = new ArchiveBlock[batchSize];
            int outputBytes = LZ4Codec.MaximumOutputSize(blockBytes);
            for (int i = 0; i < batch.Length; i++) batch[i] = new ArchiveBlock(blockBytes, outputBytes);

            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = workers };
            source.Position = 0;
            long length = source.Length;
            int batchCount = 0;
            void Encode(int worker)
            {
                for (int i = worker; i < batchCount; i += workers)
                {
                    token.ThrowIfCancellationRequested();
                    var block = batch[i];
                    block.PackedSize = LZ4Codec.Encode(block.Input, 0, block.Size, block.Output, 0,
                        block.Output.Length, level);
                }
            }

            for (int first = 0; first < blocks.Length; first += batchSize)
            {
                batchCount = Math.Min(batchSize, blocks.Length - first);
                for (int i = 0; i < batchCount; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var block = batch[i];
                    block.Size = (int)Math.Min(blockBytes, length - source.Position);
                    for (int at = 0; at < block.Size;)
                    {
                        int read = source.Read(block.Input, at, block.Size - at);
                        Require(read > 0, "Truncated archive data during packing.");
                        at += read;
                    }
                }

                // All workers read independent copies. Only the private, forward-only writer
                // can return consumed chunks for scratch to rent during this same pack.
                ownedSource?.ReleaseBefore(dataOffset + source.Position);

                // Only compression runs concurrently. Each block starts with an empty
                // dictionary, and the directory and payload are emitted in source order.
                if (workers == 1) Encode(0);
                else Parallel.For(0, workers, options, Encode);

                for (int i = 0; i < batchCount; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var block = batch[i];
                    Require(block.PackedSize > 0, "LZ4 archive block encoding failed.");
                    // Unity can read an equal-size block as raw regardless of its compression flag.
                    bool compressed = block.PackedSize < block.Size;
                    int packedSize = compressed ? block.PackedSize : block.Size;
                    target.Write(compressed ? block.Output : block.Input, 0, packedSize);
                    blocks[first + i] = new AssetBundleBlockInfo { DecompressedSize = (uint)block.Size,
                        CompressedSize = (uint)packedSize, Flags = (ushort)(compressed ? CanonicalCompressedBlockFlags : 0) };
                }
            }
        }

        private sealed class ArchiveBlock
        {
            internal readonly byte[] Input, Output;
            internal int Size, PackedSize;

            internal ArchiveBlock(int inputBytes, int outputBytes)
            {
                Input = new byte[inputBytes];
                Output = new byte[outputBytes];
            }
        }

        private sealed class BorrowedWriteStream : Stream
        {
            private readonly Stream target;
            internal BorrowedWriteStream(Stream target) { this.target = target; }
            public override bool CanRead => false;
            public override bool CanSeek => target.CanSeek;
            public override bool CanWrite => target.CanWrite;
            public override long Length => target.Length;
            public override long Position { get => target.Position; set => target.Position = value; }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => target.Seek(offset, origin);
            public override void Flush() => target.Flush();
            public override void SetLength(long value) => target.SetLength(value);
            public override void Write(byte[] buffer, int offset, int count) => target.Write(buffer, offset, count);
        }
        private static void ValidateSerialized(byte[] bytes)
        {
            using (var reader = new AssetsFileReader(new MemoryStream(bytes, false)))
            {
                var h = new AssetsFileHeader(); h.Read(reader);
                Require(h.Version >= 17 && h.Version <= 22 && h.FileSize == bytes.Length && h.MetadataSize >= 0
                    && h.GetSize() <= bytes.Length && h.MetadataSize <= bytes.Length - h.GetSize()
                    && h.DataOffset >= h.GetSize() + h.MetadataSize && h.DataOffset <= bytes.Length, "Invalid or unsupported prepared serialized header.");
                var c = new Cursor(bytes, (int)h.GetSize(), checked((int)(h.GetSize() + h.MetadataSize)), h.Endianness);
                c.CString(); c.Skip(4); bool trees = c.Boolean(); int types = c.Count(20);
                for (int i = 0; i < types; i++) Type(false);
                int objects = c.Count(16);
                for (int i = 0; i < objects; i++)
                {
                    c.Align(); c.Skip(8); long at = h.Version >= 22 ? c.I64() : c.U32(); uint size = c.U32(); int type = c.I32();
                    Require(type >= 0 && type < types && at >= 0 && at <= bytes.Length - h.DataOffset && size <= bytes.Length - h.DataOffset - at, "Invalid prepared serialized object range/type.");
                }
                int scripts = c.Count(12); for (int i = 0; i < scripts; i++) { c.Skip(4); c.Align(); c.Skip(8); }
                int externals = c.Count(22); for (int i = 0; i < externals; i++) { c.CString(); c.Skip(20); c.CString(); }
                if (h.Version >= 20) { int references = c.Count(20); for (int i = 0; i < references; i++) Type(true); }
                c.CString();
                void Type(bool reference)
                {
                    int id = c.I32(); c.Boolean(); ushort script = c.U16(); if (id == MonoBehaviourClassId || reference && script != ushort.MaxValue) c.Skip(16); c.Skip(16);
                    if (!trees) return; int nodes = c.Count(h.Version >= 18 ? 32 : 24); int strings = c.I32(); c.Skip((long)nodes * (h.Version >= 18 ? 32 : 24)); c.Skip(strings);
                    if (h.Version < 21) return;
                    if (reference) { c.CString(); c.CString(); c.CString(); } else { int count = c.Count(4); c.Skip((long)count * 4); }
                }
            }
        }
        private static void VerifyStreamMember(AssetBundleFile source, AssetBundleFile output, int index, CancellationToken token)
        {
            source.GetFileRange(index, out long sourceAt, out long size);
            output.GetFileRange(index, out long outputAt, out long outputSize);
            Require(size <= int.MaxValue, "Oversized stream member.");
            Require(size == outputSize, "Stream member bytes changed.");
            source.DataReader.Position = sourceAt; output.DataReader.Position = outputAt;
            var a = new byte[StreamComparisonBufferSizeBytes]; var b = new byte[a.Length];
            for (long at = 0; at < size;)
            {
                token.ThrowIfCancellationRequested(); int count = (int)Math.Min(a.Length, size - at);
                ReadExact(source.DataReader, a, count); ReadExact(output.DataReader, b, count);
                for (int i = 0; i < count; i++) Require(a[i] == b[i], "Stream member bytes changed.");
                at += count;
            }
        }
        private static void ReadExact(AssetsFileReader reader, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            { int size = reader.Read(buffer, read, count - read); Require(size > 0, "Truncated stream member."); read += size; }
        }
        // Source readers outlive rewriting and verification. Unchanged objects borrow exact read-only
        // ranges; only an authorized payload edit needs its own bytes. No public input/output aliases change.
        internal sealed class ObjectSpan
        {
            internal readonly Stream Stream;
            internal readonly byte[] Bytes;
            internal readonly long Start;
            internal readonly int Length;
            private ObjectSpan(Stream stream, byte[] bytes, long start, int length)
            { Stream = stream; Bytes = bytes; Start = start; Length = length; }
            internal static ObjectSpan FromBytes(byte[] bytes) => new ObjectSpan(null, bytes, 0, bytes.Length);
            internal static ObjectSpan Read(AssetsFile file, AssetFileInfo info)
            {
                Require(info.ByteSize <= int.MaxValue, "Oversized serialized object.");
                long start = info.GetAbsoluteByteOffset(file); var stream = file.Reader.BaseStream;
                Require(start >= 0 && start <= stream.Length && info.ByteSize <= stream.Length - start, "Truncated serialized object.");
                return new ObjectSpan(stream, null, start, (int)info.ByteSize);
            }
            internal static ObjectSpan Range(Stream stream, long start, long length)
            {
                Require(length >= 0 && length <= int.MaxValue && start >= 0 && start <= stream.Length
                    && length <= stream.Length - start, "Truncated serialized range.");
                return new ObjectSpan(stream, null, start, (int)length);
            }
            internal string Hash(byte[] buffer, CancellationToken token)
            {
                using (var hash = SHA256.Create())
                {
                    for (int at = 0; at < Length;)
                    {
                        token.ThrowIfCancellationRequested(); int count = Math.Min(buffer.Length, Length - at);
                        Read(at, buffer, count); hash.TransformBlock(buffer, 0, count, buffer, 0); at += count;
                    }
                    token.ThrowIfCancellationRequested(); hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
                }
            }
            internal byte[] Copy()
            { var bytes = new byte[Length]; Read(0, bytes, Length); return bytes; }
            internal void Read(int at, byte[] target, int count)
            {
                if (Bytes != null) { Buffer.BlockCopy(Bytes, checked((int)Start + at), target, 0, count); return; }
                Stream.Position = Start + at; int offset = 0;
                while (offset < count)
                { int read = Stream.Read(target, offset, count - offset); Require(read > 0, "Truncated serialized object."); offset += read; }
            }
            internal void WriteTo(Stream target, byte[] buffer, CancellationToken token)
            {
                for (int at = 0; at < Length;)
                {
                    token.ThrowIfCancellationRequested(); int count = Math.Min(buffer.Length, Length - at);
                    Read(at, buffer, count); target.Write(buffer, 0, count); at += count;
                }
            }
            internal bool Equal(ObjectSpan other, byte[] left, byte[] right, CancellationToken token)
            {
                if (Length != other.Length) return false;
                for (int at = 0; at < Length;)
                {
                    token.ThrowIfCancellationRequested(); int count = Math.Min(left.Length, Length - at);
                    Read(at, left, count); other.Read(at, right, count);
                    if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
                    at += count;
                }
                return true;
            }
        }
        private static byte[] WriteType(TypeTreeType t, AssetsFile f)
        { using (var s = new MemoryStream()) { using (var w = new AssetsFileWriter(s)) t.Write(w, f.Header.Version, f.Metadata.TypeTreeEnabled); return s.ToArray(); } }
        private static byte[] WriteExternal(AssetsFileExternal e)
        { using (var s = new MemoryStream()) { using (var w = new AssetsFileWriter(s)) e.Write(w); return s.ToArray(); } }
        private static bool IsScript(int id) => id == MonoBehaviourClassId || id == MonoScriptClassId;
        private static string Hash(byte[] bytes) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static void CheckInput(byte[] bytes, long limit)
        { if (bytes == null) throw new ArgumentNullException(nameof(bytes)); if (limit <= 0 || limit > int.MaxValue - MaximumDirectoryMetadataSizeBytes - AdditionalArchiveAllowanceBytes) throw new ArgumentOutOfRangeException(nameof(limit)); Require(bytes.LongLength <= limit + MaximumDirectoryMetadataSizeBytes + AdditionalArchiveAllowanceBytes, "Input exceeds the script-strip byte limit."); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
        private static void CheckOutputLimit(long required, long limit, string context)
        {
            if (required >= 0 && required <= limit) return;
            if (context != null) throw new ConversionOutputLimitException(context + " output exceeds its configured " + limit + "-byte write limit.");
            throw new InvalidDataException("Script-strip output exceeds the bounded byte limit.");
        }
        // AssetsFile.Write otherwise allocates an 80KiB copy buffer per unchanged object.
        // These private ranges retain their exact source owner until the existing manager finally.
        internal sealed class BorrowedObjectReplacer : IContentReplacer
        {
            private readonly ObjectSpan span;
            private readonly byte[] buffer;
            private readonly CancellationToken token;
            internal BorrowedObjectReplacer(ObjectSpan span, byte[] buffer, CancellationToken token)
            { this.span = span; this.buffer = buffer; this.token = token; }
            public void Write(AssetsFileWriter writer, bool finalWrite) => span.WriteTo(writer.BaseStream, buffer, token);
            public bool HasPreview() => true;
            public Stream GetPreviewStream() => new SegmentStream(span.Stream, span.Start, span.Length);
            public ContentReplacerType GetReplacerType() => ContentReplacerType.AddOrModify;
            public long GetSize() => span.Length;
        }
        // Disposing a temporary buffered reader must not close the manager-owned source.
        private sealed class BorrowedReadStream : Stream
        {
            private readonly Stream source;
            internal BorrowedReadStream(Stream source) { this.source = source; }
            public override bool CanRead => source.CanRead;
            public override bool CanSeek => source.CanSeek;
            public override bool CanWrite => false;
            public override long Length => source.Length;
            public override long Position { get => source.Position; set => source.Position = value; }
            public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
        // The pinned archive writer seeks/backpatches through Stream. Fixed chunks avoid a
        // second capacity-sized array while the exact caller-owned output is allocated.
        internal sealed class LimitedStream : Stream
        {
            private const int ChunkBytes = 65536;
            private readonly long limit;
            private readonly string context;
            private readonly List<byte[]> chunks;
            private readonly bool readOnly;
            private ArrayPool<byte> pool;
            private long length, position;
            private bool disposed, sealedView;
            private int releasedChunks;
            internal LimitedStream(long limit, string context = null, bool reuseChunks = false)
            {
                this.limit = limit; this.context = context; chunks = new List<byte[]>();
                if (reuseChunks) pool = ArrayPool<byte>.Shared;
            }
            private LimitedStream(List<byte[]> chunks, long length, ArrayPool<byte> pool)
            { this.chunks = chunks; this.length = length; this.pool = pool; limit = length; readOnly = true; }
            public override bool CanRead => !disposed;
            public override bool CanSeek => !disposed;
            public override bool CanWrite => !disposed && !readOnly && !sealedView;
            public override long Length { get { Open(); return length; } }
            public override long Position
            {
                get { Open(); return position; }
                set { Open(); if (value < 0 || value > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(value)); position = value; }
            }
            private void Open() { if (disposed) throw new ObjectDisposedException(nameof(LimitedStream)); }
            private void Writable()
            { Open(); if (readOnly || sealedView) throw new NotSupportedException("This archive view is read-only."); }
            private static void Range(byte[] buffer, int offset, int count)
            {
                if (buffer == null) throw new ArgumentNullException(nameof(buffer));
                if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
                if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
                if (offset > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count), "The buffer range is invalid.");
            }
            private void Reserve(long end)
            {
                CheckOutputLimit(end, limit, context);
                while ((long)chunks.Count * ChunkBytes < end) chunks.Add(pool?.Rent(ChunkBytes) ?? new byte[ChunkBytes]);
            }
            private void Clear(long start, long count)
            {
                while (count > 0)
                {
                    int chunk = (int)(start / ChunkBytes), at = (int)(start % ChunkBytes);
                    int size = (int)Math.Min(count, ChunkBytes - at); Array.Clear(chunks[chunk], at, size);
                    start += size; count -= size;
                }
            }
            private void CheckRetained(long start)
            {
                if (start / ChunkBytes < releasedChunks)
                    throw new InvalidOperationException("Cannot reread released private archive data.");
            }
            private void Copy(long start, byte[] buffer, int offset, int count, bool write)
            {
                if (count > 0) CheckRetained(start);
                while (count > 0)
                {
                    int chunk = (int)(start / ChunkBytes), at = (int)(start % ChunkBytes);
                    int size = Math.Min(count, ChunkBytes - at);
                    if (write) Buffer.BlockCopy(buffer, offset, chunks[chunk], at, size);
                    else Buffer.BlockCopy(chunks[chunk], at, buffer, offset, size);
                    start += size; offset += size; count -= size;
                }
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                Range(buffer, offset, count); Open();
                int size = (int)Math.Min(count, Math.Max(0, length - position));
                Copy(position, buffer, offset, size, false); position += size; return size;
            }
            public override int ReadByte()
            {
                Open(); if (position >= length) return -1;
                CheckRetained(position);
                int value = chunks[(int)(position / ChunkBytes)][(int)(position % ChunkBytes)]; position++; return value;
            }
            public override void Write(byte[] buffer, int offset, int count)
            {
                Range(buffer, offset, count); Writable();
                CheckOutputLimit(position + count, limit, context);
                Reserve(position + count);
                if (position > length) Clear(length, position - length);
                Copy(position, buffer, offset, count, true); position += count; length = Math.Max(length, position);
            }
            public override void WriteByte(byte value)
            {
                Writable(); CheckOutputLimit(position + 1, limit, context); Reserve(position + 1);
                if (position > length) Clear(length, position - length);
                chunks[(int)(position / ChunkBytes)][(int)(position % ChunkBytes)] = value;
                position++; length = Math.Max(length, position);
            }
            public override void SetLength(long value)
            {
                Writable(); Reserve(value);
                if (value < length) Clear(value, length - value);
                else if (value > length) Clear(length, value - length);
                length = value; if (position > value) position = value;
                int retained = (int)((value + ChunkBytes - 1) / ChunkBytes);
                if (chunks.Count > retained)
                {
                    if (pool != null)
                        for (int index = retained; index < chunks.Count; index++) pool.Return(chunks[index]);
                    chunks.RemoveRange(retained, chunks.Count - retained);
                }
            }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Open(); long next;
                switch (origin)
                {
                    case SeekOrigin.Begin: next = offset; break;
                    case SeekOrigin.Current: next = checked(position + offset); break;
                    case SeekOrigin.End: next = checked(length + offset); break;
                    default: throw new ArgumentException("Invalid seek origin.", nameof(origin));
                }
                if (next < 0) throw new IOException("Cannot seek before the beginning of the stream.");
                Position = next; return position;
            }
            public override void Flush() { Open(); }
            internal Stream OpenRead()
            {
                Writable();
                // The read view owns pooled storage until its archive reader closes.
                var view = new LimitedStream(chunks, length, pool);
                sealedView = true;
                pool = null;
                return view;
            }
            internal void ReleaseBefore(long end)
            {
                Open();
                Require(readOnly && pool != null && end >= 0 && end <= length, "Invalid private archive release.");
                if (position != end) return;
                int complete = end == length ? chunks.Count : (int)(end / ChunkBytes);
                while (releasedChunks < complete)
                {
                    pool.Return(chunks[releasedChunks]);
                    chunks[releasedChunks++] = null;
                }
            }
            internal byte[] ToArray()
            { var result = new byte[checked((int)length)]; Copy(0, result, 0, result.Length, false); return result; }
            internal void CopyRange(long start, byte[] target, int offset, int count)
            { Open(); Require(start >= 0 && start <= length && count >= 0 && count <= length - start, "Invalid private archive copy range."); Copy(start, target, offset, count, false); }
            protected override void Dispose(bool disposing)
            {
                if (disposing && !disposed && pool != null)
                {
                    for (int i = releasedChunks; i < chunks.Count; i++) pool.Return(chunks[i]);
                    chunks.Clear();
                }
                disposed = true;
                base.Dispose(disposing);
            }
        }
        private sealed class Cursor
        {
            private const int MaximumIdentityStringSizeBytes = 4096;
            private readonly byte[] bytes; private readonly Stream stream; private readonly long origin;
            private readonly int end; private readonly bool bigEndian; internal int Position;
            internal Cursor(byte[] bytes, int start, int end, bool bigEndian) { this.bytes = bytes; Position = start; this.end = end; this.bigEndian = bigEndian; }
            internal Cursor(ObjectSpan span, bool bigEndian)
            { bytes = span.Bytes; stream = span.Stream; origin = span.Start; end = span.Length; this.bigEndian = bigEndian; }
            private byte At(int index)
            {
                if (bytes != null) return bytes[checked((int)origin + index)];
                stream.Position = origin + index; int value = stream.ReadByte();
                Require(value >= 0, "Truncated serialized object."); return (byte)value;
            }
            internal void Skip(long count) { Require(count >= 0 && count <= end - Position, "Serialized field extends beyond its bounded payload."); Position += (int)count; }
            internal void Align() => Skip((4 - (Position & 3)) & 3);
            internal uint U32() { Skip(4); int at = Position - 4; return bigEndian ? (uint)At(at) << 24 | (uint)At(at + 1) << 16 | (uint)At(at + 2) << 8 | At(at + 3) : At(at) | (uint)At(at + 1) << 8 | (uint)At(at + 2) << 16 | (uint)At(at + 3) << 24; }
            internal int I32() => unchecked((int)U32());
            internal long I64() { uint first = U32(), second = U32(); return unchecked((long)(bigEndian ? (ulong)first << 32 | second : (ulong)second << 32 | first)); }
            internal ushort U16() { Skip(2); int at = Position - 2; return (ushort)(bigEndian ? At(at) << 8 | At(at + 1) : At(at) | At(at + 1) << 8); }
            internal bool Boolean() { Skip(1); byte value = At(Position - 1); Require(value <= 1, "Invalid serialized boolean."); return value != 0; }
            internal int Count(int minimumSize) { int count = I32(); Require(count >= 0 && count <= (end - Position) / minimumSize, "Invalid bounded serialized metadata count."); return count; }
            internal void CString() { int start = Position; while (true) { Skip(1); if (At(Position - 1) == 0) return; Require(Position - start <= MaximumIdentityStringSizeBytes, "Serialized identity string exceeds the supported bound."); } }
        }
    }
}
