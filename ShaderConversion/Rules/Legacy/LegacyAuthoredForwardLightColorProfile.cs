using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Independently pinned Unity 2018.1.6f1 and 2019.3.2f1/.14f1/.15f1
    // UnityLightingCommon.cginc:6 declare fixed4 _LightColor0. The corresponding
    // UnityStandardCore MainLight/AdditiveLight read RGB. This native ABI is
    // independent of the measured generated material packing below.
    internal sealed class LegacyAuthoredForwardLightColorProfile
    {
        internal const string Semantic = "_LightColor0";
        internal int LightColorByteOffset { get; }
        internal int ReadableMask => 7;
        internal string RequiredValue { get; }
        private readonly int[] declarationRows;
        private readonly int integerMaterialOffset;

        // Key: exact release/mode/model/requirements/bytes/light/matrix/texel/
        // complete authored offset:width set/global|local authored selectors. Values are the
        // original static declaration extents; unused group tail words remain.
        private static readonly Dictionary<string, int[]> Contracts = new Dictionary<string, int[]>(StringComparer.Ordinal)
        {
            ["2018.1.6f1/FORWARDADD/18/1052395/112/32/-1/-1//|"] = new[] { 3 },
            ["2018.1.6f1/FORWARDADD/18/1052395/176/32/64/-1//|"] = new[] { 8 },
            ["2018.1.6f1/FORWARDADD/18/1052395/256/32/144/128//|"] = new[] { 13 },
            ["2018.1.6f1/FORWARDBASE/18/1052395/112/32/-1/-1/68:1;72:1;80:4;96:1/|"] = new[] { 7 },
            ["2019.3.14f1/FORWARDADD/17/227/144/32/-1/-1/64:1;68:1;80:4;96:4;112:1/|"] = new[] { 8 },
            ["2019.3.14f1/FORWARDADD/17/227/208/96/32/-1/128:1;132:1;144:4;160:4;176:1/|"] = new[] { 12 },
            ["2019.3.14f1/FORWARDADD/17/227/288/176/112/96/208:1;212:1;224:4;240:4;256:1/|"] = new[] { 17 },
            ["2019.3.14f1/FORWARDBASE/17/227/144/32/-1/-1/64:1;68:1;80:4;96:4;112:1/|"] = new[] { 8 },
            ["2019.3.15f1/FORWARDADD/17/227/112/32/-1/-1/64:1;80:4;96:1/|_CUSTOMCOLORS_ON;_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDADD/17/227/112/32/-1/-1/64:1;80:4;96:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDADD/17/227/112/32/-1/-1/68:1;72:1;80:4;96:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDADD/17/227/112/32/-1/-1/68:1;72:1;80:4;96:1/|_DESATURATETYPE_NATURALCLASSIC;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDADD/17/227/128/32/-1/-1//_CUSTOMCOLORS_ON|"] = new[] { 3 },
            ["2019.3.15f1/FORWARDADD/17/227/128/32/-1/-1//|"] = new[] { 3 },
            ["2019.3.15f1/FORWARDADD/17/227/128/32/-1/-1/120:1/|"] = new[] { 8 },
            ["2019.3.15f1/FORWARDADD/17/227/144/32/64/-1//|"] = new[] { 8 },
            ["2019.3.15f1/FORWARDADD/17/227/144/32/64/-1/128:4/|"] = new[] { 9 },
            ["2019.3.15f1/FORWARDADD/17/227/144/32/64/-1/128:4/|_CUSTOMCOLORS_ON"] = new[] { 9 },
            ["2019.3.15f1/FORWARDADD/17/227/176/96/32/-1/128:1;144:4;160:1/|_CUSTOMCOLORS_ON;_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 11 },
            ["2019.3.15f1/FORWARDADD/17/227/176/96/32/-1/128:1;144:4;160:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 11 },
            ["2019.3.15f1/FORWARDADD/17/227/176/96/32/-1/132:1;136:1;144:4;160:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 11 },
            ["2019.3.15f1/FORWARDADD/17/227/176/96/32/-1/132:1;136:1;144:4;160:1/|_DESATURATETYPE_NATURALCLASSIC;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 11 },
            ["2019.3.15f1/FORWARDADD/17/227/192/96/32/-1//_CUSTOMCOLORS_ON|"] = new[] { 7 },
            ["2019.3.15f1/FORWARDADD/17/227/192/96/32/-1//|"] = new[] { 7 },
            ["2019.3.15f1/FORWARDADD/17/227/192/96/32/-1/184:1/|"] = new[] { 12 },
            ["2019.3.15f1/FORWARDADD/17/227/256/176/112/96/208:1;224:4;240:1/|_CUSTOMCOLORS_ON;_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 16 },
            ["2019.3.15f1/FORWARDADD/17/227/256/176/112/96/208:1;224:4;240:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 16 },
            ["2019.3.15f1/FORWARDADD/17/227/256/176/112/96/212:1;216:1;224:4;240:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 16 },
            ["2019.3.15f1/FORWARDADD/17/227/256/176/112/96/212:1;216:1;224:4;240:1/|_DESATURATETYPE_NATURALCLASSIC;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 16 },
            ["2019.3.15f1/FORWARDADD/17/227/272/176/112/96//_CUSTOMCOLORS_ON|"] = new[] { 12 },
            ["2019.3.15f1/FORWARDADD/17/227/272/176/112/96//|"] = new[] { 12 },
            ["2019.3.15f1/FORWARDADD/17/227/272/176/112/96/264:1/|"] = new[] { 17 },
            ["2019.3.15f1/FORWARDADD/17/227/80/32/-1/-1//|"] = new[] { 3 },
            ["2019.3.15f1/FORWARDADD/17/227/80/32/-1/-1/64:4/|"] = new[] { 5 },
            ["2019.3.15f1/FORWARDADD/17/227/80/32/-1/-1/64:4/|_CUSTOMCOLORS_ON"] = new[] { 5 },
            ["2019.3.15f1/FORWARDADD/17/4075/240/32/-1/-1/80:1;84:1;88:1;92:1;96:1;100:1;116:1;124:1;128:1;132:1;144:4;160:1;164:1;168:1;192:1;200:1;204:1;208:1;212:1;216:1;220:1/|"] = new[] { 14 },
            ["2019.3.15f1/FORWARDADD/17/4075/304/32/64/-1/144:1;148:1;152:1;156:1;160:1;164:1;180:1;188:1;192:1;196:1;208:4;224:1;228:1;232:1;256:1;264:1;268:1;272:1;276:1;280:1;284:1/|"] = new[] { 18 },
            ["2019.3.15f1/FORWARDADD/17/4075/384/32/144/128/224:1;228:1;232:1;236:1;240:1;244:1;260:1;268:1;272:1;276:1;288:4;304:1;308:1;312:1;336:1;344:1;348:1;352:1;356:1;360:1;364:1/|"] = new[] { 23 },
            ["2019.3.15f1/FORWARDADD/18/1101803/128/32/-1/-1/64:4;80:4;96:1;100:1;104:1/|"] = new[] { 7 },
            ["2019.3.15f1/FORWARDADD/18/1101803/192/96/32/-1/128:4;144:4;160:1;164:1;168:1/|"] = new[] { 11 },
            ["2019.3.15f1/FORWARDADD/18/1101803/272/176/112/96/208:4;224:4;240:1;244:1;248:1/|"] = new[] { 16 },
            ["2019.3.15f1/FORWARDBASE/17/227/112/32/-1/-1/64:1;72:1;80:4;96:1;100:1/|_CUSTOMCOLORS_ON;_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDBASE/17/227/112/32/-1/-1/64:1;72:1;80:4;96:1;100:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDBASE/17/227/112/32/-1/-1/68:1;72:1;80:4;96:1/|_DESATURATETYPE_LUMINANCE;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDBASE/17/227/112/32/-1/-1/68:1;72:1;80:4;96:1/|_DESATURATETYPE_NATURALCLASSIC;_MATERIALTYPE_MATCAP;_WORLDNORMAL_WORLDNORMAL"] = new[] { 7 },
            ["2019.3.15f1/FORWARDBASE/17/227/144/32/-1/-1/64:1;80:4;96:1;100:1;104:1;112:4/_CUSTOMCOLORS_ON|"] = new[] { 8 },
            ["2019.3.15f1/FORWARDBASE/17/227/144/32/-1/-1/64:1;80:4;96:1;100:1;104:1;112:4/|"] = new[] { 8 },
            ["2019.3.15f1/FORWARDBASE/17/227/144/32/-1/-1/68:1;80:4;96:1;100:1;104:1;120:1/|"] = new[] { 8 },
            ["2019.3.15f1/FORWARDBASE/17/227/80/32/-1/-1//|"] = new[] { 3 },
            ["2019.3.15f1/FORWARDBASE/17/227/80/32/-1/-1/64:4/|"] = new[] { 5 },
            ["2019.3.15f1/FORWARDBASE/17/227/80/32/-1/-1/64:4/|_CUSTOMCOLORS_ON"] = new[] { 5 },
            ["2019.3.15f1/FORWARDBASE/17/4075/240/32/-1/-1/80:1;84:1;88:1;92:1;96:1;100:1;116:1;124:1;128:1;132:1;144:4;160:1;164:1;168:1;192:1;200:1;204:1;208:1;212:1;216:1;220:1/|"] = new[] { 14 },
            ["2019.3.15f1/FORWARDBASE/18/1101803/128/32/-1/-1/64:4;80:4;96:1;100:1;104:1/|"] = new[] { 7 },
            ["2019.3.2f1/FORWARDADD/17/227/128/32/-1/-1/64:1;68:1;72:1;76:1;80:4;108:1/_CUSTOMCOLORS_ON|"] = new[] { 7 },
            ["2019.3.2f1/FORWARDADD/17/227/128/32/-1/-1/64:1;68:1;72:1;76:1;80:4;108:1/|"] = new[] { 7 },
            ["2019.3.2f1/FORWARDADD/17/227/192/96/32/-1/128:1;132:1;136:1;140:1;144:4;172:1/_CUSTOMCOLORS_ON|"] = new[] { 11 },
            ["2019.3.2f1/FORWARDADD/17/227/192/96/32/-1/128:1;132:1;136:1;140:1;144:4;172:1/|"] = new[] { 11 },
            ["2019.3.2f1/FORWARDADD/17/227/272/176/112/96/208:1;212:1;216:1;220:1;224:4;252:1/_CUSTOMCOLORS_ON|"] = new[] { 16 },
            ["2019.3.2f1/FORWARDADD/17/227/272/176/112/96/208:1;212:1;216:1;220:1;224:4;252:1/|"] = new[] { 16 },
            ["2019.3.2f1/FORWARDBASE/17/227/128/32/-1/-1/64:1;68:1;72:1;76:1;80:4;96:1;100:1;104:1;108:1/_CUSTOMCOLORS_ON|"] = new[] { 7 },
            ["2019.3.2f1/FORWARDBASE/17/227/128/32/-1/-1/64:1;68:1;72:1;76:1;80:4;96:1;100:1;104:1;108:1/|"] = new[] { 7 },
        };

        private LegacyAuthoredForwardLightColorProfile(string version, int offset, int bytes, int[] rows, int integerOffset = -1)
        {
            LightColorByteOffset = offset;
            declarationRows = (int[])rows.Clone();
            integerMaterialOffset = integerOffset;
            RequiredValue = "UNFULFILLED exact original Unity " + version + " selected-light Float32 _LightColor0 vector4 at $Globals byte"
                + offset.ToString(CultureInfo.InvariantCulture) + " in its unchanged " + bytes.ToString(CultureInfo.InvariantCulture)
                + "-byte native group. Preserve all four original words, original color/intensity/encoding, selected-light assignment and native/material/renderer/global override precedence. The compiled lighting reads RGB; alpha remains preserved and unread. Keep every original group word, authored property/default/renderer override and source-eye correspondence. Do not bind a replacement buffer, reconstruct a host/URP light, multiply or convert the color, normalize, zero unread words or invent defaults. No native value producer or runtime admission is supplied.";
        }

        internal string Value(RuntimeBufferParameter field)
        {
            Require(field != null && field.Semantic == Semantic && field.ByteOffset == LightColorByteOffset
                && field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                && field.ArrayCount == 0 && field.MatrixRows == 0, "Original forward light color descriptor differs from its qualified field");
            return RequiredValue;
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalAuthoredForwardLightColor", Semantic, RequiredValue
                + " Preserve original ForwardBase/ForwardAdd selection, light/pass/draw order, blend/depth state, attachments and timing. This field contract qualifies no light matrix, shadow/probe/attenuation resource, object instancing, original renderer service or provider. Those independent obligations remain required and unfulfilled; reject runtime registration until each is fulfilled.", subshader, pass);

        internal void ValidateProgram(byte[] originalDxbc, int globalsSlot)
        {
            RequireValid(originalDxbc != null, "Missing original forward light-color program");
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, string.Join("; ", validation.Diagnostics));
            Require(globalsSlot == 0, "Original forward light-color globals must retain their measured slot");
            // Core has validated the complete container and token lengths. Inspect
            // only the native declaration; Core's existing masks then forbid any
            // relative read in this static group, as well as color alpha/padding.
            int chunks = checked((int)ReadWord(originalDxbc, 28));
            bool declaration = false;
            for (int chunk = 0; chunk < chunks; chunk++)
            {
                int offset = checked((int)ReadWord(originalDxbc, 32 + chunk * 4));
                uint tag = ReadWord(originalDxbc, offset);
                if (tag != 0x52444853 && tag != 0x58454853) continue;
                int start = offset + 8, end = start + checked((int)ReadWord(originalDxbc, offset + 4));
                for (int cursor = start + 8; cursor < end;)
                {
                    uint token = ReadWord(originalDxbc, cursor);
                    int length = checked((int)(token >> 24 & 0x7f));
                    if ((token & 0x7ff) == 89 && ReadWord(originalDxbc, cursor + 8) == globalsSlot)
                    {
                        Require(!declaration && length == 4 && ReadWord(originalDxbc, cursor + 4) == 0x208e46
                            && (token & 0x800) == 0 && declarationRows.Contains(checked((int)ReadWord(originalDxbc, cursor + 12))),
                            "Original authored forward light-color group requires its measured static declaration and extent");
                        declaration = true;
                    }
                    cursor += length * 4;
                }
            }
            Require(declaration, "Missing original forward light-color globals declaration");
            if (integerMaterialOffset >= 0) ValidateIntegerMaterial(originalDxbc);
        }

        private void ValidateIntegerMaterial(byte[] originalDxbc)
        {
            var shader = D.DecodeShader(DxbcProgramModel.ShaderSection(D.ParseContainer(originalDxbc)).Data);
            Require(shader.Version == 0x40u, "Original authored integer material requires its measured SM4 fragment");
            int row = integerMaterialOffset / 16, reads = 0;
            foreach (var instruction in shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode)))
                foreach (var operand in instruction.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == D.Cb))
                {
                    Require(operand.Indices.Length == 2, "Original authored integer material buffer index differs");
                    if (operand.Indices[0].Immediate != 0) continue;
                    Require(operand.Indices.All(i => i.Relative == null), "Original authored integer material requires static native group reads");
                    if (operand.Indices[1].Immediate != row) continue;
                    // The other declared words sharing this row are floating-point
                    // material values. Only the original scalar y test owns postpr.
                    bool includesInteger = operand.Selection == 2 ? operand.Components == 1
                        : operand.Selection == 1 ? Enumerable.Range(0, 4).Any(l => (operand.Components >> (l * 2) & 3) == 1)
                        : (operand.Components & 2) != 0;
                    if (!includesInteger) continue;
                    Require(instruction.Words.SequenceEqual(new[] { 0x404001fu, 0x20801au, 0u, (uint)row }),
                        "Original authored Int32 postpr requires its exact scalar IF_NZ read");
                    reads++;
                }
            Require(reads == 1, "Original authored Int32 postpr conditional read count differs");
        }

        private static uint ReadWord(byte[] bytes, int offset)
            => (uint)bytes[offset] | (uint)bytes[offset + 1] << 8 | (uint)bytes[offset + 2] << 16 | (uint)bytes[offset + 3] << 24;

        internal static LegacyAuthoredForwardLightColorProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (stage != 0) return null;
            long model = Number(record, "m_GpuProgramType"), requirements = Number(record, "m_ShaderRequirements");
            bool qualifiedTarget = version == "2018.1.6f1" && model == 18 && requirements == 1052395
                || (version == "2019.3.2f1" || version == "2019.3.14f1" || version == "2019.3.15f1") && model == 17 && requirements == 227
                || version == "2019.3.15f1" && model == 17 && requirements == 4075
                || version == "2019.3.15f1" && model == 18 && requirements == 1101803;
            if (!qualifiedTarget) return null;
            var globals = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            if (!globals.Any(b => Items(b, "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == Semantic))) return null;
            RequireValid(globals.Length == 1, "Duplicate original forward light-color globals group");
            Require(!cubemap && Number(record, "m_ShaderHardwareTier") == 3 && Number(pass, "m_ProgramMask") == 6
                && Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original forward light-color stage/pass/capability");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            Require(modes.Length == 1 && (modes[0] == "FORWARDBASE" || modes[0] == "FORWARDADD"), "Unqualified original forward light-color pass mode");
            bool additive = modes[0] == "FORWARDADD";
            bool separateKeywords = version != "2018.1.6f1";
            var globalKeys = Items(record, separateKeywords ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            var localKeys = separateKeywords ? Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray() : System.Array.Empty<string>();
            Require(!localKeys.Any(ConventionalSelectors.Contains), "Original authored forward light-color native selectors must remain global");
            var keys = globalKeys.Concat(localKeys).ToArray();
            string light = ValidateSelectors(keys, stereo, additive, properties);
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            RequireValid(bindings.Length == 1, "Duplicate or missing original authored forward light-color binding");
            Require(Number(bindings[0], "m_Index") == 0, "Original authored forward light-color binding must remain cb0");
            var buffer = globals[0]; int bytes = checked((int)Number(buffer, "m_Size"));
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(Items(buffer, "m_StructParams").Count == 0 && matrices.Count <= 1, "Unqualified original forward light-color structures/matrices");
            RequireValid(vectors.Concat(matrices).Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == vectors.Count + matrices.Count,
                "Duplicate original forward light-color field");
            var color = vectors.Single(p => name(Number(p, "m_NameIndex")) == Semantic);
            ValidateNativeVector(color, Semantic, properties);
            int colorOffset = checked((int)Number(color, "m_Index"));
            int matrixOffset = matrices.Count == 0 ? -1 : checked((int)Number(matrices[0], "m_Index"));
            if (matrices.Count != 0)
                Require(name(Number(matrices[0], "m_NameIndex")) == "unity_WorldToLight" && Number(matrices[0], "m_Type") == 0
                    && Number(matrices[0], "m_ArraySize") == 0 && Number(matrices[0], "m_RowCount") == 4
                    && !properties.ContainsKey("unity_WorldToLight"), "Unqualified original forward light-color matrix ownership/layout");
            Require((matrixOffset != -1) == (additive && light != "DIRECTIONAL"), "Original forward light-color matrix/light selector mismatch");
            var texel = vectors.SingleOrDefault(p => name(Number(p, "m_NameIndex")) == "_ShadowMapTexture_TexelSize");
            int texelOffset = texel == null ? -1 : checked((int)Number(texel, "m_Index"));
            if (texel != null) ValidateNativeVector(texel, "_ShadowMapTexture_TexelSize", properties);
            Require((texel != null) == (keys.Contains("SHADOWS_DEPTH") && keys.Contains("SHADOWS_SOFT")),
                "Original forward light-color soft-spot packing mismatch");
            var material = vectors.Where(p => p != color && p != texel).OrderBy(p => Number(p, "m_Index")).ToArray();
            bool integerMaterial = version == "2019.3.15f1" && model == 17 && requirements == 4075;
            int integerOffset = integerMaterial ? 116 + Math.Max(matrixOffset, 0) : -1;
            if (integerMaterial)
                Require(material.Count(p => name(Number(p, "m_NameIndex")) == "postpr") == 1,
                    "Original authored integer material field is missing/duplicate");
            foreach (var parameter in material) ValidateMaterial(parameter, name, properties, integerOffset);
            var materialLayout = string.Join(";", material.Select(p => Number(p, "m_Index").ToString(CultureInfo.InvariantCulture)
                + ":" + Number(p, "m_Dim").ToString(CultureInfo.InvariantCulture)));
            var globalAuthored = globalKeys.Where(k => !ConventionalSelectors.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var localAuthored = localKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var packingKey = version + "/" + modes[0] + "/" + string.Join("/", new[] { model, requirements, bytes, colorOffset, matrixOffset, texelOffset }
                .Select(n => n.ToString(CultureInfo.InvariantCulture))) + "/" + materialLayout + "/";
            var key = packingKey + string.Join(";", globalAuthored) + "|" + string.Join(";", localAuthored);
            if (!Contracts.TryGetValue(key, out var rows))
            {
                var sourceGlobal = globalAuthored.Where(keyword => !LegacySourceToggleSelectors.IsDeclared(properties, keyword)).ToArray();
                var sourceLocal = localAuthored.Where(keyword => !LegacySourceToggleSelectors.IsDeclared(properties, keyword)).ToArray();
                Require(sourceGlobal.Length + sourceLocal.Length < globalAuthored.Length + localAuthored.Length
                    && Contracts.TryGetValue(packingKey + string.Join(";", sourceGlobal) + "|" + string.Join(";", sourceLocal), out rows),
                    "Unqualified original authored forward light-color complete packing/selectors/ownership");
            }
            Require(Field(pass, "m_HasInstancingVariant").AsBool == !additive,
                "Unqualified original authored forward light-color stored instancing capability");
            return new LegacyAuthoredForwardLightColorProfile(version, colorOffset, bytes, rows, integerOffset);
        }

        private static void ValidateNativeVector(AssetTypeValueField field, string semantic, Dictionary<string, AssetTypeValueField> properties)
            => Require(Number(field, "m_Type") == 0 && Number(field, "m_Dim") == 4 && Number(field, "m_ArraySize") == 0
                && !properties.ContainsKey(semantic), "Original forward light-color native field differs from its Float32 ownership/layout: " + semantic);

        private static void ValidateMaterial(AssetTypeValueField field, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, int integerOffset)
        {
            string semantic = name(Number(field, "m_NameIndex")); long width = Number(field, "m_Dim");
            if (integerOffset >= 0 && semantic == "postpr")
            {
                Require(Number(field, "m_Type") == 1 && width == 1 && Number(field, "m_ArraySize") == 0
                    && Number(field, "m_Index") == integerOffset && properties.TryGetValue(semantic, out var scalar)
                    && Number(scalar, "m_Type") == 2, "Original authored postpr requires its measured Int32 scalar/property/offset");
                return;
            }
            Require(Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0, "Unqualified original forward light-color material numeric layout");
            if (semantic.EndsWith("_ST", StringComparison.Ordinal) && !properties.ContainsKey(semantic))
                Require(width == 4 && properties.TryGetValue(semantic.Substring(0, semantic.Length - 3), out var texture)
                    && Number(texture, "m_Type") == 4, "Original forward light-color transform lacks its authored texture");
            else
                Require(properties.TryGetValue(semantic, out var property) && (width == 1 ? Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3
                    : width == 4 && Number(property, "m_Type") == 0 || width >= 2 && width <= 4 && Number(property, "m_Type") == 1),
                    "Original forward light-color field lacks its authored material ownership: " + semantic);
        }

        private static readonly string[] ConventionalSelectors = { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT",
            "LIGHTPROBE_SH", "SHADOWS_SCREEN", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT", "UNITY_SINGLE_PASS_STEREO" };

        private static string ValidateSelectors(string[] keys, bool stereo, bool additive, Dictionary<string, AssetTypeValueField> properties)
        {
            var lights = new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" };
            var authored = new[] { "_CUSTOMCOLORS_ON", "_DESATURATETYPE_LUMINANCE", "_DESATURATETYPE_NATURALCLASSIC",
                "_MATERIALTYPE_MATCAP", "_WORLDNORMAL_WORLDNORMAL" };
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length
                && keys.All(k => ConventionalSelectors.Contains(k) || authored.Contains(k) || LegacySourceToggleSelectors.IsDeclared(properties, k))
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original authored forward light-color selectors");
            var selected = keys.Where(lights.Contains).ToArray();
            Require(selected.Length == 1 && (additive || selected[0] == "DIRECTIONAL"), "Original authored forward light color requires one matching light selector");
            bool screen = keys.Contains("SHADOWS_SCREEN"), depth = keys.Contains("SHADOWS_DEPTH"), cube = keys.Contains("SHADOWS_CUBE"), soft = keys.Contains("SHADOWS_SOFT");
            Require((screen ? 1 : 0) + (depth ? 1 : 0) + (cube ? 1 : 0) <= 1
                && (!screen || selected[0] == "DIRECTIONAL" || selected[0] == "DIRECTIONAL_COOKIE")
                && (!depth || additive && selected[0] == "SPOT") && (!cube || additive && (selected[0] == "POINT" || selected[0] == "POINT_COOKIE"))
                && (!soft || depth || cube) && (!additive || !keys.Contains("LIGHTPROBE_SH")),
                "Unqualified original authored forward light-color shadow/probe selectors");
            return selected[0];
        }
    }
}
