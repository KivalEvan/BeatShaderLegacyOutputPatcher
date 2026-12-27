using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // This generated source declares an external scalar separately from its
    // authored _GlowInput range. Keep the original native word and multiplication;
    // neither the name nor the material input establishes its value producer.
    internal sealed class LegacyOriginalGlowValueProfile
    {
        internal const string Semantic = "_Glow";
        internal int GlowByteOffset => 100;
        internal int ReadableMask => 2;
        private bool validated;
        private const string RequiredValue = "UNFULFILLED exact original Unity 2019.3.15f1 external Float32 _Glow scalar at $Globals byte100, cb0 row6.y, in the unchanged 256-byte original native/material group. Preserve the exact original scalar word, including its source encoding and exceptional values, selected original renderer/global assignment, native/material/global/renderer override precedence and draw/update timing. Keep every original group word and authored property/default/renderer override, including the distinct authored _GlowInput at byte104. Retain the original multiplication of the COLOR0.w fragment input by _Glow. Do not copy _GlowInput, infer an intensity/range, convert or clamp the word, fabricate a default or bind a replacement group. The exact original external value/update producer remains required and unfulfilled; no provider, renderer service or runtime admission is supplied.";

        private sealed class FieldContract
        {
            internal readonly string Name;
            internal readonly int Offset, Width, PropertyType;
            internal FieldContract(string name, int offset, int width, int propertyType)
            { Name = name; Offset = offset; Width = width; PropertyType = propertyType; }
        }

        private static readonly FieldContract[] Fields = {
            new FieldContract("_Saturation", 48, 1, 3), new FieldContract("_Luminosity", 52, 1, 3),
            new FieldContract("_SpreadInput", 60, 1, 3), new FieldContract("_TimeOffset", 68, 1, 3),
            new FieldContract("_Color", 80, 4, 0), new FieldContract("_Gay", 96, 1, 3),
            new FieldContract(Semantic, 100, 1, -1), new FieldContract("_GlowInput", 104, 1, 3),
            new FieldContract("_ActualSpeed", 108, 1, 3), new FieldContract("_GlowToggle", 112, 1, 3),
            new FieldContract("_ColBright", 116, 1, 2), new FieldContract("_GradTexScrollYInput", 128, 1, 3),
            new FieldContract("_GradTexScrollXInput", 132, 1, 3), new FieldContract("_ALEnable", 160, 1, 2),
            new FieldContract("_ALNyoomMult", 168, 1, 3), new FieldContract("_ALGapeMult", 172, 1, 3),
            new FieldContract("_ALGlowMult", 176, 1, 3), new FieldContract("_ALNyoomBand", 180, 1, 3),
            new FieldContract("_ALGlowBand", 184, 1, 3), new FieldContract("_ALGapeBand", 188, 1, 3),
            new FieldContract("_ALGlowSmoothing", 196, 1, 3), new FieldContract("_ALGapeSmoothing", 200, 1, 3),
            new FieldContract("_ALDelay", 204, 1, 3), new FieldContract("_ALCCRange", 208, 1, 3),
            new FieldContract("_ALThemeColor", 212, 1, 3), new FieldContract("_MainTex_ST", 224, 4, 4),
            new FieldContract("_GradTex_ST", 240, 4, 4)
        };

        internal string Value(RuntimeBufferParameter field)
        {
            Require(validated, "Original external glow scalar lacks its compiled read proof");
            Require(field != null && field.Semantic == Semantic && field.ByteOffset == 100 && field.ComponentCount == 1
                && field.MatrixRows == 0 && field.ArrayCount == 0 && field.NumericType == UnityShaderNumericType.Float32,
                "Original external glow scalar descriptor differs from its native field");
            return RequiredValue;
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
        {
            Require(validated, "Original external glow scalar has not been qualified");
            return new ShaderRuntimeRequirement("OriginalAuthoredGlowValue", Semantic, RequiredValue
                + " Preserve every original program, selector, native group, property tree, dependency, fallback, capability flag and pass/draw state. Static programs do not prove object instancing or fulfill any independent texture/camera/draw producer; runtime registration remains rejected until all obligations are fulfilled.", subshader, pass);
        }

        internal static LegacyOriginalGlowValueProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (stage != 0 || version != "2019.3.15f1") return null;
            var globals = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            if (!globals.Any(b => Items(b, "m_VectorParams").Any(v => name(Number(v, "m_NameIndex")) == Semantic))) return null;
            bool companion = properties.ContainsKey("_GlowInput") || properties.ContainsKey("_ALGlowMult")
                || globals.Any(b => Items(b, "m_VectorParams").Any(v => name(Number(v, "m_NameIndex")) == "_GlowInput"
                    || name(Number(v, "m_NameIndex")) == "_ALGlowMult"));
            if (!companion) return null;
            RequireValid(globals.Length == 1, "Duplicate original external glow globals group");
            Require(!cubemap && Number(record, "m_GpuProgramType") == 17 && Number(record, "m_ShaderRequirements") == 33
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original external glow stage/version/pass/capability");
            Require(!Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)),
                "Original external glow requires its measured pass without a LightMode");
            var global = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(global.Distinct(StringComparer.Ordinal).Count() == global.Length && Items(record, "m_LocalKeywordIndices").Count == 0
                && global.All(k => k == "UNITY_SINGLE_PASS_STEREO" || k == "_CUSTOMCOLORS_ON")
                && global.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original external glow selectors");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            RequireValid(bindings.Length == 1, "Duplicate or missing original external glow binding");
            Require(Number(bindings[0], "m_Index") == 0, "Original external glow must retain its cb0 binding");
            var buffer = globals[0]; var vectors = Items(buffer, "m_VectorParams");
            Require(Number(buffer, "m_Size") == 256 && Items(buffer, "m_MatrixParams").Count == 0 && Items(buffer, "m_StructParams").Count == 0
                && vectors.Count == Fields.Length, "Unqualified original external glow complete native/material packing");
            RequireValid(vectors.Select(v => name(Number(v, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == vectors.Count,
                "Duplicate original external glow group member");
            foreach (var expected in Fields)
            {
                var field = vectors.SingleOrDefault(v => name(Number(v, "m_NameIndex")) == expected.Name);
                Require(field != null && Number(field, "m_Index") == expected.Offset && Number(field, "m_Type") == 0
                    && Number(field, "m_Dim") == expected.Width && Number(field, "m_ArraySize") == 0,
                    "Original external glow group field layout differs: " + expected.Name);
                if (expected.PropertyType < 0)
                    Require(!properties.ContainsKey(expected.Name), "Original external glow cannot be an authored material value");
                else if (expected.PropertyType == 4)
                    Require(!properties.ContainsKey(expected.Name) && properties.TryGetValue(expected.Name.Substring(0, expected.Name.Length - 3), out var texture)
                        && Number(texture, "m_Type") == 4, "Original external glow transform lacks its authored texture");
                else
                    Require(properties.TryGetValue(expected.Name, out var property) && Number(property, "m_Type") == expected.PropertyType,
                        "Original external glow group lacks its exact authored property ownership/type: " + expected.Name);
            }
            return new LegacyOriginalGlowValueProfile();
        }

        internal void ValidateProgram(byte[] originalDxbc, int globalsSlot)
        {
            validated = false;
            RequireValid(originalDxbc != null, "Missing original external glow program");
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, "Original external glow program: " + string.Join("; ", validation.Diagnostics));
            Require(globalsSlot == 0, "Original external glow requires its original cb0 draw binding");
            var sections = D.ParseContainer(originalDxbc);
            var shader = D.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == 0x40u, "Original external glow requires its measured SM4 fragment");
            var signatures = sections.Where(s => s.Tag == "ISGN").ToArray();
            Require(signatures.Length == 1 && D.DecodeSignature(signatures[0].Data).Count(s => s.Name == "COLOR"
                && s.SemanticIndex == 0 && s.SystemValue == 0 && s.ComponentType == 3 && s.Register == 2 && s.Mask == 15 && s.UsedMask == 15) == 1,
                "Original external glow requires its original Float32 COLOR0 input");
            var declarations = shader.Instructions.Where(i => i.Opcode == D.DclCb && i.Operands.Length == 1
                && i.Operands[0].Indices.Length == 2 && i.Operands[0].Indices[0].Immediate == 0).ToArray();
            Require(declarations.Length == 1 && declarations[0].Words.SequenceEqual(new[] { 0x4000059u, 0x208e46u, 0u, 16u }),
                "Original external glow requires its complete original static group declaration");
            int reads = 0;
            foreach (var instruction in shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode)))
                foreach (var operand in instruction.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == D.Cb))
                {
                    Require(operand.Indices.Length == 2, "Original external glow buffer index differs");
                    if (operand.Indices[0].Immediate != 0) continue;
                    Require(operand.Indices.All(i => i.Relative == null), "Original external glow requires static source group reads");
                    if (operand.Indices[1].Immediate != 6) continue;
                    bool includesGlow = operand.Selection == 2 ? operand.Components == 1
                        : operand.Selection == 1 ? Enumerable.Range(0, 4).Any(l => (operand.Components >> (l * 2) & 3) == 1)
                        : (operand.Components & 2) != 0;
                    if (!includesGlow) continue;
                    Require(instruction.Words.SequenceEqual(new[] { 0x8000038u, 0x100082u, 6u, 0x10103au, 2u, 0x20801au, 0u, 6u }),
                        "Original external glow requires its exact unchanged COLOR0.w multiplication");
                    reads++;
                }
            Require(reads == 1, "Original external glow source read count differs");
            validated = true;
        }
    }
}
