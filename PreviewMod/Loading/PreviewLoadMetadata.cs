using System.IO;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    // A loaded bundle can serve several gallery cards, but its byte identity and
    // resolved typed selection must never be borrowed by a different request.
    internal static class PreviewLoadMetadata
    {
        internal static JObject Capture(PreviewRequest request, JObject diagnostics) => new JObject
        {
            ["convertShaders"] = request.ConvertShaders, ["conversion"] = diagnostics["conversion"]?.DeepClone(),
            ["sourceSha256"] = diagnostics["sourceSha256"]?.DeepClone(),
            ["selectedBundleSha256"] = diagnostics["selectedBundleSha256"]?.DeepClone(),
            ["previewScriptStripping"] = diagnostics["previewScriptStripping"]?.DeepClone(),
            ["scriptFreeBundleSha256"] = diagnostics["scriptFreeBundleSha256"]?.DeepClone(),
            ["archiveEntry"] = diagnostics["archiveEntry"]?.DeepClone(),
            ["dependencyLease"] = diagnostics["dependencyLease"]?.DeepClone(),
            ["dependencyGraphConversion"] = diagnostics["dependencyGraphConversion"]?.DeepClone(),
            ["grabPassSafety"] = diagnostics["grabPassSafety"]?.DeepClone(),
            ["previewKind"] = PreviewKinds.Name(request.Kind),
            ["requestedWallRendererPath"] = request.WallRendererPath == null ? null : new JArray(request.WallRendererPath),
            ["wallRendererPath"] = diagnostics["wallRendererPath"]?.DeepClone(),
            ["requestedAssetAddress"] = request.AssetAddress, ["assetAddress"] = diagnostics["assetAddress"]?.DeepClone()
        };

        internal static void ApplyCached(PreviewRequest request, JObject cached, JObject diagnostics)
        {
            if (request.ExpectedSourceSha256 != null && (string)cached["sourceSha256"] != request.ExpectedSourceSha256)
                throw new InvalidDataException("A loaded bundle at this path belongs to another inspected revision. Rename conflicting files or reload the preview to retry.");
            if ((bool)cached["convertShaders"] != request.ConvertShaders)
                throw new InvalidDataException("The same bundle cannot appear in converted and original modes simultaneously because its CAB identity is unchanged.");
            if ((string)cached["previewKind"] != PreviewKinds.Name(request.Kind))
                throw new InvalidDataException("Repeated bundle items must use the same previewKind. Use separate preview requests for different kinds.");
            var requestedWallPath = request.WallRendererPath == null ? JValue.CreateNull() : (JToken)new JArray(request.WallRendererPath);
            if (!JToken.DeepEquals(cached["requestedWallRendererPath"], requestedWallPath))
                throw new InvalidDataException("Repeated wall bundle items must use the same wallRendererPath. Use separate preview requests for different Pixie selections.");
            if (request.ExpectedBundleSha256 != null && (string)cached["selectedBundleSha256"] != request.ExpectedBundleSha256
                || request.ExpectedArchiveEntry != null && (string)cached["archiveEntry"] != request.ExpectedArchiveEntry)
                throw new InvalidDataException("The cached selected bundle no longer matches discovery. Reload the preview to retry.");
            if (request.Kind != PreviewKind.Asset && request.AssetAddress != (string)cached["requestedAssetAddress"]
                && request.AssetAddress != (string)cached["assetAddress"])
                throw new InvalidDataException("This typed bundle is already loaded with another prefab selection. Repeat its canonical assetAddress or submit a separate request.");
            if ((string)cached["archiveEntry"] != null && request.AssetAddress != "_Whacker" && request.AssetAddress != (string)cached["assetAddress"])
                throw new InvalidDataException("This whacker package is already loaded with another prefab address. Use the same canonical _Whacker address for each item.");
            if ((string)cached["archiveEntry"] == null && PreviewKinds.IsShortAddress(request.AssetAddress)
                && (string)cached["requestedAssetAddress"] != request.AssetAddress)
                throw new InvalidDataException("This bundle was loaded with another prefab address. Use the canonical address for each item instead of mixing short and explicit addresses.");

            foreach (var name in new[] { "conversion", "sourceSha256", "selectedBundleSha256", "previewScriptStripping", "scriptFreeBundleSha256", "archiveEntry", "previewKind", "wallRendererPath", "dependencyLease", "dependencyGraphConversion", "grabPassSafety" })
                diagnostics[name] = cached[name]?.DeepClone();
            if ((string)cached["archiveEntry"] != null || request.Kind != PreviewKind.Asset || PreviewKinds.IsShortAddress(request.AssetAddress))
                diagnostics["assetAddress"] = cached["assetAddress"]?.DeepClone();
        }
    }
}
