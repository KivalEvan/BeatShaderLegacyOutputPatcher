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
        internal static bool IsPackedMeshUserGlobal(string name) => DirectionalLightingPlan.IsUserGlobal(name);

        private sealed partial class DirectionalLightingPlan
        {
            private const string IndirectColor = "unity_IndirectSpecColor";
            private const string EnvironmentColor = "_GlossyEnvironmentColor";

            private static Dictionary<string, AssetTypeValueField> UnlitProperties(List<AssetTypeValueField> authored)
            {
                var fields = new Dictionary<string, AssetTypeValueField>(authored.Count, StringComparer.Ordinal);
                foreach (var property in authored)
                {
                    string key = Text(property, "m_Name");
                    Require(!fields.ContainsKey(key), "Ambiguous material property");
                    fields.Add(key, property);
                }
                return fields;
            }

            // Only an untouched, tag-only draw may rely on Unity resolving an unexposed
            // value. Never create a property, write a global, or mask a later producer.
            private void RequireUnlitField(Candidate item, RuntimeBufferParameter field,
                Dictionary<string, AssetTypeValueField> properties, IReadOnlyList<OriginalSpsSourceTexture> textures)
            {
                string name = field.Semantic;
                if (item.AllowUserInputs && !properties.ContainsKey(name) &&
                    field.NumericType == UnityShaderNumericType.Float32 && field.MatrixRows == 0 && field.ArrayCount == 0 &&
                    field.ComponentCount >= 1 && field.ComponentCount <= 4 && IsUserGlobal(name))
                {
                    item.NativeGlobals = true;
                    return;
                }
                // A captured source may also read an independent stereo pair of
                // unexposed scalars. The full capture proof bounds every index.
                if (item.OptionalVolume && preserveUnlitGlobals && !properties.ContainsKey(name) &&
                    IsUserGlobal(name) && !StereoBlitResult.IsLightVolumeInput(name) && field.MatrixRows == 0 &&
                    field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 1 &&
                    field.ArrayCount == 2 && field.ByteOffset % 16 == 0)
                {
                    item.NativeGlobals = true;
                    return;
                }
                // Leave these exact material bindings with Unity. Integer ShaderLab
                // controls and ranges use legacy Float storage, but the program declares Int or Bool.
                if (nativeVariants && field.MatrixRows == 0 && field.ArrayCount == 0)
                {
                    if (properties.TryGetValue(name, out var property))
                    {
                        long type = Number(property, "m_Type");
                        if (field.ComponentCount == 1 && (type == 2 || type == 3 && item.Route == ForwardRoute.StaticGeometry) &&
                            (field.NumericType == UnityShaderNumericType.Int32 || field.NumericType == UnityShaderNumericType.Bool32))
                            return;
                        if (!item.Schema.IsPlayer && field.ComponentCount == 3 && type == 0 && field.NumericType == UnityShaderNumericType.Float32)
                            return;
                    }
                    else if (!item.Schema.IsPlayer && CurrentUrpForwardAdapterProof.IsNativeTextureHdr(
                        field, properties, textures, allowTexture2D: true)) return;
                }
                CurrentUrpForwardAdapterProof.RequireAuthoredField(field, properties, true, textures);
            }

            internal static bool IsUserGlobal(string name)
                => !string.IsNullOrEmpty(name) && !NativeBindingRequirements.HasGameValue(name) &&
                    !StereoBlitResult.IsBloomFogInput(name) && !IsOwnedField(name) &&
                    !name.StartsWith("unity_", StringComparison.Ordinal) && !name.StartsWith("Unity", StringComparison.Ordinal) &&
                    !name.StartsWith("glstate_", StringComparison.Ordinal) && !name.StartsWith("_BSLOP", StringComparison.Ordinal) &&
                    !name.EndsWith("_ST", StringComparison.Ordinal) && !name.EndsWith("_TexelSize", StringComparison.Ordinal) &&
                    !name.EndsWith("_HDR", StringComparison.Ordinal) &&
                    !name.StartsWith("_SC_", StringComparison.Ordinal) && !name.StartsWith("_Camera", StringComparison.Ordinal) &&
                    !name.StartsWith("_Shadow", StringComparison.Ordinal) && !name.StartsWith("_Grab", StringComparison.Ordinal) &&
                    !name.StartsWith("_MainLight", StringComparison.Ordinal) && !name.StartsWith("_AdditionalLight", StringComparison.Ordinal) &&
                    name is not ("_Time" or "_SinTime" or "_CosTime" or "_TimeParameters" or "_LightColor" or "_SpecColor" or
                        "_LightShadowData" or "_LightSplitsNear" or "_LightSplitsFar" or "_LightProjectionParams" or
                        "_LightTexture0" or "_LightTextureB0" or "_WorldSpaceCameraPos" or "_ProjectionParams" or
                        "_ScreenParams" or "_ZBufferParams" or "_ScreenSize" or "_ScaledScreenParams" or "_LightPositionRange" or
                        LegacyOriginalAudioTextureProfile.Semantic or "_DitherMask");

            private static void RequireUnlitTexture(Candidate item, OriginalSpsSourceTexture texture,
                Dictionary<string, AssetTypeValueField> properties, byte[] program, int stage)
            {
                string name = texture.BindingName;
                if (properties.TryGetValue(name, out var property))
                {
                    Require(Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == texture.UnityDimension,
                        "Unlit texture differs from its declared material property: " + name);
                    return;
                }
                bool geometryLoad = item.Route == ForwardRoute.UnlitGeometry && stage == 2 && texture.SamplerRegister < 0;
                Require(item.AllowUserInputs && !item.SavedAudio && (stage == 0 || geometryLoad) &&
                    name == LegacyOriginalAudioTextureProfile.Semantic && texture.UnityDimension == 2 &&
                    !ShaderSerializationSchema.NonModifiableTextures(item.Shader).Any(pair => Text(pair, "first") == name),
                    "Unlit texture requires an external producer: " + name);
                try
                {
                    if (geometryLoad) D3D11OptionalFloatTexture.RequireLinkedGeometryLoads(program, texture.Register);
                    else D3D11OptionalFloatTexture.RequireTexture2D(program, stage, texture.Register);
                }
                catch (NotSupportedException e) { throw new UnsupportedShaderException(e.Message); }
                item.NativeGlobals = true;
            }

            private void ProvePlayerUnlit(Candidate candidate, List<AssetTypeValueField> properties)
            {
                var pass = candidate.Pass;
                var source = Unity2021ShaderSchema.Inspect(candidate.Shader);
                Require(source.StageCounts.SequenceEqual(new long[] { 2 }), "Player unlit needs vertex and fragment storage");
                foreach (string stage in GraphicsStages.Skip(2)) Unity2021OriginalSourceRule.RequireAbsent(Field(pass, stage));
                Require(IsD3D11Pass(pass, candidate.Schema), "Player unlit requires D3D11");
                var names = ReadPassNames(pass);
                var fields = UnlitProperties(properties);
                if (candidate.PackedCapture)
                    Require(!fields.Keys.Any(PackedEngineInput) && !ShaderSerializationSchema.NonModifiableTextures(candidate.Shader)
                        .Any(p => PackedEngineInput(Text(p, "first")) || Text(p, "first") == candidate.CaptureBinding),
                        "Material overrides a packed camera input");

                // The compiled tuples, including disabled authored features, define the cohort.
                // Keyword masks also include stripped options with no stored programs.
                var authored = new HashSet<string>(StringComparer.Ordinal);
                bool probes = false, instances = candidate.Instanced;
                bool? directional = null;
                var warmupKeys = candidate.PlayerWarmups == null ? null : new HashSet<string>(StringComparer.Ordinal);
                var vertices = Stage("progVertex", out var monoVertices);
                var pixels = Stage("progFragment", out var monoPixels);
                Require(vertices.Count == pixels.Count && authored.Contains("") &&
                    vertices.Count == authored.Count * (probes ? 2 : 1) * (instances ? 2 : 1) &&
                    (candidate.PlayerKeywords == null || candidate.PlayerKeywords.IsSubsetOf(authored)),
                    "Incomplete player unlit forward cohort");
                if (candidate.PlayerWarmups != null)
                    Require(candidate.PlayerWarmups.IsSubsetOf(warmupKeys),
                        "Player warmup does not select a paired forward variant");
                foreach (var pair in vertices)
                {
                    Require(pixels.TryGetValue(pair.Key, out var fragment), "Missing player unlit fragment");
                    var vertex = pair.Value;
                    var textures = Prove(vertex, fragment, true);
                    if (!StandaloneMeshes || source.Programs[vertex.ProgramIndex].Keywords.Contains("INSTANCING_ON")) continue;
                    string key = string.Join(" ", source.Programs[vertex.ProgramIndex].Keywords.Where(k => k != StereoOnly[0])
                        .OrderBy(k => k, StringComparer.Ordinal));
                    Require(monoVertices.TryGetValue(key, out var monoVertex), "Missing static player MONO vertex");
                    Require(monoPixels.TryGetValue(key, out var monoPixel), "Missing static player MONO fragment");
                    Prove(monoVertex, monoPixel, false, textures);
                }

                IReadOnlyList<OriginalSpsSourceTexture> Prove(Unity2021PlayerVariant vertex, Unity2021PlayerVariant fragment,
                    bool stereo, IReadOnlyList<OriginalSpsSourceTexture> paired = null)
                {
                    var vs = source.Programs[vertex.ProgramIndex];
                    var ps = source.Programs[fragment.ProgramIndex];
                    Require((vs.ProgramType == 15 || vs.ProgramType == 16) && ps.ProgramType == vs.ProgramType + 2 &&
                        Number(vertex.Record, "m_ShaderRequirements") == Number(fragment.Record, "m_ShaderRequirements"),
                        "Player unlit models or requirements differ");
                    bool instanced = vs.Keywords.Contains("INSTANCING_ON");
                    var v = Layout(vertex, 1, instanced, stereo);
                    var p = Layout(fragment, 0, instanced, stereo);
                    if (stereo) CheckLink(vs, v.Plan, ps, p.Plan);
                    else RequireStandaloneMonoLink(candidate, vs, v.Plan, ps, p.Plan, p.Textures, paired);
                    if (stereo && candidate.PackedCapture)
                    {
                        bool color = false;
                        foreach (var texture in p.Textures)
                        {
                            if (texture.BindingName == candidate.CaptureBinding) color = true;
                            if (texture.BindingName != OriginalSpiCaptureCameraAliasProof.DepthTexture) continue;
                            Require(candidate.DepthCandidate, "Missing native camera depth producer");
                            RequireDepthLink(vs, ps, v.Plan, p.Plan, texture.Register, texture.SamplerRegister, texture.UnityDimension);
                            candidate.NativeDepth = true;
                        }
                        Require(color, "Packed pass has no matched capture");
                    }
                    foreach (var bank in v.Buffers.Where(b => b.BindingName == Lighting || b.BindingName == "UnityInstancing_PerDraw2"))
                    {
                        // The linked source proof above has independently checked all dynamic addresses.
                        var proof = D3D11ProgramRetargeter.ValidateUnobservableVertexBuffer(vs.Dxbc, new[] { ps.Dxbc }, bank.Register, out bool read);
                        if (!proof.Success)
                            RequireProgram(proof.RejectionKind, "Player vertex lighting dependency: " + string.Join("; ", proof.Diagnostics));
                        Require(read, "Player unlit lighting bank has no confirmed read");
                    }
                    return p.Textures;
                }

                Dictionary<string, Unity2021PlayerVariant> Stage(string stage, out Dictionary<string, Unity2021PlayerVariant> mono)
                {
                    var common = Field(Field(pass, stage), "m_CommonParameters");
                    var result = new Dictionary<string, Unity2021PlayerVariant>(StringComparer.Ordinal);
                    mono = StandaloneMeshes ? new Dictionary<string, Unity2021PlayerVariant>(StringComparer.Ordinal) : null;
                    List<Unity2021PlayerVariant> lightingVariants = null;
                    foreach (var variant in source.Variants)
                    {
                        if (variant.CommonParameters != common) continue;
                        var keys = source.Programs[variant.ProgramIndex].Keywords;
                        directional ??= keys.Contains("DIRECTIONAL");
                        Require(variant.IsTierIndependent && directional == keys.Contains("DIRECTIONAL") &&
                            !keys.Any(k => k.Length == 0 || k.Any(char.IsWhiteSpace) || k == "ASSET_PIPELINE_COMPATIBILITY" ||
                                k.Contains("INSTANCING") &&
                                k != StereoOnly[0] && k != "INSTANCING_ON" || IsSupportedEngineColorSelector(k) &&
                                k != "VERTEXLIGHT_ON" && k != "SHADOWS_SCREEN" && !InstancedProbes.Contains(k)),
                            "Unsupported player unlit keyword or tier");
                        foreach (var key in keys.Where(IsSupportedEngineColorSelector))
                            Require(source.KeywordFlags[System.Array.IndexOf(source.KeywordNames, key)] == 0, "Local player engine keyword");
                        authored.Add(string.Join(" ", keys.Where(k => !IsSupportedEngineColorSelector(k)).OrderBy(k => k, StringComparer.Ordinal)));
                        probes |= keys.Contains("LIGHTPROBE_SH");
                        instances |= keys.Contains("INSTANCING_ON");
                        var rows = keys.Contains(StereoOnly[0]) ? result : mono;
                        if (rows == null || rows == mono && keys.Contains("INSTANCING_ON")) continue;
                        if (keys.Contains("VERTEXLIGHT_ON") || keys.Contains("SHADOWS_SCREEN"))
                        {
                            if (candidate.PackedCapture || StandaloneMeshes) (lightingVariants ??= new List<Unity2021PlayerVariant>()).Add(variant);
                            continue;
                        }
                        if (warmupKeys != null && stage == "progVertex" &&
                            !keys.Contains("INSTANCING_ON") && !keys.Contains("LIGHTPROBE_SH"))
                            warmupKeys.Add(string.Join(" ", keys.Where(k => k != StereoOnly[0]).OrderBy(k => k, StringComparer.Ordinal)));
                        string keyName = string.Join(" ", keys.OrderBy(k => k, StringComparer.Ordinal));
                        Require(!rows.ContainsKey(keyName), "Duplicate player unlit selector");
                        rows.Add(keyName, variant);
                    }
                    // URP need not select the old lighting permutations. Prove that erasing
                    // only these two keywords preserves every affected authored selector.
                    if (lightingVariants != null)
                        foreach (var variant in lightingVariants)
                        {
                            var stored = source.Programs[variant.ProgramIndex];
                            string key = string.Join(" ", stored.Keywords.Where(k => k != "VERTEXLIGHT_ON" && k != "SHADOWS_SCREEN")
                                .OrderBy(k => k, StringComparer.Ordinal));
                            var rows = stored.Keywords.Contains(StereoOnly[0]) ? result : mono;
                            Require(rows.TryGetValue(key, out var plain) &&
                                stored.ProgramType == source.Programs[plain.ProgramIndex].ProgramType &&
                                Number(variant.Record, "m_ShaderRequirements") == Number(plain.Record, "m_ShaderRequirements") &&
                                stored.Dxbc.AsSpan().SequenceEqual(source.Programs[plain.ProgramIndex].Dxbc) &&
                                source.Entries[variant.ParameterIndex].AsSpan().SequenceEqual(source.Entries[plain.ParameterIndex]),
                                "Packed capture selectors disagree on executable or bindings");
                        }
                    return result;
                }

                Unity2021OriginalPipelineSourceLayout Layout(Unity2021PlayerVariant variant, int stage, bool instanced, bool stereo)
                {
                    var program = source.Programs[variant.ProgramIndex];
                    program.RequireMetadataModel();
                    // Use the strict declared-field masks, without a preserved raw buffer view.
                    var layout = Unity2021OriginalPipelineSourceLayout.Read(source.Parameters[variant.ParameterIndex],
                        variant.CommonParameters, names, stage, stereo, null, allowMaterialArrays: instanced);
                    Require((stage == 1 ? layout.Plan.BaseBuffer.HasValue == instanced : !layout.Plan.BaseBuffer.HasValue || instanced) &&
                        (!instanced || Field(pass, "m_HasInstancingVariant").AsBool), "Player instance ownership differs");
                    foreach (var bank in layout.Buffers)
                    {
                        // UNITY_INSTANCING_BUFFER_START(X) emits X for an ordinary draw and
                        // UnityInstancing_X containing XArray for the native instanced pair.
                        bool materialArray = bank.BindingName.StartsWith("UnityInstancing_", StringComparison.Ordinal) &&
                            !bank.BindingName.StartsWith("UnityInstancing_PerDraw", StringComparison.Ordinal);
                        if (materialArray || IsUserGlobal(bank.BindingName) && bank.BindingName != "$Globals")
                        {
                            Require(instanced == materialArray && bank.Fields.Count > 0 && (bank.CommonByteSize == 0 ||
                                !instanced && bank.VariantByteSize == bank.CommonByteSize),
                                "Unqualified named material bank");
                            foreach (var f in bank.Fields)
                            {
                                Require(f.Rows == 1 && f.ArrayElements == 0 && f.UnityNumericType == 0 &&
                                    materialArray == (f.StructureName != null), "Unsupported named property shape");
                                CurrentUrpForwardAdapterProof.RequireAuthoredField(new RuntimeBufferParameter(f.BindingName,
                                    f.ByteOffset, f.Columns), fields, true, layout.Textures);
                            }
                            continue;
                        }
                        if (bank.BindingName != "$Globals")
                            Require(bank.Fields.All(f => !fields.ContainsKey(f.BindingName)), "Material shadows player engine input");
                        switch (bank.BindingName)
                        {
                            case "UnityStereoGlobals": case "UnityPerCamera": case "UnityPerDraw": break;
                            case "UnityPerFrame" when !stereo && bank.Fields.All(f => f.BindingName != "unity_StereoEyeIndex"):
                                break; // The player layout already qualified the original MONO matrices.
                            case Reflection when candidate.PackedCapture:
                                Require(allowLighting && stage == 0 && bank.Fields.Count == 1 &&
                                    bank.Fields[0].StructureName == null && bank.Fields[0].BindingName == "unity_SpecCube0_HDR" &&
                                    layout.Textures.Any(t => t.BindingName == "unity_SpecCube0"),
                                    "Expected a native reflection cube and its HDR decoding field");
                                LegacyNativePerDrawProfiles.PreserveReflection(LegacyNativePerDrawProfiles.Create(
                                    Reflection, bank.VariantByteSize, bank.Fields.Select(Parameter)));
                                break;
                            case "UnityDrawCallInfo": case "UnityInstancing_PerDraw0":
                                Require(instanced && (bank.BindingName == "UnityDrawCallInfo" ||
                                    bank.Fields.Count == 2 && bank.Fields.All(f => f.StructureName == "unity_Builtins0Array")),
                                    "Player unlit requires the original object array");
                                break;
                            case "UnityInstancing_PerDraw2":
                                Require(stage == 1 && instanced && program.Keywords.Contains("LIGHTPROBE_SH") &&
                                    bank.Fields.Count == ShFields.Length && bank.Fields.All(f => f.StructureName == "unity_Builtins2Array"),
                                    "Player unlit requires the original probe array");
                                break;
                            case Lighting:
                                Require(stage == 1 && !instanced && program.Keywords.Contains("LIGHTPROBE_SH") &&
                                    bank.VariantByteSize == BufferBytes && bank.Fields.All(f => f.UnityNumericType == 0 &&
                                        f.Rows == 1 && f.Columns == 4 && f.ArrayElements == 0 && f.StructureName == null &&
                                        f.ByteOffset >= FirstShRow * RowBytes &&
                                        f.ByteOffset == (FirstShRow + System.Array.IndexOf(ShFields, f.BindingName)) * RowBytes),
                                    "Player unlit requires another lighting producer");
                                break;
                            case "$Globals":
                                foreach (var f in bank.Fields)
                                {
                                    Require(f.Rows == 1 && f.ArrayElements == 0 && f.StructureName == null &&
                                        (f.UnityNumericType == (int)UnityShaderNumericType.Float32 ||
                                         f.UnityNumericType == (int)UnityShaderNumericType.Int32), "Unsupported player material field");
                                    RequireUnlitField(candidate, new RuntimeBufferParameter(f.BindingName,
                                        f.ByteOffset, f.Columns, numericType: (UnityShaderNumericType)f.UnityNumericType), fields, layout.Textures);
                                }
                                break;
                            default: throw new UnsupportedShaderException("Unowned player buffer: " + bank.BindingName);
                        }
                    }
                    foreach (var texture in layout.Textures)
                    {
                        if (candidate.PackedCapture && stage == 0 && !fields.ContainsKey(texture.BindingName))
                        {
                            if (texture.UnityDimension == (stereo ? 5 : 2) && (texture.BindingName == candidate.CaptureBinding ||
                                candidate.DepthCandidate && texture.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture)) continue;
                            if (texture.BindingName == "unity_SpecCube0" && layout.Buffers.Any(b => b.BindingName == Reflection))
                            {
                                int sampler = texture.SamplerRegister;
                                Require(texture.UnityDimension == 4 && sampler >= 0 && sampler < 16 &&
                                    layout.Textures.Count(t => t.SamplerRegister == sampler) == 1 &&
                                    D3D11TextureSamplerBindings.ReadPixelTextureSamplers(program.Dxbc, layout.Plan.Textures,
                                        layout.Plan.Samplers, texture.Register, allowCubeResourceInfo: true).SequenceEqual(new[] { sampler }),
                                    "Native cube sampler has another owner");
                                continue;
                            }
                        }
                        RequireUnlitTexture(candidate, texture, fields, program.Dxbc, stage);
                    }
                    return layout;
                }
            }

            // A tag belongs to the whole pass. Prove each applicable native pair, including
            // the default variant when the renderer does not request light probes.
            private void ProveUnlit(Candidate candidate, ShaderProgramLayout layout, Dictionary<long, string> indices,
                Func<long, string> name, List<AssetTypeValueField> authored, List<byte[]> programs, int[] owners)
            {
                var pass = candidate.Pass;
                var fields = UnlitProperties(authored);
                int ambientIndex = -1, environmentIndex = -1, depthIndex = -1;
                bool sampledBloom = false;
                bool ambient = nativeVariants && allowLighting && indices.ContainsValue(Lighting);
                if (candidate.NativeFog)
                    Require(!fields.Keys.Any(StereoBlitResult.IsBloomFogInput) &&
                        !ShaderSerializationSchema.NonModifiableTextures(candidate.Shader).Any(p => StereoBlitResult.IsBloomFogInput(Text(p, "first"))) &&
                        !indices.ContainsValue(CurrentUrpForwardAdapterProof.BloomEyeName) &&
                        !indices.ContainsValue(CurrentUrpForwardAdapterProof.BloomRatioName),
                        "Ambiguous fog-only global ownership");
                int nativeEye = candidate.NativeBloom ? PrepareBloomName(candidate, indices, fields) : -1;
                var names = Items(pass, "m_NameIndices");
                var monoVertices = StandaloneMeshes ? IndexStandaloneStages(candidate, layout, name, "progVertex") : null;
                var monoPixels = StandaloneMeshes ? IndexStandaloneStages(candidate, layout, name, "progFragment") : null;
                if (HasName(names, "DIRECTIONAL"))
                {
                    Pair(WithoutProbes);
                    if (HasName(names, "LIGHTPROBE_SH")) Pair(Selector);
                    if (candidate.Instanced || candidate.HasAuthoredInstancing)
                    {
                        Pair(Instanced);
                        if (HasName(names, "LIGHTPROBE_SH")) Pair(InstancedProbes);
                    }
                }
                else
                {
                    Pair(StereoOnly);
                    if (candidate.Instanced || candidate.HasAuthoredInstancing) Pair(InstancedStereo);
                    // Mesh, billboard, trail and animated material assignments can
                    // share a shader. Validate the GPU branch even if dormant now.
                    if (candidate.Route == ForwardRoute.ProceduralParticle) Pair(ParticleStereo);
                }

                Require(!candidate.PackedStereo || !candidate.DepthCandidate || candidate.NativeDepth,
                    "Projected depth pass lacks a qualified reader");
                Require(!candidate.NativeBloom || sampledBloom, "Bloom pass lacks a qualified texture reader");
                Require(!candidate.NativeFog || candidate.FogField, "Fog pass lacks a qualified field");

                void Pair(string[] selector)
                {
                    if (candidate.AuthoredSelectors == null) ProvePair(selector, null);
                    else foreach (var authored in candidate.AuthoredSelectors)
                        if (!candidate.SoftParticlesOff || !authored.Global.Contains(SoftParticles))
                            ProvePair(selector, authored);
                }

                void ProvePair(string[] selector, AuthoredSelector authored)
                {
                    var vertex = ReadStage(candidate, layout, pass, selector, name, "progVertex", 0, authored);
                    var pixel = ReadStage(candidate, layout, pass, selector, name, "progFragment", (int)vertex.Program.ProgramType + 2, authored);
                    Require(Number(vertex.Record, "m_ShaderRequirements") == Number(pixel.Record, "m_ShaderRequirements"),
                        "Unlit pair requires different shader capabilities");
                    bool instanced = selector == Instanced || selector == InstancedProbes || selector == InstancedStereo;
                    var vs = Stage(vertex.Record, vertex.Program, 1, instanced);
                    var ps = Stage(pixel.Record, pixel.Program, 0, instanced);
                    if (StandaloneMeshes && !instanced)
                    {
                        var monoVertex = MonoStage(monoVertices, vertex.Program, 1, 0);
                        var monoPixel = MonoStage(monoPixels, pixel.Program, 0, (int)monoVertex.Program.ProgramType + 2);
                        Require(Number(monoVertex.Record, "m_ShaderRequirements") == Number(monoPixel.Record, "m_ShaderRequirements"),
                            "Unlit MONO pair requires different shader capabilities");
                        RequireStandaloneMonoLink(candidate, monoVertex.Program, monoVertex.Layout.Plan, monoPixel.Program,
                            monoPixel.Layout.Plan, monoPixel.Layout.Textures, ps.Textures, monoPixel.Layout.Samplers);
                        RequireUnobservedLighting(monoVertex.Program, monoVertex.Layout, monoPixel.Program, selector);
                    }
                    if (instanced && !candidate.PackedStereo)
                    {
                        RequireVertexInstances(vs, nativeVariants && selector == InstancedProbes);
                        if (selector == InstancedProbes && ps.Arrays.Count != 0) RequireInstances(ps, true);
                        else Require(ps.Arrays.Count == 0, "Unlit fragment has an instance bank");
                    }
                    Require(!candidate.SoftParticlesOff || !ps.Textures.Any(t => t.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture),
                        "Non-soft particle selector needs a separate depth owner");
                    bool corrected = false;
                    if (candidate.OptionalVolume)
                        SelectDisabledVolume(candidate, name, vertex.Record, vertex.Program, pixel.Record, pixel.Program, ps);
                    else if (candidate.DepthCandidate && ps.Textures.Any(t => t.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture))
                    {
                        int register = RequireNativeDepthPair(candidate, vertex.Program, pixel.Program, vs, ps);
                        if (candidate.PackedStereo)
                        {
                            // One shader can own materials on both sides of the opaque
                            // copy. Bind the same caster depth for every reader.
                            if (depthIndex < 0) depthIndex = RegisterPassName(candidate, indices, StereoBlitResult.OpaqueDepthTexture);
                            BindOpaqueDepth(pixel, name, depthIndex, register);
                            corrected = true;
                        }
                        candidate.NativeDepth = true;
                    }
                    else corrected = CheckForwardLink(candidate, layout, name, vertex.Program, vs,
                        pixel.Record, pixel.Program, ps);
                    RequireUnobservedLighting(vertex.Program, vs, pixel.Program, selector);
                    bool lighting = PrepareAmbientFragment(pixel.Program, ps, ambient, selector == InstancedProbes, out bool hasVolume);
                    if (lighting)
                    {
                        if (ambientIndex < 0) ambientIndex = RegisterPassName(candidate, indices, BufferName);
                        RenameLighting(pixel.Program, pixel.Record, name);
                        BindLighting(pixel.Record, name, ambientIndex);
                        candidate.ProbeLighting = true;
                    }
                    var frame = ps.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == "UnityPerFrame"
                        && b.Layout.Members.Any(m => m.Parameter.Semantic == IndirectColor));
                    if (frame != null)
                    {
                        if (environmentIndex < 0) environmentIndex = RegisterPassName(candidate, indices, EnvironmentColor);
                        var binding = new BufferBindingEdit { SourceName = "UnityPerFrame", TargetName = "UnityPerFrame",
                            TargetSize = frame.Layout.ByteSize };
                        binding.ParameterNames.Add(IndirectColor, EnvironmentColor);
                        pixel.Program.Bindings = UnityBindings.Rewrite(pixel.Program, pixel.Record, name, new[] { binding }, null);
                        var group = Items(pixel.Record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "UnityPerFrame");
                        SetNumber(Field(Items(group, "m_VectorParams").Single(), "m_NameIndex"), environmentIndex);
                    }
                    if (lighting || hasVolume || candidate.OptionalVolume || frame != null || corrected)
                    {
                        UnityBindings.Validate(pixel.Program, pixel.Record, name);
                        ps = OriginalSpiPipelineSourceLayout.Read(pixel.Record, name, 0, true, instanced, false, pixel.Program.Dxbc);
                        // Recheck the complete capture link with the edited bindings before publication.
                        if (!candidate.OptionalVolume) CheckLink(vertex.Program, vs, pixel.Program, ps);
                        Store(pixel.Record, pixel.Program.Encode(), layout, programs, owners);
                    }
                    if (candidate.NativeBloom && ps.Textures.Any(t => t.BindingName == CurrentUrpForwardAdapterProof.BloomTextureName))
                    {
                        PrepareBloomPair(vertex.Record, vertex.Program, pixel.Record, pixel.Program, name, nativeEye);
                        sampledBloom = true;
                        var moved = OriginalSpiPipelineSourceLayout.Read(vertex.Record, name, 1, true, false, false, vertex.Program.Dxbc);
                        CheckLink(vertex.Program, moved, pixel.Program, ps);
                        Store(vertex.Record, vertex.Program.Encode(), layout, programs, owners);
                    }
                    else if (candidate.NativeBloom)
                        Require(!vs.Buffers.Any(b => b.Layout.Members.Any(m => CurrentUrpForwardAdapterProof.IsBloomFogField(m.Parameter.Semantic))),
                            "Bloom coordinates without a matching source");
                }

                void RequireUnobservedLighting(UnityProgram vertex, OriginalSpiPipelineSourceLayout vs, UnityProgram pixel, string[] selector)
                {
                    if (!vs.Buffers.Any(b => b.Layout.SourceBufferName == Lighting)) return;
                    Require(selector == Selector, "Unlit vertex SH requires a probe variant");
                    var bank = Buffer(vs, Lighting);
                    QualifyLightingBank(bank, vertex, vs, false, false, false, stage: 1);
                    // Keep the original SH arithmetic only if this complete pair ignores its result.
                    var proof = D3D11ProgramRetargeter.ValidateUnobservableVertexField(vertex.Dxbc,
                        new[] { pixel.Dxbc }, bank.Register, FirstShRow * RowBytes, ShFields.Length * RowBytes, out bool read);
                    if (proof.RejectionKind == ProgramRejectionKind.ResourceLimit)
                        RequireProgram(proof.RejectionKind, string.Join("; ", proof.Diagnostics));
                    Require(proof.Success && read, "Unlit vertex SH is not proven unobservable");
                }

                (AssetTypeValueField Record, UnityProgram Program, OriginalSpiPipelineSourceLayout Layout) MonoStage(
                    Dictionary<string, AssetTypeValueField> rows, UnityProgram stereo, int stage, int model)
                {
                    string key = AuthoredKey(stereo.Keywords.Where(k => k != StereoOnly[0]).OrderBy(k => k, StringComparer.Ordinal),
                        stereo.LocalKeywords.OrderBy(k => k, StringComparer.Ordinal));
                    Require(rows.TryGetValue(key, out var record) && record != null, "Missing or ambiguous static MONO selector");
                    var program = ReadProgram(candidate, layout, name, record, model);
                    var source = OriginalSpiPipelineSourceLayout.Read(record, name, stage, false, false, false, program.Dxbc);
                    ValidateUnlitStage(candidate, record, program, source, stage, false, name, fields, false, standaloneMono: true);
                    return (record, program, source);
                }

                OriginalSpiPipelineSourceLayout Stage(AssetTypeValueField record, UnityProgram program, int stage, bool instanced)
                {
                    bool procedural = candidate.Route == ForwardRoute.ProceduralParticle && program.Keywords.Contains(ProceduralKeyword);
                    var source = OriginalSpiPipelineSourceLayout.Read(record, name, stage, true, instanced, procedural, program.Dxbc);
                    if (procedural && stage == 1)
                        Require(source.Structured != null && source.Plan.BaseBuffer.HasValue && !fields.ContainsKey("unity_BaseInstanceID"),
                            "Particle instancing requires an engine-owned base and instance buffer");
                    ValidateUnlitStage(candidate, record, program, source, stage, instanced, name, fields, ambient, orderedMesh: candidate.PackedStereo && instanced);
                    return source;
                }
            }

            private static bool PrepareAmbientFragment(UnityProgram program, OriginalSpiPipelineSourceLayout ps,
                bool ambient, bool instancedProbes, out bool hasVolume)
            {
                var lighting = ps.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == Lighting);
                var volume = ps.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == ProbeVolume);
                var proxy = ps.Textures.SingleOrDefault(t => t.BindingName == ProbeTexture);
                Require((volume != null) == (proxy != null) &&
                    (volume == null || ambient && (lighting != null || instancedProbes && ps.Arrays.Count == 1)),
                    "A probe volume needs an ambient producer");
                if (lighting != null)
                {
                    Require(ambient && lighting.Layout.Members.All(m => ShFields.Contains(m.Parameter.Semantic, StringComparer.Ordinal)),
                        "Ambient fragment requires a separate lighting producer");
                    QualifyLightingBank(lighting, program, ps, volume != null, false, false);
                }
                if (volume != null)
                    program.Dxbc = DxbcCurrentNonProxyVolume.Adapt(program.Dxbc, ps.Plan,
                        volume.Register, proxy.Register, out _);
                hasVolume = volume != null;
                return lighting != null;
            }

            private static int RequireNativeDepthPair(Candidate candidate, UnityProgram vertex, UnityProgram pixel,
                OriginalSpiPipelineSourceLayout vs, OriginalSpiPipelineSourceLayout ps)
            {
                var depth = ps.Textures.Single(t => t.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture);
                if (!candidate.PackedStereo)
                {
                    Require(ps.Textures.Any(t => t.BindingName == candidate.CaptureBinding && t.UnityDimension == 5),
                        "Native depth requires the existing stereo capture and an ordinary sampler");
                    Vector(Buffer(ps, "$Globals"), OriginalSpiCaptureCameraAliasProof.DepthTexelSize);
                }
                RequireDepthLink(vertex, pixel, vs, ps, depth.Register, depth.SamplerRegister, depth.UnityDimension);
                return depth.Register;
            }

            private static void RequireDepthLink(UnityProgram vertex, UnityProgram pixel,
                OriginalSpiPipelineSourceLayout vs, OriginalSpiPipelineSourceLayout ps, int slot, int sampler, int dimension)
                => RequireDepthLink(vertex, pixel, vs.Plan, ps.Plan, slot, sampler, dimension);

            private static void RequireDepthLink(UnityProgram vertex, UnityProgram pixel,
                OriginalSpiPipelineStagePlan vs, OriginalSpiPipelineStagePlan ps, int slot, int sampler, int dimension)
            {
                Require(dimension == 5 && sampler >= 0 && sampler < 16, "Expected a sampled stereo depth texture");
                var eye = D3D11NativeCaptureArrayContract.Validate(vertex.Dxbc, pixel.Dxbc, slot, sampler);
                RequireProgram(eye.RejectionKind, "Native camera depth eye route: " + string.Join("; ", eye.Diagnostics));
                // Preserve nonterminal switches using the complete source-control proof.
                // An omitted hidden guard would need another runtime owner.
                var link = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(
                    new[] { vertex.Dxbc, pixel.Dxbc }, new[] { vs, ps }, out _, out var control);
                RequireProgram(link.RejectionKind, "Native camera depth source link: " + string.Join("; ", link.Diagnostics));
                Require(control.UniformExits.Count == 0, "Native depth cannot depend on a hidden camera exit");
            }

            private void ValidateUnlitStage(Candidate candidate, AssetTypeValueField record, UnityProgram program,
                OriginalSpiPipelineSourceLayout source, int stage, bool instanced, Func<long, string> name,
                Dictionary<string, AssetTypeValueField> fields, bool ambient, bool orderedMesh = false, bool stereoVertexLighting = false,
                bool standaloneMono = false)
            {
                int sceneDimension = standaloneMono ? 2 : 5;
                foreach (var group in Items(record, "m_ConstantBuffers"))
                {
                    string bank = name(Number(group, "m_NameIndex"));
                    switch (bank)
                    {
                        case Lighting:
                            if (stereoVertexLighting) break; // The caller proves and rebinds this stage's bank.
                            if (ambient && stage == 0 && !instanced) break;
                            Require(!orderedMesh && nativeVariants && stage == 1 && !instanced && !candidate.NativeBloom
                                && Buffer(source, bank).Layout.Members.All(m => ShFields.Contains(m.Parameter.Semantic, StringComparer.Ordinal)),
                                "Unlit mesh requires a separate lighting producer");
                            break;
                        case "UnityStereoGlobals": break; // Exact paired layout checked by Read.
                        case "UnityDrawCallInfo" when instanced && orderedMesh:
                        case "UnityInstancing_PerDraw0" when instanced && orderedMesh:
                            break; // The caller has validated the authored instance layout and program reads.
                        case "UnityInstancing_Props" when instanced && orderedMesh:
                            var props = source.Arrays.Single(a => a.GroupName == bank);
                            foreach (var parameter in props.Fields)
                                RequireUnlitField(candidate, parameter, fields, source.Textures);
                            break;
                        case "UnityDrawCallInfo" when stage == 0:
                        case "UnityInstancing_PerDraw2":
                            Require(instanced && ambient && program.Keywords.Contains("LIGHTPROBE_SH") &&
                                source.Arrays.Count == (stage == 0 ? 1 : 2), "Unowned per-instance probes");
                            break;
                        case "UnityDrawCallInfo" when source.Structured != null:
                            break;
                        case "UnityDrawCallInfo":
                        case "UnityInstancing_PerDraw0":
                            Require(instanced && stage == 1, "Unlit instance state requires a native vertex instance");
                            break;
                        case VolumeBank:
                            Require(candidate.OptionalVolume && stage == 0 && !instanced, "Unowned light volume");
                            break;
                        case ProbeVolume:
                            Require(ambient && stage == 0, "Unowned proxy volume");
                            break;
                        case "UnityReflectionProbes":
                            Require(nativeVariants && allowLighting && stage == 0, "No native reflection input");
                            goto case "UnityPerDraw";
                        case "UnityPerDraw":
                            var profile = LegacyNativePerDrawProfiles.Create(group, name);
                            foreach (var field in profile.Fields)
                                Require(!fields.ContainsKey(field.Source.Semantic), "Material shadows a native per-draw field");
                            var slot = Buffer(source, bank).Register;
                            // A declared float4 can carry fewer live lanes, e.g. unity_LODFade.xy.
                            if (!source.Plan.Buffers.Single(b => b.Register == slot).ReadableMasks.SequenceEqual(profile.SourceReadableMasks))
                                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, slot,
                                    profile.SourceReadableMasks, source.Plan.Textures);
                            break;
                        case "UnityPerCamera":
                        case "UnityPerFrame":
                            if (!standaloneMono && bank == "UnityPerFrame" && allowEnvironment && !candidate.Schema.IsPlayer &&
                                candidate.Unlit && stage == 0 && program.Keywords.Contains("_GLOSSYREFLECTIONS_OFF") &&
                                Items(group, "m_VectorParams").Any(m => name(Number(m, "m_NameIndex")) == IndirectColor))
                            {
                                // URP's reflection-disabled path supplies environment RGB. Alpha is different.
                                var color = Buffer(source, bank);
                                var member = color.Layout.Members.SingleOrDefault(m => m.Parameter.Semantic == IndirectColor);
                                Require(!candidate.SavedEnvironment && !fields.ContainsKey(IndirectColor) && !fields.ContainsKey(EnvironmentColor) &&
                                    !ShaderSerializationSchema.NonModifiableTextures(candidate.Shader).Any(p =>
                                        Text(p, "first") == EnvironmentColor || Text(p, "first") == IndirectColor) &&
                                    color.Layout.Members.Count == 1 && member != null && color.Layout.ByteSize == 96 &&
                                    member.Parameter.NumericType == UnityShaderNumericType.Float32 && member.Parameter.ByteOffset == 64 &&
                                    member.Parameter.ComponentCount == 4 && member.Parameter.ArrayCount == 0 && member.Parameter.MatrixRows == 0,
                                    "Unsupported indirect specular frame input");
                                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, color.Register,
                                    new[] { 0, 0, 0, 0, 7, 0 }, source.Plan.Textures);
                            }
                            else NativeCameraGlobals.Readable(group, name, !standaloneMono, fields);
                            break;
                        case "$Globals":
                            foreach (var field in Buffer(source, bank).Layout.Members)
                            {
                                if (stereoVertexLighting && stage == 1 && field.Parameter.Semantic == LightColor) continue;
                                if (source.Structured != null && NativeParticleField(field.Parameter, fields)) continue;
                                if (candidate.DepthCandidate && stage == 0 && field.Parameter.Semantic == OriginalSpiCaptureCameraAliasProof.DepthTexelSize &&
                                    source.Textures.Any(t => t.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture && t.UnityDimension == sceneDimension))
                                {
                                    if (standaloneMono) Vector(Buffer(source, bank), field.Parameter.Semantic);
                                    continue;
                                }
                                if ((candidate.NativeBloom || candidate.NativeFog) && IsNativeBloomScalar(field.Parameter, stage))
                                    candidate.FogField = true;
                                else RequireUnlitField(candidate, field.Parameter, fields, source.Textures);
                            }
                            break;
                        case "Props":
                            Require(nativeVariants && !instanced && !fields.ContainsKey(bank),
                                "Unexpected instanced or shadowed material group");
                            foreach (var member in Buffer(source, bank).Layout.Members)
                            {
                                Require(fields.ContainsKey(member.Parameter.Semantic), "Unowned material group field");
                                RequireUnlitField(candidate, member.Parameter, fields, source.Textures);
                            }
                            break;
                        default: throw new UnsupportedShaderException("Unlit mesh requires another producer: " + bank);
                    }
                }
                foreach (var t in source.Textures)
                {
                    if (candidate.DepthCandidate && stage == 0 && t.BindingName == OriginalSpiCaptureCameraAliasProof.DepthTexture && t.UnityDimension == sceneDimension) continue;
                    if (stage == 0 && (candidate.CaptureBinding != null && t.UnityDimension == sceneDimension && t.BindingName == candidate.CaptureBinding ||
                        candidate.NativeBloom && t.BindingName == CurrentUrpForwardAdapterProof.BloomTextureName)) continue;
                    if (stage == 0 && nativeVariants && allowLighting && !fields.ContainsKey(t.BindingName) &&
                        (t.BindingName == ProbeTexture && t.UnityDimension == 3 ||
                        LegacyNativePerDrawProfiles.Texture(t.BindingName, t.UnityDimension) != null &&
                            source.Buffers.Any(b => b.Layout.SourceBufferName == "UnityReflectionProbes"))) continue;
                    if (stage == 0 && candidate.OptionalVolume && (t.BindingName == VolumeTexture || t.BindingName == VolumePoints)) continue;
                    RequireUnlitTexture(candidate, t, fields, program.Dxbc, stage);
                }
            }
        }
    }
}
