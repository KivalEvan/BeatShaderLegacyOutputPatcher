using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Consuming target evidence for a stock ShadowCaster absent from an installed resource Shader.</summary>
    /// <remarks>The consumer must verify the resource identity, resolved target path ID, listed serialized aliases, and absence of the
    /// named pass through all target fallbacks. Enabling this profile accepts the loss of the external shadow pass. A fallback pair
    /// optionally describes the single verified second dependency. Both PPtrs are retained when that fallback is present.</remarks>
    public sealed class MissingAuxiliaryShadowProfile
    {
        /// <summary>Constructs a target-specific no-shadow approximation profile from verified runtime asset metadata.</summary>
        public MissingAuxiliaryShadowProfile(string externalFile, long targetPathId, IEnumerable<string> usePassNames,
            string retainedFallbackName = null, long? retainedFallbackPathId = null)
        {
            if (string.IsNullOrWhiteSpace(externalFile) || externalFile.IndexOf('\0') >= 0) throw new ArgumentException(nameof(externalFile));
            if (targetPathId == 0) throw new ArgumentOutOfRangeException(nameof(targetPathId));
            if (usePassNames == null) throw new ArgumentNullException(nameof(usePassNames));
            UsePassNames = new HashSet<string>(usePassNames, StringComparer.Ordinal);
            if (UsePassNames.Count == 0 || UsePassNames.Any(name => name == null || name.IndexOf('\0') >= 0
                || name.LastIndexOf('/') <= 0 || !name.EndsWith("/ShadowCaster", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Expected exact authored ShadowCaster UsePass labels.", nameof(usePassNames));
            if (retainedFallbackPathId.HasValue != !string.IsNullOrWhiteSpace(retainedFallbackName)
                || retainedFallbackPathId == 0 || retainedFallbackPathId == targetPathId)
                throw new ArgumentException("A retained fallback requires a distinct resolved dependency.", nameof(retainedFallbackPathId));
            ExternalFile = externalFile.Replace('\\', '/');
            TargetPathId = targetPathId;
            RetainedFallbackName = retainedFallbackName;
            RetainedFallbackPathId = retainedFallbackPathId;
        }

        internal readonly string ExternalFile, RetainedFallbackName;
        internal readonly long TargetPathId;
        internal readonly long? RetainedFallbackPathId;
        internal readonly HashSet<string> UsePassNames;
    }

    public static partial class BundleConverter
    {
        internal static bool TryOmitMissingAuxiliaryShadow(AssetTypeValueField tree, MissingAuxiliaryShadowProfile profile, string[] externals)
        {
            if (!ShaderSerializationSchema.TryRead(tree, out var schema)) return false;
            var form = Field(tree, "m_ParsedForm");
            var subshaders = Items(form, "m_SubShaders");
            if (subshaders.Count != 1) return false;
            var passArray = Array(Field(subshaders[0], "m_Passes"));
            var passes = passArray.Children;
            if (passes.Count < 2) return false;
            var pass = passes[passes.Count - 1];
            if (Number(pass, "m_Type") != 1 || !profile.UsePassNames.Contains(Text(pass, "m_UseName"))
                || passes.Take(passes.Count - 1).Any(p => Number(p, "m_Type") != 0 || Number(p, "m_ProgramMask") == 0)) return false;
            if (Number(pass, "m_ProgramMask") != 0 || Field(pass, "m_HasInstancingVariant").AsBool
                || LegacyUnlitRule.HasProceduralInstancingVariant(pass) || Text(pass, "m_TextureName") != ""
                || Items(pass, "m_NameIndices").Count != 0) return false;
            var state = Field(pass, "m_State");
            if (Items(Field(pass, "m_Tags"), "tags").Count != 0 || Items(Field(state, "m_Tags"), "tags").Count != 0) return false;
            foreach (var stageName in PlayerKeywordSelection.Stages)
            {
                if (schema.EntrySize == 8 && stageName == "progRayTracing") continue;
                var stage = Field(pass, stageName);
                if (Items(stage, "m_SubPrograms").Count != 0 || schema.IsPlayer
                    && (Items(stage, "m_PlayerSubPrograms").Any(bucket => Array(bucket).Children.Count != 0)
                        || Items(stage, "m_ParameterBlobIndices").Any(bucket => Array(bucket).Children.Count != 0))) return false;
            }
            if (Items(form, "m_Dependencies").Count != 0) return false;
            var dependencies = Array(Field(tree, "m_Dependencies"));
            var pointers = dependencies.Children;
            bool Matches(AssetTypeValueField pointer, long expected)
            {
                long fileId = Number(pointer, "m_FileID");
                return fileId > 0 && fileId <= externals.Length && Number(pointer, "m_PathID") == expected
                    && externals[(int)fileId - 1].Equals(profile.ExternalFile, StringComparison.OrdinalIgnoreCase);
            }
            if (pointers.Count(p => Matches(p, profile.TargetPathId)) != 1) return false;
            var fallback = Text(form, "m_FallbackName");
            if (fallback.Length == 0)
            {
                if (pointers.Count != 1) return false;
            }
            else if (pointers.Count != 2 || fallback != profile.RetainedFallbackName || !profile.RetainedFallbackPathId.HasValue
                || pointers.Count(p => Matches(p, profile.RetainedFallbackPathId.Value)) != 1) return false;
            // A verified fallback may itself refer to the same stock shader, so retain both pointers in that case.
            if (fallback.Length == 0) ReplaceArray(dependencies, new List<AssetTypeValueField>());
            ReplaceArray(passArray, passes.Take(passes.Count - 1).ToList());
            return true;
        }
    }
}
