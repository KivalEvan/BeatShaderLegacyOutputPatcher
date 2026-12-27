using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    // The complete incoming Material inventory is inspected once per genuine graph, not once per requested Shader.
    // Cached evidence owns immutable archive snapshots. Caller-owned graph buffers are still checked on each public read.
    internal sealed class PreparedGraphMaterialInventory
    {
        private static readonly ConditionalWeakTable<OriginalUnadmittedShaderGraphResult, PreparedGraphMaterialInventory> cache
            = new ConditionalWeakTable<OriginalUnadmittedShaderGraphResult, PreparedGraphMaterialInventory>();
        private readonly OriginalUnadmittedShaderGraphResult graph;
        private readonly IReadOnlyDictionary<ShaderConversionReport, PreparedSourceObjectIdentity> shaders;
        private readonly IReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>> owners;
        private PreparedGraphMaterialInventory(OriginalUnadmittedShaderGraphResult graph, PreparedSourceArchiveSnapshot consumer,
            PreparedSourceArchiveSnapshot shared, ShaderConversionReport[] reports,
            IDictionary<ShaderConversionReport, PreparedSourceObjectIdentity> shaders,
            IDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>> owners,
            Dictionary<ShaderConversionReport, ServiceFreeStaticShaderProof> nativeUrpCameraProofs)
        {
            this.graph = graph; Consumer = consumer; Shared = shared; Reports = Array.AsReadOnly(reports);
            NativeUrpCameraProofs = nativeUrpCameraProofs;
            this.shaders = new ReadOnlyDictionary<ShaderConversionReport, PreparedSourceObjectIdentity>(
                new Dictionary<ShaderConversionReport, PreparedSourceObjectIdentity>(shaders));
            this.owners = new ReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>>(
                new Dictionary<ShaderConversionReport, IReadOnlyList<PreparedMaterialSourceOwner>>(owners));
        }
        internal PreparedSourceArchiveSnapshot Consumer { get; }
        internal PreparedSourceArchiveSnapshot Shared { get; }
        internal IReadOnlyList<ShaderConversionReport> Reports { get; }
        internal Dictionary<ShaderConversionReport, ServiceFreeStaticShaderProof> NativeUrpCameraProofs { get; }
        internal PreparedSourceObjectIdentity Shader(ShaderConversionReport report) => shaders.TryGetValue(report, out var shader)
            ? shader : throw new InvalidDataException("Native Material graph owners require the exact report identity.");
        internal IReadOnlyList<PreparedMaterialSourceOwner> MaterialOwners(ShaderConversionReport report)
        {
            Shader(report); return owners[report];
        }
        internal byte[] CopyShaderArchive(ShaderConversionReport report) => (Shader(report).Archive == PreparedBundleArchiveKind.Consumer
            ? Consumer : Shared).CopyBytes();

        internal static PreparedGraphMaterialInventory Read(OriginalUnadmittedShaderGraphResult graph,
            CancellationToken cancellationToken = default)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            cancellationToken.ThrowIfCancellationRequested();
            PreparedGraphMaterialInventory result;
            // Do not cache failed snapshots: restoring caller-owned bytes may make a later request valid.
            lock (cache)
            {
                if (!cache.TryGetValue(graph, out result))
                {
                    result = Create(graph, cancellationToken);
                    cache.Add(graph, result);
                    return result;
                }
            }
            result.RequireCurrentGraph();
            return result;
        }
        private void RequireCurrentGraph()
        {
            if (!graph.HasArtifacts || graph.ConsumerArtifactSha256 != Consumer.Sha256 || graph.SharedArtifactSha256 != Shared.Sha256
                || PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes) != Consumer.Sha256
                || PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes) != Shared.Sha256)
                throw new InvalidDataException("Native Material graph artifacts differ from their verified hashes.");
        }
        private static PreparedGraphMaterialInventory Create(OriginalUnadmittedShaderGraphResult graph, CancellationToken cancellationToken)
        {
            if (!graph.HasArtifacts || !graph.SelectedClosureComplete || graph.RuntimeAdmissionAllowed
                || graph.Members == null || graph.Shaders == null || graph.Pointers == null || graph.Externals == null)
                throw new InvalidDataException("Native Material owners require complete genuine unadmitted graph artifacts.");
            var consumer = PreparedSourceArchiveSnapshot.Capture(graph.ConsumerArtifactBytes, graph.ConsumerArtifactSha256);
            var shared = PreparedSourceArchiveSnapshot.Capture(graph.SharedArtifactBytes, graph.SharedArtifactSha256);
            var members = graph.Members.ToDictionary(member => member.MemberId, StringComparer.Ordinal);
            var records = graph.Shaders.Where(record => record.Report != null).ToArray();
            var reports = records.Select(record => record.Report).ToArray();
            var shaders = new Dictionary<ShaderConversionReport, PreparedSourceObjectIdentity>();
            var byShader = new Dictionary<(string member, long id), ShaderConversionReport>();
            foreach (var record in records)
            {
                if (!members.TryGetValue(record.MemberId, out var member) || member.OutputName != record.Report.SerializedFile
                    || record.MemberName != member.OutputName || record.PathId != record.Report.ShaderPathId
                    || shaders.ContainsKey(record.Report) || byShader.ContainsKey((record.MemberId, record.PathId)))
                    throw new InvalidDataException("Native Material graph Shader member differs from its exact unique report.");
                var identity = new PreparedSourceObjectIdentity(PreparedBundleSource.ArchiveKind(member.Archive),
                    member.MemberId, member.OutputName, record.PathId, (int)AssetClassID.Shader);
                shaders.Add(record.Report, identity); byShader.Add((record.MemberId, record.PathId), record.Report);
            }
            var pointers = graph.Pointers.Where(pointer => pointer.OwnerClassId == (int)AssetClassID.Material
                && pointer.Field == "/m_Shader" && pointer.TargetClassId == (int)AssetClassID.Shader
                && byShader.ContainsKey((pointer.TargetMemberId, pointer.PathId))).ToArray();
            var expected = new Dictionary<(string member, long id), OriginalGraphPointerOccurrence>();
            foreach (var group in pointers.GroupBy(pointer => (pointer.SourceMemberId, pointer.OwnerPathId)))
            {
                if (group.Count() != 1) throw new InvalidDataException("Native Material graph requires unique typed Material-to-Shader occurrences.");
                expected.Add(group.Key, group.Single());
            }
            var result = reports.ToDictionary(report => report, report => new List<PreparedMaterialSourceOwner>());
            var seenOwners = new HashSet<(string member, long id)>();
            var nativeUrpCameraProofs = new Dictionary<ShaderConversionReport, ServiceFreeStaticShaderProof>();
            var manager = new AssetsManager();
            try
            {
                var bundles = new Dictionary<OriginalArchiveRole, BundleFileInstance>();
                // Enumerate every stored Material, including unselected incoming owners. An omitted edge cannot prove authored absence.
                foreach (var member in graph.Members)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!bundles.TryGetValue(member.Archive, out var bundle))
                    {
                        PreparedBundleSource.ArchiveKind(member.Archive);
                        var bytes = (member.Archive == OriginalArchiveRole.Consumer ? consumer : shared).CopyBytes();
                        bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "complete-graph-material-owners-" + member.Archive, true);
                        bundles.Add(member.Archive, bundle);
                    }
                    int index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(value => bundle.file.GetFileName(value) == member.OutputName);
                    if ((bundle.file.BlockAndDirInfo.DirectoryInfos[index].Flags & 4) == 0) continue;
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    foreach (var record in records.Where(record => record.MemberId == member.MemberId))
                    {
                        var shaderInfo = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == record.PathId);
                        assets.file.Reader.Position = shaderInfo.GetAbsoluteByteOffset(assets.file);
                        var payload = assets.file.Reader.ReadBytes(checked((int)shaderInfo.ByteSize));
                        if (payload.LongLength != shaderInfo.ByteSize || PreviewCameraCaptureArtifact.Hash(payload) != record.OutputPayloadSha256)
                            throw new InvalidDataException("A graph Shader payload differs from its complete source report lineage.");
                        if (record.Report.NativeUrpCamera != null && !record.Report.NativeUrpCamera.RequiresPreTransparentDepth)
                            nativeUrpCameraProofs.Add(record.Report, ServiceFreeStaticShaderProof.FromNativePayload(record.Report,
                                record.OutputPayloadSha256, member.Archive == OriginalArchiveRole.Consumer ? consumer.Sha256 : shared.Sha256, false));
                    }
                    foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Material))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!assets.file.Metadata.TypeTreeEnabled)
                            throw new InvalidDataException("Native graph Material owners require their complete embedded storage schema.");
                        var material = manager.GetBaseField(assets, info); var reference = material["m_Shader"];
                        if (reference.IsDummy || reference["m_FileID"].IsDummy || reference["m_PathID"].IsDummy)
                            throw new InvalidDataException("A stored graph Material has no complete Shader pointer.");
                        int ordinal = reference["m_FileID"].AsInt; long shaderId = reference["m_PathID"].AsLong;
                        if (shaderId == 0) continue;
                        string targetMember = member.MemberId;
                        OriginalExternalBindingRecord binding = null;
                        if (ordinal != 0)
                        {
                            var bindings = graph.Externals.Where(value => value.SourceMemberId == member.MemberId
                                && value.ExternalIndex == ordinal).ToArray();
                            if (ordinal < 1 || ordinal > assets.file.Metadata.Externals.Count || bindings.Length != 1)
                                throw new InvalidDataException("Native graph Material Shader pointer lacks its exact typed external ordinal.");
                            binding = bindings[0]; targetMember = binding.TargetMemberId;
                        }
                        if (!byShader.TryGetValue((targetMember, shaderId), out var report)) continue;
                        if (binding != null && (binding.Targets == null || !binding.Targets.Any(value => value.PathId == shaderId
                            && value.ClassId == (int)AssetClassID.Shader)))
                            throw new InvalidDataException("Native graph Material Shader pointer lacks its exact typed external target.");
                        if (!expected.TryGetValue((member.MemberId, info.PathId), out var pointer) || pointer.FileId != ordinal
                            || pointer.TargetMemberId != targetMember || pointer.PathId != shaderId)
                            throw new InvalidDataException("A stored graph Material Shader edge differs from the complete typed receipt.");
                        if (!seenOwners.Add((member.MemberId, info.PathId)))
                            throw new InvalidDataException("A stored graph Material owner occurs more than once.");
                        result[report].Add(new PreparedMaterialSourceOwner(new PreparedSourceObjectIdentity(
                            PreparedBundleSource.ArchiveKind(member.Archive), member.MemberId, member.OutputName, info.PathId, (int)AssetClassID.Material),
                            shaders[report], report, ReadSavedPropertyNames(material)));
                    }
                }
            }
            finally { manager.UnloadAll(); }
            if (!seenOwners.SetEquals(expected.Keys) || result.Sum(pair => pair.Value.Count) != pointers.Length)
                throw new InvalidDataException("Native graph Material receipts and exact stored incoming owners disagree.");
            var frozen = result.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<PreparedMaterialSourceOwner>)Array.AsReadOnly(pair.Value.ToArray()));
            return new PreparedGraphMaterialInventory(graph, consumer, shared, reports, shaders, frozen, nativeUrpCameraProofs);
        }

        internal static IEnumerable<string> ReadSavedPropertyNames(AssetTypeValueField material)
        {
            var saved = material["m_SavedProperties"];
            foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }
                .Where(name => saved.Children.Any(child => child.FieldName == name)))
                foreach (var entry in saved[bank]["Array"].Children) yield return entry["first"].AsString;
        }
    }
    public sealed partial class PreviewMonoShaderContract
    {
        // The owning PreparedBundleSource already authenticated this immutable inventory at its cold boundary.
        internal static PreviewMaterialPassFamily ReadGraphNativeMaterialGlobalsFamily(PreparedGraphMaterialInventory inventory,
            ShaderConversionReport report)
        {
            var owners = PreviewNativeMaterialGraphOwners.Read(inventory, report, out var bytes);
            return ReadNativeMaterialGlobalsFamily(bytes, report, null, owners);
        }
    }
}
