using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.Unity.PreviewCameraCaptureArtifact;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    /// <summary>The exact source authority behind a private stock-color companion.</summary>
    public enum RetainedStockCameraShaderRole
    {
        /// <summary>Retained camera color programs selected by a paired camera role proof.</summary>
        RetainedCamera,
        /// <summary>Ordinary camera color programs reused by the retained stock camera set.</summary>
        OrdinaryCamera,
        /// <summary>Qualified stock companion that needs no compatibility input service.</summary>
        ServiceFreeCompanion,
        /// <summary>Sole authored color pass using preserved native Material input ownership.</summary>
        NativeAuthoredSoleCamera,
        /// <summary>Qualified named scene-color capture continuation.</summary>
        PreparedNamedCapture,
        /// <summary>Enabled native particle trail using a verified static MONO source.</summary>
        StaticMonoParticleTrail,
        /// <summary>Native particle body using the prepared current-camera MONO role.</summary>
        CurrentMonoParticleBody,
        /// <summary>One static scene draw with verified native MONO and SPI programs.</summary>
        NativeScene
    }

    /// <summary>Authenticated private color pass for a retained camera's complete Material array.</summary>
    /// <remarks>This cold receipt grants no rendering admission. Only an owned conditional native stock consumer may
    /// include its private tag. The original Shader, all original programs and full conversion report remain intact.</remarks>
    public sealed class PreparedRetainedStockCameraShader
    {
        /// <summary>Private LightMode tag for retained stock color renderer lists.</summary>
        public const string ColorPassTag = "SCRetainedStockCameraColor";
        /// <summary>Source conversion report used to create this private color projection.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Preparation profile that supplies the retained stock camera draw.</summary>
        public RetainedStockCameraShaderRole Role { get; }
        /// <summary>Retained camera proof when the selected role uses it, otherwise null.</summary>
        public RetainedCameraRoleProof RetainedRole { get; }
        /// <summary>Sole authored color proof when the selected role uses it, otherwise null.</summary>
        public NativeAuthoredSoleCameraArtifact NativeRole { get; }
        internal Original2021PlayerCameraArtifact PlayerTrailRole { get; }
        internal bool RequiresTrailMaterialProof { get; private set; }
        internal bool TrailOnly => PlayerTrailRole != null || RequiresTrailMaterialProof;
        internal StaticMonoCameraArtifact StaticMonoTrailRole { get; }
        /// <summary>Exact service-free companion proof when the role needs one, otherwise null.</summary>
        public ServiceFreeStaticShaderProof ServiceFreeRole { get; }
        internal bool IsNativeCameraCompanion => Role == RetainedStockCameraShaderRole.ServiceFreeCompanion
            && ServiceFreeRole != null && Report.NativeUrpCamera != null;
        internal RetainedStockStereoSelection StereoSelection { get; }
        internal PreviewNamedGlobalTexturePropertyReceipt OptionalAudio { get; private set; }
        internal OriginalAuthoredSubshaderSelectionData StructuralPrimary { get; }
        // Both receipts exclude object-instanced variants and banks in the submitted program.
        internal bool RequiresStaticCopy => PlayerTrailRole != null || StructuralPrimary != null
            || StereoSelection?.StaticDraw != null;
        internal PreparedNamedCaptureShader CaptureRole { get; }
        internal bool HasNoColorInput { get; }
        internal PreparedRetainedStockDepthInput DepthInput { get; }
        internal IReadOnlyList<long> AddressedMaterialIds { get; private set; }
        internal int SceneSourcePass { get; private set; }
        internal bool NativeScene => Role == RetainedStockCameraShaderRole.NativeScene;
        /// <summary>Original texture alias read from URP's pre-transparent scene image, or null.</summary>
        public string SceneColorBinding { get; private set; }
        /// <summary>Whether the private draw needs the current camera's resolved opaque image.</summary>
        public bool RequiresOpaqueSceneColor => SceneColorBinding != null;
        /// <summary>True when the opaque image approximates an authored per-object snapshot.</summary>
        public bool ApproximatesPerObjectCapture { get; private set; }
        /// <summary>Whether this projection consumes a camera-depth resource.</summary>
        public bool RequiresCameraDepth => DepthInput != null;
        /// <summary>Signed PathID of the private Shader in the source member.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>Serialized name of the private Shader used for native metadata validation.</summary>
        public string PrivateShaderName { get; }
        /// <summary>SHA-256 of the source Shader payload used during preparation.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the emitted private Shader payload.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Authored LightMode value used to authenticate the source pass.</summary>
        public string SourceLightMode { get; }
        /// <summary>Authored spelling of the source LightMode tag key.</summary>
        public string SourceLightModeTagName { get; }
        /// <summary>Whether the native authored or named-capture role requires the private stereo selector.</summary>
        public bool RequiresStereoSelector => NativeRole != null || CaptureRole != null;
        /// <summary>Whether the execution Material must select the compatibility keyword.</summary>
        public bool RequiresCompatibilityKeyword { get; }
        /// <summary>Typed camera buffer bindings requested by this role.</summary>
        public IReadOnlyList<RuntimeBufferPlan> CameraBufferPlans { get; }
        internal IReadOnlyList<string> CameraGlobalWriteNames { get; }
        /// <summary>SHA-256 digests of the program envelopes recorded for this projection.</summary>
        public IReadOnlyList<string> ProgramEnvelopeSha256 { get; }
        /// <summary>Original selector names used only by the separately preserved caster, never by a retained color record.</summary>
        public IReadOnlyList<string> CasterOnlyKeywords { get; }
        /// <summary>Complete original/added selector names from every stored primary-camera program record, without a platform filter.</summary>
        public IReadOnlyList<string> RetainedCameraSelectorKeywords { get; }
        /// <summary>Exact retained source camera-pass payload authenticated before its private LightMode-only projection.</summary>
        public string RetainedCameraPassSha256 { get; }
        private readonly HashSet<string> retainedCameraSelectors;
        internal readonly CurrentMonoParticleBodyStockProof CurrentMonoParticleBody;
        internal bool IsOutsideRetainedCameraSelectorDomain(string name)
            => retainedCameraSelectors != null && !retainedCameraSelectors.Contains(name);
        internal bool RequiresTriangleMesh { get; private set; }
        /// <summary>Always false. The camera set still validates live owners and resources before publishing.</summary>
        public bool RuntimeAdmissionAllowed => false;

        private PreparedRetainedStockCameraShader(PreparedNamedCaptureShader capture)
        {
            CaptureRole = capture; Report = capture.Report; Role = RetainedStockCameraShaderRole.PreparedNamedCapture;
            PrivateShaderPathId = capture.PrivateShaderPathId; PrivateShaderName = capture.PrivateShaderName;
            SourceShaderSha256 = capture.SourceShaderSha256; PrivateShaderSha256 = capture.PrivateShaderSha256;
            SourceLightMode = capture.SourceLightMode; SourceLightModeTagName = capture.SourceLightModeTagName;
            CameraBufferPlans = Array.Empty<RuntimeBufferPlan>(); ProgramEnvelopeSha256 = capture.ProgramEnvelopeSha256;
            // RetainedStockCaptureResources copies the scene image into its owned texture.
            // The texture and capture banks bind to the private Material, leaving global writes to the view.
            CameraGlobalWriteNames = Array.Empty<string>();
            CasterOnlyKeywords = Array.Empty<string>(); RetainedCameraSelectorKeywords = Array.Empty<string>();
            RequiresCompatibilityKeyword = true;
        }
        internal static PreparedRetainedStockCameraShader FromPreparedCapture(PreparedNamedCaptureShader capture)
        {
            if (capture == null || capture.SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture
                || capture.Capture.TextureDimension != 2
                || !(capture.CanUseNativeCameraForProbePass || capture.CurrentCameraClosure != null
                    && (capture.Capture.Named || capture.CurrentCameraClosure.Proof.UrpOpaqueUnnamedCapture)))
                throw new NotSupportedException("Retained stock capture needs an exact URP Texture2D and a certified camera binding or a named native-camera probe pass.");
            return new PreparedRetainedStockCameraShader(capture);
        }

        private PreparedRetainedStockCameraShader(OriginalPrivateShaderProjection projection, ShaderConversionReport report,
            RetainedStockCameraShaderRole role, RetainedCameraRoleProof retained, ServiceFreeStaticShaderProof serviceFree,
            string sourceMode, string sourceModeTagName, RuntimeBufferPlan[] plans, string[] hashes, string[] casterOnlyKeywords,
            string[] cameraSelectorKeywords, string cameraPassSha256, NativeAuthoredSoleCameraArtifact nativeRole, bool hasNoColorInput, PreparedRetainedStockDepthInput depthInput,
            RetainedStockStereoSelection stereoSelection, StaticMonoCameraArtifact staticMonoTrail, CurrentMonoParticleBodyStockProof particleBody,
            OriginalAuthoredSubshaderSelectionData structuralPrimary, Original2021PlayerCameraArtifact playerTrail,
            ShaderRuntimeRequirement textureOnlyReflection)
        {
            PlayerTrailRole = playerTrail;
            StructuralPrimary = structuralPrimary;
            TextureOnlyReflection = textureOnlyReflection;
            Report = report; Role = role; RetainedRole = retained; ServiceFreeRole = serviceFree; NativeRole = nativeRole;
            StaticMonoTrailRole = staticMonoTrail; CurrentMonoParticleBody = particleBody;
            PrivateShaderPathId = projection.PrivateId;
            PrivateShaderName = Get(projection.PrivateTree, "m_Name").AsString;
            SourceShaderSha256 = projection.SourceSha256;
            PrivateShaderSha256 = projection.PrivateSha256;
            SourceLightMode = sourceMode; SourceLightModeTagName = sourceModeTagName; CameraBufferPlans = Array.AsReadOnly(plans);
            ProgramEnvelopeSha256 = Array.AsReadOnly(hashes);
            CasterOnlyKeywords = Array.AsReadOnly(casterOnlyKeywords);
            RetainedCameraSelectorKeywords = Array.AsReadOnly(cameraSelectorKeywords ?? Array.Empty<string>());
            RetainedCameraPassSha256 = cameraPassSha256;
            if (retained != null || nativeRole?.AuthoredPrimary != null || staticMonoTrail != null || structuralPrimary != null)
                retainedCameraSelectors = new HashSet<string>(cameraSelectorKeywords, StringComparer.Ordinal);
            HasNoColorInput = hasNoColorInput; DepthInput = depthInput; StereoSelection = stereoSelection;
            AddressedMaterialIds = depthInput?.MaterialPathIds;
            CameraGlobalWriteNames = Array.AsReadOnly(plans.Select(plan => plan.BindingName)
                .Concat(depthInput == null ? Array.Empty<string>() : new[] { PreparedRetainedStockDepthInput.TextureName })
                .Distinct(StringComparer.Ordinal).ToArray());
            if (stereoSelection != null && (!ReferenceEquals(stereoSelection.Report, report) || stereoSelection.SourceShaderSha256 != SourceShaderSha256))
                throw new NotSupportedException("Retained stereo projection lost its exact complete source/report proof.");
            if (depthInput != null && !ReferenceEquals(depthInput.StereoSelection, stereoSelection))
                throw new NotSupportedException("Retained stock depth lost its owning executable-selection receipt.");
            RequiresCompatibilityKeyword = nativeRole != null || staticMonoTrail != null
                || !NativeScene && report.RuntimeRequirements.Any(requirement => requirement.Kind == "MaterialKeyword");
        }

        // Conversion has already selected each MONO/SPI pair against the original
        // programs. Bind that result to this exact report and its material owners.
        // The ordinary converted shader remains the public object in the bundle.
        internal static PreparedRetainedStockCameraShader CreateScene(PreparationArchive archive,
            ShaderConversionReport report, BundleConverter.ScenePass scene, IReadOnlyList<PreparedMaterialSourceOwner> owners,
            out PreparationArchive output, OriginalPrivateShaderProjection.ArchiveWorkspace workspace)
        {
            static bool OverridesImage(PreparedMaterialSourceOwner owner, string texture)
                => owner.HasSavedProperty(texture) || owner.HasSavedProperty(texture + "_TexelSize");

            Require(owners.Count > 0, "The scene draw has no local material owner.");
            var ids = new long[owners.Count];
            for (int i = 0; i < owners.Count; i++)
            {
                var owner = owners[i];
                Require(ReferenceEquals(owner.Report, report) && owner.Material.MemberName == report.SerializedFile
                    && owner.Shader.PathId == report.ShaderPathId
                    && (scene.Color == null || !OverridesImage(owner, BundleConverter.ScenePass.OpaqueTexture)
                        && !OverridesImage(owner, scene.Color))
                    && (!scene.Depth || !OverridesImage(owner, PreparedRetainedStockDepthInput.TextureName)),
                    "A scene material has another owner or overrides a camera image.");
                ids[i] = owner.Material.PathId;
            }
            Array.Sort(ids);
            var primary = report.RuntimeRequirements.SingleOrDefault(r => r.AuthoredSubshaderSelection != null)?.AuthoredSubshaderSelection;
            string mode = null, tagName = null;
            string[] hashes = null, sourceSelectors = null;
            bool hasNoColorInput = false;
            var projection = OriginalPrivateShaderProjection.Create(archive, report, (source, version, bigEndian) =>
            {
                var original = Get(source, "m_ParsedForm");
                var sourceSubs = Items(original, "m_SubShaders");
                Require(!bigEndian && sourceSubs.Count == 1, "Scene source has another shader layout.");
                var passes = Items(sourceSubs[0], "m_Passes");
                Require(passes.Count == scene.SourcePass + 1 && (scene.SourcePass == 0 || Number(passes[0], "m_Type") == 2),
                    "Scene source has an unproved pass.");
                PrivateColorPass.ReadMode(Items(Get(Get(passes[scene.SourcePass], "m_State"), "m_Tags"), "tags"),
                    out tagName, out mode, "Ambiguous scene source mode.", "Unexpected scene source mode.");
                var basis = scene.Shader;
                var form = Get(basis, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1 &&
                    Get(original, "m_PropInfo").WriteToByteArray(false).SequenceEqual(Get(form, "m_PropInfo").WriteToByteArray(false)),
                    "The scene projection changed material properties or pass scope.");
                Require(ShaderSerializationSchema.TryRead(basis, out var schema), "Unsupported scene shader schema.");
                var draw = Items(subs[0], "m_Passes")[0];
                // Packed parameter names can live outside the pass name table.
                hasNoColorInput = !schema.IsPlayer && !Items(Get(form, "m_PropInfo"), "m_Props").Any(p => Get(p, "m_Name").AsString == "_Color")
                    && !Items(draw, "m_NameIndices").Any(pair => Get(pair, "first").AsString == "_Color")
                    && !ContainsColorState(Get(draw, "m_State"));
                var result = basis.Clone();
                var privateForm = Get(result, "m_ParsedForm");
                var sub = Items(privateForm, "m_SubShaders")[0];
                var tags = Items(Get(Get(Items(sub, "m_Passes")[0], "m_State"), "m_Tags"), "tags");
                int index = PrivateColorPass.ReadMode(tags, out _, out string projected,
                    "Ambiguous scene pass mode.", "Unsupported scene draw.");
                Require(index >= 0 && projected == "SRPDefaultUnlit", "The native scene draw lost its unlit role.");
                Get(tags[index], "first").AsString = "LightMode";
                Get(tags[index], "second").AsString = ColorPassTag;
                var payload = basis.WriteToByteArray(false);
                string name = "Hidden/ShaderConversion/RetainedStockCamera/" + Hash(payload);
                Get(result, "m_Name").AsString = Get(privateForm, "m_Name").AsString = name;
                Require(PrivateColorPass.MatchesColorSource(basis, result, payload, false),
                    "Private tagging changed scene program data.");
                if (primary != null)
                {
                    // Unity includes the dormant fallback's selectors in the
                    // source keyword space. Only the signed primary owns this draw.
                    sourceSelectors = schema.IsPlayer ? Items(original, "m_KeywordNames").Select(name => name.AsString).ToArray()
                        : ReadCompleteCameraSelectorKeywords(passes[scene.SourcePass]);
                    Require(primary.AuthoredSubshaderCount == 1 && primary.AuthoredPasses.Count == passes.Count &&
                        primary.DependencyRootCount == Items(result, "m_Dependencies").Count &&
                        primary.FallbackName == Get(privateForm, "m_FallbackName").AsString &&
                        Items(Get(sourceSubs[0], "m_Tags"), "tags").Any(t => Get(t, "first").AsString == primary.TagName &&
                            Get(t, "second").AsString == primary.TagValue), "The private scene draw lost its authenticated primary.");
                    PrivateColorPass.AppendTag(Get(Get(sub, "m_Tags"), "tags"), primary.TagName, primary.TagValue, "Scene");
                    Get(privateForm, "m_FallbackName").AsString = "";
                    ShaderFields.ReplaceArray(ShaderFields.Array(Get(result, "m_Dependencies")), new List<AssetTypeValueField>());
                }
                var programs = schema.IsPlayer ? PlayerParticleTrailStockProof.Programs(result)
                    : ShaderMetadataAccess.ReadLayout(result, schema.EntrySize, version, true, false).TargetPrograms.ToArray();
                hashes = programs.Select(Hash).ToArray();
                return result;
            }, workspace);
            output = projection.Archive;
            var depth = scene.Depth ? new PreparedRetainedStockDepthInput(report, ids, null) : null;
            return new PreparedRetainedStockCameraShader(projection, report, RetainedStockCameraShaderRole.NativeScene,
                null, null, mode, tagName, Array.Empty<RuntimeBufferPlan>(), hashes, Array.Empty<string>(), sourceSelectors, null,
                null, hasNoColorInput, depth, null, null, null, primary, null, null)
            {
                SceneSourcePass = scene.SourcePass, SceneColorBinding = scene.Color,
                ApproximatesPerObjectCapture = scene.PerObject, AddressedMaterialIds = depth?.MaterialPathIds ?? Array.AsReadOnly(ids)
            };
        }

        // Stock keeps the mono programs too. Only use the SPI role's direction
        // equivalent when every selectable fragment has the same single-light
        // layout. The original report still requires the complete draw producer.
        private static ShaderConversionReport MainLightView(ShaderConversionReport report, StructuralMaterialCameraArtifact camera)
        {
            string alias = camera.UrpMainLightBinding;
            Require(ReferenceEquals(camera.Report, report) && alias != null
                && report.RuntimeBufferPlans.Count(p => p.SourceBufferName == "UnityLighting") == 1
                && report.RuntimeRequirements.Count(r => r.Kind == "LegacyLightingLayoutProducer") == 1
                && report.RuntimeRequirements.Any(r => r.Kind == "LegacyLightingLayoutProducer"
                    && r.BindingName == alias && r.SubShaderIndex == 0 && r.PassIndex == 0),
                "The stock light equivalent needs one exact camera producer.");
            foreach (var stage in report.StructuralStageOccurrences.Stages)
            {
                var banks = stage.RuntimeBufferPlans;
                Require(banks != null && banks.Count(p => p.SourceBufferName == "UnityLighting") == (stage.Stage == "Fragment" ? 1 : 0)
                    && banks.All(p => p.SourceBufferName != "UnityLighting" || p.BindingName == alias
                        && StructuralMaterialCameraRoleProof.IsMainLightDirection(p)),
                    "A stock variant needs another light input.");
            }
            var plans = report.RuntimeBufferPlans.ToArray();
            int index = Array.FindIndex(plans, p => p.SourceBufferName == "UnityLighting");
            var bank = plans[index];
            Require(bank.BindingName == alias && StructuralMaterialCameraRoleProof.IsMainLightDirection(bank),
                "The stock camera light differs from its selected direction.");
            plans[index] = new RuntimeBufferPlan(bank.SourceBufferName, alias, bank.ByteSize, bank.Parameters, RuntimeBufferLifetime.Camera);
            var inputs = report.RuntimeRequirements.Where(r => r.Kind != "LegacyLightingLayoutProducer").ToArray();
            return new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                report.VertexConversions, report.StageConversions, plans, inputs, report.MonoToSpi, report.StructuralStageOccurrences)
                { SerializedFile = report.SerializedFile, ShaderPathId = report.ShaderPathId };
        }

        internal TextureInput NativeHdrTexture { get; private set; }
        internal ShaderRuntimeRequirement TextureOnlyReflection { get; }

        private static ShaderRuntimeRequirement DiscardedPassReflectionCandidate(ShaderConversionReport report)
        {
            if (report.StructuralStageOccurrences == null || report.MonoToSpi != null) return null;
            var requirements = report.RuntimeRequirements;
            var scheduled = requirements.Where(value => value.Kind == "PassScheduling").OrderBy(value => value.PassIndex).ToArray();
            if (scheduled.Length != 2 || scheduled[0].PassIndex != 0 || scheduled[1].PassIndex != 1
                || scheduled.Any(value => value.SubShaderIndex != 0 || value.BindingName != "")
                || requirements.Any(value => value.Kind != "PassScheduling" && value.Kind != "NativeReflectionProbeTexture"
                    && value.Kind != "ConstantBuffer" && value.Kind != "MaterialKeyword"))
                return null;
            var textures = requirements.Where(value => value.Kind == "NativeReflectionProbeTexture").ToArray();
            return textures.Length == 1 && textures[0].SubShaderIndex == 0 && textures[0].PassIndex == 0
                && textures[0].BindingName == "unity_SpecCube0" && LegacyNativePerDrawServices.Validate(textures[0], out _)
                ? textures[0] : null;
        }

        internal static bool HasNativeHdrInputs(ShaderConversionReport report)
        {
            if (report.RuntimeBufferPlans.Count == 0 || report.RuntimeRequirements.Count != report.RuntimeBufferPlans.Count + 3) return false;
            foreach (var input in report.RuntimeRequirements)
                if (input.Kind == "OriginalCubemapHdrDecode" || input.Kind == "OriginalPanoramicMaterial") return true;
            return false;
        }

        // Only reuse the diagnostic's material proof. The original report still has to
        // pass independent stereo replay, and the loaded owner must retain its texture.
        private static ShaderConversionReport NativeHdrCameraView(PreparationArchive archive,
            ShaderConversionReport report, out TextureInput texture)
        {
            bool cube = report.RuntimeRequirements.Any(r => r.Kind == "OriginalCubemapHdrDecode");
            var contract = cube ? ReadNativeCubemapHdrDiagnostic(archive.Packed, report)
                : ReadNativePanoramicDiagnostic(archive.Packed, report);
            Require(cube ? IsNativeCubemapHdrMaterialGlobals(contract) : IsNativePanoramicMaterialGlobals(contract),
                "Stock HDR needs the complete native material layout.");
            texture = contract.Textures[0];
            var inputs = report.RuntimeRequirements.Where(r => cube
                ? r.Kind != "OriginalCubemapHdrDecode" && r.Kind != "NativeGlobalBuffer"
                : r.Kind != "OriginalPanoramicMaterial").ToArray();
            Require(inputs.Count(r => r.Kind == "ConstantBuffer") == report.RuntimeBufferPlans.Count
                && inputs.Count(r => r.Kind == "MaterialKeyword") == 1
                && inputs.Length == report.RuntimeBufferPlans.Count + 1, "Stock HDR has additional input requirements.");
            return new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                report.VertexConversions, report.StageConversions, report.RuntimeBufferPlans, inputs, report.MonoToSpi, report.StructuralStageOccurrences)
                { SerializedFile = report.SerializedFile, ShaderPathId = report.ShaderPathId };
        }

        internal static PreparedRetainedStockCameraShader Create(PreparationArchive archive, ShaderConversionReport report,
            RetainedCameraArtifact retainedOwner, NativeAuthoredSoleCameraArtifact nativeRole, out PreparationArchive output,
            OriginalPrivateShaderProjection.ArchiveWorkspace workspace = null, StaticMonoCameraArtifact staticMonoTrail = null,
            CurrentMonoParticleBodyStockProof particleBody = null, Original2021PlayerCameraArtifact playerTrail = null,
            StructuralMaterialCameraArtifact mainLight = null, PreviewNamedGlobalTexturePropertyReceipt optionalAudio = null, bool allowPointLights = false,
            PreparationArchive nativeHdrSource = null, ServiceFreeStaticShaderProof nativeProof = null)
        {
            TextureInput nativeHdrTexture = null;
            var textureOnlyReflection = DiscardedPassReflectionCandidate(report);
            bool serviceFree = report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0;
            var role = particleBody != null ? RetainedStockCameraShaderRole.CurrentMonoParticleBody : staticMonoTrail != null ? RetainedStockCameraShaderRole.StaticMonoParticleTrail
                : retainedOwner != null ? RetainedStockCameraShaderRole.RetainedCamera
                : nativeRole != null ? RetainedStockCameraShaderRole.NativeAuthoredSoleCamera : serviceFree ? RetainedStockCameraShaderRole.ServiceFreeCompanion : RetainedStockCameraShaderRole.OrdinaryCamera;
            nativeProof?.ValidateReport(report);
            var serviceProof = nativeProof ?? (serviceFree && !archive.IsUnpacked
                ? ServiceFreeStaticShaderProof.Read(archive.LegacyBytes, report) : null);
            RetainedCameraRoleProof retainedProof = null;
            string mode = null, modeTagName = null; string[] hashes = null; RuntimeBufferPlan[] plans = null;
            string[] casterOnlyKeywords = new string[0], cameraSelectorKeywords = null;
            string cameraPassSha256 = null;
            bool hasNoColorInput = false, trailProof = false, geometry = false;
            PreparedRetainedStockDepthInput depthInput = null;
            RetainedStockStereoSelection stereoSelection = null;
            OriginalAuthoredSubshaderSelectionData structuralPrimary = null;
            bool stereoInputs = role == RetainedStockCameraShaderRole.OrdinaryCamera && playerTrail == null
                && mainLight == null && RetainedStockStereoSelection.IsCandidate(report)
                && (RetainedStockStereoSelection.HasCameraInputs(report) || optionalAudio?.SupportsInactiveAudioTexture == true);
            if (!stereoInputs || optionalAudio?.SupportsInactiveAudioTexture != true || optionalAudio.SavedGlow != null
                || !report.RuntimeRequirements.Any(r => r.Kind == "NativeGlobalTexture" && r.BindingName == "_AudioTexture"))
                optionalAudio = null;
            var projection = optionalAudio == null
                ? OriginalPrivateShaderProjection.Create(archive, report, (source, version, bigEndian) => Project(source, version, bigEndian, null), workspace)
                : OriginalPrivateShaderProjection.Create(archive, report, Project, workspace);
            AssetTypeValueField Project(AssetTypeValueField source, string version, bool bigEndian, Func<long, AssetTypeValueField> readSibling)
            {
                if (serviceFree && serviceProof == null)
                    serviceProof = ServiceFreeStaticShaderProof.ReadProjectionSource(source, version, bigEndian, report,
                        () => archive.ProofSnapshotSha256, archive.UsesExpandedProofSnapshot);
                AssetTypeValueField basis;
                IReadOnlyList<ShaderRuntimeRequirement> requirements;
                AssetTypeValueField discardedPass = null;
                if (playerTrail != null)
                {
                    Require(!bigEndian && retainedOwner == null && nativeRole == null && staticMonoTrail == null && particleBody == null
                        && ReferenceEquals(playerTrail.Report, report), "Player particle trails require exactly one authenticated camera role.");
                    basis = PlayerParticleTrailStockProof.Project(source, playerTrail, out plans);
                    requirements = Array.Empty<ShaderRuntimeRequirement>();
                }
                else if (particleBody != null)
                {
                    Require(!bigEndian && retainedOwner == null && nativeRole == null && staticMonoTrail == null
                        && ReferenceEquals(particleBody.Report, report), "Particle body must have its exact authored family and no competing camera owner.");
                    basis = particleBody.Project(source, version);
                    plans = particleBody.Plans;
                    requirements = Array.Empty<ShaderRuntimeRequirement>();
                }
                else if (staticMonoTrail != null)
                {
                    Require(!bigEndian && retainedOwner == null && nativeRole == null && ReferenceEquals(staticMonoTrail.Report, report),
                        "The static-MONO particle trail requires its single exact authored source and camera proof.");
                    basis = StaticMonoParticleTrailStockProof.Project(source, staticMonoTrail, version);
                    plans = StaticMonoParticleTrailStockProof.Plans();
                    requirements = Array.Empty<ShaderRuntimeRequirement>();
                    var originalPasses = Items(Items(Get(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                    cameraPassSha256 = Hash(originalPasses[0].WriteToByteArray(false));
                    cameraSelectorKeywords = ReadCompleteCameraSelectorKeywords(Items(Items(Get(basis, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes").Single());
                }
                else if (retainedOwner != null)
                {
                    var existing = retainedOwner.Proof;
                    Require(ReferenceEquals(existing.Report, report), "Retained stock source belongs to another report.");
                    // The owner proved the exact version and the complete canonical little-endian Shader payload.
                    retainedProof = report.StructuralStageOccurrences.SourceUnityVersion == version
                        && Hash(source.WriteToByteArray(false)) == existing.SourceShaderSha256
                        ? existing : RetainedCameraRoleProof.Create(source, report, version);
                    Require(retainedProof.SourceShaderSha256 == existing.SourceShaderSha256
                        && retainedProof.PrivateShaderSha256 == retainedOwner.PrivateShaderSha256,
                        "Retained stock source differs from the already proved camera owner.");
                    basis = retainedProof.CopyPrivateTree(); requirements = retainedProof.CameraRequirements;
                    plans = retainedProof.CameraBufferPlans.ToArray();
                    var sourcePasses = Items(Items(Get(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                    var privateCamera = Items(Items(Get(basis, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes").Single();
                    var sourceCameraBytes = sourcePasses[0].WriteToByteArray(bigEndian);
                    Require(privateCamera.WriteToByteArray(bigEndian).SequenceEqual(sourceCameraBytes),
                        "Retained stock camera selector scope differs from its complete authenticated source pass.");
                    cameraSelectorKeywords = ReadCompleteCameraSelectorKeywords(sourcePasses[0]);
                    cameraPassSha256 = Hash(sourceCameraBytes);
                    casterOnlyKeywords = SelectorNames(sourcePasses[1]).Except(SelectorNames(sourcePasses[0]), StringComparer.Ordinal)
                        .OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
                }
                else if (nativeRole != null)
                {
                    Require(ReferenceEquals(nativeRole.Report, report) && retainedOwner == null
                        && Hash(source.WriteToByteArray(bigEndian)) == nativeRole.SourceShaderSha256,
                        "Native sole-camera stock source differs from its exact authenticated artifact.");
                    // This typed execution receipt closes its camera/native Material inputs.
                    // The complete original requirements remain on Report, unfulfilled for source execution.
                    basis = nativeRole.CopyPrivateTree(); requirements = Array.Empty<ShaderRuntimeRequirement>();
                    plans = nativeRole.CameraBufferPlans.ToArray();
                    Require(Hash(basis.WriteToByteArray(bigEndian)) == nativeRole.ExecutionShaderSha256,
                        "Native sole-camera stock execution differs from its full alias proof.");
                    if (nativeRole.AuthoredPrimary != null)
                    {
                        var originals = Items(Items(Get(source, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
                        var originalPass = nativeRole.MaterialCamera != null ? originals[0] : originals.Single();
                        cameraSelectorKeywords = ReadCompleteCameraSelectorKeywords(nativeRole.MaterialCamera == null ? originalPass
                            : Items(Items(Get(basis, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single());
                        cameraPassSha256 = Hash(originalPass.WriteToByteArray(bigEndian));
                    }
                }
                else
                {
                    if (OwnedShaderSelection.IsRequired(report) && !RetainedStockStereoSelection.IsCandidate(report))
                    {
                        if (role == RetainedStockCameraShaderRole.OrdinaryCamera && !bigEndian && report.StructuralStageOccurrences != null)
                            structuralPrimary = OrdinaryPrimary(report);
                        Require(structuralPrimary != null, "A stock companion cannot replace another selection or scheduling owner.");
                    }
                    Require(textureOnlyReflection != null || !OwnedUnlitMultipass.IsScheduled(report), "A stock companion cannot replace another selection or scheduling owner.");
                    var view = mainLight == null ? report : MainLightView(report, mainLight);
                    if (stereoInputs) view = RetainedStockStereoSelection.CameraView(report, optionalAudio, allowPointLights);
                    if (nativeHdrSource != null && role == RetainedStockCameraShaderRole.OrdinaryCamera
                        && !stereoInputs && mainLight == null && playerTrail == null)
                        view = NativeHdrCameraView(nativeHdrSource, report, out nativeHdrTexture);
                    if (textureOnlyReflection != null)
                    {
                        Require(!bigEndian && ReferenceEquals(view, report) && retainedOwner == null && nativeRole == null,
                            "Discarded stock companion requires its original structural color and exact reflection texture.");
                        var sourceSubs = Items(Get(source, "m_ParsedForm"), "m_SubShaders");
                        Require(sourceSubs.Count == 1 && Items(sourceSubs[0], "m_Passes").Count == 2,
                            "Discarded stock companion needs the exact two-pass source.");
                        discardedPass = Items(sourceSubs[0], "m_Passes")[1];
                        Require(Items(Get(Get(discardedPass, "m_State"), "m_Tags"), "tags")
                            .All(tag => !string.Equals(Get(tag, "first").AsString, "LightMode", StringComparison.OrdinalIgnoreCase)),
                            "Discarded stock companion needs two untagged authored passes.");
                        var inputs = report.RuntimeRequirements.Where(value => value.Kind != "PassScheduling"
                            && !ReferenceEquals(value, textureOnlyReflection)).ToArray();
                        // This view is private to the validation below. The original report and its
                        // reflection requirement remain owned by the projection and raster guard.
                        view = new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                            report.VertexConversions, report.StageConversions, report.RuntimeBufferPlans, inputs, report.MonoToSpi,
                            report.StructuralStageOccurrences) { SerializedFile = report.SerializedFile, ShaderPathId = report.ShaderPathId };
                    }
                    var ordinary = !stereoInputs && role == RetainedStockCameraShaderRole.OrdinaryCamera
                        && RetainedStockStereoSelection.IsCandidate(report)
                        ? report.RuntimeRequirements.FirstOrDefault(r => r.Kind == "RetainedObjectInstancingSelection")?.ObjectInstancingSelection : null;
                    Require(SupportContract.ValidateReports(new[] { view }, out var reason, ordinaryInstancingPreflight: ordinary,
                        retainedStock: mainLight != null || stereoInputs), "Stock companion inputs: " + reason);
                    basis = source; requirements = view.RuntimeRequirements; plans = view.RuntimeBufferPlans.ToArray();
                    if (serviceProof != null && (nativeProof != null || !archive.IsUnpacked))
                        Require(Hash(source.WriteToByteArray(bigEndian)) == serviceProof.ShaderSha256,
                            "Service-free stock companion differs from its proved payload.");
                    if (discardedPass != null)
                    {
                        basis = source.Clone();
                        var primary = Items(Get(basis, "m_ParsedForm"), "m_SubShaders")[0];
                        var primaryPasses = Items(primary, "m_Passes");
                        ShaderFields.ReplaceArray(ShaderFields.Array(Get(primary, "m_Passes")),
                            new List<AssetTypeValueField> { primaryPasses[0] });
                    }
                    if (report.NativeUrpCamera != null)
                    {
                        // The exact source proof covers both subshaders. A private
                        // stock companion draws only the selected URP color pass.
                        basis = source.Clone();
                        var subshaders = Get(Get(basis, "m_ParsedForm"), "m_SubShaders");
                        var active = Items(Get(basis, "m_ParsedForm"), "m_SubShaders")[0];
                        ShaderFields.ReplaceArray(ShaderFields.Array(subshaders), new List<AssetTypeValueField> { active });
                    }
                }
                foreach (var plan in plans)
                    Require(SupportContract.ValidatePlan(plan, out var reason, retainedStock: true), "Retained stock camera bank: " + reason);

                var form = Get(basis, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1,
                    "Retained stock needs one exact private color pass.");
                Require(Items(form, "m_Dependencies").Count == 0 && (structuralPrimary == null
                    ? string.IsNullOrEmpty(Get(form, "m_FallbackName").AsString) && Items(basis, "m_Dependencies").Count == 0
                    : !string.IsNullOrEmpty(structuralPrimary.FallbackName)
                        && Items(basis, "m_Dependencies").Count == structuralPrimary.DependencyRootCount),
                    "Retained stock private color cannot retain another executable dependency or fallback.");
                var pass = Items(subs[0], "m_Passes")[0];
                geometry = role == RetainedStockCameraShaderRole.OrdinaryCamera && playerTrail == null && mainLight == null
                    && structuralPrimary == null && !stereoInputs && !RetainedStockStereoSelection.IsCandidate(report)
                    && report.StructuralStageOccurrences != null && Number(pass, "m_ProgramMask") == 14;
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == (geometry ? 14 : 6)
                    && !ShaderSerializationSchema.ProceduralInstancing(pass)
                    && (playerTrail != null || Items(Get(pass, "progVertex"), "m_SubPrograms").Count != 0
                    && Items(Get(pass, "progFragment"), "m_SubPrograms").Count != 0
                    && (Items(Get(pass, "progGeometry"), "m_SubPrograms").Count != 0) == geometry
                    && new[] { "progHull", "progDomain" }.All(stage => Items(Get(pass, stage), "m_SubPrograms").Count == 0)),
                    "Retained stock requires complete non-procedural color programs with a supported stage layout.");
                var tags = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags");
                int modeIndex = PrivateColorPass.ReadMode(tags, out modeTagName, out mode,
                    "Retained stock source has ambiguous LightMode declarations.", "The source pass has another scheduling role.");
                Require(ShaderSerializationSchema.TryRead(basis, out var schema) && schema.IsPlayer == (playerTrail != null),
                    "Retained stock requires the exact metadata schema of its prepared role.");
                var programs = playerTrail != null ? PlayerParticleTrailStockProof.Programs(basis)
                    : ShaderMetadataAccess.ReadLayout(basis, schema.EntrySize, version, true, false).TargetPrograms.ToArray();
                Require(programs.Length != 0 && programs.Length == report.OutputProgramCount,
                    "Retained stock source program table differs from its complete report.");
                if (role == RetainedStockCameraShaderRole.OrdinaryCamera && playerTrail == null)
                {
                    if (RetainedStockStereoSelection.IsCandidate(report))
                    {
                        stereoSelection = RetainedStockStereoSelection.Read(source, pass, report, version, bigEndian, programs);
                        if (stereoInputs) stereoSelection.RequireDeadFogCoordinates(pass, programs);
                        cameraSelectorKeywords = stereoSelection.StoredSelectorKeywords.ToArray();
                        cameraPassSha256 = stereoSelection.SourcePassSha256;
                    }
                    else
                    {
                        // Replay authenticates the original dependency and fallback hashes, the
                        // primary tag, complete pass and all added programs before projection.
                        var replay = CurrentUrpForwardAdapterProof.VerifyStructuralReplay(source, report, version, programs);
                        if (discardedPass != null)
                        {
                            Require(mode.Length == 0 && DiscardedColorPassProof.Matches(discardedPass, programs),
                                "The second stock pass does not prove unconditional discard without side effects for every stored program.");
                            textureOnlyReflection = DiscardedPassReflectionCandidate(replay);
                            Require(textureOnlyReflection != null, "The opaque stock cube differs from its complete structural source replay.");
                        }
                        if (geometry) PreviewGeometryStageProof.ValidateStock(pass, programs, !schema.HasLocalKeywordArrays, report);
                        if (structuralPrimary != null)
                        {
                            Require(string.Equals(structuralPrimary.AuthoredPassLightModes[0], mode, StringComparison.OrdinalIgnoreCase)
                                && string.IsNullOrEmpty(Get(pass, "m_UseName").AsString) && string.IsNullOrEmpty(Get(pass, "m_TextureName").AsString),
                                "Retained stock needs its original color mode without a UsePass or grab dependency.");
                            cameraSelectorKeywords = ReadCompleteCameraSelectorKeywords(pass);
                            cameraPassSha256 = Hash(pass.WriteToByteArray(bigEndian));
                        }
                    }
                }
                if (requirements.Any(requirement => requirement.Kind == "CameraDepthTexture"))
                {
                    Require(role == RetainedStockCameraShaderRole.OrdinaryCamera,
                        "Retained stock depth needs its exact complete ordinary structural camera replay.");
                    depthInput = PreparedRetainedStockDepthInput.Read(archive, source, pass, report, bigEndian, stereoSelection);
                }
                // Keep this projection private to particle trails. The selected cohort must
                // still prove its complete native banks and stored owners before use.
                trailProof = retainedProof != null && requirements.Any(r => r.Kind == "UnadmittedOriginalTextureValue")
                    && HasNativeAuthoredMaterialGroupReport(report);
                foreach (var requirement in requirements)
                    Require(requirement.Kind == "ConstantBuffer"
                        || trailProof && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                            && (requirement.Kind == "UnadmittedOriginalGlobalValue"
                                || requirement.Kind == "UnadmittedOriginalTextureValue" && requirement.NativeTexture?.TextureDimension == 2
                                || requirement.Kind == "NativeGlobalBuffer" && (requirement.NativeBuffer?.SourceBufferName == "$Globals"
                                    || requirement.NativeBuffer?.SourceBufferName == "Props")) || requirement.Kind == "MaterialKeyword"
                        || requirement.Kind == "PassRouting"
                        || structuralPrimary != null && requirement.Kind == OwnedShaderSelection.AuthoredPrimaryKind
                            && ReferenceEquals(requirement.AuthoredSubshaderSelection, structuralPrimary)
                        || stereoSelection != null && requirement.Kind == OwnedShaderSelection.StereoModeKind
                            && ReferenceEquals(requirement.StereoModeSelection, stereoSelection.Modes)
                        || stereoSelection?.StaticDraw != null && requirement.Kind == "RetainedObjectInstancingSelection"
                            && ReferenceEquals(requirement.ObjectInstancingSelection, stereoSelection.StaticDraw)
                        || depthInput != null && requirement.Kind == "CameraDepthTexture"
                            && requirement.BindingName == PreparedRetainedStockDepthInput.TextureName
                        || retainedProof != null && (requirement.Kind == "OriginalAuthoredSubshaderSelection"
                            || requirement.Kind == "PassScheduling" && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                                && string.Equals(requirement.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase)),
                        "The first retained stock family has an additional input/selection role: " + requirement.Kind);
                // The capability flag is not an executable object-instancing cohort. Keep it
                // unchanged; prove every stored original/added selector and native bank instead.
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
                // All stored cohorts share this name table. Absence here and from the
                // property/state declarations is stronger than absence in one selector.
                hasNoColorInput = !Items(Get(form, "m_PropInfo"), "m_Props").Any(property => Get(property, "m_Name").AsString == "_Color")
                    && !names.Values.Contains("_Color") && !ContainsColorState(Get(pass, "m_State"));
                foreach (var record in new[] { "progVertex", "progFragment", "progGeometry" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms")))
                {
                    var selectors = record.Children.Where(field => field.FieldName == "m_KeywordIndices"
                        || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                        .SelectMany(field => Items(record, field.FieldName)).Select(index => names[index.AsInt]);
                    if (stereoSelection?.StaticDraw != null && selectors.Contains("INSTANCING_ON"))
                    {
                        // These records were replayed and authenticated by Read. They
                        // remain unmarked, outside the private non-instanced draw.
                        RetainedStockStereoSelection.RequireTransformOnlyInstance(record, names);
                        continue;
                    }
                    Require(!selectors.Any(name => name == "INSTANCING_ON" || name == "PROCEDURAL_INSTANCING_ON"
                            || name == "DOTS_INSTANCING_ON" || name == "STEREO_MULTIVIEW_ON" && stereoSelection == null)
                        && Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0
                        && Items(record, "m_ConstantBuffers").All(bank => Items(bank, "m_StructParams").Count == 0
                            && !names[Number(bank, "m_NameIndex")].StartsWith("UnityInstancing_", StringComparison.Ordinal)
                            && names[Number(bank, "m_NameIndex")] != "UnityDrawCallInfo"),
                        "Retained stock requires the complete classic non-object-instanced source and added selector/resource domain.");
                }
                hashes = programs.Select(Hash).ToArray();
                // Keep the source read-only. Reuse the same serialization for identity and the inverse edit check.
                var basisBytes = basis.WriteToByteArray(bigEndian);
                var result = basis.Clone(); var privateForm = Get(result, "m_ParsedForm");
                string name = "Hidden/ShaderConversion/RetainedStockCamera/" + Hash(basisBytes);
                Get(result, "m_Name").AsString = name; Get(privateForm, "m_Name").AsString = name;
                var privatePass = Items(Items(privateForm, "m_SubShaders")[0], "m_Passes")[0];
                var privateTagsField = Get(Get(Get(privatePass, "m_State"), "m_Tags"), "tags");
                var privateTags = Items(Get(Get(privatePass, "m_State"), "m_Tags"), "tags");
                if (modeIndex < 0) PrivateColorPass.AppendTag(privateTagsField, "LightMode", ColorPassTag, "Retained stock");
                else
                {
                    var tag = privateTags[modeIndex];
                    Get(tag, "first").AsString = "LightMode"; Get(tag, "second").AsString = ColorPassTag;
                }

                if (optionalAudio != null)
                    PreparedOrdinaryCameraShader.RestoreAudioProperties(privateForm, report, optionalAudio, Hash(basisBytes), readSibling, bigEndian);
                Require(PrivateColorPass.MatchesColorSource(basis, result, basisBytes, bigEndian, optionalAudio != null),
                    "Retained stock projection changed data outside its private names and sole LightMode.");
                if (structuralPrimary != null)
                {
                    // Only the verified private color submission omits the dormant fallback.
                    Get(privateForm, "m_FallbackName").AsString = "";
                    ShaderFields.ReplaceArray(ShaderFields.Array(Get(result, "m_Dependencies")), new List<AssetTypeValueField>());
                }
                // The full inverse comparison above includes the compressed player table.
                if (playerTrail == null)
                {
                    var privatePrograms = ShaderMetadataAccess.ReadLayout(result, schema.EntrySize, version, true, false).TargetPrograms;
                    Require(PrivateColorPass.SamePrograms(privatePrograms, programs),
                        "Retained stock projection changed an original/added program envelope.");
                }
                return result;
            }
            output = projection.Archive;
            return new PreparedRetainedStockCameraShader(projection, report, role, retainedProof, serviceProof, mode, modeTagName, plans, hashes,
                casterOnlyKeywords, cameraSelectorKeywords, cameraPassSha256, nativeRole, hasNoColorInput, depthInput,
                stereoSelection, staticMonoTrail, particleBody, structuralPrimary, playerTrail, textureOnlyReflection)
                { RequiresTrailMaterialProof = trailProof, OptionalAudio = optionalAudio, RequiresTriangleMesh = geometry, NativeHdrTexture = nativeHdrTexture };
        }

        internal static bool IsStructuralPrimaryCandidate(ShaderConversionReport report)
            => report.StructuralStageOccurrences != null && OrdinaryPrimary(report) != null;

        private static OriginalAuthoredSubshaderSelectionData OrdinaryPrimary(ShaderConversionReport report)
        {
            OriginalAuthoredSubshaderSelectionData primary = null;
            foreach (var item in report.RuntimeRequirements)
            {
                if (item.Kind == OwnedShaderSelection.StereoModeKind || item.Kind == "CameraDepthTexture") return null;
                if (item.Kind == OwnedShaderSelection.AuthoredPrimaryKind) primary = item.AuthoredSubshaderSelection;
            }
            return primary;
        }

        private static string[] ReadCompleteCameraSelectorKeywords(AssetTypeValueField pass)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
            var programs = pass.Children.Where(field => field.Children.Any(child => child.FieldName == "m_SubPrograms")).ToArray();
            Require(programs.Any(field => field.FieldName == "progVertex") && programs.Any(field => field.FieldName == "progFragment"),
                "Retained camera selector scope has no complete stored vertex/fragment metadata.");
            var knownStages = new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };
            var knownSelectors = new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" };
            var keywords = new HashSet<string>(StringComparer.Ordinal);
            foreach (var program in programs)
            {
                Require(knownStages.Contains(program.FieldName, StringComparer.Ordinal), "Retained camera selector scope has unknown stored stage metadata.");
                // Do not filter GPU program type, tier, original/added status or target platform.
                foreach (var record in Items(program, "m_SubPrograms"))
                {
                    var selectors = record.Children.Where(field => field.FieldName.IndexOf("Keyword", StringComparison.Ordinal) >= 0).ToArray();
                    Require(selectors.Length != 0 && selectors.All(field => knownSelectors.Contains(field.FieldName, StringComparer.Ordinal)),
                        "Retained camera selector scope has unknown or absent keyword metadata.");
                    foreach (var selector in selectors)
                    foreach (var index in Items(record, selector.FieldName))
                    {
                        Require(names.TryGetValue(index.AsInt, out string name) && !string.IsNullOrEmpty(name),
                            "Retained camera selector has no exact source name-table association.");
                        keywords.Add(name);
                    }
                }
            }
            return keywords.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        private static bool ContainsColorState(AssetTypeValueField field)
            => field.Value?.ValueType == AssetValueType.String ? field.AsString == "_Color"
                : field.Children.Any(ContainsColorState);

        private static IEnumerable<string> SelectorNames(AssetTypeValueField pass)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
            return new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms"))
                .SelectMany(record => record.Children.Where(field => field.FieldName == "m_KeywordIndices"
                    || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                    .SelectMany(field => Items(record, field.FieldName)).Select(index => names[index.AsInt]))
                .Distinct(StringComparer.Ordinal);
        }
    }
}
