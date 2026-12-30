using System;
using System.Collections.Generic;

namespace ShaderConversion.Unity
{
    /// <summary>Preferred separately proved current-forward camera input role.</summary>
    public enum CurrentForwardInputPreference
    {
        /// <summary>Preserve the existing complete forward counterpart preparation.</summary>
        Existing,
        /// <summary>Prefer a separately replayed unshadowed counterpart; retain the existing counterpart when it cannot be proved.</summary>
        PreferUnshadowed
    }

    /// <summary>Runtime lighting selection for a proved unshadowed current ForwardBase pass.</summary>
    public enum CurrentForwardLightingPolicy
    {
        /// <summary>Require the complete affecting visible light set to fit the existing directional-light adapter.</summary>
        RequireCompleteLightSet,
        /// <summary>Allow a degraded base pass with one selected directional light when extra directionals are present.</summary>
        AllowPrimaryDirectionalOnly
    }

    /// <summary>Current resolution of the exactly owned unexposed optional AudioLink input.</summary>
    public enum OptionalAudioTexturePolicy
    {
        /// <summary>Preserve existing native producer/absence behavior and rejection of malformed resources.</summary>
        NativeOnly,
        /// <summary>Prefer a valid native producer; otherwise use an owned zero Float32 texture that signals inactive AudioLink.</summary>
        InactiveAudioLinkFallback
    }

    /// <summary>Immutable choices for the existing separately proved camera-input preparations.</summary>
    public sealed class PreparedShaderInputPolicy
    {
        /// <summary>Existing default preparation, without optional URP image, mono companion or indirect-specular inputs.</summary>
        /// <remarks>The established controlled-first-use capture behavior is unchanged; this does not claim source pixels.</remarks>
        public static PreparedShaderInputPolicy Strict { get; } = new PreparedShaderInputPolicy(
            PreviewSceneColorSource.ControlledFirstUse, PreparedMonoCameraPolicy.Disabled, CurrentIndirectSpecularPolicy.Disabled);

        /// <summary>Explicit URP scene-image, mono-companion, environment and optional inactive-AudioLink choices.</summary>
        /// <remarks>Every choice still requires its exact typed proof and native owner. Other missing inputs do not receive generic defaults.</remarks>
        public static PreparedShaderInputPolicy UrpCompatible { get; } = new PreparedShaderInputPolicy(
            PreviewSceneColorSource.UrpOpaqueTexture, PreparedMonoCameraPolicy.DirectStatic, CurrentIndirectSpecularPolicy.UrpEnvironmentFallback,
            OptionalAudioTexturePolicy.InactiveAudioLinkFallback, CurrentForwardInputPreference.PreferUnshadowed,
            CurrentForwardLightingPolicy.AllowPrimaryDirectionalOnly, allowDecorativeOutlineOmission: true) { UseVisiblePointLights = true, AllowNamedParticleCapture = true, AllowIndependentCameraStates = true, AllowUnlitColorProjection = true };

        internal bool AllowUnlitColorProjection { get; private set; }
        internal bool AllowIndependentCameraStates { get; private set; }
        internal bool AllowNamedParticleCapture { get; private set; }

        // This approximation belongs to the URP preset and its clones. A custom
        // directional-only policy does not authorize replacing a per-draw bank.
        internal bool UseVisiblePointLights { get; private set; }

        /// <summary>Combines existing preparation choices without granting input, renderer or runtime admission.</summary>
        public PreparedShaderInputPolicy(PreviewSceneColorSource sceneColorSource, PreparedMonoCameraPolicy monoCameraPolicy,
            CurrentIndirectSpecularPolicy indirectSpecularPolicy)
            : this(sceneColorSource, monoCameraPolicy, indirectSpecularPolicy, OptionalAudioTexturePolicy.NativeOnly) { }

        /// <summary>Additionally selects an explicit degraded resolution for exactly certified optional AudioLink owners.</summary>
        public PreparedShaderInputPolicy(PreviewSceneColorSource sceneColorSource, PreparedMonoCameraPolicy monoCameraPolicy,
            CurrentIndirectSpecularPolicy indirectSpecularPolicy, OptionalAudioTexturePolicy optionalAudioTexturePolicy)
            : this(sceneColorSource, monoCameraPolicy, indirectSpecularPolicy, optionalAudioTexturePolicy, CurrentForwardInputPreference.Existing) { }

        /// <summary>Additionally selects a source-replayed current-forward input preference without changing existing constructors.</summary>
        public PreparedShaderInputPolicy(PreviewSceneColorSource sceneColorSource, PreparedMonoCameraPolicy monoCameraPolicy,
            CurrentIndirectSpecularPolicy indirectSpecularPolicy, OptionalAudioTexturePolicy optionalAudioTexturePolicy,
            CurrentForwardInputPreference currentForwardPreference)
            : this(sceneColorSource, monoCameraPolicy, indirectSpecularPolicy, optionalAudioTexturePolicy,
                currentForwardPreference, CurrentForwardLightingPolicy.RequireCompleteLightSet) { }

        /// <summary>Also selects the permitted lighting degradation for proved unshadowed current base passes.</summary>
        public PreparedShaderInputPolicy(PreviewSceneColorSource sceneColorSource, PreparedMonoCameraPolicy monoCameraPolicy,
            CurrentIndirectSpecularPolicy indirectSpecularPolicy, OptionalAudioTexturePolicy optionalAudioTexturePolicy,
            CurrentForwardInputPreference currentForwardPreference, CurrentForwardLightingPolicy currentForwardLighting)
            : this(sceneColorSource, monoCameraPolicy, indirectSpecularPolicy, optionalAudioTexturePolicy,
                currentForwardPreference, currentForwardLighting, allowDecorativeOutlineOmission: false) { }

        /// <summary>Also permits a separately proved body-pass fallback when its decorative outline cannot be scheduled.</summary>
        public PreparedShaderInputPolicy(PreviewSceneColorSource sceneColorSource, PreparedMonoCameraPolicy monoCameraPolicy,
            CurrentIndirectSpecularPolicy indirectSpecularPolicy, OptionalAudioTexturePolicy optionalAudioTexturePolicy,
            CurrentForwardInputPreference currentForwardPreference, CurrentForwardLightingPolicy currentForwardLighting,
            bool allowDecorativeOutlineOmission)
        {
            if (currentForwardPreference != CurrentForwardInputPreference.Existing && currentForwardPreference != CurrentForwardInputPreference.PreferUnshadowed)
                throw new ArgumentOutOfRangeException(nameof(currentForwardPreference));
            if (currentForwardLighting != CurrentForwardLightingPolicy.RequireCompleteLightSet
                && currentForwardLighting != CurrentForwardLightingPolicy.AllowPrimaryDirectionalOnly)
                throw new ArgumentOutOfRangeException(nameof(currentForwardLighting));
            if (indirectSpecularPolicy != CurrentIndirectSpecularPolicy.Disabled && indirectSpecularPolicy != CurrentIndirectSpecularPolicy.UrpEnvironmentFallback)
                throw new ArgumentOutOfRangeException(nameof(indirectSpecularPolicy));
            if (indirectSpecularPolicy != CurrentIndirectSpecularPolicy.Disabled && sceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture)
                throw new ArgumentException("Current indirect specular requires the explicit URP capture role.", nameof(indirectSpecularPolicy));
            if (monoCameraPolicy != PreparedMonoCameraPolicy.Disabled && monoCameraPolicy != PreparedMonoCameraPolicy.DirectStatic)
                throw new ArgumentOutOfRangeException(nameof(monoCameraPolicy));
            if (sceneColorSource != PreviewSceneColorSource.ControlledFirstUse && sceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture)
                throw new ArgumentOutOfRangeException(nameof(sceneColorSource));
            if (optionalAudioTexturePolicy != OptionalAudioTexturePolicy.NativeOnly
                && optionalAudioTexturePolicy != OptionalAudioTexturePolicy.InactiveAudioLinkFallback)
                throw new ArgumentOutOfRangeException(nameof(optionalAudioTexturePolicy));
            SceneColorSource = sceneColorSource; MonoCameraPolicy = monoCameraPolicy; IndirectSpecularPolicy = indirectSpecularPolicy;
            OptionalAudioTexture = optionalAudioTexturePolicy;
            CurrentForwardPreference = currentForwardPreference;
            CurrentForwardLighting = currentForwardLighting;
            AllowDecorativeOutlineOmission = allowDecorativeOutlineOmission;
        }
        /// <summary>Camera-color timing policy; URP opaque color intentionally excludes transparent and earlier controlled effects.</summary>
        public PreviewSceneColorSource SceneColorSource { get; }
        /// <summary>Optional cold mono companion preparation; actual camera admission remains separate.</summary>
        public PreparedMonoCameraPolicy MonoCameraPolicy { get; }
        /// <summary>Cold source-role preference; actual renderer, camera and lighting eligibility is checked independently.</summary>
        public CurrentForwardInputPreference CurrentForwardPreference { get; }
        /// <summary>Lighting policy for exact unshadowed current base-pass owners.</summary>
        public CurrentForwardLightingPolicy CurrentForwardLighting { get; }
        /// <summary>Optional separately certified URP environment fallback, with original raw frame requirements retained.</summary>
        public CurrentIndirectSpecularPolicy IndirectSpecularPolicy { get; }
        /// <summary>Optional AudioLink resolution; it requires a separate owner-bound controlled contract opt-in.</summary>
        public OptionalAudioTexturePolicy OptionalAudioTexture { get; }
        /// <summary>Allow only an authenticated ordinary body pass without its distinct decorative outline.</summary>
        public bool AllowDecorativeOutlineOmission { get; }
        /// <summary>True when this consumer uses the target alpha channel for bloom rather than scene opacity.</summary>
        public bool BloomInCameraTargetAlpha { get; private set; }
        /// <summary>Whether standalone preparation may project exact independent unshadowed particle color passes.</summary>
        public bool StockParticleColorProjections { get; private set; }

        /// <summary>Opts into one-time native particle publication. The standalone consumer must retire the material set before unloading.</summary>
        public PreparedShaderInputPolicy WithStockParticleColorProjections()
        {
            if (StockParticleColorProjections) return this;
            var policy = (PreparedShaderInputPolicy)MemberwiseClone();
            policy.StockParticleColorProjections = true;
            return policy;
        }

        /// <summary>Allows a proved packed scene-color or coverage-only pass to respect the consumer's bloom alpha convention.</summary>
        /// <remarks>Use only for hosts whose URP camera color alpha is reserved for bloom. Authored alpha remains the default.</remarks>
        public PreparedShaderInputPolicy WithBloomInCameraTargetAlpha()
        {
            if (SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture)
                throw new InvalidOperationException("Preserving bloom alpha requires the host's explicit URP scene-color adaptation.");
            if (BloomInCameraTargetAlpha) return this;
            var policy = (PreparedShaderInputPolicy)MemberwiseClone();
            policy.BloomInCameraTargetAlpha = true;
            return policy;
        }
    }

    /// <summary>The independent role attempted by a completed cold preparation stage.</summary>
    public enum PreparedInputRole
    {
        /// <summary>A camera candidate held before a typed role was produced.</summary>
        Camera,
        /// <summary>A private current-engine forward role.</summary>
        CurrentUrpForward,
        /// <summary>A separately proved retained camera-only role.</summary>
        RetainedCamera,
        /// <summary>A complete native-authored camera family.</summary>
        NativeAuthoredCamera,
        /// <summary>A separately prepared camera-capture role.</summary>
        Capture,
        /// <summary>An optional mono camera companion, independent of head-role success.</summary>
        MonoCamera,
        /// <summary>A private ordinary camera-color projection.</summary>
        OrdinaryCamera,
        /// <summary>A private retained-stock camera-color projection.</summary>
        RetainedStockCamera,
        /// <summary>The retained current-forward head-color projection.</summary>
        RetainedCurrentHead,
        /// <summary>The retained current-forward mono-color projection.</summary>
        RetainedCurrentMono,
        /// <summary>A private optional AudioLink texture property; no producer or inactive texture is supplied.</summary>
        OptionalAudioProperty,
        /// <summary>An exact serialized particle body/trail Material source with its ordinary stock-color projection.</summary>
        ParticleTrailCamera
    }

    /// <summary>Cold preparation outcome, never a native runtime or pixel result.</summary>
    public enum PreparedInputOutcome
    {
        /// <summary>A typed role was prepared without a listed current-engine adaptation.</summary>
        Prepared,
        /// <summary>A typed role was prepared with the listed explicit adaptations.</summary>
        PreparedWithAdaptation,
        /// <summary>This role has no prepared artifact; its reason and original obligations remain available.</summary>
        Held
    }

    /// <summary>Actual typed adaptations present in one prepared role, rather than requested policy alone.</summary>
    [Flags]
    public enum PreparedInputAdaptation
    {
        /// <summary>No listed adaptation was produced.</summary>
        None = 0,
        /// <summary>Separately proved current-URP forward inputs and engine expressions.</summary>
        CurrentUrpForward = 1,
        /// <summary>URP opaque image replaces original capture timing.</summary>
        UrpOpaqueSceneColor = 2,
        /// <summary>A qualified draw requires the current camera's sampled URP depth texture.</summary>
        UrpCameraDepth = 4,
        /// <summary>Separately certified current-scene SH inputs for a capture role.</summary>
        CurrentProbeLighting = 8,
        /// <summary>Separately certified current-URP indirect-specular fallback RGB.</summary>
        UrpEnvironmentIndirectSpecular = 16,
        /// <summary>An exact private camera-bank alias companion for a mono view.</summary>
        MonoCameraAlias = 32,
        /// <summary>The private pass keeps target bloom alpha and writes only its original RGB result.</summary>
        PreserveTargetBloomAlpha = 64,
        /// <summary>The private opaque pass writes zero bloom alpha on surviving pixels without changing RGB or discard.</summary>
        ClearCoveredTargetBloomAlpha = 128
    }

    /// <summary>One actual typed owner result or exact owner-scoped hold from a completed cold preparation stage.</summary>
    /// <remarks>This ledger does not admit a root, fulfill original requirements, validate native defaults or current-frame resources,
    /// or replace the produced artifact's own proof. Native owners retain their separate receipts and runtime validation.</remarks>
    public sealed class PreparedInputResolution
    {
        internal PreparedInputResolution(ShaderConversionReport report, long? material, PreparedInputRole role,
            PreparedInputAdaptation adaptations = PreparedInputAdaptation.None, long? privateShader = null,
            string privateShaderSha256 = null, int? sourcePass = null, string holdReason = null, PreparedMaterialSourceOwner materialOwner = null)
        {
            Report = report; MaterialPathId = material; Role = role; Adaptations = adaptations;
            MaterialMemberId = material.HasValue ? materialOwner?.Material.MemberId ?? report.SerializedFile : null;
            MaterialSerializedFile = material.HasValue ? materialOwner?.Material.MemberName ?? report.SerializedFile : null;
            PrivateShaderPathId = privateShader; PrivateShaderSha256 = privateShaderSha256; SourcePassIndex = sourcePass; HoldReason = holdReason;
            Outcome = holdReason != null ? PreparedInputOutcome.Held : adaptations == PreparedInputAdaptation.None
                ? PreparedInputOutcome.Prepared : PreparedInputOutcome.PreparedWithAdaptation;
        }
        /// <summary>The exact complete report instance retained in OriginalConversion.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Exact original serialized member; names are diagnostic only.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Exact local stored Material identity, or null for a report with no local owner.</summary>
        public long? MaterialPathId { get; }
        /// <summary>Exact Material member binding key, independently qualified from the Shader member; null for an ownerless report.</summary>
        public string MaterialMemberId { get; }
        /// <summary>Original output member containing the Material; diagnostic names do not replace the binding key.</summary>
        public string MaterialSerializedFile { get; }
        /// <summary>The independently prepared or held camera role.</summary>
        public PreparedInputRole Role { get; }
        /// <summary>Cold artifact outcome; no Ready or GPU-execution claim is made.</summary>
        public PreparedInputOutcome Outcome { get; }
        /// <summary>Adaptations backed by the produced typed artifact, not by eligibility or requested policy.</summary>
        public PreparedInputAdaptation Adaptations { get; }
        /// <summary>Exact appended execution Shader identity when this role has one; native original families may have none.</summary>
        public long? PrivateShaderPathId { get; }
        /// <summary>Exact private Shader payload hash when this role has a private execution Shader.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Exact source pass when exposed by the typed role, otherwise null.</summary>
        public int? SourcePassIndex { get; }
        /// <summary>Existing actionable preparation rejection for this owner/role, otherwise null.</summary>
        public string HoldReason { get; }
        /// <summary>Unchanged original obligations; this ledger does not fulfill or filter them.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> OriginalRequirements => Report.RuntimeRequirements;
        /// <summary>Unchanged original buffer plans; adaptation is not raw original-bank fulfillment.</summary>
        public IReadOnlyList<RuntimeBufferPlan> OriginalBufferPlans => Report.RuntimeBufferPlans;
    }
}
