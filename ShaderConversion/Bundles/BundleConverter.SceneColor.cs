using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        // One scan over the immutable source. Hold only shaders containing a capture.
        // A named capture belongs to the camera, even when several shaders share it.
        private sealed partial class SceneColorPlan
        {
            private sealed class Capture
            {
                internal AssetTypeValueField Shader, Passes;
                internal ShaderSerializationSchema Schema;
                internal long Id;
                internal string Binding, LightMode, Queue;
                internal int Owners, Index;
                internal bool Enabled, Instanced, Reader, Unnamed, Referenced, RepairedEyes, TexelSize, Early;
                internal List<byte[]> ProjectedPrograms;
                internal bool OtherOwner;
                internal HashSet<long> ParticleMaterials;
            }

            private readonly SortedDictionary<long, Capture> records = new SortedDictionary<long, Capture>();
            private readonly bool sharedViewport;
            private readonly bool repairStaticEyes;

            internal SceneColorPlan(bool repairStaticEyes, bool sharedViewport)
            {
                this.repairStaticEyes = repairStaticEyes;
                this.sharedViewport = sharedViewport;
            }

            private const int FirstTransparent = 2501;
            private int firstLateReader = 5001;
            private readonly SortedDictionary<int, List<(long id, AssetTypeValueField material)>> earlyReaders =
                new SortedDictionary<int, List<(long, AssetTypeValueField)>>();
            private readonly SortedDictionary<long, (AssetTypeValueField Shader, bool OriginalMono, StereoProgramRepairs Repairs, bool ForwardPair)> eyeCandidates
                = new SortedDictionary<long, (AssetTypeValueField, bool, StereoProgramRepairs, bool)>();
            internal StereoProgramRepairs Repairs;
            internal MissingAuxiliaryShadowProfile ShadowProfile;
            internal DirectionalLightingPlan Directional;
            internal TextScalePlan TextScale;
            internal AssetTypeValueField InputArchive;
            internal Dictionary<string, long> InputAddresses;
            private readonly SortedDictionary<long, AssetTypeValueField> shadowCandidates = new SortedDictionary<long, AssetTypeValueField>();
            internal void ExcludeFullscreen(long shader)
            {
                cameraCandidates?.Remove(shader);
                if (shader == trailShader) CheckTrailQueue = false;
                TextScale?.Exclude(shader);
                eyeCandidates.Remove(shader);
                shadowCandidates.Remove(shader);
                Directional?.Exclude(shader);
            }
            internal bool Empty => records.Count == 0 && !HasTrailQueue;

            // A queue above RenderQueueRange.maximumBound falls outside every native
            // URP draw list. Only move an isolated, inherited trail to a free final slot.
            internal bool CheckTrailQueue;
            private long trailShader, trailMaterial;
            private AssetTypeValueField inheritedTrail;
            private bool hasTrailOwner;
            private bool HasTrailQueue => CheckTrailQueue && inheritedTrail != null;
            internal bool TracksTrail(long material) => HasTrailQueue && trailMaterial == material;

            private void ObserveTrailQueue(long id, AssetTypeValueField sub, bool single)
            {
                long queue;
                try { queue = ShaderQueue(Tag(sub, "Queue")); }
                catch (UnsupportedShaderException) { CheckTrailQueue = false; return; }
                if (queue < LastTransparent) return;
                if (!single || queue == LastTransparent || queue > int.MaxValue || trailShader != 0) CheckTrailQueue = false;
                else trailShader = id;
            }

            internal void ObserveTrailMaterial(long shader, long id, AssetTypeValueField material)
            {
                var field = material["m_CustomRenderQueue"];
                if (field.IsDummy) { CheckTrailQueue = false; return; }
                long custom = Number(field);
                if (custom >= LastTransparent) CheckTrailQueue = false;
                if (!CheckTrailQueue || custom != -1 || shader != trailShader) return;
                if (inheritedTrail != null) CheckTrailQueue = false;
                inheritedTrail = material;
                trailMaterial = id;
            }

            internal void RecordTrailOwner(AssetTypeValueField renderer)
            {
                if (renderer == null || Items(renderer, "m_Materials").Count != 2) CheckTrailQueue = false;
                else hasTrailOwner = true;
            }

            internal void ApplyTrailQueue(AssetsFile file, StereoBlitResult result, Action<AssetFileInfo, AssetTypeValueField> commit)
            {
                if (!HasTrailQueue || !hasTrailOwner) return;
                SetNumber(Field(inheritedTrail, "m_CustomRenderQueue"), LastTransparent);
                commit(file.GetAssetInfo(trailMaterial), inheritedTrail);
                result.BoundedTrailMaterials = 1;
            }
            internal bool AllowBlitDepth;
            internal HashSet<long> BlitDepthReaders;
            internal StereoRenderingInputs ReservedInputs { get; private set; }
            internal bool NativeUrpOnly { get; private set; }
            internal bool Contains(long id) => records.ContainsKey(id);
            internal void RecordMaterialReference(long id)
            {
                if (records.TryGetValue(id, out var c)) c.Referenced = true;
            }

            internal void Read(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member, CancellationToken token,
                IReadOnlyDictionary<long, AssetTypeValueField> originals = null, bool preferNativeUrp = false)
            {
                // Standalone conversion can already have staged replacements. Always
                // qualify aliases and UsePass siblings against the same source trees.
                var templates = originals == null ? new Dictionary<int, AssetTypeTemplateField>() : null;
                using var fingerprints = ShaderSerializationSchema.ReuseOwnedTemplateFingerprints();
                AssetTypeValueField Source(long id) => originals != null ? originals[id]
                    : manager.ReadObjectTree(assets, assets.file.GetAssetInfo(id), templates);

                if (AdditionalForeground != null && (assets.file.GetAssetsOfType(AssetClassID.Camera).Count != 0 ||
                    assets.file.GetAssetsOfType(AssetClassID.ReflectionProbe).Count != 0 ||
                    assets.file.GetAssetsOfType(AssetClassID.SortingGroup).Count != 0))
                    AdditionalForeground = null;
                var mentions = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
                var properties = new HashSet<string>(StringComparer.Ordinal);
                var packedShaders = new List<long>();
                var externals = ShadowProfile == null ? null :
                    assets.file.Metadata.Externals.Select(e => e.PathName.Replace('\\', '/')).ToArray();
                var shaders = assets.file.GetAssetsOfType(AssetClassID.Shader);
                var nativeShaders = preferNativeUrp ? new NativeUrpShaders() : null;
                foreach (var info in shaders)
                {
                    token.ThrowIfCancellationRequested();
                    var shader = originals != null ? originals[info.PathId] : manager.ReadObjectTree(assets, info, templates);
                    Require(ShaderSerializationSchema.TryRead(shader, out var schema), "Unrecognized serialized shader");
                    if (schema.IsPlayer) packedShaders.Add(info.PathId);
                    var form = Field(shader, "m_ParsedForm");
                    var subs = Items(form, "m_SubShaders");
                    bool native = nativeShaders?.Observe(info.PathId, shader, form, subs, schema.IsPlayer) == true;
                    if (!native) TextScale?.Consider(info.PathId, form);
                    foreach (var prop in Items(Field(form, "m_PropInfo"), "m_Props")) properties.Add(Text(prop, "m_Name"));
                    foreach (var pair in ShaderSerializationSchema.NonModifiableTextures(shader)) properties.Add(Text(pair, "first"));
                    Directional?.ObserveLayeredShaderTags(subs);
                    if (CheckTrailQueue)
                        foreach (var sub in subs) ObserveTrailQueue(info.PathId, sub, !native && subs.Count == 1 && !schema.IsPlayer);
                    bool canProduce = !native && DiscoverLayers && !schema.IsPlayer;
                    if ((canProduce || HasForeground || LateParticles) && subs.Count == 1)
                        ObserveLayerShader(info.PathId, subs[0], canProduce);
                    bool eligible = !native && repairStaticEyes && !schema.IsPlayer && subs.Count == 1;
                    bool originalMono = false;
                    var requested = native || schema.IsPlayer ? StereoProgramRepairs.None : Repairs;
                    foreach (var sub in subs)
                    {
                        var passes = Items(sub, "m_Passes");
                        foreach (var pass in passes)
                        {
                            if (LateParticles && HasReservedMode(pass, StereoBlitResult.AfterTransparentColorLightMode))
                                LateParticles = false;
                            if (AdditionalForeground != null && HasReservedMode(pass, StereoBlitResult.AfterOpaqueCopyLightMode))
                                AdditionalForeground = null;
                            if ((Prefix != null || DiscoverLayers) && HasReservedMode(pass))
                            {
                                Prefix = null;
                                DiscoverLayers = false;
                            }
                            if (requested != StereoProgramRepairs.None)
                            {
                                long mask = Number(pass, "m_ProgramMask");
                                if (Number(pass, "m_Type") != 0) requested = StereoProgramRepairs.None;
                                else if (mask == 62) requested &= StereoProgramRepairs.PointTopology;
                                else if (mask == 6 && IsCameraPass(pass))
                                    requested &= StereoProgramRepairs.LayerParity | StereoProgramRepairs.CameraArrayBounds |
                                        StereoProgramRepairs.PreferPhysicalCameraEye;
                                else requested = StereoProgramRepairs.None;
                            }
                            if (eligible)
                            {
                                long mask = Number(pass, "m_ProgramMask");
                                int vertices = Items(Field(pass, "progVertex"), "m_SubPrograms").Count;
                                int fragments = Items(Field(pass, "progFragment"), "m_SubPrograms").Count;
                                bool drawPass = Number(pass, "m_Type") == 0;
                                // Preserve single-pair multipass shaders, including their additive passes.
                                // Wider sets need a camera target and complete stereo links for every variant.
                                eligible = drawPass && ((mask == 6 || mask == 14) && vertices == 2 && fragments == 2
                                    || mask == 6 && vertices >= 2 && fragments >= 2 && IsCameraPass(pass));
                                originalMono = drawPass && sharedViewport && schema.HasLocalKeywordArrays && passes.Count == 1
                                    && mask == 6 && vertices == 1 && fragments == 1;
                            }
                            foreach (var pair in Items(pass, "m_NameIndices"))
                            {
                                string name = Text(pair, "first");
                                if (!mentions.TryGetValue(name, out var users)) mentions.Add(name, users = new HashSet<long>());
                                users.Add(info.PathId);
                            }
                            if (Number(pass, "m_Type") != 2) continue;
                            LegacyCapturePassProfile.RequireCapture(pass, schema.EntrySize);
                            if (schema.IsPlayer) PackedSceneColorProof.RequireProgramless(pass);
                            Require((schema.HasLocalKeywordArrays || schema.IsPlayer) && subs.Count == 1 && passes.Count > 1 &&
                                !records.ContainsKey(info.PathId), "Unsupported, repeated or multi-subshader capture");
                            for (int i = 0; i < passes.Count; ++i)
                            {
                                if (passes[i] == pass || Number(passes[i], "m_Type") == 0) continue;
                                Require(schema.IsPlayer && Number(passes[i], "m_Type") == 1,
                                    "Capture includes an unsupported pass dependency");
                                RequireLocalPass(passes[i], info.PathId, shader, member, Source);
                            }
                            string binding = Text(pass, "m_TextureName");
                            records.Add(info.PathId, new Capture
                            {
                                Id = info.PathId, Binding = binding.Length == 0 ? "_GrabTexture" : binding, Shader = shader, Schema = schema,
                                Index = passes.IndexOf(pass), Unnamed = binding.Length == 0,
                                Passes = ShaderFields.Array(Field(sub, "m_Passes")), Queue = Tag(sub, "Queue"),
                                LightMode = CaptureMode(pass)
                            });
                        }
                    }
                    if (native) continue;
                    if (Directional != null && sharedViewport && repairStaticEyes && !member.Endianness && !schema.IsPlayer &&
                        records.TryGetValue(info.PathId, out var color) && color.Index == 0 &&
                        (!color.Unnamed || Directional.CanProjectUnlit) &&
                        TryPackedProjection(color, member.UnityVersion, token))
                        shader = color.Shader;
                    if (Directional != null && !Directional.TryRecordImportedDirectionalBase(
                        info.PathId, shader, schema, manager, assets, member))
                        Directional.RecordShader(info.PathId, shader, schema,
                            records.TryGetValue(info.PathId, out var captured) ? captured.Passes.Children[captured.Index] : null,
                            captured?.Binding);
                    // An owned forward base and its additive companion can share the
                    // static-eye proof. The complete source pair is checked on both passes.
                    bool forwardPair = !eligible && !originalMono && requested == StereoProgramRepairs.None &&
                        repairStaticEyes && subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2 &&
                        Directional?.HasForwardEyePair(info.PathId) == true;
                    if (eligible || originalMono || requested != StereoProgramRepairs.None || forwardPair)
                        eyeCandidates.Add(info.PathId, (shader, originalMono, requested, forwardPair));
                    // A trailing reference is disjoint from capture owners and ordinary eye repairs.
                    // ReadSceneOwners will exclude any shader whose pass numbers are used explicitly.
                    if (externals != null && !eligible && !originalMono && !records.ContainsKey(info.PathId) &&
                        TryOmitMissingAuxiliaryShadow(shader, ShadowProfile, externals))
                        shadowCandidates.Add(info.PathId, shader);
                }
                NativeUrpOnly = nativeShaders?.Covers(assets.file, member, shaders.Count, token) == true;
                // Keep the ordinary material walk free of trail queue lookups.
                if (trailShader == 0) CheckTrailQueue = false;
                if (records.Count != 0 && packedShaders.Count != 0)
                {
                    var aliases = new HashSet<string>(records.Values.Select(record => record.Binding), StringComparer.Ordinal);
                    foreach (long id in packedShaders)
                    {
                        token.ThrowIfCancellationRequested();
                        var tree = records.TryGetValue(id, out var capture) ? capture.Shader : Source(id);
                        var packed = PackedSceneColorProof.Inspect(tree, aliases, capture?.Binding, token);
                        if (capture != null && !packed.Reads.Any(r => r.Binding == capture.Binding && r.Spi && r.Verified))
                            Directional?.Exclude(id);
                        foreach (var read in packed.Reads) Mention(read.Binding, id);
                        foreach (var name in packed.OtherNames)
                        {
                            Require(!aliases.Contains(name), "Packed scene-color name has a non-texture association");
                            Mention(name, id);
                        }
                    }
                }
                foreach (var c in records.Values.ToArray())
                {
                    string name = c.Binding;
                    string companion = name + "_TexelSize";
                    // A color capture cannot also publish the camera's depth or dimensions.
                    if (StereoBlitResult.IsNativeTransparentDepthInput(name))
                        ReservedInputs |= StereoRenderingInputs.NativeTransparentDepth;
                    Require(!properties.Contains(name) && !properties.Contains(companion),
                        "Scene color is material-owned");
                    if (mentions.TryGetValue(companion, out var sizes))
                        Require(mentions.TryGetValue(name, out var readers) && sizes.IsSubsetOf(readers),
                            "Texel size has a separate consumer");
                    if (!mentions.TryGetValue(name, out var users)) continue;
                    foreach (long other in users)
                    {
                        if (!records.TryGetValue(other, out var reader))
                        {
                            token.ThrowIfCancellationRequested();
                            var shader = Source(other);
                            var schema = ShaderSerializationSchema.Read(shader);
                            var subs = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
                            Require(!c.Unnamed && schema.HasLocalKeywordArrays && !schema.IsPlayer && subs.Count == 1 &&
                                Items(subs[0], "m_Passes").All(p => Number(p, "m_Type") == 0),
                                "Unsupported independent scene-color reader");
                            reader = new Capture { Id = other, Index = -1, Binding = name, Shader = shader, Schema = schema,
                                Passes = ShaderFields.Array(Field(subs[0], "m_Passes")), Queue = Tag(subs[0], "Queue") };
                            eyeCandidates.Remove(other);
                            records.Add(other, reader);
                        }
                        Require(reader.Binding == name, "Other shader reads multiple capture bindings");
                        if (reader.Reader) continue;
                        reader.Reader = true;
                        if (sizes == null || !sizes.Contains(other)) continue;
                        RequireTexelSize(reader, companion);
                        reader.TexelSize = true;
                    }
                }

                // The stock copy is shared. An independent consumer must keep its
                // original opaque-only image, including bindings in player banks.
                if ((DiscoverLayers && hasAlpha || AdditionalForeground != null) && records.Count != 0 &&
                    !AliasAvailable("_CameraOpaqueTexture"))
                {
                    DiscoverLayers = false;
                    AdditionalForeground = null;
                }
                if (Directional?.HasOpaqueDepthCandidate == true)
                    Directional.OpaqueDepthAliasAvailable = AliasAvailable(StereoBlitResult.OpaqueDepthTexture);
                if (AllowBlitDepth && mentions.TryGetValue(OriginalSpiCaptureCameraAliasProof.DepthTexture, out var readersOfDepth) &&
                    (ReservedInputs & StereoRenderingInputs.NativeTransparentDepth) == 0 &&
                    AliasAvailable(StereoBlitResult.OpaqueDepthTexture))
                    BlitDepthReaders = readersOfDepth;
                if (Directional != null && Directional.SpotResourceFileId != 0 &&
                    !AliasAvailable(StereoDirectionalLightingRequirement.DefaultSpot))
                    Directional.SpotResourceFileId = 0;
                if (Reserved(StereoBlitResult.FullscreenCameraBuffer))
                    ReservedInputs |= StereoRenderingInputs.FullscreenCamera;
                if (SceneCamera)
                {
                    if (Reserved(StereoBlitResult.SceneCameraBuffer))
                        ReservedInputs |= StereoRenderingInputs.SceneCamera;
                    foreach (var mention in mentions)
                        if (StereoBlitRule.IsSceneMatrix(mention.Key))
                            (cameraCandidates ??= new SortedSet<long>()).UnionWith(mention.Value);
                    if (nativeShaders != null) cameraCandidates?.ExceptWith(nativeShaders.Tagged);
                    if (cameraCandidates?.Count > 0 && PackedShaderReservesAlias(StereoBlitResult.SceneCameraBuffer))
                        cameraCandidates = null;
                }
                if (Directional != null && (Reserved(DirectionalLightingPlan.BufferName) || Reserved(DirectionalLightingPlan.ColorName)))
                    ReservedInputs |= StereoRenderingInputs.DirectionalLighting;
                if (Directional != null && StereoDirectionalLightingRequirement.PunctualNames.Any(Reserved))
                    ReservedInputs |= StereoRenderingInputs.PunctualLighting;
                if (Directional?.NeedsShadowAlias == true)
                    Directional.ShadowAliasAvailable = AliasAvailable(DirectionalLightingPlan.AbsentLegacyScreenShadow);

                bool AliasAvailable(string alias) => !Reserved(alias) && !Reserved(alias + "_TexelSize") &&
                    !Reserved(alias + "_ST") && !Reserved(alias + "_HDR") && !PackedShaderReservesAlias(alias);

                // Mixed archives can carry names only in the player parameter bank.
                // Inspect it only when an ordinary MONO candidate needs a private name.
                bool PackedShaderReservesAlias(string alias)
                {
                    if (packedShaders.Count == 0) return false;
                    var aliases = new HashSet<string>(StringComparer.Ordinal) { alias, alias + "_ST", alias + "_HDR" };
                    foreach (long id in packedShaders)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var shader = Source(id);
                            var names = PackedSceneColorProof.Inspect(shader, aliases, null, token);
                            if (names.Reads.Count != 0 || names.OtherNames.Count != 0) return true;
                        }
                        catch (UnsupportedShaderException) { return true; }
                    }
                    return false;
                }

                bool Reserved(string name)
                {
                    if (mentions.ContainsKey(name) || properties.Contains(name)) return true;
                    foreach (var capture in records.Values)
                        if (capture.Binding == name) return true;
                    return false;
                }

                void Mention(string name, long id)
                {
                    if (!mentions.TryGetValue(name, out var users)) mentions.Add(name, users = new HashSet<long>());
                    users.Add(id);
                }
            }

            private static void RequireLocalPass(AssetTypeValueField pass, long ownerId, AssetTypeValueField owner,
                MemberSnapshot member, Func<long, AssetTypeValueField> source)
            {
                Unity2021OriginalSourceRule.RequireUsePass(pass);
                string target = Text(pass, "m_UseName");
                int split = target.LastIndexOf('/');
                string shaderName = target.Substring(0, split), passName = target.Substring(split + 1);
                int matches = 0;
                foreach (var dep in Items(owner, "m_Dependencies"))
                {
                    long id = Number(dep, "m_PathID");
                    if (Number(dep, "m_FileID") != 0 || id == 0 || id == ownerId ||
                        !member.Objects.TryGetValue(id, out var obj) || obj.Type != (int)AssetClassID.Shader) continue;
                    var shader = source(id);
                    var form = Field(shader, "m_ParsedForm");
                    if (Text(form, "m_Name") != shaderName) continue;
                    var subs = Items(form, "m_SubShaders");
                    Require(subs.Count == 1 && ShaderSerializationSchema.Read(shader).IsPlayer, "Ambiguous local UsePass source");
                    foreach (var body in Items(subs[0], "m_Passes"))
                    {
                        Require(Number(body, "m_Type") == 0, "Nested UsePass or capture");
                        if (Text(Field(body, "m_State"), "m_Name") == passName) ++matches;
                    }
                }
                Require(matches == 1, "Missing or ambiguous named local pass");
            }

            // Only a fragment-stage global float4 belongs to the resolved texture.
            // A material override or another parameter layout needs a different owner.
            private static void RequireTexelSize(Capture capture, string name)
            {
                bool found = false;
                foreach (var pass in capture.Passes.Children)
                {
                    long slot = -1;
                    var names = new Dictionary<long, string>();
                    foreach (var pair in Items(pass, "m_NameIndices"))
                    {
                        string label = Text(pair, "first");
                        long index = Number(pair, "second");
                        RequireValid(!names.ContainsKey(index), "Duplicate capture name index");
                        names.Add(index, label);
                        if (label != name) continue;
                        Require(slot < 0 && index >= 0, "Ambiguous texel size identifier");
                        slot = index;
                    }
                    if (slot < 0) continue;
                    Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6,
                        "Unknown texel size stage");
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                    {
                        var program = Field(pass, stage);
                        if (capture.Schema.IsPlayer) Check(Field(program, "m_CommonParameters"), stage == "progFragment");
                        else foreach (var row in Items(program, "m_SubPrograms")) Check(row, stage == "progFragment");
                    }
                    void Check(AssetTypeValueField parameters, bool fragment)
                    {
                        bool seen = false;
                        foreach (string kind in ParameterKinds)
                            foreach (var field in Items(parameters, kind))
                                Require(Number(field, "m_NameIndex") != slot, "Texel size has a non-global association");
                        foreach (var group in Items(parameters, "m_ConstantBuffers"))
                        {
                            long owner = Number(group, "m_NameIndex");
                            Require(owner != slot, "Texel size names a buffer");
                            foreach (var matrix in Items(group, "m_MatrixParams"))
                                Require(Number(matrix, "m_NameIndex") != slot, "Matrix texel size association");
                            foreach (var field in Items(group, "m_VectorParams"))
                            {
                                if (Number(field, "m_NameIndex") != slot) continue;
                                long offset = Number(field, "m_Index");
                                Require(fragment && !seen && names.TryGetValue(owner, out var buffer) && buffer == "$Globals" &&
                                    Number(field, "m_Type") == 0 && Number(field, "m_Dim") == 4 && Number(field, "m_ArraySize") == 0 &&
                                    offset >= 0 && offset % 16 == 0 && offset <= Number(group, "m_Size") - 16,
                                    "Texel size requires a unique global float4");
                                seen = found = true;
                            }
                        }
                    }
                }
                Require(found, "Missing texel size declaration");
            }

            private static readonly string[] ParameterKinds = { "m_VectorParams", "m_MatrixParams", "m_BufferParams",
                "m_ConstantBufferBindings", "m_UAVParams", "m_TextureParams" };

            // Shadow atlases and depth-only passes do not share the camera's two-eye contract.
            private static readonly Func<AssetTypeValueField, bool> NativeCameraPass = IsCameraPass;
            private static bool IsCameraPass(AssetTypeValueField pass)
            {
                string mode;
                try { mode = CaptureMode(pass); }
                catch (UnsupportedShaderException) { return false; }
                return mode.Equals("Always", StringComparison.OrdinalIgnoreCase) ||
                    mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase) ||
                    mode.Equals("UniversalForward", StringComparison.OrdinalIgnoreCase) ||
                    mode.Equals("UniversalForwardOnly", StringComparison.OrdinalIgnoreCase) ||
                    mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase);
            }

            private static string CaptureMode(AssetTypeValueField pass)
            {
                var state = Tag(Field(pass, "m_State"), "LightMode");
                var direct = pass["m_Tags"].IsDummy ? null : Tag(pass, "LightMode");
                Require(state == null || direct == null || string.Equals(state, direct, StringComparison.OrdinalIgnoreCase),
                    "Conflicting capture LightMode tags");
                return direct ?? state ?? "Always";
            }

            private static string Tag(AssetTypeValueField owner, string name)
            {
                string result = null;
                foreach (var pair in Items(Field(owner, "m_Tags"), "tags"))
                    if (string.Equals(Text(pair, "first"), name, StringComparison.OrdinalIgnoreCase))
                    {
                        Require(result == null, "Ambiguous capture tag");
                        result = Text(pair, "second");
                    }
                return result;
            }

            private const int LastTransparent = 5000;
            private static readonly char[] QueueOffsets = { '+', '-' };

            internal static int RenderQueue(long customQueue, string tag)
            {
                long queue = customQueue == -1 ? ShaderQueue(tag) : customQueue;
                return queue >= 0 && queue <= LastTransparent ? (int)queue : -1;
            }

            private static long ShaderQueue(string tag)
            {
                if (string.IsNullOrEmpty(tag)) return 2000;
                int start = tag.IndexOfAny(QueueOffsets);
                string family = (start < 0 ? tag : tag.Substring(0, start)).Trim();
                int basis;
                if (int.TryParse(family, NumberStyles.None, CultureInfo.InvariantCulture, out int numeric)) basis = numeric;
                else if (family.Equals("Transparent", StringComparison.OrdinalIgnoreCase)) basis = 3000;
                else if (family.Equals("Overlay", StringComparison.OrdinalIgnoreCase)) basis = 4000;
                else if (family.Equals("AlphaTest", StringComparison.OrdinalIgnoreCase)) basis = 2450;
                else if (family.Equals("Geometry", StringComparison.OrdinalIgnoreCase)) basis = 2000;
                else if (family.Equals("Background", StringComparison.OrdinalIgnoreCase)) basis = 1000;
                else return -1;
                int offset = 0;
                if (start >= 0 && !int.TryParse(tag.Substring(start), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out offset)) return -1;
                return (long)basis + offset;
            }

            internal void RecordOwner(long id, long materialId, AssetTypeValueField material, bool declaredSkybox)
            {
                TextScale?.Record(id, materialId, material);
                if (Prefix != null) RecordPrefixMaterial(id, materialId, material);
                Directional?.RecordMaterial(id, materialId, material, declaredSkybox);
                if (!records.TryGetValue(id, out var c)) return;
                ++c.Owners;
                bool enabled = true;
                foreach (var pass in Items(material, "disabledShaderPasses"))
                    if (string.Equals(pass.AsString, c.LightMode, StringComparison.OrdinalIgnoreCase)) enabled = false;
                c.Enabled |= enabled;
                if (c.Reader)
                {
                    int queue = RenderQueue(Number(material, "m_CustomRenderQueue"), c.Queue);
                    Require(queue >= 0, "Unknown scene-color reader queue");
                    if (LateParticles && (queue != 3000 || declaredSkybox || Overrides(material))) c.OtherOwner = true;
                    if (queue >= FirstTransparent) firstLateReader = Math.Min(firstLateReader, queue);
                    else
                    {
                        c.Early = true;
                        if (!earlyReaders.TryGetValue(queue, out var owners))
                            earlyReaders.Add(queue, owners = new List<(long, AssetTypeValueField)>());
                        owners.Add((materialId, material));
                    }
                }
                c.Instanced |= Field(material, "m_EnableInstancingVariants").AsBool;
                var saved = Field(material, "m_SavedProperties");
                string size = c.Binding + "_TexelSize";
                foreach (var map in saved.Children)
                {
                    if (map.FieldName != "m_TexEnvs" && map.FieldName != "m_Floats" &&
                        map.FieldName != "m_Ints" && map.FieldName != "m_Colors") continue;
                    foreach (var pair in ShaderFields.Array(map).Children)
                    {
                        string key = Text(pair, "first");
                        Require(key != c.Binding && (!c.TexelSize || key != size), "Material overrides a scene-color binding");
                    }
                }
            }

            private void PrepareCaptureReader(Capture c, string version)
            {
                // An omitted unread capture exposes an ordinary repair candidate on the
                // next load. Apply the same opted-in repair while the capture is still indexed.
                List<byte[]> pending = null;
                if (c.ProjectedPrograms == null && repairStaticEyes && !c.Schema.IsPlayer && (!c.Reader
                    || c.Passes.Children.Any(pass => SceneColorTextureArray.HasLegacySelector(pass, c.Binding)))
                    && MarkerlessStaticSpiRepair.TryPrepare(c.Shader, version, sharedViewport, c.Reader,
                        out var repaired, out pending, out _))
                {
                    c.Shader = repaired;
                    c.Passes = ShaderFields.Array(Field(Items(Field(repaired, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes"));
                    c.RepairedEyes = true;
                }
                // The caller guarantees a closed set of consumers. Unread names may be dropped
                // only when no other local shader samples a capture from this producer.
                if (!c.Reader)
                {
                    foreach (var other in records.Values)
                        Require(!c.Enabled || other.Binding != c.Binding || !other.Reader || other.Unnamed,
                            "An independent producer owns the first capture");
                    return;
                }
                Require(c.Enabled, "Capture needs a different producer");
                // The host publishes and retires this name. It must never replace
                // an existing camera input, even when that input's reader is off.
                if (ReservedCaptureBinding(c.Binding))
                    throw new UnsupportedShaderException($"Scene color cannot publish reserved binding [{c.Binding}]");
                if (c.Index == -1)
                    Require(records.Values.Any(owner => owner.Index >= 0 && !owner.Unnamed &&
                        owner.Enabled && owner.Reader && owner.Binding == c.Binding), "Missing independent capture producer");
                if (!c.Schema.IsPlayer && c.ProjectedPrograms == null) VerifyReads(c, version, pending);
            }

            internal void Apply(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member, StereoBlitResult result,
                bool deferOpaqueReaders, CancellationToken token)
            {
                Require(earlyReaders.Count == 0 || deferOpaqueReaders, "Capture must be delayed until opaque color exists");
                Require(earlyReaders.Count <= firstLateReader - FirstTransparent, "No distinct queue band before existing late capture readers");
                var names = new SortedSet<string>(StringComparer.Ordinal);
                var sizes = new SortedSet<string>(StringComparer.Ordinal);
                bool interleaved = false;
                foreach (var c in records.Values)
                {
                    token.ThrowIfCancellationRequested();
                    Require(c.Owners != 0, "No serialized material owns a capture shader");
                    if (c.Index > 0 && (c.Referenced || c.Reader))
                    {
                        Require(deferOpaqueReaders && c.Reader && c.Schema.IsPlayer &&
                            c.Passes.Children.Take(c.Index).All(p => Number(p, "m_Type") == 1), "Active interleaved capture");
                        interleaved = true;
                    }
                    PrepareCaptureReader(c, member.UnityVersion);
                    if (!c.Reader) continue;
                    names.Add(c.Binding);
                    if (c.TexelSize) sizes.Add(c.Binding + "_TexelSize");
                }
                // Wait until other shader repairs have selected their owners. Foreground variants
                // must be derived from untouched programs and keep their original material slots.
                pendingOpaqueOrder = opaqueForeground?.Materials.Count > 0 && earlyReaders.Count != 0 &&
                    names.Count == 1 && !interleaved && Prefix == null && readerOwners != null;
                if (!pendingOpaqueOrder) DeferQueues(manager, assets, member, result, token);
                var late = LateParticles && earlyReaders.Count == 0 && !member.Endianness && Prefix == null &&
                    !interleaved ? ParticleCapture() : null;
                foreach (var c in records.Values)
                {
                    token.ThrowIfCancellationRequested();
                    if (c.Index >= 0)
                    {
                        Require(c.ProjectedPrograms == null || c.Reader && !c.Instanced && (!c.Unnamed || !c.Early) &&
                            Directional.CanComposeCapture(c.Id, true),
                            "Projected capture requires a native non-instanced forward pass");
                        if (!member.Endianness && (!c.Schema.IsPlayer || !c.Early && !c.Instanced && c.Index == 0 && c.Unnamed) &&
                            Directional?.CanComposeCapture(c.Id, c.Reader) == true)
                        {
                            var blend = Directional.RequiredSpriteBlend(c.Id);
                            c.Shader = Directional.ComposeStereo(c.Id, c.Shader, c.ProjectedPrograms, member.UnityVersion, VerifyCapture,
                                requireForward: c.ProjectedPrograms != null, unreadCapture: !c.Reader);
                            Require(c.Shader != null, "Projected capture failed its native forward proof");
                            c.Passes = PassArray(c.Shader);

                            void VerifyCapture(AssetTypeValueField shader)
                            {
                                // Verify and transform only the private composed copy. A rejected
                                // blend retains the previous capture and cannot enable the draw.
                                if (blend != null)
                                {
                                    Require(c.Reader && c.Unnamed && !c.TexelSize && !c.Early && c.Index == 0,
                                        "Sprite needs an immediate transparent destination");
                                    foreach (var other in records.Values)
                                        Require(other == c || other.Binding != c.Binding, "Another shader uses the capture");
                                }
                                // PackedSceneColorProof already verified the source SPI reads.
                                // This composition changes only the draw's LightMode.
                                if (!c.Reader || c.Schema.IsPlayer) return;
                                VerifyComposedReader(c, shader, member.UnityVersion, blend);
                                if (blend != null)
                                {
                                    result.SpriteBlendControls = blend.Controls(manager, assets, token);
                                    names.Remove(c.Binding);
                                }
                            }

                        }
                        var remaining = new List<AssetTypeValueField>(c.Passes.Children);
                        remaining.RemoveAt(c.Index);
                        if (c == late && CanUseTransparentColor(remaining[0]))
                        {
                            AppendPair(ShaderFields.Array(Field(Field(Field(remaining[0], "m_State"), "m_Tags"), "tags")),
                                "LIGHTMODE", StereoBlitResult.AfterTransparentColorLightMode);
                            result.TransparentParticleBinding = c.Binding;
                            result.RequiredInputs |= StereoRenderingInputs.TransparentParticleColor;
                        }
                        ReplaceArray(c.Passes, remaining);
                        ++result.RemovedGrabPasses;
                    }
                    if (c.Reader && c.Unnamed && names.Contains(c.Binding)) result.ApproximatedPerObjectCapture = true;
                    if (c.RepairedEyes) ++result.RepairedEyeShaders;
                    if (pendingOpaqueOrder && c.Early) continue;
                    byte[] bytes = c.Shader.WriteToByteArray(member.Endianness);
                    assets.file.GetAssetInfo(c.Id).SetNewData(bytes);
                    member.Objects[c.Id].Payload = BundleScriptStripper.ObjectSpan.FromBytes(bytes);
                }
                foreach (var entry in eyeCandidates)
                {
                    token.ThrowIfCancellationRequested();
                    AssetTypeValueField shader;
                    var candidate = entry.Value;
                    if (candidate.Repairs == StereoProgramRepairs.PointTopology)
                    {
                        if (!MarkerlessPointTopologyRepair.TryRepair(candidate.Shader, member.UnityVersion, out shader, out int count)) continue;
                        result.PointTopologyPrograms += count;
                        if (!member.Endianness && Directional?.CanComposeTessellation(entry.Key, shader) == true)
                            shader = Directional.ComposeStereo(entry.Key, shader, null, member.UnityVersion);
                    }
                    else
                    {
                        if (candidate.OriginalMono)
                        {
                            if (!MonoToSpiShaderRule.TryPrepareNativeUnlit(candidate.Shader, member.UnityVersion, out shader)) continue;
                            ++result.RepairedEyeShaders;
                        }
                        else
                        {
                            bool compose = !member.Endianness && Directional != null && Directional.CanCompose(entry.Key);
                            if (candidate.ForwardPair && (!compose || !Directional.CanComposeForwardEyePair(entry.Key))) continue;
                            if (!MarkerlessStaticSpiRepair.TryPrepare(candidate.Shader, member.UnityVersion, sharedViewport,
                                compose, out shader, out var pending, out _, candidate.Repairs, repairStaticEyes,
                                candidate.ForwardPair ? null : result,
                                nativeCameraPass: Directional?.NativeVariants == true ? NativeCameraPass : null,
                                requireCameraPositionOnly: candidate.ForwardPair)) continue;
                            if (compose) shader = Directional.ComposeStereo(entry.Key, shader, pending, member.UnityVersion,
                                requireForward: candidate.ForwardPair);
                            if (shader == null) continue;
                            if (!member.Endianness) Directional?.RouteRepairedGeometryPair(entry.Key, shader);
                            if (candidate.ForwardPair) ++result.RepairedEyeShaders;
                        }
                    }
                    byte[] bytes = shader.WriteToByteArray(member.Endianness);
                    var info = assets.file.GetAssetInfo(entry.Key);
                    info.SetNewData(bytes);
                    member.Objects[entry.Key].Payload = BundleScriptStripper.ObjectSpan.FromBytes(bytes);
                    Directional?.Exclude(entry.Key);
                }
                foreach (var entry in shadowCandidates)
                {
                    token.ThrowIfCancellationRequested();
                    byte[] bytes = entry.Value.WriteToByteArray(member.Endianness);
                    assets.file.GetAssetInfo(entry.Key).SetNewData(bytes);
                    member.Objects[entry.Key].Payload = BundleScriptStripper.ObjectSpan.FromBytes(bytes);
                    ++result.RemovedShadowPasses;
                }
                result.OpaqueColorBindings = names.ToArray();
                result.OpaqueTexelSizeBindings = sizes.ToArray();
                result.ApproximatedInterleavedCapture = interleaved;
            }

            private static AssetTypeValueField PassArray(AssetTypeValueField tree)
                => ShaderFields.Array(Field(Items(Field(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes"));

            private void VerifyComposedReader(Capture c, AssetTypeValueField shader, string version, SpriteBlendPlan blend)
                => VerifyReads(new Capture { Shader = shader, Passes = PassArray(shader), Schema = c.Schema,
                    Binding = c.Binding, Index = c.Index, Instanced = c.Instanced, TexelSize = c.TexelSize },
                    version, null, blend);

            private static bool ReservedCaptureBinding(string name)
            {
                if (name.IndexOf('\0') >= 0 || name.StartsWith("unity_", StringComparison.Ordinal) ||
                    name.StartsWith("BSLOP_", StringComparison.Ordinal) || name.StartsWith("_BSLOP_", StringComparison.Ordinal))
                    return true;
                const string size = "_TexelSize";
                if (name.EndsWith(size, StringComparison.Ordinal))
                    name = name.Substring(0, name.Length - size.Length);
                return StereoBlitResult.IsPlayerTexture(name) || StereoBlitResult.IsBloomFogInput(name) ||
                    name is "_MotionVectorTexture" or "_BlitTexture" or "_ShadowMapTexture";
            }

            private void DeferQueues(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                StereoBlitResult result, CancellationToken token)
            {
                // Keep the foreground out of the snapshot without another screen copy.
                // Equal source queues remain tied, including across material owners.
                int readerQueues = earlyReaders.Count;
                if (legacyForeground != null && readerQueues != 0)
                    TryAppendForeground(manager, assets, token);
                int nextQueue = FirstTransparent;
                foreach (var owners in earlyReaders.Values)
                {
                    foreach (var owner in owners)
                    {
                        token.ThrowIfCancellationRequested();
                        SetNumber(Field(owner.material, "m_CustomRenderQueue"), nextQueue);
                        byte[] data = owner.material.WriteToByteArray(member.Endianness);
                        assets.file.GetAssetInfo(owner.id).SetNewData(data);
                        member.Objects[owner.id].Payload = BundleScriptStripper.ObjectSpan.FromBytes(data);
                        if (nextQueue - FirstTransparent < readerQueues) ++result.DeferredCaptureMaterials;
                        else ++result.DeferredForegroundMaterials;
                    }
                    ++nextQueue;
                }
            }

            private static bool TryPackedProjection(Capture c, string version, CancellationToken token)
            {
                bool Reads(AssetTypeValueField p, string key) => Items(p, "m_NameIndices").Any(t => Text(t, "first") == key);
                var passes = c.Passes.Children;
                // An anonymous grab samples the framebuffer at this draw. Only compose
                // its single transparent reader. Keep the per-object capture warning.
                if (c.Unnamed && (passes.Count != 2 || RenderQueue(-1, c.Queue) < FirstTransparent)) return false;
                if (passes.Count < 2 || !CaptureMode(passes[1]).Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) || !Reads(passes[1], c.Binding) ||
                    !Reads(passes[1], "unity_StereoScaleOffset") || !Reads(passes[1], "UNITY_SINGLE_PASS_STEREO") ||
                    Reads(passes[1], "STEREO_INSTANCING_ON")) return false;
                if (c.Unnamed && !StereoBlitRule.HasPackedFragmentEye(passes[1])) return false;
                var shader = c.Shader.Clone();
                var form = Field(shader, "m_ParsedForm");
                var projected = ShaderFields.Array(Field(Items(form, "m_SubShaders").Single(), "m_Passes"));
                var layout = ShaderProgramLayout.Read(shader, c.Schema.EntrySize, version, true);
                Require(!layout.IsMixed, "Multiple platform banks for a capture");
                var programs = layout.TargetPrograms;
                var props = ShaderMaterialProperties.Read(Items(Field(form, "m_PropInfo"), "m_Props"), version);
                for (int i = 1; i < projected.Children.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var p = projected.Children[i];
                    if (!Reads(p, c.Binding)) continue;
                    Require((i == 1 || CaptureMode(p).Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)) &&
                        StereoBlitRule.Append(p, c.Binding, props, programs, capturedScene: true, doubleWide: true)
                            == StereoBlitStatus.Added, "Could not convert packed scene color");
                }
                c.Shader = shader;
                c.Passes = projected;
                c.ProjectedPrograms = programs;
                return true;
            }

            private void VerifyReads(Capture capture, string version, List<byte[]> pending, SpriteBlendPlan blend = null)
            {
                var layout = ShaderProgramLayout.Read(capture.Shader, capture.Schema.EntrySize, version, true);
                Require(!layout.IsMixed, "Multiple platform banks for a capture");
                var programs = pending ?? layout.TargetPrograms;
                int savedCount = layout.TargetPrograms.Count;
                int[] owners = null;
                if (pending != null)
                {
                    // Only selectors created by our own pending eye repair can be coalesced.
                    // Never replace an authored entry or one still needed by another selector.
                    owners = new int[programs.Count - savedCount];
                    foreach (var pass in capture.Passes.Children)
                        foreach (var row in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                        {
                            int slot = checked((int)Number(row, "m_BlobIndex"));
                            if (slot >= savedCount) ++owners[slot - savedCount];
                        }
                }
                Dictionary<string, AssetTypeValueField> instanceProperties = null;
                bool witnessed = false;
                for (int i = 0; i < capture.Passes.Children.Count; ++i)
                {
                    if (i == capture.Index) continue;
                    var pass = capture.Passes.Children[i];
                    var names = new Dictionary<long, string>();
                    bool mentioned = false;
                    foreach (var pair in Items(pass, "m_NameIndices"))
                    {
                        long slot = Number(pair, "second");
                        string label = Text(pair, "first");
                        RequireValid(!names.ContainsKey(slot), "Duplicate serialized name index");
                        names.Add(slot, label);
                        mentioned |= label == capture.Binding;
                    }
                    if (!mentioned) continue;
                    Require(Number(pass, "m_ProgramMask") == 6, "An additional stage reads scene color");
                    string Name(long index) => names.TryGetValue(index, out var n) ? n :
                        throw new ShaderValidationException("Unknown capture name index");
                    var vertexRows = Items(Field(pass, "progVertex"), "m_SubPrograms");
                    var fragmentRows = Items(Field(pass, "progFragment"), "m_SubPrograms");
                    if (!StereoBlitRule.HasStereoSelector(vertexRows, Name) && !StereoBlitRule.HasStereoSelector(fragmentRows, Name))
                    {
                        var props = ShaderMaterialProperties.Read(Items(Field(Field(capture.Shader, "m_ParsedForm"),
                            "m_PropInfo"), "m_Props"), version);
                        // Generation checks every reachable stage link, including stage-local
                        // features. A second exact keyword join would reject those links.
                        Require(blend == null && StereoBlitRule.Append(pass, capture.Binding, props, programs,
                            capturedScene: true, instancedOwner: capture.Instanced) == StereoBlitStatus.Added,
                            "Could not generate a verified capture pair");
                        witnessed = true;
                        continue;
                    }
                    (string Keywords, long Tier)? Key(AssetTypeValueField row)
                    {
                        var globals = Items(row, "m_GlobalKeywordIndices").Select(Number).Select(Name).ToList();
                        if (!globals.Contains("STEREO_INSTANCING_ON") ||
                            !capture.Instanced && globals.Contains("INSTANCING_ON")) return null;
                        globals.Sort(StringComparer.Ordinal);
                        var locals = Items(row, "m_LocalKeywordIndices").Select(Number).Select(Name).ToList();
                        locals.Sort(StringComparer.Ordinal);
                        foreach (var s in globals) Require(s.IndexOfAny(Separators) < 0, "Ambiguous selector");
                        foreach (var s in locals) Require(s.IndexOfAny(Separators) < 0, "Ambiguous selector");
                        return (string.Join(";", globals) + "/" + string.Join(";", locals), Number(row, "m_ShaderHardwareTier"));
                    }
                    var vertices = new Dictionary<(string Keywords, long Tier), AssetTypeValueField>();
                    foreach (var v in Items(Field(pass, "progVertex"), "m_SubPrograms"))
                    {
                        var key = Key(v);
                        if (key == null) continue;
                        Require(!vertices.ContainsKey(key.Value), "Ambiguous stereo capture vertex selector within hardware tier");
                        foreach (var t in Items(v, "m_TextureParams"))
                            Require(Name(Number(t, "m_NameIndex")) != capture.Binding, "Vertex texture fetch for scene color");
                        vertices.Add(key.Value, v);
                    }
                    bool covered = false;
                    foreach (var p in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                    {
                        var key = Key(p);
                        if (key == null) continue;
                        AssetTypeValueField binding = null;
                        foreach (var t in Items(p, "m_TextureParams"))
                        {
                            if (Name(Number(t, "m_NameIndex")) != capture.Binding) continue;
                            Require(binding == null && (Number(t, "m_Dim") == 5 || Number(t, "m_Dim") == 2)
                                && !ShaderSerializationSchema.MultisampledTexture(t),
                                "Scene color requires another texture dimension");
                            binding = t;
                        }
                        if (binding == null) continue;
                        Require(vertices.TryGetValue(key.Value, out var v), "Unmatched capture stage selectors and hardware tier");
                        int register = checked((int)Number(binding, "m_Index"));
                        int sampler = checked((int)Number(binding, "m_SamplerIndex"));
                        Require(register >= 0 && register < 128 && sampler >= 0 && sampler < 16, "Invalid capture sampling slot");
                        bool procedural = Items(v, "m_GlobalKeywordIndices").Any(g => Name(Number(g)) == "PROCEDURAL_INSTANCING_ON");
                        if (procedural && instanceProperties == null)
                            instanceProperties = ShaderMaterialProperties.ReadOriginal(Items(Field(Field(capture.Shader,
                                "m_ParsedForm"), "m_PropInfo"), "m_Props"), version);
                        var vertex = StereoBlitRule.ReadSelector(v, true, programs, Name,
                            procedural ? instanceProperties : null, out var proceduralVs);
                        var pixel = StereoBlitRule.ReadSelector(p, false, programs, Name,
                            procedural ? instanceProperties : null, out var proceduralPs);
                        if (Number(binding, "m_Dim") == 2)
                        {
                            Require(!procedural, "Legacy capture conversion requires a non-procedural selector");
                            int slot = checked((int)Number(p, "m_BlobIndex")) - savedCount;
                            bool replace = owners != null && (uint)slot < (uint)owners.Length && --owners[slot] == 0;
                            SceneColorTextureArray.Convert(v, p, binding, vertex, pixel, Name, programs,
                                sharedViewport && capture.TexelSize, replace);
                        }
                        var proof = D3D11NativeCaptureArrayContract.Validate(vertex.Dxbc, pixel.Dxbc, register, sampler);
                        if (!proof.Success || procedural)
                        {
                            bool instanced = vertex.Keywords.Contains("INSTANCING_ON");
                            Require(instanced == pixel.Keywords.Contains("INSTANCING_ON"), "Capture instance selectors do not match");
                            if (instanced && instanceProperties == null)
                                instanceProperties = ShaderMaterialProperties.ReadOriginal(Items(Field(Field(capture.Shader,
                                    "m_ParsedForm"), "m_PropInfo"), "m_Props"), version);
                            var vs = procedural ? proceduralVs : instanced ? OriginalSpiSourceLayout.ReadInstanced(v, Name, 1, true, instanceProperties, vertex.Dxbc)
                                : OriginalSpiSourceLayout.Read(v, Name, 1, true);
                            var ps = procedural ? proceduralPs : instanced ? OriginalSpiSourceLayout.ReadInstanced(p, Name, 0, true, instanceProperties, pixel.Dxbc)
                                : OriginalSpiSourceLayout.Read(p, Name, 0, true);
                            proof = D3D11OriginalCaptureArrayContract.ValidateSceneColor(vertex.Dxbc, pixel.Dxbc, vs.Plan, ps.Plan,
                                register, sampler);
                        }
                        Require(proof.Success, "Unverified capture eye selection: " + string.Join(" ", proof.Diagnostics));
                        covered = true;
                    }
                    Require(covered, "No verified stereo selector for capture pass");
                    if (blend != null) blend.Apply(pass, vertexRows, fragmentRows, programs, Name, capture.Binding);
                    witnessed = true;
                }
                Require(witnessed, "Missing scene color consumer");
                if (savedCount != programs.Count)
                {
                    layout.Write(programs);
                    var reread = ShaderProgramLayout.Read(capture.Shader, capture.Schema.EntrySize, version, true).TargetPrograms;
                    RequirePreserved(programs.Count == reread.Count, "Capture program count changed");
                    for (int i = 0; i < programs.Count; ++i)
                        RequirePreserved(programs[i].SequenceEqual(reread[i]), "Capture program replay mismatch");
                }
            }

            private static readonly char[] Separators = { ';', '/' };
        }
    }
}
