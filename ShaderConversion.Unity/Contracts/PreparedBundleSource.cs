using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    internal enum PreparedBundleArchiveKind { Standalone, Consumer, SharedOriginal }

    // Member binding keys and output names remain separate: only the binding key identifies a ContentFile owner.
    internal sealed class PreparedSourceObjectIdentity : IEquatable<PreparedSourceObjectIdentity>
    {
        internal PreparedSourceObjectIdentity(PreparedBundleArchiveKind archive, string memberId, string memberName, long pathId, int classId)
        {
            Archive = archive; MemberId = memberId; MemberName = memberName; PathId = pathId; ClassId = classId;
        }
        internal PreparedBundleArchiveKind Archive { get; }
        internal string MemberId { get; }
        internal string MemberName { get; }
        internal long PathId { get; }
        internal int ClassId { get; }
        public bool Equals(PreparedSourceObjectIdentity other) => other != null && Archive == other.Archive
            && MemberId == other.MemberId && MemberName == other.MemberName && PathId == other.PathId && ClassId == other.ClassId;
        public override bool Equals(object other) => Equals(other as PreparedSourceObjectIdentity);
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Archive;
                hash = hash * 397 ^ StringComparer.Ordinal.GetHashCode(MemberId);
                hash = hash * 397 ^ StringComparer.Ordinal.GetHashCode(MemberName);
                hash = hash * 397 ^ PathId.GetHashCode();
                return hash * 397 ^ ClassId;
            }
        }
    }

    internal sealed class PreparedMaterialSourceOwner
    {
        private readonly HashSet<string> savedNames;
        internal PreparedMaterialSourceOwner(PreparedSourceObjectIdentity material, PreparedSourceObjectIdentity shader,
            ShaderConversionReport report, IEnumerable<string> savedNames)
        {
            Material = material; Shader = shader; Report = report;
            this.savedNames = new HashSet<string>(savedNames, StringComparer.Ordinal);
        }
        internal PreparedSourceObjectIdentity Material { get; }
        internal PreparedSourceObjectIdentity Shader { get; }
        internal ShaderConversionReport Report { get; }
        internal bool HasSavedProperty(string name) => savedNames.Contains(name);
        internal bool HasAnySavedProperty(IEnumerable<string> names) => savedNames.Overlaps(names);
    }

    internal sealed class PreparedSourceArchiveSnapshot
    {
        private readonly byte[] bytes;
        private readonly PreparationArchive expanded;
        internal PreparedSourceArchiveSnapshot(PreparationArchive expanded) { this.expanded = expanded; }
        internal PreparationArchive Archive => expanded ?? (PreparationArchive)bytes;
        internal void AccountForStorage(Action<byte[]> add)
        {
            if (expanded == null) add(bytes);
            else expanded.AccountForStorage(add);
        }
        private readonly string sha256;
        private PreparedSourceArchiveSnapshot(byte[] bytes, string sha256) { this.bytes = bytes; this.sha256 = sha256; }
        internal string Sha256 => sha256 ?? expanded.Sha256;
        internal byte[] Snapshot => bytes ?? expanded.Packed;
        internal int ByteLength => Snapshot.Length;
        internal byte[] CopyBytes() => (byte[])Snapshot.Clone();
        internal static PreparedSourceArchiveSnapshot Capture(byte[] source, string expectedHash)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var snapshot = (byte[])source.Clone();
            string actual = PreviewCameraCaptureArtifact.Hash(snapshot);
            if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Prepared source archive bytes differ from their verified hash.");
            return new PreparedSourceArchiveSnapshot(snapshot, actual);
        }
    }

    internal sealed class PreparedBundleArchive
    {
        internal PreparedBundleArchive(PreparedBundleArchiveKind kind, PreparedSourceArchiveSnapshot original,
            PreparedSourceArchiveSnapshot nativeInput)
        { Kind = kind; Original = original; NativeInput = nativeInput; }
        internal PreparedBundleArchiveKind Kind { get; }
        // Original is the complete source artifact; NativeInput may be an authenticated object projection.
        internal PreparedSourceArchiveSnapshot Original { get; }
        internal PreparedSourceArchiveSnapshot NativeInput { get; }
    }

    // A cold source inventory, not a conversion result, native lease, derivative receipt or runtime admission.
    // One preparation loop can start private current bytes with Archives.ToDictionary(a => a.Kind, a => a.NativeInput.CopyBytes()).
    internal sealed class PreparedBundleSource
    {
        private readonly IReadOnlyDictionary<ShaderConversionReport, PreparedSourceObjectIdentity> shaders;
        private readonly IReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>> materialOwners;
        private readonly IReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>> nativeMaterialOwners;
        private PreparedBundleSource(ConvertedShaderAddressCatalog catalog, OriginalUnadmittedShaderGraphResult graph,
            object contentPlanIdentity, OriginalContentPlanData contentPlan, PreparedBundleArchive[] archives,
            ShaderConversionReport[] reports, ShaderConversionReport[] nativeReports,
            IDictionary<ShaderConversionReport, PreparedSourceObjectIdentity> shaders,
            IDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>> materialOwners,
            IDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>> nativeMaterialOwners,
            Dictionary<ShaderConversionReport, ServiceFreeStaticShaderProof> nativeUrpCameraProofs,
            PreparedGraphMaterialInventory graphMaterials = null, HashSet<ShaderConversionReport> nativeOverlays = null)
        {
            Catalog = catalog; Graph = graph; ContentPlanIdentity = contentPlanIdentity; ContentPlan = contentPlan;
            Archives = Array.AsReadOnly(archives); Reports = Array.AsReadOnly(reports); NativeReports = Array.AsReadOnly(nativeReports);
            this.shaders = new ReadOnlyDictionary<ShaderConversionReport, PreparedSourceObjectIdentity>(
                new Dictionary<ShaderConversionReport, PreparedSourceObjectIdentity>(shaders));
            this.materialOwners = new ReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>>(
                new Dictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>>(materialOwners));
            this.nativeMaterialOwners = new ReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>>(
                new Dictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>>(nativeMaterialOwners));
            GraphMaterials = graphMaterials;
            NativeUrpCameraProofs = nativeUrpCameraProofs;
            this.nativeOverlays = nativeOverlays;
        }
        // Compare this non-null identity, never nullable original results, across prepared inventories/registrations.
        internal object Identity => this;
        internal ConvertedShaderAddressCatalog Catalog { get; }
        internal BundleConversionResult Conversion => Catalog?.Conversion;
        internal OriginalUnadmittedShaderGraphResult Graph { get; }
        internal object ContentPlanIdentity { get; }
        internal OriginalContentPlanData ContentPlan { get; }
        internal PreparedGraphMaterialInventory GraphMaterials { get; }
        internal IReadOnlyDictionary<ShaderConversionReport, ServiceFreeStaticShaderProof> NativeUrpCameraProofs { get; }
        private readonly HashSet<ShaderConversionReport> nativeOverlays;
        internal bool MayRequirePrivateOverlay(ShaderConversionReport report) => nativeOverlays?.Contains(report) == true;
        internal IReadOnlyList<PreparedBundleArchive> Archives { get; }
        internal IReadOnlyList<ShaderConversionReport> Reports { get; }
        internal IReadOnlyList<ShaderConversionReport> NativeReports { get; }
        internal PreparedSourceObjectIdentity Shader(ShaderConversionReport report) => shaders[report];
        internal PreparedBundleArchive Archive(ShaderConversionReport report) => Archives.Single(archive => archive.Kind == Shader(report).Archive);
        internal IReadOnlyList<PreparedMaterialSourceOwner> MaterialOwners(ShaderConversionReport report) => materialOwners[report];
        internal IReadOnlyList<PreparedMaterialSourceOwner> NativeMaterialOwners(ShaderConversionReport report) => nativeMaterialOwners[report];

        internal static PreparedBundleSource FromCatalog(ConvertedShaderAddressCatalog catalog, CancellationToken cancellationToken = default)
            => FromCatalog(catalog, cancellationToken, false, out _);

        internal static PreparedBundleSource FromCatalog(ConvertedShaderAddressCatalog catalog, CancellationToken cancellationToken,
            bool unpacked, out PreparationArchive preparation, PreparationArchive converted = null)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            var conversion = catalog.Conversion;
            if (conversion == null || !conversion.HasOutput)
                throw new ArgumentException("Prepared standalone sources require a genuine complete converted Shader catalog.", nameof(catalog));
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = converted == null ? PreparedSourceArchiveSnapshot.Capture(conversion.BundleBytes, conversion.OutputSha256)
                : new PreparedSourceArchiveSnapshot(converted);
            preparation = converted ?? (unpacked ? PreparationArchive.Unpack(snapshot.Snapshot, snapshot.Sha256) : null);
            var reports = conversion.Shaders.ToArray();
            if (catalog.Entries.Count != reports.Length || reports.Any(report => report == null
                || catalog.Entries.Count(entry => ReferenceEquals(entry.Report, report)) != 1))
                throw new InvalidDataException("The complete standalone Shader catalog and report inventory disagree.");
            var shaders = reports.ToDictionary(report => report, report => new PreparedSourceObjectIdentity(
                PreparedBundleArchiveKind.Standalone, report.SerializedFile, report.SerializedFile, report.ShaderPathId, (int)AssetClassID.Shader));
            var owners = reports.ToDictionary(report => report, report => new List<PreparedMaterialSourceOwner>());
            var nativeUrpCameraProofs = new Dictionary<ShaderConversionReport, ServiceFreeStaticShaderProof>();
            var nativeOverlays = new HashSet<ShaderConversionReport>();
            var archive = preparation ?? snapshot.Archive;
            var manager = new AssetsManager();
            try
            {
                var bundle = preparation == null
                    ? manager.LoadBundleFile(new MemoryStream(snapshot.CopyBytes(), false), "prepared-source-inventory", true)
                    : preparation.OpenBundle(manager, "prepared-source-inventory");
                foreach (var group in reports.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var indices = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Where(index => bundle.file.GetFileName(index) == group.Key).ToArray();
                    if (indices.Length != 1) throw new InvalidDataException("A standalone report has no unique original serialized member.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, indices[0], false);
                    var byId = group.ToDictionary(report => report.ShaderPathId);
                    foreach (var report in group)
                    {
                        if (report.NativeUrpCamera == null || report.NativeUrpCamera.RequiresPreTransparentDepth) continue;
                        cancellationToken.ThrowIfCancellationRequested();
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(value => value.PathId == report.ShaderPathId);
                        var payload = BundleConverter.ReadObject(assets.file, info);
                        nativeUrpCameraProofs.Add(report, ServiceFreeStaticShaderProof.FromNativePayload(report,
                            PreviewCameraCaptureArtifact.Hash(payload), archive.ProofSnapshotSha256, archive.UsesExpandedProofSnapshot));
                    }
                    var nativeSlots = new Dictionary<long, ShaderConversionReport>();
                    foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Material))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var material = manager.ReadObjectTree(assets, info); var pointer = material["m_Shader"];
                        if (pointer.IsDummy || pointer["m_FileID"].IsDummy || pointer["m_PathID"].IsDummy)
                            throw new InvalidDataException("A stored Material has no complete Shader pointer.");
                        // Preserve the existing standalone contract. A graph receipt, not a guessed external path, grants nonlocal ownership.
                        if (pointer["m_FileID"].AsInt == 0 && byId.TryGetValue(pointer["m_PathID"].AsLong, out var report))
                        {
                            owners[report].Add(new PreparedMaterialSourceOwner(new PreparedSourceObjectIdentity(
                                PreparedBundleArchiveKind.Standalone, group.Key, group.Key, info.PathId, (int)AssetClassID.Material),
                                shaders[report], report, PreparedGraphMaterialInventory.ReadSavedPropertyNames(material)));
                            if (nativeUrpCameraProofs.ContainsKey(report)) nativeSlots.Add(info.PathId, report);
                        }
                    }
                    if (nativeSlots.Count == 0) continue;
                    // Find possible overlay runs while the source member is open. This only
                    // budgets private copies. The live mesh, queue and layer decide routing.
                    foreach (var info in assets.file.GetAssetsOfType(AssetClassID.MeshRenderer))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var renderer = manager.ReadObjectTree(assets, info);
                        if (renderer["m_Materials"].IsDummy) continue;
                        var slots = PreviewMonoShaderContract.Items(renderer, "m_Materials");
                        if (slots.Count < 2) continue;
                        // A native mesh can also combine opaque and transparent
                        // materials in either order. Queue overrides are live.
                        for (int i = slots.Count - 1; i >= 0; --i)
                        {
                            var overlay = NativeSlot(i);
                            if (overlay == null) break;
                            nativeOverlays.Add(overlay);
                        }
                        ShaderConversionReport NativeSlot(int index) => slots[index]["m_FileID"].AsInt == 0
                            && nativeSlots.TryGetValue(slots[index]["m_PathID"].AsLong, out var shader) ? shader : null;
                    }
                }
            }
            finally { manager.UnloadAll(true); }
            var frozen = owners.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<PreparedMaterialSourceOwner>)Array.AsReadOnly(pair.Value.ToArray()));
            return new PreparedBundleSource(catalog, null, null, null,
                new[] { new PreparedBundleArchive(PreparedBundleArchiveKind.Standalone, snapshot, snapshot) },
                reports, reports, shaders, frozen, frozen, nativeUrpCameraProofs, nativeOverlays: nativeOverlays);
        }

        internal static PreparedBundleSource FromGraph(OriginalUnadmittedShaderGraphResult graph,
            OriginalSharedDependencyPreviewPlan source, OriginalSelectedPrefabPreviewPlan selected = null,
            CancellationToken cancellationToken = default)
        {
            if (graph == null || source == null) throw new ArgumentNullException();
            cancellationToken.ThrowIfCancellationRequested();
            var inventory = PreparedGraphMaterialInventory.Read(graph, cancellationToken);
            if (source.ConsumerSha256 != inventory.Consumer.Sha256 || source.OriginalFullSharedSha256 != inventory.Shared.Sha256)
                throw new InvalidDataException("Prepared graph source differs from its exact complete graph artifacts.");
            // The selected plan exposes predecessor hashes, not its private tag-identity predecessor capability.
            // Accept the authenticated source-only projection; do not infer altered Shader lineage from class membership.
            if (selected != null && (selected.OriginalConsumerSha256 != source.ConsumerSha256
                || selected.OriginalSharedSha256 != source.SharedSha256))
                throw new NotSupportedException("Prepared selected source requires the exact unchanged shared-dependency predecessor; tag/private derivatives need their explicit added or changed-object lineage.");
            var data = selected?.Data ?? source.Data;
            var originals = graph.Members.ToDictionary(member => member.MemberId, StringComparer.Ordinal);
            var sourceMembers = source.Data.Members.ToDictionary(member => member.Id, StringComparer.Ordinal);
            if (data.Members.Length != originals.Count || data.Members.Select(member => member.Id).Distinct(StringComparer.Ordinal).Count() != originals.Count)
                throw new InvalidDataException("Prepared graph plan member inventory differs from the complete graph.");
            foreach (var member in data.Members)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!originals.TryGetValue(member.Id, out var original) || original.OutputName != member.Name || original.Archive != member.Role
                    || !sourceMembers.TryGetValue(member.Id, out var predecessor) || predecessor.Serialized != member.Serialized
                    || !member.Dependencies.SequenceEqual(predecessor.Dependencies))
                    throw new InvalidDataException("Prepared graph plan changed a member binding, archive, schema kind or dependency ordinal.");
                if (!member.Serialized) continue;
                var objects = original.Objects.ToDictionary(value => value.PathId, value => value.ClassId);
                if (member.Objects.Any(pair => !objects.TryGetValue(pair.Key, out int cls) || cls != pair.Value))
                    throw new InvalidDataException("Prepared graph source contains an object without complete original graph lineage.");
                if (selected != null)
                {
                    var receipt = selected.Members.Single(value => value.MemberId == member.Id);
                    if (receipt.MemberName != member.Name || receipt.RetainedObjects.Count != member.Objects.Count
                        || receipt.RetainedObjects.Any(value => !member.Objects.TryGetValue(value.PathId, out int cls) || cls != value.ClassId))
                        throw new InvalidDataException("Prepared selected source object membership differs from its retained-object receipt.");
                    var payloads = original.Objects.ToDictionary(value => value.PathId, value => value.AfterSha256);
                    foreach (var value in receipt.RetainedObjects)
                    {
                        string before = payloads[value.PathId];
                        if (before == value.PayloadSha256) continue;
                        if (value.ClassId != 1 || receipt.RendererEdits == null || !receipt.RendererEdits.TryGetValue(value.PathId, out var edit)
                            || edit.Before != before || edit.After != value.PayloadSha256 || member.Objects.ContainsKey(edit.Renderer)
                            || !objects.TryGetValue(edit.Renderer, out int rendererClass) || rendererClass != 23)
                            throw new NotSupportedException("Prepared selected source has changed original payloads without an explicit role/identity lineage receipt.");
                    }
                }
            }
            var native = data.Members.Where(member => member.Serialized).ToDictionary(member => member.Id, StringComparer.Ordinal);
            bool Retains(PreparedSourceObjectIdentity identity) => native.TryGetValue(identity.MemberId, out var member)
                && member.Name == identity.MemberName && member.Objects.TryGetValue(identity.PathId, out int cls) && cls == identity.ClassId;
            var reports = inventory.Reports.ToArray();
            var nativeReports = reports.Where(report => Retains(inventory.Shader(report))).ToArray();
            var nativeSet = new HashSet<ShaderConversionReport>(nativeReports);
            if (reports.Any(report => inventory.MaterialOwners(report).Any(owner => Retains(owner.Material) && !nativeSet.Contains(report))))
                throw new InvalidDataException("A retained native Material lost its exact original Shader owner.");
            var owners = reports.ToDictionary(report => report, report => inventory.MaterialOwners(report));
            var nativeOwners = reports.ToDictionary(report => report, report => (IReadOnlyList<PreparedMaterialSourceOwner>)Array.AsReadOnly(
                inventory.MaterialOwners(report).Where(owner => Retains(owner.Material) && nativeSet.Contains(report)).ToArray()));
            var consumer = NativeSnapshot(data.ConsumerBytes, data.ConsumerSha256, inventory.Consumer);
            var shared = NativeSnapshot(data.SharedBytes, data.SharedSha256, inventory.Shared);
            return new PreparedBundleSource(null, graph, (object)selected ?? source, data,
                new[] { new PreparedBundleArchive(PreparedBundleArchiveKind.SharedOriginal, inventory.Shared, shared),
                    new PreparedBundleArchive(PreparedBundleArchiveKind.Consumer, inventory.Consumer, consumer) },
                reports, nativeReports, reports.ToDictionary(report => report, inventory.Shader), owners, nativeOwners,
                inventory.NativeUrpCameraProofs, inventory);
        }

        private static PreparedSourceArchiveSnapshot NativeSnapshot(byte[] bytes, string expectedHash, PreparedSourceArchiveSnapshot original)
        {
            if (expectedHash != original.Sha256) return PreparedSourceArchiveSnapshot.Capture(bytes, expectedHash);
            if (PreviewCameraCaptureArtifact.Hash(bytes) != original.Sha256)
                throw new InvalidDataException("Prepared native input bytes differ from their immutable original source.");
            return original;
        }

        internal static PreparedBundleArchiveKind ArchiveKind(OriginalArchiveRole role)
        {
            switch (role)
            {
                case OriginalArchiveRole.Consumer: return PreparedBundleArchiveKind.Consumer;
                case OriginalArchiveRole.SharedOriginal: return PreparedBundleArchiveKind.SharedOriginal;
                default: throw new InvalidDataException("Unknown prepared graph archive role.");
            }
        }
    }
}
