using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
            internal void ValidatePackedUnshadowedScene(AssetsManager manager, AssetsFileInstance assets, CancellationToken token)
            {
                List<long> excluded = null;
                foreach (var pair in candidates)
                {
                    var candidate = pair.Value;
                    if (candidate.Route != ForwardRoute.UnshadowedMesh || !candidate.Schema.IsPlayer || !HasOwner(candidate)) continue;
                    if (excluded == null)
                    {
                        // Validate the shared light supply once, only if a packed base pass consumes it.
                        token.ThrowIfCancellationRequested();
                        var lights = assets.file.GetAssetsOfType(AssetClassID.Light);
                        if (lights.Count == 1 && assets.file.GetAssetsOfType(AssetClassID.LightProbeGroup).Count == 0)
                        {
                            var light = manager.GetBaseField(assets, lights[0]);
                            if (Number(light, "m_Type") == 1 && Number(light, "m_Lightmapping") == 4 &&
                                Number(light, "m_RenderingLayerMask") == 1 &&
                                Number(Field(light, "m_CullingMask"), "m_Bits") == uint.MaxValue &&
                                NullPointer(light, "m_Cookie") && !Field(light, "m_UseColorTemperature").AsBool) return;
                        }
                        excluded = new List<long>();
                    }
                    excluded.Add(pair.Key);
                }
                if (excluded != null) foreach (long id in excluded) Exclude(id);
            }

            private static void PreparePackedUnshadowedMesh(Candidate candidate, List<byte[]> pending)
            {
                Require(pending == null && candidate.Renderer && (candidate.PlayerKeywords.Count == 1 && candidate.PlayerKeywords.Contains(string.Empty)),
                    "Packed unshadowed pair needs ordinary unkeyed mesh owners");
                var tree = candidate.Shader.Clone();
                var inspection = Unity2021ShaderSchema.Inspect(tree, out var table);
                var form = Field(tree, "m_ParsedForm");
                var authored = UnlitProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                var passes = Array(Field(Items(form, "m_SubShaders")[0], "m_Passes"));
                var sourcePass = passes.Children[0];
                Require(IsD3D11Pass(sourcePass, candidate.Schema), "Player base pass requires D3D11");
                var names = ReadPassNames(sourcePass);
                Require(inspection.StageCounts.SequenceEqual(new long[] { 2 }) &&
                    !authored.Keys.Any(PackedVertexDirectionalInput) &&
                    !ShaderSerializationSchema.NonModifiableTextures(tree).Any(p => PackedVertexDirectionalInput(Text(p, "first"))) &&
                    !names.Values.Any(n => n is CurrentView or BufferName or ColorName),
                    "Packed unshadowed pair has an incompatible binding owner");
                var vr = Select("progVertex", 15);
                var pr = Select("progFragment", 17);
                Require(Number(vr.Record, "m_ShaderRequirements") == Number(pr.Record, "m_ShaderRequirements"),
                    "Packed unshadowed pair shader requirements differ");
                var vertex = inspection.Programs[vr.ProgramIndex];
                var pixel = inspection.Programs[pr.ProgramIndex];
                vertex.RequireMetadataModel();
                pixel.RequireMetadataModel();
                var vp = ReadLayout(vr, 1);
                var pp = ReadLayout(pr, 0);
                var link = D3D11Original2021Source.ValidateRoutedLink(vertex.Dxbc, vp.Plan, pixel.Dxbc, pp.Plan);
                RequireProgram(link.RejectionKind, "Packed unshadowed pair: " + string.Join("; ", link.Diagnostics));
                Require(new HashSet<string>(vp.Buffers.Select(b => b.BindingName), StringComparer.Ordinal)
                        .SetEquals(new[] { "$Globals", "UnityPerDraw", Lighting, LegacyView }) &&
                    new HashSet<string>(pp.Buffers.Select(b => b.BindingName), StringComparer.Ordinal)
                        .SetEquals(new[] { "$Globals", Lighting, Reflection, ProbeVolume }) &&
                    vp.Textures.Count == 0,
                    "Packed unshadowed pair needs exact native and material banks");
                foreach (var field in vp.Buffers.Single(b => b.BindingName == "$Globals").Fields)
                    CurrentUrpForwardAdapterProof.RequireAuthoredField(Parameter(field), authored, true);
                var globals = pp.Buffers.Single(b => b.BindingName == "$Globals");
                foreach (var field in globals.Fields.Where(f => f.BindingName != LightColor))
                    CurrentUrpForwardAdapterProof.RequireAuthoredField(Parameter(field), authored, true);
                var lightColor = globals.Fields.SingleOrDefault(f => f.BindingName == LightColor);
                Require(lightColor != null && lightColor.ByteOffset % RowBytes == 0, "Packed main light color is missing or unaligned");
                RequireVector(globals, LightColor, lightColor.ByteOffset);
                var vrProbes = vp.Buffers.Single(b => b.BindingName == Lighting);
                var prProbes = pp.Buffers.Single(b => b.BindingName == Lighting);
                Require(vrProbes.Fields.Count == 4 && prProbes.Fields.Count == 5,
                    "Packed unshadowed pair needs the split SH9 calculation");
                for (int i = 0; i < ShFields.Length; i++)
                    RequireVector(i < 3 ? prProbes : vrProbes, ShFields[i], (FirstShRow + i) * RowBytes);
                RequireVector(prProbes, Direction, 0);
                RequireVector(prProbes, OcclusionSelector, ColorRow * RowBytes);
                ValidateLighting(vp, vertex.Dxbc, false, false);
                ValidateLighting(pp, pixel.Dxbc, false, true);
                var reflection = pp.Buffers.Single(b => b.BindingName == Reflection);
                LegacyNativePerDrawProfiles.PreserveReflection(LegacyNativePerDrawProfiles.Create(
                    Reflection, reflection.VariantByteSize, reflection.Fields.Select(Parameter)));
                var volume = pp.Buffers.Single(b => b.BindingName == ProbeVolume);
                Require(volume.VariantByteSize == 112, "Packed probe volume extent differs");
                RequireVector(volume, "unity_ProbeVolumeParams", 0);
                LegacyProbeVolumeProfiles.Create(volume.Fields.Select(Parameter));
                var proxy = pp.Textures.SingleOrDefault(t => t.BindingName == ProbeTexture);
                Require(proxy != null && proxy.UnityDimension == 3, "Packed probe-volume texture differs");
                foreach (var texture in pp.Textures.Where(t => t.BindingName is not (ProbeTexture or "unity_SpecCube0" or "unity_SpecCube1")))
                    Require(texture.UnityDimension == 2 && authored.TryGetValue(texture.BindingName, out var property) &&
                        Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2,
                        "Packed unshadowed pair has an unknown texture owner");

                var p = pp.Plan;
                var pixelPlan = new OriginalSpiPipelineStagePlan(0, true, p.Buffers, p.Textures, p.Samplers,
                    p.StereoBuffer, p.StereoBanks, p.BaseBuffer);
                byte[] pixelCode = D3D11CurrentUrpForwardAdapter.AdaptStructuralUnshadowed(pixel.Dxbc, pixelPlan,
                    new D3D11CurrentUrpForwardAdapter.Addresses { ColorBuffer = globals.Register, ColorRow = lightColor.ByteOffset / RowBytes,
                        LightBuffer = prProbes.Register, LightRow = 0, SelectorBuffer = prProbes.Register, SelectorRow = ColorRow,
                        Volume = volume.Register, VolumeTexture = proxy.Register });
                ValidateLighting(pp, pixelCode, false, true, output: true);
                try { CurrentUrpForwardAdapterProof.ReadReflectionSamplers(pixel.Dxbc, pixelCode, p, pp.Textures,
                    System.Array.Empty<OriginalSpsSourceSampler>()); }
                catch (System.IO.InvalidDataException e) { throw new UnsupportedShaderException(e.Message); }

                var derived = sourcePass.Clone();
                var state = Field(derived, "m_State");
                Field(state, "m_Name").AsString = MeshFallbackMode;
                Field(Items(Field(state, "m_Tags"), "tags").Single(IsLightMode), "second").AsString = MeshFallbackMode;
                Field(derived, "m_HasInstancingVariant").AsBool = false;
                if (!candidate.Schema.HasStageKeywordMasks) KeepStereo(derived, "m_SerializedKeywordStateMask");
                var derivativeNames = Array(Field(derived, "m_NameIndices"));
                foreach (var pair in derivativeNames.Children)
                {
                    var name = Field(pair, "first");
                    name.AsString = Alias(name.AsString);
                }
                derivativeNames.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
                var entries = new List<byte[]>(inspection.Entries);
                Append(vr, vertex, vertex.Dxbc);
                Append(pr, pixel, pixelCode);
                ReplaceArray(passes, passes.Children.Concat(new[] { derived }).ToList());
                table.Write(entries);
                var output = Unity2021ShaderSchema.Inspect(tree, out _, converted: true);
                RequirePreserved(output.Entries.Count == inspection.Entries.Count + 4 &&
                    output.Variants.Count == inspection.Variants.Count + 2 &&
                    output.Entries.Zip(entries, (a, b) => a.SequenceEqual(b)).All(equal => equal),
                    "Packed unshadowed derivative did not preserve the source programs");
                candidate.Shader = tree;

                Unity2021PlayerVariant Select(string stage, int type)
                {
                    var common = Field(Field(sourcePass, stage), "m_CommonParameters");
                    var variants = inspection.Variants.Where(v => ReferenceEquals(v.CommonParameters, common)).ToArray();
                    string[] allowed = { "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "STEREO_INSTANCING_ON", "VERTEXLIGHT_ON" };
                    Require(variants.All(v => inspection.Programs[v.ProgramIndex].Keywords.All(key =>
                        allowed.Contains(key) && inspection.KeywordFlags[System.Array.IndexOf(inspection.KeywordNames, key)] == 0)),
                        "Packed unshadowed base has an independent authored selector");
                    var matches = variants.Where(v => inspection.Programs[v.ProgramIndex].Keywords
                        .OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(Selector)).ToArray();
                    Require(matches.Length == 1 && matches[0].IsTierIndependent && inspection.Programs[matches[0].ProgramIndex].ProgramType == type,
                        "Missing exact tier-independent packed directional/probe/SPI stage");
                    return matches[0];
                }

                Unity2021OriginalSourceLayout ReadLayout(Unity2021PlayerVariant variant, int stage)
                    => Unity2021OriginalSourceLayout.Read(inspection.Parameters[variant.ParameterIndex], variant.CommonParameters, names, stage, true);

                void KeepStereo(AssetTypeValueField owner, string field)
                {
                    var keys = Array(Field(owner, field));
                    ReplaceArray(keys, keys.Children.Where(k => inspection.KeywordNames[checked((int)Number(k))] == StereoOnly[0]).ToList());
                }

                void Append(Unity2021PlayerVariant variant, UnityProgram source, byte[] code)
                {
                    var parameters = Unity2021Parameters.Parse(inspection.Entries[variant.ParameterIndex]);
                    if (variant.StageName == "progVertex")
                        code = RelocatePackedUnshadowedView(vp, parameters, code);
                    foreach (var group in parameters.Groups)
                    {
                        group.Name = Alias(group.Name);
                        foreach (var field in group.Parameters) field.Name = Alias(field.Name);
                    }
                    foreach (var binding in parameters.Bindings) binding.Name = Alias(binding.Name);
                    var validation = D3D11ProgramValidator.Validate(code);
                    RequireProgram(validation.RejectionKind, "Packed unshadowed derivative: " + string.Join("; ", validation.Diagnostics));
                    var program = source.Clone();
                    program.Dxbc = code;
                    program.Keywords = StereoOnly.ToArray();
                    var record = variant.Record.Clone();
                    KeepStereo(record, "m_KeywordIndices");
                    var reference = variant.ParameterReference.Clone();
                    RequireLimit(entries.Count <= UnityProgramTable.MaximumOutputProgramCount - 2, "Packed unshadowed output table limit");
                    SetNumber(reference, entries.Count);
                    entries.Add(parameters.Encode());
                    SetNumber(Field(record, "m_BlobIndex"), entries.Count);
                    entries.Add(program.Encode());
                    var stage = Field(derived, variant.StageName);
                    if (candidate.Schema.HasStageKeywordMasks) KeepStereo(stage, "m_SerializedKeywordStateMask");
                    var rows = Items(stage, "m_PlayerSubPrograms");
                    var refs = Items(stage, "m_ParameterBlobIndices");
                    for (int i = 0; i < rows.Count; i++)
                    {
                        ReplaceArray(Array(rows[i]), i == variant.Bucket ? new List<AssetTypeValueField> { record } : new List<AssetTypeValueField>());
                        ReplaceArray(Array(refs[i]), i == variant.Bucket ? new List<AssetTypeValueField> { reference } : new List<AssetTypeValueField>());
                    }
                }
            }

            private static string Alias(string name) => name switch
            {
                LegacyView => CurrentView,
                Lighting => BufferName,
                OcclusionSelector => ColorName,
                _ => name
            };

            private static byte[] RelocatePackedUnshadowedView(Unity2021OriginalSourceLayout layout, Unity2021Parameters parameters, byte[] code)
            {
                var stereo = layout.Buffers.Single(b => b.BindingName == LegacyView);
                Require(stereo.CommonByteSize == 0 && stereo.Fields.Count == 2 &&
                    layout.Plan.StereoBanks.Count == 2, "Packed unshadowed vertex stereo bank differs");
                var group = parameters.Groups.Single(b => b.Name == LegacyView);
                var rows = new Dictionary<int, int>(10);
                foreach (var field in group.Parameters)
                {
                    var (source, target, count) = field.Name switch
                    {
                        "unity_StereoMatrixVP" => (24, 32, 8),
                        "unity_StereoWorldSpaceCameraPos" => (64, 64, 2),
                        _ => throw new UnsupportedShaderException("Unexpected packed unshadowed stereo field")
                    };
                    Require(layout.Plan.StereoBanks.Any(b => b.SourceRow == source && b.RowCount == count),
                        "Packed unshadowed stereo field offsets differ");
                    for (int row = 0; row < count; row++) rows.Add(source + row, target + row);
                    field.Offset = target * RowBytes;
                }
                group.Size = 1056;
                return D3D11CurrentUrpStereoAdapter.Relocate(code, 1, stereo.Register, rows);
            }
        }
    }
}
