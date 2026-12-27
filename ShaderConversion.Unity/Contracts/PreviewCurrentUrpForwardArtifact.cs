using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    /// <summary>A separately owned current-URP forward archive, with complete source and derivative Shader identity.</summary>
    /// <remarks>This explicit opt-in changes recognized engine input bindings and fade code in selected appended occurrences.
    /// It does not change the source archive, original program prefix, stored Materials, other objects or unselected passes.</remarks>
    public sealed class PreviewCurrentUrpForwardArtifact
    {
        private readonly PreparationArchive archive, source;
        private readonly string sourceSha256, sha256;
        internal readonly CurrentUrpForwardAdapterProof Proof;
        internal readonly bool UsesStructuralCameraTime;
        internal readonly ShaderConversionReport Report;
        internal readonly AssetTypeValueField PrivateTree, SourceRasterState;
        internal readonly IReadOnlyList<string> SourceShaderProperties, SourceKeywordDomain;
        /// <summary>Appended private camera Shader ID. All existing IDs and objects are unchanged.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>Distinct native Shader name of the execution projection.</summary>
        public string PrivateShaderName { get; }
        /// <summary>Exact projected Shader payload hash.</summary>
        public string PrivateShaderSha256 { get; }
        private PreviewCurrentUrpForwardArtifact(PreparationArchive archive, PreparationArchive source, ShaderConversionReport report, CurrentUrpForwardAdapterProof proof,
            AssetTypeValueField projected, AssetTypeValueField sourceTree, long privateId, bool bigEndian)
        { this.archive = archive; this.source = archive.IsUnpacked ? source : null; Report = report; Proof = proof; PrivateTree = projected; PrivateShaderPathId = privateId;
            // The structural proof admits only the time-only Camera128 layout.
            // Some otherwise identical lit variants do not have this bank at all.
            UsesStructuralCameraTime = proof.UsesStructuralMaterialUnshadowedInputs
                && proof.StructuralMaterialNativeInputs.Contains("_Time");
            if (!proof.MatchesSourcePayload(sourceTree.WriteToByteArray(false)))
                throw new InvalidDataException("Current forward lost its complete source projection identity.");
            (SourceShaderProperties, SourceKeywordDomain, SourceRasterState) = ReadCurrentForwardSourceInputs(sourceTree, projected, proof.PassIndex);
            PrivateShaderName = Get(Get(projected, "m_ParsedForm"), "m_Name").AsString;
            PrivateShaderSha256 = PreviewCameraCaptureArtifact.Hash(projected.WriteToByteArray(bigEndian));
            if (!archive.IsUnpacked) { sourceSha256 = source.Sha256; sha256 = archive.Sha256; } }
        /// <summary>The complete source archive hash.</summary>
        public string SourceSha256 => sourceSha256 ?? source.Sha256;
        /// <summary>The complete private derivative archive hash.</summary>
        public string Sha256 => sha256 ?? archive.Sha256;
        /// <summary>Returns independent bytes for the exact derivative that must be loaded by the owning getter.</summary>
        public byte[] CopyBytes() => (byte[])Snapshot.Clone();
        /// <summary>Returns the explicit current-engine family for native objects loaded from these exact bytes.</summary>
        public PreviewCurrentUrpForwardFamily ReadMaterialFamily() => new PreviewCurrentUrpForwardFamily(this);
        /// <summary>True for the separately qualified structural camera-only, unshadowed current-engine route.</summary>
        public bool UsesStructuralUnshadowedInputs => Proof.UsesStructuralUnshadowedInputs;
        /// <summary>True only for the distinct authored-Material structural input proof.</summary>
        public bool UsesStructuralMaterialUnshadowedInputs => Proof.UsesStructuralMaterialUnshadowedInputs;
        /// <summary>True for an independently qualified current directional/SH/reflection camera route with no shadow demand.</summary>
        public bool UsesUnshadowedCurrentInputs => Proof.UsesUnshadowedCurrentInputs;
        /// <summary>True only for the distinct intrinsic MONO Standard replay route.</summary>
        public bool UsesMonoStandardUnshadowedInputs => Proof.UsesMonoStandardUnshadowedInputs;
        internal byte[] Snapshot => archive.Packed;
        internal PreparationArchive Archive => archive;
        internal void AccountForStorage(Action<byte[]> add)
        {
            archive.AccountForStorage(add);
            if (archive.IsUnpacked) source.AccountForStorage(add);
        }

        /// <summary>Creates an explicit current-URP derivative for one source-replayed ForwardBase pass.</summary>
        /// <param name="sourceBytes">Immutable converted archive retaining all original payloads.</param>
        /// <param name="report">Exact report associated with the unchanged source artifact.</param>
        /// <param name="passIndex">Selected original primary-subshader ForwardBase pass.</param>
        /// <returns>A private derivative; this performs no native loading or admission.</returns>
        /// <exception cref="InvalidDataException">The archive, source replay, ownership or byte preservation differs.</exception>
        /// <exception cref="NotSupportedException">The engine expression or input cohort is outside this adapter.</exception>
        public static PreviewCurrentUrpForwardArtifact Create(byte[] sourceBytes, ShaderConversionReport report, int passIndex)
            => CreateCore(sourceBytes, report, passIndex, CurrentForwardSource.OriginalSpi);

        /// <summary>Creates a separately replayed unshadowed Original-SPI directional/SH camera role.</summary>
        /// <remarks>Original objects and programs remain intact. Shadow, extra-light, proxy and native frame requirements stay separate.</remarks>
        public static PreviewCurrentUrpForwardArtifact CreateOriginalSpiUnshadowed(byte[] sourceBytes, ShaderConversionReport report, int passIndex)
            => CreateCore(sourceBytes, report, passIndex, CurrentForwardSource.OriginalSpiUnshadowed);

        /// <summary>Creates an explicit unshadowed current-engine derivative from a complete structural Standard-layout receipt.</summary>
        /// <remarks>Requires actual realtime directional/SH/reflection providers and no affecting caster or receiver shadow demand.
        /// Original native-lighting, fallback, additional-light, shadow and other-role requirements remain unfulfilled.</remarks>
        public static PreviewCurrentUrpForwardArtifact CreateStructuralUnshadowed(byte[] sourceBytes, ShaderConversionReport report, int passIndex)
            => CreateCore(sourceBytes, report, passIndex, CurrentForwardSource.Structural);

        /// <summary>Creates a distinct unshadowed current-engine derivative using exact intrinsic MONO Standard replay.</summary>
        /// <remarks>Preserves every original object/report/pass and makes no original compressed-source identity or historical native-input claim.</remarks>
        public static PreviewCurrentUrpForwardArtifact CreateMonoStandardUnshadowed(byte[] sourceBytes, ShaderConversionReport report, int passIndex)
            => CreateCore(sourceBytes, report, passIndex, CurrentForwardSource.MonoStandard);

        /// <summary>Creates a current directional/SH/reflection derivative from proved authored Material fields and native engine expressions.</summary>
        /// <remarks>The Standard layout contract is separate. Actual additional lights, shadows or proxy-volume demand
        /// remain held, and source objects, reports and unselected roles are preserved.</remarks>
        public static PreviewCurrentUrpForwardArtifact CreateStructuralMaterialUnshadowed(byte[] sourceBytes, ShaderConversionReport report, int passIndex)
            => CreateCore(sourceBytes, report, passIndex, CurrentForwardSource.StructuralMaterial);

        internal enum CurrentForwardSource { OriginalSpi, Structural, MonoStandard, StructuralMaterial, OriginalSpiUnshadowed, TypedMono }
        internal static PreviewCurrentUrpForwardArtifact CreateOriginalSpiForwardBase(PreparationArchive sourceBytes, ShaderConversionReport report)
            => CreateCore(sourceBytes, report, null, CurrentForwardSource.OriginalSpi);
        internal static PreviewCurrentUrpForwardArtifact CreateOriginalSpiUnshadowedForwardBase(PreparationArchive sourceBytes, ShaderConversionReport report)
            => CreateCore(sourceBytes, report, null, CurrentForwardSource.OriginalSpiUnshadowed);

        internal static PreviewCurrentUrpForwardArtifact CreateCore(PreparationArchive sourceBytes, ShaderConversionReport report, int? passIndex, CurrentForwardSource source)
        {
            CurrentUrpForwardAdapterProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(sourceBytes, report, (tree, version) =>
            {
                if (!passIndex.HasValue)
                {
                    var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                    var candidates = passes.Select((pass, index) => new { pass, index }).Where(item => Number(item.pass, "m_Type") == 0
                        && Items(Get(Get(item.pass, "m_State"), "m_Tags"), "tags").Any(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                            && Get(tag, "second").AsString.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase))).ToArray();
                    Require(candidates.Length == 1, "Current URP counterpart requires one exact authored primary ForwardBase pass.");
                    passIndex = candidates[0].index;
                }
                switch (source)
                {
                    case CurrentForwardSource.OriginalSpiUnshadowed:
                        proof = CurrentUrpForwardAdapterProof.CreateOriginalSpiUnshadowed(tree, report, version, passIndex.Value); break;
                    case CurrentForwardSource.Structural:
                        proof = CurrentUrpForwardAdapterProof.CreateStructuralUnshadowed(tree, report, version, passIndex.Value); break;
                    case CurrentForwardSource.TypedMono:
                        proof = CurrentUrpForwardAdapterProof.CreateTypedMonoUnshadowed(tree, report, version); break;
                    case CurrentForwardSource.MonoStandard:
                        proof = CurrentUrpForwardAdapterProof.CreateMonoStandardUnshadowed(tree, report, version, passIndex.Value); break;
                    case CurrentForwardSource.StructuralMaterial:
                        proof = CurrentUrpForwardAdapterProof.CreateStructuralMaterialUnshadowed(tree, report, version, passIndex.Value); break;
                    default:
                        proof = CurrentUrpForwardAdapterProof.Create(tree, report, version, passIndex.Value); break;
                }
                // The factory has already replayed the source. Check the exact copy used for projection.
                var adapted = proof.CopyAdaptedTree();
                proof.ValidateAdaptedTreeIdentity(adapted);
                return Project(adapted, proof);
            });
            return new PreviewCurrentUrpForwardArtifact(projection.Archive, projection.Source, report, proof,
                projection.PrivateTree, projection.SourceTree, projection.PrivateId, projection.BigEndian);
        }
        internal const string CameraTag = "ShaderConversionCurrentUrpForward";
        internal const string BloomCameraTag = "ShaderConversionCurrentUrpBloomFog";
        private static AssetTypeValueField Project(AssetTypeValueField adapted, CurrentUrpForwardAdapterProof proof)
        {
            // Projection is an independently named execution object after complete-tree replay.
            // The archive retains the entire original Shader and its other roles byte-for-byte.
            var result = adapted.Clone(); var form = Get(result, "m_ParsedForm");
            var sub = Items(form, "m_SubShaders")[0].Clone(); var pass = Items(sub, "m_Passes")[proof.PassIndex].Clone();
            foreach (string stage in new[] { "progVertex", "progFragment" })
                SetArray(Get(Get(pass, stage), "m_SubPrograms"), Items(Get(pass, stage), "m_SubPrograms")
                    .Where(record => stage == "progVertex" ? proof.ContainsVertexProgram(Number(record, "m_BlobIndex"))
                        : proof.ContainsPixelProgram(Number(record, "m_BlobIndex"))).ToArray());
            if (proof.UsesTypedMonoInputs) Get(pass, "m_HasInstancingVariant").AsBool = false;
            string cameraTag = proof.UsesCurrentBloomFog ? BloomCameraTag : CameraTag;
            var state = Get(pass, "m_State"); Get(state, "m_Name").AsString = cameraTag;
            Get(Items(Get(state, "m_Tags"), "tags").Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)), "second").AsString = cameraTag;
            SetArray(Get(sub, "m_Passes"), new[] { pass }); SetArray(Get(form, "m_SubShaders"), new[] { sub });
            string name = "Hidden/ShaderConversion/CurrentUrpForward/" + proof.AdaptedShaderSha256;
            Get(result, "m_Name").AsString = name; Get(form, "m_Name").AsString = name;
            Get(form, "m_FallbackName").AsString = "";
            if (proof.UsesCurrentBloomFog)
            {
                var propertyField = Get(Get(form, "m_PropInfo"), "m_Props");
                var properties = propertyField.TemplateField.IsArray ? propertyField : Get(propertyField, "Array");
                properties.Children.Add(PreviewNamedGlobalTexturePropertyArtifact.CreateHiddenTextureProperty(
                    properties, CurrentUrpForwardAdapterProof.BloomTextureName, 2));
                properties.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(properties.Children.Count));
            }
            return result;
        }
        private static void SetArray(AssetTypeValueField field, IEnumerable<AssetTypeValueField> values)
        {
            var array = field.TemplateField.IsArray ? field : Get(field, "Array");
            array.Children = values.ToList(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
        }
    }
}
