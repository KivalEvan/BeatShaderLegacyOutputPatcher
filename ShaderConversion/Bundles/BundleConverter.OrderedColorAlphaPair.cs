using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            // A color draw followed by an alpha reset needs two distinct stock selectors.
            // Route only a complete ordinary mesh pair in the opaque renderer list.
            private bool TryRecordColorAlphaPair(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField subShader, List<AssetTypeValueField> passes)
            {
                if (passes.Count != 2 || ShaderDependencyRequirements.HasDeclarations(shader) ||
                    ShaderSerializationSchema.NonModifiableTextures(shader).Count != 0 ||
                    !TryLegacyQueue(subShader, out string queue) ||
                    SceneColorPlan.RenderQueue(-1, queue) < 0) return false;

                var color = passes[0];
                var alpha = passes[1];
                var colorState = Field(color, "m_State");
                var alphaState = Field(alpha, "m_State");
                var colorModes = Items(Field(colorState, "m_Tags"), "tags").Where(IsLightMode).ToArray();
                if (colorModes.Length != 1 || !string.Equals(Text(colorModes[0], "second"), LegacyMode, StringComparison.OrdinalIgnoreCase) ||
                    Items(Field(alphaState, "m_Tags"), "tags").Any(IsLightMode) ||
                    !SupportsPairPass(color, colorState) || !SupportsPairPass(alpha, alphaState) ||
                    !Blend(colorState, 15, 10) || !Blend(alphaState, 1, 0)) return false;

                candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = color,
                    Route = ForwardRoute.OrderedColorAlpha, RequiresRenderer = true, Unlit = true,
                    UsesOpaqueQueue = SceneColorPlan.RenderQueue(-1, queue) is >= GeometryQueue and <= LastOpaqueQueue,
                    Next = new Candidate { Shader = shader, Schema = schema, Pass = alpha,
                        Route = ForwardRoute.OrderedColorAlpha, Unlit = true } });
                return true;

                static bool SupportsPairPass(AssetTypeValueField pass, AssetTypeValueField state)
                    => Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 &&
                        Text(pass, "m_UseName").Length == 0 && Text(pass, "m_TextureName").Length == 0 &&
                        !ShaderSerializationSchema.ProceduralInstancing(pass) && !Field(state, "lighting").AsBool &&
                        (pass["m_Tags"].IsDummy || !Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode)) &&
                        GraphicsStages.Skip(2).All(stage => ShaderSerializationSchema.IsProgramStageEmpty(pass, stage)) &&
                        Fixed(state, "culling", 0) && Fixed(state, "zTest", 4) && Fixed(state, "zWrite", 0) &&
                        Fixed(state, "alphaToMask", 0) && Fixed(state, "offsetFactor", 0) && Fixed(state, "offsetUnits", 0) &&
                        KeepsStencil(Field(state, "stencilOp")) && KeepsStencil(Field(state, "stencilOpFront")) &&
                        KeepsStencil(Field(state, "stencilOpBack"));

                static bool Blend(AssetTypeValueField state, int writeMask, int destination)
                {
                    var blend = Field(state, "rtBlend0");
                    return !Field(state, "rtSeparateBlend").AsBool && Fixed(blend, "colMask", writeMask) &&
                        Fixed(blend, "srcBlend", 1) && Fixed(blend, "srcBlendAlpha", 1) &&
                        Fixed(blend, "destBlend", destination) && Fixed(blend, "destBlendAlpha", destination) &&
                        Fixed(blend, "blendOp", 0) && Fixed(blend, "blendOpAlpha", 0);
                }
            }

            private static bool IsColorAlphaPairMaterial(Candidate candidate, AssetTypeValueField material)
                => (candidate.UsesOpaqueQueue || Number(material, "m_CustomRenderQueue") != -1) &&
                    IsOpaquePairMaterial(material) && Items(material, "disabledShaderPasses").Count == 0 &&
                    !Field(material, "m_EnableInstancingVariants").AsBool && !HasEngineMaterialSelector(material) &&
                    !Field(material, "m_SavedProperties").Children
                        .Where(g => g.FieldName is "m_TexEnvs" or "m_Floats" or "m_Ints" or "m_Colors")
                        .Any(g => Array(g).Children.Any(p => IsMonoUnlitNativeField(Text(p, "first")) ||
                            Text(p, "first") is "unity_WorldToObject" or "unity_StereoWorldSpaceCameraPos"));

            private void PrepareColorAlphaPair(Candidate candidate, string version)
            {
                var form = Field(candidate.Shader, "m_ParsedForm");
                var fields = UnlitProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                var table = ShaderProgramLayout.Read(candidate.Shader, candidate.Schema.EntrySize, version, true);
                Require(!table.IsMixed, "Ordered color/alpha pair requires a D3D11 shader");
                for (var draw = candidate; draw != null; draw = draw.Next)
                {
                    var pass = draw.Pass;
                    var names = ReadPassNames(pass);
                    string Name(long index) => ResolveName(names, index);
                    Require(table.TargetRecords(pass, "progVertex").Count() == 2 &&
                        table.TargetRecords(pass, "progFragment").Count() == 2,
                        "Ordered color/alpha pair needs only MONO and SPI selectors");
                    var monoVertex = ReadStage(draw, table, pass, System.Array.Empty<string>(), Name, "progVertex", 0);
                    var monoPixel = ReadStage(draw, table, pass, System.Array.Empty<string>(), Name, "progFragment", (int)monoVertex.Program.ProgramType + 2);
                    var vertex = ReadStage(draw, table, pass, StereoOnly, Name, "progVertex", 0);
                    var pixel = ReadStage(draw, table, pass, StereoOnly, Name, "progFragment", (int)vertex.Program.ProgramType + 2);
                    Require(Number(vertex.Record, "m_ShaderRequirements") == Number(pixel.Record, "m_ShaderRequirements") &&
                        Number(monoVertex.Record, "m_ShaderRequirements") == Number(monoPixel.Record, "m_ShaderRequirements"),
                        "Ordered color/alpha pair requires matching shader capabilities");
                    var vs = OriginalSpiPipelineSourceLayout.Read(vertex.Record, Name, 1, true, false, false, vertex.Program.Dxbc);
                    var ps = OriginalSpiPipelineSourceLayout.Read(pixel.Record, Name, 0, true, false, false, pixel.Program.Dxbc);
                    ValidateUnlitStage(draw, vertex.Record, vertex.Program, vs, 1, false, Name, fields, false);
                    ValidateUnlitStage(draw, pixel.Record, pixel.Program, ps, 0, false, Name, fields, false);
                    CheckLink(vertex.Program, vs, pixel.Program, ps);
                    if (draw == candidate) continue;
                    ProveZeroAlpha(pixel.Program.Dxbc);
                    ProveZeroAlpha(monoPixel.Program.Dxbc);
                }

                var shader = candidate.Shader.Clone();
                var passes = Items(Items(Field(shader, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
                List<AssetTypeValueField> Tags(AssetTypeValueField pass)
                    => Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
                Field(Tags(passes[0]).Single(IsLightMode), "second").AsString = ForwardModes[0];
                AppendPair(Array(Field(Field(Field(passes[1], "m_State"), "m_Tags"), "tags")), "LIGHTMODE", ForwardModes[1]);
                candidate.Shader = shader;
            }
        }
    }
}
