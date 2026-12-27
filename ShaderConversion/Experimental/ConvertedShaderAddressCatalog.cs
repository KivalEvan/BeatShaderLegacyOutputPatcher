using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Experimental.BundleIdentity
{
    /// <summary>An exact converted Shader/report association exposed through a private AssetBundle address.</summary>
    public sealed class ConvertedShaderAddress
    {
        internal ConvertedShaderAddress(ShaderConversionReport report, string address, int fileId, int preloadIndex)
        { Report = report; AssetAddress = address; FileId = fileId; PreloadIndex = preloadIndex; }
        /// <summary>The same report instance belonging to Conversion.Shaders; its name does not establish identity.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Exact private address to pass to AssetBundle.LoadAssetAsync&lt;Shader&gt; on this catalog's Conversion.BundleBytes.</summary>
        public string AssetAddress { get; }
        /// <summary>Serialized member containing the unchanged Shader object.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Unchanged Shader object path ID.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>Existing external ordinal from the AssetBundle metadata owner, or zero for a local Shader.</summary>
        public int FileId { get; }
        /// <summary>Index of the appended, exact Shader pointer in that owner's preload table.</summary>
        public int PreloadIndex { get; }
    }

    /// <summary>Explicit metadata-only projection for native Shader identity, including shaders referenced only by scripts or trails.</summary>
    /// <remarks>Does not change default conversion, reconstruct programs, fulfill runtime requirements, or prove native loading/rendering.
    /// Load these exact derivative bytes and resolve every emitted address as Shader before constructing the runtime identity map.
    /// Caller-owned input bytes must not change while Create snapshots them. Returned bytes belong to the caller.</remarks>
    public sealed class ConvertedShaderAddressCatalog
    {
        private const long DirectoryAllowanceBytes = 32L * 1024 * 1024;
        private const string AddressPrefix = "__shaderconversion/catalog/";
        private const string ObjectAddressPrefix = "__shaderconversion/objects/";
        private const int CatalogPointerBytes = 12;
        private const int CopyBufferBytes = 65536;

        private ConvertedShaderAddressCatalog(BundleConversionResult conversion, string inputHash, List<ConvertedShaderAddress> entries,
            IReadOnlyList<ConvertedObjectAddress> heldMaterials = null)
        {
            Conversion = conversion; InputOutputSha256 = inputHash; Entries = entries.AsReadOnly();
            HeldMaterials = heldMaterials ?? System.Array.Empty<ConvertedObjectAddress>();
            HasLocalMaterialHoldProof = heldMaterials != null;
        }

        /// <summary>The derivative conversion to load: original source hash/reports, derivative bytes/output hash and corrected preservation count.</summary>
        public BundleConversionResult Conversion { get; }
        /// <summary>SHA-256 of the snapshotted successful converted input, verified against its original OutputSha256.</summary>
        /// <remarks>Null when the catalog was prepared inside the final standalone publication without a packed predecessor.</remarks>
        public string InputOutputSha256 { get; }
        /// <summary>One exact private address per report, in report order.</summary>
        public IReadOnlyList<ConvertedShaderAddress> Entries { get; }
        /// <summary>Exact local Material addresses referencing retained unconverted Shaders when explicitly requested.</summary>
        /// <remarks>Does not identify renderer or descriptor owners, hide materials, or establish native admission.</remarks>
        public IReadOnlyList<ConvertedObjectAddress> HeldMaterials { get; }
        // An empty verified hold list is different from a catalog that never checked Material ownership.
        internal bool HasLocalMaterialHoldProof { get; }

        /// <summary>Appends Shader address/preload entries to one authentic AssetBundle metadata object and independently verifies preservation.</summary>
        /// <param name="conversion">Successful complete conversion. Partial/rejected output and bytes changed since conversion reject.</param>
        /// <param name="maximumExpandedBytes">Maximum sum of expanded member bytes, before and after projection; default 512 MiB.</param>
        /// <param name="cancellationToken">Checked between members, objects, additions, writing and verification. Individual hashes/codecs are not interruptible.</param>
        /// <returns>New caller-owned derivative bytes and exact report/address associations. Original container/preload entries remain in their original order.</returns>
        /// <exception cref="ArgumentException">The conversion is not complete or its output identity changed.</exception>
        /// <exception cref="NotSupportedException">Embedded schemas or an unambiguous existing member/external association are unavailable.</exception>
        /// <exception cref="InvalidDataException">The bundle, association or independent preservation verification is invalid.</exception>
        /// <exception cref="OperationCanceledException">Cancellation requested; no derivative is returned.</exception>
        public static ConvertedShaderAddressCatalog Create(BundleConversionResult conversion,
            long maximumExpandedBytes = 512L * 1024 * 1024, CancellationToken cancellationToken = default)
            => CreateCore(conversion, false, maximumExpandedBytes, cancellationToken);

        /// <summary>Addresses only the converted Shaders in an explicitly accepted partial conversion.</summary>
        /// <remarks>Held Shaders stay unchanged and receive no addresses or conversion reports. The returned archive
        /// is still partial. The runtime must bind only the reported subset and never infer coverage of other slots.</remarks>
        public static ConvertedShaderAddressCatalog CreateForConvertedSubset(BundleConversionResult conversion,
            long maximumExpandedBytes = 512L * 1024 * 1024, CancellationToken cancellationToken = default)
            => CreateCore(conversion, true, maximumExpandedBytes, cancellationToken);

        /// <summary>Addresses the converted subset and Materials with exact local pointers to retained unconverted Shaders.</summary>
        /// <remarks>The result remains partial. Nonlocal Material-to-Shader ownership is not inferred. Load both types of
        /// address from these exact bytes, and decide visibility using the actual native renderer or descriptor owner.</remarks>
        /// <exception cref="NotSupportedException">A non-null Shader pointer is neither local nor a recognized Unity built-in reference, or the Material layout is unavailable.</exception>
        public static ConvertedShaderAddressCatalog CreateForConvertedSubsetWithLocalMaterialHolds(BundleConversionResult conversion,
            long maximumExpandedBytes = 512L * 1024 * 1024, CancellationToken cancellationToken = default)
            => CreateCore(conversion, true, maximumExpandedBytes, cancellationToken, includeLocalMaterialHolds: true);

        private static ConvertedShaderAddressCatalog CreateCore(BundleConversionResult conversion, bool requirePartial,
            long maximumExpandedBytes, CancellationToken cancellationToken, bool includeLocalMaterialHolds = false)
        {
            if (conversion == null) throw new ArgumentNullException(nameof(conversion));
            if (requirePartial ? !conversion.IsPartial || conversion.Shaders.Count == 0 : !conversion.Success)
                throw new ArgumentException(requirePartial ? "Subset addresses require a verified partial archive with converted Shaders."
                    : "Shader addresses require a successful complete conversion.", nameof(conversion));
            if (maximumExpandedBytes <= 0 || maximumExpandedBytes > int.MaxValue - DirectoryAllowanceBytes - 4096)
                throw new ArgumentOutOfRangeException(nameof(maximumExpandedBytes));
            cancellationToken.ThrowIfCancellationRequested();
            if (conversion.BundleBytes.LongLength > maximumExpandedBytes + DirectoryAllowanceBytes + 4096)
                throw new NotSupportedException("Converted input exceeds the catalog byte budget.");
            var snapshot = (byte[])conversion.BundleBytes.Clone();
            string inputHash = Hash(snapshot);
            if (!string.Equals(inputHash, conversion.OutputSha256, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Converted bytes no longer match OutputSha256.", nameof(conversion));
            var requests = ShaderRequests(conversion, inputHash, out var reports);
            var heldShaders = includeLocalMaterialHolds ? HeldShaderIdentities(conversion, reports, cancellationToken) : null;
            var projection = Project(snapshot, requests, maximumExpandedBytes, cancellationToken,
                heldShaders: heldShaders, heldAddressHash: inputHash);
            int preserved = Math.Min(conversion.PreservedNonShaderObjects, projection.NonShaderObjects - (reports.Length == 0 ? 0 : 1));
            Require(preserved >= 0, "Invalid source preservation count.");
            cancellationToken.ThrowIfCancellationRequested();
            var derivative = new BundleConversionResult(projection.Bytes, conversion.SourceSha256, projection.OutputSha256,
                System.Array.AsReadOnly(reports), conversion.Diagnostics, preserved, conversion.PreservedUnconvertedShaders,
                conversion.AnimatorTransformProof);
            var entries = reports.Select((report, index) => new ConvertedShaderAddress(report, projection.Entries[index].AssetAddress,
                projection.Entries[index].FileId, projection.Entries[index].PreloadIndex)).ToList();
            var heldMaterials = includeLocalMaterialHolds
                ? projection.Entries.GetRange(reports.Length, projection.Entries.Count - reports.Length).AsReadOnly() : null;
            return new ConvertedShaderAddressCatalog(derivative, inputHash, entries, heldMaterials);
        }

        private static Dictionary<string, Dictionary<long, BundleDiagnostic>> HeldShaderIdentities(BundleConversionResult conversion,
            ShaderConversionReport[] reports, CancellationToken token)
        {
            var held = new Dictionary<string, Dictionary<long, BundleDiagnostic>>(StringComparer.Ordinal);
            foreach (var diagnostic in conversion.Diagnostics)
            {
                token.ThrowIfCancellationRequested();
                Require((diagnostic.Code == "UnsupportedShader" || diagnostic.Code == "ConsumerShaderHeld")
                    && !string.IsNullOrEmpty(diagnostic.SerializedFile) && diagnostic.ShaderPathId.GetValueOrDefault() != 0,
                    "A held Shader has no exact verified identity.");
                if (!held.TryGetValue(diagnostic.SerializedFile, out var paths))
                    held.Add(diagnostic.SerializedFile, paths = new Dictionary<long, BundleDiagnostic>());
                Require(!paths.ContainsKey(diagnostic.ShaderPathId.Value), "Duplicate held Shader identity.");
                paths.Add(diagnostic.ShaderPathId.Value, diagnostic);
            }
            Require(held.Sum(pair => pair.Value.Count) == conversion.PreservedUnconvertedShaders
                && reports.All(report => !held.TryGetValue(report.SerializedFile, out var paths) || !paths.ContainsKey(report.ShaderPathId)),
                "Held Shader identities do not match the verified conversion scope.");
            return held;
        }

        internal static ConvertedShaderAddressCatalog CreateExpandedShaders(BundleConversionResult conversion,
            string namespaceHash, long limit, CancellationToken token, Func<AssetsManager, BundleFileInstance> open,
            Action<int, byte[]> replace, Func<AssetsManager, BundleFileInstance> openOutput)
        {
            var requests = ShaderRequests(conversion, namespaceHash, out var reports);
            var projection = Project(null, requests, limit, token, openExpanded: open,
                replaceExpanded: replace, reopenExpanded: openOutput);
            var entries = reports.Select((report, index) => new ConvertedShaderAddress(report, projection.Entries[index].AssetAddress,
                projection.Entries[index].FileId, projection.Entries[index].PreloadIndex)).ToList();
            return new ConvertedShaderAddressCatalog(conversion, null, entries);
        }

        private static AddressRequest[] ShaderRequests(BundleConversionResult conversion, string inputHash,
            out ShaderConversionReport[] reports)
        {
            reports = conversion.Shaders.ToArray();
            var identities = new HashSet<string>(StringComparer.Ordinal);
            foreach (var report in reports)
            {
                if (report == null || string.IsNullOrEmpty(report.SerializedFile) || report.ShaderPathId == 0)
                    throw new ArgumentException("Every converted report needs an exact member and nonzero Shader path ID.", nameof(conversion));
                if (!identities.Add(Identity(report))) throw new ArgumentException("Duplicate converted Shader report identity.", nameof(conversion));
            }
            return reports.Select(report => new AddressRequest(
                new ConvertedObjectAddressIdentity(report.SerializedFile, report.ShaderPathId, ConvertedAddressObjectClass.Shader),
                AddressPrefix + inputHash + "/" + Hash(Encoding.UTF8.GetBytes(Identity(report))) + ".shader")).ToArray();
        }

        internal static ConvertedObjectAddressCatalog CreateObjects(byte[] artifactBytes, IReadOnlyList<ConvertedObjectAddressIdentity> requested,
            long maximumExpandedBytes, CancellationToken cancellationToken)
        {
            if (artifactBytes == null) throw new ArgumentNullException(nameof(artifactBytes));
            if (requested == null) throw new ArgumentNullException(nameof(requested));
            if (maximumExpandedBytes <= 0 || maximumExpandedBytes > int.MaxValue - DirectoryAllowanceBytes - 4096)
                throw new ArgumentOutOfRangeException(nameof(maximumExpandedBytes));
            cancellationToken.ThrowIfCancellationRequested();
            if (artifactBytes.LongLength > maximumExpandedBytes + DirectoryAllowanceBytes + 4096)
                throw new NotSupportedException("Converted input exceeds the catalog byte budget.");
            if (requested.Count > maximumExpandedBytes / CatalogPointerBytes)
                throw new NotSupportedException("Requested catalog preloads cannot fit within the expanded byte budget.");
            var snapshot = (byte[])artifactBytes.Clone();
            var inputHash = Hash(snapshot);
            var ordered = ObjectRequests(requested, inputHash, cancellationToken);
            var projection = Project(snapshot, ordered, maximumExpandedBytes, cancellationToken,
                optionalResourceProjection: ordered.Length != 0 && ordered.All(request => request.Identity.ObjectClass == ConvertedAddressObjectClass.Texture2D));
            cancellationToken.ThrowIfCancellationRequested();
            return new ConvertedObjectAddressCatalog(projection.Bytes, inputHash, projection.OutputSha256, projection.Entries);
        }

        // Called only for an immediate direct-load rejection. The converter has validated
        // and expanded the input but has not installed any shader replacements. Borrow
        // that instance for the source only. Project still independently reopens the output.
        internal static ConvertedObjectAddressCatalog AddressRejectedMaterials(BundleFileInstance bundle,
            string sourceHash, byte[] original, IReadOnlyList<ConvertedObjectAddressIdentity> requested,
            CancellationToken token)
        {
            const long limit = 512L * 1024 * 1024;
            token.ThrowIfCancellationRequested();
            Require(Hash(original) == sourceHash, "The input changed while addressing clip materials.");
            var version = bundle.file.Header.Version;
            Require(version == 6 || version == 7 || version == 8, "Invalid or unsupported UnityFS header.");
            Require(original.LongLength <= limit + DirectoryAllowanceBytes + 4096 &&
                bundle.file.BlockAndDirInfo.BlockInfos.Sum(block => (long)block.DecompressedSize) <= limit,
                "Expanded catalog archive exceeds its byte budget.");
            Require(requested.Count > 0 && requested.Count <= limit / CatalogPointerBytes &&
                requested.All(request => request.ObjectClass == ConvertedAddressObjectClass.Material),
                "Expected a bounded set of clip material addresses.");
            var projection = Project(null, ObjectRequests(requested, sourceHash, token), limit, token,
                openExpanded: _ => bundle);
            return new ConvertedObjectAddressCatalog(projection.Bytes, sourceHash, projection.OutputSha256, projection.Entries);
        }

        internal static IReadOnlyList<ConvertedObjectAddress> CreateExpandedObjects(
            IReadOnlyList<ConvertedObjectAddressIdentity> requested, string namespaceHash, CancellationToken token,
            Func<AssetsManager, BundleFileInstance> open, Action<int, byte[]> replace,
            Func<AssetsManager, BundleFileInstance> openOutput)
        {
            var ordered = ObjectRequests(requested, namespaceHash, token);
            const long limit = 512L * 1024 * 1024;
            if (requested.Count > limit / CatalogPointerBytes)
                throw new NotSupportedException("Requested catalog preloads cannot fit within the expanded byte budget.");
            var projection = Project(null, ordered, limit, token,
                optionalResourceProjection: ordered.Length != 0 && ordered.All(request => request.Identity.ObjectClass == ConvertedAddressObjectClass.Texture2D),
                openExpanded: open, replaceExpanded: replace, reopenExpanded: openOutput);
            return projection.Entries.AsReadOnly();
        }

        private static AddressRequest[] ObjectRequests(IReadOnlyList<ConvertedObjectAddressIdentity> requested, string inputHash,
            CancellationToken cancellationToken)
        {
            var identities = new HashSet<string>(StringComparer.Ordinal);
            var requests = new List<AddressRequest>();
            foreach (var identity in requested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (identity == null) throw new ArgumentException("Every catalog request needs an exact object identity.", nameof(requested));
                if (!identities.Add(identity.SerializedFile + "\0" + identity.PathId.ToString(CultureInfo.InvariantCulture)))
                    throw new ArgumentException("Duplicate requested serialized object identity.", nameof(requested));
                string key = identity.SerializedFile + "\0" + ((int)identity.ObjectClass).ToString(CultureInfo.InvariantCulture)
                    + "\0" + identity.PathId.ToString(CultureInfo.InvariantCulture);
                string suffix = identity.ObjectClass == ConvertedAddressObjectClass.Shader ? ".shader"
                    : identity.ObjectClass == ConvertedAddressObjectClass.Texture2D ? ".texture2d" : ".material";
                requests.Add(new AddressRequest(identity, ObjectAddressPrefix + inputHash + "/"
                    + Hash(Encoding.UTF8.GetBytes(key)) + suffix));
            }
            return requests.OrderBy(request => request.Identity.SerializedFile, StringComparer.Ordinal)
                .ThenBy(request => (int)request.Identity.ObjectClass).ThenBy(request => request.Identity.PathId).ToArray();
        }

        private sealed class AddressRequest
        {
            internal AddressRequest(ConvertedObjectAddressIdentity identity, string address) { Identity = identity; Address = address; }
            internal readonly ConvertedObjectAddressIdentity Identity;
            internal readonly string Address;
        }

        private sealed class Projection
        {
            internal byte[] Bytes;
            internal string OutputSha256;
            internal List<ConvertedObjectAddress> Entries;
            internal int NonShaderObjects;
        }

        private static Projection Project(byte[] snapshot, IReadOnlyList<AddressRequest> requests,
            long maximumExpandedBytes, CancellationToken cancellationToken, bool optionalResourceProjection = false,
            Func<AssetsManager, BundleFileInstance> openExpanded = null, Action<int, byte[]> replaceExpanded = null,
            Func<AssetsManager, BundleFileInstance> reopenExpanded = null,
            Dictionary<string, Dictionary<long, BundleDiagnostic>> heldShaders = null, string heldAddressHash = null)
        {
            var manager = new AssetsManager();
            var verifier = new AssetsManager();
            var readers = new List<ReaderOverride>();
            var scratch = new byte[CopyBufferBytes];
            var verificationScratch = new byte[CopyBufferBytes];
            try
            {
                var bundle = openExpanded == null ? Load(manager, snapshot, maximumExpandedBytes, cancellationToken, readers)
                    : openExpanded(manager);
                uint archiveVersion = bundle.file.Header.Version;
                string generation = bundle.file.Header.GenerationVersion, engine = bundle.file.Header.EngineVersion;
                var members = Capture(manager, bundle, cancellationToken);
                var byName = members.ToDictionary(member => member.Name, StringComparer.Ordinal);
                if (heldShaders != null)
                {
                    var materialRequests = FindLocalHeldMaterialRequests(manager, members, byName, heldShaders, heldAddressHash, cancellationToken);
                    requests = requests.Concat(materialRequests).ToArray();
                }
                var owners = members.Where(member => member.Assets != null)
                    .SelectMany(member => member.Objects.Where(value => value.ClassId == 142).Select(value => new { Member = member, Object = value })).ToArray();
                if (owners.Length != 1) throw new NotSupportedException("Shader address projection requires exactly one AssetBundle metadata object; found " + owners.Length + ".");
                var owner = owners[0];
                var ownerFile = owner.Member.Assets.file;
                if (!ownerFile.Metadata.TypeTreeEnabled) throw new NotSupportedException("AssetBundle address projection requires its authentic embedded type tree.");
                var info = ownerFile.AssetInfos.Single(value => value.PathId == owner.Object.Id);
                var raw = BundleConverter.ReadObject(ownerFile, info);
                var template = new AssetTypeTemplateField(); template.FromTypeTree(ownerFile.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                BundleScriptStripper.Scan(template, BundleScriptStripper.ObjectSpan.Read(ownerFile, info), ownerFile.Header.Endianness,
                    ownerFile.Metadata.Externals.Count, cancellationToken, (fileId, pathId, at, field, targetType) => { },
                    optionalSchema: optionalResourceProjection);
                var root = manager.ReadObjectTree(owner.Member.Assets, info);
                CatalogSchema(root.TemplateField.Type == "AssetBundle" && root.WriteToByteArray(ownerFile.Header.Endianness).SequenceEqual(raw),
                    "AssetBundle object does not round-trip exactly through its embedded schema.", optionalResourceProjection);
                var preloads = ArrayField(Field(root, "m_PreloadTable", optionalResourceProjection), optionalResourceProjection);
                var containers = ArrayField(Field(root, "m_Container", optionalResourceProjection), optionalResourceProjection);
                ValidateSchema(preloads, containers, optionalResourceProjection);
                var originalFields = root.Children.Select(field => field.WriteToByteArray(ownerFile.Header.Endianness)).ToArray();
                CatalogSchema(Join(originalFields).SequenceEqual(raw), "AssetBundle root fields do not have an exact independently writable layout.", optionalResourceProjection);
                var preloadField = Field(root, "m_PreloadTable");
                var containerField = Field(root, "m_Container");
                var preloadPrefix = preloads.Children.Select(field => field.WriteToByteArray(ownerFile.Header.Endianness)).ToArray();
                var containerPrefix = containers.Children.Select(field => field.WriteToByteArray(ownerFile.Header.Endianness)).ToArray();
                var existingAddresses = new HashSet<string>(containers.Children.Select(value => Field(value, "first").AsString), StringComparer.OrdinalIgnoreCase);
                var entries = new List<ConvertedObjectAddress>();
                foreach (var request in requests)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var identity = request.Identity;
                    if (!byName.TryGetValue(identity.SerializedFile, out var target) || target.Assets == null)
                        throw new NotSupportedException("Requested serialized object member is unavailable: " + identity.SerializedFile);
                    var targetObjects = target.Objects.Where(value => value.Id == identity.PathId && value.ClassId == (int)identity.ObjectClass).ToArray();
                    Require(targetObjects.Length == 1, "Catalog request does not identify one exact object of its declared class: " + identity.SerializedFile
                        + "/" + identity.PathId.ToString(CultureInfo.InvariantCulture) + "/" + identity.ObjectClass);
                    int fileId = ResolveFileId(owner.Member, target);
                    string address = request.Address;
                    Require(existingAddresses.Add(address), "Private Shader address collides with an existing AssetBundle address: " + address);
                    int index = preloads.Children.Count;
                    var pointer = NewField(preloads.TemplateField.Children[1]);
                    WritePointer(pointer, fileId, identity.PathId);
                    preloads.Children.Add(pointer);
                    var pair = NewField(containers.TemplateField.Children[1]);
                    Field(pair, "first").AsString = address;
                    var assetInfo = Field(pair, "second");
                    Field(assetInfo, "preloadIndex").AsInt = index;
                    Field(assetInfo, "preloadSize").AsInt = 1;
                    WritePointer(Field(assetInfo, "asset"), fileId, identity.PathId);
                    containers.Children.Add(pair);
                    var targetObject = targetObjects[0];
                    targetObject.ReceiptHash = targetObject.Payload.Hash(scratch, cancellationToken);
                    entries.Add(new ConvertedObjectAddress(identity, address, fileId, index, targetObject.ReceiptHash));
                }
                UpdateArrayCount(preloads); UpdateArrayCount(containers);
                var changed = root.WriteToByteArray(ownerFile.Header.Endianness);
                var expectedFields = (byte[][])originalFields.Clone();
                int preloadOrdinal = root.Children.IndexOf(preloadField), containerOrdinal = root.Children.IndexOf(containerField);
                Require(preloadOrdinal >= 0 && containerOrdinal >= 0 && preloadOrdinal != containerOrdinal, "AssetBundle catalog array ownership is invalid.");
                expectedFields[preloadOrdinal] = preloadField.WriteToByteArray(ownerFile.Header.Endianness);
                expectedFields[containerOrdinal] = containerField.WriteToByteArray(ownerFile.Header.Endianness);
                Require(Join(expectedFields).SequenceEqual(changed), "Catalog edits changed AssetBundle fields outside its two appended arrays.");
                VerifyPrefix(preloads, preloadPrefix, ownerFile.Header.Endianness);
                VerifyPrefix(containers, containerPrefix, ownerFile.Header.Endianness);
                long expanded = members.Sum(member => member.Size) + changed.LongLength - raw.LongLength;
                if (expanded > maximumExpandedBytes && optionalResourceProjection)
                    throw new NotSupportedException("Particle texture address projection exceeds the expanded output byte budget.");
                Require(expanded <= maximumExpandedBytes, "Shader address projection exceeds the expanded output byte budget.");
                if (requests.Count != 0)
                {
                    info.SetNewData(changed);
                    owner.Object.Payload = BundleScriptStripper.ObjectSpan.FromBytes(changed);
                    foreach (var asset in ownerFile.AssetInfos)
                        if (asset.Replacer == null)
                            asset.Replacer = new BundleScriptStripper.BorrowedObjectReplacer(BundleScriptStripper.ObjectSpan.Read(ownerFile, asset), scratch, cancellationToken);
                    bundle.file.BlockAndDirInfo.DirectoryInfos[owner.Member.Index].SetNewData(ownerFile);
                }
                cancellationToken.ThrowIfCancellationRequested();
                byte[] output = null;
                if (replaceExpanded != null)
                {
                    if (requests.Count != 0)
                    {
                        using var stream = new BundleScriptStripper.LimitedStream(maximumExpandedBytes, "Expanded catalog member", reuseChunks: true);
                        using var writer = new AssetsFileWriter(stream);
                        ownerFile.Write(writer);
                        replaceExpanded(owner.Member.Index, stream.ToArray());
                    }
                }
                else try
                {
                    output = requests.Count == 0 ? snapshot : BundleScriptStripper.WriteConvertedBundle(bundle.file,
                        checked((int)(maximumExpandedBytes + DirectoryAllowanceBytes + 4096)),
                        checked((int)(maximumExpandedBytes + DirectoryAllowanceBytes + 4096)), cancellationToken, optionalResourceProjection);
                }
                catch (ConversionOutputLimitException failure) when (optionalResourceProjection)
                { throw new NotSupportedException("Particle texture address projection exceeds its output byte budget.", failure); }
                Verify(verifier, output, members, owner.Member.Index, owner.Object.Id, entries,
                    preloadPrefix, containerPrefix, archiveVersion, generation, engine, maximumExpandedBytes,
                    scratch, verificationScratch, cancellationToken, reopenExpanded);
                int nonShaderObjects = members.Where(member => member.Objects != null).Sum(member => member.Objects.Count(value => value.ClassId != 48));
                string outputHash = output == null ? null : Hash(output);
                cancellationToken.ThrowIfCancellationRequested();
                return new Projection { Bytes = output, OutputSha256 = outputHash, Entries = entries, NonShaderObjects = nonShaderObjects };
            }
            finally
            {
                foreach (var reader in readers) { reader.Bundle.file.DataReader = reader.Original; reader.Replacement.Dispose(); }
                verifier.UnloadAll(true); manager.UnloadAll(true);
            }
        }

        private static AddressRequest[] FindLocalHeldMaterialRequests(AssetsManager manager, IReadOnlyList<Member> members,
            Dictionary<string, Member> byName, Dictionary<string, Dictionary<long, BundleDiagnostic>> heldShaders, string addressHash, CancellationToken token)
        {
            foreach (var pair in heldShaders)
            {
                token.ThrowIfCancellationRequested();
                Require(byName.TryGetValue(pair.Key, out var member) && member.Assets != null
                    && new HashSet<long>(pair.Value.Keys).IsSubsetOf(member.Objects.Where(value => value.ClassId == (int)AssetClassID.Shader).Select(value => value.Id)),
                    "A retained Shader is absent from its exact serialized member.");
            }

            var materials = new List<ConvertedObjectAddressIdentity>();
            foreach (var member in members)
            {
                if (member.Assets == null) continue;
                heldShaders.TryGetValue(member.Name, out var paths);
                foreach (var info in member.Assets.file.GetAssetsOfType(AssetClassID.Material))
                {
                    token.ThrowIfCancellationRequested();
                    if (!member.Assets.file.Metadata.TypeTreeEnabled)
                        throw new NotSupportedException("Held Material projection requires the embedded Material type tree.");
                    var pointer = manager.ReadObjectTree(member.Assets, info)["m_Shader"];
                    var file = pointer["m_FileID"]; var path = pointer["m_PathID"];
                    if (pointer.IsDummy || file.IsDummy || path.IsDummy)
                        throw new NotSupportedException("Held Material projection requires a complete Material Shader pointer.");
                    int fileId = file.AsInt; long pathId = path.AsLong;
                    if (pathId == 0) continue;
                    if (fileId != 0)
                    {
                        var externals = member.Assets.file.Metadata.Externals;
                        if (fileId > 0 && fileId <= externals.Count && pathId > 0
                            && IsSeparateBuiltin(externals[fileId - 1], byName)) continue;
                        throw new NotSupportedException("Held Material projection requires exact local Material Shader ownership.");
                    }
                    if (paths != null && paths.TryGetValue(pathId, out var shader))
                        materials.Add(new ConvertedObjectAddressIdentity(member.Name, info.PathId, ConvertedAddressObjectClass.Material)
                            { NeedsGrabPassIsolation = shader.RequiresGrabPassIsolation });
                }
            }
            return ObjectRequests(materials, addressHash, token);
        }

        // A reserved Unity resource cannot refer to a held local shader. Leave its
        // pointer untouched. This is not a claim that the material can render.
        private static bool IsSeparateBuiltin(AssetsFileExternal external, Dictionary<string, Member> members)
        {
            string path = external.OriginalPathName;
            if (!string.IsNullOrEmpty(external.VirtualAssetPathName)
                || !OriginalRequiredShaderGraphConverter.TryGetBuiltInResourceKind((int)external.Type, path, out var kind))
                return false;
            var guid = external.Guid;
            if (guid.data0 != 0 || guid.data1 != 0 || guid.data3 != 0
                || guid.data2 != (kind == OriginalUnityFsResourceKind.DefaultResources ? 14u : 15u)) return false;
            foreach (var name in members.Keys)
                if (string.Equals(name, path, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static int ResolveFileId(Member owner, Member target)
            => ResolveExistingObjectFileId(owner.Assets.file, owner.Name, target.Name);

        internal static int ResolveExistingObjectFileId(AssetsFile ownerFile, string ownerName, string targetName)
        {
            if (ownerName == targetName) return 0;
            var candidates = new List<int>();
            for (int i = 0; i < ownerFile.Metadata.Externals.Count; i++)
            {
                var external = ownerFile.Metadata.Externals[i];
                if (!string.Equals(external.OriginalPathName, targetName, StringComparison.Ordinal)) continue;
                byte[] bytes;
                using (var stream = new MemoryStream())
                {
                    using (var writer = new AssetsFileWriter(stream) { BigEndian = ownerFile.Header.Endianness }) external.Write(writer);
                    bytes = stream.ToArray();
                }
                int guid = System.Array.IndexOf(bytes, (byte)0) + 1;
                Require(guid > 0 && guid <= bytes.Length - 16, "Malformed external identity.");
                if (bytes.Skip(guid).Take(16).All(value => value == 0)) candidates.Add(i + 1);
            }
            if (candidates.Count != 1) throw new NotSupportedException("No unique existing zero-GUID external ordinal exactly names object member '" + targetName
                + "' from AssetBundle member '" + ownerName + "'. New external records and path/GUID guesses are not supplied.");
            return candidates[0];
        }

        private static void ValidateSchema(AssetTypeValueField preloads, AssetTypeValueField containers, bool optionalResource = false)
        {
            CatalogSchema(preloads.TemplateField.Children.Count == 2 && containers.TemplateField.Children.Count == 2,
                "Unsupported AssetBundle catalog array schemas.", optionalResource);
            ValidatePointer(preloads.TemplateField.Children[1], optionalResource);
            var pair = containers.TemplateField.Children[1];
            CatalogSchema(pair.Children.Count == 2 && pair.Children[0].Name == "first" && pair.Children[0].ValueType == AssetValueType.String
                && pair.Children[1].Name == "second", "AssetBundle container must use an exact string/AssetInfo pair.", optionalResource);
            var info = pair.Children[1];
            CatalogSchema(info.Children.Count == 3 && info.Children[0].Name == "preloadIndex" && info.Children[0].ValueType == AssetValueType.Int32
                && info.Children[1].Name == "preloadSize" && info.Children[1].ValueType == AssetValueType.Int32
                && info.Children[2].Name == "asset", "Unsupported AssetBundle AssetInfo schema.", optionalResource);
            ValidatePointer(info.Children[2], optionalResource);
        }

        private static void ValidatePointer(AssetTypeTemplateField field, bool optionalResource = false)
        {
            CatalogSchema(field.Type == "PPtr<Object>" && field.Children.Count == 2
                && field.Children[0].Name == "m_FileID" && field.Children[0].ValueType == AssetValueType.Int32
                && field.Children[1].Name == "m_PathID" && field.Children[1].ValueType == AssetValueType.Int64,
                "Catalog entries need an exact PPtr<Object> Int32/Int64 schema.", optionalResource);
        }
        private static void CatalogSchema(bool supported, string message, bool optionalResource)
        { if (!supported && optionalResource) throw new NotSupportedException(message); Require(supported, message); }

        private static AssetTypeValueField NewField(AssetTypeTemplateField template)
        {
            var value = new AssetTypeValueField { TemplateField = template, Children = new List<AssetTypeValueField>() };
            switch (template.ValueType)
            {
                case AssetValueType.String: value.Value = new AssetTypeValue(string.Empty); break;
                case AssetValueType.Int32: value.Value = new AssetTypeValue(0); break;
                case AssetValueType.Int64: value.Value = new AssetTypeValue(0L); break;
                case AssetValueType.None:
                    if (template.Children.Count == 0) throw new NotSupportedException("Unsupported empty catalog structure: " + template.Name);
                    value.Children = template.Children.Select(NewField).ToList(); break;
                default: throw new NotSupportedException("Unsupported catalog field: " + template.Name + "/" + template.ValueType);
            }
            return value;
        }

        private static void WritePointer(AssetTypeValueField pointer, int fileId, long pathId)
        { Field(pointer, "m_FileID").AsInt = fileId; Field(pointer, "m_PathID").AsLong = pathId; }
        private static void UpdateArrayCount(AssetTypeValueField array)
            => array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
        private static AssetTypeValueField Field(AssetTypeValueField parent, string name, bool optionalResource = false)
        { var field = parent[name]; CatalogSchema(!field.IsDummy, "Missing AssetBundle field: " + name, optionalResource); return field; }
        private static AssetTypeValueField ArrayField(AssetTypeValueField field, bool optionalResource = false)
        {
            var array = field.TemplateField.IsArray ? field : Field(field, "Array", optionalResource);
            CatalogSchema(array.TemplateField.IsArray && array.Value?.ValueType == AssetValueType.Array, "Expected AssetBundle array: " + field.FieldName, optionalResource);
            return array;
        }

        private static void VerifyPrefix(AssetTypeValueField array, byte[][] prefix, bool endian)
        {
            Require(array.Children.Count >= prefix.Length, "Original catalog array prefix was removed.");
            for (int i = 0; i < prefix.Length; i++)
                Require(array.Children[i].WriteToByteArray(endian).SequenceEqual(prefix[i]), "An original catalog array element changed.");
        }

        private sealed class ObjectIdentity
        {
            internal long Id, Offset;
            internal uint Size;
            internal int Type, ClassId;
            internal ushort ScriptIndex;
            internal BundleScriptStripper.ObjectSpan Payload;
            internal string ReceiptHash;
        }
        private sealed class Member
        {
            internal int Index;
            internal string Name;
            internal uint Flags, Version;
            internal bool Endian;
            internal long Size;
            internal byte[] Metadata;
            internal List<ObjectIdentity> Objects;
            internal AssetsFileInstance Assets;
            internal BundleScriptStripper.ObjectSpan Payload;
        }
        private sealed class ReaderOverride
        { internal BundleFileInstance Bundle; internal AssetsFileReader Original, Replacement; }

        // The source readers remain owned until the independent output verification finishes.
        // Compare those exact payloads directly and hash only objects with public address receipts.
        private static List<Member> Capture(AssetsManager manager, BundleFileInstance bundle, CancellationToken token)
        {
            var members = new List<Member>();
            for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
            {
                token.ThrowIfCancellationRequested(); var dir = bundle.file.BlockAndDirInfo.DirectoryInfos[i];
                var member = new Member { Index = i, Name = dir.Name, Flags = dir.Flags, Size = dir.DecompressedSize };
                members.Add(member);
                if (!SerializedMemberValidation.IsSerializedFile(bundle.file, i))
                { member.Payload = MemberSpan(bundle.file, i); continue; }
                member.Assets = manager.LoadAssetsFileFromBundle(bundle, i, false);
                var file = member.Assets.file;
                member.Version = file.Header.Version; member.Endian = file.Header.Endianness;
                member.Metadata = Metadata(file);
                Require(ReadMetadata(file).SequenceEqual(member.Metadata), "Serialized metadata does not round-trip exactly: " + member.Name);
                member.Objects = new List<ObjectIdentity>(); var ids = new HashSet<long>();
                foreach (var info in file.AssetInfos)
                {
                    token.ThrowIfCancellationRequested(); Require(ids.Add(info.PathId), "Duplicate object identity: " + member.Name);
                    member.Objects.Add(new ObjectIdentity { Id = info.PathId, Offset = info.ByteOffset, Size = info.ByteSize,
                        Type = info.TypeIdOrIndex, ClassId = info.GetTypeId(file), ScriptIndex = info.ScriptTypeIndex,
                        Payload = BundleScriptStripper.ObjectSpan.Read(file, info) });
                }
            }
            return members;
        }

        private static void Verify(AssetsManager manager, byte[] bytes, List<Member> expected, int ownerMember, long ownerId,
            List<ConvertedObjectAddress> entries, byte[][] preloadPrefix, byte[][] containerPrefix, uint archiveVersion,
            string generation, string engine, long limit, byte[] sourceScratch, byte[] outputScratch, CancellationToken token,
            Func<AssetsManager, BundleFileInstance> reopenExpanded = null)
        {
            var bundle = reopenExpanded == null ? Load(manager, bytes, limit, token) : reopenExpanded(manager);
            Require(bundle.file.Header.Version == archiveVersion && bundle.file.Header.GenerationVersion == generation && bundle.file.Header.EngineVersion == engine,
                "Catalog changed archive version or producer strings.");
            var originalReader = bundle.file.DataReader;
            var canonical = bytes == null ? null : BundleScriptVerificationStream.TryForCanonicalSource(bytes, bundle.file, limit, token);
            using (var independent = canonical == null ? null : new AssetsFileReader(canonical))
            {
                try
                {
                    if (independent != null) bundle.file.DataReader = independent;
                    Require(bundle.file.BlockAndDirInfo.DirectoryInfos.Count == expected.Count, "Catalog changed archive membership.");
                    foreach (var member in expected)
                    {
                        token.ThrowIfCancellationRequested(); var dir = bundle.file.BlockAndDirInfo.DirectoryInfos[member.Index];
                        Require(dir.Name == member.Name && dir.Flags == member.Flags, "Catalog changed archive names, flags or order.");
                        if (member.Objects == null)
                        {
                            Require(member.Payload.Equal(MemberSpan(bundle.file, member.Index), sourceScratch, outputScratch, token),
                                "Catalog changed an opaque/stream member.");
                            continue;
                        }
                        var assets = manager.LoadAssetsFileFromBundle(bundle, member.Index, false); var file = assets.file;
                        Require(file.Header.Version == member.Version && file.Header.Endianness == member.Endian && file.AssetInfos.Count == member.Objects.Count,
                            "Catalog changed serialized format, endianness or object membership.");
                        Require(ReadMetadata(file).SequenceEqual(Metadata(file)), "Output serialized metadata does not round-trip exactly.");
                        var positions = file.AssetInfos.Select(value => new { value.ByteOffset, value.ByteSize }).ToArray();
                        for (int i = 0; i < member.Objects.Count; i++)
                        {
                            token.ThrowIfCancellationRequested(); var before = member.Objects[i]; var info = file.AssetInfos[i];
                            Require(info.PathId == before.Id && info.TypeIdOrIndex == before.Type && info.ScriptTypeIndex == before.ScriptIndex
                                && info.GetTypeId(file) == before.ClassId
                                && before.Payload.Equal(BundleScriptStripper.ObjectSpan.Read(file, info), sourceScratch, outputScratch, token),
                                "Catalog changed an unrecorded object payload, type, identity or order.");
                            info.ByteOffset = before.Offset; info.ByteSize = before.Size;
                        }
                        Require(Metadata(file).SequenceEqual(member.Metadata), "Catalog changed metadata outside object offsets/sizes, including types, externals or script/reference records.");
                        if (member.Index != ownerMember) continue;
                        for (int i = 0; i < positions.Length; i++)
                        { file.AssetInfos[i].ByteOffset = positions[i].ByteOffset; file.AssetInfos[i].ByteSize = positions[i].ByteSize; }
                        var owner = file.AssetInfos.Single(value => value.PathId == ownerId);
                        var root = manager.ReadObjectTree(assets, owner);
                        var preloads = ArrayField(Field(root, "m_PreloadTable")); var containers = ArrayField(Field(root, "m_Container"));
                        ValidateSchema(preloads, containers);
                        Require(preloads.Children.Count == preloadPrefix.Length + entries.Count && containers.Children.Count == containerPrefix.Length + entries.Count,
                            "Catalog output array counts differ from the exact append plan.");
                        VerifyPrefix(preloads, preloadPrefix, file.Header.Endianness); VerifyPrefix(containers, containerPrefix, file.Header.Endianness);
                        for (int i = 0; i < entries.Count; i++)
                        {
                            var entry = entries[i]; var pair = containers.Children[containerPrefix.Length + i]; var assetInfo = Field(pair, "second");
                            var target = expected.Single(value => value.Name == entry.Identity.SerializedFile);
                            Require(target.Objects.Count(value => value.Id == entry.Identity.PathId && value.ClassId == (int)entry.Identity.ObjectClass
                                && value.ReceiptHash == entry.SerializedPayloadSha256) == 1, "Catalog receipt differs from its exact preserved object class or payload.");
                            var pointer = Field(assetInfo, "asset"); var preload = preloads.Children[entry.PreloadIndex];
                            Require(Field(pair, "first").AsString == entry.AssetAddress && Field(assetInfo, "preloadIndex").AsInt == entry.PreloadIndex
                                && Field(assetInfo, "preloadSize").AsInt == 1 && Field(pointer, "m_FileID").AsInt == entry.FileId
                                && Field(pointer, "m_PathID").AsLong == entry.Identity.PathId && Field(preload, "m_FileID").AsInt == entry.FileId
                                && Field(preload, "m_PathID").AsLong == entry.Identity.PathId, "Catalog output address/preload association differs from its exact object identity.");
                        }
                    }
                }
                finally { bundle.file.DataReader = originalReader; }
            }
        }

        private static BundleFileInstance Load(AssetsManager manager, byte[] bytes, long limit, CancellationToken token, List<ReaderOverride> readers = null)
        {
            Require(bytes.Length >= 32 && bytes.Take(8).SequenceEqual(Encoding.ASCII.GetBytes("UnityFS\0")), "Shader address projection requires UnityFS data.");
            using (var reader = new AssetsFileReader(new MemoryStream(bytes, false)))
            {
                var header = new AssetBundleHeader(); header.Read(reader);
                Require((header.Version == 6 || header.Version == 7 || header.Version == 8) && header.FileStreamHeader.TotalFileSize == bytes.Length
                    && header.FileStreamHeader.DecompressedSize <= DirectoryAllowanceBytes && header.FileStreamHeader.CompressedSize <= bytes.Length,
                    "Invalid or unsupported UnityFS header.");
            }
            var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "shader-address-catalog", false);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dir in bundle.file.BlockAndDirInfo.DirectoryInfos) Require(names.Add(dir.Name), "Duplicate archive member identity.");
            Require(bundle.file.BlockAndDirInfo.BlockInfos.Sum(block => (long)block.DecompressedSize) <= limit, "Expanded catalog archive exceeds its byte budget.");
            bundle = BundleScriptStripper.UnpackBundle(manager, bundle, limit, token, "Shader address catalog");
            if (readers != null)
            {
                var canonical = BundleScriptVerificationStream.TryForCatalogSource(bytes, bundle.file, limit, token);
                if (canonical != null)
                {
                    var replacement = new AssetsFileReader(canonical);
                    readers.Add(new ReaderOverride { Bundle = bundle, Original = bundle.file.DataReader, Replacement = replacement });
                    bundle.file.DataReader = replacement;
                }
            }
            for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++) { token.ThrowIfCancellationRequested(); SerializedMemberValidation.Validate(bundle.file, i); }
            return bundle;
        }

        private static BundleScriptStripper.ObjectSpan MemberSpan(AssetBundleFile bundle, int index)
        { bundle.GetFileRange(index, out long start, out long size); return BundleScriptStripper.ObjectSpan.Range(bundle.DataReader.BaseStream, start, size); }
        private static byte[] Metadata(AssetsFile file)
        { using (var stream = new MemoryStream()) { using (var writer = new AssetsFileWriter(stream) { BigEndian = file.Header.Endianness }) file.Metadata.Write(writer, file.Header.Version); return stream.ToArray(); } }
        private static byte[] ReadMetadata(AssetsFile file)
        {
            Require(file.Header.MetadataSize <= int.MaxValue, "Serialized metadata exceeds the catalog reader limit.");
            var bytes = new byte[checked((int)file.Header.MetadataSize)]; file.Reader.Position = file.Header.GetSize();
            int at = 0;
            while (at < bytes.Length) { int read = file.Reader.BaseStream.Read(bytes, at, bytes.Length - at); Require(read > 0, "Truncated serialized metadata."); at += read; }
            return bytes;
        }
        private static byte[] Join(byte[][] fields)
        { var result = new byte[checked(fields.Sum(field => field.Length))]; int at = 0; foreach (var field in fields) { Buffer.BlockCopy(field, 0, result, at, field.Length); at += field.Length; } return result; }
        private static string Identity(ShaderConversionReport report) => report.SerializedFile + "\0" + report.ShaderPathId.ToString(CultureInfo.InvariantCulture);
        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    }
}
