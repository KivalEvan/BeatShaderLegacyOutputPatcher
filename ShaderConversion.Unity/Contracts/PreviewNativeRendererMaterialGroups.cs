using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool NativeRendererPropertyBlocks;
        // Native declarations cover every stored feature cohort, including textures unused by the selected cohort.
        internal IReadOnlyDictionary<string, int> NativeRendererCaptureTextureDimensions;

        internal sealed class NativeRendererMaterialGroupProof
        {
            internal IReadOnlyDictionary<string, int> Properties;
            internal string[] NativeFields;
            internal string[] Features;
            internal IReadOnlyDictionary<string, int> CaptureTextureDimensions;
        }

        /// <summary>Tests whether this default camera contract consumes a native Material field behind an ambiguous empty slot-block readback.</summary>
        /// <param name="source">Exact borrowed source Material independently associated with this contract's Shader.</param>
        /// <param name="renderer">Original MeshRenderer retaining that Material at the requested slot.</param>
        /// <param name="materialSlot">Original material slot index.</param>
        /// <returns>True for a consumed scalar/vector $Globals property present in the whole block while the slot copy is empty.</returns>
        /// <remarks>Call on Unity's main thread. Only owned temporary block copies are read for presence; no precedence or values are selected.
        /// This grants no native delivery admission. Exact report/Shader identity, a separately proved family and complete static slot ownership remain required.</remarks>
        /// <exception cref="ArgumentNullException">The renderer is unavailable.</exception>
        /// <exception cref="ArgumentException">The source is unavailable or the slot does not retain that exact Material.</exception>
        public bool NeedsNativeRendererPropertyBlocks(Material source, MeshRenderer renderer, int materialSlot)
        {
            if (!source || !source.shader) throw new ArgumentException("A live exact source Material/Shader is required.", nameof(source));
            return PreviewMaterialPassSet.NeedsNativeRendererPropertyBlocks(source, new[] { this }, renderer, materialSlot);
        }

        /// <summary>Tests for a consumed exposed named-group field behind an ambiguous empty slot-block readback.</summary>
        /// <param name="source">Exact borrowed source Material associated with this contract's Shader.</param>
        /// <param name="renderer">Original MeshRenderer retaining the source Material.</param>
        /// <param name="materialSlot">Exact original slot index.</param>
        /// <returns>Presence only; a complete authored-group proof and static slot owner are required independently.</returns>
        /// <remarks>Call on Unity's main thread. No block, precedence or field value is changed.</remarks>
        /// <exception cref="ArgumentNullException">The renderer is unavailable.</exception>
        /// <exception cref="ArgumentException">The source is unavailable or no longer occupies this exact slot.</exception>
        public bool NeedsNativeRendererAuthoredGroups(Material source, MeshRenderer renderer, int materialSlot)
        {
            if (!source || !source.shader) throw new ArgumentException("A live exact source Material/Shader is required.", nameof(source));
            return PreviewMaterialPassSet.NeedsNativeRendererPropertyBlocks(source, new[] { this }, renderer, materialSlot, exposedNamedGroups: true);
        }

        /// <summary>Tries native authored Material-group retention for the ordinary camera pass already accepted by the default reader.</summary>
        /// <param name="bytes">Verified converted artifact retaining every source program and exact report member.</param>
        /// <param name="report">Ordinary source/added stage associations for that exact Shader.</param>
        /// <param name="family">Separate selector-guarded static-renderer family on success; otherwise null.</param>
        /// <returns>False for a valid unsupported topology, native input service or Material group.</returns>
        /// <remarks>Every stored feature cohort of the default camera pass must retain a complete exposed scalar/vector $Globals group
        /// with unchanged source bindings and the canonical native object prefix. Other authored passes, fallback subshaders and unfulfilled
        /// services remain retained and unscheduled. This does not prove whole-Shader authored-group coverage. Resolve with the exact local
        /// Material/Shader owning getter and any checked tint witness; keep them alive until release. Registration still requires complete
        /// controlled static slot/submesh ownership. Unity retains property-block precedence; no block values or native group bytes are read.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Exact report, source program, selector, binding or layout provenance disagrees.</exception>
        public static bool TryReadNativeRendererAuthoredMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadNativeRendererAuthoredMaterialGroupsFamily(bytes, report, out family, null);

        internal static bool TryReadNativeRendererAuthoredMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (bytes.Length < 32 || bytes.Length > 512 * 1024 * 1024 || string.IsNullOrEmpty(report.SerializedFile))
                throw new System.IO.InvalidDataException("An exact bounded converted artifact and serialized report identity are required.");
            if (!HasNativeAuthoredMaterialGroupReport(report)) return false;
            try
            {
                var selected = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var parsed = Get(tree, "m_ParsedForm");
                    var subs = Items(parsed, "m_SubShaders");
                    var passes = subs.Count == 0 ? new List<AssetTypeValueField>() : Items(subs[0], "m_Passes");
                    NativeRendererMaterialGroupProof proof = null;
                    int preflightPass = -1;
                    if (subs.Count == 1 && passes.All(pass => Number(pass, "m_Type") == 0
                        && Items(Get(Get(pass, "m_State"), "m_Tags"), "tags").Count(tag =>
                            Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)) <= 1))
                    {
                        var cameras = passes.Select((pass, index) => new { pass, index })
                            .Where(value => IsAssociatedCameraPass(value.pass, legacy)).ToArray();
                        if (cameras.Length == 1 && HasNoNonModifiableTextures(tree)
                            && Number(cameras[0].pass, "m_ProgramMask") == 6
                            && (!ReadSerializationSchema(tree).HasProceduralFlag || !Get(cameras[0].pass, "m_HasProceduralInstancingVariant").AsBool)
                            && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(cameras[0].pass, stage), "m_SubPrograms").Count == 0))
                        {
                            var preflightNames = Items(cameras[0].pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                            if (!new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(cameras[0].pass, stage), "m_SubPrograms"))
                                .Any(record => Keywords(record, preflightNames, legacy).Any(IsObjectInstancingSelector)))
                            {
                                // A valid native group can be outside this authored-only composition.
                                // Authenticate its provenance before allowing that unsupported result.
                                ValidateSource(cameras[0].pass, retainTypedGlobals: true);
                                preflightPass = cameras[0].index;
                                proof = ReadNativeRendererMaterialGroupProof(tree, assets, manager, report, new[] { preflightPass }, false, true);
                            }
                        }
                    }
                    // Keep the default camera selection and complete pass projection, including deferred roles.
                    var contract = ReadTree(tree, report, legacy);
                    var pass = passes[contract.PassIndex];
                    if (!HasNoNonModifiableTextures(tree) || Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                        || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool
                        || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0))
                        throw new NotSupportedException("Native renderer authored groups require an ordinary vertex/fragment camera pass without immutable texture overrides.");
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    if (new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms"))
                        .Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector)))
                        throw new NotSupportedException("Native renderer authored groups do not supply original object-instancing selectors.");
                    if (preflightPass >= 0)
                        Require(contract.PassIndex == preflightPass, "Native renderer authored-group preflight differs from the default camera pass.");
                    else ValidateSource(pass);
                    return Tuple.Create(contract.PassIndex, proof ?? ReadNativeRendererMaterialGroupProof(tree, assets, manager, report,
                        new[] { contract.PassIndex }, false, true));

                    void ValidateSource(AssetTypeValueField sourcePass, bool retainTypedGlobals = false)
                    {
                        if (report.MonoToSpi != null) ValidateMonoFeatureAssociations(sourcePass, report, legacy);
                        Require(report.MonoToSpi == null || assets.file.Metadata.UnityVersion == report.MonoToSpi.SourceVersion,
                            "Native renderer authored groups differ from their exact MONO source version.");
                        ValidateAuthoredMaterialStageAssociations(tree, sourcePass, report, legacy, assets.file.Metadata.UnityVersion,
                            ReadNativeMaterialPropertyTypes(parsed), requireWholeShaderCoverage: false, retainTypedGlobals: retainTypedGlobals);
                    }
                });
                family = new PreviewMaterialPassFamily(bytes, report, new[] { selected.Item1 }, selected.Item2.Features, Array.Empty<string>(),
                    nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups, nativePropertyTypes: selected.Item2.Properties,
                    nativeRendererPropertyBlocks: true, snapshot: snapshot);
                return true;
            }
            catch (NotSupportedException) { return false; }
        }

        internal static NativeRendererMaterialGroupProof ReadNativeRendererMaterialGroupProof(byte[] bytes,
            ShaderConversionReport report, int[] selectedPasses, bool capture)
            => ReadNativeRendererMaterialGroupProof(bytes, report, selectedPasses, capture, authoredGroups: false);

        internal static NativeRendererMaterialGroupProof ReadPreparedCaptureNativeMaterialGroupProof(PreparationArchive bytes,
            ShaderConversionReport report, int[] selectedPasses, bool capture, bool allowCaptureTexelSize, bool allowMissingCaptureGlobals)
            => ReadNativeRendererMaterialGroupProof(bytes, report, selectedPasses, capture, false, allowCaptureTexelSize, allowMissingCaptureGlobals);

        internal static NativeRendererMaterialGroupProof ReadOriginalSpiCaptureNativeMaterialGroupProof(PreparationArchive bytes,
            ShaderConversionReport report, int[] selectedPasses, bool allowCaptureTexelSize,
            OriginalSpiCaptureCameraAliasProof camera)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
                ReadNativeRendererMaterialGroupProof(tree, assets, manager, report, selectedPasses, true, false,
                    allowCaptureTexelSize, camera ?? throw new ArgumentNullException(nameof(camera))));

        private static NativeRendererMaterialGroupProof ReadNativeRendererMaterialGroupProof(byte[] bytes,
            ShaderConversionReport report, int[] selectedPasses, bool capture, bool authoredGroups)
            => ReadNativeRendererMaterialGroupProof(bytes, report, selectedPasses, capture, authoredGroups, false);

        private static NativeRendererMaterialGroupProof ReadNativeRendererMaterialGroupProof(PreparationArchive bytes,
            ShaderConversionReport report, int[] selectedPasses, bool capture, bool authoredGroups, bool allowCaptureTexelSize,
            bool allowMissingCaptureGlobals = false)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
                ReadNativeRendererMaterialGroupProof(tree, assets, manager, report, selectedPasses, capture, authoredGroups, allowCaptureTexelSize,
                    allowMissingCaptureGlobals: allowMissingCaptureGlobals));

        private static NativeRendererMaterialGroupProof ReadNativeRendererMaterialGroupProof(AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, ShaderConversionReport report, int[] selectedPasses, bool capture, bool authoredGroups,
            bool allowCaptureTexelSize = false, OriginalSpiCaptureCameraAliasProof originalCaptureCamera = null,
            IReadOnlyDictionary<string, bool> selectedFeatureStates = null, bool allowMissingCaptureGlobals = false,
            bool nativeTrail = false)
        {
            RequireProfile(selectedPasses.Length == 1 && (!HasOriginalSourceCapture(report) || originalCaptureCamera != null),
                "Native renderer blocks require one converted camera continuation, without original-source capture dispatch.");
            if (originalCaptureCamera != null)
            {
                originalCaptureCamera.ValidateSource(tree, report);
                RequireProfile(capture && selectedPasses[0] == 1,
                    "Original-SPI capture groups require their source-authenticated sole continuation.");
            }
            var parsed = Get(tree, "m_ParsedForm");
            var passes = Items(Items(parsed, "m_SubShaders")[0], "m_Passes");
            int passIndex = selectedPasses[0];
            RequireProfile(passIndex >= 0 && passIndex < passes.Count && Number(passes[passIndex], "m_Type") == 0,
                "Native renderer blocks require their exact ordinary source pass.");
            if (capture)
                RequireProfile(passes.Count == 1 + (originalCaptureCamera?.DerivativePassCount ?? 1) && passIndex == 1 && Number(passes[0], "m_Type") == 2,
                    "Native renderer blocks support one initial capture and its complete ordinary continuation.");
            var cohorts = ReadMaterialFeatureCohorts(passes[passIndex], UsesLegacyKeywordSchema(tree));
            var properties = ReadNativeMaterialPropertyTypes(parsed);
            RequireProfile(properties.All(property => property.Value >= 0 && property.Value <= 4),
                "Native renderer blocks require supported authored Material property types.");
            var selectedCohorts = cohorts.States;
            if (selectedFeatureStates != null)
            {
                RequireProfile(selectedFeatureStates.Count == cohorts.Features.Length && cohorts.Features.All(selectedFeatureStates.ContainsKey),
                    "Selected native renderer blocks need the complete discovered feature domain.");
                selectedCohorts = cohorts.States.Where(states => selectedFeatureStates.All(selected =>
                    states.TryGetValue(selected.Key, out bool enabled) && enabled == selected.Value)).ToArray();
                RequireProfile(selectedCohorts.Length == 1, "Selected native renderer blocks need one exact stored feature cohort.");
            }
            var nativeFields = new HashSet<string>(StringComparer.Ordinal);
            var captureTextures = new Dictionary<string, int>(StringComparer.Ordinal);
            int captureDimension = originalCaptureCamera?.CaptureTextureDimension ?? 2;
            if (capture && originalCaptureCamera == null && report.RuntimeRequirements.Any(r => r.Kind == "TypedMonoArrayCapture"))
            {
                ValidateTypedMonoArrayCapture(tree, report, assets.file.Metadata.UnityVersion);
                captureDimension = 5;
            }
            foreach (var states in selectedCohorts)
            {
                var contract = capture ? ReadInitialCapture(tree, assets, manager, report, states,
                        originalCaptureCamera != null, captureDimension,
                        originalCamera: originalCaptureCamera).Item1.Single()
                    : ReadTree(tree, report, UsesLegacyKeywordSchema(tree), passIndex, states, NativeMaterialGroup.TypedGlobals);
                contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                bool missingCaptureGlobals = capture && !authoredGroups && originalCaptureCamera == null
                    && CanPrepareCaptureWithoutGlobals(contract, properties, allowMissingCaptureGlobals, allowCaptureTexelSize);
                RequireProfile((IsNativeTypedGlobals(contract) || missingCaptureGlobals) && !contract.RequiresNativeGlobalArrayProvider
                    && !contract.Original2021DiagnosticView && !contract.LegacyParticleArrayDepth
                    && !contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture"),
                    "Native renderer blocks require complete typed scalar/vector native globals without original instancing, arrays or depth delivery.");
                var draw = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerDraw");
                RequireProfile((PreviewNativePerDrawPrefix.Matches(draw, 160, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                        PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)
                    || PreviewNativePerDrawPrefix.Matches(draw, 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                        PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams))
                    && !contract.Buffers.Where(buffer => buffer != draw).SelectMany(buffer => buffer.Fields).Any(field =>
                        field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject" || field.Name == "unity_WorldTransformParams"),
                    "Native renderer blocks require the canonical engine-owned matrix prefix without object aliases.");
                if (!missingCaptureGlobals)
                {
                    var globals = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
                    if (authoredGroups && !IsNativeAuthoredMaterialGroup(globals, properties)
                        && !(nativeTrail && IsNativeMixedMaterialGroup(globals, properties, report, passIndex)))
                        throw new NotSupportedException("Native renderer authored groups require every complete $Globals field to belong to an exposed Material property or generated texture transform.");
                    Require(!capture || !globals.Fields.Any(field => field.Name == contract.Capture.TextureName + "_TexelSize")
                        || allowCaptureTexelSize && ReadRetainedCaptureTexelSizeField(contract) != null,
                        "A retained native group cannot replace the owned current capture texel-size input.");
                    foreach (var field in globals.Fields) nativeFields.Add(field.Name);
                }
                if (contract.Capture == null) continue;
                foreach (var texture in contract.Capture.OriginallyUnexposedTextureDimensions)
                {
                    Require(contract.Capture.OriginallyUnexposedInputs.Contains(texture.Key) && !properties.ContainsKey(texture.Key)
                        && (!captureTextures.TryGetValue(texture.Key, out int dimension) || dimension == texture.Value),
                        "Native renderer capture declarations disagree across their audited selector cohorts.");
                    captureTextures[texture.Key] = texture.Value;
                }
            }
            return new NativeRendererMaterialGroupProof { Properties = properties, CaptureTextureDimensions = captureTextures,
                NativeFields = nativeFields.OrderBy(name => name, StringComparer.Ordinal).ToArray(), Features = cohorts.Features };

            void RequireProfile(bool condition, string message)
            {
                if (authoredGroups && !condition) throw new NotSupportedException(message);
                Require(condition, message);
            }
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        // One Material may need native block precedence while other Materials keep
        // the same ordinary Shader default. Neither route changes the other's inputs.
        internal bool CanCoexistWithNativeAuthoredStaticDefault(PreviewMonoShaderContract contract)
            => Contracts.Length == 1 && Contracts[0].MaterialPassSelection != null
                && !Contracts[0].NativeMixedMaterialGroupsDiagnostic && Contracts[0].NativeScheduling == null
                && Contracts[0].NativeAuthoredMaterialOwnerFamily is PreviewMaterialPassFamily family
                && family.CameraPassIndices.Count == 1 && family.OwnsNativeAuthoredMaterialContract(Contracts[0])
                // The shared group proof also serves specialized tessellation and trail readers.
                && Contracts[0].Tessellation == null && !family.UsesTessellationFeatureSelection
                && !family.OwnsNativeForwardBaseTrailContract(Contracts[0])
                && contract != null && contract.MaterialPassSelection == null && !contract.SinglePassNativeInputs
                && !contract.NativeMaterialGlobalsDiagnostic && !contract.NativeRendererPropertyBlocks
                && contract.Capture == null && contract.NativeScheduling == null && !contract.NativeSpriteFeatures
                && !contract.OriginalSpsView && !contract.Original2021DiagnosticView && !contract.CurrentCameraViewport0Diagnostic
                && contract.NativeVariantSelection == null && contract.NativeDepthProperty == null && contract.ParticleRole == null
                && contract.NativeInheritedLineMaterialOwner == null && contract.NativeTrailMaterialOwner == null && contract.Tessellation == null
                && contract.HasNonInstancedViewer && ReferenceEquals(contract.Report, Contracts[0].Report)
                && contract.PassIndex == Contracts[0].PassIndex && contract.PrimaryPassCount == Contracts[0].PrimaryPassCount;
    }
}
