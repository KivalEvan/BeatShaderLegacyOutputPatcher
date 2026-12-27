using System;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class ShaderDependencyRequirements
    {
        private const int MaximumDisplayedReferences = 8;

        internal static bool HasDeclarations(AssetTypeValueField tree)
        {
            var form = Field(tree, "m_ParsedForm");
            return Items(tree, "m_Dependencies").Count != 0 || Items(form, "m_Dependencies").Count != 0
                || Text(form, "m_FallbackName").Length != 0;
        }

        internal static void RequireStandalone(AssetTypeValueField tree, string sourceUnityVersion)
        {
            var detail = Describe(tree, sourceUnityVersion);
            if (detail == null) return;
            var form = Field(tree, "m_ParsedForm");
            var hasDependencies = Items(tree, "m_Dependencies").Count != 0 || Items(form, "m_Dependencies").Count != 0;
            var reason = hasDependencies
                ? "External shader dependencies have no verified URP conversion service"
                : "Fallback shader requires a verified conversion service: " + Label(Text(form, "m_FallbackName"));
            throw new UnsupportedShaderException(reason + ". " + detail);
        }

        // The owning serialized file is already carried by BundleDiagnostic.
        // File IDs index that file's unchanged external table; numeric IDs and
        // authoring labels never establish a target Shader's native identity.
        internal static string Describe(AssetTypeValueField tree, string sourceUnityVersion)
        {
            var form = Field(tree, "m_ParsedForm");
            var roots = Items(tree, "m_Dependencies");
            var links = Items(form, "m_Dependencies");
            var fallback = Text(form, "m_FallbackName");
            if (roots.Count == 0 && links.Count == 0 && fallback.Length == 0) return null;

            string Reference(AssetTypeValueField pointer, int index) => FormattableString.Invariant(
                $"root[{index}](fileID={Number(pointer, "m_FileID")},pathID={Number(pointer, "m_PathID")})");
            var rootDetails = string.Join(", ", roots.Take(MaximumDisplayedReferences).Select(Reference));
            if (roots.Count > MaximumDisplayedReferences) rootDetails += FormattableString.Invariant(
                $", {roots.Count - MaximumDisplayedReferences} additional root references not displayed");
            var linkDetails = string.Join(", ", links.Take(MaximumDisplayedReferences).Select((link, index) =>
                FormattableString.Invariant($"parsed[{index}](from={Label(Text(link, "from"))},to={Label(Text(link, "to"))})")));
            if (links.Count > MaximumDisplayedReferences) linkDetails += FormattableString.Invariant(
                $", {links.Count - MaximumDisplayedReferences} additional parsed links not displayed");
            return "Source Unity=" + sourceUnityVersion + "; rootDependencies=" + roots.Count.ToString(CultureInfo.InvariantCulture)
                + (rootDetails.Length == 0 ? "" : " [" + rootDetails + "]")
                + "; parsedDependencies=" + links.Count.ToString(CultureInfo.InvariantCulture)
                + (linkDetails.Length == 0 ? "" : " [" + linkDetails + "]")
                + "; fallback=" + Label(fallback)
                + ". Required: matching original compiled dependency closure and a native resolver that preserves these original PPtrs. "
                + "Fallback and parsed dependency labels are not persistent object identities; no source-to-host Shader mapping was inferred.";
        }

        private static string Label(string value)
        {
            const int maximumLength = 256;
            var bounded = value.Length <= maximumLength ? value : value.Substring(0, maximumLength) + "... [label truncated]";
            return "\"" + bounded.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
        }
    }
}
