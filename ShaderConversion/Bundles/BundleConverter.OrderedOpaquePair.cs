using System;
using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private static bool Fixed(AssetTypeValueField owner, string name, float value)
        {
            var field = Field(owner, name);
            return Text(field, "name") is ("" or "<noninit>") && Field(field, "val").AsFloat == value;
        }

        private sealed partial class DirectionalLightingPlan
        {
            private static bool IsOpaquePairMaterial(AssetTypeValueField material)
            {
                long queue = Number(material, "m_CustomRenderQueue");
                return (queue == -1 || queue is >= 2000 and <= 2500) && Items(material, "stringTagMap").Count == 0;
            }

            private static bool PreservesMeshQueue(AssetTypeValueField material)
            {
                // A queue override changes sorting, not the fixed depth-writing state
                // of these two passes. URP schedules both tags in either draw list.
                long queue = Number(material, "m_CustomRenderQueue");
                return (queue == -1 || queue is >= 2000 and <= 5000) && Items(material, "stringTagMap").Count == 0;
            }

            private static bool IsGeometryPairMaterial(AssetTypeValueField material, Candidate pair)
            {
                long queue = Number(material, "m_CustomRenderQueue");
                return (queue == -1 || queue is > 2500 and <= 5000) && Items(material, "stringTagMap").Count == 0 &&
                    (!Field(material, "m_EnableInstancingVariants").AsBool ||
                     pair.Schema.IsPlayer && Field(pair.Pass, "m_HasInstancingVariant").AsBool &&
                     Field(pair.Next.Pass, "m_HasInstancingVariant").AsBool);
            }

            // A front surface and its reverse face are separate BiRP draws. URP
            // selects only the first untagged pass. Preserve their relative order.
            private bool TryRecordMeshPair(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField subShader, List<AssetTypeValueField> passes)
            {
                const int CullOff = 0, CullFront = 1, CullBack = 2;
                if (passes.Count is not (2 or 3)) return false;
                bool geometry = Number(passes[0], "m_ProgramMask") == 14;
                bool packed = schema.IsPlayer;
                if (packed ? !geometry : geometry && passes.Count != 2) return false;
                var form = Field(shader, "m_ParsedForm");
                var tags = Items(Field(subShader, "m_Tags"), "tags");
                if (!MeshTags(tags, requireType: true) || !string.IsNullOrEmpty(Text(form, "m_FallbackName")) ||
                    Items(form, "m_Dependencies").Count != 0 || Items(shader, "m_Dependencies").Count != 0) return false;
                if (passes.Count == 3)
                {
                    var caster = passes[2];
                    if (Number(caster, "m_Type") != 0 ||
                        !caster["m_Tags"].IsDummy && Items(Field(caster, "m_Tags"), "tags").Count != 0) return false;
                    bool shadow = false;
                    foreach (var tag in Items(Field(Field(caster, "m_State"), "m_Tags"), "tags"))
                    {
                        if (!IsLightMode(tag)) continue;
                        if (shadow || !Text(tag, "second").Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) return false;
                        shadow = true;
                    }
                    if (!shadow) return false;
                }

                // A two-sided body can also have a separate, front-culled shell.
                // Packed geometry can draw the shell first without writing depth,
                // then cover it with a separate depth-writing face program.
                int firstCull = packed ? CullFront : CullBack, secondCull = packed ? CullBack : CullFront;
                if (!geometry && passes.Count == 2)
                {
                    var firstState = Field(passes[0], "m_State");
                    if (Fixed(firstState, "culling", CullOff)) firstCull = CullOff;
                    else if (Fixed(firstState, "culling", CullFront)) (firstCull, secondCull) = (CullFront, CullBack);
                }
                if (!IsUnlitSurface(passes[0], firstCull) || !IsUnlitSurface(passes[1], secondCull)) return false;
                if (geometry && !packed && !SharedGeometryPrograms(passes[0], passes[1])) return false;
                var route = packed ? ForwardRoute.PackedGeometryPair :
                    geometry ? ForwardRoute.OrderedGeometry : ForwardRoute.OrderedOpaque;
                candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = passes[0],
                    Unlit = true, Route = route,
                    Next = new Candidate { Shader = shader, Schema = schema, Pass = passes[1],
                        Unlit = true, Route = route, TargetMode = ForwardModes[1] } });
                return true;

                // Unity can repeat the default Geometry queue on the subshader
                // and each pass. A duplicate key or a queue offset is not a default.
                bool MeshTags(List<AssetTypeValueField> tags, bool requireType)
                {
                    bool type = false, queue = false;
                    foreach (var tag in tags)
                    {
                        string key = Text(tag, "first"), value = Text(tag, "second");
                        if (!type && key.Equals("RenderType", StringComparison.OrdinalIgnoreCase) &&
                            (value == "Opaque" || geometry && value == "Transparent"))
                            type = true;
                        else if (!queue && key.Equals("Queue", StringComparison.OrdinalIgnoreCase) &&
                            value == (geometry ? "Transparent" : "Geometry"))
                            queue = true;
                        else return false;
                    }
                    return !requireType || (geometry ? queue && (packed || type) : type);
                }

                bool IsUnlitSurface(AssetTypeValueField pass, int cull)
                {
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != (geometry ? 14 : 6) ||
                        !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Count != 0 ||
                        ShaderSerializationSchema.ProceduralInstancing(pass)) return false;
                    var state = Field(pass, "m_State");
                    var stateTags = Items(Field(state, "m_Tags"), "tags");
                    if (!MeshTags(stateTags, requireType: false) || geometry && !string.IsNullOrEmpty(Text(state, "m_Name"))) return false;
                    if (packed)
                    {
                        if (!IsD3D11Pass(pass, schema)) return false;
                        for (int i = 3; i < GraphicsStages.Length; ++i)
                            foreach (var bucket in Items(Field(pass, GraphicsStages[i]), "m_PlayerSubPrograms"))
                                if (Array(bucket).Children.Count != 0) return false;
                        return !Field(state, "lighting").AsBool && HasFixedMeshState(state, cull, readOnlyDepth: cull == CullFront);
                    }
                    var names = Items(pass, "m_NameIndices");
                    if (!HasName(names, StereoOnly[0]) || HasName(names, Lighting) || HasName(names, LightColor) ||
                        HasName(names, Direction) || HasName(names, ProceduralKeyword) || HasName(names, ParticleInstances)) return false;
                    return HasFixedMeshState(state, cull, alpha: geometry);
                }
            }

            // Preserve the existing player records, including both instancing modes.
            // Match selectors within each draw. The surfaces may use different code.
            private static void RoutePackedGeometryPair(Candidate pair)
            {
                var inspection = Unity2021ShaderSchema.Inspect(pair.Shader);
                var stages = new DxbcOriginalPipelineFormat.Decoded[4];
                var requirements = new long[4];
                for (var draw = pair; draw != null; draw = draw.Next)
                {
                    var pass = draw.Pass;
                    // Slots 0/1 are MONO and SPI. Slots 2/3 are their instanced peers.
                    int expected = Field(pass, "m_HasInstancingVariant").AsBool ? 0b1111 : 0b0011;
                    foreach (var (field, stage) in StaticGeometryStages)
                    {
                        int found = 0;
                        var common = Field(Field(pass, field), "m_CommonParameters");
                        foreach (var variant in inspection.Variants)
                        {
                            if (!ReferenceEquals(common, variant.CommonParameters)) continue;
                            var program = inspection.Programs[variant.ProgramIndex];
                            int key = PackedGeometrySelector(inspection, variant);
                            Require(variant.IsTierIndependent && (expected & (1 << key)) != 0 && (found & (1 << key)) == 0,
                                "Unexpected or ambiguous packed mesh stage");
                            found |= 1 << key;
                            var decoded = DxbcOriginalPipelineFormat.BorrowForValidation(program.Dxbc, stage);
                            Require(program.ProgramType is >= 15 and <= 20, "Expected a D3D11 mesh stage");
                            program.RequireMetadataModel();
                            long features = Number(variant.Record, "m_ShaderRequirements");
                            if (stage == 1)
                            {
                                requirements[key] = features;
                                if ((key & 1) != 0)
                                    RequireMeshSystemValue(decoded.Inputs, DxbcFormat.InstanceId, "SV_InstanceID", true);
                            }
                            else
                            {
                                Require(features == requirements[key], "Packed geometry stage requirements disagree");
                                RequireGeometryLink(stages[key].Outputs, decoded.Inputs, stage == 2);
                            }
                            if (stage == 2)
                                RequireMeshSystemValue(decoded.Outputs, DxbcFormat.RenderTargetArrayIndex,
                                    "SV_RenderTargetArrayIndex", (key & 1) != 0);
                            stages[key] = decoded;
                        }
                        Require(found == expected, "Incomplete packed mesh selector family");
                    }
                }
                AppendPair(Array(Field(Field(Field(pair.Next.Pass, "m_State"), "m_Tags"), "tags")), "LIGHTMODE", pair.Next.TargetMode);
            }

            private static int PackedGeometrySelector(Unity2021ShaderInspection inspection, Unity2021PlayerVariant variant)
            {
                int key = 0;
                foreach (var index in Items(variant.Record, "m_KeywordIndices"))
                {
                    int k = (int)Number(index);
                    Require(inspection.KeywordFlags[k] == 0, "Packed mesh requires global instance selectors");
                    int bit = inspection.KeywordNames[k] switch
                    {
                        "STEREO_INSTANCING_ON" => 1,
                        "INSTANCING_ON" => 2,
                        _ => throw new UnsupportedShaderException("Unsupported packed mesh selector")
                    };
                    Require((key & bit) == 0, "Duplicate packed mesh selector");
                    key |= bit;
                }
                return key;
            }

            private static void RequireMeshSystemValue(DxbcFormat.SignatureElement[] signature, uint systemValue,
                string name, bool expected)
            {
                bool found = false;
                foreach (var item in signature)
                {
                    bool matches = item.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
                    if (item.SystemValue != systemValue && !matches) continue;
                    Require(!found && matches && item.SystemValue == systemValue && item.ComponentType == 1 &&
                        item.SemanticIndex == 0 && item.Mask is 1 or 2 or 4 or 8, "Expected a scalar UInt mesh system value");
                    found = true;
                }
                Require(found == expected, "Packed geometry signature disagrees with stereo selector");
            }

            private static void RequireGeometryLink(DxbcFormat.SignatureElement[] outputs,
                DxbcFormat.SignatureElement[] inputs, bool geometry)
            {
                foreach (var input in inputs)
                {
                    // The input assembler supplies SV_PrimitiveID to the geometry stage.
                    if (geometry && input.SystemValue == 7 && input.Register == uint.MaxValue &&
                        input.Name.Equals("SV_PrimitiveID", StringComparison.OrdinalIgnoreCase)) continue;
                    int matches = 0;
                    foreach (var output in outputs)
                        if (input.Register == output.Register && input.Mask == output.Mask &&
                            input.SystemValue == output.SystemValue && input.ComponentType == output.ComponentType &&
                            input.SemanticIndex == output.SemanticIndex && input.Name.Equals(output.Name, StringComparison.OrdinalIgnoreCase))
                            ++matches;
                    Require(matches == 1, "Packed geometry stage input requires a unique source");
                }
            }

            private static bool SharedGeometryPrograms(AssetTypeValueField a, AssetTypeValueField b)
            {
                for (int stage = 0; stage < 3; ++stage)
                {
                    var left = Items(Field(a, GraphicsStages[stage]), "m_SubPrograms");
                    var right = Items(Field(b, GraphicsStages[stage]), "m_SubPrograms");
                    if (left.Count != 2 || right.Count != 2) return false;
                    for (int i = 0; i < left.Count; ++i)
                    {
                        var record = left[i];
                        if (Number(record, "m_BlobIndex") != Number(right[i], "m_BlobIndex") ||
                            Items(record, "m_TextureParams").Count != 0 || Items(record, "m_BufferParams").Count != 0 ||
                            Items(record, "m_UAVParams").Count != 0) return false;
                    }
                }
                return true;
            }

            // The stereo proof validated both passes against their shared VS/GS/PS
            // programs. Change only the second pass's tag on the repaired copy.
            internal void RouteRepairedGeometryPair(long id, AssetTypeValueField repaired)
            {
                if (!candidates.TryGetValue(id, out var pair) || pair.Route != ForwardRoute.OrderedGeometry || !HasOwner(pair)) return;
                var sub = Items(Field(repaired, "m_ParsedForm"), "m_SubShaders")[0];
                var second = Items(sub, "m_Passes")[1];
                AppendPair(Array(Field(Field(Field(second, "m_State"), "m_Tags"), "tags")), "LIGHTMODE", pair.Next.TargetMode);
                UnlitPasses += 2;
            }

            internal static bool HasFixedMeshState(AssetTypeValueField state, int cull, bool additive = false, bool alpha = false, bool readOnlyDepth = false)
            {
                const int SrcAlpha = 5, OneMinusSrcAlpha = 10;
                return HasFixedBlendState(state, cull, additive || readOnlyDepth ? 0 : 1,
                    alpha ? SrcAlpha : 1, alpha ? OneMinusSrcAlpha : additive ? 1 : 0);
            }

            internal static bool HasFixedBlendState(AssetTypeValueField state, int cull, int writeDepth, int source, int destination)
            {
                const int LessEqual = 4, AllChannels = 15;
                var blend = Field(state, "rtBlend0");
                if (!Fixed(state, "culling", cull) || Field(state, "rtSeparateBlend").AsBool ||
                    !Fixed(state, "alphaToMask", 0) || !Fixed(state, "zTest", LessEqual) || !Fixed(state, "zWrite", writeDepth) ||
                    !Fixed(state, "offsetFactor", 0) || !Fixed(state, "offsetUnits", 0) ||
                    !Fixed(blend, "colMask", AllChannels) || !Fixed(blend, "srcBlend", source) || !Fixed(blend, "destBlend", destination) ||
                    !Fixed(blend, "srcBlendAlpha", source) || !Fixed(blend, "destBlendAlpha", destination) ||
                    !Fixed(blend, "blendOp", 0) || !Fixed(blend, "blendOpAlpha", 0)) return false;
                return KeepsStencil(Field(state, "stencilOp")) && KeepsStencil(Field(state, "stencilOpFront")) &&
                    KeepsStencil(Field(state, "stencilOpBack"));
            }

            internal static bool KeepsStencil(AssetTypeValueField state) => Fixed(state, "comp", 8) &&
                Fixed(state, "pass", 0) && Fixed(state, "fail", 0) && Fixed(state, "zFail", 0);
        }
    }
}
