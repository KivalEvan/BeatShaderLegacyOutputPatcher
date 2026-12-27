using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class LegacySourceToggleSelectors
    {
        private static readonly HashSet<string> EngineSelectors = new HashSet<string>(new[]
        {
            "DIRECTIONAL", "POINT", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE", "LIGHTPROBE_SH", "VERTEXLIGHT_ON",
            "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SCREEN", "SHADOWS_SOFT", "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON",
            "LIGHTMAP_SHADOW_MIXING", "SHADOWS_SHADOWMASK", "UNITY_SINGLE_PASS_STEREO", "STEREO_INSTANCING_ON",
            "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON"
        }, StringComparer.Ordinal);

        internal static bool IsDeclared(IReadOnlyDictionary<string, AssetTypeValueField> properties, string keyword)
        {
            if (keyword.Length == 0 || EngineSelectors.Contains(keyword) || keyword.StartsWith("UNITY_", StringComparison.Ordinal)
                || keyword.StartsWith("STEREO_", StringComparison.Ordinal) || keyword.StartsWith("INSTANCING_", StringComparison.Ordinal)
                || keyword.StartsWith("PROCEDURAL_INSTANCING_", StringComparison.Ordinal) || keyword.StartsWith("DOTS_", StringComparison.Ordinal))
                return false;

            string declaration = "Toggle(" + keyword + ")";
            string inverseDeclaration = "ToggleOff(" + keyword + ")";
            var owners = properties.Values.Where(property => Items(property, "m_Attributes")
                .Any(attribute => attribute.AsString == declaration || attribute.AsString == inverseDeclaration)).ToArray();
            if (owners.Length != 1) return false;

            var owner = owners[0];
            var attributes = Items(owner, "m_Attributes");
            return (Number(owner, "m_Type") == 2 || Number(owner, "m_Type") == 3)
                && attributes.Count(attribute => attribute.AsString == declaration) == 1
                && attributes.All(attribute => attribute.AsString == declaration || IsDecoration(attribute.AsString));
        }

        private static bool IsDecoration(string attribute)
            => attribute == "Space" || IsInvocation(attribute, "Header") || IsInvocation(attribute, "Space");

        private static bool IsInvocation(string attribute, string name)
            => attribute.StartsWith(name + "(", StringComparison.Ordinal) && attribute.EndsWith(")", StringComparison.Ordinal);
    }
}
