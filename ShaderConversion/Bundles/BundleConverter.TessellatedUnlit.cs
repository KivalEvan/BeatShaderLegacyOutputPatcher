using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using static ShaderConversion.CurrentUrpForwardAdapterProof;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string BloomFogSelector = "ENABLE_BLOOM_FOG";
            private enum TessellatedStage { Fragment, Vertex, Geometry, Hull, Domain }
            private static readonly (string Field, TessellatedStage Stage, int ProgramType)[] TessellatedStages =
            {
                ("progVertex", TessellatedStage.Vertex, 16), ("progHull", TessellatedStage.Hull, 21),
                ("progDomain", TessellatedStage.Domain, 22), ("progGeometry", TessellatedStage.Geometry, 20),
                ("progFragment", TessellatedStage.Fragment, 18)
            };
            private static readonly string[][] TessellatedSpiFeatures = { StereoOnly, InstancedStereo };
            private static readonly string[][] TessellatedBloomFeatures =
            {
                new[] { BloomFogSelector, StereoOnly[0] },
                new[] { BloomFogSelector, InstancedStereo[0], StereoOnly[0] }
            };

            private bool TryRecordTessellatedUnlit(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField sub, List<AssetTypeValueField> passes)
            {
                bool paired = passes.Count == 2;
                if ((paired ? !HasTessellatedCaster(passes[1]) : passes.Count != 1) || Items(Field(sub, "m_Tags"), "tags").Count != 0) return false;
                var form = Field(shader, "m_ParsedForm");
                if (Text(form, "m_FallbackName") != "" || Items(form, "m_Dependencies").Count != 0 ||
                    Items(shader, "m_Dependencies").Count != 0 || ShaderSerializationSchema.NonModifiableTextures(shader).Count != 0)
                    return false;
                var pass = passes[0];
                const int tessellatedGraphicsMask = (1 << 1) | (1 << 2) | (1 << 3) | (1 << 4) | (1 << 5);
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != tessellatedGraphicsMask ||
                    ShaderSerializationSchema.ProceduralInstancing(pass) ||
                    !ShaderSerializationSchema.IsProgramStageEmpty(pass, "progRayTracing")) return false;
                var state = Field(pass, "m_State");
                var tags = Items(Field(state, "m_Tags"), "tags");
                int expectedTags = 2;
                if (paired)
                {
                    if (tags.Any(t => Text(t, "first") == "QUEUE" && Text(t, "second") == "Geometry")) ++expectedTags;
                    if (tags.Any(t => Text(t, "first") == "SHADOWSUPPORT" && Text(t, "second") == "true")) ++expectedTags;
                }
                if (tags.Count != expectedTags ||
                    tags.Count(tag => IsLightMode(tag) && Text(tag, "second").Equals(LegacyMode, StringComparison.OrdinalIgnoreCase)) != 1 ||
                    tags.Count(tag => Text(tag, "first") == "RenderType" && Text(tag, "second") == "Opaque") != 1 ||
                    !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode))
                    return false;
                var blend = Field(state, "rtBlend0");
                if (Field(state, "rtSeparateBlend").AsBool || !Fixed(state, "zTest", 4) || !Fixed(state, "zWrite", 1) ||
                    !Fixed(state, "zClip", 1) || !Fixed(state, "alphaToMask", 0) || !Fixed(state, "offsetFactor", 0) ||
                    !Fixed(state, "offsetUnits", 0) || !Fixed(blend, "srcBlend", 1) || !Fixed(blend, "destBlend", 0) ||
                    !Fixed(blend, "srcBlendAlpha", 1) || !Fixed(blend, "destBlendAlpha", 0) ||
                    !Fixed(blend, "blendOp", 0) || !Fixed(blend, "blendOpAlpha", 0) ||
                    !KeepsStencil(Field(state, "stencilOp")) || !KeepsStencil(Field(state, "stencilOpFront")) ||
                    !KeepsStencil(Field(state, "stencilOpBack"))) return false;

                if (paired)
                {
                    if (!pass["m_HasInstancingVariant"].IsDummy && Field(pass, "m_HasInstancingVariant").AsBool) return false;
                    candidates.Add(id, new Candidate { Shader = shader, Pass = pass, Schema = schema,
                        Route = ForwardRoute.TessellatedUnlit, RequiresRenderer = true, Unlit = true, NeedsPointTopology = true });
                    return true;
                }
                var names = ReadPassNames(pass);
                // Each stage needs the same complete families. Stereo instancing does
                // not imply that the author also compiled ordinary GPU instancing.
                const int stereo = 1, instancing = 2, fog = 4;
                const int plainPair = 1 | (1 << stereo), instancedPair = plainPair << instancing;
                int expected = 0;
                foreach (var stage in TessellatedStages)
                {
                    int selectors = 0;
                    foreach (var row in Items(Field(pass, stage.Field), "m_SubPrograms"))
                    {
                        if (Number(row, "m_GpuProgramType") != stage.ProgramType || Number(row, "m_ShaderHardwareTier") != 3 ||
                            Items(row, "m_LocalKeywordIndices").Count != 0) return false;
                        int variant = 0;
                        foreach (var key in Items(row, "m_GlobalKeywordIndices"))
                        {
                            int bit = ResolveName(names, Number(key)) switch
                            {
                                "STEREO_INSTANCING_ON" => stereo,
                                "INSTANCING_ON" => instancing,
                                BloomFogSelector => fog,
                                _ => 0
                            };
                            if (bit == 0 || (variant & bit) != 0) return false;
                            variant |= bit;
                        }
                        if ((selectors & (1 << variant)) != 0) return false;
                        selectors |= 1 << variant;
                    }
                    if (expected == 0)
                    {
                        expected = plainPair;
                        if ((selectors & instancedPair) != 0) expected |= instancedPair;
                        if ((selectors & (plainPair << fog)) != 0) expected |= expected << fog;
                    }
                    if (selectors != expected) return false;
                }
                candidates.Add(id, new Candidate { Shader = shader, Pass = pass, Schema = schema,
                    Route = ForwardRoute.TessellatedUnlit, RequiresRenderer = true, Unlit = true,
                    HasAuthoredInstancing = (expected & instancedPair) != 0,
                    NativeBloom = (expected & (plainPair << fog)) != 0 });
                return true;
            }

            internal bool CanComposeTessellation(long id, AssetTypeValueField repaired)
            {
                if (!candidates.TryGetValue(id, out var c) || !c.NeedsPointTopology || !HasOwner(c)) return false;
                // The repair reports a shader-wide count. A changed shadow caster alone
                // does not authorize a new color pass.
                var before = Items(Field(c.Pass, "progHull"), "m_SubPrograms");
                var sub = Items(Field(repaired, "m_ParsedForm"), "m_SubShaders")[0];
                var after = Items(Field(Items(sub, "m_Passes")[0], "progHull"), "m_SubPrograms");
                RequirePreserved(before.Count == after.Count, "Topology repair changed hull selectors");
                var names = ReadPassNames(c.Pass);
                for (int i = 0; i < before.Count; ++i)
                    if (Number(before[i], "m_BlobIndex") != Number(after[i], "m_BlobIndex") &&
                        Items(before[i], "m_GlobalKeywordIndices").Any(k => ResolveName(names, Number(k)) == StereoOnly[0]))
                        return true;
                return false;
            }

            private static bool HasTessellatedCaster(AssetTypeValueField pass)
            {
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 62 ||
                    !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode)) return false;
                var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
                return tags.Count(IsLightMode) == 1 &&
                    Text(tags.Single(IsLightMode), "second").Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase);
            }

            // Lighting keywords can be erased only when the complete stereo records, binding
            // tables and executable envelopes are identical after removing the selector itself.
            private static (AssetTypeValueField Record, UnityProgram Program) ReadInvariantTessellation(
                Candidate candidate, ShaderProgramLayout table, AssetTypeValueField pass, Func<long, string> name,
                string stage, int model)
            {
                AssetTypeValueField first = null;
                UnityProgram selected = null;
                byte[] expected = null;
                foreach (var row in Items(Field(pass, stage), "m_SubPrograms"))
                {
                    Require(Items(row, "m_LocalKeywordIndices").Count == 0, "Tessellated pass has local keywords");
                    var keys = Items(row, "m_GlobalKeywordIndices");
                    int used = 0;
                    foreach (var key in keys)
                    {
                        int bit = name(Number(key)) switch
                        {
                            "STEREO_INSTANCING_ON" => 1, "DIRECTIONAL" => 2, "SHADOWS_SCREEN" => 4,
                            "LIGHTPROBE_SH" => 8, "VERTEXLIGHT_ON" => 16, _ => 0
                        };
                        Require(bit != 0 && (used & bit) == 0, "Unexpected tessellated forward keyword");
                        used |= bit;
                    }
                    if ((used & 1) == 0) continue;
                    Require((used & 2) != 0, "Expected a directional stereo program");
                    var program = ReadProgram(candidate, table, name, row, model);
                    program.Keywords = StereoOnly;
                    SetNumber(Field(row, "m_BlobIndex"), 0);
                    ReplaceArray(Array(Field(row, "m_GlobalKeywordIndices")), keys.Where(key => name(Number(key)) == StereoOnly[0]).ToList());
                    if (first == null)
                    {
                        first = row;
                        selected = program;
                        expected = program.Encode();
                    }
                    else Require(SameProgramField(first, row) && expected.SequenceEqual(program.Encode()),
                        "Tessellated light selectors change a stereo program or binding");
                }
                Require(first != null, "Tessellated forward stage has no stereo program");
                return (first, selected);
            }

            private static bool IsTessellatedUnlitMaterial(AssetTypeValueField material)
                => IsOpaquePairMaterial(material) && Items(material, "disabledShaderPasses").Count == 0 &&
                    (material["m_ShaderKeywords"].IsDummy || Text(material, "m_ShaderKeywords").Length == 0) &&
                    (material["m_ValidKeywords"].IsDummy || Array(Field(material, "m_ValidKeywords")).Children.Count == 0) &&
                    (material["m_InvalidKeywords"].IsDummy || Array(Field(material, "m_InvalidKeywords")).Children.Count == 0) &&
                    !Field(material, "m_SavedProperties").Children.SelectMany(field => Array(field).Children)
                        .Any(property => IsTessellatedNativeInput(Text(property, "first")));

            private static bool IsTessellatedNativeInput(string name)
                => StereoBlitResult.IsBloomFogInput(name) || name is "_Time" or "_ProjectionParams" or "unity_ObjectToWorld" or "unity_WorldToObject" or
                    "unity_StereoMatrixVP" or "unity_StereoWorldSpaceCameraPos" or "unity_BaseInstanceID";

            private void PrepareTessellatedUnlit(Candidate candidate, string version)
            {
                // ComposeStereo has already isolated a repaired pair. A standalone
                // pass still needs its own copy so a failed proof cannot change the source.
                var tree = candidate.NeedsPointTopology ? candidate.Shader : candidate.Shader.Clone();
                var form = Field(tree, "m_ParsedForm");
                var passes = Array(Field(Items(form, "m_SubShaders").Single(), "m_Passes"));
                var pass = passes.Children[0].Clone();
                var table = ShaderProgramLayout.Read(tree, candidate.Schema.EntrySize, version, true);
                var output = table.TargetPrograms.ToList();
                var names = ReadPassNames(pass);
                string Name(long index) => ResolveName(names, index);
                var nameTable = Array(Field(pass, "m_NameIndices"));
                long StereoIndex(string name)
                {
                    if (names.ContainsValue(name)) return names.Single(entry => entry.Value == name).Key;
                    int index = checked((int)names.Keys.Max() + 1);
                    RequireLimit(index <= ushort.MaxValue, "Tessellated shader name-index limit");
                    names.Add(index, name);
                    AppendPair(nameTable, name, index);
                    return index;
                }
                Require(!names.ContainsValue("UnityStereoViewBuffer"), "Tessellated source already owns the current view bank");
                var props = CurrentUrpForwardAdapterProof.IndexOriginalSpiProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                Require(!props.Keys.Any(IsTessellatedNativeInput), "An authored property owns a native tessellated input");
                var admitted = TessellatedStages.ToDictionary(stage => stage.Stage, _ => new List<AssetTypeValueField>());
                bool bloomAvailable = candidate.NativeBloom && allowNativeBloom && !names.ContainsValue(NativeEyeOffsets);
                var features = bloomAvailable ? TessellatedSpiFeatures.Concat(TessellatedBloomFeatures) : TessellatedSpiFeatures;
                foreach (var keys in features)
                {
                    bool bloom = keys.Contains(BloomFogSelector);
                    bool instanced = keys.Contains(InstancedStereo[0]);
                    if (instanced && !candidate.HasAuthoredInstancing) continue;
                    var programs = new Dictionary<TessellatedStage, (UnityProgram Program, OriginalSpiPipelineSourceLayout Layout,
                        AssetTypeValueField Record)>();
                    foreach (var stage in TessellatedStages)
                    {
                        var selected = candidate.NeedsPointTopology
                            ? ReadInvariantTessellation(candidate, table, pass, Name, stage.Field, stage.ProgramType)
                            : ReadStage(candidate, table, pass, keys, Name, stage.Field, stage.ProgramType);
                        var layout = OriginalSpiPipelineSourceLayout.Read(selected.Record, Name, (int)stage.Stage,
                            true, instanced, false, selected.Program.Dxbc);
                        ValidateTessellatedInputs(stage.Stage, layout, selected.Record, Name, props, instanced, bloom, candidate.NeedsPointTopology);
                        programs.Add(stage.Stage, (selected.Program, layout, selected.Record));
                    }
                    var plans = programs.ToDictionary(entry => entry.Key, entry => entry.Value.Layout.Plan);
                    if (bloom || candidate.NeedsPointTopology)
                    {
                        var stageId = bloom ? TessellatedStage.Fragment : TessellatedStage.Hull;
                        var fixedStage = programs[stageId];
                        var plan = fixedStage.Layout.Plan;
                        var camera = Buffer(fixedStage.Layout, "UnityStereoGlobals");
                        var position = camera.Layout.Members.Single().Parameter;
                        var lanes = new int[camera.Layout.ByteSize / RowBytes];
                        lanes[position.ByteOffset / RowBytes] = 7;
                        Require(DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(fixedStage.Program.Dxbc, plan.Stage, camera.Register,
                            lanes, plan.Textures), "Tessellation needs a proven fixed left-eye position");
                        // Preserve the explicitly proved fixed source row while validating its geometry link.
                        plans[stageId] = new OriginalSpiPipelineStagePlan(plan.Stage, true, plan.Buffers, plan.Textures,
                            plan.Samplers, null, System.Array.Empty<StereoRowMapping>(), null);
                    }
                    var linked = D3D11OriginalSpiPipelineSource.ValidateLink(
                        TessellatedStages.Select(stage => programs[stage.Stage].Program.Dxbc).ToArray(),
                        TessellatedStages.Select(stage => plans[stage.Stage]).ToArray(), out _);
                    RequireProgram(linked.RejectionKind, "Tessellated original link: " + string.Join("; ", linked.Diagnostics));
                    if (bloom) PrepareTessellatedBloom(programs, Name, StereoIndex);
                    foreach (var stage in TessellatedStages)
                    {
                        var (program, layout, record) = programs[stage.Stage];
                        if (stage.Stage == TessellatedStage.Geometry || bloom && stage.Stage == TessellatedStage.Fragment ||
                            candidate.NeedsPointTopology && stage.Stage == TessellatedStage.Hull)
                            CurrentUrpForwardAdapterProof.RetargetNativeStereo(program, record, layout, layout.Plan.Stage, Name, StereoIndex);
                        if (candidate.NeedsPointTopology || stage.Stage == TessellatedStage.Geometry || bloom && stage.Stage is TessellatedStage.Fragment or TessellatedStage.Hull)
                        {
                            SetNumber(Field(record, "m_BlobIndex"), output.Count);
                            output.Add(program.Encode());
                        }
                        admitted[stage.Stage].Add(record);
                    }
                }
                foreach (var stage in TessellatedStages)
                    ReplaceArray(Array(Field(Field(pass, stage.Field), "m_SubPrograms")), admitted[stage.Stage]);
                ReplaceArray(nameTable, nameTable.Children.OrderBy(row => Text(row, "first"), StringComparer.Ordinal).ToList());
                Field(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode), "second").AsString = "UniversalForwardOnly";
                passes.Children.Add(pass);
                passes.AsArray = new AssetTypeArrayInfo(passes.Children.Count);
                table.Write(output);
                candidate.Shader = tree;
                candidate.NativeBloom = bloomAvailable;
            }

            private static void PrepareTessellatedBloom(Dictionary<TessellatedStage, (UnityProgram Program,
                OriginalSpiPipelineSourceLayout Layout, AssetTypeValueField Record)> programs, Func<long, string> name, Func<string, long> index)
            {
                var (geometry, gs, _) = programs[TessellatedStage.Geometry];
                var (pixel, ps, _) = programs[TessellatedStage.Fragment];
                var globals = Buffer(gs, "$Globals");
                var camera = Buffer(gs, "UnityPerCamera");
                var ratio = BloomField(globals.Layout, BloomRatioName, 2);
                var offset = BloomField(globals.Layout, BloomEyeName, 1);
                var sign = BloomField(camera.Layout, "_ProjectionParams", 4);
                var texture = ps.Textures.SingleOrDefault(t => t.BindingName == BloomTextureName);
                Require(texture != null && texture.UnityDimension == 2 && texture.SamplerRegister >= 0,
                    "Geometry bloom needs the stock Texture2D and authored sampler");
                int size = globals.Layout.ByteSize;
                Require(size > 0 && size % 16 == 0 && Buffer(programs[TessellatedStage.Hull].Layout, "$Globals").Layout.ByteSize == size &&
                    Buffer(ps, "$Globals").Layout.ByteSize == size, "Geometry bloom requires coherent material groups across the linked stages");
                geometry.Dxbc = D3D11CurrentUrpForwardAdapter.UseNativeGeometryBloomOffsets(geometry.Dxbc,
                    gs.Plan, Word(globals.Register, ratio), Word(globals.Register, ratio, 1), Word(globals.Register, offset),
                    Word(camera.Register, sign), size / 16, out var semantic, out var semanticIndex);
                var pixelPlan = new Original2021StagePlan(ps.Plan.Stage, true, ps.Plan.Buffers, ps.Plan.Textures, ps.Plan.Samplers,
                    ps.Plan.StereoBuffer, ps.Plan.StereoBanks, ps.Plan.BaseBuffer);
                var sample = D3D11ProgramRetargeter.ValidateGeometryBloomFogSample(pixel.Dxbc, pixelPlan, semantic,
                    semanticIndex, texture.Register, texture.SamplerRegister);
                RequireProgram(sample.RejectionKind, "Geometry bloom fragment sample: " + string.Join("; ", sample.Diagnostics));
                foreach (var stage in new[] { TessellatedStage.Hull, TessellatedStage.Geometry, TessellatedStage.Fragment })
                {
                    var (program, _, record) = programs[stage];
                    var group = Items(record, "m_ConstantBuffers").Single(field => name(Number(field, "m_NameIndex")) == "$Globals");
                    var edit = new BufferBindingEdit { SourceName = "$Globals", TargetName = "$Globals", TargetSize = size + 16 };
                    if (stage == TessellatedStage.Geometry)
                    {
                        edit.ParameterOffsets.Add(BloomEyeName, null);
                        edit.AppendedVector = new RuntimeBufferParameter(NativeEyeOffsets, size, 4);
                    }
                    program.Bindings = UnityBindings.Rewrite(program, record, name, new[] { edit }, null);
                    SetNumber(Field(group, "m_Size"), size + 16);
                    if (stage == TessellatedStage.Geometry)
                    {
                        var fields = Items(group, "m_VectorParams");
                        var field = fields.Single(item => name(Number(item, "m_NameIndex")) == BloomEyeName);
                        fields.Remove(field);
                        SetNumber(Field(field, "m_NameIndex"), index(NativeEyeOffsets));
                        SetNumber(Field(field, "m_Index"), size);
                        SetNumber(Field(field, "m_Dim"), 4);
                        fields.Add(field);
                    }
                    UnityBindings.Validate(program, record, name);
                }
            }

            private static void ValidateTessellatedInputs(TessellatedStage stage, OriginalSpiPipelineSourceLayout layout, AssetTypeValueField record,
                Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool instanced, bool bloom, bool paired)
            {
                foreach (var bank in layout.Buffers)
                {
                    var group = bank.Layout;
                    switch (group.SourceBufferName)
                    {
                        case "$Globals":
                            foreach (var member in group.Members)
                            {
                                string field = member.Parameter.Semantic;
                                if (bloom && IsBloomFogField(field))
                                {
                                    Require(stage == TessellatedStage.Geometry && (field == BloomEyeName || field == BloomRatioName) ||
                                        stage == TessellatedStage.Fragment && BloomFogValueNames.Contains(field), "Geometry bloom has an unexpected native field consumer");
                                    BloomField(group, field, field == BloomRatioName ? 2 : 1);
                                }
                                else CurrentUrpForwardAdapterProof.RequireAuthoredField(member.Parameter, properties, true, layout.Textures);
                            }
                            break;
                        case "UnityPerCamera":
                            Require(stage == TessellatedStage.Geometry && group.ByteSize == 128 && group.Members.Count == (bloom || paired ? 2 : 1) &&
                                !properties.ContainsKey("_Time"), "Tessellated wind needs the exact native time bank");
                            Vector(bank, "_Time", 0);
                            if (bloom || paired) Require(BloomField(group, "_ProjectionParams", 4).ByteOffset == 64,
                                "Geometry bloom needs the original native projection-sign field");
                            break;
                        case "UnityPerDraw":
                            Require(!instanced && !properties.ContainsKey("unity_ObjectToWorld") &&
                                (stage == TessellatedStage.Geometry || paired && stage == TessellatedStage.Hull) &&
                                group.Members.Count == (paired && stage == TessellatedStage.Geometry ? 2 : 1) &&
                                group.Members.All(m => m.Parameter.Semantic == "unity_ObjectToWorld" ||
                                    paired && stage == TessellatedStage.Geometry && m.Parameter.Semantic == "unity_WorldToObject"),
                                "Tessellated geometry needs the original object matrix");
                            LegacyNativePerDrawProfiles.Create(Items(record, "m_ConstantBuffers")
                                .Single(field => name(Number(field, "m_NameIndex")) == group.SourceBufferName), name);
                            break;
                        case "UnityStereoGlobals":
                            Require((stage == TessellatedStage.Geometry && group.Members.Count == 2 && group.Members.Any(member =>
                                member.Parameter.Semantic == "unity_StereoMatrixVP") || (stage == TessellatedStage.Fragment && bloom ||
                                    stage == TessellatedStage.Hull && paired) && group.Members.Count == 1) &&
                                group.Members.Any(member => member.Parameter.Semantic == "unity_StereoWorldSpaceCameraPos"),
                                "Tessellated geometry needs the exact paired view positions and VP");
                            break;
                        case "UnityDrawCallInfo":
                            Require(stage == TessellatedStage.Geometry && instanced, "Tessellated instance base belongs to geometry");
                            break;
                        default:
                            throw new UnsupportedShaderException("Tessellated stage needs an unsupported buffer: " + group.SourceBufferName);
                    }
                }
                if (instanced && stage == TessellatedStage.Geometry)
                    RequireInstances(layout, false);
                else Require(layout.Arrays.Count == 0, "Tessellated stage has another instance owner");
                Require(layout.Textures.All(texture => texture.UnityDimension == 2 &&
                    (stage == TessellatedStage.Fragment && bloom && texture.BindingName == BloomTextureName ||
                    stage == TessellatedStage.Geometry && properties.TryGetValue(texture.BindingName, out var property) &&
                    Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2)),
                    "Tessellated stage needs material-owned Texture2D inputs");
            }
        }
    }
}
