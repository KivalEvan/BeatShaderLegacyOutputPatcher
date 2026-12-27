using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using static ShaderConversion.Unity.UrpMaterialFallbackMetadata;

namespace ShaderConversion.Unity
{
    /// <summary>Pure, explicit base-color recipes and separate state-only stock URP companions.</summary>
    /// <remarks>Every original conversion/report and prepared role is retained. This receipt supplies no renderer,
    /// original input fulfillment or native root admission. Callers must close the complete selected renderer/descriptor scope.</remarks>
    public sealed partial class PreparedUrpMaterialFallbackBundle
    {
        private readonly byte[] companionBytes;
        private PreparedUrpMaterialFallbackBundle(PreparedCurrentUrpForwardBundle source, UrpMaterialFallbackPolicy policy,
            List<PreparedUrpMaterialFallbackMaterial> materials, List<UrpMaterialFallbackFailure> failures,
            byte[] companion, List<PreparedUrpMaterialFallbackShader> shaders, IReadOnlyList<ConvertedObjectAddress> addresses, IReadOnlyDictionary<string, string> memberLineage = null, string premultipliedPackSha256 = null, string stockPackSha256 = null)
        {
            Source = source; Policy = policy; Materials = materials.AsReadOnly(); Failures = failures.AsReadOnly();
            PremultipliedPackSha256 = premultipliedPackSha256; StockPackSha256 = stockPackSha256;
            companionBytes = companion; CompanionSha256 = companion.Length == 0 ? null : Hash(companion);
            Shaders = shaders.AsReadOnly(); CompanionAddresses = addresses;
            CompanionMemberLineage = new ReadOnlyDictionary<string, string>(memberLineage == null ? new Dictionary<string, string>(StringComparer.Ordinal)
                : memberLineage.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        }
        /// <summary>Complete prepared source; standalone recipes add exact addresses, while graphs retain their ContentFile plan. No report or role is removed.</summary>
        public PreparedCurrentUrpForwardBundle Source { get; }
        /// <summary>Unfiltered standalone conversion, or null for a genuine graph whose reports remain in Source.GraphContentPlan.</summary>
        public BundleConversionResult OriginalConversion => Source.OriginalConversion;
        /// <summary>Explicit approximation selected by this preparation.</summary>
        public UrpMaterialFallbackPolicy Policy { get; }
        /// <summary>Eligible unchanged original Material recipes; selected-root closure remains separate.</summary>
        public IReadOnlyList<PreparedUrpMaterialFallbackMaterial> Materials { get; }
        /// <summary>Original Materials without an eligible recipe.</summary>
        public IReadOnlyList<UrpMaterialFallbackFailure> Failures { get; }
        /// <summary>One exact stock companion derivative per required state key.</summary>
        public IReadOnlyList<PreparedUrpMaterialFallbackShader> Shaders { get; }
        /// <summary>Optional extended stock pack with a base-image alpha-test program.</summary>
        public const string CutoutStockPackSha256 = "96fc08431df220e8d0a6bc8c1542633642f53142d879fabd5906f845e44ae194";
        /// <summary>Optional stock pack with cutout and multiplicative particle color programs.</summary>
        internal const string ParticleColorStockPackSha256 = "d3b97236888ba726ee1cf8f9549b3b1359a13703d42597cc4a76f46e86bbab29";
        internal static bool IncludesCutout(string hash) => hash == CutoutStockPackSha256 || hash == ParticleColorStockPackSha256;
        private static readonly string BaseStockPackSha256 =
            StockUrpNamedFallbackApproximation.ForKind(StockUrpNamedFallbackKind.SimpleLitOpaque).CompiledPackSha256;

        /// <summary>Whether a lowercase SHA-256 identifies a supported stock material pack, including extended packs.</summary>
        /// <remarks>For consumer preflight and cache identity. Preparation verifies the supplied bytes independently.
        /// Named shader dependencies and the optional premultiplied program have separate requirements.</remarks>
        public static bool IsSupportedStockPackSha256(string sha256)
            => sha256 == BaseStockPackSha256 || IncludesCutout(sha256);

        internal string StockPackSha256 { get; }
        /// <summary>Authenticated optional program pack, or null for the original stock-only policy.</summary>
        public string PremultipliedPackSha256 { get; }
        /// <summary>Exact added Shader addresses in CopyCompanionBytes; original stock objects remain preserved.</summary>
        public IReadOnlyList<ConvertedObjectAddress> CompanionAddresses { get; }
        /// <summary>SHA of the separate derivative to load, or null when disabled/no Material is eligible.</summary>
        public string CompanionSha256 { get; }
        /// <summary>Explicit original stock member to private native companion member mapping; object payload identities remain unchanged.</summary>
        public IReadOnlyDictionary<string, string> CompanionMemberLineage { get; }
        /// <summary>Returns independent bytes for the separate CompanionSha256 archive.</summary>
        public byte[] CopyCompanionBytes() => (byte[])companionBytes.Clone();
        /// <summary>Length of the retained companion archive, without making a byte-array copy.</summary>
        public int CompanionByteLength => companionBytes.Length;

        /// <summary>Prepares exact original Material recipes and a verified separate stock companion without native calls.</summary>
        /// <remarks>Disabled returns the unchanged source. Unsupported Material semantics remain typed failures;
        /// malformed metadata/payloads, changed identities, unsafe layouts and preservation failures throw.</remarks>
        public static PreparedUrpMaterialFallbackBundle Prepare(PreparedCurrentUrpForwardBundle source,
            byte[] stockPack, UrpMaterialFallbackPolicy policy, CancellationToken cancellationToken = default)
            => Prepare(source, stockPack, null, policy, cancellationToken);

        /// <summary>Optionally adds the exact authenticated premultiplied base-color program.</summary>
        /// <remarks>A null optional pack retains stock-only recipes. The added program is imported only when a premultiplied state is required;
        /// unchanged state sets retain their exact previous companion bytes. On a standalone partial conversion, only catalog-proved local
        /// ownership is accepted and only Materials with an exact converted Shader report get recipes. Held source Materials stay held.</remarks>
        public static PreparedUrpMaterialFallbackBundle Prepare(PreparedCurrentUrpForwardBundle source,
            byte[] stockPack, byte[] premultipliedPack, UrpMaterialFallbackPolicy policy, CancellationToken cancellationToken = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (policy != UrpMaterialFallbackPolicy.Disabled && policy != UrpMaterialFallbackPolicy.BaseColorWithNeutralWhite
                && policy != UrpMaterialFallbackPolicy.BaseColorWithoutBloom)
                throw new ArgumentOutOfRangeException(nameof(policy));
            cancellationToken.ThrowIfCancellationRequested();
            var recipes = new List<PreparedUrpMaterialFallbackMaterial>(); var failures = new List<UrpMaterialFallbackFailure>();
            if (policy == UrpMaterialFallbackPolicy.Disabled)
                return new PreparedUrpMaterialFallbackBundle(source, policy, recipes, failures, Array.Empty<byte>(),
                    new List<PreparedUrpMaterialFallbackShader>(), Array.Empty<ConvertedObjectAddress>());
            if (stockPack == null) throw new ArgumentNullException(nameof(stockPack));
            var pack = (byte[])stockPack.Clone();
            string stockHash = Hash(pack);
            if (!IsSupportedStockPackSha256(stockHash))
                throw new InvalidDataException("Fallback companion is not the exact verified stock URP pack.");
            var optionalPack = premultipliedPack == null ? null : (byte[])premultipliedPack.Clone();
            string optionalHash = optionalPack == null ? null : Hash(optionalPack);
            if (optionalHash != null && optionalHash != PreparedUrpMaterialFallbackBundle.PremultipliedProgramPackSha256)
                throw new InvalidDataException("Fallback premultiplied program is not the exact authenticated pack.");
            if (source.GraphContentPlan != null)
                return PrepareGraph(source, pack, stockHash, optionalPack, optionalHash, policy, cancellationToken);
            var conversion = source.OriginalConversion;
            if (!conversion.Success && !(conversion.IsPartial && source.ShaderCatalog.HasLocalMaterialHoldProof))
                throw new ArgumentException("Fallback requires a complete conversion or a verified partial catalog with local Material holds.", nameof(source));
            var bytes = source.PreparationSnapshot;
            var reports = source.OriginalConversion.Shaders.ToDictionary(report => (report.SerializedFile, report.ShaderPathId));
            var members = bytes.Read(512 * 1024 * 1024, 4096);
            var images = new FallbackBaseImageProof();
            var manager = new AssetsManager();
            try
            {
                foreach (var member in members.Where(value => (value.Flags & 4) != 0))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var assets = manager.LoadAssetsFile(new MemoryStream(member.Bytes, false), member.Name, false);
                    var infos = assets.file.AssetInfos.ToDictionary(info => info.PathId);
                    var shaders = new Dictionary<long, AssetTypeValueField>();
                    foreach (var materialInfo in assets.file.GetAssetsOfType(AssetClassID.Material).OrderBy(info => info.PathId))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var material = manager.GetBaseField(assets, materialInfo);
                        Roundtrip(assets, materialInfo, material);
                        try
                        {
                            var pointer = Field(material, "m_Shader");
                            Require(Integer(pointer, "m_FileID") == 0, "Fallback Material has no local original Shader/report owner.");
                            long shaderId = Field(pointer, "m_PathID").AsLong;
                            Require(shaderId != 0, "Fallback original Material has no source Shader.");
                            if (!infos.TryGetValue(shaderId, out var shaderInfo) || shaderInfo.GetTypeId(assets.file) != 48)
                                throw new InvalidDataException("Fallback original Material Shader pointer does not resolve to class48.");
                            Require(reports.TryGetValue((member.Name, shaderId), out var report), "Fallback Material has no exact original conversion report.");
                            if (!shaders.TryGetValue(shaderId, out var shader))
                            {
                                shader = manager.GetBaseField(assets, shaderInfo); Roundtrip(assets, shaderInfo, shader);
                                if (!ShaderSerializationSchema.TryRead(shader, out _)) throw new InvalidDataException("Fallback original Shader schema cannot be authenticated.");
                                shaders.Add(shaderId, shader);
                            }
                            var recipe = ReadMaterial(member.Name, materialInfo.PathId, report, Hash(ObjectBytes(assets, materialInfo)),
                                Hash(ObjectBytes(assets, shaderInfo)), material, shader,
                                id => infos.TryGetValue(id, out var info) ? info.GetTypeId(assets.file) : 0, optionalPack != null, policy,
                                stockHash: stockHash, images: images);
                            // Do not invent visible coverage for blended effects whose original shader produced it.
                            if (conversion.IsPartial && recipe.State.Surface != UrpMaterialFallbackSurface.Opaque
                                && recipe.SourceColorPropertyType != UnityEngine.Rendering.ShaderPropertyType.Color
                                && recipe.Texture == UrpMaterialFallbackTexture.NeutralWhite)
                                throw new NotSupportedException("Partial fallback cannot replace a blended effect without a typed source Color or a base texture.");
                            recipes.Add(recipe);
                        }
                        catch (NotSupportedException failure) { failures.Add(new UrpMaterialFallbackFailure(member.Name, materialInfo.PathId, failure.Message)); }
                    }
                }
            }
            finally { manager.UnloadAll(); }
            cancellationToken.ThrowIfCancellationRequested();
            if (recipes.Count == 0)
                return new PreparedUrpMaterialFallbackBundle(source, policy, recipes, failures, Array.Empty<byte>(),
                    new List<PreparedUrpMaterialFallbackShader>(), Array.Empty<ConvertedObjectAddress>(), premultipliedPackSha256: optionalHash);
            var requested = source.NativeObjectAddresses.Select(address => address.Identity).ToDictionary(identity => (identity.SerializedFile, identity.PathId));
            foreach (var recipe in recipes)
            {
                Add(recipe.SerializedFile, recipe.MaterialPathId, ConvertedAddressObjectClass.Material);
                Add(recipe.SerializedFile, recipe.Report.ShaderPathId, ConvertedAddressObjectClass.Shader);
            }
            var native = bytes.AddAddresses(requested.Values.ToArray(), cancellationToken, out var entries);
            var extended = source.WithNativeArchive(native, entries);
            return Complete(extended, pack, stockHash, optionalPack, optionalHash, policy, recipes, failures, cancellationToken);

            void Add(string member, long id, ConvertedAddressObjectClass kind)
            {
                if (requested.TryGetValue((member, id), out var existing))
                { if (existing.ObjectClass != kind) throw new InvalidDataException("Fallback object address class conflicts with an existing role."); return; }
                requested.Add((member, id), new ConvertedObjectAddressIdentity(member, id, kind));
            }
        }
        private static PreparedUrpMaterialFallbackBundle Complete(PreparedCurrentUrpForwardBundle source, byte[] pack, string stockHash, byte[] optionalPack, string optionalHash,
            UrpMaterialFallbackPolicy policy, List<PreparedUrpMaterialFallbackMaterial> recipes, List<UrpMaterialFallbackFailure> failures,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (recipes.Count == 0)
                return new PreparedUrpMaterialFallbackBundle(source, policy, recipes, failures, Array.Empty<byte>(),
                    new List<PreparedUrpMaterialFallbackShader>(), Array.Empty<ConvertedObjectAddress>(), premultipliedPackSha256: optionalHash);
            BuildCompanion(pack, optionalPack, recipes.Select(recipe => recipe.State).Distinct().OrderBy(state => state.Key, StringComparer.Ordinal).ToArray(),
                cancellationToken, out var companion, out var companionShaders, out var companionAddresses, out var companionLineage);
            return new PreparedUrpMaterialFallbackBundle(source, policy, recipes, failures, companion, companionShaders, companionAddresses, companionLineage, optionalHash, stockHash);
        }
        private static byte[] ObjectBytes(AssetsFileInstance assets, AssetFileInfo info)
        {
            assets.file.Reader.Position = info.GetAbsoluteByteOffset(assets.file);
            var bytes = assets.file.Reader.ReadBytes(checked((int)info.ByteSize));
            if (bytes.LongLength != info.ByteSize) throw new InvalidDataException("Fallback object payload is truncated.");
            return bytes;
        }
        private static void Roundtrip(AssetsFileInstance assets, AssetFileInfo info, AssetTypeValueField tree)
        {
            if (!tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(ObjectBytes(assets, info)))
                throw new InvalidDataException("Fallback metadata tree does not roundtrip its exact object payload.");
        }
        internal static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }
}
