using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class LegacySourceMaterialMetaProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal bool StereoViewProjection => stage == 1;
        internal string NativeGlobalsDescription => "UNFULFILLED declared original Meta Float32 output values in the unchanged mixed Globals group. Preserve each original word, property/default/renderer override and unread word/padding. No inferred boost, clamp, gamma or baking default is supplied.";
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int[]> Masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private readonly Dictionary<int, int> declarationRows = new Dictionary<int, int>();
        private readonly HashSet<int> dynamicSlots = new HashSet<int>();
        private int stage, controlSlot;
        private string sourceVersion;

        internal static LegacySourceMaterialMetaProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
        {
            if (schema == null || schema.IsPlayer || schema.EntrySize != 8 || schema.HasLocalKeywordArrays
                || !schema.SupportsEnvelope(envelopeVersion) || (envelopeVersion != 201708220 && envelopeVersion != 201802150)) return null;
            long requirements = Number(record, "m_ShaderRequirements");
            if (requirements != 1 && requirements != 227) return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!modes.Any(mode => Text(mode, "second").Equals("Meta", StringComparison.OrdinalIgnoreCase))) return null;
            var groups = Items(record, "m_ConstantBuffers");
            var names = groups.Select(group => name(Number(group, "m_NameIndex"))).ToArray();
            bool vertex = stage == 1;
            bool worldSpace = requirements == 227 && names.Contains("UnityPerDraw")
                && (vertex ? !names.Contains("$Globals") : names.Contains("$Globals"))
                && Items(record, "m_KeywordIndices").Any(key => name(Number(key)) == "LIGHTMAP_OFF");
            if (!worldSpace && (vertex ? !names.Contains("$Globals") || !names.Contains("UnityPerDraw")
                : stage != 0 || !names.Contains("UnityPerCamera"))) return null;
            Require(modes.Length == 1 && !cubemap && (stage == 0 || stage == 1)
                && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == ""
                && Text(pass, "m_TextureName") == "" && !Field(pass, "m_HasInstancingVariant").AsBool
                && !ShaderSerializationSchema.ProceduralInstancing(pass)
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(key => ShaderSerializationSchema.IsProgramStageEmpty(pass, key)),
                "Original source material Meta requires its ordinary SM4 V/F pass");
            Require(!record["m_KeywordIndices"].IsDummy && record["m_GlobalKeywordIndices"].IsDummy && record["m_LocalKeywordIndices"].IsDummy,
                "Original source material Meta requires its complete global keyword representation");
            var keys = Items(record, "m_KeywordIndices").Select(key => name(Number(key))).ToArray();
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && (worldSpace ? HasLightmapSelectors(keys, stereo)
                    : keys.All(key => key == "UNITY_SINGLE_PASS_STEREO" || LegacySourceToggleSelectors.IsDeclared(properties, key))),
                "Original source material Meta selectors differ from their stereo, lightmap or declared Toggle roles");
            LegacyMetaPassProfile.ValidateControlBounds(record, name);

            var expected = new List<string>();
            if (!worldSpace || !vertex) expected.Add("$Globals");
            if (vertex || worldSpace) expected.Add("UnityPerDraw");
            if (vertex)
            {
                expected.Add(stereo ? "UnityStereoGlobals" : "UnityPerFrame");
                if (stereo) expected.Add("UnityStereoEyeIndex");
                expected.Add("UnityLightmaps");
            }
            else if (!worldSpace) expected.Add("UnityPerCamera");
            expected.Add("UnityMetaPass");
            RequireValid(names.Distinct(StringComparer.Ordinal).Count() == names.Length, "Duplicate original source material Meta group");
            Require(names.SequenceEqual(expected) && Items(record, "m_ConstantBufferBindings").Count == groups.Count,
                "Original source material Meta complete native group/order differs");
            Require(Items(record, "m_Samplers").Count == 0, "Original source material Meta inline samplers require a separate contract");
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                string semantic = name(Number(texture, "m_NameIndex")); int dimension = checked((int)Number(texture, "m_Dim"));
                Require(properties.TryGetValue(semantic, out var owner) && Number(owner, "m_Type") == 4
                    && (dimension == 2 || dimension == 3 || dimension == 4) && !ShaderSerializationSchema.MultisampledTexture(texture)
                    && (Number(Field(owner, "m_DefTexture"), "m_TexDim") == 1 || Number(Field(owner, "m_DefTexture"), "m_TexDim") == dimension),
                    "Original source material Meta texture lacks its authored concrete view: " + semantic);
            }

            var result = new LegacySourceMaterialMetaProfile { stage = stage, sourceVersion = version };
            var slots = new HashSet<int>();
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index]; string semantic = names[index];
                var fields = new List<RuntimeBufferParameter>(); int bytes;
                switch (semantic)
                {
                    case "$Globals":
                        bytes = ReadGlobals(group, name, properties, fields);
                        break;
                    case "UnityPerDraw":
                        bytes = 160;
                        if (vertex) fields.Add(M("unity_ObjectToWorld", 0));
                        if (worldSpace) fields.Add(M("unity_WorldToObject", 64));
                        break;
                    case "UnityPerFrame": bytes = 368; fields.Add(M("unity_MatrixVP", 272)); break;
                    case "UnityStereoGlobals": bytes = 1088; fields.Add(M("unity_StereoMatrixVP", 384, 2)); break;
                    case "UnityStereoEyeIndex":
                        bytes = 16; fields.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32)); break;
                    case "UnityLightmaps": bytes = 32; fields.AddRange(new[] { V("unity_LightmapST", 0, 4), V("unity_DynamicLightmapST", 16, 4) }); break;
                    case "UnityPerCamera": bytes = stereo ? 128 : 144; fields.Add(V("_Time", 0, 4)); break;
                    default:
                        bytes = 48; fields.Add(new RuntimeBufferParameter(vertex ? "unity_MetaVertexControl" : "unity_MetaFragmentControl",
                            vertex ? 0 : 16, 4, numericType: UnityShaderNumericType.Bool32)); break;
                }
                var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1, "Missing or duplicate original source material Meta binding");
                int slot = checked((int)Number(bindings[0], "m_Index"));
                RequireValid(slot >= 0 && slot < 15 && slots.Add(slot), "Invalid or duplicate original source material Meta register");
                var masks = LegacyMetaPassProfile.Validate(group, bytes, fields, name);
                foreach (var field in fields.Where(field => semantic != "$Globals" || IsNativeOutput(field.Semantic)))
                    Require(!properties.ContainsKey(field.Semantic), "Original source material Meta native field shadows an authored property");
                if (semantic == "UnityMetaPass") { masks[vertex ? 0 : 1] = 3; result.controlSlot = slot; }
                // World-space normals consume the upper 3x3. The stored inverse
                // matrix remains a float4x4 even though DXBC ends at row 6.
                if (worldSpace && semantic == "UnityPerDraw")
                {
                    for (int row = 4; row < 7; row++) masks[row] = 7;
                    masks[7] = 0;
                }
                result.Masks.Add(semantic, masks);
                int rows = System.Array.FindLastIndex(masks, mask => mask != 0) + 1;
                Require(rows > 0, "Original source material Meta cannot qualify an empty native declaration");
                result.declarationRows.Add(slot, rows);
                if (semantic == "UnityStereoGlobals") result.dynamicSlots.Add(slot);
                if (semantic == "$Globals")
                    result.Globals = new RuntimeNativeBufferPlan(semantic, bytes, fields.Select(field => new RuntimeNativeBufferMember(field,
                        !IsNativeOutput(field.Semantic), IsNativeOutput(field.Semantic)
                            ? "UNFULFILLED exact original Meta Float32 " + field.Semantic + " word, original native/material/renderer precedence and draw assignment. No derived value or baking default is supplied."
                            : null)).ToList().AsReadOnly());
                else if (semantic != "UnityStereoEyeIndex")
                {
                    if (semantic == "UnityStereoGlobals") fields = new List<RuntimeBufferParameter> { M("unity_StereoMatrixVP", 512, 2) };
                    result.Aliases.Add(semantic, new RuntimeBufferPlan(semantic,
                        "_ShaderConversion_OriginalMaterialMeta_" + (vertex ? "Vertex_" : "Fragment_") + (stereo ? "Spi_" : "Mono_") + semantic,
                        semantic == "UnityStereoGlobals" ? 1056 : bytes, fields.AsReadOnly(), RuntimeBufferLifetime.Draw));
                }
            }
            return result;
        }

        private static bool HasLightmapSelectors(string[] keys, bool stereo)
            => keys.Length == (stereo ? 5 : 4) && keys.Contains("LIGHTMAP_OFF") && keys.Contains("DYNAMICLIGHTMAP_OFF")
                && (keys.Contains("SHADOWS_DEPTH") || keys.Contains("SHADOWS_CUBE"))
                && (keys.Contains("DIRLIGHTMAP_OFF") || keys.Contains("DIRLIGHTMAP_COMBINED") || keys.Contains("DIRLIGHTMAP_SEPARATE"));

        internal void ValidateProgram(byte[] originalDxbc)
        {
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, "Original source material Meta program: " + string.Join("; ", validation.Diagnostics));
            var sections = DxbcFormat.ParseContainer(originalDxbc);
            var program = DxbcFormat.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(program.Version == ((uint)stage << 16 | 0x40u), "Original source material Meta stage/model differs");
            var declarations = program.Instructions.Where(instruction => instruction.Opcode == DxbcFormat.DclCb).ToArray();
            Require(declarations.Length == declarationRows.Count, "Original source material Meta declaration count differs");
            foreach (var declaration in declarations)
            {
                var operand = declaration.Operands[0]; int slot = checked((int)operand.Indices[0].Immediate);
                Require(operand.Indices.Length == 2 && operand.Indices.All(index => index.Relative == null)
                    && declarationRows.TryGetValue(slot, out int rows) && operand.Indices[1].Immediate == rows
                    && declaration.Words[0] == (dynamicSlots.Contains(slot) ? 0x4000859u : 0x4000059u),
                    "Original source material Meta declaration extent/access differs");
            }
            var controls = DxbcMetaControlProof.Validate(originalDxbc, stage, controlSlot, stage == 1 ? 0 : 1);
            RequireProgram(controls.RejectionKind, "Original source material Meta controls: " + string.Join("; ", controls.Diagnostics));
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyMetaPassProducer", "OriginalSourceMaterialMetaDraw",
                "UNFULFILLED exact original Unity " + sourceVersion + " material Meta draw, GI target and native input producer. Preserve all source programs, selectors, material properties/resources, original pass state/order, dependencies, framebuffer/viewport/projection, timing and renderer assignment. "
                + "Retain original mesh positions and UV streams, object transform, both original lightmap atlas transforms and Meta view-projection bits. For SPS copy only the declared paired VP384 to the private VP512 alias; no inverse matrix, camera position or undeclared stream/field is inferred. "
                + "Supply every original raw Bool32 Meta control word, including unread z/w and padding: zero is false and any set bit true in the retained ordered MOVC x/y controls. Do not normalize or infer baking defaults. "
                + "Preserve the complete original native groups, mixed Globals, declared Float32 output boost/clamp/gamma words and any declared Time vector with their original compiled swizzles/scaling, material/default/renderer precedence, texture samples, alpha/discard and authored arithmetic. No absent field is fabricated. "
                + "Inputs belong to the original Meta draw, not a viewer camera. No bake, native value/resource writer, GI service, host/URP substitute, default or runtime admission is supplied.", subshader, pass);

        internal static int ReadGlobals(AssetTypeValueField group, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, List<RuntimeBufferParameter> fields)
        {
            int bytes = checked((int)Number(group, "m_Size"));
            RequireValid(bytes > 0 && bytes % 16 == 0, "Invalid original source material Meta Globals size");
            RequireLimit(bytes <= 65536, "Original source material Meta Globals exceeds the buffer limit");
            Require(Items(group, "m_MatrixParams").Count == 0, "Original source material Meta authored matrices require a separate contract");
            OriginalUnadmittedNativeBuffer.Read(group, name);
            foreach (var field in Items(group, "m_VectorParams")) fields.Add(GlobalsField(field, name, properties));
            return bytes;
        }

        private static RuntimeBufferParameter GlobalsField(AssetTypeValueField field, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            string semantic = name(Number(field, "m_NameIndex")); int width = checked((int)Number(field, "m_Dim"));
            Require(Number(field, "m_Type") == (int)UnityShaderNumericType.Float32 && Number(field, "m_ArraySize") == 0 && width >= 1 && width <= 4,
                "Original source material Meta field requires its Float32 scalar/vector storage");
            if (IsNativeOutput(semantic)) Require(width == 1 && !properties.ContainsKey(semantic), "Original Meta output word conflicts with authored storage");
            else
            {
                bool direct = properties.TryGetValue(semantic, out var property);
                bool transform = !direct && semantic.EndsWith("_ST", StringComparison.Ordinal)
                    && properties.TryGetValue(semantic.Substring(0, semantic.Length - 3), out property) && Number(property, "m_Type") == 4;
                Require(direct || transform, "Original source material Meta field lacks its authored owner: " + semantic);
                long type = Number(property, "m_Type");
                Require(transform ? width == 4 : type == 0 || type == 1 ? width <= 4 : (type == 2 || type == 3) && width == 1,
                    "Original source material Meta field differs from its authored property storage");
            }
            return V(semantic, checked((int)Number(field, "m_Index")), width);
        }

        internal static bool IsNativeOutput(string semantic)
            => semantic == "unity_OneOverOutputBoost" || semantic == "unity_MaxOutputValue" || semantic == "unity_UseLinearSpace";
        private static RuntimeBufferParameter V(string semantic, int offset, int width) => new RuntimeBufferParameter(semantic, offset, width);
        private static RuntimeBufferParameter M(string semantic, int offset, int count = 0) => new RuntimeBufferParameter(semantic, offset, 4, matrixRows: 4, arrayCount: count);
    }
}
