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
        {
            const StereoProgramRepairs allowed = StereoProgramRepairs.LayerParity |
                StereoProgramRepairs.CameraArrayBounds | StereoProgramRepairs.PointTopology | StereoProgramRepairs.PreferPhysicalCameraEye |
                StereoProgramRepairs.UnlitForwardBase | StereoProgramRepairs.RangeRelativeFalloff |
                StereoProgramRepairs.NativeForwardVariants | StereoProgramRepairs.PreserveUnlitGlobals |
                StereoProgramRepairs.DisableUnprovidedLightVolumes | StereoProgramRepairs.UrpEnvironmentColor |
                StereoProgramRepairs.DirectionalVertexLighting | StereoProgramRepairs.InactiveSoftParticles |
                StereoProgramRepairs.MissingDefaultScriptAssembly | StereoProgramRepairs.SpriteDestinationBlend |
                StereoProgramRepairs.LegacyTextMeshProMaterial | StereoProgramRepairs.NativeParticlePasses;
            if ((programRepairs & (StereoProgramRepairs.PreferPhysicalCameraEye | StereoProgramRepairs.CameraArrayBounds))
                == StereoProgramRepairs.PreferPhysicalCameraEye)
                throw new ArgumentException("Physical camera lookup requires the bounded fallback", nameof(programRepairs));
            if ((programRepairs & ~allowed) != 0) throw new ArgumentOutOfRangeException(nameof(programRepairs));
            const StereoRenderingInputs known = StereoRenderingInputs.FullscreenCamera |
                StereoRenderingInputs.DirectionalLighting | StereoRenderingInputs.PunctualLighting | StereoRenderingInputs.NativeBloomFog |
                StereoRenderingInputs.NativeTransparentDepth;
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
                expectedContentCrc32, sharedViewport, shadowProfile, histories, availableInputs, programRepairs);
        }

        private static StereoBlitResult PrepareStereo(byte[] source, IReadOnlyList<StereoBlit> draws,
            bool prepareSceneColor, bool repairStaticEyes, bool deferOpaqueReaders, CancellationToken token,
            uint? expectedContentCrc32 = null, bool sharedViewport = false, MissingAuxiliaryShadowProfile shadowProfile = null,
            ISet<string> approvedPackedHistories = null, StereoRenderingInputs availableInputs = StereoRenderingInputs.None,
            StereoProgramRepairs programRepairs = StereoProgramRepairs.None)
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
                bool lit = (availableInputs & StereoRenderingInputs.DirectionalLighting) != 0;
                bool unlit = (programRepairs & StereoProgramRepairs.UnlitForwardBase) != 0;
                var directional = lit || unlit ? new DirectionalLightingPlan(lit, unlit, sharedViewport, repairStaticEyes, programRepairs,
                    (availableInputs & StereoRenderingInputs.NativeBloomFog) != 0,
                    (availableInputs & StereoRenderingInputs.NativeTransparentDepth) != 0) : null;
                if ((availableInputs & StereoRenderingInputs.PunctualLighting) != 0)
                    directional.ReadLightKinds(manager, assets, token);
                // Reuse only program-intrinsic intervals across shader owners. A
                // new request cannot inherit another bundle's declarations or masks.
                using var addressFacts = directional?.NativeVariants == true ? Core.DxbcAddressRequestScope.Begin() : null;
                var captures = prepareSceneColor ? new SceneColorPlan(repairStaticEyes, sharedViewport)
                    { ShadowProfile = shadowProfile, Directional = directional, Repairs = programRepairs &
                        (StereoProgramRepairs.LayerParity | StereoProgramRepairs.CameraArrayBounds |
                         StereoProgramRepairs.PreferPhysicalCameraEye | StereoProgramRepairs.PointTopology) } : null;
                SortedDictionary<long, SortedDictionary<int, List<int>>> groups;
                try
                {
                    captures?.Read(manager, assets, member, token);
                    if (captures != null && (captures.ReservedInputs & availableInputs) != 0)
                    {
                        result.InputBlocker = "Source already owns a requested private binding. Prepare from original bytes.";
                        return result;
                    }
                    groups = BlitOwners(manager, assets, member, draws, result.Status, captures, token);
                    captures?.Apply(manager, assets, member, result, deferOpaqueReaders, token);
                }
                catch (UnsupportedShaderException e) when (prepareSceneColor)
                {
                    result.SceneColorBlocker = e.Message;
                    return result;
                }
                bool changed = result.RemovedGrabPasses != 0 || result.RepairedEyeShaders != 0 || result.RemovedShadowPasses != 0
                    || result.PointTopologyPrograms != 0 || result.BoundedCameraPrograms != 0 || result.LayerParityPrograms != 0;
                void CommitObject(AssetFileInfo info, AssetTypeValueField value)
                {
                    var bytes = value.WriteToByteArray(member.Endianness);
                    info.SetNewData(bytes);
                    member.Objects[info.PathId].Payload = BundleScriptStripper.ObjectSpan.FromBytes(bytes);
                    changed = true;
                }
                result.DirectionalLighting = directional?.Apply(file, member, CommitObject, token);
                result.RepairedEyeShaders += directional?.RepairedEyeShaders ?? 0;
                result.UnlitForwardPasses = directional?.UnlitPasses ?? 0;
                result.PreservedGlobalPasses = directional?.NativeGlobalPasses ?? 0;
                result.NativeBloomFogPasses = directional?.NativeBloomPasses ?? 0;
                if (directional?.RequiresNativeDepth == true) result.RequiredInputs |= StereoRenderingInputs.NativeTransparentDepth;
                if (result.NativeBloomFogPasses != 0) result.RequiredInputs |= StereoRenderingInputs.NativeBloomFog;
                if (result.DirectionalLighting != null)
                {
                    result.RequiredInputs |= StereoRenderingInputs.DirectionalLighting;
                    if (result.DirectionalLighting.PointShaders + result.DirectionalLighting.SpotShaders != 0)
                        result.RequiredInputs |= StereoRenderingInputs.PunctualLighting;
                }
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
                                if ((uint)entry.Pass >= (uint)passes.Count) continue;
                                try
                                {
                                    var outcome = PackedStereoBlitRule.Prepare(shader, passes[entry.Pass], member.UnityVersion,
                                        entry, inspection, member.Endianness, approvedPackedHistories,
                                        out var preparedShader, out var aliases);
                                    if (preparedShader != null) replacement = preparedShader;
                                    foreach (int request in draw.Value)
                                    {
                                        result.Status[request] = outcome;
                                        result.PackedArrays[request] = aliases;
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
                        var required = StereoRenderingInputs.None;
                        foreach (var draw in group.Value)
                        {
                            token.ThrowIfCancellationRequested();
                            var entry = draws[draw.Value[0]];
                            if ((uint)entry.Pass >= (uint)passes.Count) continue;
                            int mark = programs.Count;
                            var copy = passes[entry.Pass].Clone();
                            StereoBlitStatus outcome;
                            try { outcome = StereoBlitRule.Append(copy, entry.Source, properties, programs, repairStaticEyes: repairStaticEyes); }
                            catch (UnsupportedShaderException)
                            {
                                programs.RemoveRange(mark, programs.Count - mark);
                                continue;
                            }
                            if (outcome == StereoBlitStatus.Added) passes[entry.Pass] = copy;
                            else if (programs.Count > mark)
                            {
                                aligned++;
                                passes[entry.Pass] = copy;
                                // A failed camera alias can leave partial changes on its private pass.
                                if (cameraAvailable) copy = copy.Clone();
                            }
                            if (cameraAvailable && outcome != StereoBlitStatus.Added
                                && StereoBlitRule.TryBindSceneCamera(copy, programs))
                            {
                                passes[entry.Pass] = copy;
                                required |= StereoRenderingInputs.FullscreenCamera;
                            }
                            foreach (int request in draw.Value) result.Status[request] = outcome;
                        }
                        if (initial == programs.Count) continue;
                        layout.Write(programs);
                        var reread = ShaderProgramLayout.Read(shader, schema.EntrySize, member.UnityVersion, true).TargetPrograms;
                        RequirePreserved(programs.Count == reread.Count, "Fullscreen program table length changed");
                        for (int i = 0; i < programs.Count; ++i)
                            RequirePreserved(programs[i].SequenceEqual(reread[i]), "Fullscreen program replay mismatch");
                        CommitObject(info, shader);
                        result.AlignedFullscreenLayers += aligned;
                        result.RequiredInputs |= required;
                    }
                    catch (UnsupportedShaderException)
                    {
                        foreach (var draw in group.Value)
                            foreach (int request in draw.Value) result.Status[request] = StereoBlitStatus.Unsupported;
                    }
                }
                if ((programRepairs & StereoProgramRepairs.LegacyTextMeshProMaterial) != 0)
                    result.RemappedFontMaterialTypes = RemapFontMaterialTypes(manager, assets, member, token);
                if (!changed && result.RemappedFontMaterialTypes == 0) return result;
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
            catch (BundleRejected e) { throw new InvalidDataException(e.Message, e); }
            catch (ShaderValidationException e) { throw new InvalidDataException(e.Message, e); }
            finally { check.UnloadAll(true); manager.UnloadAll(true); }
        }

        // Group repeated event requests by the serialized owner, never by shader display name.
        private static SortedDictionary<long, SortedDictionary<int, List<int>>> BlitOwners(AssetsManager manager,
            AssetsFileInstance assets, MemberSnapshot member, IReadOnlyList<StereoBlit> draws,
            StereoBlitStatus[] status, SceneColorPlan captures, CancellationToken token)
        {
            var addresses = new Dictionary<string, long>(StringComparer.Ordinal);
            var file = assets.file;
            foreach (var root in file.GetAssetsOfType(AssetClassID.AssetBundle))
                foreach (var pair in Items(manager.GetBaseField(assets, root), "m_Container"))
                {
                    string address = Text(pair, "first");
                    var pointer = Field(Field(pair, "second"), "asset");
                    addresses[address] = !addresses.ContainsKey(address) && Number(pointer, "m_FileID") == 0 ?
                        Number(pointer, "m_PathID") : 0;
                }
            var materials = new Dictionary<long, long>();
            var shared = new HashSet<long>();
            var ownerCounts = new Dictionary<long, int>();
            var requestedOwners = new Dictionary<long, HashSet<long>>();
            foreach (var info in file.GetAssetsOfType(AssetClassID.Material))
            {
                token.ThrowIfCancellationRequested();
                var material = manager.GetBaseField(assets, info);
                var shader = Field(material, "m_Shader");
                long id = Number(shader, "m_PathID");
                if (Number(shader, "m_FileID") != 0 || id == 0 ||
                    !member.Objects.TryGetValue(id, out var asset) || asset.Type != (int)AssetClassID.Shader) continue;
                ownerCounts.TryGetValue(id, out int ownerCount);
                ownerCounts[id] = ownerCount + 1;
                materials.Add(info.PathId, id);
                captures?.RecordOwner(id, info.PathId, material);
            }
            var groups = new SortedDictionary<long, SortedDictionary<int, List<int>>>();
            for (int i = 0; i < draws.Count; i++)
            {
                var draw = draws[i];
                if (string.IsNullOrEmpty(draw.Material) || string.IsNullOrEmpty(draw.Source) || draw.Pass < 0)
                    throw new ArgumentException("Invalid blit request", nameof(draws));
                if (!addresses.TryGetValue(draw.Material, out long id) || id == 0 || !materials.TryGetValue(id, out long shader)) continue;
                Require(captures == null || !captures.Contains(shader), "An indexed draw references a capture shader");
                captures?.ExcludeFullscreen(shader);
                if (!groups.TryGetValue(shader, out var passes))
                    groups.Add(shader, passes = new SortedDictionary<int, List<int>>());
                if (!passes.TryGetValue(draw.Pass, out var list)) passes.Add(draw.Pass, list = new List<int>());
                if (list.Count != 0)
                {
                    var first = draws[list[0]];
                    if (first.Source != draw.Source || first.BindPackedArrayAliases != draw.BindPackedArrayAliases
                        || first.PackedHistory != draw.PackedHistory) shared.Add(shader);
                }
                list.Add(i);
                if (ownerCounts[shader] > 1)
                {
                    if (!requestedOwners.TryGetValue(shader, out var owned)) requestedOwners.Add(shader, owned = new HashSet<long>());
                    owned.Add(id);
                }
            }
            // Keep the old single-owner contract unless all serialized material owners explicitly opt into the packed route.
            foreach (var pair in requestedOwners)
            {
                long shader = pair.Key;
                if (pair.Value.Count != ownerCounts[shader]
                    || groups[shader].Values.Any(list => !draws[list[0]].BindPackedArrayAliases)
                    || !ShaderSerializationSchema.TryRead(manager.GetBaseField(assets, file.GetAssetInfo(shader)), out var schema)
                    || !schema.IsPlayer) shared.Add(shader);
            }
            // A projector, font, render texture or user-defined owner can hold a material
            // outside Renderer.m_Materials. Inspect the pointer types, not field names.
            static bool MayReference(AssetTypeTemplateField field)
            {
                if (field.Type.StartsWith("PPtr<", StringComparison.Ordinal))
                    return field.Type == "PPtr<Material>" || field.Type == "PPtr<Shader>" || field.Type == "PPtr<Object>" ||
                        field.Type.StartsWith("PPtr<$", StringComparison.Ordinal);
                foreach (var child in field.Children)
                    if (MayReference(child)) return true;
                return false;
            }
            var templates = new Dictionary<int, AssetTypeTemplateField>();
            var directional = captures?.Directional;
            foreach (var info in file.AssetInfos)
            {
                token.ThrowIfCancellationRequested();
                if (groups.Count == 0 && (captures == null || captures.Empty && directional?.HasCandidates != true)) break;
                var type = (AssetClassID)member.Objects[info.PathId].Type;
                if (type == AssetClassID.AssetBundle) continue;
                if (!templates.TryGetValue(info.TypeIdOrIndex, out var template))
                {
                    template = new AssetTypeTemplateField();
                    template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                    if (!MayReference(template)) template = null;
                    templates.Add(info.TypeIdOrIndex, template);
                }
                if (template == null) continue;
                bool? eligibleOwner = null;
                SecondaryOwner? secondary = null;
                AssetTypeValueField collection = null;
                BundleScriptStripper.Scan(template, member.Objects[info.PathId].Payload, member.Endianness,
                    file.Metadata.Externals.Count, token, (external, id, offset, field, pointerType) =>
                    {
                        if (external != 0 || id == 0) return;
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
                            shared.Add(shader);
                            captures?.RecordMaterialReference(shader);
                            if (directional != null)
                            {
                                bool slot = pointerType == "Material" && IsArrayEntry(field, "/m_Materials/Array/");
                                if (type == AssetClassID.MeshRenderer || type == AssetClassID.SkinnedMeshRenderer)
                                {
                                    if (slot && (eligibleOwner ??= HasMaterialArray(template))) directional.RecordRenderer(shader);
                                    else if (slot) directional.Exclude(shader);
                                }
                                else if (type == AssetClassID.SpriteRenderer && slot && field == "/m_Materials/Array/0" &&
                                    directional.CanRecordSpriteRenderer(shader) && (eligibleOwner ??= HasMaterialArray(template) &&
                                        IsSimpleSpriteOwner(manager.GetBaseField(assets, info), member)))
                                    directional.RecordSprite(shader, id);
                                else if (directional.NeedsRendererOwner(shader) && (
                                    type == AssetClassID.AnimationClip && pointerType == "Object" &&
                                    IsArrayEntry(field, "/m_ClipBindingConstant/pptrCurveMapping/Array/") &&
                                    (eligibleOwner ??= HasOnlyRendererMaterialCurves(manager.GetBaseField(assets, info), materials)) ||
                                    slot && IsNativeStreamRenderer(type) && (eligibleOwner ??= HasMaterialArray(template))))
                                {
                                    directional.RecordRenderer(shader, type == AssetClassID.ParticleSystemRenderer);
                                }
                                else if (type == AssetClassID.Terrain && pointerType == "Material" && field == "/m_MaterialTemplate" &&
                                    directional.NeedsRendererOwner(shader) && directional.CanRecordTerrain(shader) &&
                                    IsPlainTerrain(manager.GetBaseField(assets, info), member, out bool draws))
                                {
                                    if (draws) directional.RecordRenderer(shader);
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

        // All reference curves share one mapping. Only accept a mixture if every
        // potential receiver has the same native material-slot contract.
        private static bool HasOnlyRendererMaterialCurves(AssetTypeValueField clip, Dictionary<long, long> materials)
        {
            const int materialSlot = 21;
            var table = clip["m_ClipBindingConstant"];
            if (clip["m_Legacy"].IsDummy || clip["m_Legacy"].AsBool || table.IsDummy ||
                table["genericBindings"].IsDummy || table["pptrCurveMapping"].IsDummy) return false;
            if (!Unique(clip.TemplateField, "m_ClipBindingConstant") ||
                !Unique(table.TemplateField, "genericBindings") || !Unique(table.TemplateField, "pptrCurveMapping") ||
                !Unique(table["pptrCurveMapping"].TemplateField, "Array")) return false;
            foreach (var entry in Items(table, "pptrCurveMapping"))
                if (entry.TemplateField.Type != "PPtr<Object>" || entry.Children.Count != 2 ||
                    Number(entry, "m_FileID") != 0 || !materials.ContainsKey(Number(entry, "m_PathID"))) return false;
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
                    Number(binding, "customType") != materialSlot ||
                    Number(script, "m_FileID") != 0 || Number(script, "m_PathID") != 0) return false;
                var typeId = Number(binding, "typeID");
                if ((ulong)typeId > int.MaxValue) return false;
                var type = (AssetClassID)typeId;
                if (type != AssetClassID.MeshRenderer && type != AssetClassID.SkinnedMeshRenderer &&
                    !IsNativeStreamRenderer(type)) return false;
                if (type == AssetClassID.ParticleSystemRenderer &&
                    (binding["attribute"].IsDummy || (ulong)Number(binding, "attribute") > 1)) return false;
                found = true;
            }
            return found;
        }
    }
}
