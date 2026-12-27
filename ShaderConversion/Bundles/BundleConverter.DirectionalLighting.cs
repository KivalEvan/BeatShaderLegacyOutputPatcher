using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>One camera-scoped global bank used by the prepared unshadowed directional passes.</summary>
    /// <remarks>Bind the light direction toward the light, with w=0, in row 0. Supply the genuine
    /// nonproxy SHAr, SHAg, SHAb, SHBr, SHBg, SHBb and SHC for the admitted draws in rows 39–45.
    /// Bind the same light's current VisibleLight.finalColor in row 46. With DirectionalVertexLighting, rows 7–10
    /// must stay zero. Other rows have no reachable reads.
    /// Reuse the requirement with its exact bundle bytes. The caller owns lighting, selector and camera scope.</remarks>
    public sealed partial class StereoDirectionalLightingRequirement
    {
        /// <summary>Exact private global constant-buffer name.</summary>
        public string BindingName { get; }
        /// <summary>Private parameter name used for the light color in this bank.</summary>
        public const string ColorParameter = "_BSLOP_DirectionalLightColor";
        /// <summary>Full buffer size in bytes.</summary>
        public int ByteSize { get; }
        /// <summary>Number of changed, separately verified shader objects.</summary>
        public int ShaderCount { get; }

        internal StereoDirectionalLightingRequirement(string bindingName, int byteSize, int shaderCount)
        {
            BindingName = bindingName;
            ByteSize = byteSize;
            ShaderCount = shaderCount;
        }
    }

    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            internal const string BufferName = "BSLOP_DirectionalLighting";
            internal const string ColorName = StereoDirectionalLightingRequirement.ColorParameter;
            private const string Lighting = "UnityLighting";
            private const string LightColor = "_LightColor0", VertexColors = "unity_LightColor";
            private const string SoftParticles = "SOFTPARTICLES_ON";
            private const string Direction = "_WorldSpaceLightPos0";
            private const string OcclusionSelector = "unity_OcclusionMaskSelector";
            private const string ProbeVolume = "UnityProbeVolume";
            private const string ProbeTexture = "unity_ProbeVolumeSH";
            private const string LegacyMode = "ForwardBase";
            private const string CurrentMode = "SRPDefaultUnlit";
            // The stock Forward renderer list draws the first enabled pass for each
            // tag in this order. Repeating a tag silently drops the later draw.
            private static readonly string[] ForwardModes = { CurrentMode, "UniversalForward", "UniversalForwardOnly" };
            private const int RowBytes = 16, BufferBytes = 768, ColorRow = 46, FirstShRow = 39;
            private static readonly string[] ShFields =
                { "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb", "unity_SHC" };
            private static readonly string[] Selector = { "DIRECTIONAL", "LIGHTPROBE_SH", "STEREO_INSTANCING_ON" };
            private static readonly string[] GraphicsStages = { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };
            private readonly SortedDictionary<long, Candidate> candidates = new SortedDictionary<long, Candidate>();

            private sealed class Candidate
            {
                internal AssetTypeValueField Shader, Pass, Mode;
                internal ShaderSerializationSchema Schema;
                internal ParticleRoute Particle;
                internal bool HasMaterial, HasOpaque, Renderer, RequiresRenderer, Unlit, Instanced, DirectionOnly, NativeBloom;
                internal AssetTypeValueField Additional;
                internal SpriteBlendPlan SpriteBlend;
                internal bool NativeSprite, EquivalentTiers, SavedEnvironment, SavedVertexColors, SoftParticlesOff;
                internal HashSet<string> ColorSelectors;
                internal bool HasUnkeyedMaterial, HasAuthoredInstancing, HasAdditionalPass;
                internal AuthoredSelector[] AuthoredSelectors;
                internal HashSet<string> AuthoredNames;
                internal Dictionary<string, AssetTypeValueField> AuthoredVertices, AuthoredFragments;
                internal string CaptureBinding;
                internal bool DepthCandidate, NativeDepth, CameraCandidate, RepairedEye;
                internal HashSet<string> PlayerKeywords, PlayerWarmups;
                internal bool AllowUserInputs, SavedAudio, NativeGlobals, NativeFog, ProbeLighting, OptionalVolume, FogField;
                internal Candidate Next;
                internal string TargetMode;
                internal Candidate CopySinglePass() => (Candidate)MemberwiseClone();
                internal List<(long Id, AssetTypeValueField Collection, List<AssetTypeValueField> Variants)> Warmups;
            }

            internal bool HasCandidates => candidates.Count != 0;
            private static readonly string[] StereoOnly = { "STEREO_INSTANCING_ON" };
            private static readonly string[] InstancedStereo = { "INSTANCING_ON", "STEREO_INSTANCING_ON" };
            private static readonly string[] WithoutProbes = { "DIRECTIONAL", "STEREO_INSTANCING_ON" };
            private static readonly string[] Instanced = { "DIRECTIONAL", "INSTANCING_ON", "STEREO_INSTANCING_ON" };
            private static readonly string[] InstancedProbes = { "DIRECTIONAL", "INSTANCING_ON", "LIGHTPROBE_SH", "STEREO_INSTANCING_ON" };
            private readonly bool allowLighting, allowUnlit, sharedViewport, rangeRelative, nativeVariants, allowNativeBloom, preserveUnlitGlobals, disableVolumes, allowNativeDepth, allowEnvironment, repairForwardEyes, vertexLighting, inactiveSoftParticles;
            private readonly bool allowSpriteBlend, nativeParticlePasses;
            internal bool MissingDefaultScripts { get; }
            internal bool NativeVariants => nativeVariants;
            internal bool NeedsRendererOwner(long shader) => nativeVariants && candidates.ContainsKey(shader);
            internal int UnlitPasses { get; private set; }
            internal int RepairedEyeShaders { get; private set; }
            internal int NativeBloomPasses { get; private set; }
            internal int NativeGlobalPasses { get; private set; }
            internal bool RequiresNativeDepth { get; private set; }

            internal DirectionalLightingPlan(bool lit, bool unlit, bool sharedViewport, bool repairStaticEyes, StereoProgramRepairs repairs, bool bloom, bool depth)
            {
                allowLighting = lit;
                allowUnlit = unlit;
                this.sharedViewport = sharedViewport;
                rangeRelative = (repairs & StereoProgramRepairs.RangeRelativeFalloff) != 0;
                nativeVariants = (repairs & StereoProgramRepairs.NativeForwardVariants) != 0;
                nativeParticlePasses = nativeVariants && unlit && (repairs & StereoProgramRepairs.NativeParticlePasses) != 0;
                repairForwardEyes = nativeVariants && repairStaticEyes;
                allowSpriteBlend = nativeVariants && sharedViewport && (repairs & StereoProgramRepairs.SpriteDestinationBlend) != 0;
                vertexLighting = nativeVariants && lit && (repairs & StereoProgramRepairs.DirectionalVertexLighting) != 0;
                inactiveSoftParticles = nativeVariants && (repairs & StereoProgramRepairs.InactiveSoftParticles) != 0;
                MissingDefaultScripts = nativeVariants && (repairs & StereoProgramRepairs.MissingDefaultScriptAssembly) != 0;
                allowNativeBloom = nativeVariants && bloom;
                allowNativeDepth = nativeVariants && sharedViewport && depth;
                allowEnvironment = nativeVariants && lit && (repairs & StereoProgramRepairs.UrpEnvironmentColor) != 0;
                disableVolumes = nativeVariants && (repairs & StereoProgramRepairs.DisableUnprovidedLightVolumes) != 0;
                preserveUnlitGlobals = nativeVariants && (repairs & StereoProgramRepairs.PreserveUnlitGlobals) != 0;
            }

            internal void RecordRenderer(long id, bool particle = false)
            {
                if (candidates.TryGetValue(id, out var candidate) &&
                    (candidate.Particle == ParticleRoute.None || particle)) candidate.Renderer = true;
            }

            internal void RecordSprite(long id, long material)
            {
                var candidate = candidates[id];
                if (candidate.SpriteBlend == null) candidate.Renderer = true;
                else candidate.SpriteBlend.RecordRenderer(material);
            }

            internal void RequireRenderer(long id) => candidates[id].RequiresRenderer = true;

            // A standalone material on a non-instanced heightmap can use the same
            // forward proof as a mesh. Do not split up a terrain shader family.
            internal bool CanRecordTerrain(long id)
            {
                var candidate = candidates[id];
                if (candidate.Schema.IsPlayer || candidate.CaptureBinding != null || candidate.Next != null ||
                    candidate.Particle != ParticleRoute.None) return false;
                var form = Field(candidate.Shader, "m_ParsedForm");
                if (Items(form, "m_Dependencies").Count != 0 || Items(candidate.Shader, "m_Dependencies").Count != 0 ||
                    !string.IsNullOrEmpty(Text(form, "m_FallbackName"))) return false;
                foreach (var name in Items(candidate.Pass, "m_NameIndices"))
                {
                    string key = Text(name, "first");
                    if (key.StartsWith("_Terrain", StringComparison.Ordinal) || key.StartsWith("_Splat", StringComparison.Ordinal) ||
                        key.StartsWith("TERRAIN_", StringComparison.Ordinal) || key == "_Control") return false;
                }
                return true;
            }

            // Packed unlit shaders retain their original program, pass index and
            // stencil state. Only the LightMode tag changes for ordinary renderers.
            internal bool CanShareImage(long id) => candidates.TryGetValue(id, out var candidate) &&
                candidate.Schema.IsPlayer && candidate.Unlit && candidate.Next == null &&
                candidate.Additional == null && candidate.CaptureBinding == null;

            internal bool CanRecordSpriteRenderer(long shader)
                => candidates.TryGetValue(shader, out var candidate) && candidate.NativeSprite;

            internal void Exclude(long id) => candidates.Remove(id);

            // PassType is part of the warmup key even when the code and keyword set
            // are unchanged. Commit the matching entries only after the shader succeeds.
            private const int ForwardBaseType = 4, DefaultUnlitType = 14;
            private Dictionary<long, AssetTypeValueField> updatedCollections;

            internal bool RecordWarmup(long id, long collectionId, AssetTypeValueField collection, string path)
            {
                const string prefix = "/m_Shaders/Array/", suffix = "/first";
                if (!nativeVariants || !candidates.TryGetValue(id, out var shader) ||
                    !shader.Unlit || shader.Next != null || shader.NativeBloom || shader.CaptureBinding != null || shader.SoftParticlesOff ||
                    shader.Particle != ParticleRoute.None ||
                    !path.StartsWith(prefix, StringComparison.Ordinal) || !path.EndsWith(suffix, StringComparison.Ordinal) ||
                    path.Length <= prefix.Length + suffix.Length ||
                    !int.TryParse(path.Substring(prefix.Length, path.Length - prefix.Length - suffix.Length),
                        System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index))
                    return false;
                try
                {
                    if (!Unique(collection.TemplateField, "m_Shaders") || !Unique(Field(collection, "m_Shaders").TemplateField, "Array"))
                        return false;
                    var entries = Items(collection, "m_Shaders");
                    if (index >= entries.Count) return false;
                    var pair = entries[index];
                    var key = Field(pair, "first");
                    var values = Field(pair, "second");
                    if (pair.Children.Count != 2 || key.TemplateField.Type != "PPtr<Shader>" || key.Children.Count != 2 ||
                        Number(key, "m_FileID") != 0 || Number(key, "m_PathID") != id ||
                        values.Children.Count != 1 || !Unique(Field(values, "variants").TemplateField, "Array")) return false;
                    var variants = Items(values, "variants");
                    // A homogeneous set keeps its ordering and cannot collide with an
                    // existing SRP entry. A mixed set requires a separate ordering proof.
                    if (variants.Count == 0) return false;
                    if (shader.Warmups != null && shader.Warmups.Any(w => w.Id == collectionId)) return false;
                    var requests = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var variant in variants)
                    {
                        if (variant.Children.Count != 2 || Field(variant, "passType").Value?.ValueType != AssetValueType.Int32 ||
                            Number(variant, "passType") != ForwardBaseType) return false;
                        var names = Text(variant, "keywords").Split(' ');
                        System.Array.Sort(names, StringComparer.Ordinal);
                        if (!requests.Add(string.Join(" ", names))) return false;
                    }

                    // Packed player keywords live in the programs. Check membership
                    // when reading the stages, after validating the collection here.
                    if (shader.Schema.IsPlayer)
                    {
                        if (shader.PlayerWarmups == null) shader.PlayerWarmups = requests;
                        else shader.PlayerWarmups.UnionWith(requests);
                    }
                    else
                    {
                        shader.AuthoredSelectors ??= ReadAuthoredSelectors(shader.Pass, out shader.HasAuthoredInstancing);
                        if (shader.AuthoredSelectors == null) return false;
                        bool directional = HasName(Items(shader.Pass, "m_NameIndices"), "DIRECTIONAL");
                        var eligible = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var selector in shader.AuthoredSelectors)
                        {
                            var keywords = selector.Global.Concat(selector.Local);
                            if (directional) keywords = keywords.Append("DIRECTIONAL");
                            if (!eligible.Add(string.Join(" ", keywords.OrderBy(k => k, StringComparer.Ordinal)))) return false;
                        }
                        if (shader.HasUnkeyedMaterial && !eligible.Contains(directional ? "DIRECTIONAL" : "")) return false;
                        if (!requests.IsSubsetOf(eligible)) return false;
                    }
                    if (shader.Warmups == null) shader.Warmups = new List<(long, AssetTypeValueField, List<AssetTypeValueField>)>();
                    shader.Warmups.Add((collectionId, collection, variants));
                    return true;
                }
                catch (ShaderValidationException) { return false; }
            }

            private int changed;
            private static bool HasOwner(Candidate c) => c.HasMaterial && (c.SpriteBlend?.Required == true
                ? !c.Renderer && !c.RequiresRenderer && c.SpriteBlend.AllOwned
                : c.Renderer || !c.RequiresRenderer && c.Next == null && !c.Unlit && !c.Instanced);

            internal SpriteBlendPlan RequiredSpriteBlend(long id)
                => candidates[id].SpriteBlend is { Required: true } plan ? plan : null;

            internal bool CanCompose(long id)
                => nativeVariants && candidates.TryGetValue(id, out var candidate) &&
                    candidate.Particle != ParticleRoute.Ordered && HasOwner(candidate);

            internal bool HasForwardEyePair(long id)
                => nativeVariants && candidates.TryGetValue(id, out var candidate) &&
                    candidate is { Unlit: false, Next: null, HasAdditionalPass: true, CaptureBinding: null };

            internal bool CanComposeForwardEyePair(long id)
                => HasForwardEyePair(id) && candidates[id] is { HasMaterial: true, Renderer: true, Instanced: false };

            internal bool CanComposeCapture(long id, bool readsCapture)
            {
                if (!CanCompose(id)) return false;
                var candidate = candidates[id];
                // A particle family may include an unused named screen copy.
                // Share the capture planner's actual read proof before removing it.
                if (candidate.Particle == ParticleRoute.Procedural && readsCapture) return false;
                return candidate.AuthoredSelectors != null ||
                    candidate is { Unlit: true, Next: null, NativeBloom: false, Instanced: false };
            }

            // SPI correction preserves the original pass and owner structure. Keep its
            // result intact on failure and publish just one final compressed table.
            internal AssetTypeValueField ComposeStereo(long id, AssetTypeValueField repaired, List<byte[]> pending, string version,
                Action<AssetTypeValueField> verify = null, bool requireForward = false)
            {
                var candidate = candidates[id];
                if (requireForward) candidate = candidate.CopySinglePass();
                else candidates.Remove(id);
                var shader = repaired.Clone();
                var before = Passes(candidate.Shader);
                var after = Passes(shader);
                RequirePreserved(before.Count == after.Count, "Stereo repair changed pass ownership");
                for (var item = candidate; item != null; item = item.Next)
                {
                    item.Pass = after[before.IndexOf(item.Pass)];
                    item.Mode = Field(Items(Field(Field(item.Pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode), "second");
                    item.Shader = shader;
                }
                if (candidate.Additional != null) candidate.Additional = after[before.IndexOf(candidate.Additional)];
                if (TryPrepare(candidate, version, pending, verify))
                {
                    if (requireForward) candidates.Remove(id);
                    return shader;
                }
                if (requireForward) return null;
                if (pending != null) ShaderProgramLayout.Read(repaired, candidate.Schema.EntrySize, version).Write(pending);
                return repaired;

                List<AssetTypeValueField> Passes(AssetTypeValueField tree)
                    => Items(Items(Field(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
            }

            internal void RecordShader(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField capturedPass = null, string captureBinding = null)
            {
                if (schema.IsPlayer ? !nativeVariants || !allowUnlit || capturedPass != null : !schema.HasLocalKeywordArrays) return;
                var platforms = Items(shader, "platforms");
                if (platforms.Count != 1 || Number(platforms[0]) != 4) return;
                var form = Field(shader, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                if (subs.Count != 1) return;
                var passes = Items(subs[0], "m_Passes");
                if (nativeParticlePasses && !schema.IsPlayer && capturedPass == null &&
                    TryRecordParticlePasses(id, shader, schema, passes)) return;
                Candidate candidate = null, last = null;
                AssetTypeValueField additional = null;
                int count = 0, addCount = 0;
                bool hasShadow = false;
                foreach (var pass in passes)
                {
                    if (pass == capturedPass && nativeVariants) continue;
                    if (Number(pass, "m_Type") != 0) return;
                    // A duplicated or separately stored pass tag has different ownership.
                    if (!pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode)) return;
                    var matches = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(IsLightMode).ToArray();
                    if (matches.Length != 1) return;
                    string mode = Text(matches[0], "second");
                    if (!string.Equals(mode, LegacyMode, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(mode, "ForwardAdd", StringComparison.OrdinalIgnoreCase))
                        {
                            ++addCount;
                            additional = pass;
                        }
                        else if (!hasShadow && string.Equals(mode, "ShadowCaster", StringComparison.OrdinalIgnoreCase)) hasShadow = true;
                        else return;
                        continue;
                    }
                    if (count >= ForwardModes.Length || count > 0 && !nativeVariants) return;
                    if (Number(pass, "m_ProgramMask") != 6
                        || GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage))) return;
                    var names = Items(pass, "m_NameIndices");
                    if (!schema.IsPlayer && !HasName(names, StereoOnly[0])) return;
                    bool procedural = ShaderSerializationSchema.ProceduralInstancing(pass);
                    if (procedural && (!nativeParticlePasses || schema.IsPlayer || count != 0 ||
                        capturedPass != null && Text(capturedPass, "m_TextureName").Length == 0)) return;
                    if (nativeVariants && (procedural != HasName(names, ProceduralKeyword) ||
                        procedural != HasName(names, ParticleInstances))) return;
                    bool color = HasName(names, LightColor);
                    bool lighting = HasName(names, Lighting) && (nativeVariants
                        ? color || HasName(names, Direction)
                        : color && Selector.All(name => HasName(names, name)));
                    if (schema.IsPlayer && (lighting || count != 0) || (lighting ? !allowLighting : !allowUnlit)) return;
                    if (procedural && (lighting || HasName(names, "DIRECTIONAL") || HasName(names, Lighting))) return;
                    var item = new Candidate { Shader = shader, Pass = pass, Mode = Field(matches[0], "second"), Schema = schema,
                        Particle = procedural ? ParticleRoute.Procedural : ParticleRoute.None,
                        TargetMode = ForwardModes[count++], Unlit = !lighting, DirectionOnly = lighting && !color,
                        NativeBloom = !schema.IsPlayer && !lighting && allowNativeBloom && HasName(names, CurrentUrpForwardAdapterProof.BloomEyeName)
                            && HasName(names, CurrentUrpForwardAdapterProof.BloomTextureName) };
                    item.NativeFog = allowNativeBloom && item.Unlit && !item.NativeBloom && !schema.IsPlayer &&
                        CurrentUrpForwardAdapterProof.BloomFogValueNames.Any(n => HasName(names, n));
                    if (last == null) candidate = item;
                    else last.Next = item;
                    last = item;
                }
                if (candidate == null || addCount > count) return;
                if (candidate.Particle == ParticleRoute.Procedural &&
                    (count != 1 || addCount != 0 || candidate.NativeBloom || candidate.NativeFog)) return;
                // A separate additive draw is only owned when there is one base.
                if (count == 1 && !candidate.Unlit && !candidate.DirectionOnly && (point || spot)) candidate.Additional = additional;
                candidate.HasAdditionalPass = addCount != 0;
                candidate.CaptureBinding = captureBinding;
                // An unnamed GrabPass snapshots the destination per draw. A camera-wide
                // copy cannot see earlier sprites in this same transparent list.
                candidate.NativeSprite = nativeVariants && candidate.Particle == ParticleRoute.None && !schema.IsPlayer && count == 1 && addCount == 0 &&
                    !hasShadow && candidate.Unlit && !candidate.NativeBloom;
                if (candidate.NativeSprite && capturedPass != null && Text(capturedPass, "m_TextureName").Length == 0)
                {
                    candidate.NativeSprite = allowSpriteBlend && captureBinding != null && !candidate.NativeFog &&
                        passes.Count == 2 && passes[0] == capturedPass && !candidate.Pass["m_HasInstancingVariant"].IsDummy &&
                        !candidate.Pass["m_HasInstancingVariant"].AsBool;
                    if (candidate.NativeSprite) candidate.SpriteBlend = new SpriteBlendPlan(form);
                }
                candidate.OptionalVolume = candidate.Particle == ParticleRoute.None && disableVolumes && captureBinding != null && count == 1 &&
                    !StereoBlitResult.IsLightVolumeInput(captureBinding) && !candidate.NativeBloom &&
                    HasName(Items(candidate.Pass, "m_NameIndices"), VolumeBank);
                if (preserveUnlitGlobals && candidate.Unlit && count == 1 &&
                    !candidate.NativeBloom && captureBinding == null)
                    candidate.AllowUserInputs = true;
                candidate.DepthCandidate = candidate.Particle == ParticleRoute.None && allowNativeDepth && capturedPass != null && captureBinding != null &&
                    Text(capturedPass, "m_TextureName").Length != 0 &&
                    candidate.Unlit && count == 1 && addCount == 0 && !hasShadow &&
                    !candidate.OptionalVolume && !candidate.NativeBloom && !candidate.NativeFog;
                if (candidate.DepthCandidate)
                {
                    var names = Items(candidate.Pass, "m_NameIndices");
                    candidate.DepthCandidate = HasName(names, OriginalSpiCaptureCameraAliasProof.DepthTexture) &&
                        !HasName(names, Lighting) && !HasName(names, IndirectColor);
                }
                candidate.SoftParticlesOff = inactiveSoftParticles && !schema.IsPlayer && passes.Count == 1 &&
                    candidate.Unlit && !candidate.NativeBloom && !candidate.NativeFog &&
                    HasName(Items(candidate.Pass, "m_NameIndices"), SoftParticles) && OnlyMonoSoftParticles(candidate.Pass);
                candidates.Add(id, candidate);
            }

            // Do not bypass an authored stereo soft-particle variant. Every
            // remaining global/local combination must still have a valid SPI pair.
            private static bool OnlyMonoSoftParticles(AssetTypeValueField pass)
            {
                var names = ReadPassNames(pass);
                return Stage("progVertex") && Stage("progFragment");
                bool Stage(string stage)
                {
                    bool soft = false, stereo = false;
                    foreach (var record in Items(Field(pass, stage), "m_SubPrograms"))
                    {
                        var keys = Items(record, "m_GlobalKeywordIndices");
                        bool hasEye = keys.Any(k => ResolveName(names, Number(k)) == StereoOnly[0]);
                        if (keys.Any(k => ResolveName(names, Number(k)) == SoftParticles))
                        {
                            if (hasEye) return false;
                            soft = true;
                        }
                        stereo |= hasEye;
                    }
                    return soft && stereo;
                }
            }

            private static bool HasName(List<AssetTypeValueField> names, string value)
                => names.Any(name => Text(name, "first") == value);

            private static bool IsLightMode(AssetTypeValueField tag)
                => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase);

            // One proof can cover three hardware tiers when they differ only in tier.
            private static bool HasEquivalentStereoTiers(AssetTypeValueField pass, Dictionary<long, string> names)
            {
                var instancing = pass["m_HasInstancingVariant"];
                if (instancing.IsDummy || instancing.Value?.ValueType != AssetValueType.Bool || instancing.AsBool) return false;
                return Stage("progVertex") && Stage("progFragment");

                bool Stage(string stage)
                {
                    var rows = Items(Field(pass, stage), "m_SubPrograms");
                    if (rows.Count != 6) return false;
                    int mono = 0, stereo = 0;
                    AssetTypeValueField firstMono = null, firstStereo = null;
                    foreach (var row in rows)
                    {
                        if (Items(row, "m_LocalKeywordIndices").Count != 0) return false;
                        var keys = Items(row, "m_GlobalKeywordIndices");
                        if (keys.Count == 0)
                        {
                            if (!Add(row, ref firstMono, ref mono)) return false;
                        }
                        else if (keys.Count != 1 || !names.TryGetValue(Number(keys[0]), out var name) ||
                            name != StereoOnly[0] || !Add(row, ref firstStereo, ref stereo)) return false;
                    }
                    return mono == 0b111 && stereo == 0b111;
                }

                bool Add(AssetTypeValueField row, ref AssetTypeValueField first, ref int mask)
                {
                    long tier = Number(row, "m_ShaderHardwareTier");
                    if (tier < 0 || tier > 2 || (mask & (1 << (int)tier)) != 0) return false;
                    mask |= 1 << (int)tier;
                    first ??= row;
                    return first == row || Same(first, row, true);
                }

                // A single proof covers tiers 0, 1 and 2 only when even the blob slot,
                // requirements and complete serialized bindings agree. Never change the selectors.
                static bool Same(AssetTypeValueField a, AssetTypeValueField b, bool root = false)
                {
                    if (a.TemplateField != b.TemplateField || a.Children.Count != b.Children.Count) return false;
                    if (a.Value?.ValueType != AssetValueType.Array && !Equals(a.Value?.AsObject, b.Value?.AsObject)) return false;
                    for (int i = 0; i < a.Children.Count; ++i)
                        if (!(root && a.Children[i].FieldName == "m_ShaderHardwareTier") &&
                            !Same(a.Children[i], b.Children[i])) return false;
                    return true;
                }
            }

            internal void RecordMaterial(long id, long materialId, AssetTypeValueField material)
            {
                if (!candidates.TryGetValue(id, out var candidate)) return;
                if (candidate.Particle == ParticleRoute.Ordered)
                {
                    if (Items(material, "disabledShaderPasses").Count != 0) Exclude(id);
                    else candidate.HasMaterial = true;
                    return;
                }
                // A pass rename must preserve its enable state. Exact keyword and native
                // instance data ownership are also part of the selected source pair.
                bool instanced = Field(material, "m_EnableInstancingVariants").AsBool;
                // Some materials request object instancing even though their pass declares
                // none. Only a complete pair of plain selectors on exclusively owned sprites
                // can proceed in that case. Keep the authored material flag untouched.
                if (candidate.SpriteBlend != null)
                {
                    candidate.SpriteBlend.RecordMaterial(materialId, material, instanced);
                    instanced = false;
                }
                var invalid = material["m_InvalidKeywords"];
                if (candidate.SoftParticlesOff && (instanced || Number(material, "m_CustomRenderQueue") <= 2500 ||
                    !invalid.IsDummy && Array(invalid).Children.Any(k => k.AsString == SoftParticles)) ||
                    (candidate.Schema.IsPlayer || candidate.Particle == ParticleRoute.Procedural || candidate.SoftParticlesOff || candidate.AuthoredSelectors != null ||
                        HasUnqualifiedMaterialKeywords(candidate, material)) && !QualifyAuthoredMaterialKeywords(candidate, material))
                {
                    Exclude(id);
                    return;
                }
                var disabled = Items(material, "disabledShaderPasses");
                for (var item = candidate; item != null; item = item.Next)
                {
                    if (instanced)
                    {
                        var supported = item.Pass["m_HasInstancingVariant"];
                        if (!nativeVariants || supported.IsDummy || !supported.AsBool)
                        {
                            Exclude(id);
                            return;
                        }
                        item.Instanced = true;
                        // The private light pass can batch independently. An authored
                        // keyword family requires the original Add selectors instead.
                        if (candidate.Additional != null && (candidate.ColorSelectors ??= ReadColorSelectors(candidate)) == null)
                            candidate.Additional = null;
                    }
                    if (disabled.Count == 0) continue;
                    string name = Text(Field(item.Pass, "m_State"), "m_Name");
                    foreach (var tag in disabled)
                    {
                        string key = tag.AsString;
                        if (key.Equals(LegacyMode, StringComparison.OrdinalIgnoreCase)
                            || key.Equals(item.TargetMode, StringComparison.OrdinalIgnoreCase)
                            || key.Equals(name, StringComparison.OrdinalIgnoreCase))
                        {
                            Exclude(id);
                            return;
                        }
                    }
                }
                bool ownsBloom = UsesBloom(candidate);
                foreach (var propertyMap in Field(material, "m_SavedProperties").Children)
                {
                    switch (propertyMap.FieldName)
                    {
                        case "m_TexEnvs": case "m_Floats": case "m_Ints": case "m_Colors":
                            foreach (var pair in Array(propertyMap).Children)
                            {
                                string key = Text(pair, "first");
                                if (candidate.AllowUserInputs && key == LegacyOriginalAudioTextureProfile.Semantic) candidate.SavedAudio = true;
                                if (vertexLighting && key == VertexColors)
                                    for (var pass = candidate; pass != null; pass = pass.Next) pass.SavedVertexColors = true;
                                if (allowEnvironment && (key == IndirectColor || key == EnvironmentColor))
                                    for (var pass = candidate; pass != null; pass = pass.Next) pass.SavedEnvironment = true;
                                if (candidate.Additional != null &&
                                    System.Array.IndexOf(StereoDirectionalLightingRequirement.PunctualNames, key) >= 0)
                                    candidate.Additional = null;
                                if (!IsOwnedField(key) && !(ownsBloom && StereoBlitResult.IsBloomFogInput(key)) &&
                                    !(candidate.OptionalVolume && StereoBlitResult.IsLightVolumeInput(key)) &&
                                    !(candidate.DepthCandidate && StereoBlitResult.IsNativeTransparentDepthInput(key))) continue;
                                Exclude(id);
                                return;
                            }
                            break;
                    }
                }
                if (candidate.Additional != null && Number(material, "m_CustomRenderQueue") <= 2500)
                {
                    if (SupportsAdditional(candidate, material)) candidate.HasOpaque = true;
                    else candidate.Additional = null;
                }
                candidate.HasMaterial = true;
            }

            private bool HasUnqualifiedMaterialKeywords(Candidate candidate, AssetTypeValueField material)
            {
                string legacy = material["m_ShaderKeywords"].IsDummy ? "" : Text(material, "m_ShaderKeywords");
                var validField = material["m_ValidKeywords"];
                if (!(candidate.Unlit ? allowUnlit : nativeVariants))
                    return legacy.Length != 0 || (!validField.IsDummy && Array(validField).Children.Count != 0);

                var valid = validField.IsDummy ? null : Array(validField).Children;
                if (legacy.Length == 0 && (valid == null || valid.Count == 0))
                {
                    // An empty material can still select an authored global or local
                    // keyword later. Inspect the pass once, not once per material.
                    if (!candidate.HasUnkeyedMaterial && nativeVariants && candidate.Next == null && !candidate.Schema.IsPlayer &&
                        (candidate.Unlit || candidate.OptionalVolume || candidate.Additional == null) &&
                        (candidate.ColorSelectors ??= ReadColorSelectors(candidate)) == null)
                        return true;
                    candidate.HasUnkeyedMaterial = true;
                    return false;
                }
                candidate.ColorSelectors ??= ReadColorSelectors(candidate);
                var selectors = candidate.ColorSelectors;
                if (selectors == null)
                {
                    // The optional light copy cannot own custom variants. Let the
                    // base pass prove its own selectors regardless of material order.
                    candidate.Additional = null;
                    return true;
                }
                if (legacy.Length != 0 && string.IsNullOrWhiteSpace(legacy)) return true;
                if (valid != null)
                    foreach (var keyword in valid)
                        if (keyword.Value?.ValueType != AssetValueType.String ||
                            string.IsNullOrWhiteSpace(keyword.AsString) || selectors.Contains(keyword.AsString)) return true;

                // Use token boundaries without allocating strings for each legacy material keyword.
                foreach (string selector in selectors)
                {
                    for (int start = legacy.IndexOf(selector, StringComparison.Ordinal); start >= 0;
                        start = legacy.IndexOf(selector, start + selector.Length, StringComparison.Ordinal))
                    {
                        int end = start + selector.Length;
                        if ((start == 0 || char.IsWhiteSpace(legacy[start - 1])) &&
                            (end == legacy.Length || char.IsWhiteSpace(legacy[end]))) return true;
                    }
                }
                return false;
            }

            private sealed class AuthoredSelector
            {
                internal string[] Global, Local;
                internal string Key;
            }

            private bool QualifyAuthoredMaterialKeywords(Candidate candidate, AssetTypeValueField material)
            {
                if (!nativeVariants || candidate.Next != null ||
                    !candidate.Schema.IsPlayer && (!candidate.Unlit && candidate.Additional != null &&
                        !(candidate.CaptureBinding != null && Number(material, "m_CustomRenderQueue") > 2500)))
                    return false;
                try
                {
                    var words = new HashSet<string>(StringComparer.Ordinal);
                    var legacy = material["m_ShaderKeywords"];
                    var valid = material["m_ValidKeywords"];
                    if (!legacy.IsDummy)
                    {
                        string value = Text(material, "m_ShaderKeywords");
                        if (value.Length != 0 && string.IsNullOrWhiteSpace(value)) return false;
                        foreach (string word in value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                            if (!words.Add(word) || IsSupportedEngineColorSelector(word)) return false;
                    }
                    if (!valid.IsDummy)
                    {
                        var qualified = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var field in Array(valid).Children)
                        {
                            if (field.Value?.ValueType != AssetValueType.String) return false;
                            string word = field.AsString;
                            if (word.Length == 0 || word.Any(char.IsWhiteSpace) ||
                                IsSupportedEngineColorSelector(word) || !qualified.Add(word)) return false;
                        }
                        if (!legacy.IsDummy && !qualified.SetEquals(words)) return false;
                        words = qualified;
                    }

                    if (candidate.SoftParticlesOff && words.Contains(SoftParticles)) return false;
                    if (candidate.Schema.IsPlayer)
                    {
                        candidate.PlayerKeywords ??= new HashSet<string>(StringComparer.Ordinal);
                        candidate.PlayerKeywords.Add(string.Join(" ", words.OrderBy(k => k, StringComparer.Ordinal)));
                        return true;
                    }
                    candidate.AuthoredSelectors ??= ReadAuthoredSelectors(candidate.Pass, out candidate.HasAuthoredInstancing);
                    var selectors = candidate.AuthoredSelectors;
                    if (selectors == null || candidate.HasUnkeyedMaterial &&
                        !selectors.Any(s => s.Global.Length == 0 && s.Local.Length == 0))
                        return false;
                    if (candidate.Unlit && words.Count == 0 && selectors.Length == 1 &&
                        selectors[0].Local.Length != 0 && selectors[0].Global.Length == 0)
                        return true;
                    candidate.AuthoredNames ??= new HashSet<string>(selectors.SelectMany(s => s.Global.Concat(s.Local)), StringComparer.Ordinal);
                    words.IntersectWith(candidate.AuthoredNames);
                    return selectors.Any(s => words.SetEquals(s.Global.Concat(s.Local)));
                }
                catch (ShaderValidationException) { return false; }
            }

            private static AuthoredSelector[] ReadAuthoredSelectors(AssetTypeValueField pass, out bool hasInstancing)
            {
                bool hasInstanceRecord = false;
                var names = ReadPassNames(pass);
                var vertex = Stage("progVertex");
                var pixel = Stage("progFragment");
                hasInstancing = hasInstanceRecord;
                if (vertex.Count == 0 || vertex.Count != pixel.Count || !vertex.Keys.All(pixel.ContainsKey) ||
                    vertex.Values.SelectMany(s => s.Global).Intersect(vertex.Values.SelectMany(s => s.Local), StringComparer.Ordinal).Any())
                    return null;
                // Verify every observed tuple, including tuples absent from all serialized
                // materials. Runtime may enable an originally disabled custom keyword.
                return vertex.Values.OrderBy(s => s.Key, StringComparer.Ordinal).ToArray();

                Dictionary<string, AuthoredSelector> Stage(string stage)
                {
                    var result = new Dictionary<string, AuthoredSelector>(StringComparer.Ordinal);
                    foreach (var record in Items(Field(pass, stage), "m_SubPrograms"))
                    {
                        var global = Read(record, "m_GlobalKeywordIndices");
                        var local = Read(record, "m_LocalKeywordIndices");
                        RequireValid(!local.Any(IsSupportedEngineColorSelector),
                            "A local variant cannot own a native forward selector");
                        hasInstanceRecord |= global.Contains("INSTANCING_ON", StringComparer.Ordinal);
                        global = global.Where(key => !IsSupportedEngineColorSelector(key)).ToArray();
                        string key = AuthoredKey(global, local);
                        if (!result.ContainsKey(key)) result.Add(key, new AuthoredSelector { Global = global, Local = local, Key = key });
                    }
                    return result;
                }

                string[] Read(AssetTypeValueField record, string field)
                {
                    var keys = Items(record, field).Select(i => ResolveName(names, Number(i))).OrderBy(key => key, StringComparer.Ordinal).ToArray();
                    RequireValid(keys.All(k => k.Length != 0 && !k.Any(char.IsWhiteSpace)) &&
                        keys.Length == keys.Distinct(StringComparer.Ordinal).Count(), "Invalid authored selector tuple");
                    return keys;
                }
            }

            private static HashSet<string> ReadColorSelectors(Candidate candidate)
            {
                try
                {
                    var selectors = new HashSet<string>(StringComparer.Ordinal);
                    var sub = Items(Field(candidate.Shader, "m_ParsedForm"), "m_SubShaders")[0];
                    // Inspect the original Add pass even if an earlier owner ruled out the additive copy.
                    // The pass and selector set must be independent of material traversal order.
                    foreach (var pass in Items(sub, "m_Passes"))
                    {
                        if (!Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Any(tag => IsLightMode(tag) &&
                            (Text(tag, "second").Equals(LegacyMode, StringComparison.OrdinalIgnoreCase)
                            || Text(tag, "second").Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase))))
                            continue;

                        var names = ReadPassNames(pass);
                        foreach (string stage in GraphicsStages)
                        {
                            var program = pass[stage];
                            if (program.IsDummy) continue;
                            foreach (var record in Items(program, "m_SubPrograms"))
                            {
                                // Custom globals and locals can be changed after the bundle loads,
                                // even when every serialized material starts with them disabled.
                                if (Items(record, "m_LocalKeywordIndices").Count != 0) return null;
                                foreach (var field in Items(record, "m_GlobalKeywordIndices"))
                                {
                                    string key = ResolveName(names, Number(field));
                                    if (!IsSupportedEngineColorSelector(key)) return null;
                                    selectors.Add(key);
                                }
                            }
                        }
                    }
                    return selectors;
                }
                catch (ShaderValidationException) { return null; }
            }

            private static bool IsSupportedEngineColorSelector(string key)
                => key is "DIRECTIONAL" or "DIRECTIONAL_COOKIE" or "LIGHTPROBE_SH" or "VERTEXLIGHT_ON" or
                    "POINT" or "POINT_COOKIE" or "SPOT" or "SHADOWS_CUBE" or "SHADOWS_DEPTH" or "SHADOWS_SCREEN" or
                    "LIGHTMAP_ON" or "DIRLIGHTMAP_COMBINED" or "SHADOWS_SOFT" or "UNITY_SINGLE_PASS_STEREO" or "STEREO_INSTANCING_ON" or
                    "STEREO_MULTIVIEW_ON" or "STEREO_CUBEMAP_RENDER_ON" or "INSTANCING_ON" or ProceduralKeyword;

            private static bool IsOwnedField(string name)
                => name == BufferName || name == ColorName || name == LightColor || name == Direction
                    || name == OcclusionSelector || ShFields.Contains(name, StringComparer.Ordinal);

            internal StereoDirectionalLightingRequirement Apply(AssetsFile file, MemberSnapshot member,
                Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                if (member.Endianness) return null;
                foreach (var pair in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var info = file.GetAssetInfo(pair.Key);
                    if (info.Replacer == null && HasOwner(pair.Value) && TryPrepare(pair.Value, member.UnityVersion, null))
                        commit(info, pair.Value.Shader);
                }
                if (updatedCollections != null)
                    foreach (var collection in updatedCollections)
                        commit(file.GetAssetInfo(collection.Key), collection.Value);
                return changed == 0 ? null : new StereoDirectionalLightingRequirement(BufferName, BufferBytes, changed)
                { PointShaders = pointCount, SpotShaders = spotCount };
            }

            private bool TryPrepare(Candidate candidate, string version, List<byte[]> pending, Action<AssetTypeValueField> verify = null)
            {
                // Limit decoded programs to this shader, including verification of its rewritten pairs.
                using var parsing = nativeVariants ? DxbcParsingScope.Begin() : null;
                try
                {
                    if (candidate.Particle == ParticleRoute.Ordered) RouteParticlePasses(candidate, version);
                    else PrepareShader(candidate, version, pending);
                    verify?.Invoke(candidate.Shader);
                }
                catch (UnsupportedShaderException) { return false; }
                catch (UnsupportedProgramException e)
                {
                    if (e.Kind == ProgramRejectionKind.InvalidData || e.Kind == ProgramRejectionKind.ResourceLimit)
                        RequireProgram(e.Kind, e.Message);
                    return false;
                }
                if (candidate.Warmups != null)
                {
                    updatedCollections ??= new Dictionary<long, AssetTypeValueField>();
                    foreach (var set in candidate.Warmups)
                    {
                        foreach (var variant in set.Variants) Field(variant, "passType").AsInt = DefaultUnlitType;
                        updatedCollections[set.Id] = set.Collection;
                    }
                }
                bool repairedEye = false;
                bool usesLight = false;
                for (var item = candidate; item != null; item = item.Next)
                {
                    repairedEye |= item.RepairedEye;
                    if (item.Unlit)
                    {
                        ++UnlitPasses;
                        if (item.NativeBloom || item.NativeFog) ++NativeBloomPasses;
                        if (item.ProbeLighting) usesLight = true;
                        if (item.NativeGlobals) ++NativeGlobalPasses;
                        RequiresNativeDepth |= item.NativeDepth;
                    }
                    else usesLight = true;
                }
                if (repairedEye) ++RepairedEyeShaders;
                if (usesLight) ++changed;
                return true;
            }

            private void PrepareShader(Candidate candidate, string version, List<byte[]> pending)
            {
                var shader = candidate.Shader;
                var form = Field(shader, "m_ParsedForm");
                var properties = Items(Field(form, "m_PropInfo"), "m_Props");
                Require(!properties.Any(property => IsOwnedField(Text(property, "m_Name")) ||
                    candidate.OptionalVolume && StereoBlitResult.IsLightVolumeInput(Text(property, "m_Name")) ||
                    candidate.DepthCandidate && StereoBlitResult.IsNativeTransparentDepthInput(Text(property, "m_Name"))) &&
                    (!(candidate.DepthCandidate || candidate.OptionalVolume) || !ShaderSerializationSchema.NonModifiableTextures(shader)
                        .Any(p => candidate.DepthCandidate && StereoBlitResult.IsNativeTransparentDepthInput(Text(p, "first")) ||
                            candidate.OptionalVolume && StereoBlitResult.IsLightVolumeInput(Text(p, "first")))),
                    "Directional input would replace an authored material property");

                if (candidate.Schema.IsPlayer)
                {
                    ProvePlayerUnlit(candidate, properties);
                    candidate.Mode.AsString = candidate.TargetMode;
                    return;
                }
                var layout = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version, true);
                Require(!layout.IsMixed, "Directional input requires a single D3D11 target");
                int authoredCount = layout.TargetPrograms.Count;
                int[] owners = null;
                if (pending != null)
                {
                    RequirePreserved(pending.Count > authoredCount, "Stereo repair did not append any programs");
                    for (int i = authoredCount; i < pending.Count; i++) layout.TargetPrograms.Add(pending[i]);
                    owners = new int[pending.Count - authoredCount];
                    foreach (var sourcePass in Items(Items(form, "m_SubShaders").Single(), "m_Passes"))
                        foreach (string stage in GraphicsStages)
                        {
                            if (sourcePass[stage].IsDummy) continue;
                            foreach (var record in Items(sourcePass[stage], "m_SubPrograms"))
                            {
                                int slot = checked((int)Number(record, "m_BlobIndex"));
                                RequirePreserved(slot >= 0 && slot < pending.Count, "Stereo program index is outside the pending table");
                                if (slot >= authoredCount) ++owners[slot - authoredCount];
                            }
                        }
                }
                // All bases share one program table. Commit only after the complete
                // pass family has verified, preserving authored ordinals and states.
                List<byte[]> programs = null;
                for (var item = candidate; item != null; item = item.Next)
                {
                    var names = ReadPassNames(item.Pass);
                    string Name(long index) => ResolveName(names, index);
                    if (item.AuthoredSelectors != null)
                    {
                        Func<string, bool> ownsArray = item.Unlit ? null : OwnsArray;
                        item.AuthoredVertices = IndexAuthoredStages(layout, item.Pass, "progVertex", Name, ownsArray);
                        item.AuthoredFragments = IndexAuthoredStages(layout, item.Pass, "progFragment", Name, ownsArray);

                        bool OwnsArray(string binding)
                        {
                            if (binding == item.CaptureBinding || binding == OriginalSpiCaptureCameraAliasProof.DepthTexture ||
                                item.OptionalVolume && binding == VolumePoints) return true;
                            var declared = properties.Where(p => Text(p, "m_Name") == binding).ToArray();
                            return declared.Length == 1 && Number(declared[0], "m_Type") == 4
                                && Number(Field(declared[0], "m_DefTexture"), "m_TexDim") == 5;
                        }
                    }
                    item.EquivalentTiers = nativeVariants && pending == null && item.AuthoredSelectors == null &&
                        HasEquivalentStereoTiers(item.Pass, names);
                    item.CameraCandidate = repairForwardEyes && pending == null && item.CaptureBinding == null &&
                        !item.NativeBloom && names.ContainsValue("unity_StereoWorldSpaceCameraPos");
                    if (item.Unlit)
                    {
                        if (item.NativeBloom || item.OptionalVolume ||
                            nativeVariants && allowLighting && names.ContainsValue(Lighting) || allowEnvironment && names.ContainsValue(IndirectColor)
                            || item.CameraCandidate)
                            programs ??= new List<byte[]>(layout.TargetPrograms);
                        ProveUnlit(item, layout, names, Name, properties, programs, owners);
                    }
                    else
                    {
                        programs ??= new List<byte[]>(layout.TargetPrograms);
                        PrepareLitPass(item, layout, names, Name, programs, owners);
                    }
                    if (item.EquivalentTiers && programs != null)
                    {
                        CopyEditedTiers(item.Pass, "progVertex", authoredCount);
                        CopyEditedTiers(item.Pass, "progFragment", authoredCount);
                    }
                    item.Mode.AsString = item.TargetMode;
                }
                programs ??= pending;
                if (programs == null || pending == null && programs.Count == authoredCount) return;
                layout.Write(programs);
                var reread = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(programs.Count == reread.Count, "Directional program table length changed");
                for (int i = 0; i < programs.Count; ++i)
                    RequirePreserved(programs[i].SequenceEqual(reread[i]), "Directional program replay mismatch");
            }

            // HasEquivalentStereoTiers proved equality except for the tier. ReadStage
            // selected the first SPI record. Share only its newly appended program and
            // matching bindings. MONO and the hardware tier selection are unchanged.
            private static void CopyEditedTiers(AssetTypeValueField pass, string stage, int sourceCount)
            {
                var rows = Items(Field(pass, stage), "m_SubPrograms");
                AssetTypeValueField first = null;
                for (int i = 0; i < rows.Count; ++i)
                {
                    var row = rows[i];
                    if (Items(row, "m_GlobalKeywordIndices").Count == 0) continue;
                    if (first == null)
                    {
                        if (Number(row, "m_BlobIndex") < sourceCount) return;
                        first = row;
                        continue;
                    }
                    var copy = first.Clone();
                    SetNumber(Field(copy, "m_ShaderHardwareTier"), Number(row, "m_ShaderHardwareTier"));
                    rows[i] = copy;
                }
            }

            private void PrepareLitPass(Candidate candidate, ShaderProgramLayout layout, Dictionary<long, string> names,
                Func<long, string> Name, List<byte[]> programs, int[] owners)
            {
                var pass = candidate.Pass;
                long maxName = names.Keys.Max();
                RequireLimit(maxName <= int.MaxValue - 2, "Directional shader name-index limit");
                int bufferIndex = (int)maxName + 1, colorIndex = (int)maxName + 2;
                names.Add(bufferIndex, BufferName);
                if (!candidate.DirectionOnly) names.Add(colorIndex, ColorName);
                var fragments = Array(Field(Field(pass, "progFragment"), "m_SubPrograms"));
                var replacements = new List<AssetTypeValueField>(fragments.Children);
                // Some authored passes read the lighting bank directly, without a light
                // keyword. Only demand pairs for features the pass actually exposes.
                bool probes = names.ContainsValue("LIGHTPROBE_SH");
                if (names.ContainsValue("DIRECTIONAL"))
                {
                    if (probes) Pair(Selector, false);
                    if (nativeVariants) Pair(WithoutProbes, false);
                    if (candidate.Instanced || candidate.HasAuthoredInstancing)
                    {
                        Pair(Instanced, true);
                        if (probes) Pair(InstancedProbes, true);
                    }
                }
                else
                {
                    Require(!probes && !candidate.Instanced && !candidate.HasAuthoredInstancing,
                        "Unqualified lighting variants without a directional selector");
                    Pair(StereoOnly, false);
                }
                void Pair(string[] keys, bool instanced)
                {
                    if (candidate.AuthoredSelectors == null)
                        PreparePair(candidate, layout, Name, keys, instanced, bufferIndex, colorIndex, programs, replacements, owners);
                    else foreach (var authored in candidate.AuthoredSelectors)
                        PreparePair(candidate, layout, Name, keys, instanced, bufferIndex, colorIndex, programs, replacements, owners, authored);
                }
                ReplaceArray(fragments, replacements);
                var nameArray = Array(Field(pass, "m_NameIndices"));
                bool sorted = nameArray.Children.Select(pair => Text(pair, "first")).SequenceEqual(
                    nameArray.Children.Select(pair => Text(pair, "first")).OrderBy(name => name, StringComparer.Ordinal));
                AppendPair(nameArray, BufferName, bufferIndex);
                if (!candidate.DirectionOnly) AppendPair(nameArray, ColorName, colorIndex);
                if (sorted) ReplaceArray(nameArray, nameArray.Children.OrderBy(pair => Text(pair, "first"), StringComparer.Ordinal).ToList());
                if (candidate.Additional != null && candidate.HasOpaque)
                {
                    if (point && TryAppendPunctual(candidate, layout, programs, false)) ++pointCount;
                    if (spot && TryAppendPunctual(candidate, layout, programs, true)) ++spotCount;
                }
            }

            private void PreparePair(Candidate candidate, ShaderProgramLayout layout, Func<long, string> Name,
                string[] keys, bool instanced, int bufferIndex, int colorIndex, List<byte[]> programs,
                List<AssetTypeValueField> replacements, int[] owners, AuthoredSelector authored = null)
            {
                var pass = candidate.Pass;
                var vertex = ReadStage(candidate, layout, pass, keys, Name, "progVertex", nativeVariants ? 0 : 16, authored);
                var pixel = ReadStage(candidate, layout, pass, keys, Name, "progFragment", (int)vertex.Program.ProgramType + 2, authored);
                Require(Number(vertex.Record, "m_ShaderRequirements") == Number(pixel.Record, "m_ShaderRequirements"),
                    "Directional SPI pair has different shader capability selectors");

                var vs = OriginalSpiPipelineSourceLayout.Read(vertex.Record, Name, 1, true, instanced, false, vertex.Program.Dxbc);
                var ps = OriginalSpiPipelineSourceLayout.Read(pixel.Record, Name, 0, true, instanced, false, pixel.Program.Dxbc);
                if (instanced)
                {
                    RequireVertexInstances(vs, nativeVariants && keys == InstancedProbes);
                    if (keys == InstancedProbes) RequireInstances(ps, true);
                    else Require(ps.Arrays.Count == 0, "Unexpected fragment instance array");
                }
                bool vertexLit = vertexLighting && (keys == Selector || keys == WithoutProbes) && candidate.CaptureBinding == null &&
                    !candidate.DirectionOnly && vs.Buffers.Any(b => b.Layout.SourceBufferName == Lighting);
                bool vertexColor = vertexLit && vs.Buffers.Any(b => b.Layout.SourceBufferName == "$Globals" &&
                    b.Layout.Members.Any(m => m.Parameter.Semantic == LightColor));
                Require(vs.Buffers.All(bank => bank.Layout.SourceBufferName == Lighting
                    ? nativeVariants && (keys == Selector || vertexLit) && bank.Layout.Members.All(m =>
                        ShFields.Contains(m.Parameter.Semantic, StringComparer.Ordinal) || vertexLit && m.Parameter.Semantic == Direction)
                    : bank.Layout.SourceBufferName != ProbeVolume && bank.Layout.Members.All(member =>
                        !IsOwnedField(member.Parameter.Semantic) || vertexColor && bank.Layout.SourceBufferName == "$Globals" &&
                        member.Parameter.Semantic == LightColor)), "Directional vertex has a separate lighting or probe consumer");
                if (vertexColor)
                {
                    // Some passes evaluate the main color entirely in the vertex stage.
                    // Let the fragment keep its inputs and require the original varying link.
                    var properties = UnlitProperties(Items(Field(Field(candidate.Shader, "m_ParsedForm"), "m_PropInfo"), "m_Props"));
                    ValidateUnlitStage(candidate, pixel.Record, pixel.Program, ps, 0, false, Name, properties, false);
                    CheckLink(vertex.Program, vs, pixel.Program, ps);
                    var bank = Buffer(vs, Lighting);
                    var channels = QualifyLightingBank(bank, vertex.Program, vs, false, false, false, stage: 1);
                    Vector(Buffer(vs, "$Globals"), LightColor);
                    CurrentUrpForwardAdapterProof.MigrateUnshadowedLighting(vertex.Record, vertex.Record, vertex.Program,
                        vs, Name, _ => colorIndex, BufferName, ColorName, vertex: true);
                    channels[ColorRow] = 15;
                    DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(vertex.Program.Dxbc, 1, bank.Register, channels, vs.Plan.Textures);
                    BindLighting(vertex.Record, Name, bufferIndex);
                    UnityBindings.Validate(vertex.Program, vertex.Record, Name);
                    var moved = OriginalSpiPipelineSourceLayout.Read(vertex.Record, Name, 1, true, false, false, vertex.Program.Dxbc);
                    CheckLink(vertex.Program, moved, pixel.Program, ps);
                    Store(vertex.Record, vertex.Program.Encode(), layout, programs, owners);
                    return;
                }
                var lighting = ps.Buffers.Any(bank => bank.Layout.SourceBufferName == Lighting) ? Buffer(ps, Lighting) : null;
                var globals = candidate.DirectionOnly ? null : Buffer(ps, "$Globals");
                if (nativeVariants && allowUnlit && !instanced && !candidate.DirectionOnly &&
                    candidate.CaptureBinding != null && !candidate.OptionalVolume && candidate.AuthoredSelectors != null &&
                    lighting == null && !globals.Layout.Members.Any(m => m.Parameter.Semantic == LightColor))
                {
                    Require(!vs.Buffers.Any(b => b.Layout.SourceBufferName == Lighting) &&
                        !ps.Buffers.Any(b => b.Layout.SourceBufferName == ProbeVolume) &&
                        !ps.Textures.Any(t => t.BindingName == ProbeTexture),
                        "A color-free material variant cannot depend on a legacy probe");
                    var fields = UnlitProperties(Items(Field(Field(candidate.Shader, "m_ParsedForm"), "m_PropInfo"), "m_Props"));
                    ValidateUnlitStage(candidate, vertex.Record, vertex.Program, vs, 1, false, Name, fields, false);
                    ValidateUnlitStage(candidate, pixel.Record, pixel.Program, ps, 0, false, Name, fields, false);
                    CheckLink(vertex.Program, vs, pixel.Program, ps);
                    return;
                }
                bool ambientOnly = candidate.OptionalVolume && !candidate.DirectionOnly &&
                    !globals.Layout.Members.Any(m => m.Parameter.Semantic == LightColor);
                int colorOffset = candidate.DirectionOnly || ambientOnly ? 0 : Vector(globals, LightColor);
                bool selector = lighting != null && lighting.Layout.Members.Any(member => member.Parameter.Semantic == OcclusionSelector);
                var proxy = ps.Textures.Where(texture => texture.BindingName == ProbeTexture).ToArray();
                bool volume = ps.Buffers.Any(bank => bank.Layout.SourceBufferName == ProbeVolume);
                Require((volume ? proxy.Length == 1 && proxy[0].UnityDimension == 3 : proxy.Length == 0 && !selector)
                    && !ps.Textures.Any(texture => texture.BindingName == "_ShadowMapTexture" || texture.BindingName == "unity_ShadowMask"
                        || texture.BindingName == "_MainLightShadowmapTexture" || texture.BindingName == "unity_Lightmap"
                        || texture.BindingName == "unity_LightmapInd"),
                    "Directional pass has a shadow/lightmap resource or an unqualified proxy volume");
                // Native probe instancing can supply all SH coefficients without UnityLighting.
                if (lighting == null)
                    Require(keys == InstancedProbes && !volume,
                        "Directional pass without UnityLighting needs native instance probes");
                var masks = lighting == null ? null : QualifyLightingBank(lighting, pixel.Program, ps, volume, selector,
                    candidate.DirectionOnly, zeroVertexColors: vertexLit && !volume && !selector && !candidate.SavedVertexColors &&
                    !Items(Field(Field(candidate.Shader, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                        .Any(p => Text(p, "m_Name") == VertexColors));
                if (candidate.DirectionOnly)
                    Require(lighting != null && !volume && !selector && masks[0] != 0,
                        "Direction-only lighting requires a direct direction without a probe volume");
                // Existing hosts opt in to the full, uniform SH bank only. The native
                // variant contract additionally covers sparse and per-instance inputs.
                if (!nativeVariants)
                {
                    Require(volume && selector && masks[0] != 0, "Legacy directional inputs require the full probe bank");
                    for (int i = 0; i < ShFields.Length; i++)
                        Require(masks[FirstShRow + i] != 0, "Legacy directional inputs require complete SH coefficients");
                }
                D3D11CurrentUrpForwardAdapter.VolumeBounds volumeBounds = null;
                if (candidate.OptionalVolume)
                {
                    var eyes = new Dictionary<uint, int>();
                    SelectDisabledVolume(candidate, Name, vertex.Record, vertex.Program, pixel.Record, pixel.Program, ps, eyes);
                    if (globals != null && !ambientOnly)
                        volumeBounds = new D3D11CurrentUrpForwardAdapter.VolumeBounds(ps.Plan, globals.Register, eyes);
                }
                else try { CheckForwardLink(candidate, layout, Name, vertex.Program, vs, pixel.Record, pixel.Program, ps); }
                catch (UnsupportedShaderException) when (nativeVariants && globals != null)
                {
                    if (!VolumeArrays(globals, out int first, out int capacity)) throw;
                    volumeBounds = D3D11CurrentUrpForwardAdapter.VolumeBounds.Guard(
                        ref pixel.Program.Dxbc, ps.Plan, globals.Register, first, capacity);
                    CheckLink(vertex.Program, vs, pixel.Program, ps);
                }
                if (vs.Buffers.Any(bank => bank.Layout.SourceBufferName == Lighting))
                {
                    // Split SH evaluation places the quadratic terms in the vertex stage.
                    // Retain the exact coefficient layout and executable in both stages.
                    QualifyLightingBank(Buffer(vs, Lighting), vertex.Program, vs, false, false, false, stage: 1);
                    RenameLighting(vertex.Program, vertex.Record, Name);
                    BindLighting(vertex.Record, Name, bufferIndex);
                    UnityBindings.Validate(vertex.Program, vertex.Record, Name);
                    vs = OriginalSpiPipelineSourceLayout.Read(vertex.Record, Name, 1, true, false, false, vertex.Program.Dxbc);
                    Store(vertex.Record, vertex.Program.Encode(), layout, programs, owners);
                }
                var recordCopy = pixel.Record.Clone();
                if (lighting == null)
                {
                    if (globals.Layout.Members.Count == 1)
                        MigrateColorOnly(pixel.Program, recordCopy, ps, globals, colorOffset, Name, bufferIndex, colorIndex);
                    else
                        SplitGlobalColor(pixel.Program, recordCopy, ps, globals, colorOffset, Name, bufferIndex, colorIndex, volumeBounds);
                }
                else
                {
                    if (ambientOnly)
                    {
                        Require(!selector && lighting.Layout.Members.All(m => ShFields.Contains(m.Parameter.Semantic, StringComparer.Ordinal)),
                            "Directional variant without main light needs a pure ambient bank");
                        if (volume)
                            pixel.Program.Dxbc = DxbcCurrentNonProxyVolume.Adapt(pixel.Program.Dxbc, ps.Plan,
                                Buffer(ps, ProbeVolume).Register, proxy[0].Register, out _);
                        RenameLighting(pixel.Program, pixel.Record, Name);
                    }
                    else if (candidate.DirectionOnly)
                    {
                        // Only the bank name changes. Do not add a color field or rewrite the executable.
                        RenameLighting(pixel.Program, pixel.Record, Name);
                    }
                    else
                    {
                        CurrentUrpForwardAdapterProof.MigrateUnshadowedLighting(pixel.Record, recordCopy, pixel.Program, ps,
                            Name, _ => colorIndex, BufferName, ColorName, keys == InstancedProbes ? ps.Arrays[0].Register : (int?)null,
                            hasDirection: masks[0] != 0, volumeBounds: volumeBounds);
                        masks[ColorRow] = 15;
                        DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(pixel.Program.Dxbc, 0, lighting.Register, masks, ps.Plan.Textures);
                    }
                    BindLighting(recordCopy, Name, bufferIndex);
                }
                UnityBindings.Validate(pixel.Program, recordCopy, Name);
                var changedPs = OriginalSpiPipelineSourceLayout.Read(recordCopy, Name, 0, true, instanced, false, pixel.Program.Dxbc);
                if (!candidate.OptionalVolume) CheckLink(vertex.Program, vs, pixel.Program, changedPs);
                var records = Items(Field(pass, "progFragment"), "m_SubPrograms");
                replacements[records.IndexOf(pixel.Record)] = recordCopy;
                Store(recordCopy, pixel.Program.Encode(), layout, programs, owners);
            }

            private static void Store(AssetTypeValueField record, byte[] encoded, ShaderProgramLayout layout,
                List<byte[]> programs, int[] owners)
            {
                var index = Field(record, "m_BlobIndex");
                int slot = checked((int)Number(index));
                if (owners != null)
                {
                    // Only overwrite a newly generated entry with one owner. Other
                    // selectors may still need the stereo-only executable.
                    int local = slot - (layout.TargetPrograms.Count - owners.Length);
                    if (local >= 0 && --owners[local] == 0)
                    {
                        programs[slot] = encoded;
                        return;
                    }
                }
                SetNumber(index, programs.Count);
                programs.Add(encoded);
            }

            private static void RenameLighting(UnityProgram program, AssetTypeValueField record, Func<long, string> name)
            {
                var rename = new BufferBindingEdit { SourceName = Lighting, TargetName = BufferName, TargetSize = BufferBytes };
                program.Bindings = UnityBindings.Rewrite(program, record, name, new[] { rename }, null);
            }

            private static void BindLighting(AssetTypeValueField record, Func<long, string> name, int index)
            {
                var group = Items(record, "m_ConstantBuffers").Single(bank => name(Number(bank, "m_NameIndex")) == Lighting);
                var binding = Items(record, "m_ConstantBufferBindings").Single(bank => name(Number(bank, "m_NameIndex")) == Lighting);
                SetNumber(Field(group, "m_NameIndex"), index);
                SetNumber(Field(binding, "m_NameIndex"), index);
            }

            private static int[] QualifyLightingBank(OriginalSpsSourceBuffer lighting, UnityProgram program, OriginalSpiPipelineSourceLayout layout,
                bool volume, bool selector, bool directionOnly, int stage = 0, bool zeroVertexColors = false)
            {
                Require(lighting.Layout.ByteSize == BufferBytes, "Directional lighting extent differs");
                var masks = new int[BufferBytes / RowBytes];
                // Qualify the fields this program actually declares. In particular an unshadowed
                // light can have neither a probe sampler nor a baked occlusion selector.
                foreach (var member in lighting.Layout.Members)
                {
                    var field = member.Parameter;
                    string semantic = field.Semantic;
                    if (directionOnly && semantic != Direction) continue;
                    // The non-vertex-light vertex variant can still link a shared
                    // fragment that fetches the first four legacy colors.
                    if (zeroVertexColors && semantic == VertexColors && field.ByteOffset == 7 * RowBytes &&
                        field.ArrayCount == 8 && field.ComponentCount == 4 && field.MatrixRows == 0 &&
                        field.NumericType == UnityShaderNumericType.Float32)
                    {
                        for (int i = 7; i <= 10; ++i) masks[i] = 15;
                        continue;
                    }
                    int row;
                    if (semantic == Direction) row = 0;
                    else if (semantic == OcclusionSelector) row = ColorRow;
                    else
                    {
                        int index = System.Array.IndexOf(ShFields, semantic);
                        // A declaration alone creates no producer demand. Unknown fields
                        // grant no readable lanes. The DXBC proof below enforces that.
                        if (index < 0) continue;
                        row = FirstShRow + index;
                    }
                    Vector(lighting, semantic, row * RowBytes);
                    masks[row] = 15;
                }
                Require(selector || layout.Plan.Buffers.Single(b => b.Register == lighting.Register).ReadableMasks[ColorRow] == 0,
                    "An existing declaration owns the directional color row");
                if (volume)
                {
                    var probe = Buffer(layout, ProbeVolume);
                    Require(probe.Layout.ByteSize == 112, "Directional proxy layout extent differs");
                    Vector(probe, "unity_ProbeVolumeParams", 0);
                }
                bool consumed = DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, lighting.Register, masks, layout.Plan.Textures);
                Require(consumed || stage == 0 && !directionOnly, "No direct read of the lighting bank");
                return masks;
            }

            private static void MigrateColorOnly(UnityProgram pixel, AssetTypeValueField record,
                OriginalSpiPipelineSourceLayout ps, OriginalSpsSourceBuffer globals, int colorOffset, Func<long, string> Name,
                int bufferIndex, int colorIndex)
            {
                int sourceRow = colorOffset / RowBytes;
                var sourceMasks = new int[globals.Layout.ByteSize / RowBytes];
                sourceMasks[sourceRow] = 15;
                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(pixel.Dxbc, 0, globals.Register, sourceMasks, ps.Plan.Textures);
                pixel.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptUnshadowedColorOnly(pixel.Dxbc, globals.Register,
                    sourceRow, ColorRow, BufferBytes / RowBytes);
                var targetMasks = new int[BufferBytes / RowBytes];
                targetMasks[ColorRow] = 15;
                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(pixel.Dxbc, 0, globals.Register, targetMasks, ps.Plan.Textures);
                var edit = new BufferBindingEdit { SourceName = "$Globals", TargetName = BufferName, TargetSize = BufferBytes };
                edit.ParameterOffsets.Add(LightColor, ColorRow * RowBytes);
                edit.ParameterNames.Add(LightColor, ColorName);
                pixel.Bindings = UnityBindings.Rewrite(pixel, record, Name, new[] { edit }, null);
                var group = Items(record, "m_ConstantBuffers").Single(bank => Name(Number(bank, "m_NameIndex")) == "$Globals");
                var binding = Items(record, "m_ConstantBufferBindings").Single(bank => Name(Number(bank, "m_NameIndex")) == "$Globals");
                var color = Items(group, "m_VectorParams").Single();
                SetNumber(Field(group, "m_NameIndex"), bufferIndex);
                SetNumber(Field(group, "m_Size"), BufferBytes);
                SetNumber(Field(binding, "m_NameIndex"), bufferIndex);
                SetNumber(Field(color, "m_NameIndex"), colorIndex);
                SetNumber(Field(color, "m_Index"), ColorRow * RowBytes);
            }

            private static void SplitGlobalColor(UnityProgram pixel, AssetTypeValueField record,
                OriginalSpiPipelineSourceLayout ps, OriginalSpsSourceBuffer globals, int colorOffset, Func<long, string> Name,
                int bufferIndex, int colorIndex, D3D11CurrentUrpForwardAdapter.VolumeBounds volumeBounds)
            {
                int usedSlots = 0;
                foreach (var buffer in ps.Plan.Buffers) usedSlots |= 1 << buffer.Register;
                const int limit = D3D11CurrentUrpForwardAdapter.BindableConstantBufferCount;
                int slot = 0;
                while (slot < limit && (usedSlots & (1 << slot)) != 0) slot++;
                Require(slot < limit, "Shared directional color requires a free fragment constant-buffer slot");

                var groups = Array(Field(record, "m_ConstantBuffers"));
                var bindings = Array(Field(record, "m_ConstantBufferBindings"));
                var group = groups.Children.Single(bank => Name(Number(bank, "m_NameIndex")) == "$Globals");
                var binding = bindings.Children.Single(bank => Name(Number(bank, "m_NameIndex")) == "$Globals").Clone();
                var bankCopy = group.Clone();
                var sourceVectors = Array(Field(group, "m_VectorParams"));
                var sourceColor = sourceVectors.Children.Single(field => Name(Number(field, "m_NameIndex")) == LightColor);
                var color = sourceColor.Clone();
                const int targetOffset = ColorRow * RowBytes;

                pixel.Bindings = UnityBindings.MoveVectorToNewBuffer(pixel, record, Name, "$Globals", LightColor, BufferName,
                    BufferBytes, slot, new RuntimeBufferParameter(ColorName, targetOffset, 4));
                pixel.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptUnshadowedColorSplit(pixel.Dxbc, globals.Register,
                    colorOffset / RowBytes, slot, ColorRow, BufferBytes / RowBytes, volumeBounds);

                ReplaceArray(sourceVectors, sourceVectors.Children.Where(field => field != sourceColor).ToList());
                SetNumber(Field(bankCopy, "m_NameIndex"), bufferIndex);
                SetNumber(Field(bankCopy, "m_Size"), BufferBytes);
                SetNumber(Field(color, "m_NameIndex"), colorIndex);
                SetNumber(Field(color, "m_Index"), targetOffset);
                ReplaceArray(Array(Field(bankCopy, "m_VectorParams")), new List<AssetTypeValueField> { color });
                ReplaceArray(Array(Field(bankCopy, "m_MatrixParams")), new List<AssetTypeValueField>());
                SetNumber(Field(binding, "m_NameIndex"), bufferIndex);
                SetNumber(Field(binding, "m_Index"), slot);
                ReplaceArray(groups, new List<AssetTypeValueField>(groups.Children) { bankCopy });
                ReplaceArray(bindings, new List<AssetTypeValueField>(bindings.Children) { binding });
            }

            private static void RequireVertexInstances(OriginalSpiPipelineSourceLayout stage, bool probes)
            {
                if (probes && stage.Arrays.Count == 2)
                {
                    // Split probe evaluation may use the native SH bank in both stages.
                    int transforms = stage.Arrays[0].GroupName == "UnityInstancing_PerDraw0" ? 0 : 1;
                    RequireInstanceArray(stage.Arrays[transforms], false);
                    RequireInstanceArray(stage.Arrays[1 - transforms], true);
                }
                else RequireInstances(stage, false);
            }

            private static void RequireInstances(OriginalSpiPipelineSourceLayout stage, bool probes)
            {
                Require(stage.Arrays.Count == 1, "Expected a single native instance array");
                RequireInstanceArray(stage.Arrays[0], probes);
            }

            private static void RequireInstanceArray(OriginalSpiPipelineArray array, bool probes)
            {
                Require(array != null && array.GroupName == (probes ? "UnityInstancing_PerDraw2" : "UnityInstancing_PerDraw0")
                    && array.StructureName == (probes ? "unity_Builtins2Array" : "unity_Builtins0Array")
                    && array.ElementStrideBytes == (probes ? 112 : 128)
                    && array.Fields.Count == (probes ? ShFields.Length : 2),
                    "Unrecognized native instance group");
                foreach (var field in array.Fields)
                {
                    int offset = field.ByteOffset;
                    Require(offset >= 0 && offset < array.ElementStrideBytes
                        && field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 0
                        && field.ComponentCount == 4 && field.MatrixRows == (probes ? 0 : 4)
                        && (probes ? offset % 16 == 0 && field.Semantic == ShFields[offset / 16] + "Array"
                            : offset % 64 == 0 && field.Semantic == (offset == 0 ? "unity_ObjectToWorldArray" : "unity_WorldToObjectArray")),
                        "Native instance field layout differs");
                }
            }

            private static Dictionary<long, string> ReadPassNames(AssetTypeValueField pass)
            {
                var names = new Dictionary<long, string>();
                var unique = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pair in Items(pass, "m_NameIndices"))
                {
                    long index = Number(pair, "second");
                    string name = Text(pair, "first");
                    RequireValid(index >= 0 && !names.ContainsKey(index) && unique.Add(name), "Ambiguous directional shader name indices");
                    names.Add(index, name);
                }
                return names;
            }

            private static string ResolveName(Dictionary<long, string> names, long index)
            {
                RequireValid(names.TryGetValue(index, out var name), "Missing lighting shader name index");
                return name;
            }

            private static string AuthoredKey(IEnumerable<string> global, IEnumerable<string> local)
                => string.Join(" ", global) + "\n" + string.Join(" ", local);

            private static Dictionary<string, AssetTypeValueField> IndexAuthoredStages(ShaderProgramLayout layout,
                AssetTypeValueField pass, string stage, Func<long, string> name, Func<string, bool> ownsArray,
                bool requireStereoCoverage = false)
            {
                var result = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
                HashSet<string> required = null;
                foreach (var record in layout.TargetRecords(pass, stage))
                {
                    var global = Keywords(record, "m_GlobalKeywordIndices");
                    if (!global.Contains(StereoOnly[0], StringComparer.Ordinal))
                    {
                        if (requireStereoCoverage)
                        {
                            required ??= new HashSet<string>(StringComparer.Ordinal);
                            required.Add(AuthoredKey(global.Concat(StereoOnly).OrderBy(k => k, StringComparer.Ordinal),
                                Keywords(record, "m_LocalKeywordIndices")));
                        }
                        continue;
                    }
                    // Only the native forward selector axes can take over an array
                    // binding. Shadowed and other legacy modes stay with their owner.
                    if (ownsArray != null && global.All(k => !IsSupportedEngineColorSelector(k) ||
                        k is "DIRECTIONAL" or "LIGHTPROBE_SH" or "INSTANCING_ON" or "STEREO_INSTANCING_ON"))
                        foreach (var texture in Items(record, "m_TextureParams"))
                            if (Number(texture, "m_Dim") == 5)
                            {
                                string binding = name(Number(texture, "m_NameIndex"));
                                Require(ownsArray(binding), "Authored directional array requires an owned producer: " + binding);
                            }
                    string key = AuthoredKey(global, Keywords(record, "m_LocalKeywordIndices"));
                    result[key] = result.ContainsKey(key) ? null : record;
                }
                if (required != null)
                    foreach (string key in required)
                        Require(result.ContainsKey(key), "Authored variant lacks a stereo counterpart");
                return result;

                string[] Keywords(AssetTypeValueField record, string field)
                {
                    var keys = Items(record, field).Select(i => name(Number(i))).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                    RequireValid(keys.All(k => k.Length != 0 && !k.Any(char.IsWhiteSpace)), "Invalid authored selector token");
                    return keys;
                }
            }

            private static (AssetTypeValueField Record, UnityProgram Program) ReadStage(
                Candidate candidate, ShaderProgramLayout layout, AssetTypeValueField pass, string[] selector,
                Func<long, string> Name, string stage, int model, AuthoredSelector authored = null)
            {
                const string invalid = "Lighting SPI selector is absent, ambiguous or unsupported";
                AssetTypeValueField record;
                if (authored == null)
                {
                    var matches = layout.TargetRecords(pass, stage).Where(r =>
                        Items(r, "m_LocalKeywordIndices").Count == 0 && Items(r, "m_GlobalKeywordIndices")
                            .Select(key => Name(Number(key))).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(selector)).ToArray();
                    Require(candidate.EquivalentTiers ? selector == StereoOnly && matches.Length == 3 : matches.Length == 1, invalid);
                    record = matches[0];
                }
                else
                {
                    var global = selector.Concat(authored.Global).OrderBy(key => key, StringComparer.Ordinal);
                    var records = stage == "progVertex" ? candidate.AuthoredVertices : candidate.AuthoredFragments;
                    Require(records.TryGetValue(AuthoredKey(global, authored.Local), out record) && record != null, invalid);
                }
                return (record, ReadProgram(candidate, layout, Name, record, model));
            }

            private static UnityProgram ReadProgram(Candidate candidate, ShaderProgramLayout layout, Func<long, string> Name,
                AssetTypeValueField record, int model)
            {
                if (model == 0)
                {
                    model = checked((int)Number(record, "m_GpuProgramType"));
                    Require(model == 15 || model == 16, "Mesh needs a D3D11 vertex program");
                }
                Require(Number(record, "m_GpuProgramType") == model && (candidate.EquivalentTiers || Number(record, "m_ShaderHardwareTier") == 3),
                    "Unexpected program model or hardware tier");
                long blob = Number(record, "m_BlobIndex");
                RequireValid(blob >= 0 && blob < layout.TargetPrograms.Count, "Lighting program index is out of range");
                int index = (int)blob;
                var program = UnityProgram.Parse(layout.TargetPrograms[index]);
                RequireValid(program.ProgramType == model && candidate.Schema.SupportsEnvelope(program.Version)
                    && program.LocalKeywords.SequenceEqual(Items(record, "m_LocalKeywordIndices").Select(key => Name(Number(key))))
                    && program.Keywords.SequenceEqual(Items(record, "m_GlobalKeywordIndices").Select(key => Name(Number(key)))),
                    "Lighting executable program and metadata disagree");
                program.RequireMetadataModel();
                if (model == 16 && candidate.Particle == ParticleRoute.Procedural && program.Keywords.Contains(ProceduralKeyword))
                    UnityBindings.ValidateParticleVertex(program, record, Name);
                else UnityBindings.Validate(program, record, Name);
                RequirePreserved(program.Encode().SequenceEqual(layout.TargetPrograms[index]), "Lighting source program does not round trip");
                return program;
            }

            // A scalar count precedes contiguous inverse matrices, rotation pairs, edge widths,
            // three UVW intervals and colors. The executable must independently prove each read.
            private static bool VolumeArrays(OriginalSpsSourceBuffer globals, out int first, out int capacity)
            {
                first = capacity = 0;
                var fields = globals.Layout.Members;
                bool Has(int offset, int width, int length) => fields.Any(member =>
                    member.Parameter.ByteOffset == offset && member.Parameter.NumericType == UnityShaderNumericType.Float32
                    && member.Parameter.ComponentCount == width && member.Parameter.MatrixRows == 0
                    && member.Parameter.ArrayCount == length);
                foreach (var member in fields)
                {
                    var matrix = member.Parameter;
                    int start = matrix.ByteOffset, n = matrix.ArrayCount;
                    if (matrix.NumericType != UnityShaderNumericType.Float32 || matrix.MatrixRows != 4
                        || matrix.ComponentCount != 4 || start < 2 * RowBytes || start % RowBytes != 0 || n <= 0
                        || !Has(start - 2 * RowBytes + 4, 1, 0) || !Has(start + 4 * n * RowBytes, 3, 2 * n)
                        || !Has(start + 6 * n * RowBytes, 3, n) || !Has(start + 7 * n * RowBytes, 3, 6 * n)
                        || !Has(start + 13 * n * RowBytes, 4, n)) continue;
                    if (capacity != 0) return false;
                    first = start / RowBytes;
                    capacity = n;
                }
                return capacity != 0;
            }

            // Only a matching MONO variant can establish the meaning of a fixed
            // camera read. The caller validates the corrected SPI pair before Store.
            private bool CheckForwardLink(Candidate candidate, ShaderProgramLayout layout, Func<long, string> name,
                UnityProgram vertex, OriginalSpiPipelineSourceLayout vs, AssetTypeValueField record, UnityProgram pixel,
                OriginalSpiPipelineSourceLayout ps)
            {
                var link = Link(vertex, vs.Plan, pixel, ps.Plan);
                if (link.RejectionKind != ProgramRejectionKind.Unsupported || !candidate.CameraCandidate || ps.Arrays.Count != 0)
                {
                    RequireLink(link);
                    return false;
                }

                var global = pixel.Keywords.Where(k => k != StereoOnly[0]).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                var local = pixel.LocalKeywords.OrderBy(k => k, StringComparer.Ordinal).ToArray();
                bool Match(AssetTypeValueField row, string field, string[] keys) => Items(row, field)
                    .Select(i => name(Number(i))).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(keys);
                var matches = layout.TargetRecords(candidate.Pass, "progFragment").Where(r =>
                    Number(r, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier") &&
                    Match(r, "m_GlobalKeywordIndices", global) && Match(r, "m_LocalKeywordIndices", local)).ToArray();
                Require(matches.Length == 1, "Missing or ambiguous original MONO camera selector");
                var mono = ReadProgram(candidate, layout, name, matches[0], (int)pixel.ProgramType);
                var fields = OriginalSpiCameraPositionProfile.Read(OriginalSpiSourceLayout.Read(matches[0], name, 0, false),
                    OriginalSpiSourceLayout.Read(record, name, 0, true));
                var proof = D3D11OriginalSpiCameraPositionSource.PrepareWithOriginalResources(mono.Dxbc, pixel.Dxbc, fields);
                RequireProgram(proof.RejectionKind, "Native forward camera correction: " + string.Join("; ", proof.Diagnostics));
                pixel.Dxbc = proof.Program;
                candidate.RepairedEye = true;
                return true;
            }

            private void CheckLink(UnityProgram vertex, OriginalSpiPipelineSourceLayout vs, UnityProgram pixel, OriginalSpiPipelineSourceLayout ps)
            {
                CheckLink(vertex, vs.Plan, pixel, ps.Plan);
            }

            private void CheckLink(UnityProgram vertex, OriginalSpiPipelineStagePlan vs, UnityProgram pixel, OriginalSpiPipelineStagePlan ps)
            {
                RequireLink(Link(vertex, vs, pixel, ps));
            }

            private ProgramValidationResult Link(UnityProgram vertex, OriginalSpiPipelineStagePlan vs, UnityProgram pixel, OriginalSpiPipelineStagePlan ps)
            {
                var code = new[] { vertex.Dxbc, pixel.Dxbc };
                var plans = new[] { vs, ps };
                var proof = sharedViewport
                    ? D3D11OriginalSpiPipelineSource.ValidateSharedViewportLink(code, plans)
                    : D3D11OriginalSpiPipelineSource.ValidateLink(code, plans, out _);
                if (sharedViewport && proof.RejectionKind == ProgramRejectionKind.Unsupported)
                    proof = D3D11OriginalSpiPipelineSource.ValidateLink(code, plans, out _);
                return proof;
            }

            private static void RequireLink(ProgramValidationResult proof)
                => RequireProgram(proof.RejectionKind, "Directional native SPI stage link: " + string.Join("; ", proof.Diagnostics));

            private static OriginalSpsSourceBuffer Buffer(OriginalSpiPipelineSourceLayout source, string name)
            {
                var banks = source.Buffers.Where(bank => bank.Layout.SourceBufferName == name).ToArray();
                Require(banks.Length == 1, "Directional shader lacks a unique " + name + " bank");
                return banks[0];
            }

            private static int Vector(OriginalSpsSourceBuffer bank, string name, int? offset = null)
            {
                var fields = bank.Layout.Members.Where(member => member.Parameter.Semantic == name).ToArray();
                Require(fields.Length == 1, "Directional shader lacks exact field " + name);
                var field = fields[0].Parameter;
                Require(field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                    && field.ArrayCount == 0 && field.MatrixRows == 0 && field.ByteOffset >= 0
                    && field.ByteOffset % RowBytes == 0 && field.ByteOffset <= bank.Layout.ByteSize - RowBytes
                    && (!offset.HasValue || field.ByteOffset == offset), "Directional field layout differs: " + name);
                return field.ByteOffset;
            }
        }
    }
}
