using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using static Vivify.VivifyController;

namespace Vivify.PostProcessing;

// Only the transient destination is undefined. Reverse the ordinary effect/copy pair so
// the authored blend sees current camera color, an approximation of the old background.
internal sealed class CameraBlend(string[] addresses)
{
    private readonly Dictionary<Material, Shader> _materials = new();

    internal void Clear() => _materials.Clear();

    internal void Register(string address, Material material)
    {
        if (Array.IndexOf(addresses, address) >= 0 && material.shader != null)
            _materials[material] = material.shader;
    }

    internal bool TryDraw(CommandBuffer cmd, PostProcessingController controller, UniversalCameraData camera,
        Texture color, Texture temp)
    {
        if (!controller.Effects.TryGetValue(PostProcessingOrder.AfterMainEffect, out var effects) || effects.Count != 1)
            return false;
        var draw = effects[0];
        var material = draw.Material;
        if (draw.Source != CAMERA_TARGET || draw.Targets.Length != 1 || draw.Targets[0] != CAMERA_TARGET ||
            draw.Pass is not (-1 or 0) || draw.Packed != null || material == null ||
            !_materials.TryGetValue(material, out var shader) || shader == null || material.shader != shader ||
            material.passCount != 1 || material.enableInstancing || !shader.isSupported) return false;

        var target = camera.cameraTargetDescriptor;
        if (camera.camera.cameraType != CameraType.Game || camera.renderType != CameraRenderType.Base ||
            camera.targetTexture != null || !camera.resolveFinalTarget || camera.isHdrEnabled ||
            (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0 || !PackedFullscreen.FullEye(camera) ||
            !PackedFullscreen.IsArray(color) || !PackedFullscreen.IsArray(temp) || color == temp ||
            color.width != target.width || color.height != target.height || temp.width != color.width || temp.height != color.height ||
            color.graphicsFormat is not (GraphicsFormat.R8G8B8A8_SRGB or GraphicsFormat.R8G8B8A8_UNorm) ||
            temp.graphicsFormat != color.graphicsFormat || color.mipmapCount != 1 || temp.mipmapCount != 1 ||
            color.filterMode != temp.filterMode || color.wrapModeU != temp.wrapModeU || color.wrapModeV != temp.wrapModeV)
            return false;

        cmd.CopyTexture(color, temp);
        VivifyBlit.DrawMaterial(cmd, temp, color, material, 0, null, null, loadDestination: true);
        return true;
    }
}
