using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Exact source and private Shader lineage for proved hidden named-global texture properties.</summary>
    /// <remarks>Original Shader/Material objects, pass scheduling and all executable input contracts remain unchanged. No texture or native route is supplied.</remarks>
    public sealed class PreviewNamedGlobalTexturePropertyReceipt
    {
        internal readonly ShaderConversionReport Report;
        internal PreviewNamedGlobalTexturePropertyReceipt(ShaderConversionReport report, int passIndex, long derivedId, string nativeName,
            string sourceHash, string derivedHash, IReadOnlyDictionary<string, string> properties, IReadOnlyDictionary<long, string> materials,
            bool optionalAudio = false, bool supportsInactiveAudioTexture = false, OrdinarySavedGlow savedGlow = null)
        {
            Report = report; CameraPassIndex = passIndex; DerivedShaderPathId = derivedId; NativeShaderName = nativeName;
            SourceShaderSha256 = sourceHash; DerivedShaderSha256 = derivedHash;
            TexturePropertySha256 = new ReadOnlyDictionary<string, string>(properties.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
            TextureNames = Array.AsReadOnly(properties.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray());
            SourceMaterialSha256 = new ReadOnlyDictionary<long, string>(materials.ToDictionary(pair => pair.Key, pair => pair.Value));
            IsOptionalAudio = optionalAudio;
            SupportsInactiveAudioTexture = supportsInactiveAudioTexture;
            SavedGlow = savedGlow;
        }
        /// <summary>Exact report member containing both Shader objects and unchanged Material owners.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Unchanged original Shader identity.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>Added private Shader identity; resolve only through the owning member getter.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>Collision-checked private integrity name, never an ownership resolver.</summary>
        public string NativeShaderName { get; }
        /// <summary>Unchanged source camera pass index; its tag and authored order are retained.</summary>
        public int CameraPassIndex { get; }
        /// <summary>Complete unchanged original Shader object hash.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Complete added private Shader object hash.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>Exact hidden Texture2D property record hashes, keyed by proved source resource name.</summary>
        public IReadOnlyDictionary<string, string> TexturePropertySha256 { get; }
        /// <summary>Exact added texture names in native property order.</summary>
        public IReadOnlyList<string> TextureNames { get; }
        /// <summary>Complete unchanged local Material snapshots retaining source Shader PPtrs, inputs and defaults.</summary>
        public IReadOnlyDictionary<long, string> SourceMaterialSha256 { get; }
        /// <summary>True for the separately certified optional AudioLink input, rather than a named-camera input.</summary>
        public bool IsOptionalAudio { get; }
        internal bool SupportsInactiveAudioTexture { get; }
        internal OrdinarySavedGlow SavedGlow { get; }

        internal void ValidateSource(byte[] source, PreviewMonoShaderContract contract)
        {
            if (!ReferenceEquals(contract.Report, Report) || contract.PassIndex != CameraPassIndex
                || !(IsOptionalAudio ? PreviewMonoShaderContract.CanExposeOptionalAudioTextureProperty(contract)
                    : PreviewMonoShaderContract.CanExposeNamedGlobalTextureProperty(contract))
                || !(IsOptionalAudio ? new[] { "_AudioTexture" } : contract.NamedGlobalCameraInputs.Textures).SequenceEqual(TextureNames))
                throw new InvalidDataException("NamedGlobalTexture property exposure requires its exact source report, pass, input proof and Material owners.");
            bool Read(AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager, PreviewMonoShaderContract[] contracts)
            {
                var shader = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == ShaderPathId);
                if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, shader)) != SourceShaderSha256)
                    throw new InvalidDataException("NamedGlobalTexture property receipt belongs to another original Shader object.");
                var owners = LocalOwners(assets, manager, ShaderPathId);
                if (!owners.OrderBy(id => id).SequenceEqual(SourceMaterialSha256.Keys.OrderBy(id => id)))
                    throw new InvalidDataException("Named global property receipt has a different complete stored Material owner set.");
                foreach (var material in SourceMaterialSha256)
                {
                    var owner = assets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == material.Key);
                    if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, owner)) != material.Value)
                        throw new InvalidDataException("NamedGlobalTexture property receipt belongs to another stored Material/default snapshot.");
                }
                return true;
            }
            if (IsOptionalAudio) PreviewMonoShaderContract.WithOptionalAudioPropertyTree(source, Report, Read);
            else PreviewMonoShaderContract.WithNamedGlobalPropertyTree(source, Report, Read);
        }
        internal static long[] LocalOwners(AssetsFileInstance assets, AssetsManager manager, long shaderId)
            => assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
            {
                var material = manager.GetBaseField(assets, info);
                var pointer = PreviewMonoShaderContract.Get(material, "m_Shader");
                return PreviewMonoShaderContract.Number(pointer, "m_FileID") == 0
                    && PreviewMonoShaderContract.Get(pointer, "m_PathID").AsLong == shaderId;
            }).Select(info => info.PathId).ToArray();
    }

    /// <summary>Private Shader copies exposing proved unexposed named-global texture inputs as a hidden texture property.</summary>
    /// <remarks>Every pre-existing object and PPtr remains unchanged. All pass tags, states, order, program tables and selectors are retained.
    /// This artifact supplies no texture, renderer admission or scheduling policy.</remarks>
    public sealed class PreviewNamedGlobalTexturePropertyArtifact
    {
        private sealed class SourceSnapshot
        {
            internal byte[] Shader;
            internal Dictionary<long, byte[]> Materials;
            internal OrdinarySavedGlow SavedGlow;
        }
        private readonly byte[] bytes;
        private PreviewNamedGlobalTexturePropertyArtifact(byte[] bytes, string source, PreviewNamedGlobalTexturePropertyReceipt[] receipts)
        { this.bytes = bytes; OriginalSha256 = source; Sha256 = PreviewCameraCaptureArtifact.Hash(bytes); Receipts = Array.AsReadOnly(receipts); }
        /// <summary>Hash of the complete archive immediately before this derivative.</summary>
        public string OriginalSha256 { get; }
        /// <summary>Hash of the archive containing the added private Shader objects.</summary>
        public string Sha256 { get; }
        /// <summary>Immutable exact source and hidden-property lineage.</summary>
        public IReadOnlyList<PreviewNamedGlobalTexturePropertyReceipt> Receipts { get; }
        /// <summary>Returns an independent caller-owned copy of the derivative bytes.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();
        internal byte[] Snapshot => bytes;

        /// <summary>Adds private copies for source-qualified controlled named-global texture inputs, without changing pass scheduling.</summary>
        /// <param name="convertedBytes">Owned converted archive or a separately audited preview derivative whose original Shader objects are retained.</param>
        /// <param name="qualificationBytes">Unchanged converted report archive, before private preview derivatives.</param>
        /// <param name="reports">Exact original conversion report instances. Unsupported profiles and already-modified original Shader objects are left unchanged.</param>
        /// <returns>An independent bounded archive and exact receipts. No native handles or rendering admission are created.</returns>
        /// <exception cref="ArgumentNullException">The source, report collection or a report is null.</exception>
        /// <exception cref="InvalidDataException">Archive bounds, source/report identity, executable structure or preservation checks disagree.</exception>
        public static PreviewNamedGlobalTexturePropertyArtifact Create(byte[] convertedBytes, byte[] qualificationBytes, IEnumerable<ShaderConversionReport> reports)
            => Create(convertedBytes, qualificationBytes, reports, includeOptionalAudio: false);

        /// <summary>Also exposes exactly certified optional AudioLink inputs when explicitly requested.</summary>
        /// <remarks>Optional exposure retains source requirements and supplies no resource or rendering admission.</remarks>
        public static PreviewNamedGlobalTexturePropertyArtifact Create(byte[] convertedBytes, byte[] qualificationBytes,
            IEnumerable<ShaderConversionReport> reports, bool includeOptionalAudio)
        {
            if (convertedBytes == null || qualificationBytes == null || reports == null) throw new ArgumentNullException();
            Require(qualificationBytes.Length >= 32 && qualificationBytes.Length <= 512 * 1024 * 1024, "NamedGlobalTexture property qualification archive exceeds bounded limits.");
            Require(convertedBytes.Length >= 32 && convertedBytes.Length <= 512 * 1024 * 1024, "Native named-global texture property artifact exceeds bounded archive limits.");
            var selected = reports.ToArray();
            if (selected.Any(report => report == null)) throw new ArgumentNullException(nameof(reports));
            selected = selected.Distinct().OrderBy(report => report.SerializedFile, StringComparer.Ordinal)
                .ThenBy(report => report.ShaderPathId).ToArray();
            Require(selected.GroupBy(report => new { report.SerializedFile, report.ShaderPathId }).All(group => group.Count() == 1),
                "Native named-global texture property source identity has multiple report instances.");
            // This descriptor is necessary, never sufficient. Skip unrelated members
            // before copying qualification bytes or parsing their archives.
            selected = selected.Where(report => report.RuntimeRequirements.Any(requirement =>
                requirement.Kind == "StaticMonoNamedGlobalTextureTransform"
                    || includeOptionalAudio && requirement.BindingName == "_AudioTexture" && requirement.NativeTexture?.TextureDimension == 2)).ToArray();
            var source = (byte[])convertedBytes.Clone();
            string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            var receipts = new List<PreviewNamedGlobalTexturePropertyReceipt>();
            if (selected.Length == 0) return new PreviewNamedGlobalTexturePropertyArtifact(source, sourceHash, receipts.ToArray());
            var qualification = (byte[])qualificationBytes.Clone();
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "native-named-global texture-property-input", true);
                foreach (var group in selected.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Native named-global texture property report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        bool optionalAudio = !report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoNamedGlobalTextureTransform");
                        PreviewMonoShaderContract[] contracts;
                        try { contracts = optionalAudio
                            ? PreviewMonoShaderContract.WithOptionalAudioPropertyTree(qualification, report, (originalTree, originalAssets, originalManager, qualified) => qualified)
                            : PreviewMonoShaderContract.ReadNamedGlobalPropertyContracts(qualification, report); }
                        catch (NotSupportedException) { continue; }
                        if (contracts.Length == 0) continue;
                        var contract = contracts[0];
                        SourceSnapshot original;
                        SourceSnapshot ReadSnapshot(AssetTypeValueField originalTree, AssetsFileInstance originalAssets, AssetsManager originalManager,
                            PreviewMonoShaderContract[] qualified)
                        {
                            var originalInfo = originalAssets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                            var owners = PreviewNamedGlobalTexturePropertyReceipt.LocalOwners(originalAssets, originalManager, report.ShaderPathId);
                            return new SourceSnapshot { Shader = PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file, originalInfo),
                                Materials = owners.ToDictionary(owner => owner, owner => PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file,
                                    originalAssets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == owner))),
                                SavedGlow = optionalAudio ? OrdinarySavedGlow.Read(report, originalAssets, originalManager, owners) : null };
                        }
                        try { original = optionalAudio
                            ? PreviewMonoShaderContract.WithOptionalAudioPropertyTree(qualification, report, ReadSnapshot)
                            : PreviewMonoShaderContract.WithNamedGlobalPropertyTree(qualification, report, ReadSnapshot); }
                        catch (NotSupportedException) { continue; }
                        // Earlier identity derivatives can modify the original Shader.
                        // They need their own composition proof; never overwrite or bypass one.
                        if (!objects[info.PathId].SequenceEqual(original.Shader)) continue;
                        // A projected member can omit unrelated owners. Exact native
                        // ownership of the full source set remains unsupported in that case.
                        if (original.Materials.Keys.Any(owner => !objects.ContainsKey(owner))) continue;
                        Require(original.Materials.All(pair => objects[pair.Key].SequenceEqual(pair.Value)),
                            "NamedGlobalTexture property derivative changed a qualified source Material/default snapshot.");
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "NamedGlobalTexture property source Shader does not roundtrip exactly.");
                        long derivedId = long.MinValue;
                        while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                        string nativeName = "Hidden/ShaderConversionPreview/NamedGlobalTexture/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                            sourceHash + "\n" + group.Key + "\n" + info.PathId.ToString(CultureInfo.InvariantCulture)));
                        Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == nativeName),
                            "NamedGlobalTexture property derivative already exists; do not apply it twice.");
                        var derived = tree.Clone();
                        derived["m_Name"].AsString = nativeName;
                        var parsed = PreviewMonoShaderContract.Get(derived, "m_ParsedForm");
                        PreviewMonoShaderContract.Get(parsed, "m_Name").AsString = nativeName;
                        var propertyField = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(parsed, "m_PropInfo"), "m_Props");
                        var properties = propertyField.TemplateField.IsArray ? propertyField : PreviewMonoShaderContract.Get(propertyField, "Array");
                        var originalPropertyField = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                        var originalProperties = originalPropertyField.TemplateField.IsArray ? originalPropertyField : PreviewMonoShaderContract.Get(originalPropertyField, "Array");
                        var addedProperties = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (string name in optionalAudio ? new[] { "_AudioTexture" } : contract.NamedGlobalCameraInputs.Textures)
                        {
                            var property = optionalAudio ? CreateHiddenTextureProperty(properties, name, 2)
                                : CreateNamedGlobalTextureProperty(properties, contract, name);
                            properties.Children.Add(property);
                            addedProperties.Add(name, PreviewCameraCaptureArtifact.Hash(property.WriteToByteArray(assets.file.Header.Endianness)));
                        }
                        properties.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(properties.Children.Count));
                        byte[] changed = derived.WriteToByteArray(assets.file.Header.Endianness);
                        // Reversing only the added property and private names must recover
                        // the entire source, including every pass and complete program table.
                        derived["m_Name"].AsString = tree["m_Name"].AsString;
                        PreviewMonoShaderContract.Get(parsed, "m_Name").AsString = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_Name").AsString;
                        properties.Children = originalProperties.Children; properties.Value = originalProperties.Value;
                        Require(derived.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]),
                            "NamedGlobalTexture property derivative changes bytes outside its proved hidden texture properties and private names.");
                        receipts.Add(new PreviewNamedGlobalTexturePropertyReceipt(report, contract.PassIndex, derivedId, nativeName,
                            PreviewCameraCaptureArtifact.Hash(original.Shader), PreviewCameraCaptureArtifact.Hash(changed),
                            addedProperties,
                            original.Materials.ToDictionary(pair => pair.Key, pair => PreviewCameraCaptureArtifact.Hash(pair.Value)), optionalAudio,
                            optionalAudio && contract.Textures.Single(input => input.OptionalNativeGlobal).OptionalAudioFloatTexture.SupportsInactiveTextureInBothModes,
                            original.SavedGlow));
                        var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                            ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                        added.SetNewData(changed); assets.file.AssetInfos.Add(added); objects.Add(derivedId, changed);
                    }
                    if (!receipts.Any(receipt => receipt.SerializedFile == group.Key)) continue;
                    expected.Add(group.Key, objects);
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                }
                if (receipts.Count == 0) return new PreviewNamedGlobalTexturePropertyArtifact(source, sourceHash, receipts.ToArray());
                var output = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "native-named-global texture-property-output", true);
                foreach (var pair in expected)
                {
                    int index = raw.FindIndex(member => member.Name == pair.Key);
                    var assets = manager.LoadAssetsFileFromBundle(reopened, index, false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count, "Native named-global texture property derivative changes object count outside its additions.");
                    foreach (var info in assets.file.AssetInfos)
                        Require(pair.Value.TryGetValue(info.PathId, out var bytes) && PreviewNativeSchedulingArtifact.ReadObject(assets.file, info).SequenceEqual(bytes),
                            "Native named-global texture property derivative changes an original object or unexpected bytes.");
                }
                return new PreviewNamedGlobalTexturePropertyArtifact(output, sourceHash, receipts.ToArray());
            }
            finally { manager.UnloadAll(); }
        }

        private static AssetTypeValueField CreateNamedGlobalTextureProperty(AssetTypeValueField array, PreviewMonoShaderContract contract, string name)
        {
            Require(PreviewMonoShaderContract.CanExposeNamedGlobalTextureProperty(contract), "NamedGlobalTexture declaration requires its complete original/added typed source proof.");
            Require(contract.NamedGlobalCameraInputs.Textures.Contains(name), "Named global declaration is outside its exact source pair set.");
            return CreateHiddenTextureProperty(array, name, 2);
        }

        // Callers authenticate the exact source resource and absence of stored ownership before using this writer.
        internal static AssetTypeValueField CreateHiddenTextureProperty(AssetTypeValueField array, string name, int dimension)
        {
            Require(!string.IsNullOrEmpty(name) && (dimension == 2 || dimension == 3 || dimension == 5), "Unsupported hidden texture property identity or dimension.");
            Require(!array.Children.Any(property => PreviewMonoShaderContract.Get(property, "m_Name").AsString == name),
                "NamedGlobalTexture declaration cannot replace an authored Shader property.");
            var result = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
            Require(result.Children.Select(field => field.FieldName).SequenceEqual(new[] {
                "m_Name", "m_Description", "m_Attributes", "m_Type", "m_Flags", "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]", "m_DefTexture"
            }), "Unsupported hidden named-global texture property record schema.");
            PreviewMonoShaderContract.Get(result, "m_Name").AsString = name;
            PreviewMonoShaderContract.Get(result, "m_Description").AsString = name;
            PreviewMonoShaderContract.Get(result, "m_Type").AsInt = 4;
            PreviewMonoShaderContract.Get(result, "m_Flags").AsUInt = 1;
            var texture = PreviewMonoShaderContract.Get(result, "m_DefTexture");
            Require(texture.Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_DefaultName", "m_TexDim" }),
                "Unsupported hidden named-global texture texture property schema.");
            PreviewMonoShaderContract.Get(texture, "m_DefaultName").AsString = "";
            PreviewMonoShaderContract.Get(texture, "m_TexDim").AsInt = dimension;
            return result;
        }

        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }
}
