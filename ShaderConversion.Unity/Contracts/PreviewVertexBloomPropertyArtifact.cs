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
    /// <summary>Exact source and private Shader lineage for one hidden current-camera bloom property.</summary>
    /// <remarks>Original Shader/Material objects, pass scheduling and all executable input contracts remain unchanged. No texture or native route is supplied.</remarks>
    public sealed class PreviewVertexBloomPropertyReceipt
    {
        internal readonly ShaderConversionReport Report;
        internal PreviewVertexBloomPropertyReceipt(ShaderConversionReport report, int passIndex, long derivedId, string nativeName,
            string sourceHash, string derivedHash, string propertyHash, IReadOnlyDictionary<long, string> materials)
        {
            Report = report; CameraPassIndex = passIndex; DerivedShaderPathId = derivedId; NativeShaderName = nativeName;
            SourceShaderSha256 = sourceHash; DerivedShaderSha256 = derivedHash; BloomMaterialPropertySha256 = propertyHash;
            SourceMaterialSha256 = new ReadOnlyDictionary<long, string>(materials.ToDictionary(pair => pair.Key, pair => pair.Value));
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
        /// <summary>Exact hidden Texture2D property record hash.</summary>
        public string BloomMaterialPropertySha256 { get; }
        /// <summary>Complete unchanged local Material snapshots retaining source Shader PPtrs, inputs and defaults.</summary>
        public IReadOnlyDictionary<long, string> SourceMaterialSha256 { get; }

        internal void ValidateSource(byte[] source, PreviewMonoShaderContract contract)
        {
            if (!ReferenceEquals(contract.Report, Report) || contract.PassIndex != CameraPassIndex
                || !PreviewMonoShaderContract.CanExposeVertexBloomProperty(contract)
                || !contract.StoredMaterialOwners.OrderBy(id => id).SequenceEqual(SourceMaterialSha256.Keys.OrderBy(id => id)))
                throw new InvalidDataException("Bloom property exposure requires its exact source report, pass, input proof and Material owners.");
            PreviewMonoShaderContract.WithVertexBloomPropertyTree(source, Report, contract, (tree, assets, manager) =>
            {
                var shader = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == ShaderPathId);
                if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, shader)) != SourceShaderSha256)
                    throw new InvalidDataException("Bloom property receipt belongs to another original Shader object.");
                foreach (var material in SourceMaterialSha256)
                {
                    var owner = assets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == material.Key);
                    if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, owner)) != material.Value)
                        throw new InvalidDataException("Bloom property receipt belongs to another stored Material/default snapshot.");
                }
                return true;
            });
        }
    }

    /// <summary>Private Shader copies exposing one proved unexposed current-camera bloom input as a hidden texture property.</summary>
    /// <remarks>Every pre-existing object and PPtr remains unchanged. All pass tags, states, order, program tables and selectors are retained.
    /// This artifact supplies no texture, renderer admission or scheduling policy.</remarks>
    public sealed class PreviewVertexBloomPropertyArtifact
    {
        private sealed class SourceSnapshot
        {
            internal byte[] Shader;
            internal Dictionary<long, byte[]> Materials;
        }
        private readonly byte[] bytes;
        private PreviewVertexBloomPropertyArtifact(byte[] bytes, string source, PreviewVertexBloomPropertyReceipt[] receipts)
        { this.bytes = bytes; OriginalSha256 = source; Sha256 = PreviewCameraCaptureArtifact.Hash(bytes); Receipts = Array.AsReadOnly(receipts); }
        /// <summary>Hash of the complete archive immediately before this derivative.</summary>
        public string OriginalSha256 { get; }
        /// <summary>Hash of the archive containing the added private Shader objects.</summary>
        public string Sha256 { get; }
        /// <summary>Immutable exact source and hidden-property lineage.</summary>
        public IReadOnlyList<PreviewVertexBloomPropertyReceipt> Receipts { get; }
        /// <summary>Returns an independent caller-owned copy of the derivative bytes.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();
        internal byte[] Snapshot => bytes;

        /// <summary>Adds private copies for source-qualified controlled Vertex bloom inputs, without changing pass scheduling.</summary>
        /// <param name="convertedBytes">Owned converted archive or a separately audited preview derivative whose original Shader objects are retained.</param>
        /// <param name="qualificationBytes">Unchanged converted report archive, before private preview derivatives.</param>
        /// <param name="reports">Exact original conversion report instances. Unsupported profiles and already-modified original Shader objects are left unchanged.</param>
        /// <returns>An independent bounded archive and exact receipts. No native handles or rendering admission are created.</returns>
        /// <exception cref="ArgumentNullException">The source, report collection or a report is null.</exception>
        /// <exception cref="InvalidDataException">Archive bounds, source/report identity, executable structure or preservation checks disagree.</exception>
        public static PreviewVertexBloomPropertyArtifact Create(byte[] convertedBytes, byte[] qualificationBytes, IEnumerable<ShaderConversionReport> reports)
        {
            if (convertedBytes == null || qualificationBytes == null || reports == null) throw new ArgumentNullException();
            var source = (byte[])convertedBytes.Clone();
            var qualification = (byte[])qualificationBytes.Clone();
            Require(qualification.Length >= 32 && qualification.Length <= 512 * 1024 * 1024, "Bloom property qualification archive exceeds bounded limits.");
            Require(source.Length >= 32 && source.Length <= 512 * 1024 * 1024, "Native bloom property artifact exceeds bounded archive limits.");
            var selected = reports.ToArray();
            if (selected.Any(report => report == null)) throw new ArgumentNullException(nameof(reports));
            selected = selected.Distinct().OrderBy(report => report.SerializedFile, StringComparer.Ordinal)
                .ThenBy(report => report.ShaderPathId).ToArray();
            Require(selected.GroupBy(report => new { report.SerializedFile, report.ShaderPathId }).All(group => group.Count() == 1),
                "Native bloom property source identity has multiple report instances.");
            string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            var receipts = new List<PreviewVertexBloomPropertyReceipt>();
            if (selected.Length == 0) return new PreviewVertexBloomPropertyArtifact(source, sourceHash, receipts.ToArray());
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "native-bloom-property-input", true);
                foreach (var group in selected.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Native bloom property report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        PreviewMonoShaderContract contract;
                        try { contract = PreviewMonoShaderContract.Read(qualification, report); }
                        catch (NotSupportedException) { continue; }
                        if (!PreviewMonoShaderContract.CanExposeVertexBloomProperty(contract)) continue;
                        SourceSnapshot original;
                        try { original = PreviewMonoShaderContract.WithVertexBloomPropertyTree(qualification, report, contract, (originalTree, originalAssets, originalManager) =>
                        {
                            var originalInfo = originalAssets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                            return new SourceSnapshot { Shader = PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file, originalInfo),
                                Materials = contract.StoredMaterialOwners.ToDictionary(owner => owner, owner => PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file,
                                    originalAssets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == owner))) };
                        }); }
                        catch (NotSupportedException) { continue; }
                        // Earlier identity derivatives can modify the original Shader.
                        // They need their own composition proof; never overwrite or bypass one.
                        if (!objects[info.PathId].SequenceEqual(original.Shader)) continue;
                        // A projected member can omit unrelated owners. Exact native
                        // ownership of the full source set remains unsupported in that case.
                        if (original.Materials.Keys.Any(owner => !objects.ContainsKey(owner))) continue;
                        Require(original.Materials.All(pair => objects[pair.Key].SequenceEqual(pair.Value)),
                            "Bloom property derivative changed a qualified source Material/default snapshot.");
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Bloom property source Shader does not roundtrip exactly.");
                        long derivedId = long.MinValue;
                        while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                        string nativeName = "Hidden/ShaderConversionPreview/VertexBloom/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                            sourceHash + "\n" + group.Key + "\n" + info.PathId.ToString(CultureInfo.InvariantCulture)));
                        Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == nativeName),
                            "Bloom property derivative already exists; do not apply it twice.");
                        var derived = tree.Clone();
                        derived["m_Name"].AsString = nativeName;
                        var parsed = PreviewMonoShaderContract.Get(derived, "m_ParsedForm");
                        PreviewMonoShaderContract.Get(parsed, "m_Name").AsString = nativeName;
                        var propertyField = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(parsed, "m_PropInfo"), "m_Props");
                        var properties = propertyField.TemplateField.IsArray ? propertyField : PreviewMonoShaderContract.Get(propertyField, "Array");
                        var originalPropertyField = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                        var originalProperties = originalPropertyField.TemplateField.IsArray ? originalPropertyField : PreviewMonoShaderContract.Get(originalPropertyField, "Array");
                        var property = CreateBloomProperty(properties, contract);
                        properties.Children.Add(property);
                        properties.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(properties.Children.Count));
                        byte[] changed = derived.WriteToByteArray(assets.file.Header.Endianness);
                        // Reversing only the added property and private names must recover
                        // the entire source, including every pass and complete program table.
                        derived["m_Name"].AsString = tree["m_Name"].AsString;
                        PreviewMonoShaderContract.Get(parsed, "m_Name").AsString = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_Name").AsString;
                        properties.Children = originalProperties.Children; properties.Value = originalProperties.Value;
                        Require(derived.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]),
                            "Bloom property derivative changes bytes outside one hidden property and private names.");
                        receipts.Add(new PreviewVertexBloomPropertyReceipt(report, contract.PassIndex, derivedId, nativeName,
                            PreviewCameraCaptureArtifact.Hash(original.Shader), PreviewCameraCaptureArtifact.Hash(changed),
                            PreviewCameraCaptureArtifact.Hash(property.WriteToByteArray(assets.file.Header.Endianness)),
                            original.Materials.ToDictionary(pair => pair.Key, pair => PreviewCameraCaptureArtifact.Hash(pair.Value))));
                        var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                            ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                        added.SetNewData(changed); assets.file.AssetInfos.Add(added); objects.Add(derivedId, changed);
                    }
                    if (!receipts.Any(receipt => receipt.SerializedFile == group.Key)) continue;
                    expected.Add(group.Key, objects);
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                }
                if (receipts.Count == 0) return new PreviewVertexBloomPropertyArtifact(source, sourceHash, receipts.ToArray());
                var output = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "native-bloom-property-output", true);
                foreach (var pair in expected)
                {
                    int index = raw.FindIndex(member => member.Name == pair.Key);
                    var assets = manager.LoadAssetsFileFromBundle(reopened, index, false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count, "Native bloom property derivative changes object count outside its additions.");
                    foreach (var info in assets.file.AssetInfos)
                        Require(pair.Value.TryGetValue(info.PathId, out var bytes) && PreviewNativeSchedulingArtifact.ReadObject(assets.file, info).SequenceEqual(bytes),
                            "Native bloom property derivative changes an original object or unexpected bytes.");
                }
                return new PreviewVertexBloomPropertyArtifact(output, sourceHash, receipts.ToArray());
            }
            finally { manager.UnloadAll(); }
        }

        private static AssetTypeValueField CreateBloomProperty(AssetTypeValueField array, PreviewMonoShaderContract contract)
        {
            Require(PreviewMonoShaderContract.CanExposeVertexBloomProperty(contract), "Bloom declaration requires its complete original/added typed source proof.");
            const string name = PreviewMonoShaderContract.BloomTextureName;
            Require(!array.Children.Any(property => PreviewMonoShaderContract.Get(property, "m_Name").AsString == name),
                "Bloom declaration cannot replace an authored Shader property.");
            var result = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
            Require(result.Children.Select(field => field.FieldName).SequenceEqual(new[] {
                "m_Name", "m_Description", "m_Attributes", "m_Type", "m_Flags", "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]", "m_DefTexture"
            }), "Unsupported hidden bloom property record schema.");
            PreviewMonoShaderContract.Get(result, "m_Name").AsString = name;
            PreviewMonoShaderContract.Get(result, "m_Description").AsString = name;
            PreviewMonoShaderContract.Get(result, "m_Type").AsInt = 4;
            PreviewMonoShaderContract.Get(result, "m_Flags").AsUInt = 1;
            var texture = PreviewMonoShaderContract.Get(result, "m_DefTexture");
            Require(texture.Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_DefaultName", "m_TexDim" }),
                "Unsupported hidden bloom texture property schema.");
            PreviewMonoShaderContract.Get(texture, "m_DefaultName").AsString = "";
            PreviewMonoShaderContract.Get(texture, "m_TexDim").AsInt = 2;
            return result;
        }

        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }
}
