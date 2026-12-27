using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using PreviewScriptStripper = ShaderConversion.BundleScriptStripper;

namespace AssetBundlePreview
{
    // Explicit original resources are preview inputs, never bundled converter assets.
    internal sealed class PreviewDependencyGraphFactory : IDisposable
    {
        private const int OriginalDependencyConversionMaximumInputBytes = 256 * 1024 * 1024;
        private const int PinnedDependencyFileMaximumBytes = 128 * 1024 * 1024;
        private const int DependencyGraphConfigurationMaximumBytes = 64 * 1024;

        private readonly JObject configuration;
        private readonly string directory;
        private readonly Lazy<Dictionary<OriginalUnityFsResourceKind, OriginalUnityFsGraphResource>> resources;
        private readonly Lazy<byte[]> materialFallbackPack, premultipliedFallbackPack;
        private readonly Lazy<byte[]> vertexGraphicsCarrier;
        internal bool HasVertexGraphicsCarrier => vertexGraphicsCarrier != null;
        internal byte[] GetVertexGraphicsCarrier() => vertexGraphicsCarrier.Value;
        internal int VertexGraphicsCarrierPass { get; }
        internal bool HasMaterialFallback => materialFallbackPack != null;
        internal bool AllowTessellationPointTopologyApproximation { get; }
        internal bool AllowOriginalSpiLayerParityRepair { get; }
        internal bool AllowCurrentUrpForwardPreview { get; }
        internal bool AllowOriginalSpiTwoElementArrayBoundsRepair { get; }

        internal PreviewDependencyGraphFactory(string configurationPath)
        {
            directory = Path.GetDirectoryName(configurationPath);
            configuration = PreviewControlFile.Read(configurationPath, DependencyGraphConfigurationMaximumBytes);
            foreach (var property in configuration.Properties())
                if (property.Name != "workspaceDirectory" && property.Name != "trustedWorkspaceAnchor"
                    && property.Name != "default" && property.Name != "builtin" && property.Name != "meshSchemaCacheBytes"
                    && property.Name != "allowTessellationPointTopologyApproximation"
                    && property.Name != "allowOriginalSpiLayerParityRepair"
                    && property.Name != "allowOriginalSpiTwoElementArrayBoundsRepair"
                    && property.Name != "allowCurrentUrpForwardPreview"
                    && property.Name != "materialFallbackPack" && property.Name != "premultipliedFallbackPack"
                    && property.Name != "vertexGraphicsCarrier")
                    throw new InvalidDataException("Unknown dependency-resources.json property: " + property.Name);
            var cacheBudget = configuration["meshSchemaCacheBytes"];
            if (cacheBudget != null)
            {
                if (cacheBudget.Type != JTokenType.Integer || (long)cacheBudget < 0)
                    throw new InvalidDataException("meshSchemaCacheBytes must be a nonnegative integer byte budget; zero disables reuse.");
                if ((long)cacheBudget != 0) MeshSchemaCache = new BundleMeshSchemaUpdateCache((long)cacheBudget);
            }
            AllowTessellationPointTopologyApproximation = BooleanOption("allowTessellationPointTopologyApproximation");
            AllowOriginalSpiLayerParityRepair = BooleanOption("allowOriginalSpiLayerParityRepair");
            AllowCurrentUrpForwardPreview = BooleanOption("allowCurrentUrpForwardPreview");
            AllowOriginalSpiTwoElementArrayBoundsRepair = BooleanOption("allowOriginalSpiTwoElementArrayBoundsRepair");
            resources = new Lazy<Dictionary<OriginalUnityFsResourceKind, OriginalUnityFsGraphResource>>(ReadResources);
            materialFallbackPack = ReadPackOption("materialFallbackPack");
            premultipliedFallbackPack = ReadPackOption("premultipliedFallbackPack");
            if (configuration["vertexGraphicsCarrier"] is JToken carrier)
            {
                if (!(carrier is JObject item) || item.Properties().Any(property => property.Name != "path"
                    && property.Name != "sha256" && property.Name != "pass")
                    || item["pass"]?.Type != JTokenType.Integer || (long)item["pass"] < 0 || (long)item["pass"] > int.MaxValue)
                    throw new InvalidDataException("vertexGraphicsCarrier requires path, sha256 and a nonnegative pass ordinal.");
                VertexGraphicsCarrierPass = (int)item["pass"];
                vertexGraphicsCarrier = new Lazy<byte[]>(() => ReadPinned(item));
            }
            if (premultipliedFallbackPack != null && materialFallbackPack == null)
                throw new InvalidDataException("premultipliedFallbackPack requires materialFallbackPack.");
        }

        private Lazy<byte[]> ReadPackOption(string name)
        {
            var value = configuration[name];
            if (value == null) return null;
            if (!(value is JObject item) || item.Properties().Any(property => property.Name != "path" && property.Name != "sha256"))
                throw new InvalidDataException(name + " requires only path and sha256.");
            return new Lazy<byte[]>(() => ReadPinned(item));
        }

        internal PreparedUrpMaterialFallbackBundle PrepareMaterialFallback(PreparedCurrentUrpForwardBundle source, CancellationToken token)
            => HasMaterialFallback ? PreparedUrpMaterialFallbackBundle.Prepare(source, materialFallbackPack.Value,
                premultipliedFallbackPack?.Value, UrpMaterialFallbackPolicy.BaseColorWithoutBloom, token) : null;

        private bool BooleanOption(string name)
        {
            var value = configuration[name];
            if (value == null) return false;
            if (value.Type != JTokenType.Boolean) throw new InvalidDataException("Dependency option must be a JSON boolean: " + name);
            return value.Value<bool>();
        }

        internal BundleMeshSchemaUpdateCache MeshSchemaCache { get; }
        internal string WorkspaceDirectory => AbsolutePath(configuration, "workspaceDirectory");
        internal string TrustedWorkspaceAnchor => AbsolutePath(configuration, "trustedWorkspaceAnchor");
        public void Dispose() => MeshSchemaCache?.Dispose();

        internal PreviewScriptStripper.Result StripScripts(byte[] bytes, long maximumExpandedBytes, CancellationToken cancellation)
        {
            var targets = new Dictionary<string, ISet<long>>(StringComparer.OrdinalIgnoreCase);
            if (resources.Value.TryGetValue(OriginalUnityFsResourceKind.DefaultResources, out var defaults))
            {
                var removed = new HashSet<long>(defaults.RemovedScriptPathIds);
                targets.Add("Library/unity default resources", removed);
                targets.Add("Resources/unity default resources", removed);
            }
            if (resources.Value.TryGetValue(OriginalUnityFsResourceKind.BuiltinExtra, out var builtins))
                targets.Add("Resources/unity_builtin_extra", new HashSet<long>(builtins.RemovedScriptPathIds));
            return StripOwnedSnapshot(bytes, maximumExpandedBytes, cancellation, targets);
        }

        // Preview source arrays are private read-only owners, retained through preparation.
        // The backend still snapshots the complete external removal map before rewriting.
        internal static PreviewScriptStripper.Result StripOwnedSnapshot(byte[] bytes, long maximumExpandedBytes,
            CancellationToken cancellation, IReadOnlyDictionary<string, ISet<long>> externalRemovedIds = null)
        {
            var method = typeof(PreviewScriptStripper).GetMethod("StripSnapshot", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(byte[]), typeof(long), typeof(CancellationToken), typeof(IReadOnlyDictionary<string, ISet<long>>) }, null);
            if (method == null) throw new MissingMethodException(typeof(PreviewScriptStripper).FullName, "StripSnapshot");
            try { return (PreviewScriptStripper.Result)method.Invoke(null, new object[] { bytes, maximumExpandedBytes, cancellation, externalRemovedIds }); }
            catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }

        internal OriginalUnadmittedShaderGraphResult Convert(PreviewBundleSource source, CancellationToken cancellation)
            => ConvertCore(source, cancellation, null);

        internal OriginalUnadmittedShaderGraphResult ConvertWithContentChecksum(PreviewBundleSource source, uint expectedContentCrc32,
            CancellationToken cancellation)
            => ConvertCore(source, cancellation, expectedContentCrc32);

        private OriginalUnadmittedShaderGraphResult ConvertCore(PreviewBundleSource source, CancellationToken cancellation,
            uint? expectedContentCrc32)
        {
            var options = new OriginalDependencyConversionOptions
            {
                AllowTessellationPointTopologyApproximation = AllowTessellationPointTopologyApproximation,
                AllowOriginalSpiLayerParityRepair = AllowOriginalSpiLayerParityRepair,
                AllowOriginalSpiTwoElementArrayBoundsRepair = AllowOriginalSpiTwoElementArrayBoundsRepair,
                PreserveFontRecords = true,
                UseStockUrpFallbackApproximations = true,
                PreserveUnresolvedNamedFallbacks = true,
                PreserveUnresolvedParsedDependencies = true,
                MaximumInputBytes = OriginalDependencyConversionMaximumInputBytes
            };
            return OriginalRequiredShaderGraphConverter.ConvertUnityFs(source.BundleBytes,
                kind => resources.Value.TryGetValue(kind, out var resource) ? resource : null,
                options, expectedContentCrc32, cancellation);
        }

        private Dictionary<OriginalUnityFsResourceKind, OriginalUnityFsGraphResource> ReadResources()
        {
            var result = new Dictionary<OriginalUnityFsResourceKind, OriginalUnityFsGraphResource>();
            ReadResource("default", OriginalUnityFsResourceKind.DefaultResources);
            ReadResource("builtin", OriginalUnityFsResourceKind.BuiltinExtra);
            return result;

            void ReadResource(string key, OriginalUnityFsResourceKind kind)
            {
                if (!(configuration[key] is JObject item)) return;
                byte[] bytes = ReadPinned(item);
                if (item["version"]?.Type != JTokenType.String || item["platform"]?.Type != JTokenType.Integer
                    || item["sourceAssertion"]?.Type != JTokenType.String || !(item["trees"] is JArray trees) || trees.Count > 128)
                    throw new InvalidDataException("Original dependency resource requires version, platform, sourceAssertion and bounded trees: " + key);
                var records = trees.Cast<JObject>().Select(tree => new OriginalTypeTreeRecord((int)tree["index"], 21,
                    (string)item["version"], (uint)item["platform"], ReadPinned(tree),
                    new OriginalMemberProvenance("Explicit original native type record; author history is uncertified.", (string)tree["sha256"]))).ToArray();
                var request = new OriginalDependencyPreparationRequest(bytes,
                    new OriginalMemberProvenance((string)item["sourceAssertion"], (string)item["sha256"]), records);
                result.Add(kind, OriginalUnityFsGraphResource.Prepare(request, stripScripts: true));
            }
        }

        private byte[] ReadPinned(JObject item)
        {
            string path = AbsolutePath(item, "path"), expected = (string)item["sha256"];
            if (expected == null || expected.Length != 64 || !expected.All(Uri.IsHexDigit))
                throw new InvalidDataException("Original dependency input requires a SHA-256 pin: " + path);
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length > PinnedDependencyFileMaximumBytes) throw new InvalidDataException("Original dependency input exceeds 128 MiB: " + path);
                var bytes = new byte[checked((int)stream.Length)];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int count = stream.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new EndOfStreamException("Original dependency input changed during reading: " + path);
                    offset += count;
                }
                if (stream.ReadByte() != -1 || !string.Equals(Hash(bytes), expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Original dependency input differs from its SHA-256 pin: " + path);
                return bytes;
            }
        }

        private string AbsolutePath(JObject item, string field)
        {
            if (item[field]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)item[field]))
                throw new InvalidDataException("dependency-resources.json requires a nonempty '" + field + "' path.");
            string path = (string)item[field];
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(directory, path));
        }

        private static string Hash(byte[] bytes)
        {
            using (var algorithm = SHA256.Create()) return BitConverter.ToString(algorithm.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }
}
