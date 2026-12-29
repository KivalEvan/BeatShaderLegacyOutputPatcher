using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private static bool IsDirectionalBillboard(AssetTypeValueField renderer) =>
                Items(renderer, "m_Materials").Count == 1 && Number(renderer, "m_RenderMode") == 0 &&
                !Field(renderer, "m_EnableGPUInstancing").AsBool && !Field(renderer, "m_UseCustomVertexStreams").AsBool &&
                Number(renderer, "m_LightProbeUsage") == 0 && Number(renderer, "m_ReflectionProbeUsage") == 0;

            private bool TryRecordSingleDirectionalBillboard(long id, AssetTypeValueField shader,
                ShaderSerializationSchema schema, List<AssetTypeValueField> passes)
            {
                if (passes.Count != 1) return false;
                var pass = passes[0];
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                    !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Count != 0 ||
                    ShaderSerializationSchema.ProceduralInstancing(pass)) return false;
                var state = Field(pass, "m_State");
                var tags = Items(Field(state, "m_Tags"), "tags");
                AssetTypeValueField mode = null;
                foreach (var tag in tags)
                {
                    if (!IsLightMode(tag)) continue;
                    if (mode != null || Text(tag, "second") != "Vertex") return false;
                    mode = Field(tag, "second");
                }
                var names = Items(pass, "m_NameIndices");
                if (mode == null ||
                    !HasName(names, StereoOnly[0]) || !HasName(names, "unity_VertexLightParams")) return false;
                var form = Field(shader, "m_ParsedForm");
                var sub = Items(form, "m_SubShaders")[0];
                if (Text(form, "m_FallbackName").Length != 0 || Items(form, "m_Dependencies").Count != 0 ||
                    Items(shader, "m_Dependencies").Count != 0 ||
                    !Items(Field(sub, "m_Tags"), "tags").Any(t => Text(t, "first") == "QUEUE" && Text(t, "second") == "Transparent")) return false;
                candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = pass,
                    Mode = mode, TargetMode = ForwardModes[1], RequiresRenderer = true,
                    Route = ForwardRoute.DirectionalBillboard });
                return true;
            }

            private static void PrepareSingleDirectionalBillboard(Candidate candidate, string version)
            {
                var pass = candidate.Pass;
                var layout = ShaderProgramLayout.Read(candidate.Shader, candidate.Schema.EntrySize, version, true);
                Require(!layout.IsMixed, "Vertex billboard needs a single D3D11 program table");
                var indices = ReadPassNames(pass);
                string Name(long index) => ResolveName(indices, index);
                var vertex = IndexAuthoredStages(layout, pass, "progVertex", Name, null, requireStereoCoverage: true);
                var pixel = IndexAuthoredStages(layout, pass, "progFragment", Name, null, requireStereoCoverage: true);
                var key = AuthoredKey(StereoOnly, System.Array.Empty<string>());
                Require(vertex.TryGetValue(key, out var vs) && vs != null && pixel.TryGetValue(key, out var ps) && ps != null &&
                    vertex.Count == pixel.Count && vertex.Keys.All(pixel.ContainsKey), "Vertex billboard selector pairing differs");
                var program = ReadProgram(candidate, layout, Name, vs, 15);
                var pixelProgram = ReadProgram(candidate, layout, Name, pixel[key], 17);
                var properties = Items(Field(Field(candidate.Shader, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                var textures = Items(pixel[key], "m_TextureParams");
                Require(textures.Count == 1 && Number(textures[0], "m_Dim") == 2 &&
                    !Field(textures[0], "m_MultiSampled").AsBool && Items(pixel[key], "m_ConstantBuffers").Count == 0 &&
                    Items(vs, "m_TextureParams").Count == 0, "Vertex billboard requires an ordinary 2D texture");
                string sampled = Name(Number(textures[0], "m_NameIndex"));
                Require(properties.Any(p => Text(p, "m_Name") == sampled && Number(p, "m_Type") == 4 &&
                    Number(Field(p, "m_DefTexture"), "m_TexDim") == 2), "Billboard texture has no material owner");
                Require(!properties.Any(p => Text(p, "m_Name") is BufferName or ColorName or Direction or "unity_VertexLightParams"),
                    "Vertex billboard material owns a supplied native field");
                AssetTypeValueField Buffer(string name, int register, int size)
                {
                    var groups = Items(vs, "m_ConstantBuffers").Where(b => Name(Number(b, "m_NameIndex")) == name).ToArray();
                    var bindings = Items(vs, "m_ConstantBufferBindings").Where(b => Name(Number(b, "m_NameIndex")) == name).ToArray();
                    Require(groups.Length == 1 && bindings.Length == 1 && Number(groups[0], "m_Size") == size &&
                        Number(bindings[0], "m_Index") == register, "Unexpected vertex billboard constant group");
                    return groups[0];
                }
                AssetTypeValueField Param(AssetTypeValueField buffer, string name, string group, int row, int count, int numericType)
                {
                    var matches = Items(buffer, group).Where(b => Name(Number(b, "m_NameIndex")) == name).ToArray();
                    Require(matches.Length == 1 && Number(matches[0], "m_Index") == row * 16 && Number(matches[0], "m_ArraySize") == count &&
                        Number(matches[0], "m_Type") == numericType &&
                        Number(matches[0], group == "m_VectorParams" ? "m_Dim" : "m_RowCount") == 4,
                        "Unexpected vertex billboard constant field");
                    return matches[0];
                }
                var globals = Buffer("$Globals", 0, 80);
                Param(globals, "unity_VertexLightParams", "m_VectorParams", 3, 0, 1);
                Param(Buffer("UnityStereoGlobals", 3, 1088), "unity_StereoMatrixInvV", "m_MatrixParams", 16, 2, 0);
                Param(Buffer("UnityPerFrame", 4, 96), "glstate_lightmodel_ambient", "m_VectorParams", 0, 0, 0);
                var lights = Buffer(Lighting, 1, BufferBytes);
                Require(Items(lights, "m_VectorParams").Count == 2 && Items(lights, "m_MatrixParams").Count == 0 &&
                    Items(lights, "m_StructParams").Count == 0, "Vertex billboard lighting has additional inputs");
                var color = Param(lights, "unity_LightColor", "m_VectorParams", 7, 8, 0);
                var direction = Param(lights, "unity_LightPosition", "m_VectorParams", 15, 8, 0);
                program.Dxbc = D3D11CurrentUrpForwardAdapter.SpecializeSingleDirectionalBillboard(program.Dxbc,
                    countSlot: 0, countRow: 3, lightSlot: 1, directionRow: 15, colorRow: 7,
                    nativeColorRow: ColorRow, viewSlot: 3, viewRow: 16);
                var edit = new BufferBindingEdit { SourceName = Lighting, TargetName = BufferName, TargetSize = BufferBytes };
                edit.ParameterNames.Add("unity_LightColor", ColorName);
                edit.ParameterOffsets.Add("unity_LightColor", ColorRow * 16);
                edit.ParameterArraySizes.Add("unity_LightColor", 0);
                edit.ParameterNames.Add("unity_LightPosition", Direction);
                edit.ParameterOffsets.Add("unity_LightPosition", 0);
                edit.ParameterArraySizes.Add("unity_LightPosition", 0);
                program.Bindings = UnityBindings.Rewrite(program, vs, Name, new[] { edit }, null);
                var bank = RegisterPassName(candidate, indices, BufferName);
                var colorField = RegisterPassName(candidate, indices, ColorName);
                var directionField = RegisterPassName(candidate, indices, Direction);
                BindLighting(vs, Name, bank);
                SetNumber(Field(color, "m_NameIndex"), colorField);
                SetNumber(Field(color, "m_Index"), ColorRow * 16);
                SetNumber(Field(color, "m_ArraySize"), 0);
                SetNumber(Field(direction, "m_NameIndex"), directionField);
                SetNumber(Field(direction, "m_Index"), 0);
                SetNumber(Field(direction, "m_ArraySize"), 0);
                UnityBindings.Validate(program, vs, Name);
                // Prove the new camera reads use physical instance parity and
                // preserve the compiled linkage to the untouched original pixel stage.
                var vertexLayout = OriginalSpiPipelineSourceLayout.Read(vs, Name, 1, true, false, false, program.Dxbc);
                var pixelLayout = OriginalSpiPipelineSourceLayout.Read(pixel[key], Name, 0, true, false, false, pixelProgram.Dxbc);
                var link = D3D11OriginalSpiPipelineSource.ValidateLink(new[] { program.Dxbc, pixelProgram.Dxbc },
                    new[] { vertexLayout.Plan, pixelLayout.Plan }, out _);
                Require(link.Success, "Vertex billboard SPI link: " + string.Join("; ", link.Diagnostics));
                var programs = new List<byte[]>(layout.TargetPrograms);
                Store(vs, program.Encode(), layout, programs, null);
                layout.Write(programs);
                candidate.Mode.AsString = candidate.TargetMode;
            }
        }
    }
}
