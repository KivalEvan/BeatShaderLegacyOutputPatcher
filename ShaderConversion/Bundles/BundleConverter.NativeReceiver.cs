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
            private static bool IsShadowInput(string name) => name is "unity_ProbeVolumeParams" or "unity_ProbeVolumeSH" or
                "unity_StereoWorldSpaceCameraPos" or "UnityShadows" or "_MainLightShadowmapTexture" or "_MainLightWorldToShadow" or
                "_MainLightShadowParams" or "LightShadows" or "_MAIN_LIGHT_SHADOWS" or "_ShadowMapTexture" or "_LightShadowData" or
                "unity_ShadowFadeCenterAndType" or "unity_ObjectToWorld" or "_ProjectionParams" or "unity_StereoMatrixVP";

            internal bool CheckShadowOwners(long shader) =>
                candidates.TryGetValue(shader, out var c) && (c.ScreenShadowOwner == ShadowOwner.Pending || c.UnboundShadowMaterials != null);

            internal void RecordShadowOwner(long shader, long material, AssetTypeValueField mesh)
            {
                // One shader selector is shared by all its owners. A single incompatible
                // owner suppresses the optional selector, leaving plain lighting intact.
                var c = candidates[shader];
                bool receives = mesh != null && !mesh["m_ReceiveShadows"].IsDummy && Number(mesh, "m_ReceiveShadows") == 1;
                if (receives && c.ScreenShadowOwner == ShadowOwner.Pending) c.ScreenShadowOwner = ShadowOwner.ReceivingMesh;
                if (c.UnboundShadowMaterials == null) return;
                if (receives && IsUnbakedMesh(mesh))
                    c.UnboundShadowMaterials.Remove(material);
                else c.UnboundShadowMaterials = null;
            }

            private enum ShadowOwner { None, Pending, ReceivingMesh }

            private static readonly string[] ScreenShadowKeywords = { "DIRECTIONAL", "SHADOWS_SCREEN", "STEREO_INSTANCING_ON" };

            // The legacy keyword can survive on unrelated variants. Count only a
            // direct sample from the paired receiver's own screen-shadow array.
            private static bool SamplesScreenShadow(Candidate candidate, ShaderProgramLayout layout,
                Func<long, string> name, string[] keys)
            {
                try
                {
                    if (candidate.PackedStereo)
                    {
                        var packed = ReadStage(candidate, layout, candidate.Pass, PackedKeywords(keys), name, "progFragment", 18);
                        var source = OriginalSpiSourceLayout.Read(packed.Record, name, 0, true);
                        foreach (var t in source.Textures)
                        {
                            if (t.BindingName != "_ShadowMapTexture" || t.UnityDimension != 2 || t.SamplerRegister < 0) continue;
                            return D3D11TextureSamplerBindings.ReadPixelTextureSamplers(packed.Program.Dxbc, source.Plan.Textures,
                                source.Plan.Samplers, t.Register).Contains(t.SamplerRegister);
                        }
                        return false;
                    }
                    var pair = new ForwardStagePair(candidate, layout, keys, name, false, 0, null);
                    var ps = pair.Ps;
                    foreach (var slot in ps.Textures)
                    {
                        if (slot.BindingName != "_ShadowMapTexture" || slot.UnityDimension != 5 || slot.SamplerRegister < 0) continue;
                        var samplers = D3D11TextureSamplerBindings.ReadPixelTextureSamplers(pair.Pixel.Program.Dxbc,
                            ps.Plan.Textures, ps.Plan.Samplers, slot.Register);
                        return samplers.Contains(slot.SamplerRegister);
                    }
                }
                // Failure to inspect an optional, unused variant cannot change a verified draw.
                catch (Exception e) when (e is UnsupportedShaderException or UnsupportedProgramException or ShaderValidationException) { }
                return false;
            }

            private void TryMainReceiver(Candidate candidate, ShaderProgramLayout layout, Dictionary<long, string> names,
                Func<long, string> Name, int bufferIndex, int colorIndex, List<byte[]> programs)
            {
                const string keyword = "_MAIN_LIGHT_SHADOWS", original = "SHADOWS_SCREEN";
                const string texture = "_MainLightShadowmapTexture", group = "LightShadows",
                    matrix = "_MainLightWorldToShadow", parameters = "_MainLightShadowParams";
                const int matrixRow = 0, paramsRow = 27, rows = 29;
                var pass = candidate.Pass;
                // URP 17.3 Shadows.hlsl packs five matrices, the split spheres/radii,
                // two offsets, shadow parameters and the map size in LightShadows.
                var newNames = new[] { keyword, texture, group, matrix, parameters };
                if (names.Keys.Max() > int.MaxValue - newNames.Length || newNames.Any(names.ContainsValue) ||
                    names.ContainsValue("_MAIN_LIGHT_SHADOWS_CASCADE") || names.ContainsValue("_MAIN_LIGHT_SHADOWS_SCREEN")) return;
                var indices = Array(Field(pass, "m_NameIndices"));
                var vertices = Array(Field(Field(pass, "progVertex"), "m_SubPrograms"));
                var fragments = Array(Field(Field(pass, "progFragment"), "m_SubPrograms"));
                var pending = new List<(AssetTypeValueField Owner, AssetTypeValueField Record, byte[] Encoded)>(4);
                // Hold the entire selector family until the plain and probe forms both verify.
                int first = checked((int)names.Keys.Max() + 1);
                int textureIndex = first + 1, groupIndex = first + 2, matrixIndex = first + 3, parametersIndex = first + 4;
                for (int i = 0; i < newNames.Length; i++) names.Add(first + i, newNames[i]);
                try
                {
                    if (names.ContainsValue("LIGHTPROBE_SH")) AddSelector(Selector);
                    AddSelector(WithoutProbes);
                }
                catch (Exception error) when (error is UnsupportedShaderException ||
                    error is UnsupportedProgramException why && why.Kind == ProgramRejectionKind.Unsupported)
                {
                    for (int i = 0; i < newNames.Length; i++) names.Remove(first + i);
                    return;
                }
                candidate.NativeMainShadow = true;
                for (int i = 0; i < newNames.Length; i++) AppendPair(indices, newNames[i], first + i);
                foreach (var item in pending)
                {
                    SetNumber(Field(item.Record, "m_BlobIndex"), programs.Count);
                    programs.Add(item.Encoded);
                    item.Owner.Children.Add(item.Record);
                }

                void AddSelector(string[] plainKeys)
                {
                    var selection = plainKeys.Append(original).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                    var pair = new ForwardStagePair(candidate, layout, selection, Name, false, 0, null);
                    var ps = pair.Ps;
                    var pixel = pair.Pixel;
                    Require(!pair.Vs.Buffers.Any(b => b.Layout.SourceBufferName == Lighting),
                        "Shadow receiver vertex also consumes lighting");
                    if (candidate.UsesFragmentLights)
                        pixel = PrepareFourLightFragment(candidate, layout, Name, selection, false, null, pair, out ps);
                    var material = Buffer(ps, "$Globals");
                    var light = Buffer(ps, Lighting);
                    var shadows = Buffer(ps, "UnityShadows");
                    var proxy = Buffer(ps, ProbeVolume);
                    var draw = Buffer(pair.Vs, "UnityPerDraw");
                    Require(draw.Layout.Members.Any(m => m.Parameter.Semantic == "unity_ObjectToWorld" &&
                        m.Parameter.ByteOffset == 0 && m.Parameter.MatrixRows == 4 && m.Parameter.ComponentCount == 4 &&
                        m.Parameter.NumericType == UnityShaderNumericType.Float32 && m.Parameter.ArrayCount == 0 && !m.IsMaterialProperty),
                        "Receiver requires exact object-to-world input");
                    int colorRow = Vector(material, LightColor) / RowBytes;
                    Vector(light, Direction, 0);
                    Vector(light, OcclusionSelector, ColorRow * RowBytes);
                    Vector(shadows, "_LightShadowData", 384);
                    Vector(shadows, "unity_ShadowFadeCenterAndType", 400);
                    Vector(proxy, "unity_ProbeVolumeParams", 0);
                    Require(shadows.Layout.Members.Count == 2 && shadows.Layout.ByteSize == 416 && proxy.Layout.ByteSize == 112 &&
                        light.Layout.ByteSize == BufferBytes, "Unexpected shadow layout");
                    var map = ps.Textures.SingleOrDefault(t => t.BindingName == "_ShadowMapTexture");
                    var volume = ps.Textures.SingleOrDefault(t => t.BindingName == "unity_ProbeVolumeSH");
                    Require(map != null && map.UnityDimension == 5 && map.SamplerRegister >= 0 && volume != null && volume.UnityDimension == 3, "Unexpected shadow resource");
                    var address = new D3D11CurrentUrpForwardAdapter.Addresses
                    {
                        Shadows = shadows.Register,
                        ColorBuffer = material.Register,
                        ColorRow = colorRow,
                        LightBuffer = light.Register,
                        LightRow = 0,
                        Volume = proxy.Register,
                        SelectorBuffer = light.Register,
                        SelectorRow = ColorRow,
                        VolumeTexture = volume.Register,
                        ShadowTexture = map.Register,
                        ShadowSampler = map.SamplerRegister
                    };
                    Require(ps.Textures.Count(t => t.SamplerRegister == map.SamplerRegister) == 1 &&
                        !ps.Samplers.Any(t => t.Register == map.SamplerRegister), "Shared shadow sampler metadata");
                    QualifyLightingBank(light, pixel.Program, ps, volume: true, selector: true, directionOnly: false,
                        sharedLights: candidate.UsesFragmentLights);
                    int stereo = SceneColorTextureArray.StereoVp(pair.Vertex.Record, Name);
                    var camera = SceneColorTextureArray.ProjectionSign(pair.Vertex.Record, Name);
                    Require(stereo >= 0 && camera.HasValue, "Shadow receiver lacks matching camera and stereo matrices");
                    var result = D3D11CurrentUrpForwardAdapter.AdaptMainLightReceiver(pixel.Program.Dxbc, ps.Plan, address, matrixRow, paramsRow, rows);
                    D3D11CurrentUrpForwardAdapter.VerifyWorldLink(pair.Vertex.Program.Dxbc, draw.Register, pixel.Program.Dxbc, result, stereo, camera.Value.Register);
                    CheckLink(pair.Vertex.Program, pair.Vs, pixel.Program, ps);
                    var record = pixel.Record;
                    pixel.Program.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptUnshadowedColorAndSh(result.Program, material.Register, colorRow,
                        light.Register, ColorRow, BufferBytes / RowBytes);

                    void Rename(AssetTypeValueField field, int name) => SetNumber(Field(field, "m_NameIndex"), name);
                    AssetTypeValueField Find(AssetTypeValueField row, string section, string target) =>
                        Items(row, section).Single(x => Name(Number(x, "m_NameIndex")) == target);
                    // The legacy program and its binding envelope stay available.
                    var copy = record.Clone();
                    var editing = Find(copy, "m_ConstantBuffers", "UnityShadows");
                    var vec = Find(editing, "m_VectorParams", "_LightShadowData").Clone();
                    var template = Items(copy, "m_ConstantBuffers").SelectMany(t => Items(t, "m_MatrixParams"))
                        .FirstOrDefault(m => Number(m, "m_RowCount") == 4 && Number(m, "m_Type") == 0);
                    Require(template != null, "No float4x4 template for the shadow matrix");
                    var mat = template.Clone();
                    Rename(mat, matrixIndex);
                    Rename(vec, parametersIndex);
                    SetNumber(Field(mat, "m_Index"), matrixRow * RowBytes);
                    SetNumber(Field(mat, "m_ArraySize"), 5);
                    SetNumber(Field(vec, "m_Index"), paramsRow * RowBytes);
                    SetNumber(Field(editing, "m_Size"), rows * RowBytes);
                    Rename(editing, groupIndex);
                    Rename(Find(copy, "m_ConstantBufferBindings", "UnityShadows"), groupIndex);
                    var vectors = new List<AssetTypeValueField> { vec };
                    var matrixFields = new List<AssetTypeValueField> { mat };
                    ReplaceArray(Array(Field(editing, "m_VectorParams")), vectors);
                    ReplaceArray(Array(Field(editing, "m_MatrixParams")), matrixFields);
                    var edit = new BufferBindingEdit
                    {
                        SourceName = "UnityShadows",
                        TargetName = group,
                        TargetSize = rows * RowBytes,
                        ReplacementGroup = NativeCameraGlobals.EncodeGroup(vectors, matrixFields, rows, pixel.Program.Version, t => Name(Number(t, "m_NameIndex")), group)
                    };
                    var litEdit = new BufferBindingEdit { SourceName = Lighting, TargetName = BufferName, TargetSize = BufferBytes };
                    litEdit.ParameterNames.Add(OcclusionSelector, ColorName);
                    pixel.Program.Bindings = UnityBindings.BindMainShadow(pixel.Program, record, Name, new[] { edit, litEdit }, map.Register);
                    Rename(Find(Find(copy, "m_ConstantBuffers", Lighting), "m_VectorParams", OcclusionSelector), colorIndex);
                    BindLighting(copy, Name, bufferIndex);
                    var destination = Find(copy, "m_TextureParams", "_ShadowMapTexture");
                    Rename(destination, textureIndex);
                    SetNumber(Field(destination, "m_Dim"), 2);
                    Stage(vertices, pair.Vertex.Record.Clone(), pair.Vertex.Program);
                    Stage(fragments, copy, pixel.Program);

                    void Stage(AssetTypeValueField owner, AssetTypeValueField row, UnityProgram program)
                    {
                        var active = Array(Field(row, "m_GlobalKeywordIndices")).Children;
                        var shadowKey = active.Single(k => Name(Number(k)) == original);
                        SetNumber(shadowKey, first);
                        active.Sort((x, y) => string.CompareOrdinal(Name(Number(x)), Name(Number(y))));
                        for (int index = 0; index < active.Count; ++index)
                            program.Keywords[index] = Name(Number(active[index]));
                        UnityBindings.Validate(program, row, Name);
                        var encoded = program.Encode();
                        var check = UnityProgram.Parse(encoded);
                        RequirePreserved(check.Keywords.SequenceEqual(program.Keywords) &&
                            check.LocalKeywords.SequenceEqual(program.LocalKeywords) && check.Dxbc.SequenceEqual(program.Dxbc) &&
                            check.Bindings.SequenceEqual(program.Bindings), "Receiver binding replay differs");
                        pending.Add((owner, row, encoded));
                    }
                }
            }
        }
    }
}
