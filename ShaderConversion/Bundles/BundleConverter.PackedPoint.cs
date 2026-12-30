using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using Tokens = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string WorldToLight = "unity_WorldToLight";
            private const string LegacyView = "UnityStereoGlobals";
            private const string CurrentView = "UnityStereoViewBuffer";
            private const string Reflection = "UnityReflectionProbes";
            private const string Attenuation = "_LightTexture0";

            private bool TryRecordPackedLit(long id, AssetTypeValueField shader, ShaderSerializationSchema schema,
                AssetTypeValueField sub, List<AssetTypeValueField> passes)
            {
                if (passes.Count != 3 || Items(Field(sub, "m_Tags"), "tags").Count != 1 ||
                    !Items(Field(sub, "m_Tags"), "tags").Any(p => Text(p, "first") == "RenderType" && Text(p, "second") == "Opaque"))
                    return false;
                var tags = new List<AssetTypeValueField>(3);
                foreach (var pass in passes)
                {
                    var role = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(IsLightMode).ToArray();
                    if (role.Length != 1 || Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                        ShaderSerializationSchema.ProceduralInstancing(pass) || Items(Field(pass, "m_Tags"), "tags").Any(IsLightMode) ||
                        GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage))) return false;
                    tags.Add(Field(role[0], "second"));
                }
                if (!tags.Select(t => t.AsString.ToUpperInvariant()).SequenceEqual(new[] { "FORWARDBASE", "FORWARDADD", "DEFERRED" }))
                    return false;
                var surface = Field(passes[0], "m_State");
                var additive = Field(passes[1], "m_State");
                const int CullBack = 2;
                if (!Fixed(surface, "zClip", 1) || !Fixed(additive, "zClip", 1) ||
                    !HasFixedMeshState(surface, CullBack) || !HasFixedMeshState(additive, CullBack, additive: true))
                    return false;
                candidates.Add(id, new Candidate { Shader = shader, Schema = schema, Pass = passes[0], Mode = tags[0],
                    TargetMode = CurrentMode, Additional = passes[1], HasAdditionalPass = true, Route = ForwardRoute.PackedPoint, RequiresRenderer = true });
                return true;
            }

            private static bool PackedRealtimePoint(AssetTypeValueField light, long type) => type == 2 &&
                !light["m_Shadows"].IsDummy && Number(Field(light, "m_Shadows"), "m_Type") == 0 &&
                !light["m_Cookie"].IsDummy && NullPointer(light, "m_Cookie") &&
                !light["m_Lightmapping"].IsDummy && Number(light, "m_Lightmapping") == 4;

            internal static bool NullPointer(AssetTypeValueField parent, string name)
                => Number(Field(parent, name), "m_FileID") == 0 && Number(Field(parent, name), "m_PathID") == 0;

            private static bool PackedEngineInput(string name)
                => name == LegacyView || name == CurrentView || name == Attenuation || name == WorldToLight ||
                    name == Lighting || name == ProbeVolume || name == ProbeTexture || name == Reflection ||
                    name == "_Time" || name.StartsWith("unity_SpecCube", StringComparison.Ordinal) ||
                    name.StartsWith("unity_ProbeVolume", StringComparison.Ordinal) ||
                    StereoDirectionalLightingRequirement.PunctualNames.Contains(name, StringComparer.Ordinal);

            private void PreparePackedLit(Candidate candidate, List<AssetTypeValueField> properties, List<byte[]> pending)
            {
                Require(pending == null && !candidate.Instanced && candidate.Renderer && candidate.HasOpaque &&
                    candidate.Additional != null && candidate.PlayerKeywords != null && candidate.PlayerKeywords.SetEquals(new[] { "" }),
                    "Packed point requires opaque ordinary owners without authored selectors");
                var tree = candidate.Shader.Clone();
                var inspection = Unity2021ShaderSchema.Inspect(tree, out var table);
                Require(inspection.StageCounts.SequenceEqual(new long[] { 2 }) &&
                    inspection.KeywordNames.All(PackedEngineKeyword) && inspection.KeywordFlags.All(f => f == 0) &&
                    !properties.Any(p => PackedEngineInput(Text(p, "m_Name"))) &&
                    !ShaderSerializationSchema.NonModifiableTextures(tree).Any(p => PackedEngineInput(Text(p, "first"))),
                    "Packed point has unsupported selectors or a competing input owner");

                var authored = UnlitProperties(properties);
                var form = Field(tree, "m_ParsedForm");
                var passes = Array(Field(Items(form, "m_SubShaders").Single(), "m_Passes"));
                var programs = new List<byte[]>(inspection.Entries);
                var forward = Copy(passes.Children[0], CurrentMode, false, WithoutProbes, Selector);
                var punctual = Copy(passes.Children[1], PointTag, true, PointSelector);
                ReplaceArray(passes, passes.Children.Concat(new[] { forward, punctual }).ToList());
                table.Write(programs);
                var output = Unity2021ShaderSchema.Inspect(tree, out _, converted: true);
                RequirePreserved(output.Entries.Count == inspection.Entries.Count + 12 &&
                    output.Variants.Count == inspection.Variants.Count + 6 &&
                    output.Entries.Zip(programs, (stored, proved) => stored.SequenceEqual(proved)).All(equal => equal),
                    "Packed forward did not retain the complete source and appended associations");
                candidate.Shader = tree;
                ++pointCount;

                AssetTypeValueField Copy(AssetTypeValueField original, string tag, bool pointPass, params string[][] selectors)
                {
                    var result = original.Clone();
                    var names = ReadPassNames(original);
                    var outputNames = Array(Field(result, "m_NameIndices"));
                    var state = Field(result, "m_State");
                    Field(state, "m_Name").AsString = tag;
                    Field(Items(Field(state, "m_Tags"), "tags").Single(IsLightMode), "second").AsString = tag;
                    Field(result, "m_HasInstancingVariant").AsBool = false;
                    var active = new HashSet<string>(selectors.SelectMany(keys => keys).Where(k => k != (pointPass ? "POINT" : "DIRECTIONAL")),
                        StringComparer.Ordinal);
                    foreach (var maskOwner in candidate.Schema.HasStageKeywordMasks
                        ? GraphicsStages.Take(2).Select(stage => Field(result, stage)) : new[] { result })
                    {
                        var mask = Array(Field(maskOwner, "m_SerializedKeywordStateMask"));
                        ReplaceArray(mask, mask.Children.Where(k => active.Contains(inspection.KeywordNames[checked((int)Number(k))])).ToList());
                    }
                    string bank = pointPass ? Bank : BufferName;
                    string color = pointPass ? PunctualColor : ColorName;
                    foreach (var name in outputNames.Children)
                    {
                        var field = Field(name, "first");
                        if (field.AsString == LegacyView) field.AsString = CurrentView;
                        else if (field.AsString == Lighting) field.AsString = bank;
                        else if (field.AsString == OcclusionSelector) field.AsString = color;
                    }
                    Require(!names.Values.Any(n => n == CurrentView || n == BufferName || n == ColorName ||
                        StereoDirectionalLightingRequirement.PunctualNames.Contains(n, StringComparer.Ordinal)),
                        "Packed forward private name already exists");
                    var vertexStage = Field(original, "progVertex");
                    var pixelStage = Field(original, "progFragment");
                    var copies = new Dictionary<string, List<(AssetTypeValueField Record, AssetTypeValueField Reference)>>()
                    {
                        ["progVertex"] = new List<(AssetTypeValueField, AssetTypeValueField)>(),
                        ["progFragment"] = new List<(AssetTypeValueField, AssetTypeValueField)>()
                    };
                    foreach (string[] selector in selectors)
                    {
                        var vi = Find(vertexStage, selector);
                        var pi = Find(pixelStage, selector);
                        var vs = inspection.Programs[vi.ProgramIndex];
                        var ps = inspection.Programs[pi.ProgramIndex];
                        Require(vs.ProgramType == 15 && ps.ProgramType == 17 &&
                            Number(vi.Record, "m_ShaderRequirements") == Number(pi.Record, "m_ShaderRequirements"),
                            "Packed point requires matching original SM4 stages");
                        var vertex = Layout(vi, vs, 1);
                        var pixel = Layout(pi, ps, 0);
                        var link = D3D11Original2021Source.ValidateRoutedLink(vs.Dxbc, vertex.Plan, ps.Dxbc, pixel.Plan);
                        RequireProgram(link.RejectionKind, "Packed forward source link: " + string.Join("; ", link.Diagnostics));
                        var layout = pixel.Buffers.SingleOrDefault(b => b.BindingName == Lighting);
                        var volume = pixel.Buffers.SingleOrDefault(b => b.BindingName == ProbeVolume);
                        var globals = pixel.Buffers.SingleOrDefault(b => b.BindingName == "$Globals");
                        var proxy = pixel.Textures.SingleOrDefault(t => t.BindingName == ProbeTexture);
                        Require(layout != null && layout.VariantByteSize == BufferBytes && volume != null &&
                            volume.VariantByteSize == 112 && globals != null && proxy != null && proxy.UnityDimension == 3,
                            "Packed forward lacks the native light/LPPV ABI");
                        RequireVector(layout, Direction, 0);
                        RequireVector(layout, OcclusionSelector, ColorRow * RowBytes);
                        var colorField = globals.Fields.SingleOrDefault(f => f.BindingName == LightColor);
                        Require(colorField != null && colorField.ByteOffset % RowBytes == 0, "Missing aligned packed main light color");
                        RequireVector(globals, LightColor, colorField.ByteOffset);
                        ValidateLighting(vertex, vs.Dxbc, pointPass, false);
                        ValidateLighting(pixel, ps.Dxbc, pointPass, true);
                        var p = pixel.Plan;
                        var plan = new OriginalSpiPipelineStagePlan(0, true, p.Buffers, p.Textures, p.Samplers,
                            p.StereoBuffer, p.StereoBanks, p.BaseBuffer);
                        var adapted = D3D11CurrentUrpForwardAdapter.AdaptStructuralUnshadowed(ps.Dxbc, plan,
                            new D3D11CurrentUrpForwardAdapter.Addresses {
                                ColorBuffer = globals.Register, ColorRow = colorField.ByteOffset / RowBytes,
                                LightBuffer = layout.Register, LightRow = 0, SelectorBuffer = layout.Register, SelectorRow = ColorRow,
                                Volume = volume.Register, VolumeTexture = proxy.Register
                            });
                        if (pointPass)
                        {
                            var matrix = globals.Fields.SingleOrDefault(f => f.BindingName == WorldToLight);
                            var radial = pixel.Textures.SingleOrDefault(t => t.BindingName == Attenuation);
                            Require(matrix != null && matrix.UnityNumericType == 0 && matrix.Rows == 4 && matrix.Columns == 4 &&
                                matrix.ArrayElements == 0 && matrix.ByteOffset % RowBytes == 0 && radial != null &&
                                pixel.Textures.Count == 2, "Packed point lacks a unique original 2D radial lookup");
                            ProveZeroAlpha(ps.Dxbc);
                            var vertexLight = vertex.Buffers.SingleOrDefault(b => b.BindingName == "$Globals");
                            if (vertexLight != null)
                            {
                                Require(vertexLight.Fields.Count == 1 && vertexLight.Fields[0].BindingName == WorldToLight,
                                    "Packed point vertex has an independent Globals input");
                                var dead = D3D11ProgramRetargeter.ValidateUnobservableVertexBuffer(vs.Dxbc, new[] { ps.Dxbc },
                                    vertexLight.Register, out _);
                                RequireProgram(dead.RejectionKind, "Packed point vertex light: " + string.Join("; ", dead.Diagnostics));
                            }
                            var native = new RuntimeNativeBufferPlan("$Globals", globals.VariantByteSize,
                                new[] { new RuntimeNativeBufferMember(Parameter(matrix), false, WorldToLight) });
                            adapted = PunctualLightProgram.Adapt(adapted, new OriginalSpiPipelineSourceLayout {
                                Plan = plan, Textures = pixel.Textures,
                                Buffers = new[] { new OriginalSpsSourceBuffer(globals.Register, native, false) }
                            }, globals.Register, matrix.ByteOffset / RowBytes, layout.Register, radial, null, true, true);
                        }
                        else
                        {
                            Require(pixel.Buffers.Any(b => b.BindingName == Reflection) && pixel.Textures.Count == 3,
                                "Packed base needs its native reflection pair");
                            try { CurrentUrpForwardAdapterProof.ReadReflectionSamplers(ps.Dxbc, adapted,
                                pixel.Plan, pixel.Textures,
                                System.Array.Empty<OriginalSpsSourceSampler>()); }
                            catch (System.IO.InvalidDataException e) { throw new UnsupportedShaderException(e.Message); }
                        }
                        ValidateLighting(pixel, adapted, pointPass, true, output: true);
                        Add(vi, vs, vertex, vs.Dxbc);
                        Add(pi, ps, pixel, adapted);
                    }
                    foreach (var stage in copies)
                    {
                        var outputStage = Field(result, stage.Key);
                        var player = Items(outputStage, "m_PlayerSubPrograms");
                        var parameters = Items(outputStage, "m_ParameterBlobIndices");
                        for (int bucket = 0; bucket < player.Count; ++bucket)
                        {
                            ReplaceArray(Array(player[bucket]), bucket == 3 ? stage.Value.Select(p => p.Record).ToList() : new List<AssetTypeValueField>());
                            ReplaceArray(Array(parameters[bucket]), bucket == 3 ? stage.Value.Select(p => p.Reference).ToList() : new List<AssetTypeValueField>());
                        }
                    }
                    outputNames.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
                    return result;

                    Unity2021PlayerVariant Find(AssetTypeValueField stage, string[] keys)
                    {
                        var common = Field(stage, "m_CommonParameters");
                        var matches = inspection.Variants.Where(v => ReferenceEquals(v.CommonParameters, common) &&
                            inspection.Programs[v.ProgramIndex].Keywords.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(keys)).ToArray();
                        Require(matches.Length == 1 && matches[0].IsTierIndependent, "Missing exact tier-independent packed forward selector");
                        return matches[0];
                    }

                    Unity2021OriginalSourceLayout Layout(Unity2021PlayerVariant v, UnityProgram program, int stage)
                    {
                        program.RequireMetadataModel();
                        var layout = Unity2021OriginalSourceLayout.Read(inspection.Parameters[v.ParameterIndex],
                            v.CommonParameters, names, stage, true);
                        foreach (var buffer in layout.Buffers)
                        {
                            switch (buffer.BindingName)
                            {
                                case LegacyView: case Lighting: break;
                                case "UnityPerCamera":
                                    Require(stage == 1 && buffer.Fields.Count == 1, "Unexpected packed camera inputs");
                                    RequireVector(buffer, "_Time", 0);
                                    break;
                                case "UnityPerDraw":
                                    Require(stage == 1 && buffer.Fields.Count == 2 &&
                                        buffer.Fields.All(f => f.Rows == 4 && f.Columns == 4 && f.ArrayElements == 0 &&
                                            f.UnityNumericType == 0 && (f.BindingName == "unity_ObjectToWorld" && f.ByteOffset == 0 ||
                                                f.BindingName == "unity_WorldToObject" && f.ByteOffset == 64)),
                                        "Unexpected packed object transformation inputs");
                                    break;
                                case Reflection:
                                    Require(stage == 0 && !pointPass, "Reflection probes require the base pixel stage");
                                    LegacyNativePerDrawProfiles.PreserveReflection(LegacyNativePerDrawProfiles.Create(
                                        Reflection, buffer.VariantByteSize, buffer.Fields.Select(Parameter)));
                                    break;
                                case ProbeVolume:
                                    Require(stage == 0, "Unexpected vertex probe volume");
                                    RequireVector(buffer, "unity_ProbeVolumeParams", 0);
                                    LegacyProbeVolumeProfiles.Create(buffer.Fields.Select(Parameter));
                                    break;
                                case "$Globals":
                                    foreach (var field in buffer.Fields)
                                    {
                                        if (field.BindingName == LightColor && stage == 0 || field.BindingName == WorldToLight && pointPass)
                                            continue;
                                        Require(stage == 0, "Packed vertex requires authored Globals");
                                        CurrentUrpForwardAdapterProof.RequireAuthoredField(Parameter(field), authored, true, layout.Textures);
                                    }
                                    break;
                                default: throw new UnsupportedShaderException("Unowned packed forward bank " + buffer.BindingName);
                            }
                        }
                        Require(stage == 0 || layout.Textures.Count == 0, "Unexpected packed forward vertex texture");
                        return layout;
                    }

                    void Add(Unity2021PlayerVariant item, UnityProgram originalProgram, Unity2021OriginalSourceLayout layout, byte[] code)
                    {
                        var parameters = Unity2021Parameters.Parse(inspection.Entries[item.ParameterIndex]);
                        code = RelocatePackedView(layout, parameters, code);

                        var lightingGroup = parameters.Groups.SingleOrDefault(b => b.Name == Lighting);
                        if (lightingGroup != null)
                        {
                            lightingGroup.Name = bank;
                            foreach (var member in lightingGroup.Parameters)
                                if (member.Name == OcclusionSelector) member.Name = color;
                            foreach (var binding in parameters.Bindings)
                                if (binding.Kind == 1 && binding.Name == Lighting) binding.Name = bank;
                            if (pointPass && layout.Plan.Stage == 0)
                                for (int i = 0; i < Columns.Length; ++i)
                                    lightingGroup.Parameters.Add(new Unity2021Parameters.Parameter { Name = Columns[i], Type = 0,
                                        Rows = 1, Columns = 4, Offset = (FirstShRow + i) * RowBytes });
                        }
                        var verification = D3D11ProgramValidator.Validate(code);
                        RequireProgram(verification.RejectionKind, "Packed forward derivative: " + string.Join("; ", verification.Diagnostics));
                        var copy = originalProgram.Clone();
                        copy.Dxbc = code;
                        var keyword = pointPass ? "POINT" : "DIRECTIONAL";
                        copy.Keywords = copy.Keywords.Where(k => k != keyword).ToArray();
                        var row = item.Record.Clone();
                        var keys = Array(Field(row, "m_KeywordIndices"));
                        ReplaceArray(keys, keys.Children.Where(k => inspection.KeywordNames[checked((int)Number(k))] != keyword).ToList());
                        var reference = item.ParameterReference.Clone();
                        RequireLimit(programs.Count <= UnityProgramTable.MaximumOutputProgramCount - 2, "Packed forward output table limit");
                        SetNumber(reference, programs.Count);
                        programs.Add(parameters.Encode());
                        SetNumber(Field(row, "m_BlobIndex"), programs.Count);
                        programs.Add(copy.Encode());
                        copies[item.StageName].Add((row, reference));
                    }
                }
            }

            private static byte[] RelocatePackedView(Unity2021OriginalSourceLayout layout, Unity2021Parameters parameters, byte[] code)
            {
                var stereo = layout.Buffers.SingleOrDefault(b => b.BindingName == LegacyView);
                Require(stereo != null && stereo.CommonByteSize == 0 && stereo.VariantByteSize == 1088 && stereo.Fields.Count == 1,
                    "Packed forward needs a wholly variant-owned original stereo bank");
                var group = parameters.Groups.Single(b => b.Name == LegacyView);
                var field = group.Parameters.Single();
                bool vertex = layout.Plan.Stage == 1;
                int sourceRow = vertex ? 24 : 64;
                int targetRow = vertex ? 32 : 64;
                int rows = vertex ? 8 : 2;
                Require(layout.Plan.StereoBanks.Count == 1 && layout.Plan.StereoBanks[0].SourceRow == sourceRow &&
                    layout.Plan.StereoBanks[0].RowCount == rows, "Unexpected packed vertex/pixel stereo layout");
                var moved = Enumerable.Range(0, rows).ToDictionary(row => row + sourceRow, row => row + targetRow);
                code = D3D11CurrentUrpStereoAdapter.Relocate(code, layout.Plan.Stage, stereo.Register, moved);
                group.Name = CurrentView;
                group.Size = 1056;
                field.Offset = targetRow * RowBytes;
                // Read() proves one binding across common and variant records.
                // Common bindings already follow the cloned pass's name table.
                foreach (var binding in parameters.Bindings)
                    if (binding.Kind == 1 && binding.Name == LegacyView) binding.Name = CurrentView;
                return code;
            }

            private static bool PackedEngineKeyword(string key) => IsSupportedEngineColorSelector(key) || key is
                "FOG_LINEAR" or "FOG_EXP" or "FOG_EXP2" or "SHADOWS_SHADOWMASK" or "DYNAMICLIGHTMAP_ON" or
                "LIGHTMAP_SHADOW_MIXING" or "UNITY_HDR_ON" or "EDITOR_VISUALIZATION";

            private static RuntimeBufferParameter Parameter(Original2021SourceField field)
                => new RuntimeBufferParameter(field.BindingName, field.ByteOffset, field.Columns,
                    field.Rows == 1 ? 0 : field.Rows, field.ArrayElements, (UnityShaderNumericType)field.UnityNumericType);

            private static void RequireVector(Original2021SourceBuffer buffer, string name, int offset)
                => Require(buffer.Fields.Count(f => f.BindingName == name && f.ByteOffset == offset && f.Columns == 4 &&
                    f.Rows == 1 && f.ArrayElements == 0 && f.UnityNumericType == 0) == 1, "Unexpected packed light field " + name);

            private static void ValidateLighting(Unity2021OriginalSourceLayout source, byte[] code,
                bool punctual, bool pixel, bool output = false)
            {
                var buffer = source.Buffers.SingleOrDefault(b => b.BindingName == Lighting);
                if (buffer == null)
                {
                    Require(!pixel, "Packed forward fragment has no light bank");
                    return;
                }
                Require(buffer.VariantByteSize == BufferBytes && (pixel || !punctual), "Unexpected packed light bank");
                var masks = new int[BufferBytes / RowBytes];
                foreach (var f in buffer.Fields)
                {
                    int index = System.Array.IndexOf(ShFields, f.BindingName);
                    if (index >= 0 && !punctual)
                    {
                        RequireVector(buffer, f.BindingName, (FirstShRow + index) * RowBytes);
                        masks[FirstShRow + index] = 15;
                    }
                    else Require(pixel && (f.BindingName == Direction || f.BindingName == OcclusionSelector),
                        "Packed forward has an unprovided lighting input");
                }
                if (pixel) masks[0] = masks[ColorRow] = 15;
                if (output && punctual)
                    for (int i = 0; i < Columns.Length; i++) masks[FirstShRow + i] = 7;
                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(code, source.Plan.Stage, buffer.Register, masks, source.Plan.Textures);
            }

            private static void ProveZeroAlpha(byte[] code)
            {
                var ps = DxbcOriginalPipelineFormat.Parse(code, 0);
                Require(ps.Outputs.Length == 1 && ps.Outputs[0].Name.Equals("SV_Target", StringComparison.OrdinalIgnoreCase) &&
                    ps.Outputs[0].SemanticIndex == 0 && ps.Outputs[0].Mask == 15 && (ps.Outputs[0].UsedMask & 8) == 0,
                    "Packed additive point needs one ordinary RGBA target");
                DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(ps.Shader, ps.Outputs, DxbcStructuredControlFlow.Create(ps.Shader));
                int zeroWrites = 0;
                foreach (var instruction in ps.Shader.Instructions.Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode)))
                {
                    var outputs = instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode))
                        .Where(o => o.Kind == Tokens.Output && (o.Components & 8) != 0).ToArray();
                    if (outputs.Length == 0) continue;
                    Require(outputs.Length == 1 && instruction.Opcode == Tokens.Mov && instruction.Operands[1].Kind == Tokens.Immediate32 &&
                        instruction.Operands[1].Modifier == 0 && instruction.Operands[1].Literals.All(l => l == 0),
                        "Packed additive point writes nonzero or unknown alpha");
                    ++zeroWrites;
                }
                Require(zeroWrites != 0, "Packed additive point alpha is unwritten");
            }
        }
    }
}
