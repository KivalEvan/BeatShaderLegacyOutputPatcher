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
    public sealed partial class StereoDirectionalLightingRequirement
    {
        /// <summary>Private LightMode of the appended, opaque, unshadowed POINT pass.</summary>
        public const string PointPass = "BSLOPPoint";
        /// <summary>Private LightMode of the appended, opaque, unshadowed SPOT pass.</summary>
        public const string SpotPass = "BSLOPSpot";
        /// <summary>Number of distinct shaders with an appended POINT pass.</summary>
        public int PointShaders { get; internal set; }
        /// <summary>Number of distinct shaders with an appended SPOT pass.</summary>
        public int SpotShaders { get; internal set; }
        /// <summary>Bind only around the corresponding opaque renderer list. The 768-byte bank takes
        /// world position with w=1 in row 0, columns of an unscaled, positive-Z-forward world-to-light
        /// matrix in 39–42, inverse squared range and cosine scale and bias in 43.xyz, and this light's
        /// final linear color in 46. For ProjectedSpotCookie only, set the fourth matrix row
        /// to the third row times 2 * tan(outer spot angle / 2). Custom cookies, realtime
        /// shadows and transparent draws are excluded.</summary>
        public const string PunctualBuffer = "BSLOP_PunctualLighting";

        internal const string DefaultSpot = "BSLOP_DefaultSpot";
        /// <summary>Names reserved by the optional stock spotlight texture.</summary>
        public static bool IsProjectedSpotInput(string name) => name is DefaultSpot or
            DefaultSpot + "_TexelSize" or DefaultSpot + "_ST" or DefaultSpot + "_HDR";

        /// <summary>Check for a conflict with a consumer-provided shader global during setup.</summary>
        public bool OwnsPunctualInput(string name) => (PointShaders != 0 || SpotShaders != 0)
            && System.Array.IndexOf(PunctualNames, name) >= 0;

        internal const string PunctualColor = "_BSLOP_PunctualColor";
        internal static readonly string[] Columns = { "_BSLOP_LightX", "_BSLOP_LightY", "_BSLOP_LightZ",
            "_BSLOP_LightOrigin", "_BSLOP_LightFalloff" };
        internal static readonly string[] PunctualNames = new[] { PunctualBuffer, PunctualColor }.Concat(Columns).ToArray();
    }

    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string Spi = "STEREO_INSTANCING_ON";
            private const string PointTag = StereoDirectionalLightingRequirement.PointPass;
            private const string SpotTag = StereoDirectionalLightingRequirement.SpotPass;
            private const string Bank = StereoDirectionalLightingRequirement.PunctualBuffer;
            private const string PunctualColor = StereoDirectionalLightingRequirement.PunctualColor;
            private static readonly string[] PointSelector = { "POINT", Spi };
            private static readonly string[] SpotSelector = { "SPOT", Spi };
            private static readonly string[] InstancedPoint = { "INSTANCING_ON", "POINT", Spi };
            private static readonly string[] InstancedSpot = { "INSTANCING_ON", "SPOT", Spi };
            private static readonly string[] Columns = StereoDirectionalLightingRequirement.Columns;
            private bool point, spot, packedRealtimePoints;
            private int pointCount, spotCount;
            internal int SpotResourceFileId;
            internal bool RequiresProjectedSpot { get; private set; }

            internal void ReadLightKinds(AssetsManager manager, AssetsFileInstance assets, CancellationToken token, StereoRenderingInputs inputs)
            {
                bool punctual = (inputs & StereoRenderingInputs.PunctualLighting) != 0;
                bool reflections = nativeVariants && allowLighting && (inputs & StereoRenderingInputs.ReflectionLighting) != 0 &&
                    assets.file.GetAssetsOfType(AssetClassID.ReflectionProbe).Any();
                bool layered = nativeVariants && allowLighting && sharedViewport && unshadowedMeshFallback;
                if (!punctual && !FragmentLights && !reflections && !layered) return;
                // Only specialize roles requested by the consumer and present in this bundle.
                // A light may start inactive and appear through a later prefab or animation.
                packedRealtimePoints = punctual && rangeRelative && nativeVariants &&
                    !assets.file.GetAssetsOfType(AssetClassID.LightProbeGroup).Any();
                int localLights = 0;
                bool directionalOnly = reflections, hasDirectional = false;
                foreach (var light in assets.file.GetAssetsOfType(AssetClassID.Light))
                {
                    token.ThrowIfCancellationRequested();
                    var value = manager.GetBaseField(assets, light);
                    var field = value["m_Type"];
                    if (field.IsDummy) { directionalOnly = perObjectFragmentLights = sharedFragmentLights = packedRealtimePoints = false; continue; }
                    long type = Number(field);
                    directionalOnly &= type == 1;
                    hasDirectional |= type == 1;
                    if (layered && type == 1) RecordLayeredLight(manager, assets, light.PathId, value);
                    if (FragmentLights && type is 0 or 2)
                    {
                        ++localLights;
                        bool eligible = CanShareLocalLight(value);
                        sharedFragmentLights &= eligible && localLights <= SharedLightCount;
                        perObjectFragmentLights &= eligible;
                    }
                    spot |= punctual && type == 0;
                    point |= punctual && type == 2;
                    if (packedRealtimePoints && !PackedRealtimePoint(value, type)) packedRealtimePoints = false;
                    if (!layered && !directionalOnly && !FragmentLights && (!punctual || point && spot)) break;
                }
                FinishLayeredLightGroups(assets);
                sharedFragmentLights &= localLights != 0;
                perObjectFragmentLights &= localLights != 0;
                // A reflection can use the base directional pair without any four-light inputs.
                directionalReflections = directionalOnly && hasDirectional;
                if (directionalReflections || perObjectFragmentLights && (reflections || (inputs & StereoRenderingInputs.OffscreenLighting) != 0))
                    ReadOffscreenLayers(manager, assets, inputs, token);
                if (spot && rangeRelative && nativeVariants && (inputs & StereoRenderingInputs.ProjectedSpotCookie) != 0)
                    SpotResourceFileId = FindDefaultResources(assets.file);
            }

            // Retain the archive's own, one-based Unity resource reference. A path by
            // itself is insufficient evidence and adding a new dependency is unnecessary.
            internal static int FindDefaultResources(AssetsFile file)
            {
                var entries = file.Metadata.Externals;
                int id = 0;
                for (int i = 0; i < entries.Count; ++i)
                {
                    var entry = entries[i];
                    var guid = entry.Guid;
                    bool knownGuid = guid.data0 == 0 && guid.data1 == 0 && guid.data2 == 14 && guid.data3 == 0;
                    bool knownPath = string.Equals(entry.OriginalPathName, "Library/unity default resources", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entry.OriginalPathName, "Resources/unity default resources", StringComparison.OrdinalIgnoreCase);
                    if (!knownPath && !knownGuid) continue;
                    if (id != 0 || !knownPath || !knownGuid || (int)entry.Type != 0 ||
                        !string.IsNullOrEmpty(entry.VirtualAssetPathName)) return 0;
                    id = i + 1;
                }
                return id;
            }

            private static bool SupportsAdditional(Candidate candidate, AssetTypeValueField material, bool provedZeroAlpha = false)
            {
                var pass = candidate.Additional;
                var state = Field(pass, "m_State");
                var baseState = Field(candidate.Pass, "m_State");
                if (Number(pass, "m_ProgramMask") != 6 || Field(state, "rtSeparateBlend").AsBool ||
                    ShaderSerializationSchema.ProceduralInstancing(pass) ||
                    GraphicsStages.Skip(2).Any(stage => !ShaderSerializationSchema.IsProgramStageEmpty(pass, stage))) return false;
                string name = Text(state, "m_Name");
                foreach (var disabled in Items(material, "disabledShaderPasses"))
                    if (disabled.AsString.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase) ||
                        disabled.AsString.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                        disabled.AsString.Equals(PointTag, StringComparison.OrdinalIgnoreCase) ||
                        disabled.AsString.Equals(SpotTag, StringComparison.OrdinalIgnoreCase)) return false;

                var floats = Items(Field(material, "m_SavedProperties"), "m_Floats");
                var defaults = Items(Field(Field(candidate.Shader, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                float Value(AssetTypeValueField parent, string key)
                {
                    var value = Field(parent, key);
                    string prop = Text(value, "name");
                    if (prop.Length == 0 || prop == "<noninit>") return Field(value, "val").AsFloat;
                    foreach (var saved in floats)
                        if (Text(saved, "first") == prop) return Field(saved, "second").AsFloat;
                    foreach (var property in defaults)
                        if (Text(property, "m_Name") == prop) return Field(property, "m_DefValue[0]").AsFloat;
                    return float.NaN;
                }

                // Additional passes run after opaque depth. Keep the authored blend, depth,
                // cull and channel masks. Neither depth nor stencil may be changed by replay.
                if (Value(baseState, "zWrite") != 1 || Value(state, "zWrite") != 0 ||
                    Value(state, "zTest") is not (3 or 4) || Value(state, "culling") != Value(baseState, "culling")) return false;
                foreach (var face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                {
                    var stencil = Field(state, face);
                    if (Value(stencil, "pass") != 0 || Value(stencil, "fail") != 0 || Value(stencil, "zFail") != 0) return false;
                }
                var blend = Field(state, "rtBlend0");
                if (Value(blend, "srcBlend") != 1 || Value(blend, "destBlend") != 1 ||
                    Value(blend, "blendOp") is not (0 or 4)) return false;
                float mask = Value(blend, "colMask");
                return mask == 14 || mask == 15 && (Value(blend, "blendOpAlpha") == 4 ||
                    Value(blend, "blendOpAlpha") == 0 && Value(blend, "destBlendAlpha") == 1 &&
                    (Value(blend, "srcBlendAlpha") == 0 || provedZeroAlpha && Value(blend, "srcBlendAlpha") == 1));
            }

            private bool TryAppendPunctual(Candidate candidate, ShaderProgramLayout layout,
                List<byte[]> programs, bool isSpot)
            {
                try
                {
                    var pass = candidate.Additional;
                    bool projected = isSpot && SpotResourceFileId > 0 && !candidate.Shader["m_NonModifiableTextures"].IsDummy;
                    var names = ReadPassNames(pass);
                    long projectedEye = -1;
                    if (candidate.PackedStereo && !names.ContainsValue(StereoOnly[0]) && names.ContainsValue("UNITY_SINGLE_PASS_STEREO"))
                    {
                        pass = pass.Clone();
                        projectedEye = names.Keys.Max() + 1;
                        Require(projectedEye <= ushort.MaxValue, "Stereo keyword space exhausted");
                        AppendPair(Array(Field(pass, "m_NameIndices")), StereoOnly[0], (int)projectedEye);
                        names.Add(projectedEye, StereoOnly[0]);
                    }
                    string Name(long index) => ResolveName(names, index);
                    int count = candidate.Instanced ? 2 : 1;
                    var vertices = new List<AssetTypeValueField>(count);
                    var fragments = new List<AssetTypeValueField>(count);
                    var pending = new byte[count * 2][];
                    string role = isSpot ? SpotTag : PointTag;
                    AssetTypeValueField nameMap = null, indices = null;
                    long firstName = 0;

                    PreparePair(isSpot ? SpotSelector : PointSelector, false);
                    if (candidate.Instanced)
                    {
                        Require(!pass["m_HasInstancingVariant"].IsDummy && pass["m_HasInstancingVariant"].AsBool,
                            "Missing punctual instancing declaration");
                        PreparePair(isSpot ? InstancedSpot : InstancedPoint, true);
                    }

                    // Publish the pass and its programs together, after proving every selector.
                    var copy = CopyPass(pass, role, nameMap, vertices, fragments);
                    indices.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
                    var sub = Items(Field(candidate.Shader, "m_ParsedForm"), "m_SubShaders")[0];
                    var passes = Array(Field(sub, "m_Passes"));
                    RequireLimit(programs.Count <= UnityProgramTable.MaximumOutputProgramCount - pending.Length, "Punctual program table limit");
                    if (projected)
                    {
                        AppendDefaultSpot(candidate.Shader, SpotResourceFileId);
                        RequiresProjectedSpot = true;
                    }
                    ReplaceArray(passes, new List<AssetTypeValueField>(passes.Children) { copy });
                    programs.AddRange(pending);
                    return true;

                    void PreparePair(string[] selector, bool instanced)
                    {
                        (AssetTypeValueField Record, UnityProgram Program) vertex, pixel;
                        if (projectedEye >= 0)
                            ProjectLightingPair(candidate, layout, pass, Name, selector, 16, projectedEye, out vertex, out pixel);
                        else
                        {
                            vertex = ReadStage(candidate, layout, pass, selector, Name, "progVertex", 16);
                            pixel = ReadStage(candidate, layout, pass, selector, Name, "progFragment", 18);
                        }
                        Require(Number(vertex.Record, "m_ShaderRequirements") == Number(pixel.Record, "m_ShaderRequirements"),
                            "Punctual stage capabilities differ");
                        var vs = OriginalSpiPipelineSourceLayout.Read(vertex.Record, Name, 1, true, instanced, false, vertex.Program.Dxbc);
                        var ps = OriginalSpiPipelineSourceLayout.Read(pixel.Record, Name, 0, true, instanced, false, pixel.Program.Dxbc);
                        if (instanced)
                        {
                            RequireVertexInstances(vs, false);
                            Require(ps.Arrays.Count == 0, "Unexpected punctual fragment instance array");
                        }
                        Require(vs.Buffers.All(b => b.Layout.SourceBufferName != Lighting && b.Layout.SourceBufferName != ProbeVolume &&
                            b.Layout.Members.All(m => !IsOwnedField(m.Parameter.Semantic) && m.Parameter.Semantic != "unity_WorldToLight")),
                            "Punctual vertex has separate live light inputs");
                        CheckLink(vertex.Program, vs, pixel.Program, ps);
                        pixel.Program.Dxbc = AdaptPunctual(pixel.Program.Dxbc, ps, isSpot, projected);
                        // A stripped pass can have neither a selector nor a name table.
                        // Allocate private names only after a real program has qualified.
                        if (nameMap == null)
                        {
                            firstName = names.Keys.Max() + 1;
                            RequireLimit(firstName + Columns.Length + (projected ? 3 : 2) <= int.MaxValue, "Punctual name-index limit");
                            nameMap = Field(pass, "m_NameIndices").Clone();
                            indices = Array(nameMap);
                        }
                        var v = vertex.Record.Clone();
                        var f = pixel.Record.Clone();
                        int offset = vertices.Count * 2;
                        pending[offset] = Encode(vertex.Program, v, offset, false);
                        pending[offset + 1] = Encode(pixel.Program, f, offset + 1, true);
                        var rebound = OriginalSpiPipelineSourceLayout.Read(f, Name, 0, true, instanced, false, pixel.Program.Dxbc);
                        CheckLink(vertex.Program, vs, pixel.Program, rebound);
                        vertices.Add(v);
                        fragments.Add(f);
                    }

                    byte[] Encode(UnityProgram program, AssetTypeValueField row, int offset, bool fragment)
                    {
                        var keys = Array(Field(row, "m_GlobalKeywordIndices"));
                        // POINT or SPOT is now selected by the pass tag. Preserve the
                        // authored order of stereo and object instancing in each record.
                        var key = isSpot ? "SPOT" : "POINT";
                        var remaining = new List<AssetTypeValueField>(keys.Children.Count - 1);
                        foreach (var field in keys.Children)
                            if (Name(Number(field)) != key) remaining.Add(field);
                        ReplaceArray(keys, remaining);
                        program.Keywords = remaining.Select(field => Name(Number(field))).ToArray();
                        SetNumber(Field(row, "m_BlobIndex"), programs.Count + offset);
                        if (fragment) BindPunctual(program, row, names, indices, (int)firstName, projected);
                        UnityBindings.Validate(program, row, Name);
                        var bytes = program.Encode();
                        var check = UnityProgram.Parse(bytes);
                        RequirePreserved(check.Keywords.SequenceEqual(program.Keywords) && check.Dxbc.SequenceEqual(program.Dxbc)
                            && check.Encode().SequenceEqual(bytes), "Punctual shader did not round trip");
                        return bytes;
                    }
                }
                catch (UnsupportedShaderException) { return false; }
                catch (UnsupportedProgramException e) when (e.Kind != ProgramRejectionKind.InvalidData
                    && e.Kind != ProgramRejectionKind.ResourceLimit) { return false; }
            }

            // Original selectors are read-only. Copy only the selected records, state and name map.
            private static AssetTypeValueField CopyPass(AssetTypeValueField pass, string tag,
                AssetTypeValueField nameMap, List<AssetTypeValueField> vertices, List<AssetTypeValueField> fragments)
            {
                AssetTypeValueField Copy(AssetTypeValueField source) => new AssetTypeValueField
                {
                    TemplateField = source.TemplateField, Value = source.Value, Children = new List<AssetTypeValueField>(source.Children)
                };
                var copy = Copy(pass);
                for (int i = 0; i < pass.Children.Count; ++i)
                {
                    var child = pass.Children[i];
                    if (child.FieldName == "m_NameIndices")
                        copy.Children[i] = nameMap;
                    else if (child.FieldName == "m_State")
                        copy.Children[i] = child.Clone();
                    else if (child.FieldName == "progVertex" || child.FieldName == "progFragment")
                    {
                        var stage = copy.Children[i] = Copy(child);
                        var source = Field(child, "m_SubPrograms");
                        var programs = stage.Children[child.Children.IndexOf(source)] = Copy(source);
                        var array = programs.Children[0] = Copy(Array(source));
                        ReplaceArray(array, child.FieldName == "progVertex" ? vertices : fragments);
                    }
                }
                var state = Field(copy, "m_State");
                Field(state, "m_Name").AsString = tag;
                Field(Items(Field(state, "m_Tags"), "tags").Single(IsLightMode), "second").AsString = tag;
                return copy;
            }

            private static void AppendDefaultSpot(AssetTypeValueField shader, int fileId)
            {
                const string name = StereoDirectionalLightingRequirement.DefaultSpot;
                const int softTextureId = 10001, hiddenNonModifiableTexture = 1 | 64;
                var props = Array(Field(Field(Field(shader, "m_ParsedForm"), "m_PropInfo"), "m_Props"));
                var property = ValueBuilder.DefaultValueFieldFromArrayTemplate(props.TemplateField);
                Field(property, "m_Name").AsString = Field(property, "m_Description").AsString = name;
                SetNumber(Field(property, "m_Type"), 4); // TexEnv
                SetNumber(Field(property, "m_Flags"), hiddenNonModifiableTexture);
                var texture = Field(property, "m_DefTexture");
                Field(texture, "m_DefaultName").AsString = string.Empty;
                SetNumber(Field(texture, "m_TexDim"), 2);
                var locked = Array(Field(shader, "m_NonModifiableTextures"));
                var pair = ValueBuilder.DefaultValueFieldFromArrayTemplate(locked.TemplateField);
                Field(pair, "first").AsString = name;
                var pointer = Field(pair, "second");
                SetNumber(Field(pointer, "m_FileID"), fileId);
                SetNumber(Field(pointer, "m_PathID"), softTextureId);
                ReplaceArray(props, new List<AssetTypeValueField>(props.Children) { property });
                ReplaceArray(locked, new List<AssetTypeValueField>(locked.Children) { pair });
            }

            private byte[] AdaptPunctual(byte[] source, OriginalSpiPipelineSourceLayout ps, bool isSpot, bool projected)
            {
                var lighting = Buffer(ps, Lighting);
                var volume = Buffer(ps, ProbeVolume);
                var globals = Buffer(ps, "$Globals");
                Require(lighting.Layout.ByteSize == BufferBytes && volume.Layout.ByteSize == 112,
                    "Punctual or probe buffer size differs");
                bool hasDirection = lighting.Layout.Members.Any(m => m.Parameter.Semantic == Direction);
                if (hasDirection) Vector(lighting, Direction, 0);
                else Require(isSpot, "A point pass requires the authored light position");
                Vector(lighting, OcclusionSelector, ColorRow * RowBytes);
                Vector(volume, "unity_ProbeVolumeParams", 0);
                int color = Vector(globals, LightColor);
                var matrix = globals.Layout.Members.Where(m => m.Parameter.Semantic == "unity_WorldToLight").ToArray();
                Require(matrix.Length == 1, "Punctual matrix ownership");
                var field = matrix[0].Parameter;
                Require(field.NumericType == UnityShaderNumericType.Float32 && field.MatrixRows == 4 &&
                    field.ComponentCount == 4 && field.ArrayCount == 0 && field.ByteOffset >= 0 &&
                    field.ByteOffset % RowBytes == 0 && field.ByteOffset <= globals.Layout.ByteSize - 64,
                    "Punctual matrix layout");
                var target = ps.Plan.Buffers.Single(b => b.Register == lighting.Register);
                for (int i = 0; i < Columns.Length; ++i)
                    Require(target.ReadableMasks[FirstShRow + i] == 0, "Punctual field overlaps an existing input");
                var first = Texture("_LightTexture0", 2);
                var radial = isSpot ? Texture("_LightTextureB0", 2) : null;
                var proxy = Texture(ProbeTexture, 3);
                var masks = new int[BufferBytes / RowBytes];
                // A spot can derive its attenuation entirely from the authored matrix.
                // When the position is absent, forbid reads from that row on both sides of the rewrite.
                masks[0] = hasDirection ? 15 : 0;
                masks[ColorRow] = 15;
                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(source, 0, lighting.Register, masks, ps.Plan.Textures);
                byte[] unshadowed = D3D11CurrentUrpForwardAdapter.AdaptStructuralUnshadowed(source, ps.Plan,
                    new D3D11CurrentUrpForwardAdapter.Addresses
                    {
                        ColorBuffer = globals.Register, ColorRow = color / RowBytes, LightBuffer = lighting.Register,
                        LightRow = 0, SelectorBuffer = lighting.Register, SelectorRow = ColorRow,
                        Volume = volume.Register, VolumeTexture = proxy.Register
                    }, hasDirection: hasDirection);
                byte[] result = PunctualLightProgram.Adapt(unshadowed, ps, globals.Register,
                    field.ByteOffset / RowBytes, lighting.Register, first, radial, rangeRelative, projectedSpot: projected);
                for (int i = 0; i < Columns.Length; ++i) masks[FirstShRow + i] = i == 4 || !isSpot ? 7 : 15;
                DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(result, 0, lighting.Register, masks, ps.Plan.Textures);
                return result;

                OriginalSpsSourceTexture Texture(string name, int dimension)
                {
                    var candidates = ps.Textures.Where(t => t.BindingName == name).ToArray();
                    Require(candidates.Length == 1 && candidates[0].UnityDimension == dimension, "Missing native light texture");
                    return candidates[0];
                }
            }

            private static void BindPunctual(UnityProgram program, AssetTypeValueField record,
                Dictionary<long, string> names, AssetTypeValueField indices, int next, bool projected)
            {
                string Name(long index) => ResolveName(names, index);
                var group = Items(record, "m_ConstantBuffers").Single(b => Name(Number(b, "m_NameIndex")) == Lighting);
                var binding = Items(record, "m_ConstantBufferBindings").Single(b => Name(Number(b, "m_NameIndex")) == Lighting);
                var selector = Items(group, "m_VectorParams").Single(b => Name(Number(b, "m_NameIndex")) == OcclusionSelector);
                var vectors = Array(Field(group, "m_VectorParams"));
                for (int i = 0; i < Columns.Length; ++i)
                {
                    string column = Columns[i];
                    int offset = (FirstShRow + i) * RowBytes;
                    var edit = new BufferBindingEdit { SourceName = i == 0 ? Lighting : Bank, TargetName = Bank,
                        TargetSize = BufferBytes, AppendedVector = new RuntimeBufferParameter(column, offset, 4) };
                    if (i == 0) edit.ParameterNames.Add(OcclusionSelector, PunctualColor);
                    program.Bindings = UnityBindings.Rewrite(program, record, Name, new[] { edit }, null);
                    if (i == 0)
                    {
                        int index = AddName(Bank);
                        SetNumber(Field(group, "m_NameIndex"), index);
                        SetNumber(Field(binding, "m_NameIndex"), index);
                        SetNumber(Field(selector, "m_NameIndex"), AddName(PunctualColor));
                    }
                    var value = selector.Clone();
                    SetNumber(Field(value, "m_NameIndex"), AddName(column));
                    SetNumber(Field(value, "m_Index"), offset);
                    ReplaceArray(vectors, new List<AssetTypeValueField>(vectors.Children) { value });
                }

                if (projected)
                {
                    const string alias = StereoDirectionalLightingRequirement.DefaultSpot;
                    var texture = Items(record, "m_TextureParams").Single(t => Name(Number(t, "m_NameIndex")) == "_LightTexture0");
                    program.Bindings = UnityBindings.RewriteTextureAlias(program, record, Name, System.Array.Empty<BufferBindingEdit>(),
                        "_LightTexture0", alias, checked((int)Number(texture, "m_Index")));
                    SetNumber(Field(texture, "m_NameIndex"), AddName(alias));
                }

                int AddName(string name)
                {
                    // Both selectors use the same new entries beyond the authored name table.
                    int index = next++;
                    if (names.TryGetValue(index, out string existing))
                    {
                        RequirePreserved(existing == name, "Punctual selector name mismatch");
                        return index;
                    }
                    Require(!names.ContainsValue(name), "Punctual field already has an owner");
                    names.Add(index, name);
                    AppendPair(indices, name, index);
                    return index;
                }
            }
        }
    }
}
