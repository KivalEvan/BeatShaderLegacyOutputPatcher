using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    /// <summary>Exact converted Shader metadata for the explicit controlled preview route. This is not production admission.</summary>
    public sealed partial class PreviewMonoShaderContract
    {
        internal sealed class Field
        {
            internal string Name;
            internal int Offset, Components, Rows, Count, Type, ArraySize;
            internal bool UnconsumedVarying;
            internal bool UnreadByProgram;
            internal bool RequiresUnreadProof;
            internal string Key => Name + ":" + Offset + ":" + Components + ":" + Rows + ":" + Count + ":" + Type;
        }
        internal sealed class Buffer
        {
            internal string Name;
            internal int Bytes;
            internal int CommonBytes;
            internal Field[] Fields;
            internal HashSet<string> RequiredKeywords;
            internal bool DeferredOriginalInstancing;
            internal bool MergedDeclaredExtents;
        }
        internal sealed class TextureInput
        {
            internal string Name;
            internal int Dimension;
            internal int SerializedPropertyType, SerializedDefaultDimension;
            internal string SerializedDefaultName;
            internal bool OptionalNativeGlobal;
            internal OptionalAudioFloatTextureProof OptionalAudioFloatTexture;
            internal string OptionalAudioFloatTextureRejection;
            internal long[] StoredNullMaterialOwners;
            internal long[] StoredNullMaterialOwnerCandidates;
            internal HashSet<string> RequiredKeywords;
            internal CameraDepthArraySourceLayout CurrentCameraArrayDepth;
            internal CameraArrayResourceDepthProof CurrentCameraArrayResourceDepth;
            internal bool UsesCurrentCameraArrayDepth => CurrentCameraArrayDepth != null || CurrentCameraArrayResourceDepth != null;
            internal CaptureArrayDepthProof CurrentCaptureArrayDepth;
        }
        internal Buffer[] Buffers;
        internal TextureInput[] Textures;
        internal long[] StoredMaterialOwners;
        internal PreviewNativeSkinnedReadProof NativeSkinned176ReadProof;
        internal int[] Channels;
        internal PreviewLegacyParticleChannels LegacyParticleChannels;
        internal IReadOnlyDictionary<int, PreviewVertexInputLivenessProof.Evidence> UnconsumedVertexInputs;
        internal string[] DeferredRequirements;
        internal string[] StateProperties;
        internal int PrimaryPassCount;
        internal int[] SerializedPassTypes;
        internal int[] AuthoredSubshaderPassCounts;
        internal string[] RequiredViewerKeywords;
        internal bool SelectedStaticShadowOrLightmap;
        internal bool HasNonInstancedViewer;
        internal bool TriangleGeometryStage;
        internal bool OriginalSpsView;
        internal bool LegacyParticleArrayDepth, LegacyParticleArrayDepthUnexposed;
        internal PreviewCameraCapturePlan Capture;
        internal int[] CaptureVertexPrograms, CapturePixelPrograms;
        internal bool Original2021DiagnosticView;
        internal Preview2021VertexCameraProof VertexCamera;
        internal Preview2021VertexCameraOwner VertexCameraOwner;
        internal bool CurrentCameraViewport0Diagnostic;
        internal bool SinglePassNativeInputs;
        internal bool NativeBillboardBodyTrailFamily;
        internal enum NativeMaterialGroup { None, CubemapHdr80, StarNest240, Panoramic112, StarNest224, FloatGlobals, TypedGlobals, OriginalSpsGlobals, AuthoredGroups, OriginalSpiGlobals, CubemapHdr96 }
        internal NativeMaterialGroup NativeMaterialGlobals;
        internal bool NativeMaterialGlobalsDiagnostic => NativeMaterialGlobals != NativeMaterialGroup.None;
        internal PreviewMaterialPassSelection MaterialPassSelection;
        internal bool RequiresSingleViewDiagnostic => Capture != null || MaterialPassSelection != null || SinglePassNativeInputs || NativeMaterialGlobalsDiagnostic || OriginalSpsView || Original2021DiagnosticView;
        internal bool RequiresSingleViewCamera => CurrentCameraViewport0Diagnostic || Capture?.RequiresSingleViewCamera == true;

        private PreviewMonoShaderContract() { }
        /// <summary>The original converted report associated with the exact serialized member and signed Shader PathID.</summary>
        public ShaderConversionReport Report { get; private set; }
        /// <summary>The preview artifact's ordinary-pass index, after any CameraCapture derivative mapping. Registration separately qualifies the actual native index if editor-only passes were omitted.</summary>
        public int PassIndex { get; private set; }
        /// <summary>Exact viewer LightMode, or empty for an untagged authored pass.</summary>
        public string LightMode { get; private set; }
        /// <summary>Exact authored fallback declaration. Appended native fallback subshaders remain unexecuted by this preview.</summary>
        public string AuthoredFallback { get; private set; }
        /// <summary>True for a preserved original SPS view layout serviced by current native camera views and diagnostic inputs. Original native producers remain unfulfilled.</summary>
        public bool UsesOriginalSpsViewLayout => OriginalSpsView;
        /// <summary>True for report-bound original 2021 source addresses serviced by explicit current camera/material inputs. Original producers, full buffer bits and dispatch remain unfulfilled.</summary>
        public bool UsesOriginal2021DiagnosticViewLayout => Original2021DiagnosticView;
        /// <summary>True for a source-bound depth-array sample with proved physical-eye ownership; current two-eye depth, camera inputs and lifetime require a separate renderer owner.</summary>
        public bool RequiresCurrentCameraArrayDepth
        {
            get
            {
                foreach (var input in Textures)
                    if (input.UsesCurrentCameraArrayDepth || input.CurrentCaptureArrayDepth != null) return true;
                return false;
            }
        }
        /// <summary>True for a proved legacy depth-array resource without authored overrides; native delivery still requires its exact stored Material owner and a qualified particle or static renderer route.</summary>
        public bool UsesLegacyParticleArrayDepthLayout => LegacyParticleArrayDepth && LegacyParticleArrayDepthUnexposed;
        /// <summary>True when this exact converted pass has the metadata profile used by the existing native particle camera-body route.</summary>
        /// <remarks>This checks pass, non-instanced viewer, and native draw-prefix metadata only. Registration still validates the original renderer mode, complete Material slots, streams, inputs, state, and lifetime.</remarks>
        public bool HasNativeParticleCameraPassProfile => PreviewNativeParticleProfiles.CameraPass(this);
        /// <summary>True when this exact selected pass maps the original Mesh Normal channel.</summary>
        public bool RequiresOriginalNormalChannel => Channels.Contains(1);
        /// <summary>Declared native binding names; inactive original instance banks remain unbound.</summary>
        public IReadOnlyList<string> BufferNames => Array.AsReadOnly(Buffers.Select(b => b.Name).ToArray());
        /// <summary>Preserved capture, shadow and other requirements that this viewer-only route does not implement.</summary>
        public IReadOnlyList<string> UnfulfilledRequirements => Array.AsReadOnly(DeferredRequirements);

        /// <summary>Reads one report's exact converted object from a bundle artifact without loading Unity assets.</summary>
        /// <param name="convertedArtifactBytes">Verified converted consumer or shared artifact, stable for this synchronous call.</param>
        /// <param name="report">Its backend report, with exact SerializedFile and signed ShaderPathId; unchanged shaders have no contract.</param>
        /// <returns>An immutable layout snapshot independent of the supplied byte array.</returns>
        /// <exception cref="InvalidDataException">The member, object, schema or converted selector metadata disagrees.</exception>
        /// <exception cref="NotSupportedException">There is no single supported viewer pass, or the layout requires unsupported input services.</exception>
        /// <remarks>The caller establishes report membership in its conversion and native Shader identity through exact object getters.
        /// Names, hashes and asset load order never select a family. Original-2021 default-texture diagnostics require native Materials
        /// loaded from this report member; every stored local Shader owner must have a null or absent assignment for that texture.
        /// A sole ordinary primary Always pass additionally requires its exact routing requirement, complete structural occurrences
        /// and byte-exact regeneration of all retained/added vertex-fragment programs. Capture and multipass routes remain separate.
        /// Complete structural occurrences may additionally certify fixed native176 matrix reads in the selected vertex/geometry/fragment cohort.
        /// The generic original-SPS reader cannot supply original-SPI companion instance-bank producers;
        /// those auxiliary descriptors are not original-SPS added-stage associations. Authenticated native-MONO cohorts remain separate.
        /// Renderer ownership and absence of native Material buffer overrides remain separate runtime requirements.
        /// This reader does not validate a whole-conversion receipt or authorize native loading.</remarks>
        public static PreviewMonoShaderContract Read(byte[] convertedArtifactBytes, ShaderConversionReport report)
        {
            if (convertedArtifactBytes == null) throw new ArgumentNullException(nameof(convertedArtifactBytes));
            if (report == null) throw new ArgumentNullException(nameof(report));
            RequireDiagnosticBufferViews(report);
            if (string.IsNullOrEmpty(report.SerializedFile) || report.StageConversions.Count == 0
                || !report.StageConversions.Any(s => s.Stage == "Vertex" && s.StereoInstancing))
                throw new NotSupportedException("A metadata-driven converted MONO/SPI report with exact serialized identity is required.");
            if (convertedArtifactBytes.Length < 32 || convertedArtifactBytes.Length > 512 * 1024 * 1024)
                throw new InvalidDataException("Converted preview artifact exceeds the bounded input profile.");
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(convertedArtifactBytes, false), "preview-contract.bundle", true);
                int index = -1;
                for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
                    if (bundle.file.GetFileName(i) == report.SerializedFile)
                    { Require(index < 0, "Duplicate report member."); index = i; }
                Require(index >= 0, "Report serialized member is absent from this converted artifact: " + report.SerializedFile);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                Require(assets.file.Metadata.TypeTreeEnabled, "Exact converted Shader type trees are required.");
                var info = assets.file.GetAssetsOfType(AssetClassID.Shader).SingleOrDefault(i => i.PathId == report.ShaderPathId);
                Require(info != null, "The report's exact Shader object is absent from this artifact.");
                var tree = manager.ReadObjectTree(assets, info);
                var schema = ReadSerializationSchema(tree);
                bool legacyKeywords = !schema.HasLocalKeywordArrays && !schema.IsPlayer;
                bool player2021 = schema.IsPlayer;
                if (player2021 && assets.file.Metadata.UnityVersion != "2021.3.16f1"
                    && !AllowsStructuralPlayerFeatureRead(tree, report, schema))
                    throw new NotSupportedException("The original-player runtime input contract still requires its verified 2021.3.16f1 source version.");
                bool soleAlways = !player2021 && QualifySoleAlwaysCameraPass(tree, report, assets);
                var contract = player2021 ? ReadPlayerTree(tree, report) : ReadTree(tree, report, legacyKeywords, soleAlwaysCameraPass: soleAlways);
                if (contract.TriangleGeometryStage && report.StructuralStageOccurrences?.FormatVersion == 1)
                {
                    var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false);
                    var programs = layout.TargetPrograms.ToArray();
                    var occurrences = ReadStructuralStageOccurrences(tree, assets, report, programs);
                    var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[contract.PassIndex];
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    var selected = new[] { "progVertex", "progGeometry", "progFragment" }.ToDictionary(stage => stage,
                        stage => Items(Get(pass, stage), "m_SubPrograms")
                            .Where(record => occurrences.Expected(report, contract.PassIndex, stage).Contains(Number(record, "m_BlobIndex"))).ToArray());
                    contract.NativeSkinned176ReadProof = PreviewUnconsumedVaryingProof.NativeSkinned176(tree, report,
                        contract.PassIndex, names, selected, contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerDraw"),
                        schema.EntrySize, schema.IsPlayer, occurrences);
                }
                contract.LegacyParticleChannels = PreviewLegacyParticleChannels.TryRead(tree, report, contract, assets.file.Metadata.UnityVersion);
                if (player2021 && contract.Original2021DiagnosticView) ReadStoredNullTextureOwners(contract, tree, assets, manager);
                ReadNativeLineTextureDefaults(contract, tree, assets, manager);
                ReadNativeTextureTexelSizeDefaults(contract, tree, assets, manager);
                if (contract.LegacyParticleArrayDepth) ReadLegacyArrayDepthOwners(contract, tree, assets, manager);
                ReadOptionalNativeGlobalTextures(contract, tree, assets, manager);
                return contract;
            }
            finally { manager.UnloadAll(); }
        }

        /// <summary>Reads an explicit material-dependent camera-pass family without loading native assets. Default Read remains single-pass.</summary>
        /// <remarks>Exact converted report identity is required. This diagnostic profile accepts verified global/local-keyword serialization shapes; native Material selection and input validation are deferred until Resolve.</remarks>
        public static PreviewMaterialPassFamily ReadMaterialCameraPassFamily(byte[] convertedArtifactBytes, ShaderConversionReport report)
            => ReadMaterialCameraPassFamily(convertedArtifactBytes, report, null);

        internal static PreviewMaterialPassFamily ReadMaterialCameraPassFamily(byte[] convertedArtifactBytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            return WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                bool legacyKeywords = UsesLegacyKeywordSchema(tree);
                var parsed = Get(tree, "m_ParsedForm"); var passes = Items(Items(parsed, "m_SubShaders")[0], "m_Passes");
                var passIndices = new List<int>(); var keywordSets = new List<HashSet<string>>();
                var passKeywordSets = new Dictionary<int, HashSet<string>[]>();
                for (int index = 0; index < passes.Count; index++)
                {
                    var pass = passes[index]; if (Number(pass, "m_Type") != 0) continue;
                    var names = Items(pass, "m_NameIndices").ToDictionary(n => (long)Number(n, "second"), n => Get(n, "first").AsString);
                    string mode = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags").Where(t => Get(t, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(t => Get(t, "second").AsString).SingleOrDefault() ?? "";
                    if (mode != "" && !mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) && !mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)) continue;
                    var stages = new[] { "progVertex", "progFragment" }.Select(stage => Items(Get(pass, stage), "m_SubPrograms")
                        .Select(record => new HashSet<string>(Keywords(record, names, legacyKeywords), StringComparer.Ordinal))
                        .Where(keys => keys.Contains(SupportContract.Keyword) && keys.Contains("STEREO_INSTANCING_ON")).ToArray()).ToArray();
                    if (stages.Any(records => records.Length == 0)) continue;
                    var passKeywords = stages.SelectMany(records => records).ToArray();
                    passIndices.Add(index); keywordSets.AddRange(passKeywords); passKeywordSets.Add(index, passKeywords);
                }
                Require(passIndices.Count > 1 && passIndices.Count <= 8, "An explicit family requires two to eight complete converted camera passes.");
                var common = new HashSet<string>(keywordSets[0], StringComparer.Ordinal);
                foreach (var keys in keywordSets) common.IntersectWith(keys);
                var features = keywordSets.SelectMany(keys => keys).Distinct(StringComparer.Ordinal).Where(k => !common.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                Require(features.Length <= 16 && !features.Any(k => k == "INSTANCING_ON" || k == "PROCEDURAL_INSTANCING_ON" || k == "DOTS_INSTANCING_ON"),
                    "Material camera-pass families do not provide instanced selector layouts.");
                var unexposedInputs = new HashSet<string>(StringComparer.Ordinal);
                var declaredProperties = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props").Select(p => Get(p, "m_Name").AsString), StringComparer.Ordinal);
                // Passes can have different keyword domains. Validate observed cohorts only
                // against their own pass; Resolve still checks the effective native selectors.
                foreach (var index in passIndices)
                foreach (var cohort in passKeywordSets[index].Select(keys => features.ToDictionary(k => k, keys.Contains, StringComparer.Ordinal))
                    .GroupBy(state => string.Join(";", features.Select(k => state[k] ? "1" : "0"))).Select(group => group.First()))
                {
                    var contract = ReadTree(tree, report, legacyKeywords, index, cohort);
                    foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name).Concat(contract.Textures.Select(texture => texture.Name)))
                        if (!declaredProperties.Contains(name)) unexposedInputs.Add(name);
                }
                var sourceMaterials = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.ReadObjectTree(assets, info))
                    .Where(material => Number(Get(material, "m_Shader"), "m_FileID") == 0 && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                RequireStoredUnexposedInputAbsence(sourceMaterials, unexposedInputs);
                return new PreviewMaterialPassFamily(convertedArtifactBytes, report, passIndices.ToArray(), features, unexposedInputs.ToArray(), snapshot: snapshot);
            });
        }

        /// <summary>Reads the exact structural single-ForwardBase1120-byte native-input profile for an explicit FPFC Material diagnostic. Default Read remains unchanged.</summary>
        /// <remarks>The report must describe the complete20-program source cohort. Every stored local Material owner must have no saved value for an unexposed compiled input. Resolve selects current native Material keywords; actual globals/resources, original providers and full source bits remain unqualified. Unknown profiles or saved inputs reject.</remarks>
        public static PreviewMaterialPassFamily ReadSinglePassNativeInputFamily(byte[] convertedArtifactBytes, ShaderConversionReport report)
            => ReadSinglePassNativeInputFamily(convertedArtifactBytes, report, null);

        internal static PreviewMaterialPassFamily ReadSinglePassNativeInputFamily(byte[] convertedArtifactBytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            return WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                Require(assets.file.Metadata.UnityVersion == "2019.3.15f1" && report.OriginalProgramCount == 20 && report.OutputProgramCount == 40 && report.StageConversions.Count == 20, "The single-pass native-input diagnostic requires its exact complete2019.3 report.");
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1, "The single-pass native-input diagnostic requires complete authored ownership.");
                var pass = Items(subs[0], "m_Passes")[0];
                var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags").Where(t => Get(t,"first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Get(t,"second").AsString).ToArray();
                Require(Number(pass,"m_Type") == 0 && Number(pass,"m_ProgramMask") == 6 && modes.Length == 1 && modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) && !Get(pass,"m_HasProceduralInstancingVariant").AsBool, "Unqualified single-pass native-input topology.");
                var nativeBuffers = report.RuntimeRequirements.Where(r => r.Kind == "NativeGlobalBuffer").Select(r => r.NativeBuffer).ToArray();
                Require(nativeBuffers.Length == 3 && nativeBuffers.All(b => b != null && b.SourceBufferName == "$Globals" && b.ByteSize == 1120), "Unqualified single-pass native1120 report layouts.");
                var nativeFields = nativeBuffers.SelectMany(b => b.Members).Where(m => !m.IsMaterialProperty).Select(m => m.Parameter).GroupBy(f => f.Semantic, StringComparer.Ordinal).ToArray();
                var expectedNative = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["_CustomFogTextureToScreenRatio"]="1104:2:0:0:0", ["_StereoCameraEyeOffset"]="1112:1:0:0:0",
                    ["_CustomFogOffset"]="128:1:0:0:0", ["_CustomFogAttenuation"]="132:1:0:0:0",
                    ["_CustomFogHeightFogStartY"]="136:1:0:0:0", ["_CustomFogHeightFogHeight"]="140:1:0:0:0",
                    ["_DirectionalLightColors"]="48:4:0:5:0", ["_UserColorLeft"]="688:4:0:0:0", ["_UserColorRight"]="704:4:0:0:0"
                };
                string ReportField(RuntimeBufferParameter f) => f.ByteOffset+":"+f.ComponentCount+":"+f.MatrixRows+":"+f.ArrayCount+":"+(int)f.NumericType;
                Require(nativeFields.Length == expectedNative.Count && nativeFields.All(group => expectedNative.TryGetValue(group.Key,out var expected) && group.All(field => ReportField(field)==expected)), "Unqualified single-pass native scalar/vector/array report shapes.");
                var nativeTextures = report.RuntimeRequirements.Where(r => r.Kind == "OriginalSinglePassBloomFogResource").Select(r => r.NativeTexture).ToArray();
                Require(nativeTextures.Length == 2 && nativeTextures.All(t => t != null && t.TextureDimension == 2) && new HashSet<string>(nativeTextures.Select(t => t.BindingName),StringComparer.Ordinal).SetEquals(new[] { "_BloomPrePassTexture", "_AudioTexture" }), "Unqualified single-pass native texture report.");
                var features = new[] { "_BLOOMHEIGHTFOG_ON", "_FRAGCOLALTMASKSETUPMODE_ON", "_ALFRAGCOLFLICKERSWAP_ON" };
                var properties = new HashSet<string>(Items(Get(parsed,"m_PropInfo"),"m_Props").Select(property => Get(property,"m_Name").AsString),StringComparer.Ordinal);
                Require(expectedNative.Keys.Concat(nativeTextures.Select(t => t.BindingName)).All(name => !properties.Contains(name)), "Single-pass native inputs cannot replace declared material properties.");
                var unexposed = new HashSet<string>(StringComparer.Ordinal);
                for(int bits=0;bits<8;bits++)
                {
                    var states=features.Select((name,index)=>new {name,enabled=(bits&(1<<index))!=0}).ToDictionary(pair=>pair.name,pair=>pair.enabled,StringComparer.Ordinal);
                    var contract=ReadTree(tree,report,false,0,states);
                    var globals=contract.Buffers.Single(buffer=>buffer.Name=="$Globals");
                    Require(globals.Bytes==1120 && contract.HasNonInstancedViewer, "Single-pass native diagnostic requires the exact non-instanced1120 layout.");
                    var reportFields=nativeBuffers.SelectMany(buffer=>buffer.Members).Select(member=>member.Parameter).GroupBy(field=>field.Semantic,StringComparer.Ordinal).ToDictionary(group=>group.Key,group=>group.Select(ReportField).Distinct().Single(),StringComparer.Ordinal);
                    foreach(var field in globals.Fields)
                    {
                        Require(reportFields.TryGetValue(field.Name,out var expected) && expected==field.Offset+":"+field.Components+":"+field.Rows+":"+field.ArraySize+":"+field.Type, "Compiled single-pass native field differs from its exact report: "+field.Name);
                        if(!properties.Contains(field.Name)) unexposed.Add(field.Name);
                    }
                    foreach(var field in contract.Buffers.SelectMany(buffer => buffer.Fields))
                        if(!properties.Contains(field.Name)) unexposed.Add(field.Name);
                    foreach(var texture in contract.Textures) if(!properties.Contains(texture.Name)) unexposed.Add(texture.Name);
                }
                var owners=assets.file.GetAssetsOfType(AssetClassID.Material).Select(info=>manager.ReadObjectTree(assets,info)).Where(material=>Number(Get(material,"m_Shader"),"m_FileID")==0 && Get(Get(material,"m_Shader"),"m_PathID").AsLong==report.ShaderPathId).ToArray();
                Require(owners.Length!=0 && Items(tree,"m_NonModifiableTextures").Count==0, "Single-pass native inputs require stored local owners without a nonmodifiable texture override.");
                foreach(var material in owners)
                {
                    var saved=Get(material,"m_SavedProperties");
                    foreach(var bank in new[] { "m_Floats","m_Colors","m_TexEnvs","m_Ints" }.Where(name=>saved.Children.Any(child=>child.FieldName==name)))
                        foreach(var entry in Items(saved,bank)) Require(!unexposed.Contains(Get(entry,"first").AsString), "A single-pass compiled native input has a saved Material value; current globals cannot replace it: "+Get(entry,"first").AsString);
                }
                return new PreviewMaterialPassFamily(convertedArtifactBytes,report,new[] {0},features,unexposed.ToArray(),singlePassNativeInputs:true, snapshot: snapshot);
            });
        }

        internal static PreviewMonoShaderContract[] ReadMaterialPasses(byte[] bytes, ShaderConversionReport report, int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var contracts = passes.Select(index => ReadTree(tree, report, UsesLegacyKeywordSchema(tree), index, states)).ToArray();
                var defaults = ReadMaterialTextureDefaults(tree, contracts);
                foreach (var contract in contracts)
                {
                    contract.MaterialTextureDefaults = defaults;
                    ReadNativeLineTextureDefaults(contract, tree, assets, manager);
                    if (contract.LegacyParticleArrayDepth) ReadLegacyArrayDepthOwners(contract, tree, assets, manager);
                }
                return contracts;
            });

        internal static PreviewMonoShaderContract[] ReadNativeMaterialPasses(byte[] bytes, ShaderConversionReport report, int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) => passes.Select(index =>
            {
                var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), index, states, NativeMaterialGroup.TypedGlobals);
                ReadNativeGlobalArrays(contract, tree, assets, manager);
                if (contract.LegacyParticleArrayDepth) ReadLegacyArrayDepthOwners(contract, tree, assets, manager);
                return contract;
            }).ToArray());

        private static void RequireDiagnosticBufferViews(ShaderConversionReport report, PairedStaticGeometryPreviewProof pairedGeometry = null, SourceControlGeometryPreviewProof sourceControlGeometry = null, OriginalSpiCameraPreviewProof originalSpiCamera = null)
        {
            Require(originalSpiCamera?.UsesArrayBoundsRepair == true || !report.RuntimeRequirements.Any(requirement =>
                requirement.Kind == "UnadmittedOriginalSpiTwoElementArrayBoundsRepair" || requirement.OriginalSpiSource?.ArrayBoundsRepair != null),
                "Camera array-bounds repair requires its exact separately replayed controlled camera family.");
            Require(originalSpiCamera != null || !report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiLayerParityRepair"
                || requirement.OriginalSpiSource?.LayerParityRepair != null),
                "Original SPI layer parity repair requires authenticated native layer capability, original draw and source bindings; the diagnostic reader has no provider.");
            Require(sourceControlGeometry != null || !report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalPipelineSourceControl"
                || requirement.OriginalTessellationSource?.SourceControl != null),
                "Original pipeline source control requires authenticated native draw and stage execution; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiNativeFreeVaryingPair"
                || requirement.OriginalSpiSource?.NativeFreeVaryingPair != null),
                "Original native-free varying pairs require authenticated paired IA inputs, source draw semantics and rasterizer delivery; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiUniformClippedExit"
                || requirement.OriginalSpiSource?.UniformClippedExit != null),
                "Original uniformly clipped exits require authenticated native guard bits and rasterizer delivery; the diagnostic reader has no provider.");
            Require(pairedGeometry != null || !report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalPairedStaticGeometrySource"
                || requirement.OriginalTessellationSource?.PairedStaticGeometryCorrection != null),
                "Original paired static geometry requires authenticated complete native stage and draw delivery; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiConstantCarrier"
                || requirement.Kind == "UnadmittedOriginalBuiltinMultiview"
                || requirement.OriginalBuiltinMultiview != null
                || requirement.OriginalSpiSource?.ConstantCarrier != null
                || (requirement.InstanceStage?.Plan?.ConstantCarrierValue).HasValue
                || (requirement.OriginalInstanceSource?.InstanceStage?.ConstantCarrierValue).HasValue),
                "Original literal fragment carriers and builtin multiview require an authenticated complete native draw and source cohort; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.OriginalMonoInstanceBank?.SignedScalarInputRanges.Count > 0),
                "Original source signed ranges require validation by their exact per-eye producer; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.OriginalMonoInstanceBank?.Samplers.Count > 0
                || requirement.OriginalStaticStereoSource?.Samplers.Count > 0),
                "Original source inline samplers require exact native descriptors; the diagnostic reader has no provider.");
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalConstantBufferViews"
                || requirement.Original2021Source?.OriginalBufferViewReads.Count > 0
                || requirement.OriginalSpiSource?.OriginalBufferViewReads.Count > 0
                || requirement.OriginalSpiSource?.PairedMonoBufferViews.Count > 0),
                "Original constant-buffer views require exact native identity, origin, extent, bits and lifetime; the diagnostic reader has no provider.");
        }

        private static T WithMaterialTree<T>(PreparationArchive bytes, ShaderConversionReport report, Func<AssetTypeValueField, AssetsFileInstance, AssetsManager, T> read,
            bool original2021Player = false, bool structuralPlayerFeatures = false)
        {
            RequireDiagnosticBufferViews(report);
            if (!bytes.IsUnpacked && (bytes.Packed.Length < 32 || bytes.Packed.Length > 512 * 1024 * 1024) || string.IsNullOrEmpty(report.SerializedFile)
                || !report.StageConversions.Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing))
                throw new NotSupportedException("An exact converted bounded camera-pass artifact/report is required.");
            var manager = new AssetsManager();
            try
            {
                var bundle = bytes.OpenBundle(manager, "material-camera-family.bundle");
                var matches = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count).Where(i => bundle.file.GetFileName(i) == report.SerializedFile).ToArray();
                Require(matches.Length == 1, "Exact report member must occur once.");
                var assets = manager.LoadAssetsFileFromBundle(bundle, matches[0], false);
                Require(assets.file.Metadata.TypeTreeEnabled, "Material camera-pass families require embedded Shader type trees.");
                var shaders = assets.file.GetAssetsOfType(AssetClassID.Shader).Where(i => i.PathId == report.ShaderPathId).ToArray();
                Require(shaders.Length == 1, "Exact report Shader must occur once in its serialized member.");
                var tree = manager.ReadObjectTree(assets, shaders[0]);
                var schema = ReadSerializationSchema(tree);
                bool player = schema.IsPlayer;
                if (player && !original2021Player)
                    throw new NotSupportedException("Material camera-pass families do not provide the player-program parameter schema.");
                if (original2021Player && (!player || assets.file.Metadata.UnityVersion != "2021.3.16f1"
                    && (!structuralPlayerFeatures || !AllowsStructuralPlayerFeatureRead(tree, report, schema))))
                    throw new NotSupportedException("Original-player feature inputs require the verified 2021.3.16f1 player schema.");
                var result = read(tree, assets, manager);
                if (result is PreviewMonoShaderContract contract)
                    contract.LegacyParticleChannels = PreviewLegacyParticleChannels.TryRead(tree, report, contract, assets.file.Metadata.UnityVersion);
                else if (result is PreviewMonoShaderContract[] contracts)
                    foreach (var selected in contracts)
                        selected.LegacyParticleChannels = PreviewLegacyParticleChannels.TryRead(tree, report, selected, assets.file.Metadata.UnityVersion);
                return result;
            }
            finally { manager.UnloadAll(); }
        }

        private static void ReadNativeLineTextureDefaults(PreviewMonoShaderContract contract, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, Lazy<StoredMaterialOwner[]> storedOwners = null)
        {
            // Retain exact parsed null-default declarations for generated line/trail layouts.
            // Metadata alone grants no renderer route or missing vertex-input values.
            if (contract.Textures.Length == 0 || !PreviewNativeLineInputs.HasLayout(contract)
                && !PreviewNativeTrailInputs.HasLayoutWithoutInheritance(contract)) return;
            if (tree["m_NonModifiableTextures"].IsDummy
                && !tree.TemplateField.Children.Any(field => field.Name == "m_NonModifiableTextures")) return;
            var defaults = ReadMaterialTextureDefaults(tree, new[] { contract }, includeConsumedTextures: true);
            foreach (var input in contract.Textures)
                if (defaults.TryGetValue(input.Name, out var declaration))
                {
                    input.SerializedPropertyType = declaration.SerializedPropertyType;
                    input.SerializedDefaultDimension = declaration.SerializedDefaultDimension;
                    input.SerializedDefaultName = declaration.SerializedDefaultName;
                }
            ReadStoredNullTextureOwners(contract, tree, assets, manager,
                requireExplicitNull: contract.NativeLineCohort?.Matches(contract) == true, storedOwners: storedOwners);
        }

        private readonly struct StoredMaterialOwner
        {
            internal readonly long PathId;
            internal readonly AssetTypeValueField Tree;
            internal StoredMaterialOwner(long pathId, AssetTypeValueField tree) { PathId = pathId; Tree = tree; }
        }

        private static StoredMaterialOwner[] ReadStoredMaterialOwners(AssetsFileInstance assets, AssetsManager manager, long shaderPathId)
        {
            var owners = new List<StoredMaterialOwner>();
            foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Material))
            {
                var material = manager.ReadObjectTree(assets, info);
                var shader = Get(material, "m_Shader");
                if (Number(shader, "m_FileID") == 0 && Get(shader, "m_PathID").AsLong == shaderPathId)
                    owners.Add(new StoredMaterialOwner(info.PathId, material));
            }
            return owners.ToArray();
        }

        private static void ReadStoredNullTextureOwners(PreviewMonoShaderContract contract, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, bool requireExplicitNull = false, Lazy<StoredMaterialOwner[]> storedOwners = null)
        {
            if (contract.RequiresCurrentCameraArrayDepth)
                Require(!tree["m_NonModifiableTextures"].IsDummy && Items(tree, "m_NonModifiableTextures").Count == 0,
                    "Current camera array depth cannot replace an immutable original texture binding.");
            if (tree["m_NonModifiableTextures"].IsDummy
                && !tree.TemplateField.Children.Any(field => field.Name == "m_NonModifiableTextures"))
            {
                ReadSerializationSchema(tree);
                // Older storage supplies no immutable-binding table; retain no inferred stored-null owner proof.
                return;
            }
            if (Items(tree, "m_NonModifiableTextures").Count != 0) return;
            var owners = storedOwners?.Value ?? ReadStoredMaterialOwners(assets, manager, contract.Report.ShaderPathId);
            if (owners.Length == 0) return;
            contract.StoredMaterialOwners = owners.Select(owner => owner.PathId).ToArray();
            foreach (var input in contract.Textures)
            {
                if (input.UsesCurrentCameraArrayDepth)
                {
                    foreach (var owner in owners)
                    foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => Get(owner.Tree, "m_SavedProperties").Children.Any(child => child.FieldName == name)))
                        Require(!Items(Get(owner.Tree, "m_SavedProperties"), bank).Any(value => Get(value, "first").AsString == input.Name),
                            "An authored camera-depth input override requires its original producer.");
                    continue;
                }
                input.StoredNullMaterialOwnerCandidates = owners.Where(owner => HasStoredNullTextureAssignment(owner.Tree,
                    input.Name, requireExplicitNull)).Select(owner => owner.PathId).ToArray();
                // Default shader-wide reads still require every local owner to permit absence.
                // Mixed assignments need a separate exact native owning-getter association.
                if (input.StoredNullMaterialOwnerCandidates.Length == owners.Length)
                    input.StoredNullMaterialOwners = input.StoredNullMaterialOwnerCandidates;
            }
        }

        private static bool HasStoredNullTextureAssignment(AssetTypeValueField material, string name, bool requireExplicitNull)
        {
            var saved = Get(material, "m_SavedProperties");
            if (requireExplicitNull && new[] { "m_Floats", "m_Colors", "m_Ints" }
                .Where(bank => saved.Children.Any(child => child.FieldName == bank))
                .Any(bank => Items(saved, bank).Any(value => Get(value, "first").AsString == name))) return false;
            var values = Items(saved, "m_TexEnvs").Where(value => Get(value, "first").AsString == name).ToArray();
            if (values.Length == 0) return !requireExplicitNull;
            if (values.Length != 1) return false;
            var texture = Get(Get(values[0], "second"), "m_Texture");
            return Number(texture, "m_FileID") == 0 && Get(texture, "m_PathID").AsLong == 0;
        }

        private static bool AllowsStructuralPlayerFeatureRead(AssetTypeValueField tree, ShaderConversionReport report,
            ShaderSerializationSchema schema)
        {
            // This only dispatches to the complete source/added reader below. It does not certify a layout or native owner.
            if (!schema.IsPlayer || !schema.HasStageKeywordMasks
                || PreviewCameraCaptureArtifact.DeclaresCapture(report)
                || !report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null)) return false;
            // The recognized runtime-stage shape omits pass compiler-platform metadata.
            // Its complete embedded schema and sole root D3D11 table dispatch to the
            // same full source/program/parameter reader; no missing pass field is inferred.
            if (!schema.HasPassCompilerPlatforms
                && !Items(tree, "platforms").Select(platform => platform.AsInt).SequenceEqual(new[] { 4 })) return false;
            return Items(Get(tree, "m_ParsedForm"), "m_SubShaders").All(subshader =>
                !Items(Get(subshader, "m_Tags"), "tags").Any(tag =>
                    Get(tag, "first").AsString.Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(Get(tag, "second").AsString)));
        }

        private static ShaderSerializationSchema ReadSerializationSchema(AssetTypeValueField tree)
        {
            if (!ShaderSerializationSchema.TryRead(tree, out var schema))
                throw new NotSupportedException("Unsupported complete Shader serialization shape in converted preview metadata.");
            return schema;
        }

        private static bool UsesLegacyKeywordSchema(AssetTypeValueField tree)
        {
            var schema = ReadSerializationSchema(tree);
            return !schema.HasLocalKeywordArrays && !schema.IsPlayer;
        }

        private static PreviewMonoShaderContract ReadPlayerTree(AssetTypeValueField tree, ShaderConversionReport report, IReadOnlyDictionary<string, bool> featureStates = null)
        {
            var layout = featureStates == null ? Preview2021PlayerProgramReader.Read(tree, report)
                : Preview2021PlayerProgramReader.ReadSelected(tree, report, featureStates);
            return ReadPlayerLayout(tree, report, layout);
        }

        private static PreviewMonoShaderContract ReadPlayerLayout(AssetTypeValueField tree, ShaderConversionReport report,
            Preview2021PlayerProgramReader.Layout layout)
        {
            return new PreviewMonoShaderContract
            {
                Report = report, PassIndex = layout.PassIndex, PrimaryPassCount = layout.PassTypes.Length,
                LightMode = layout.LightMode, AuthoredFallback = layout.Fallback,
                SerializedPassTypes = layout.PassTypes, AuthoredSubshaderPassCounts = layout.SubshaderPassCounts,
                NativePassLayouts = ReadNativePassLayouts(tree),
                RequiredViewerKeywords = layout.RequiredKeywords, HasNonInstancedViewer = layout.HasNonInstancedViewer,
                Original2021DiagnosticView = layout.Original2021DiagnosticView,
                VertexCamera = layout.VertexCamera, CurrentBloomFog = layout.VertexCamera != null,
                CurrentBloomNeedsFogValues = layout.VertexCamera != null && layout.Buffers.SelectMany(buffer => buffer.Fields)
                    .Any(field => BloomFogValueNames.Contains(field.Name)),
                Buffers = layout.Buffers, Textures = layout.Textures, Channels = layout.Channels,
                NativeSkinned176ReadProof = layout.NativeSkinned176ReadProof,
                DeferredRequirements = layout.DeferredRequirements, StateProperties = layout.StateProperties
            };
        }

        internal static string AddedStageSelectionFailure(ShaderConversionReport report, int passIndex, string stage,
            int selectedRecordCount, IReadOnlyDictionary<string, bool> featureStates)
        {
            var states = featureStates == null ? "<not supplied>" : "{" + string.Join(", ", featureStates
                .OrderBy(state => state.Key, StringComparer.Ordinal).Select(state => state.Key + "=" + (state.Value ? "true" : "false"))) + "}";
            return "No exact added SPI stage records. Shader '" + report.ShaderName + "' at " + report.SerializedFile + ":"
                + report.ShaderPathId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", subshader 0, pass "
                + passIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", stage " + stage + ", selected records "
                + selectedRecordCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", feature states " + states + ".";
        }

        private static PreviewMonoShaderContract ReadTree(AssetTypeValueField tree, ShaderConversionReport report, bool legacyKeywords, int? selectedCameraPass = null, IReadOnlyDictionary<string, bool> featureStates = null, NativeMaterialGroup nativeMaterialGroup = NativeMaterialGroup.None, bool captureMono = false, PreviewCameraCapturePlan cameraCapture = null, bool inspectUnqualifiedMonoFeatureDepth = false, bool nativeLineCohort = false, string nativeLineSourceVersion = null, bool currentSpiMonoDepth = false, string currentSpiMonoSourceVersion = null, bool tessellation = false, IReadOnlyDictionary<string, int[]> nativeVariantPrograms = null, bool nativeVariantMaterialProfile = false, PreviewLegacyVertexCameraSelection legacyVertexSelection = null, bool namedGlobalCameraInputs = false, bool soleAlwaysCameraPass = false, PairedStaticGeometryPreviewProof pairedGeometry = null, bool tessellationGeometry = false, SourceControlGeometryPreviewProof sourceControlGeometry = null, OriginalSpiCameraPreviewProof originalSpiCamera = null, bool originalSpiInstanced = false, int? sourceReportPass = null, OriginalSourceOccurrenceValidation originalSourceValidation = null, bool retainedFlatSpiCaptureInstances = false, string staticSpiVersion = null)
        {
            using var readTreeSpan = ConversionMeasurements.BeginSpan("preparation.preview-read-tree");
            pairedGeometry?.Validate(tree, report); sourceControlGeometry?.Validate(tree, report); originalSpiCamera?.Validate(tree, report);
            Require(sourceControlGeometry == null || selectedCameraPass == sourceControlGeometry.PassIndex, "Source-control proof differs from the explicit selected camera pass.");
            RequireDiagnosticBufferViews(report, pairedGeometry, sourceControlGeometry, originalSpiCamera);
            if (HasNamedGlobalCameraInputs(report) && !namedGlobalCameraInputs)
                throw new NotSupportedException("Typed named-global inputs require their exact associated-camera ownership certificate.");
            var schema = ReadSerializationSchema(tree);
            var parsed = Get(tree, "m_ParsedForm");
            string fallback = Get(parsed, "m_FallbackName").AsString ?? "";
            var subs = Items(parsed, "m_SubShaders");
            Require(subs.Count > 0 && subs.Count <= 64, "Invalid authored subshader count.");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count > 0 && passes.Count <= 64, "Invalid preview pass count.");
            var candidates = new List<Tuple<AssetTypeValueField, Dictionary<long, string>, int, string>>();
            var deferred = new List<string>();
            for (int index = 1; index < subs.Count; index++)
                deferred.Add("Authored subshader " + index + " retained without viewer scheduling; only the active primary subshader is supported.");
            int executable = 0;
            foreach (var pass in passes)
            {
                int type = Number(pass, "m_Type");
                if (type != 0) { deferred.Add("Capture/UsePass entry retained without scheduling (type " + type + ")."); executable++; continue; }
                var names = Items(pass, "m_NameIndices").ToDictionary(p => (long)Number(p, "second"), p => Get(p, "first").AsString);
                string mode = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                    .Where(t => Get(t, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(t => Get(t, "second").AsString).SingleOrDefault() ?? "";
                bool Added(AssetTypeValueField record) => Keywords(record, names, legacyKeywords).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacyKeywords).Contains("STEREO_INSTANCING_ON") != captureMono;
                bool vertex = Items(Get(pass, "progVertex"), "m_SubPrograms").Any(Added);
                bool fragment = Items(Get(pass, "progFragment"), "m_SubPrograms").Any(Added);
                // Capture scheduling already owns this exact source continuation; ALWAYS is
                // eligible only through its report-bound route, never the default pass search.
                bool capturedAlways = cameraCapture != null && selectedCameraPass == executable
                    && cameraCapture.SourceOrdinaryPass == executable && mode.Equals("Always", StringComparison.OrdinalIgnoreCase)
                    && report.RuntimeRequirements.Count(requirement => requirement.Kind == "PassRouting"
                        && requirement.SubShaderIndex == 0 && requirement.PassIndex == executable
                        && string.Equals(requirement.BindingName, mode, StringComparison.OrdinalIgnoreCase)) == 1;
                if (vertex && fragment && (mode.Length == 0 || mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase) || capturedAlways
                    || soleAlwaysCameraPass && executable == 0 && mode.Equals("Always", StringComparison.OrdinalIgnoreCase)
                    || legacyVertexSelection?.Owns(report, executable, mode) == true
                    || sourceControlGeometry?.DirectionalAdditive != null && sourceControlGeometry.PassIndex == executable
                        && mode.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)))
                    candidates.Add(Tuple.Create(pass, names, executable, mode));
                else deferred.Add("Executable pass " + executable + " (" + mode + ") retained without viewer scheduling.");
                executable++;
            }
            if (!selectedCameraPass.HasValue && candidates.Count != 1) throw new NotSupportedException(candidates.Count == 0
                ? "Controlled preview has no complete supported camera pass; authored roles require an explicit selection proof (candidates 0)."
                : "Controlled preview requires exactly one converted viewer pass; authored multipass scheduling remains unsupported (candidates " + candidates.Count + ").");
            // The selected source pass may have no supported viewer role (for example, ShadowCaster).
            var selected = selectedCameraPass.HasValue ? candidates.Find(c => c.Item3 == selectedCameraPass.Value) : candidates[0];
            if (selected == null)
                throw new NotSupportedException("The selected camera pass " + selectedCameraPass.Value + " has no supported viewer program.");
            int reportPass = sourceReportPass ?? selected.Item3;
            var buffers = new Dictionary<string, Buffer>(StringComparer.Ordinal);
            var textures = new Dictionary<string, TextureInput>(StringComparer.Ordinal);
            var channels = new HashSet<int>();
            HashSet<string> requiredViewerKeywords = null;
            bool staticShadowOrLightmap = false;
            bool nonInstancedViewer = true;
            var selectedSourceRequirements = new HashSet<ShaderRuntimeRequirement>();
            var selectedRecords = new Dictionary<string, AssetTypeValueField[]>(StringComparer.Ordinal);
            var nativeMonoCohorts = ValidateNativeMonoCohortAssociations(tree, report, legacyKeywords);
            if (nativeMonoCohorts != null)
            {
                var nativeFeatures = ReadMaterialFeatureCohorts(selected.Item1, legacyKeywords);
                bool sourceInstancing = new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(selected.Item1, stage), "m_SubPrograms"))
                    .Where(record => !Keywords(record, selected.Item2, legacyKeywords).Contains(SupportContract.Keyword))
                    .Any(record => Keywords(record, selected.Item2, legacyKeywords).Any(IsObjectInstancingSelector));
                Require(featureStates != null && nativeFeatures.Features.All(featureStates.ContainsKey)
                    && !featureStates.Any(state => state.Value && (state.Key == "UNITY_SINGLE_PASS_STEREO" || state.Key == "STEREO_MULTIVIEW_ON"))
                    && (featureStates.TryGetValue("INSTANCING_ON", out var nativeInstanced) ? !nativeInstanced : !sourceInstancing),
                    "Hybrid native MONO preview requires an explicit non-instanced effective selector cohort; original instancing producers remain unsupported.");
            }
            var selectedNativeMonoCohorts = nativeMonoCohorts == null ? null : new HashSet<NativeMonoCohortData>();
            // The flat-SPI capture proof owns its selected stages. The sibling
            // original instance receipts are not SPS occurrence associations.
            var sourceRequirements = retainedFlatSpiCaptureInstances ? Array.Empty<ShaderRuntimeRequirement>()
                : report.RuntimeRequirements.Where(requirement => originalSpiCamera == null && SelectedOriginalSource(requirement) != null
                    && (nativeMonoCohorts == null || !IsRetainedOriginalSpsRequirement(requirement))).ToArray();
            Dictionary<Tuple<int, int, int, int>, ShaderRuntimeRequirement> sourceOccurrences = null;
            if (sourceRequirements.Length != 0)
            {
                if (nativeMonoCohorts == null && report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null)
                    && report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource != null))
                    throw new NotSupportedException("Controlled preview does not supply original-SPI instance-bank producers; companion instance requirements are not original-SPS stage associations.");
                Require(sourceRequirements.Length == report.StageConversions.Count, "Original SPS report/stage association is incomplete.");
                if (sourceRequirements.Any(requirement => SelectedOriginalSource(requirement).CompatibilityOccurrence != null))
                    sourceOccurrences = originalSourceValidation == null
                        ? ValidateOriginalSourceOccurrences(tree, report, sourceRequirements, legacyKeywords)
                        : originalSourceValidation.GetOrValidate(tree, report, sourceRequirements, legacyKeywords);
                else Require(report.OutputProgramCount - report.OriginalProgramCount == sourceRequirements.Length, "Original SPS report/program association is incomplete.");
            }
            bool geometryStage = Items(Get(selected.Item1, "progGeometry"), "m_SubPrograms").Count != 0;
            Require(!geometryStage || !captureMono && cameraCapture == null && sourceRequirements.Length == 0,
                "Geometry preview does not supply capture or preserved-original-source stage services.");
            Require(!tessellation || featureStates != null && (!geometryStage || tessellationGeometry) && sourceRequirements.Length == 0 && cameraCapture == null,
                "Explicit tessellation needs its exact four-stage feature/source proof and separate current input policy.");
            foreach (string stage in tessellation ? TessellationStagesFor(selected.Item1) : geometryStage ? new[] { "progVertex", "progFragment", "progGeometry" } : new[] { "progVertex", "progFragment" })
            {
                var fullStageRecords = Items(Get(selected.Item1, stage), "m_SubPrograms");
                var records = fullStageRecords.Where(r =>
                    Keywords(r, selected.Item2, legacyKeywords).Contains(SupportContract.Keyword) && Keywords(r, selected.Item2, legacyKeywords).Contains("STEREO_INSTANCING_ON") != captureMono).ToArray();
                if (nativeVariantPrograms != null)
                {
                    Require(featureStates == null && nativeVariantPrograms.TryGetValue(stage, out var indices)
                        && indices.Length != 0 && indices.Distinct().Count() == indices.Length
                        && indices.All(index => records.Count(record => Number(record, "m_BlobIndex") == index) == 1),
                        "Native function class has no exact complete candidate occurrences.");
                    records = records.Where(record => nativeVariantPrograms[stage].Contains(Number(record, "m_BlobIndex"))).ToArray();
                }
                if (featureStates != null)
                {
                    var stageDomain = new HashSet<string>(records.SelectMany(r => Keywords(r, selected.Item2, legacyKeywords)), StringComparer.Ordinal);
                    records = records.Where(r => featureStates.All(state => !stageDomain.Contains(state.Key)
                        || Keywords(r, selected.Item2, legacyKeywords).Contains(state.Key) == state.Value)).ToArray();
                }
                if (records.Length == 0 || records.Length > 2048)
                    throw new InvalidDataException(AddedStageSelectionFailure(report, reportPass, stage, records.Length, featureStates));
                if (records.Length > 1 && !originalSpiInstanced && originalSpiCamera?.IsOneStaticStage(records) == true)
                    records = new[] { records[0] };
                selectedRecords.Add(stage, records);
                nonInstancedViewer &= records.Any(record => !Keywords(record, selected.Item2, legacyKeywords)
                    .Any(keyword => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON"));
                foreach (var record in records)
                {
                    var selectors = new HashSet<string>(Keywords(record, selected.Item2, legacyKeywords), StringComparer.Ordinal);
                    // RequiredViewerKeywords is an intersection. A selector present in
                    // just one stage still affects the selected static program pair.
                    if (originalSpiCamera != null && !staticShadowOrLightmap)
                        foreach (var key in selectors)
                            if (IsShadowOrLightmapSelector(key)) { staticShadowOrLightmap = true; break; }
                    if (requiredViewerKeywords == null) requiredViewerKeywords = new HashSet<string>(selectors, StringComparer.Ordinal);
                    else requiredViewerKeywords.IntersectWith(selectors);
                    if (sourceRequirements.Length != 0)
                    {
                        ShaderRuntimeRequirement requirement;
                        if (sourceOccurrences != null)
                        {
                            int position = fullStageRecords.FindIndex(candidate => ReferenceEquals(candidate, record));
                            Require(sourceOccurrences.TryGetValue(Tuple.Create(0, reportPass, stage == "progVertex" ? 1 : 0, position), out requirement),
                                "Selected SPI occurrence has no exact original source report.");
                        }
                        else
                        {
                            int added = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                            Require(added >= 0 && added < sourceRequirements.Length, "Selected SPI record has no exact original source report.");
                            requirement = sourceRequirements[added];
                        }
                        var source = SelectedOriginalSource(requirement);
                        Require(requirement.OriginalInstanceSource == null || requirement.OriginalInstanceSource.InstanceStage == null,
                            "The controlled feature family cannot select an original instance-dependent stage.");
                        Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == reportPass
                            && source.StereoInstancing != captureMono && source.Stage == (stage == "progVertex" ? 1 : 0)
                            && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount,
                            "Selected SPI record disagrees with its original pass/stage/source identity.");
                        Require(Items(Get(selected.Item1, stage), "m_SubPrograms").Any(original => Number(original, "m_BlobIndex") == source.OriginalProgramIndex
                            && !Keywords(original, selected.Item2, legacyKeywords).Contains(SupportContract.Keyword)
                            && new HashSet<string>(Keywords(original, selected.Item2, legacyKeywords)
                                .Select(keyword => keyword == "UNITY_SINGLE_PASS_STEREO" ? "STEREO_INSTANCING_ON" : keyword).Concat(new[] { SupportContract.Keyword }), StringComparer.Ordinal).SetEquals(selectors)),
                            "Selected SPI record has no exact preserved source selector/program identity.");
                        selectedSourceRequirements.Add(requirement);
                    }
                    if (nativeMonoCohorts != null)
                    {
                        int position = fullStageRecords.FindIndex(candidate => ReferenceEquals(candidate, record));
                        Require(nativeMonoCohorts.TryGetValue(Tuple.Create(0, reportPass, stage == "progVertex" ? 1 : 0, position), out var cohort),
                            "Selected native MONO cohort has no exact source association.");
                        Require(cohort.TypedNativeFields && !selectors.Any(IsObjectInstancingSelector),
                            "Selected original instancing cohort requires its unsupported original opaque input producer.");
                        selectedNativeMonoCohorts.Add(cohort);
                    }
                    int programType = Number(record, "m_GpuProgramType");
                    int sm4 = stage == "progVertex" ? 15 : stage == "progGeometry" ? 19 : 17;
                    if (tessellation ? programType != (stage == "progVertex" ? 16 : stage == "progHull" ? 21 : stage == "progDomain" ? 22 : stage == "progGeometry" ? 20 : 18)
                        : programType != sm4 && programType != sm4 + 1)
                        throw new NotSupportedException("Only converted SM4/SM5 vertex/fragment/geometry preview stages are supported.");
                    if (Items(record, "m_BufferParams").Count != 0 || Items(record, "m_UAVParams").Count != 0)
                        throw new NotSupportedException("Controlled preview does not provide structured buffers or UAV resources.");
                    foreach (var b in Items(record, "m_ConstantBuffers"))
                    {
                        string name = Name(b, selected.Item2); int size = Number(b, "m_Size");
                        Require(size > 0 && size <= 65536 && size % 16 == 0, "Invalid native preview buffer size: " + name);
                        bool originalInstance = report.RuntimeRequirements.Any(r => r.InstanceStage != null
                            && r.InstanceStage.Plan.Mode == OriginalObjectInstanceMode.PairedStereo
                            && ((r.Kind == "OriginalInstanceBaseBuffer" && r.InstanceStage.BaseBindingName == name && size == 16)
                                || r.Kind.StartsWith("OriginalInstance", StringComparison.Ordinal) && r.Kind.EndsWith("Buffer", StringComparison.Ordinal)
                                    && r.InstanceStage.Buffers.Any(bank => bank.BindingName == name && bank.Layout.ByteSize == size)));
                        // Preserve typed instance banks as deferred data. They may be omitted only when every
                        // declaring SPI record requires INSTANCING_ON and that variant remains unavailable.
                        bool ownedOriginalInstance = originalSpiCamera != null && originalSpiInstanced && (name == "UnityDrawCallInfo" && size == 16
                            || report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource?.Arrays.Any(array => array.SourceBufferName == name && array.Layout.ByteSize == size) == true));
                        originalInstance |= ownedOriginalInstance;
                        if (!originalInstance && Items(b, "m_StructParams").Count != 0) throw new NotSupportedException("Structured constant-buffer fields are not supported by controlled MONO preview.");
                        var fields = originalInstance ? Array.Empty<Field>() : Items(b, "m_VectorParams").Select(f => ReadField(f, selected.Item2, false, name, size, featureStates != null || nativeVariantMaterialProfile, nativeMaterialGroup))
                            .Concat(Items(b, "m_MatrixParams").Select(f => ReadField(f, selected.Item2, true, name, size, featureStates != null || nativeVariantMaterialProfile, nativeMaterialGroup))).ToArray();
                        if (!buffers.TryGetValue(name, out var existing)) buffers.Add(name, new Buffer { Name = name, Bytes = size, Fields = fields,
                            RequiredKeywords = new HashSet<string>(selectors, StringComparer.Ordinal), DeferredOriginalInstancing = originalInstance });
                        else
                        {
                            // Stage declarations may stop at different points in the same typed buffer.
                            // A larger extent is usable only when its combined named fields cannot alias.
                            bool extendsLayout = existing.Bytes != size;
                            bool strictLayout = extendsLayout || existing.MergedDeclaredExtents;
                            Require(!extendsLayout || !originalInstance, "Conflicting native instance buffer sizes across selected stages: " + name);
                            Require(existing.DeferredOriginalInstancing == originalInstance, "Conflicting original instance ownership: " + name);
                            existing.RequiredKeywords.IntersectWith(selectors);
                            var union = existing.Fields.Concat(fields).GroupBy(f => f.Name, StringComparer.Ordinal).Select(g =>
                            { Require(g.All(f => f.Key == g.First().Key && (featureStates == null && !strictLayout || f.ArraySize == g.First().ArraySize)), "Conflicting native field layouts: " + name + "/" + g.Key);
                                var merged = g.First(); merged.RequiresUnreadProof |= g.Any(field => field.RequiresUnreadProof); return merged; }).ToArray();
                            if (strictLayout)
                                for (int first = 0; first < union.Length; first++)
                                    for (int second = first + 1; second < union.Length; second++)
                                        Require(!FieldRangesOverlap(union[first], union[second]), "Extended native buffer contains overlapping fields: " + name + "/" + union[first].Name + "/" + union[second].Name);
                            existing.MergedDeclaredExtents |= extendsLayout;
                            existing.Bytes = Math.Max(existing.Bytes, size);
                            existing.Fields = union;
                        }
                    }
                    foreach (var t in Items(record, "m_TextureParams"))
                    {
                        string name = Name(t, selected.Item2); int dim = Number(t, "m_Dim");
                        if (textures.TryGetValue(name, out var existing))
                        {
                            Require(existing.Dimension == dim, "Conflicting texture dimension: " + name);
                            existing.RequiredKeywords.IntersectWith(selectors);
                        }
                        else textures.Add(name, new TextureInput { Name = name, Dimension = dim, RequiredKeywords = new HashSet<string>(selectors, StringComparer.Ordinal) });
                    }
                    if (stage == "progVertex")
                    {
                        foreach (var c in Items(Get(record, "m_Channels"), "m_Channels")) channels.Add(Number(c, "source"));
                    }
                }
            }
            if (!tessellation)
                foreach (string other in new[] { "progHull", "progDomain" })
                    if (Items(Get(selected.Item1, other), "m_SubPrograms").Count != 0) throw new NotSupportedException("Controlled preview does not schedule " + other + ".");
            if (sourceControlGeometry != null) ValidateSourceControlGeometrySelection(sourceControlGeometry, report, selectedRecords);
            if (geometryStage && !tessellationGeometry && sourceControlGeometry == null)
            {
                if (pairedGeometry == null) PreviewGeometryStageProof.Validate(tree, selectedRecords, selected.Item2, legacyKeywords, report);
                else ValidatePairedGeometrySelection(pairedGeometry, report, selectedRecords);
            }
            if (originalSpiCamera != null)
            {
                Require(selectedRecords.Count == 2 && selectedRecords.Values.All(records => records.Length == 1)
                    && selectedRecords.Values.SelectMany(records => records).All(record => originalSpiInstanced
                        ? Keywords(record, selected.Item2, legacyKeywords).Contains("INSTANCING_ON")
                            && !Keywords(record, selected.Item2, legacyKeywords).Any(key => IsObjectInstancingSelector(key) && key != "INSTANCING_ON")
                        : !Keywords(record, selected.Item2, legacyKeywords).Any(IsObjectInstancingSelector)),
                    "Original-SPI camera requires one exact non-object-instanced vertex/fragment pair.");
                if (!originalSpiInstanced) originalSpiCamera.ValidateSelection(new[] { Number(selectedRecords["progVertex"].Single(), "m_BlobIndex"), Number(selectedRecords["progFragment"].Single(), "m_BlobIndex") });
            }
            if (selectedNativeMonoCohorts != null)
                foreach (var cohort in selectedNativeMonoCohorts)
                    Require(cohort.LinkedOriginalProgramIndices.Any(index => selectedNativeMonoCohorts.Any(peer => peer.Stage != cohort.Stage
                        && peer.OriginalProgramIndex == index)), "Selected native MONO stage lacks a selected proved producer/consumer link.");
            foreach (var requirement in selectedSourceRequirements)
                Require(SelectedOriginalSource(requirement).LinkedOriginalProgramIndices.Any(index => selectedSourceRequirements.Any(linked =>
                    SelectedOriginalSource(linked).OriginalProgramIndex == index && SelectedOriginalSource(linked).Stage != SelectedOriginalSource(requirement).Stage)),
                    "Selected original SPS stage has no selected proved producer/consumer link.");
            bool originalSpsView = tessellation || sourceControlGeometry != null || selectedSourceRequirements.Any(requirement => SelectedOriginalSource(requirement).StereoInstancing);
            if (originalSpsView)
            {
                if (selectedSourceRequirements.Any(requirement => (SelectedOriginalSource(requirement).RequiresOriginalSourceViewportArray && featureStates == null || SelectedOriginalSource(requirement).ProceduralParticle != null
                        || SelectedOriginalSource(requirement).VertexId != null)))
                    throw new NotSupportedException("Diagnostic original-SPS preview does not supply original viewport arrays, procedural resources or VertexID draw contracts.");
                Require(buffers.TryGetValue("UnityStereoGlobals", out var view) && view.Bytes == 1088
                    && view.Fields.Any(field => field.Name == "unity_StereoMatrixVP")
                    && view.Fields.All(IsSupportedOriginalSpsViewField), "Unsupported preserved original-SPS view buffer layout.");
                deferred.Add("Current camera inputs replace only the preview copy's view bindings; original SPS buffer bits, source pixels and producer contracts remain unfulfilled.");
            }
            else if (!captureMono && !buffers.Values.SelectMany(buffer => buffer.Fields).Any(field => field.Name == "unity_StereoMatrixVP"
                && field.Type == 0 && field.Rows == 4 && field.Components == 4 && field.Count == 2))
                throw new NotSupportedException("The selected pass has no converted paired-eye native buffer metadata.");
            foreach (var buffer in buffers.Values.Where(b => b.DeferredOriginalInstancing))
                if (!buffer.RequiredKeywords.Contains("INSTANCING_ON"))
                    throw new NotSupportedException("Original instance buffer " + buffer.Name + " is required by a non-instanced SPI record; its original provider remains unavailable.");
            deferred.AddRange(report.RuntimeRequirements.Select(r => r.Kind + ": " + r.BindingName));
            if (fallback.Length != 0) deferred.Add("Authored fallback '" + fallback + "' retained; appended native fallback subshaders are not scheduled.");
            // The authenticated paired route supplies every declared field. It does not
            // borrow the ordinary decoder's optional unused/varying exemptions (its GS
            // has independently replayed conditional invocation returns).
            if (!captureMono && pairedGeometry == null && sourceControlGeometry == null && !tessellationGeometry)
            {
                PreviewUnconsumedVaryingProof.MarkUnused(tree, selected.Item1, selected.Item2, legacyKeywords, buffers.Values.ToArray(), featureStates, deferred);
                PreviewUnconsumedVaryingProof.Mark(tree, selected.Item1, selected.Item2, legacyKeywords, buffers.Values.ToArray(), deferred);
            }
            foreach (var buffer in buffers.Values)
                foreach (var field in buffer.Fields.Where(field => field.RequiresUnreadProof))
                    Require(field.UnreadByProgram, "Retained Int32 native field has no executable-unread proof: " + buffer.Name + "/" + field.Name);
            if (staticSpiVersion != null && originalSpiCamera != null
                && textures.TryGetValue("_CameraDepthTexture", out var staticDepth))
                ReadStaticCameraDepth(tree, report, selected.Item2, selectedRecords, staticDepth, staticSpiVersion);
            bool legacyParticleArrayDepth = staticSpiVersion == null && !tessellation && !captureMono && cameraCapture == null && sourceRequirements.Length == 0
                // Family discovery retains unsupported soft cohorts without granting them
                // a producer. Selected contracts still use the default rejecting path.
                && !(inspectUnqualifiedMonoFeatureDepth && HasSelectedUnqualifiedMonoDepth(report, textures.Values))
                && ReadLegacyParticleArrayDepth(tree, selected.Item1, report, selected.Item2, legacyKeywords, selectedRecords, textures.Values.ToArray(), currentSpiMonoDepth, currentSpiMonoSourceVersion);
            if (!captureMono && cameraCapture != null && sourceRequirements.Length == 0 && !retainedFlatSpiCaptureInstances)
                ReadCaptureArrayDepth(tree, selected.Item1, report, selected.Item2, legacyKeywords, selectedRecords, textures.Values.ToArray());
            var unconsumedVertexInputs = !captureMono && (cameraCapture != null || nativeLineCohort)
                ? nativeLineCohort
                    ? PreviewVertexInputLivenessProof.Read(tree, legacyKeywords, selected.Item2, selectedRecords, nativeLineSourceVersion)
                    : PreviewVertexInputLivenessProof.Read(tree, legacyKeywords, selected.Item2, selectedRecords) : null;
            return new PreviewMonoShaderContract
            {
                LegacyParticleArrayDepth = legacyParticleArrayDepth,
                StoredShaderHasNoObjectInstancingPrograms = HasNoObjectInstancingPrograms(tree, report),
                Report = report, PassIndex = selected.Item3, PrimaryPassCount = executable, LightMode = selected.Item4, AuthoredFallback = fallback,
                SerializedPassTypes = passes.Select(p => Number(p, "m_Type")).ToArray(),
                AuthoredSubshaderPassCounts = subs.Select(s => Items(s, "m_Passes").Count).ToArray(),
                NativePassLayouts = ReadNativePassLayouts(tree),
                RequiredViewerKeywords = requiredViewerKeywords.Where(k => k != SupportContract.Keyword && k != "STEREO_INSTANCING_ON").OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                SelectedStaticShadowOrLightmap = staticShadowOrLightmap,
                HasNonInstancedViewer = nonInstancedViewer, OriginalSpsView = originalSpsView, NativeMonoCohortView = nativeMonoCohorts != null, Capture = cameraCapture,
                CaptureVertexPrograms = cameraCapture == null ? null : selectedRecords["progVertex"].Select(record => Number(record, "m_BlobIndex")).ToArray(),
                CapturePixelPrograms = cameraCapture == null ? null : selectedRecords["progFragment"].Select(record => Number(record, "m_BlobIndex")).ToArray(),
                TriangleGeometryStage = geometryStage, PairedGeometry = pairedGeometry, SourceControlGeometry = sourceControlGeometry, OriginalSpiCamera = originalSpiCamera,
                OriginalSpiInstancedCamera = originalSpiInstanced ? originalSpiCamera.CreateInstancedSelection(new[] { Number(selectedRecords["progVertex"].Single(), "m_BlobIndex"), Number(selectedRecords["progFragment"].Single(), "m_BlobIndex") }) : null,
                NativeSkinned176ReadProof = !captureMono && cameraCapture == null && !geometryStage
                    && buffers.TryGetValue("UnityPerDraw", out var nativeSkinned176)
                    ? PreviewUnconsumedVaryingProof.NativeSkinned176(tree, report, selected.Item3, selected.Item2, selectedRecords, nativeSkinned176, schema.EntrySize, schema.IsPlayer) : null,
                CurrentCameraViewport0Diagnostic = featureStates != null && selectedSourceRequirements.Any(requirement => SelectedOriginalSource(requirement).RequiresOriginalSourceViewportArray),
                Buffers = buffers.Values.ToArray(), Textures = textures.Values.ToArray(), Channels = channels.OrderBy(c => c).ToArray(),
                UnconsumedVertexInputs = unconsumedVertexInputs,
                NativeLineCohort = nativeLineCohort ? PreviewVertexInputLivenessProof.ReadNativeLine(tree, legacyKeywords,
                    selected.Item2, selectedRecords, unconsumedVertexInputs, report, selected.Item3, nativeLineSourceVersion) : null,
                DeferredRequirements = deferred.Distinct(StringComparer.Ordinal).ToArray(),
                StateProperties = passes.Where(p => Number(p, "m_Type") == 0).SelectMany(p => NamedStateProperties(Get(p, "m_State"))).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray()
            };
        }

        // Owned only by ReadInitialCapture while its tree and report remain unchanged.
        private sealed class OriginalSourceOccurrenceValidation
        {
            private Dictionary<Tuple<int, int, int, int>, ShaderRuntimeRequirement> completed;

            internal Dictionary<Tuple<int, int, int, int>, ShaderRuntimeRequirement> GetOrValidate(
                AssetTypeValueField tree, ShaderConversionReport report, ShaderRuntimeRequirement[] requirements, bool legacy)
            {
                if (completed != null)
                {
                    ConversionMeasurements.Add("preparation.original-source-validation.scoped-reuses");
                    return completed;
                }

                var occurrences = ValidateOriginalSourceOccurrences(tree, report, requirements, legacy);
                completed = occurrences;
                ConversionMeasurements.Add("preparation.original-source-validation.scoped-completions");
                return occurrences;
            }
        }

        private static Dictionary<Tuple<int, int, int, int>, ShaderRuntimeRequirement> ValidateOriginalSourceOccurrences(
            AssetTypeValueField tree, ShaderConversionReport report, ShaderRuntimeRequirement[] requirements, bool legacy)
        {
            using var validationSpan = ConversionMeasurements.BeginSpan("preparation.original-source-validation");
            Require(requirements.Length == report.StageConversions.Count && requirements.Length != 0
                && requirements.All(requirement => SelectedOriginalSource(requirement).CompatibilityOccurrence != null),
                "Original source occurrence associations are missing or mixed with positional reports.");
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount > report.OriginalProgramCount
                && report.OutputProgramCount <= 2048, "Invalid associated original source program counts.");
            var schema = ReadSerializationSchema(tree);
            Require(!schema.IsPlayer, "Player source occurrence associations require their separate schema contract.");
            ShaderProgramLayout layout;
            byte[][] programs;
            using (ConversionMeasurements.BeginSpan("preparation.original-source-layout"))
            {
                layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, null, true, false,
                    failureContext: "Cannot validate associated source program table.", includeReason: false);
                programs = layout.TargetPrograms.ToArray();
                Require(programs.Length == report.OutputProgramCount, "Associated source report differs from the physical program table.");
            }
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            var occurrences = new Dictionary<Tuple<int, int, int, int>, ShaderRuntimeRequirement>();
            var physical = new HashSet<int>();
            var passNames = new Dictionary<(int SubShader, int Pass), Dictionary<long, string>>();
            var stageOriginals = new Dictionary<(int SubShader, int Pass, int Stage), Dictionary<int, List<AssetTypeValueField>>>();
            using (ConversionMeasurements.BeginSpan("preparation.original-source-record-proofs"))
                foreach (var requirement in requirements)
                {
                    var source = SelectedOriginalSource(requirement); var occurrence = source.CompatibilityOccurrence;
                    Require(requirement.SubShaderIndex.HasValue && requirement.PassIndex.HasValue
                        && requirement.SubShaderIndex.Value >= 0 && requirement.SubShaderIndex.Value < subs.Count,
                        "Associated source has an invalid subshader identity.");
                    int si = requirement.SubShaderIndex.Value, pi = requirement.PassIndex.Value;
                    var passes = Items(subs[si], "m_Passes");
                    Require(pi >= 0 && pi < passes.Count && Number(passes[pi], "m_Type") == 0 && (source.Stage == 1 || source.Stage == 0)
                        && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount,
                        "Associated source has an invalid pass/stage/original identity.");
                    var pass = passes[pi];
                    var passKey = (si, pi);
                    if (!passNames.TryGetValue(passKey, out var names))
                    {
                        names = Items(pass, "m_NameIndices").ToDictionary(p => (long)Number(p, "second"), p => Get(p, "first").AsString);
                        passNames.Add(passKey, names);
                    }
                    var records = Items(Get(pass, source.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms");
                    Require(occurrence.RecordIndex >= 0 && occurrence.RecordIndex < records.Count
                        && occurrence.CompatibilityProgramIndex >= report.OriginalProgramCount && occurrence.CompatibilityProgramIndex < report.OutputProgramCount,
                        "Associated source occurrence/index is outside its complete stage or program table.");
                    var record = records[occurrence.RecordIndex];
                    Require(Number(record, "m_BlobIndex") == occurrence.CompatibilityProgramIndex
                        && occurrence.RecordSha256 == OriginalSourceRecordHash(record)
                        && Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON") == source.StereoInstancing,
                        "Associated source occurrence differs from its exact complete added record.");
                    var stageKey = (si, pi, source.Stage);
                    AssetTypeValueField[] originals;
                    if (!stageOriginals.TryGetValue(stageKey, out var byProgram))
                    {
                        // Populate only during the first full proof scan, in its original evaluation order.
                        byProgram = new Dictionary<int, List<AssetTypeValueField>>();
                        var matches = new List<AssetTypeValueField>();
                        foreach (var original in records)
                        {
                            int program = Number(original, "m_BlobIndex");
                            if (program == source.OriginalProgramIndex
                                && !Keywords(original, names, legacy).Contains(SupportContract.Keyword)
                                && MatchesOriginalSourceRecord(original, record, names, legacy, source))
                                matches.Add(original);
                            if (program >= 0 && program < report.OriginalProgramCount)
                            {
                                if (!byProgram.TryGetValue(program, out var group))
                                {
                                    group = new List<AssetTypeValueField>();
                                    byProgram.Add(program, group);
                                }
                                group.Add(original);
                            }
                        }
                        originals = matches.ToArray();
                        stageOriginals.Add(stageKey, byProgram);
                    }
                    else
                    {
                        originals = byProgram.TryGetValue(source.OriginalProgramIndex, out var group)
                            ? group.Where(original => !Keywords(original, names, legacy).Contains(SupportContract.Keyword)
                                && MatchesOriginalSourceRecord(original, record, names, legacy, source)).ToArray()
                            : Array.Empty<AssetTypeValueField>();
                    }
                    Require(originals.Length != 0 && originals.All(original => original.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false))),
                        "Associated source occurrence has no unambiguous complete original record proof.");
                    var key = Tuple.Create(si, pi, source.Stage, occurrence.RecordIndex);
                    Require(!occurrences.ContainsKey(key), "Duplicate original source occurrence association.");
                    occurrences.Add(key, requirement); physical.Add(occurrence.CompatibilityProgramIndex);
                }
            using (ConversionMeasurements.BeginSpan("preparation.original-source-coverage"))
            {
                int added = 0;
                for (int si = 0; si < subs.Count; si++)
                {
                    var passes = Items(subs[si], "m_Passes");
                    for (int pi = 0; pi < passes.Count; pi++)
                    {
                        var pass = passes[pi]; var names = Items(pass, "m_NameIndices").ToDictionary(p => (long)Number(p, "second"), p => Get(p, "first").AsString);
                        foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        {
                            if (!pass.Children.Any(child => child.FieldName == stage)) continue;
                            var records = Items(Get(pass, stage), "m_SubPrograms");
                            for (int position = 0; position < records.Count; position++)
                                if (Keywords(records[position], names, legacy).Contains(SupportContract.Keyword))
                                {
                                    Require((stage == "progVertex" || stage == "progFragment")
                                        && occurrences.ContainsKey(Tuple.Create(si, pi, stage == "progVertex" ? 1 : 0, position)),
                                        "Added original source metadata occurrence has no complete association.");
                                    added++;
                                }
                        }
                    }
                }
                Require(added == requirements.Length && physical.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.OutputProgramCount - report.OriginalProgramCount)),
                    "Associated original source metadata or physical-index coverage is incomplete.");
            }
            using (ConversionMeasurements.BeginSpan("preparation.original-source-links"))
            {
                var peers = new HashSet<(int SubShader, int Pass, int Stage, bool Stereo, int Program)>();
                foreach (var requirement in requirements)
                {
                    var source = SelectedOriginalSource(requirement);
                    peers.Add((requirement.SubShaderIndex.Value, requirement.PassIndex.Value,
                        source.Stage, source.StereoInstancing, source.OriginalProgramIndex));
                }
                foreach (var requirement in requirements)
                {
                    var source = SelectedOriginalSource(requirement);
                    Require(source.LinkedOriginalProgramIndices != null && source.LinkedOriginalProgramIndices.Count != 0
                        && source.LinkedOriginalProgramIndices.All(index => peers.Contains((requirement.SubShaderIndex.Value,
                            requirement.PassIndex.Value, 1 - source.Stage, source.StereoInstancing, index))),
                        "Associated original source has an incomplete proved producer/consumer link.");
                }
            }
            return occurrences;
        }

        private static bool MatchesOriginalSourceRecord(AssetTypeValueField original, AssetTypeValueField added,
            Dictionary<long, string> names, bool legacy, OriginalSpsSourceData source)
        {
            string keywordField = legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            string[] Named(AssetTypeValueField record) => Items(record, keywordField).Select(index => names[(long)index.AsInt]).ToArray();
            if (!Named(original).Select(keyword => keyword == "UNITY_SINGLE_PASS_STEREO" ? "STEREO_INSTANCING_ON" : keyword)
                .Concat(new[] { SupportContract.Keyword }).SequenceEqual(Named(added))) return false;
            long expected = Convert.ToInt64(Get(original, "m_ShaderRequirements").AsObject);
            if (source.StereoInstancing) expected |= (1L << 11) | (source.Stage == 1 ? 1L << 21 : 0);
            return expected == Convert.ToInt64(Get(added, "m_ShaderRequirements").AsObject)
                && original.Children.Count == added.Children.Count
                && original.Children.Where(child => child.FieldName != "m_BlobIndex" && child.FieldName != keywordField && child.FieldName != "m_ShaderRequirements")
                    .All(child => child.WriteToByteArray(false).SequenceEqual(Get(added, child.FieldName).WriteToByteArray(false)));
        }

        private static string OriginalSourceRecordHash(AssetTypeValueField record)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(record.WriteToByteArray(false))).Replace("-", "").ToLowerInvariant();
        }

        private static bool IsSupportedOriginalSpsViewField(Field field)
        {
            if (field.Type != 0 || field.Count != 2) return false;
            switch (field.Name)
            {
                case "unity_StereoMatrixP": return IsOriginalSpsProjectionField(field);
                case "unity_StereoMatrixV": return field.Offset == 128 && field.Rows == 4 && field.Components == 4;
                // Both ordinary preserved-SPS and capture bindings use each actual current camera view inverse.
                case "unity_StereoMatrixInvV": return IsOriginalSpsInverseViewField(field);
                case "unity_StereoMatrixVP": return field.Offset == 384 && field.Rows == 4 && field.Components == 4;
                case "unity_StereoWorldSpaceCameraPos": return field.Offset == 1024 && field.Rows == 0 && field.Components == 3;
                case "unity_StereoScaleOffset": return field.Offset == 1056 && field.Rows == 0 && field.Components == 4;
                default: return false;
            }
        }

        private static bool IsOriginalSpsProjectionField(Field field)
            => field.Name == "unity_StereoMatrixP" && field.Type == 0 && field.Offset == 0 && field.Rows == 4
                && field.Components == 4 && field.Count == 2 && field.ArraySize == 2;

        internal static bool IsOriginalSpsProjectionLayout(PreviewMonoShaderContract contract, string bufferName, Field field)
            => contract.OriginalSpsView && !contract.Original2021DiagnosticView && contract.Capture == null
                && bufferName == "UnityStereoGlobals" && IsOriginalSpsProjectionField(field)
                && contract.Buffers.Count(buffer => buffer.Name == bufferName) == 1
                && contract.Buffers.Any(buffer => buffer.Name == bufferName && buffer.Bytes == 1088 && !buffer.DeferredOriginalInstancing
                    && buffer.Fields.Contains(field) && buffer.Fields.Count(value => value.Name == field.Name) == 1
                    && buffer.Fields.Any(value => value.Name == "unity_StereoMatrixVP")
                    && buffer.Fields.All(IsSupportedOriginalSpsViewField));

        private static bool IsOriginalSpsInverseViewField(Field field)
            => field.Name == "unity_StereoMatrixInvV" && field.Type == 0 && field.Offset == 256 && field.Rows == 4
                && field.Components == 4 && field.Count == 2 && field.ArraySize == 2;

        internal static bool IsOriginalSpsInverseViewLayout(PreviewMonoShaderContract contract, string bufferName, Field field)
            => contract.OriginalSpsView && !contract.Original2021DiagnosticView && contract.Capture == null
                && bufferName == "UnityStereoGlobals" && IsOriginalSpsInverseViewField(field)
                && contract.Buffers.Count(buffer => buffer.Name == bufferName) == 1
                && contract.Buffers.Any(buffer => buffer.Name == bufferName && buffer.Bytes == 1088 && !buffer.DeferredOriginalInstancing
                    && buffer.Fields.Contains(field) && buffer.Fields.Any(value => value.Name == "unity_StereoMatrixVP")
                    && buffer.Fields.All(IsSupportedOriginalSpsViewField));

        internal static IEnumerable<string> NamedStateProperties(AssetTypeValueField field)
        {
            // These exact serialized value nodes carry a material-property name or the literal placeholder.
            if (field.TemplateField.Type == "SerializedShaderFloatValue" || field.TemplateField.Type == "SerializedShaderVectorValue")
            {
                string name = Get(field, "name").AsString;
                if (!string.IsNullOrEmpty(name) && name != "<noninit>") yield return name;
            }
            foreach (var child in field.Children)
                foreach (string name in NamedStateProperties(child)) yield return name;
        }

        private static bool FieldRangesOverlap(Field first, Field second)
        {
            int Size(Field field) => field.Count * (field.Rows == 4 ? 64 : field.Count > 1 ? 16 : 4 * field.Components);
            return first.Offset < second.Offset + Size(second) && second.Offset < first.Offset + Size(first);
        }

        private static Field ReadField(AssetTypeValueField value, Dictionary<long, string> names, bool matrix, string bufferName, int bufferBytes, bool materialProfile = false, NativeMaterialGroup nativeMaterialGroup = NativeMaterialGroup.None)
        {
            int rows = matrix ? Number(value, "m_RowCount") : 0, components = matrix ? 4 : Number(value, "m_Dim");
            int arraySize = Number(value, "m_ArraySize"), count = Math.Max(1, arraySize), at = Number(value, "m_Index"), type = Number(value, "m_Type");
            string name = Name(value, names);
            bool preservedEye = type == 1 && name == "unity_StereoEyeIndex" && bufferName == "UnityStereoEyeIndex"
                && bufferBytes == 16 && at == 0 && !matrix && components == 1 && arraySize == 0;
            bool panoramicControl = nativeMaterialGroup == NativeMaterialGroup.Panoramic112 && bufferName == "$Globals" && bufferBytes == 112
                && !matrix && components == 1 && arraySize == 0 && (name == "_MirrorOnBack" && at == 88 && type == 2
                    || name == "_ImageType" && at == 92 && type == 1 || name == "_Layout" && at == 96 && type == 1);
            bool retainedScalar = nativeMaterialGroup == NativeMaterialGroup.TypedGlobals && bufferName == "$Globals"
                && !matrix && components == 1 && arraySize == 0 && (type == 1 || type == 2);
            bool retainedAuthoredBool = nativeMaterialGroup == NativeMaterialGroup.AuthoredGroups && bufferName == "$Globals"
                && !matrix && components == 1 && arraySize == 0 && type == 2;
            bool supportedType = type == 0 || preservedEye || panoramicControl || retainedScalar || retainedAuthoredBool
                || materialProfile && type == 1 && !matrix && components == 1 && arraySize == 0;
            // Other schema-valid Int32 fields grant no provider. Every selected SPI
            // program must prove their complete declared byte range unread.
            bool proofOnlyInt32 = type == 1 && !supportedType;
            Require((supportedType || proofOnlyInt32 && arraySize >= 0 && (!matrix || rows == 4)) && components >= 1 && components <= 4 && (rows == 0 || rows == 4) && count <= 4096
                && at >= 0 && at % 4 == 0 && (long)at + count * (rows == 4 ? 64 : count > 1 ? 16 : 4 * components) <= bufferBytes,
                "Unsupported numeric type, dimensions or bounds in native preview field " + name);
            return new Field { Name = name, Offset = at, Components = components, Rows = rows, Count = count, Type = type, ArraySize = arraySize,
                RequiresUnreadProof = proofOnlyInt32 };
        }
        internal static string Name(AssetTypeValueField field, Dictionary<long, string> names)
        { Require(names.TryGetValue(Number(field, "m_NameIndex"), out var name), "Missing native binding name index."); return name; }
        private static string[] Keywords(AssetTypeValueField record, Dictionary<long, string> names, bool legacyKeywords)
            => (legacyKeywords ? Items(record, "m_KeywordIndices")
                : Items(record, "m_GlobalKeywordIndices").Concat(Items(record, "m_LocalKeywordIndices"))).Select(v =>
            { Require(names.TryGetValue(v.AsInt, out var name), "Missing selector name index."); return name; }).ToArray();
        internal static AssetTypeValueField Get(AssetTypeValueField parent, string name)
        {
            var children = parent.Children ?? throw new ArgumentNullException("source");
            AssetTypeValueField match = null;
            foreach (var child in children)
            {
                if (child.FieldName != name) continue;
                if (match != null) throw new InvalidOperationException("Sequence contains more than one matching element");
                match = child;
            }
            return match ?? throw new InvalidDataException("Missing exact converted field: " + name);
        }
        internal static List<AssetTypeValueField> Items(AssetTypeValueField parent, string name)
        { var f = Get(parent, name); return f.TemplateField.IsArray ? f.Children : Get(f, "Array").Children; }
        internal static int Number(AssetTypeValueField parent, string name) => Get(parent, name).AsInt;
        internal static void Require(bool condition, string reason) { if (!condition) throw new InvalidDataException(reason); }
    }
}
