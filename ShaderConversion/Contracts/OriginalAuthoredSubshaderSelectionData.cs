using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion
{
    /// <summary>Exact ordered source pass identity retained by an own-program conversion.</summary>
    /// <remarks>The source payload hash binds original state, tags, selectors and stored program references. It supplies no native scheduling.</remarks>
    public sealed class OriginalAuthoredShaderPassData
    {
        internal OriginalAuthoredShaderPassData(int subshader, int pass, int type, string name, string lightMode,
            string useName, string textureName, string sourcePassSha256, IEnumerable<string> storedStages)
        {
            SubShaderIndex = subshader; PassIndex = pass; SerializedType = type; Name = name; LightMode = lightMode;
            UseName = useName; TextureName = textureName; SourcePassSha256 = sourcePassSha256;
            StoredStages = Array.AsReadOnly(storedStages.ToArray());
        }
        /// <summary>Original zero-based authored SubShader index.</summary>
        public int SubShaderIndex { get; }
        /// <summary>Original zero-based serialized pass index, including capture records.</summary>
        public int PassIndex { get; }
        /// <summary>Original serialized pass type. The qualified route admits ordinary type0 and separately checked capture type2.</summary>
        public int SerializedType { get; }
        /// <summary>Original state name, unchanged.</summary>
        public string Name { get; }
        /// <summary>Original LightMode, before the existing optional URP tag policy.</summary>
        public string LightMode { get; }
        /// <summary>Original UsePass field; qualified passes require it empty.</summary>
        public string UseName { get; }
        /// <summary>Original capture name or empty for an executable ordinary pass.</summary>
        public string TextureName { get; }
        /// <summary>Complete original serialized pass payload hash.</summary>
        public string SourcePassSha256 { get; }
        /// <summary>Original populated D3D11 stage fields in pipeline order (vertex, optional Hull/Domain, fragment); empty for a capture or ordinary pass with no stored programs.</summary>
        public IReadOnlyList<string> StoredStages { get; }
    }

    /// <summary>Source-bound selection obligation for an own-program conversion retaining dormant dependency metadata.</summary>
    /// <remarks>This is not dependency resolution, fallback equivalence or a runtime admission receipt.
    /// A consumer must witness an exact authored selection, fulfill every pass/input requirement and exclude unresolved inherited execution.</remarks>
    public sealed class OriginalAuthoredSubshaderSelectionData
    {
        internal OriginalAuthoredSubshaderSelectionData(string sourceShaderSha256, string tagName, IReadOnlyList<string> tagValues,
            string dependenciesSha256, string parsedDependenciesSha256, string fallbackName,
            bool disableNoSubshadersMessage, int rootCount, IReadOnlyList<OriginalAuthoredShaderPassData> passes)
        {
            SourceShaderSha256 = sourceShaderSha256; TagName = tagName;
            TagValues = Array.AsReadOnly(tagValues.ToArray());
            TagValue = TagValues[0];
            AuthoredPasses = Array.AsReadOnly(passes.ToArray());
            AuthoredPassLightModes = Array.AsReadOnly(passes.Where(pass => pass.SubShaderIndex == 0).Select(pass => pass.LightMode).ToArray());
            DependenciesSha256 = dependenciesSha256; ParsedDependenciesSha256 = parsedDependenciesSha256;
            FallbackName = fallbackName; DisableNoSubshadersMessage = disableNoSubshadersMessage; DependencyRootCount = rootCount;
        }
        /// <summary>Complete original Shader object hash, before conversion or private tags.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Collision-checked private key identifying this exact source owner.</summary>
        public string TagName { get; }
        /// <summary>Required authored-primary value in both the independent probe and actual submission Material for the bounded runtime route.</summary>
        public string TagValue { get; }
        /// <summary>Distinct private tag values in original authored SubShader order. No value is appended to native fallback SubShaders.</summary>
        public IReadOnlyList<string> TagValues { get; }
        /// <summary>Complete original authored SubShader count; more than one remains outside the current ordinary runtime profile.</summary>
        public int AuthoredSubshaderCount => TagValues.Count;
        /// <summary>Ordered source pass roles of the authored primary SubShader, including capture records.</summary>
        public IReadOnlyList<string> AuthoredPassLightModes { get; }
        /// <summary>Complete original ordered pass identity for every authored SubShader. It grants no selection or scheduling service.</summary>
        public IReadOnlyList<OriginalAuthoredShaderPassData> AuthoredPasses { get; }
        /// <summary>Original ordered/repeated Shader PPtr vector bytes; no target identity resolution is inferred.</summary>
        public string DependenciesSha256 { get; }
        /// <summary>Original parsed dependency field bytes; the qualified route requires this vector empty.</summary>
        public string ParsedDependenciesSha256 { get; }
        /// <summary>Original dependency PPtr occurrence count.</summary>
        public int DependencyRootCount { get; }
        /// <summary>Literal original fallback, unchanged. False is not interpreted as Off.</summary>
        public string FallbackName { get; }
        /// <summary>Unchanged original warning flag.</summary>
        public bool DisableNoSubshadersMessage { get; }
    }
}
