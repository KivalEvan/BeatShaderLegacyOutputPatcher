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
            private static readonly string[] ShadowedMeshKeywords =
                { "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "STEREO_INSTANCING_ON" };
            private static readonly string[] MeshPassModes = { "ForwardBase", "ForwardAdd", "ShadowCaster", "Deferred" };
            private const string MeshFallbackMode = "UniversalForwardOnly";
            private const string AlphaBlendKeyword = "_ALPHABLEND_ON", PremultiplyKeyword = "_ALPHAPREMULTIPLY_ON";

            private bool TryRecordUnshadowedMesh(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                List<AssetTypeValueField> subs)
            {
                if (subs.Count != 2 || !QualifiedSubshader(subs[0], true) || !QualifiedSubshader(subs[1], false))
                    return false;
                var pass = Items(subs[0], "m_Passes")[0];
                if (schema.IsPlayer)
                {
                    candidates.Add(id, new Candidate { Shader = shader, Pass = pass, Schema = schema,
                        Route = ForwardRoute.UnshadowedMesh, RequiresRenderer = true });
                    return true;
                }
                var names = Items(pass, "m_NameIndices");
                bool packed = repairForwardEyes && sharedViewport && nativeVariants && schema.EntrySize != 8 &&
                    HasName(names, "UNITY_SINGLE_PASS_STEREO") && !HasName(names, StereoOnly[0]);
                var authored = ReadAuthoredSelectors(pass, out bool hasInstancing, key => packed && key == "UNITY_SINGLE_PASS_STEREO" || key is
                    "DIRECTIONAL" or "SHADOWS_SCREEN" or "LIGHTPROBE_SH" or "STEREO_INSTANCING_ON" or "VERTEXLIGHT_ON" or "_EMISSION");
                if (authored == null || hasInstancing || authored.Any(selector =>
                    selector.Local.Any(key => key is not ("_NORMALMAP" or AlphaBlendKeyword or PremultiplyKeyword)) ||
                    selector.Local.Count(key => key is AlphaBlendKeyword or PremultiplyKeyword) > 1))
                    return false;

                // A saved flag may be stale. Only ignore it for variant selection
                // when it is absent from the entire shader, including other passes.
                var shaderNames = new HashSet<string>(StringComparer.Ordinal);
                var declaredKeywords = Field(shader, "m_ParsedForm")["m_KeywordNames"];
                if (!declaredKeywords.IsDummy)
                    shaderNames.UnionWith(Array(declaredKeywords).Children.Select(item => item.AsString));
                foreach (var sub in subs)
                foreach (var variantPass in Items(sub, "m_Passes"))
                    shaderNames.UnionWith(Items(variantPass, "m_NameIndices").Select(row => Text(row, "first")));
                candidates.Add(id, new Candidate { Shader = shader, Pass = pass, Schema = schema,
                    Route = ForwardRoute.UnshadowedMesh, RequiresRenderer = true, AuthoredSelectors = authored,
                    MeshShaderNames = shaderNames, PackedStereo = packed });
                return true;

                static bool QualifiedSubshader(AssetTypeValueField sub, bool primary)
                {
                    bool opaque = false;
                    foreach (var tag in Items(Field(sub, "m_Tags"), "tags"))
                    {
                        // PerformanceChecks is an editor hint. Only the actual render
                        // classification, queue and executable state affect this route.
                        switch (Text(tag, "first"))
                        {
                            case "PerformanceChecks": break;
                            case "RenderType" when !opaque && Text(tag, "second") == "Opaque": opaque = true; break;
                            default: return false;
                        }
                    }
                    if (!opaque) return false;
                    var passes = Items(sub, "m_Passes");
                    if (passes.Count != (primary ? MeshPassModes.Length : MeshPassModes.Length - 1)) return false;
                    for (int i = 0; i < passes.Count; i++)
                    {
                        var item = passes[i];
                        if (Number(item, "m_Type") != 0 || Number(item, "m_ProgramMask") != 6 ||
                            ShaderSerializationSchema.ProceduralInstancing(item) ||
                            GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(item, stage)) ||
                            !item["m_Tags"].IsDummy && Items(Field(item, "m_Tags"), "tags").Any(IsLightMode)) return false;
                        var labels = Items(Field(Field(item, "m_State"), "m_Tags"), "tags").Where(IsLightMode).ToArray();
                        if (labels.Length != 1 || !string.Equals(Text(labels[0], "second"), MeshPassModes[i], StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                    return true;
                }
            }

            private bool IsUnshadowedMeshMaterial(Candidate candidate, AssetTypeValueField material)
            {
                if (Field(material, "m_EnableInstancingVariants").AsBool ||
                    Items(material, "disabledShaderPasses").Count != 0 ||
                    !QualifyAuthoredMaterialKeywords(candidate, material, out var selector) ||
                    !material["m_InvalidKeywords"].IsDummy && Array(Field(material, "m_InvalidKeywords")).Children.Count != 0)
                    return false;
                if (candidate.Schema.IsPlayer && !(candidate.PlayerKeywords.Count == 1 && candidate.PlayerKeywords.Contains(string.Empty))) return false;
                bool straightAlpha = selector?.Local.Contains(AlphaBlendKeyword) == true;
                bool transparent = straightAlpha || selector?.Local.Contains(PremultiplyKeyword) == true;
                if (transparent)
                {
                    long queue = Number(material, "m_CustomRenderQueue");
                    var tags = Items(material, "stringTagMap");
                    if (queue is < 2501 or > 5000 || tags.Count != 1 ||
                        Text(tags[0], "first") != "RenderType" || Text(tags[0], "second") != "Transparent") return false;
                }
                else if (!IsOpaquePairMaterial(material)) return false;
                var saved = Field(material, "m_SavedProperties");
                foreach (var map in saved.Children)
                    foreach (var pair in Array(map).Children)
                    {
                        string key = Text(pair, "first");
                        if (candidate.Schema.IsPlayer ? PackedVertexDirectionalInput(key) : IsOwnedField(key)) return false;
                    }

                var state = Field(candidate.Pass, "m_State");
                var blend = Field(state, "rtBlend0");
                var floats = Items(saved, "m_Floats");
                const int zero = 0, one = 1, sourceAlpha = 5, inverseSourceAlpha = 10;
                int sourceBlend = straightAlpha ? sourceAlpha : one;
                int destinationBlend = transparent ? inverseSourceAlpha : zero;
                return !Field(state, "rtSeparateBlend").AsBool &&
                    Fixed(state, "culling", 2) && Fixed(state, "zClip", 1) &&
                    Fixed(state, "zTest", 4) && Fixed(state, "alphaToMask", 0) &&
                    Fixed(state, "offsetFactor", 0) && Fixed(state, "offsetUnits", 0) &&
                    Fixed(blend, "colMask", 15) && Fixed(blend, "blendOp", 0) && Fixed(blend, "blendOpAlpha", 0) &&
                    KeepsStencil(Field(state, "stencilOp")) && KeepsStencil(Field(state, "stencilOpFront")) &&
                    KeepsStencil(Field(state, "stencilOpBack")) &&
                    MaterialValue(state, "zWrite", transparent ? zero : one) &&
                    MaterialValue(blend, "srcBlend", sourceBlend) && MaterialValue(blend, "srcBlendAlpha", sourceBlend) &&
                    MaterialValue(blend, "destBlend", destinationBlend) && MaterialValue(blend, "destBlendAlpha", destinationBlend);

                bool MaterialValue(AssetTypeValueField owner, string name, float expected)
                {
                    if (Fixed(owner, name, expected)) return true;
                    string property = Text(Field(owner, name), "name");
                    if (property.Length == 0) return false;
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

            private void PrepareUnshadowedMesh(Candidate candidate, string version)
            {
                Require(candidate.Renderer, "The unshadowed substitute needs an ordinary mesh owner");
                var source = candidate.Shader;
                var tree = source.Clone();
                var form = Field(tree, "m_ParsedForm");
                var primary = Items(form, "m_SubShaders")[0];
                var passes = Array(Field(primary, "m_Passes"));
                var pass = passes.Children[0].Clone();
                var adapted = candidate.CopySinglePass();
                adapted.Pass = pass;
                adapted.Shader = tree;
                adapted.CameraCandidate = repairForwardEyes;
                adapted.LayeredDirectionalAbi = !candidate.PackedStereo && candidate.LayeredReceiverLayers != 0 &&
                    !candidate.LayeredReceiverBlocked;
                var table = ShaderProgramLayout.Read(tree, candidate.Schema.EntrySize, version, true);
                int originalPrograms = table.TargetPrograms.Count;
                if (candidate.PackedStereo)
                    Require(!table.IsMixed && StereoBlitRule.Append(pass, null, null, table.TargetPrograms, doubleWide: true)
                        == StereoBlitStatus.Added, "Cannot project unshadowed mesh");
                var names = ReadPassNames(pass);
                string Name(long index) => ResolveName(names, index);
                Require(!Items(Field(form, "m_PropInfo"), "m_Props").Any(property => IsOwnedField(Text(property, "m_Name"))),
                    "The directional substitute must keep authored material property ownership");
                var output = table.TargetPrograms.GetRange(0, originalPrograms);
                int originalCount = output.Count;
                long maxName = names.Keys.Max();
                RequireLimit(maxName <= ushort.MaxValue - 2, "Directional name-index limit");
                int bufferIndex = (int)maxName + 1, colorIndex = (int)maxName + 2;
                names.Add(bufferIndex, BufferName);
                names.Add(colorIndex, ColorName);
                var materials = CurrentUrpForwardAdapterProof.IndexOriginalSpiProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                adapted.AuthoredVertices = IndexAuthoredStages(table, pass, "progVertex", Name, null, includePacked: candidate.PackedStereo);
                adapted.AuthoredFragments = IndexAuthoredStages(table, pass, "progFragment", Name, null, includePacked: candidate.PackedStereo);
                var fragments = Array(Field(Field(pass, "progFragment"), "m_SubPrograms"));
                var replacements = fragments.Children.ToList();
                var selectedVertices = new List<AssetTypeValueField>(candidate.AuthoredSelectors.Length);
                var selectedFragments = new List<AssetTypeValueField>(candidate.AuthoredSelectors.Length);
                var nameArray = Array(Field(pass, "m_NameIndices"));
                AppendPair(nameArray, BufferName, bufferIndex);
                AppendPair(nameArray, ColorName, colorIndex);
                foreach (var selector in candidate.AuthoredSelectors)
                {
                    // Each material tuple owns its original SPI program on both
                    // sides of the screen-shadow selector. Only the sibling without
                    // the screen-shadow input is admitted to the current pipeline.
                    var shadowKeys = candidate.PackedStereo ? PackedKeywords(ShadowedMeshKeywords) : ShadowedMeshKeywords;
                    var shadowed = ReadStage(adapted, table, pass, shadowKeys, Name, "progVertex", 0, selector);
                    ReadStage(adapted, table, pass, shadowKeys, Name, "progFragment", (int)shadowed.Program.ProgramType + 2, selector);
                    var pair = new ForwardStagePair(adapted, table, Selector, Name, false, 0, selector);
                    var vertex = pair.Vertex.Record;
                    var pixel = pair.Pixel.Record;
                    byte[] sourceDxbc = pair.Pixel.Program.Dxbc;
                    CurrentUrpForwardAdapterProof.ReadOriginalSpiUnshadowedLayout(vertex, 1, pair.Vs, Name, materials, version, false);
                    CurrentUrpForwardAdapterProof.ReadOriginalSpiUnshadowedLayout(pixel, 0, pair.Ps, Name, materials, version, false);
                    Require(pair.Vs.Plan.StereoBuffer.HasValue && !pair.Ps.Plan.StereoBuffer.HasValue,
                        "The authored unshadowed pass needs a vertex-only stereo camera bank");

                    PreparePair(adapted, table, Name, Selector, false, bufferIndex, colorIndex, output, replacements, null, selector, pair);
                    selectedVertices.Add(Select(vertex, pair.Vs, null, true));
                    selectedFragments.Add(Select(replacements[fragments.Children.IndexOf(pixel)], pair.Ps, sourceDxbc, false));
                }
                ReplaceArray(Array(Field(Field(pass, "progVertex"), "m_SubPrograms")), selectedVertices);
                ReplaceArray(fragments, selectedFragments);
                ReplaceArray(nameArray, nameArray.Children.OrderBy(row => Text(row, "first"), StringComparer.Ordinal).ToList());
                Field(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode), "second").AsString = MeshFallbackMode;
                passes.Children.Add(pass);
                passes.AsArray = new AssetTypeArrayInfo(passes.Children.Count);
                table.Write(output);
                var reread = ShaderProgramLayout.Read(tree, candidate.Schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(output.Count == reread.Count && output.Zip(reread, (a, b) => a.SequenceEqual(b)).All(equal => equal),
                    "Unshadowed substitute program table differs after repack");
                candidate.Shader = tree;
                candidate.LayeredDirectionalAbi = adapted.LayeredDirectionalAbi;
                candidate.RepairedEye = adapted.RepairedEye || candidate.PackedStereo;

                AssetTypeValueField Select(AssetTypeValueField row, OriginalSpiPipelineSourceLayout layout, byte[] sourceCode, bool vertex)
                {
                    int blob = (int)Number(row, "m_BlobIndex");
                    Require(blob >= originalCount, "The authored unshadowed pair must be rebound on both stages");
                    var program = UnityProgram.Parse(output[blob]);
                    if (vertex)
                    {
                        long CameraIndex(string name)
                        {
                            if (names.TryGetValue(colorIndex + 1, out var camera) && camera == name) return colorIndex + 1;
                            Require(!names.ContainsValue(name), "An authored binding owns the current stereo camera bank");
                            int id = colorIndex + 1;
                            RequireLimit(id <= ushort.MaxValue, "Current stereo camera name-index limit");
                            names.Add(id, name);
                            AppendPair(nameArray, name, id);
                            return id;
                        }
                        CurrentUrpForwardAdapterProof.RetargetNativeStereo(program, row, layout, 1, Name, CameraIndex);
                    }
                    else
                    {
                        var plan = new Original2021StagePlan(0, true, layout.Plan.Buffers, layout.Plan.Textures, layout.Plan.Samplers,
                            layout.Plan.StereoBuffer, layout.Plan.StereoBanks, layout.Plan.BaseBuffer);
                        try
                        {
                            CurrentUrpForwardAdapterProof.ReadReflectionSamplers(sourceCode, program.Dxbc, plan, layout.Textures, layout.Samplers);
                        }
                        catch (System.IO.InvalidDataException failure)
                        {
                            throw new UnsupportedShaderException(failure.Message);
                        }
                    }
                    program.Keywords = program.Keywords.Where(KeepKeyword).ToArray();
                    ReplaceArray(Array(Field(row, "m_GlobalKeywordIndices")), Items(row, "m_GlobalKeywordIndices")
                        .Where(key => KeepKeyword(Name(Number(key)))).ToList());
                    UnityBindings.Validate(program, row, Name);
                    output[blob] = program.Encode();
                    return row;
                }

                static bool KeepKeyword(string key) => key == StereoOnly[0] || !IsSupportedEngineColorSelector(key);
            }
        }
    }
}
