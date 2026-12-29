using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using static ShaderConversion.CurrentUrpForwardAdapterProof;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private static readonly (string Field, int Stage)[] StaticGeometryStages =
                { ("progVertex", 1), ("progGeometry", 2), ("progFragment", 0) };

            // A separately tagged shadow caster is not a second color draw. Keep
            // the authored mono and stereo choices, including geometry variants
            // whose vertex and fragment programs happen to be identical.
            private bool TryRecordMeshGeometry(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField sub, List<AssetTypeValueField> passes)
            {
                if (passes.Count is < 1 or > 2 ||
                    Number(passes[0], "m_ProgramMask") != 14 && (passes.Count == 1 || Number(passes[1], "m_ProgramMask") != 14) ||
                    !TryLegacyQueue(sub, out var queue) ||
                    ShaderDependencyRequirements.HasDeclarations(shader) || ShaderSerializationSchema.NonModifiableTextures(shader).Count != 0)
                    return false;
                int queueIndex = SceneColorPlan.RenderQueue(-1, queue);
                if (queueIndex is < 0 or > 5000) return false;
                AssetTypeValueField color = null;
                foreach (var pass in passes)
                {
                    if (Number(pass, "m_Type") != 0 || Text(pass, "m_UseName").Length != 0 || Text(pass, "m_TextureName").Length != 0 ||
                        !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode)) return false;
                    var state = Field(pass, "m_State");
                    var tags = Items(Field(state, "m_Tags"), "tags").Where(IsLightMode).ToList();
                    if (tags.Count != 1) return false;
                    var mode = Text(tags[0], "second");
                    if (mode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) continue;
                    if (color != null || !mode.Equals(LegacyMode, StringComparison.OrdinalIgnoreCase) ||
                        Number(pass, "m_ProgramMask") != 14 ||
                        Field(pass, "m_HasInstancingVariant").AsBool || ShaderSerializationSchema.ProceduralInstancing(pass) ||
                        GraphicsStages.Skip(3).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage))) return false;
                    color = pass;
                }
                if (color == null) return false;
                var draw = Field(color, "m_State");
                bool legacyRepair = passes.Count == 1 && queueIndex <= LastOpaqueQueue &&
                    Fixed(draw, "zWrite", 1) && Fixed(Field(draw, "rtBlend0"), "colMask", 15) && StaticSelectors(color);
                if (!legacyRepair && Field(draw, "lighting").AsBool) return false;
                candidates.Add(id, new Candidate
                {
                    Shader = shader, Schema = schema, Pass = color,
                    Route = legacyRepair ? ForwardRoute.StaticGeometry : ForwardRoute.UnlitGeometry,
                    RequiresRenderer = true, Unlit = true, AllowUserInputs = !legacyRepair && preserveUnlitGlobals
                });
                return true;
            }

            // The older markerless repair collapses equivalent engine selectors
            // only. Authored choices and sampled inputs require the full link.
            private static bool StaticSelectors(AssetTypeValueField pass)
            {
                var names = ReadPassNames(pass);
                foreach (var stage in StaticGeometryStages)
                    foreach (var row in Items(Field(pass, stage.Field), "m_SubPrograms"))
                    {
                        if (Items(row, "m_TextureParams").Count != 0 || Items(row, "m_LocalKeywordIndices").Count != 0) return false;
                        foreach (var token in Items(row, "m_GlobalKeywordIndices"))
                            if (!IsSupportedEngineColorSelector(ResolveName(names, Number(token)))) return false;
                    }
                return true;
            }

            private bool IsUnlitGeometryMaterial(AssetTypeValueField material, Candidate candidate)
            {
                if (!PreservesMeshQueue(material) || Field(material, "m_EnableInstancingVariants").AsBool ||
                    Items(material, "disabledShaderPasses").Count != 0 || !QualifyAuthoredMaterialKeywords(candidate, material)) return false;
                foreach (var group in Field(material, "m_SavedProperties").Children)
                    foreach (var value in Array(group).Children)
                    {
                        string name = Text(value, "first");
                        if (IsGeometryInput(name)) return false;
                        if (name == LegacyOriginalAudioTextureProfile.Semantic) candidate.SavedAudio = true;
                    }
                return true;
            }

            private static bool IsGeometryInput(string name)
                => IsTessellatedNativeInput(name) || name.StartsWith("unity_", StringComparison.Ordinal) ||
                    name is "_WorldSpaceCameraPos" or "_SinTime" or "_CosTime" or "_ScreenParams" or "_ZBufferParams" or "glstate_matrix_projection";

            private void PrepareUnlitGeometry(Candidate candidate, string version)
            {
                var tree = candidate.Shader.Clone();
                var form = Field(tree, "m_ParsedForm");
                var properties = IndexOriginalSpiProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                Require(!properties.Keys.Any(IsGeometryInput), "Material owns a geometry camera or transform input");
                var pass = candidate.Pass.Clone();
                var names = ReadPassNames(pass);
                string Name(long key) => ResolveName(names, key);
                var copy = new Candidate { Pass = pass };
                long Index(string key)
                {
                    foreach (var pair in names) if (pair.Value == key) return pair.Key;
                    return RegisterPassName(copy, names, key);
                }
                Require(!names.ContainsValue("UnityStereoViewBuffer"), "Existing current geometry camera bank");
                var table = ShaderProgramLayout.Read(tree, candidate.Schema.EntrySize, version, true);
                var output = table.TargetPrograms.ToList();
                var rows = new Dictionary<string, AssetTypeValueField[]>(StringComparer.Ordinal);
                for (int i = 0; i < StaticGeometryStages.Length; i++)
                {
                    foreach (var record in Items(Field(pass, StaticGeometryStages[i].Field), "m_SubPrograms"))
                    {
                        var global = Keys(record, "m_GlobalKeywordIndices");
                        var local = Keys(record, "m_LocalKeywordIndices");
                        bool stereo = global.Remove(Spi);
                        Require(!global.Any(IsSupportedEngineColorSelector) && !local.Any(IsSupportedEngineColorSelector) &&
                            !local.Any(global.Contains), "Ambiguous or unsupported geometry selector");
                        string key = AuthoredKey(global, local);
                        if (!rows.TryGetValue(key, out var stages)) rows.Add(key, stages = new AssetTypeValueField[6]);
                        int slot = i + (stereo ? 3 : 0);
                        Require(stages[slot] == null, "Duplicate geometry selector");
                        stages[slot] = record;
                    }
                }
                Require(rows.Count > 0, "Missing geometry programs");
                foreach (var family in rows.Values)
                {
                    Require(!family.Any(r => r == null), "Incomplete mono and stereo geometry family");
                    PrepareGeometryVariant(family, false);
                    PrepareGeometryVariant(family, true);
                }
                AppendGeometryPass(tree, candidate.Schema, version, pass, table, output);
                candidate.Shader = tree;

                List<string> Keys(AssetTypeValueField row, string field)
                {
                    var keys = new List<string>();
                    foreach (var index in Items(row, field))
                    {
                        string name = Name(Number(index));
                        Require(name.Length > 0 && !name.Any(char.IsWhiteSpace) && !keys.Contains(name), "Invalid geometry selector");
                        keys.Add(name);
                    }
                    keys.Sort(StringComparer.Ordinal);
                    return keys;
                }

                void PrepareGeometryVariant(AssetTypeValueField[] family, bool stereo)
                {
                    int start = stereo ? 3 : 0;
                    var programs = new UnityProgram[3];
                    var layouts = new OriginalSpiPipelineSourceLayout[3];
                    for (int i = 0; i < 3; i++)
                    {
                        int stage = StaticGeometryStages[i].Stage;
                        var record = family[start + i];
                        var program = ReadProgram(candidate, table, Name, record, stage == 1 ? 16 : stage == 2 ? 20 : 18);
                        programs[i] = program;
                        layouts[i] = OriginalSpiPipelineSourceLayout.Read(record, Name, stage, stereo, false, false, program.Dxbc);
                    }
                    var linked = D3D11OriginalSpiPipelineSource.ValidateLink(programs.Select(p => p.Dxbc).ToArray(),
                        layouts.Select(l => l.Plan).ToArray(), out _);
                    RequireProgram(linked.RejectionKind, "Unlit geometry link: " + string.Join("; ", linked.Diagnostics));
                    for (int i = 0; i < 3; i++)
                    {
                        int stage = StaticGeometryStages[i].Stage;
                        var record = family[start + i];
                        var program = programs[i];
                        var layout = layouts[i];
                        Require(layout.Arrays.Count == 0 && layout.Structured == null, "Unowned geometry resource");
                        foreach (var texture in layout.Textures)
                            RequireUnlitTexture(candidate, texture, properties, program.Dxbc, stage);
                        bool view = false, camera = false;
                        foreach (var buffer in layout.Buffers)
                        {
                            var group = buffer.Layout;
                            switch (group.SourceBufferName)
                            {
                                case "$Globals":
                                    foreach (var member in group.Members)
                                        RequireUnlitField(candidate, member.Parameter, properties, layout.Textures);
                                    break;
                                case "UnityPerDraw":
                                    Require(group.Members.All(m => m.Parameter.Semantic is "unity_ObjectToWorld" or "unity_WorldToObject"),
                                        "Unsupported geometry per-draw layout");
                                    LegacyNativePerDrawProfiles.Create(Source(), Name);
                                    break;
                                case "UnityPerCamera": case "UnityPerFrame":
                                    var lanes = NativeCameraGlobals.Readable(Source(), Name, stereo, properties);
                                    DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, buffer.Register, lanes, layout.Plan.Textures);
                                    camera = true;
                                    break;
                                case "UnityStereoGlobals" when stereo:
                                    view = true;
                                    break;
                                default: throw new UnsupportedShaderException(group.SourceBufferName);
                            }

                            AssetTypeValueField Source() => Items(record, "m_ConstantBuffers")
                                .Single(field => Name(Number(field, "m_NameIndex")) == group.SourceBufferName);
                        }
                        if (!view && !camera) continue;
                        if (view) RetargetNativeStereo(program, record, layout, stage, Name, Index);
                        if (camera) MoveNativeGlobals(program, record, stage, Name, Index);
                        DxbcOriginalPipelineFormat.Parse(program.Dxbc, stage);
                        SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        output.Add(program.Encode());
                    }
                }
            }

            private void PrepareStaticGeometry(Candidate candidate, string version)
            {
                // Keep authored passes intact. Collapse only selectors proved identical
                // in both executable and bindings after the full linked stereo repair.
                Require(MarkerlessStaticSpiRepair.TryPrepare(candidate.Shader, version, false, true,
                    out var paired, out var pending, out string message, allowGeometryCohort: true), "Static geometry: " + message);
                var form = Field(candidate.Shader, "m_ParsedForm");
                var properties = CurrentUrpForwardAdapterProof.IndexOriginalSpiProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                Require(!properties.Keys.Any(IsTessellatedNativeInput) && !properties.ContainsKey("unity_WorldToObject"), "Material declares a geometry input");
                var pass = Items(Items(Field(paired, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single();
                var names = ReadPassNames(pass);
                string Name(long n) => ResolveName(names, n);
                var original = ShaderProgramLayout.Read(candidate.Shader, candidate.Schema.EntrySize, version, true);
                var output = original.TargetPrograms.ToList();
                var copy = new Candidate { Pass = pass };
                long Index(string name) => RegisterPassName(copy, names, name);
                Require(!names.ContainsValue("UnityStereoViewBuffer"), "Existing current camera bank");
                foreach (var (fieldName, stageIndex) in StaticGeometryStages)
                {
                    var list = Field(pass, fieldName);
                    var rows = Items(list, "m_SubPrograms");
                    var stereoRows = rows.Where(r => Items(r, "m_GlobalKeywordIndices").Any(k => Name(Number(k)) == Spi)).ToList();
                    Require(stereoRows.Count > 0, "Missing selector");
                    var row = stereoRows[0];
                    UnityProgram selected = null;
                    foreach (var r in stereoRows)
                    {
                        var program = UnityProgram.Parse(pending[checked((int)Number(r, "m_BlobIndex"))]);
                        Require(Items(r, "m_LocalKeywordIndices").Count == 0 &&
                            program.Keywords.All(k => k == Spi || k == "DIRECTIONAL" || k == "LIGHTPROBE_SH" || k == "SHADOWS_SCREEN" || k == "VERTEXLIGHT_ON"),
                            "Unexpected selector");
                        UnityBindings.Validate(program, r, Name);
                        Require(r.Children.Count == row.Children.Count && program.ProgramType == Number(r, "m_GpuProgramType"), "Different geometry selector layout");
                        for (int j = 0; j < r.Children.Count; j++)
                        {
                            var field = r.Children[j];
                            if (field.FieldName is "m_BlobIndex" or "m_GlobalKeywordIndices") continue;
                            Require(SameProgramField(row.Children[j], field), "Selector-dependent geometry bindings");
                        }
                        if (selected == null) selected = program;
                        else Require(selected.Dxbc.SequenceEqual(program.Dxbc) && selected.Bindings.SequenceEqual(program.Bindings), "Selector-dependent geometry");
                    }
                    var layout = OriginalSpiPipelineSourceLayout.Read(row, Name, stageIndex, true, false, false, selected.Dxbc);
                    Require(layout.Textures.Count == 0 && layout.Arrays.Count == 0 && layout.Structured == null, "Unsupported static geometry resources");
                    foreach (var b in layout.Buffers)
                    {
                        var group = b.Layout;
                        switch (group.SourceBufferName)
                        {
                            case "$Globals":
                                foreach (var member in group.Members)
                                    RequireUnlitField(candidate, member.Parameter, properties, layout.Textures);
                                break;
                            case "UnityPerDraw":
                                Require(stageIndex == 1 && group.Members.All(m => m.Parameter.Semantic is "unity_ObjectToWorld" or "unity_WorldToObject"), "Unexpected per-draw bindings");
                                LegacyNativePerDrawProfiles.Create(Items(row, "m_ConstantBuffers").Single(c => Name(Number(c, "m_NameIndex")) == "UnityPerDraw"), Name);
                                break;
                            case "UnityPerCamera":
                                Require(stageIndex == 2 && group.ByteSize == 128 && group.Members.Count == 1 && BloomField(group, "_Time", 4).ByteOffset == 0, "Unexpected camera input");
                                break;
                            case "UnityStereoGlobals":
                                Require(stageIndex == 2 && group.ByteSize == 1088 && group.Members.Count == 1 && group.Members.Single().Parameter.Semantic == "unity_StereoMatrixVP", "Unsupported stereo geometry");
                                break;
                            default: throw new UnsupportedShaderException(group.SourceBufferName);
                        }
                    }
                    if (stageIndex == 2) CurrentUrpForwardAdapterProof.RetargetNativeStereo(selected, row, layout, 2, Name, Index);
                    var keys = Items(row, "m_GlobalKeywordIndices").Where(k => Name(Number(k)) == Spi).ToList();
                    Require(keys.Count == 1, "One SPI");
                    ReplaceArray(Array(Field(row, "m_GlobalKeywordIndices")), keys);
                    selected.Keywords = new[] { Spi };
                    UnityBindings.Validate(selected, row, Name);
                    SetNumber(Field(row, "m_BlobIndex"), output.Count);
                    output.Add(selected.Encode());
                    ReplaceArray(Array(Field(list, "m_SubPrograms")), new List<AssetTypeValueField> { row });
                }
                AppendGeometryPass(candidate.Shader, candidate.Schema, version, pass, original, output);
                candidate.RepairedEye = true;
            }

            private static void AppendGeometryPass(AssetTypeValueField shader, ShaderSerializationSchema schema, string version,
                AssetTypeValueField pass, ShaderProgramLayout original, List<byte[]> output)
            {
                Field(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode), "second").AsString = "UniversalForwardOnly";
                var passes = Array(Field(Items(Field(shader, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes"));
                passes.Children.Add(pass);
                passes.AsArray = new AssetTypeArrayInfo(passes.Children.Count);
                original.Write(output);
                var saved = ShaderProgramLayout.Read(shader, schema.EntrySize, version, true);
                RequirePreserved(saved.TargetPrograms.Count == output.Count, "Lost a geometry variant");
                for (int i = 0; i < output.Count; i++)
                    RequirePreserved(saved.TargetPrograms[i].SequenceEqual(output[i]), "Changed geometry output");
            }
        }
    }
}
