using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        /// <summary>Adds stereo programs to explicitly owned fullscreen material passes before loading a bundle.</summary>
        /// <remarks>The caller supplies the exact source texture binding and guarantees no other dynamic users.
        /// This preserves stock selectors, skips ambiguous sharing, and does not authorize other passes or
        /// supply a render target. Keep the input and requests immutable for the duration of this call.</remarks>
        public static StereoBlitResult PrepareStereoBlits(byte[] source, IReadOnlyList<StereoBlit> draws,
            CancellationToken token = default)
            => PrepareStereo(source, draws, false, false, false, token);

        /// <summary>Prepare a self-contained two-eye scene and its explicit fullscreen draws together.</summary>
        /// <remarks>The caller opts into a URP opaque-color approximation for transparent
        /// capture readers, including per-object grabs. It must own all users of these shader globals, keep the returned
        /// material queues and pass choices, and dispatch no other indexed draws. Check
        /// SceneColorBlocker before loading and supply every returned binding for each camera.
        /// Opt into deferOpaqueReaders to move early scene-color materials just after
        /// the opaque copy. This changes sorting and depth timing. Preserve those new
        /// queues for the life of the bundle. See DeferredCaptureMaterials.
        /// Enable repairStaticEyes only for the native two-view target with vertex-stage
        /// layer and viewport support. Set sharedViewport to use viewport zero on
        /// both layers only when they share the same viewport, scissor and depth range. A repaired copy and its binding names share a
        /// lifetime. Reuse that pair or prepare from the original bytes on every cache miss.
        /// Set expectedContentCrc32 to verify the Unity content checksum before reading
        /// serialized assets and reuse the expanded data where possible.</remarks>
        public static StereoBlitResult PrepareStereoRendering(byte[] source, IReadOnlyList<StereoBlit> draws,
            bool repairStaticEyes = false, CancellationToken token = default, bool deferOpaqueReaders = false,
            uint? expectedContentCrc32 = null, bool sharedViewport = false)
            => PrepareStereo(source, draws, true, repairStaticEyes, deferOpaqueReaders, token, expectedContentCrc32, sharedViewport);

        /// <summary>Prepare the two-eye scene with a verified target-specific auxiliary shadow fallback.</summary>
        /// <remarks>All scene-color requirements of PrepareStereoRendering apply. The caller also accepts
        /// loss of the specified unresolved shadow pass. Only trailing, unused auxiliary passes qualify.</remarks>
        public static StereoBlitResult PrepareStereoRendering(byte[] source, IReadOnlyList<StereoBlit> draws,
            MissingAuxiliaryShadowProfile shadowProfile, bool repairStaticEyes = false, CancellationToken token = default,
            bool deferOpaqueReaders = false, uint? expectedContentCrc32 = null, bool sharedViewport = false)
            => PrepareStereo(source, draws, true, repairStaticEyes, deferOpaqueReaders, token, expectedContentCrc32, sharedViewport, shadowProfile);

        /// <summary>Prepare stereo rendering and match unstated packed histories against proved writable producers.</summary>
        /// <remarks>Draws must individually opt into packed aliases. An explicit history retains its exact
        /// contract. Otherwise the converter accepts the one secondary shader texture only if its exact
        /// original name is in the supplied collection. The caller owns its draw-time availability and ordering.</remarks>
        public static StereoBlitResult PrepareStereoRendering(byte[] source, IReadOnlyList<StereoBlit> draws,
            MissingAuxiliaryShadowProfile shadowProfile, IReadOnlyCollection<string> approvedPackedHistories,
            bool repairStaticEyes = false, CancellationToken token = default, bool deferOpaqueReaders = false,
            uint? expectedContentCrc32 = null, bool sharedViewport = false)
        {
            if (approvedPackedHistories == null) throw new ArgumentNullException(nameof(approvedPackedHistories));
            return PrepareStereoRendering(source, draws, shadowProfile, StereoRenderingInputs.None,
                repairStaticEyes, token, deferOpaqueReaders, expectedContentCrc32, sharedViewport, approvedPackedHistories);
        }

        /// <summary>Prepare from the original with additional explicitly available, camera-scoped inputs.</summary>
        /// <remarks>Keep RequiredInputs with the output bytes. The consumer owns these private names and must
        /// bind them on the command buffer of every affected draw, then release the binding. No draw is
        /// admitted by its name. Check InputBlocker and SceneColorBlocker before use. The normal scene-color,
        /// optional history and shadow-profile contracts still apply. DirectionalLighting covers only
        /// non-instanced DIRECTIONAL LIGHTPROBE_SH STEREO_INSTANCING_ON draws. Provide one unshadowed
        /// realtime directional light and uniform nonproxy SH. This single-light projection omits other
        /// lights, shadow, cookie, mixed/baked lighting, local probes and lightmaps. Do not opt in if
        /// those approximations are unacceptable, the shader is also drawn by index or users are shared.</remarks>
        public static StereoBlitResult PrepareStereoRendering(byte[] source, IReadOnlyList<StereoBlit> draws,
            MissingAuxiliaryShadowProfile shadowProfile, StereoRenderingInputs availableInputs,
            bool repairStaticEyes = false, CancellationToken token = default,
            bool deferOpaqueReaders = false, uint? expectedContentCrc32 = null, bool sharedViewport = false,
            IReadOnlyCollection<string> approvedPackedHistories = null)
            => PrepareStereoRenderingWithRepairs(source, draws, shadowProfile, availableInputs, StereoProgramRepairs.None,
                repairStaticEyes, token, deferOpaqueReaders, expectedContentCrc32, sharedViewport, approvedPackedHistories);

        /// <summary>Prepare the same camera and scene-color contract with explicit permission
        /// for independently proved program repairs. Only enable repairs appropriate to the host.</summary>
        public static StereoBlitResult PrepareStereoRenderingWithRepairs(byte[] source, IReadOnlyList<StereoBlit> draws,
            MissingAuxiliaryShadowProfile shadowProfile, StereoRenderingInputs availableInputs, StereoProgramRepairs programRepairs,
            bool repairStaticEyes = false, CancellationToken token = default,
            bool deferOpaqueReaders = false, uint? expectedContentCrc32 = null, bool sharedViewport = false,
            IReadOnlyCollection<string> approvedPackedHistories = null)
            => PrepareStereoRenderingWithRepairs(source, draws, shadowProfile, availableInputs, programRepairs,
                repairStaticEyes, token, deferOpaqueReaders, expectedContentCrc32, sharedViewport, approvedPackedHistories, null);

        /// <summary>Additionally request a verified transparent prefix for the native opaque copy.
        /// Check DrawBeforeOpaqueCopy before installing the corresponding stock draw pass.</summary>
        public static StereoBlitResult PrepareStereoRenderingWithRepairs(byte[] source, IReadOnlyList<StereoBlit> draws,
            MissingAuxiliaryShadowProfile shadowProfile, StereoRenderingInputs availableInputs, StereoProgramRepairs programRepairs,
            bool repairStaticEyes, CancellationToken token, bool deferOpaqueReaders, uint? expectedContentCrc32,
            bool sharedViewport, IReadOnlyCollection<string> approvedPackedHistories, OpaqueColorPrefix prefix)
            => PrepareStereoRenderingWithRepairs(source, draws, shadowProfile, availableInputs, programRepairs,
                repairStaticEyes, token, deferOpaqueReaders, expectedContentCrc32, sharedViewport, approvedPackedHistories, prefix, null);

        /// <summary>Keep independently owned foreground meshes out of a deferred scene-color copy.
        /// The host supplies prefab addresses and guarantees their opaque material state and
        /// foreground role throughout use. No foreground ordering is assumed by default.</summary>
        public static StereoBlitResult PrepareStereoRenderingWithRepairs(byte[] source, IReadOnlyList<StereoBlit> draws,
            MissingAuxiliaryShadowProfile shadowProfile, StereoRenderingInputs availableInputs, StereoProgramRepairs programRepairs,
            bool repairStaticEyes, CancellationToken token, bool deferOpaqueReaders, uint? expectedContentCrc32,
            bool sharedViewport, IReadOnlyCollection<string> approvedPackedHistories, OpaqueColorPrefix prefix,
            IReadOnlyCollection<string> foregroundPrefabs)
            => PrepareStereoRenderingWithRepairs(source, draws, shadowProfile, availableInputs, programRepairs,
                repairStaticEyes, token, deferOpaqueReaders, expectedContentCrc32, sharedViewport, approvedPackedHistories,
                prefix, foregroundPrefabs, default);

        /// <summary>Also apply the scene compatibility options certified by the caller.</summary>
        public static StereoBlitResult PrepareStereoRenderingWithRepairs(byte[] source, IReadOnlyList<StereoBlit> draws,
            MissingAuxiliaryShadowProfile shadowProfile, StereoRenderingInputs availableInputs, StereoProgramRepairs programRepairs,
            bool repairStaticEyes, CancellationToken token, bool deferOpaqueReaders, uint? expectedContentCrc32,
            bool sharedViewport, IReadOnlyCollection<string> approvedPackedHistories, OpaqueColorPrefix prefix,
            IReadOnlyCollection<string> foregroundPrefabs, StereoSceneCompatibility sceneCompatibility)
        {
            const StereoProgramRepairs allowed = StereoProgramRepairs.LayerParity |
                StereoProgramRepairs.CameraArrayBounds | StereoProgramRepairs.PointTopology | StereoProgramRepairs.PreferPhysicalCameraEye |
                StereoProgramRepairs.UnlitForwardBase | StereoProgramRepairs.RangeRelativeFalloff |
                StereoProgramRepairs.NativeForwardVariants | StereoProgramRepairs.PreserveUnlitGlobals |
                StereoProgramRepairs.DisableUnprovidedLightVolumes | StereoProgramRepairs.UrpEnvironmentColor |
                StereoProgramRepairs.DirectionalVertexLighting | StereoProgramRepairs.InactiveSoftParticles |
                StereoProgramRepairs.MissingDefaultScriptAssembly | StereoProgramRepairs.SpriteDestinationBlend |
                StereoProgramRepairs.LegacyTextMeshProMaterial | StereoProgramRepairs.NativeParticlePasses |
                StereoProgramRepairs.SingleDirectionalVertexBillboard | StereoProgramRepairs.NativeMonoDirectionalMeshes |
                StereoProgramRepairs.PreserveNativeMeshGlobals | StereoProgramRepairs.ZeroFadeShadowFallback |
                StereoProgramRepairs.BillboardVertexLighting | StereoProgramRepairs.UnshadowedMeshForwardFallback |
                StereoProgramRepairs.NativeTessellatedUnlit | StereoProgramRepairs.OrderedLightRecordCamera |
                StereoProgramRepairs.SharedFragmentLights | StereoProgramRepairs.LegacyTextScale |
                StereoProgramRepairs.NativeMainLightShadows | StereoProgramRepairs.PerObjectFragmentLights |
                StereoProgramRepairs.UnpackedTextMapping | StereoProgramRepairs.NonEmissiveText |
                StereoProgramRepairs.PerObjectBillboardLights;
            if ((programRepairs & (StereoProgramRepairs.PreferPhysicalCameraEye | StereoProgramRepairs.CameraArrayBounds))
                == StereoProgramRepairs.PreferPhysicalCameraEye)
                throw new ArgumentException("Physical camera lookup requires the bounded fallback", nameof(programRepairs));
            if ((programRepairs & ~allowed) != 0) throw new ArgumentOutOfRangeException(nameof(programRepairs));
            const StereoRenderingInputs known = StereoRenderingInputs.FullscreenCamera |
                StereoRenderingInputs.DirectionalLighting | StereoRenderingInputs.PunctualLighting | StereoRenderingInputs.NativeBloomFog |
                StereoRenderingInputs.NativeTransparentDepth | StereoRenderingInputs.OpaqueDepthPrepass |
                StereoRenderingInputs.ProjectedSpotCookie | StereoRenderingInputs.LayeredSceneColor |
                StereoRenderingInputs.OffscreenLighting | StereoRenderingInputs.OffscreenSelfSampling |
                StereoRenderingInputs.FullscreenOpaqueDepth | StereoRenderingInputs.ReflectionLighting |
                StereoRenderingInputs.OpaqueCaptureOrder | StereoRenderingInputs.FullscreenDepthNormals |
                StereoRenderingInputs.TransparentParticleColor | StereoRenderingInputs.SceneCamera;
            if ((availableInputs & (StereoRenderingInputs.PunctualLighting | StereoRenderingInputs.DirectionalLighting))
                == StereoRenderingInputs.PunctualLighting)
                throw new ArgumentException("Punctual passes require the directional base path", nameof(availableInputs));
            if ((availableInputs & ~known) != 0) throw new ArgumentOutOfRangeException(nameof(availableInputs));
            HashSet<string> histories = null;
            if (approvedPackedHistories != null)
            {
                histories = new HashSet<string>(approvedPackedHistories, StringComparer.Ordinal);
                if (histories.Contains(null) || histories.Contains(string.Empty))
                    throw new ArgumentException("Invalid approved history binding", nameof(approvedPackedHistories));
            }
            return PrepareStereo(source, draws, true, repairStaticEyes, deferOpaqueReaders, token,
                expectedContentCrc32, sharedViewport, shadowProfile, histories, availableInputs, programRepairs, prefix, foregroundPrefabs, sceneCompatibility);
        }

        private static StereoBlitResult PrepareStereo(byte[] source, IReadOnlyList<StereoBlit> draws,
            bool prepareSceneColor, bool repairStaticEyes, bool deferOpaqueReaders, CancellationToken token,
            uint? expectedContentCrc32 = null, bool sharedViewport = false, MissingAuxiliaryShadowProfile shadowProfile = null,
            ISet<string> approvedPackedHistories = null, StereoRenderingInputs availableInputs = StereoRenderingInputs.None,
            StereoProgramRepairs programRepairs = StereoProgramRepairs.None, OpaqueColorPrefix prefix = null,
            IReadOnlyCollection<string> foregroundPrefabs = null, StereoSceneCompatibility sceneCompatibility = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (draws == null) throw new ArgumentNullException(nameof(draws));
            token.ThrowIfCancellationRequested();
            var limits = new BundleConversionOptions();
            if (source.Length > limits.MaximumInputBytes) throw new ArgumentException("Input size limit exceeded", nameof(source));
            using var unpacked = expectedContentCrc32.HasValue
                ? BundleContentChecksum.VerifyCrc32ForLoad(source, checked((int)limits.MaximumDecompressedBundleBytes),
                    expectedContentCrc32.Value, token)
                : null;
            var result = new StereoBlitResult
            {
                Status = new StereoBlitStatus[draws.Count], PackedArrays = new PackedStereoBlitArrays[draws.Count],
            };
            if (draws.Count == 0 && !prepareSceneColor) return result;
            var manager = new AssetsManager();
            var check = new AssetsManager();
            try
            {
                var bundle = Load(manager, source, "blit.bundle", limits, token, unpacked);
                var original = Capture(manager, bundle, token);
                // Another serialized member can have external PPtrs into this one. Retain such
                // archives until those cross-member material users have an ownership proof.
                int index = original.FindIndex(x => x.Objects != null);
                if (index < 0 || original.FindLastIndex(x => x.Objects != null) != index)
                {
                    if (prepareSceneColor) result.SceneColorBlocker = "Unknown or shared serialized member ownership";
                    return result;
                }
                var member = original[index];
                var assets = ReadAssetsFile(manager, bundle, index);
                var file = assets.file;
                bool cameraAvailable = (availableInputs & StereoRenderingInputs.FullscreenCamera) != 0;
                bool unlit = (programRepairs & StereoProgramRepairs.UnlitForwardBase) != 0;
                var directional = PrepareForwardPlan(manager, assets, availableInputs, programRepairs,
                    sharedViewport, repairStaticEyes, token);
                // Reuse only program-intrinsic intervals across shader owners. A
                // new request cannot inherit another bundle's declarations or masks.
                using var addressFacts = directional?.NativeVariants == true ? Core.DxbcAddressRequestScope.Begin() : null;
                var captures = prepareSceneColor ? new SceneColorPlan(repairStaticEyes, sharedViewport)
                    { Prefix = prefix, ShadowProfile = shadowProfile, Directional = directional, ForegroundPrefabs = foregroundPrefabs,
                      AdditionalForeground = prefix == null && sharedViewport && deferOpaqueReaders && !member.Endianness &&
                          (availableInputs & StereoRenderingInputs.OpaqueCaptureOrder) != 0
                          ? sceneCompatibility.OpaqueForeground ?? System.Array.Empty<string>() : null,
                      CheckTrailQueue = directional?.NativeVariants == true && unlit &&
                          (programRepairs & StereoProgramRepairs.NativeParticlePasses) != 0,
                      LateParticles = sharedViewport && repairStaticEyes && (availableInputs & StereoRenderingInputs.TransparentParticleColor) != 0,
                      SceneCamera = sharedViewport && !member.Endianness && (availableInputs & StereoRenderingInputs.SceneCamera) != 0,
                      AllowBlitDepth = sharedViewport && draws.Count != 0 && (availableInputs & StereoRenderingInputs.FullscreenOpaqueDepth) != 0,
                      DiscoverLayers = prefix == null && sharedViewport && (availableInputs & StereoRenderingInputs.LayeredSceneColor) != 0,
                      TextScale = (programRepairs & StereoProgramRepairs.LegacyTextScale) != 0 ? new TextScalePlan(programRepairs, sharedViewport && repairStaticEyes) : null,
                      Repairs = programRepairs &
                        (StereoProgramRepairs.LayerParity | StereoProgramRepairs.CameraArrayBounds |
                         StereoProgramRepairs.PreferPhysicalCameraEye | StereoProgramRepairs.PointTopology) } : null;
                bool changed = false;
                SortedDictionary<long, SortedDictionary<int, List<int>>> groups;
                HashSet<long> blendOwners;
                var normalsOverrides = sharedViewport && draws.Count != 0 &&
                    (availableInputs & StereoRenderingInputs.FullscreenDepthNormals) != 0 ? new HashSet<long>() : null;
                var records = (programRepairs & StereoProgramRepairs.OrderedLightRecordCamera) != 0
                    ? OrderedLightRecords.TryFind(manager, assets, member, token) : null;
                try
                {
                    captures?.Read(manager, assets, member, token,
                        preferNativeUrp: sceneCompatibility.PreferNativeUrp && draws.Count == 0);
                    if (captures != null && (captures.ReservedInputs & availableInputs) != 0)
                    {
                        result.InputBlocker = "Source already owns a requested private binding. Prepare from original bytes.";
                        return result;
                    }
                    if (captures?.NativeUrpOnly == true)
                    {
                        result.NativeUrp = true;
                        return Finish();
                    }
                    groups = ReadSceneOwners(manager, assets, member, draws, result.Status, captures, records,
                        sceneCompatibility, availableInputs, normalsOverrides, token, out blendOwners);
                    captures?.Apply(manager, assets, member, result, deferOpaqueReaders, token);
                }
                catch (UnsupportedShaderException e) when (prepareSceneColor)
                {
                    result.SceneColorBlocker = e.Message;
                    return result;
                }
                changed = result.RemovedGrabPasses != 0 || result.RepairedEyeShaders != 0 || result.RemovedShadowPasses != 0
                    || result.PointTopologyPrograms != 0 || result.BoundedCameraPrograms != 0 || result.LayerParityPrograms != 0;
                void CommitObject(AssetFileInfo info, AssetTypeValueField value)
                {
                    if (captures?.Prefix != null) captures.RecordPrefixShader(info.PathId, value);
                    var bytes = value.WriteToByteArray(member.Endianness);
                    info.SetNewData(bytes);
                    member.Objects[info.PathId].Payload = BundleScriptStripper.ObjectSpan.FromBytes(bytes);
                    changed = true;
                }
                captures?.ApplyTrailQueue(file, result, CommitObject);
                directional?.IsolateEmissiveParticleOwners(manager, assets, member, source, CommitObject, token);
                directional?.ValidatePackedUnshadowedScene(manager, assets, token);
                result.DirectionalLighting = directional?.Apply(file, member, CommitObject, token);
                directional?.PublishFeedbackTargets(result);
                if (captures?.SkyArchive != null && directional?.EnclosingRenderer is long outer && outer != 0)
                    result.OrderedEnclosingSky = captures.OrderEnclosingSky(manager, assets, member, outer,
                        sceneCompatibility.EnclosingSky, CommitObject, token);
                result.RepairedEyeShaders += directional?.RepairedEyeShaders ?? 0;
                result.UnlitForwardPasses = directional?.UnlitPasses ?? 0;
                result.PreservedGlobalPasses = directional?.NativeGlobalPasses ?? 0;
                result.NativeBloomFogPasses = directional?.NativeBloomPasses ?? 0;
                result.NativeMainLightShadowPasses = directional?.NativeMainLightShadowPasses ?? 0;
                if (directional?.RequiresNativeDepth == true) result.RequiredInputs |= StereoRenderingInputs.NativeTransparentDepth;
                if (directional?.RequiresOpaqueDepth == true) result.RequiredInputs |= StereoRenderingInputs.OpaqueDepthPrepass;
                if (result.NativeBloomFogPasses != 0) result.RequiredInputs |= StereoRenderingInputs.NativeBloomFog;
                if (result.DirectionalLighting != null)
                {
                    result.RequiredInputs |= StereoRenderingInputs.DirectionalLighting;
                    if (directional.RequiresOffscreenLighting) result.RequiredInputs |= StereoRenderingInputs.OffscreenLighting;
                    result.ReflectionLightingLayers = directional.ReflectionLightingLayers;
                    if (result.ReflectionLightingLayers != 0) result.RequiredInputs |= StereoRenderingInputs.ReflectionLighting;
                    if (result.DirectionalLighting.PointShaders + result.DirectionalLighting.SpotShaders != 0)
                        result.RequiredInputs |= StereoRenderingInputs.PunctualLighting;
                    if (directional.RequiresProjectedSpot)
                        result.RequiredInputs |= StereoRenderingInputs.ProjectedSpotCookie;
                }
                SortedSet<string> depthMaterials = null;
                List<int> normalsReaders = null;
                List<string> blends = null;
                foreach (var group in groups)
                {
                    token.ThrowIfCancellationRequested();
                    var info = file.GetAssetInfo(group.Key);
                    var shader = manager.GetBaseField(assets, info);
                    try
                    {
                        if (!ShaderSerializationSchema.TryRead(shader, out var schema) || !schema.IsPlayer && !schema.HasLocalKeywordArrays) continue;
                        var form = Field(shader, "m_ParsedForm");
                        var subs = Items(form, "m_SubShaders");
                        if (subs.Count != 1) continue;
                        var passes = Items(subs[0], "m_Passes");
                        if (schema.IsPlayer)
                        {
                            var inspection = Unity2021ShaderSchema.Inspect(shader);
                            if (cameraAvailable && PackedStereoBlitRule.HasSceneCameraBinding(inspection))
                            {
                                // Discard any earlier staged writes. A prepared copy cannot define its own input plan.
                                return new StereoBlitResult
                                {
                                    InputBlocker = "Packed fullscreen camera name already owned. Prepare from original bytes.",
                                    Status = new StereoBlitStatus[draws.Count], PackedArrays = new PackedStereoBlitArrays[draws.Count],
                                };
                            }
                            AssetTypeValueField replacement = null;
                            foreach (var draw in group.Value)
                            {
                                token.ThrowIfCancellationRequested();
                                var entry = draws[draw.Value[0]];
                                if (entry.AdditionalColors != null || (uint)entry.Pass >= (uint)passes.Count) continue;
                                try
                                {
                                    var outcome = PackedStereoBlitRule.Prepare(shader, passes[entry.Pass], member.UnityVersion,
                                        entry, inspection, member.Endianness, approvedPackedHistories,
                                        entry.UseDepthNormals && normalsOverrides != null && !normalsOverrides.Contains(group.Key),
                                        out var preparedShader, out var aliases, out bool readsDepthNormals);
                                    if (preparedShader != null) replacement = preparedShader;
                                    foreach (int request in draw.Value)
                                    {
                                        result.Status[request] = outcome;
                                        result.PackedArrays[request] = aliases;
                                        if (readsDepthNormals) (normalsReaders ??= new List<int>()).Add(request);
                                    }
                                }
                                catch (UnsupportedShaderException) { }
                            }
                            if (replacement != null) CommitObject(info, replacement);
                            else if (cameraAvailable && PackedStereoBlitRule.BindSceneCamera(shader, member.UnityVersion,
                                inspection, passes, group.Value.Keys))
                            {
                                CommitObject(info, shader);
                                result.RequiredInputs |= StereoRenderingInputs.FullscreenCamera;
                            }
                            continue;
                        }
                        var properties = ShaderMaterialProperties.Read(Items(Field(form, "m_PropInfo"), "m_Props"), member.UnityVersion);
                        var layout = ShaderProgramLayout.Read(shader, schema.EntrySize, member.UnityVersion, true);
                        if (layout.IsMixed) continue;
                        var programs = new List<byte[]>(layout.TargetPrograms);
                        int initial = programs.Count;
                        int aligned = 0;
                        bool retainedGlobal = false;
                        var required = StereoRenderingInputs.None;
                        foreach (var draw in group.Value)
                        {
                            token.ThrowIfCancellationRequested();
                            var entry = draws[draw.Value[0]];
                            if ((uint)entry.Pass >= (uint)passes.Count) continue;
                            if (entry.AdditionalColors != null && entry.AdditionalColors.Any(color =>
                                !DirectionalLightingPlan.IsUserGlobal(color) || StereoBlitResult.IsLightVolumeInput(color) ||
                                NativeBindingRequirements.Texture(color, 2) != null || properties.ContainsKey(color) ||
                                ShaderSerializationSchema.NonModifiableTextures(shader).Any(t => Text(t, "first") == color))) continue;
                            int mark = programs.Count;
                            var pass = passes[entry.Pass];
                            var copy = pass.Clone();
                            StereoBlitStatus outcome;
                            bool blendsCamera = false;
                            bool depth = entry.UseOpaqueDepth && captures?.BlitDepthReaders?.Contains(group.Key) == true &&
                                passes.Count == 1 && !properties.Keys.Any(StereoBlitResult.IsNativeTransparentDepthInput) &&
                                !ShaderSerializationSchema.NonModifiableTextures(shader).Any(t => StereoBlitResult.IsNativeTransparentDepthInput(Text(t, "first")));
                            if (depth && DirectionalLightingPlan.TryBindBlitDepth(copy, entry.Source, programs))
                            {
                                required |= StereoRenderingInputs.FullscreenOpaqueDepth;
                                outcome = StereoBlitStatus.PreservedStereoSelectors;
                            }
                            else
                            {
                                // An otherwise shared shader has permission for this private alias only.
                                if (result.Status[draw.Value[0]] == StereoBlitStatus.Shared) continue;
                                if (depth) copy = pass.Clone();
                                // Keep the authored name and type, without inferring an alias or a value.
                                bool HasLightMode(AssetTypeValueField field) => !field["m_Tags"].IsDummy &&
                                    Items(Field(field, "m_Tags"), "tags").Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase));
                                var state = Field(pass, "m_State");
                                bool keep = directional?.NativeVariants == true && unlit && passes.Count == 1 &&
                                    (programRepairs & StereoProgramRepairs.PreserveUnlitGlobals) != 0 &&
                                    !Field(state, "lighting").AsBool && !HasLightMode(pass) && !HasLightMode(state);
                                bool RetainUniform(string name)
                                {
                                    if (!DirectionalLightingPlan.IsUserGlobal(name) || StereoBlitResult.IsLightVolumeInput(name)) return false;
                                    retainedGlobal = true;
                                    return true;
                                }
                                try
                                {
                                    const int CullBack = 2, SrcColor = 3, OneMinusSrcColor = 6;
                                    bool checkBlend = entry.CheckCameraBlend && blendOwners?.Contains(group.Key) == true &&
                                        passes.Count == 1 && draw.Value.Count == 1 && group.Value.Count == 1 && !entry.HasAdditionalColors &&
                                        DirectionalLightingPlan.HasFixedBlendState(state, CullBack, 0, SrcColor, OneMinusSrcColor) &&
                                        !ShaderSerializationSchema.NonModifiableTextures(shader).Any(t => Text(t, "first") == entry.Source);
                                    outcome = StereoBlitRule.Append(copy, entry.Source, properties, programs, checkBlend, out blendsCamera,
                                        repairStaticEyes: repairStaticEyes, retainUniform: keep ? RetainUniform : null, additionalColors: entry.AdditionalColors);
                                }
                                catch (UnsupportedShaderException)
                                {
                                    programs.RemoveRange(mark, programs.Count - mark);
                                    continue;
                                }
                                if (outcome != StereoBlitStatus.Added && programs.Count > mark) aligned++;
                            }
                            if (outcome == StereoBlitStatus.Added || programs.Count > mark)
                            {
                                passes[entry.Pass] = copy;
                                // Keep successful changes independent of a failed camera alias.
                                if (cameraAvailable && outcome != StereoBlitStatus.Added) copy = copy.Clone();
                            }
                            if (cameraAvailable && outcome != StereoBlitStatus.Added
                                && StereoBlitRule.TryBindSceneCamera(copy, programs))
                            {
                                passes[entry.Pass] = copy;
                                required |= StereoRenderingInputs.FullscreenCamera;
                            }
                            if (blendsCamera && mark == programs.Count)
                                (blends ??= new()).Add(entry.Material);
                            foreach (int request in draw.Value) result.Status[request] = outcome;
                        }
                        if (initial == programs.Count) continue;
                        WriteCameraPrograms(shader, schema, member.UnityVersion, layout, programs);
                        CommitObject(info, shader);
                        result.AlignedFullscreenLayers += aligned;
                        if (retainedGlobal) result.PreservedGlobalPasses++;
                        result.RequiredInputs |= required;
                        if ((required & StereoRenderingInputs.FullscreenOpaqueDepth) != 0)
                            foreach (int request in group.Value[0])
                                (depthMaterials ??= new SortedSet<string>(StringComparer.Ordinal)).Add(draws[request].Material);
                    }
                    catch (UnsupportedShaderException)
                    {
                        foreach (var draw in group.Value)
                            foreach (int request in draw.Value) result.Status[request] = StereoBlitStatus.Unsupported;
                    }
                }
                if (blends != null) result.CameraBlendMaterials = blends.ToArray();
                if (depthMaterials != null) result.FullscreenDepthMaterials = depthMaterials.ToArray();
                if (normalsReaders != null)
                {
                    var readers = new List<(string, int)>(normalsReaders.Count);
                    foreach (int request in normalsReaders)
                        if (result.Status[request] == StereoBlitStatus.PreservedStereoSelectors)
                            readers.Add((draws[request].Material, draws[request].Pass));
                    if (readers.Count != 0)
                    {
                        result.FullscreenDepthNormalsReaders = readers.ToArray();
                        result.RequiredInputs |= StereoRenderingInputs.FullscreenDepthNormals;
                    }
                }
                if (records != null) result.OrderedLightRecordEmitters = records.TryApply(source, CommitObject, sceneCompatibility.LightRecords);
                if (captures?.TextScale != null)
                {
                    result.RetargetedTextShaders = captures.TextScale.Apply(manager, assets, member, CommitObject, token);
                    result.NonEmissiveTextShaders = captures.TextScale.NonEmissiveShaders;
                    result.RepairedEyeShaders += captures.TextScale.StereoShaders;
                }
                captures?.FinishOpaqueOrder(manager, assets, member, result, source, CommitObject, token);
                if (captures?.Prefix != null)
                    result.DrawBeforeOpaqueCopy = captures.TryPreparePrefix(manager, assets, member, result, source, CommitObject);
                if (result.DrawBeforeOpaqueCopy && captures.DiscoverLayers)
                    result.RequiredInputs |= StereoRenderingInputs.LayeredSceneColor;
                return Finish();

                StereoBlitResult Finish()
                {
                    if (sceneCompatibility.UpgradeSerializedFields || (programRepairs & StereoProgramRepairs.LegacyTextMeshProMaterial) != 0)
                    {
                        result.RemappedSerializedFields = UpgradeSerializedFields(manager, assets, member, token,
                            fontOnly: !sceneCompatibility.UpgradeSerializedFields, out int fontMaterials);
                        result.RemappedFontMaterialTypes = fontMaterials;
                    }
                    if (!result.NativeUrp)
                    {
                        if (sceneCompatibility.SourceLayer != sceneCompatibility.DestinationLayer)
                            result.RemappedLayerObjects = TryRemapDedicatedCameraLayer(sceneCompatibility, manager, assets, member, CommitObject, token);
                        captures?.BindSceneCamera(manager, assets, member, result, CommitObject, token);
                        if (captures?.InputArchive != null)
                            FindInputPrefabs(manager, assets, captures, member, result, token);
                    }
                    if (!changed && result.RemappedSerializedFields == 0) return result;
                    var scratch = new byte[StreamBufferSizeBytes];
                    foreach (var info in file.AssetInfos)
                    {
                        if (info.Replacer == null)
                            info.Replacer = new BundleScriptStripper.BorrowedObjectReplacer(member.Objects[info.PathId].Payload, scratch, token);
                    }
                    bundle.file.BlockAndDirInfo.DirectoryInfos[index].SetNewData(file);
                    byte[] output = BundleScriptStripper.WriteConvertedBundle(bundle.file,
                        (int)Math.Min(int.MaxValue, limits.MaximumDecompressedBundleBytes), limits.MaximumInputBytes, token);
                    var verified = Load(check, output, "stereo.bundle", limits, token);
                    // Changed objects have explicit expected serialized bytes. No verification exemptions.
                    Verify(original, Capture(check, verified, token), new Dictionary<string, Dictionary<long, ShaderRewrite>>(),
                        check, verified, token, out _);
                    result.BundleBytes = output;
                    return result;
                }
            }
            catch (BundleRejected e) { throw new InvalidDataException(e.Message, e); }
            catch (ShaderValidationException e) { throw new InvalidDataException(e.Message, e); }
            finally { check.UnloadAll(true); manager.UnloadAll(true); }
        }

        // Avoid loading every prefab a second time just to locate embedded targets and text.
        private static void FindInputPrefabs(AssetsManager manager, AssetsFileInstance assets, SceneColorPlan scene,
            MemberSnapshot member, StereoBlitResult result, CancellationToken token)
        {
            // Loading an otherwise unused camera also loads its target and binds it until
            // teardown. A camera in the preload table alone is not a reason to do that.
            bool register = (result.RequiredInputs & StereoRenderingInputs.OffscreenLighting) != 0 ||
                result.SelfSampledColorTargets.Length != 0;
            HashSet<long> cameras = null;
            foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Camera))
            {
                token.ThrowIfCancellationRequested();
                var target = CameraTarget(manager, assets, manager.GetBaseField(assets, info));
                if (!SingleSliceCameraTarget(target)) continue;
                string depth = target["m_DepthStencilFormat"].IsDummy ? "m_DepthFormat" : "m_DepthStencilFormat";
                if (register || !target[depth].IsDummy && Number(target, depth) == 0)
                    (cameras ??= new HashSet<long>()).Add(info.PathId);
            }
            HashSet<int> textTypes = null;
            if (result.RemappedFontMaterialTypes != 0 || result.RetargetedTextShaders != 0)
            {
                for (int i = 0; i < assets.file.Metadata.TypeTreeTypes.Count; ++i)
                {
                    token.ThrowIfCancellationRequested();
                    var script = LocalComponentScript(assets.file, member, i);
                    if (script != null && TextScript(manager.ReadObjectTree(assets, script)) is TextOwner.Component or TextOwner.Ui)
                        (textTypes ??= new HashSet<int>()).Add(i);
                }
            }
            if (cameras == null && textTypes == null) return;
            var table = Items(scene.InputArchive, "m_PreloadTable");
            List<(string Address, bool Camera, bool Text)> selected = null;
            foreach (var pair in Items(scene.InputArchive, "m_Container"))
            {
                token.ThrowIfCancellationRequested();
                string address = Text(pair, "first");
                // The existing address table maps duplicate and external names to zero.
                if (!scene.InputAddresses.TryGetValue(address, out long rootId) || rootId == 0 ||
                    !member.Objects.TryGetValue(rootId, out var root) || root.Type != (int)AssetClassID.GameObject) continue;
                var entry = Field(pair, "second");
                long start = Number(entry, "preloadIndex"), count = Number(entry, "preloadSize");
                if (start < 0 || count <= 0 || start > table.Count - count) continue;
                bool camera = false, text = false;
                for (int i = (int)start; i < start + count; ++i)
                {
                    var dependency = table[i];
                    if (Number(dependency, "m_FileID") != 0) continue;
                    long id = Number(dependency, "m_PathID");
                    if (cameras?.Contains(id) == true) camera = true;
                    if (textTypes != null && member.Objects.TryGetValue(id, out var item) &&
                        textTypes.Contains(item.TypeIndex)) text = true;
                    if ((camera || cameras == null) && (text || textTypes == null)) break;
                }
                if (camera || text) (selected ??= new()).Add((address, camera, text));
            }
            if (selected == null) return;
            selected.Sort(static (a, b) => string.CompareOrdinal(a.Address, b.Address));
            result.InputPrefabs = selected.ToArray();
        }

        // Group repeated requests by the serialized owner, never by shader display name.
        private static SortedDictionary<long, SortedDictionary<int, List<int>>> ReadSceneOwners(AssetsManager manager,
            AssetsFileInstance assets, MemberSnapshot member, IReadOnlyList<StereoBlit> draws,
            StereoBlitStatus[] status, SceneColorPlan captures, OrderedLightRecords records,
            StereoSceneCompatibility scene, StereoRenderingInputs inputs, HashSet<long> normalsOverrides, CancellationToken token,
            out HashSet<long> blendOwners)
        {
            blendOwners = null;
            var addresses = new Dictionary<string, long>(StringComparer.Ordinal);
            var file = assets.file;
            var roots = file.GetAssetsOfType(AssetClassID.AssetBundle);
            AssetTypeValueField archive = null;
            foreach (var root in roots)
            {
                archive = manager.GetBaseField(assets, root);
                foreach (var pair in Items(archive, "m_Container"))
                {
                    string address = Text(pair, "first");
                    var pointer = Field(Field(pair, "second"), "asset");
                    if (records != null && Number(pointer, "m_FileID") == 0)
                        records.ObserveExternalOwner(Number(pointer, "m_PathID"));
                    addresses[address] = !addresses.ContainsKey(address) && Number(pointer, "m_FileID") == 0 ?
                        Number(pointer, "m_PathID") : 0;
                }
            }
            if (scene.UpgradeSerializedFields && roots.Count == 1 && captures != null)
            {
                captures.InputArchive = archive;
                captures.InputAddresses = addresses;
            }
            if (scene.EnclosingSky != null && roots.Count == 1 && captures?.Directional != null)
                captures.SkyArchive = archive;
            if (captures?.DiscoverLayers == true && roots.Count == 1)
                captures.FindLayers(manager, assets, member, archive, addresses, scene.CaptureBackground, token);
            if (captures?.HasForeground == true && !captures.Empty && roots.Count == 1)
                captures.FindForeground(member, archive, addresses, token);
            captures?.ResolvePrefix(addresses, draws);
            var directional = captures?.Directional;
            if ((inputs & StereoRenderingInputs.OffscreenSelfSampling) != 0 && roots.Count == 1)
                directional?.FindFeedbackTargets(manager, assets, addresses, scene.FeedbackWriter, token);
            var skyboxAddresses = scene.SkyboxMaterials;
            HashSet<long> skyboxMaterials = null;
            if (directional != null && skyboxAddresses != null)
                foreach (string address in skyboxAddresses)
                    if (!string.IsNullOrEmpty(address) && addresses.TryGetValue(address, out long materialId) && materialId != 0)
                        (skyboxMaterials ??= new HashSet<long>()).Add(materialId);
            var materials = new Dictionary<long, long>();
            var shared = new HashSet<long>();
            var ownerCounts = new Dictionary<long, int>();
            var requestedOwners = new Dictionary<long, HashSet<long>>();
            Dictionary<long, HashSet<string>> extraColors = null;
            Dictionary<long, string> blendMaterials = null;
            for (int i = 0; i < draws.Count; ++i)
            {
                var draw = draws[i];
                if (draw.CheckCameraBlend && draw.Pass == 0 && roots.Count == 1 &&
                    addresses.TryGetValue(draw.Material, out long mat) && mat != 0)
                    (blendMaterials ??= new())[mat] = draw.Material;
                if (draw.AdditionalColors == null || !addresses.TryGetValue(draw.Material, out long owner) || owner == 0) continue;
                extraColors ??= new Dictionary<long, HashSet<string>>();
                if (!extraColors.TryGetValue(owner, out var globals))
                    extraColors.Add(owner, globals = new HashSet<string>(StringComparer.Ordinal));
                globals.UnionWith(draw.AdditionalColors);
            }
            captures?.CheckParticleOrder(file);
            // The host has classified uses by address. A second key bypasses that proof.
            if (blendMaterials != null)
                foreach (var pair in Items(archive, "m_Container"))
                {
                    var ptr = Field(Field(pair, "second"), "asset");
                    long mat = Number(ptr, "m_PathID");
                    if (Number(ptr, "m_FileID") == 0 && blendMaterials.TryGetValue(mat, out var name) && Text(pair, "first") != name)
                        blendMaterials.Remove(mat);
                }
            foreach (var info in file.GetAssetsOfType(AssetClassID.Material))
            {
                token.ThrowIfCancellationRequested();
                var material = manager.GetBaseField(assets, info);
                directional?.ObserveLayeredMaterialTag(material);
                captures?.Directional?.ObserveMonoMeshMaterial(material);
                captures?.RecordForegroundMaterial(info.PathId, material);
                var shader = Field(material, "m_Shader");
                long id = Number(shader, "m_PathID");
                if (captures?.LateParticles == true)
                    captures.ObserveParticleOrder(Number(shader, "m_FileID") == 0 ? id : 0, info.PathId, material);
                if (captures?.CheckTrailQueue == true)
                {
                    captures.ObserveTrailMaterial(Number(shader, "m_FileID") == 0 ? id : 0, info.PathId, material);
                    if (captures.TracksTrail(info.PathId) && (roots.Count != 1 || addresses.ContainsValue(info.PathId)))
                        captures.CheckTrailQueue = false;
                }
                if (Number(shader, "m_FileID") != 0 || id == 0 ||
                    !member.Objects.TryGetValue(id, out var asset) || asset.Type != (int)AssetClassID.Shader) continue;
                ownerCounts.TryGetValue(id, out int ownerCount);
                ownerCounts[id] = ownerCount + 1;
                materials.Add(info.PathId, id);
                if (blendMaterials?.ContainsKey(info.PathId) == true && !Field(material, "m_EnableInstancingVariants").AsBool &&
                    Items(material, "disabledShaderPasses").Count == 0 && Items(material, "stringTagMap").Count == 0)
                    (blendOwners ??= new()).Add(id);
                HashSet<string> globals = null;
                if (extraColors?.TryGetValue(info.PathId, out globals) == true || normalsOverrides != null)
                    foreach (var map in Field(material, "m_SavedProperties").Children)
                        if (map.FieldName is "m_TexEnvs" or "m_Floats" or "m_Colors" or "m_Ints")
                            foreach (var pair in ShaderFields.Array(map).Children)
                            {
                                string name = Text(pair, "first");
                                if (globals?.Contains(name) == true) shared.Add(id);
                                if (PackedStereoBlitRule.IsDepthNormalsInput(name))
                                    normalsOverrides?.Add(id);
                            }
                if (captures?.BlitDepthReaders?.Contains(id) == true &&
                    (skyboxMaterials?.Contains(info.PathId) == true || !DirectionalLightingPlan.IsOpaqueDepthMaterial(material)))
                    captures.BlitDepthReaders.Remove(id);
                captures?.RecordOwner(id, info.PathId, material, skyboxMaterials?.Contains(info.PathId) == true);
                if (captures?.TracksParticleColor(id) == true && (roots.Count != 1 || addresses.ContainsValue(info.PathId)))
                    captures.ExcludeParticleColor(id);
                directional?.RecordEmissiveMaterial(info, material, id);
            }
            var groups = new SortedDictionary<long, SortedDictionary<int, List<int>>>();
            for (int i = 0; i < draws.Count; i++)
            {
                var draw = draws[i];
                if (string.IsNullOrEmpty(draw.Material) || string.IsNullOrEmpty(draw.Source) || draw.Pass < 0)
                    throw new ArgumentException("Invalid blit request", nameof(draws));
                if (!addresses.TryGetValue(draw.Material, out long id) || id == 0 || !materials.TryGetValue(id, out long shader)) continue;
                directional?.ExcludeEmissiveShader(shader);
                Require(captures == null || !captures.Contains(shader), "An indexed draw references a capture shader");
                captures?.ExcludeFullscreen(shader);
                if (!groups.TryGetValue(shader, out var passes))
                    groups.Add(shader, passes = new SortedDictionary<int, List<int>>());
                if (!passes.TryGetValue(draw.Pass, out var list)) passes.Add(draw.Pass, list = new List<int>());
                if (list.Count != 0)
                {
                    var first = draws[list[0]];
                    if (first.Source != draw.Source || first.BindPackedArrayAliases != draw.BindPackedArrayAliases
                        || first.PackedHistory != draw.PackedHistory || first.UseOpaqueDepth != draw.UseOpaqueDepth ||
                        !(first.AdditionalColors ?? System.Array.Empty<string>()).SequenceEqual(draw.AdditionalColors ?? System.Array.Empty<string>())) shared.Add(shader);
                }
                list.Add(i);
                if (ownerCounts[shader] > 1)
                {
                    if (!requestedOwners.TryGetValue(shader, out var owned)) requestedOwners.Add(shader, owned = new HashSet<long>());
                    owned.Add(id);
                }
            }
            // A shared shader needs every serialized owner to opt into the same supported route.
            foreach (var pair in requestedOwners)
            {
                long shader = pair.Key;
                if (pair.Value.Count != ownerCounts[shader]
                    || !ShaderSerializationSchema.TryRead(manager.GetBaseField(assets, file.GetAssetInfo(shader)), out var schema))
                    shared.Add(shader);
                else if (schema.IsPlayer)
                {
                    if (groups[shader].Values.Any(list => !draws[list[0]].BindPackedArrayAliases)) shared.Add(shader);
                }
                else
                {
                    // Only the private depth binding can cross an otherwise shared
                    // legacy group. Every serialized owner must request the same pass.
                    if (captures?.BlitDepthReaders?.Contains(shader) != true || groups[shader].Count != 1 ||
                        !groups[shader].TryGetValue(0, out var owned) || !draws[owned[0]].UseOpaqueDepth) shared.Add(shader);
                    else foreach (int request in owned) status[request] = StereoBlitStatus.Shared;
                }
            }
            var textScale = captures?.TextScale;
            HashSet<int> fontReaders = null;
            bool? unbakedMeshes = null;
            var templates = new Dictionary<int, AssetTypeTemplateField>();
            foreach (var info in file.AssetInfos)
            {
                token.ThrowIfCancellationRequested();
                if (records == null && groups.Count == 0 && (captures == null || captures.Empty &&
                    captures.TextScale?.HasMaterials != true &&
                    directional?.HasCandidates != true && directional?.HasEmissiveMaterials != true)) break;
                var type = (AssetClassID)member.Objects[info.PathId].Type;
                if (type == AssetClassID.AssetBundle) continue;
                if (type is AssetClassID.Camera or AssetClassID.RenderTexture or AssetClassID.ReflectionProbe)
                    captures?.TextScale?.KeepAlpha();
                if (!templates.TryGetValue(info.TypeIdOrIndex, out var template))
                {
                    template = new AssetTypeTemplateField();
                    template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                    if (!MayReference(template, false))
                    {
                        if (textScale?.CheckFontDefaults == true && MayReference(template, true))
                            (fontReaders ??= new HashSet<int>()).Add(info.TypeIdOrIndex);
                        else template = null;
                    }
                    templates.Add(info.TypeIdOrIndex, template);
                }
                if (template == null) continue;
                bool collect = textScale?.CheckFontDefaults == true;
                if (fontReaders?.Contains(info.TypeIdOrIndex) == true)
                {
                    if (collect) textScale.CheckFontReader(template, member, info.PathId, file.Metadata.Externals.Count, token);
                    continue;
                }
                bool? eligibleOwner = null;
                uint? meshLayer = null;
                bool onlyMeshBindings = true;
                SecondaryOwner? secondary = null;
                AssetTypeValueField collection = null, rendererData = null;
                BundleScriptStripper.Scan(template, member.Objects[info.PathId].Payload, member.Endianness,
                    file.Metadata.Externals.Count, token, (external, id, offset, field, pointerType) =>
                    {
                        if (collect)
                            textScale.ObserveLink(member, type, info.PathId, field, external, id);
                        if (id != 0 && captures?.LateParticles == true && pointerType == "Material" &&
                            IsArrayEntry(field, "/m_Materials/Array/"))
                            captures.CheckParticleSlot(id, external == 0 && materials.ContainsKey(id) &&
                                (type is AssetClassID.MeshRenderer or AssetClassID.SkinnedMeshRenderer || IsNativeStreamRenderer(type))
                                    ? rendererData ??= manager.GetBaseField(assets, info) : null);
                        if (external != 0 || id == 0) return;
                        if (directional?.TracksEmissiveMaterial(id) == true)
                        {
                            AssetTypeValueField particle = type == AssetClassID.ParticleSystemRenderer && pointerType == "Material"
                                ? rendererData ??= manager.GetBaseField(assets, info) : null;
                            directional.RecordEmissiveReference(id, info.PathId, field, particle);
                        }
                        if (directional != null && !(type == AssetClassID.Material && field == "/m_Shader" &&
                            materials.TryGetValue(info.PathId, out long materialShader) && materialShader == id))
                        {
                            if (type != AssetClassID.ShaderVariantCollection || pointerType != "Shader" ||
                                !directional.NeedsRendererOwner(id) || !directional.RecordWarmup(id, info.PathId,
                                    collection ??= manager.GetBaseField(assets, info), field))
                                directional.Exclude(id);
                        }
                        if (captures != null && captures.Contains(id))
                            Require(type == AssetClassID.Material && field == "/m_Shader" &&
                                materials.TryGetValue(info.PathId, out long shaderId) && shaderId == id,
                                "Capture shader has an additional non-material owner");
                        if (materials.TryGetValue(id, out long shader))
                        {
                            if (type is AssetClassID.MonoBehaviour or AssetClassID.AnimationClip)
                                records?.ObserveExternalOwner(id);
                            shared.Add(shader);
                            textScale?.Observe(manager, assets, info, type, id, field);
                            if (captures?.IsForegroundMaterial(id) == true)
                                captures.ObserveForegroundOwner(type, id, pointerType, field, info.PathId,
                                    type == AssetClassID.MeshRenderer ? rendererData ??= manager.GetBaseField(assets, info) : null);
                            if (captures?.TracksOpaqueReader(shader) == true)
                                captures.ObserveOpaqueOwner(id, pointerType, field,
                                    type is AssetClassID.MeshRenderer or AssetClassID.ParticleSystemRenderer
                                        ? rendererData ??= manager.GetBaseField(assets, info) : null);
                            if (captures?.Prefix != null && captures.PrefixOwner(id))
                                captures.ObservePrefixOwner(id, type, pointerType, field, info);
                            if (captures?.TracksTrail(id) == true)
                                captures.RecordTrailOwner(type == AssetClassID.ParticleSystemRenderer && pointerType == "Material" &&
                                    field == "/m_Materials/Array/1" && (eligibleOwner ??= HasMaterialArray(template))
                                        ? rendererData ??= manager.GetBaseField(assets, info) : null);
                            captures?.RecordMaterialReference(shader);
                            if (captures?.TracksParticleColor(shader) == true)
                                captures.ObserveParticleColor(shader, id, type == AssetClassID.ParticleSystemRenderer &&
                                    pointerType == "Material" && field == "/m_Materials/Array/0"
                                        ? rendererData ??= manager.GetBaseField(assets, info) : null);
                            if (directional != null)
                            {
                                bool slot = pointerType == "Material" && IsArrayEntry(field, "/m_Materials/Array/");
                                if (directional.CheckShadowOwners(shader))
                                    directional.RecordShadowOwner(shader, id, slot &&
                                        type is AssetClassID.MeshRenderer or AssetClassID.SkinnedMeshRenderer &&
                                        (eligibleOwner ??= HasMaterialArray(template))
                                            ? rendererData ??= manager.GetBaseField(assets, info) : null);
                                if (directional.NeedsUnbakedMesh(shader))
                                {
                                    if (slot && type is AssetClassID.MeshRenderer or AssetClassID.SkinnedMeshRenderer or AssetClassID.ParticleSystemRenderer &&
                                        (eligibleOwner ??= HasMaterialArray(template)))
                                    {
                                        rendererData ??= manager.GetBaseField(assets, info);
                                        if (directional.NeedsLayeredMeshOwner(shader))
                                            directional.RecordLayeredRenderer(shader, type, info.PathId, rendererData);
                                        directional.RecordUnbakedMeshOwner(shader, type, rendererData, field, info.PathId);
                                    }
                                    else if (type == AssetClassID.AnimationClip && pointerType == "Object" &&
                                        IsArrayEntry(field, "/m_ClipBindingConstant/pptrCurveMapping/Array/") &&
                                        (eligibleOwner ??= HasOnlyRendererMaterialCurves(manager.GetBaseField(assets, info), materials,
                                            manager, assets, member, out onlyMeshBindings)) && onlyMeshBindings)
                                        directional.RecordAnimatedMesh(shader, manager, assets, ref unbakedMeshes, token);
                                    else directional.Exclude(shader);
                                }
                                else if (directional.NeedsMonoMeshOwner(shader))
                                {
                                    if (slot && (eligibleOwner ??= HasMaterialArray(template)) &&
                                        type is AssetClassID.ParticleSystemRenderer or AssetClassID.MeshRenderer)
                                        directional.RecordMonoMeshOwner(shader, type, rendererData ??= manager.GetBaseField(assets, info), member);
                                    else directional.Exclude(shader);
                                }
                                else if (directional.NeedsMonoUnlitOwner(shader))
                                {
                                    if (slot && type is AssetClassID.MeshRenderer or AssetClassID.ParticleSystemRenderer &&
                                        (eligibleOwner ??= HasMaterialArray(template)))
                                        directional.RecordMonoUnlitOwner(shader, id, type, rendererData ??= manager.GetBaseField(assets, info), field);
                                    else directional.Exclude(shader);
                                }
                                else if (type != AssetClassID.MonoBehaviour && directional.NeedsParticleOwner(shader))
                                {
                                    if (slot && type == AssetClassID.ParticleSystemRenderer && HasMaterialArray(template) &&
                                        (field == "/m_Materials/Array/0" || field == "/m_Materials/Array/1"))
                                        directional.RecordParticleOwner(shader, rendererData ??= manager.GetBaseField(assets, info),
                                            field == "/m_Materials/Array/1");
                                    else directional.Exclude(shader);
                                }
                                else if (type == AssetClassID.MeshRenderer || type == AssetClassID.SkinnedMeshRenderer)
                                {
                                    if (slot && (eligibleOwner ??= HasMaterialArray(template)))
                                    {
                                        if (directional.NeedsMeshLayers || directional.HasFeedback(shader))
                                            meshLayer ??= DirectionalLightingPlan.MeshLayer(manager, assets,
                                                rendererData ??= manager.GetBaseField(assets, info));
                                        if (directional.NeedsLayeredMeshOwner(shader))
                                            directional.RecordLayeredRenderer(shader, type, info.PathId,
                                                rendererData ??= manager.GetBaseField(assets, info));
                                        directional.RecordRenderer(shader, type, meshLayer ?? uint.MaxValue, id);
                                    }
                                    else if (slot) directional.Exclude(shader);
                                }
                                else if (type == AssetClassID.SpriteRenderer && slot && field == "/m_Materials/Array/0" &&
                                    directional.CanRecordSpriteRenderer(shader) && (eligibleOwner ??= HasMaterialArray(template) &&
                                        IsSimpleSpriteOwner(manager.GetBaseField(assets, info), member)))
                                    directional.RecordSprite(shader, id);
                                else if (directional.NeedsRendererOwner(shader) && (
                                    type == AssetClassID.AnimationClip && pointerType == "Object" &&
                                    IsArrayEntry(field, "/m_ClipBindingConstant/pptrCurveMapping/Array/") &&
                                    (eligibleOwner ??= HasOnlyRendererMaterialCurves(manager.GetBaseField(assets, info), materials, manager, assets, member, out onlyMeshBindings)) ||
                                    slot && IsNativeStreamRenderer(type) && (eligibleOwner ??= HasMaterialArray(template))))
                                {
                                    directional.RecordRenderer(shader, type);
                                }
                                else if (type == AssetClassID.Terrain && pointerType == "Material" && field == "/m_MaterialTemplate" &&
                                    directional.NeedsRendererOwner(shader) && directional.CanRecordTerrain(shader) &&
                                    IsPlainTerrain(manager.GetBaseField(assets, info), member, out bool draws))
                                {
                                    if (draws) directional.RecordRenderer(shader, type);
                                    else directional.RequireRenderer(shader);
                                }
                                else if (type == AssetClassID.MonoBehaviour && directional.NeedsRendererOwner(shader) &&
                                    (pointerType == "Material" || pointerType == "$Material") &&
                                    (directional.MissingDefaultScripts || field == "/m_Material" && directional.CanShareImage(shader)))
                                {
                                    secondary ??= MaterialReferenceOwner(manager, assets, member, info);
                                    if (secondary == SecondaryOwner.MissingScript && directional.MissingDefaultScripts ||
                                        secondary == SecondaryOwner.Image && field == "/m_Material" && directional.CanShareImage(shader))
                                        directional.RequireRenderer(shader);
                                    else directional.Exclude(shader);
                                }
                                else directional.Exclude(shader);
                            }
                        }
                        if (groups.ContainsKey(id) && !(type == AssetClassID.Material && field == "/m_Shader" &&
                            materials.TryGetValue(info.PathId, out long owner) && owner == id)) shared.Add(id);
                    });
                if (collect) textScale.FinishOwner(manager, assets, type, info.PathId);
            }
            foreach (long id in shared)
            {
                if (!groups.TryGetValue(id, out var passes)) continue;
                foreach (var requests in passes.Values)
                    foreach (int request in requests) status[request] = StereoBlitStatus.Shared;
                groups.Remove(id);
            }
            return groups;
        }

        // A projector, font, render texture or user-defined owner can hold a material
        // outside Renderer.m_Materials. Inspect the pointer types, not field names.
        private static bool MayReference(AssetTypeTemplateField field, bool checkFonts)
        {
            if (field.Type.StartsWith("PPtr<", StringComparison.Ordinal))
                return field.Type == "PPtr<Material>" || field.Type == "PPtr<Shader>" || field.Type == "PPtr<Object>" ||
                    field.Type.StartsWith("PPtr<$", StringComparison.Ordinal) ||
                    checkFonts && field.Type is "PPtr<MonoBehaviour>" or "PPtr<ScriptableObject>" or
                        "PPtr<TMP_Asset>" or "PPtr<TMP_FontAsset>" or "PPtr<FontAsset>";
            foreach (var child in field.Children)
                if (MayReference(child, checkFonts)) return true;
            return false;
        }

        private static bool IsArrayEntry(string field, string prefix)
        {
            if (field.Length <= prefix.Length || !field.StartsWith(prefix, StringComparison.Ordinal)) return false;
            for (int i = prefix.Length; i < field.Length; ++i)
                if (field[i] < '0' || field[i] > '9') return false;
            return true;
        }

        private static bool IsPlainTerrain(AssetTypeValueField terrain, MemberSnapshot member, out bool draws)
        {
            draws = false;
            bool Has(string name, string type) => Unique(terrain.TemplateField, name) && Field(terrain, name).TemplateField.Type == type;
            if (!Has("m_MaterialTemplate", "PPtr<Material>") || !Has("m_TerrainData", "PPtr<TerrainData>") ||
                !Has("m_DrawInstanced", "bool") || Field(terrain, "m_DrawInstanced").AsBool ||
                !Has("m_DrawHeightmap", "bool") || !Has("m_LightmapIndex", "UInt16") ||
                !Has("m_LightmapIndexDynamic", "UInt16") || Number(terrain, "m_LightmapIndex") != ushort.MaxValue ||
                Number(terrain, "m_LightmapIndexDynamic") != ushort.MaxValue) return false;
            var data = Field(terrain, "m_TerrainData");
            if (data.Children.Count != 2 || Number(data, "m_FileID") != 0) return false;
            long id = Number(data, "m_PathID");
            if (id != 0 && (!member.Objects.TryGetValue(id, out var asset) || asset.Type != (int)AssetClassID.TerrainData)) return false;
            draws = id != 0 && Field(terrain, "m_DrawHeightmap").AsBool;
            return true;
        }

        private enum SecondaryOwner { Other, MissingScript, Image }

        // Never count a script reference as an independent renderer. Neither the
        // host-certified missing type nor the stock Image requires a script edit.
        private static SecondaryOwner MaterialReferenceOwner(AssetsManager manager, AssetsFileInstance assets,
            MemberSnapshot member, AssetFileInfo info)
        {
            var component = manager.GetBaseField(assets, info);
            if (!Unique(component.TemplateField, "m_Enabled") || !Unique(component.TemplateField, "m_Script")) return SecondaryOwner.Other;
            var enabled = Field(component, "m_Enabled");
            var pointer = Field(component, "m_Script");
            if (enabled.TemplateField.Type != "UInt8" || Number(enabled) > 1 || pointer.TemplateField.Type != "PPtr<MonoScript>" ||
                pointer.Children.Count != 2 || Number(pointer, "m_FileID") != 0) return SecondaryOwner.Other;
            long scriptId = Number(pointer, "m_PathID");
            if (!member.Objects.TryGetValue(scriptId, out var script) || script.Type != (int)AssetClassID.MonoScript) return SecondaryOwner.Other;
            var type = manager.GetBaseField(assets, assets.file.GetAssetInfo(scriptId));
            string assembly = ScriptText(type, "m_AssemblyName");
            if (assembly == "Assembly-CSharp.dll") return SecondaryOwner.MissingScript;
            if (assembly == "UnityEngine.UI.dll" && ScriptText(type, "m_Namespace") == "UnityEngine.UI" &&
                ScriptText(type, "m_ClassName") == "Image" && Unique(component.TemplateField, "m_Material") &&
                Field(component, "m_Material").TemplateField.Type is "PPtr<Material>" or "PPtr<$Material>") return SecondaryOwner.Image;
            return SecondaryOwner.Other;
        }

        // Unknown script metadata cannot establish ownership or justify a schema change.
        private static string ScriptText(AssetTypeValueField type, string key)
            => Unique(type.TemplateField, key) && type[key].Value?.ValueType == AssetValueType.String
                ? type[key].AsString : null;

        private static bool IsSimpleSpriteOwner(AssetTypeValueField renderer, MemberSnapshot member)
        {
            if (!Unique(renderer.TemplateField, "m_Sprite") || !Unique(renderer.TemplateField, "m_DrawMode") ||
                !Unique(renderer.TemplateField, "m_MaskInteraction") || Items(renderer, "m_Materials").Count != 1 ||
                Number(renderer, "m_DrawMode") != 0 || Number(renderer, "m_MaskInteraction") != 0) return false;
            var sprite = Field(renderer, "m_Sprite");
            return sprite.TemplateField.Type == "PPtr<Sprite>" && sprite.Children.Count == 2 && Number(sprite, "m_FileID") == 0 &&
                member.Objects.TryGetValue(Number(sprite, "m_PathID"), out var owner) && owner.Type == (int)AssetClassID.Sprite;
        }

        // These renderers supply native vertex streams on the ordinary draw path.
        // The shader proof rejects procedural particle buffers and preserves all slot,
        // vertex, instance and trail data. No renderer is rebuilt or submitted here.
        private static bool IsNativeStreamRenderer(AssetClassID type)
            => type == AssetClassID.ParticleSystemRenderer || type == AssetClassID.TrailRenderer ||
               type == AssetClassID.LineRenderer;

        // Scan joins names with '/'. A slot must have a single unambiguous path
        // through the serialized template, including its direct PPtr element.
        private static bool Unique(AssetTypeTemplateField parent, string field)
        {
            int count = 0;
            foreach (var child in parent.Children)
            {
                if (child.Name.IndexOf('/') >= 0) return false;
                if (child.Name == field) ++count;
            }
            return count == 1;
        }

        private static bool HasMaterialArray(AssetTypeTemplateField renderer)
        {
            if (!Unique(renderer, "m_Materials")) return false;
            foreach (var child in renderer.Children)
                if (child.Name == "m_Materials" && child.Children.Count == 1)
                {
                    var array = child.Children[0];
                    return array.Name == "Array" && array.IsArray && array.Children.Count == 2 &&
                        array.Children[1].Type == "PPtr<Material>";
                }
            return false;
        }

        private static readonly uint RawImageTexture = AnimatorTransformProofBuilder.AnimationPathHash("m_Texture");

        // The shared reference table can contain unrelated UI texture keys. Only the
        // built-in RawImage texture field is known here to exclude material ownership.
        private static bool HasOnlyRendererMaterialCurves(AssetTypeValueField clip, Dictionary<long, long> materials,
            AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member, out bool onlyMeshBindings)
        {
            onlyMeshBindings = true;
            const int materialSlot = 21;
            var table = clip["m_ClipBindingConstant"];
            if (clip["m_Legacy"].IsDummy || clip["m_Legacy"].AsBool || table.IsDummy ||
                table["genericBindings"].IsDummy || table["pptrCurveMapping"].IsDummy) return false;
            if (!Unique(clip.TemplateField, "m_ClipBindingConstant") ||
                !Unique(table.TemplateField, "genericBindings") || !Unique(table.TemplateField, "pptrCurveMapping") ||
                !Unique(table["pptrCurveMapping"].TemplateField, "Array")) return false;
            bool texture = false, ui = false;
            foreach (var entry in Items(table, "pptrCurveMapping"))
            {
                if (entry.TemplateField.Type != "PPtr<Object>" || entry.Children.Count != 2 ||
                    Number(entry, "m_FileID") != 0) return false;
                long id = Number(entry, "m_PathID");
                if (id == 0 || materials.ContainsKey(id)) continue;
                if (!member.Objects.TryGetValue(id, out var obj) || obj.Type != (int)AssetClassID.Texture2D) return false;
                texture = true;
            }
            bool found = false;
            foreach (var binding in Items(table, "genericBindings"))
            {
                var flag = binding["isPPtrCurve"];
                if (flag.IsDummy || flag.Value == null || binding["customType"].IsDummy) return false;
                long value = flag.Value.ValueType == AssetValueType.Bool ? (flag.AsBool ? 1 : 0) : Number(flag);
                if (value != 0 && value != 1) return false;
                bool reference = value == 1;
                if (!reference && Number(binding, "customType") != materialSlot) continue;
                var script = binding["script"];
                if (!reference || script.IsDummy || binding["typeID"].IsDummy ||
                    script["m_FileID"].IsDummy || script["m_PathID"].IsDummy || Number(script, "m_FileID") != 0) return false;
                if (Number(binding, "customType") == 0 && Number(binding, "typeID") == (int)AssetClassID.MonoBehaviour &&
                    !binding["attribute"].IsDummy && Number(binding, "attribute") == RawImageTexture)
                {
                    long id = Number(script, "m_PathID");
                    if (!member.Objects.TryGetValue(id, out var obj) || obj.Type != (int)AssetClassID.MonoScript) return false;
                    var typeData = manager.GetBaseField(assets, assets.file.GetAssetInfo(id));
                    if (ScriptText(typeData, "m_AssemblyName") is not ("UnityEngine.UI" or "UnityEngine.UI.dll") ||
                        ScriptText(typeData, "m_Namespace") != "UnityEngine.UI" || ScriptText(typeData, "m_ClassName") != "RawImage") return false;
                    ui = true;
                    continue;
                }
                if (Number(binding, "customType") != materialSlot || Number(script, "m_PathID") != 0) return false;
                var typeId = Number(binding, "typeID");
                if ((ulong)typeId > int.MaxValue) return false;
                var type = (AssetClassID)typeId;
                onlyMeshBindings &= type == AssetClassID.MeshRenderer;
                if (type != AssetClassID.MeshRenderer && type != AssetClassID.SkinnedMeshRenderer &&
                    !IsNativeStreamRenderer(type)) return false;
                if (type == AssetClassID.ParticleSystemRenderer &&
                    (binding["attribute"].IsDummy || (ulong)Number(binding, "attribute") > 1)) return false;
                found = true;
            }
            return found && (!texture || ui);
        }
    }
}
