using System;

namespace ShaderConversion
{
    /// <summary>One consumer-owned draw using an XR color array. Use the actual submitted pass index.</summary>
    public readonly struct StereoBlit
    {
        /// <summary>Exact material key in the bundle container.</summary>
        public string Material { get; }
        /// <summary>Zero-based pass in the single authored subshader.</summary>
        public int Pass { get; }
        /// <summary>Property the consumer binds as an XR texture array on this draw.</summary>
        public string Source { get; }
        /// <summary>True when the caller can bind each packed derivative's returned array aliases.</summary>
        public bool BindPackedArrayAliases { get; }
        /// <summary>Optional exact shader binding with an independently owned ordered XR history producer.</summary>
        public string PackedHistory { get; }
        /// <summary>Only use for a material consumed exclusively as a fullscreen blit.</summary>
        public StereoBlit(string material, int pass, string source)
            : this(material, pass, source, false, null) { }
        /// <summary>Opt into a packed derivative and supply its full source and optional history array contract.</summary>
        /// <remarks>Use a consumer-owned fullscreen draw with no object-instancing keyword, native stereo camera inputs,
        /// full eye viewports and matching array slices. Keep original history readiness, ordering and lifetime.</remarks>
        public StereoBlit(string material, int pass, string source, bool bindPackedArrayAliases, string packedHistory = null)
        {
            if (string.IsNullOrEmpty(material)) throw new ArgumentException("Missing material address", nameof(material));
            if (pass < 0) throw new ArgumentOutOfRangeException(nameof(pass));
            if (string.IsNullOrEmpty(source)) throw new ArgumentException("Missing source texture property", nameof(source));
            if (packedHistory != null && (!bindPackedArrayAliases || packedHistory.Length == 0 || packedHistory == source))
                throw new ArgumentException("Invalid packed history binding", nameof(packedHistory));
            Material = material;
            Pass = pass;
            Source = source;
            BindPackedArrayAliases = bindPackedArrayAliases;
            PackedHistory = packedHistory;
        }
    }

    /// <summary>Additional XR array bindings by exact prepared draw request.</summary>
    public readonly struct PackedStereoBlitArrays
    {
        /// <summary>Bind the live source here for the appended or recognized packed selector.</summary>
        public string SourceAlias { get; }
        /// <summary>Bind the proved history here when present.</summary>
        public string HistoryAlias { get; }
        /// <summary>Original shader binding identifying the proved history texture.</summary>
        public string HistoryBinding { get; }
        internal PackedStereoBlitArrays(string source, string history, string historyBinding)
        {
            SourceAlias = source;
            HistoryAlias = history;
            HistoryBinding = historyBinding;
        }
    }

    /// <summary>Offline outcome for one submitted blit. Rendering still depends on the consumer.</summary>
    public enum StereoBlitStatus
    {
        /// <summary>No safe route was proved. Original data retained.</summary>
        Unsupported,
        /// <summary>Another material, renderer or request shares the input ambiguously.</summary>
        Shared,
        /// <summary>Preserved the existing stereo selectors with a declared array source.
        /// This does not certify their eye logic or that Unity will select them.</summary>
        PreservedStereoSelectors,
        /// <summary>Added a verified stereo pair while retaining every original selector.</summary>
        Added
    }

    /// <summary>Explicit camera-scoped producers the consumer can supply. No inputs are implied.</summary>
    [Flags]
    public enum StereoRenderingInputs
    {
        /// <summary>Only the existing scene-color contract applies.</summary>
        None = 0,
        /// <summary>Bind the scene's two real eye views while fullscreen vertices use quad placement.</summary>
        FullscreenCamera = 1,
        /// <summary>Supply a camera-scoped unshadowed directional light and uniform nonproxy SH.</summary>
        DirectionalLighting = 2,
        /// <summary>With DirectionalLighting, submit the prepared opaque point and spot passes
        /// for corresponding unshadowed visible lights. No shadow or cookie is synthesized.</summary>
        PunctualLighting = 4,
        /// <summary>Stock 1.47 bloom prepass publishes the single-slice scene texture,
        /// fog scalar settings and both offsets before the applicable camera draws.</summary>
        NativeBloomFog = 8,
        /// <summary>Request the stock URP resolved two-eye camera depth before transparents.</summary>
        NativeTransparentDepth = 16,
    }

    /// <summary>Optional changes to authored program behavior. None are implied by live inputs.</summary>
    [Flags]
    public enum StereoProgramRepairs
    {
        /// <summary>Do not repair these program defects.</summary>
        None = 0,
        /// <summary>Route a literal-zero SPI raster layer by physical instance parity.
        /// Requires physical instance ID = 2 * logical instance + eye.</summary>
        LayerParity = 1,
        /// <summary>Keep indexes 0 and 1 for a proved two-element camera-position read.
        /// Return positive zero for every other index, including wrapping bit patterns.</summary>
        CameraArrayBounds = 2,
        /// <summary>When all matching geometry stages require points, correct contradictory
        /// hull output topology. This can change the density and placement of emitted geometry.</summary>
        PointTopology = 4,
        /// <summary>With CameraArrayBounds, prefer a proved physical layer when the index is
        /// a UV derivative and the same camera field already has a layer-indexed consumer.
        /// This can change even valid raw indexes. Otherwise retain the bounded repair.</summary>
        PreferPhysicalCameraEye = 8,
        /// <summary>Let URP select an unlit ForwardBase for a verified renderer. With NativeForwardVariants,
        /// this can include particle and trail streams, a verified scene capture, or unconsumed
        /// vertex probe calculations. NativeBloomFog requires an explicit host input contract.</summary>
        UnlitForwardBase = 16,
        /// <summary>For converted legacy point and spot passes, approximate the Built-in radial lookup
        /// from distance relative to the original light range. The spot cone still comes from URP.</summary>
        RangeRelativeFalloff = 32,
        /// <summary>For a stock URP Forward list (SRPDefaultUnlit, UniversalForward, UniversalForwardOnly),
        /// keep eligible ForwardBase draws in source order, once per distinct tag. Prepare native light-probe selections, including
        /// sparse banks and per-instance transforms and SH when the material enables GPU instancing.
        /// The host supplies Unity's native instance banks. Realtime, nonproxy, unshadowed draws only.
        /// Baked attenuation from instanced SHC.w is projected to one for those draws.
        /// With static-eye repair enabled, native forward camera passes can also read
        /// their per-eye camera-to-world matrix from URP's inverse view.
        /// A matching ForwardBase-only warmup set follows its single unlit pass to
        /// SRPDefaultUnlit, with its original keywords and shader reference intact.</summary>
        NativeForwardVariants = 64,
        /// <summary>With UnlitForwardBase and NativeForwardVariants, keep the native
        /// resolution of unexposed user Float32 values and the optional AudioLink
        /// fragment Texture2D on single, uncaptured draws. The caller accepts Unity
        /// defaults when absent and compatible live global providers when present.
        /// No property is synthesized. Camera, lighting and capture contracts still apply.</summary>
        PreserveUnlitGlobals = 128,
        /// <summary>For native scene-color draws on a host that supplies no Udon
        /// light volumes, select the compiled disabled branch. The host must exclude
        /// current and later providers, including chart writes. Other inputs remain live.</summary>
        DisableUnprovidedLightVolumes = 256,
        /// <summary>With NativeForwardVariants, allow the stock URP environment RGB in
        /// reflection-disabled fragments that read only legacy indirect specular RGB.
        /// The caller must exclude overrides of the source and destination fields.</summary>
        UrpEnvironmentColor = 512,
        /// <summary>Use the current unshadowed main light and ambient probe for
        /// directional vertex lighting. The host must keep VERTEXLIGHT_ON off and
        /// supply zero additional vertex-light colors in rows 7–10 of the light bank.</summary>
        DirectionalVertexLighting = 1024,
        /// <summary>Keep an authored non-soft stereo particle variant when soft particles
        /// are MONO only. The host must keep SOFTPARTICLES_ON disabled throughout the draw.</summary>
        InactiveSoftParticles = 2048,
        /// <summary>The Unity default script assembly (Assembly-CSharp.dll) and remappings
        /// from it are absent. Ignore a component from that assembly only as a
        /// secondary material reference. It never establishes renderer ownership.</summary>
        MissingDefaultScriptAssembly = 4096,
        /// <summary>Allow immediate destination blending for an isolated, anonymous
        /// sprite background lerp. Requires native unlit routing and a shared viewport.
        /// The target and projected sample must use the same upright full-eye coordinates.
        /// Report as degraded. Overlapping fragments, MSAA and weights outside [0,1]
        /// may differ. Exclude external writes to the returned SpriteBlendControls.</summary>
        SpriteDestinationBlend = 8192,
        /// <summary>The target TMPro.TMP_Asset reads its serialized default material from
        /// m_Material. Map the legacy TMP_FontAsset pointer field to that name on load.
        /// This preserves the asset's own font, atlas and separate styled text materials.</summary>
        LegacyTextMeshProMaterial = 16384,
        /// <summary>With UnlitForwardBase and NativeForwardVariants, allow native particle draws.
        /// Requires the ordered URP forward slots and Unity's native particle renderer. The
        /// procedural vertex path must retain the original 56-byte structured buffer.</summary>
        NativeParticlePasses = 32768,
    }

    /// <summary>Private bundle copy when a pass or serialized type changed and a status per request.</summary>
    public sealed class StereoBlitResult
    {
        /// <summary>When non-null, the requested scene-color contract could not be established.
        /// Do not load this bundle on the SPI path. Original bytes remain unchanged.</summary>
        public string SceneColorBlocker { get; internal set; }

        /// <summary>Additional inputs this conversion requires. Keep this plan with its private bytes.</summary>
        public StereoRenderingInputs RequiredInputs { get; internal set; }

        /// <summary>One or more offered private bindings are already owned. Reuse the original plan with
        /// its exact bytes, or prepare from the original source. Do not use this result to render.</summary>
        public string InputBlocker { get; internal set; }

        /// <summary>When present, the unshadowed realtime light input required by the prepared scene.</summary>
        public StereoDirectionalLightingRequirement DirectionalLighting { get; internal set; }

        /// <summary>Verified unlit passes routed to the native URP draw list. Check RequiredInputs
        /// and the scene-color plan for any capture or prepass dependencies.</summary>
        public int UnlitForwardPasses { get; internal set; }

        /// <summary>Number of legacy TMP font type definitions whose material field was renamed.
        /// Each definition can cover several fonts and text components.</summary>
        public int RemappedFontMaterialTypes { get; internal set; }

        /// <summary>Subset of native unlit passes preserving implicit user inputs. A
        /// retained binding does not certify that the optional producer is active.</summary>
        public int PreservedGlobalPasses { get; internal set; }

        /// <summary>Subset of unlit passes that sample the host's native prepass.</summary>
        public int NativeBloomFogPasses { get; internal set; }

        /// <summary>Names reserved by the optional Udon light-volume producer.</summary>
        public static bool IsLightVolumeInput(string name) => name == "LightVolumeUniforms" ||
            name != null && (name.StartsWith("_UdonLightVolume", StringComparison.Ordinal) ||
                name.StartsWith("_UdonPointLightVolume", StringComparison.Ordinal));

        /// <summary>Names reserved by the stock bloom camera and its legacy input.</summary>
        public static bool IsBloomFogInput(string name) => name == CurrentUrpForwardAdapterProof.BloomTextureName ||
            name == CurrentUrpForwardAdapterProof.NativeEyeOffsets || CurrentUrpForwardAdapterProof.IsBloomFogField(name);

        /// <summary>Private 1088-byte camera bank. Fullscreen quad VP at rows 24–31, scene projection at 32–39,
        /// inverse projection at 40–47, positive-forward camera-to-world at 56–63 and eye origins at 64–65.</summary>
        public const string FullscreenCameraBuffer = "BSLOP_FullscreenCamera";
        /// <summary>Ownership check for stock depth bindings used by the native transparent depth path.</summary>
        public static bool IsNativeTransparentDepthInput(string name) =>
            name == OriginalSpiCaptureCameraAliasProof.DepthTexture || name == OriginalSpiCaptureCameraAliasProof.DepthTexelSize;
        /// <summary>Exact global names the consumer must bind to the resolved two-eye
        /// opaque texture before transparency and retire after it. This approximates
        /// legacy captures and excludes transparent objects drawn earlier in the queue.</summary>
        public string[] OpaqueColorBindings { get; internal set; } = System.Array.Empty<string>();
        /// <summary>Exact global float4 names requiring (1/width, 1/height, width, height)
        /// for the resolved upright source. Set and retire together with its texture.</summary>
        public string[] OpaqueTexelSizeBindings { get; internal set; } = System.Array.Empty<string>();
        /// <summary>An earlier local UsePass is preserved but excluded from the opaque snapshot.</summary>
        public bool ApproximatedInterleavedCapture { get; internal set; }
        /// <summary>Missing external shadow references omitted under the supplied target profile.</summary>
        public int RemovedShadowPasses { get; internal set; }
        /// <summary>Number of removed programless legacy capture records.</summary>
        public int RemovedGrabPasses { get; internal set; }
        /// <summary>At least one unnamed per-object grab now reads the same opaque image as other draws.</summary>
        public bool ApproximatedPerObjectCapture { get; internal set; }
        /// <summary>True when an anonymous sprite grab became a hardware blend.
        /// Report this as degraded even if no opaque texture is required.</summary>
        public bool ApproximatedSpriteBlend => SpriteBlendControls.Length != 0;
        /// <summary>Names that must retain their qualified material values. If a writer
        /// can override one, prepare the original without SpriteDestinationBlend.</summary>
        public string[] SpriteBlendControls { get; internal set; } = System.Array.Empty<string>();
        /// <summary>Early scene readers moved after the opaque copy. Their relative queue
        /// order is preserved. Opaque depth, skybox and transparent sorting can differ.</summary>
        public int DeferredCaptureMaterials { get; internal set; }
        /// <summary>Number of distinct shaders whose existing SPI selectors were pointed at
        /// proved first-eye corrections. Their source programs stay in the original table prefix.</summary>
        public int RepairedEyeShaders { get; internal set; }
        /// <summary>Owned fullscreen passes with an existing SPI pixel selector relinked to the vertex layer component.</summary>
        public int AlignedFullscreenLayers { get; internal set; }
        /// <summary>Unique vertex programs repaired for physical eye routing.</summary>
        public int LayerParityPrograms { get; internal set; }
        /// <summary>Unique fragment programs with bounded camera-position reads.</summary>
        public int BoundedCameraPrograms { get; internal set; }
        /// <summary>Unique fragment programs using an authenticated physical layer instead of a derivative index.</summary>
        public int PhysicalEyeCameraPrograms { get; internal set; }
        /// <summary>Unique hull programs adapted for a downstream point stage.</summary>
        public int PointTopologyPrograms { get; internal set; }
        /// <summary>Null when no change was made. Never aliases the source.</summary>
        public byte[] BundleBytes { get; internal set; }
        /// <summary>Individual decisions in request order, including duplicates.</summary>
        public StereoBlitStatus[] Status { get; internal set; }
        /// <summary>One slot per request. Default entries require no additional bindings.</summary>
        public PackedStereoBlitArrays[] PackedArrays { get; internal set; }
    }
}
