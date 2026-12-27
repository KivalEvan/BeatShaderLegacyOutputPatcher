using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        private bool stockParticleColorExamined;

        /// <summary>Cold color projection decisions for exact standalone particle materials, including local holds.</summary>
        public IReadOnlyList<PreparedStableStockParticleMaterial> StockParticleColorMaterials { get; private set; }
            = System.Array.Empty<PreparedStableStockParticleMaterial>();

        /// <summary>Prepares a native ordinary color pass for an independent unshadowed particle with no camera-image inputs.</summary>
        /// <remarks>Preserves original objects, bundle names and captured shader program bytes. Runtime slot, trails and property
        /// ownership must be checked separately. Use the returned owner's complete catalog and native addresses.</remarks>
        public PreparedCurrentUrpForwardBundle WithStockParticleColorProjections(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stockParticleColorExamined || Source.Graph != null) return this;
            var candidates = OriginalConversion.Shaders.Where(report => report.RuntimeRequirements.Any(requirement =>
                requirement.Kind == "MonoProceduralParticlePassRouting") || StockTransparentParticlePreparation.HasLegacyPairedColorReport(report))
                .ToDictionary(report => (report.SerializedFile, report.ShaderPathId));
            if (candidates.Count == 0) return this;

            var decisions = new List<PreparedStableStockParticleMaterial>();
            var requests = new Dictionary<(ShaderConversionReport, string), List<PreparedStableStockParticleMaterial>>();
            var manager = new AssetsManager();
            var visited = new HashSet<(string Member, long Id, bool Trail)>();
            try
            {
                var bundle = archive.OpenBundle(manager, "standalone-stock-particle-color");
                for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!SerializedMemberValidation.IsSerializedFile(bundle.file, i)) continue;
                    string member = bundle.file.GetFileName(i);
                    var assets = manager.LoadAssetsFileFromBundle(bundle, i, false);
                    if (!assets.file.Metadata.TypeTreeEnabled || assets.file.Header.Endianness) continue;
                    foreach (var info in assets.file.GetAssetsOfType(AssetClassID.ParticleSystemRenderer))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var renderer = manager.GetBaseField(assets, info);
                        var slots = Items(renderer, "m_Materials");
                        const int billboard = 0; // Serialized ParticleSystemRenderMode.Billboard.
                        bool pair = slots.Count == 2 && Number(renderer, "m_RenderMode") == billboard
                            && slots.All(slot => Number(slot, "m_FileID") == 0 && Field(slot, "m_PathID").AsLong != 0);
                        for (int slot = 0; slot < (pair ? 2 : Math.Min(slots.Count, 1)); slot++)
                        {
                            if (Number(slots[slot], "m_FileID") != 0) continue;
                            long id = Field(slots[slot], "m_PathID").AsLong;
                            if (id == 0 || visited.Contains((member, id, slot == 1))) continue;
                            var materialInfo = assets.file.GetAssetInfo(id);
                            if (materialInfo == null || materialInfo.GetTypeId(assets.file) != (int)AssetClassID.Material) continue;
                            var material = manager.GetBaseField(assets, materialInfo);
                            var shader = Field(material, "m_Shader");
                            if (Number(shader, "m_FileID") != 0 || !candidates.TryGetValue((member, Field(shader, "m_PathID").AsLong), out var report)) continue;
                            bool legacyPair = StockTransparentParticlePreparation.HasLegacyPairedColorReport(report);
                            if (legacyPair && !pair || !legacyPair && slot != 0) continue;
                            visited.Add((member, id, slot == 1));
                            var decision = new PreparedStableStockParticleMaterial(member, id, report)
                            {
                                RequiresParticlePair = legacyPair,
                                OpaquePairTrail = legacyPair && slot == 1
                            };
                            decisions.Add(decision);
                            try
                            {
                                var keywords = ReadStockParticleColorFeatures(material, legacyPair, decision.OpaquePairTrail);
                                var key = string.Concat(keywords.OrderBy(name => name, StringComparer.Ordinal).Select(name => name.Length + ":" + name));
                                decision.KeywordStates = keywords.ToDictionary(name => name, _ => true, StringComparer.Ordinal);
                                if (!requests.TryGetValue((report, key), out var owners))
                                    requests.Add((report, key), owners = new List<PreparedStableStockParticleMaterial>());
                                owners.Add(decision);
                            }
                            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                            { decision.HoldReason = error.Message; }
                        }
                    }
                }
            }
            finally { manager.UnloadAll(true); }

            var batch = new OriginalPrivateShaderProjection.ArchiveBatch(archive);
            var addresses = NativeObjectAddresses.ToList();
            var pending = new List<ConvertedObjectAddressIdentity>();
            var addressed = new HashSet<(string, long)>(addresses.Select(item => (item.Identity.SerializedFile, item.Identity.PathId)));
            foreach (var cohort in requests.OrderBy(pair => pair.Key.Item1.SerializedFile, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Item1.ShaderPathId).ThenBy(pair => pair.Key.Item2, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var report = cohort.Key.Item1;
                bool requiresNormal = false;
                try
                {
                    var features = new HashSet<string>(cohort.Value[0].KeywordStates.Keys, StringComparer.Ordinal);
                    var projection = OriginalPrivateShaderProjection.Create(archive, report, (tree, _, bigEndian) =>
                    {
                        if (bigEndian) throw new NotSupportedException("Stock particle color is not qualified for big-endian data.");
                        return StockTransparentParticlePreparation.ProjectConvertedColor(tree, report, features, out requiresNormal);
                    }, batch: batch);
                    if (!batch.TryCommit()) throw new InvalidDataException("Private stock particle color exceeds the archive budget.");
                    AddAddress(report.SerializedFile, projection.PrivateId, ConvertedAddressObjectClass.Shader);
                    foreach (var owner in cohort.Value)
                    {
                        AddAddress(owner.MemberId, owner.PathId, ConvertedAddressObjectClass.Material);
                        owner.PrivateShaderPathId = projection.PrivateId;
                        owner.ShaderName = Text(projection.PrivateTree, "m_Name");
                        owner.RequiresNormal = requiresNormal;
                    }
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException
                    || error is UnsupportedShaderException)
                {
                    batch.Discard();
                    foreach (var owner in cohort.Value) owner.HoldReason = error.Message;
                }
            }
            var published = archive;
            if (batch.CommittedCount != 0)
            {
                try
                {
                    published = batch.Publish(cancellationToken).AddAddresses(pending, cancellationToken, out var entries);
                    addresses.AddRange(entries);
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                {
                    foreach (var owner in decisions.Where(owner => owner.HoldReason == null))
                    { owner.HoldReason = error.Message; owner.PrivateShaderPathId = 0; owner.ShaderName = null; }
                }
            }
            batch.Clear();
            var result = WithNativeArchive(published, addresses);
            result.stockParticleColorExamined = true;
            result.StockParticleColorMaterials = decisions.AsReadOnly();
            return result;

            void AddAddress(string member, long id, ConvertedAddressObjectClass kind)
            {
                if (addressed.Add((member, id))) pending.Add(new ConvertedObjectAddressIdentity(member, id, kind));
            }
        }

        private static HashSet<string> ReadStockParticleColorFeatures(AssetTypeValueField material, bool legacyPair, bool opaquePairTrail)
        {
            int queue = Field(material, "m_CustomRenderQueue").AsInt;
            var disabled = new HashSet<string>(Items(material, "disabledShaderPasses").Select(field => field.AsString), StringComparer.OrdinalIgnoreCase);
            var properties = Field(material, "m_SavedProperties");
            var floats = Items(properties,"m_Floats").ToDictionary(entry => Text(entry,"first"), entry => Field(entry,"second").AsFloat, StringComparer.Ordinal);
            bool Off(string name) => floats.TryGetValue(name, out float value) && value == 0;
            bool queueSupported = opaquePairTrail ? queue == -1 || queue >= 0 && queue <= 2500 : queue > 2500 && queue <= 5000;
            if (!queueSupported || legacyPair && (!floats.TryGetValue("_ZWrite", out var depthWrite) || depthWrite != (opaquePairTrail ? 1 : 0))
                || Field(material, "m_EnableInstancingVariants").AsBool
                || !disabled.Contains("ALWAYS") || disabled.Contains("FORWARDBASE") || !Off("_DistortionEnabled")
                || !Off("_SoftParticlesEnabled") || !Off("_CameraFadingEnabled"))
                throw new NotSupportedException("This material uses an active capture, fade, nonordinary queue, disabled color pass or object instancing.");
            foreach (var group in properties.Children)
                if (Items(properties, group.FieldName).Any(pair => Text(pair, "first") == "_GrabTexture" || Text(pair, "first") == "_GrabTexture_TexelSize"))
                    throw new NotSupportedException("The material supplies its own capture binding.");
            var stored = material["m_ValidKeywords"];
            var features = new HashSet<string>(stored.IsDummy ? Text(material, "m_ShaderKeywords").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                : Items(material,"m_ValidKeywords").Select(keyword => keyword.AsString), StringComparer.Ordinal);
            if (features.Any(StockTransparentParticlePreparation.IsEngineSelector) || features.Contains("SOFTPARTICLES_ON")
                || features.Contains("_DISTORTION_ON") || features.Contains("_FADING_ON"))
                throw new NotSupportedException("The material forces an active camera-dependent or instance selector.");
            return features;
        }
    }
}
