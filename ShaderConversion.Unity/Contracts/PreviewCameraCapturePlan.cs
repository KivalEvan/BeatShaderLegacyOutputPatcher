using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    /// <summary>Auditable pass mapping for an owned camera preview derivative. Original conversion artifacts are unchanged.</summary>
    public sealed class PreviewCameraCapturePlan
    {
        internal PreviewCameraCapturePlan(string texture, bool named, int sourceCapturePass, int sourceOrdinaryPass, int derivativeOrdinaryPass, string captureHash, string ordinaryHash, int textureDimension = 2, string shadowHash = null)
        {
            TextureName = texture; Named = named; SourceCapturePass = sourceCapturePass;
            SourceOrdinaryPass = sourceOrdinaryPass; DerivativeOrdinaryPass = derivativeOrdinaryPass;
            CapturePassSha256 = captureHash; OrdinaryPassSha256 = ordinaryHash; ShadowPassSha256 = shadowHash;
            TextureDimension = textureDimension;
            CaptureLabel = "Controlled capture " + texture;
            CopyLabel = "Controlled capture: " + texture;
            if (named) NullableLabel = "Native nullable capture " + texture;
        }
        /// <summary>Original named target, or _GrabTexture for an unnamed per-object capture.</summary>
        public string TextureName { get; }
        internal string CaptureLabel { get; }
        internal string CopyLabel { get; }
        internal string NullableLabel { get; }
        /// <summary>Whether the source declares a named capture. Scheduled named captures cache first use per camera frame.</summary>
        public bool Named { get; }
        /// <summary>Unity texture dimension. Two is Texture2D, five is Texture2DArray, and zero marks an omission with no resource.</summary>
        public int TextureDimension { get; }
        /// <summary>True requires both current physical camera eyes in full-resolution array slices zero and one; a single view cannot supply this original source contract.</summary>
        public bool RequiresPairedCamera => TextureDimension == 5;
        internal bool ExposesPairedDepthTexelSize;
        /// <summary>True restricts this diagnostic capture contract to the current single-view camera; original source viewports remain unfulfilled.</summary>
        public bool RequiresSingleViewCamera { get; internal set; }
        /// <summary>Original serialized capture index. This entry is programless and removed only from the native preview derivative.</summary>
        public int SourceCapturePass { get; }
        /// <summary>Original serialized ordinary pass index.</summary>
        public int SourceOrdinaryPass { get; }
        /// <summary>Derivative ordinary pass index; the native pass topology is checked independently at registration.</summary>
        public int DerivativeOrdinaryPass { get; }
        /// <summary>Hash of the complete original serialized capture record.</summary>
        public string CapturePassSha256 { get; }
        /// <summary>Hash of the complete unchanged serialized ordinary record, including its original and converted selectors.</summary>
        public string OrdinaryPassSha256 { get; }
        internal string ShadowPassSha256 { get; }
        internal int DerivativePassCount => ShadowPassSha256 == null ? 1 : 2;
        /// <summary>Consumed texture inputs absent from the original Shader property table and eligible for an explicit private native-material bridge.</summary>
        /// <remarks>This records original metadata absence, not a resource provider or native binding proof.</remarks>
        public IReadOnlyList<string> OriginallyUnexposedInputs { get; internal set; } = Array.Empty<string>();
        /// <summary>Exact consumed dimensions of the originally unexposed material-bindable textures: 2D, 3D, cube, 2D array or cube array.</summary>
        public IReadOnlyDictionary<string, int> OriginallyUnexposedTextureDimensions { get; internal set; }
            = new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal));
        /// <summary>Consumed numeric and texture names absent from original properties and every matching stored local Material's saved banks.</summary>
        /// <remarks>Empty when no exact local stored owner exists. This proves stored absence only; native overrides, current globals and resource delivery remain runtime obligations.</remarks>
        public IReadOnlyList<string> StoredUnexposedInputs { get; internal set; } = Array.Empty<string>();
    }

    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Capture scheduling and source-to-derivative pass lineage, or null for an ordinary preview contract.</summary>
        public PreviewCameraCapturePlan CameraCapture => Capture;

        // Only a single, fully inspected capture pair can prove the omitted
        // read belongs to another keyword variant of this same ordinary pass.
        internal bool HasVerifiedCaptureConsumerInFamily { get; private set; }

        /// <summary>Reads one converted capture-plus-draw Shader for the explicit current-camera preview service.</summary>
        /// <remarks>Requires one programless initial GrabPass and one ordinary camera pass with complete converted SPI stages.
        /// Authored fallback and other subshaders remain preserved without viewer scheduling; native registration checks their topology.
        /// The source artifact is unmodified. Native loading must use PreviewCameraCaptureArtifact.Create to remove only the audited capture record.
        /// Current URP inputs and controlled draw ordering do not qualify original BIRP pixels, host-transparent interleave .</remarks>
        /// <param name="bytes">Complete converted artifact containing the report member.</param>
        /// <param name="report">Its exact conversion report; callers establish report membership.</param>
        /// <returns>A current-camera contract with a checked source-to-preview pass map.</returns>
        /// <exception cref="System.IO.InvalidDataException">Metadata, report or preserved pass topology disagrees.</exception>
        /// <exception cref="NotSupportedException">A required capture, program, camera or texture service is unavailable, or there is more than one continuation.</exception>
        public static PreviewMonoShaderContract ReadCameraCapture(byte[] bytes, ShaderConversionReport report)
        {
            var contracts = ReadCameraCapturePasses(bytes, report);
            if (contracts.Length != 1) throw new NotSupportedException("Multiple capture continuations require an ordered camera-pass family.");
            return contracts[0];
        }

        /// <summary>Reads audited programless captures and complete non-object-instanced SPI camera continuations, preserving their authored order.</summary>
        /// <param name="bytes">Immutable converted artifact containing the report member.</param>
        /// <param name="report">Its exact conversion report; callers establish report membership.</param>
        /// <returns>One current-camera contract per ordinary continuation, mapped to the capture-free native derivative.</returns>
        /// <exception cref="System.IO.InvalidDataException">Capture lineage, native inputs or converted pass metadata disagree.</exception>
        /// <exception cref="NotSupportedException">The complete primary has an unsupported topology, program or input service.</exception>
        /// <remarks>Native loading must use PreviewCameraCaptureArtifact.Create. Alternating capture/pass pairs retain each immediate camera continuation.
        /// A single initial capture may instead precede up to eight Material-dependent camera continuations and other ordinary noncamera passes,
        /// retaining those passes and fallback without scheduling. This form must resolve through ReadCameraCaptureFamily
        /// before native registration. Other interleavings remain unsupported. Current controlled ordering does not establish original BIRP pixels .</remarks>
        public static PreviewMonoShaderContract[] ReadCameraCapturePasses(byte[] bytes, ShaderConversionReport report)
            => ReadCameraCapturePasses(bytes, report, null);

        internal static PreviewMonoShaderContract[] ReadCameraCapturePasses(PreparationArchive bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> featureStates)
            => ReadCameraCapturePasses(bytes, report, featureStates, null);

        internal static PreviewMonoShaderContract[] ReadCameraCapturePasses(PreparationArchive bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> featureStates, PreviewOriginalCaptureScope original2021Scope)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (original2021Scope != null && report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null))
                return ReadOriginal2021CameraCapturePasses(bytes.LegacyBytes, report, featureStates, original2021Scope);
            if (HasOriginalSourceCapture(report)) return ReadOriginalSourceCapture(bytes, report, featureStates).Item1;
            if (report.RuntimeRequirements.Any(requirement => requirement.Kind == "TypedMonoArrayCapture"))
                return WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    ValidateTypedMonoArrayCapture(tree, report, assets.file.Metadata.UnityVersion);
                    return ReadInitialCapture(tree, assets, manager, report, featureStates, false, 5).Item1;
                });
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                Require(subs.Count > 0 && subs.Count <= 64, "Capture preview requires a complete bounded primary subshader.");
                var passes = Items(subs[0], "m_Passes");
                var originalFresnel = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalFresnelPerObjectPackedCapture").ToArray();
                if (originalFresnel.Length != 0)
                    Require(subs.Count == 1 && passes.Count == 2 && originalFresnel.Length == 1
                        && originalFresnel[0].SubShaderIndex == 0 && originalFresnel[0].PassIndex == 0
                        && originalFresnel[0].BindingName == "_GrabTexture" && originalFresnel[0].NativeTexture != null
                        && originalFresnel[0].NativeTexture.BindingName == originalFresnel[0].BindingName
                        && originalFresnel[0].NativeTexture.TextureDimension == 2,
                        "The original Fresnel capture requires its exact two-pass per-object Texture2D report contract.");
                if (passes.Count > 2 && passes.Count <= 64 && Number(passes[0], "m_Type") == 2
                    && passes.Skip(1).All(pass => Number(pass, "m_Type") == 0))
                    return ReadInitialCapture(tree, assets, manager, report, featureStates, false).Item1;
                Require(passes.Count >= 2 && passes.Count <= 16 && passes.Count % 2 == 0
                    && passes.Where((pass, index) => Number(pass, "m_Type") != (index % 2 == 0 ? 2 : 0)).Count() == 0,
                    "Capture preview schedules one to eight alternating programless GrabPass and ordinary camera-pass pairs.");
                var captureRequirements = report.RuntimeRequirements.Where(IsCaptureRequirement).ToArray();
                Require(captureRequirements.Length == passes.Count / 2 && Enumerable.Range(0, passes.Count / 2).All(index =>
                    captureRequirements.Count(item => item.SubShaderIndex == 0 && item.PassIndex == index * 2) == 1),
                    "The exact converted report does not declare every preserved GrabPass exactly once.");
                var contracts = new List<PreviewMonoShaderContract>();
                var storedOwners = new Lazy<StoredMaterialOwner[]>(() => ReadStoredMaterialOwners(assets, manager, report.ShaderPathId));
                for (int index = 0; index < passes.Count; index += 2)
                {
                    foreach (var stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" })
                        Require(Items(Get(passes[index], stage), "m_SubPrograms").Count == 0, "Capture removal cannot discard shader programs.");
                    Require(Number(passes[index], "m_ProgramMask") == 0, "Capture removal requires a programless record.");
                    string name = Get(passes[index], "m_TextureName").AsString;
                    var capture = new PreviewCameraCapturePlan(string.IsNullOrEmpty(name) ? "_GrabTexture" : name, !string.IsNullOrEmpty(name), index, index + 1, index / 2,
                        PreviewCameraCaptureArtifact.Hash(passes[index].WriteToByteArray(assets.file.Header.Endianness)),
                        PreviewCameraCaptureArtifact.Hash(passes[index + 1].WriteToByteArray(assets.file.Header.Endianness)));
                    var captureRequirement = captureRequirements.Single(item => item.PassIndex == index);
                    Require(captureRequirement.BindingName == capture.TextureName,
                        "Capture report binding differs from the preserved capture target.");
                    if (captureRequirement.Kind == "OriginalFresnelPerObjectPackedCapture")
                        Require(!capture.Named, "The original Fresnel capture requires its preserved unnamed per-object target.");
                    var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), selectedCameraPass: index + 1,
                        featureStates: featureStates, cameraCapture: capture);
                    RecordOriginallyUnexposedCaptureInputs(capture, tree, new[] { contract }, assets, manager, storedOwners);
                    Require(contract.PassIndex == index + 1 && contract.HasNonInstancedViewer,
                        "Capture preview needs the non-object-instanced converted SPI camera pass.");
                    // A named capture can supply later objects even when this continuation never samples it.
                    if (!capture.Named && !contract.Textures.Any(input => input.Name == capture.TextureName))
                    {
                        // A selected keyword variant may omit the read. With a single capture
                        // pair, prove the consumer across the same family used in preparation.
                        Require(featureStates != null && passes.Count == 2,
                            "The original ordinary pass does not consume the exact unnamed capture.");
                        var selected = ReadInitialCapture(tree, assets, manager, report, featureStates, false, storedOwners: storedOwners).Item1;
                        selected[0].HasVerifiedCaptureConsumerInFamily = true;
                        return selected;
                    }
                    Require(contract.Textures.Where(input => input.Name == capture.TextureName).All(input => input.Dimension == 2),
                        "The original capture input must remain Texture2D.");
                    contract.Capture = capture; contract.PassIndex = capture.DerivativeOrdinaryPass; contract.PrimaryPassCount = passes.Count / 2;
                    contract.SerializedPassTypes = Enumerable.Repeat(0, passes.Count / 2).ToArray();
                    contract.NativePassLayouts = ReadNativePassLayouts(tree, (subIndex, passIndex) => subIndex != 0 || passIndex % 2 == 1);
                    contract.AuthoredSubshaderPassCounts = subs.Select((sub, subIndex) => subIndex == 0 ? passes.Count / 2 : Items(sub, "m_Passes").Count).ToArray();
                    contract.DeferredRequirements = contract.DeferredRequirements.Concat(new[] {
                        "Current camera capture is scheduled only within the controlled preview order; original BIRP pixels, full native words and host-transparent interleave remain unqualified."
                    }).ToArray();
                    contracts.Add(contract);
                }
                var declared = Items(Get(parsed, "m_PropInfo"), "m_Props").Select(property => Get(property, "m_Name").AsString).ToArray();
                var captureNames = new HashSet<string>(contracts.SelectMany(contract => new[] { contract.Capture.TextureName, contract.Capture.TextureName + "_TexelSize" }), StringComparer.Ordinal);
                foreach (var info in assets.file.GetAssetsOfType(AssetsTools.NET.Extra.AssetClassID.Material))
                {
                    var material = manager.GetBaseField(assets, info); var shader = Get(material, "m_Shader");
                    if (Number(shader, "m_FileID") != 0 || Get(shader, "m_PathID").AsLong != report.ShaderPathId) continue;
                    var saved = Get(material, "m_SavedProperties");
                    foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                        foreach (var entry in Items(saved, bank))
                        {
                            string property = Get(entry, "first").AsString;
                            Require(!captureNames.Contains(property), "An authored capture input override requires its original material provider.");
                            Require(property != "unity_NHxRoughness" || declared.Contains(property),
                                "An unexposed authored BRDF override cannot be replaced by the current engine resource.");
                        }
                }
                return contracts.ToArray();
            });
        }

        /// <summary>Reads an ordered capture family, or one Material-dependent original-source continuation, for the existing camera-pass owner.</summary>
        /// <param name="bytes">Immutable converted artifact containing the report member.</param>
        /// <param name="report">Exact converted Shader report, whose native identity the caller must establish.</param>
        /// <returns>Complete ordered metadata. Native input and renderer admission remain deferred to registration.</returns>
        /// <exception cref="System.IO.InvalidDataException">Capture or pass metadata disagree.</exception>
        /// <exception cref="NotSupportedException">The family is incomplete or has unsupported capture topology.</exception>
        public static PreviewMaterialPassFamily ReadCameraCaptureFamily(byte[] bytes, ShaderConversionReport report)
            => ReadCameraCaptureFamily(bytes, report, null);

        internal static PreviewMaterialPassFamily ReadCameraCaptureFamily(PreparationArchive bytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
            => ReadCameraCaptureFamily(bytes, report, snapshot, out _);

        internal static PreviewMaterialPassFamily ReadCameraCaptureFamily(PreparationArchive bytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot, out PreviewMonoShaderContract[] captureContracts)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (HasOriginalSourceCapture(report))
            {
                var source = ReadOriginalSourceCapture(bytes, report, null);
                captureContracts = source.Item1;
                return new PreviewMaterialPassFamily(bytes.IsUnpacked ? null : bytes.Packed, report, source.Item1.Select(contract => contract.Capture.SourceOrdinaryPass).ToArray(),
                    source.Item2.Features, source.Item1.SelectMany(contract => contract.Capture.StoredUnexposedInputs).Distinct(StringComparer.Ordinal).ToArray(),
                    cameraCapture: true, retainOriginalInstancingCapability: source.Item2.RetainsInstancing, snapshot: bytes.IsUnpacked ? null : snapshot, expandedSnapshot: bytes.IsUnpacked ? bytes : null);
            }
            var contracts = ReadCameraCapturePasses(bytes, report, null);
            captureContracts = contracts;
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                var cohorts = contracts.Select(contract => ReadMaterialFeatureCohorts(passes[contract.Capture.SourceOrdinaryPass], UsesLegacyKeywordSchema(tree))).ToArray();
                return new PreviewMaterialPassFamily(bytes.IsUnpacked ? null : bytes.Packed, report, contracts.Select(contract => contract.Capture.SourceOrdinaryPass).ToArray(),
                    cohorts.SelectMany(cohort => cohort.Features).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray(),
                    contracts.SelectMany(contract => contract.Capture.StoredUnexposedInputs).Distinct(StringComparer.Ordinal).ToArray(),
                    cameraCapture: true, retainOriginalInstancingCapability: cohorts.Any(cohort => cohort.RetainsInstancing), snapshot: bytes.IsUnpacked ? null : snapshot, expandedSnapshot: bytes.IsUnpacked ? bytes : null);
            });
        }

        private static bool IsCaptureRequirement(ShaderRuntimeRequirement requirement) => requirement.Kind == "NamedGrabPass"
            || requirement.Kind == "UnnamedGrabPass" || requirement.Kind == "PerObjectGrabPass" || requirement.Kind == "OriginalPerObjectPackedCapture"
            || requirement.Kind == "OriginalFresnelPerObjectPackedCapture" || requirement.Kind == "TypedMonoArrayCapture";

        private static bool HasOriginalSourceCapture(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpsCapture" || requirement.Kind == "UnadmittedOriginalSpiCapture");

        private static Tuple<PreviewMonoShaderContract[], MaterialFeatureCohorts> ReadOriginalSourceCapture(PreparationArchive bytes,
            ShaderConversionReport report, IReadOnlyDictionary<string, bool> selectedStates)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                bool flatSpi = report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiCapture");
                var staticCamera = flatSpi && report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource != null
                    || requirement.PassIndex == 2 && requirement.OriginalSpiSource != null)
                    ? OriginalSpiCaptureCameraAliasProof.Create(tree, report, assets.file.Metadata.UnityVersion, assets.file.Header.Endianness)
                    : null;
                int dimension = staticCamera?.CaptureTextureDimension ?? (flatSpi ? ValidateFlatSpiInitialCapture(tree, report) : 2);
                var result = ReadInitialCapture(tree, assets, manager, report, selectedStates, true, dimension, originalCamera: staticCamera);
                if (flatSpi && dimension == 2)
                    foreach (var contract in result.Item1)
                    {
                        contract.Capture.RequiresSingleViewCamera = true;
                        contract.DeferredRequirements = contract.DeferredRequirements.Concat(new[] {
                            "Flat-SPI capture uses the current full single-view camera and named first-use lifetime only within the controlled draw sequence. Original pixels, source eye/viewport delivery and host-global capture publication remain unfulfilled; XR is unsupported."
                        }).ToArray();
                    }
                if (flatSpi && dimension == 5)
                    foreach (var contract in result.Item1)
                        contract.DeferredRequirements = contract.DeferredRequirements.Concat(new[] {
                            "Original SPI array capture retains exact source envelopes, selectors, paired-camera fields and XY arithmetic. Every capture sample's layer is the physical eye routed by the linked original vertex stage. The current owner must provide matching full-eye array slices, projection/orientation, capture order and exact Material/renderer-slot lifetime; no original source pixels or dispatch producer is supplied."
                        }).ToArray();
                return result;
            });

        private static Tuple<PreviewMonoShaderContract[], MaterialFeatureCohorts> ReadInitialCapture(AssetTypeValueField tree,
            AssetsTools.NET.Extra.AssetsFileInstance assets, AssetsTools.NET.Extra.AssetsManager manager,
            ShaderConversionReport report, IReadOnlyDictionary<string, bool> selectedStates, bool originalSource, int textureDimension = 2,
            Lazy<StoredMaterialOwner[]> storedOwners = null, OriginalSpiCaptureCameraAliasProof originalCamera = null)
        {
            var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count >= 2 && passes.Count <= 64 && Number(passes[0], "m_Type") == 2
                && passes.Skip(1).All(pass => Number(pass, "m_Type") == 0),
                "Initial capture preview requires one initial capture followed by ordinary passes.");
            var requirements = report.RuntimeRequirements.Where(requirement => originalSource
                ? requirement.Kind == "UnadmittedOriginalSpsCapture" || requirement.Kind == "UnadmittedOriginalSpiCapture" : IsCaptureRequirement(requirement)).ToArray();
            Require(requirements.Length == 1 && requirements[0].SubShaderIndex == 0 && requirements[0].PassIndex == 0,
                "Initial capture preview needs the exact preserved primary capture report.");
            foreach (var stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" }
                .Where(name => passes[0].Children.Any(child => child.FieldName == name)))
                Require(Items(Get(passes[0], stage), "m_SubPrograms").Count == 0, "Capture removal cannot discard shader programs.");
            Require(Number(passes[0], "m_ProgramMask") == 0, "Capture removal requires a programless record.");
            var cameras = Enumerable.Range(1, passes.Count - 1).Where(index =>
            {
                var modes = Items(Get(Get(passes[index], "m_State"), "m_Tags"), "tags")
                    .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(tag => Get(tag, "second").AsString).ToArray();
                return modes.Length <= 1 && (modes.Length == 0 || modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));
            }).ToArray();
            Require(cameras.Length >= 1 && cameras.Length <= 8 && (!originalSource || cameras.Length == 1),
                "Initial capture needs one to eight complete ordinary camera continuations; original-source capture requires one.");
            bool legacy = UsesLegacyKeywordSchema(tree);
            var cameraCohorts = cameras.Select(index => ReadMaterialFeatureCohorts(passes[index], legacy)).ToArray();
            var featureDomain = new HashSet<string>(cameraCohorts.SelectMany(cohort => cohort.Features), StringComparer.Ordinal);
            if (selectedStates != null)
                Require(featureDomain.SetEquals(selectedStates.Keys), "Selected capture features differ from the complete camera continuation domain.");
            string texture = Get(passes[0], "m_TextureName").AsString;
            // The source report retains the authored empty name; only native delivery uses Unity's unnamed capture binding.
            string binding = string.IsNullOrEmpty(texture) ? "_GrabTexture" : texture;
            Require(requirements[0].BindingName == (originalSource ? texture : binding), "Initial capture binding differs from its exact report.");
            storedOwners ??= new Lazy<StoredMaterialOwner[]>(() => ReadStoredMaterialOwners(assets, manager, report.ShaderPathId));
            var selectedContracts = new List<PreviewMonoShaderContract>();
            bool ordinaryCaptureConsumer = false;
            var sourceValidation = originalSource ? new OriginalSourceOccurrenceValidation() : null;
            bool retainedFlatSpiInstances = originalCamera != null
                && report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource != null);
            originalCamera?.ValidateSource(tree, report);
            for (int cameraIndex = 0; cameraIndex < cameras.Length; cameraIndex++)
            {
                int cameraPass = cameras[cameraIndex];
                var cohorts = cameraCohorts[cameraIndex];
                var selectedFeatures = selectedStates == null ? null
                    : cohorts.Features.ToDictionary(feature => feature, feature => selectedStates[feature], StringComparer.Ordinal);
                if (selectedFeatures != null)
                    Require(cohorts.States.Any(state => state.All(pair => selectedFeatures[pair.Key] == pair.Value)),
                        "Selected capture features have no proved non-instanced source cohort.");
                var capture = new PreviewCameraCapturePlan(binding, !string.IsNullOrEmpty(texture), 0, cameraPass, cameraPass - 1,
                    PreviewCameraCaptureArtifact.Hash(passes[0].WriteToByteArray(assets.file.Header.Endianness)),
                    PreviewCameraCaptureArtifact.Hash(passes[cameraPass].WriteToByteArray(assets.file.Header.Endianness)), textureDimension, originalCamera?.ShadowPassSha256);
                PreviewMonoShaderContract selected = null;
                var validated = new List<PreviewMonoShaderContract>();
                // The unnamed capture belongs to the complete immutable feature family.
                // A selected cohort can omit its sample while retaining the authored capture.
                // Recheck the bounded stored domain before accepting that selected cohort.
                foreach (var states in selectedFeatures == null || string.IsNullOrEmpty(texture) ? cohorts.States : new[] { selectedFeatures })
                {
                    if (retainedFlatSpiInstances)
                        Require(originalCamera.ObjectSelectors.All(name => states.TryGetValue(name, out bool enabled) && !enabled),
                            "The proved flat-SPI capture requires its explicit non-instanced selector state.");
                    var contract = ReadTree(tree, report, legacy, cameraPass, states, cameraCapture: capture,
                        originalSourceValidation: sourceValidation, retainedFlatSpiCaptureInstances: retainedFlatSpiInstances);
                    if (originalCamera != null)
                    {
                        PreparedCaptureOrdinaryDispatch.QualifyOriginalSpiSelection(originalCamera,
                            contract.CaptureVertexPrograms, contract.CapturePixelPrograms);
                        ReadOriginalSpiCaptureArrayDepth(contract, originalCamera);
                    }
                    Require(contract.HasNonInstancedViewer
                        && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name == "UnityDrawCallInfo"
                            || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)),
                        "Initial capture cannot bind an original instance array or producer.");
                    Require(contract.Textures.Where(input => input.Name == binding).All(input => input.Dimension == textureDimension),
                        "Initial capture input differs from its proved resource dimension.");
                    ordinaryCaptureConsumer |= contract.Textures.Any(input => input.Name == binding);
                    contract.PassIndex = cameraPass - 1; contract.PrimaryPassCount = passes.Count - 1;
                    contract.SerializedPassTypes = passes.Skip(1).Select(pass => Number(pass, "m_Type")).ToArray();
                    contract.NativePassLayouts = ReadNativePassLayouts(tree, (subIndex, passIndex) => subIndex != 0 || passIndex != 0);
                    contract.AuthoredSubshaderPassCounts = subs.Select((sub, index) => Items(sub, "m_Passes").Count - (index == 0 ? 1 : 0)).ToArray();
                    contract.DeferredRequirements = contract.DeferredRequirements.Concat(new[] {
                        "Current capture precedes the selected SPI camera continuation. Noncamera passes, fallback and all procedural source variants remain preserved without scheduling or original producers; original source pixels and packed SPS viewports remain unqualified."
                    }).ToArray();
                    ReadStoredNullTextureOwners(contract, tree, assets, manager, storedOwners: storedOwners);
                    if (selectedFeatures == null || selectedFeatures.All(state => states[state.Key] == state.Value))
                    {
                        validated.Add(contract);
                        if (selected == null) selected = contract;
                    }
                }
                Require(selected != null, "Selected capture features have no proved non-instanced source cohort.");
                RecordOriginallyUnexposedCaptureInputs(capture, tree, validated, assets, manager, storedOwners);
                if (originalCamera != null)
                {
                    foreach (var input in validated.SelectMany(contract => contract.Textures).Where(input => input.CurrentCaptureArrayDepth != null))
                        Require(capture.StoredUnexposedInputs.Contains(input.Name) && (!input.CurrentCaptureArrayDepth.HasTexelSizeField
                            || capture.StoredUnexposedInputs.Contains(OriginalSpiCaptureCameraAliasProof.DepthTexelSize)),
                            "Original-SPI array depth has no proved stored Material input absence.");
                    if (validated.Any(contract => contract.HasOriginalSpiPairedCaptureDepth))
                    {
                        IReadOnlyDictionary<string, int> properties = null;
                        try { properties = ReadNativeMaterialPropertyTypes(parsed); }
                        catch (InvalidDataException) { /* Ambiguous properties cannot use optional native group retention. */ }
                        if (properties != null)
                            foreach (var contract in validated) contract.ReadPairedCaptureNativeMaterialProperties(properties);
                    }
                }
                selectedContracts.Add(selected);
            }
            Require(!string.IsNullOrEmpty(texture) || ordinaryCaptureConsumer,
                "An unnamed initial capture needs a complete ordinary camera consumer of _GrabTexture.");
            var declared = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props").Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
            Require(!declared.Contains(binding) && !declared.Contains(binding + "_TexelSize"),
                "An authored capture input requires its original material provider.");
            foreach (var owner in storedOwners.Value)
            {
                var saved = Get(owner.Tree, "m_SavedProperties");
                foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    foreach (var entry in Items(saved, bank))
                    {
                        string property = Get(entry, "first").AsString;
                        Require(property != binding && property != binding + "_TexelSize", "An authored capture override cannot be replaced.");
                        Require(property != "_CameraDepthTexture" || declared.Contains(property), "An authored depth override requires its original producer.");
                    }
            }
            // Only the original-source caller consumes the cohort, and it permits one
            // continuation. Converted families build their feature union from every
            // returned source pass in ReadCameraCaptureFamily.
            return Tuple.Create(selectedContracts.ToArray(), cameraCohorts[0]);
        }

        private static void RecordOriginallyUnexposedCaptureInputs(PreviewCameraCapturePlan capture,
            AssetTypeValueField tree, IEnumerable<PreviewMonoShaderContract> contracts,
            AssetsTools.NET.Extra.AssetsFileInstance assets, AssetsTools.NET.Extra.AssetsManager manager,
            Lazy<StoredMaterialOwner[]> storedOwners = null)
        {
            var declared = new HashSet<string>(Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
            var selected = contracts.ToArray();
            var textures = selected.SelectMany(contract => contract.Textures).Where(input => !declared.Contains(input.Name)
                && input.Dimension >= 2 && input.Dimension <= 6).GroupBy(input => input.Name, StringComparer.Ordinal).ToArray();
            Require(textures.All(group => group.All(input => input.Dimension == group.First().Dimension)), "Capture feature cohorts disagree on native texture dimension.");
            capture.OriginallyUnexposedTextureDimensions = new ReadOnlyDictionary<string, int>(textures.ToDictionary(group => group.Key, group => group.First().Dimension, StringComparer.Ordinal));
            capture.OriginallyUnexposedInputs = Array.AsReadOnly(textures.Select(group => group.Key).OrderBy(name => name, StringComparer.Ordinal).ToArray());
            var owners = storedOwners?.Value ?? ReadStoredMaterialOwners(assets, manager, selected[0].Report.ShaderPathId);
            foreach (var contract in selected) contract.StoredMaterialOwners = owners.Select(owner => owner.PathId).ToArray();
            if (owners.Length == 0) return;
            var stored = new HashSet<string>(StringComparer.Ordinal);
            foreach (var owner in owners)
            {
                var saved = Get(owner.Tree, "m_SavedProperties");
                foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    foreach (var entry in Items(saved, bank)) stored.Add(Get(entry, "first").AsString);
            }
            var fields = selected.SelectMany(contract => contract.Buffers).SelectMany(buffer => buffer.Fields)
                .Where(field => !field.UnreadByProgram && !field.UnconsumedVarying).Select(field => field.Name);
            capture.StoredUnexposedInputs = Array.AsReadOnly(fields.Concat(selected.SelectMany(contract => contract.Textures).Select(input => input.Name))
                .Where(name => !declared.Contains(name) && !stored.Contains(name)).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        }
    }
}
