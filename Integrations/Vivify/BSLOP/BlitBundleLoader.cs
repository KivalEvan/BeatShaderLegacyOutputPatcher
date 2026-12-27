using System;
using System.Collections.Generic;
using System.IO;
using CustomJSONData.CustomBeatmap;
using Heck;
using ShaderConversion;
using UnityEngine;
using UnityEngine.XR;
using System.Security.Cryptography;
using Vivify.PostProcessing;
using static Vivify.VivifyController;

namespace Vivify.Managers;

// Map setup for checksummed Windows 2021 bundles.
internal static class BlitBundleLoader
{
    // Missing auxiliary shadow pass in Beat Saber's built-in resources.
    private static readonly Lazy<MissingAuxiliaryShadowProfile?> Target = new(VerifyBuiltins);

    private static MissingAuxiliaryShadowProfile? VerifyBuiltins()
    {
        // Pass indices and external object IDs are only known for this player.
        if (Application.unityVersion != "6000.3.19f1") return null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(Application.dataPath, "Resources", "unity_builtin_extra"));
            using var hash = SHA256.Create();
            const string digest = "CB0035E108EB0BEEAFEFF0040C9CCCB78FC73DA2228417FF10DE625E81421BBB";
            if (BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "") != digest) return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.LogWarning($"[BSLOP] Could not verify built-in shaders. Auxiliary shadow repair unavailable ({error.GetType().Name}).");
            return null;
        }

        return new MissingAuxiliaryShadowProfile(
            "Resources/unity_builtin_extra", 6, new[] { "Legacy Shaders/VertexLit/SHADOWCASTER", "VertexLit/SHADOWCASTER" }, "Diffuse", 7);
    }

    internal static AssetBundle? Load(string path, uint crc, CustomBeatmapData data, out LegacySceneInputs? inputs,
        out PackedFullscreen? packed, out LegacyTextMaterials? text)
    {
        try
        {
            if (crc == 0) throw new InvalidDataException("Missing Windows 2021 checksum");
            return LoadChecked(path, crc, data, out inputs, out packed, out text);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException
            or NotSupportedException or FormatException or OverflowException or InvalidCastException
            or ArgumentException { ParamName: "draws" or "source" })
        {
            // Keep Vivify's missing-bundle handling. Never retry unprepared bytes after a failed check.
            inputs = null;
            packed = null;
            text = null;
            Debug.LogError($"[BlitSetup] Rejected Windows 2021 input ({e.GetType().Name}): {e.Message}");
            return null;
        }
    }

    private static byte[] ReadSource(string path)
    {
        using var file = File.OpenRead(path);
        long length = file.Length;
        if (length <= 0 || length > new BundleConversionOptions().MaximumInputBytes)
            throw new InvalidDataException("Bundle length outside the converter's input limit");
        var bytes = new byte[(int)length];
        for (int at = 0; at < bytes.Length;)
        {
            int count = file.Read(bytes, at, bytes.Length - at);
            if (count <= 0) throw new EndOfStreamException("Truncated Windows 2021 bundle");
            at += count;
        }
        return bytes;
    }

    // A chart and the transparent pass cannot both own the same shader global. Check once per load.
    private static void CheckOwnership(CustomBeatmapData data, string[] textures, string[] sizes, StereoBlitResult plan)
    {
        void Check(object? id)
        {
            if (id is string name && (Array.IndexOf(textures, name) >= 0 || Array.IndexOf(sizes, name) >= 0 ||
                (plan.RequiredInputs & StereoRenderingInputs.FullscreenCamera) != 0 && name == StereoBlitResult.FullscreenCameraBuffer ||
                plan.DirectionalLighting != null && (name == plan.DirectionalLighting.BindingName || name == StereoDirectionalLightingRequirement.ColorParameter || plan.DirectionalLighting.OwnsPunctualInput(name))))
                throw new InvalidDataException($"Chart already writes reserved global [{name}]");
        }
        foreach (CustomEventData evt in data.customEventDatas)
        {
            var custom = evt.customData;
            switch (evt.eventType)
            {
                case DECLARE_TEXTURE:
                    Check(custom.Get<object>(ID_FIELD));
                    break;
                case DECLARE_CULLING_TEXTURE:
                    Check(custom.Get<object>(TEXTURE));
                    Check(custom.Get<object>(DEPTH_TEXTURE));
                    break;
                case SET_GLOBAL_PROPERTY:
                    if (custom.Get<List<object>>(PROPERTIES) is { } globals)
                        foreach (object property in globals)
                            if (property is CustomData item) Check(item.Get<object>(ID_FIELD));
                    break;
            }
        }
    }

    private static AssetBundle? LoadChecked(string path, uint crc, CustomBeatmapData data, out LegacySceneInputs? inputs,
        out PackedFullscreen? packed, out LegacyTextMaterials? text)
    {
        inputs = null;
        packed = null;
        text = null;
        if (!XRSettings.enabled || XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.SinglePassInstanced ||
            SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
            return AssetBundle.LoadFromFile(path, crc);
        var draws = new List<StereoBlit>();
        var known = new HashSet<(string, int)>();
        foreach (CustomEventData evt in data.customEventDatas)
        {
            if (evt.eventType != APPLY_POST_PROCESSING) continue;
            var material = evt.customData.Get<string?>(ASSET);
            if (string.IsNullOrEmpty(material)) continue;
            int pass = Math.Max(0, evt.customData.Get<int?>(PASS) ?? 0);
            if (known.Add((material!, pass))) draws.Add(new StereoBlit(material!, pass, "_MainTex"));
        }
        byte[] source = ReadSource(path);
        var target = Target.Value;
        bool stockUrp = target != null && Application.version == "1.47.0_38915";
        var converted = PrepareChart(data, draws, source, crc, PackedFullscreen.Supported, target!, stockUrp, stockUrp ? AvailableRepairs() : StereoProgramRepairs.None);
        if (converted.InputBlocker != null)
            throw new InvalidDataException(converted.InputBlocker);
        if (converted.SceneColorBlocker != null)
        {
            Debug.LogWarning("[BlitSetup] Cannot supply this camera capture: " + converted.SceneColorBlocker);
            return null;
        }
        byte[] input = converted.BundleBytes ?? source;
        uint resultCrc = converted.BundleBytes == null ? crc : BundleContentChecksum.ComputeCrc32(input);
        if (resultCrc == 0) throw new InvalidDataException("Cannot validate a zero-CRC conversion");
        var names = converted.OpaqueColorBindings;
        if (names.Length != 0 || (converted.RequiredInputs & ~StereoRenderingInputs.NativeBloomFog) != StereoRenderingInputs.None)
        {
            CheckOwnership(data, names, converted.OpaqueTexelSizeBindings, converted);
            inputs = new LegacySceneInputs(converted);
        }
        for (int i = 0; i < draws.Count; ++i)
        {
            var arrays = converted.PackedArrays[i];
            if (arrays.SourceAlias == null) continue;
            (packed ??= new PackedFullscreen()).Add(draws[i].Material, arrays);
        }

        // Resolve host shaders before this bundle can introduce namesakes.
        if (converted.RemappedFontMaterialTypes != 0) text = new LegacyTextMaterials();
        AssetBundle loaded = converted.BundleBytes == null ? AssetBundle.LoadFromFile(path, crc) :
            AssetBundle.LoadFromMemory(input, resultCrc);
        if (loaded == null)
        {
            inputs = null;
            packed = null;
            text = null;
        }
        else if (converted.ApproximatedSpriteBlend)
            Debug.Log("[BSLOP] Vivify degraded: anonymous sprite background uses destination blending.");
        if (loaded != null) Debug.Log($"[BSLOP] Vivify source={crc} result={resultCrc} bytes={input.Length} inputs={(int)converted.RequiredInputs} captures={names.Length}" +
            $" eyes={converted.RepairedEyeShaders} layers={converted.LayerParityPrograms} bounds={converted.BoundedCameraPrograms} topology={converted.PointTopologyPrograms} physical={converted.PhysicalEyeCameraPrograms} implicitGlobals={converted.PreservedGlobalPasses}");
        return loaded!;
    }

    // The verified player and Vivify have no external light-volume service. Reject
    // evidence of another owner before preparing a private copy for this chart.
    private static bool NoLightVolumeGlobals() =>
        Shader.GetGlobalFloat("_UdonLightVolumeEnabled") == 0f &&
        Shader.GetGlobalFloat("_UdonLightVolumeCount") == 0f &&
        Shader.GetGlobalFloat("_UdonLightVolumeAdditiveCount") == 0f &&
        Shader.GetGlobalFloat("_UdonLightVolumeOcclusionCount") == 0f &&
        Shader.GetGlobalFloat("_UdonPointLightVolumeCount") == 0f &&
        Shader.GetGlobalFloat("_UdonPointLightVolumeCubeCount") == 0f &&
        Shader.GetGlobalTexture("_UdonLightVolume") == null &&
        Shader.GetGlobalTexture("_UdonPointLightVolumeTexture") == null;

    // These are load-time contracts for the pinned player. Another host that
    // supplies legacy keywords, scripts or shader globals must leave those flags off.
    private static StereoProgramRepairs AvailableRepairs()
    {
        var repairs = StereoProgramRepairs.UrpEnvironmentColor | StereoProgramRepairs.SpriteDestinationBlend;
        if (NoLightVolumeGlobals()) repairs |= StereoProgramRepairs.DisableUnprovidedLightVolumes;
        if (!Shader.IsKeywordEnabled("VERTEXLIGHT_ON")) repairs |= StereoProgramRepairs.DirectionalVertexLighting;
        if (!QualitySettings.softParticles && !Shader.IsKeywordEnabled("SOFTPARTICLES_ON"))
            repairs |= StereoProgramRepairs.InactiveSoftParticles;
        if (!File.Exists(Path.Combine(Application.dataPath, "Managed", "Assembly-CSharp.dll")))
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (string.Equals(assembly.GetName().Name, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase)) return repairs;
            repairs |= StereoProgramRepairs.MissingDefaultScriptAssembly;
        }
        return repairs;
    }

    // Scan every event, including future changes to individual materials and
    // shared state. A conflicting writer removes only the affected optional path.
    private static (bool StockBloom, bool NativeDepth, StereoProgramRepairs Repairs)
        ChartInputs(CustomBeatmapData data, bool stockUrp, StereoProgramRepairs repairs, string[]? spriteControls = null)
    {
        bool stockBloom = true, nativeDepth = stockUrp;
        if (!stockUrp) repairs = StereoProgramRepairs.None;
        void UnknownWriter()
        {
            nativeDepth = false;
            repairs = StereoProgramRepairs.None;
        }
        void Check(object? id, bool checkBloom = true)
        {
            if (id is not string name || name.Length == 0 || name.IndexOf('\0') >= 0)
            {
                UnknownWriter();
                return;
            }
            if (stockBloom && checkBloom && StereoBlitResult.IsBloomFogInput(name)) stockBloom = false;
            if (nativeDepth && StereoBlitResult.IsNativeTransparentDepthInput(name)) nativeDepth = false;
            if (repairs == StereoProgramRepairs.None) return;
            if (StereoBlitResult.IsLightVolumeInput(name)) repairs &= ~StereoProgramRepairs.DisableUnprovidedLightVolumes;
            if (name == "unity_IndirectSpecColor" || name == "_GlossyEnvironmentColor") repairs &= ~StereoProgramRepairs.UrpEnvironmentColor;
            if (name == "VERTEXLIGHT_ON" || name == "unity_LightColor") repairs &= ~StereoProgramRepairs.DirectionalVertexLighting;
            if (name == "SOFTPARTICLES_ON") repairs &= ~StereoProgramRepairs.InactiveSoftParticles;
            if (spriteControls != null && Array.IndexOf(spriteControls, name) >= 0)
                repairs &= ~StereoProgramRepairs.SpriteDestinationBlend;
        }

        foreach (CustomEventData evt in data.customEventDatas)
        {
            if (!stockBloom && !nativeDepth && repairs == StereoProgramRepairs.None) break;
            var custom = evt.customData;
            switch (evt.eventType)
            {
                case SET_RENDERING_SETTINGS:
                    // A later keyframe can invalidate the non-soft-only stereo selection.
                    if ((repairs & StereoProgramRepairs.InactiveSoftParticles) != 0 &&
                        custom.Get<object>(QUALITY_SETTINGS) is { } quality &&
                        (quality is not CustomData settings || settings.Get<object>(nameof(QualitySettings.softParticles)) != null))
                        repairs &= ~StereoProgramRepairs.InactiveSoftParticles;
                    break;
                case DECLARE_TEXTURE:
                    Check(custom.Get<object>(ID_FIELD));
                    break;
                case DECLARE_CULLING_TEXTURE:
                    stockBloom = false;
                    if (custom.Get<object>(TEXTURE) is { } color) Check(color);
                    if (custom.Get<object>(DEPTH_TEXTURE) is { } depth) Check(depth);
                    break;
                case SET_MATERIAL_PROPERTY:
                case SET_GLOBAL_PROPERTY:
                case APPLY_POST_PROCESSING:
                    // Blit can animate shared materials. Its property list is optional.
                    bool blit = evt.eventType == APPLY_POST_PROCESSING;
                    if (blit && !nativeDepth && repairs == StereoProgramRepairs.None) break;
                    // Preserve the existing typed read (including invalid casts) for bloom.
                    var values = stockBloom && !blit ? custom.Get<List<object>>(PROPERTIES) : custom.Get<object>(PROPERTIES);
                    if (values == null && blit) break;
                    if (values is List<object> properties)
                        foreach (object property in properties)
                        {
                            Check((property as CustomData)?.Get<object>(ID_FIELD), !blit);
                            if (!stockBloom && !nativeDepth && repairs == StereoProgramRepairs.None) break;
                        }
                    else UnknownWriter();
                    break;
            }
        }
        return (stockBloom, nativeDepth, repairs);
    }

    private static StereoBlitResult PrepareChart(CustomBeatmapData data, List<StereoBlit> draws, byte[] source,
        uint crc, bool supportsPacked, MissingAuxiliaryShadowProfile target, bool stockUrp, StereoProgramRepairs availableRepairs)
    {
        var inputs = StereoRenderingInputs.FullscreenCamera | StereoRenderingInputs.DirectionalLighting | StereoRenderingInputs.PunctualLighting;
        var policy = ChartInputs(data, stockUrp, availableRepairs);
        if (policy.StockBloom) inputs |= StereoRenderingInputs.NativeBloomFog;
        if (policy.NativeDepth) inputs |= StereoRenderingInputs.NativeTransparentDepth;
        var repairs = StereoProgramRepairs.LayerParity | StereoProgramRepairs.CameraArrayBounds | StereoProgramRepairs.PointTopology |
            StereoProgramRepairs.PreferPhysicalCameraEye | StereoProgramRepairs.UnlitForwardBase | StereoProgramRepairs.RangeRelativeFalloff |
            StereoProgramRepairs.NativeForwardVariants | StereoProgramRepairs.PreserveUnlitGlobals;
        if (stockUrp) repairs |= StereoProgramRepairs.LegacyTextMeshProMaterial | StereoProgramRepairs.NativeParticlePasses;
        repairs |= policy.Repairs;
        StereoBlitResult Convert(string[]? approved) => BundleConverter.PrepareStereoRenderingWithRepairs(
            source, draws, target, inputs, repairs, repairStaticEyes: true, sharedViewport: true,
            deferOpaqueReaders: true, expectedContentCrc32: crc, approvedPackedHistories: approved);

        StereoBlitResult Prepare(string[]? approved)
        {
            var plan = Convert(approved);
            // Only the matched programs reveal which properties control blend and opacity.
            // Reject later writes too, once while loading, before Unity sees the bytes.
            const StereoProgramRepairs blend = StereoProgramRepairs.SpriteDestinationBlend;
            if (!plan.ApproximatedSpriteBlend || plan.SceneColorBlocker != null || plan.InputBlocker != null ||
                (ChartInputs(data, stockUrp, blend, plan.SpriteBlendControls).Repairs & blend) != 0) return plan;
            repairs &= ~blend;
            return Convert(approved);
        }

        if (!supportsPacked || draws.Count == 0 || !PackedFullscreen.TryChart(data, out var chart, out var histories))
            return Prepare(null);

        for (int i = 0; i < draws.Count; ++i)
        {
            var draw = draws[i];
            if (draw.Pass == 0 && PackedFullscreen.CanOwnMaterial(chart, draw.Material))
                draws[i] = new StereoBlit(draw.Material, draw.Pass, draw.Source, bindPackedArrayAliases: true);
        }

        var result = Prepare(histories);
        if (result.InputBlocker != null || result.SceneColorBlocker != null) return result;

        // The shader tells us which declared texture it really reads. On an ordering conflict
        // re-plan only the unproved requests from the original archive, before loading anything.
        bool retry = false;
        for (int i = 0; i < draws.Count; ++i)
        {
            var draw = draws[i];
            var history = result.PackedArrays[i].HistoryBinding;
            if (history == null || PackedFullscreen.HasOrderedProducer(chart, draw.Material, history)) continue;
            draws[i] = new StereoBlit(draw.Material, draw.Pass, draw.Source);
            retry = true;
        }
        return retry ? Prepare(histories) : result;
    }
}
