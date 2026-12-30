using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_6000_0_OR_NEWER
using UnityEngine.XR;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Mock;
#endif

[Serializable]
internal sealed class ProbeCapture
{
    public string frame, view, file;
    public int width, height, slice;
    public Matrix4x4 viewMatrix, projection;
    public Rect viewport;

#if UNITY_6000_0_OR_NEWER
    static XRDisplaySubsystem Display()
    {
        var manager = XRGeneralSettings.Instance.Manager;
        if (!manager.activeLoader) throw new InvalidOperationException("OpenXR loader is not active");
        return manager.activeLoader.GetLoadedSubsystem<XRDisplaySubsystem>();
    }

    public static void StartStereo()
    {
        var manager = XRGeneralSettings.Instance.Manager;
        if (manager.activeLoader) throw new InvalidOperationException("An XR loader already started");
        if (!OpenXRSettings.Instance.GetFeature<MockRuntime>().enabled ||
            OpenXRSettings.Instance.renderMode != OpenXRSettings.RenderMode.SinglePassInstanced)
            throw new InvalidOperationException("Expected the packaged single-pass instanced Mock Runtime");
        manager.InitializeLoaderSync();
        if (!(manager.activeLoader is OpenXRLoader)) throw new InvalidOperationException("OpenXR initialization failed");
        manager.StartSubsystems();
        // URP applies its render scale independently. Match native dimensions,
        // so no eye is resampled by the comparison tool.
        Display().scaleOfAllRenderTargets = 1f;
    }

    public static bool StereoReady()
    {
        var display = Display();
        return display != null && display.running && display.GetRenderPassCount() > 0;
    }

    public static void StopStereo()
    {
        var manager = XRGeneralSettings.Instance.Manager;
        if (!manager.activeLoader) return;
        manager.StopSubsystems();
        manager.DeinitializeLoader();
    }
#endif

    // Run at the same end-of-frame point for both pipelines. A desktop mirror
    // cannot stand in for either XR view.
    public static void Read(List<ProbeCapture> frames, string folder, string frame, Camera camera, bool stereo,
        RenderTexture snapshot = null)
    {
        if (!stereo)
        {
            if (camera.stereoEnabled) throw new InvalidOperationException("Unexpected stereo camera");
            frames.Add(new ProbeCapture { frame = frame, view = "mono", slice = -1,
                viewMatrix = camera.worldToCameraMatrix, projection = camera.projectionMatrix,
                viewport = camera.pixelRect }.Save(folder, snapshot ? snapshot : camera.targetTexture));
            return;
        }
#if UNITY_6000_0_OR_NEWER
        var display = Display();
        if (!display.running || !camera.stereoEnabled || display.GetRenderPassCount() != 1)
            throw new InvalidOperationException("Expected one active stereo render pass");
        display.GetRenderPass(0, out var pass);
        var target = snapshot ? snapshot : display.GetRenderTextureForRenderPass(0);
        if (!target || target.dimension != TextureDimension.Tex2DArray || target.volumeDepth != 2 ||
            target.antiAliasing != 1 || pass.GetRenderParameterCount() != 2)
            throw new InvalidOperationException("Expected two resolved texture-array views");
        pass.GetRenderParameter(camera, 0, out var left);
        pass.GetRenderParameter(camera, 1, out var right);
        if (left.textureArraySlice != 0 || right.textureArraySlice != 1 || left.view == right.view)
            throw new InvalidOperationException("The XR views do not have independent slices and matrices");
        for (int i = 0; i < 2; ++i)
        {
            var eye = i == 0 ? left : right;
            frames.Add(new ProbeCapture { frame = frame, view = i == 0 ? "left" : "right", slice = i,
                viewMatrix = eye.view, projection = eye.projection, viewport = eye.viewport }.Save(folder, target));
        }
#else
        throw new NotSupportedException("This reference player only captures mono");
#endif
    }

    ProbeCapture Save(string folder, RenderTexture source)
    {
        if (!source || !source.IsCreated()) throw new InvalidOperationException("No readable render target");
        width = source.width;
        height = source.height;
        file = frame + "-" + view + ".png";
        RenderTexture previous = RenderTexture.active;
        RenderTexture layer = null;
        Texture2D pixels = null;
        try
        {
            if (slice >= 0)
            {
                var desc = source.descriptor;
                desc.dimension = TextureDimension.Tex2D;
                desc.volumeDepth = 1;
                desc.depthBufferBits = 0;
                desc.vrUsage = VRTextureUsage.None;
                desc.useMipMap = false;
                desc.autoGenerateMips = false;
                layer = RenderTexture.GetTemporary(desc);
                Graphics.CopyTexture(source, slice, 0, layer, 0, 0);
            }
            RenderTexture.active = layer ? layer : source;
            pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
            pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            File.WriteAllBytes(Path.Combine(folder, file), pixels.EncodeToPNG());
            return this;
        }
        finally
        {
            RenderTexture.active = previous;
            if (layer) RenderTexture.ReleaseTemporary(layer);
            if (pixels) UnityEngine.Object.Destroy(pixels);
        }
    }
}
