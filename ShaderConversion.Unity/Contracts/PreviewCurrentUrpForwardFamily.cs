using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Explicit current-URP engine semantics for an exact private derivative and native Material owner.</summary>
    public sealed class PreviewCurrentUrpForwardFamily
    {
        private readonly PreviewCurrentUrpForwardArtifact artifact;
        internal PreviewCurrentUrpForwardFamily(PreviewCurrentUrpForwardArtifact artifact) { this.artifact = artifact; }

        /// <summary>Resolves one actual Material loaded from this derivative without changing any source Material keyword.</summary>
        /// <param name="source">Borrowed native Material from the exact derivative member.</param>
        /// <param name="ownerPathId">Original unchanged Material PathID.</param>
        /// <param name="getter">The derivative member's owning getter; retain through registration drain.</param>
        /// <returns>The explicit current-forward pass set, for RegisterCurrentUrpForwardPreview.</returns>
        /// <remarks>Only recognized engine selectors are selected on the private draw copy. Authored feature states remain guarded.
        /// Current SH uses ambient or actual classic interpolation; additional affecting Lights, Mixed/lightmaps/LPPV reject.</remarks>
        public PreviewMaterialPassSet Resolve(Material source, long ownerPathId, Func<long, Object> getter)
        {
            if (!source || !source.shader || getter == null || getter(ownerPathId) != source || getter(artifact.Report.ShaderPathId) != source.shader || !(getter(artifact.PrivateShaderPathId) is Shader))
                throw new ArgumentException("Current forward requires the exact loaded derivative Material and Shader getter.");
            return PreviewMonoShaderContract.ReadCurrentUrpForward(artifact, source, ownerPathId, getter);
        }

        internal PreviewMaterialPassSet ResolvePreparedGraph(Material source, PreparedBundleSource graph,
            PreparedMaterialSourceOwner owner, Func<string, long, Object> getObject, bool transparentStock)
        {
            if (graph?.Graph == null || owner == null || getObject == null
                || !graph.NativeMaterialOwners(artifact.Report).Any(candidate => ReferenceEquals(candidate, owner)))
                throw new ArgumentException("Current-forward graph resolution requires its exact retained Material owner.");
            Object GetMaterial(long id) => getObject(owner.Material.MemberId, id);
            Object GetShader(long id) => getObject(owner.Shader.MemberId, id);
            if (!source || !source.shader || GetMaterial(owner.Material.PathId) != source
                || GetShader(artifact.Report.ShaderPathId) != source.shader || !(GetShader(artifact.PrivateShaderPathId) is Shader))
                throw new ArgumentException("Current-forward graph Material and Shader getters disagree with their independent exact owners.");
            return PreviewMonoShaderContract.ReadCurrentUrpForward(artifact, source, owner.Material.PathId, GetMaterial,
                transparentStock, GetShader, owner);
        }

        /// <summary>Opts one exact unshadowed premultiplied Material into the real stock transparent submission.</summary>
        /// <param name="source">Exact borrowed native source Material.</param>
        /// <param name="ownerPathId">Unchanged serialized Material identity.</param>
        /// <param name="getter">Exact loaded source/private object getter retained through drain.</param>
        /// <returns>The explicit stock-transparent role for the shared prepared owned-root service.</returns>
        /// <remarks>Static MeshRenderer only. Authored queue, alpha, blend, depth and features remain unchanged.
        /// Unproved manual-transparent compositions and interposed native pass schedules reject; whole-report admission remains strict.</remarks>
        public PreviewMaterialPassSet ResolveTransparentStock(Material source, long ownerPathId, Func<long, Object> getter)
        {
            if (!source || !source.shader || getter == null || getter(ownerPathId) != source
                || getter(artifact.Report.ShaderPathId) != source.shader || !(getter(artifact.PrivateShaderPathId) is Shader))
                throw new ArgumentException("Transparent current forward requires its exact loaded Material/Shader getter.");
            return PreviewMonoShaderContract.ReadCurrentUrpForward(artifact, source, ownerPathId, getter, transparentStock: true);
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewCurrentUrpForwardProfile CurrentUrpForward;
        internal PreviewMonoShaderContract ForRetainedCurrent(RetainedCurrentMaterialUse use, Camera camera, bool mono, PreviewMaterialColorCopy color)
        {
            var result = color == null ? (PreviewMonoShaderContract)MemberwiseClone() : WithNativeMaterialColorCopy(color);
            result.LightMode = PreparedRetainedStockCameraShader.ColorPassTag;
            result.CurrentUrpForward = CurrentUrpForward.ForRetained(result, use, camera, mono);
            result.CurrentUrpForward.Validate(result, null); return result;
        }
        internal int CurrentForwardVertex;
        internal static readonly HashSet<string> CurrentUrpForwardEngineSelectors = new HashSet<string>(new[] {
            "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "SHADOWS_SCREEN", "LIGHTPROBE_SH", "VERTEXLIGHT_ON"
        }, StringComparer.Ordinal);

        internal static PreviewMaterialPassSet ReadCurrentUrpForward(PreviewCurrentUrpForwardArtifact artifact, Material source,
            long ownerPathId, Func<long, Object> getter, bool transparentStock = false,
            Func<long, Object> shaderGetter = null, PreparedMaterialSourceOwner graphOwner = null)
        {
            AssetsManager manager = null;
            try
            {
                var report = artifact.Report;
                var tree = artifact.PrivateTree;
                AssetTypeValueField owner = null;
                if (graphOwner == null)
                {
                    manager = new AssetsManager();
                    var bundle = artifact.Archive.OpenBundle(manager, "current-forward-family");
                    int member = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(index => bundle.file.GetFileName(index) == report.SerializedFile);
                    var assets = manager.LoadAssetsFileFromBundle(bundle, member, false);
                    tree = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Shader)
                        .Single(info => info.PathId == artifact.PrivateShaderPathId));
                    Require(tree.WriteToByteArray(assets.file.Header.Endianness)
                        .SequenceEqual(artifact.PrivateTree.WriteToByteArray(assets.file.Header.Endianness)),
                        "Current forward private execution projection differs from its complete-tree proof.");
                    owner = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Material).Single(info => info.PathId == ownerPathId));
                    Require(Number(Get(owner, "m_Shader"), "m_FileID") == 0 && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId,
                        "Current forward Material points to another Shader owner.");
                }
                // Graph publication already verified the exact projected tree, and graph resolution
                // has the independently addressed native Material and Shader getters.
                else Require(ReferenceEquals(graphOwner.Report, report) && graphOwner.Material.PathId == ownerPathId,
                    "Current forward lost its qualified graph Material identity.");
                var engineNames = new HashSet<string>(new[] { "_LightColor0", "_WorldSpaceLightPos0", "unity_OcclusionMaskSelector",
                    "_LightShadowData", "unity_ShadowFadeCenterAndType", "unity_ProbeVolumeParams", "unity_ProbeVolumeSH", "_ShadowMapTexture",
                    "_ScreenSpaceShadowmapTexture", "unity_SpecCube0", "unity_SpecCube1", CurrentUrpForwardAdapterProof.FieldName,
                    CurrentUrpForwardAdapterProof.CameraFieldName }, StringComparer.Ordinal);
                if (artifact.Proof.UsesUnshadowedCurrentInputs) engineNames.Add(CurrentUrpForwardAdapterProof.StructuralMainColorFieldName);
                if (artifact.Proof.UsesTypedMonoInputs) engineNames.UnionWith(artifact.Proof.TypedMonoNativeInputs);
                if (artifact.Proof.UsesStructuralUnshadowedInputs) engineNames.Add("unity_StereoEyeIndex");
                if (artifact.Proof.UsesStructuralMaterialUnshadowedInputs)
                    engineNames.UnionWith(artifact.Proof.StructuralMaterialNativeInputs);
                if (artifact.Proof.UsesCurrentBloomFog)
                {
                    engineNames.UnionWith(BloomFogValueNames);
                    engineNames.Add(BloomRatioName);
                    engineNames.Add(BloomEyeName);
                    engineNames.Add(BloomTextureName);
                    engineNames.Add(CurrentUrpForwardAdapterProof.BloomCoordinatesName);
                    engineNames.Add(CurrentUrpForwardAdapterProof.BloomFogFieldName);
                    engineNames.Add("_ProjectionParams");
                }
                if (artifact.Proof.UsesCurrentBloomOrtho)
                {
                    engineNames.Add(CurrentUrpForwardAdapterProof.OrthoParamsName);
                    engineNames.Add(CurrentUrpForwardAdapterProof.BloomOrthoFieldName);
                }
                Require(!artifact.SourceShaderProperties.Any(engineNames.Contains),
                    "Current forward cannot replace an authored engine-semantic Shader property.");
                if (graphOwner != null)
                    Require(!graphOwner.HasAnySavedProperty(engineNames),
                        "Current forward cannot replace an authored engine-semantic Material assignment, including zero/null.");
                else foreach(var bank in Get(owner,"m_SavedProperties").Children.Where(field => new[]{"m_Floats","m_Colors","m_TexEnvs","m_Ints"}.Contains(field.FieldName)))
                    Require(!Items(Get(owner,"m_SavedProperties"),bank.FieldName).Any(value => engineNames.Contains(Get(value,"first").AsString)),
                        "Current forward cannot replace an authored engine-semantic Material assignment, including zero/null.");
                var domain = artifact.SourceKeywordDomain;
                var authored = domain.Where(key => !CurrentUrpForwardEngineSelectors.Contains(key)).ToArray();
                var selection = new PreviewMaterialPassSelection(source, authored, new string[0], retainInstancingCapability: true, nativeAuthoredGroups: true);
                var states = selection.States.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                // The typed projection retains only the authored pair without feature keywords.
                // A keyword defined on the source can be absent from both projected stages.
                if (artifact.Proof.UsesTypedMonoInputs)
                    foreach (var state in states)
                        Require(!state.Value, "Typed MONO has no selected variant for this active feature: " + state.Key);
                foreach (string key in domain.Where(CurrentUrpForwardEngineSelectors.Contains)) states[key] = key == "DIRECTIONAL" || key == "LIGHTPROBE_SH"
                    || key == "SHADOWS_SCREEN" && !artifact.Proof.UsesUnshadowedCurrentInputs;
                Require(states.TryGetValue("DIRECTIONAL", out bool directional) && directional
                    && states.TryGetValue("SHADOWS_SCREEN", out bool screen) && screen == !artifact.Proof.UsesUnshadowedCurrentInputs
                    && states.TryGetValue("LIGHTPROBE_SH", out bool sh) && sh,
                    "Current forward has no complete authentic directional/current-shadow-policy/current-SH engine cohort.");
                foreach (string dispatch in new[] { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON", "SHADOWS_SHADOWMASK", "LIGHTMAP_SHADOW_MIXING" })
                    Require(!states.TryGetValue(dispatch, out bool enabled) || !enabled, "Current forward cannot replace this active source feature: " + dispatch);
                var contract = ReadCurrentForwardProjection(tree, artifact, states);
                contract.StoredMaterialOwners = new[] { ownerPathId };
                // Complete source replay and the exact stored/native owner were checked above.
                // Associate only this reader's typed profile; the public generic owner factory
                // retains its existing capture/depth/default-input qualification rules.
                contract = contract.CopyNativeMaterialOwnerIdentities(source.shader, getter);
                contract.MaterialPassSelection = selection;
                contract.CurrentUrpForward = new PreviewCurrentUrpForwardProfile(artifact, contract, source, ownerPathId, getter, states, transparentStock, shaderGetter);
                return new PreviewMaterialPassSet(source, new[] { contract });
            }
            finally { manager?.UnloadAll(); }
        }
        internal static (IReadOnlyList<string> Properties, IReadOnlyList<string> KeywordDomain, AssetTypeValueField RasterState) ReadCurrentForwardSourceInputs(
            AssetTypeValueField source, AssetTypeValueField projected, int passIndex)
        {
            var form = Get(source, "m_ParsedForm");
            var properties = Items(Get(form, "m_PropInfo"), "m_Props").Select(property => Get(property, "m_Name").AsString).ToArray();
            var pass = Items(Items(form, "m_SubShaders")[0], "m_Passes")[passIndex];
            var names = Items(pass, "m_NameIndices").ToDictionary(item => (long)Number(item, "second"), item => Get(item, "first").AsString);
            bool legacy = UsesLegacyKeywordSchema(projected);
            var records = new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms"));
            var domain = records.SelectMany(record => Keywords(record, names, legacy)).Where(key => key != SupportContract.Keyword
                && key != "STEREO_INSTANCING_ON").Distinct(StringComparer.Ordinal).ToArray();
            return (Array.AsReadOnly(properties), Array.AsReadOnly(domain), Get(pass, "m_State"));
        }
        internal static HashSet<string> ReadCurrentForwardProjectedKeywords(PreviewCurrentUrpForwardArtifact artifact)
        {
            var tree = artifact.PrivateTree;
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single();
            Require(new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                "Current forward private keyword domain has another executable stage.");
            var names = Items(pass, "m_NameIndices").ToDictionary(item => (long)Number(item, "second"), item => Get(item, "first").AsString);
            bool legacy = UsesLegacyKeywordSchema(tree);
            return new HashSet<string>(new[] { "progVertex", "progFragment" }
                .SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms"))
                .SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
        }
        private static PreviewMonoShaderContract ReadCurrentForwardProjection(AssetTypeValueField tree,
            PreviewCurrentUrpForwardArtifact artifact, IReadOnlyDictionary<string, bool> states)
        {
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single();
            var names = Items(pass, "m_NameIndices").ToDictionary(item => (long)Number(item, "second"), item => Get(item, "first").AsString);
            bool legacy = UsesLegacyKeywordSchema(tree);
            var buffers = new Dictionary<string, Buffer>(StringComparer.Ordinal); var textures = new Dictionary<string, TextureInput>(StringComparer.Ordinal);
            var channels = new HashSet<int>(); var indices = new List<int>();
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var all = Items(Get(pass, stage), "m_SubPrograms");
                var domain = new HashSet<string>(all.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                var selected = all.Where(record => states.All(state => !domain.Contains(state.Key)
                    || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                Require(selected.Length == 1, "Current forward requires one exact selected stage/tier occurrence.");
                var record = selected.Single(); int index = Number(record, "m_BlobIndex"); indices.Add(index);
                Require(stage == "progVertex" ? artifact.Proof.ContainsVertexProgram(index) : artifact.Proof.ContainsPixelProgram(index),
                    "Current forward selected occurrence is outside its intrinsic derivative proof.");
                var selectors = new HashSet<string>(Keywords(record, names, legacy), StringComparer.Ordinal);
                foreach (var bank in Items(record, "m_ConstantBuffers"))
                {
                    string name = Name(bank, names); int size = Number(bank, "m_Size");
                    Require(size > 0 && size % 16 == 0 && size <= 65536 && Items(bank, "m_StructParams").Count == 0,
                        "Current forward requires bounded flat native banks.");
                    var fields = Items(bank, "m_VectorParams").Select(field => ReadField(field, names, false, name, size, true))
                        .Concat(Items(bank, "m_MatrixParams").Select(field => ReadField(field, names, true, name, size, true))).ToArray();
                    if (!buffers.TryGetValue(name, out var existing)) buffers.Add(name, new Buffer { Name=name, Bytes=size, Fields=fields, RequiredKeywords=selectors });
                    else
                    {
                        var union = existing.Fields.Concat(fields).GroupBy(field => field.Name, StringComparer.Ordinal).Select(group => {
                            Require(group.All(field => field.Key == group.First().Key && field.ArraySize == group.First().ArraySize), "Current forward stage bank fields disagree.");
                            return group.First(); }).ToArray();
                        for (int i=0;i<union.Length;i++) for(int j=i+1;j<union.Length;j++) Require(!FieldRangesOverlap(union[i],union[j]), "Current forward bank fields overlap.");
                        existing.Bytes=Math.Max(existing.Bytes,size); existing.Fields=union;
                    }
                }
                foreach (var input in Items(record,"m_TextureParams"))
                {
                    string name=Name(input,names);int dimension=Number(input,"m_Dim");
                    if(textures.TryGetValue(name,out var existing)) Require(existing.Dimension==dimension,"Current forward texture dimension differs across stages.");
                    else textures.Add(name,new TextureInput{Name=name,Dimension=dimension,RequiredKeywords=selectors});
                }
                if(stage=="progVertex") foreach(var channel in Items(Get(record,"m_Channels"),"m_Channels")) channels.Add(Number(channel,"source"));
            }
            artifact.Proof.ValidateSelection(indices[0],indices[1]);
            return new PreviewMonoShaderContract { Report=artifact.Report, PassIndex=0, PrimaryPassCount=1, CurrentForwardVertex=indices[0],
                CurrentBloomFog=artifact.Proof.UsesCurrentBloomFog, CurrentBloomNeedsFogValues=artifact.Proof.UsesCurrentBloomFog,
                LightMode=artifact.Proof.UsesCurrentBloomFog ? PreviewCurrentUrpForwardArtifact.BloomCameraTag : PreviewCurrentUrpForwardArtifact.CameraTag,
                AuthoredFallback="", SerializedPassTypes=new[]{0},
                AuthoredSubshaderPassCounts=new[]{1}, NativePassLayouts=ReadNativePassLayouts(tree),
                RequiredViewerKeywords=states.Where(pair=>pair.Value).Select(pair=>pair.Key).ToArray(), HasNonInstancedViewer=true,
                Buffers=buffers.Values.ToArray(),Textures=textures.Values.ToArray(),Channels=channels.OrderBy(value=>value).ToArray(),
                DeferredRequirements=new[]{"Explicit current URP camera projection; unchanged source-native and other-role receipts remain held."},
                StateProperties=NamedStateProperties(Get(pass,"m_State")).Distinct(StringComparer.Ordinal).ToArray() };
        }
        // Optional exact selected-stage evidence on a retained private execution tree.
        // Only a channel proved to reach no rasterizer or consumed fragment component
        // can waive an absent mesh attribute; no field value or geometry is created.
        internal static IReadOnlyDictionary<int, PreviewVertexInputLivenessProof.Evidence> ReadCurrentForwardUnconsumedChannels(
            AssetTypeValueField tree, IReadOnlyDictionary<string, bool> states, string sourceVersion)
        {
            if (tree == null || states == null) return null;
            try
            {
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count != 1) return null;
                var passes = Items(subs[0], "m_Passes");
                if (passes.Count != 1) return null;
                var pass = passes[0];
                var names = Items(pass, "m_NameIndices").ToDictionary(item => (long)Number(item, "second"), item => Get(item, "first").AsString);
                bool legacy = UsesLegacyKeywordSchema(tree);
                var selected = new Dictionary<string, AssetTypeValueField[]>(StringComparer.Ordinal);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    var domain = new HashSet<string>(records.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                    var matches = records.Where(record => states.All(state => !domain.Contains(state.Key)
                        || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                    if (matches.Length != 1) return null;
                    selected.Add(stage, matches);
                }
                return PreviewVertexInputLivenessProof.Read(tree, legacy, names, selected, sourceVersion);
            }
            catch (Exception error) when (error is InvalidDataException || error is NotSupportedException
                || error is InvalidOperationException || error is ArgumentException)
            { return null; }
        }
    }

    internal sealed class PreviewCurrentUrpForwardProfile
    {
        private readonly PreviewCurrentUrpForwardArtifact artifact;
        private readonly Material source;
        private readonly Shader shader;
        internal readonly Shader PrivateShader;
        private readonly Shader sourceExecutionShader;
        private readonly PreviewMonoShaderContract monoContract;
        private readonly RetainedCurrentMaterialUse retainedUse;
        private readonly Camera retainedCamera;
        private readonly bool retainedMono;
        internal PreparedMonoCameraRoleBinding MonoCameraRole { get; }
        internal ShaderRuntimeRequirement[] Requirements { get; }
        internal PerObjectData NativePerObjectData { get; }
        internal bool RequiresReflectionInputs => Requirements.Length != 0;
        internal IReadOnlyDictionary<string, bool> States => states;
        internal bool UsesStructuralUnshadowedInputs => artifact.Proof.UsesStructuralUnshadowedInputs;
        internal bool UsesUnshadowedCurrentInputs => artifact.Proof.UsesUnshadowedCurrentInputs;
        internal bool UsesCurrentBloomFog => artifact.Proof.UsesCurrentBloomFog;
        internal bool UsesTypedMonoOrtho => artifact.Proof.UsesTypedMonoOrtho;
        internal bool UsesNativeAudio => artifact.Proof.UsesTypedMonoAudio;
        internal bool AllowsPrimaryDirectionalOnly { get; private set; }
        internal void ApplyLightingPolicy(PreparedShaderInputPolicy policy)
            => AllowsPrimaryDirectionalOnly = artifact.Proof.UsesUnshadowedCurrentInputs
                && policy?.CurrentForwardLighting == CurrentForwardLightingPolicy.AllowPrimaryDirectionalOnly;
        internal bool UsesTransparentStock => transparentPolicy != null;
        private readonly PreviewCurrentTransparentMaterialPolicy transparentPolicy;
        internal uint RenderingLayerMask = PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask;
        internal bool SharedService;
        private Transform sharedOwnedRoot;
        private OwnedRootShaderScope sharedSourceScope;
        internal void CaptureSharedOwnedRoot(Transform root, OwnedRootShaderScope sourceScope)
        {
            if (!root || sourceScope == null || sourceScope.Root != root.gameObject
                || SharedService && (!ReferenceEquals(sharedOwnedRoot, root) || !ReferenceEquals(sharedSourceScope, sourceScope)))
                throw new NotSupportedException("Current forward profile cannot change its exact shared owned-root boundary.");
            sharedOwnedRoot = root; sharedSourceScope = sourceScope; SharedService = true;
        }
        internal Transform RequireSharedOwnedRoot()
        {
            if (!SharedService || !sharedOwnedRoot) throw new NotSupportedException("Current forward shared owned-root boundary was released.");
            return sharedOwnedRoot;
        }
        internal OwnedRootShaderScope RequireSharedSourceScope()
        {
            RequireSharedOwnedRoot();
            if (sharedSourceScope == null || sharedSourceScope.Root.transform != sharedOwnedRoot)
                throw new NotSupportedException("Current forward profile lost its exact shared source scope.");
            return sharedSourceScope;
        }
        private readonly long materialId;
        private readonly int selectedVertex;
        private readonly Func<long, Object> getter, shaderGetter;
        private readonly IReadOnlyDictionary<string, bool> states;
        private readonly HashSet<string> projectedKeywords;
        private readonly PreviewMonoShaderContract capabilityContract;
        private readonly PreviewMaterialPassSelection capabilitySelection;
        private readonly bool retainsStaticSourceInstancing;
        private bool OwnsStaticSourceInstancing(PreviewMonoShaderContract contract)
            => retainsStaticSourceInstancing && ReferenceEquals(contract.MaterialPassSelection, capabilitySelection)
                && (ReferenceEquals(contract, capabilityContract)
                    || contract.PublishedCurrentRendererSlot is PreparedCurrentRendererSlot slot && !slot.Owner.IsSkinned
                        && ReferenceEquals(slot.Source, source) && ReferenceEquals(slot.SourceContract, capabilityContract)
                        && ReferenceEquals(slot.Family.Contracts[0], contract));
        internal bool MatchesStaticSourceInstancing(PreviewMonoShaderContract contract)
            => OwnsStaticSourceInstancing(contract) && ReferenceEquals(contract.CurrentUrpForward, this);
        internal PreviewCurrentUrpForwardProfile(PreviewCurrentUrpForwardArtifact artifact, PreviewMonoShaderContract contract,
            Material source, long materialId, Func<long, Object> getter, IReadOnlyDictionary<string, bool> states, bool transparentStock = false, Func<long, Object> shaderGetter = null)
        {
            this.artifact = artifact; this.source = source; shader = source.shader; this.materialId = materialId; this.getter = getter; this.shaderGetter = shaderGetter ?? getter; this.states = states; selectedVertex=contract.CurrentForwardVertex; PrivateShader = this.shaderGetter(artifact.PrivateShaderPathId) as Shader;
            sourceExecutionShader = PrivateShader;
            projectedKeywords = PreviewMonoShaderContract.ReadCurrentForwardProjectedKeywords(artifact);
            if (transparentStock) transparentPolicy = PreviewCurrentTransparentMaterialPolicy.Read(artifact, contract, source, states);
            capabilityContract = contract; capabilitySelection = contract.MaterialPassSelection;
            // The reader has selected a linked, proof-covered non-object-instanced stage pair.
            // Retain only the source capability; the owned submission remains non-instanced.
            retainsStaticSourceInstancing = !transparentStock && contract.HasNonInstancedViewer
                && capabilitySelection?.RetainsSourceInstancingCapability == true
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing
                    || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal) || buffer.Name == "UnityDrawCallInfo");
            if (contract.PassIndex != 0 || !PreviewMonoBindings.NativeStaticPrefix(contract) || contract.TriangleGeometryStage || contract.Capture != null
                || contract.Buffers.Any(buffer => !new[] { "$Globals", "UnityPerDraw", "UnityPerCamera", "UnityLighting", "UnityProbeVolume",
                    "UnityStereoViewBuffer", "UnityReflectionProbes", CurrentUrpForwardAdapterProof.BufferName, CurrentUrpForwardAdapterProof.CameraBufferName }.Contains(buffer.Name)
                    && !(artifact.Proof.UsesTypedMonoInputs && buffer.Name == "UnityPerFrame")
                    && !(UsesStructuralUnshadowedInputs && buffer.Name == "UnityStereoEyeIndex")
                    && !(artifact.UsesStructuralMaterialUnshadowedInputs && buffer.Name == SupportContract.Camera128))
                || contract.Textures.Any(texture => texture.Name != "unity_SpecCube0" && texture.Name != "unity_SpecCube1"
                    && texture.Name != "unity_ProbeVolumeSH" && texture.Name != "_ScreenSpaceShadowmapTexture"
                    && !(UsesCurrentBloomFog && texture.Name == PreviewMonoShaderContract.BloomTextureName && texture.Dimension == 2)
                    && !(UsesNativeAudio && texture.Name == "_AudioTexture" && texture.Dimension == 2)
                    && !source.HasProperty(texture.Name)))
                throw new NotSupportedException("Current forward requires only its independently replayed native/material/current-engine providers.");
            if (UsesUnshadowedCurrentInputs)
            {
                var lighting = contract.Buffers.Single(bank => bank.Name == "UnityLighting");
                var color = lighting.Fields.Single(field => field.Name == CurrentUrpForwardAdapterProof.StructuralMainColorFieldName);
                var direction = lighting.Fields.SingleOrDefault(field => field.Name == "_WorldSpaceLightPos0");
                if (lighting.Bytes != (UsesCurrentBloomFog ? CurrentUrpForwardAdapterProof.BloomLightingBytes : 768)
                    || color.Offset != 736 || color.Type != 0 || color.Components != 4 || color.Rows != 0 || color.ArraySize != 0
                    || (direction == null ? !artifact.Proof.UsesOriginalSpiUnshadowedInputs && !artifact.Proof.UsesTypedMonoInputs
                        : direction.Offset != 0 || direction.Type != 0 || direction.Components != 4 || direction.Rows != 0 || direction.ArraySize != 0)
                    || contract.Buffers.Any(bank => bank.Name == CurrentUrpForwardAdapterProof.BufferName
                        || !UsesCurrentBloomFog && !UsesTypedMonoOrtho && bank.Name == CurrentUrpForwardAdapterProof.CameraBufferName)
                    || contract.Textures.Any(texture => texture.Name == "_ShadowMapTexture" || texture.Name == "_ScreenSpaceShadowmapTexture"))
                    throw new NotSupportedException("Current forward lost its distinct source-proved unshadowed input ABI.");
                if (UsesCurrentBloomFog)
                {
                    static bool IsVector(PreviewMonoShaderContract.Field field, string name, int offset)
                        => field.Name == name && field.Offset == offset && field.Type == 0 && field.Components == 4
                            && field.Rows == 0 && field.ArraySize == 0;
                    var camera = contract.Buffers.Single(bank => bank.Name == CurrentUrpForwardAdapterProof.CameraBufferName);
                    int textureIndex = PrivateShader ? PrivateShader.FindPropertyIndex(PreviewMonoShaderContract.BloomTextureName) : -1;
                    bool hasOrtho = camera.Fields.Any(field => IsVector(field, CurrentUrpForwardAdapterProof.BloomOrthoFieldName, 32));
                    bool validCameraSize = camera.Bytes == CurrentUrpForwardAdapterProof.BloomCameraWithOrthoBytes
                        || !hasOrtho && camera.Bytes == CurrentUrpForwardAdapterProof.BloomCameraBytes;
                    if (!validCameraSize || camera.Fields.Length != (hasOrtho ? 3 : 2)
                        || !camera.Fields.Any(field => IsVector(field, CurrentUrpForwardAdapterProof.CameraFieldName, 0))
                        || !camera.Fields.Any(field => IsVector(field, CurrentUrpForwardAdapterProof.BloomCoordinatesName, 16))
                        || !lighting.Fields.Any(field => IsVector(field, CurrentUrpForwardAdapterProof.BloomFogFieldName, 768))
                        || textureIndex < 0 || PrivateShader.GetPropertyType(textureIndex) != ShaderPropertyType.Texture
                        || PrivateShader.GetPropertyTextureDimension(textureIndex) != TextureDimension.Tex2D)
                        throw new NotSupportedException("Current forward lost the private bloom/fog inputs.");
                }
                if (UsesStructuralUnshadowedInputs)
                {
                    var eye = contract.Buffers.Single(bank => bank.Name == "UnityStereoEyeIndex");
                    if (eye.Bytes != 16 || eye.Fields.Length != 1 || eye.Fields[0].Name != "unity_StereoEyeIndex" || eye.Fields[0].Type != 1
                        || eye.Fields[0].Offset != 0 || eye.Fields[0].Components != 1 || eye.Fields[0].Rows != 0 || eye.Fields[0].ArraySize != 0)
                        throw new NotSupportedException("Structural current forward lost its source-proved unused singleton-eye declaration.");
                }
                else if (UsesTypedMonoOrtho)
                {
                    var camera = contract.Buffers.Single(bank => bank.Name == CurrentUrpForwardAdapterProof.CameraBufferName);
                    var field = camera.Fields.Single();
                    if (camera.Bytes != CurrentUrpForwardAdapterProof.BloomCameraWithOrthoBytes
                        || field.Name != CurrentUrpForwardAdapterProof.BloomOrthoFieldName || field.Offset != 32
                        || field.Type != 0 || field.Components != 4 || field.Rows != 0 || field.ArraySize != 0)
                        throw new NotSupportedException("Typed MONO lost its private camera orthographic flag.");
                }
                else if (artifact.Proof.UsesMonoStandardUnshadowedInputs)
                {
                    var camera = contract.Buffers.Single(bank => bank.Name == "UnityPerCamera");
                    if (camera.Bytes != 144 || camera.Fields.Length != 1 || camera.Fields[0].Name != "_WorldSpaceCameraPos"
                        || camera.Fields[0].Offset != 64 || camera.Fields[0].Type != 0 || camera.Fields[0].Components != 3
                        || camera.Fields[0].Rows != 0 || camera.Fields[0].ArraySize != 0
                        || contract.Buffers.Any(bank => bank.Name == "UnityStereoEyeIndex"))
                        throw new NotSupportedException("Intrinsic Standard current forward lost its replayed executable-unused original Camera144 declaration.");
                }
            }
            if (artifact.UsesStructuralMaterialUnshadowedInputs)
            {
                var time = contract.Buffers.SingleOrDefault(bank => bank.Name == SupportContract.Camera128);
                if ((time != null) != artifact.UsesStructuralCameraTime)
                    throw new NotSupportedException("Structural Material camera time ownership differs from its proved input set.");
                if (time != null && (time.Bytes != 128 || time.Fields.Length != 1 || time.Fields[0].Name != "_Time"
                    || time.Fields[0].Offset != 0 || time.Fields[0].Type != 0 || time.Fields[0].Components != 4
                    || time.Fields[0].Rows != 0 || time.Fields[0].ArraySize != 0))
                    throw new NotSupportedException("Structural Material current execution requires its exact source-proved Camera128 _Time field.");
            }
            var globals = contract.Buffers.Single(bank=>bank.Name=="$Globals");
            foreach(var field in globals.Fields.Where(field=>field.Name!="_LightColor0"))
            {
                int declaredIndex = shader.FindPropertyIndex(field.Name);
                if (artifact.Proof.UsesTypedMonoInputs && declaredIndex < 0 && field.Components == 1
                    && artifact.Proof.TypedMonoNativeInputs.Contains(field.Name)) continue;
                if ((artifact.Proof.UsesOriginalSpiUnshadowedInputs || artifact.Proof.UsesTypedMonoInputs) && declaredIndex < 0
                    && field.Name.EndsWith(CurrentUrpForwardAdapterProof.GeneratedTextureHdrSuffix, StringComparison.Ordinal))
                {
                    ValidateNativeCubemapHdr(contract, field);
                    continue;
                }
                bool st=field.Name.EndsWith("_ST",StringComparison.Ordinal),texel=field.Name.EndsWith("_TexelSize",StringComparison.Ordinal);
                string property=st?field.Name.Substring(0,field.Name.Length-3):texel?field.Name.Substring(0,field.Name.Length-10):field.Name;
                int index = st || texel ? shader.FindPropertyIndex(property) : declaredIndex;
                if(index < 0||!source.HasProperty(property)||field.Type!=0||field.Rows!=0||field.Count!=1||field.ArraySize!=0
                    || (st||texel) && (field.Components!=4||shader.GetPropertyType(index)!=UnityEngine.Rendering.ShaderPropertyType.Texture))
                    throw new NotSupportedException("Current forward $Globals field has no exact native Material property/intrinsic provider: "+field.Name);
                if (!st && !texel)
                {
                    var type = shader.GetPropertyType(index);
                    bool scalar = type == ShaderPropertyType.Float || type == ShaderPropertyType.Range;
                    bool vector = type == ShaderPropertyType.Color || type == ShaderPropertyType.Vector;
                    // ShaderLab Vector can back a packed float2 or float3 in the original
                    // material bank. Use the verified declaration without widening the write.
                    bool packedVector = (artifact.UsesStructuralMaterialUnshadowedInputs || artifact.Proof.UsesTypedMonoInputs) && type == ShaderPropertyType.Vector
                        && (field.Components == 2 || field.Components == 3);
                    if (!(scalar && field.Components == 1 || vector && field.Components == 4 || packedVector))
                        throw new NotSupportedException("Current forward native Material property shape differs from its consumed field: " + field.Name);
                }
            }
            Requirements = artifact.Proof.CopyReflectionRequirements();
            if (!(Requirements.Length == 0 && artifact.Proof.HasNoReflectionInputs || Requirements.Length == 3))
                throw new InvalidDataException("Current forward lacks complete native reflection bank/two-cube providers.");
            NativePerObjectData = LegacyNativePerDrawServices.ResolvePerObjectData(Requirements);
            Validate(contract, null);
        }

        private void ValidateNativeCubemapHdr(PreviewMonoShaderContract contract, PreviewMonoShaderContract.Field field)
        {
            // Both shaders retain the native material bank and the authored Cube declaration.
            // Unity then supplies the decoder and selects the assigned or default texture.
            string cube = field.Name.Substring(0, field.Name.Length - CurrentUrpForwardAdapterProof.GeneratedTextureHdrSuffix.Length);
            int sourceIndex = shader.FindPropertyIndex(cube);
            int privateIndex = PrivateShader ? PrivateShader.FindPropertyIndex(cube) : -1;
            if (field.Type != 0 || field.Components != 4 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0
                || field.Offset % 16 != 0 || sourceIndex < 0 || privateIndex < 0 || !source.HasProperty(cube)
                || !source.HasProperty(field.Name) || PrivateShader.FindPropertyIndex(field.Name) >= 0
                || shader.GetPropertyType(sourceIndex) != ShaderPropertyType.Texture
                || shader.GetPropertyTextureDimension(sourceIndex) != TextureDimension.Cube
                || !contract.Textures.Any(texture => texture.Name == cube && texture.Dimension == (int)TextureDimension.Cube)
                || !PreviewNativeShaderPropertyMetadata.Read(shader, sourceIndex)
                    .EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(PrivateShader, privateIndex)))
                throw new NotSupportedException("Current forward cubemap HDR requires the same native Material property on both shaders: " + field.Name);
        }

        private PreviewCurrentUrpForwardProfile(PreviewCurrentUrpForwardProfile head, PreviewMonoShaderContract contract,
            PreparedMonoCameraRoleBinding binding)
        {
            artifact = head.artifact; source = head.source; shader = head.shader; materialId = head.materialId; getter = head.getter; shaderGetter = head.shaderGetter;
            states = head.states; selectedVertex = head.selectedVertex; projectedKeywords = head.projectedKeywords;
            Requirements = head.Requirements; NativePerObjectData = head.NativePerObjectData; transparentPolicy = null;
            capabilityContract = contract; capabilitySelection = head.capabilitySelection;
            retainsStaticSourceInstancing = head.retainsStaticSourceInstancing;
            sourceExecutionShader = head.PrivateShader; PrivateShader = binding.MonoShader; MonoCameraRole = binding; monoContract = contract;
            RenderingLayerMask = head.RenderingLayerMask; SharedService = head.SharedService;
            sharedOwnedRoot = head.sharedOwnedRoot; sharedSourceScope = head.sharedSourceScope;
            AllowsPrimaryDirectionalOnly = head.AllowsPrimaryDirectionalOnly;
        }
        internal void RequireMonoSource(PreviewMonoShaderContract contract, PreparedMonoCameraRoleBinding binding)
        {
            if (UsesCurrentBloomFog || MonoCameraRole != null || binding == null || !ReferenceEquals(contract.CurrentUrpForward, this)
                || !ReferenceEquals(binding.HeadRole.Contracts[0], contract) || binding.HeadRole.Source != source || binding.Owner.Source != source
                || binding.Owner.MaterialPathId != materialId || binding.Owner.Shader.OriginalShader != shader
                || binding.Owner.Shader.SourceExecutionShader != PrivateShader
                || !ReferenceEquals(binding.Artifact.SourceRole, artifact) || !ReferenceEquals(binding.Artifact.Report, contract.Report)
                || contract.CurrentForwardVertex != selectedVertex || !source
                || source.enableInstancing && !MatchesStaticSourceInstancing(contract) || source.renderQueue < 0 || source.renderQueue > 2500
                || states.Any(pair => pair.Value && (pair.Key == "INSTANCING_ON" || pair.Key == "PROCEDURAL_INSTANCING_ON" || pair.Key == "DOTS_INSTANCING_ON"
                    || pair.Key == "UNITY_SINGLE_PASS_STEREO" || pair.Key == "STEREO_MULTIVIEW_ON")))
                throw new NotSupportedException("The mono profile needs its exact original current-forward artifact, Material, selected source contract and static opaque policy.");
        }
        internal PreviewCurrentUrpForwardProfile ForMono(PreviewMonoShaderContract contract, PreparedMonoCameraRoleBinding binding)
        {
            var head = PreviewMonoShaderContract.RequirePreparedMonoCameraRole(binding);
            if (!ReferenceEquals(head.CurrentUrpForward, this) || !binding.Camera || ReferenceEquals(contract, head)
                || !ReferenceEquals(contract.CurrentUrpForward, this))
                throw new NotSupportedException("The mono execution profile requires a separate clone of its exact camera-bound head contract.");
            return new PreviewCurrentUrpForwardProfile(this, contract, binding);
        }
        private PreviewCurrentUrpForwardProfile(PreviewCurrentUrpForwardProfile sourceProfile, PreviewMonoShaderContract contract,
            RetainedCurrentMaterialUse use, Camera camera, bool mono)
        {
            artifact = sourceProfile.artifact; source = sourceProfile.source; shader = sourceProfile.shader;
            materialId = sourceProfile.materialId; getter = sourceProfile.getter; shaderGetter = sourceProfile.shaderGetter; states = sourceProfile.states;
            selectedVertex = sourceProfile.selectedVertex; projectedKeywords = sourceProfile.projectedKeywords;
            Requirements = sourceProfile.Requirements; NativePerObjectData = sourceProfile.NativePerObjectData; sourceExecutionShader = sourceProfile.sourceExecutionShader;
            MonoCameraRole = sourceProfile.MonoCameraRole; monoContract = mono ? contract : null;
            retainedUse = use; retainedCamera = camera; retainedMono = mono;
            PrivateShader = mono ? use.MonoShader : use.HeadShader;
            RenderingLayerMask = sourceProfile.RenderingLayerMask;
            AllowsPrimaryDirectionalOnly = sourceProfile.AllowsPrimaryDirectionalOnly;
        }
        internal PreviewCurrentUrpForwardProfile ForRetained(PreviewMonoShaderContract contract, RetainedCurrentMaterialUse use, Camera camera, bool mono)
        {
            if (retainedUse != null || use == null || !camera || !Owns(use.Projection.Head)
                || !ReferenceEquals(contract.CurrentUrpForward, this) || (MonoCameraRole != null) != mono
                || mono && MonoCameraRole.Camera != camera || use.Owner.Source != source)
                throw new NotSupportedException("Retained current execution needs its exact original profile and actual fixed camera role.");
            return new PreviewCurrentUrpForwardProfile(this, contract, use, camera, mono);
        }
        internal bool IsRetainedExecution => retainedUse != null;
        private long ExecutionShaderPathId => retainedUse != null ? (retainedMono ? retainedUse.Projection.MonoPathId : retainedUse.Projection.HeadPathId) : MonoCameraRole?.Artifact.MonoShaderPathId ?? artifact.PrivateShaderPathId;
        private string ExecutionShaderName => retainedUse != null ? (retainedMono ? retainedUse.Projection.MonoName : retainedUse.Projection.HeadName) : MonoCameraRole?.Artifact.MonoShaderName ?? artifact.PrivateShaderName;
        private bool HasOriginalExecutionIdentity()
            => retainedUse != null ? retainedCamera && ReferenceEquals(retainedUse.Projection.Head, artifact)
                && shaderGetter(artifact.PrivateShaderPathId) == sourceExecutionShader
                && (!retainedMono || MonoCameraRole.Camera == retainedCamera
                    && shaderGetter(retainedUse.Projection.Mono.MonoShaderPathId) == MonoCameraRole.Owner.Shader.MonoShader
                    && ReferenceEquals(MonoCameraRole.Artifact, retainedUse.Projection.Mono))
                : MonoCameraRole == null || sourceExecutionShader && sourceExecutionShader.name == artifact.PrivateShaderName
                && shaderGetter(artifact.PrivateShaderPathId) == sourceExecutionShader
                && MonoCameraRole.Owner.Shader.SourceExecutionShader == sourceExecutionShader
                && MonoCameraRole.Owner.Shader.MonoShader == PrivateShader && ReferenceEquals(MonoCameraRole.Artifact.SourceRole, artifact);
        internal void ValidateDepth(PreviewOriginalOpaqueDepthRegistration depth)
        {
            if (MonoCameraRole != null) throw new NotSupportedException("The unshadowed mono profile admits no head stereo shadow-depth receipt.");
            var programs=depth?.Source?.Programs;
            if(programs==null || programs.SourceSubshader!=0 || programs.SourcePass!=artifact.Proof.PassIndex
                || programs.SourceShaderSha256!=artifact.Proof.SourceShaderSha256 || programs.NativeStereo==null
                || artifact.Proof.GetAdaptedProgramIndex(1,programs.SourceVertex)!=selectedVertex)
                throw new NotSupportedException("Current forward receiver needs the exact selected original vertex occurrence and genuine native stereo depth projection.");
        }
        internal void ValidateTransparentPublication(Material copy, bool publishedLiveValue = false) => transparentPolicy?.ValidatePublication(source, copy, publishedLiveValue);
        internal bool Owns(PreviewCurrentUrpForwardArtifact candidate) => ReferenceEquals(artifact,candidate);
        internal static bool RequiresNativeKeyword(string name, bool enabled, bool nativeDefined, ISet<string> projected)
        {
            if (nativeDefined) return true;
            // A false selector with no occurrence in any retained stage cannot choose
            // another private program. Original authored selector guards still apply.
            if (!enabled && !projected.Contains(name)) return false;
            throw new NotSupportedException("Current forward derivative lost a required projected keyword: " + name);
        }
        internal void ValidateRetirementOwnership(PreviewMonoShaderContract contract, Material copy)
        {
            if (!source || !shader || source.shader != shader || getter(materialId) != source || shaderGetter(artifact.Report.ShaderPathId) != shader
                || contract.NativeMaterialOwner(source) != materialId || !PrivateShader || PrivateShader.name != ExecutionShaderName
                || shaderGetter(ExecutionShaderPathId) != PrivateShader || !HasOriginalExecutionIdentity()
                || !copy || copy == source || copy.shader != PrivateShader)
                throw new NotSupportedException("Current forward retirement lost its exact borrowed source/private Material and Shader ownership.");
        }
        internal void InitializePrivateCopy(PreviewMonoShaderContract contract, Material copy)
        {
            if (!copy || copy == source || copy.shader != PrivateShader)
                throw new NotSupportedException("Current forward initialization requires its exact distinct private Shader copy.");
            Validate(contract, null);
            // A Shader transition has its own queue default. The private derivative
            // must carry the exact effective authored source queue, once at creation.
            copy.renderQueue = source.renderQueue;
            Configure(copy);
        }
        internal void Configure(Material copy)
        {
            if (!copy || copy == source || copy.shader != PrivateShader) throw new NotSupportedException("Current forward requires its private exact Shader copy.");
            foreach (var pair in states)
            {
                var keyword = PrivateShader.keywordSpace.FindKeyword(pair.Key);
                if (!RequiresNativeKeyword(pair.Key, pair.Value, keyword.isValid, projectedKeywords)) continue;
                if (!pair.Value && keyword.isOverridable && Shader.IsKeywordEnabled(pair.Key))
                    throw new NotSupportedException("Current forward engine selection conflicts with an active global selector: " + pair.Key);
                copy.SetKeyword(in keyword, pair.Value);
            }
            copy.EnableKeyword(SupportContract.Keyword); copy.EnableKeyword("STEREO_INSTANCING_ON"); copy.enableInstancing = false;
            copy.SetShaderPassEnabled(retainedUse == null
                ? UsesCurrentBloomFog ? PreviewCurrentUrpForwardArtifact.BloomCameraTag : PreviewCurrentUrpForwardArtifact.CameraTag
                : PreparedRetainedStockCameraShader.ColorPassTag, source.GetShaderPassEnabled("ForwardBase"));
        }
        internal void Validate(PreviewMonoShaderContract contract, Material copy)
        {
            if (MonoCameraRole != null && (!ReferenceEquals(contract, monoContract) || !ReferenceEquals(contract.CurrentUrpForward, this)
                || !MonoCameraRole.Camera || !sourceExecutionShader || !sourceExecutionShader.isSupported))
                throw new NotSupportedException("The mono profile lost its exact contract clone, camera or original execution Shader.");
            contract.MaterialPassSelection.Validate(source);
            if (!source || source.shader != shader || !shader || !shader.isSupported || getter(materialId) != source || shaderGetter(artifact.Report.ShaderPathId) != shader
                || contract.NativeMaterialOwner(source) != materialId)
                throw new NotSupportedException("Current forward lost exact stored Material/Shader ownership for Material PathID " + materialId + ".");
            if (source.enableInstancing && !OwnsStaticSourceInstancing(contract))
                throw new NotSupportedException("Current forward source Material '" + source.name + "' (PathID " + materialId
                    + ") has enabled instancing capability; this static role has no source-capability qualification.");
            if (!UsesTransparentStock && (source.renderQueue < 0 || source.renderQueue > 2500))
                throw new NotSupportedException("Current forward source Material '" + source.name + "' (PathID " + materialId
                    + ") selects queue " + source.renderQueue + " outside the static opaque role.");
            if (!PrivateShader || !PrivateShader.isSupported || PrivateShader.name != ExecutionShaderName
                || shaderGetter(ExecutionShaderPathId) != PrivateShader || !HasOriginalExecutionIdentity())
                throw new NotSupportedException("Current forward lost its exact private execution Shader identity for Material PathID " + materialId + ".");
            if (copy && (copy.shader != PrivateShader || copy == source || copy.enableInstancing))
                throw new NotSupportedException("Current forward lost its separate non-instanced submission Material for Material PathID " + materialId + ".");
            transparentPolicy?.Validate(source, copy);
            foreach (string name in new[] { "$Globals", "UnityPerDraw", "UnityPerCamera", "UnityLighting", "UnityStereoGlobals", "UnityStereoViewBuffer", "UnityReflectionProbes", "UnityProbeVolume", CurrentUrpForwardAdapterProof.BufferName, CurrentUrpForwardAdapterProof.CameraBufferName })
                if (!source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Current forward cannot replace a source native buffer override: " + name);
            if (artifact.Proof.UsesTypedMonoInputs && !source.GetConstantBuffer("UnityPerFrame").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Current forward cannot replace an original frame buffer override.");
            if (UsesNativeAudio) PreviewMonoBindings.RequireCurrentAudioTexture();
            if (UsesStructuralUnshadowedInputs && !source.GetConstantBuffer("UnityStereoEyeIndex").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Structural current forward cannot replace an original eye-index buffer override.");
            if (artifact.Proof.UsesMonoStandardUnshadowedInputs)
                foreach (var plan in artifact.Report.RuntimeBufferPlans)
                    if (!source.GetConstantBuffer(plan.BindingName).Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("Intrinsic Standard current forward cannot replace an original alias buffer override: " + plan.BindingName);
            if (copy && MonoCameraRole != null)
            {
                if (copy.renderQueue != source.renderQueue || copy.doubleSidedGI != source.doubleSidedGI
                    || copy.globalIlluminationFlags != source.globalIlluminationFlags)
                    throw new NotSupportedException("The mono copy changed its original queue or Material lighting controls.");
                if (retainedUse == null) MonoCameraRole.Artifact.RequireConfiguredCopy(copy, PrivateShader);
            }
            if (copy) foreach (var pair in states)
            {
                var keyword = PrivateShader.keywordSpace.FindKeyword(pair.Key);
                if (!RequiresNativeKeyword(pair.Key, pair.Value, keyword.isValid, projectedKeywords)) continue;
                if (copy.IsKeywordEnabled(pair.Key) != pair.Value) throw new NotSupportedException("Current forward private engine/artistic selector changed: " + pair.Key);
            }
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["SourceShaderSha256"]=artifact.Proof.SourceShaderSha256,["AdaptedShaderSha256"]=artifact.Proof.AdaptedShaderSha256,
            ["PrivateShaderSha256"]=retainedUse != null ? (retainedMono ? retainedUse.Projection.MonoSha256 : retainedUse.Projection.HeadSha256)
                : MonoCameraRole?.Artifact.Proof.MonoShaderSha256 ?? artifact.PrivateShaderSha256,["SourceMaterialId"]=materialId,
            ["PrivateShaderPathId"]=ExecutionShaderPathId,["SourceObjectsUnchanged"]=true,["CurrentEngineAdapter"]=true,
            ["RetainedStockColorProjection"]=retainedUse != null,["HeadPrivateShaderSha256"]=artifact.PrivateShaderSha256,["MonoCameraId"]=MonoCameraRole != null && MonoCameraRole.Camera ? MonoCameraRole.Camera.GetInstanceID() : 0,
            ["StaticSourceInstancingCapabilityRetained"]=MatchesStaticSourceInstancing(capabilityContract),
            ["UsesStructuralUnshadowedInputs"]=UsesStructuralUnshadowedInputs,["UsesUnshadowedCurrentInputs"]=UsesUnshadowedCurrentInputs,
            ["UsesTypedMonoInputs"]=artifact.Proof.UsesTypedMonoInputs,
            ["UsesMonoStandardUnshadowedInputs"]=artifact.Proof.UsesMonoStandardUnshadowedInputs,
            ["TransparentStockPolicy"]=transparentPolicy?.Diagnostics(),
            ["ReportedOriginalShaderSha256"]=artifact.Proof.ReportedOriginalShaderSha256,
            ["ReconstructedIntrinsicSourceSha256"]=artifact.Proof.ReconstructedIntrinsicSourceSha256 };
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        /// <summary>Registers explicitly adapted current-URP forward Material families on the attached paired camera.</summary>
        /// <param name="root">Borrowed original static clone, retained through registration release.</param>
        /// <param name="materials">Exact derivative-owned Materials resolved by PreviewCurrentUrpForwardFamily.</param>
        /// <returns>A registration using the separately qualified current-forward native renderer-list role.</returns>
        /// <remarks>Requires explicit diagnostic/native inputs and the current paired camera. Registration must drain before derivative assets/providers are released.</remarks>
        public PreviewMonoShaderRegistration RegisterCurrentUrpForwardPreview(GameObject root, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materials)
        {
            if (!diagnosticNativeInputs || !IsXrPreview || materials == null || materials.Count == 0
                || materials.Any(pair => pair.Value == null || pair.Value.Source != pair.Key || pair.Value.Contracts.Length != 1
                    || pair.Value.Contracts[0].CurrentUrpForward == null))
                throw new NotSupportedException("Current forward requires explicit resolved derivative-owned Material families and the attached paired native camera.");
            var registration = RegisterWithMaterialCameraPasses(root, new Dictionary<Shader, PreviewMonoShaderContract>(), materials,
                new Dictionary<Shader, ShaderConversionReport>());
            try { CertifyCurrentForwardVisibility(root, registration); return registration; }
            catch { registration.Dispose(); throw; }
        }
    }
}
