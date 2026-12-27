using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>A stored particle body Material and its separately published stock transparent Shader.</summary>
    /// <remarks>This is an offline selection receipt, not permission to render. The runtime must qualify the actual renderer.</remarks>
    public sealed class PreparedStableStockParticleMaterial
    {
        internal PreparedStableStockParticleMaterial(PreparedNativeAuthoredCameraMaterial owner)
        { MemberId = owner.MaterialMemberId; PathId = owner.MaterialPathId; Report = owner.Report; }
        internal PreparedStableStockParticleMaterial(string member, long pathId, ShaderConversionReport report)
        { MemberId = member; ShaderMemberId = member; PathId = pathId; Report = report; ConvertedColor = true; }

        /// <summary>Graph member that owns the original particle Material.</summary>
        public string MemberId { get; }
        /// <summary>PathID of the original Material within its graph member.</summary>
        public long PathId { get; }
        /// <summary>Report for the exact Shader selected by the stored Material.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Graph member that owns the private Shader when one is prepared.</summary>
        public string ShaderMemberId { get; internal set; }
        /// <summary>PathID of the prepared private Shader, or zero while no projection is available.</summary>
        public long PrivateShaderPathId { get; internal set; }
        /// <summary>Name assigned to the private Shader when preparation succeeds.</summary>
        public string ShaderName { get; internal set; }
        /// <summary>Local reason this Material could not be prepared, or null when no hold was recorded.</summary>
        public string HoldReason { get; internal set; }
        internal IReadOnlyDictionary<string, bool> KeywordStates { get; set; }
        internal bool ConvertedColor { get; }
        internal bool RequiresNormal { get; set; }
        internal bool RequiresParticlePair { get; set; }
        internal bool OpaquePairTrail { get; set; }
    }

    internal sealed class PreparedStableStockParticles
    {
        private readonly List<(PreparedStableStockParticleMaterial Material, OriginalSpiStaticCameraArtifact Artifact, string Key)> requests
            = new List<(PreparedStableStockParticleMaterial, OriginalSpiStaticCameraArtifact, string)>();
        internal readonly List<PreparedStableStockParticleMaterial> Materials = new List<PreparedStableStockParticleMaterial>();

        internal PreparedStableStockParticles(PreparedCurrentUrpForwardBundle prepared, OriginalContentAssetCatalog catalog,
            IEnumerable<string> heldAddresses, CancellationToken token)
        {
            var graph = prepared.GraphContentPlan ?? throw new ArgumentException("Stable stock particles require a prepared dependency graph.", nameof(prepared));
            if (catalog == null || !catalog.Owns(graph.Data))
                throw new ArgumentException("Pass the Material catalog of the exact prepared graph.", nameof(catalog));
            var holds = new HashSet<string>(heldAddresses ?? throw new ArgumentNullException(nameof(heldAddresses)), StringComparer.Ordinal);
            var heldMaterials = new HashSet<(string, long)>(catalog.Entries.Where(entry => entry.Kind == OriginalContentAssetKind.Material
                && entry.Status == OriginalContentAssetStatus.Resolved && holds.Contains(entry.Address)).Select(entry => (entry.MemberId, entry.PathId)));
            var owners = prepared.NativeAuthoredCameraMaterials.Where(owner => owner.CameraArtifact is OriginalSpiStaticCameraArtifact
                && owner.SourceOwner != null).OrderBy(owner => owner.MaterialMemberId, StringComparer.Ordinal)
                .ThenBy(owner => owner.MaterialPathId).ToArray();
            if (owners.Length == 0) return;

            var bodies = new HashSet<(string, long)>();
            foreach (var pointer in prepared.Source.Graph.Pointers)
                if (pointer.OwnerClassId == (int)AssetClassID.ParticleSystemRenderer && pointer.TargetClassId == (int)AssetClassID.Material
                    && pointer.Field == "/m_Materials/Array/0") bodies.Add((pointer.TargetMemberId, pointer.PathId));

            var manager = new AssetsManager();
            var files = new Dictionary<string, AssetsFileInstance>(StringComparer.Ordinal);
            var archives = new Dictionary<PreparedBundleArchiveKind, BundleFileInstance>();
            try
            {
                foreach (var owner in owners)
                {
                    token.ThrowIfCancellationRequested();
                    var key = (owner.MaterialMemberId, owner.MaterialPathId);
                    if (!bodies.Contains(key)) continue;
                    var receipt = new PreparedStableStockParticleMaterial(owner);
                    Materials.Add(receipt);
                    try
                    {
                        if (heldMaterials.Contains(key))
                            throw new NotSupportedException("The consuming map changes selectors or uses this Material outside the particle pass.");
                        var tree = ReadMaterial(owner.SourceOwner.Material);
                        int queue = Field(tree, "m_CustomRenderQueue").AsInt;
                        if (Field(tree, "m_EnableInstancingVariants").AsBool || queue != -1 && (queue <= 2500 || queue > 5000))
                            throw new NotSupportedException("The stored Material enables object instancing or leaves the transparent queue.");
                        var stored = tree["m_ValidKeywords"];
                        var keywords = stored.IsDummy
                            ? Field(tree, "m_ShaderKeywords").AsString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                            : Items(tree, "m_ValidKeywords").Select(keyword => keyword.AsString).ToArray();
                        if (keywords.Any(StockTransparentParticlePreparation.IsEngineSelector))
                            throw new NotSupportedException("A stored Material forces an engine-owned particle selector.");
                        var enabled = new HashSet<string>(keywords, StringComparer.Ordinal);
                        var states = owner.Family.FeatureKeywords.OrderBy(name => name, StringComparer.Ordinal)
                            .ToDictionary(name => name, enabled.Contains, StringComparer.Ordinal);
                        receipt.KeywordStates = states;
                        var selected = string.Concat(states.Where(state => state.Value).Select(state => state.Key.Length + ":" + state.Key));
                        requests.Add((receipt, (OriginalSpiStaticCameraArtifact)owner.CameraArtifact, selected));
                    }
                    catch (Exception failure) when (failure is InvalidDataException || failure is NotSupportedException)
                    { receipt.HoldReason = failure.Message; }
                }
            }
            finally { manager.UnloadAll(); }

            AssetTypeValueField ReadMaterial(PreparedSourceObjectIdentity identity)
            {
                if (!files.TryGetValue(identity.MemberId, out var file))
                {
                    if (!archives.TryGetValue(identity.Archive, out var archive))
                    {
                        PreparationArchive bytes = identity.Archive == PreparedBundleArchiveKind.Consumer
                            ? graph.Data.ConsumerBytes : graph.Data.SharedBytes;
                        archives.Add(identity.Archive, archive = bytes.OpenBundle(manager, "stable-stock-particles-" + identity.Archive));
                    }
                    int index = Enumerable.Range(0, archive.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(i => archive.file.GetFileName(i) == identity.MemberName);
                    files.Add(identity.MemberId, file = manager.LoadAssetsFileFromBundle(archive, index, false));
                }
                var info = file.file.GetAssetInfo(identity.PathId);
                if (info == null || info.GetTypeId(file.file) != (int)AssetClassID.Material || !file.file.Metadata.TypeTreeEnabled)
                    throw new InvalidDataException("Stable stock preparation requires the exact stored Material tree.");
                return manager.GetBaseField(file, info);
            }
        }

        internal PreviewCameraCaptureArtifact Append(OriginalPreparedGraphContentPlan source, PreviewCameraCaptureArtifact input,
            PreparedBundleArchiveKind role, HashSet<string> omittedNames, CancellationToken token)
        {
            var byShader = requests.Where(request => source.Source.Shader(request.Material.Report).Archive == role)
                .GroupBy(request => (request.Material.Report, request.Key)).ToArray();
            if (byShader.Length == 0) return input;
            var batch = new OriginalPrivateShaderProjection.ArchiveBatch(input.Archive);
            foreach (var cohort in byShader)
            {
                token.ThrowIfCancellationRequested();
                var first = cohort.First();
                try
                {
                    var report = first.Material.Report;
                    var shader = OriginalPrivateShaderProjection.Create(input.Archive, report, (tree, _, bigEndian) =>
                    {
                        if (bigEndian || PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)) != first.Artifact.Proof.SourceShaderSha256)
                            throw new NotSupportedException("The loaded Shader predecessor differs from the exact stock particle proof.");
                        var derivative = StockTransparentParticlePreparation.Prepare(first.Artifact, first.Material.KeywordStates, token).Tree;
                        if (omittedNames.Count != 0)
                        {
                            var observed = new HashSet<string>(StringComparer.Ordinal);
                            if (!PreviewOriginalCaptureScope.TryObserveNames(derivative, omittedNames, observed) || observed.Count != 0)
                                throw new NotSupportedException("The stock particle may read an omitted capture.");
                        }
                        var name = "Hidden/ShaderConversion/StableStockParticle/" + PreviewCameraCaptureArtifact.Hash(derivative.WriteToByteArray(false));
                        Field(derivative, "m_Name").AsString = name;
                        Field(Field(derivative, "m_ParsedForm"), "m_Name").AsString = name;
                        return derivative;
                    }, batch: batch);
                    if (!batch.TryCommit()) throw new InvalidDataException("Stock particle shader exceeds the expanded archive budget.");
                    foreach (var entry in cohort)
                    {
                        entry.Material.ShaderMemberId = source.Source.Shader(report).MemberId;
                        entry.Material.PrivateShaderPathId = shader.PrivateId;
                        entry.Material.ShaderName = Field(shader.PrivateTree, "m_Name").AsString;
                    }
                }
                catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException || failure is InvalidOperationException)
                {
                    batch.Discard();
                    foreach (var entry in cohort) entry.Material.HoldReason = failure.Message;
                }
            }
            return batch.CommittedCount == 0 ? input : input.WithVerifiedShaderAdditions(batch.Publish(token));
        }
    }
}
