using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace ShaderConversion.URP;

/// <summary>Loads a custom bundle and supplies its required URP inputs.
/// Keep the handle through the last draw or transfer its lifetime to a retained asset.</summary>
/// <remarks>Omit the CRC for a source without a checksum. An explicit zero or a mismatch
/// rejects the source. Use synchronous calls on the Unity thread and await asynchronous
/// calls without blocking Unity. Cancellation never publishes a partially loaded bundle.</remarks>
public static class CompatibleAssetBundle
{
    /// <summary>Preserve the original checked file entry point. Zero is never a valid supplied CRC.</summary>
    public static AssetBundle? LoadFromFile(string path, uint crc) => LoadFromFile(path, (uint?)crc);

    /// <summary>Load a file, optionally verifying its original Unity content CRC before conversion.</summary>
    public static AssetBundle? LoadFromFile(string path, uint? crc = null) =>
        new LoadRequest(crc, path: path).Load();

    /// <summary>Load a file asynchronously. Keep the file stable until the task completes.</summary>
    public static Task<AssetBundle?> LoadFromFileAsync(string path, uint? crc = null,
        CancellationToken cancellationToken = default) =>
        new LoadRequest(crc, path: path).LoadAsync(cancellationToken);

    /// <summary>Load the supplied bytes without modifying them.</summary>
    public static AssetBundle? LoadFromMemory(byte[] binary, uint? crc = null) =>
        new LoadRequest(crc, bytes: binary).Load();

    /// <summary>Snapshot the supplied bytes before returning control to the caller.</summary>
    public static Task<AssetBundle?> LoadFromMemoryAsync(byte[] binary, uint? crc = null,
        CancellationToken cancellationToken = default) =>
        new LoadRequest(crc, bytes: binary).LoadAsync(cancellationToken);

    /// <summary>Read from the current position to EOF. Leave the stream open and rewind if seekable.</summary>
    public static AssetBundle? LoadFromStream(Stream stream, uint? crc = null) =>
        new LoadRequest(crc, stream: stream).Load();

    /// <summary>Exclusively borrow the stream until completion. Same position rules as LoadFromStream.</summary>
    public static Task<AssetBundle?> LoadFromStreamAsync(Stream stream, uint? crc = null,
        CancellationToken cancellationToken = default) =>
        new LoadRequest(crc, stream: stream).LoadAsync(cancellationToken);

    /// <summary>Release the native archive after extracting an asset for a prefab cache.
    /// Track each spawned consumer on the returned handle. Destroy the cached asset on eviction.</summary>
    /// <returns>Null when no scene inputs are required. The loader owns cleanup.</returns>
    public static CachedAssetInputs? UnloadForCache(AssetBundle bundle, UnityEngine.Object asset)
    {
        if (bundle == null) throw new ArgumentNullException(nameof(bundle));
        if (asset == null) throw new ArgumentNullException(nameof(asset));
        if (asset is AssetBundle) throw new ArgumentException("Expected a loaded asset.", nameof(asset));
        bundle.Unload(false);
        return SceneInputFeature.Transfer(bundle, asset);
    }

    // Each operation owns its snapshot and any scene inputs until the native handle is published.
    private sealed class LoadRequest
    {
        private readonly uint? _crc;
        private readonly string? _path;
        private readonly Stream? _stream;
        private byte[]? _bytes;
        private LoadProfile _profile;
        private StereoBlitResult? _plan;
        private LegacyTextMaterials? _text;
        private StereoSceneInputs? _inputs;

        internal LoadRequest(uint? crc, string? path = null, byte[]? bytes = null, Stream? stream = null)
        {
            _crc = crc;
            _path = path;
            _bytes = bytes;
            _stream = stream;
        }

        private void ValidateSource(bool snapshot)
        {
            if (_crc == 0) throw new InvalidDataException("A supplied source content CRC must be nonzero.");
            if (_bytes != null)
            {
                BundleReader.CheckLength(_bytes.Length);
                if (snapshot) _bytes = (byte[])_bytes.Clone();
            }
            else if (_path == null && _stream == null)
                throw new ArgumentNullException("source");
        }

        // Leave native file streaming intact outside the conversion target. Streams
        // always use a private copy so Unity never retains the caller's stream.
        private bool NativeFile => !_profile.Convert && _path != null;
        private uint NativeCrc => _profile.Convert ? 0 : _crc.GetValueOrDefault();

        internal AssetBundle? Load()
        {
            try
            {
                ValidateSource(snapshot: false);
                _profile = LoadProfile.Capture(out var renderer);
                if (NativeFile) return AssetBundle.LoadFromFile(_path, NativeCrc);
                if (_path != null)
                {
                    using var file = File.OpenRead(_path);
                    _bytes = BundleReader.Read(file);
                }
                else if (_stream != null) _bytes = BundleReader.Read(_stream);
                PrepareImage(default);
                PrepareInputs();
                return Publish(AssetBundle.LoadFromMemory(_bytes, NativeCrc), default, renderer);
            }
            catch (Exception e) when (Rejected(e)) { return Reject(e); }
            finally { _inputs?.Dispose(); }
        }

        internal async Task<AssetBundle?> LoadAsync(CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                ValidateSource(snapshot: true);
                await Awaitable.MainThreadAsync();
                token.ThrowIfCancellationRequested();
                _profile = LoadProfile.Capture(out _);
                AssetBundleCreateRequest request;
                if (NativeFile) request = AssetBundle.LoadFromFileAsync(_path, NativeCrc);
                else
                {
                    if (_profile.Convert || _stream != null)
                    {
                        await PrepareOnWorker(token);
                        token.ThrowIfCancellationRequested();
                        _profile.VerifyCurrent();
                    }
                    PrepareInputs();
                    token.ThrowIfCancellationRequested();
                    request = AssetBundle.LoadFromMemoryAsync(_bytes, NativeCrc);
                }

                // Unity cannot cancel a native bundle request. Drain it first so a late
                // cancellation can release the handle instead of stranding its CAB.
                await request;
                return Publish(request.assetBundle, token);
            }
            catch (Exception e) when (Rejected(e)) { return Reject(e); }
            finally { _inputs?.Dispose(); }
        }

        private async Task PrepareOnWorker(CancellationToken token)
        {
            await Awaitable.BackgroundThreadAsync();
            try
            {
                token.ThrowIfCancellationRequested();
                if (_path != null)
                {
                    using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    _bytes = await BundleReader.ReadAsync(file, token).ConfigureAwait(false);
                }
                else if (_stream != null)
                    _bytes = await BundleReader.ReadAsync(_stream, token).ConfigureAwait(false);
                PrepareImage(token);
            }
            // Unity owns native loading, cleanup and all producer state, including on failure.
            finally { await Awaitable.MainThreadAsync(); }
        }

        private void PrepareImage(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!_profile.Convert) return;
            _plan = Prepare(_bytes!, _crc, _profile.Target, _profile.Stock, _profile.Stereo,
                _profile.TransparentLayers != 0, _profile.Repairs, token);
            if ((_plan.InputBlocker ?? _plan.SceneColorBlocker) is string failure)
                throw new InvalidDataException(failure);
            _bytes = _plan.BundleBytes ?? _bytes;
        }

        private void PrepareInputs()
        {
            if (_plan == null) return;
            SceneInputFeature.Collect();
            if (_plan.NativeUrp) return;
            // Resolve player fonts before this bundle's own assets become visible.
            foreach (var prefab in _plan.InputPrefabs)
                if (prefab.Text) { _text = new LegacyTextMaterials(); break; }
            _inputs = StereoSceneInputs.Prepare(_plan, _profile.Stock, particleLayers: _profile.TransparentLayers);
        }

        private AssetBundle? Publish(AssetBundle? bundle, CancellationToken token, ScriptableRenderer? renderer = null)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (bundle == null) return null;
                renderer ??= _profile.VerifyCurrent();
                if (_plan == null) return bundle;
                if (_plan.InputPrefabs.Length != 0)
                    LegacyPrefabInputs.Prepare(bundle, _plan.InputPrefabs, _text, _inputs);
                token.ThrowIfCancellationRequested();
                if (_inputs != null)
                {
                    SceneInputFeature.Attach(bundle, _inputs, renderer!);
                    _inputs = null; // SceneInputFeature now owns this lease.
                }
                Report(_plan, _crc, _bytes!.Length);
                return bundle;
            }
            catch
            {
                if (bundle != null) bundle.Unload(true);
                throw;
            }
        }

        private static bool Rejected(Exception e) =>
            e is InvalidDataException or IOException or UnauthorizedAccessException
                or NotSupportedException or FormatException or OverflowException or InvalidCastException
                or InvalidOperationException or ArgumentException;

        private AssetBundle? Reject(Exception e)
        {
            Debug.LogError($"[BSLOP] Rejected source {SourceId(_crc)} ({e.GetType().Name}): {e.Message}");
            return null;
        }
    }

    // Only immutable converter inputs enter the worker. A renderer rebuilt while
    // loading is usable if it still satisfies exactly the same preparation contract.
    private readonly struct LoadProfile
    {
        internal readonly bool Convert;
        internal readonly MissingAuxiliaryShadowProfile? Target;
        internal readonly bool Stock;
        internal readonly bool Stereo;
        internal readonly int TransparentLayers;
        internal readonly StereoProgramRepairs Repairs;

        private LoadProfile(UniversalRenderPipelineAsset pipeline, ScriptableRenderer renderer)
        {
            Convert = true;
            Target = CompatibleAssetBundle.Target.Value;
            Stock = Target != null && Application.version == "1.47.0_38915";
            Stereo = TextureXR.slices == 2 && SystemInfo.supportsRenderTargetArrayIndexFromVertexShader;
            TransparentLayers = Stock ? CompatibleAssetBundle.TransparentLayers(pipeline, renderer) : 0;
            Repairs = Stock ? PlayerRepairs() : StereoProgramRepairs.None;
        }

        internal static LoadProfile Capture(out ScriptableRenderer? renderer)
        {
            if (XRSettings.enabled && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 &&
                GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)
            {
                renderer = pipeline.scriptableRenderer;
                return new LoadProfile(pipeline, renderer);
            }
            renderer = null;
            return default;
        }

        internal ScriptableRenderer? VerifyCurrent()
        {
            var current = Capture(out var renderer);
            if (Convert != current.Convert || Stock != current.Stock || Stereo != current.Stereo ||
                TransparentLayers != current.TransparentLayers || Repairs != current.Repairs)
                throw new InvalidOperationException("Renderer capabilities changed during bundle loading.");
            return renderer;
        }
    }

    private static string SourceId(uint? crc) => crc?.ToString(CultureInfo.InvariantCulture) ?? "unchecked";

    // Pure conversion boundary. Neither the file name nor the caller can select material
    // addresses, passes, future effect order, or a particular live writer.
    internal static StereoBlitResult Prepare(byte[] source, uint? crc, MissingAuxiliaryShadowProfile? target,
        bool stock, bool stereo, bool transparent, StereoProgramRepairs playerRepairs, CancellationToken cancellationToken = default)
    {
        var inputs = StereoRenderingInputs.DirectionalLighting | StereoRenderingInputs.PunctualLighting;
        if (stereo) inputs |= StereoRenderingInputs.SceneCamera;
        var repairs = StereoProgramRepairs.LayerParity | StereoProgramRepairs.CameraArrayBounds |
            StereoProgramRepairs.PointTopology | StereoProgramRepairs.PreferPhysicalCameraEye |
            StereoProgramRepairs.UnlitForwardBase | StereoProgramRepairs.RangeRelativeFalloff |
            StereoProgramRepairs.NativeForwardVariants | StereoProgramRepairs.PreserveUnlitGlobals;
        if (stock)
        {
            inputs |= StereoRenderingInputs.NativeTransparentDepth | StereoRenderingInputs.OpaqueDepthPrepass |
                StereoRenderingInputs.NativeBloomFog | StereoRenderingInputs.ProjectedSpotCookie |
                StereoRenderingInputs.LayeredSceneColor | StereoRenderingInputs.OffscreenLighting |
                StereoRenderingInputs.ReflectionLighting;
            if (transparent) inputs |= StereoRenderingInputs.TransparentParticleColor;
            repairs |= StereoProgramRepairs.NativeParticlePasses | StereoProgramRepairs.NativeTessellatedUnlit |
                StereoProgramRepairs.LegacyTextScale | StereoProgramRepairs.UnpackedTextMapping |
                StereoProgramRepairs.NativeMonoDirectionalMeshes | StereoProgramRepairs.PreserveNativeMeshGlobals |
                StereoProgramRepairs.SingleDirectionalVertexBillboard | StereoProgramRepairs.UnshadowedMeshForwardFallback |
                StereoProgramRepairs.PerObjectBillboardLights | StereoProgramRepairs.UrpEnvironmentColor | playerRepairs;
        }
        var scene = new StereoSceneCompatibility(stock ? 17 : 0, stock ? 1 : 0, null, null, null,
            upgradeSerializedFields: true).WithNativeUrpPassthrough();
        return BundleConverter.PrepareStereoRenderingWithRepairs(source, Array.Empty<StereoBlit>(), target,
            inputs, repairs, stereo, cancellationToken, deferOpaqueReaders: true, expectedContentCrc32: crc,
            sharedViewport: true, null, null, null, scene);
    }

    private static StereoProgramRepairs PlayerRepairs()
    {
        var repairs = StereoProgramRepairs.None;
        if (!Shader.IsKeywordEnabled("VERTEXLIGHT_ON"))
        {
            repairs |= StereoProgramRepairs.DirectionalVertexLighting;
            if (QualitySettings.pixelLightCount == 0 && StereoSceneInputs.SupportsLocalIndices)
                repairs |= StereoProgramRepairs.PerObjectFragmentLights;
        }
        if (!File.Exists(Path.Combine(Application.dataPath, "Managed", "Assembly-CSharp.dll")))
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (string.Equals(assembly.GetName().Name, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase)) return repairs;
            repairs |= StereoProgramRepairs.MissingDefaultScriptAssembly;
        }
        return repairs;
    }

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

    private static int TransparentLayers(UniversalRenderPipelineAsset pipeline, ScriptableRenderer renderer)
    {
        if (renderer is not UniversalRenderer) return default;
        var renderers = pipeline.renderers;
        var settings = pipeline.rendererDataList;
        for (int i = 0; i < renderers.Length && i < settings.Length; i++)
        {
            if (!ReferenceEquals(renderers[i], renderer) || settings[i] is not UniversalRendererData data ||
                data.renderingMode is not (RenderingMode.Forward or RenderingMode.ForwardPlus) ||
                data.defaultStencilState is not { overrideStencilState: false }) continue;
            return data.transparentLayerMask.value;
        }
        return default;
    }

    private static void Report(StereoBlitResult converted, uint? crc, int bytes)
    {
        if (converted.NativeUrp)
        {
            Debug.Log($"[BSLOP] source={SourceId(crc)} load=native-urp bytes={bytes} fields={converted.RemappedSerializedFields} inputs=0");
            return;
        }
        if (converted.ApproximatedPerObjectCapture || converted.ApproximatedInterleavedCapture)
            Debug.Log("[BSLOP] degraded: the shared scene image can omit earlier transparent draws.");
        if (converted.DeferredCaptureMaterials != 0)
            Debug.Log($"[BSLOP] degraded: deferred capture materials={converted.DeferredCaptureMaterials}.");
        if (converted.DirectionalLighting?.UnshadowedMeshShaders > 0)
            Debug.Log($"[BSLOP] degraded: {converted.DirectionalLighting.UnshadowedMeshShaders} mesh shaders use their unshadowed variant.");
        if (converted.DirectionalLighting?.PerObjectLightShaders > 0)
            Debug.Log("[BSLOP] degraded: local lighting uses Unity's first four per-object slots. Directional lights can consume slots.");
        if (converted.TransparentParticleBinding != null)
            Debug.Log($"[BSLOP] degraded: particles sample {converted.TransparentParticleBinding} after ordinary transparents. In-queue order may differ.");
        if (converted.DrawBeforeOpaqueCopy)
            Debug.Log("[BSLOP] degraded: refraction includes a transparent background at opaque-copy resolution. Overlapping and later draws may differ.");

        if (converted.BoundedTrailMaterials != 0)
            Debug.Log("[BSLOP] degraded: an out-of-range particle trail uses render queue 5000.");
        Debug.Log($"[BSLOP] source={SourceId(crc)} load={(converted.BundleBytes == null ? "original" : "converted")} bytes={bytes} inputs={(int)converted.RequiredInputs} captures={converted.OpaqueColorBindings.Length}" +
            $" eyes={converted.RepairedEyeShaders} layers={converted.LayerParityPrograms} bounds={converted.BoundedCameraPrograms} topology={converted.PointTopologyPrograms} physical={converted.PhysicalEyeCameraPrograms} implicitGlobals={converted.PreservedGlobalPasses} text={converted.RetargetedTextShaders}" +
            $" indexed={converted.DirectionalLighting?.PerObjectLightShaders ?? 0} indexedBillboards={converted.DirectionalLighting?.PerObjectBillboardLightShaders ?? 0}");
    }
}
