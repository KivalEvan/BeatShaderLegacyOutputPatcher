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
            private const int AuthoredMonoRequirements = 33;

            private static bool HasParticleTexture(AssetTypeValueField shader)
            {
                var form = Field(shader, "m_ParsedForm");
                var sub = Items(form, "m_SubShaders")[0];
                bool transparent = false;
                foreach (var tag in Items(Field(sub, "m_Tags"), "tags"))
                {
                    string key = Text(tag, "first");
                    if (key.Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase)) return false;
                    if (!key.Equals("Queue", StringComparison.OrdinalIgnoreCase)) continue;
                    if (transparent || Text(tag, "second") != "Transparent") return false;
                    transparent = true;
                }
                var properties = Items(Field(form, "m_PropInfo"), "m_Props");
                return transparent && properties.Count == 1 && Number(properties[0], "m_Type") == 4 &&
                    Number(properties[0], "m_Flags") == 0 && Number(Field(properties[0], "m_DefTexture"), "m_TexDim") == 2;
            }

            private static bool IsMonoTextureParticlePass(AssetTypeValueField pass, AssetTypeValueField state, float channels)
            {
                var blend = Field(state, "rtBlend0");
                return channels is 14 or 15 && Number(pass, "m_ProgramMask") == 6 &&
                    !Field(pass, "m_HasInstancingVariant").AsBool && !Field(state, "lighting").AsBool &&
                    Number(state, "fogMode") == -1 && !Field(state, "rtSeparateBlend").AsBool &&
                    Fixed(state, "alphaToMask", 0) && Fixed(state, "zWrite", 0) && Fixed(state, "zTest", 4) &&
                    Fixed(state, "zClip", 1) && Fixed(state, "culling", 0) && Fixed(state, "offsetFactor", 0) &&
                    Fixed(state, "offsetUnits", 0) && Fixed(blend, "srcBlend", 5) && Fixed(blend, "destBlend", 10) &&
                    Fixed(blend, "blendOp", 0) && KeepsStencil(Field(state, "stencilOp")) &&
                    KeepsStencil(Field(state, "stencilOpFront")) && KeepsStencil(Field(state, "stencilOpBack")) &&
                    Items(Field(pass, "progVertex"), "m_SubPrograms").Count == 1 &&
                    Items(Field(pass, "progFragment"), "m_SubPrograms").Count == 1;
            }

            // Add the stock eye selector to the whole family atomically. The MONO
            // programs stay available to non-XR cameras and the fragment is unchanged.
            private static void RouteMonoTextureParticlePasses(Candidate candidate, string version)
            {
                var shader = candidate.Shader.Clone();
                var form = Field(shader, "m_ParsedForm");
                var sub = Items(form, "m_SubShaders")[0];
                string texture = Text(Items(Field(form, "m_PropInfo"), "m_Props")[0], "m_Name");
                Require(texture.Length != 0, "Textured particles require a named texture");
                string transform = texture + "_ST";
                var passes = Items(sub, "m_Passes");
                var layout = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version);
                Require(!layout.IsMixed && layout.TargetPrograms.Count == 2 * passes.Count,
                    "MONO particle family requires a complete D3D11 pair per pass");
                var programs = new List<byte[]>(layout.TargetPrograms);
                var slots = new HashSet<long>();
                for (int at = 0; at < passes.Count; ++at)
                {
                    var pass = passes[at];
                    var names = ReadPassNames(pass);
                    string Name(long index) => ResolveName(names, index);
                    for (int i = 2; i < GraphicsStages.Length; ++i)
                        Require(ShaderSerializationSchema.IsProgramStageEmpty(pass, GraphicsStages[i]), "Unexpected MONO particle stage");
                    var vs = Items(Field(pass, "progVertex"), "m_SubPrograms")[0];
                    var ps = Items(Field(pass, "progFragment"), "m_SubPrograms")[0];
                    var vertex = Original(vs, 15);
                    var pixel = Original(ps, 17);
                    var channels = Field(vs, "m_Channels");
                    var inputs = Items(channels, "m_Channels");
                    // The source mask can also advertise an unused secondary UV.
                    Require(Number(channels, "m_SourceMap") is 17 or 49 && inputs.Count == 2 &&
                        Number(inputs[0], "source") == 0 && Number(inputs[0], "target") == 0 &&
                        Number(inputs[1], "source") == 4 && Number(inputs[1], "target") == 5,
                        "Textured particles require position and UV0");
                    MonoToSpiTextureTransformProfile.RequireFragment(ps, Name, texture);
                    var result = D3D11MonoToSpiRetargeter.ConvertTextureTransform(vertex.Dxbc, pixel.Dxbc,
                        MonoToSpiTextureTransformProfile.VertexBufferPlan(vs, Name, transform));
                    RequireProgram(result.RejectionKind, "MONO texture particle stereo vertex: " + string.Join("; ", result.Diagnostics));

                    var edit = MonoToSpiShaderRule.StereoViewProjectionEdit();
                    vertex.Bindings = UnityBindings.Rewrite(vertex, vs, Name, new[] { edit }, null);
                    vertex.Dxbc = result.Program;
                    AppendMonoPair(pass, names, programs, vs, vertex, ps, pixel);
                    var mode = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode);
                    Field(mode, "second").AsString = ForwardModes[at];

                    UnityProgram Original(AssetTypeValueField record, int model)
                    {
                        Require(Number(record, "m_ShaderRequirements") == AuthoredMonoRequirements &&
                            Items(record, "m_GlobalKeywordIndices").Count == 0 && Items(record, "m_LocalKeywordIndices").Count == 0 &&
                            slots.Add(Number(record, "m_BlobIndex")), "MONO particle family has an unexpected program selector");
                        return ReadProgram(candidate, layout, Name, record, model);
                    }
                }
                CommitMonoPrograms(candidate, shader, version, layout, programs);
            }

            // Each caller proves its original vertex fields. Both routes keep the
            // original MONO selectors and append one pair for a shared XR viewport.
            private static void AppendMonoPair(AssetTypeValueField pass, Dictionary<long, string> names,
                List<byte[]> programs, AssetTypeValueField vs, UnityProgram vertex, AssetTypeValueField ps, UnityProgram pixel,
                MonoToSpiNativeFieldsRule.Stage nativeVertex = null)
            {
                string Name(long index) => ResolveName(names, index);
                var nameArray = Array(Field(pass, "m_NameIndices"));
                long Index(string value)
                {
                    Require(!names.ContainsValue(value), "MONO particle target name already exists: " + value);
                    int next = checked((int)names.Keys.Max() + 1);
                    RequireLimit(next <= ushort.MaxValue, "MONO particle name-map index limit");
                    AppendPair(nameArray, value, next);
                    names.Add(next, value);
                    return next;
                }
                long spi = Index(StereoOnly[0]);
                var addedVs = vs.Clone();
                var addedPs = ps.Clone();
                if (nativeVertex == null)
                    MonoToSpiShaderRule.RewriteVertexMetadata(addedVs, Name, Index);
                else
                {
                    MonoToSpiNativeFieldsRule.AddNativeCohortMetadata(addedVs, vertex, nativeVertex, Index);
                    vertex.Dxbc = nativeVertex.Converted.Program;
                }
                Add(addedVs, vertex, "progVertex", (1L << 11) | (1L << 21));
                Add(addedPs, pixel, "progFragment", 1L << 11);
                var vertexLayout = OriginalSpiPipelineSourceLayout.Read(addedVs, Name, 1, true, false, false, vertex.Dxbc,
                    allowStockParticleViewBank: true);
                var fragmentLayout = OriginalSpiPipelineSourceLayout.Read(addedPs, Name, 0, true, false, false, pixel.Dxbc);
                var link = D3D11OriginalSpiPipelineSource.ValidateSharedViewportLink(
                    new[] { vertex.Dxbc, pixel.Dxbc }, new[] { vertexLayout.Plan, fragmentLayout.Plan });
                RequireLink(link);
                ReplaceArray(nameArray, nameArray.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());

                void Add(AssetTypeValueField record, UnityProgram program, string stage, long requirements)
                {
                    MonoToSpiShaderRule.AppendKeywords(record, spi);
                    program.Keywords = StereoOnly;
                    SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | requirements);
                    SetNumber(Field(record, "m_BlobIndex"), programs.Count);
                    UnityBindings.Validate(program, record, Name);
                    programs.Add(program.Encode());
                    var array = Array(Field(Field(pass, stage), "m_SubPrograms"));
                    ReplaceArray(array, new List<AssetTypeValueField> { array.Children[0], record });
                }
            }

            private static void CommitMonoPrograms(Candidate candidate, AssetTypeValueField shader,
                string version, ShaderProgramLayout layout, List<byte[]> programs)
            {
                layout.Write(programs);
                var verified = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(verified.Count == programs.Count, "MONO program count changed during replay");
                for (int i = 0; i < programs.Count; ++i)
                    RequirePreserved(verified[i].AsSpan().SequenceEqual(programs[i]), "MONO program failed replay");
                candidate.Shader = shader;
            }
        }
    }
}
