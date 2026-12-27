using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShaderConversion.Unity
{
    /// <summary>Explicit appearance approximation; original Shader requirements remain unfulfilled.</summary>
    public enum UrpMaterialFallbackPolicy
    {
        /// <summary>Preserve existing admission without a replacement recipe.</summary>
        Disabled,
        /// <summary>Use the certified base texture/tint, or explicit neutral white for an absent or Vector tint; discard original shading effects. A qualified two-face alpha surface keeps its front-facing color role.</summary>
        BaseColorWithNeutralWhite,
        /// <summary>Use the same base-color approximation without contributing to a camera target's alpha-encoded bloom.
        /// Preserve the source channel mask and destination alpha factor so existing coverage still attenuates underlying bloom.</summary>
        BaseColorWithoutBloom
    }

    /// <summary>Specified native URP surface behavior.</summary>
    public enum UrpMaterialFallbackSurface
    {
        /// <summary>One/Zero color blending with the exact qualified depth-write state.</summary>
        Opaque,
        /// <summary>SrcAlpha/OneMinusSrcAlpha color blending with the exact qualified depth-write state.</summary>
        StraightAlpha,
        /// <summary>One/One additive base color with the exact qualified depth-write state.</summary>
        Additive,
        /// <summary>SrcAlpha/One additive base color with the exact qualified depth-write state.</summary>
        AlphaAdditive,
        /// <summary>Premultiplied base-color output with One/OneMinusSrcAlpha blending.</summary>
        PremultipliedAlpha,
        /// <summary>One/OneMinusSrcColor screen blending without depth writes.</summary>
        Screen
    }

    /// <summary>The deliberate texture choice for the replacement, never a provider for the original Shader.</summary>
    public enum UrpMaterialFallbackTexture
    {
        /// <summary>Borrow the exact local source Material texture.</summary>
        SourceTexture2D,
        /// <summary>Explicitly use neutral white for absent/null source base texture.</summary>
        NeutralWhite
    }

    /// <summary>A closed literal state key for a private stock URP Shader derivative.</summary>
    public sealed class UrpMaterialFallbackState : IEquatable<UrpMaterialFallbackState>
    {
        internal UrpMaterialFallbackState(UrpMaterialFallbackSurface surface, int alphaSource, int cull, int mask,
            int depthWrite = -1, int alphaDestination = -1, int depthTest = (int)UnityEngine.Rendering.CompareFunction.LessEqual,
            bool unlitBaseColor = false, int stencilTest = (int)UnityEngine.Rendering.CompareFunction.Always, bool alphaTest = false,
            bool particleColor = false)
        {
            Surface = surface; AlphaSourceBlend = alphaSource; Cull = cull; ColorMask = mask;
            DepthWrite = depthWrite < 0 ? (surface == UrpMaterialFallbackSurface.Opaque ? 1 : 0) : depthWrite;
            AlphaDestinationBlend = alphaDestination < 0 ? DefaultAlphaDestination : alphaDestination;
            DepthTest = depthTest; StencilTest = stencilTest;
            this.unlitBaseColor = unlitBaseColor; AlphaTest = alphaTest; ParticleColor = particleColor;
        }
        private readonly bool unlitBaseColor;
        internal bool AlphaTest { get; }
        internal bool ParticleColor { get; }
        private int DefaultAlphaDestination => Surface == UrpMaterialFallbackSurface.Opaque ? 0
            : Surface == UrpMaterialFallbackSurface.StraightAlpha || Surface == UrpMaterialFallbackSurface.PremultipliedAlpha ? 10
            : Surface == UrpMaterialFallbackSurface.Screen ? 6 : 1;
        /// <summary>Explicit RGB blend family; the optional alpha test approximates coverage separately.</summary>
        public UrpMaterialFallbackSurface Surface { get; }
        /// <summary>Literal Unity blend factor for alpha: Zero (0), One (1) or SrcAlpha (5).</summary>
        public int AlphaSourceBlend { get; }
        /// <summary>Literal alpha destination factor retained independently from the RGB equation.</summary>
        public int AlphaDestinationBlend { get; }
        /// <summary>Literal main-color depth write: Off (0) or On (1).</summary>
        public int DepthWrite { get; }
        /// <summary>Literal Unity depth comparison from the authored color pass.</summary>
        public int DepthTest { get; }
        internal int StencilTest { get; }
        // A no-depth surface must not acquire the opaque stock program's auxiliary depth/shadow passes.
        internal bool UsesOpaqueProgram => !unlitBaseColor && Surface == UrpMaterialFallbackSurface.Opaque && DepthWrite == 1;
        /// <summary>Literal RGB source factor for the chosen base-color program.</summary>
        public int SourceBlend => Surface == UrpMaterialFallbackSurface.StraightAlpha || Surface == UrpMaterialFallbackSurface.AlphaAdditive ? 5 : 1;
        /// <summary>Literal RGB destination factor for the chosen surface.</summary>
        public int DestinationBlend => Surface == UrpMaterialFallbackSurface.Opaque ? 0
            : Surface == UrpMaterialFallbackSurface.StraightAlpha || Surface == UrpMaterialFallbackSurface.PremultipliedAlpha ? 10
            : Surface == UrpMaterialFallbackSurface.Screen ? 6 : 1;
        /// <summary>Literal Unity culling: Off (0), Front (1) or Back (2).</summary>
        public int Cull { get; }
        /// <summary>Literal ShaderLab channel mask: RGB (14) or RGBA (15).</summary>
        public int ColorMask { get; }
        /// <summary>Deterministic metadata key; no Shader or asset name participates.</summary>
        public string Key => ((int)Surface).ToString(CultureInfo.InvariantCulture) + "/" + AlphaSourceBlend.ToString(CultureInfo.InvariantCulture)
            + "/" + Cull.ToString(CultureInfo.InvariantCulture) + "/" + ColorMask.ToString(CultureInfo.InvariantCulture)
            + (DepthWrite == (Surface == UrpMaterialFallbackSurface.Opaque ? 1 : 0) && AlphaDestinationBlend == DefaultAlphaDestination ? ""
                : "/" + DepthWrite.ToString(CultureInfo.InvariantCulture) + "/" + AlphaDestinationBlend.ToString(CultureInfo.InvariantCulture))
            + (DepthTest == (int)UnityEngine.Rendering.CompareFunction.LessEqual ? "" : "/ztest=" + DepthTest.ToString(CultureInfo.InvariantCulture))
            + (StencilTest == (int)UnityEngine.Rendering.CompareFunction.Always ? "" : "/stencil=" + StencilTest.ToString(CultureInfo.InvariantCulture))
            + (unlitBaseColor ? "/unlit" : "") + (AlphaTest ? "/cutout" : ParticleColor ? "/particle-color" : "");
        /// <summary>Compares the complete closed state key.</summary>
        public bool Equals(UrpMaterialFallbackState other) => other != null && Key == other.Key;
        /// <summary>Compares another closed state receipt.</summary>
        public override bool Equals(object other) => Equals(other as UrpMaterialFallbackState);
        /// <summary>Hashes the complete state key.</summary>
        public override int GetHashCode() => Key.GetHashCode();
    }

    /// <summary>Original serialized Shader pass kind; no original pass is executed by the approximation.</summary>
    public enum UrpMaterialFallbackPassKind
    {
        /// <summary>A locally stored program pass.</summary>
        Program,
        /// <summary>An authored UsePass reference.</summary>
        UsePass,
        /// <summary>An authored framebuffer capture.</summary>
        GrabPass
    }

    /// <summary>One exact authored pass position and role used by a surface decision.</summary>
    public sealed class UrpMaterialFallbackPassReference
    {
        internal UrpMaterialFallbackPassReference(int subshader, int pass, int kind, string mode, bool? disabled)
        { SubShaderIndex = subshader; PassIndex = pass; Kind = (UrpMaterialFallbackPassKind)kind; LightMode = mode; DisabledByMaterial = disabled; }
        /// <summary>Original zero-based subshader index.</summary>
        public int SubShaderIndex { get; }
        /// <summary>Original zero-based pass index.</summary>
        public int PassIndex { get; }
        /// <summary>Original program, UsePass or GrabPass kind.</summary>
        public UrpMaterialFallbackPassKind Kind { get; }
        /// <summary>Original declared LightMode, empty when untagged.</summary>
        public string LightMode { get; }
        /// <summary>Whether the source Material disables this declared LightMode; null means its disabled-selector identity is unresolved.</summary>
        public bool? DisabledByMaterial { get; }
    }

    /// <summary>Explicit local surface selection and authored behavior intentionally discarded.</summary>
    public sealed class UrpMaterialFallbackPassSelection
    {
        internal UrpMaterialFallbackPassSelection(List<UrpMaterialFallbackPassReference> primary,
            List<UrpMaterialFallbackPassReference> dropped, string fallback, List<string> dependencies)
        { PrimaryPasses = primary.AsReadOnly(); DroppedPasses = dropped.AsReadOnly(); DroppedFallbackName = fallback; DroppedShaderDependencies = dependencies.AsReadOnly(); }
        /// <summary>One chosen primary per original subshader, all with the same qualified complete surface state.</summary>
        public IReadOnlyList<UrpMaterialFallbackPassReference> PrimaryPasses { get; }
        /// <summary>Every other original pass, including a qualified complementary back-facing color role, capture, extra lighting, shadow, depth and metadata behavior.</summary>
        public IReadOnlyList<UrpMaterialFallbackPassReference> DroppedPasses { get; }
        /// <summary>Original fallback declaration not followed by the new stock Material; empty means none.</summary>
        public string DroppedFallbackName { get; }
        /// <summary>Original dependency declarations not executed by this explicit approximation.</summary>
        public IReadOnlyList<string> DroppedShaderDependencies { get; }
    }

    /// <summary>Authored color origin or the explicit neutral-tint choice in a cold recipe.</summary>
    public enum UrpMaterialFallbackAuthoredColorSource
    {
        /// <summary>The policy supplies white because the original Shader declares no _Color.</summary>
        NeutralWhite,
        /// <summary>The original Material stores _Color explicitly.</summary>
        MaterialProperty,
        /// <summary>The original Shader supplies the declared _Color default.</summary>
        ShaderDefault,
        /// <summary>The original _Color is a Vector; use white without interpreting its components as RGBA.</summary>
        NeutralWhiteForVector
    }

    internal enum MappedAlphaRule { Unrestricted, OpaqueDither, DepthFade }

    /// <summary>An unchanged original Material and its explicit new base-color behavior.</summary>
    public sealed class PreparedUrpMaterialFallbackMaterial
    {
        internal PreparedUrpMaterialFallbackMaterial(string member, long id, ShaderConversionReport report, string materialHash,
            string shaderHash, UrpMaterialFallbackState state, bool colorDeclared, bool textureDeclared, long texture,
            float[] color, float[] transform, bool recolorable, int customQueue, bool instancing,
            UrpMaterialFallbackAuthoredColorSource colorSource, UrpMaterialFallbackPassSelection passSelection,
            string[] sourceInputs, string[] sharedTextureInputs, PreparedMaterialSourceOwner sourceOwner = null, string cutoffProperty = null,
            string neutralTint = null, MappedAlphaRule alphaRule = MappedAlphaRule.Unrestricted)
        {
            SerializedFile = member; MaterialPathId = id; Report = report; MaterialPayloadSha256 = materialHash;
            ShaderPayloadSha256 = shaderHash; State = state; SourceColorDeclared = colorDeclared; SourceTextureDeclared = textureDeclared;
            TexturePathId = texture; Color = Array.AsReadOnly((float[])color.Clone()); TextureTransform = Array.AsReadOnly((float[])transform.Clone());
            Recolorable = recolorable; SerializedCustomRenderQueue = customQueue; EnableInstancing = instancing;
            AuthoredColorSource = colorSource; PassSelection = passSelection; SourceInputs = sourceInputs; SharedTextureInputs = sharedTextureInputs; SourceOwner = sourceOwner;
            CutoffProperty = cutoffProperty;
            NeutralTint = neutralTint;
            AlphaRule = alphaRule;
        }
        internal MappedAlphaRule AlphaRule { get; }
        internal bool AllowsAlpha(float alpha) => AlphaRule == MappedAlphaRule.Unrestricted
            || (AlphaRule == MappedAlphaRule.OpaqueDither ? alpha == 1 : alpha < 1);
        internal PreparedMaterialSourceOwner SourceOwner { get; }
        internal IReadOnlyList<string> SourceInputs { get; }
        internal string[] SharedTextureInputs { get; }
        internal string CutoffProperty { get; }
        internal string NeutralTint { get; }
        internal string MaterialMemberId => SourceOwner?.Material.MemberId ?? SerializedFile;
        internal string ShaderMemberId => SourceOwner?.Shader.MemberId ?? Report.SerializedFile;
        /// <summary>Exact serialized member containing the source object.</summary>
        public string SerializedFile { get; }
        /// <summary>Unchanged original class21 Material PathID.</summary>
        public long MaterialPathId { get; }
        /// <summary>Exact original report instance retained by the complete original conversion.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>SHA of the exact original Material payload.</summary>
        public string MaterialPayloadSha256 { get; }
        /// <summary>SHA of the exact original Shader payload used by this recipe.</summary>
        public string ShaderPayloadSha256 { get; }
        /// <summary>Complete literal replacement-state key.</summary>
        public UrpMaterialFallbackState State { get; }
        /// <summary>Authoritative surface positions and explicitly discarded authored behavior; original reports remain unchanged.</summary>
        public UrpMaterialFallbackPassSelection PassSelection { get; }
        /// <summary>Whether the original declares _Color; its native property kind remains explicit even when the mapping uses white.</summary>
        public bool SourceColorDeclared { get; }
        /// <summary>Exact source declaration kind, or null when _Color is absent. A Vector is preserved but does not supply the replacement tint.</summary>
        public UnityEngine.Rendering.ShaderPropertyType? SourceColorPropertyType => !SourceColorDeclared
            ? (UnityEngine.Rendering.ShaderPropertyType?)null
            : AuthoredColorSource == UrpMaterialFallbackAuthoredColorSource.NeutralWhiteForVector
                ? UnityEngine.Rendering.ShaderPropertyType.Vector : UnityEngine.Rendering.ShaderPropertyType.Color;
        /// <summary>Whether the original declares a typed _MainTex.</summary>
        public bool SourceTextureDeclared { get; }
        /// <summary>Exact local Texture2D PathID, or zero for the explicit neutral-white approximation.</summary>
        public long TexturePathId { get; }
        /// <summary>Borrowed source texture or explicit neutral-white replacement.</summary>
        public UrpMaterialFallbackTexture Texture => TexturePathId == 0 ? UrpMaterialFallbackTexture.NeutralWhite : UrpMaterialFallbackTexture.SourceTexture2D;
        /// <summary>Unchanged authored Color words, or explicit policy white for an absent/Vector tint; native initialization is recorded separately.</summary>
        public IReadOnlyList<float> Color { get; }
        /// <summary>Whether Color came from a stored Color value, a Color default, or an explicit neutral-tint policy.</summary>
        public UrpMaterialFallbackAuthoredColorSource AuthoredColorSource { get; }
        /// <summary>Texture scale XY and offset ZW; identity when no source texture is used.</summary>
        public IReadOnlyList<float> TextureTransform { get; }
        /// <summary>Original Core colorability precedence, captured before replacement properties are lost.</summary>
        public bool Recolorable { get; }
        /// <summary>Exact serialized override, including -1. Native binding reads the real source.renderQueue when inheriting.</summary>
        public int SerializedCustomRenderQueue { get; }
        /// <summary>Exact original Material instancing selector.</summary>
        public bool EnableInstancing { get; }
    }

    /// <summary>One unprepared original Material. It supplies no default or missing capability.</summary>
    public sealed class UrpMaterialFallbackFailure
    {
        internal UrpMaterialFallbackFailure(string member, long id, string reason) { SerializedFile = member; MaterialPathId = id; Reason = reason; }
        /// <summary>Exact serialized member containing the source object.</summary>
        public string SerializedFile { get; }
        /// <summary>Unchanged original class21 Material PathID.</summary>
        public long MaterialPathId { get; }
        /// <summary>Actionable unsupported semantic; no replacement is supplied.</summary>
        public string Reason { get; }
    }

    /// <summary>Exact stock/derived Shader identity inside the separate companion archive.</summary>
    public sealed class PreparedUrpMaterialFallbackShader
    {
        internal PreparedUrpMaterialFallbackShader(UrpMaterialFallbackState state, string member, long source, long derived, string hash, string stockMember = null, FallbackShaderBindingInventory bindings = null)
        { State = state; SerializedFile = member; StockSerializedFile = stockMember ?? member; StockShaderPathId = source; ShaderPathId = derived; SerializedPayloadSha256 = hash; Bindings = bindings; }
        /// <summary>Complete literal replacement-state key.</summary>
        public UrpMaterialFallbackState State { get; }
        /// <summary>Exact serialized member containing the source object.</summary>
        public string SerializedFile { get; }
        /// <summary>Preserved stock Shader from which the companion is derived.</summary>
        public long StockShaderPathId { get; }
        /// <summary>Original stock member before the explicit private companion member-identity mapping.</summary>
        public string StockSerializedFile { get; }
        /// <summary>Separate private Shader PathID in the companion archive.</summary>
        public long ShaderPathId { get; }
        /// <summary>SHA of the exact private Shader payload.</summary>
        public string SerializedPayloadSha256 { get; }
        internal FallbackShaderBindingInventory Bindings { get; }
    }
}
