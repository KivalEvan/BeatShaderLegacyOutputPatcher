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
            private readonly bool allowOpaqueDepth;
            internal bool RequiresOpaqueDepth { get; private set; }
            internal bool HasOpaqueDepthCandidate { get; private set; }
            internal bool OpaqueDepthAliasAvailable { private get; set; }

            [Flags]
            private enum OpaqueDepthSelector
            {
                Mono = 1, Stereo = 2, Instanced = 4, InstancedStereo = 8,
            }

            // A legacy reader can run before URP copies depth, or after it when
            // a non-caster has already filled the sky. Preserve its queue and all MONO programs.
            private bool TryRecordOpaqueDepth(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField subshader, List<AssetTypeValueField> passes)
            {
                if (passes.Count != 1) return false;
                var pass = passes[0];
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                    Text(pass, "m_UseName").Length != 0 || Text(pass, "m_TextureName").Length != 0 ||
                    ShaderSerializationSchema.ProceduralInstancing(pass) ||
                    !HasName(Items(pass, "m_NameIndices"), OriginalSpiCaptureCameraAliasProof.DepthTexture) ||
                    Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Any(IsLightMode) ||
                    !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode))
                    return false;
                if (ShaderDependencyRequirements.HasDeclarations(shader) || !TryLegacyQueue(subshader, out var queue) ||
                    SceneColorPlan.RenderQueue(-1, queue) < 0) return false;
                var names = ReadPassNames(pass);
                bool instanced = Field(pass, "m_HasInstancingVariant").AsBool;
                const OpaqueDepthSelector plain = OpaqueDepthSelector.Mono | OpaqueDepthSelector.Stereo;
                const OpaqueDepthSelector complete = plain | OpaqueDepthSelector.Instanced | OpaqueDepthSelector.InstancedStereo;
                foreach (var stage in GraphicsStages)
                {
                    if (stage is not ("progVertex" or "progFragment"))
                    {
                        if (!ShaderSerializationSchema.IsProgramStageEmpty(pass, stage)) return false;
                        continue;
                    }
                    OpaqueDepthSelector selectors = 0;
                    foreach (var row in Items(Field(pass, stage), "m_SubPrograms"))
                    {
                        if (Items(row, "m_LocalKeywordIndices").Count != 0) return false;
                        var keys = Items(row, "m_GlobalKeywordIndices");
                        OpaqueDepthSelector selector;
                        if (keys.Count == 0) selector = OpaqueDepthSelector.Mono;
                        else if (keys.Count == 1)
                        {
                            selector = ResolveName(names, Number(keys[0])) switch
                            {
                                "STEREO_INSTANCING_ON" => OpaqueDepthSelector.Stereo,
                                "INSTANCING_ON" => OpaqueDepthSelector.Instanced,
                                _ => 0,
                            };
                        }
                        else if (keys.Count == 2)
                        {
                            string first = ResolveName(names, Number(keys[0])), second = ResolveName(names, Number(keys[1]));
                            if (!(first == InstancedStereo[0] && second == StereoOnly[0] ||
                                  second == InstancedStereo[0] && first == StereoOnly[0])) return false;
                            selector = OpaqueDepthSelector.InstancedStereo;
                        }
                        else return false;
                        if (selector == 0 || (selectors & selector) != 0) return false;
                        selectors |= selector;
                    }
                    if (instanced ? selectors != complete : selectors != OpaqueDepthSelector.Stereo && selectors != plain)
                        return false;
                }
                candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = pass,
                    Route = ForwardRoute.OpaqueDepth, RequiresRenderer = true, HasAuthoredInstancing = instanced });
                HasOpaqueDepthCandidate = true;
                return true;
            }

            internal static bool IsOpaqueDepthMaterial(AssetTypeValueField material, bool allowInstancing = false)
            {
                if (Number(material, "m_CustomRenderQueue") is < -1 or > 5000 ||
                    !allowInstancing && Field(material, "m_EnableInstancingVariants").AsBool ||
                    Items(material, "disabledShaderPasses").Count != 0 || Items(material, "stringTagMap").Count != 0)
                    return false;
                foreach (var group in Field(material, "m_SavedProperties").Children)
                    foreach (var pair in Array(group).Children)
                        if (IsDepthInput(Text(pair, "first"))) return false;
                return true;
            }

            private static bool IsDepthInput(string name) =>
                StereoBlitResult.IsNativeTransparentDepthInput(name) || name == StereoBlitResult.OpaqueDepthTexture ||
                name == StereoBlitResult.OpaqueDepthTexture + "_TexelSize" || name == StereoBlitResult.OpaqueDepthTexture + "_ST" ||
                name == StereoBlitResult.OpaqueDepthTexture + "_HDR";

            // An existing stereo fullscreen pass can already read the correct two slices.
            // Keep its executable and local choices. Only replace the sampled depth owner.
            internal static bool TryBindBlitDepth(AssetTypeValueField pass, string color, List<byte[]> programs)
            {
                const string depth = OriginalSpiCaptureCameraAliasProof.DepthTexture;
                const string alias = StereoBlitResult.OpaqueDepthTexture;
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                    color == depth || color == alias || ShaderSerializationSchema.ProceduralInstancing(pass)) return false;
                int mark = programs.Count;
                try
                {
                    var names = ReadPassNames(pass);
                    string Name(long n) => ResolveName(names, n);
                    bool Stereo(AssetTypeValueField row)
                    {
                        var keys = Items(row, "m_GlobalKeywordIndices");
                        if (keys.Count == 0) return false;
                        Require(keys.Count == 1 && Name(Number(keys[0])) == StereoOnly[0], "Unknown fullscreen depth selector");
                        return true;
                    }
                    if (!names.ContainsValue(depth) || names.ContainsValue(OriginalSpiCaptureCameraAliasProof.DepthTexelSize))
                        return false;
                    string Family(AssetTypeValueField row) => ShaderHardwareTierPairing.Family(
                        Number(row, "m_ShaderHardwareTier"), System.Array.Empty<long>(), Items(row, "m_LocalKeywordIndices").Select(Number));
                    var vertices = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
                    foreach (var row in Items(Field(pass, "progVertex"), "m_SubPrograms"))
                    {
                        if (!Stereo(row)) continue;
                        var selector = Family(row);
                        Require(!vertices.ContainsKey(selector), "Ambiguous fullscreen depth selector");
                        vertices.Add(selector, row);
                    }
                    if (vertices.Count == 0) return false;
                    int index = RegisterPassName(pass, names, alias);
                    foreach (var row in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                    {
                        if (!Stereo(row)) continue;
                        var selector = Family(row);
                        Require(vertices.TryGetValue(selector, out var vertex), "Missing fullscreen depth vertex");
                        vertices.Remove(selector);
                        var v = StereoBlitRule.ReadSelector(vertex, true, programs, Name);
                        var f = StereoBlitRule.ReadSelector(row, false, programs, Name);
                        var vs = OriginalSpiPipelineSourceLayout.Read(vertex, Name, 1, true, false, false, v.Dxbc);
                        var ps = OriginalSpiPipelineSourceLayout.Read(row, Name, 0, true, false, false, f.Dxbc);
                        Require(!vs.Textures.Any(t => t.BindingName == depth || t.BindingName == color) &&
                            ps.Textures.Count(t => t.BindingName == depth) == 1 && ps.Textures.Count(t => t.BindingName == color) == 1,
                            "Expected distinct fullscreen color and depth reads");
                        var read = ps.Textures.Single(t => t.BindingName == depth);
                        var src = ps.Textures.Single(t => t.BindingName == color);
                        RequireDepthLink(v, f, vs, ps, read.Register, read.SamplerRegister, read.UnityDimension);
                        Require(src.UnityDimension == 5 && src.SamplerRegister is >= 0 and < 16, "Expected sampled stereo color");
                        var eye = D3D11NativeCaptureArrayContract.Validate(v.Dxbc, f.Dxbc, src.Register, src.SamplerRegister);
                        RequireProgram(eye.RejectionKind, "Fullscreen color eye route");
                        var slot = Items(row, "m_TextureParams").Single(t => Name(Number(t, "m_NameIndex")) == depth);
                        f.Bindings = UnityBindings.RewriteTextureAlias(f, row, Name, System.Array.Empty<BufferBindingEdit>(),
                            depth, alias, read.Register);
                        SetNumber(Field(slot, "m_NameIndex"), index);
                        SetNumber(Field(row, "m_BlobIndex"), programs.Count);
                        programs.Add(f.Encode());
                        var check = StereoBlitRule.ReadSelector(row, false, programs, Name);
                        RequirePreserved(check.Dxbc.SequenceEqual(f.Dxbc), "Fullscreen depth alias changed executable");
                    }
                    Require(vertices.Count == 0, "Unpaired fullscreen depth selectors");
                    return true;
                }
                catch (Exception e) when (e is UnsupportedShaderException or UnsupportedProgramException)
                {
                    programs.RemoveRange(mark, programs.Count - mark);
                    return false;
                }
            }

            private static void RequireUnownedDepth(AssetTypeValueField shader)
            {
                var form = Field(shader, "m_ParsedForm");
                Require(!Items(Field(form, "m_PropInfo"), "m_Props").Any(p => IsDepthInput(Text(p, "m_Name"))) &&
                    !ShaderSerializationSchema.NonModifiableTextures(shader).Any(p => IsDepthInput(Text(p, "first"))),
                    "Material-owned camera depth");
            }

            private static void BindOpaqueDepth((AssetTypeValueField Record, UnityProgram Program) pixel,
                Func<long, string> name, int index, int register)
            {
                const string source = OriginalSpiCaptureCameraAliasProof.DepthTexture;
                var slot = Items(pixel.Record, "m_TextureParams").Single(t => name(Number(t, "m_NameIndex")) == source);
                pixel.Program.Bindings = UnityBindings.RewriteTextureAlias(pixel.Program, pixel.Record, name,
                    System.Array.Empty<BufferBindingEdit>(), source, StereoBlitResult.OpaqueDepthTexture, register);
                SetNumber(Field(slot, "m_NameIndex"), index);
                UnityBindings.Validate(pixel.Program, pixel.Record, name);
            }

            private static void PrepareOpaqueDepth(Candidate candidate, string version)
            {
                var shader = candidate.Shader;
                RequireUnownedDepth(shader);
                var table = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version, true);
                Require(!table.IsMixed, "Opaque depth needs a single D3D11 target");
                // Stage the pass independently. A failed companion never installs the plain stereo alias.
                var pass = candidate.Pass.Clone();
                var names = ReadPassNames(pass);
                string Name(long n) => ResolveName(names, n);
                Require(!names.ContainsValue(OriginalSpiCaptureCameraAliasProof.DepthTexelSize),
                    "Prepass dimensions require their own input");
                const string source = OriginalSpiCaptureCameraAliasProof.DepthTexture;
                const string target = StereoBlitResult.OpaqueDepthTexture;
                var stereo = ProvePair(StereoOnly, false);
                var instanced = candidate.HasAuthoredInstancing ? ProvePair(InstancedStereo, true) : default;
                int index = RegisterPassName(pass, names, target);
                var programs = new List<byte[]>(table.TargetPrograms);
                BindAndStore(stereo);
                if (candidate.HasAuthoredInstancing) BindAndStore(instanced);
                table.Write(programs);
                var saved = ShaderProgramLayout.Read(shader, candidate.Schema.EntrySize, version, true);
                RequirePreserved(saved.TargetPrograms.Count == programs.Count, "Camera depth alias changed the program count");
                Verify(stereo);
                if (candidate.HasAuthoredInstancing) Verify(instanced);
                var subshader = Items(Field(shader, "m_ParsedForm"), "m_SubShaders")[0];
                Items(subshader, "m_Passes")[0] = candidate.Pass = pass;

                (AssetTypeValueField Record, UnityProgram Program, int Register) ProvePair(string[] selector, bool hasInstancing)
                {
                    var vertex = ReadStage(candidate, table, pass, selector, Name, "progVertex", 0);
                    var pixel = ReadStage(candidate, table, pass, selector, Name, "progFragment", checked((int)vertex.Program.ProgramType + 2));
                    var vs = OriginalSpiPipelineSourceLayout.Read(vertex.Record, Name, 1, true, hasInstancing, false, vertex.Program.Dxbc);
                    var ps = OriginalSpiPipelineSourceLayout.Read(pixel.Record, Name, 0, true, hasInstancing, false, pixel.Program.Dxbc);
                    Require(!vs.Textures.Any(t => t.BindingName == source) &&
                        ps.Textures.Count(t => t.BindingName == source) == 1, "Expected one camera-depth register");
                    var read = ps.Textures.Single(t => t.BindingName == source);
                    RequireDepthLink(vertex.Program, pixel.Program, vs, ps, read.Register, read.SamplerRegister, read.UnityDimension);
                    return (pixel.Record, pixel.Program, read.Register);
                }

                void BindAndStore((AssetTypeValueField Record, UnityProgram Program, int Register) pixel)
                {
                    BindOpaqueDepth((pixel.Record, pixel.Program), Name, index, pixel.Register);
                    Store(pixel.Record, pixel.Program.Encode(), table, programs, null);
                }

                void Verify((AssetTypeValueField Record, UnityProgram Program, int Register) pixel)
                {
                    var check = ReadProgram(candidate, saved, Name, pixel.Record, (int)pixel.Program.ProgramType);
                    RequirePreserved(check.Dxbc.SequenceEqual(pixel.Program.Dxbc), "Camera depth alias changed the executable");
                }
            }
        }
    }
}
