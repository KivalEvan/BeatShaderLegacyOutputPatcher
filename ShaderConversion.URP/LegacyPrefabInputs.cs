using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ShaderConversion.URP;

internal static class LegacyPrefabInputs
{
    // Inspect only local prefab dependencies identified during conversion. Never search
    // the active scene for a camera or replace a render target behind a material's back.
    internal static void Prepare(AssetBundle bundle, (string Address, bool Camera, bool Text)[] prefabs,
        LegacyTextMaterials? text, StereoSceneInputs? inputs)
    {
        List<Camera>? cameras = null;
        List<TMP_Text>? components = null;
        foreach (var request in prefabs)
        {
            var prefab = bundle.LoadAsset<GameObject>(request.Address);
            if (prefab == null) continue;
            if (request.Camera)
            {
                prefab.GetComponentsInChildren(true, cameras ??= new List<Camera>());
                foreach (var camera in cameras)
                {
                    var target = camera.targetTexture;
                    if (target == null || target.dimension != TextureDimension.Tex2D || target.volumeDepth != 1) continue;
                    inputs?.RegisterTarget(target);
                    if (target.depthStencilFormat != GraphicsFormat.None ||
                        target.graphicsFormat == GraphicsFormat.None || target.IsCreated()) continue;
                    var format = SystemInfo.GetGraphicsFormat(DefaultFormat.DepthStencil);
                    if (format != GraphicsFormat.None) target.depthStencilFormat = format;
                }
            }
            if (!request.Text || text == null) continue;
            prefab.GetComponentsInChildren(true, components ??= new List<TMP_Text>());
            foreach (var component in components) text.Prepare(component);
        }
    }
}
