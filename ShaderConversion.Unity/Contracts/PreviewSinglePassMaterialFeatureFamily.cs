using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Reads a complete original-MONO single pass with independently validated material feature cohorts.</summary>
        /// <remarks>Native Material/global selectors are resolved later and remain guarded until unregistration.
        /// Discovery inspects preserved soft-particle cohorts without granting their camera/depth producers.
        /// Only structurally supported no-depth selections can use native line geometry; selecting a soft
        /// cohort still rejects until its original camera/depth delivery is qualified.</remarks>
        /// <param name="convertedArtifactBytes">Verified converted artifact containing the exact report Shader and its stored Material owners.</param>
        /// <param name="report">Complete typed original-MONO report; original providers and full buffer words remain unfulfilled.</param>
        /// <param name="family">The immutable feature family, or null when the report/topology is outside this profile.</param>
        /// <returns>True after every observed cohort and stored input ownership check passes.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Metadata or report/source identity disagrees.</exception>
        public static bool TryReadSinglePassMonoMaterialFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadSinglePassMonoMaterialFeatureFamily(convertedArtifactBytes, report, out family, null);

        internal static bool TryReadSinglePassMonoMaterialFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (report.MonoToSpi == null || report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null)) return false;
            family = WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                Require(assets.file.Metadata.UnityVersion == report.MonoToSpi.SourceVersion, "MONO feature report differs from its exact source serialized version.");
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                if (subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1 || Get(parsed, "m_FallbackName").AsString.Length != 0) return null;
                var pass = Items(subs[0], "m_Passes")[0];
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || Get(pass, "m_HasInstancingVariant").AsBool
                    || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool
                    || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return null;
                bool legacy = UsesLegacyKeywordSchema(tree);
                ValidateMonoFeatureAssociations(pass, report, legacy);
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                if (cohorts.RetainsInstancing) return null;
                var properties = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props").Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
                var unexposed = new HashSet<string>(StringComparer.Ordinal);
                bool hasNoDepth = false;
                foreach (var states in cohorts.States)
                {
                    var contract = ReadTree(tree, report, legacy, 0, states, inspectUnqualifiedMonoFeatureDepth: true);
                    if (!HasSelectedUnqualifiedMonoDepth(contract))
                    {
                        if (!PreviewNativeLineInputs.HasLayout(contract)) return null;
                        hasNoDepth = true;
                    }
                    foreach (var input in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name).Concat(contract.Textures.Select(texture => texture.Name)))
                        if (!properties.Contains(input)) unexposed.Add(input);
                }
                if (!hasNoDepth) return null;
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                    .Where(material => Number(Get(material, "m_Shader"), "m_FileID") == 0 && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length != 0 && HasNoNonModifiableTextures(tree), "MONO feature inputs require exact stored local Material owners without immutable texture overrides.");
                foreach (var owner in owners)
                {
                    var saved = Get(owner, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                        foreach (var entry in Items(saved, bank)) Require(!unexposed.Contains(Get(entry, "first").AsString), "An unexposed MONO feature input has a stored authored value: " + Get(entry, "first").AsString);
                }
                return new PreviewMaterialPassFamily(convertedArtifactBytes, report, new[] { 0 }, cohorts.Features, unexposed.ToArray(), singlePassNativeInputs: true, snapshot: snapshot);
            });
            return family != null;
        }

        internal static bool HasSelectedUnqualifiedMonoDepth(PreviewMonoShaderContract contract)
            => HasSelectedUnqualifiedMonoDepth(contract.Report, contract.Textures);

        private static bool HasSelectedUnqualifiedMonoDepth(ShaderConversionReport report, IEnumerable<TextureInput> textures)
            => report.MonoToSpi != null && textures.Any(texture => report.RuntimeRequirements
                .Any(requirement => requirement.Kind == "MonoToSpiParticleDepth" && requirement.BindingName == texture.Name));

        private static void ValidateMonoFeatureAssociations(AssetTypeValueField pass, ShaderConversionReport report, bool legacy)
        {
            var variants = report.MonoToSpi.Variants;
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                && report.OutputProgramCount - report.OriginalProgramCount == variants.Count && report.StageConversions.Count == variants.Count,
                "MONO feature report must associate every added stage program.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var stages = new[] { "progVertex", "progFragment" }.Select(stage => Items(Get(pass, stage), "m_SubPrograms")).ToArray();
            Require(stages.SelectMany(records => records).Count(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)) == variants.Count,
                "MONO feature report differs from the added selector table.");
            for (int index = 0; index < variants.Count; index++)
            {
                var variant = variants[index]; var conversion = report.StageConversions[index];
                int gpuType = variant.VersionToken == (variant.Vertex ? 0x10040u : 0x40u) ? (variant.Vertex ? 15 : 17)
                    : variant.VersionToken == (variant.Vertex ? 0x10050u : 0x50u) ? (variant.Vertex ? 16 : 18) : -1;
                Require(gpuType >= 0 && conversion.VersionToken == variant.VersionToken && conversion.StereoInstancing
                    && conversion.Stage == (variant.Vertex ? "Vertex" : "Fragment"), "MONO feature stage/model association disagrees.");
                var records = stages[variant.Vertex ? 0 : 1];
                var selected = records.Where(record => Number(record, "m_BlobIndex") == report.OriginalProgramCount + index).ToArray();
                Require(selected.Length == 1, "MONO feature added program identity is missing or conflicting.");
                var added = selected[0];
                string[] Global(AssetTypeValueField record) => Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(value => names[value.AsInt]).ToArray();
                string[] Local(AssetTypeValueField record) => legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(value => names[value.AsInt]).ToArray();
                bool MatchesSource(AssetTypeValueField record) => Number(record, "m_GpuProgramType") == gpuType
                    && Number(record, "m_ShaderHardwareTier") == variant.HardwareTier
                    && Global(record).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(variant.GlobalKeywords)
                    && Local(record).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(variant.LocalKeywords);
                Require(Number(added, "m_GpuProgramType") == gpuType && Number(added, "m_ShaderHardwareTier") == variant.HardwareTier
                    && Global(added).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(variant.GlobalKeywords.Concat(new[] { SupportContract.Keyword, "STEREO_INSTANCING_ON" }).OrderBy(key => key, StringComparer.Ordinal))
                    && Local(added).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(variant.LocalKeywords)
                    && records.Count(record => Number(record, "m_BlobIndex") >= 0 && Number(record, "m_BlobIndex") < report.OriginalProgramCount && MatchesSource(record)) == 1,
                    "MONO feature selector has no exact preserved source stage/selector identity.");
            }
        }

        /// <summary>Reads a unique primary camera pass whose complete original-source report contains distinct non-instanced material feature layouts.</summary>
        /// <param name="convertedArtifactBytes">Verified converted artifact containing the report's exact typed Shader and stored local Material owners.</param>
        /// <param name="report">Complete original source conversion report; original data and draw obligations remain unfulfilled.</param>
        /// <param name="family">The immutable feature family on success, or null when the report/topology is outside this profile.</param>
        /// <returns>True after all source associations and supported typed feature cohorts pass, with at least one complete typed state.
        /// False leaves family null when report shape, source kind or topology belongs to another profile; eligible malformed provenance throws.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">The typed metadata, source associations or stored input ownership disagree.</exception>
        /// <exception cref="NotSupportedException">A candidate cohort requires unsupported inputs, instancing or a conflicting owner.</exception>
        /// <remarks>FPFC diagnostics select the original Material's effective feature state with an explicit non-instanced cohort when available.
        /// A complete retained-source absence proof can preserve its instancing capability without adding a selector or instance producer;
        /// this includes unscheduled ordinary vertex/fragment passes and does not qualify their rendering topology.
        /// Original instance arrays stay preserved and unbound. Native absence of an unexposed texture remains absence;
        /// this reader supplies no texture, original provider, source viewport or runtime admission.
        /// Opaque retained cohorts are excluded only from discovery; Resolve rejects an unsupported selected cohort,
        /// and Refresh continues to guard the complete effective selector domain.
        /// A separate flat genuine original-SPI source route authenticates all unchanged source/added stages and resolves
        /// scalar/vector layouts independently. Only selected bloom-consuming cohorts need the existing observed current-camera
        /// publication after source/added physical-eye coordinate and sample proof. Exact native owner getters and selectors
        /// remain guarded; this does not widen complete native-array or Int32 Material-group policies.
        /// Other authored passes and subshaders remain preserved and unscheduled. Native registration must still qualify the active primary topology.</remarks>
        public static bool TryReadSinglePassMaterialFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadSinglePassMaterialFeatureFamily(convertedArtifactBytes, report, out family, null);

        internal static bool TryReadSinglePassMaterialFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null))
                return TryReadOriginalSpiMaterialFeatureFamily(convertedArtifactBytes, report, out family, snapshot);
            bool typedNativeCohorts = report.RuntimeRequirements.Any(requirement => requirement.NativeMonoCohort != null);
            if (!typedNativeCohorts && !report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null)) return false;
            family = WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                Require(subs.Count > 0 && subs.Count <= 64, "Invalid authored subshader count.");
                var passes = Items(subs[0], "m_Passes");
                Require(passes.Count > 0 && passes.Count <= 64, "Invalid preview pass count.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var candidates = new List<int>();
                for (int index = 0; index < passes.Count; index++)
                {
                    var candidate = passes[index];
                    if (Number(candidate, "m_Type") != 0) return null;
                    var modes = Items(Get(Get(candidate, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Get(tag, "second").AsString).ToArray();
                    if (modes.Length > 1) return null;
                    if (modes.Length == 1 && modes[0].Length != 0
                        && !modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                        && !modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)) continue;
                    var names = Items(candidate, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    if (!new[] { "progVertex", "progFragment" }.All(stage => Items(Get(candidate, stage), "m_SubPrograms")
                        .Any(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                            && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")))) return null;
                    candidates.Add(index);
                }
                if (candidates.Count != 1) return null;
                int cameraPass = candidates[0];
                var pass = passes[cameraPass];
                Require(report.OriginalProgramCount > 0 && report.OutputProgramCount > report.OriginalProgramCount
                    && report.StageConversions.Count == report.OutputProgramCount - report.OriginalProgramCount,
                    "The feature family requires source associations for every added program.");
                Require(Number(pass, "m_ProgramMask") == 6
                    && (!ReadSerializationSchema(tree).HasProceduralFlag || !Get(pass, "m_HasProceduralInstancingVariant").AsBool)
                    && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                    "Single-pass features require ordinary vertex/fragment stages without procedural instancing.");
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                if (cohorts.Features.Length == 0 && !typedNativeCohorts) return null;
                // Validate every preserved association, including unsupported opaque cohorts,
                // before deciding which effective states have a complete typed layout.
                var nativeAssociations = ValidateNativeMonoCohortAssociations(tree, report, legacy);
                var properties = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props").Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
                var unexposed = new HashSet<string>(StringComparer.Ordinal);
                bool hasTypedState = false;
                foreach (var states in cohorts.States)
                {
                    if (nativeAssociations != null && !HasCompleteTypedNativeMonoState(pass, cameraPass, states, nativeAssociations)) continue;
                    var contract = ReadTree(tree, report, legacy, cameraPass, states);
                    hasTypedState = true;
                    Require(contract.HasNonInstancedViewer && (contract.OriginalSpsView || typedNativeCohorts)
                        && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                            || buffer.Name == "UnityDrawCallInfo"), "Single-pass features cannot bind an original instance array or base.");
                    foreach (var input in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name).Concat(contract.Textures.Select(texture => texture.Name)))
                        if (!properties.Contains(input)) unexposed.Add(input);
                }
                if (!hasTypedState) return null;
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                    .Where(material => Number(Get(material, "m_Shader"), "m_FileID") == 0 && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length != 0 && HasNoNonModifiableTextures(tree), "Single-pass features require exact stored local owners without immutable texture overrides.");
                foreach (var owner in owners)
                {
                    var saved = Get(owner, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                        foreach (var entry in Items(saved, bank)) Require(!unexposed.Contains(Get(entry, "first").AsString), "An unexposed feature input has a stored authored value: " + Get(entry, "first").AsString);
                }
                bool retainedSourceCapability = !cohorts.RetainsInstancing && HasRetainedSourceWithoutObjectInstancing(tree, assets, report);
                return new PreviewMaterialPassFamily(convertedArtifactBytes, report, new[] { cameraPass }, cohorts.Features, unexposed.ToArray(), singlePassNativeInputs: true, retainOriginalInstancingCapability: cohorts.RetainsInstancing || retainedSourceCapability, snapshot: snapshot, retainedSourceWithoutObjectInstancing: retainedSourceCapability);
            });
            return family != null;
        }

        internal bool RetainsOriginalInstancingCapability;
        internal bool NonInstancedOnlyCaptureFamily;

        // Keep source capability distinct from the selected executable. A separately qualified
        // original-SPI instance producer owns its true target selector and retained object banks; ordinary static routes keep false.
        internal bool HasRetainedInstancingCapabilityProfile => HasPreparedNativeCameraStaticCapability
            || CurrentUrpForward?.MatchesStaticSourceInstancing(this) == true || MaterialPassSelection != null
            && (HasOriginalSpiInstancingCapability && OriginalSpiInstancedCamera != null && !HasNonInstancedViewer
                || (HasOriginalSpiInstancingCapability && OriginalSpiInstancedCamera == null
                    || NonInstancedOnlyCaptureFamily && !Original2021DiagnosticView && !NativeSpriteFeatures
                        && Capture != null
                        && !MaterialPassSelection.States.ContainsKey("INSTANCING_ON")
                        && !MaterialPassSelection.States.ContainsKey("PROCEDURAL_INSTANCING_ON")
                        && !MaterialPassSelection.States.ContainsKey("DOTS_INSTANCING_ON")
                    || NativeVariantSelection?.SinglePassNativeInputs == true && SinglePassNativeInputs
                        && OriginalSpsView && Capture == null && NativeScheduling == null
                        && MaterialPassSelection.RetainsSourceInstancingCapability
                        && !MaterialPassSelection.States.Keys.Any(IsObjectInstancingSelector)
                    || RetainedSourceHasNoObjectInstancingPrograms && RetainsOriginalInstancingCapability
                        && SinglePassNativeInputs && OriginalSpsView && Capture == null && NativeScheduling == null
                        && MaterialPassSelection.RetainsSourceInstancingCapability
                        && !MaterialPassSelection.States.Keys.Any(IsObjectInstancingSelector)
                    || AssociatedCameraFeatureSelection && RetainsOriginalInstancingCapability
                        && MaterialPassSelection.RetainsSourceInstancingCapability
                        && !OriginalSpsView && !Original2021DiagnosticView && Capture == null
                        && !MaterialPassSelection.States.Keys.Any(IsObjectInstancingSelector)
                    || RetainsOriginalInstancingCapability && !RetainedSourceHasNoObjectInstancingPrograms
                        && ((SinglePassNativeInputs || NativeMaterialGlobals == NativeMaterialGroup.TypedGlobals || NativeMaterialGlobals == NativeMaterialGroup.OriginalSpsGlobals)
                            && (OriginalSpsView || NativeMonoCohortView || LegacyMaterialInstancingSource?.Matches(this) == true)
                            && MaterialPassSelection.States.TryGetValue("INSTANCING_ON", out var instanced) && !instanced
                            || Capture != null && MaterialPassSelection.States.Any(state => state.Key == "INSTANCING_ON" || state.Key == "PROCEDURAL_INSTANCING_ON")
                                && MaterialPassSelection.States.Where(state => IsObjectInstancingSelector(state.Key)).All(state => !state.Value)))
                && HasNonInstancedViewer
                && !Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                    || buffer.Name == "UnityDrawCallInfo"));

        private PreparedNativeCameraStaticCapability preparedNativeCameraStaticCapability;
        internal bool HasPreparedNativeCameraStaticCapability => preparedNativeCameraStaticCapability?.Matches(this) == true;
        internal bool HasPreparedOriginalSpiStaticCapability => NativeCameraExecutionArtifact is OriginalSpiStaticCameraArtifact
            && HasPreparedNativeCameraStaticCapability;

        internal void PrepareNativeCameraStaticCapability()
        {
            var artifact = NativeCameraExecutionArtifact;
            // A direct family has no private camera artifact. Only its exact stored family
            // and the complete no-object-instancing proof can witness a static draw.
            bool direct = artifact == null && RetainsOriginalInstancingCapability && NativeAuthoredTrailHasNoObjectInstancingPrograms
                && NativeAuthoredMaterialOwnerFamily != null && ReferenceEquals(NativeAuthoredMaterialOwnerFamily.Report, Report);
            bool typed = artifact is StructuralMaterialCameraArtifact && artifact.RetainsSourceInstancingCapability
                && artifact.OwnsExecutionContract(this);
            if (!(direct || typed || artifact is OriginalSpiStaticCameraArtifact
                || artifact is StaticMonoCameraArtifact && artifact.RetainsSourceInstancingCapability && artifact.OwnsExecutionContract(this)
                || artifact is Original2021PlayerCameraArtifact player && player.OwnsExecutionContract(this))) return;
            if (preparedNativeCameraStaticCapability != null)
            {
                Require(preparedNativeCameraStaticCapability.Matches(this), artifact is OriginalSpiStaticCameraArtifact
                    ? "Prepared original-SPI static capability changed its cold association."
                    : "Prepared native camera static capability changed its cold association.");
                return;
            }
            Require((direct || ReferenceEquals(Report, artifact.Report)) && RetainsOriginalInstancingCapability
                && (typed ? StoredNativeMaterialOwner != null && TypedCameraMaterialOwner?.Owns(this, MaterialPassSelection?.Source) == true
                    : UsesNativeAuthoredMaterialGroups && NativeAuthoredMaterialOwnerFamily != null && nativeAuthoredMaterialOwner != null)
                && MaterialPassSelection?.RetainsSourceInstancingCapability == true
                && (direct || artifact.RetainedObjectSelectors.All(name => MaterialPassSelection.States.TryGetValue(name, out bool enabled) && !enabled))
                && MaterialPassSelection.States.Where(state => IsObjectInstancingSelector(state.Key)).All(state => !state.Value)
                && HasNonInstancedViewer && OriginalSpiInstancedCamera == null
                && !Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                    || buffer.Name == "UnityDrawCallInfo"), artifact is OriginalSpiStaticCameraArtifact
                    ? "Original-SPI static capability requires its complete immutable owner, selector and buffer association."
                    : "Native camera static capability requires its complete immutable owner, selector and buffer association.");
            MaterialPassSelection.Validate(MaterialPassSelection.Source);
            if (!typed) nativeAuthoredMaterialOwner.Validate();
            preparedNativeCameraStaticCapability = new PreparedNativeCameraStaticCapability(this, artifact);
        }

        // These associations are immutable after Resolve. Existing source/owner validation keeps dynamic validity separate.
        private sealed class PreparedNativeCameraStaticCapability
        {
            private readonly NativeCameraArtifact artifact;
            private readonly PreviewMaterialPassFamily family;
            private readonly PreviewMaterialPassSelection selection;
            private readonly PreviewStoredNativeMaterialOwner owner;
            private readonly Buffer[] buffers;
            internal PreparedNativeCameraStaticCapability(PreviewMonoShaderContract contract, NativeCameraArtifact artifact)
            {
                this.artifact = artifact; family = contract.NativeAuthoredMaterialOwnerFamily;
                selection = contract.MaterialPassSelection; buffers = contract.Buffers;
                owner = (artifact is StructuralMaterialCameraArtifact) ? contract.StoredNativeMaterialOwner : contract.nativeAuthoredMaterialOwner;
            }
            internal bool Matches(PreviewMonoShaderContract contract)
                => ReferenceEquals(contract.NativeCameraExecutionArtifact, artifact) && ReferenceEquals(contract.Report, artifact == null ? family.Report : artifact.Report)
                    && ReferenceEquals(contract.NativeAuthoredMaterialOwnerFamily, family) && ReferenceEquals(contract.MaterialPassSelection, selection)
                    && (artifact is StructuralMaterialCameraArtifact
                        ? ReferenceEquals(contract.StoredNativeMaterialOwner, owner) && contract.TypedCameraMaterialOwner != null
                            && ReferenceEquals(contract.TypedCameraMaterialGroups?.Artifact, artifact)
                        : ReferenceEquals(contract.nativeAuthoredMaterialOwner, owner) && contract.UsesNativeAuthoredMaterialGroups)
                    && ReferenceEquals(contract.Buffers, buffers) && contract.RetainsOriginalInstancingCapability
                    && contract.HasNonInstancedViewer && contract.OriginalSpiInstancedCamera == null
                    && selection.Source && owner.Original
                    && (!(artifact is Original2021PlayerCameraArtifact player) || player.OwnsQualifiedContract(contract));
        }

        private bool HasOriginalSpiInstancingCapability => OriginalSpiCamera != null && StoredNativeMaterialOwner != null
            && RetainsOriginalInstancingCapability && UsesNativeAuthoredMaterialGroups
            && MaterialPassSelection.RetainsSourceInstancingCapability
            && MaterialPassSelection.States.TryGetValue("INSTANCING_ON", out var instanced)
            && (OriginalSpiInstancedCamera != null || !instanced)
            && MaterialPassSelection.States.Where(state => IsObjectInstancingSelector(state.Key)
                && (OriginalSpiInstancedCamera == null || state.Key != "INSTANCING_ON")).All(state => !state.Value);

        private static bool IsObjectInstancingSelector(string keyword)
            => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON";

        private static OriginalSpsSourceData SelectedOriginalSource(ShaderRuntimeRequirement requirement)
            => requirement.OriginalSpsSource ?? requirement.OriginalInstanceSource?.Source;
    }
}
