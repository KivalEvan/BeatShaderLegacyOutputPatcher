using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using Tokens = ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string ImportedBaseMode = "UniversalForwardOnly";

            internal bool TryRecordImportedDirectionalBase(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member)
            {
                if (!unshadowedMeshFallback || schema.IsPlayer || !schema.HasLocalKeywordArrays ||
                    Items(shader, "m_Dependencies").Count == 0) return false;
                var form = Field(shader, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                if (subs.Count != 1) return false;
                var passes = Items(subs[0], "m_Passes");
                if (passes.Count == 0 || !TryLegacyQueue(subs[0], out string queue) ||
                    SceneColorPlan.RenderQueue(-1, queue) != GeometryQueue) return false;
                bool imported = false;
                foreach (var pass in passes)
                {
                    if (Text(Field(pass, "m_State"), "m_Name").Equals(ImportedBaseMode, StringComparison.OrdinalIgnoreCase) ||
                        HasCompetingMode(pass)) return false;
                    long type = Number(pass, "m_Type");
                    if (type == 0 && PassRole(pass) == "NEVER") continue;
                    if (type != 1) return false;
                    try { OriginalSpiSourceRule.RequireUsePass(pass, schema.EntrySize); }
                    catch (UnsupportedShaderException) { return false; }
                    imported = true;
                }
                if (!imported || Items(form, "m_Dependencies").Count != 0 ||
                    assets.file.GetAssetsOfType(AssetClassID.Light).Count != 0 ||
                    assets.file.GetAssetsOfType(AssetClassID.LightProbeGroup).Count != 0) return false;

                var byName = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
                foreach (var dep in Items(shader, "m_Dependencies"))
                {
                    long local = Number(dep, "m_PathID");
                    if (Number(dep, "m_FileID") != 0 || local == id ||
                        !member.Objects.TryGetValue(local, out var obj) || obj.Type != (int)AssetClassID.Shader) return false;
                    var target = manager.GetBaseField(assets, assets.file.GetAssetInfo(local));
                    string name = Text(Field(target, "m_ParsedForm"), "m_Name");
                    if (byName.ContainsKey(name)) return false;
                    byName.Add(name, target);
                }

                // Exactly one base can supply color. Optional light-add and shadow
                // references remain intact, as do non-executing auxiliary passes.
                AssetTypeValueField source = null, body = null;
                bool additive = false, shadow = false;
                foreach (var pass in passes)
                {
                    if (Number(pass, "m_Type") != 1) continue;
                    string use = Text(pass, "m_UseName");
                    int slash = use.LastIndexOf('/');
                    if (!byName.TryGetValue(use.Substring(0, slash), out var target) || source != null && target != source)
                        return false;
                    source = target;
                    var targetSubs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
                    if (targetSubs.Count != 1 || !ReferenceEquals(schema, ShaderSerializationSchema.Read(source)) ||
                        !TryLegacyQueue(targetSubs[0], out _)) return false;
                    string name = use.Substring(slash + 1);
                    AssetTypeValueField match = null;
                    foreach (var donorPass in Items(targetSubs[0], "m_Passes"))
                    {
                        if (!Text(Field(donorPass, "m_State"), "m_Name").Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (match != null || Number(donorPass, "m_Type") != 0 || HasCompetingMode(donorPass) ||
                            name.Equals(ImportedBaseMode, StringComparison.OrdinalIgnoreCase)) return false;
                        match = donorPass;
                    }
                    if (match == null) return false;
                    switch (PassRole(match))
                    {
                        case "FORWARDBASE" when body == null: body = match; break;
                        case "FORWARDADD" when !additive: additive = true; break;
                        case "SHADOWCASTER" when !shadow: shadow = true; break;
                        default: return false;
                    }
                }
                if (body == null || Number(body, "m_ProgramMask") != 6 || ShaderSerializationSchema.ProceduralInstancing(body) ||
                    Text(body, "m_UseName").Length != 0 || Text(body, "m_TextureName").Length != 0) return false;
                for (int i = 2; i < GraphicsStages.Length; i++)
                    if (!ShaderSerializationSchema.IsProgramStageEmpty(body, GraphicsStages[i])) return false;

                // No donor value, including an immutable texture pointer, may change owners.
                if (!Field(form, "m_PropInfo").WriteToByteArray(false).SequenceEqual(
                    Field(Field(source, "m_ParsedForm"), "m_PropInfo").WriteToByteArray(false))) return false;
                var original = ShaderSerializationSchema.NonModifiableTextures(source);
                var current = ShaderSerializationSchema.NonModifiableTextures(shader);
                if (original.Count != current.Count) return false;
                for (int i = 0; i < current.Count; i++)
                    if (!original[i].WriteToByteArray(false).SequenceEqual(current[i].WriteToByteArray(false))) return false;
                candidates.Add(id, new Candidate
                {
                    Shader = shader, ImportedShader = source, Pass = body, Schema = schema,
                    Route = ForwardRoute.ImportedDirectionalBase, RequiresRenderer = true
                });
                return true;

                static bool HasCompetingMode(AssetTypeValueField pass) =>
                    !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode);

                static string PassRole(AssetTypeValueField pass)
                {
                    string role = null;
                    foreach (var tag in Items(Field(Field(pass, "m_State"), "m_Tags"), "tags"))
                    {
                        if (!IsLightMode(tag)) continue;
                        if (role != null) return null;
                        role = Text(tag, "second");
                    }
                    return role?.ToUpperInvariant();
                }
            }

            private static bool IsImportedDirectionalMaterial(AssetTypeValueField material)
            {
                var legacy = material["m_ShaderKeywords"];
                var valid = material["m_ValidKeywords"];
                var invalid = material["m_InvalidKeywords"];
                return IsOpaquePairMaterial(material) && !Field(material, "m_EnableInstancingVariants").AsBool &&
                    Items(material, "disabledShaderPasses").Count == 0 && (legacy.IsDummy || legacy.AsString.Length == 0) &&
                    (valid.IsDummy || Array(valid).Children.Count == 0) && (invalid.IsDummy || Array(invalid).Children.Count == 0);
            }

            private static bool ImportedDirectionalEngineInput(string name)
                => PackedVertexDirectionalInput(name) || name is "UnityFog" or "unity_FogColor" or "unity_OrthoParams" or "_AudioTexture";

            private static void PrepareImportedDirectionalBase(Candidate candidate, string version, List<byte[]> pending)
            {
                Require(pending == null && candidate.Renderer, "Imported directional base requires unbaked native mesh owners");
                var tree = candidate.Shader.Clone();
                var form = Field(tree, "m_ParsedForm");
                var passes = Array(Field(Items(form, "m_SubShaders").Single(), "m_Passes"));
                var table = ShaderProgramLayout.Read(tree, candidate.Schema.EntrySize, version, true);
                var donor = ShaderProgramLayout.Read(candidate.ImportedShader, candidate.Schema.EntrySize, version, true);
                Require(!table.IsMixed && !donor.IsMixed, "Imported directional base requires one D3D11 table per owner");
                var source = candidate.Pass;
                var pass = source.Clone();
                var names = ReadPassNames(source);
                Require(!names.Values.Any(name => name is BufferName or ColorName or CurrentView) &&
                    !ShaderSerializationSchema.NonModifiableTextures(tree).Any(p => ImportedDirectionalEngineInput(Text(p, "first"))),
                    "Imported directional base already owns a native alias");
                string Name(long id) => ResolveName(names, id);
                long Index(string name)
                {
                    foreach (var entry in names)
                        if (entry.Value == name) return entry.Key;
                    long index = names.Keys.Max() + 1;
                    RequireLimit(index <= ushort.MaxValue, "Imported directional name table is full");
                    AppendPair(Array(Field(pass, "m_NameIndices")), name, (int)index);
                    names.Add(index, name);
                    return index;
                }
                var declarations = Items(Field(form, "m_PropInfo"), "m_Props");
                var owned = candidate.MeshSavedProperties;
                var properties = new Dictionary<string, AssetTypeValueField>(declarations.Count, StringComparer.Ordinal);
                HashSet<string> duplicates = null;
                foreach (var declaration in declarations)
                {
                    string key = Text(declaration, "m_Name");
                    Require(!ImportedDirectionalEngineInput(key), "Imported directional property shadows a native field");
                    owned.Add(key);
                    // Ignore duplicate inspector-only declarations. A consumed property must be unique.
                    if (properties.ContainsKey(key)) (duplicates ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                    else properties.Add(key, declaration);
                }
                if (duplicates != null) foreach (string key in duplicates) properties.Remove(key);
                var vertex = Read("progVertex", 1, 15);
                var pixel = Read("progFragment", 0, 17);
                Require(Number(vertex.record, "m_ShaderRequirements") == Number(pixel.record, "m_ShaderRequirements"),
                    "Imported directional stage requirements differ");
                var linked = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(
                    new[] { vertex.program.Dxbc, pixel.program.Dxbc }, new[] { vertex.layout.Plan, pixel.layout.Plan }, out _, out var visibility);
                RequireProgram(linked.RejectionKind, "Imported directional source pair: " + string.Join("; ", linked.Diagnostics));
                foreach (var exit in visibility.UniformExits)
                {
                    var layout = exit.StageIndex == 0 ? vertex.layout : pixel.layout;
                    var bank = Buffer(layout, "UnityPerMaterial");
                    int offset = checked(exit.Guard.Row * RowBytes + exit.Guard.Component * 4);
                    Require(bank.Register == exit.Guard.Register && bank.Layout.Members.Count(m =>
                        m.Parameter.ByteOffset == offset && m.Parameter.NumericType == UnityShaderNumericType.Int32 &&
                        m.Parameter.ComponentCount == 1 && m.Parameter.MatrixRows == 0 && m.Parameter.ArrayCount == 0) == 1,
                        "Imported base visibility depends on an unowned field");
                }
                var entries = table.TargetPrograms.ToList();
                Append(vertex, "progVertex", 1);
                Append(pixel, "progFragment", 0);
                var state = Field(pass, "m_State");
                Field(state, "m_Name").AsString = ImportedBaseMode;
                Field(Items(Field(state, "m_Tags"), "tags").Single(IsLightMode), "second").AsString = ImportedBaseMode;
                Field(pass, "m_HasInstancingVariant").AsBool = false;
                var namesArray = Array(Field(pass, "m_NameIndices"));
                namesArray.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
                passes.Children.Add(pass);
                ReplaceArray(passes, passes.Children);
                table.Write(entries);
                var reread = ShaderProgramLayout.Read(tree, candidate.Schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(reread.Count == entries.Count, "Imported directional table length changed on reopen");
                for (int i = 0; i < reread.Count; ++i)
                    RequirePreserved(reread[i].SequenceEqual(entries[i]), "Imported directional program changed on reopen");
                candidate.Shader = tree;

                (AssetTypeValueField record, UnityProgram program, OriginalSpiPipelineSourceLayout layout) Read(string stage, int id, int model)
                {
                    var variants = Items(Field(source, stage), "m_SubPrograms");
                    var allowed = new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "STEREO_INSTANCING_ON", "VERTEXLIGHT_ON" };
                    string[] Keys(AssetTypeValueField row) => Items(row, "m_GlobalKeywordIndices")
                        .Select(k => Name(Number(k))).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                    Require(variants.All(row => Number(row, "m_GpuProgramType") == model &&
                        Items(row, "m_LocalKeywordIndices").Count == 0 && Keys(row).All(allowed.Contains)),
                        "Imported directional source has another stage or authored selector");
                    var matches = variants.Where(row => Keys(row).SequenceEqual(Selector)).ToArray();
                    Require(matches.Length == 1, "Imported directional base needs a unique directional/probe/SPI pair");
                    var selected = matches[0];
                    var program = ReadProgram(candidate, donor, Name, selected, model);
                    var layout = OriginalSpiPipelineSourceLayout.Read(selected, Name, id, true, false, false, program.Dxbc);
                    return (selected, program, layout);
                }

                void Append((AssetTypeValueField record, UnityProgram program, OriginalSpiPipelineSourceLayout layout) stage,
                    string stageName, int id)
                {
                    var record = stage.record.Clone();
                    var program = stage.program;
                    var layout = stage.layout;
                    foreach (var buffer in layout.Buffers)
                    foreach (var member in buffer.Layout.Members)
                    {
                        var field = member.Parameter;
                        string bank = buffer.Layout.SourceBufferName;
                        if (bank != "UnityPerMaterial")
                            Require(!owned.Contains(bank) && !owned.Contains(field.Semantic),
                                "Imported material owns a native constant buffer or one of its inputs");
                        switch (bank)
                        {
                            case "$Globals" when id == 1 && buffer.Layout.Members.Count == 1 && field.Semantic == LightColor: break;
                            case Lighting when id == 1: break;
                            case "UnityPerDraw": case LegacyView: case "UnityPerCamera": break;
                            case Reflection when id == 0: break;
                            case "UnityFog" when id == 0 && buffer.Layout.ByteSize == 32 && buffer.Layout.Members.Count == 1 &&
                                field.Semantic == "unity_FogColor" && field.ByteOffset == 0 && field.NumericType == UnityShaderNumericType.Float32 &&
                                field.ComponentCount == 4 && field.MatrixRows == 0 && field.ArrayCount == 0: break;
                            case "UnityPerMaterial":
                                if (field.NumericType == UnityShaderNumericType.Int32 && field.ComponentCount == 1 &&
                                    field.MatrixRows == 0 && field.ArrayCount == 0 &&
                                    properties.TryGetValue(field.Semantic, out var scalar) && Number(scalar, "m_Type") is 2 or 3) break;
                                if (CurrentUrpForwardAdapterProof.IsNativeTextureHdr(field, properties, layout.Textures, false)) break;
                                CurrentUrpForwardAdapterProof.RequireAuthoredField(field, properties, true, layout.Textures);
                                break;
                            default: throw new UnsupportedShaderException("Imported directional bank has no native producer: " + bank);
                        }
                    }
                    Require(layout.Plan.StereoBuffer.HasValue, "Imported directional base misses a native stereo bank");
                    var camera = Items(record, "m_ConstantBuffers").Single(g => Name(Number(g, "m_NameIndex")) == "UnityPerCamera");
                    NativeCameraGlobals.Readable(camera, Name, true, properties);
                    var draw = Items(record, "m_ConstantBuffers").Single(g => Name(Number(g, "m_NameIndex")) == "UnityPerDraw");
                    LegacyNativePerDrawProfiles.Create(draw, Name);
                    foreach (var texture in layout.Textures)
                    {
                        if (id == 0 && texture.BindingName is ("unity_SpecCube0" or "unity_SpecCube1")) continue;
                        if (texture.BindingName == "_AudioTexture")
                        {
                            Require(texture.UnityDimension == 2, "Imported global audio texture differs");
                            D3D11OptionalFloatTexture.RequireTexture2D(program.Dxbc, id, texture.Register);
                        }
                        else Require(properties.TryGetValue(texture.BindingName, out var property) && Number(property, "m_Type") == 4 &&
                            Number(Field(property, "m_DefTexture"), "m_TexDim") == texture.UnityDimension,
                            "Imported directional texture lacks the exact authored owner");
                    }
                    if (id == 1)
                    {
                        var bank = Buffer(layout, Lighting);
                        var permitted = QualifyLightingBank(bank, program, layout, false, false, false, stage: 1);
                        Vector(Buffer(layout, "$Globals"), LightColor);
                        CurrentUrpForwardAdapterProof.MigrateUnshadowedLighting(record, record, program, layout, Name, Index, BufferName, ColorName, vertex: true);
                        permitted[ColorRow] = 15;
                        DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, 1, bank.Register, permitted, layout.Plan.Textures);
                        BindLighting(record, Name, checked((int)Index(BufferName)));
                    }
                    else
                    {
                        var reflection = Items(record, "m_ConstantBuffers").Single(g => Name(Number(g, "m_NameIndex")) == Reflection);
                        LegacyNativePerDrawProfiles.PreserveReflection(LegacyNativePerDrawProfiles.Create(reflection, Name));
                        var plan = layout.Plan;
                        try { CurrentUrpForwardAdapterProof.ReadReflectionSamplers(program.Dxbc, program.Dxbc,
                            new Original2021StagePlan(0, true, plan.Buffers, plan.Textures, plan.Samplers, plan.StereoBuffer, plan.StereoBanks, plan.BaseBuffer),
                            layout.Textures, layout.Samplers); }
                        catch (System.IO.InvalidDataException e) { throw new UnsupportedShaderException(e.Message); }
                    }
                    CurrentUrpForwardAdapterProof.RetargetNativeStereo(program, record, layout, id, Name, Index);
                    MoveNativeGlobals(program, record, id, Name, Index);
                    var validation = D3D11ProgramValidator.Validate(program.Dxbc);
                    RequireProgram(validation.RejectionKind, "Imported directional derivative: " + string.Join("; ", validation.Diagnostics));
                    var keys = Array(Field(record, "m_GlobalKeywordIndices"));
                    ReplaceArray(keys, keys.Children.Where(k => Name(Number(k)) == StereoOnly[0]).ToList());
                    program.Keywords = StereoOnly.ToArray();
                    RequireLimit(entries.Count < UnityProgramTable.MaximumOutputProgramCount, "Imported directional program table limit");
                    SetNumber(Field(record, "m_BlobIndex"), entries.Count);
                    entries.Add(program.Encode());
                    ReplaceArray(Array(Field(Field(pass, stageName), "m_SubPrograms")), new List<AssetTypeValueField> { record });
                }
            }

            private static void MoveNativeGlobals(UnityProgram program, AssetTypeValueField record, int stage,
                Func<long, string> name, Func<string, long> index)
            {
                var original = record.Clone();
                var edits = new List<BufferBindingEdit>();
                var layout = NativeCameraGlobals.Merge(record, name, index, edits, program.Version, includeQualifiedFog: true);
                program.Bindings = UnityBindings.Rewrite(program, original, name, edits, new HashSet<string>());
                UnityBindings.Validate(program, record, name);
                var dxbc = DxbcOriginalPipelineFormat.Parse(program.Dxbc, stage);
                var output = new List<Tokens.Instruction>(dxbc.Shader.Instructions.Length);
                var moved = new Dictionary<int, uint[]>();
                foreach (var instruction in dxbc.Shader.Instructions)
                {
                    if (instruction.Opcode == Tokens.DclCb)
                    {
                        var words = instruction.Words;
                        if (layout.KeepDeclaration(instruction.Operands[0], ref words))
                            output.Add(words == instruction.Words ? instruction : Tokens.DecodeInstruction(words));
                        continue;
                    }
                    if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) { output.Add(instruction); continue; }
                    moved.Clear();
                    foreach (var operand in instruction.Operands.SelectMany(value => value.Walk()).Where(value => value.Kind == Tokens.Cb))
                        layout.Rebind(operand, moved);
                    Require(moved.Keys.All(offset => instruction.Operands.Any(operand => operand.Start == offset)),
                        "Nested native camera or fog access");
                    output.Add(moved.Count == 0 ? instruction : Tokens.ReplaceOperands(instruction, instruction.Operands
                        .Select(operand => moved.TryGetValue(operand.Start, out var words) ? words : operand.Words).ToArray()));
                }
                program.Dxbc = Tokens.SerializeContainer(dxbc.Sections.Select(section => section.Tag is "SHDR" or "SHEX"
                    ? new Tokens.Section(section.Tag, stage == 2
                        ? DxbcOriginalPipelineFormat.EncodeGeometry(dxbc.Shader.Version, output)
                        : Tokens.EncodeShader(dxbc.Shader.Version, output)) : section).ToArray());
            }
        }
    }
}
