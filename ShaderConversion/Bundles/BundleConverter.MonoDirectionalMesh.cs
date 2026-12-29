using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using static ShaderConversion.CurrentUrpForwardAdapterProof;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private static readonly string[] MonoMeshRoles = { "ForwardBase", "ForwardAdd", "ShadowCaster" };

            private const int GeometryQueue = 2000, AlphaTestQueue = 2450, LastOpaqueQueue = 2500;
            private int[] lateOpaqueOwners;
            internal const string AbsentLegacyScreenShadow = "_BSLOP_AbsentLegacyScreenShadow";
            internal bool ShadowAliasAvailable { get; set; }
            internal bool NeedsShadowAlias => zeroFadeShadowFallback &&
                candidates.Values.Any(c => c.Route == ForwardRoute.MonoMesh);

            // Include external materials in both checks. Their saved properties can
            // acquire a shader after conversion, and their queue still affects sorting.
            internal void ObserveMonoMeshMaterial(AssetTypeValueField material)
            {
                if (!monoMeshUserGlobals) return;
                if (ShadowAliasAvailable)
                    foreach (var map in Field(material, "m_SavedProperties").Children)
                    {
                        if (map.FieldName is not ("m_TexEnvs" or "m_Floats" or "m_Ints" or "m_Colors")) continue;
                        if (!ShaderFields.Array(map).Children.Any(pair => Text(pair, "first") is AbsentLegacyScreenShadow
                            or AbsentLegacyScreenShadow + "_ST" or AbsentLegacyScreenShadow + "_HDR"
                            or AbsentLegacyScreenShadow + "_TexelSize")) continue;
                        ShadowAliasAvailable = false;
                        break;
                    }
                int queue = (int)Number(material, "m_CustomRenderQueue");
                if (queue is < AlphaTestQueue or > LastOpaqueQueue) return;
                lateOpaqueOwners ??= new int[LastOpaqueQueue - AlphaTestQueue + 1];
                ++lateOpaqueOwners[queue - AlphaTestQueue];
            }

            internal bool NeedsMonoMeshOwner(long id)
                => candidates.TryGetValue(id, out var candidate) && candidate.Route == ForwardRoute.MonoMesh;

            internal void RecordMonoMeshOwner(long id, AssetClassID type, AssetTypeValueField owner, MemberSnapshot member)
            {
                var candidate = candidates[id];
                bool mesh = type == AssetClassID.MeshRenderer;
                bool receive = Number(owner, "m_ReceiveShadows") != 0;
                bool useProbes = mesh && Number(owner, "m_LightProbeUsage") == 1;
                // Materials are indexed before the renderer walk. Blended opaque draws
                // also need a single destination owner with the default sorting policy.
                if (candidate.SingleMonoBase && (!mesh || !HasNoLightmap(owner) ||
                        owner["m_StaticBatchInfo"].IsDummy || Number(Field(owner, "m_StaticBatchInfo"), "subMeshCount") != 0 ||
                        !NullPointer(owner, "m_ProbeAnchor") || !NullPointer(owner, "m_LightProbeVolumeOverride") ||
                        candidate.Renderer && candidate.MonoMeshUsesProbes != useProbes) ||
                    candidate.LateOpaqueQueue != 0 && (!mesh || candidate.Renderer ||
                        Number(owner, "m_SortingLayerID") != 0 || Number(owner, "m_SortingOrder") != 0 ||
                        Number(Field(owner, "m_StaticBatchInfo"), "subMeshCount") != 0) ||
                    candidate.Renderer && (candidate.MonoMeshOwner != mesh || candidate.MonoMeshReceivesShadows != receive) ||
                    (mesh ? !IsMonoMeshOwner(owner, candidate.SingleMonoBase) :
                        !nativeParticlePasses || !IsMonoMeshParticleOwner(owner, member)))
                {
                    Exclude(id);
                    return;
                }
                candidate.MonoMeshCanUseUnshadowedFallback = unshadowedMeshFallback && !candidate.SingleMonoBase &&
                    candidate.LateOpaqueQueue == 0 && mesh && receive && IsUnbakedMesh(owner) &&
                    !owner["m_StaticBatchInfo"].IsDummy && Number(Field(owner, "m_StaticBatchInfo"), "subMeshCount") == 0 &&
                    (!candidate.Renderer || candidate.MonoMeshCanUseUnshadowedFallback);
                candidate.Renderer = true;
                candidate.MonoMeshOwner = mesh;
                candidate.MonoMeshReceivesShadows = receive;
                candidate.MonoMeshUsesProbes = useProbes;
            }

            private static bool IsMonoMeshOwner(AssetTypeValueField renderer, bool independent)
                => (independent || Items(renderer, "m_Materials").Count == 1) && Field(renderer, "m_Enabled").AsBool &&
                    Number(renderer, "m_LightProbeUsage") is 0 or 1 &&
                    Number(Field(renderer, "m_ProbeAnchor"), "m_PathID") == 0 &&
                    Number(Field(renderer, "m_LightProbeVolumeOverride"), "m_PathID") == 0;

            private static bool IsMonoMeshParticleOwner(AssetTypeValueField renderer, MemberSnapshot member)
            {
                if (Number(renderer, "m_RenderMode") != 4 || Items(renderer, "m_Materials").Count != 1 ||
                    !Field(renderer, "m_Enabled").AsBool || Field(renderer, "m_UseCustomVertexStreams").AsBool ||
                    Number(renderer, "m_CastShadows") != 0 || Number(renderer, "m_ReceiveShadows") != 0 ||
                    Number(renderer, "m_LightProbeUsage") != 0 || Number(renderer, "m_ReflectionProbeUsage") != 0) return false;
                foreach (string mesh in new[] { "m_Mesh", "m_Mesh1", "m_Mesh2", "m_Mesh3" })
                {
                    var pointer = Field(renderer, mesh);
                    long id = Number(pointer, "m_PathID");
                    if (Number(pointer, "m_FileID") != 0 ||
                        (id != 0 ? !member.Objects.TryGetValue(id, out var obj) || obj.Type != (int)AssetClassID.Mesh : mesh == "m_Mesh"))
                        return false;
                }
                return true;
            }

            private bool RecordMonoMeshMaterial(Candidate candidate, AssetTypeValueField material)
            {
                int queue = (int)Number(material, "m_CustomRenderQueue");
                if (candidate.SingleMonoBase)
                {
                    // The authored base remains the only draw. Preserve its queue,
                    // including a transparent override, without scheduling companions.
                    if (queue is < -1 or > 5000 || HasEngineMaterialSelector(material)) return false;
                }
                else if (queue != GeometryQueue)
                {
                    if (!monoMeshUserGlobals || candidate.HasMaterial || queue is < AlphaTestQueue or > LastOpaqueQueue ||
                        !IsLateOpaqueBlend(material, candidate.Pass)) return false;
                    candidate.LateOpaqueQueue = queue;
                }
                else if (candidate.LateOpaqueQueue != 0) return false;
                if (Field(material, "m_EnableInstancingVariants").AsBool) return false;
                if (candidate.SingleMonoBase)
                {
                    // A removed GrabPass is a separate pass. Never re-enable a
                    // disabled ForwardBase by changing its LightMode.
                    if (Items(material, "disabledShaderPasses").Any(p =>
                        !string.Equals(p.AsString, "ALWAYS", StringComparison.OrdinalIgnoreCase))) return false;
                }
                else if (Items(material, "disabledShaderPasses").Count != 0 ||
                    !material["m_ShaderKeywords"].IsDummy && Text(material, "m_ShaderKeywords").Length != 0 ||
                    !material["m_ValidKeywords"].IsDummy && Items(material, "m_ValidKeywords").Count != 0 ||
                    !material["m_InvalidKeywords"].IsDummy && Items(material, "m_InvalidKeywords").Count != 0) return false;
                foreach (var map in Field(material, "m_SavedProperties").Children)
                {
                    if (map.FieldName is not ("m_TexEnvs" or "m_Floats" or "m_Ints" or "m_Colors")) continue;
                    foreach (var pair in ShaderFields.Array(map).Children)
                    {
                        string name = Text(pair, "first");
                        if (IsOwnedField(name) || StereoBlitResult.IsBloomFogInput(name)) return false;
                        if (monoMeshUserGlobals || candidate.SingleMonoBase)
                            (candidate.MeshSavedProperties ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
                    }
                }
                return true;
            }

            private static bool IsLateOpaqueBlend(AssetTypeValueField material, AssetTypeValueField pass)
            {
                if (!Items(material, "stringTagMap").Any(pair => Text(pair, "first") == "RenderType" &&
                         Text(pair, "second") == "TransparentCutout")) return false;
                return HasResolvedDepthWritingState(material, pass, alphaBlend: true);
            }

            internal static bool HasResolvedDepthWritingState(AssetTypeValueField material, AssetTypeValueField pass, bool alphaBlend)
            {
                var state = Field(pass, "m_State");
                var blend = Field(state, "rtBlend0");
                var floats = Items(Field(material, "m_SavedProperties"), "m_Floats");
                // Keep only an explicitly material-resolved ordinary pass. No state is
                // overridden and no transparent-list or destination copy is requested.
                const int zero = 0, one = 1, sourceAlpha = 5, inverseSourceAlpha = 10, add = 0, max = 4;
                const int allColorChannels = 15, cullBack = 2, lessEqual = 4, always = 8, keep = 0;
                return !Field(state, "rtSeparateBlend").AsBool &&
                    Value(blend, "srcBlend", alphaBlend ? sourceAlpha : one) &&
                    Value(blend, "destBlend", alphaBlend ? inverseSourceAlpha : zero) &&
                    Value(blend, "srcBlendAlpha", one) && Value(blend, "destBlendAlpha", alphaBlend ? one : zero) &&
                    Value(blend, "blendOp", add) && Value(blend, "blendOpAlpha", alphaBlend ? max : add) &&
                    Value(blend, "colMask", allColorChannels) && Value(state, "zWrite", one) && Value(state, "zTest", lessEqual) &&
                    Value(state, "culling", cullBack) && Value(state, "zClip", one) && Value(state, "alphaToMask", zero) &&
                    Value(state, "offsetFactor", zero) && Value(state, "offsetUnits", zero) &&
                    Stencil("stencilOp") && Stencil("stencilOpFront") && Stencil("stencilOpBack");

                bool Stencil(string key)
                {
                    var stencil = Field(state, key);
                    return Value(stencil, "comp", always) && Value(stencil, "pass", keep) &&
                        Value(stencil, "fail", keep) && Value(stencil, "zFail", keep);
                }

                bool Value(AssetTypeValueField block, string name, int expected)
                {
                    var attribute = Field(block, name);
                    string property = Text(attribute, "name");
                    if (property == "<noninit>") return Field(attribute, "val").AsFloat == expected;
                    bool found = false;
                    foreach (var pair in floats)
                    {
                        if (Text(pair, "first") != property) continue;
                        if (found || Field(pair, "second").AsFloat != expected) return false;
                        found = true;
                    }
                    return found;
                }
            }

            private bool TryRecordMonoMesh(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                IReadOnlyList<AssetTypeValueField> passes, AssetTypeValueField capture)
            {
                int first = capture == null ? 0 : 1;
                bool single = passes.Count == first + 1;
                if (single)
                {
                    if (!nativeVariants || !allowLighting || first != 0 && passes[0] != capture) return false;
                }
                else if (first != 0 || passes.Count != MonoMeshRoles.Length) return false;
                AssetTypeValueField mode = null;
                for (int i = first; i < passes.Count; i++)
                {
                    var pass = passes[i];
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                        ShaderSerializationSchema.ProceduralInstancing(pass) ||
                        GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage)) ||
                        !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode)) return false;
                    var labels = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(IsLightMode).ToArray();
                    if (labels.Length != 1 || !Text(labels[0], "second").Equals(MonoMeshRoles[i - first], StringComparison.OrdinalIgnoreCase)) return false;
                    if (i == first) mode = Field(labels[0], "second");
                    var names = ReadPassNames(pass);
                    if (names.Values.Any(name => name is "STEREO_INSTANCING_ON" or "UNITY_SINGLE_PASS_STEREO" or "STEREO_MULTIVIEW_ON" or
                        "STEREO_CUBEMAP_RENDER_ON" or "ASSET_PIPELINE_COMPATIBILITY" or "INSTANCING_ON" or ProceduralKeyword or
                        ParticleInstances or BufferName or ColorName)) return false;
                    foreach (var stage in GraphicsStages.Take(2))
                    foreach (var row in Items(Field(pass, stage), "m_SubPrograms"))
                        if (Items(row, "m_LocalKeywordIndices").Count != 0 || !single && Items(row, "m_GlobalKeywordIndices")
                            .Any(key => ResolveName(names, Number(key)) != "FOG_LINEAR" &&
                                        !IsSupportedEngineColorSelector(ResolveName(names, Number(key))))) return false;
                }
                candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = passes[first], Mode = mode, TargetMode = CurrentMode,
                    Route = ForwardRoute.MonoMesh, RequiresRenderer = true, SingleMonoBase = single });
                return true;
            }

            private void PrepareMonoMesh(Candidate candidate, string version)
            {
                bool lateOpaque = candidate.LateOpaqueQueue != 0;
                Require(!lateOpaque || lateOpaqueOwners != null && lateOpaqueOwners[candidate.LateOpaqueQueue - AlphaTestQueue] == 1,
                    "A destination blend needs a unique explicit queue owner");
                var tree = candidate.Shader.Clone();
                var form = Field(tree, "m_ParsedForm");
                bool single = candidate.SingleMonoBase;
                if (!single) ShaderDependencyRequirements.RequireStandalone(tree, version);
                // Only the self-contained draw is retagged. A fallback and its
                // serialized references stay intact and are never inlined.
                else Require(Items(form, "m_Dependencies").Count == 0,
                    "Native base requires an independent pass");
                var subshader = Items(form, "m_SubShaders").Single();
                Require(!Items(Field(subshader, "m_Tags"), "tags").Any(tag =>
                    Text(tag, "first").Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase)),
                    "Legacy MONO mesh is reserved for another pipeline");
                var passes = Items(subshader, "m_Passes");
                var pass = single ? passes[passes.Count - 1] : passes[0];
                var properties = CurrentUrpForwardAdapterProof.IndexOriginalSpiProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                Require(!properties.Keys.Any(IsOwnedField), "Directional source property would replace an engine binding");
                var names = ReadPassNames(pass);
                bool bloom = names.ContainsValue(BloomTextureName);
                Require(!bloom || candidate.MonoMeshOwner && allowNativeBloom && !properties.Keys.Any(StereoBlitResult.IsBloomFogInput) &&
                    !ShaderSerializationSchema.NonModifiableTextures(tree).Any(p => StereoBlitResult.IsBloomFogInput(Text(p, "first"))) &&
                    !names.ContainsValue(NativeEyeOffsets), "Current bloom requires the independently supplied stock camera inputs");
                string Name(long index) => ResolveName(names, index);
                long Index(string value)
                {
                    foreach (var entry in names)
                        if (entry.Value == value) return entry.Key;
                    int slot = checked((int)(names.Keys.Max() + 1));
                    RequireLimit(slot <= ushort.MaxValue, "Native MONO mesh name table is full");
                    AppendPair(Array(Field(pass, "m_NameIndices")), value, slot);
                    names.Add(slot, value);
                    return slot;
                }

                const string shadowTexture = "_ShadowMapTexture", shadowBank = "UnityShadows";
                bool nativeShadowFallback = false;
                bool useUnshadowedFallback = false;
                bool nativeUserInputs = monoMeshUserGlobals && candidate.MonoMeshOwner;
                bool keptUserInput = false;
                bool CanPreserveUserInput(string name) => nativeUserInputs && !properties.ContainsKey(name)
                    && candidate.MeshSavedProperties?.Contains(name) != true;
                bool PreserveUnexposedUniform(string name) => CanPreserveUserInput(name) &&
                    (IsUserGlobal(name) && !StereoBlitResult.IsLightVolumeInput(name) ||
                        (nativeShadowFallback || useUnshadowedFallback) && HasAuthoredCubemapHdr(name));
                bool HasAuthoredCubemapHdr(string name)
                    => name.EndsWith("_HDR", StringComparison.Ordinal) &&
                       properties.TryGetValue(name.Substring(0, name.Length - 4), out var texture) &&
                       Number(texture, "m_Type") == 4 && Number(Field(texture, "m_DefTexture"), "m_TexDim") == 4;
                byte[] fragmentProgram = null;
                bool PreserveUnexposedTexture(OriginalSpsSourceTexture texture)
                {
                    string name = texture.BindingName;
                    if (name != LegacyOriginalAudioTextureProfile.Semantic || texture.UnityDimension != 2 ||
                        !CanPreserveUserInput(name) || ShaderSerializationSchema.NonModifiableTextures(tree).Any(pair => Text(pair, "first") == name))
                        return false;
                    try { D3D11OptionalFloatTexture.RequireTexture2D(fragmentProgram, 0, texture.Register); }
                    catch (NotSupportedException e) { throw new UnsupportedShaderException(e.Message); }
                    keptUserInput = true;
                    return true;
                }

                var table = ShaderProgramLayout.Read(tree, candidate.Schema.EntrySize, version);
                Require(!table.IsMixed, "Native MONO meshes need one source platform");
                var programs = table.TargetPrograms;
                if (candidate.MonoMeshCanUseUnshadowedFallback && !bloom && !ShadowAliasAvailable)
                {
                    var rows = Items(Field(pass, "progFragment"), "m_SubPrograms");
                    var shadowed = Select(rows, shadows: true, probes: false);
                    if (HasLegacyScreenShadow(shadowed) && UnownedScreenShadow())
                    {
                        // Keep the authored shadow-free pair when the host cannot
                        // reconstruct the original screen shadow or its fade.
                        useUnshadowedFallback = true;
                    }
                }
                var vertex = PrepareStage(true);
                var fragment = PrepareStage(false);
                fragmentProgram = fragment.Program.Dxbc;
                var sourceLink = D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Proof.Envelope.Dxbc, vertex.Proof.Plan,
                    fragment.Proof.Envelope.Dxbc, fragment.Proof.Plan);
                RequireProgram(sourceLink.RejectionKind, string.Join("; ", sourceLink.Diagnostics));
                if (!bloom && !nativeShadowFallback)
                {
                    var projectionBank = Items(vertex.Proof.Record, "m_ConstantBuffers").SingleOrDefault(bank =>
                        Name(Number(bank, "m_NameIndex")) == "UnityPerCamera" &&
                        Items(bank, "m_VectorParams").Any(field => Name(Number(field, "m_NameIndex")) == "_ProjectionParams"));
                    if (projectionBank != null)
                    {
                        var projection = Items(projectionBank, "m_VectorParams").Single(field => Name(Number(field, "m_NameIndex")) == "_ProjectionParams");
                        int slot = (int)Number(Items(vertex.Proof.Record, "m_ConstantBufferBindings")
                            .Single(binding => Number(binding, "m_NameIndex") == Number(projectionBank, "m_NameIndex")), "m_Index");
                        var unused = D3D11ProgramRetargeter.ValidateUnobservableVertexField(vertex.Proof.Envelope.Dxbc,
                            new[] { fragment.Proof.Envelope.Dxbc }, slot, (int)Number(projection, "m_Index"), 16, out _);
                        RequireProgram(unused.RejectionKind, "Unobserved shadow varying: " + string.Join("; ", unused.Diagnostics));
                    }
                }

                var layout = OriginalSpiPipelineSourceLayout.Read(fragment.Record, Name, 0, true, false, false, fragment.Program.Dxbc);
                if (bloom)
                {
                    PrepareBloomPair(vertex.Record, vertex.Program, fragment.Program, Name, (int)Index(NativeEyeOffsets),
                        NativeViewLayout(vertex, 1), NativeViewLayout(fragment, 0), signedPhysicalEye: true);
                }
                Require(layout.Buffers.All(bank => bank.Layout.SourceBufferName is "$Globals" or Lighting or ProbeVolume or "UnityPerDraw" ||
                    (bloom || nativeUserInputs || single) && bank.Layout.SourceBufferName is "UnityPerCamera" or "UnityStereoViewBuffer" ||
                    nativeUserInputs && bank.Layout.SourceBufferName == "UnityPerFrame" ||
                    nativeShadowFallback && bank.Layout.SourceBufferName == shadowBank ||
                    single && bank.Layout.SourceBufferName is Reflection or "Props") &&
                    layout.Buffers.Where(bank => bank.Layout.SourceBufferName is "$Globals" or "Props").SelectMany(bank => bank.Layout.Members)
                        .All(m => IsSupportedFragmentGlobal(m.Parameter)) &&
                    layout.Textures.All(texture => texture.BindingName == ProbeTexture ||
                        bloom && texture.BindingName == BloomTextureName && texture.UnityDimension == 2 ||
                        ((texture.UnityDimension == 2 || (nativeShadowFallback || useUnshadowedFallback) && texture.UnityDimension == 4) &&
                         properties.TryGetValue(texture.BindingName, out var prop) && Number(prop, "m_Type") == 4 &&
                         Number(Field(prop, "m_DefTexture"), "m_TexDim") == texture.UnityDimension) ||
                        nativeShadowFallback && texture.BindingName == shadowTexture && texture.UnityDimension == 2 ||
                        single && !properties.ContainsKey(texture.BindingName) && LegacyNativePerDrawProfiles.Texture(texture.BindingName, texture.UnityDimension) != null &&
                            layout.Buffers.Any(b => b.Layout.SourceBufferName == Reflection) ||
                        PreserveUnexposedTexture(texture)),
                    "Native lit mesh fragments require authored ordinary textures or qualified native inputs");
                Require(keptUserInput || lateOpaque || !layout.Buffers.Any(buffer => buffer.Layout.SourceBufferName == "UnityPerFrame" ||
                    !bloom && !single && buffer.Layout.SourceBufferName is "UnityPerCamera" or "UnityStereoViewBuffer") &&
                    !layout.Samplers.Any(sampler => sampler.Descriptor != 1 && sampler.Descriptor != 2),
                    "Expanded native mesh fields require an actual unexposed input");
                // A lone ForwardBase can still read the main light. Keep the ambient
                // path separate from a directional-only bank with no probe inputs.
                var bank = layout.Buffers.SingleOrDefault(buffer => buffer.Layout.SourceBufferName == Lighting);
                bool lighting = bank != null;
                Require(!useUnshadowedFallback || lighting, "The authored unshadowed mesh requires a directional source");
                bool directionalBase = single && lighting && bank.Layout.Members.Count == 1 &&
                    bank.Layout.Members[0].Parameter.Semantic == Direction &&
                    !layout.Buffers.Any(buffer => buffer.Layout.SourceBufferName == ProbeVolume) &&
                    !layout.Textures.Any(texture => texture.BindingName == ProbeTexture);
                if (single && !directionalBase)
                {
                    Require(!layout.Buffers.Any(buffer => buffer.Layout.Members.Any(m => m.Parameter.Semantic == LightColor)),
                        "An ambient base cannot supply the main light color");
                    if (PrepareAmbientFragment(fragment.Program, layout, candidate.MonoMeshUsesProbes, false, out _))
                    {
                        RenameLighting(fragment.Program, fragment.Record, Name);
                        BindLighting(fragment.Record, Name, (int)Index(BufferName));
                        candidate.ProbeLighting = true;
                    }
                }
                else if (lighting)
                {
                    var masks = QualifyLightingBank(bank, fragment.Program, layout,
                        layout.Buffers.Any(b => b.Layout.SourceBufferName == ProbeVolume), nativeShadowFallback || useUnshadowedFallback, false);
                    Vector(Buffer(layout, "$Globals"), LightColor);
                    CurrentUrpForwardAdapterProof.MigrateUnshadowedLighting(fragment.Record, fragment.Record, fragment.Program,
                        layout, Name, Index, BufferName, ColorName);
                    BindLighting(fragment.Record, Name, (int)Index(BufferName));
                    masks[ColorRow] = 15;
                    DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(fragment.Program.Dxbc, 0, bank.Register, masks, layout.Plan.Textures);
                }
                else Require(nativeUserInputs && keptUserInput &&
                    !layout.Buffers.Any(buffer => buffer.Layout.SourceBufferName == ProbeVolume ||
                        buffer.Layout.Members.Any(member => member.Parameter.Semantic == LightColor)),
                    "Unlit MONO user-global route excludes residual directional or probe inputs");

                if (nativeShadowFallback)
                {
                    // URP can publish white under the legacy name even with shadows off.
                    // Keep the lookup and sampler, but let Unity resolve the verified
                    // unbound default on the appended fragment only. No global writes.
                    Index(StereoOnly[0]);
                    var texture = Items(fragment.Record, "m_TextureParams").Single(item => Name(Number(item, "m_NameIndex")) == shadowTexture);
                    fragment.Program.Bindings = UnityBindings.RewriteTextureAlias(fragment.Program, fragment.Record, Name,
                        System.Array.Empty<BufferBindingEdit>(), shadowTexture, AbsentLegacyScreenShadow, (int)Number(texture, "m_Index"));
                    SetNumber(Field(texture, "m_NameIndex"), Index(AbsentLegacyScreenShadow));
                    UnityBindings.Validate(fragment.Program, fragment.Record, Name);
                }
                var outputLink = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(vertex.Program.Dxbc, fragment.Program.Dxbc);
                RequireProgram(outputLink.RejectionKind, string.Join("; ", outputLink.Diagnostics));
                Append(vertex, true);
                Append(fragment, false);
                Field(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode), "second").AsString = CurrentMode;
                CommitMonoPrograms(candidate, tree, version, table, programs);
                candidate.NativeBloom = bloom;
                candidate.NativeGlobals = keptUserInput;
                candidate.AuthoredUnshadowedFallback = useUnshadowedFallback;
                candidate.Unlit = !lighting;
                candidate.RepairedEye = true;

                bool IsSupportedFragmentGlobal(RuntimeBufferParameter field)
                {
                    if (field.Semantic == LightColor || bloom && IsNativeBloomScalar(field, 0)) return true;
                    if (properties.TryGetValue(field.Semantic, out var property))
                    {
                        // A Color property may supply just its RGB lanes. The native
                        // field proof already bounded all reads to the declared mask.
                        if (single && Number(property, "m_Type") == 0 && field.NumericType == UnityShaderNumericType.Float32 &&
                            field.MatrixRows == 0 && field.ArrayCount == 0 && field.ComponentCount == 3 && field.ByteOffset % 16 == 0)
                            return true;
                        CurrentUrpForwardAdapterProof.RequireAuthoredField(field, properties, true, layout.Textures);
                        return true;
                    }
                    if (field.NumericType != UnityShaderNumericType.Float32 || field.MatrixRows != 0 || field.ArrayCount != 0 ||
                        field.ComponentCount < 1 || field.ComponentCount > 4 || !PreserveUnexposedUniform(field.Semantic))
                        return false;
                    if (HasAuthoredCubemapHdr(field.Semantic))
                        Require(IsNativeTextureHdr(field, properties, layout.Textures, allowTexture2D: false),
                            "Original cubemap HDR field lacks its native material input");
                    keptUserInput = true;
                    return true;
                }

                OriginalSpiSourceLayout NativeViewLayout((AssetTypeValueField Record, UnityProgram Program, MonoToSpiNativeFieldsRule.Stage Proof) generated, int stage)
                {
                    var raw = OriginalSpiPipelineSourceLayout.Read(generated.Record, Name, stage, true, false, false, generated.Program.Dxbc);
                    var proof = generated.Proof;
                    var plan = new Original2021StagePlan(stage, true, raw.Plan.Buffers, raw.Plan.Textures, raw.Plan.Samplers,
                        proof.Mappings.Count == 0 ? (int?)null : proof.Target,
                        proof.Mappings.Select(mapping => new StereoRowMapping(mapping.Bank.TargetRow, mapping.Bank.Rows * 2, mapping.Bank.TargetRow)), null);
                    return new OriginalSpiSourceLayout { Plan = plan, Buffers = raw.Buffers, Textures = raw.Textures, Samplers = raw.Samplers };
                }

                (AssetTypeValueField Record, UnityProgram Program, MonoToSpiNativeFieldsRule.Stage Proof) PrepareStage(bool isVertex)
                {
                    string stage = isVertex ? "progVertex" : "progFragment";
                    var rows = Items(Field(pass, stage), "m_SubPrograms");
                    bool shadow = candidate.MonoMeshOwner && candidate.MonoMeshReceivesShadows && !useUnshadowedFallback;
                    bool useProbes = single && candidate.MonoMeshUsesProbes;
                    var directional = Select(rows, shadow, useProbes);
                    var program = StereoBlitRule.ReadSelector(directional, isVertex, programs, Name);
                    if (single)
                    {
                        foreach (var row in rows)
                        {
                            var keys = Items(row, "m_GlobalKeywordIndices");
                            Require(keys.Any(k => Name(Number(k)) == "DIRECTIONAL"), "Unqualified mono light mode");
                            if (keys.Any(k => Name(Number(k)) == "LIGHTPROBE_SH") == useProbes && row != directional)
                                RequireEquivalent(row);
                        }
                    }
                    else RequireEquivalent(Select(rows, shadow, true));
                    if (!single && !isVertex && shadow)
                    {
                        // The name can occur only on an inactive sibling. Qualify the
                        // selected program itself before consuming the stronger contract.
                        nativeShadowFallback = ShadowAliasAvailable && !bloom && HasLegacyScreenShadow(directional);
                        if (nativeShadowFallback) program = PreserveLegacyFallback(directional, program);
                        else
                        {
                            RequireEquivalent(Select(rows, false, false));
                            RequireEquivalent(Select(rows, false, true));
                        }
                    }
                    var proof = MonoToSpiNativeFieldsRule.PrepareNativeCohort(directional, program, isVertex, Name, properties,
                        retainUserUniform: nativeUserInputs && !isVertex ? PreserveUnexposedUniform : null);
                    if (single)
                    {
                        foreach (var mapping in proof.Mappings) RequireUnowned(mapping.Target);
                        if (proof.Mappings.Count != 0) RequireUnowned("UnityStereoViewBuffer");
                        // Check the selected engine fields, including texture metadata.
                        // A saved material value must not take ownership of them.
                        foreach (var bank in Items(directional, "m_ConstantBuffers"))
                        {
                            if (Name(Number(bank, "m_NameIndex")) is "$Globals" or "Props")
                            {
                                Require(!isVertex || !Items(bank, "m_VectorParams").Any(field =>
                                    Name(Number(field, "m_NameIndex")) == LightColor),
                                    "Native MONO vertex cannot bind main light color");
                                continue;
                            }
                            foreach (var field in Items(bank, "m_VectorParams").Concat(Items(bank, "m_MatrixParams")))
                                RequireUnowned(Name(Number(field, "m_NameIndex")));
                        }
                        foreach (var texture in Items(directional, "m_TextureParams"))
                        {
                            string key = Name(Number(texture, "m_NameIndex"));
                            if (key == ProbeTexture || LegacyNativePerDrawProfiles.Texture(key, (int)Number(texture, "m_Dim")) != null)
                                RequireUnowned(key);
                        }

                        void RequireUnowned(string key) =>
                            Require(!properties.ContainsKey(key) && candidate.MeshSavedProperties?.Contains(key) != true,
                                "Material overrides a native input: " + key);
                    }
                    if (isVertex)
                        Require(Items(directional, "m_TextureParams").Count == 0 &&
                            Items(directional, "m_ConstantBuffers").All(b =>
                                Name(Number(b, "m_NameIndex")) is "UnityPerCamera" or "UnityPerDraw" or "UnityPerFrame" ||
                                (bloom || single) && Name(Number(b, "m_NameIndex")) == "$Globals") &&
                            !Items(directional, "m_ConstantBuffers").Where(b =>
                                Name(Number(b, "m_NameIndex")) is "UnityPerCamera" or "UnityPerFrame")
                                .SelectMany(b => Items(b, "m_VectorParams").Concat(Items(b, "m_MatrixParams")))
                                .Any(field => !proof.Mappings.Any(mapping => mapping.Field == field) &&
                                    !proof.Eyes.Any(location => location.Row * 16 == Number(field, "m_Index") &&
                                        Name(Number(field, "m_NameIndex")) == "unity_StereoEyeIndex") &&
                                    !(candidate.MonoMeshOwner && Name(Number(field, "m_NameIndex")) == "_ProjectionParams")),
                            "Native MONO mesh vertex needs only stock stereo and object values");
                    var result = directional.Clone();
                    var generated = program.Clone();
                    MonoToSpiNativeFieldsRule.AddNativeCohortMetadata(result, generated, proof, Index);
                    generated.Dxbc = proof.Converted.Program;
                    return (result, generated, proof);

                    void RequireEquivalent(AssetTypeValueField alternative)
                    {
                        var other = StereoBlitRule.ReadSelector(alternative, isVertex, programs, Name);
                        Require(program.Dxbc.SequenceEqual(other.Dxbc) && program.Bindings.SequenceEqual(other.Bindings) &&
                            Number(directional, "m_ShaderHardwareTier") == Number(alternative, "m_ShaderHardwareTier") &&
                            Number(directional, "m_ShaderRequirements") == Number(alternative, "m_ShaderRequirements"),
                            "A shadow or probe variant requires distinct executable or lighting data");
                    }
                }

                AssetTypeValueField Select(List<AssetTypeValueField> rows, bool shadows, bool probes)
                {
                    AssetTypeValueField match = null;
                    foreach (var record in rows)
                    {
                        var keys = Items(record, "m_GlobalKeywordIndices");
                        if (keys.Count != 1 + (shadows ? 1 : 0) + (probes ? 1 : 0)) continue;
                        bool direction = false, screen = false, probe = false;
                        foreach (var key in keys)
                        {
                            switch (Name(Number(key)))
                            {
                                case "DIRECTIONAL": direction = true; break;
                                case "SHADOWS_SCREEN": screen = true; break;
                                case "LIGHTPROBE_SH": probe = true; break;
                            }
                        }
                        if (!direction || screen != shadows || probe != probes) continue;
                        Require(match == null, "Ambiguous fog-free directional selector");
                        match = record;
                    }
                    Require(match != null, "Missing fog-free directional selector");
                    return match;
                }

                bool HasLegacyScreenShadow(AssetTypeValueField record) =>
                    Items(record, "m_TextureParams").Any(tex => Name(Number(tex, "m_NameIndex")) == shadowTexture);

                bool UnownedScreenShadow() => CanPreserveUserInput(shadowTexture) &&
                    !ShaderSerializationSchema.NonModifiableTextures(tree).Any(pair => Text(pair, "first") == shadowTexture);

                UnityProgram PreserveLegacyFallback(AssetTypeValueField record, UnityProgram source)
                {
                    Require(UnownedScreenShadow(), "Legacy fallback texture has another original owner");
                    var raw = OriginalSpiPipelineSourceLayout.Read(record, Name, 0, false, false, false, source.Dxbc);
                    var shadow = Buffer(raw, shadowBank);
                    Require(shadow.Layout.ByteSize == 416 && shadow.Layout.Members.Count == 2,
                        "Legacy fallback lacks its exact shadow fade group");
                    Vector(shadow, "_LightShadowData", 384);
                    Vector(shadow, "unity_ShadowFadeCenterAndType", 400);
                    var texture = raw.Textures.SingleOrDefault(input => input.BindingName == shadowTexture);
                    Require(texture != null && texture.UnityDimension == 2 && texture.SamplerRegister >= 0,
                        "Legacy fallback requires the original direct Texture2D and sampled binding");
                    var modified = source.Clone();
                    modified.Dxbc = D3D11CurrentUrpForwardAdapter.RemoveZeroLegacyShadowFade(source.Dxbc, raw.Plan,
                        Buffer(raw, "UnityPerCamera").Register, Buffer(raw, "UnityPerFrame").Register, shadow.Register,
                        texture.Register, texture.SamplerRegister);
                    return modified;
                }

                void Append((AssetTypeValueField Record, UnityProgram Program, MonoToSpiNativeFieldsRule.Stage Proof) generated, bool isVertex)
                {
                    var row = generated.Record;
                    var keywords = Array(Field(row, "m_GlobalKeywordIndices"));
                    SetSingleNumber(keywords, Index("STEREO_INSTANCING_ON"));
                    generated.Program.Keywords = StereoOnly;
                    SetNumber(Field(row, "m_ShaderRequirements"), Number(row, "m_ShaderRequirements") | 1L << 11 | (isVertex ? 1L << 21 : 0));
                    SetNumber(Field(row, "m_BlobIndex"), programs.Count);
                    programs.Add(generated.Program.Encode());
                    var stage = Array(Field(Field(pass, isVertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                    ReplaceArray(stage, stage.Children.Concat(new[] { row }).ToList());
                    StereoBlitRule.ReadSelector(row, isVertex, programs, Name);
                }
            }
        }
    }
}
