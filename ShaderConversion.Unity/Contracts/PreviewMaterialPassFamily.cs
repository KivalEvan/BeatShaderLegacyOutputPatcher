using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Exact converted camera-pass metadata resolved separately for each borrowed original native Material.</summary>
    /// <remarks>Offline inspection is not native admission. Use Resolve on Unity's main thread after establishing exact report/Shader identity. Runtime camera/input restrictions follow the resolved metadata; original source providers and complete original buffer bits remain unfulfilled.</remarks>
    public sealed partial class PreviewMaterialPassFamily
    {
        private readonly PreviewMaterialArtifactSnapshot artifact;
        private readonly int[] passes;
        private readonly string[] features, unexposedInputs;
        private readonly bool singlePassNativeInputs;
        private readonly PreviewOriginalSpsTextureHdrInputs originalSpsTextureHdrInputs;
        private readonly bool cameraCapture;
        private readonly bool retainOriginalInstancingCapability;
        private readonly PreviewMonoShaderContract.LegacyMaterialInstancingCapability legacyMaterialInstancingCapability;
        private readonly bool retainedSourceWithoutObjectInstancing;
        private readonly bool nonInstancedOnlyCaptureFamily;
        private readonly bool original2021Features;
        private readonly PreviewOriginalCaptureScope original2021CaptureScope;
        private readonly bool nativeSpriteFeatures;
        private readonly bool nativeLineFeatures;
        private readonly bool nativeBillboardBodyTrail;
        private readonly bool nativeBillboardBodyTrailArrayDepth;
        private readonly bool currentSpiMonoDepthFeatures;
        private readonly bool originalSpiFeatures;
        private readonly bool tessellationFeatures, tessellationGeometryFeatures;
        private readonly long[] associatedCameraMaterialOwners;
        private readonly bool xrNativeArraySourceProved;
        private readonly bool nativeRendererPropertyBlocks;
        private readonly bool completeNativeAuthoredCameraPasses;
        private readonly NativeCameraArtifact nativeCameraArtifact;
        private readonly int nativeAuthoredPrimaryPassCount;
        private readonly bool nativeMixedMaterialGroups;
        private readonly IReadOnlyDictionary<string, int> nativeRendererCaptureTextureDimensions;
        private readonly IReadOnlyDictionary<string, bool> keywordOverridability;
        private readonly PreviewMonoShaderContract.NativeMaterialGroup nativeMaterialGlobals;
        private readonly IReadOnlyDictionary<string, int> nativePropertyTypes;
        internal IReadOnlyDictionary<string, int> NativePropertyTypes => nativePropertyTypes;
        private readonly SerializedCohortCache serializedCohort;
        private readonly PreparedNativeCameraPass[] preparedNativeCameraPasses;
        internal ShaderConversionReport Report { get; }
        internal bool HasEquivalentCameraSurfaceSelectors { get; }
        internal bool HasNoShadowPassOrInputs { get; }
        /// <summary>The owned force-off static source executes one shadowless authored pass; a named fallback cannot reach the camera draw.</summary>
        internal bool SuppressesForceOffShadowlessExecution { get; }
        internal byte[] Snapshot => artifact.Bytes;
        internal void AccountForStorage(Action<byte[]> add) => artifact.AccountForStorage(add);
        internal PreviewMaterialPassFamily(byte[] artifact, ShaderConversionReport report, int[] passes, string[] features, string[] unexposedInputs, bool singlePassNativeInputs = false, PreviewMonoShaderContract.NativeMaterialGroup nativeMaterialGlobals = PreviewMonoShaderContract.NativeMaterialGroup.None, bool cameraCapture = false, IReadOnlyDictionary<string, int> nativePropertyTypes = null, bool retainOriginalInstancingCapability = false, PreviewMaterialArtifactSnapshot snapshot = null, bool original2021Features = false, IReadOnlyDictionary<string, bool> keywordOverridability = null, bool nativeSpriteFeatures = false, bool nativeRendererPropertyBlocks = false, IReadOnlyDictionary<string, int> nativeRendererCaptureTextureDimensions = null, PreviewOriginalCaptureScope original2021CaptureScope = null, bool original2021NativeTrail = false, bool nativeLineFeatures = false, bool nativeBillboardBodyTrail = false, bool nativeBillboardBodyTrailArrayDepth = false, bool currentSpiMonoDepthFeatures = false, bool tessellationFeatures = false, long[] associatedCameraMaterialOwners = null, bool nativeMixedMaterialGroups = false, bool nativeStaticMixedMaterialGroups = false, bool retainedSourceWithoutObjectInstancing = false, PreviewOriginalSpsTextureHdrInputs originalSpsTextureHdrInputs = null, PreviewMonoShaderContract.LegacyMaterialInstancingCapability legacyMaterialInstancingCapability = null, bool xrNativeArraySourceProved = false, bool completeNativeAuthoredCameraPasses = false, bool originalSpiFeatures = false, bool nativeCameraMixedMaterialGroups = false, int nativeAuthoredPrimaryPassCount = 0, bool tessellationGeometryFeatures = false, NativeCameraArtifact nativeCameraArtifact = null, PreparationArchive expandedSnapshot = null, PreparedNativeCameraPass[] preparedNativeCameraPasses = null, bool hasEquivalentCameraSurfaceSelectors = false, bool hasNoShadowPassOrInputs = false, bool suppressesForceOffShadowlessExecution = false)
        { this.legacyMaterialInstancingCapability = legacyMaterialInstancingCapability; this.originalSpsTextureHdrInputs = originalSpsTextureHdrInputs; this.retainedSourceWithoutObjectInstancing = retainedSourceWithoutObjectInstancing; this.nativeMixedMaterialGroups = nativeMixedMaterialGroups; this.nativeStaticMixedMaterialGroups = nativeStaticMixedMaterialGroups;
            this.nativeRendererCaptureTextureDimensions = nativeRendererCaptureTextureDimensions == null ? null
                : nativeRendererCaptureTextureDimensions.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            this.nativeRendererPropertyBlocks = nativeRendererPropertyBlocks; this.retainOriginalInstancingCapability = retainOriginalInstancingCapability; this.cameraCapture = cameraCapture;
            this.completeNativeAuthoredCameraPasses = completeNativeAuthoredCameraPasses;
            this.nativeCameraArtifact = nativeCameraArtifact;
            this.preparedNativeCameraPasses = preparedNativeCameraPasses;
            HasEquivalentCameraSurfaceSelectors = hasEquivalentCameraSurfaceSelectors;
            HasNoShadowPassOrInputs = hasNoShadowPassOrInputs;
            SuppressesForceOffShadowlessExecution = suppressesForceOffShadowlessExecution;
            if (cameraCapture) serializedCohort = new SerializedCohortCache(CaptureCohortSlots);
            this.nativeAuthoredPrimaryPassCount = nativeAuthoredPrimaryPassCount;
            this.nativeCameraMixedMaterialGroups = nativeCameraMixedMaterialGroups;
            if (snapshot != null && !ReferenceEquals(snapshot.Bytes, artifact)) throw new ArgumentException("Material family snapshot differs from its inspected artifact.", nameof(snapshot));
            this.artifact = expandedSnapshot != null ? PreviewMaterialArtifactSnapshot.FromArchive(expandedSnapshot) : snapshot ?? PreviewMaterialArtifactSnapshot.Create(artifact); Report = report; this.passes = passes; this.features = features; this.unexposedInputs = unexposedInputs; this.xrNativeArraySourceProved = xrNativeArraySourceProved; this.singlePassNativeInputs = singlePassNativeInputs; this.nativeMaterialGlobals = nativeMaterialGlobals;
            this.original2021Features = original2021Features;
            this.original2021CaptureScope = original2021CaptureScope;
            this.original2021NativeTrail = original2021NativeTrail;
            this.nativeSpriteFeatures = nativeSpriteFeatures;
            this.nativeLineFeatures = nativeLineFeatures;
            this.nativeBillboardBodyTrail = nativeBillboardBodyTrail;
            this.nativeBillboardBodyTrailArrayDepth = nativeBillboardBodyTrailArrayDepth;
            this.currentSpiMonoDepthFeatures = currentSpiMonoDepthFeatures;
            this.originalSpiFeatures = originalSpiFeatures;
            this.tessellationFeatures = tessellationFeatures; this.tessellationGeometryFeatures = tessellationGeometryFeatures;
            this.associatedCameraMaterialOwners = associatedCameraMaterialOwners == null ? null : (long[])associatedCameraMaterialOwners.Clone();
            // These readers retain every object-instancing selector in the feature domain,
            // including variants excluded from the selected static draw.
            nonInstancedOnlyCaptureFamily = cameraCapture && !features.Any(IsObjectInstancingFeature);
            this.keywordOverridability = keywordOverridability == null ? null : keywordOverridability.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            // The player proof seals its immutable property map by identity.
            this.nativePropertyTypes = nativeCameraArtifact is Original2021PlayerCameraArtifact player ? player.PropertyTypes
                : nativePropertyTypes?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }
        private static bool IsObjectInstancingFeature(string feature)
            => feature == "INSTANCING_ON" || feature == "PROCEDURAL_INSTANCING_ON" || feature == "DOTS_INSTANCING_ON";

        /// <summary>Checks whether an existing private trail profile already services this family's exact original source pass.</summary>
        /// <param name="profile">Existing exact-Material private scheduling profile; retained unchanged on success.</param>
        /// <returns>True only for the same sole untagged ordinary pass and source Shader, without granting the family's input policy.</returns>
        /// <remarks>The original union contract remains subject to its own native input checks. An exact owner-resolved authored-group
        /// trail may also retain an ordinary associated-camera family after its complete selected source inputs and selector domain agree.
        /// The existing private pass set and all group/owner guards remain in place. Native emitter and private-Shader consumer closure
        /// must still be validated by registration. Call on Unity's creating main thread.</remarks>
        /// <exception cref="NotSupportedException">The retained source Material or effective selectors changed.</exception>
        /// <exception cref="System.IO.InvalidDataException">The associated source proof or native owner disagrees.</exception>
        public bool PreservesNativeSchedulingTrailProfile(PreviewMaterialPassSet profile)
        {
            if (cameraCapture || original2021Features || nativeSpriteFeatures || nativeLineFeatures || originalSpiFeatures
                || passes.Length != 1 || profile == null || !profile.Source || profile.Contracts.Length != 1) return false;
            var contract = profile.Contracts[0];
            if (contract.NativeScheduling == null
                || !contract.NativeSchedulingSourceShader || profile.Source.shader != contract.NativeSchedulingSourceShader
                || !contract.NativeSchedulingShader || contract.NativeSchedulingShader == contract.NativeSchedulingSourceShader
                || !ReferenceEquals(contract.Report, Report) || contract.PassIndex != passes[0]
                || !contract.IsSoleUntaggedPrimaryPass || contract.NativeScheduling.PassIndex != passes[0]) return false;
            if (singlePassNativeInputs && nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.None
                && (contract.MaterialPassSelection == null || contract.HasNativeParticleAuthoredMaterialGroups)) return true;
            if (contract.NativeScheduling.OwnerKind != PreviewNativeSchedulingOwnerKind.NoneModeTrail
                || profile.Source.enableInstancing || !MatchesNativeAuthoredTrailSelection(contract)) return false;
            contract.MaterialPassSelection.Validate(profile.Source);
            // Capture also checks this family's exact native keyword scopes. Keep the
            // existing selector owner after proving that both snapshots select one cohort.
            var selection = CaptureNativeMaterialSelection(profile.Source);
            if (selection.States.Count != contract.MaterialPassSelection.States.Count
                || !selection.States.All(state => contract.MaterialPassSelection.States.TryGetValue(state.Key, out bool value) && value == state.Value)) return false;
            var owner = contract.NativeMaterialOwner(profile.Source);
            return owner.HasValue && associatedCameraMaterialOwners.Contains(owner.Value);
        }

        private bool MatchesNativeAuthoredTrailSelection(PreviewMonoShaderContract contract)
        {
            if (associatedCameraMaterialOwners == null || passes.Length != 1 || !ReferenceEquals(contract.Report, Report)
                || contract.PassIndex != passes[0] || singlePassNativeInputs || cameraCapture
                || nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.None
                || !contract.HasNativeParticleAuthoredMaterialGroups || contract.MaterialPassSelection == null
                || !new HashSet<string>(features, StringComparer.Ordinal).SetEquals(contract.MaterialPassSelection.States.Keys)) return false;
            // Replay the ordinary family's full selected source proof. The existing
            // profile keeps its stronger native group/owner and private scheduling guards.
            var selected = PreviewMonoShaderContract.ReadAssociatedCameraMaterialPasses(artifact.Bytes, Report, passes, contract.MaterialPassSelection.States);
            return selected.Length == 1 && SameNativeAuthoredTrailInputs(contract, selected[0]);
        }

        private static bool SameNativeAuthoredTrailInputs(PreviewMonoShaderContract scheduled, PreviewMonoShaderContract selected)
        {
            if (!ReferenceEquals(scheduled.Report, selected.Report) || scheduled.PassIndex != selected.PassIndex
                || scheduled.PrimaryPassCount != selected.PrimaryPassCount || scheduled.LightMode != selected.LightMode
                || selected.Capture != null || selected.NativeScheduling != null || selected.OriginalSpsView || selected.Original2021DiagnosticView
                || selected.RequiresNativeGlobalArrayProvider || selected.RequiresCurrentCameraArrayDepth || selected.LegacyParticleArrayDepth
                || !scheduled.Channels.OrderBy(channel => channel).SequenceEqual(selected.Channels.OrderBy(channel => channel))
                || !scheduled.StateProperties.OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(selected.StateProperties.OrderBy(name => name, StringComparer.Ordinal))
                || !scheduled.RequiredViewerKeywords.OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(selected.RequiredViewerKeywords.OrderBy(name => name, StringComparer.Ordinal))) return false;
            bool Field(PreviewMonoShaderContract.Field left, PreviewMonoShaderContract.Field right)
                => left.Name == right.Name && left.Offset == right.Offset && left.Components == right.Components
                    && left.Rows == right.Rows && left.Count == right.Count && left.Type == right.Type && left.ArraySize == right.ArraySize
                    && left.RequiresUnreadProof == right.RequiresUnreadProof && left.UnreadByProgram == right.UnreadByProgram
                    && left.UnconsumedVarying == right.UnconsumedVarying;
            bool Buffer(PreviewMonoShaderContract.Buffer left, PreviewMonoShaderContract.Buffer right)
                => left.Name == right.Name && left.Bytes == right.Bytes && left.CommonBytes == right.CommonBytes
                    && left.DeferredOriginalInstancing == right.DeferredOriginalInstancing && left.MergedDeclaredExtents == right.MergedDeclaredExtents
                    && left.RequiredKeywords.SetEquals(right.RequiredKeywords) && left.Fields.Length == right.Fields.Length
                    && left.Fields.OrderBy(field => field.Name, StringComparer.Ordinal)
                        .Zip(right.Fields.OrderBy(field => field.Name, StringComparer.Ordinal), Field).All(equal => equal);
            bool Texture(PreviewMonoShaderContract.TextureInput left, PreviewMonoShaderContract.TextureInput right)
                => left.Name == right.Name && left.Dimension == right.Dimension && left.RequiredKeywords.SetEquals(right.RequiredKeywords);
            return scheduled.Buffers.Length == selected.Buffers.Length && scheduled.Textures.Length == selected.Textures.Length
                && scheduled.Buffers.OrderBy(group => group.Name, StringComparer.Ordinal)
                    .Zip(selected.Buffers.OrderBy(group => group.Name, StringComparer.Ordinal), Buffer).All(equal => equal)
                && scheduled.Textures.OrderBy(texture => texture.Name, StringComparer.Ordinal)
                    .Zip(selected.Textures.OrderBy(texture => texture.Name, StringComparer.Ordinal), Texture).All(equal => equal);
        }

        /// <summary>Creates an explicit static-renderer profile retaining native property-block precedence for the complete typed material group.</summary>
        /// <returns>A separate metadata family; no source Material, property block or native renderer is changed.</returns>
        /// <remarks>Every stored selector cohort must retain a complete typed scalar/vector material group and canonical native object-matrix prefix.
        /// Rendering additionally requires the diagnostic fully controlled static route with exact slot/submesh ownership. Current capture resources,
        /// private camera inputs and render-state overrides remain guarded. Native property-block delivery requires target-runtime verification.</remarks>
        /// <exception cref="NotSupportedException">This family uses another specialized native-input profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">Stored pass, selector, buffer or capture ownership is unsupported.</exception>
        public PreviewMaterialPassFamily WithNativeRendererPropertyBlocks()
            => WithNativeRendererPropertyBlocks(false);

        internal PreviewMaterialPassFamily WithNativeRendererPropertyBlocks(bool allowCaptureTexelSize)
            => WithNativeRendererPropertyBlocks(allowCaptureTexelSize, null);

        internal PreviewMaterialPassFamily WithOriginalSpiCapturePropertyBlocks(OriginalSpiCaptureCameraAliasProof camera,
            bool allowCaptureTexelSize)
            => WithNativeRendererPropertyBlocks(allowCaptureTexelSize, camera ?? throw new ArgumentNullException(nameof(camera)));

        internal PreviewMaterialPassFamily WithPreparedCapturePropertyBlocks(bool allowCaptureTexelSize, bool allowMissingCaptureGlobals)
            => WithNativeRendererPropertyBlocks(allowCaptureTexelSize, null, allowMissingCaptureGlobals);

        private PreviewMaterialPassFamily WithNativeRendererPropertyBlocks(bool allowCaptureTexelSize,
            OriginalSpiCaptureCameraAliasProof originalCaptureCamera, bool allowMissingCaptureGlobals = false)
        {
            if (original2021Features || nativeSpriteFeatures || singlePassNativeInputs || associatedCameraMaterialOwners != null
                || RequiresOriginalSpiScalarNativeMaterialOwner
                || nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.None
                    && nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals)
                throw new NotSupportedException("Native renderer blocks require an ordinary typed material or converted capture family.");
            var archive = artifact.Archive;
            var proof = originalCaptureCamera == null
                ? PreviewMonoShaderContract.ReadPreparedCaptureNativeMaterialGroupProof(archive, Report, passes, cameraCapture, allowCaptureTexelSize, allowMissingCaptureGlobals)
                : PreviewMonoShaderContract.ReadOriginalSpiCaptureNativeMaterialGroupProof(archive, Report, passes, allowCaptureTexelSize, originalCaptureCamera);
            var family = new PreviewMaterialPassFamily(archive.IsUnpacked ? null : artifact.Bytes, Report, passes, features,
                unexposedInputs.Where(name => !proof.NativeFields.Contains(name)).ToArray(),
                nativeMaterialGlobals: PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals, cameraCapture: cameraCapture,
                nativePropertyTypes: proof.Properties, retainOriginalInstancingCapability: originalCaptureCamera == null && retainOriginalInstancingCapability,
                snapshot: archive.IsUnpacked ? null : artifact, expandedSnapshot: archive.IsUnpacked ? archive : null,
                nativeRendererPropertyBlocks: true, nativeRendererCaptureTextureDimensions: proof.CaptureTextureDimensions,
                retainedSourceWithoutObjectInstancing: retainedSourceWithoutObjectInstancing);
            if (retainedNativeMaterialGroups != null) family = family.WithRetainedNativeMaterialGroups(retainedNativeMaterialGroups);
            return graphNativeMaterialOwners == null ? family : family.WithGraphNativeMaterialOwners(graphNativeMaterialOwners);
        }

        /// <summary>Original camera-pass indices in authored order.</summary>
        public IReadOnlyList<int> CameraPassIndices => Array.AsReadOnly(passes);
        /// <summary>Native feature keywords whose effective state must remain unchanged until unregistration.</summary>
        public IReadOnlyList<string> FeatureKeywords => Array.AsReadOnly(features);
        /// <summary>True for the separate Original-2021 player selector route; it grants no generic native-global input fallback.</summary>
        public bool UsesOriginal2021FeatureSelection => original2021Features;

        /// <summary>True for explicit selected generated-SPI inputs using current camera/depth producers; original MONO producer obligations remain deferred.</summary>
        public bool UsesCurrentSpiMonoDepthFeatureSelection => currentSpiMonoDepthFeatures;
        /// <summary>True only for the explicit proved tessellation current-input family, with an optional qualified GS.</summary>
        public bool UsesTessellationFeatureSelection => tessellationFeatures;
        /// <summary>True for the optional-GS tessellation family requiring exact current paired-camera direct-mesh delivery.</summary>
        public bool UsesTessellationGeometryFeatureSelection => tessellationFeatures && tessellationGeometryFeatures;

        /// <summary>True for a generic one-camera family requiring its exact stored/native Material owner.</summary>
        /// <remarks>Resolve with the owning getter or checked tint witness. Selection alone grants no input provider. A separate
        /// typed named-global certificate retains only its proved current global texture/transform pair and native absence.</remarks>
        public bool UsesAssociatedCameraFeatureSelection => associatedCameraMaterialOwners != null;

        /// <summary>True for exact native Sprite selector contracts; other consumers retain the default Shader contract.</summary>
        public bool UsesNativeSpriteFeatureSelection => nativeSpriteFeatures;

        /// <summary>True for explicit selected native line inputs; null texture defaults need exact stored/native Material ownership.</summary>
        public bool UsesNativeLineFeatureSelection => nativeLineFeatures;

        internal bool IsNativeBillboardBodyTrailFamily => nativeBillboardBodyTrail;
        internal bool NativeBillboardBodyTrailArrayDepth => nativeBillboardBodyTrail && nativeBillboardBodyTrailArrayDepth;

        /// <summary>Resolves native line features with an exact stored Material owner for unchanged engine-owned texture defaults.</summary>
        /// <param name="source">Borrowed original Material associated independently with the report's native Shader.</param>
        /// <param name="storedOwnerPathId">Local Material PathID established through the report member's source-prefab PPtr graph.</param>
        /// <param name="getStoredMaterial">Exact owning getter; keep its content and original Material alive and unchanged through release.</param>
        /// <returns>Selector-guarded contracts retaining only the exact original owner. No texture, default pixels or global provider is supplied.</returns>
        /// <exception cref="ArgumentNullException">The owning getter is absent.</exception>
        /// <exception cref="NotSupportedException">This family does not select native line inputs.</exception>
        /// <exception cref="System.IO.InvalidDataException">The source owner or its native Shader identity disagrees.</exception>
        public PreviewMaterialPassSet ResolveNativeLineFeatures(Material source, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (!nativeLineFeatures) throw new NotSupportedException("This family does not select native line features.");
            if (getStoredMaterial == null) throw new ArgumentNullException(nameof(getStoredMaterial));
            return Resolve(source, getStoredMaterial, null, storedOwnerPathId, nativeLineOwner: true);
        }

        /// <summary>Resolves native line features for a checked _Color-only copy using its exact original stored Material owner.</summary>
        /// <param name="colorCopy">Existing checked witness; null texture assignments and every other unaffected input remain unchanged.</param>
        /// <param name="storedOwnerPathId">Exact original local Material PathID in the report member.</param>
        /// <param name="getStoredMaterial">Borrowed owning getter, retained with the original content and witness through release.</param>
        /// <returns>Selector-guarded contracts borrowing the original and checked copy without supplying a texture.</returns>
        /// <exception cref="ArgumentNullException">The witness or owning getter is absent.</exception>
        /// <exception cref="NotSupportedException">This family or the checked witness changed beyond the supported profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact original owner disagrees.</exception>
        public PreviewMaterialPassSet ResolveNativeLineFeatures(PreviewMaterialColorCopy colorCopy, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (colorCopy == null) throw new ArgumentNullException(nameof(colorCopy));
            if (!nativeLineFeatures) throw new NotSupportedException("This family does not select native line features.");
            if (getStoredMaterial == null) throw new ArgumentNullException(nameof(getStoredMaterial));
            colorCopy.Validate();
            return Resolve(colorCopy.Material, getStoredMaterial, colorCopy, storedOwnerPathId, nativeLineOwner: true);
        }

        /// <summary>Resolves a lighting-disabled Sprite cohort for an exact stored/native Material owner.</summary>
        /// <param name="source">Borrowed original Material already associated with this report's Shader.</param>
        /// <param name="storedOwnerPathId">Local Material PathID established by the source prefab PPtr graph.</param>
        /// <param name="getStoredMaterial">Getter for that exact report-member owner, retained through registration.</param>
        /// <returns>A selector-guarded pass set with no generic material/global provider privilege.</returns>
        /// <exception cref="NotSupportedException">This family or the selected lighting state is unsupported.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact stored/native Material owner disagrees.</exception>
        public PreviewMaterialPassSet ResolveNativeSpriteFeatures(Material source, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (!nativeSpriteFeatures) throw new NotSupportedException("This family does not select native Sprite features.");
            if (getStoredMaterial == null) throw new ArgumentNullException(nameof(getStoredMaterial));
            return Resolve(source, getStoredMaterial, null, storedOwnerPathId);
        }

        /// <summary>Resolves a checked _Color-only Sprite Material copy while retaining its exact stored original owner.</summary>
        /// <param name="colorCopy">Live original/copy witness; only _Color may differ.</param>
        /// <param name="storedOwnerPathId">Exact original local Material PathID.</param>
        /// <param name="getStoredMaterial">Getter for that exact report-member original.</param>
        /// <returns>A selector-guarded Sprite pass set retaining and validating the witness until release.</returns>
        /// <exception cref="ArgumentNullException">A witness or getter is absent.</exception>
        /// <exception cref="NotSupportedException">The family or selected lighting state is unsupported.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact original owner disagrees.</exception>
        public PreviewMaterialPassSet ResolveNativeSpriteFeatures(PreviewMaterialColorCopy colorCopy, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (colorCopy == null || getStoredMaterial == null) throw new ArgumentNullException();
            if (!nativeSpriteFeatures) throw new NotSupportedException("This family does not select native Sprite features.");
            colorCopy.Validate(); return Resolve(colorCopy.Material, getStoredMaterial, colorCopy, storedOwnerPathId);
        }

        /// <summary>Resolves an Original-2021 player's effective keyword cohort through exact stored/native Material ownership.</summary>
        /// <param name="source">Borrowed Material whose native Shader was independently associated with this report.</param>
        /// <param name="storedOwnerPathId">Local Material PathID independently associated through the source prefab PPtr graph in Report.SerializedFile. External owners require their own stored proof.</param>
        /// <param name="getStoredMaterial">Getter bound to that exact report-member owner. Names and property values are insufficient.</param>
        /// <returns>Selected contracts retaining the Material/Shader and effective selectors until registration release.</returns>
        /// <remarks>Call on Unity's main thread and keep source content/native owners alive through release. Selector changes require re-registration; Original-2021 input-provider policy remains strict.</remarks>
        /// <exception cref="NotSupportedException">This is another family type, native keyword scope differs or the selected cohort requires unsupported instancing/vertex lights.</exception>
        /// <exception cref="System.IO.InvalidDataException">Program associations or native Material ownership disagree with the exact stored source.</exception>
        /// <exception cref="ArgumentNullException">The getter is null.</exception>
        public PreviewMaterialPassSet ResolveOriginal2021Features(Material source, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (!original2021Features) throw new NotSupportedException("This family does not select Original-2021 player features.");
            if (getStoredMaterial == null) throw new ArgumentNullException(nameof(getStoredMaterial));
            return Resolve(source, getStoredMaterial, null, storedOwnerPathId);
        }

        /// <summary>Resolves the same Original-2021 cohort for a checked _Color-only copy of its exact stored/native owner.</summary>
        /// <param name="colorCopy">Live witness retaining its independently associated original Material; only _Color may differ.</param>
        /// <param name="storedOwnerPathId">Original local Material PathID independently associated through the complete source prefab PPtr graph.</param>
        /// <param name="getStoredMaterial">Getter bound to the exact report member and that original local owner.</param>
        /// <returns>Selected contracts retaining and checking the original and tint witness through registration release.</returns>
        /// <exception cref="ArgumentNullException">The witness or getter is null.</exception>
        /// <exception cref="NotSupportedException">This is another family type or the current selector/provider is unsupported.</exception>
        /// <exception cref="System.IO.InvalidDataException">Original ownership or the tint witness disagrees.</exception>
        public PreviewMaterialPassSet ResolveOriginal2021Features(PreviewMaterialColorCopy colorCopy, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (colorCopy == null || getStoredMaterial == null) throw new ArgumentNullException();
            if (!original2021Features) throw new NotSupportedException("This family does not select Original-2021 player features.");
            colorCopy.Validate(); return Resolve(colorCopy.Material, getStoredMaterial, colorCopy, storedOwnerPathId);
        }
        /// <summary>True when this family may require exact stored-owner association and a consumer-verified native array producer.</summary>
        public bool RequiresNativeGlobalArrayProvider => nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals
            && PreviewMonoShaderContract.HasNativeGlobalArrayReport(Report);

        /// <summary>True when ResolveOriginalSpsNativeGlobals must establish the exact serialized/native Material owner before registration.</summary>
        public bool RequiresOriginalSpsNativeMaterialOwner => nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals;

        /// <summary>True when retaining an enabled source instancing capability can require an exact stored/native Material getter.</summary>
        /// <remarks>The selected legacy material cohort stays non-instanced. Resolve with the owning getter; original instance programs and producers remain preserved and unselected.</remarks>
        public bool RequiresLegacyMaterialInstancingOwner => legacyMaterialInstancingCapability != null;

        /// <summary>True when Resolve requires an exact stored/native Material getter to retain complete authored native groups.</summary>
        /// <remarks>Resolve with the owning getter, or its checked color-copy overload. Material names, shared Shader identity and property values do not establish ownership.</remarks>
        public bool RequiresNativeAuthoredMaterialOwner => nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups;

        /// <summary>Resolves an unchanged native material group through its exact original-SPS stored Material association.</summary>
        /// <param name="source">Borrowed native Material whose Shader is already associated with Report.</param>
        /// <param name="storedOwnerPathId">Local Material PathID in Report.SerializedFile, established through the complete prefab PPtr graph.</param>
        /// <param name="getStoredMaterial">Getter bound to that verified member/owner association; names, property values and shared Shader identity are insufficient. Generated native HDR retention also resolves the exact local Cubemap PathIDs through this getter.</param>
        /// <returns>Selector-guarded contracts borrowing that exact Material. No native group or field values are replaced by this call.</returns>
        /// <remarks>Call on Unity's main thread. Keep the original content alive through registration release. Native delivery and original providers remain unverified.</remarks>
        /// <exception cref="System.IO.InvalidDataException">The owner is absent, mismatched or does not resolve to source.</exception>
        /// <exception cref="NotSupportedException">This is not an original-SPS native-group family.</exception>
        public PreviewMaterialPassSet ResolveOriginalSpsNativeGlobals(Material source, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (!RequiresOriginalSpsNativeMaterialOwner) throw new NotSupportedException("This family does not retain an original-SPS native material group.");
            return Resolve(source, getStoredMaterial, null, storedOwnerPathId);
        }

        /// <summary>Resolves a checked _Color-only tint witness while retaining its exact original-SPS stored Material owner.</summary>
        /// <param name="colorCopy">Live checked witness whose original is independently associated with the stored owner.</param>
        /// <param name="storedOwnerPathId">Original local Material PathID in Report.SerializedFile.</param>
        /// <param name="getStoredMaterial">Getter backed by the complete original prefab PPtr association; generated native HDR retention also requests its exact local Cubemap PathIDs.</param>
        /// <returns>Contracts retaining the original and checked copy until registration release.</returns>
        /// <exception cref="ArgumentNullException">The witness is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">The original does not resolve through the supplied exact owner association.</exception>
        /// <exception cref="NotSupportedException">This is not an original-SPS native-group family.</exception>
        public PreviewMaterialPassSet ResolveOriginalSpsNativeGlobals(PreviewMaterialColorCopy colorCopy, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (colorCopy == null) throw new ArgumentNullException(nameof(colorCopy));
            if (!RequiresOriginalSpsNativeMaterialOwner) throw new NotSupportedException("This family does not retain an original-SPS native material group.");
            colorCopy.Validate();
            return Resolve(colorCopy.Material, getStoredMaterial, colorCopy, storedOwnerPathId);
        }

        /// <summary>Resolves a native external-array Material through its exact serialized/native prefab owner association.</summary>
        /// <param name="source">Borrowed original Material associated with the supplied stored owner by complete prefab PPtr traversal.</param>
        /// <param name="storedOwnerPathId">Original local Material PathID in Report.SerializedFile; names and shared Shader identity do not establish this association.</param>
        /// <param name="getStoredMaterial">Getter backed by that independently verified association; keep the native source and content alive through release.</param>
        /// <returns>Selector-guarded contracts retaining only this exact native Material owner.</returns>
        /// <exception cref="System.IO.InvalidDataException">The owner is absent, ambiguous or does not resolve to the source Material.</exception>
        public PreviewMaterialPassSet ResolveNativeGlobalArrays(Material source, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
            => Resolve(source, getStoredMaterial, null, storedOwnerPathId);

        /// <summary>Resolves a checked runtime tint copy using its independently associated original stored Material owner.</summary>
        /// <param name="colorCopy">Checked _Color-only copy; its original must be associated with storedOwnerPathId by complete prefab PPtr traversal.</param>
        /// <param name="storedOwnerPathId">Original local Material PathID in Report.SerializedFile.</param>
        /// <param name="getStoredMaterial">Exact borrowed-original getter backed by that traversal.</param>
        /// <returns>Selector-guarded contracts retaining the original and its checked tint copy.</returns>
        public PreviewMaterialPassSet ResolveNativeGlobalArrays(PreviewMaterialColorCopy colorCopy, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (colorCopy == null) throw new ArgumentNullException(nameof(colorCopy));
            colorCopy.Validate();
            return Resolve(colorCopy.Material, getStoredMaterial, colorCopy, storedOwnerPathId);
        }

        /// <summary>Resolves exact layouts from this Material's current effective native feature selectors. Relevant selector changes later reject; re-register to select a new profile.</summary>
        /// <param name="source">Borrowed original Material loaded from this family artifact's report member, with the exact native Shader identity associated by the caller with Report. Apply consumer overrides before resolving.</param>
        /// <returns>Ordered pass contracts and a live identity/selector guard, retained until registration release.</returns>
        /// <remarks>When RequiresLegacyMaterialInstancingOwner is true and source has instancing enabled, use the owning-getter overload.
        /// A disabled source capability retains the existing selection behavior.</remarks>
        /// <exception cref="System.IO.InvalidDataException">An enabled legacy capability requires its exact stored/native Material getter.</exception>
        public PreviewMaterialPassSet Resolve(Material source)
            => Resolve(source, null);

        /// <summary>Resolves a camera Material with the exact stored/native ownership required by its family.</summary>
        /// <param name="source">Borrowed Material with the exact report Shader identity; retained through registration release.</param>
        /// <param name="getStoredMaterial">Owning-object getter bound to Report.SerializedFile. Authored groups require the selected owner; capture keeps its existing all-owner policy. Names and load order must not resolve it.</param>
        /// <returns>Ordered selector-guarded contracts retaining the applicable exact owner identities.</returns>
        /// <exception cref="System.IO.InvalidDataException">Required stored owners do not resolve to unique live Materials with the report Shader.</exception>
        /// <remarks>Authored groups, selector-only camera families and enabled legacy instancing capability certificates retain and recheck their selected owner getter without granting generic global or stored-absence input services.
        /// Capture input providers requiring stored absence reject source Materials outside the associated local owner set. Other family behavior is unchanged.</remarks>
        public PreviewMaterialPassSet Resolve(Material source, Func<long, UnityEngine.Object> getStoredMaterial)
            => Resolve(source, getStoredMaterial, null);

        /// <summary>Resolves a camera family's checked tint copy with the exact original owner required by its family.</summary>
        /// <param name="colorCopy">Witness created by PreviewMaterialColorCopy.Create; only _Color differs from its exact original Material.</param>
        /// <param name="getStoredMaterial">Exact owning-object getter bound to Report.SerializedFile. It must return the original stored objects.</param>
        /// <returns>Ordered selector-guarded contracts for the copy, retaining the exact original owner and validating the copy until registration release.</returns>
        /// <exception cref="ArgumentNullException">Either argument is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">The witness original is outside this family's required exact local owner set.</exception>
        /// <remarks>Other family types retain their existing behavior and do not gain stored-owner qualification. Source and copy must remain alive; further property/selector edits reject.</remarks>
        public PreviewMaterialPassSet Resolve(PreviewMaterialColorCopy colorCopy, Func<long, UnityEngine.Object> getStoredMaterial)
        {
            if (colorCopy == null) throw new ArgumentNullException(nameof(colorCopy));
            if (getStoredMaterial == null) throw new ArgumentNullException(nameof(getStoredMaterial));
            colorCopy.Validate();
            return Resolve(colorCopy.Material, getStoredMaterial, colorCopy);
        }

        /// <summary>Resolves this complete selector family for one exact local Material owner in the explicit Billboard route.</summary>
        /// <param name="source">The borrowed original Material or its checked preview tint copy.</param>
        /// <param name="storedOwnerPathId">The original local Material PathID associated with this report.</param>
        /// <param name="getStoredMaterial">Getter that returns the exact original Material for its local PathID.</param>
        /// <param name="colorCopy">Optional _Color-only preview copy with its original Material witness.</param>
        /// <returns>The selected feature-cohort contract for this Material, before private scheduling receipt association.</returns>
        /// <exception cref="ArgumentNullException">The source or owner getter is unavailable.</exception>
        /// <exception cref="NotSupportedException">This family or owner is outside the explicit Billboard body/trail profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">The getter or tint-copy witness does not match the exact stored owner.</exception>
        /// <remarks>Keep the source, color copy and stored owner alive through registration release. The method does not change renderer, Material or shader state.</remarks>
        public PreviewMaterialPassSet ResolveNativeBillboardBodyTrail(Material source, long storedOwnerPathId,
            Func<long, UnityEngine.Object> getStoredMaterial, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!nativeBillboardBodyTrail || storedOwnerPathId == 0 || getStoredMaterial == null)
                throw new NotSupportedException("Billboard body-and-trail feature selection requires its exact local Material owner.");
            if (colorCopy == null) return Resolve(source, getStoredMaterial, null, storedOwnerPathId);
            if (colorCopy.Material != source) throw new System.IO.InvalidDataException("Billboard body-and-trail tint copy differs from its selected Material.");
            colorCopy.Validate();
            return Resolve(source, getStoredMaterial, colorCopy, storedOwnerPathId);
        }

        private PreparedCaptureOrdinaryDispatch preparedCaptureOrdinaryDispatch;
        internal PreviewMaterialPassSet ResolvePreparedOrdinaryCapture(Material source, Func<long, UnityEngine.Object> getter,
            PreviewMaterialColorCopy colorCopy, PreparedCaptureOrdinaryDispatch dispatch)
        {
            if (dispatch == null || NullableStaticCaptureGroups == null || !cameraCapture)
                throw new NotSupportedException("Prepared ordinary capture dispatch requires its complete source capture family.");
            var family = (PreviewMaterialPassFamily)MemberwiseClone();
            family.preparedCaptureOrdinaryDispatch = dispatch;
            return family.Resolve(source, getter, colorCopy);
        }

        private PreviewMaterialPassSet Resolve(Material source, Func<long, UnityEngine.Object> getStoredMaterial, PreviewMaterialColorCopy colorCopy, long? storedOwnerPathId = null, string storedOwnerMember = null, PreviewStoredNativeMaterialFields storedNativeMaterialFields = null, bool nativeLineOwner = false, Func<long, UnityEngine.Object> getStoredShader = null)
        {
            if (RequiresOriginalSpiCameraOwner && (storedNativeMaterialFields == null || !storedOwnerPathId.HasValue
                || !originalSpiCameraOwners.Contains(storedOwnerPathId.Value)))
                throw new System.IO.InvalidDataException("Original-SPI camera requires its dedicated exact-owner resolution.");
            if (RequiresSourceControlGeometryOwner && (storedNativeMaterialFields == null || !storedOwnerPathId.HasValue
                || !sourceControlGeometryOwners.Contains(storedOwnerPathId.Value)))
                throw new System.IO.InvalidDataException("Source-control geometry requires its dedicated exact-owner resolution.");
            if (RequiresPairedStaticGeometryOwner && (storedNativeMaterialFields == null || !storedOwnerPathId.HasValue
                || !pairedGeometryOwners.Contains(storedOwnerPathId.Value)))
                throw new System.IO.InvalidDataException("Paired geometry requires its dedicated exact-owner resolution.");
            if (RequiresOriginalSpiScalarNativeMaterialOwner && (storedNativeMaterialFields == null || !storedOwnerPathId.HasValue
                || !originalSpiScalarNativeOwners.Contains(storedOwnerPathId.Value)))
                throw new System.IO.InvalidDataException("Scalar original-SPI native groups require their dedicated exact-owner resolution.");
            if (graphNativeMaterialOwners != null && (storedOwnerMember == null || !storedOwnerPathId.HasValue || getStoredMaterial == null))
                throw new System.IO.InvalidDataException("Graph native material groups require their exact qualified member and native owning getters.");
            if (associatedCameraMaterialOwners != null && !source)
                throw new NotSupportedException("Associated camera features require the exact live source Material.");
            if (retainedSourceWithoutObjectInstancing
                && !PreviewMonoShaderContract.HasRetainedSourceWithoutObjectInstancing(artifact.Archive, Report))
                throw new System.IO.InvalidDataException("Retained source capability no longer has its complete no-object-instancing proof.");
            if (RequiresNativeReflectionOwner && (!storedOwnerPathId.HasValue || getStoredMaterial == null))
                throw new System.IO.InvalidDataException("Native reflection requires its exact stored/native Material owner resolution.");
            var selection = CaptureNativeMaterialSelection(source);
            long? originalSpiOwner = originalSpiFeatures ? ResolveAssociatedCameraMaterialOwner(source, getStoredMaterial, colorCopy) : (long?)null;
            var contracts = RequiresOriginalSpiCameraOwner
                ? UsesArrayBoundsRepairCameraFamily
                    ? PreviewMonoShaderContract.ReadArrayBoundsRepairCameraPasses(artifact.Bytes, Report, selection.States)
                    : PreviewMonoShaderContract.ReadOriginalSpiCameraPasses(artifact.Bytes, Report, OriginalSpiCameraTargetStates(selection.States), RequiresOriginalSpiInstancedCameraOwner)
                : RequiresSourceControlGeometryOwner
                ? PreviewMonoShaderContract.ReadSourceControlGeometryMaterialPassContracts(artifact.Bytes, Report, selection.States, passes, sourceControlDirectionalAdditive)
                : RequiresPairedStaticGeometryOwner
                ? PreviewMonoShaderContract.ReadPairedStaticGeometryPasses(artifact.Bytes, Report, selection.States)
                : NullableOriginalSpsMaterialGroups != null
                ? PreviewMonoShaderContract.ReadNullableOriginalSpsMaterialPasses(artifact.Bytes, Report, passes, selection.States, NullableOriginalSpsMaterialGroups)
                : nativeEquivalentClass != null
                ? PreviewMonoShaderContract.ReadNativeVariantClassPasses(artifact.Bytes, Report, nativeEquivalentClass)
                : RequiresOriginalSpiScalarNativeMaterialOwner
                ? PreviewMonoShaderContract.ReadOriginalSpiScalarNativeGlobalsPasses(artifact.Bytes, Report, passes, selection.States)
                : originalSpiFeatures
                ? PreviewMonoShaderContract.ReadOriginalSpiMaterialPasses(artifact.Bytes, Report, selection.States, originalSpiOwner.Value)
                : associatedCameraMaterialOwners != null
                ? PreviewMonoShaderContract.ReadAssociatedCameraMaterialPasses(artifact.Bytes, Report, passes, selection.States)
                : nativeSpriteFeatures ? PreviewMonoShaderContract.ReadNativeSpriteMaterialPasses(artifact.Bytes, Report, passes, selection.States)
                : tessellationFeatures ? PreviewMonoShaderContract.ReadTessellationMaterialPasses(artifact.Bytes, Report, passes, selection.States)
                : currentSpiMonoDepthFeatures ? PreviewMonoShaderContract.ReadCurrentSpiMonoDepthMaterialPasses(artifact.Bytes, Report, passes, selection.States)
                : nativeLineFeatures ? PreviewMonoShaderContract.ReadNativeLineMaterialPasses(artifact.Bytes, Report, passes, selection.States)
                : nativeBillboardBodyTrail ? PreviewMonoShaderContract.ReadBillboardParticleBodyTrailPasses(artifact.Bytes, Report, selection.States)
                : original2021Features ? original2021NativeTrail
                    ? PreviewMonoShaderContract.ReadOriginal2021NativeTrailPasses(artifact.Bytes, Report, selection.States)
                    : original2021CaptureScope != null
                    ? PreviewMonoShaderContract.ReadOriginal2021CameraCapturePasses(artifact.Bytes, Report, selection.States, original2021CaptureScope)
                    : PreviewMonoShaderContract.ReadOriginal2021MaterialPasses(artifact.Bytes, Report, passes, selection.States)
                : cameraCapture ? serializedCohort.Read(nativeEquivalentCaptureStates ?? selection.States,
                    states => PreviewMonoShaderContract.ReadCameraCapturePasses(artifact.Archive, Report, states))
                : nativeCameraArtifact != null
                ? SelectPreparedNativeCameraPasses(selection.States)
                : nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals
                ? PreviewMonoShaderContract.ReadNativeMaterialPasses(artifact.Bytes, Report, passes, nativeEquivalentVariantUnion ? null : selection.States)
                : nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpiGlobals
                ? PreviewMonoShaderContract.ReadOriginalSpiNativeGlobalsPasses(artifact.Bytes, Report, selection.States)
                : nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                ? PreviewMonoShaderContract.ReadOriginalSpsNativeGlobalsPasses(artifact.Bytes, Report, passes, selection.States)
                : nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups
                ? nativeCameraMixedMaterialGroups
                    ? PreviewMonoShaderContract.ReadNativeMixedCameraParticlePasses(artifact.Bytes, Report, selection.States, nativePropertyTypes, passes.Single())
                    : nativeMixedMaterialGroups
                    ? PreviewMonoShaderContract.ReadNativeMixedMaterialGroupPasses(artifact.Bytes, Report, selection.States, nativePropertyTypes, passes.Single(), nativeStaticMixedMaterialGroups)
                    : completeNativeAuthoredCameraPasses
                    ? passes.SelectMany(pass => PreviewMonoShaderContract.ReadNativeAuthoredMaterialPasses(artifact.Bytes, Report, selection.States, nativePropertyTypes, pass)).ToArray()
                    : PreviewMonoShaderContract.ReadNativeAuthoredMaterialPasses(artifact.Bytes, Report, selection.States, nativePropertyTypes, passes.Single())
                : PreviewMonoShaderContract.ReadMaterialPasses(artifact.Bytes, Report, passes, nativeEquivalentVariantUnion ? null : selection.States);
            if (xrNativeArraySourceProved)
                PreviewMonoShaderContract.ProveXrNativeArrayInputBanks(artifact.Bytes, Report, passes, selection.States);
            BindPreparedNativeCameraOwners(contracts, storedOwnerMember, storedOwnerPathId);
            for (int index = 0; index < contracts.Length; index++)
            {
                if (nativeBillboardBodyTrail)
                {
                    if (!PreviewNativeParticleProfiles.BillboardBodyTrail(contracts[index]))
                        throw new System.IO.InvalidDataException("The selected Billboard body-and-trail cohort changed its source pass or native input profile.");
                    contracts[index].NativeBillboardBodyTrailFamily = true;
                    if (getStoredMaterial == null || !storedOwnerPathId.HasValue
                        || getStoredMaterial(storedOwnerPathId.Value) != (colorCopy?.Original ?? source))
                        throw new System.IO.InvalidDataException("Billboard body-and-trail selection requires its exact stored local Material owner.");
                    if (contracts[index].UsesLegacyParticleArrayDepthLayout)
                    {
                        contracts[index] = contracts[index].WithNativeMaterialOwners(source.shader, getStoredMaterial);
                        if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                        if (!contracts[index].NativeMaterialOwner(source).HasValue)
                            throw new System.IO.InvalidDataException("Billboard body-and-trail array depth has no exact selected Material owner.");
                    }
                }
                if (nativeCameraArtifact?.UsesTypedGlobals == true)
                {
                    if (getStoredMaterial == null)
                        throw new System.IO.InvalidDataException("Typed private camera groups require their exact native stored-owner getter.");
                    var original = colorCopy?.Original ?? source;
                    var owners = contracts[index].StoredMaterialOwners?.Where(id => getStoredMaterial(id) == original).ToArray();
                    if (owners == null || owners.Length != 1 || storedOwnerPathId.HasValue && storedOwnerPathId.Value != owners[0])
                        throw new System.IO.InvalidDataException("Typed private camera groups have no unique exact original Material owner.");
                    contracts[index] = PreviewMonoShaderContract.BindTypedCameraOwner(contracts[index], source, original,
                        getStoredMaterial, owners[0], nativeCameraArtifact, colorCopy, getStoredShader);
                }
                else if (graphNativeMaterialOwners != null)
                {
                    contracts[index] = contracts[index].WithGraphNativeMaterialOwner(source.shader,
                        colorCopy?.Original ?? source, storedOwnerPathId.Value, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                }
                else if (associatedCameraMaterialOwners != null)
                {
                    var original = colorCopy?.Original ?? source;
                    long owner = originalSpiOwner ?? ResolveAssociatedCameraMaterialOwner(source, getStoredMaterial, colorCopy);
                    if (contracts[index].LegacyParticleArrayDepth)
                    {
                        contracts[index] = contracts[index].WithNativeMaterialOwners(source.shader, getStoredMaterial);
                        if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    }
                    contracts[index].AssociatedCameraMaterialOwner = new PreviewStoredNativeMaterialOwner(original, source.shader,
                        getStoredMaterial, new PreviewStoredNativeMaterialFields(owner, contracts[index].NamedGlobalCameraInputs?.Names ?? Array.Empty<string>()));
                    contracts[index].AssociatedCameraColorCopy = colorCopy;
                }
                else if (storedNativeMaterialFields != null)
                {
                    if (RequiresSourceControlGeometryOwner && contracts[index].RequiresOptionalNativeGlobalTextureOwners)
                        contracts[index] = contracts[index].WithNativeMaterialOwners(source.shader, getStoredMaterial);
                    contracts[index] = contracts[index].WithStoredNativeMaterialFieldOwner(source.shader,
                        colorCopy?.Original ?? source, getStoredMaterial, storedNativeMaterialFields);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (RequiresSourceControlGeometryOwner)
                    {
                        contracts[index].SourceControlGeometryGetter = getStoredMaterial;
                        contracts[index].SourceControlGeometryShader = source.shader;
                    }
                    if (RequiresPairedStaticGeometryOwner)
                    {
                        contracts[index].PairedGeometryGetter = getStoredMaterial;
                        contracts[index].PairedGeometryShader = source.shader;
                    }
                }
                else if (nativeLineFeatures && nativeLineOwner)
                {
                    contracts[index] = contracts[index].WithNativeLineFeatureOwner(source.shader, colorCopy?.Original ?? source,
                        storedOwnerPathId.Value, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("The selected native line owner does not resolve to this source Material.");
                }
                else if (nativeSpriteFeatures)
                {
                    if (getStoredMaterial == null || !storedOwnerPathId.HasValue)
                        throw new System.IO.InvalidDataException("Native Sprite features require exact selected serialized/native Material ownership.");
                    contracts[index] = spriteGraphOwners == null
                        ? contracts[index].WithNativeSpriteFeatureOwner(source.shader, storedOwnerPathId.Value, getStoredMaterial)
                        : AssociateGraphSpriteOwner(contracts[index], source.shader, storedOwnerMember, storedOwnerPathId.Value, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("The native Sprite feature owner does not resolve to this source Material.");
                }
                else if (original2021Features)
                {
                    if (getStoredMaterial == null || !storedOwnerPathId.HasValue) throw new System.IO.InvalidDataException("Original-2021 features require exact selected serialized/native Material owner association.");
                    contracts[index] = contracts[index].WithOriginal2021FeatureOwner(source.shader, storedOwnerPathId.Value, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("The Original-2021 feature owner does not resolve to this source Material.");
                }
                else if (RequiresOriginalSpiNativeMaterialOwner)
                {
                    if (!storedOwnerPathId.HasValue || getStoredMaterial == null)
                        throw new System.IO.InvalidDataException("Original-SPI native globals require the exact selected stored/native Material association.");
                    contracts[index] = contracts[index].WithOriginalSpiNativeGlobalsOwner(source.shader, storedOwnerPathId.Value, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("The original-SPI native group owner does not resolve to this source Material.");
                }
                else if (RequiresOriginalSpsNativeMaterialOwner)
                {
                    if (!storedOwnerPathId.HasValue || getStoredMaterial == null)
                        throw new System.IO.InvalidDataException("Original-SPS native globals require the exact selected serialized/native Material owner association.");
                    contracts[index] = contracts[index].WithOriginalSpsNativeGlobalsOwner(source.shader, storedOwnerPathId.Value, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("The original-SPS native group owner does not resolve to this source Material.");
                }
                else if (contracts[index].RequiresNativeGlobalArrayProvider)
                {
                    if (!storedOwnerPathId.HasValue || getStoredMaterial == null)
                        throw new System.IO.InvalidDataException("Native external arrays require an exact selected serialized/native Material owner association.");
                    contracts[index] = xrNativeArraySourceProved
                        ? contracts[index].WithXrNativeGlobalArrayOwner(source.shader, storedOwnerPathId.Value, getStoredMaterial)
                        : contracts[index].WithNativeGlobalArrayOwner(source.shader, storedOwnerPathId.Value, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("Native external array owner does not resolve to this source Material.");
                }
                else if (nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups)
                {
                    if (getStoredMaterial == null)
                        throw new System.IO.InvalidDataException("Authored native groups require their exact stored/native Material owner getter.");
                    contracts[index].NativeAuthoredMaterialOwnerFamily = this;
                    if (nativeMixedMaterialGroups) contracts[index].AssociateNativeMixedShaderOwner(source.shader, getStoredMaterial);
                    contracts[index] = contracts[index].WithNativeAuthoredMaterialGroupOwner(source.shader,
                        colorCopy?.Original ?? source, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (UsesTessellationGeometryFeatureSelection)
                    {
                        contracts[index].TessellationGeometryGetter = getStoredMaterial;
                        contracts[index].TessellationGeometryShader = source.shader;
                    }
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("Authored native groups have no exact native source Material owner.");
                }
                else if (contracts[index].UsesLegacyParticleArrayDepthLayout)
                {
                    if (getStoredMaterial == null) throw new System.IO.InvalidDataException("Legacy array depth requires its actual owning native Material getter.");
                    contracts[index] = contracts[index].WithNativeMaterialOwners(source.shader, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                    if (!contracts[index].NativeMaterialOwner(source).HasValue)
                        throw new System.IO.InvalidDataException("Legacy array depth has no exact native source Material owner.");
                }
                else if (cameraCapture && getStoredMaterial != null)
                {
                    contracts[index] = contracts[index].WithNativeMaterialOwners(source.shader, getStoredMaterial);
                    if (colorCopy != null) contracts[index] = contracts[index].WithNativeMaterialColorCopy(colorCopy);
                }
                var contract = contracts[index];
                contract.MaterialPassSelection = selection; contract.SinglePassNativeInputs = singlePassNativeInputs; contract.NativeMaterialGlobals = nativeMaterialGlobals;
                contract.RetainedNativePropertyTypes = nativePropertyTypes; contract.RetainsOriginalInstancingCapability = retainOriginalInstancingCapability;
                contract.RetainedSourceHasNoObjectInstancingPrograms = retainedSourceWithoutObjectInstancing;
                contract.NonInstancedOnlyCaptureFamily = nonInstancedOnlyCaptureFamily;
                contract.NativeRendererPropertyBlocks = nativeRendererPropertyBlocks;
                if (contract.UsesNativeAuthoredMaterialGroups && !(nativeCameraArtifact is Original2021PlayerCameraArtifact))
                    contract.NativeAuthoredMaterialGroups = nativeMixedMaterialGroups
                        ? PreviewMonoShaderContract.ReadNativeMixedMaterialGroupNames(contract, nativePropertyTypes)
                        : PreviewMonoShaderContract.ReadNativeAuthoredMaterialGroupNames(contract, nativePropertyTypes);
                contract.NativeRendererCaptureTextureDimensions = nativeRendererCaptureTextureDimensions;
                if (retainedNativeMaterialGroups != null)
                    contracts[index] = retainedNativeMaterialGroups.Bind(contract, source, storedOwnerPathId, getStoredMaterial, colorCopy);
                if (nullableNativeMaterialGroups != null)
                    contracts[index] = nullableNativeMaterialGroups.Bind(contract, source, getStoredMaterial, colorCopy);
                if (NullableOriginalSpsMaterialGroups != null)
                    contracts[index] = NullableOriginalSpsMaterialGroups.Bind(contract, source, getStoredMaterial, colorCopy);
                if (NullableStaticCaptureGroups != null)
                    contracts[index] = NullableStaticCaptureGroups.Bind(contracts[index], source, getStoredMaterial, colorCopy, preparedCaptureOrdinaryDispatch);
                if (nativeReflectionProof != null)
                    contracts[index].NativeReflection = new PreviewNativeReflectionProfile(nativeReflectionProof, contracts[index],
                        source, colorCopy?.Original ?? source, storedOwnerPathId.Value, getStoredMaterial);
            }
            if (legacyMaterialInstancingCapability != null && source.enableInstancing)
                legacyMaterialInstancingCapability.Associate(artifact.Bytes, source, colorCopy?.Original ?? source,
                    getStoredMaterial, colorCopy, selection, contracts);
            if (originalSpsTextureHdrInputs != null)
            {
                if (!RequiresOriginalSpsNativeMaterialOwner || !storedOwnerPathId.HasValue || getStoredMaterial == null)
                    throw new System.IO.InvalidDataException("Generated HDR inputs require their exact original-SPS native owner getter.");
                selection.RetainedTextureHdrOwner = originalSpsTextureHdrInputs.Bind(source, colorCopy?.Original ?? source,
                    storedOwnerPathId.Value, getStoredMaterial, contracts);
            }
            foreach (var contract in contracts) contract.PrepareNativeCameraStaticCapability();
            return new PreviewMaterialPassSet(source, contracts);
        }

        private const int CaptureCohortSlots = 4;

        private PreviewMonoShaderContract[] SelectPreparedNativeCameraPasses(IReadOnlyDictionary<string, bool> states)
        {
            if (nativeCameraArtifact.RetainsSourceInstancingCapability)
            {
                foreach (string name in nativeCameraArtifact.RetainedObjectSelectors)
                    if (!states.TryGetValue(name, out bool enabled) || enabled)
                        throw new NotSupportedException("Native camera execution requires its effective object-instancing selectors to stay false.");
                foreach (var state in states)
                    if (state.Value && IsObjectInstancingFeature(state.Key))
                        throw new NotSupportedException("Native camera execution has no source object-instancing producer.");
            }
            var result = new PreviewMonoShaderContract[preparedNativeCameraPasses.Length];
            for (int pass = 0; pass < result.Length; pass++)
                result[pass] = preparedNativeCameraPasses[pass].Select(states);
            return result;
        }

        // Planning may alternate between capture selectors. Retain a bounded set of source-only
        // cohorts from this family's archive and bind Unity ownership only to fresh contract copies.
        internal sealed class SerializedCohortCache
        {
            private readonly Entry[] entries;
            private int next;

            internal SerializedCohortCache(int slots) => entries = new Entry[slots];

            internal PreviewMonoShaderContract[] Read(IReadOnlyDictionary<string, bool> current,
                Func<IReadOnlyDictionary<string, bool>, PreviewMonoShaderContract[]> read)
            {
                foreach (var entry in entries)
                    if (entry.Matches(current)) return Copy(entry.Prototypes);

                var prototypes = read(current);
                using (PreparedStorageGrowth.Begin(this))
                {
                    entries[next] = new Entry(current.ToArray(), prototypes);
                    next = (next + 1) % entries.Length;
                }
                return Copy(prototypes);
            }

            private static PreviewMonoShaderContract[] Copy(PreviewMonoShaderContract[] prototypes)
            {
                var result = new PreviewMonoShaderContract[prototypes.Length];
                for (int index = 0; index < result.Length; index++)
                    result[index] = prototypes[index].CopySerializedCohort();
                return result;
            }

            private readonly struct Entry
            {
                private readonly KeyValuePair<string, bool>[] states;
                internal readonly PreviewMonoShaderContract[] Prototypes;

                internal Entry(KeyValuePair<string, bool>[] states, PreviewMonoShaderContract[] prototypes)
                { this.states = states; Prototypes = prototypes; }

                internal bool Matches(IReadOnlyDictionary<string, bool> current)
                {
                    if (states == null || states.Length != current.Count) return false;
                    foreach (var state in states)
                        if (!current.TryGetValue(state.Key, out bool enabled) || enabled != state.Value) return false;
                    return true;
                }
            }
        }

        private long ResolveAssociatedCameraMaterialOwner(Material source, Func<long, UnityEngine.Object> getStoredMaterial,
            PreviewMaterialColorCopy colorCopy)
        {
            if (getStoredMaterial == null)
                throw new System.IO.InvalidDataException("Associated camera features require the exact stored/native Material getter.");
            var original = colorCopy?.Original ?? source;
            var owners = associatedCameraMaterialOwners.Where(pathId => getStoredMaterial(pathId) == original).ToArray();
            if (owners.Length != 1 || !original || original.shader != source.shader)
                throw new System.IO.InvalidDataException("Associated camera features have no unique exact stored/native Material owner.");
            return owners[0];
        }

        internal bool OwnsNativeAuthoredMaterialContract(PreviewMonoShaderContract contract)
            => nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups
                && (nativeRendererPropertyBlocks || UsesTessellationGeometryFeatureSelection) && (!singlePassNativeInputs || nativeCameraMixedMaterialGroups && contract.NativeMonoCohortView) && !cameraCapture
                && (completeNativeAuthoredCameraPasses
                    ? passes.Length >= 1 && passes.Length <= 8 && nativeAuthoredPrimaryPassCount >= passes.Length
                        && nativeAuthoredPrimaryPassCount <= 8 && contract.PrimaryPassCount == nativeAuthoredPrimaryPassCount
                        && passes.Contains(contract.PassIndex)
                    : passes.Length == 1 && contract.PassIndex == passes[0])
                && (!(nativeCameraArtifact is Original2021PlayerCameraArtifact player) || player.OwnsQualifiedContract(contract))
                && ReferenceEquals(contract.NativeAuthoredMaterialOwnerFamily, this)
                && ReferenceEquals(contract.Report, Report) && contract.NativeRendererPropertyBlocks == nativeRendererPropertyBlocks
                && contract.UsesTessellationGeometry == UsesTessellationGeometryFeatureSelection
                && contract.NativeMixedMaterialGroupsDiagnostic == nativeMixedMaterialGroups
                && contract.NativeStaticMixedMaterialGroupsDiagnostic == nativeStaticMixedMaterialGroups
                && contract.NativeMixedCameraParticleGroupsDiagnostic == nativeCameraMixedMaterialGroups
                && PreviewMonoShaderContract.IsNativeAuthoredMaterialGroups(contract) && PreviewMonoBindings.NativeStaticPrefix(contract)
                && contract.RetainedNativePropertyTypes.Count == nativePropertyTypes.Count
                && nativePropertyTypes.All(property => contract.RetainedNativePropertyTypes.TryGetValue(property.Key, out int type) && type == property.Value)
                && contract.StoredMaterialOwners != null && contract.StoredMaterialOwners.Length > 0
                && (!contract.SinglePassNativeInputs || nativeCameraMixedMaterialGroups && contract.NativeMonoCohortView)
                && contract.Capture == null && !contract.Original2021DiagnosticView
                && !contract.RequiresNativeGlobalArrayProvider && !contract.LegacyParticleArrayDepth
                && (!contract.RequiresCurrentCameraArrayDepth || contract.HasStaticCameraDepth
                    && ReferenceEquals(contract.NativeCameraExecutionArtifact, nativeCameraArtifact));
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewMonoShaderContract CopySerializedCohort() => (PreviewMonoShaderContract)MemberwiseClone();
    }

    /// <summary>Ordered camera-pass contracts for one original Material; not a per-Shader layout union.</summary>
    public sealed partial class PreviewMaterialPassSet
    {
        internal PreviewMonoShaderContract[] Contracts { get; }
        /// <summary>Borrowed exact Material identity retained with its Shader and textures until registration release.</summary>
        public Material Source { get; }
        internal PreviewMaterialPassSet(Material source, PreviewMonoShaderContract[] contracts) { Source = source; Contracts = contracts; }
        /// <summary>Requires an exact associated-camera selection whose selected programs consume no camera depth.</summary>
        /// <remarks>Call after Resolve on Unity's main thread. This retains the existing stored/native owner and effective
        /// local/global selector guards; registration must preserve them through submission. It supplies no depth resource,
        /// marks the contracts for repeated binding validation, changes no Material state and grants no other input or renderer capability.</remarks>
        /// <exception cref="NotSupportedException">The set lacks an exact associated selection or its selected programs need camera depth.</exception>
        public void RequireDepthFreeAssociatedCameraSelection()
        {
            if (Contracts.Length == 0)
                throw new NotSupportedException("Depth-free promotion requires an exact associated camera Material selection.");
            foreach (var contract in Contracts) RequireDepthFreeAssociatedCameraSelection(Source, contract);
            foreach (var contract in Contracts) contract.MaterialPassSelection.RequiresDepthFreeAssociatedCameraSelection = true;
        }

        internal static void RequireDepthFreeAssociatedCameraSelection(Material source, PreviewMonoShaderContract contract)
        {
            if (!contract.AssociatedCameraFeatureSelection || contract.MaterialPassSelection == null || contract.AssociatedCameraMaterialOwner == null)
                throw new NotSupportedException("Depth-free promotion requires an exact associated camera Material selection.");
            contract.MaterialPassSelection.Validate(source);
            contract.AssociatedCameraMaterialOwner.Validate();
            contract.AssociatedCameraColorCopy?.Validate();
            if (contract.Textures.Any(input => input.Name == "_CameraDepthTexture") || contract.RequiresCurrentCameraArrayDepth)
                throw new NotSupportedException("The selected associated camera cohort consumes camera depth; no depth-free promotion is available. Effective features: "
                    + string.Join(", ", contract.MaterialPassSelection.States.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => pair.Key + "=" + pair.Value)) + ".");
        }

        /// <summary>Tests whether an exact static source slot has a consumed native material field behind an ambiguous empty slot-block readback.</summary>
        /// <param name="renderer">Borrowed MeshRenderer currently retaining this set's exact source Material at the requested slot.</param>
        /// <param name="materialSlot">Original material slot index; no slot or block is replaced.</param>
        /// <returns>True only for a consumed scalar/vector $Globals field in the whole-renderer block when the slot copy is empty.</returns>
        /// <remarks>Call on Unity's main thread. This reads owned temporary block copies for presence only, without selecting precedence or field values.
        /// A separately read native-renderer family
        /// and complete renderer/slot validation are still required. Nonempty slots keep their current provider route.</remarks>
        /// <exception cref="ArgumentNullException">The renderer is unavailable.</exception>
        /// <exception cref="ArgumentException">The slot does not retain this set's exact source Material.</exception>
        public bool NeedsNativeRendererPropertyBlocks(MeshRenderer renderer, int materialSlot)
            => NeedsNativeRendererPropertyBlocks(Source, Contracts, renderer, materialSlot);

        /// <summary>Tests whether an exposed field in a named Material group has an ambiguous whole-renderer override.</summary>
        /// <param name="renderer">Borrowed original MeshRenderer retaining this set's exact source Material.</param>
        /// <param name="materialSlot">Exact original Material slot; no slot or block is changed.</param>
        /// <returns>True only for a consumed exposed scalar/vector field outside $Globals with an empty slot-block readback.</returns>
        /// <remarks>Presence only, on Unity's main thread. A separately proved complete authored-group family and exact static slot registration are still required; this does not resolve precedence or supply a value.</remarks>
        /// <exception cref="ArgumentNullException">The renderer is unavailable.</exception>
        /// <exception cref="ArgumentException">The slot does not retain this set's exact source Material.</exception>
        public bool NeedsNativeRendererAuthoredGroups(MeshRenderer renderer, int materialSlot)
            => NeedsNativeRendererPropertyBlocks(Source, Contracts, renderer, materialSlot, exposedNamedGroups: true);

        internal static bool NeedsNativeRendererPropertyBlocks(Material source, PreviewMonoShaderContract[] contracts,
            MeshRenderer renderer, int materialSlot, bool exposedNamedGroups = false)
        {
            if (!renderer) throw new ArgumentNullException(nameof(renderer));
            var materials = renderer.sharedMaterials;
            if (materialSlot < 0 || materialSlot >= materials.Length || materials[materialSlot] != source)
                throw new ArgumentException("Native block inspection requires the exact original Material slot.", nameof(materialSlot));
            if (!renderer.HasPropertyBlock() || contracts.Any(contract => contract.NativeRendererPropertyBlocks)) return false;
            var whole = new MaterialPropertyBlock(); var slot = new MaterialPropertyBlock();
            try
            {
                renderer.GetPropertyBlock(whole); renderer.GetPropertyBlock(slot, materialSlot);
                if (whole.isEmpty || !slot.isEmpty) return false;
                return contracts.Any(contract => contract.Buffers.Where(buffer => exposedNamedGroups ? buffer.Name != "$Globals" : buffer.Name == "$Globals").SelectMany(buffer => buffer.Fields)
                    .Any(field => !field.UnreadByProgram && !field.UnconsumedVarying && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                        && (!exposedNamedGroups || source.HasProperty(field.Name))
                        && !contract.StateProperties.Contains(field.Name) && whole.HasProperty(Shader.PropertyToID(field.Name))));
            }
            finally { whole.Clear(); slot.Clear(); }
        }

        /// <summary>Associates each exact pass through the distinct retained consumer-prefab identity capability.</summary>
        /// <param name="ownership">Exact tag-only consumer owner retained through all registration releases.</param>
        /// <returns>A pass set preserving original Material keys and every input/selector contract.</returns>
        /// <exception cref="NotSupportedException">The native consumer lifetime or binding no longer qualifies.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact report or reversible identity receipt differs.</exception>
        public PreviewMaterialPassSet WithConsumerSubshaderIdentity(PreviewConsumerSubshaderOwnership ownership)
            => new PreviewMaterialPassSet(Source, Contracts.Select(contract => contract.WithConsumerSubshaderIdentity(ownership, Source.shader)).ToArray());

        /// <summary>Associates every selected camera contract with the same exact private tag-only native Shader.</summary>
        /// <param name="receipt">Exact report-bound identity receipt.</param>
        /// <param name="originalConvertedArtifact">Unchanged report artifact, before preview derivatives.</param>
        /// <returns>A pass-set copy preserving its source, selectors, input providers and pass order.</returns>
        public PreviewMaterialPassSet WithSubshaderIdentity(PreviewSubshaderIdentityReceipt receipt, byte[] originalConvertedArtifact)
            => new PreviewMaterialPassSet(Source, Contracts.Select(contract => contract.WithSubshaderIdentity(receipt, originalConvertedArtifact, Source.shader)).ToArray());

        internal bool HasNativeSpriteFeatureProfile => Contracts.Length == 1 && Contracts[0].IsNativeSpriteFeatureProfile(Source);

        // The same Shader's other Materials retain their original union contract.
        // A selected Sprite profile can coexist only with that exact report/pass.
        internal bool CanCoexistWithNativeSpriteDefault(PreviewMonoShaderContract contract)
            => HasNativeSpriteFeatureProfile && contract != null && contract.MaterialPassSelection == null
                && !contract.NativeSpriteFeatures && contract.NativeScheduling == null && contract.Capture == null
                && !contract.Original2021DiagnosticView && !contract.OriginalSpsView && !contract.CurrentCameraViewport0Diagnostic
                && !contract.NativeMaterialGlobalsDiagnostic && contract.HasNonInstancedViewer
                && ReferenceEquals(contract.Report, Contracts[0].Report) && contract.PassIndex == Contracts[0].PassIndex
                && contract.PrimaryPassCount == Contracts[0].PrimaryPassCount
                && contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase);
        /// <summary>Creates the explicit exact-Material native trail association. This grants no general Material-family provider privileges.</summary>
        /// <param name="source">Borrowed current source Material, unchanged except any separately validated tint copy.</param>
        /// <param name="contract">Exact original input contract; all provider and selector restrictions remain.</param>
        /// <param name="receipt">Receipt for the added private Shader and stored local Material owners.</param>
        /// <param name="originalConvertedArtifact">Unchanged input artifact for source-object hash verification.</param>
        /// <param name="nativeShader">Exact added native Shader from the receipt's owning getter; retain until release.</param>
        /// <param name="storedMaterialId">Exact local original Material PathID recorded by the receipt.</param>
        /// <param name="getStoredOwner">Owning native getter for that serialized member.</param>
        /// <param name="colorCopy">Optional existing tint-copy witness, retained and validated through release.</param>
        /// <returns>A single exact-Material contract, usable only on qualified native trail slots.</returns>
        /// <exception cref="NotSupportedException">Stored/native ownership or disabled-pass absence is unproved.</exception>
        public static PreviewMaterialPassSet ForNativeScheduling(Material source, PreviewMonoShaderContract contract,
            PreviewNativeSchedulingReceipt receipt, byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!source || !source.shader) throw new ArgumentNullException(nameof(source));
            var original = colorCopy?.Original ?? source;
            if (receipt == null || !receipt.StoredLocalMaterialIds.Contains(storedMaterialId) || getStoredOwner == null || getStoredOwner(storedMaterialId) != original
                || colorCopy != null && colorCopy.Material != source)
                throw new NotSupportedException("Private scheduling requires the exact local stored/native trail Material owner without ambiguous disabled-pass entries.");
            colorCopy?.Validate();
            var associated = contract.WithNativeScheduling(receipt, originalConvertedArtifact, source.shader, nativeShader);
            if (associated.UsesLegacyParticleArrayDepthLayout)
            {
                associated = associated.WithNativeMaterialOwners(source.shader, getStoredOwner);
                if (colorCopy != null) associated = associated.WithNativeMaterialColorCopy(colorCopy);
                if (!associated.NativeMaterialOwner(source).HasValue)
                    throw new NotSupportedException("Private trail array depth requires its exact stored/native Material owner.");
            }
            else associated.NativeMaterialColorCopy = colorCopy;
            return new PreviewMaterialPassSet(source, new[] { associated });
        }

        /// <summary>Associates an exact selector-resolved Material with the separate Billboard body-and-trail scheduling owner.</summary>
        /// <param name="source">The borrowed original Material, or its independently checked _Color-only copy.</param>
        /// <param name="contract">The selected feature-cohort contract from the explicit Billboard body-and-trail family.</param>
        /// <param name="receipt">Exact private Shader lineage and owner kind.</param>
        /// <param name="originalConvertedArtifact">Unchanged source artifact used to validate Shader identity and program absence.</param>
        /// <param name="nativeShader">Added private Shader from the exact serialized member/PathID getter.</param>
        /// <param name="storedMaterialId">Exact local source Material PathID selected by the prefab graph.</param>
        /// <param name="getStoredOwner">Getter returning the original stored Material owner by local PathID.</param>
        /// <param name="colorCopy">Optional checked _Color-only copy retained through registration release.</param>
        /// <returns>One selector-guarded contract owned only by an enabled-trail Billboard body or trail slot.</returns>
        /// <exception cref="NotSupportedException">The family, receipt, source owner, or stored pass state is outside the explicit route.</exception>
        public static PreviewMaterialPassSet ForNativeSchedulingBillboardBodyTrail(Material source,
            PreviewMonoShaderContract contract, PreviewNativeSchedulingReceipt receipt, byte[] originalConvertedArtifact,
            Shader nativeShader, long storedMaterialId, Func<long, UnityEngine.Object> getStoredOwner,
            PreviewMaterialColorCopy colorCopy = null)
        {
            if (!source || !source.shader) throw new ArgumentNullException(nameof(source));
            var original = colorCopy?.Original ?? source;
            if (receipt == null || receipt.OwnerKind != PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
                || !receipt.StoredLocalMaterialIds.Contains(storedMaterialId) || getStoredOwner == null
                || getStoredOwner(storedMaterialId) != original || colorCopy != null && colorCopy.Material != source
                || contract == null || !contract.NativeBillboardBodyTrailFamily
                || contract.MaterialPassSelection == null || contract.MaterialPassSelection.Source != source
                || !PreviewNativeParticleProfiles.BillboardBodyTrail(contract))
                throw new NotSupportedException("Billboard body-and-trail scheduling requires an exact selector-resolved feature family and local stored Material owner.");
            colorCopy?.Validate();
            var associated = contract.WithNativeScheduling(receipt, originalConvertedArtifact, source.shader, nativeShader);
            if (associated.UsesLegacyParticleArrayDepthLayout)
            {
                associated = associated.WithNativeMaterialOwners(source.shader, getStoredOwner);
                if (colorCopy != null) associated = associated.WithNativeMaterialColorCopy(colorCopy);
                if (!associated.NativeMaterialOwner(source).HasValue)
                    throw new NotSupportedException("Billboard body-and-trail array depth requires its exact stored/native Material owner.");
            }
            else associated.NativeMaterialColorCopy = colorCopy;
            return new PreviewMaterialPassSet(source, new[] { associated });
        }
        /// <summary>Composes this exact current SPI MONO feature selection with its private native trail scheduling receipt.</summary>
        /// <param name="receipt">Exact source-to-private Shader lineage with its proved hidden array-depth declaration.</param>
        /// <param name="originalConvertedArtifact">Unchanged source archive retaining every feature cohort and local Material owner.</param>
        /// <param name="nativeShader">Added private Shader from its owning graph getter; retain through release.</param>
        /// <param name="storedMaterialId">Exact local original Material PathID recorded by the receipt.</param>
        /// <param name="getStoredOwner">Owning getter returning that unchanged original Material.</param>
        /// <param name="colorCopy">Optional checked tint copy retained through release.</param>
        /// <returns>A private trail pass set retaining the actual effective selectors and current camera/depth ownership guards.</returns>
        /// <exception cref="NotSupportedException">The selected set lacks its exact current SPI MONO trail proof.</exception>
        /// <exception cref="System.IO.InvalidDataException">The original source, stored owner or private Shader receipt provenance disagrees.</exception>
        public PreviewMaterialPassSet WithCurrentSpiMonoDepthNativeScheduling(PreviewNativeSchedulingReceipt receipt,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (Contracts.Length != 1 || Contracts[0].CurrentSpiMonoDepth == null
                || !Contracts[0].CurrentSpiMonoDepth.Matches(Contracts[0]) || !PreviewNativeParticleProfiles.TrailOnly(Contracts[0])
                || receipt == null || receipt.OwnerKind != PreviewNativeSchedulingOwnerKind.NoneModeTrail)
                throw new NotSupportedException("Private current SPI MONO trail scheduling requires its exact selected feature cohort.");
            Contracts[0].MaterialPassSelection.Validate(Source);
            return ForNativeScheduling(Source, Contracts[0], receipt, originalConvertedArtifact, nativeShader,
                storedMaterialId, getStoredOwner, colorCopy);
        }

        /// <summary>Composes this exact selected Original-2021 trail cohort with a source-preserving private native scheduling receipt.</summary>
        /// <param name="receipt">Exact source-to-private Shader lineage for this report and complete original Shader payload.</param>
        /// <param name="originalConvertedArtifact">Unchanged source archive retaining the report's Shader and local Material owners.</param>
        /// <param name="nativeShader">Exact added private Shader from its owning graph getter, retained through release.</param>
        /// <param name="storedMaterialId">Exact local original Material PathID.</param>
        /// <param name="getStoredOwner">Exact report-member getter returning the borrowed original Material.</param>
        /// <param name="colorCopy">Optional checked tint copy; only _Color may differ from its stored original.</param>
        /// <returns>A private scheduling pass set retaining its feature, owner and source-capability guards.</returns>
        /// <exception cref="System.IO.InvalidDataException">The selected cohort, Shader lineage or immutable owner proof differs.</exception>
        /// <exception cref="NotSupportedException">This set lacks the explicit non-instanced Original-2021 native trail proof.</exception>
        public PreviewMaterialPassSet WithOriginal2021NativeScheduling(PreviewNativeSchedulingReceipt receipt,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (Contracts.Length != 1 || Contracts[0].Original2021NativeTrailCohort == null
                || !Contracts[0].Original2021NativeTrailCohort.MatchesSelectedContract(Contracts[0]))
                throw new NotSupportedException("Private Original-2021 trail scheduling requires its exact selected non-instanced cohort and source capability witness.");
            Contracts[0].MaterialPassSelection.Validate(Source);
            if (!Contracts[0].NativeMaterialOwner(Source).HasValue)
                throw new System.IO.InvalidDataException("The selected Original-2021 trail has no exact stored/native Material owner.");
            return ForNativeScheduling(Source, Contracts[0], receipt, originalConvertedArtifact, nativeShader,
                storedMaterialId, getStoredOwner, colorCopy);
        }

        /// <summary>Composes a complete authored native Material group with private None-mode trail scheduling.</summary>
        /// <param name="receipt">Exact NoneModeTrail source-to-private Shader receipt.</param>
        /// <param name="originalConvertedArtifact">Unchanged converted source artifact for receipt validation.</param>
        /// <param name="nativeShader">Added private Shader from its exact owning getter; retain through registration release.</param>
        /// <param name="storedMaterialId">Exact local stored source Material identity.</param>
        /// <param name="getStoredOwner">Getter bound to the report member and original Material owner.</param>
        /// <param name="colorCopy">Optional existing checked tint witness, unchanged through release.</param>
        /// <param name="scheduled">Separate exact-Material trail profile, or null when this metadata, receipt or source capability is unsupported.</param>
        /// <returns>True after composing complete native groups and private trail lineage; false leaves the existing route available.</returns>
        /// <remarks>No block value is read, supplied or changed. Registration still requires the original None-mode emitter,
        /// enabled slot1 trail, source slots/streams and exclusive private Shader lifetime. Other fields, state, textures and all
        /// constant-buffer overrides keep their guards. An enabled source instancing capability is retained only when the exact receipt
        /// proves no executable object-instancing programs; the owned submission stays non-instanced. Native group and property-block delivery require runtime qualification.</remarks>
        /// <exception cref="NotSupportedException">The live source, selected features or scheduling contract changed.</exception>
        /// <exception cref="System.IO.InvalidDataException">Exact source/native ownership or receipt bytes disagree.</exception>
        public bool TryWithNativeAuthoredMaterialTrailScheduling(PreviewNativeSchedulingReceipt receipt,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, out PreviewMaterialPassSet scheduled, PreviewMaterialColorCopy colorCopy = null)
        {
            scheduled = null;
            if (Contracts.Length != 1 || receipt == null || receipt.OwnerKind != PreviewNativeSchedulingOwnerKind.NoneModeTrail
                || !PreviewMonoShaderContract.CanRetainNativeParticleAuthoredMaterialGroups(Contracts[0])) return false;
            if (!Source) throw new NotSupportedException("Retained native trail groups lost their source Material.");
            Contracts[0].MaterialPassSelection.Validate(Source);
            var owner = Contracts[0].NativeMaterialOwner(Source);
            if (!owner.HasValue || owner.Value != storedMaterialId
                || !ReferenceEquals(colorCopy, Contracts[0].NativeMaterialColorCopy))
                throw new System.IO.InvalidDataException("Retained native trail groups lost their exact stored/native Material owner or tint witness.");
            var associated = Contracts[0].WithNativeParticleAuthoredMaterialGroups();
            var candidate = ForNativeScheduling(Source, associated, receipt, originalConvertedArtifact, nativeShader,
                storedMaterialId, getStoredOwner, colorCopy);
            if (Source.enableInstancing && !candidate.Contracts[0].HasNonInstancedNativeTrailCapability) return false;
            scheduled = candidate;
            return true;
        }

        /// <summary>Composes this exact selector-resolved Billboard body-and-trail cohort with its private scheduling receipt.</summary>
        /// <param name="receipt">Exact source-to-private Shader lineage for the selected Material's report.</param>
        /// <param name="originalConvertedArtifact">Unchanged source archive retaining the report Shader and local Material owners.</param>
        /// <param name="nativeShader">Exact added private Shader from its owning graph getter.</param>
        /// <param name="storedMaterialId">Exact local original Material PathID.</param>
        /// <param name="getStoredOwner">Exact report-member getter returning the original Material.</param>
        /// <param name="colorCopy">Optional checked _Color-only witness.</param>
        /// <returns>A pass set retained only by the enabled-trail Billboard body/trail handoff.</returns>
        public PreviewMaterialPassSet WithNativeSchedulingBillboardBodyTrail(PreviewNativeSchedulingReceipt receipt,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (Contracts.Length != 1 || !Contracts[0].NativeBillboardBodyTrailFamily
                || !PreviewNativeParticleProfiles.BillboardBodyTrail(Contracts[0]))
                throw new NotSupportedException("Private Billboard body-and-trail scheduling requires its exact selected source feature cohort.");
            Contracts[0].MaterialPassSelection.Validate(Source);
            return ForNativeSchedulingBillboardBodyTrail(Source, Contracts[0], receipt, originalConvertedArtifact,
                nativeShader, storedMaterialId, getStoredOwner, colorCopy);
        }

        /// <summary>True only for the exact single ForwardBase StarNest240 particle layout, including native Object0/Inverse64 in UnityPerDraw160.</summary>
        /// <remarks>Metadata eligibility only. Registration still requires explicit FPFC particle inputs, the observed renderer/stream profile and no consumed property-block overrides.</remarks>
        public bool HasNativeStarNestParticleLayout => Contracts.Length == 1 && PreviewNativeStarNestParticles.HasLayout(Contracts[0]);
        /// <summary>True when every selected camera pass can use native particle geometry and a canonical UnityPerDraw160 or UnityPerDraw176 prefix.</summary>
        /// <remarks>Metadata eligibility only. Registration requires diagnostic inputs and validates the native body, stream layout, material slots and consumed overrides. Original instance/viewport producers remain unsupported; owned camera capture inputs retain their separate validation.</remarks>
        public bool HasNativeParticleCameraPassLayout => Contracts.Length != 0 && Contracts.All(PreviewNativeParticleProfiles.CameraPass);
        /// <summary>True only for one exact receipt-bound, selector-resolved Billboard body/trail slot contract.</summary>
        /// <remarks>Metadata eligibility only. Runtime registration still requires the paired enabled-trail renderer, original source streams, exact owner handoff, current selected inputs and cleanup.</remarks>
        public bool HasNativeBillboardBodyTrailProfile => Contracts.Length == 1
            && Contracts[0].NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
            && Contracts[0].NativeBillboardBodyTrailFamily
            && PreviewNativeParticleProfiles.BillboardBodyTrail(Contracts[0]);
        /// <summary>Preview-artifact ordinary-pass indices in source order; native registration separately maps omitted editor-only passes. Capture contracts retain original indices in CameraCapture.</summary>
        public IReadOnlyList<int> CameraPassIndices => Array.AsReadOnly(Contracts.Select(c => c.PassIndex).ToArray());
    }

    internal sealed class PreviewMaterialPassSelection
    {
        internal readonly Material Source;
        private readonly Shader shader;
        private readonly LocalKeyword[] keywords;
        private readonly bool? sourceInstancingCapability;
        internal readonly IReadOnlyDictionary<string, bool> States;
        internal bool RequiresDepthFreeAssociatedCameraSelection;
        internal bool RetainsSourceInstancingCapability => sourceInstancingCapability.HasValue;
        internal readonly HashSet<string> UnexposedInputs;
        private readonly bool singlePassNativeInputs;
        private readonly bool original2021Features;
        internal readonly bool NativeSpriteFeatures;
        private readonly bool nativeAuthoredGroups;
        private readonly HashSet<string> generatedTextureInputs;
        internal PreviewOriginalSpsTextureHdrOwner RetainedTextureHdrOwner;
        internal PreviewStoredNativeMaterialOwner LegacyMaterialInstancingOwner;
        internal PreviewMaterialColorCopy LegacyMaterialInstancingColorCopy;
        internal bool Original2021Features => original2021Features;
        internal PreviewMaterialPassSelection(Material source, string[] features, string[] unexposedInputs, bool singlePassNativeInputs = false,
            bool original2021Features = false, IReadOnlyDictionary<string, bool> keywordOverridability = null, bool nativeSpriteFeatures = false, bool retainInstancingCapability = false, bool nativeAuthoredGroups = false)
        {
            if (!source || !source.shader) throw new ArgumentException("A live exact native Material/Shader identity is required.", nameof(source));
            Source = source; shader = source.shader; this.singlePassNativeInputs = singlePassNativeInputs;
            if (retainInstancingCapability) sourceInstancingCapability = source.enableInstancing;
            this.original2021Features = original2021Features;
            NativeSpriteFeatures = nativeSpriteFeatures; this.nativeAuthoredGroups = nativeAuthoredGroups;
            if (keywordOverridability != null && !new HashSet<string>(features, StringComparer.Ordinal).SetEquals(keywordOverridability.Keys))
                throw new ArgumentException("Native keyword scopes differ from the complete feature domain.", nameof(keywordOverridability));
            UnexposedInputs = new HashSet<string>(unexposedInputs, StringComparer.Ordinal);
            if (singlePassNativeInputs)
            {
                // Unity exposes generated texture fields through HasProperty. The bindings
                // validate their texture scale/offset or exact dimensions/default separately.
                generatedTextureInputs = new HashSet<string>(Enumerable.Range(0, shader.GetPropertyCount())
                    .Where(index => shader.GetPropertyType(index) == UnityEngine.Rendering.ShaderPropertyType.Texture)
                    .SelectMany(index => new[] { shader.GetPropertyName(index) + "_ST", shader.GetPropertyName(index) + "_TexelSize" }), StringComparer.Ordinal);
            }
            keywords = features.Select(name =>
            {
                var keyword = shader.keywordSpace.FindKeyword(name);
                if (!keyword.isValid) throw new NotSupportedException("Exact native Shader lacks profile keyword " + name + ".");
                if (keywordOverridability != null && keyword.isOverridable != keywordOverridability[name])
                    throw new NotSupportedException("Exact native Shader keyword scope differs from original-player metadata: " + name + ".");
                return keyword;
            }).ToArray();
            States = keywords.ToDictionary(k => k.name, Effective, StringComparer.Ordinal);
        }
        private bool Effective(LocalKeyword keyword) => keyword.isOverridable && Shader.IsKeywordEnabled(keyword.name) || Source.IsKeywordEnabled(keyword);
        internal void Validate(Material source)
        {
            if (!Source || source != Source || Source.shader != shader) throw new NotSupportedException("Material camera-pass identity changed; unregister and re-establish exact report identity.");
            if (sourceInstancingCapability.HasValue && Source.enableInstancing != sourceInstancingCapability.Value)
                throw new NotSupportedException("Original Material instancing capability changed; re-register its exact static cohort.");
            RetainedTextureHdrOwner?.Validate(source);
            LegacyMaterialInstancingOwner?.Validate();
            LegacyMaterialInstancingColorCopy?.Validate();
            if (singlePassNativeInputs)
            {
                string exposed = null;
                foreach (var name in UnexposedInputs)
                    if (Source.HasProperty(name) && !generatedTextureInputs.Contains(name) && RetainedTextureHdrOwner?.Contains(name) != true)
                    {
                        exposed = name;
                        break;
                    }
                if (exposed != null) throw new NotSupportedException("A proved single-pass native input became an exposed Material property: " + exposed + "; re-establish exact source ownership.");
            }
            ValidateFeatureStates();
        }
        internal void ValidateFeatureStates()
        {
            foreach (var keyword in keywords)
                if (Effective(keyword) != States[keyword.name]) throw new NotSupportedException("Material camera-pass feature selector changed: " + keyword.name + "; re-register to resolve its exact layout.");
        }
        internal IReadOnlyDictionary<string, object> Diagnostics(bool selectorOnlyCamera, bool namedGlobalCameraInputs = false) => new Dictionary<string, object>
        {
            ["SourceMaterialId"] = Source ? Source.GetInstanceID() : 0,
            ["EffectiveFeatureStates"] = States,
            ["RetainedNativeTextureHdrInputs"] = RetainedTextureHdrOwner?.Diagnostics(),
            ["StoredUnexposedInputPolicy"] = namedGlobalCameraInputs
                ? "Exact typed named Texture2D/Float32 transform pair; all stored owners lack both inputs. Current native global/null identity and exact words are guarded through submission; no defaults or pixels are supplied."
                : selectorOnlyCamera
                ? "Selector-only camera family; exact stored/native owner and effective keyword states retained. No stored-absence proof or generic global input provider is granted."
                : nativeAuthoredGroups
                ? "Authored native group selectors only; no generic Material/global substitution or unexposed-input absence service is granted."
                : NativeSpriteFeatures
                ? "Sprite selector selection only; exact stored/native owner and current Sprite input providers remain independent. No generic native-global substitution is enabled."
                : original2021Features
                ? "Original-2021 selector selection only; exact native Material ownership/default texture proofs and strict input-provider policy remain independent. No generic native-global substitution is enabled."
                : "Exact report-member Materials were inspected; every eligible unexposed compiled input has no saved authored value. Current native globals preserve only current native state; original providers remain unfulfilled",
            ["SelectorPolicy"] = "Native LocalKeyword.isOverridable, current global state and original Material local state; relevant changes reject before upload/draw"
        };
    }
}
