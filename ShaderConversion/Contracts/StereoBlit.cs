using System;
using System.Collections.Generic;

namespace ShaderConversion
{
    /// <summary>An explicit request to include transparent materials in a named scene capture.</summary>
    /// <remarks>Use exact material addresses. Only request this when the group supplies the complete
    /// transparent prefix needed by the reader on every camera and no other copy consumer needs
    /// a different image. The host must preserve visibility, layer and stencil filtering, and
    /// ensure no other renderer uses the reserved pass. The copy retains URP downsampling.</remarks>
    public sealed class OpaqueColorPrefix
    {
        /// <summary>The reserved URP Render Objects pass tag.</summary>
        public const string LightMode = "BSLOPBeforeOpaqueCopy";
        /// <summary>The first requested producer address.</summary>
        public string ProducerMaterial => ProducerMaterials[0];
        /// <summary>Independently owned producer materials sharing one shader and queue.</summary>
        public IReadOnlyList<string> ProducerMaterials { get; }
        /// <summary>Exact address of a material sampling the named capture.</summary>
        public string ReaderMaterial { get; }

        /// <summary>Request one independently owned producer and its reader.</summary>
        public OpaqueColorPrefix(string producerMaterial, string readerMaterial)
            : this(producerMaterial, readerMaterial, Array.Empty<string>()) { }

        /// <summary>Request a group that must move together. The reader identifies the named capture.
        /// A missing or incompatible member declines the entire request.</summary>
        public OpaqueColorPrefix(string producerMaterial, string readerMaterial, params string[] additionalProducers)
        {
            if (additionalProducers == null) throw new ArgumentNullException(nameof(additionalProducers));
            if (string.IsNullOrEmpty(producerMaterial)) throw new ArgumentException("Missing producer address", nameof(producerMaterial));
            if (string.IsNullOrEmpty(readerMaterial) || producerMaterial == readerMaterial)
                throw new ArgumentException("A distinct reader address is required", nameof(readerMaterial));
            var group = new string[additionalProducers.Length + 1];
            group[0] = producerMaterial;
            var names = new HashSet<string>(StringComparer.Ordinal) { producerMaterial, readerMaterial };
            for (int i = 0; i < additionalProducers.Length; ++i)
            {
                string name = additionalProducers[i];
                if (string.IsNullOrEmpty(name) || !names.Add(name))
                    throw new ArgumentException("Producer addresses must be nonempty and distinct", nameof(additionalProducers));
                group[i + 1] = name;
            }
            ProducerMaterials = Array.AsReadOnly(group);
            ReaderMaterial = readerMaterial;
        }
    }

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
        /// <summary>Opt this draw into a separate caster depth input. Also offer FullscreenOpaqueDepth.</summary>
        public bool UseOpaqueDepth { get; }
        /// <summary>The host can bind packed stereo depth normals for this material and pass.</summary>
        public bool UseDepthNormals { get; }
        /// <summary>This request already has an explicit, independently owned set of color inputs.</summary>
        public bool HasAdditionalColors => AdditionalColors != null;
        /// <summary>Optional exact shader binding with an independently owned ordered XR history producer.</summary>
        public string PackedHistory { get; }
        /// <summary>Request detection of a fixed, destination-dependent blend for this sole camera draw.</summary>
        public StereoBlit WithCameraBlend() => new StereoBlit(this);

        private StereoBlit(StereoBlit draw)
        {
            this = draw;
            CheckCameraBlend = true;
        }

        internal bool CheckCameraBlend { get; }
        // A private sorted copy lets repeated submissions agree independently of input order.
        internal string[] AdditionalColors { get; }

        /// <summary>Declare additional, independently produced full-view color arrays for a legacy fullscreen draw.</summary>
        /// <remarks>Supply the exact global texture names. Every selected variant must sample all of them.
        /// For every invocation the caller must prove a unique producer, matching eye order, orientation,
        /// size, sampler, lifetime and draw order, with no competing writers or material overrides.
        /// Only supported for typed two-dimensional color reads. Use the ordinary constructor for packed
        /// histories, depth inputs, and single-source draws.</remarks>
        public static StereoBlit WithAdditionalColors(string material, int pass, string source, params string[] bindings)
        {
            if (bindings == null) throw new ArgumentNullException(nameof(bindings));
            if (bindings.Length == 0 || bindings.Length >= 128) throw new ArgumentOutOfRangeException(nameof(bindings));
            var names = (string[])bindings.Clone();
            Array.Sort(names, StringComparer.Ordinal);
            for (int i = 0; i < names.Length; i++)
                if (string.IsNullOrEmpty(names[i]) || names[i].IndexOf('\0') >= 0 || names[i] == source ||
                    i != 0 && names[i] == names[i - 1])
                    throw new ArgumentException("Additional color bindings must be distinct and nonempty", nameof(bindings));
            return new StereoBlit(material, pass, source, names);
        }

        private StereoBlit(string material, int pass, string source, string[] colors)
            : this(material, pass, source) => AdditionalColors = colors;

        /// <summary>Only use for a material consumed exclusively as a fullscreen blit.</summary>
        public StereoBlit(string material, int pass, string source)
            : this(material, pass, source, false, null) { }
        /// <summary>Opt into a packed derivative and supply its full source and optional history array contract.</summary>
        /// <remarks>Use a consumer-owned fullscreen draw with no object-instancing keyword, native stereo camera inputs,
        /// full eye viewports and matching array slices. Keep original history readiness, ordering and lifetime.</remarks>
        public StereoBlit(string material, int pass, string source, bool bindPackedArrayAliases, string packedHistory = null)
            : this(material, pass, source, bindPackedArrayAliases, packedHistory, false) { }
        /// <summary>Declare an exclusive fullscreen draw. Opaque depth and packed aliases are independent.</summary>
        public StereoBlit(string material, int pass, string source, bool bindPackedArrayAliases, string packedHistory,
            bool useOpaqueDepth)
            : this(material, pass, source, bindPackedArrayAliases, packedHistory, useOpaqueDepth, false) { }
        /// <summary>Offer per-draw depth inputs together with the corresponding camera capabilities.
        /// An offer only becomes a requirement after validation of the selected shader pass.</summary>
        public StereoBlit(string material, int pass, string source, bool bindPackedArrayAliases, string packedHistory,
            bool useOpaqueDepth, bool useDepthNormals)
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
            UseOpaqueDepth = useOpaqueDepth;
            UseDepthNormals = useDepthNormals;
            PackedHistory = packedHistory;
            AdditionalColors = null;
            CheckCameraBlend = false;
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
        /// <summary>Added verified stereo selectors while retaining every original selector.
        /// A pass that never reads the requested source can gain stereo without a new texture binding.</summary>
        Added,
        /// <summary>The pass declares the requested texture as a property but binds it
        /// in neither its mono nor its stereo programs. Other inputs remain unverified.</summary>
        UnboundSource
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
        /// <summary>Before opaque draws, publish depth from opaque DepthOnly or ShadowCaster
        /// passes as a separate single-sample two-eye array. Keep it through transparent draws.</summary>
        OpaqueDepthPrepass = 32,
        /// <summary>With PunctualLighting, NativeForwardVariants and RangeRelativeFalloff, the
        /// target player has its stock Soft spotlight texture at default resource 10001.
        /// When required, supply projected W for spots as specified by PunctualBuffer.</summary>
        ProjectedSpotCookie = 64,
        /// <summary>Allow a transparent alpha layer under a refraction shell to be
        /// drawn before the opaque copy. Enqueue OpaqueColorPrefix.LightMode for each XR camera
        /// when DrawBeforeOpaqueCopy is true. Overlapping prefabs and later draws can differ.</summary>
        LayeredSceneColor = 128,
        /// <summary>Publish the same per-object light data during mono offscreen draws
        /// of converted meshes. The consumer owns the camera targets and the lifetime of the light bank.</summary>
        OffscreenLighting = 256,
        /// <summary>With native forward variants, for named full-clear camera targets
        /// with no history owner, approximate an unbound D3D11 input
        /// with transparent black while the mono writer is rendering to an intermediate.</summary>
        OffscreenSelfSampling = 512,
        /// <summary>Offer a separate opaque-only two-eye depth array for owned fullscreen
        /// draws. Publish it before the first reader and keep it through the last.</summary>
        FullscreenOpaqueDepth = 1024,
        /// <summary>Publish the directional and per-object light bank for single-view
        /// realtime cubemap faces that see ReflectionLightingLayers.</summary>
        ReflectionLighting = 2048,
        /// <summary>Submit AfterOpaqueCopyLightMode once with the camera's opaque layer mask,
        /// depth attachment and opaque sorting after publishing scene color, before transparents.</summary>
        OpaqueCaptureOrder = 4096,
        /// <summary>Supply packed view normals and linear depth in a stereo RGBA texture
        /// for qualified fullscreen draws. URP's world normals alone are insufficient.</summary>
        FullscreenDepthNormals = 8192,
        /// <summary>Opt in to approximating a private replacement particle's named
        /// snapshot at the end of ordinary transparents. Supply both eyes. Distance ties
        /// within the queue and host transparency can differ from an immediate grab.</summary>
        TransparentParticleColor = 16384,
        /// <summary>Keep the actual two-eye camera basis available to fragments while a draw
        /// temporarily replaces Unity's view matrices. Vertex placement stays with Unity.</summary>
        SceneCamera = 32768,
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
        /// from distance relative to the original light range. Use the URP cone unless a
        /// ProjectedSpotCookie is available and the original projection can be preserved.</summary>
        RangeRelativeFalloff = 32,
        /// <summary>For a stock URP Forward list (SRPDefaultUnlit, UniversalForward, UniversalForwardOnly),
        /// keep eligible ForwardBase draws in source order, once per distinct tag. With UnlitForwardBase,
        /// an opaque mesh with two untagged, oppositely culled passes can use the second tag for its hull.
        /// After static-eye repair, two untagged alpha-blended mesh passes sharing the same
        /// vertex, geometry and fragment programs can likewise retain both cull directions.
        /// Prepare native light-probe selections, including
        /// sparse banks and per-instance transforms and SH when the material enables GPU instancing.
        /// The host supplies Unity's native instance banks. Realtime, nonproxy, unshadowed draws only.
        /// Baked attenuation from instanced SHC.w is projected to one for those draws.
        /// With static-eye repair enabled, native forward camera passes can also read
        /// their per-eye camera-to-world matrix from URP's inverse view.
        /// On a shared viewport with UnlitForwardBase and static-eye repair, a single
        /// eligible untagged mesh pass can gain a stereo variant without retagging.
        /// A matching ForwardBase-only warmup set follows its single unlit pass to
        /// SRPDefaultUnlit, with its original keywords and shader reference intact.</summary>
        NativeForwardVariants = 64,
        /// <summary>With UnlitForwardBase and NativeForwardVariants, keep the native
        /// resolution of unexposed user Float32 values and the optional AudioLink
        /// fragment Texture2D on single, uncaptured draws. An exclusive, untagged
        /// unlit fullscreen pass can also retain user Float32 fragment globals. The caller accepts Unity
        /// defaults when absent and compatible live global providers when present.
        /// No property is synthesized. Camera, lighting and capture contracts still apply.</summary>
        PreserveUnlitGlobals = 128,
        /// <summary>For native scene-color draws on a host that supplies no Udon
        /// light volumes, select the compiled disabled branch. The host must exclude
        /// current and later providers, including runtime writes. Other inputs remain live.</summary>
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
        /// <summary>Retarget the default material pointer on legacy TMP_FontAsset definitions only.
        /// Included in a full serialized field upgrade.</summary>
        LegacyTextMeshProMaterial = 16384,
        /// <summary>With UnlitForwardBase and NativeForwardVariants, allow native particle draws.
        /// Requires the ordered URP forward slots and Unity's native particle renderer. The
        /// procedural vertex path must retain the original 56-byte structured buffer.
        /// With a shared viewport, qualified textured billboard and trail passes can gain
        /// a native stereo selector while retaining their non-XR programs. This includes one untagged
        /// transparent unlit pass shared by qualified native mesh, billboard and trail slots.
        /// A single inherited trail above 5000 can use the final queue when free in this bundle.
        /// Inspect BoundedTrailMaterials for that ordering approximation.</summary>
        NativeParticlePasses = 32768,
        /// <summary>Specialize a legacy Vertex billboard for a single directional light, the native
        /// ambient term and a shared viewport. Requires NativeParticlePasses. The caller must keep the
        /// plain stereo selector active and supply the same world direction and linear color through
        /// the directional bank for every affected draw. Additional lights are unsupported.</summary>
        SingleDirectionalVertexBillboard = 65536,
        /// <summary>Prepare authored unshadowed vertex lighting for a qualified alpha-test billboard body
        /// or alpha-blended generated trail. Requires NativeParticlePasses and DirectionalVertexLighting.
        /// Supply the original draw's four-light producer through the directional bank before drawing.
        /// All prepared draws served by the same binding must share those original values and ordering.
        /// The renderer must use the qualified plain SPI selector without a global vertex-light keyword.
        /// Preserve the renderer's geometry, material, queue, shadow and probe settings, and default native reflections.</summary>
        BillboardVertexLighting = 131072,
        /// <summary>Use a directional variant for non-instanced MONO meshes on a shared
        /// viewport. Requires native variants, one directional light and no additional lights
        /// or local probe contributions. A verified bloom prepass read requires NativeBloomFog.
        /// CPU mesh particles also require NativeParticlePasses. Shadow receivers need a
        /// shadow-independent fragment unless ZeroFadeShadowFallback applies. A standalone
        /// forward base can use native reflections and either ambient inputs or main
        /// light direction and color in its fragment when all its mesh owners agree
        /// on their probe and shadow settings.</summary>
        NativeMonoDirectionalMeshes = 262144,
        /// <summary>Keep original typed globals, camera values, inline samplers and optional
        /// AudioLink bindings on native MONO meshes. The host must preserve Unity's named
        /// input resolution, including the absence of a producer. For late alpha-test draws,
        /// retain the original opaque queue order, depth state and destination blending.</summary>
        PreserveNativeMeshGlobals = 524288,
        /// <summary>For native MONO meshes with PreserveNativeMeshGlobals, retain the real
        /// legacy screen-shadow sample and remove its fade only when the host certifies an
        /// identical unbound default and sampler, no required screen-shadow producer and
        /// zero legacy fade for every covered pixel of every camera and frame. The host
        /// must leave _BSLOP_AbsentLegacyScreenShadow and its companions unassigned.</summary>
        ZeroFadeShadowFallback = 1048576,
        /// <summary>Use the authored unshadowed stereo sibling for qualified legacy meshes
        /// when the host cannot provide the original screen shadow or additional lights.
        /// Requires NativeForwardVariants, shared stereo viewports and the directional bank.
        /// Retain authored opaque, straight-alpha or premultiplied states for every owner.
        /// The host must preserve native per-draw inputs and reflection probes.</summary>
        UnshadowedMeshForwardFallback = 2097152,
        /// <summary>Route an authored tessellated unlit mesh pass to the current stereo renderer.
        /// Requires shared eye viewports and preserves triangle patches, authored geometry generation,
        /// and native instancing. With the stock bloom inputs, retain the proved native fog branch;
        /// otherwise retain the authored fog-free branch.</summary>
        NativeTessellatedUnlit = 4194304,
        /// <summary>Use per-draw light indices in qualified lit billboard vertex programs.
        /// Requires NativeParticlePasses, DirectionalVertexLighting and PerObjectFragmentLights.
        /// Requires a shared viewport, the plain SPI selector and the same indexed bank and draw data as meshes.
        /// Preserve the original geometry, material, queue, shadow and probe settings and native reflections.
        /// Explicit BillboardVertexLighting takes precedence when both are requested.</summary>
        PerObjectBillboardLights = 1 << 23,
        /// <summary>Permit ordered native draws for a structurally matched orthographic
        /// light-record camera. Certify that the target uses stock URP transparent ordering,
        /// retains the authored depth/stencil and Float32 resolve, and that other renderers
        /// and orthographic cameras cannot enter this layer's draw set. There must be one
        /// active instance of the producer camera before receiver draws. Its built-in clear
        /// mesh must have one submesh. Preserve the camera selection and material slots.</summary>
        OrderedLightRecordCamera = 1 << 24,
        /// <summary>With NativeForwardVariants and directional lighting, select an authored
        /// VERTEXLIGHT_ON fragment on meshes whose vertex programs stay identical. The host
        /// must keep the keyword off and supply the original four lights in rows 24–31 for
        /// every affected draw. The selected lights and order must agree across all consumers,
        /// including billboards. No additional pixel lights may be required on these draws.</summary>
        SharedFragmentLights = 1 << 25,
        /// <summary>For a TextMeshPro producer that writes signed scale to UV0.w. Only retarget
        /// verified scale-only shaders used exclusively by text. Keep packed mapping unchanged.</summary>
        LegacyTextScale = 1 << 26,
        /// <summary>With LegacyTextScale, also support the full legacy distance-field
        /// mapping decode when the text producer supplies unpacked UV1.xy.</summary>
        UnpackedTextMapping = 1 << 27,
        /// <summary>With NativeForwardVariants, shared viewport and directional lighting,
        /// add a hard single-cascade URP 17.3 main-light shadow variant to verified realtime
        /// mesh receivers. Select _MAIN_LIGHT_SHADOWS only with the matching directional
        /// light, a valid URP atlas and LightShadows constants. Preserve the original mesh
        /// owners (POSITION.w = 1), no lightmaps, no proxy volumes and no instancing.
        /// The host owns shadow availability and must leave the keyword off otherwise.</summary>
        NativeMainLightShadows = 1 << 28,
        /// <summary>Use the first four Unity per-object light indices for eligible mesh
        /// fragments. Requires NativeForwardVariants, directional lighting and a host
        /// providing the per-object bank described by StereoDirectionalLightingRequirement.
        /// Keep VERTEXLIGHT_ON and object instancing off. Only eligible local lights
        /// in slots 0–14 contribute. A neutral entry among the first four indices
        /// displaces a possible local light. Report that approximation to the caller.
        /// Takes precedence over SharedFragmentLights when both are available.</summary>
        PerObjectFragmentLights = 1 << 29,
        /// <summary>With LegacyTextScale and UnpackedTextMapping, treat plain text as a
        /// non-emissive overlay on targets whose alpha holds bloom. The caller must
        /// exclude material overrides, glowing text and opacity consumers.</summary>
        NonEmissiveText = 1 << 30,
    }

    /// <summary>Certify a single live instance of the named camera prefab before its receivers.
    /// The layer must be isolated and the built-in clear mesh must have one submesh.
    /// A zero mesh ID indicates a local mesh already verified by the converter.
    /// Run synchronously during preparation. Use only stable scene data.</summary>
    public delegate bool LightRecordCameraFilter(string prefab, int layer, long builtInClearMesh);

    /// <summary>Host-certified camera layers, skybox ownership and optional producer checks.</summary>
    /// <remarks>The host must offer an equivalent visible layer with no competing content or
    /// external layer writers. Equal layers disable remapping. The bundled camera mask and every GameObject on the source layer move together.</remarks>
    public readonly struct StereoSceneCompatibility
    {
        /// <summary>Authored dedicated layer excluded by the target renderer.</summary>
        public int SourceLayer { get; }
        /// <summary>Host-reserved replacement visible to the target renderer.</summary>
        public int DestinationLayer { get; }
        /// <summary>Apply the same verified field upgrades as BundleUpdateOptions.UpgradeSerializedFields.</summary>
        public bool UpgradeSerializedFields { get; }
        internal bool PreferNativeUrp { get; }
        internal IReadOnlyCollection<string> SkyboxMaterials { get; }
        internal LightRecordCameraFilter LightRecords { get; }
        internal Predicate<string> FeedbackWriter { get; }
        internal IReadOnlyCollection<string> OpaqueForeground { get; }
        internal Func<string, string> CaptureBackground { get; }
        internal Func<string, float, bool> EnclosingSky { get; }

        /// <summary>Opt in to remapping a dedicated mono camera group between layers 0 through 31.</summary>
        public StereoSceneCompatibility(int sourceLayer, int destinationLayer)
            : this(sourceLayer, destinationLayer, null) { }

        /// <summary>Also declare all material addresses assigned as a skybox during the bundle's lifetime.
        /// Use the exact bundle addresses and keep the collection stable during conversion.</summary>
        public StereoSceneCompatibility(int sourceLayer, int destinationLayer, IReadOnlyCollection<string> skyboxMaterials)
            : this(sourceLayer, destinationLayer, skyboxMaterials, null) { }

        /// <summary>Optionally restrict OrderedLightRecordCamera to an unambiguous prefab that sorts
        /// before the other bundled cameras and depth zero. A declined filter leaves its slots unchanged.</summary>
        public StereoSceneCompatibility(int sourceLayer, int destinationLayer, IReadOnlyCollection<string> skyboxMaterials,
            LightRecordCameraFilter lightRecords)
            : this(sourceLayer, destinationLayer, skyboxMaterials, lightRecords, null) { }

        /// <summary>Optionally verify that the prefab containing a self-sampling camera has
        /// one writer instance. Called synchronously during preparation with the exact asset
        /// address. Without a filter the host certifies this when offering OffscreenSelfSampling.</summary>
        public StereoSceneCompatibility(int sourceLayer, int destinationLayer, IReadOnlyCollection<string> skyboxMaterials,
            LightRecordCameraFilter lightRecords, Predicate<string> feedbackWriter)
            : this(sourceLayer, destinationLayer, skyboxMaterials, lightRecords, feedbackWriter, false) { }

        /// <summary>Also opt into verified serialized field upgrades during the existing bundle write.
        /// Use equal layers and null filters when no scene remapping is needed.</summary>
        public StereoSceneCompatibility(int sourceLayer, int destinationLayer, IReadOnlyCollection<string> skyboxMaterials,
            LightRecordCameraFilter lightRecords, Predicate<string> feedbackWriter, bool upgradeSerializedFields)
            : this(sourceLayer, destinationLayer, skyboxMaterials, lightRecords, feedbackWriter, upgradeSerializedFields, null) { }

        private StereoSceneCompatibility(int sourceLayer, int destinationLayer, IReadOnlyCollection<string> skyboxMaterials,
            LightRecordCameraFilter lightRecords, Predicate<string> feedbackWriter, bool upgradeSerializedFields,
            IReadOnlyCollection<string> opaqueForeground, Func<string, string> captureBackground = null,
            Func<string, float, bool> enclosingSky = null, bool preferNativeUrp = false)
        {
            if ((uint)sourceLayer >= 32) throw new ArgumentOutOfRangeException(nameof(sourceLayer));
            if ((uint)destinationLayer >= 32) throw new ArgumentOutOfRangeException(nameof(destinationLayer));
            SourceLayer = sourceLayer;
            DestinationLayer = destinationLayer;
            SkyboxMaterials = skyboxMaterials;
            LightRecords = lightRecords;
            FeedbackWriter = feedbackWriter;
            UpgradeSerializedFields = upgradeSerializedFields;
            PreferNativeUrp = preferNativeUrp;
            OpaqueForeground = opaqueForeground;
            CaptureBackground = captureBackground;
            EnclosingSky = enclosingSky;
        }

        /// <summary>For unindexed bundle loads, leave explicitly Universal Pipeline shaders
        /// to the player. Source integrity checks and serialized field upgrades still apply.</summary>
        public StereoSceneCompatibility WithNativeUrpPassthrough() =>
            new StereoSceneCompatibility(SourceLayer, DestinationLayer, SkyboxMaterials, LightRecords, FeedbackWriter,
                UpgradeSerializedFields, OpaqueForeground, CaptureBackground, EnclosingSky, true);

        /// <summary>When also offering OpaqueCaptureOrder, supply additional
        /// foreground-only prefab addresses, or an empty collection to use just
        /// foregroundPrefabs. Only the latter are eligible for the legacy queue fallback.
        /// Keep all assignments stable, with no other users of their private materials.
        /// A stock opaque copy still approximates the first visible named capture.</summary>
        public StereoSceneCompatibility WithOpaqueForeground(IReadOnlyCollection<string> additionalPrefabs) =>
            new StereoSceneCompatibility(SourceLayer, DestinationLayer, SkyboxMaterials, LightRecords, FeedbackWriter,
                UpgradeSerializedFields, additionalPrefabs ?? throw new ArgumentNullException(nameof(additionalPrefabs)), CaptureBackground, EnclosingSky, PreferNativeUrp);

        /// <summary>Extend a proven LayeredSceneColor route to an isolated pair of prefabs.
        /// Given the exact reader address, return its only earlier background address or null.
        /// Both must have a single instance and retire together, with no other overlapping
        /// prefabs or independent uses of their materials. Called only during preparation.
        /// Treat this as an approximation since tied transparent queues can sort by distance.</summary>
        public StereoSceneCompatibility WithCaptureBackground(Func<string, string> resolveBackground) =>
            new StereoSceneCompatibility(SourceLayer, DestinationLayer, SkyboxMaterials, LightRecords, FeedbackWriter,
                UpgradeSerializedFields, OpaqueForeground, resolveBackground ?? throw new ArgumentNullException(nameof(resolveBackground)), EnclosingSky, PreferNativeUrp);

        /// <summary>Opt in to an ordering approximation for one nested, inward-facing sky pair.
        /// The callback receives the prefab address and a conservative inner radius in prefab
        /// units. Confirm one instance at the origin enclosing all views throughout use, without
        /// external transform, renderer or material changes. The outer opaque shell may sort ahead of
        /// other opaque draws. Material queues, passes and the inner shell are preserved.</summary>
        public StereoSceneCompatibility WithEnclosingSky(Func<string, float, bool> stablePrefab) =>
            new StereoSceneCompatibility(SourceLayer, DestinationLayer, SkyboxMaterials, LightRecords, FeedbackWriter,
                UpgradeSerializedFields, OpaqueForeground, CaptureBackground,
                stablePrefab ?? throw new ArgumentNullException(nameof(stablePrefab)), PreferNativeUrp);
    }

    /// <summary>Private bundle copy when a pass or serialized type changed and a status per request.</summary>
    public sealed class StereoBlitResult
    {
        /// <summary>Every embedded shader selected the native URP route. No legacy render inputs were prepared.</summary>
        public bool NativeUrp { get; internal set; }

        /// <summary>When non-null, the requested scene-color contract could not be established.
        /// Do not load this bundle on the SPI path. Original bytes remain unchanged.</summary>
        public string SceneColorBlocker { get; internal set; }

        /// <summary>Additional inputs this conversion requires. Keep this plan with its private bytes.</summary>
        public StereoRenderingInputs RequiredInputs { get; internal set; }

        /// <summary>Layer mask of converted mono receivers visible to realtime reflection probes.</summary>
        public uint ReflectionLightingLayers { get; internal set; }

        /// <summary>Unique bundle target names with sampled mono reads on a layer rendered
        /// by their sole camera. Resolve to actual targets once. Never clear the finished image.</summary>
        public string[] SelfSampledColorTargets { get; internal set; } = System.Array.Empty<string>();

        /// <summary>Material addresses whose existing stereo fragment programs sample
        /// OpaqueDepthTexture instead of the host's late camera-depth copy.</summary>
        public string[] FullscreenDepthMaterials { get; internal set; } = System.Array.Empty<string>();
        /// <summary>Exclusive original pass-zero SPI draws with fixed SrcColor/OneMinusSrcColor blending.
        /// A host may approximate an undefined destination by retaining camera color and sampling an
        /// identical copy. The host must verify the live camera, views, textures and effect order.</summary>
        public string[] CameraBlendMaterials { get; internal set; } = System.Array.Empty<string>();
        /// <summary>Material passes that sample the external _CameraDepthNormalsTexture array.
        /// Bind only within the requesting camera and draw. The host owns the texture lifetime.</summary>
        public (string Material, int Pass)[] FullscreenDepthNormalsReaders { get; internal set; } =
            System.Array.Empty<(string, int)>();

        /// <summary>One or more offered private bindings are already owned. Reuse the original plan with
        /// its exact bytes, or prepare from the original source. Do not use this result to render.</summary>
        public string InputBlocker { get; internal set; }

        /// <summary>When present, the unshadowed realtime light input required by the prepared scene.</summary>
        public StereoDirectionalLightingRequirement DirectionalLighting { get; internal set; }

        /// <summary>Verified unlit passes routed to the native URP draw list. Check RequiredInputs
        /// and the scene-color plan for any capture or prepass dependencies.</summary>
        public int UnlitForwardPasses { get; internal set; }

        /// <summary>Number of verified field renames across serialized type definitions, including font materials.</summary>
        public int RemappedSerializedFields { get; internal set; }

        /// <summary>Exported prefabs with local camera target or text dependencies that
        /// require setup before the first instance is created.</summary>
        public (string Address, bool Camera, bool Text)[] InputPrefabs { get; internal set; } =
            System.Array.Empty<(string, bool, bool)>();

        /// <summary>Number of legacy TMP font type definitions whose material field was renamed.
        /// Each definition can cover several fonts and text components.</summary>
        public int RemappedFontMaterialTypes { get; internal set; }
        /// <summary>Number of shaders retargeted to the current TextMeshPro signed scale channel.</summary>
        public int RetargetedTextShaders { get; internal set; }
        /// <summary>Retargeted text shaders using the opt-in bloom alpha approximation.</summary>
        public int NonEmissiveTextShaders { get; internal set; }

        /// <summary>Subset of native unlit passes preserving implicit user inputs. A
        /// retained binding does not certify that the optional producer is active.</summary>
        public int PreservedGlobalPasses { get; internal set; }

        /// <summary>Prepared passes using the host's native bloom or fog inputs, including qualified lit meshes.</summary>
        public int NativeBloomFogPasses { get; internal set; }

        /// <summary>Forward passes with a native main-light shadow selector. This count
        /// reports capability, independent of the host's active URP shadow settings.</summary>
        public int NativeMainLightShadowPasses { get; internal set; }

        /// <summary>Number of renderer slots prepared to emit records on a qualified native camera.</summary>
        public int OrderedLightRecordEmitters { get; internal set; }

        /// <summary>A nested opaque sky renderer sorts before its depth-writing translucent sibling.</summary>
        public bool OrderedEnclosingSky { get; internal set; }
        /// <summary>Objects moved together with a dedicated bundled camera mask.</summary>
        public int RemappedLayerObjects { get; internal set; }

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
        /// <summary>Read-only camera fields for qualified fragments. Contains no draw placement.</summary>
        public const string SceneCameraBuffer = "BSLOP_SceneCamera";
        /// <summary>Private prepass texture for shaders that read legacy opaque depth.</summary>
        public const string OpaqueDepthTexture = "BSLOP_OpaqueDepthTexture";
        /// <summary>Private LightMode for the optional OpaqueCaptureOrder draw list.</summary>
        public const string AfterOpaqueCopyLightMode = "BSLOPAfterOpaqueCopy";
        /// <summary>Draw the selected transparent particles once after the camera has published
        /// the composed scene and before it retires the named color bindings.</summary>
        public const string AfterTransparentColorLightMode = "BSLOPAfterTransparentColor";
        /// <summary>Temporary replacement for one existing opaque alias during that draw.
        /// This approximates the first named capture within the transparent queue.</summary>
        public string TransparentParticleBinding { get; internal set; }
        // These inputs belong to Unity or the player even when no converted
        // material has requested a particular camera service.
        internal static bool IsPlayerTexture(string name) =>
            name is OriginalSpiCaptureCameraAliasProof.DepthTexture or PackedStereoBlitRule.DepthNormalsTexture
                or "_CameraNormalsTexture" or "_CameraMotionVectorsTexture" or "_CameraOpaqueTexture"
                or "_CameraColorTexture" or "_BloomPrePassTexture" or "_DitherMaskLOD";

        /// <summary>Ownership check for stock depth bindings used by the native transparent depth path.</summary>
        public static bool IsNativeTransparentDepthInput(string name) =>
            name == OriginalSpiCaptureCameraAliasProof.DepthTexture || name == OriginalSpiCaptureCameraAliasProof.DepthTexelSize;
        /// <summary>Exact global names the consumer must bind to the resolved two-eye
        /// opaque texture before transparency and retire after it. This approximates
        /// legacy captures and excludes transparent objects outside the prepared prefix.</summary>
        public string[] OpaqueColorBindings { get; internal set; } = System.Array.Empty<string>();
        /// <summary>If true, enqueue one transparent Render Objects pass for OpaqueColorPrefix.LightMode
        /// after the skybox and before the opaque copy. Otherwise no draw was moved.</summary>
        public bool DrawBeforeOpaqueCopy { get; internal set; }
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
        /// <summary>Privately owned opaque foreground materials moved after their deferred readers.</summary>
        public int DeferredForegroundMaterials { get; internal set; }
        /// <summary>Generated particle trails moved from an inherited queue above the
        /// URP range to 5000. Keep this slot free of additional draws for exact ordering.</summary>
        public int BoundedTrailMaterials { get; internal set; }
        /// <summary>Number of distinct shaders with a proved eye correction in an added or
        /// redirected SPI selector. Their source programs stay in the original table prefix.</summary>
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
