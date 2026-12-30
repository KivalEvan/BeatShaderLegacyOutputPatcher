using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly Dictionary<Shader, LoadedRetainedStockCameraShader> retainedStockCameraShaders
            = new Dictionary<Shader, LoadedRetainedStockCameraShader>();

        /// <summary>Resolves the exact source/private stock-color association; supplies no stock dispatch or camera authority.</summary>
        public bool TryGetRetainedStockCameraShader(Shader source, out LoadedRetainedStockCameraShader receipt)
        {
            CheckOwnerThread(); receipt = null;
            if (!source || !ShaderReports.TryGetValue(source, out var report)
                || !Prepared.RetainedStockCameraShaders.TryGetValue(report, out var artifact)) return false;
            if (!retainedStockCameraShaders.TryGetValue(source, out receipt))
            {
                receipt = new LoadedRetainedStockCameraShader(this, artifact, source,
                    Get(ShaderMemberId(report), artifact.PrivateShaderPathId) as Shader);
                retainedStockCameraShaders.Add(source, receipt);
            }
            receipt.Validate(); return true;
        }

        internal void ValidateRetainedStockCameraShader(LoadedRetainedStockCameraShader receipt)
        {
            CheckOwnerThread();
            var artifact = receipt.PreparedShader; var report = artifact.Report;
            if (!Prepared.RetainedStockCameraShaders.TryGetValue(report, out var expected) || !ReferenceEquals(expected, artifact)
                || !ShaderReports.TryGetValue(receipt.OriginalShader, out var actual) || !ReferenceEquals(actual, report)
                || Get(ShaderMemberId(report), report.ShaderPathId) != receipt.OriginalShader
                || Get(ShaderMemberId(report), artifact.PrivateShaderPathId) != receipt.PrivateShader)
                throw new NotSupportedException("Retained stock projection lost its exact loaded source/private/report getter association.");
        }
    }

    /// <summary>Borrowed native identities for a privately tagged stock-color projection.</summary>
    /// <remarks>Keep its complete loaded bundle alive through all registrations and deferred cleanup. These checks are
    /// admission metadata only; they prove no native MONO/SPI variant, helper ownership, live inputs or submission.
    /// Private projections belong exclusively to the retained stock host. They must not be found, copied or assigned
    /// to consumer renderers outside that host; original Materials and prefabs remain the consumer copy boundary.</remarks>
    public sealed class LoadedRetainedStockCameraShader
    {
        private readonly LoadedCurrentUrpForwardBundle owner;
        internal LoadedRetainedStockCameraShader(LoadedCurrentUrpForwardBundle owner, PreparedRetainedStockCameraShader prepared,
            Shader original, Shader projection)
        {
            this.owner = owner; PreparedShader = prepared; OriginalShader = original; PrivateShader = projection;
            Validate();
            if (prepared.OptionalAudio != null)
                PreviewMonoShaderContract.ValidateNamedGlobalTextureDeclaration(original, projection, prepared.OptionalAudio.TextureNames);
        }
        /// <summary>Preparation receipt for this retained stock color role.</summary>
        public PreparedRetainedStockCameraShader PreparedShader { get; }
        /// <summary>Exact original conversion report associated with the two loaded Shader owners.</summary>
        public ShaderConversionReport Report => PreparedShader.Report;
        /// <summary>Borrowed original Shader from the exact prepared archive.</summary>
        public Shader OriginalShader { get; }
        internal Shader PrivateShader { get; }
        /// <summary>SHA-256 of the loaded standalone archive or the consumer archive of a loaded graph.</summary>
        public string NativeLoadSha256 => owner.NativeLoadSha256;
        /// <summary>Private renderer-list tag for this retained color pass or named-capture continuation.</summary>
        public string LightMode => PreparedShader.CaptureRole != null ? PreviewNativeStockTagHandoff.CameraPassTag(0)
            : PreparedRetainedStockCameraShader.ColorPassTag;
        private OriginalAuthoredSubshaderSelectionData AuthoredPrimary
            => PreparedShader.RetainedRole?.AuthoredSelection ?? PreparedShader.NativeRole?.AuthoredPrimary
                ?? PreparedShader.StaticMonoTrailRole?.Proof.AuthoredSelection ?? PreparedShader.StructuralPrimary;
        internal int SourceColorPassScopeCount => PreparedShader.NativeScene
            ? PreparedShader.SceneSourcePass + 1 : PreparedShader.NativeRole?.MaterialCamera?.Proof.SourceRoleSha256.Count
            ?? (PreparedShader.RetainedRole != null || PreparedShader.StaticMonoTrailRole != null || PreparedShader.TextureOnlyReflection != null ? 2 : 1);
        internal int SourceColorPass => PreparedShader.SceneSourcePass;

        /// <summary>Rechecks the exact loaded owner association and native pass metadata on the owning Unity thread.</summary>
        public void Validate()
        {
            owner.ValidateRetainedStockCameraShader(this);
            if (PreparedShader.CaptureRole != null)
            {
                var mode = new ShaderTagId("LightMode"); var selected = new ShaderTagId(LightMode);
                if (!OriginalShader || !PrivateShader || OriginalShader == PrivateShader
                    || !PrivateShader.isSupported || PrivateShader.name != PreparedShader.PrivateShaderName
                    || PrivateShader.subshaderCount < 1 || PrivateShader.GetPassCountInSubshader(0) != 1 || PrivateShader.passCount != 1
                    || PrivateShader.FindPassTagValue(0, 0, mode) != selected || PrivateShader.FindPassTagValue(0, mode) != selected)
                    throw new NotSupportedException("Retained stock lost its exact original and prepared named-capture Shader getters or private sole pass.");
                return;
            }
            if (!OriginalShader || !PrivateShader || OriginalShader == PrivateShader || OriginalShader.subshaderCount < 1)
                throw new NotSupportedException("Retained stock lost the native source or private Shader.");
            int sourcePasses = SourceColorPassScopeCount;
            if (sourcePasses < 1 || !OriginalShader.isSupported || !PrivateShader.isSupported
                || PrivateShader.name != PreparedShader.PrivateShaderName || PrivateShader.subshaderCount != 1
                || PrivateShader.GetPassCountInSubshader(0) != 1 || PrivateShader.passCount != 1
                || OriginalShader.GetPassCountInSubshader(0) != sourcePasses
                || OriginalShader.passCount != sourcePasses)
                throw new NotSupportedException("Retained stock lost its exact supported original/private native color topology.");
            var modeTag = new ShaderTagId(PreparedShader.SourceLightModeTagName);
            string sourceMode = OriginalShader.FindPassTagValue(0, SourceColorPass, modeTag).name;
            if (!string.Equals(sourceMode ?? "", PreparedShader.SourceLightMode, StringComparison.OrdinalIgnoreCase)
                || PreparedShader.NativeScene && sourcePasses == 2 && !string.IsNullOrEmpty(OriginalShader.FindPassTagValue(0, 0, modeTag).name)
                || PrivateShader.FindPassTagValue(0, 0, new ShaderTagId("LightMode")) != new ShaderTagId(LightMode))
                throw new NotSupportedException("Retained stock lost the original role or exact private color tag.");
            if (PreparedShader.TextureOnlyReflection != null
                && !string.IsNullOrEmpty(OriginalShader.FindPassTagValue(0, 1, modeTag).name))
                throw new NotSupportedException("The source discarded pass lost its exact untagged topology.");
            var structural = PreparedShader.NativeRole?.MaterialCamera?.Proof;
            if (structural != null)
                for (int i = 0; i < sourcePasses; i++)
                    if (OriginalShader.FindPassTagValue(0, i, new ShaderTagId(structural.SourceLightModeTagNames[i])).name
                        != structural.SourceLightModes[i])
                        throw new NotSupportedException("Retained structural color lost an original pass role.");
            var authored = AuthoredPrimary;
            if (authored != null)
            {
                var primary = new ShaderTagId(authored.TagName);
                if (OriginalShader.subshaderCount < authored.AuthoredSubshaderCount
                    || OriginalShader.FindSubshaderTagValue(0, primary).name != authored.TagValue
                    || PrivateShader.FindSubshaderTagValue(0, primary).name != authored.TagValue
                    || (PreparedShader.RetainedRole != null || PreparedShader.StaticMonoTrailRole != null)
                        && !string.Equals(OriginalShader.FindPassTagValue(0, 1, modeTag).name, "ShadowCaster", StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException("Retained stock lost its authenticated original primary/caster witness.");
                OwnedShaderSelection.ValidateFallbacks(OriginalShader, primary, modeTag, PreparedShader.StructuralPrimary != null
                    ? OwnedShaderSelection.FallbackScope.RetainedForward : OwnedShaderSelection.FallbackScope.PrimaryTagOnly);
            }
            else if (Report.NativeUrpCamera != null)
            {
                if (PreparedShader.ServiceFreeRole == null || !PreparedNativeUrpCameraSlots.MatchesShader(OriginalShader))
                    throw new NotSupportedException("Native URP camera companion lost its proved active subshader.");
            }
            else if (OriginalShader.subshaderCount != 1)
                throw new NotSupportedException("A stock companion has another native source subshader.");
            PreparedShader.ServiceFreeRole?.ValidateReport(Report);
            var originalKeywords = OriginalShader.keywordSpace.keywords.OrderBy(keyword => keyword.name, StringComparer.Ordinal).ToArray();
            var privateKeywords = PrivateShader.keywordSpace.keywords.OrderBy(keyword => keyword.name, StringComparer.Ordinal).ToArray();
            if (privateKeywords.Any(keyword => !OriginalShader.keywordSpace.FindKeyword(keyword.name).isValid
                    || keyword.isOverridable != OriginalShader.keywordSpace.FindKeyword(keyword.name).isOverridable)
                || originalKeywords.Any(keyword => !PrivateShader.keywordSpace.FindKeyword(keyword.name).isValid
                    && !IsProjectedOutKeyword(keyword.name))
                || OriginalShader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid !=
                    (PreparedShader.RequiresCompatibilityKeyword || PreparedShader.NativeScene && Report.RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword"))
                || PrivateShader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid != PreparedShader.RequiresCompatibilityKeyword)
                throw new NotSupportedException("Retained stock changed the native selector/override declaration domain.");
        }

        internal bool IsOwnedCameraKeyword(string name) => PreparedShader.RequiresCompatibilityKeyword && name == SupportContract.Keyword
            || PreparedShader.RequiresStereoSelector && name == NativeAuthoredSoleCameraProof.StereoKeyword
            || PreparedShader.StereoSelection != null && (RetainedStockStereoSelection.IsCameraKeyword(name)
                || PreparedShader.StereoSelection.FixedDirectional && name == "DIRECTIONAL");

        internal bool IsProjectedOutKeyword(string name)
            => (PreparedShader.CasterOnlyKeywords.Contains(name, StringComparer.Ordinal)
                || PreparedShader.NativeScene && name == SupportContract.Keyword
                || Report.NativeUrpCamera != null && name == RetainedStockStereoSelection.Sps
                || PreparedShader.IsOutsideRetainedCameraSelectorDomain(name))
            && OriginalShader.keywordSpace.FindKeyword(name).isValid
            && !PrivateShader.keywordSpace.FindKeyword(name).isValid;

        /// <summary>Checks an independently owned Material copy's native role and preserved source selection state.</summary>
        /// <remarks>The caller must create the copy from the exact source and preserve every property/texture before
        /// changing its Shader. This method neither creates that association nor approves a camera's selected variant.</remarks>
        public void ValidateMaterialCopy(Material source, Material copy) => ValidateMaterialCopy(source, copy, null);

        // Cold/explicit diagnostic validation only. The owner supplies the native
        // GetColor readback after its normal SetColor call, not assumed input bits.
        // Only its private submission copy may carry that live _Color value.
        internal void ValidateMaterialCopy(Material source, Material copy, Color? ownedColor)
        {
            if (PreparedShader.CaptureRole != null)
                throw new NotSupportedException("Prepared capture copies require their distinct source-to-helper publication and native input binding.");
            Validate();
            if (!source || !copy || source == copy || source.shader != OriginalShader || copy.shader != PrivateShader
                || (copy.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave
                || copy.passCount != 1 || source.passCount != SourceColorPassScopeCount
                || source.renderQueue != copy.renderQueue
                || (PreparedShader.RequiresStaticCopy ? copy.enableInstancing : source.enableInstancing != copy.enableInstancing)
                || source.doubleSidedGI != copy.doubleSidedGI || source.globalIlluminationFlags != copy.globalIlluminationFlags
                || source.GetPassName(SourceColorPass) != copy.GetPassName(0)
                || copy.GetShaderPassEnabled(LightMode) != source.GetShaderPassEnabled(PreparedShader.SourceLightMode)
                || copy.GetShaderPassEnabled(copy.GetPassName(0)) != source.GetShaderPassEnabled(source.GetPassName(SourceColorPass))
                || PreparedShader.RequiresCompatibilityKeyword && !copy.IsKeywordEnabled(SupportContract.Keyword)
                || PreparedShader.RequiresStereoSelector && !copy.IsKeywordEnabled(NativeAuthoredSoleCameraProof.StereoKeyword))
                throw new NotSupportedException("Retained stock copy lost its exact native source role, queue, capability or pass-enabled state.");
            if (PreparedShader.StereoSelection != null && (copy.IsKeywordEnabled(RetainedStockStereoSelection.Sps)
                || copy.IsKeywordEnabled(RetainedStockStereoSelection.Multiview)))
                throw new NotSupportedException("A retained compatibility copy selected an original SPS or multiview mode.");
            var authored = AuthoredPrimary;
            if (authored != null && (source.GetTag(authored.TagName, false, "") != authored.TagValue
                || copy.GetTag(authored.TagName, false, "") != authored.TagValue))
                throw new NotSupportedException("Retained stock Material does not select the authenticated primary.");
            foreach (var keyword in OriginalShader.keywordSpace.keywords)
                if (!IsProjectedOutKeyword(keyword.name) && !IsOwnedCameraKeyword(keyword.name)
                    && source.IsKeywordEnabled(keyword.name) != copy.IsKeywordEnabled(keyword.name))
                    throw new NotSupportedException("Retained stock copy changed a source keyword: " + keyword.name);
            var sourceNames = source.shaderKeywords.Where(name => !IsProjectedOutKeyword(name)
                && !IsOwnedCameraKeyword(name)).OrderBy(name => name, StringComparer.Ordinal);
            var copyNames = copy.shaderKeywords.Where(name => !IsOwnedCameraKeyword(name))
                .OrderBy(name => name, StringComparer.Ordinal);
            if (!sourceNames.SequenceEqual(copyNames))
                throw new NotSupportedException("Retained stock copy changed another enabled source keyword.");
            ValidateProperties(source, copy, ownedColor);
        }

        private void ValidateProperties(Material source, Material copy, Color? ownedColor)
        {
            int count = OriginalShader.GetPropertyCount(), colors = 0;
            if (PrivateShader.GetPropertyCount() != count + (PreparedShader.OptionalAudio == null ? 0 : 1))
                throw new NotSupportedException("Retained stock changed the complete native property declaration domain.");
            for (int index = 0; index < count; index++)
            {
                int id = OriginalShader.GetPropertyNameId(index);
                var type = OriginalShader.GetPropertyType(index);
                string name = OriginalShader.GetPropertyName(index);
                if (PrivateShader.GetPropertyNameId(index) != id || PrivateShader.GetPropertyName(index) != name
                    || PrivateShader.GetPropertyType(index) != type)
                    throw new NotSupportedException("Retained stock changed a native source property declaration: " + name);
                bool equal;
                if (ownedColor.HasValue && name == "_Color")
                {
                    colors++;
                    if (type != ShaderPropertyType.Color && type != ShaderPropertyType.Vector)
                        throw new NotSupportedException("Owned retained stock tint requires a declared Color/Vector _Color property.");
                    equal = Same((Vector4)copy.GetColor(id), (Vector4)ownedColor.Value);
                }
                else switch (type)
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: equal = Same(source.GetFloat(id), copy.GetFloat(id)); break;
                    case ShaderPropertyType.Int: equal = source.GetInteger(id) == copy.GetInteger(id); break;
                    case ShaderPropertyType.Color: equal = Same((Vector4)source.GetColor(id), (Vector4)copy.GetColor(id)); break;
                    case ShaderPropertyType.Vector: equal = Same(source.GetVector(id), copy.GetVector(id)); break;
                    case ShaderPropertyType.Texture:
                        equal = source.GetTexture(id) == copy.GetTexture(id)
                            && Same(source.GetTextureScale(id), copy.GetTextureScale(id))
                            && Same(source.GetTextureOffset(id), copy.GetTextureOffset(id)); break;
                    default: throw new NotSupportedException("Retained stock has an unsupported native property type: " + name);
                }
                if (!equal) throw new NotSupportedException("Retained stock copy changed beyond its expected owned color and exact source properties: " + name);
            }
            if (ownedColor.HasValue && colors != 1)
                throw new NotSupportedException("Owned retained stock tint requires one unique native _Color declaration.");
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Integer; }
        private static bool Same(float left, float right) => new Word { Float = left }.Integer == new Word { Float = right }.Integer;
        private static bool Same(Vector2 left, Vector2 right) => Same(left.x, right.x) && Same(left.y, right.y);
        private static bool Same(Vector4 left, Vector4 right) => Same(left.x, right.x) && Same(left.y, right.y) && Same(left.z, right.z) && Same(left.w, right.w);
    }
}
