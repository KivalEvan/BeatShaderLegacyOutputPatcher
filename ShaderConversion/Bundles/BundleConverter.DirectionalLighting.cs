using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>One camera-scoped global bank used by the prepared unshadowed directional passes.</summary>
    /// <remarks>Bind the light direction toward the light, with w=0, in row 0. Supply the genuine
    /// nonproxy SHAr, SHAg, SHAb, SHBr, SHBg, SHBb and SHC for the admitted draws in rows 39–45.
    /// Bind the same light's current VisibleLight.finalColor in row 46. With DirectionalVertexLighting, rows 7–10
    /// must stay zero. For BillboardVertexLightingShaders or SharedFragmentLightShaders, rows 24–27 supply the original four lights'
    /// world X, Y and Z positions and attenuation respectively, one light per vector lane. Rows 28–31 are
    /// their RGBA colors, in the same order. Use zero color for inactive slots. The caller must preserve
    /// the original per-draw lighting selection and attenuation. This camera bank is shared by its draws.
    /// With PerObjectLightShaders, supply UnityPerDraw light data and indices. Write up to
    /// 15 positions (xyz, attenuation) at rows 48–62 and colors at rows 64–78 in the exact index
    /// space used by Unity. Use (0,0,0,1) and black for unused entries and the sentinel at 63/79.
    /// Only the first four indices per draw are read. Fill nonlocal entries with the neutral pair.
    /// An exact result requires the intended local lights to fit in those slots. No additional
    /// pixel lights, cookies, shadowing or layer filtering may be required for those contributions.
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
        /// <summary>Number of particle shaders that read the four packed vertex lights.</summary>
        public int BillboardVertexLightingShaders { get; internal set; }
        /// <summary>Mesh shaders using those same four lights in the base fragment instead of separate additive draws.</summary>
        public int SharedFragmentLightShaders { get; internal set; }
        /// <summary>Mesh shaders reading up to four distinct lights per draw from the indexed bank.</summary>
        public int PerObjectFragmentLightShaders { get; internal set; }
        /// <summary>Billboard shaders selecting lights by draw in the vertex stage.</summary>
        public int PerObjectBillboardLightShaders { get; internal set; }
        /// <summary>Number of shaders that require the indexed bank and UnityPerDraw light indices.</summary>
        public int PerObjectLightShaders => PerObjectFragmentLightShaders + PerObjectBillboardLightShaders;
        /// <summary>Mesh shaders drawn with an authored unshadowed sibling, including qualified alpha blends.</summary>
        public int UnshadowedMeshShaders { get; internal set; }

        internal StereoDirectionalLightingRequirement(string bindingName, int byteSize, int shaderCount)
        {
            BindingName = bindingName;
            ByteSize = byteSize;
            ShaderCount = shaderCount;
        }
    }

    public static partial class BundleConverter
    {
        private static DirectionalLightingPlan PrepareForwardPlan(AssetsManager manager, AssetsFileInstance assets,
            StereoRenderingInputs inputs, StereoProgramRepairs repairs, bool sharedViewport, bool repairStaticEyes,
            CancellationToken token)
        {
            bool lit = (inputs & StereoRenderingInputs.DirectionalLighting) != 0;
            bool unlit = (repairs & StereoProgramRepairs.UnlitForwardBase) != 0;
            if (!lit && !unlit) return null;
            var plan = new DirectionalLightingPlan(lit, unlit, sharedViewport, repairStaticEyes, repairs,
                (inputs & StereoRenderingInputs.NativeBloomFog) != 0,
                (inputs & StereoRenderingInputs.NativeTransparentDepth) != 0,
                (inputs & StereoRenderingInputs.OpaqueDepthPrepass) != 0);
            plan.ReadLightKinds(manager, assets, token, inputs);
            return plan;
        }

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
            private const string LegacyMode = "ForwardBase", AlwaysMode = "Always";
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

            private enum ForwardRoute
            {
                Standard, OrderedOpaque, OrderedGeometry, OrderedParticle, ProceduralParticle,
                MonoTextureParticle, MonoUnlit, PackedMonoUnlit, DirectionalBillboard, MonoMesh, LitBillboard, LitSurface,
                UnshadowedMesh, PackedPoint, PackedVertexDirectional, TessellatedUnlit, OpaqueDepth,
                OrderedColorAlpha, StaticGeometry, UnlitGeometry, PackedGeometryPair, OrderedColorMesh, ImportedDirectionalBase
            }

            private sealed class Candidate
            {
                internal AssetTypeValueField Shader, Pass, Mode;
                internal AssetTypeValueField ImportedShader;
                internal List<FeedbackReader> Feedback;
                internal ShaderSerializationSchema Schema;
                internal ForwardRoute Route;
                internal bool UntaggedLighting => Route == ForwardRoute.Standard && Mode == null && !Unlit;
                internal bool MonoMeshOwner, MonoMeshReceivesShadows, SingleMonoBase, MonoMeshUsesProbes;
                internal bool MonoMeshCanUseUnshadowedFallback, AuthoredUnshadowedFallback;
                internal bool MonoParticleCompatible, MonoParticleOwner;
                internal int LateOpaqueQueue;
                internal HashSet<string> MeshSavedProperties;
                internal HashSet<long> PackedMaterialsWithoutMesh;
                internal int PackedSkyboxMaterials;
                internal LitParticleRole LitParticle;
                internal bool HasMaterial, HasOpaque, UsesOpaqueQueue, Renderer, RequiresRenderer, Unlit, Instanced, DirectionOnly, NativeBloom;
                internal bool OrderedColorMesh, MeshColorOwner;
                internal bool StereoVertexLight;
                internal long SoleMeshRenderer;
                internal bool HasMeshColorDraw => OrderedColorMesh && MeshColorOwner && !Renderer;
                internal bool OrderedMeshPair => Route is ForwardRoute.OrderedOpaque or ForwardRoute.OrderedGeometry or ForwardRoute.PackedGeometryPair;
                internal bool OrderedPasses => OrderedMeshPair || Route is ForwardRoute.OrderedParticle or ForwardRoute.MonoTextureParticle;
                internal AssetTypeValueField Additional;
                internal SpriteBlendPlan SpriteBlend;
                internal bool NeedsPointTopology;
                internal bool NativeSprite, EquivalentTiers, SavedEnvironment, SavedVertexColors, SoftParticlesOff;
                internal bool MeshLightOwner, IncompatibleLightOwner, UsesFragmentLights, NativeMainShadow, UsesOffscreenLights;
                internal bool ConflictingPerObjectInput;
                internal uint MeshLayers, LayeredReceiverLayers;
                internal bool LayeredDirectionalAbi, LayeredReceiverBlocked;
                internal bool UnknownMeshLayer;
                internal int PerDrawIndex = -1;
                internal HashSet<long> UnboundShadowMaterials;
                internal ShadowOwner ScreenShadowOwner;
                internal HashSet<string> ColorSelectors;
                internal bool HasUnkeyedMaterial, HasAuthoredInstancing, HasAdditionalPass;
                internal AuthoredSelector[] AuthoredSelectors;
                internal HashSet<string> AuthoredNames;
                internal HashSet<string> MeshShaderNames;
                internal Dictionary<string, AssetTypeValueField> AuthoredVertices, AuthoredFragments;
                internal string CaptureBinding;
                internal bool PackedCapture => CaptureBinding != null && Schema.IsPlayer;
                internal bool PackedStereo;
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
            private static readonly string[] MonoDirectional = { "DIRECTIONAL" };
            private static readonly string[] MonoDirectionalProbes = { "DIRECTIONAL", "LIGHTPROBE_SH" };
            private static readonly string[] WithoutProbes = { "DIRECTIONAL", "STEREO_INSTANCING_ON" };
            private static readonly string[] Instanced = { "DIRECTIONAL", "INSTANCING_ON", "STEREO_INSTANCING_ON" };
            private static readonly string[] InstancedProbes = { "DIRECTIONAL", "INSTANCING_ON", "LIGHTPROBE_SH", "STEREO_INSTANCING_ON" };
            private readonly bool allowLighting, allowUnlit, sharedViewport, rangeRelative, nativeVariants, allowNativeBloom, preserveUnlitGlobals, disableVolumes, allowNativeDepth, allowEnvironment, repairForwardEyes, vertexLighting, inactiveSoftParticles;
            private readonly bool allowSpriteBlend, nativeParticlePasses, singleDirectionalBillboard, billboardVertexLighting;
            private bool sharedFragmentLights, perObjectFragmentLights;
            private readonly bool indexedBillboardLights;
            private bool IndexedBillboards => indexedBillboardLights && perObjectFragmentLights;
            private bool FragmentLights => sharedFragmentLights || perObjectFragmentLights;
            private readonly bool mainLightShadows;
            internal int NativeMainLightShadowPasses { get; private set; }
            private readonly bool monoDirectionalMeshes, monoMeshUserGlobals, zeroFadeShadowFallback, unshadowedMeshFallback;
            private int unshadowedMeshShaders;
            private readonly bool tessellatedUnlitFallback;
            internal bool MissingDefaultScripts { get; }
            internal bool NativeVariants => nativeVariants;
            internal bool CanProjectUnlit => nativeVariants && allowUnlit;
            internal bool NeedsRendererOwner(long shader) => nativeVariants && candidates.ContainsKey(shader);
            internal int UnlitPasses { get; private set; }
            internal int RepairedEyeShaders { get; private set; }
            internal int NativeBloomPasses { get; private set; }
            internal int NativeGlobalPasses { get; private set; }
            internal bool RequiresNativeDepth { get; private set; }

            internal DirectionalLightingPlan(bool lit, bool unlit, bool sharedViewport, bool repairStaticEyes, StereoProgramRepairs repairs, bool bloom, bool depth, bool opaqueDepth)
            {
                allowLighting = lit;
                allowUnlit = unlit;
                this.sharedViewport = sharedViewport;
                rangeRelative = (repairs & StereoProgramRepairs.RangeRelativeFalloff) != 0;
                nativeVariants = (repairs & StereoProgramRepairs.NativeForwardVariants) != 0;
                sharedFragmentLights = lit && nativeVariants && (repairs & StereoProgramRepairs.SharedFragmentLights) != 0;
                perObjectFragmentLights = lit && nativeVariants && (repairs & StereoProgramRepairs.PerObjectFragmentLights) != 0;
                mainLightShadows = lit && nativeVariants && sharedViewport && (repairs & StereoProgramRepairs.NativeMainLightShadows) != 0;
                nativeParticlePasses = nativeVariants && unlit && (repairs & StereoProgramRepairs.NativeParticlePasses) != 0;
                singleDirectionalBillboard = lit && nativeParticlePasses && sharedViewport &&
                    (repairs & StereoProgramRepairs.SingleDirectionalVertexBillboard) != 0;
                monoDirectionalMeshes = lit && nativeVariants && sharedViewport &&
                    (repairs & StereoProgramRepairs.NativeMonoDirectionalMeshes) != 0;
                monoMeshUserGlobals = monoDirectionalMeshes && (repairs & StereoProgramRepairs.PreserveNativeMeshGlobals) != 0;
                zeroFadeShadowFallback = monoMeshUserGlobals &&
                    (repairs & StereoProgramRepairs.ZeroFadeShadowFallback) != 0;
                unshadowedMeshFallback = lit && nativeVariants && sharedViewport &&
                    (repairs & StereoProgramRepairs.UnshadowedMeshForwardFallback) != 0;
                repairForwardEyes = nativeVariants && repairStaticEyes;
                allowSpriteBlend = nativeVariants && sharedViewport && (repairs & StereoProgramRepairs.SpriteDestinationBlend) != 0;
                vertexLighting = nativeVariants && lit && (repairs & StereoProgramRepairs.DirectionalVertexLighting) != 0;
                inactiveSoftParticles = nativeVariants && (repairs & StereoProgramRepairs.InactiveSoftParticles) != 0;
                billboardVertexLighting = nativeParticlePasses && vertexLighting &&
                    (repairs & StereoProgramRepairs.BillboardVertexLighting) != 0;
                indexedBillboardLights = !billboardVertexLighting && nativeParticlePasses && vertexLighting && sharedViewport &&
                    (repairs & StereoProgramRepairs.PerObjectBillboardLights) != 0;
                MissingDefaultScripts = nativeVariants && (repairs & StereoProgramRepairs.MissingDefaultScriptAssembly) != 0;
                tessellatedUnlitFallback = nativeVariants && unlit && sharedViewport &&
                    (repairs & StereoProgramRepairs.NativeTessellatedUnlit) != 0;
                allowNativeBloom = nativeVariants && bloom;
                allowNativeDepth = nativeVariants && sharedViewport && depth;
                allowOpaqueDepth = nativeVariants && sharedViewport && unlit && opaqueDepth;
                allowEnvironment = nativeVariants && lit && (repairs & StereoProgramRepairs.UrpEnvironmentColor) != 0;
                disableVolumes = nativeVariants && (repairs & StereoProgramRepairs.DisableUnprovidedLightVolumes) != 0;
                preserveUnlitGlobals = nativeVariants && (repairs & StereoProgramRepairs.PreserveUnlitGlobals) != 0;
            }

            internal void RecordRenderer(long id, AssetClassID type, uint meshLayer = 0, long materialId = 0)
            {
                if (!candidates.TryGetValue(id, out var candidate)) return;
                if (candidate.Feedback != null && materialId != 0)
                    RecordFeedbackOwner(candidate, materialId, meshLayer);
                if ((FragmentLights || reflectionLayers != 0) && candidate.Route == ForwardRoute.Standard)
                {
                    if (type is AssetClassID.MeshRenderer or AssetClassID.SkinnedMeshRenderer)
                    {
                        candidate.MeshLightOwner = true;
                        candidate.MeshLayers |= meshLayer;
                        candidate.UnknownMeshLayer |= meshLayer == 0;
                    }
                    else candidate.IncompatibleLightOwner = true;
                }
                if (candidate.Route is ForwardRoute.TessellatedUnlit or ForwardRoute.OpaqueDepth or ForwardRoute.StaticGeometry or ForwardRoute.UnlitGeometry)
                {
                    if (type == AssetClassID.MeshRenderer) candidate.Renderer = true;
                    else Exclude(id);
                }
                else if (candidate.OrderedColorMesh && type is AssetClassID.MeshRenderer or AssetClassID.SkinnedMeshRenderer)
                    candidate.MeshColorOwner = true;
                else if (candidate.Route == ForwardRoute.OrderedColorMesh)
                    Exclude(id);
                else if (candidate.OrderedColorMesh && type != AssetClassID.ParticleSystemRenderer)
                    candidate.OrderedColorMesh = false;
                else if (candidate.OrderedMeshPair)
                {
                    if (type is AssetClassID.MeshRenderer or AssetClassID.SkinnedMeshRenderer) candidate.Renderer = true;
                    else Exclude(id);
                }
                else if (candidate.Route == ForwardRoute.Standard || type == AssetClassID.ParticleSystemRenderer)
                    candidate.Renderer = true;
            }

            internal bool NeedsUnbakedMesh(long shader) =>
                candidates.TryGetValue(shader, out var candidate) &&
                (candidate.Route is ForwardRoute.PackedPoint or ForwardRoute.PackedVertexDirectional or ForwardRoute.UnshadowedMesh or ForwardRoute.OrderedColorAlpha or ForwardRoute.ImportedDirectionalBase ||
                    candidate.Route == ForwardRoute.LitSurface || candidate.UntaggedLighting);

            private static bool IsD3D11Pass(AssetTypeValueField pass, ShaderSerializationSchema schema)
            {
                if (!schema.HasPassCompilerPlatforms) return true;
                var platforms = Field(Field(pass, "m_Platforms"), "Array");
                return platforms.Value?.ValueType == AssetValueType.ByteArray &&
                    platforms.AsByteArray.Length == 1 && platforms.AsByteArray[0] == 4;
            }

            private static bool IsUnbakedMesh(AssetTypeValueField mesh) =>
                !mesh["m_LightProbeUsage"].IsDummy && Number(mesh, "m_LightProbeUsage") is 0 or 1 &&
                !mesh["m_LightProbeVolumeOverride"].IsDummy && NullPointer(mesh, "m_LightProbeVolumeOverride") &&
                HasNoLightmap(mesh);

            private static bool HasNoLightmap(AssetTypeValueField mesh) =>
                !mesh["m_LightmapIndex"].IsDummy && Number(mesh, "m_LightmapIndex") == ushort.MaxValue &&
                !mesh["m_LightmapIndexDynamic"].IsDummy && Number(mesh, "m_LightmapIndexDynamic") == ushort.MaxValue;

            internal void RecordAnimatedMesh(long shader, AssetsManager manager, AssetsFileInstance assets,
                ref bool? eligibleMeshes, CancellationToken token)
            {
                var candidate = candidates[shader];
                if (candidate.Route == ForwardRoute.UnshadowedMesh && candidate.Schema.IsPlayer &&
                    (eligibleMeshes ??= AllMeshesUnbaked(manager, assets, token)))
                    candidate.Renderer = true;
                else Exclude(shader);
            }

            private static bool PlainProbeMesh(AssetTypeValueField mesh) =>
                Number(mesh, "m_LightProbeUsage") == 1 &&
                !mesh["m_StaticBatchInfo"].IsDummy && !mesh["m_StaticBatchInfo"]["subMeshCount"].IsDummy &&
                Number(Field(mesh, "m_StaticBatchInfo"), "subMeshCount") == 0 &&
                !mesh["m_ProbeAnchor"].IsDummy && NullPointer(mesh, "m_ProbeAnchor");

            private static bool AllMeshesUnbaked(AssetsManager manager, AssetsFileInstance assets, CancellationToken token)
            {
                var meshes = assets.file.GetAssetsOfType(AssetClassID.MeshRenderer);
                foreach (var info in meshes)
                {
                    token.ThrowIfCancellationRequested();
                    var mesh = manager.GetBaseField(assets, info);
                    if (!IsUnbakedMesh(mesh) || !PlainProbeMesh(mesh)) return false;
                }
                return meshes.Count != 0;
            }

            internal void RecordUnbakedMeshOwner(long shader, AssetClassID type, AssetTypeValueField mesh, string slot, long rendererId)
            {
                var candidate = candidates[shader];
                if (candidate.UntaggedLighting && vertexLighting)
                    candidate.SoleMeshRenderer = !candidate.Renderer && type == AssetClassID.MeshRenderer ? rendererId : 0;
                if (candidate.Route == ForwardRoute.LitSurface || type == AssetClassID.ParticleSystemRenderer)
                {
                    if (nativeParticlePasses && IsUnbakedMesh(mesh) && OwnsOrdinarySurface(candidate, type, mesh, slot))
                        candidate.Renderer = true;
                    else Exclude(shader);
                    return;
                }
                // The selected rows have no lightmap or proxy-volume inputs.
                if ((type == AssetClassID.MeshRenderer || type == AssetClassID.SkinnedMeshRenderer &&
                        candidate.Route == ForwardRoute.UnshadowedMesh) &&
                    IsUnbakedMesh(mesh) &&
                    (!(candidate.Route == ForwardRoute.ImportedDirectionalBase ||
                       candidate.Route == ForwardRoute.UnshadowedMesh && candidate.Schema.IsPlayer) ||
                     PlainProbeMesh(mesh)))
                    candidate.Renderer = true;
                else Exclude(shader);
            }

            internal void RecordSprite(long id, long material)
            {
                var candidate = candidates[id];
                candidate.IncompatibleLightOwner = true;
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
                    candidate.Route != ForwardRoute.Standard) return false;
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
                candidate.Route != ForwardRoute.PackedMonoUnlit && candidate.Schema.IsPlayer && candidate.Unlit && candidate.Next == null &&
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
                    shader.Route != ForwardRoute.Standard || !LegacyMode.Equals(shader.Mode?.AsString, StringComparison.OrdinalIgnoreCase) ||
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

            private int changed, billboardVertexShaders, sharedFragmentLightShaders, perObjectFragmentLightShaders, indexedBillboardShaders;
            private static bool HasOwner(Candidate c)
            {
                if (c.PackedSkyboxMaterials != 0)
                    return !c.Renderer && c.PackedSkyboxMaterials == c.PackedMaterialsWithoutMesh.Count;
                return c.HasMaterial && (c.SpriteBlend?.Required == true
                    ? !c.Renderer && !c.RequiresRenderer && c.SpriteBlend.AllOwned
                    : c.Renderer || c.HasMeshColorDraw || !c.RequiresRenderer && c.Next == null && !c.Unlit && !c.Instanced);
            }

            internal SpriteBlendPlan RequiredSpriteBlend(long id)
                => candidates[id].SpriteBlend is { Required: true } plan ? plan : null;

            internal bool CanCompose(long id)
                => nativeVariants && candidates.TryGetValue(id, out var candidate) &&
                    (candidate.Route is ForwardRoute.Standard or ForwardRoute.ProceduralParticle || candidate.HasMeshColorDraw) && HasOwner(candidate);

            internal bool HasForwardEyePair(long id)
                => nativeVariants && candidates.TryGetValue(id, out var candidate) &&
                    candidate is { Unlit: false, Next: null, HasAdditionalPass: true, CaptureBinding: null };

            internal bool CanComposeForwardEyePair(long id)
                => HasForwardEyePair(id) && candidates[id] is { HasMaterial: true, Renderer: true, Instanced: false };

            internal bool CanComposeCapture(long id, bool readsCapture)
            {
                if (!candidates.TryGetValue(id, out var candidate)) return false;
                if (candidate.PackedCapture && (!readsCapture || candidate.PackedMaterialsWithoutMesh?.Count != 0)) return false;
                if (candidate.PackedStereo && readsCapture) return false;
                if (candidate.Route is ForwardRoute.LitBillboard or ForwardRoute.LitSurface || candidate.SingleMonoBase)
                    return !readsCapture && HasOwner(candidate);
                if (!CanCompose(id)) return false;
                if (candidate.HasMeshColorDraw) return true;
                // A particle family may include an unused named screen copy.
                // Share the capture planner's actual read proof before removing it.
                if (candidate.Route == ForwardRoute.ProceduralParticle && readsCapture) return false;
                return candidate.AuthoredSelectors != null ||
                    candidate is { Unlit: true, Next: null, NativeBloom: false, Instanced: false };
            }

            // SPI correction preserves the original pass and owner structure. Keep its
            // result intact on failure and publish just one final compressed table.
            internal AssetTypeValueField ComposeStereo(long id, AssetTypeValueField repaired, List<byte[]> pending, string version,
                Action<AssetTypeValueField> verify = null, bool requireForward = false, bool unreadCapture = false)
                => ComposeStereo(id, repaired, pending, version, out _, verify, requireForward, unreadCapture);

            private AssetTypeValueField ComposeStereo(long id, AssetTypeValueField repaired, List<byte[]> pending, string version,
                out Candidate candidate, Action<AssetTypeValueField> verify, bool requireForward, bool unreadCapture)
            {
                candidate = candidates[id];
                if (requireForward) candidate = candidate.CopySinglePass();
                else candidates.Remove(id);
                if (candidate.Route is ForwardRoute.LitBillboard or ForwardRoute.LitSurface)
                {
                    Require(unreadCapture, "Billboard lighting requires an unused scene capture");
                    candidate.CaptureBinding = null;
                }
                var shader = repaired.Clone();
                var before = Passes(candidate.Shader);
                var after = Passes(shader);
                RequirePreserved(before.Count == after.Count, "Stereo repair changed pass ownership");
                for (var item = candidate; item != null; item = item.Next)
                {
                    item.Pass = after[before.IndexOf(item.Pass)];
                    if (item.Mode != null)
                        item.Mode = Field(Items(Field(Field(item.Pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode), "second");
                    item.Shader = shader;
                }
                if (candidate.Additional != null) candidate.Additional = after[before.IndexOf(candidate.Additional)];
                if (TryPrepare(candidate, version, pending, verify))
                {
                    if (requireForward) candidates.Remove(id);
                    return candidate.Shader;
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
                if (schema.IsPlayer ? !nativeVariants || !(allowUnlit || unshadowedMeshFallback || allowLighting && rangeRelative && point || vertexLighting && sharedViewport) : !schema.HasLocalKeywordArrays) return;
                var platforms = Items(shader, "platforms");
                if (platforms.Count != 1 || Number(platforms[0]) != 4) return;
                var form = Field(shader, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                if (unshadowedMeshFallback && capturedPass == null &&
                    TryRecordUnshadowedMesh(id, shader, schema, subs)) return;
                if (subs.Count != 1) return;
                var passes = Items(subs[0], "m_Passes");
                // The player scene-color inspection already owns the anonymous copy.
                // A single ordinary mesh draw can reuse its checked bindings without
                // changing the shader table, pass order or material queues.
                bool packedCapture = schema.IsPlayer && capturedPass != null;
                if (packedCapture && (!allowUnlit || !sharedViewport || passes.Count != 2 || passes[0] != capturedPass ||
                    Text(capturedPass, "m_TextureName").Length != 0 || captureBinding == null || !TryLegacyQueue(subs[0], out _) ||
                    !IsD3D11Pass(passes[1], schema) || Field(passes[1], "m_HasInstancingVariant").AsBool ||
                    Text(passes[1], "m_UseName").Length != 0 || Text(passes[1], "m_TextureName").Length != 0 ||
                    Field(Field(passes[1], "m_State"), "lighting").AsBool)) return;
                if (schema.IsPlayer && allowLighting && rangeRelative && point && packedRealtimePoints && TryRecordPackedLit(id, shader, schema, subs[0], passes))
                    return;
                if (schema.IsPlayer && vertexLighting && sharedViewport && TryRecordPackedVertexDirectional(id, shader, schema, form, passes)) return;
                if (schema.IsPlayer && !allowUnlit) return;
                if (schema.IsPlayer && repairForwardEyes && sharedViewport && preserveUnlitGlobals && passes.Count == 1 &&
                    IsD3D11Pass(passes[0], schema) &&
                    TryLegacyQueue(subs[0], out _) &&
                    Number(passes[0], "m_Type") == 0 && Number(passes[0], "m_ProgramMask") == 6 &&
                    !ShaderSerializationSchema.ProceduralInstancing(passes[0]) &&
                    !Field(Field(passes[0], "m_State"), "lighting").AsBool &&
                    Text(passes[0], "m_UseName") == "" && Text(passes[0], "m_TextureName") == "" &&
                    (passes[0]["m_Tags"].IsDummy || !Items(Field(passes[0], "m_Tags"), "tags").Any(IsLightMode)) &&
                    !Items(Field(Field(passes[0], "m_State"), "m_Tags"), "tags").Any(IsLightMode))
                {
                    candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = passes[0],
                        Route = ForwardRoute.PackedMonoUnlit, Unlit = true, RequiresRenderer = true });
                    return;
                }
                if (nativeVariants && allowUnlit && repairForwardEyes && sharedViewport && !schema.IsPlayer &&
                    schema.EntrySize != 8 && capturedPass == null && TryRecordMeshGeometry(id, shader, schema, subs[0], passes)) return;
                if (allowOpaqueDepth && !schema.IsPlayer && capturedPass == null &&
                    TryRecordOpaqueDepth(id, shader, schema, subs[0], passes)) return;
                if (tessellatedUnlitFallback && !schema.IsPlayer && capturedPass == null &&
                    TryRecordTessellatedUnlit(id, shader, schema, subs[0], passes)) return;
                if (nativeParticlePasses && !schema.IsPlayer && capturedPass == null)
                {
                    if (TryRecordParticlePasses(id, shader, schema, passes))
                    {
                        if (sharedViewport) TryRecordMeshColorPair(id, shader, schema, subs[0], passes, null, null);
                        return;
                    }
                    if (singleDirectionalBillboard && TryRecordSingleDirectionalBillboard(id, shader, schema, passes)) return;
                }
                if (sharedViewport && allowUnlit && (repairForwardEyes || nativeParticlePasses) && !schema.IsPlayer && capturedPass == null &&
                    TryRecordMonoUnlit(id, shader, schema, subs[0], passes)) return;
                if (nativeVariants && allowUnlit && capturedPass == null &&
                    TryRecordMeshPair(id, shader, schema, subs[0], passes)) return;
                if (nativeVariants && sharedViewport && allowUnlit && !schema.IsPlayer && capturedPass == null &&
                    TryRecordColorAlphaPair(id, shader, schema, subs[0], passes)) return;
                if (nativeVariants && sharedViewport && allowUnlit && !schema.IsPlayer &&
                    TryRecordMeshColorPair(id, shader, schema, subs[0], passes, capturedPass, captureBinding)) return;
                if (monoDirectionalMeshes && !schema.IsPlayer &&
                    TryRecordMonoMesh(id, shader, schema, passes, capturedPass)) return;
                // Keep established vertex-light routes first. The fallback may use a
                // non-procedural selector only after every material and owner qualifies.
                bool surface = nativeParticlePasses && unshadowedMeshFallback && capturedPass != null &&
                    !billboardVertexLighting && !IndexedBillboards;
                bool litBillboard = (billboardVertexLighting || IndexedBillboards || surface) && !schema.IsPlayer &&
                    HasBillboardPassFamily(passes, capturedPass, requireProcedural: !billboardVertexLighting);
                Candidate candidate = null, last = null;
                AssetTypeValueField additional = null;
                int count = 0, addCount = 0;
                bool hasShadow = false, hasDeferred = false, explicitUnlit = false;
                foreach (var pass in passes)
                {
                    if (pass == capturedPass && nativeVariants) continue;
                    if (Number(pass, "m_Type") != 0) return;
                    // A duplicated or separately stored pass tag has different ownership.
                    if (!pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode)) return;
                    var matches = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(IsLightMode).ToArray();
                    // An untagged pass already draws as SRPDefaultUnlit. A direct read of
                    // the legacy light bank still needs the same binding as ForwardBase.
                    bool implicitColor = matches.Length == 0 && count == 0 && passes.Count <= 2 && capturedPass == null &&
                        nativeVariants && allowLighting && !schema.IsPlayer && !litBillboard;
                    if (!implicitColor && matches.Length != 1) return;
                    string mode = implicitColor ? LegacyMode : Text(matches[0], "second");
                    bool always = mode.Equals(AlwaysMode, StringComparison.OrdinalIgnoreCase);
                    if (!always && !mode.Equals(LegacyMode, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(mode, "ForwardAdd", StringComparison.OrdinalIgnoreCase))
                        {
                            ++addCount;
                            additional = pass;
                        }
                        else if (!hasShadow && string.Equals(mode, "ShadowCaster", StringComparison.OrdinalIgnoreCase)) hasShadow = true;
                        else if (string.Equals(mode, "Deferred", StringComparison.OrdinalIgnoreCase))
                        {
                            // An inactive deferred sibling has a different renderer tag.
                            // Keep its index, bindings and programs. Qualify only the forward pair.
                            if (!litBillboard && (!nativeVariants || schema.IsPlayer || capturedPass != null ||
                                hasDeferred || Number(pass, "m_ProgramMask") != 6 ||
                                GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage)) ||
                                ShaderSerializationSchema.ProceduralInstancing(pass))) return;
                            hasDeferred = true;
                        }
                        else return;
                        continue;
                    }
                    // An explicit Always is a legacy color pass. URP only defaults an absent
                    // LightMode to SRPDefaultUnlit. Keep a separate shadow caster untouched.
                    if (explicitUnlit || always && (packedCapture || !nativeVariants || !allowUnlit || count != 0)) return;
                    explicitUnlit = always;
                    if (count >= ForwardModes.Length || count > 0 && !nativeVariants) return;
                    if (Number(pass, "m_ProgramMask") != 6
                        || GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage))) return;
                    var names = Items(pass, "m_NameIndices");
                    bool packedStereo = !schema.IsPlayer && !HasName(names, StereoOnly[0]);
                    bool procedural = ShaderSerializationSchema.ProceduralInstancing(pass);
                    if (packedStereo && (!nativeVariants || !repairForwardEyes || !sharedViewport ||
                        capturedPass != null && (captureBinding == null || HasName(names, captureBinding)) ||
                        schema.EntrySize == 8 || !HasName(names, "UNITY_SINGLE_PASS_STEREO") ||
                        !HasName(names, "UnityStereoEyeIndex") ||
                        procedural && (!implicitColor || passes.Count != 1))) return;
                    if (procedural && (!nativeParticlePasses || schema.IsPlayer || count != 0 ||
                        capturedPass != null && Text(capturedPass, "m_TextureName").Length == 0)) return;
                    if (nativeVariants && (procedural != HasName(names, ProceduralKeyword) ||
                        procedural != HasName(names, ParticleInstances))) return;
                    bool color = HasName(names, LightColor);
                    bool lighting = HasName(names, Lighting) && (nativeVariants
                        ? color || HasName(names, Direction)
                        : color && Selector.All(name => HasName(names, name)));
                    if (packedStereo && HasName(names, "INSTANCING_ON") && (!implicitColor || lighting)) return;
                    if (implicitColor && (lighting ? !color || !HasName(names, Direction) || procedural : !packedStereo)) return;
                    if (always && (lighting || procedural)) return;
                    if (schema.IsPlayer && (lighting || count != 0) || (lighting ? !allowLighting : !allowUnlit)) return;
                    if (litBillboard && (!procedural || !lighting || !color ||
                        !HasName(names, Direction) || !HasName(names, AlphaTest) && !HasName(names, AlphaBlend))) return;
                    if (procedural && !litBillboard && (lighting || HasName(names, "DIRECTIONAL") || HasName(names, Lighting))) return;
                    var item = new Candidate { Shader = shader, Pass = pass, Mode = implicitColor ? null : Field(matches[0], "second"), Schema = schema,
                        Route = litBillboard ? (surface ? ForwardRoute.LitSurface : ForwardRoute.LitBillboard) : procedural ? ForwardRoute.ProceduralParticle : ForwardRoute.Standard,
                        TargetMode = ForwardModes[count++], PackedStereo = packedStereo, Unlit = !lighting, DirectionOnly = lighting && !color,
                        NativeBloom = !schema.IsPlayer && !lighting && allowNativeBloom && HasName(names, CurrentUrpForwardAdapterProof.BloomEyeName)
                            && HasName(names, CurrentUrpForwardAdapterProof.BloomTextureName) };
                    item.NativeFog = allowNativeBloom && item.Unlit && !item.NativeBloom && !schema.IsPlayer &&
                        CurrentUrpForwardAdapterProof.BloomFogValueNames.Any(n => HasName(names, n));
                    if (last == null) candidate = item;
                    else last.Next = item;
                    last = item;
                }
                if (candidate == null || addCount > count || explicitUnlit && addCount != 0) return;
                // The only sibling of an implicit packed color pass may be an
                // independent ShadowCaster. It keeps its original slot and variants.
                if (candidate.Mode == null && passes.Count > 1 &&
                    (!hasShadow || !candidate.PackedStereo || !candidate.Unlit)) return;
                if (count > 1)
                    for (var item = candidate; item != null; item = item.Next)
                        if (item.PackedStereo) return;
                if (hasDeferred && !litBillboard && (count != 1 || candidate.Unlit ||
                    candidate.Route != ForwardRoute.Standard)) return;
                if (candidate.Route == ForwardRoute.ProceduralParticle &&
                    (count != 1 || addCount != 0 || candidate.NativeBloom || candidate.NativeFog)) return;
                // A separate additive draw is only owned when there is one base.
                if (count == 1 && !candidate.Unlit && !candidate.DirectionOnly && (point || spot)) candidate.Additional = additional;
                candidate.HasAdditionalPass = addCount != 0;
                candidate.CaptureBinding = captureBinding;
                candidate.RequiresRenderer = packedCapture || candidate.PackedStereo || candidate.UntaggedLighting || litBillboard || hasDeferred;
                if (count == 1 && !candidate.Unlit && !candidate.DirectionOnly && !schema.IsPlayer &&
                    candidate.Route == ForwardRoute.Standard && capturedPass == null && HasName(Items(candidate.Pass, "m_NameIndices"), "SHADOWS_SCREEN"))
                {
                    if (mainLightShadows) candidate.UnboundShadowMaterials = new HashSet<long>();
                    if (nativeVariants && candidate.AuthoredSelectors == null && !candidate.Instanced &&
                        candidate.LitParticle == LitParticleRole.None && HasName(Items(candidate.Pass, "m_NameIndices"), "_ShadowMapTexture"))
                        candidate.ScreenShadowOwner = ShadowOwner.Pending;
                }
                // An unnamed GrabPass snapshots the destination per draw. A camera-wide
                // copy cannot see earlier sprites in this same transparent list.
                candidate.NativeSprite = nativeVariants && candidate.Route == ForwardRoute.Standard && !schema.IsPlayer && count == 1 && addCount == 0 &&
                    !hasShadow && candidate.Unlit && !candidate.NativeBloom;
                if (candidate.NativeSprite && capturedPass != null && Text(capturedPass, "m_TextureName").Length == 0)
                {
                    candidate.NativeSprite = allowSpriteBlend && captureBinding != null && !candidate.NativeFog &&
                        passes.Count == 2 && passes[0] == capturedPass && !candidate.Pass["m_HasInstancingVariant"].IsDummy &&
                        !candidate.Pass["m_HasInstancingVariant"].AsBool;
                    if (candidate.NativeSprite) candidate.SpriteBlend = new SpriteBlendPlan(form);
                }
                candidate.OptionalVolume = candidate.Route == ForwardRoute.Standard && disableVolumes && captureBinding != null && count == 1 &&
                    !StereoBlitResult.IsLightVolumeInput(captureBinding) && !candidate.NativeBloom &&
                    HasName(Items(candidate.Pass, "m_NameIndices"), VolumeBank);
                if (preserveUnlitGlobals && candidate.Unlit && count == 1 &&
                    !candidate.NativeBloom && (captureBinding == null || candidate.PackedStereo))
                    candidate.AllowUserInputs = true;
                candidate.DepthCandidate = candidate.Route == ForwardRoute.Standard &&
                    (allowNativeDepth && capturedPass != null && captureBinding != null && Text(capturedPass, "m_TextureName").Length != 0 ||
                     allowOpaqueDepth && candidate.PackedStereo && capturedPass == null && !candidate.Pass["m_HasInstancingVariant"].AsBool) &&
                    candidate.Unlit && count == 1 && addCount == 0 && !hasShadow &&
                    !candidate.OptionalVolume && !candidate.NativeBloom && !candidate.NativeFog;
                if (candidate.DepthCandidate)
                {
                    var names = Items(candidate.Pass, "m_NameIndices");
                    candidate.DepthCandidate = HasName(names, OriginalSpiCaptureCameraAliasProof.DepthTexture) &&
                        !HasName(names, Lighting) && !HasName(names, IndirectColor);
                }
                if (candidate.PackedStereo && candidate.DepthCandidate)
                {
                    const string depth = OriginalSpiCaptureCameraAliasProof.DepthTexture;
                    var bindings = Items(candidate.Pass, "m_NameIndices");
                    if (passes.Count != 1 || ShaderDependencyRequirements.HasDeclarations(shader) ||
                        !TryLegacyQueue(subs[0], out var queue) || SceneColorPlan.RenderQueue(-1, queue) < 0 ||
                        HasName(bindings, OriginalSpiCaptureCameraAliasProof.DepthTexelSize) ||
                        HasName(bindings, depth + "_ST") || HasName(bindings, depth + "_HDR")) return;
                    HasOpaqueDepthCandidate = true;
                }
                if (candidate.Route == ForwardRoute.LitSurface)
                    candidate.DepthCandidate = allowNativeDepth && HasName(Items(candidate.Pass, "m_NameIndices"), OriginalSpiCaptureCameraAliasProof.DepthTexture);
                // Player texture names can be stored in parameter banks, outside m_NameIndices.
                if (packedCapture) candidate.DepthCandidate = allowNativeDepth;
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
                            if (!AccumulateTier(row, ref firstMono, ref mono)) return false;
                        }
                        else if (keys.Count != 1 || !names.TryGetValue(Number(keys[0]), out var name) ||
                            name != StereoOnly[0] || !AccumulateTier(row, ref firstStereo, ref stereo)) return false;
                    }
                    return mono == 0b111 && stereo == 0b111;
                }
            }

            private static bool AccumulateTier(AssetTypeValueField row, ref AssetTypeValueField first, ref int mask)
            {
                long tier = Number(row, "m_ShaderHardwareTier");
                if (tier < 0 || tier > 2 || (mask & (1 << (int)tier)) != 0) return false;
                mask |= 1 << (int)tier;
                first ??= row;
                // The blob index, requirements and every binding must agree.
                return first == row || SameProgramField(first, row, ignoreTier: true);
            }

            private static bool TryRecordMeshProperties(Candidate candidate, AssetTypeValueField material)
            {
                var saved = candidate.MeshSavedProperties ??= new HashSet<string>(StringComparer.Ordinal);
                foreach (var map in Field(material, "m_SavedProperties").Children)
                    foreach (var entry in Array(map).Children)
                    {
                        var key = Text(entry, "first");
                        if (saved.Add(key) && candidate.Route == ForwardRoute.ImportedDirectionalBase &&
                            ImportedDirectionalEngineInput(key)) return false;
                    }
                return true;
            }

            internal void RecordMaterial(long id, long materialId, AssetTypeValueField material, bool declaredSkybox)
            {
                if (!candidates.TryGetValue(id, out var candidate)) return;
                RecordFeedbackMaterial(candidate, materialId, material);
                if (candidate.Route is ForwardRoute.ImportedDirectionalBase or ForwardRoute.PackedMonoUnlit)
                {
                    bool eligible = candidate.Route == ForwardRoute.ImportedDirectionalBase
                        ? IsImportedDirectionalMaterial(material) : !HasEngineMaterialSelector(material);
                    if (eligible && TryRecordMeshProperties(candidate, material))
                    {
                        candidate.HasMaterial = true;
                        if (candidate.Route == ForwardRoute.PackedMonoUnlit)
                        {
                            (candidate.PackedMaterialsWithoutMesh ??= new HashSet<long>()).Add(materialId);
                            if (declaredSkybox) ++candidate.PackedSkyboxMaterials;
                        }
                    }
                    else Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.OpaqueDepth)
                {
                    if (OpaqueDepthAliasAvailable && IsOpaqueDepthMaterial(material, candidate.HasAuthoredInstancing))
                        candidate.HasMaterial = true;
                    else Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.UnlitGeometry)
                {
                    if (IsUnlitGeometryMaterial(material, candidate)) candidate.HasMaterial = true;
                    else Exclude(id);
                    return;
                }
                if (candidate.Route is ForwardRoute.TessellatedUnlit or ForwardRoute.StaticGeometry)
                {
                    if ((!Field(material, "m_EnableInstancingVariants").AsBool ||
                         candidate.Route == ForwardRoute.TessellatedUnlit && candidate.HasAuthoredInstancing) &&
                        IsTessellatedUnlitMaterial(material)) candidate.HasMaterial = true;
                    else Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.UnshadowedMesh)
                {
                    if (IsUnshadowedMeshMaterial(candidate, material)) candidate.HasMaterial = true;
                    else Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.MonoMesh)
                {
                    if (RecordMonoMeshMaterial(candidate, material)) candidate.HasMaterial = true;
                    else Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.MonoUnlit)
                {
                    if (IsMonoUnlitMaterial(candidate, material)) candidate.HasMaterial = true;
                    else Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.OrderedColorAlpha)
                {
                    if (IsColorAlphaPairMaterial(candidate, material)) candidate.HasMaterial = true;
                    else Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.OrderedColorMesh)
                {
                    if (Items(material, "disabledShaderPasses").Count == 0 && MeshColorQueue(material))
                    {
                        candidate.HasMaterial = true;
                        candidate.Instanced |= Field(material, "m_EnableInstancingVariants").AsBool;
                    }
                    else Exclude(id);
                    return;
                }
                if (candidate.OrderedPasses || candidate.Route == ForwardRoute.DirectionalBillboard)
                {
                    if (Items(material, "disabledShaderPasses").Count != 0 ||
                        candidate.Route == ForwardRoute.OrderedOpaque && !PreservesMeshQueue(material) ||
                        candidate.Route is ForwardRoute.OrderedGeometry or ForwardRoute.PackedGeometryPair &&
                            !IsGeometryPairMaterial(material, candidate) ||
                        candidate.Route is ForwardRoute.MonoTextureParticle or ForwardRoute.DirectionalBillboard &&
                            !IsPlainParticleMaterial(material, candidate.Route)) Exclude(id);
                    else
                    {
                        candidate.HasMaterial = true;
                        if (candidate.OrderedColorMesh)
                        {
                            candidate.OrderedColorMesh = MeshColorQueue(material);
                            candidate.Instanced |= Field(material, "m_EnableInstancingVariants").AsBool;
                        }
                    }
                    return;
                }
                // A pass rename must preserve its enable state. Exact keyword and native
                // instance data ownership are also part of the selected source pair.
                bool instanced = Field(material, "m_EnableInstancingVariants").AsBool;
                if (candidate.Route == ForwardRoute.LitSurface &&
                    (instanced || !IsTransparentSurface(material)))
                {
                    Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.LitBillboard)
                {
                    var role = ReadLitParticleRole(material);
                    if (instanced || role == LitParticleRole.None ||
                        candidate.LitParticle != LitParticleRole.None && candidate.LitParticle != role)
                    {
                        Exclude(id);
                        return;
                    }
                    candidate.LitParticle = role;
                }
                // Some materials request object instancing even though their pass declares
                // none. Only a complete pair of plain selectors on exclusively owned sprites
                // can proceed in that case. Keep the authored material flag untouched.
                if (candidate.SpriteBlend != null)
                {
                    candidate.SpriteBlend.RecordMaterial(materialId, material, instanced);
                    instanced = false;
                }
                var invalid = material["m_InvalidKeywords"];
                if (candidate.PackedStereo && candidate.DepthCandidate &&
                    (!OpaqueDepthAliasAvailable || !IsOpaqueDepthMaterial(material)))
                {
                    Exclude(id);
                    return;
                }
                if (candidate.SoftParticlesOff && (instanced || Number(material, "m_CustomRenderQueue") <= 2500 ||
                    !invalid.IsDummy && Array(invalid).Children.Any(k => k.AsString == SoftParticles)) ||
                    (candidate.Schema.IsPlayer || candidate.UntaggedLighting || candidate.PackedStereo && candidate.Unlit ||
                        candidate.Route is ForwardRoute.ProceduralParticle or ForwardRoute.LitSurface || candidate.SoftParticlesOff || candidate.AuthoredSelectors != null ||
                        HasUnqualifiedMaterialKeywords(candidate, material)) && !QualifyAuthoredMaterialKeywords(candidate, material))
                {
                    Exclude(id);
                    return;
                }
                var disabled = Items(material, "disabledShaderPasses");
                if (candidate.PackedCapture || StandaloneMeshes && candidate.Route == ForwardRoute.Standard)
                {
                    if (instanced || declaredSkybox || disabled.Count != 0 || Items(material, "stringTagMap").Count != 0)
                    {
                        Exclude(id);
                        return;
                    }
                    (candidate.PackedMaterialsWithoutMesh ??= new HashSet<long>()).Add(materialId);
                }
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
                        if (key.Equals(item.Mode?.AsString ?? LegacyMode, StringComparison.OrdinalIgnoreCase)
                            || key.Equals(item.TargetMode, StringComparison.OrdinalIgnoreCase)
                            || key.Equals(name, StringComparison.OrdinalIgnoreCase))
                        {
                            Exclude(id);
                            return;
                        }
                    }
                }
                candidate.UnboundShadowMaterials?.Add(materialId);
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
                                if (FragmentLights && IsFourLightField(key)) candidate.IncompatibleLightOwner = true;
                                if (perObjectFragmentLights && IsIndexedInput(key)) candidate.ConflictingPerObjectInput = true;
                                if (candidate.UnboundShadowMaterials != null && IsShadowInput(key)) candidate.UnboundShadowMaterials = null;
                                if (key == "_ShadowMapTexture") candidate.ScreenShadowOwner = ShadowOwner.None;
                                if (SpotResourceFileId != 0 && StereoDirectionalLightingRequirement.IsProjectedSpotInput(key))
                                    SpotResourceFileId = 0;
                                if (allowEnvironment && (key == IndirectColor || key == EnvironmentColor))
                                    for (var pass = candidate; pass != null; pass = pass.Next) pass.SavedEnvironment = true;
                                if (candidate.Additional != null &&
                                    System.Array.IndexOf(StereoDirectionalLightingRequirement.PunctualNames, key) >= 0)
                                    candidate.Additional = null;
                                if (!((candidate.Route == ForwardRoute.PackedPoint || candidate.PackedCapture) && PackedEngineInput(key)) &&
                                    !(candidate.Route == ForwardRoute.PackedVertexDirectional && PackedVertexDirectionalInput(key)) &&
                                    !IsOwnedField(key) && !(candidate.Route == ForwardRoute.LitBillboard && IsFourLightField(key)) &&
                                    !(ownsBloom && StereoBlitResult.IsBloomFogInput(key)) &&
                                    !(candidate.OptionalVolume && StereoBlitResult.IsLightVolumeInput(key)) &&
                                    !(candidate.DepthCandidate && StereoBlitResult.IsNativeTransparentDepthInput(key))) continue;
                                Exclude(id);
                                return;
                            }
                            break;
                    }
                }
                if (candidate.Route == ForwardRoute.PackedVertexDirectional && (instanced || disabled.Count != 0))
                {
                    Exclude(id);
                    return;
                }
                if (candidate.Route == ForwardRoute.PackedPoint && (candidate.Instanced || disabled.Count != 0 || candidate.Additional == null ||
                    !IsOpaquePairMaterial(material) || !SupportsAdditional(candidate, material, provedZeroAlpha: true)))
                {
                    Exclude(id);
                    return;
                }
                if (candidate.Additional != null && Number(material, "m_CustomRenderQueue") <= 2500)
                {
                    if (candidate.Route == ForwardRoute.PackedPoint || SupportsAdditional(candidate, material)) candidate.HasOpaque = true;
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
                => QualifyAuthoredMaterialKeywords(candidate, material, out _);

            private bool QualifyAuthoredMaterialKeywords(Candidate candidate, AssetTypeValueField material, out AuthoredSelector authored)
            {
                authored = null;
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
                    if (candidate.MeshShaderNames != null && words.Any(word =>
                        !candidate.AuthoredNames.Contains(word) && candidate.MeshShaderNames.Contains(word))) return false;
                    words.IntersectWith(candidate.AuthoredNames);
                    authored = selectors.FirstOrDefault(s => words.SetEquals(s.Global.Concat(s.Local)));
                    return authored != null;
                }
                catch (ShaderValidationException) { return false; }
            }

            private static AuthoredSelector[] ReadAuthoredSelectors(AssetTypeValueField pass, out bool hasInstancing,
                Func<string, bool> acceptsGlobal = null)
            {
                bool hasInstanceRecord = false;
                var names = ReadPassNames(pass);
                var vertex = Stage("progVertex");
                var pixel = Stage("progFragment");
                hasInstancing = hasInstanceRecord;
                if (vertex == null || pixel == null || vertex.Count == 0 || vertex.Count != pixel.Count || !vertex.Keys.All(pixel.ContainsKey) ||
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
                        if (local.Any(IsSupportedEngineColorSelector) ||
                            acceptsGlobal != null && !global.All(acceptsGlobal)) return null;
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

            // Multiple eligible owners are ambiguous even if they share a lighting layout.
            internal long? EnclosingRenderer { get; private set; } = 0;

            internal StereoDirectionalLightingRequirement Apply(AssetsFile file, MemberSnapshot member,
                Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                if (member.Endianness) return null;
                uint layeredMask = 0;
                foreach (var pair in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var info = file.GetAssetInfo(pair.Key);
                    // Geometry pairs require the successful eye and layer proof in SceneColorPlan.
                    if (!pair.Value.PackedCapture && !pair.Value.NeedsPointTopology && pair.Value.Route != ForwardRoute.OrderedGeometry && info.Replacer == null &&
                        HasOwner(pair.Value) && TryPrepare(pair.Value, member.UnityVersion, null))
                    {
                        layeredMask |= TagLayeredDirectional(pair.Value);
                        commit(info, pair.Value.Shader);
                        if (pair.Value.StereoVertexLight && pair.Value.SoleMeshRenderer != 0)
                            EnclosingRenderer = EnclosingRenderer == 0 ? pair.Value.SoleMeshRenderer : null;
                        ConfirmFeedback(pair.Value);
                    }
                }
                if (updatedCollections != null)
                    foreach (var collection in updatedCollections)
                        commit(file.GetAssetInfo(collection.Key), collection.Value);
                return changed == 0 ? null : new StereoDirectionalLightingRequirement(BufferName,
                    perObjectFragmentLightShaders + indexedBillboardShaders > 0 ? IndexedLightBytes : BufferBytes, changed)
                { PointShaders = pointCount, SpotShaders = spotCount,
                    BillboardVertexLightingShaders = billboardVertexShaders, SharedFragmentLightShaders = sharedFragmentLightShaders,
                    PerObjectFragmentLightShaders = perObjectFragmentLightShaders,
                    PerObjectBillboardLightShaders = indexedBillboardShaders,
                    UnshadowedMeshShaders = unshadowedMeshShaders, LayeredDirectionalMask = layeredMask };
            }

            private bool TryPrepare(Candidate candidate, string version, List<byte[]> pending, Action<AssetTypeValueField> verify = null)
            {
                // Limit decoded programs to this shader, including verification of its rewritten pairs.
                using var parsing = nativeVariants ? DxbcParsingScope.Begin() : null;
                try
                {
                    if (candidate.Route == ForwardRoute.MonoMesh) PrepareMonoMesh(candidate, version);
                    else if (candidate.Route == ForwardRoute.ImportedDirectionalBase) PrepareImportedDirectionalBase(candidate, version, pending);
                    else if (candidate.Route == ForwardRoute.UnshadowedMesh)
                    {
                        if (candidate.Schema.IsPlayer) PreparePackedUnshadowedMesh(candidate, pending);
                        else PrepareUnshadowedMesh(candidate, version);
                    }
                    else if (candidate.Route == ForwardRoute.StaticGeometry) PrepareStaticGeometry(candidate, version);
                    else if (candidate.Route == ForwardRoute.UnlitGeometry) PrepareUnlitGeometry(candidate, version);
                    else if (candidate.Route == ForwardRoute.TessellatedUnlit) PrepareTessellatedUnlit(candidate, version);
                    else if (candidate.Route == ForwardRoute.OpaqueDepth) PrepareOpaqueDepth(candidate, version);
                    else if (candidate.Route == ForwardRoute.OrderedColorAlpha) PrepareColorAlphaPair(candidate, version);
                    else if (candidate.Route == ForwardRoute.PackedVertexDirectional) PreparePackedVertexDirectional(candidate, pending);
                    else if (candidate.Route == ForwardRoute.DirectionalBillboard) PrepareSingleDirectionalBillboard(candidate, version);
                    else if (candidate.Route == ForwardRoute.MonoTextureParticle) RouteMonoTextureParticlePasses(candidate, version);
                    else if (candidate.Route == ForwardRoute.PackedMonoUnlit)
                    {
                        candidate.Shader = PackedStereoBlitRule.AppendMeshEyes(candidate.Shader, version, candidate.MeshSavedProperties,
                            candidate.PackedSkyboxMaterials == 0 && candidate.PackedMaterialsWithoutMesh?.Count == 0);
                        candidate.RepairedEye = true;
                    }
                    else if (candidate.Route == ForwardRoute.MonoUnlit) PrepareMonoUnlit(candidate, version);
                    else if (candidate.Route == ForwardRoute.PackedGeometryPair) RoutePackedGeometryPair(candidate);
                    else if (candidate.HasMeshColorDraw) PrepareMeshColorPair(candidate, version, pending);
                    else if (candidate.OrderedPasses) RouteOrderedPasses(candidate, version);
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
                if (candidate.Route == ForwardRoute.OpaqueDepth)
                {
                    RequiresOpaqueDepth = true;
                    return true;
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
                    if (item.NativeBloom || item.NativeFog) ++NativeBloomPasses;
                    if (item.NativeGlobals) ++NativeGlobalPasses;
                    if (item.Unlit) ++UnlitPasses;
                    if (!item.Unlit || item.ProbeLighting) usesLight = true;
                    if (item.PackedStereo && item.NativeDepth) RequiresOpaqueDepth = true;
                    else RequiresNativeDepth |= item.NativeDepth;
                }
                if (repairedEye) ++RepairedEyeShaders;
                if (candidate.Route is ForwardRoute.UnshadowedMesh or ForwardRoute.ImportedDirectionalBase or ForwardRoute.LitSurface ||
                    candidate.AuthoredUnshadowedFallback) ++unshadowedMeshShaders;
                if (usesLight) ++changed;
                if (candidate.UsesOffscreenLights)
                {
                    RequiresOffscreenLighting |= (candidate.MeshLayers & offscreenLayers) != 0;
                    ReflectionLightingLayers |= candidate.MeshLayers & reflectionLayers;
                }
                if (candidate.Route == ForwardRoute.LitBillboard)
                {
                    if (candidate.PerDrawIndex >= 0) ++indexedBillboardShaders;
                    else ++billboardVertexShaders;
                }
                else if (candidate.PerDrawIndex >= 0) ++perObjectFragmentLightShaders;
                else if (candidate.UsesFragmentLights) ++sharedFragmentLightShaders;
                if (candidate.NativeMainShadow) ++NativeMainLightShadowPasses;
                return true;
            }

            private void PrepareShader(Candidate candidate, string version, List<byte[]> pending)
            {
                var shader = candidate.Shader;
                var form = Field(shader, "m_ParsedForm");
                var properties = Items(Field(form, "m_PropInfo"), "m_Props");
                if ((candidate.UnboundShadowMaterials != null || candidate.ScreenShadowOwner == ShadowOwner.ReceivingMesh) &&
                    (properties.Any(p => IsShadowInput(Text(p, "m_Name"))) ||
                    ShaderSerializationSchema.NonModifiableTextures(shader).Any(p => IsShadowInput(Text(p, "first")))))
                {
                    candidate.UnboundShadowMaterials = null;
                    candidate.ScreenShadowOwner = ShadowOwner.None;
                }
                if (FragmentLights && properties.Any(p => IsFourLightField(Text(p, "m_Name"))))
                    candidate.IncompatibleLightOwner = true;
                if (perObjectFragmentLights && (properties.Any(p => IsIndexedInput(Text(p, "m_Name"))) ||
                    ShaderSerializationSchema.NonModifiableTextures(shader).Any(p => IsIndexedInput(Text(p, "first")))))
                    candidate.ConflictingPerObjectInput = true;
                Require(!properties.Any(property => IsOwnedField(Text(property, "m_Name")) ||
                    candidate.Route == ForwardRoute.LitBillboard && IsFourLightField(Text(property, "m_Name")) ||
                    candidate.OptionalVolume && StereoBlitResult.IsLightVolumeInput(Text(property, "m_Name")) ||
                    candidate.DepthCandidate && StereoBlitResult.IsNativeTransparentDepthInput(Text(property, "m_Name"))) &&
                    (!(candidate.DepthCandidate || candidate.OptionalVolume) || !ShaderSerializationSchema.NonModifiableTextures(shader)
                        .Any(p => candidate.DepthCandidate && StereoBlitResult.IsNativeTransparentDepthInput(Text(p, "first")) ||
                            candidate.OptionalVolume && StereoBlitResult.IsLightVolumeInput(Text(p, "first")))),
                    "Directional input would replace an authored material property");

                if (candidate.PackedStereo && candidate.DepthCandidate)
                    RequireUnownedDepth(shader);
                if (candidate.Schema.IsPlayer)
                {
                    if (candidate.Route == ForwardRoute.PackedPoint) PreparePackedLit(candidate, properties, pending);
                    else
                    {
                        ProvePlayerUnlit(candidate, properties);
                        candidate.Mode.AsString = candidate.TargetMode;
                    }
                    return;
                }
                var layout = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version, true);
                Require(!layout.IsMixed, "Directional input requires a single D3D11 target");
                int authoredCount = layout.TargetPrograms.Count;
                if (candidate.PackedStereo)
                {
                    Require(pending == null && !candidate.NativeBloom &&
                        !candidate.NativeFog && (candidate.Route == ForwardRoute.Standard ||
                        candidate.Route == ForwardRoute.ProceduralParticle), "Unqualified packed forward variant");
                    pending = new List<byte[]>(layout.TargetPrograms);
                    var instanceProperties = candidate.HasAuthoredInstancing || candidate.Route == ForwardRoute.ProceduralParticle
                        ? ShaderMaterialProperties.ReadOriginal(properties, version) : null;
                    string source = candidate.DepthCandidate ? OriginalSpiCaptureCameraAliasProof.DepthTexture : null;
                    Require(StereoBlitRule.Append(candidate.Pass, source, instanceProperties, pending, doubleWide: true) ==
                        StereoBlitStatus.Added, "Cannot project packed forward");
                    candidate.RepairedEye = true;
                }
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
                // A projected mesh owns its new table. Composed captures can
                // still need their caller's unmodified copy on rejection.
                List<byte[]> programs = candidate.PackedStereo ? pending : null;
                for (var item = candidate; item != null; item = item.Next)
                {
                    var names = ReadPassNames(item.Pass);
                    string Name(long index) => ResolveName(names, index);
                    if (item.Feedback != null)
                        foreach (var reader in item.Feedback)
                            reader.Sampled = reader.Visible && SamplesInMono(item, layout, Name, reader.Property);
                    if (item.AuthoredSelectors != null)
                    {
                        Func<string, bool> ownsArray = item.Unlit ? null : OwnsArray;
                        item.AuthoredVertices = IndexAuthoredStages(layout, item.Pass, "progVertex", Name, ownsArray,
                            allowIdenticalLightVertices: FragmentLights && item.MeshLightOwner);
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
                    if (item.Mode != null) item.Mode.AsString = item.TargetMode;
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
                if (candidate.Route == ForwardRoute.LitBillboard && !billboardVertexLighting)
                {
                    // This route edits the cloned vertex records. Reject the whole
                    // candidate on any missing pair instead of retrying those records.
                    Require(IndexedBillboards && candidate.LitParticle == LitParticleRole.BillboardBody &&
                        candidate.AuthoredSelectors?.Length > 0 && candidate.CaptureBinding == null &&
                        !candidate.ConflictingPerObjectInput && SupportsIndexedSelectors(candidate, Name),
                        "No qualified per-draw billboard selector");
                    Require(TryAddLightNames(names, colorIndex, out int draw), "Conflicting billboard light fields");
                    candidate.PerDrawIndex = draw;
                }
                var fragments = Array(Field(Field(pass, "progFragment"), "m_SubPrograms"));
                var replacements = new List<AssetTypeValueField>(fragments.Children);
                // Some authored passes read the lighting bank directly, without a light
                // keyword. Only demand pairs for features the pass actually exposes.
                bool probes = names.ContainsValue("LIGHTPROBE_SH");
                candidate.LayeredDirectionalAbi = candidate.LayeredReceiverLayers != 0 && !candidate.LayeredReceiverBlocked &&
                    owners == null && !candidate.Instanced && !candidate.HasAuthoredInstancing &&
                    candidate.AuthoredSelectors == null && candidate.Additional == null;
                if (names.ContainsValue("DIRECTIONAL"))
                {
                    if (!TryFragmentLights()) DirectionalPairs();
                }
                else
                {
                    Require(!probes && !candidate.Instanced && !candidate.HasAuthoredInstancing,
                        "Unqualified lighting variants without a directional selector");
                    Pair(StereoOnly, false);
                }

                void DirectionalPairs()
                {
                    if (probes) Pair(Selector, false);
                    if (nativeVariants) Pair(WithoutProbes, false);
                    if (!candidate.Instanced && !candidate.HasAuthoredInstancing) return;
                    Pair(Instanced, true);
                    if (probes) Pair(InstancedProbes, true);
                }

                bool TryFragmentLights()
                {
                    if (!FragmentLights || owners != null && (!candidate.PackedStereo || owners.Any(count => count != 1)) ||
                        !candidate.MeshLightOwner || candidate.IncompatibleLightOwner ||
                        candidate.Next != null || candidate.DirectionOnly || candidate.OptionalVolume || candidate.CaptureBinding != null ||
                        candidate.Route != ForwardRoute.Standard || candidate.LitParticle != LitParticleRole.None ||
                        !names.ContainsValue(VertexLightKeyword) || !names.ContainsValue(VertexColors) ||
                        !LightPositionFields.All(names.ContainsValue)) return false;

                    // Projected programs have one owner each. A failed attempt can
                    // restore their unmodified slots before retrying the base route.
                    // Publish all fragment selectors together, leaving additive passes intact.
                    // The receiver uses its own selector family. Do not replace its base
                    // with a fragment whose draw inputs the shadow selector cannot read.
                    if (perObjectFragmentLights && !candidate.ConflictingPerObjectInput &&
                        candidate.UnboundShadowMaterials?.Count != 0 && SupportsIndexedSelectors(candidate, Name) &&
                        TryAddLightNames(names, colorIndex, out int perDraw))
                    {
                        candidate.PerDrawIndex = perDraw;
                        if (TryPairs()) return true;
                        candidate.PerDrawIndex = -1;
                        for (int i = 1; i <= IndexedNames.Length; ++i) names.Remove(colorIndex + i);
                    }
                    return sharedFragmentLights && TryPairs();
                }

                bool TryPairs()
                {
                    int start = programs.Count;
                    bool layered = candidate.LayeredDirectionalAbi;
                    candidate.UsesFragmentLights = true;
                    try
                    {
                        DirectionalPairs();
                        return true;
                    }
                    catch (UnsupportedShaderException) { }
                    catch (UnsupportedProgramException e) when (e.Kind == ProgramRejectionKind.Unsupported) { }
                    programs.RemoveRange(start, programs.Count - start);
                    if (owners != null)
                    {
                        int first = layout.TargetPrograms.Count - owners.Length;
                        for (int i = 0; i < owners.Length; i++)
                        {
                            owners[i] = 1;
                            programs[first + i] = layout.TargetPrograms[first + i];
                        }
                    }
                    replacements.Clear();
                    replacements.AddRange(fragments.Children);
                    candidate.UsesFragmentLights = false;
                    candidate.LayeredDirectionalAbi = layered;
                    return false;
                }

                void Pair(string[] keys, bool instanced)
                {
                    if (candidate.AuthoredSelectors == null)
                        PreparePair(candidate, layout, Name, keys, instanced, bufferIndex, colorIndex, programs, replacements, owners);
                    else foreach (var authored in candidate.AuthoredSelectors)
                        PreparePair(candidate, layout, Name, keys, instanced, bufferIndex, colorIndex, programs, replacements, owners, authored);
                }
                // Single-slice render targets and realtime cubemap faces select mono siblings of an SPI draw.
                // Keep the proven SPI conversion if preparing the whole mono family fails.
                bool monoDirectional = directionalReflections && (candidate.MeshLayers & reflectionLayers) != 0 &&
                    candidate.MeshLightOwner && !candidate.IncompatibleLightOwner &&
                    !candidate.UsesFragmentLights && candidate.Next == null && !candidate.DirectionOnly && !candidate.OptionalVolume &&
                    candidate.CaptureBinding == null && candidate.LitParticle == LitParticleRole.None && names.ContainsValue("DIRECTIONAL");
                if ((candidate.MeshLayers & (offscreenLayers | reflectionLayers)) != 0 && (candidate.MeshLayers & unservedLayers) == 0 &&
                    !candidate.UnknownMeshLayer && (candidate.PerDrawIndex >= 0 || monoDirectional) &&
                    candidate.AuthoredSelectors == null && owners == null)
                {
                    int start = programs.Count;
                    bool layered = candidate.LayeredDirectionalAbi;
                    var stereo = replacements;
                    replacements = new List<AssetTypeValueField>(stereo);
                    try
                    {
                        Pair(MonoDirectional, false);
                        if (probes) Pair(MonoDirectionalProbes, false);
                        candidate.UsesOffscreenLights = true;
                    }
                    catch (UnsupportedShaderException) { }
                    catch (UnsupportedProgramException error) when (error.Kind == ProgramRejectionKind.Unsupported) { }
                    if (!candidate.UsesOffscreenLights)
                    {
                        replacements = stereo;
                        candidate.LayeredDirectionalAbi = layered;
                        programs.RemoveRange(start, programs.Count - start);
                    }
                }
                ReplaceArray(fragments, replacements);
                var nameArray = Array(Field(pass, "m_NameIndices"));
                bool sorted = nameArray.Children.Select(pair => Text(pair, "first")).SequenceEqual(
                    nameArray.Children.Select(pair => Text(pair, "first")).OrderBy(name => name, StringComparer.Ordinal));
                AppendPair(nameArray, BufferName, bufferIndex);
                if (!candidate.DirectionOnly) AppendPair(nameArray, ColorName, colorIndex);
                if (candidate.PerDrawIndex >= 0)
                    for (int i = 1; i <= IndexedNames.Length; ++i)
                        if (names.TryGetValue(colorIndex + i, out string value)) AppendPair(nameArray, value, colorIndex + i);
                if (owners == null && candidate.UnboundShadowMaterials?.Count == 0 && candidate.Renderer && !candidate.Instanced &&
                    !candidate.OptionalVolume && candidate.Next == null && candidate.LitParticle == LitParticleRole.None)
                    TryMainReceiver(candidate, layout, names, Name, bufferIndex, colorIndex, programs);
                if (candidate.ScreenShadowOwner == ShadowOwner.ReceivingMesh && !candidate.NativeMainShadow)
                    candidate.AuthoredUnshadowedFallback = SamplesScreenShadow(candidate, layout, Name, ScreenShadowKeywords) ||
                        probes && SamplesScreenShadow(candidate, layout, Name, ShadowedMeshKeywords);
                if (sorted) ReplaceArray(nameArray, nameArray.Children.OrderBy(pair => Text(pair, "first"), StringComparer.Ordinal).ToList());
                if (!candidate.UsesFragmentLights && candidate.Additional != null && candidate.HasOpaque)
                {
                    if (point && TryAppendPunctual(candidate, layout, programs, false)) ++pointCount;
                    if (spot && TryAppendPunctual(candidate, layout, programs, true)) ++spotCount;
                }
            }

            // Carry the selected stages through structural validation and adaptation
            // so both operations use the same program bytes and resource layouts.
            private static string[] PackedKeywords(string[] keys)
            {
                var packed = (string[])keys.Clone();
                packed[System.Array.IndexOf(keys, StereoOnly[0])] = "UNITY_SINGLE_PASS_STEREO";
                System.Array.Sort(packed, StringComparer.Ordinal);
                return packed;
            }

            private static void ProjectLightingPair(Candidate candidate, ShaderProgramLayout layout, AssetTypeValueField pass,
                Func<long, string> name, string[] keys, int model, long spi,
                out (AssetTypeValueField Record, UnityProgram Program) vertex,
                out (AssetTypeValueField Record, UnityProgram Program) pixel)
            {
                var packed = PackedKeywords(keys);
                var mono = keys.Where(key => key != StereoOnly[0]).ToArray();
                vertex = ReadStage(candidate, layout, pass, packed, name, "progVertex", model);
                int pixelModel = (int)vertex.Program.ProgramType + 2;
                pixel = ReadStage(candidate, layout, pass, packed, name, "progFragment", pixelModel);
                // The packed pair must have the same shader-model family in mono.
                ReadStage(candidate, layout, pass, mono, name, "progVertex", (int)vertex.Program.ProgramType);
                ReadStage(candidate, layout, pass, mono, name, "progFragment", pixelModel);
                StereoBlitRule.ProjectLightingPair(ref vertex, ref pixel, name, spi);
            }

            private readonly struct ForwardStagePair
            {
                internal readonly (AssetTypeValueField Record, UnityProgram Program) Vertex, Pixel;
                internal readonly OriginalSpiPipelineSourceLayout Vs, Ps;

                internal ForwardStagePair(Candidate candidate, ShaderProgramLayout layout, string[] keys, Func<long, string> name,
                    bool instanced, int model, AuthoredSelector authored)
                {
                    if (candidate.PackedStereo && authored == null && keys.Contains(VertexLightKeyword) && keys.Contains(StereoOnly[0]))
                    {
                        long spi = Number(Items(candidate.Pass, "m_NameIndices").Single(k => Text(k, "first") == StereoOnly[0]), "second");
                        ProjectLightingPair(candidate, layout, candidate.Pass, name, keys, model, spi, out Vertex, out Pixel);
                    }
                    else
                    {
                        Vertex = ReadStage(candidate, layout, candidate.Pass, keys, name, "progVertex", model, authored);
                        Pixel = ReadStage(candidate, layout, candidate.Pass, keys, name, "progFragment", (int)Vertex.Program.ProgramType + 2, authored);
                    }
                    Require(Number(Vertex.Record, "m_ShaderRequirements") == Number(Pixel.Record, "m_ShaderRequirements"),
                        "Directional SPI pair has different shader capability selectors");
                    bool stereo = System.Array.IndexOf(keys, StereoOnly[0]) >= 0;
                    Vs = OriginalSpiPipelineSourceLayout.Read(Vertex.Record, name, 1, stereo, instanced, false, Vertex.Program.Dxbc);
                    Ps = OriginalSpiPipelineSourceLayout.Read(Pixel.Record, name, 0, stereo, instanced, false, Pixel.Program.Dxbc);
                }
            }

            private void PreparePair(Candidate candidate, ShaderProgramLayout layout, Func<long, string> Name,
                string[] keys, bool instanced, int bufferIndex, int colorIndex, List<byte[]> programs,
                List<AssetTypeValueField> replacements, int[] owners, AuthoredSelector authored = null, ForwardStagePair? source = null)
            {
                var pass = candidate.Pass;
                var pair = source ?? new ForwardStagePair(candidate, layout, keys, Name, instanced, nativeVariants ? 0 : 16, authored);
                var vertex = pair.Vertex;
                var pixel = pair.Pixel;
                var vs = pair.Vs;
                var ps = pair.Ps;
                if (candidate.UsesFragmentLights)
                {
                    Require(!vs.Buffers.Any(b => b.Layout.SourceBufferName == Lighting), "Four-light vertex also consumes lighting");
                    pixel = PrepareFourLightFragment(candidate, layout, Name, keys, instanced, authored, pair, out ps);
                }
                if (candidate.LitParticle is LitParticleRole.Trail or LitParticleRole.Emissive || candidate.Route == ForwardRoute.LitSurface)
                {
                    bool nativeDepth = candidate.Route == ForwardRoute.LitSurface && candidate.DepthCandidate &&
                        ps.Textures.Any(t => t.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture);
                    if (nativeDepth)
                    {
                        var read = ps.Textures.Single(t => t.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture);
                        Require(read.UnityDimension == 5 && read.SamplerRegister >= 0 && read.SamplerRegister < 16, "Expected a sampled stereo depth texture");
                        var eye = D3D11OriginalCaptureArrayContract.Validate(vertex.Program.Dxbc, pixel.Program.Dxbc,
                            OriginalSpiSourceLayout.Read(vertex.Record, Name, 1, true).Plan,
                            OriginalSpiSourceLayout.Read(pixel.Record, Name, 0, true).Plan, read.Register, read.SamplerRegister);
                        RequireProgram(eye.RejectionKind, "Lit surface depth eye route: " + string.Join("; ", eye.Diagnostics));
                        candidate.NativeDepth = true;
                    }
                    QualifyLitTrailInputs(vs, pixel.Program, ps, authored.Global.Contains(Emission), nativeDepth);
                }
                if (instanced)
                {
                    RequireVertexInstances(vs, nativeVariants && keys == InstancedProbes);
                    if (keys == InstancedProbes) RequireInstances(ps, true);
                    else Require(ps.Arrays.Count == 0, "Unexpected fragment instance array");
                }
                if (vertexLighting && keys == StereoOnly && candidate.Route == ForwardRoute.Standard &&
                    !candidate.PackedStereo && !candidate.DirectionOnly && !candidate.OptionalVolume &&
                    !candidate.NativeBloom && !candidate.NativeFog && candidate.CaptureBinding == null &&
                    vs.Buffers.Any(bank => bank.Layout.SourceBufferName == Lighting))
                {
                    PrepareStereoVertexLighting(candidate, layout, Name, pair, bufferIndex, colorIndex, programs, replacements, owners);
                    candidate.StereoVertexLight = true;
                    return;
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
                    Require(candidate.Route != ForwardRoute.LitBillboard || candidate.PerDrawIndex < 0,
                        "Indexed billboards require the four-light vertex sibling");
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
                    DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(vertex.Program.Dxbc, 1, bank.Register, channels,
                        vs.Plan.Textures, out ulong rows);
                    candidate.LayeredDirectionalAbi = candidate.LayeredDirectionalAbi && !candidate.UsesFragmentLights &&
                        HasLayeredDirectionalReads(rows);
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
                    candidate.DirectionOnly, sharedLights: candidate.UsesFragmentLights,
                    zeroVertexColors: vertexLit && !volume && !selector && !candidate.SavedVertexColors &&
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
                ulong vertexRows = 0;
                if (candidate.Route == ForwardRoute.LitBillboard)
                {
                    vs = PrepareBillboardVertex(candidate, layout, Name, keys, authored, bufferIndex, vertex,
                        vs, pixel.Program, ps, out var rewrittenVertex);
                    vertex = rewrittenVertex;
                }
                else if (vs.Buffers.Any(bank => bank.Layout.SourceBufferName == Lighting))
                {
                    // Split SH evaluation places the quadratic terms in the vertex stage.
                    // Retain the exact coefficient layout and executable in both stages.
                    QualifyLightingBank(Buffer(vs, Lighting), vertex.Program, vs, false, false, false, out vertexRows, stage: 1);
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
                        DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(pixel.Program.Dxbc, 0, lighting.Register,
                            masks, ps.Plan.Textures, out ulong pixelRows);
                        if (candidate.LayeredDirectionalAbi)
                            candidate.LayeredDirectionalAbi = !candidate.UsesFragmentLights &&
                                (keys == Selector || keys == WithoutProbes || keys == StereoOnly) &&
                                HasLayeredDirectionalReads(vertexRows | pixelRows);
                    }
                    BindLighting(recordCopy, Name, bufferIndex);
                }
                if (lighting == null || ambientOnly || candidate.DirectionOnly)
                    candidate.LayeredDirectionalAbi = false;
                UnityBindings.Validate(pixel.Program, recordCopy, Name);
                var changedPs = OriginalSpiPipelineSourceLayout.Read(recordCopy, Name, 0, ps.Plan.Stereo, instanced, false, pixel.Program.Dxbc);
                if (!candidate.OptionalVolume) CheckLink(vertex.Program, vs, pixel.Program, changedPs);
                // Complete the original direct-read and linkage proofs first. Only the
                // generated bounded gather below may index the extended bank indirectly.
                if (candidate.Route == ForwardRoute.LitBillboard)
                {
                    if (candidate.PerDrawIndex >= 0)
                        BindPerObjectLights(vertex.Program, vertex.Record, Name, colorIndex, candidate.PerDrawIndex, vertex: true);
                    Store(vertex.Record, vertex.Program.Encode(), layout, programs, owners);
                }
                else if (candidate.PerDrawIndex >= 0)
                    BindPerObjectLights(pixel.Program, recordCopy, Name, colorIndex, candidate.PerDrawIndex);
                var records = Items(Field(pass, "progFragment"), "m_SubPrograms");
                replacements[records.IndexOf(pair.Pixel.Record)] = recordCopy;
                Store(recordCopy, pixel.Program.Encode(), layout, programs, owners);
            }

            private void PrepareStereoVertexLighting(Candidate candidate, ShaderProgramLayout layout, Func<long, string> name,
                ForwardStagePair pair, int bufferIndex, int colorIndex, List<byte[]> programs,
                List<AssetTypeValueField> replacements, int[] owners)
            {
                var (vertexRecord, vertex) = pair.Vertex;
                var (pixelRecord, pixel) = pair.Pixel;
                var vs = pair.Vs;
                var ps = pair.Ps;
                var properties = UnlitProperties(Items(Field(Field(candidate.Shader, "m_ParsedForm"), "m_PropInfo"), "m_Props"));
                Require(!vs.Textures.Any(NeedsSeparateLighting) && !ps.Textures.Any(NeedsSeparateLighting),
                    "Stereo vertex lighting cannot supply a probe, shadow or lightmap texture");
                ValidateUnlitStage(candidate, vertexRecord, vertex, vs, 1, false, name, properties, false, stereoVertexLighting: true);
                ValidateUnlitStage(candidate, pixelRecord, pixel, ps, 0, false, name, properties, false, stereoVertexLighting: true);
                CheckLink(vertex, vs, pixel, ps);

                var vertexBank = Buffer(vs, Lighting);
                var lanes = QualifyDirection(vertexBank, vertex, vs, 1);
                var pixelBank = ps.Buffers.SingleOrDefault(bank => bank.Layout.SourceBufferName == Lighting);
                if (pixelBank != null) QualifyDirection(pixelBank, pixel, ps, 0);

                var vertexCopy = vertexRecord.Clone();
                if (vs.Buffers.Any(bank => bank.Layout.SourceBufferName == "$Globals" &&
                    bank.Layout.Members.Any(member => member.Parameter.Semantic == LightColor)))
                {
                    Vector(Buffer(vs, "$Globals"), LightColor);
                    CurrentUrpForwardAdapterProof.MigrateUnshadowedLighting(vertexRecord, vertexCopy, vertex,
                        vs, name, _ => colorIndex, BufferName, ColorName, vertex: true);
                    lanes[ColorRow] = 15;
                    DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(vertex.Dxbc, 1, vertexBank.Register, lanes, vs.Plan.Textures);
                }
                else RenameLighting(vertex, vertexRecord, name);
                BindLighting(vertexCopy, name, bufferIndex);
                UnityBindings.Validate(vertex, vertexCopy, name);
                vs = OriginalSpiPipelineSourceLayout.Read(vertexCopy, name, 1, true, false, false, vertex.Dxbc);

                AssetTypeValueField pixelCopy = null;
                if (pixelBank != null)
                {
                    pixelCopy = pixelRecord.Clone();
                    RenameLighting(pixel, pixelRecord, name);
                    BindLighting(pixelCopy, name, bufferIndex);
                    UnityBindings.Validate(pixel, pixelCopy, name);
                    ps = OriginalSpiPipelineSourceLayout.Read(pixelCopy, name, 0, true, false, false, pixel.Dxbc);
                }
                CheckLink(vertex, vs, pixel, ps);

                var vertices = Items(Field(candidate.Pass, "progVertex"), "m_SubPrograms");
                Store(vertexCopy, vertex.Encode(), layout, programs, owners);
                vertices[vertices.IndexOf(vertexRecord)] = vertexCopy;
                if (pixelCopy != null)
                {
                    var fragments = Items(Field(candidate.Pass, "progFragment"), "m_SubPrograms");
                    Store(pixelCopy, pixel.Encode(), layout, programs, owners);
                    replacements[fragments.IndexOf(pixelRecord)] = pixelCopy;
                }

                static bool NeedsSeparateLighting(OriginalSpsSourceTexture texture)
                    => IsShadowInput(texture.BindingName) || texture.BindingName is "unity_Lightmap" or "unity_LightmapInd" or "unity_ShadowMask";

                static int[] QualifyDirection(OriginalSpsSourceBuffer bank, UnityProgram program, OriginalSpiPipelineSourceLayout source, int stage)
                {
                    Require(bank.Register < D3D11CurrentUrpForwardAdapter.BindableConstantBufferCount &&
                        bank.Layout.Members.Count == 1 && bank.Layout.Members[0].Parameter.Semantic == Direction,
                        "Stereo vertex lighting requires a bindable direction-only bank in each consuming stage");
                    return QualifyLightingBank(bank, program, source, false, false, true, stage: stage);
                }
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
                bool volume, bool selector, bool directionOnly, int stage = 0, bool zeroVertexColors = false, bool sharedLights = false)
                => QualifyLightingBank(lighting, program, layout, volume, selector, directionOnly, out _, stage, zeroVertexColors, sharedLights);

            private static int[] QualifyLightingBank(OriginalSpsSourceBuffer lighting, UnityProgram program, OriginalSpiPipelineSourceLayout layout,
                bool volume, bool selector, bool directionOnly, out ulong rows, int stage = 0, bool zeroVertexColors = false, bool sharedLights = false)
            {
                Require(lighting.Layout.ByteSize == BufferBytes, "Directional lighting extent differs");
                var masks = new int[BufferBytes / RowBytes];
                if (sharedLights) AddFourLightMasks(masks, SharedLightFirstRow);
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
                bool consumed = DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, lighting.Register,
                    masks, layout.Plan.Textures, out rows);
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

            internal static Dictionary<long, string> ReadPassNames(AssetTypeValueField pass)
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
                bool requireStereoCoverage = false, bool allowIdenticalLightVertices = false, bool proveTiers = false, bool includePacked = false)
            {
                var result = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
                Dictionary<string, (AssetTypeValueField first, int mask)> tiers = null;
                HashSet<string> required = null;
                foreach (var record in layout.TargetRecords(pass, stage))
                {
                    var global = Keywords(record, "m_GlobalKeywordIndices");
                    if (!global.Contains(StereoOnly[0], StringComparer.Ordinal) &&
                        !(includePacked && global.Contains("UNITY_SINGLE_PASS_STEREO", StringComparer.Ordinal)))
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
                    if (proveTiers && Number(record, "m_ShaderHardwareTier") != 3)
                    {
                        tiers ??= new Dictionary<string, (AssetTypeValueField, int)>(StringComparer.Ordinal);
                        tiers.TryGetValue(key, out var group);
                        Require(AccumulateTier(record, ref group.first, ref group.mask),
                            "Hardware tiers select different binding records");
                        tiers[key] = group;
                        if (group.first != record) continue;
                    }
                    // Only the read-only vertex sibling can be duplicated. All rows,
                    // including their program slots, tiers and bindings, must agree.
                    if (!result.TryGetValue(key, out var prior)) result.Add(key, record);
                    else if (!allowIdenticalLightVertices || prior == null ||
                        !global.Contains(VertexLightKeyword) || !SameProgramField(prior, record)) result[key] = null;
                }
                if (tiers != null)
                    foreach (var group in tiers.Values)
                        Require(group.mask == 0b111, "Incomplete hardware-tier group");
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
                    Require(candidate.EquivalentTiers ? selector == StereoOnly && matches.Length == 3 :
                        matches.Length == 1 || matches.Length > 1 && candidate.UsesFragmentLights &&
                        stage == "progVertex" && selector.Contains(VertexLightKeyword) &&
                        matches.All(row => SameProgramField(matches[0], row)), invalid);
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
                if (model == 16 && candidate.Route == ForwardRoute.ProceduralParticle && program.Keywords.Contains(ProceduralKeyword))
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
                // A relabelled fragment must never use the plain MONO selector to repair its eye.
                if (link.RejectionKind != ProgramRejectionKind.Unsupported || candidate.UsesFragmentLights ||
                    !candidate.CameraCandidate || ps.Arrays.Count != 0)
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
