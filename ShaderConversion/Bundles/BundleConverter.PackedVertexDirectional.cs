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
            private const string PackedVertexDirectionalMode = "UniversalForwardOnly";

            private static bool PackedVertexDirectionalInput(string name)
                => PackedEngineInput(name) || IsOwnedField(name) ||
                    name is "UnityPerCamera" or "UnityPerDraw" or "unity_ObjectToWorld" or "unity_WorldToObject";

            private bool TryRecordPackedVertexDirectional(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField form, List<AssetTypeValueField> passes)
            {
                if (passes.Count != 1 || !TryLegacyQueue(Items(form, "m_SubShaders")[0], out _) || Text(form, "m_FallbackName").Length != 0 ||
                    Items(form, "m_Dependencies").Count != 0 || Items(shader, "m_Dependencies").Count != 0)
                    return false;
                var pass = passes[0];
                var state = Field(pass, "m_State");
                var tags = Items(Field(state, "m_Tags"), "tags").Where(IsLightMode).ToArray();
                var names = Items(pass, "m_NameIndices");
                if (!IsD3D11Pass(pass, schema)) return false;
                if (tags.Length != 1 || !Text(tags[0], "second").Equals(LegacyMode, StringComparison.OrdinalIgnoreCase) ||
                    Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                    Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode) ||
                    Text(pass, "m_UseName").Length != 0 || Text(pass, "m_TextureName").Length != 0 ||
                    Text(state, "m_Name").Equals(PackedVertexDirectionalMode, StringComparison.OrdinalIgnoreCase) ||
                    ShaderSerializationSchema.ProceduralInstancing(pass) ||
                    GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage)) ||
                    !HasName(names, Lighting) || !HasName(names, Direction) || HasName(names, LightColor))
                    return false;

                candidates.Add(id, new Candidate
                {
                    Shader = shader, Pass = pass, Schema = schema, Route = ForwardRoute.PackedVertexDirectional,
                    TargetMode = PackedVertexDirectionalMode, RequiresRenderer = true
                });
                return true;
            }

            private void PreparePackedVertexDirectional(Candidate candidate, List<byte[]> pending)
            {
                Require(pending == null && !candidate.Instanced && candidate.Renderer &&
                    candidate.PlayerKeywords != null && candidate.PlayerKeywords.SetEquals(new[] { "" }),
                    "Packed directional vertex requires ordinary mesh owners without authored selectors");
                var tree = candidate.Shader.Clone();
                var inspection = Unity2021ShaderSchema.Inspect(tree, out var table);
                var form = Field(tree, "m_ParsedForm");
                var authored = UnlitProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                var passes = Array(Field(Items(form, "m_SubShaders").Single(), "m_Passes"));
                var original = passes.Children.Single();
                var names = ReadPassNames(original);
                Require(inspection.StageCounts.SequenceEqual(new long[] { 2 }) &&
                    inspection.KeywordNames.All(PackedEngineKeyword) && inspection.KeywordFlags.All(f => f == 0) &&
                    !authored.Keys.Any(PackedVertexDirectionalInput) &&
                    !ShaderSerializationSchema.NonModifiableTextures(tree).Any(p => PackedVertexDirectionalInput(Text(p, "first"))) &&
                    !names.Values.Contains(CurrentView) && !names.Values.Contains(BufferName),
                    "Packed directional vertex has unsupported stages/selectors or a competing input owner");

                var vs = Select("progVertex", 15);
                var ps = Select("progFragment", 17);
                var vertex = inspection.Programs[vs.ProgramIndex];
                var pixel = inspection.Programs[ps.ProgramIndex];
                vertex.RequireMetadataModel();
                pixel.RequireMetadataModel();
                Require(Number(vs.Record, "m_ShaderRequirements") == Number(ps.Record, "m_ShaderRequirements"),
                    "Packed directional vertex requires matching SM4 programs");

                var vp = Unity2021OriginalSourceLayout.Read(inspection.Parameters[vs.ParameterIndex], vs.CommonParameters, names, 1, true);
                var pp = Unity2021OriginalSourceLayout.Read(inspection.Parameters[ps.ParameterIndex], ps.CommonParameters, names, 0, true);
                var link = D3D11Original2021Source.ValidateRoutedLink(vertex.Dxbc, vp.Plan, pixel.Dxbc, pp.Plan);
                RequireProgram(link.RejectionKind, "Packed directional vertex link: " + string.Join("; ", link.Diagnostics));
                Require(vp.Buffers.Count == 5 && vp.Textures.Count == 0 &&
                    vp.Buffers.All(b => b.BindingName is "$Globals" or "UnityPerCamera" or "UnityPerDraw" or LegacyView or Lighting) &&
                    pp.Buffers.Count <= 1 && pp.Buffers.All(b => b.BindingName == "$Globals"),
                    "Packed directional vertex uses an unprovided bank or vertex resource");
                var frameTime = vp.Buffers.Single(b => b.BindingName == "UnityPerCamera");
                var objectMatrix = vp.Buffers.Single(b => b.BindingName == "UnityPerDraw");
                Require(frameTime.Fields.Count == 1 && objectMatrix.Fields.Count == 1 &&
                    objectMatrix.Fields[0] is { BindingName: "unity_ObjectToWorld", Rows: 4, Columns: 4,
                        ArrayElements: 0, ByteOffset: 0, UnityNumericType: 0, StructureName: null },
                    "Packed directional vertex uses unsupported camera or per-draw fields");
                RequireVector(frameTime, "_Time", 0);
                foreach (var globals in vp.Buffers.Concat(pp.Buffers).Where(b => b.BindingName == "$Globals"))
                    foreach (var f in globals.Fields)
                        CurrentUrpForwardAdapterProof.RequireAuthoredField(Parameter(f), authored, true, pp.Textures);
                foreach (var t in pp.Textures)
                    Require(t.UnityDimension == 2 && authored.TryGetValue(t.BindingName, out var property) &&
                        Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2,
                        "Packed directional vertex needs an authored 2D texture property");

                var light = vp.Buffers.Single(b => b.BindingName == Lighting);
                Require(light.VariantByteSize == BufferBytes, "Packed directional vertex light bank extent differs");
                RequireVector(light, Direction, 0);
                var masks = new int[BufferBytes / RowBytes];
                foreach (var f in light.Fields)
                {
                    int index = System.Array.IndexOf(ShFields, f.BindingName);
                    int row = f.BindingName == Direction ? 0 : FirstShRow + index;
                    Require(f.BindingName == Direction || index >= 0, "Packed directional vertex needs another lighting producer");
                    RequireVector(light, f.BindingName, row * RowBytes);
                    masks[row] = 15;
                }
                Require(DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(vertex.Dxbc, 1, light.Register, masks, vp.Plan.Textures),
                    "Packed directional vertex does not consume its light bank");

                // Keep the original pass and keyword table for existing pass-index owners.
                // The new pass matches only SPI; every accepted non-stereo engine selector is equivalent.
                var derived = original.Clone();
                var state = Field(derived, "m_State");
                Field(state, "m_Name").AsString = candidate.TargetMode;
                Field(Items(Field(state, "m_Tags"), "tags").Single(IsLightMode), "second").AsString = candidate.TargetMode;
                Field(derived, "m_HasInstancingVariant").AsBool = false;
                foreach (var owner in candidate.Schema.HasStageKeywordMasks
                    ? GraphicsStages.Take(2).Select(stage => Field(derived, stage)) : new[] { derived })
                    KeepStereoOnly(owner, "m_SerializedKeywordStateMask");

                var derivativeNames = Items(derived, "m_NameIndices");
                foreach (var pair in derivativeNames)
                {
                    var name = Field(pair, "first");
                    if (name.AsString == LegacyView) name.AsString = CurrentView;
                    else if (name.AsString == Lighting) name.AsString = BufferName;
                }
                derivativeNames.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));

                var programs = new List<byte[]>(inspection.Entries);
                var vertexParameters = Unity2021Parameters.Parse(inspection.Entries[vs.ParameterIndex]);
                var dxbc = RelocatePackedView(vp, vertexParameters, vertex.Dxbc);
                vertexParameters.Groups.Single(b => b.Name == Lighting).Name = BufferName;
                foreach (var binding in vertexParameters.Bindings.Where(b => b.Kind == 1 && b.Name == Lighting))
                    binding.Name = BufferName;
                var validation = D3D11ProgramValidator.Validate(dxbc);
                RequireProgram(validation.RejectionKind, "Packed directional vertex derivative: " + string.Join("; ", validation.Diagnostics));
                Append(vs, vertex, dxbc, vertexParameters.Encode());
                Append(ps, pixel, pixel.Dxbc, null);
                ReplaceArray(passes, passes.Children.Concat(new[] { derived }).ToList());
                table.Write(programs);
                var output = Unity2021ShaderSchema.Inspect(tree, out _, converted: true);
                RequirePreserved(output.Entries.Count == inspection.Entries.Count + 3 &&
                    output.Variants.Count == inspection.Variants.Count + 2 &&
                    output.Entries.Zip(programs, (stored, proved) => stored.SequenceEqual(proved)).All(equal => equal),
                    "Packed directional vertex did not preserve the original table and appended associations");
                candidate.Shader = tree;

                Unity2021PlayerVariant Select(string stage, int model)
                {
                    var common = Field(Field(original, stage), "m_CommonParameters");
                    var variants = inspection.Variants.Where(v => ReferenceEquals(v.CommonParameters, common)).ToArray();
                    var allowed = new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "STEREO_INSTANCING_ON", "VERTEXLIGHT_ON" };
                    bool HasStereo(string[] keys) => keys.Contains(StereoOnly[0]);
                    Require(variants.Length > 0 && variants.All(v =>
                    {
                        var keys = inspection.Programs[v.ProgramIndex].Keywords;
                        return v.IsTierIndependent && keys.Contains("DIRECTIONAL") && keys.All(allowed.Contains) &&
                            inspection.Programs[v.ProgramIndex].ProgramType == model;
                    }), "Packed directional vertex has an unsupported active selector");
                    Unity2021PlayerVariant selected = null;
                    foreach (var mode in variants.GroupBy(v => HasStereo(inspection.Programs[v.ProgramIndex].Keywords)))
                    {
                        var first = mode.First();
                        Require(mode.Count(v =>
                        {
                            var keys = inspection.Programs[v.ProgramIndex].Keywords;
                            return keys.Length == (mode.Key ? 2 : 1);
                        }) == 1 && mode.All(v =>
                            inspection.Programs[v.ProgramIndex].Dxbc.SequenceEqual(inspection.Programs[first.ProgramIndex].Dxbc) &&
                            inspection.Entries[v.ParameterIndex].SequenceEqual(inspection.Entries[first.ParameterIndex]) &&
                            Number(v.Record, "m_ShaderRequirements") == Number(first.Record, "m_ShaderRequirements")),
                            "Packed directional vertex selectors have different programs or bindings");
                        if (mode.Key) selected = first;
                    }
                    Require(selected != null, "Packed directional vertex needs authored SPI");
                    return selected;
                }

                void KeepStereoOnly(AssetTypeValueField owner, string field)
                {
                    var keys = Array(Field(owner, field));
                    ReplaceArray(keys, keys.Children.Where(k => inspection.KeywordNames[checked((int)Number(k))] == StereoOnly[0]).ToList());
                }

                void Append(Unity2021PlayerVariant variant, UnityProgram source, byte[] code, byte[] parameters)
                {
                    var record = variant.Record.Clone();
                    var reference = variant.ParameterReference.Clone();
                    var program = source.Clone();
                    program.Dxbc = code;
                    program.Keywords = StereoOnly.ToArray();
                    KeepStereoOnly(record, "m_KeywordIndices");
                    RequireLimit(programs.Count <= UnityProgramTable.MaximumOutputProgramCount - 2, "Packed directional vertex output table limit");
                    if (parameters != null)
                    {
                        SetNumber(reference, programs.Count);
                        programs.Add(parameters);
                    }
                    SetNumber(Field(record, "m_BlobIndex"), programs.Count);
                    programs.Add(program.Encode());
                    var stage = Field(derived, variant.StageName);
                    var rows = Items(stage, "m_PlayerSubPrograms");
                    var refs = Items(stage, "m_ParameterBlobIndices");
                    for (int i = 0; i < rows.Count; i++)
                    {
                        ReplaceArray(Array(rows[i]), i == variant.Bucket ? new List<AssetTypeValueField> { record } : new List<AssetTypeValueField>());
                        ReplaceArray(Array(refs[i]), i == variant.Bucket ? new List<AssetTypeValueField> { reference } : new List<AssetTypeValueField>());
                    }
                }
            }
        }
    }
}
