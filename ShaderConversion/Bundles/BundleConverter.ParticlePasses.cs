using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string ProceduralKeyword = "PROCEDURAL_INSTANCING_ON";
            private const string ParticleInstances = "unity_ParticleInstanceData";
            private const string AlphaTest = "_ALPHATEST_ON", AlphaBlend = "_ALPHABLEND_ON";
            private const int BillboardRenderMode = 0, NoParticleBodyRenderMode = 5;
            private enum LitParticleRole { None, BillboardBody, Trail, Emissive }

            private void RecordLitParticleOwner(long id, AssetTypeValueField renderer, bool trailSlot)
            {
                var expected = trailSlot ? LitParticleRole.Trail : LitParticleRole.BillboardBody;
                // Exclude mixed slots and custom streams. A generated trail qualifies
                // only when its renderer draws no particle body of its own.
                if (candidates[id].LitParticle != expected ||
                    Items(renderer, "m_Materials").Count != (trailSlot ? 2 : 1) ||
                    !IsValue("m_RenderMode", trailSlot ? NoParticleBodyRenderMode : BillboardRenderMode) ||
                    !trailSlot && IndexedBillboards && !IsValue("m_UseCustomVertexStreams", 0) ||
                    trailSlot && (!IsValue("m_UseCustomVertexStreams", 0) ||
                        !renderer["m_UseCustomTrailVertexStreams"].IsDummy && !IsValue("m_UseCustomTrailVertexStreams", 0)) ||
                    !IsValue("m_CastShadows", 0) || !IsValue("m_ReceiveShadows", 0) ||
                    !IsValue("m_LightProbeUsage", 0) || !IsValue("m_ReflectionProbeUsage", 0) ||
                    !EmptyPointer("m_ProbeAnchor") || !EmptyPointer("m_LightProbeVolumeOverride"))
                    Exclude(id);
                else
                    RecordRenderer(id, AssetClassID.ParticleSystemRenderer);

                bool IsValue(string field, int value) => RendererValue(renderer, field, value);

                bool EmptyPointer(string field)
                {
                    var pointer = renderer[field];
                    return !pointer.IsDummy && Number(pointer, "m_FileID") == 0 && Number(pointer, "m_PathID") == 0;
                }
            }

            private static bool RendererValue(AssetTypeValueField renderer, string field, int value)
            {
                var setting = renderer[field];
                return !setting.IsDummy && (setting.Value.ValueType == AssetValueType.Bool
                    ? setting.AsBool == (value != 0) : Number(setting) == value);
            }

            private static bool HasBillboardPassFamily(List<AssetTypeValueField> passes, AssetTypeValueField capture,
                bool requireProcedural = false)
            {
                int start = capture == null ? 0 : 1;
                return passes.Count == start + 3 && (start == 0 || passes[0] == capture) &&
                    IsDraw(passes[start], "ShadowCaster") && IsDraw(passes[start + 1], LegacyMode) &&
                    IsDraw(passes[start + 2], "Deferred") &&
                    (!requireProcedural || ShaderSerializationSchema.ProceduralInstancing(passes[start + 1]));

                static bool IsDraw(AssetTypeValueField pass, string mode)
                    => Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 &&
                        Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                            .Any(tag => IsLightMode(tag) && Text(tag, "second").Equals(mode, StringComparison.OrdinalIgnoreCase));
            }

            // A particle shader can have an ordinary mesh owner, and the second
            // slot of a billboard can draw a mesh shader on its generated trail.
            private static bool OwnsOrdinarySurface(Candidate candidate, AssetClassID type, AssetTypeValueField renderer, string slot)
            {
                bool surface = candidate.Route == ForwardRoute.LitSurface;
                if (type == AssetClassID.MeshRenderer)
                    return surface && Items(renderer, "m_Materials").Count == 1;
                if (type != AssetClassID.ParticleSystemRenderer ||
                    !RendererValue(renderer, "m_RenderMode", BillboardRenderMode) ||
                    !RendererValue(renderer, "m_UseCustomVertexStreams", 0) ||
                    renderer["m_ProbeAnchor"].IsDummy || !NullPointer(renderer, "m_ProbeAnchor")) return false;
                int slots = Items(renderer, "m_Materials").Count;
                if (surface && slots == 1) return true;
                // The generated trail and billboard are independent material slots.
                // Only default streams with no shadow or probe inputs qualify here.
                bool standardSlot = surface && slot == "/m_Materials/Array/0" ||
                    (surface || candidate.Route == ForwardRoute.UnshadowedMesh && !candidate.Schema.IsPlayer) &&
                    slot == "/m_Materials/Array/1";
                return slots == 2 && standardSlot &&
                    (renderer["m_UseCustomTrailVertexStreams"].IsDummy || RendererValue(renderer, "m_UseCustomTrailVertexStreams", 0)) &&
                    RendererValue(renderer, "m_CastShadows", 0) && RendererValue(renderer, "m_ReceiveShadows", 0) &&
                    RendererValue(renderer, "m_LightProbeUsage", 0) && RendererValue(renderer, "m_ReflectionProbeUsage", 0);
            }

            private static bool IsTransparentSurface(AssetTypeValueField material)
            {
                if (Number(material, "m_CustomRenderQueue") != TransparentQueue) return false;
                var scalars = Items(Field(material, "m_SavedProperties"), "m_Floats");
                return ScalarEquals(scalars, "_SrcBlend", 5) && ScalarEquals(scalars, "_DstBlend", 10, 1) &&
                    ScalarEquals(scalars, "_BlendOp", 0) && ScalarEquals(scalars, "_ZWrite", 0) &&
                    ScalarEquals(scalars, "_DistortionEnabled", 0);
            }

            private static bool ScalarEquals(List<AssetTypeValueField> values, string name, float expected, float? alternate = null)
            {
                bool found = false;
                foreach (var pair in values)
                {
                    if (Text(pair, "first") != name) continue;
                    float value = Field(pair, "second").AsFloat;
                    if (found || value != expected && value != alternate) return false;
                    found = true;
                }
                return found;
            }

            private static LitParticleRole ReadLitParticleRole(AssetTypeValueField material)
            {
                var legacy = material["m_ShaderKeywords"];
                var valid = material["m_ValidKeywords"];
                if (legacy.IsDummy && valid.IsDummy) return LitParticleRole.None;
                var local = valid.IsDummy ? null : Array(valid).Children;
                bool HasKeyword(string name) => (legacy.IsDummy || legacy.AsString == name) &&
                    (local == null || local.Count == 1 && local[0].AsString == name);
                long queue = Number(material, "m_CustomRenderQueue");
                if (queue == AlphaTestQueue && HasKeyword(AlphaTest)) return LitParticleRole.BillboardBody;
                if (queue == TransparentQueue && HasKeyword(AlphaBlend))
                {
                    var scalars = Items(Field(material, "m_SavedProperties"), "m_Floats");
                    if (Value("_SrcBlend", 5) && Value("_DstBlend", 10) && Value("_BlendOp", 0) && Value("_ZWrite", 0) &&
                        Value("_SoftParticlesEnabled", 0) && Value("_CameraFadingEnabled", 0) && Value("_DistortionEnabled", 0))
                        return LitParticleRole.Trail;

                    bool Value(string field, float expected) => ScalarEquals(scalars, field, expected);
                }
                return LitParticleRole.None;
            }

            private static void QualifyLitTrailInputs(OriginalSpiPipelineSourceLayout vs, UnityProgram pixel,
                OriginalSpiPipelineSourceLayout ps, bool emissive, bool depth)
            {
                const string reflections = "UnityReflectionProbes";
                Require(vs.Textures.Count == 0 && ps.Textures.Count == (emissive ? 5 : 4) + (depth ? 1 : 0) &&
                    ps.Textures.All(texture => texture.BindingName switch
                    {
                        "_MainTex" => texture.UnityDimension == 2,
                        OriginalSpiCaptureCameraAliasProof.DepthTexture => depth && texture.UnityDimension == 5,
                        EmissionMap => emissive && texture.UnityDimension == 2,
                        ProbeTexture => texture.UnityDimension == 3,
                        "unity_SpecCube0" or "unity_SpecCube1" => texture.UnityDimension == 4,
                        _ => false,
                    }), "Lit trail requires the original material and reflection textures without scene capture");
                var bank = Buffer(ps, reflections);
                var profile = LegacyNativePerDrawProfiles.Create(reflections, bank.Layout.ByteSize,
                    bank.Layout.Members.Select(member => member.Parameter));
                Require(DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(pixel.Dxbc, 0, bank.Register,
                    profile.SourceReadableMasks, ps.Plan.Textures), "Lit trail requires executable native reflection reads");
            }

            private OriginalSpiPipelineSourceLayout PrepareBillboardVertex(Candidate candidate, ShaderProgramLayout layout,
                Func<long, string> name, string[] keys, AuthoredSelector authored, int bufferIndex,
                (AssetTypeValueField Record, UnityProgram Program) plain, OriginalSpiPipelineSourceLayout plainLayout,
                UnityProgram pixel, OriginalSpiPipelineSourceLayout pixelLayout,
                out (AssetTypeValueField Record, UnityProgram Program) rewrittenVertex)
            {
                Require(authored != null && (keys == Selector || keys == WithoutProbes),
                    "Billboard vertex lighting needs one authored ordinary directional SPI pair");
                var withLights = keys.Append(VertexLightKeyword).OrderBy(key => key, StringComparer.Ordinal).ToArray();
                var source = ReadStage(candidate, layout, candidate.Pass, withLights, name, "progVertex",
                    (int)plain.Program.ProgramType, authored);
                RequireLightSibling(plain, source, name, sameStage: false);
                var sourceLayout = OriginalSpiPipelineSourceLayout.Read(source.Record, name, 1, true, false, false, source.Program.Dxbc);
                var lighting = Buffer(sourceLayout, Lighting);
                var plainLighting = Buffer(plainLayout, Lighting);
                Require(lighting.Register == plainLighting.Register && lighting.Layout.ByteSize == BufferBytes &&
                    plainLighting.Layout.ByteSize == BufferBytes, "Billboard lighting bank moved or changed extent");
                CheckLink(source.Program, sourceLayout, pixel, pixelLayout);

                var sourceMasks = new int[BufferBytes / RowBytes];
                var targetMasks = new int[BufferBytes / RowBytes];
                var edit = SharedLightEdit(lighting, BufferName);
                AddFourLightMasks(sourceMasks, LegacyLightFirstRow);
                AddFourLightMasks(targetMasks, SharedLightFirstRow);

                var baseFields = lighting.Layout.Members.Where(member => !IsFourLightField(member.Parameter.Semantic)).ToArray();
                Require(baseFields.Length == plainLighting.Layout.Members.Count && baseFields.Length != 0,
                    "Billboard lighting vertex adds an unrelated native field");
                foreach (var member in baseFields)
                {
                    string field = member.Parameter.Semantic;
                    int sh = System.Array.IndexOf(ShFields, field);
                    Require(sh >= 0, "Billboard lighting may retain only split SH outside the packed lights");
                    int row = FirstShRow + sh;
                    Vector(lighting, field, row * RowBytes);
                    Vector(plainLighting, field, row * RowBytes);
                    sourceMasks[row] = targetMasks[row] = 15;
                }
                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(source.Program.Dxbc, 1, lighting.Register, sourceMasks, sourceLayout.Plan.Textures);
                source.Program.Dxbc = D3D11CurrentUrpForwardAdapter.RelocateFourLightRows(source.Program.Dxbc,
                    1, lighting.Register, LegacyLightFirstRow, SharedLightFirstRow, LightPositionFields.Length + SharedLightCount);
                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(source.Program.Dxbc, 1, lighting.Register, targetMasks, sourceLayout.Plan.Textures);

                var replacement = RebindLightSibling(plain, source, name, edit);
                BindLighting(replacement, name, bufferIndex);
                UnityBindings.Validate(source.Program, replacement, name);
                var targetLayout = OriginalSpiPipelineSourceLayout.Read(replacement, name, 1, true, false, false, source.Program.Dxbc);
                CheckLink(source.Program, targetLayout, pixel, pixelLayout);
                var records = Items(Field(candidate.Pass, "progVertex"), "m_SubPrograms");
                records[records.IndexOf(plain.Record)] = replacement;
                rewrittenVertex = (replacement, source.Program);
                return targetLayout;
            }

            private static readonly string[] ParticleStereo = { ProceduralKeyword, "STEREO_INSTANCING_ON" };

            private const int TransparentQueue = 3000;

            internal bool NeedsParticleOwner(long id) => candidates.TryGetValue(id, out var candidate) &&
                candidate.Route is ForwardRoute.MonoTextureParticle or ForwardRoute.DirectionalBillboard or ForwardRoute.LitBillboard;

            internal void RecordParticleOwner(long id, AssetTypeValueField renderer, bool trail)
            {
                if (candidates[id].Route == ForwardRoute.LitBillboard)
                {
                    RecordLitParticleOwner(id, renderer, trail);
                    return;
                }
                var mode = renderer["m_RenderMode"];
                if (mode.IsDummy || Number(mode) != 0 || Items(renderer, "m_Materials").Count > 2 ||
                    candidates[id].Route == ForwardRoute.DirectionalBillboard && (trail || !IsDirectionalBillboard(renderer)))
                    Exclude(id);
                else RecordRenderer(id, AssetClassID.ParticleSystemRenderer);
            }

            private static bool IsPlainParticleMaterial(AssetTypeValueField material, ForwardRoute route)
            {
                var legacy = material["m_ShaderKeywords"];
                var keywords = material["m_ValidKeywords"];
                long queue = Number(material, "m_CustomRenderQueue");
                return (queue == -1 || route == ForwardRoute.MonoTextureParticle && queue == TransparentQueue) &&
                    Items(material, "stringTagMap").Count == 0 &&
                    !Field(material, "m_EnableInstancingVariants").AsBool &&
                    (legacy.IsDummy || Text(material, "m_ShaderKeywords").Length == 0) &&
                    (keywords.IsDummy || Array(keywords).Children.Count == 0);
            }

            private static bool NativeParticleField(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties)
            {
                if (field.Semantic is not ("unity_ParticleUVShiftData" or "unity_ParticleUseMeshColors")) return false;
                int components = field.Semantic == "unity_ParticleUVShiftData" ? 4 : 1;
                Require(!properties.ContainsKey(field.Semantic) && field.NumericType == UnityShaderNumericType.Float32 &&
                    field.ComponentCount == components && field.ArrayCount == 0 && field.MatrixRows == 0,
                    "Particle vertex data must retain its native UV and color bindings");
                return true;
            }

            // A depth/stencil or alpha prepass can take the only default slot,
            // hiding every RGB pass. Reassign the family together in source order.
            private bool TryRecordParticlePasses(long id, AssetTypeValueField shader,
                ShaderSerializationSchema schema, List<AssetTypeValueField> passes)
            {
                if (passes.Count == 0 || passes.Count > ForwardModes.Length) return false;
                bool mono = !HasName(Items(passes[0], "m_NameIndices"), StereoOnly[0]);
                if (mono ? !sharedViewport || !HasParticleTexture(shader) : passes.Count < 2) return false;
                Candidate first = null, last = null;
                for (int i = 0; i < passes.Count; ++i)
                {
                    var pass = passes[i];
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") is not (6 or 14) ||
                        !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Count != 0) return false;
                    var state = Field(pass, "m_State");
                    var mask = Field(Field(state, "rtBlend0"), "colMask");
                    if (Text(mask, "name") is not ("" or "<noninit>")) return false;
                    float channels = Field(mask, "val").AsFloat;
                    if (mono)
                    {
                        if (!IsMonoTextureParticlePass(pass, state, channels)) return false;
                    }
                    else if (i == 0 ? channels is not (0 or 1) : channels is not (14 or 15)) return false;
                    AssetTypeValueField mode = null;
                    foreach (var tag in Items(Field(state, "m_Tags"), "tags"))
                    {
                        if (!IsLightMode(tag)) continue;
                        if (mode != null || !Text(tag, "second").Equals("Always", StringComparison.OrdinalIgnoreCase)) return false;
                        mode = Field(tag, "second");
                    }
                    if (mono && mode == null || first != null && (first.Mode == null) != (mode == null)) return false;
                    var names = Items(pass, "m_NameIndices");
                    if (ShaderSerializationSchema.ProceduralInstancing(pass) || HasName(names, ProceduralKeyword) ||
                        HasName(names, ParticleInstances) || HasName(names, StereoOnly[0]) == mono ||
                        HasName(names, Lighting) && (HasName(names, LightColor) || HasName(names, Direction))) return false;
                    var draw = new Candidate { Shader = shader, Schema = schema, Pass = pass, Mode = mode,
                        Route = mono ? ForwardRoute.MonoTextureParticle : ForwardRoute.OrderedParticle, Unlit = true, TargetMode = ForwardModes[i] };
                    if (first == null) first = draw;
                    else last.Next = draw;
                    last = draw;
                }
                candidates.Add(id, first);
                return true;
            }

            private static void RouteOrderedPasses(Candidate first, string version)
            {
                var layout = ShaderProgramLayout.Read(first.Shader, first.Schema.EntrySize, version, true);
                for (var draw = first; draw != null; draw = draw.Next)
                {
                    var pass = draw.Pass;
                    var names = ReadPassNames(pass);
                    string Name(long index) => ResolveName(names, index);
                    int stages = Number(pass, "m_ProgramMask") == 14 ? 3 : 2;
                    var vertex = IndexAuthoredStages(layout, pass, "progVertex", Name, null, requireStereoCoverage: true);
                    Require(vertex.Count != 0, "Particle pass has no stereo variants");
                    for (int i = 0; i < GraphicsStages.Length; ++i)
                    {
                        string stage = GraphicsStages[i];
                        if (i >= stages)
                        {
                            Require(ShaderSerializationSchema.IsProgramStageEmpty(pass, stage), "Unexpected particle stage");
                            continue;
                        }
                        var records = i == 0 ? vertex : IndexAuthoredStages(layout, pass, stage, Name, null, requireStereoCoverage: true);
                        Require(records.Count == vertex.Count, "Particle stage selector counts disagree");
                        foreach (var pair in vertex)
                        {
                            Require(records.TryGetValue(pair.Key, out var record) && record != null,
                                "Particle stage has no unique matching stereo variant");
                            Require(Number(record, "m_ShaderRequirements") == Number(pair.Value, "m_ShaderRequirements"),
                                "Particle stages require different shader capabilities");
                            int model = i == 0 ? 0 : checked((int)Number(pair.Value, "m_GpuProgramType") + i * 2);
                            if (draw.OrderedMeshPair)
                                Require(Items(record, "m_TextureParams").Count == 0 && Items(record, "m_BufferParams").Count == 0 &&
                                    Items(record, "m_UAVParams").Count == 0, "Opaque pair requires resource-free programs");
                            ReadProgram(draw, layout, Name, record, model);
                        }
                    }
                }
                SetOrderedPassModes(first);
            }

            private static void SetOrderedPassModes(Candidate first)
            {
                for (var draw = first; draw != null; draw = draw.Next)
                {
                    if (draw.TargetMode == null) continue;
                    if (draw.Mode != null) draw.Mode.AsString = draw.TargetMode;
                    else AppendPair(Array(Field(Field(Field(draw.Pass, "m_State"), "m_Tags"), "tags")),
                        "LIGHTMODE", draw.TargetMode);
                }
            }
        }
    }
}
