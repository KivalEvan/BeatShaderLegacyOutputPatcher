using System;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private static AssetTypeValueField CameraTarget(AssetsManager manager, AssetsFileInstance assets, AssetTypeValueField camera)
        {
            var link = camera["m_TargetTexture"];
            if (link.IsDummy || Number(link, "m_FileID") != 0) return null;
            long id = Number(link, "m_PathID");
            if (id == 0) return null;
            var texture = assets.file.GetAssetInfo(id);
            return texture != null && texture.GetTypeId(assets.file) == (int)AssetClassID.RenderTexture
                ? manager.GetBaseField(assets, texture) : null;
        }

        private static bool SingleSliceCameraTarget(AssetTypeValueField descriptor)
            => descriptor != null && !descriptor["m_Dimension"].IsDummy && Number(descriptor, "m_Dimension") == 2 &&
                !descriptor["m_VolumeDepth"].IsDummy && Number(descriptor, "m_VolumeDepth") == 1;

        private static int TryRemapDedicatedCameraLayer(StereoSceneCompatibility policy, AssetsManager manager,
            AssetsFileInstance assets, MemberSnapshot member, Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
        {
            var file = assets.file;
            uint from = 1u << policy.SourceLayer, to = 1u << policy.DestinationLayer;
            AssetFileInfo owner = null;
            AssetTypeValueField mask = null, camera = null;
            foreach (var info in file.GetAssetsOfType(AssetClassID.Camera))
            {
                token.ThrowIfCancellationRequested();
                if (info.Replacer != null) return 0;
                var value = manager.GetBaseField(assets, info);
                var bits = Field(Field(value, "m_CullingMask"), "m_Bits");
                if (bits.AsUInt != from)
                {
                    if (Separates(bits)) return 0;
                    continue;
                }
                if (owner != null || value["m_TargetEye"].IsDummy || Number(value, "m_TargetEye") != 0 ||
                    !SingleSliceCameraTarget(CameraTarget(manager, assets, value))) return 0;
                owner = info;
                mask = bits;
                camera = value;
            }
            if (owner == null || ConflictingMask(AssetClassID.Light) || ConflictingMask(AssetClassID.ReflectionProbe)) return 0;

            // Move a complete render-only group, preserving layer relationships inside this bundle.
            // No edits are registered until we have ruled out a collision or another consumer.
            var changes = new List<(AssetFileInfo info, AssetTypeValueField value)>();
            bool hasOwner = false, hasMesh = false;
            foreach (var info in file.GetAssetsOfType(AssetClassID.GameObject))
            {
                token.ThrowIfCancellationRequested();
                if (info.Replacer != null) return 0;
                var game = manager.GetBaseField(assets, info);
                long layer = Number(game, "m_Layer");
                if (layer == policy.DestinationLayer) return 0;
                if (layer != policy.SourceLayer) continue;
                foreach (var entry in Items(game, "m_Component"))
                {
                    var link = Field(entry, "component");
                    long id = Number(link, "m_PathID");
                    if (Number(link, "m_FileID") != 0 || !member.Objects.TryGetValue(id, out var component)) return 0;
                    switch ((AssetClassID)component.Type)
                    {
                        case AssetClassID.MeshRenderer: hasMesh = true; break;
                        case AssetClassID.Camera:
                            var linkToOwner = Field(camera, "m_GameObject");
                            if (hasOwner || id != owner.PathId || Number(linkToOwner, "m_FileID") != 0 ||
                                Number(linkToOwner, "m_PathID") != info.PathId) return 0;
                            hasOwner = true;
                            break;
                        case AssetClassID.Transform: case AssetClassID.MeshFilter: case AssetClassID.Animator: break;
                        default: return 0;
                    }
                }
                changes.Add((info, game));
            }
            if (!hasOwner || !hasMesh) return 0;
            mask.AsUInt = to;
            commit(owner, camera);
            foreach (var item in changes)
            {
                Field(item.value, "m_Layer").AsInt = policy.DestinationLayer;
                commit(item.info, item.value);
            }
            return changes.Count;

            bool Separates(AssetTypeValueField bits) => ((bits.AsUInt & from) == 0) != ((bits.AsUInt & to) == 0);
            bool ConflictingMask(AssetClassID type)
            {
                foreach (var info in file.GetAssetsOfType(type))
                {
                    token.ThrowIfCancellationRequested();
                    if (info.Replacer != null) return true;
                    var value = manager.GetBaseField(assets, info);
                    if (Separates(Field(Field(value, "m_CullingMask"), "m_Bits"))) return true;
                }
                return false;
            }
        }
    }
}
