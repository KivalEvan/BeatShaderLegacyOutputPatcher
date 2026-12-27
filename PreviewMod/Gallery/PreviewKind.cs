using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    internal enum PreviewKind { Asset, Platform, Avatar, Wall }

    // Consumer selection and safety policy, never a shader-conversion rule.
    internal static class PreviewKinds
    {
        internal static PreviewKind FromPath(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".plat": return PreviewKind.Platform;
                case ".avatar": return PreviewKind.Avatar;
                case ".pixie": case ".wall": return PreviewKind.Wall;
                default: return PreviewKind.Asset;
            }
        }

        internal static PreviewKind FromDiscoveredFile(string path, string folder)
        {
            var inferred = FromPath(path);
            if (inferred != PreviewKind.Asset) return inferred;
            switch (folder)
            {
                case "CustomPlatforms": return PreviewKind.Platform;
                case "CustomAvatars": return PreviewKind.Avatar;
                case "CustomWalls": return PreviewKind.Wall;
                default: return PreviewKind.Asset;
            }
        }

        internal static PreviewKind Parse(JToken token, string path)
        {
            var inferred = FromPath(path);
            if (token == null) return inferred;
            if (token.Type != JTokenType.String)
                throw new ArgumentException("previewKind must be asset, platform, avatar, or wall.");
            PreviewKind kind;
            switch ((string)token)
            {
                case "asset": kind = PreviewKind.Asset; break;
                case "platform": kind = PreviewKind.Platform; break;
                case "avatar": kind = PreviewKind.Avatar; break;
                case "wall": kind = PreviewKind.Wall; break;
                default: throw new ArgumentException("previewKind must be asset, platform, avatar, or wall.");
            }
            if (inferred != PreviewKind.Asset && kind != inferred)
                throw new ArgumentException("previewKind conflicts with this file extension. Use the matching static preview kind.");
            return kind;
        }

        internal static string Name(PreviewKind kind) => kind.ToString().ToLowerInvariant();
        internal static PreviewKind FromPrefabName(string name)
        {
            switch (name)
            {
                case "_CustomPlatform": return PreviewKind.Platform;
                case "_CustomAvatar": return PreviewKind.Avatar;
                case "_CustomMaterial": return PreviewKind.Wall;
                default: return PreviewKind.Asset;
            }
        }
        internal static bool WholeHierarchy(PreviewKind kind) => kind == PreviewKind.Platform || kind == PreviewKind.Avatar;
        internal static string PrefabName(PreviewKind kind)
        {
            switch (kind)
            {
                case PreviewKind.Platform: return "_CustomPlatform";
                case PreviewKind.Avatar: return "_CustomAvatar";
                case PreviewKind.Wall: return "_CustomMaterial";
                default: return null;
            }
        }

        internal static bool IsShortAddress(string address)
            => address == "_CustomSaber" || address == "_Whacker" || address == "_CustomPlatform"
                || address == "_CustomAvatar" || address == "_CustomMaterial";
    }
}
