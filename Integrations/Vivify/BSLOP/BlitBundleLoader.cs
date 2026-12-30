using System;
using System.Collections.Generic;
using System.IO;
using CustomJSONData.CustomBeatmap;
using Heck;
using ShaderConversion;
using ShaderConversion.URP;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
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
    // Binding conflicts are fatal. Return whether the chart also preserves receiver layers.
    private static bool CheckOwnership(CustomBeatmapData data, string[] textures, string[] sizes, StereoBlitResult plan)
    {
        bool stableLayers = true;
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
            // Vivify temporarily moves tracked renderers to its culling layer.
            // A private bank fixed at preload can no longer follow such a receiver.
            if (stableLayers && plan.DirectionalLighting is { LayeredDirectionalMask: not 0 } &&
                evt.eventType is DECLARE_CULLING_TEXTURE or SET_CAMERA_PROPERTY &&
                custom.Get<object>(PROPERTIES) is CustomData camera && camera.ContainsKey(CULLING))
                stableLayers = false;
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
        return stableLayers;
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
        var requested = StereoRenderingInputs.None;
        foreach (CustomEventData evt in data.customEventDatas)
        {
            requested |= CameraRequest(evt);
            if (evt.eventType != APPLY_POST_PROCESSING) continue;
            var material = evt.customData.Get<string?>(ASSET);
            if (string.IsNullOrEmpty(material)) continue;
            int pass = Math.Max(0, evt.customData.Get<int?>(PASS) ?? 0);
            if (known.Add((material!, pass))) draws.Add(new StereoBlit(material!, pass, "_MainTex"));
        }
        byte[] source = ReadSource(path);
        var target = Target.Value;
        bool stockUrp = target != null && Application.version == "1.47.0_38915";
        string captureHost = "unused";
        int particleLayers = 0;
        bool checkParticles = stockUrp && LegacySceneInputs.SupportsParticleColor;
        var opaqueCapture = stockUrp && (requested != StereoRenderingInputs.None || checkParticles)
            ? FindCaptureMasks(out captureHost, out particleLayers) : null;
        if (!opaqueCapture.HasValue) requested = StereoRenderingInputs.None;
        else if (checkParticles && particleLayers != 0) requested |= StereoRenderingInputs.TransparentParticleColor;
        Shader? normalsShader = null;
        if ((requested & StereoRenderingInputs.FullscreenDepthNormals) != 0)
        {
            normalsShader = Shader.Find(StereoSceneInputs.DepthNormalsShader);
            if (normalsShader == null || !normalsShader.isSupported || normalsShader.passCount != 1)
                requested &= ~StereoRenderingInputs.FullscreenDepthNormals;
        }
        var converted = PrepareChartCore(data, draws, source, crc, PackedFullscreen.Supported, target!, stockUrp,
            stockUrp ? AvailableRepairs() : StereoProgramRepairs.None, requested, out bool automaticLighting);
        if (converted.InputBlocker != null)
            throw new InvalidDataException(converted.InputBlocker);
        if (converted.SceneColorBlocker != null)
        {
            Debug.LogWarning("[BlitSetup] Cannot supply this camera capture: " + converted.SceneColorBlocker);
            return null;
        }
        var names = converted.OpaqueColorBindings;
        if (names.Length != 0 || converted.CameraBlendMaterials.Length != 0 || (converted.RequiredInputs & ~StereoRenderingInputs.NativeBloomFog) != StereoRenderingInputs.None)
        {
            bool stableLayers = CheckOwnership(data, names, converted.OpaqueTexelSizeBindings, converted);
            inputs = new LegacySceneInputs(converted, automaticLighting, opaqueCapture, particleLayers, stableLayers, normalsShader);
        }
        for (int i = 0; i < draws.Count; ++i)
        {
            var arrays = converted.PackedArrays[i];
            if (arrays.SourceAlias == null) continue;
            (packed ??= new PackedFullscreen()).Add(draws[i].Material, arrays);
        }

        // Resolve host shaders before this bundle can introduce namesakes.
        if (converted.RemappedFontMaterialTypes != 0 || converted.RetargetedTextShaders != 0) text = new LegacyTextMaterials();
        // The chart CRC belongs to the original bytes. Preparation checks them and
        // verifies any rewritten archive. Hand Unity that exact image without reopening the file.
        byte[] input = converted.BundleBytes ?? source;
        AssetBundle loaded = AssetBundle.LoadFromMemory(input);
        if (loaded == null)
        {
            inputs = null;
            packed = null;
            text = null;
        }
        else if (converted.ApproximatedSpriteBlend)
            Debug.Log("[BSLOP] Vivify degraded: anonymous sprite background uses destination blending.");
        if (loaded != null && converted.FullscreenDepthMaterials.Length != 0)
            Debug.Log($"[BSLOP] Vivify degraded: {converted.FullscreenDepthMaterials.Length} fullscreen materials use opaque caster depth.");
        if (loaded != null && converted.FullscreenDepthNormalsReaders.Length != 0)
            Debug.Log($"[BSLOP] Vivify degraded: {converted.FullscreenDepthNormalsReaders.Length} fullscreen passes use packed opaque depth normals.");
        if (loaded != null && converted.CameraBlendMaterials.Length != 0)
            Debug.Log("[BSLOP] Vivify degraded: isolated fullscreen blends can use current camera color as their background.");
        if (loaded != null && converted.OrderedEnclosingSky)
            Debug.Log("[BSLOP] Vivify degraded: one opaque sky shell sorts before its fading sibling.");
        if (loaded != null && converted.DirectionalLighting?.UnshadowedMeshShaders > 0)
            Debug.Log($"[BSLOP] Vivify degraded: {converted.DirectionalLighting.UnshadowedMeshShaders} mesh shaders use their unshadowed variant.");
        if (loaded != null && converted.DirectionalLighting?.PerObjectLightShaders > 0)
            Debug.Log("[BSLOP] Vivify degraded: local lighting uses Unity's first four per-object slots. Directional lights can consume slots.");
        if (loaded != null && converted.TransparentParticleBinding != null)
            Debug.Log($"[BSLOP] Vivify degraded: particles sample {converted.TransparentParticleBinding} after ordinary transparents. In-queue order may differ.");
        if (loaded != null && converted.DrawBeforeOpaqueCopy)
            Debug.Log("[BSLOP] Vivify degraded: refraction includes a transparent background at opaque-copy resolution. Overlapping and later draws may differ.");
        if (loaded != null && (converted.RequiredInputs & StereoRenderingInputs.OpaqueCaptureOrder) != 0)
            Debug.Log("[BSLOP] Vivify degraded: glass and foreground draw after the opaque copy. Later readers share that earlier image.");
        if (loaded != null && converted.DeferredForegroundMaterials != 0)
            Debug.Log($"[BSLOP] Foreground materials moved after deferred scene color: {converted.DeferredForegroundMaterials}.");
        if (loaded != null && converted.BoundedTrailMaterials != 0)
            Debug.Log("[BSLOP] Vivify degraded: an out-of-range particle trail uses render queue 5000.");
        if (loaded != null && converted.NonEmissiveTextShaders != 0)
            Debug.Log($"[BSLOP] Vivify degraded: {converted.NonEmissiveTextShaders} text shaders use non-emissive bloom alpha.");
        if (loaded != null && converted.OrderedLightRecordEmitters > 0)
            Debug.Log($"[BSLOP] Ordered light-record emitters={converted.OrderedLightRecordEmitters}.");
        if (loaded != null && converted.RemappedLayerObjects != 0)
            Debug.Log($"[BSLOP] Vivify dedicated layer remap objects={converted.RemappedLayerObjects}");
        if (loaded != null) Debug.Log($"[BSLOP] Vivify source={crc} load={(converted.BundleBytes == null ? "original" : "converted")} bytes={input.Length} inputs={(int)converted.RequiredInputs} captures={names.Length}" +
            $" eyes={converted.RepairedEyeShaders} layers={converted.LayerParityPrograms} bounds={converted.BoundedCameraPrograms} topology={converted.PointTopologyPrograms} physical={converted.PhysicalEyeCameraPrograms} implicitGlobals={converted.PreservedGlobalPasses} text={converted.RetargetedTextShaders}" +
            $" indexed={converted.DirectionalLighting?.PerObjectLightShaders ?? 0} indexedBillboards={converted.DirectionalLighting?.PerObjectBillboardLightShaders ?? 0} opaqueCaptureHost=[{captureHost}]");
        return loaded!;
    }

    private static StereoRenderingInputs CameraRequest(CustomEventData evt)
    {
        if (evt.eventType == ASSIGN_OBJECT_PREFAB) return StereoRenderingInputs.OpaqueCaptureOrder;
        if (evt.eventType == SET_CAMERA_PROPERTY &&
            (evt.customData.Get<object>(ID_FIELD) ?? CAMERA_TARGET) as string == CAMERA_TARGET &&
            evt.customData.Get<object>(PROPERTIES) is CustomData values &&
            values.Get<object>(CAMERA_DEPTH_TEXTURE_MODE) is List<object> flags &&
            flags.Contains(nameof(DepthTextureMode.DepthNormals))) return StereoRenderingInputs.FullscreenDepthNormals;
        return StereoRenderingInputs.None;
    }

    private static int? FindCaptureMasks(out string status, out int particleLayers)
    {
        particleLayers = 0;
        status = "no active URP asset";
        if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp) return null;
        UniversalRenderer? renderer = null;
        int cullingLayers = 0, cameraCount = 0;
        foreach (var active in Camera.allCameras)
        {
            if (active.cullingMask == 0) continue;
            if (active.cameraType != CameraType.Game || !active.stereoEnabled || active.targetTexture != null ||
                !active.TryGetComponent<MainEffectController>(out _) ||
                !active.TryGetComponent<UniversalAdditionalCameraData>(out var cameraData) ||
                cameraData.renderType != CameraRenderType.Base || !cameraData.allowXRRendering ||
                cameraData.scriptableRenderer is not UniversalRenderer cameraRenderer || cameraData.cameraStack is not { Count: 0 })
            {
                status = $"unsupported camera configuration ({active.name})";
                return null;
            }
            if (renderer != null && !ReferenceEquals(renderer, cameraRenderer))
            {
                status = "active cameras use different renderers";
                return null;
            }
            renderer = cameraRenderer;
            cullingLayers |= active.cullingMask;
            ++cameraCount;
        }
        status = "no active gameplay camera";
        if (renderer == null) return null;

        // Match the effective camera renderer to its data, including camera renderer overrides.
        status = "unsupported camera renderer";
        var renderers = urp.renderers;
        var rendererData = urp.rendererDataList;
        if (renderers.Length != rendererData.Length) return null;
        for (int i = 0; i < renderers.Length; ++i)
        {
            if (!ReferenceEquals(renderers[i], renderer)) continue;
            if (rendererData[i] is not UniversalRendererData data || data == null ||
                data.renderingMode is not (RenderingMode.Forward or RenderingMode.ForwardPlus) ||
                data.defaultStencilState is not { overrideStencilState: false }) return null;
            int layers = data.opaqueLayerMask;
            if ((layers & cullingLayers) == 0) return null;
            // Realtime probes use separate views outside the stereo alias interval.
            foreach (var probe in UnityEngine.Object.FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None))
                if (probe.mode == ReflectionProbeMode.Realtime && (probe.cullingMask & layers) != 0)
                {
                    status = $"realtime reflection probe {probe.name}";
                    return null;
                }
            foreach (var feature in data.rendererFeatures)
                if (feature is MainEffectRendererFeature && feature.isActive)
                {
                    particleLayers = data.transparentLayerMask;
                    status = $"{cameraCount} cameras sharing opaque layers 0x{layers:X8}";
                    return layers;
                }
            return null;
        }
        return null;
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
        var repairs = StereoProgramRepairs.UrpEnvironmentColor | StereoProgramRepairs.SpriteDestinationBlend |
            StereoProgramRepairs.NonEmissiveText;
        if (NoLightVolumeGlobals()) repairs |= StereoProgramRepairs.DisableUnprovidedLightVolumes;
        if (!Shader.IsKeywordEnabled("VERTEXLIGHT_ON"))
        {
            repairs |= StereoProgramRepairs.DirectionalVertexLighting;
            if (QualitySettings.pixelLightCount == 0 && LegacySceneInputs.SupportsLocalIndices)
                repairs |= StereoProgramRepairs.PerObjectFragmentLights;
        }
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
    private static (bool StockBloom, StereoRenderingInputs Optional, StereoProgramRepairs Repairs, bool AutomaticLighting,
        List<string>? Skyboxes)
        ChartInputs(CustomBeatmapData data, bool stockUrp, StereoProgramRepairs repairs, string[]? spriteControls = null,
            HashSet<string>? foreground = null, bool collectSkyboxes = false, StereoRenderingInputs cameras = StereoRenderingInputs.None)
    {
        List<string>? skyboxes = null;
        bool stockBloom = true;
        bool automaticLighting = stockUrp;
        float depthFrom = float.PositiveInfinity, firstBlit = float.PositiveInfinity;
        bool otherDepthMode = false;
        const StereoRenderingInputs depthInputs = StereoRenderingInputs.NativeTransparentDepth | StereoRenderingInputs.OpaqueDepthPrepass;
        var optional = stockUrp ? cameras | depthInputs | StereoRenderingInputs.ProjectedSpotCookie |
            StereoRenderingInputs.LayeredSceneColor | StereoRenderingInputs.OffscreenLighting |
            StereoRenderingInputs.OffscreenSelfSampling | StereoRenderingInputs.ReflectionLighting : StereoRenderingInputs.None;
        if (!stockUrp) repairs = StereoProgramRepairs.None;
        void UnknownWriter()
        {
            foreground?.Clear();
            foreground = null;
            optional = StereoRenderingInputs.None;
            repairs = StereoProgramRepairs.None;
            automaticLighting = false;
        }
        void Check(object? id, bool checkBloom = true)
        {
            if (id is not string name || name.Length == 0 || name.IndexOf('\0') >= 0)
            {
                UnknownWriter();
                return;
            }
            if (stockBloom && checkBloom && (name == "ENABLE_BLOOM_FOG" || StereoBlitResult.IsBloomFogInput(name))) stockBloom = false;
            if (StereoBlitResult.IsNativeTransparentDepthInput(name)) optional &= ~depthInputs;
            if (name is StereoSceneInputs.DepthNormalsBinding or StereoSceneInputs.DepthNormalsTexelSize)
                optional &= ~StereoRenderingInputs.FullscreenDepthNormals;
            if (StereoDirectionalLightingRequirement.IsProjectedSpotInput(name)) optional &= ~StereoRenderingInputs.ProjectedSpotCookie;
            if (name == StereoBlitResult.OpaqueDepthTexture || name == StereoBlitResult.OpaqueDepthTexture + "_TexelSize")
                optional &= ~StereoRenderingInputs.OpaqueDepthPrepass;
            if (repairs == StereoProgramRepairs.None) return;
            if (StereoBlitResult.IsLightVolumeInput(name)) repairs &= ~StereoProgramRepairs.DisableUnprovidedLightVolumes;
            if (name == "unity_IndirectSpecColor" || name == "_GlossyEnvironmentColor") repairs &= ~StereoProgramRepairs.UrpEnvironmentColor;
            if (name == "VERTEXLIGHT_ON" || name == "unity_LightColor")
                repairs &= ~(StereoProgramRepairs.DirectionalVertexLighting | StereoProgramRepairs.PerObjectFragmentLights);
            if (name == "SOFTPARTICLES_ON") repairs &= ~StereoProgramRepairs.InactiveSoftParticles;
            if (spriteControls != null && Array.IndexOf(spriteControls, name) >= 0)
                repairs &= ~StereoProgramRepairs.SpriteDestinationBlend;
        }

        foreach (CustomEventData evt in data.customEventDatas)
        {
            if (!automaticLighting && !stockBloom &&
                optional == StereoRenderingInputs.None && repairs == StereoProgramRepairs.None)
            {
                if (!collectSkyboxes) break;
                if (evt.eventType != SET_RENDERING_SETTINGS) continue;
            }
            var custom = evt.customData;
            switch (evt.eventType)
            {
                case ASSIGN_OBJECT_PREFAB:
                    optional &= ~StereoRenderingInputs.LayeredSceneColor;
                    if (foreground != null && custom.Get<object>(SABER_PREFAB) is CustomData saber &&
                        saber.Get<object>(ASSET) is string address && address.Length > 0)
                        foreground.Add(address);
                    break;
                case SET_CAMERA_PROPERTY:
                    optional &= ~StereoRenderingInputs.LayeredSceneColor;
                    if ((custom.Get<object>(ID_FIELD) ?? CAMERA_TARGET) as string != CAMERA_TARGET ||
                        custom.Get<object>(PROPERTIES) is not CustomData captureCamera || captureCamera.ContainsKey(CULLING))
                        optional &= ~StereoRenderingInputs.OpaqueCaptureOrder;
                    if ((custom.Get<object>(ID_FIELD) ?? CAMERA_TARGET) is string id && id == CAMERA_TARGET &&
                        custom.Get<object>(PROPERTIES) is CustomData props && props.ContainsKey(CAMERA_DEPTH_TEXTURE_MODE))
                    {
                        if (props.Get<object>(CAMERA_DEPTH_TEXTURE_MODE) is List<object> { Count: 1 } flags &&
                            flags[0] is nameof(DepthTextureMode.Depth))
                            depthFrom = Math.Min(depthFrom, evt.time);
                        else otherDepthMode = true;
                    }
                    repairs &= ~StereoProgramRepairs.NonEmissiveText;
                    if (stockBloom && (custom.Get<object>(PROPERTIES) is not CustomData camera ||
                        camera.ContainsKey(BLOOMPREPASS) && camera.Get<object>(BLOOMPREPASS) is not true))
                        stockBloom = false;
                    break;
                case SET_RENDERING_SETTINGS:
                    optional &= ~StereoRenderingInputs.LayeredSceneColor;
                    var render = custom.Get<object>(RENDER_SETTINGS) as CustomData;
                    if (collectSkyboxes && render?.Get<object>(nameof(RenderSettings.skybox)) is string skybox && skybox.Length != 0)
                        (skyboxes ??= new List<string>()).Add(skybox);
                    // Even a later explicit sun assignment takes precedence over automatic light selection.
                    if (automaticLighting && custom.ContainsKey(RENDER_SETTINGS) &&
                        (render == null || render.ContainsKey(nameof(RenderSettings.sun))))
                        automaticLighting = false;
                    // A future pixel-light budget needs the separate additive passes.
                    if (custom.ContainsKey(QUALITY_SETTINGS))
                    {
                        var settings = custom.Get<object>(QUALITY_SETTINGS) as CustomData;
                        if (settings == null || settings.ContainsKey(nameof(QualitySettings.pixelLightCount)))
                            repairs &= ~StereoProgramRepairs.PerObjectFragmentLights;
                        if (settings == null || settings.Get<object>(nameof(QualitySettings.softParticles)) != null)
                            repairs &= ~StereoProgramRepairs.InactiveSoftParticles;
                        if (settings == null || settings.ContainsKey(nameof(QualitySettings.realtimeReflectionProbes)))
                            optional &= ~StereoRenderingInputs.OpaqueCaptureOrder;
                    }
                    break;
                case DECLARE_TEXTURE:
                    repairs &= ~StereoProgramRepairs.NonEmissiveText;
                    Check(custom.Get<object>(ID_FIELD));
                    break;
                case DECLARE_CULLING_TEXTURE:
                    optional &= ~StereoRenderingInputs.OpaqueCaptureOrder;
                    // CreateCamera can write through the same property manager as SetCameraProperty.
                    if (custom.Get<object>(ID_FIELD) as string == CAMERA_TARGET) otherDepthMode = true;
                    optional &= ~StereoRenderingInputs.LayeredSceneColor;
                    stockBloom = false;
                    if (custom.Get<object>(TEXTURE) is { } color) Check(color);
                    if (custom.Get<object>(DEPTH_TEXTURE) is { } depth) Check(depth);
                    break;
                case SET_MATERIAL_PROPERTY:
                case SET_GLOBAL_PROPERTY:
                case APPLY_POST_PROCESSING:
                    // Blit can animate shared materials. Its property list is optional.
                    bool blit = evt.eventType == APPLY_POST_PROCESSING;
                    if (blit)
                    {
                        firstBlit = Math.Min(firstBlit, evt.time);
                        // A chart effect between opaque draws and the color copy can observe the split.
                        if ((optional & StereoRenderingInputs.OpaqueCaptureOrder) != 0 &&
                            custom.GetStringToEnum<PostProcessingOrder?>(ORDER) is PostProcessingOrder.AfterOpaque
                                or PostProcessingOrder.BeforeSkybox or PostProcessingOrder.AfterSkybox or PostProcessingOrder.BeforeAlpha)
                            optional &= ~StereoRenderingInputs.OpaqueCaptureOrder;
                    }
                    // Only the stock bloom path owns alpha for this approximation.
                    // Dynamic material state and intermediate targets can use opacity.
                    if (!blit || custom.ContainsKey(SOURCE) || custom.ContainsKey(DESTINATION) || custom.ContainsKey(ORDER))
                        repairs &= ~StereoProgramRepairs.NonEmissiveText;
                    if (blit && optional == StereoRenderingInputs.None && repairs == StereoProgramRepairs.None) break;
                    // Preserve the existing typed read (including invalid casts) for bloom.
                    var values = stockBloom && !blit ? custom.Get<List<object>>(PROPERTIES) : custom.Get<object>(PROPERTIES);
                    if (values == null && blit) break;
                    if (values is List<object> properties)
                        foreach (object property in properties)
                        {
                            Check((property as CustomData)?.Get<object>(ID_FIELD), !blit);
                            if (!stockBloom && optional == StereoRenderingInputs.None && repairs == StereoProgramRepairs.None) break;
                        }
                    else UnknownWriter();
                    break;
            }
        }
        if ((optional & StereoRenderingInputs.OpaqueDepthPrepass) != 0 && !otherDepthMode &&
            firstBlit < float.PositiveInfinity && depthFrom <= firstBlit)
            optional |= StereoRenderingInputs.FullscreenOpaqueDepth;
        if (foreground?.Count > 0) ExcludeSharedPrefabs(data, foreground);
        if (!stockBloom) repairs &= ~StereoProgramRepairs.NonEmissiveText;
        return (stockBloom, optional, repairs, automaticLighting, skyboxes);
    }

    // A material queue belongs to the prefab, including instances created before
    // the saber assignment. Only check charts which actually supply sabers.
    private static void ExcludeSharedPrefabs(CustomBeatmapData data, HashSet<string> foreground)
    {
        foreach (CustomEventData evt in data.customEventDatas)
        {
            if (evt.eventType == INSTANTIATE_PREFAB)
            {
                if (evt.customData.Get<object>(ASSET) is string address) foreground.Remove(address);
            }
            else if (evt.eventType == ASSIGN_OBJECT_PREFAB)
            {
                foreach (var pair in evt.customData)
                {
                    if (pair.Key == SABER_PREFAB || pair.Value is not CustomData role) continue;
                    if (role.Get<object>(ASSET) is string asset) foreground.Remove(asset);
                    if (role.Get<object>(DEBRIS_ASSET) is string debris) foreground.Remove(debris);
                    if (role.Get<object>(ANY_ASSET) is string any) foreground.Remove(any);
                }
            }
            if (foreground.Count == 0) break;
        }
    }

    // Ordered opaque draws may include note prefabs that the legacy queue fallback cannot move.
    private static HashSet<string>? AdditionalOpaqueForeground(CustomBeatmapData data)
    {
        var foreground = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var otherUses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CustomEventData evt in data.customEventDatas)
        {
            if (evt.eventType == INSTANTIATE_PREFAB)
            {
                if (evt.customData.Get<object>(ASSET) is not string address || address.Length == 0) return null;
                otherUses.Add(address);
                continue;
            }
            if (evt.eventType != ASSIGN_OBJECT_PREFAB) continue;
            foreach (var pair in evt.customData)
            {
                if (pair.Key == ASSIGN_PREFAB_LOAD_MODE) continue;
                if (pair.Value is not CustomData role) return null;
                switch (pair.Key)
                {
                    case NOTE_PREFAB:
                        AddAddress(foreground, role, ASSET);
                        AddAddress(foreground, role, DEBRIS_ASSET);
                        AddAddress(foreground, role, ANY_ASSET);
                        break;
                    case CHAIN_PREFAB:
                    case CHAIN_ELEMENT_PREFAB:
                        AddAddress(foreground, role, ASSET);
                        AddAddress(foreground, role, DEBRIS_ASSET);
                        break;
                    case BOMB_PREFAB:
                        AddAddress(foreground, role, ASSET);
                        break;
                    default:
                        AddAddress(otherUses, role, ASSET);
                        AddAddress(otherUses, role, DEBRIS_ASSET);
                        AddAddress(otherUses, role, ANY_ASSET);
                        break;
                }
            }
        }
        foreground.ExceptWith(otherUses);
        return foreground;
    }

    private static void AddAddress(HashSet<string> addresses, CustomData role, string field)
    {
        if (role.Get<object>(field) is string address && address.Length != 0) addresses.Add(address);
    }

    private static bool MayPool(CustomData custom, string prefab)
    {
        foreach (var pair in custom)
        {
            if (pair.Key == ASSIGN_PREFAB_LOAD_MODE) continue;
            if (pair.Value is not CustomData role || role.Get<object>(ASSET) as string == prefab ||
                role.Get<object>(DEBRIS_ASSET) as string == prefab || role.Get<object>(ANY_ASSET) as string == prefab ||
                role.Get<object>(SABER_TRAIL_ASSET) as string == prefab) return true;
        }
        return false;
    }

    // Only the chart can exclude another instance, a pooled owner or a track
    // driving the entire enclosure. The two shell materials are private to the bundle.
    private static bool StableSkyPrefab(CustomBeatmapData data, string prefab, float radius)
    {
        // Stock gameplay views near the unmodified stage origin only. Leave
        // small enclosures, authored cameras and moving rigs in their authored order.
        const float StageRadius = 16f;
        if (!(radius > StageRadius)) return false;
        bool found = false;
        foreach (CustomEventData evt in data.customEventDatas)
        {
            var custom = evt.customData;
            switch (evt.eventType)
            {
                case INSTANTIATE_PREFAB when custom.Get<object>(ASSET) as string == prefab:
                    if (found || evt.time != 0 || custom.Get<object>(ID_FIELD) is not string { Length: > 0 } ||
                        custom.Get<object>(HeckController.TRACK) is not (null or string)) return false;
                    foreach (var field in custom)
                        if (field.Key is not (ASSET or ID_FIELD or HeckController.TRACK)) return false;
                    found = true;
                    break;
                case ASSIGN_OBJECT_PREFAB when MayPool(custom, prefab):
                case DECLARE_CULLING_TEXTURE:
                case SET_CAMERA_PROPERTY:
                case SET_ANIMATOR_PROPERTY:
                case DESTROY_PREFAB:
                case "AnimateTrack":
                case "AssignTrackParent":
                case "AssignPlayerToTrack":
                    return false;
            }
        }
        return found;
    }

    private static bool SingleFeedbackWriter(CustomBeatmapData data, string prefab)
    {
        bool spawned = false;
        foreach (CustomEventData evt in data.customEventDatas)
        {
            if (evt.eventType == INSTANTIATE_PREFAB && evt.customData.Get<object>(ASSET) as string == prefab)
            {
                if (spawned) return false;
                spawned = true;
            }
            else if (evt.eventType == ASSIGN_OBJECT_PREFAB && MayPool(evt.customData, prefab)) return false;
        }
        return spawned;
    }

    // The converter proves which prefab contains the camera. Only the chart
    // can tell whether it spawns once, stays live and never enters a prefab pool.
    private static bool OwnsLightRecordCamera(CustomBeatmapData data, string prefab, int layer, long builtInMesh)
    {
        const long builtInQuad = 10210; // Single submesh in this player's unity default resources.
        if (layer != 1 || builtInMesh is not (0 or builtInQuad)) return false;
        string? owner = null;
        float start = 0;
        var retirements = new Dictionary<string, float>(StringComparer.Ordinal);
        HashSet<string>? textures = null;
        bool Retire(object? key, float time)
        {
            if (key is not string name || name.Length == 0 || retirements.ContainsKey(name)) return false;
            retirements.Add(name, time);
            return true;
        }

        foreach (CustomEventData evt in data.customEventDatas)
        {
            if (float.IsNaN(evt.time) || float.IsInfinity(evt.time)) return false;
            var custom = evt.customData;
            switch (evt.eventType)
            {
                case INSTANTIATE_PREFAB when custom.Get<object>(ASSET) as string == prefab:
                    // A track or transform override can move or collapse the clear mesh.
                    if (owner != null || evt.time > 0 || custom.Get<object>(ID_FIELD) is not string id || id.Length == 0 ||
                        custom.ContainsKey(HeckController.TRACK) || custom.ContainsKey(HeckController.SCALE) ||
                        custom.ContainsKey(HeckController.POSITION) || custom.ContainsKey(HeckController.LOCAL_POSITION) ||
                        custom.ContainsKey(HeckController.ROTATION) || custom.ContainsKey(HeckController.LOCAL_ROTATION)) return false;
                    owner = id;
                    start = evt.time;
                    break;
                case ASSIGN_OBJECT_PREFAB:
                    if (MayPool(custom, prefab)) return false;
                    break;
                case DECLARE_TEXTURE:
                    if (custom.Get<object>(ID_FIELD) is not string texture) return false;
                    (textures ??= new HashSet<string>(StringComparer.Ordinal)).Add(texture);
                    break;
                case DESTROY_PREFAB:
                    var key = custom.Get<object>(ID_FIELD);
                    if (key is List<object> ids)
                    {
                        foreach (var entry in ids)
                            if (!Retire(entry, evt.time)) return false;
                    }
                    else if (!Retire(key, evt.time)) return false;
                    break;
                case DECLARE_CULLING_TEXTURE:
                    return false;
                case SET_CAMERA_PROPERTY:
                    if (custom.Get<object>(PROPERTIES) is not CustomData properties || properties.ContainsKey(CULLING)) return false;
                    break;
            }
        }
        if (owner == null || textures?.Contains(owner) == true) return false;
        bool retired = retirements.TryGetValue(owner, out float end);
        // Same-time callbacks complete before the render. A teardown must cover
        // every potential receiver, even those declared before the camera.
        if (retired && end <= start) return false;
        foreach (CustomEventData evt in data.customEventDatas)
        {
            var custom = evt.customData;
            if (evt.eventType == INSTANTIATE_PREFAB)
            {
                string? id = custom.Get<object>(ID_FIELD) as string;
                if (evt.time < start || id == owner && custom.Get<object>(ASSET) as string != prefab) return false;
                // DestroyObject consumes a matching texture before a prefab. Each receiver
                // needs its own unambiguous destruction if the producer is removed.
                if (retired && (id == null || textures?.Contains(id) == true ||
                    !retirements.TryGetValue(id, out float until) || until <= evt.time || until > end)) return false;
                if (retired) retirements.Remove(id!);
            }
            else if (evt.eventType == SET_ANIMATOR_PROPERTY && custom.Get<object>(ID_FIELD) as string == owner)
                return false;
        }
        return true;
    }

    // Offline proof entry point: exercise the chart policy with the pinned host capability.
    private static StereoBlitResult PrepareChart(CustomBeatmapData data, List<StereoBlit> draws, byte[] source,
        uint crc, bool supportsPacked, MissingAuxiliaryShadowProfile target, bool stockUrp, StereoProgramRepairs availableRepairs,
        out bool automaticLighting)
    {
        var requested = stockUrp ? StereoRenderingInputs.TransparentParticleColor : StereoRenderingInputs.None;
        foreach (CustomEventData evt in data.customEventDatas) requested |= CameraRequest(evt);
        return PrepareChartCore(data, draws, source, crc, supportsPacked, target, stockUrp,
            availableRepairs, requested, out automaticLighting);
    }

    private static StereoBlitResult PrepareChartCore(CustomBeatmapData data, List<StereoBlit> draws, byte[] source,
        uint crc, bool supportsPacked, MissingAuxiliaryShadowProfile target, bool stockUrp, StereoProgramRepairs availableRepairs,
        StereoRenderingInputs cameras, out bool automaticLighting)
    {
        var inputs = StereoRenderingInputs.FullscreenCamera | StereoRenderingInputs.DirectionalLighting | StereoRenderingInputs.PunctualLighting;
        var foreground = stockUrp ? new HashSet<string>(StringComparer.Ordinal) : null;
        var policy = ChartInputs(data, stockUrp, availableRepairs, foreground: foreground, collectSkyboxes: stockUrp,
            cameras: cameras);
        automaticLighting = policy.AutomaticLighting;
        if (policy.StockBloom) inputs |= StereoRenderingInputs.NativeBloomFog;
        inputs |= policy.Optional;
        var repairs = StereoProgramRepairs.LayerParity | StereoProgramRepairs.CameraArrayBounds | StereoProgramRepairs.PointTopology |
            StereoProgramRepairs.PreferPhysicalCameraEye | StereoProgramRepairs.UnlitForwardBase | StereoProgramRepairs.RangeRelativeFalloff |
            StereoProgramRepairs.NativeForwardVariants | StereoProgramRepairs.PreserveUnlitGlobals;
        if (stockUrp) repairs |= StereoProgramRepairs.NativeParticlePasses |
            StereoProgramRepairs.NativeTessellatedUnlit | StereoProgramRepairs.LegacyTextScale |
            StereoProgramRepairs.UnpackedTextMapping | StereoProgramRepairs.NativeMonoDirectionalMeshes |
            StereoProgramRepairs.PreserveNativeMeshGlobals | StereoProgramRepairs.SingleDirectionalVertexBillboard |
            StereoProgramRepairs.UnshadowedMeshForwardFallback | StereoProgramRepairs.OrderedLightRecordCamera |
            StereoProgramRepairs.PerObjectBillboardLights;
        repairs |= policy.Repairs;
        // The stock renderer excludes layer 17. A dedicated camera and the entire render-only layer move together.
        var sceneCompatibility = stockUrp ? new StereoSceneCompatibility(17, 1, policy.Skyboxes,
            (prefab, layer, mesh) => OwnsLightRecordCamera(data, prefab, layer, mesh),
            prefab => SingleFeedbackWriter(data, prefab), upgradeSerializedFields: true) : default;
        if (stockUrp && supportsPacked && (repairs & StereoProgramRepairs.DirectionalVertexLighting) != 0)
            sceneCompatibility = sceneCompatibility.WithEnclosingSky((prefab, radius) => StableSkyPrefab(data, prefab, radius));
        if ((inputs & StereoRenderingInputs.LayeredSceneColor) != 0)
            sceneCompatibility = sceneCompatibility.WithCaptureBackground(reader => PrefabBackground.Resolve(data, reader)!);
        if ((inputs & StereoRenderingInputs.OpaqueCaptureOrder) != 0)
        {
            if (AdditionalOpaqueForeground(data) is { } additionalForeground)
                sceneCompatibility = sceneCompatibility.WithOpaqueForeground(additionalForeground);
            else inputs &= ~StereoRenderingInputs.OpaqueCaptureOrder;
        }
        // Retries only change the draw policy. The source is private to this load.
        uint? pendingCrc = crc;
        StereoBlitResult Convert(string[]? approved)
        {
            var result = BundleConverter.PrepareStereoRenderingWithRepairs(
                source, draws, target, inputs, repairs, repairStaticEyes: supportsPacked, sharedViewport: true,
                deferOpaqueReaders: true, expectedContentCrc32: pendingCrc, approvedPackedHistories: approved,
                token: default, prefix: null, foregroundPrefabs: foreground, sceneCompatibility: sceneCompatibility);
            pendingCrc = null;
            return result;
        }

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

        bool useDepth = (inputs & StereoRenderingInputs.FullscreenOpaqueDepth) != 0;
        var cameraDraws = (inputs & StereoRenderingInputs.FullscreenDepthNormals) != 0
            ? new HashSet<(string Material, int Pass)>() : null;
        if (draws.Count == 0 || (!supportsPacked && !useDepth && cameraDraws == null) ||
            !PackedFullscreen.TryChart(data, out var chart, out var histories, cameraDraws))
            return Prepare(null);

        for (int i = 0; i < draws.Count; ++i)
        {
            var draw = draws[i];
            // Additional colors are a complete caller-owned contract. Rebuilding that request
            // for packed aliases would discard its independently proven source bindings.
            if (draw.HasAdditionalColors) continue;
            bool own = draw.Pass == 0 && PackedFullscreen.CanOwnMaterial(chart, draw.Material);
            bool normals = cameraDraws?.Contains((draw.Material, draw.Pass)) == true;
            if (own || normals)
                draws[i] = new StereoBlit(draw.Material, draw.Pass, draw.Source, supportsPacked && own,
                    packedHistory: null, useOpaqueDepth: useDepth && own, useDepthNormals: normals);
            if (stockUrp && supportsPacked && own && PackedFullscreen.CanBlendCamera(chart, draw.Material))
                draws[i] = draws[i].WithCameraBlend();
        }

        if (!supportsPacked) return Prepare(null);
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
