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
    /// <summary>Exact original report, retained-MONO pair, private buffer bindings and hidden Texture3D declaration lineage.</summary>
    /// <remarks>Every original object, Material PPtr, program, property and pass is preserved. This is archive evidence;
    /// native resource delivery, observed shadow pixels and runtime admission remain unqualified.</remarks>
    public sealed class PreviewRetainedMonoShadowTexturePropertyReceipt
    {
        internal readonly ShaderConversionReport Report;
        internal PreviewRetainedMonoShadowTexturePropertyReceipt(ShaderConversionReport report, int cameraPass, long derivedId,
            string nativeName, string sourceArchive, string archive, string sourceShader, string derivedShader,
            OriginalPipelineRetainedMonoShadowCasterProof proof, IReadOnlyDictionary<string, string> properties,
            IReadOnlyDictionary<long, string> materials)
        {
            Report = report; CameraPassIndex = cameraPass; DerivedShaderPathId = derivedId; NativeShaderName = nativeName;
            SourceArchiveSha256 = sourceArchive; ArchiveSha256 = archive; SourceShaderSha256 = sourceShader;
            DerivedShaderSha256 = derivedShader; SourceProof = proof;
            BufferAliases = Array.AsReadOnly(PreviewMonoShaderContract.RetainedShadowBufferAliases(proof.Vertex.Buffers.Concat(proof.Pixel.Buffers)));
            TextureNames = Array.AsReadOnly(properties.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray());
            TexturePropertySha256 = new ReadOnlyDictionary<string, string>(properties.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
            SourceMaterialSha256 = new ReadOnlyDictionary<long, string>(materials.ToDictionary(pair => pair.Key, pair => pair.Value));
        }
        /// <summary>Exact original report member owning both Shader objects.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Unchanged original Shader PathID.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>Added private Shader PathID; resolve through the exact owning member getter.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>Original camera pass used to authenticate the source-control owner family.</summary>
        public int CameraPassIndex { get; }
        /// <summary>Explicit original ShadowCaster pass, independent of the camera passes.</summary>
        public int PassIndex => SourceProof.PassIndex;
        /// <summary>Collision-checked private name for integrity, never an ownership lookup.</summary>
        public string NativeShaderName { get; }
        /// <summary>Complete input converted archive hash.</summary>
        public string SourceArchiveSha256 { get; }
        /// <summary>Complete archive hash after the single private Shader addition.</summary>
        public string ArchiveSha256 { get; }
        /// <summary>Complete unchanged original Shader object hash.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Complete replayed private Shader object hash.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>Authenticated unchanged original MONO stage records, selectors, native layouts and program hashes.</summary>
        public OriginalPipelineRetainedMonoShadowCasterProof SourceProof { get; }
        /// <summary>Complete authenticated private binding names for the appended selected MONO stage layouts.</summary>
        public IReadOnlyList<PreviewRetainedMonoShadowBufferAlias> BufferAliases { get; }
        /// <summary>Appended vertex and pixel envelopes, after the entire unchanged converted program prefix.</summary>
        public IReadOnlyList<int> PrivateProgramIndices => Array.AsReadOnly(new[] { Report.OutputProgramCount, Report.OutputProgramCount + 1 });
        /// <summary>Exact hidden Texture3D property record hashes in sorted native append order.</summary>
        public IReadOnlyDictionary<string, string> TexturePropertySha256 { get; }
        /// <summary>Exact authenticated resource names; no name is inferred from an asset identity.</summary>
        public IReadOnlyList<string> TextureNames { get; }
        /// <summary>Every unchanged local Material owner and its entire serialized payload hash.</summary>
        public IReadOnlyDictionary<long, string> SourceMaterialSha256 { get; }
        /// <summary>Always false; private declarations do not prove native bindings or observed atlas contribution.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Independently replays the original report, selected pair, appended aliases and hidden properties against the exact artifact.</summary>
        /// <param name="artifactBytes">Exact archive returned by the creating artifact, before any projection.</param>
        /// <param name="exactReport">The same original report instance used by Create.</param>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Archive, source, owner, pair, property or whole-Shader lineage differs.</exception>
        public void ValidateArchive(byte[] artifactBytes, ShaderConversionReport exactReport)
        {
            if (artifactBytes == null || exactReport == null) throw new ArgumentNullException();
            Require(ReferenceEquals(Report, exactReport) && artifactBytes.Length >= 32 && artifactBytes.Length <= 512 * 1024 * 1024
                && PreviewCameraCaptureArtifact.Hash(artifactBytes) == ArchiveSha256,
                "Retained-MONO texture property receipt requires its exact report and complete private archive.");
            var metadata = PreviewMonoShaderContract.ReadRetainedMonoShadowMetadata(artifactBytes, Report,
                CameraPassIndex, PassIndex, SourceProof.SelectedFeatureStates);
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(artifactBytes, 256 * 1024 * 1024, 4096);
                int index = raw.FindIndex(member => member.Name == SerializedFile);
                Require(index >= 0, "Retained-MONO texture property source member is absent.");
                var bundle = manager.LoadBundleFile(new MemoryStream(artifactBytes, false), "retained-mono-texture-property-replay", true);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var original = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == ShaderPathId);
                var derived = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == DerivedShaderPathId);
                Require(PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, original)) == SourceShaderSha256
                    && PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, derived)) == DerivedShaderSha256,
                    "Retained-MONO texture property original or private Shader payload differs.");
                var owners = PreviewRetainedMonoTessellationShadowArtifact.ReadOwners(assets, manager, ShaderPathId);
                Require(owners.Count == SourceMaterialSha256.Count && owners.All(pair => SourceMaterialSha256.TryGetValue(pair.Key, out string hash)
                    && PreviewCameraCaptureArtifact.Hash(pair.Value) == hash), "Retained-MONO texture property complete original Material owner set differs.");
                byte[] replay = PreviewMonoShaderContract.BuildRetainedMonoShadowTextureProperties(manager.GetBaseField(assets, original),
                    metadata, Report, NativeShaderName, assets.file.Metadata.UnityVersion, assets.file.Header.Endianness, out var properties);
                Require(PreviewCameraCaptureArtifact.Hash(replay) == DerivedShaderSha256
                    && properties.Count == TexturePropertySha256.Count && properties.All(pair => TexturePropertySha256.TryGetValue(pair.Key, out string hash) && pair.Value == hash),
                    "Retained-MONO texture property whole-Shader and property lineage cannot independently replay.");
            }
            finally { manager.UnloadAll(); }
        }

        internal void ValidateSource(byte[] original, PreviewRetainedMonoShadowCasterSelection selection)
        {
            var contract = selection.CameraPasses.Contracts[0]; var proof = selection.SourceProof;
            Require(original != null && ReferenceEquals(Report, contract.Report) && contract.PassIndex == CameraPassIndex
                && PreviewCameraCaptureArtifact.Hash(original) == SourceArchiveSha256 && proof.PassIndex == PassIndex
                && selection.Metadata.SourceArchiveSha256 == SourceArchiveSha256
                && proof.OriginalPassSha256 == SourceProof.OriginalPassSha256
                && proof.Vertex.OriginalProgramIndex == SourceProof.Vertex.OriginalProgramIndex
                && proof.Pixel.OriginalProgramIndex == SourceProof.Pixel.OriginalProgramIndex
                && proof.Vertex.EnvelopeSha256 == SourceProof.Vertex.EnvelopeSha256 && proof.Vertex.RecordSha256 == SourceProof.Vertex.RecordSha256
                && proof.Pixel.EnvelopeSha256 == SourceProof.Pixel.EnvelopeSha256 && proof.Pixel.RecordSha256 == SourceProof.Pixel.RecordSha256
                && proof.SelectedGlobalKeywords.SequenceEqual(SourceProof.SelectedGlobalKeywords)
                && proof.SelectedLocalKeywords.SequenceEqual(SourceProof.SelectedLocalKeywords),
                "Retained-MONO texture property requires its exact source archive, camera family, report and selected original pair.");
        }
        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }

    /// <summary>Bounded archive adding one private Shader with isolated retained-MONO shadow buffers and hidden Texture3D inputs.</summary>
    /// <remarks>The private copy appends selected MONO records with layout-specific buffer names and the existing compatibility
    /// selector. Original objects, program prefixes, records, DXBC words, properties, passes and PPtrs stay unchanged. Appended
    /// envelopes change only the authenticated buffer names and selector. Native resource delivery requires separate verification.</remarks>
    public sealed class PreviewRetainedMonoShadowTexturePropertyArtifact
    {
        private readonly byte[] bytes;
        private PreviewRetainedMonoShadowTexturePropertyArtifact(byte[] bytes, PreviewRetainedMonoShadowTexturePropertyReceipt receipt)
        { this.bytes = bytes; Receipt = receipt; }
        /// <summary>Exact original/private Shader, source pair, buffer aliases, property and Material owner lineage.</summary>
        public PreviewRetainedMonoShadowTexturePropertyReceipt Receipt { get; }
        /// <summary>Complete original archive hash.</summary>
        public string OriginalSha256 => Receipt.SourceArchiveSha256;
        /// <summary>Complete private artifact archive hash.</summary>
        public string Sha256 => Receipt.ArchiveSha256;
        /// <summary>Returns an independent caller-owned copy of the archive.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();

        /// <summary>Isolates external native buffer bindings and exposes hidden Texture3D inputs for an authenticated retained MONO directional shadow pair.</summary>
        /// <param name="convertedBytes">Exact converted archive retaining all original Shader and local Material objects.</param>
        /// <param name="report">Exact original source-control report instance.</param>
        /// <param name="cameraPassIndex">Explicit source-control camera pass authenticating the owner family.</param>
        /// <param name="shadowPassIndex">Explicit unchanged original ShadowCaster pass.</param>
        /// <param name="featureStates">Complete selected original shadow feature domain.</param>
        /// <returns>A new bounded archive with exactly one private Shader and a complete replay receipt.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">Bounds, source/report, owner, resource, property or preservation disagrees.</exception>
        /// <exception cref="NotSupportedException">The original pair or native input shape is unsupported.</exception>
        public static PreviewRetainedMonoShadowTexturePropertyArtifact Create(byte[] convertedBytes, ShaderConversionReport report,
            int cameraPassIndex, int shadowPassIndex, IReadOnlyDictionary<string, bool> featureStates)
        {
            if (convertedBytes == null || report == null || featureStates == null) throw new ArgumentNullException();
            Require(convertedBytes.Length >= 32 && convertedBytes.Length <= 512 * 1024 * 1024, "Retained-MONO texture property archive exceeds its byte bound.");
            var source = (byte[])convertedBytes.Clone(); string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            var metadata = PreviewMonoShaderContract.ReadRetainedMonoShadowMetadata(source, report, cameraPassIndex, shadowPassIndex, featureStates);
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                int index = raw.FindIndex(member => member.Name == report.SerializedFile);
                Require(index >= 0, "Retained-MONO texture property report member is absent.");
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "retained-mono-texture-property-input", true);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var expected = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                var tree = manager.GetBaseField(assets, info);
                Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(expected[info.PathId]), "Retained-MONO texture property source Shader cannot round-trip exactly.");
                var owners = PreviewRetainedMonoTessellationShadowArtifact.ReadOwners(assets, manager, info.PathId);
                PreviewMonoShaderContract.RequireRetainedMonoShadowTexturePropertyOwners(owners.Keys.Select(id => manager.GetBaseField(assets,
                    assets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == id))).ToArray(), metadata);
                long derivedId = long.MinValue;
                while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                string nativeName = "Hidden/ShaderConversionPreview/RetainedMonoShadowTexture/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                    sourceHash + "\n" + report.SerializedFile + "\n" + report.ShaderPathId.ToString(CultureInfo.InvariantCulture)
                    + "\n" + cameraPassIndex.ToString(CultureInfo.InvariantCulture) + "\n" + shadowPassIndex.ToString(CultureInfo.InvariantCulture)
                    + "\n" + metadata.Proof.Vertex.EnvelopeSha256 + "\n" + metadata.Proof.Pixel.EnvelopeSha256 + "\nshadow-cb-alias-v1"));
                Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == nativeName),
                    "Retained-MONO texture property private integrity name already exists.");
                byte[] payload = PreviewMonoShaderContract.BuildRetainedMonoShadowTextureProperties(tree, metadata, report,
                    nativeName, assets.file.Metadata.UnityVersion, assets.file.Header.Endianness, out var properties);
                var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                    ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                added.SetNewData(payload); assets.file.AssetInfos.Add(added); expected.Add(derivedId, payload);
                using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                byte[] output = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "retained-mono-texture-property-output", true);
                var result = manager.LoadAssetsFileFromBundle(reopened, index, false);
                Require(result.file.AssetInfos.Count == expected.Count, "Retained-MONO texture property changes object count outside its one addition.");
                foreach (var item in result.file.AssetInfos)
                    Require(expected.TryGetValue(item.PathId, out var value) && PreviewNativeSchedulingArtifact.ReadObject(result.file, item).SequenceEqual(value),
                        "Retained-MONO texture property changes an original object or unexpected payload.");
                var receipt = new PreviewRetainedMonoShadowTexturePropertyReceipt(report, cameraPassIndex, derivedId, nativeName,
                    sourceHash, PreviewCameraCaptureArtifact.Hash(output), PreviewCameraCaptureArtifact.Hash(expected[info.PathId]),
                    PreviewCameraCaptureArtifact.Hash(payload), metadata.Proof, properties, owners.ToDictionary(pair => pair.Key, pair => PreviewCameraCaptureArtifact.Hash(pair.Value)));
                return new PreviewRetainedMonoShadowTexturePropertyArtifact(output, receipt);
            }
            finally { manager.UnloadAll(); }
        }
        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static string[] RetainedMonoShadowTexturePropertyNames(PreviewRetainedMonoShadowMetadata metadata)
        {
            var textures = metadata.Textures.Where(texture => texture.UnityDimension == 3 && !metadata.AuthoredTextures.Contains(texture.BindingName)).ToArray();
            Require(textures.Length != 0 && textures.All(texture => texture.BindingName == "_DitherMaskLOD"),
                "Retained-MONO texture property requires an authenticated unexposed Texture3D obligation with an existing native producer.");
            return textures.Select(texture => texture.BindingName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }
        internal static void RequireRetainedMonoShadowTexturePropertyOwners(AssetTypeValueField[] owners, PreviewRetainedMonoShadowMetadata metadata)
            => RequireStoredUnexposedInputAbsence(owners, new HashSet<string>(RetainedMonoShadowTexturePropertyNames(metadata), StringComparer.Ordinal));

        internal static byte[] BuildRetainedMonoShadowTextureProperties(AssetTypeValueField original, PreviewRetainedMonoShadowMetadata metadata,
            ShaderConversionReport report, string nativeName, string version, bool bigEndian, out Dictionary<string, string> addedProperties)
        {
            metadata.Proof.Validate(original, report);
            var names = RetainedMonoShadowTexturePropertyNames(metadata); var derived = original.Clone();
            derived["m_Name"].AsString = nativeName;
            var parsed = Get(derived, "m_ParsedForm"); Get(parsed, "m_Name").AsString = nativeName;
            var field = Get(Get(parsed, "m_PropInfo"), "m_Props"); var properties = field.TemplateField.IsArray ? field : Get(field, "Array");
            var sourceField = Get(Get(Get(original, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var sourceProperties = sourceField.TemplateField.IsArray ? sourceField : Get(sourceField, "Array");
            addedProperties = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                var property = PreviewNamedGlobalTexturePropertyArtifact.CreateHiddenTextureProperty(properties, name, 3);
                properties.Children.Add(property); addedProperties.Add(name, PreviewCameraCaptureArtifact.Hash(property.WriteToByteArray(bigEndian)));
            }
            properties.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(properties.Children.Count));
            var restorePrograms = AppendRetainedShadowAliasPrograms(original, derived, metadata, report, version);
            byte[] result = derived.WriteToByteArray(bigEndian);
            restorePrograms();
            derived["m_Name"].AsString = original["m_Name"].AsString; Get(parsed, "m_Name").AsString = Get(Get(original, "m_ParsedForm"), "m_Name").AsString;
            properties.Children = sourceProperties.Children; properties.Value = sourceProperties.Value;
            Require(derived.WriteToByteArray(bigEndian).SequenceEqual(original.WriteToByteArray(bigEndian)),
                "Retained-MONO private binding copy changes unrelated source Shader bytes.");
            return result;
        }
    }
}
