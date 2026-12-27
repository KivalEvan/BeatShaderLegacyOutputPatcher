using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Unity;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        internal static bool RequiresCaptureMaterialOwnerGraph(BundleConversionResult result, string assetAddress)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (!result.HasOutput || !result.Shaders.Any(PreviewCameraCaptureArtifact.DeclaresCapture)) return false;
            return RequiresMaterialOwnerGraph(result, assetAddress, PreviewCameraCaptureArtifact.DeclaresCapture);
        }

        internal static bool RequiresNativeTextureTexelSizeDefaultOwnerGraph(BundleConversionResult result, string assetAddress)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (!result.HasOutput) return false;
            var snapshot = PreviewMaterialArtifactSnapshot.Create(result.BundleBytes);
            return RequiresMaterialOwnerGraph(result, assetAddress, report =>
            {
                try
                {
                    // The shared decision retains the ordinary query unless an existing
                    // family has sufficient separate owner proof. This runs without live XR state.
                    return snapshot.RequiresNativeTextureTexelSizeDefaultOwners(report, xrActive: false);
                }
                // Other input families retain their existing graph and runtime guards.
                catch (NotSupportedException) { return false; }
            });
        }

        private static bool RequiresMaterialOwnerGraph(BundleConversionResult result, string assetAddress,
            Func<ShaderConversionReport, bool> requiresOwners)
        {
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(result.BundleBytes, false), "stored-material-owner-selection", true);
                var members = LoadMembers(manager, bundle);
                var covered = new HashSet<AssetIdentity>();
                var selected = CollectMaterialReports(manager, members, FindPrefab(manager, members, assetAddress),
                    IndexReports(result.Shaders), false, false, ignoreUnconverted: true,
                    deferDormantSourceNullShaders: true, missingExternalDependency: () => { }, materialOwnerIdentities: covered);
                foreach (var group in selected.Where(requiresOwners)
                    .GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    var member = members[group.Key];
                    var ownerShaders = new HashSet<long>(group.Select(report => report.ShaderPathId));
                    // Exact stored-owner contracts retain every local class-21 object
                    // selecting this report Shader, including non-renderer owners.
                    foreach (var info in member.Assets.file.GetAssetsOfType(AssetClassID.Material))
                    {
                        var material = GetBaseField(manager, member, info);
                        var shader = ReadPointer(Field(material, "m_Shader"));
                        if (shader.FileId == 0 && ownerShaders.Contains(shader.PathId)
                            && !covered.Contains(new AssetIdentity(member.Name, info.PathId))) return true;
                    }
                }
                return false;
            }
            finally { manager.UnloadAll(); }
        }
    }
}
