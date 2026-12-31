using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Retained fragment light-coordinate arithmetic; the vertex contract stays independent.
    internal sealed class LegacyForwardAddPixelWorldToLightProfile
    {
        internal const string Semantic = "unity_WorldToLight";
        private readonly RuntimeNativeBufferMember member;
        private readonly int declarationRows;
        private bool programValidated;
        private int[] resultLanes;
        private LegacyAuthoredForwardLightColorProfile sourceColor;
        private static readonly HashSet<string> Declarations = new HashSet<string>(StringComparer.Ordinal)
        {
            "227/224/32/7", "227/176/64/8", "227/192/32/11", "227/192/64/8", "227/192/64/12",
            "227/128/64/8", "227/304/112/12", "227/256/144/13", "227/272/112/16",
            "227/272/144/13", "227/272/144/17", "227/208/144/13", "33/160/64/9"
        };

        private LegacyForwardAddPixelWorldToLightProfile(int bytes, int offset, int rows, int mask, string sourceVersion, bool sourceLayout)
        {
            GlobalsBytes = bytes; MatrixByteOffset = offset; declarationRows = rows; ReadableMatrixMask = mask; SourceLayout = sourceLayout;
            member = new RuntimeNativeBufferMember(new RuntimeBufferParameter(Semantic, offset, 4, matrixRows: 4), false,
                "UNFULFILLED exact original Unity " + sourceVersion + " ForwardAdd pixel-stage per-light/per-renderer/per-camera/per-draw Float32 unity_WorldToLight matrix at $Globals byte"
                + offset + " in the unchanged " + bytes + "-byte mixed native group. Preserve all16 original coefficients, stored column convention, original coordinate inputs/units, selected-light transform/projection/cookie/attenuation convention, native/material/renderer overrides and source-eye correspondence. Preserve the original four-column MUL/MAD/MAD/ADD arithmetic and the complete group's other fields, unread components and words. No host light reconstruction, transpose, normalization, default/identity matrix, replacement buffer, native producer or original draw scheduling is supplied or admitted.");
        }

        internal int GlobalsBytes { get; }
        internal int MatrixByteOffset { get; }
        internal int ReadableMatrixMask { get; }
        internal bool SourceLayout { get; }
        internal int ResultLane(int logicalComponent)
        {
            Require(programValidated && logicalComponent >= 0 && logicalComponent < 4 && resultLanes[logicalComponent] >= 0,
                "Original pixel matrix result component lacks its compiled source proof");
            return resultLanes[logicalComponent];
        }
        internal RuntimeNativeBufferMember Member
        {
            get { Require(programValidated, "Original pixel light matrix lacks its compiled source proof"); return member; }
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalForwardAddPixelWorldToLight", Semantic,
                Member.RequiredValue + " Keep every original program, selector, material, dependency, fallback, capability flag and additive blend/depth state. Preserve original light/pass/draw ordering, timing, renderer/camera association and state restoration. This qualification does not fulfill cookie/attenuation/shadow resources, original lighting delivery, object instancing, original-reference equivalence or runtime admission. Generic native-buffer admission does not satisfy these obligations.", subshader, pass);

        internal static LegacyForwardAddPixelWorldToLightProfile CreateIfPresent(AssetTypeValueField buffer,
            AssetTypeValueField record, int stage, bool stereo, bool cubemap, string version,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
            => CreateCore(buffer, record, stage, stereo, cubemap, version, pass, name, properties, null, 0);

        internal static LegacyForwardAddPixelWorldToLightProfile CreateWithSourceIfPresent(AssetTypeValueField buffer,
            AssetTypeValueField record, int stage, bool stereo, bool cubemap, string version,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(buffer, record, stage, stereo, cubemap, version, pass, name, properties, schema, envelopeVersion);

        internal static bool IsRetainedSource(ShaderSerializationSchema schema, int envelopeVersion, AssetTypeValueField record, int stage)
            => schema != null && !schema.IsPlayer && schema.SupportsEnvelope(envelopeVersion) && stage == 0
                && Number(record, "m_GpuProgramType") == 17 && Number(record, "m_ShaderHardwareTier") == 3
                && (schema.EntrySize == 12 && schema.HasLocalKeywordArrays && schema.HasProceduralFlag && envelopeVersion == 201806140
                    && Number(record, "m_ShaderRequirements") == 227
                    && record["m_KeywordIndices"].IsDummy && !record["m_GlobalKeywordIndices"].IsDummy && !record["m_LocalKeywordIndices"].IsDummy
                    || schema.EntrySize == 8 && !schema.HasLocalKeywordArrays && (envelopeVersion == 201708220 || envelopeVersion == 201802150)
                    && (Number(record, "m_ShaderRequirements") == 1 || Number(record, "m_ShaderRequirements") == 227)
                    && !record["m_KeywordIndices"].IsDummy && record["m_GlobalKeywordIndices"].IsDummy && record["m_LocalKeywordIndices"].IsDummy);

        internal static LegacyAuthoredForwardLightColorProfile RetainedAuthoredSource(ShaderSerializationSchema schema,
            int envelopeVersion, AssetTypeValueField record, int stage, bool stereo, bool cubemap, string version,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (schema == null || schema.IsPlayer || stage != 0 || schema.EntrySize != 12 || !schema.HasLocalKeywordArrays
                || !schema.HasProceduralFlag || envelopeVersion != 201806140 || !schema.SupportsEnvelope(envelopeVersion)
                || Number(record, "m_GpuProgramType") != 17 || Number(record, "m_ShaderHardwareTier") != 3
                || !record["m_KeywordIndices"].IsDummy || record["m_GlobalKeywordIndices"].IsDummy || record["m_LocalKeywordIndices"].IsDummy)
                return null;
            return LegacyAuthoredForwardLightColorProfile.CreateIfPresent(record, stage, stereo, cubemap, version, pass, name, properties);
        }

        private static LegacyForwardAddPixelWorldToLightProfile CreateCore(AssetTypeValueField buffer,
            AssetTypeValueField record, int stage, bool stereo, bool cubemap, string version,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
        {
            bool globalSourceShape = LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage);
            bool sourceCandidate = IsRetainedSource(schema, envelopeVersion, record, stage);
            if (stage != 0 || name(Number(buffer, "m_NameIndex")) != "$Globals") return null;
            var matrices = Items(buffer, "m_MatrixParams");
            if (!matrices.Any(m => name(Number(m, "m_NameIndex")) == Semantic)) return null;
            var authoredSource = sourceCandidate ? null
                : RetainedAuthoredSource(schema, envelopeVersion, record, stage, stereo, cubemap, version, pass, name, properties);
            sourceCandidate |= authoredSource != null;
            if (version != "2018.1.6f1" && !globalSourceShape && !sourceCandidate) return null;
            Require(!cubemap && Number(record, "m_GpuProgramType") == 17 && Number(record, "m_ShaderHardwareTier") == 3
                && (sourceCandidate || Number(record, "m_ShaderRequirements") == 227 || Number(record, "m_ShaderRequirements") == 33)
                && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasInstancingVariant").AsBool && !ShaderSerializationSchema.ProceduralInstancing(pass)
                && Items(record, "m_Samplers").Count == 0, "Unqualified original pixel light matrix stage/model/pass/capability");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            Require(modes.Length == 1 && modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase),
                "Original pixel light matrix requires its ForwardAdd pass");
            Require(matrices.Count == 1 && Items(buffer, "m_StructParams").Count == 0,
                "Unqualified original pixel light matrix fields");
            var groups = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            RequireValid(groups.Length == 1 && groups[0].WriteToByteArray().SequenceEqual(buffer.WriteToByteArray()),
                "Original pixel light matrix differs from its unique complete source group");
            var matrix = matrices[0]; int bytes = checked((int)Number(buffer, "m_Size")), offset = checked((int)Number(matrix, "m_Index"));
            Require(name(Number(matrix, "m_NameIndex")) == Semantic && Number(matrix, "m_Type") == 0
                && Number(matrix, "m_RowCount") == 4 && Number(matrix, "m_ArraySize") == 0 && !properties.ContainsKey(Semantic),
                "Unqualified original pixel light matrix ownership/type/layout");
            long end = (long)offset + 64;
            foreach (var vector in Items(buffer, "m_VectorParams")) end = Math.Max(end, Number(vector, "m_Index") + Number(vector, "m_Dim") * 4);
            RequireValid(offset >= 0 && offset % 16 == 0 && end <= bytes && bytes % 16 == 0,
                "Original pixel light matrix lies outside its complete group");
            int rows = checked((int)((end + 15) / 16));
            bool historicalDeclaration = Declarations.Contains(Number(record, "m_ShaderRequirements") + "/" + bytes + "/" + offset + "/" + rows);
            bool retainedSource = sourceCandidate && (schema.HasLocalKeywordArrays
                || !((version == "2018.1.6f1" || globalSourceShape) && historicalDeclaration));
            if (retainedSource)
            {
                Require(new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .All(key => ShaderSerializationSchema.IsProgramStageEmpty(pass, key)),
                    "Original pixel matrix requires a direct V/F source cohort");
                LegacyForwardAddWorldToLightProfile.ValidateSourceSelectors(record, stereo, name, properties, schema);
            }
            Require(retainedSource
                    ? OriginalForwardGlobalsProfile.CreateIfPresent(record, stage, stereo, cubemap, pass, name, properties) != null
                    : LegacyForwardLightColorProfile.CreateWithSourceIfPresent(record, stage, stereo, cubemap, version, pass, name, properties,
                        schema, envelopeVersion) != null,
                "Original pixel light matrix lacks its complete native/material packing contract");
            Require(retainedSource || historicalDeclaration,
                "Unqualified original pixel light matrix complete group/declaration tuple");
            var keys = Items(record, retainedSource && schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            string light = keys.Single(k => k == "POINT" || k == "SPOT" || k == "POINT_COOKIE" || k == "DIRECTIONAL_COOKIE");
            return new LegacyForwardAddPixelWorldToLightProfile(bytes, offset, rows,
                light == "SPOT" ? 15 : light == "DIRECTIONAL_COOKIE" ? 3 : 7, version, retainedSource) { sourceColor = authoredSource };
        }

        internal void ValidateProgram(byte[] originalDxbc, int globalsSlot)
        {
            programValidated = false;
            resultLanes = null;
            RequireValid(originalDxbc != null, "Missing original pixel light matrix program");
            sourceColor?.ValidateProgram(originalDxbc, globalsSlot);
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, string.Join("; ", validation.Diagnostics));
            byte[] code = null, input = null;
            for (int i = 0; i < Word(originalDxbc, 28); i++)
            {
                int offset = checked((int)Word(originalDxbc, 32 + i * 4)), length = checked((int)Word(originalDxbc, offset + 4));
                string tag = Encoding.ASCII.GetString(originalDxbc, offset, 4);
                if (tag != "SHDR" && tag != "SHEX" && tag != "ISGN") continue;
                var data = new byte[length]; System.Array.Copy(originalDxbc, offset + 8, data, 0, length);
                if (tag == "ISGN") { RequireValid(input == null, "Duplicate original pixel input signature"); input = data; }
                else { RequireValid(code == null, "Duplicate original pixel token stream"); code = data; }
            }
            Require(code != null && input != null && Word(code, 0) == 0x40u && globalsSlot >= 0 && globalsSlot < 15,
                "Original pixel light matrix requires its exact SM4 fragment and native slot");
            var instructions = Decode(code);
            var declarations = instructions.Where(i => i.Opcode == 89 && i.Arguments[0].Buffer == globalsSlot).ToArray();
            Require(declarations.Length == 1 && declarations[0].Words.SequenceEqual(new[] { 0x4000059u, 0x208e46u, (uint)globalsSlot, (uint)declarationRows }),
                "Original pixel light matrix requires its exact static trimmed group declaration");
            Require(instructions.Last().Words.SequenceEqual(new[] { 0x100003eu }) && instructions.Count(i => i.Opcode == 62) == 1
                && !instructions.Any(i => new[] { 2, 6, 10, 19, 23, 76 }.Contains(i.Opcode)),
                "Unqualified original pixel light matrix executable control flow");
            var reads = new List<Instruction>(); int firstRow = MatrixByteOffset / 16;
            foreach (var instruction in instructions.Where(i => i.Opcode < 88))
            {
                foreach (var operand in instruction.Arguments.Where(o => o.Kind == 8 && o.Buffer == globalsSlot))
                {
                    Require(operand.Static, "Original pixel mixed group cannot use relative native matrix indexing");
                    if (operand.Indices[1] >= firstRow && operand.Indices[1] < firstRow + 4) reads.Add(instruction);
                }
            }
            Require(reads.Count == 4 && reads.Select(i => i.Index).SequenceEqual(Enumerable.Range(reads[0].Index, 4))
                && reads.All(i => i.Depth == 0 && (i.Words[0] & 0x80fff800u) == 0)
                && reads.Select(i => i.Opcode).SequenceEqual(new[] { 56, 50, 50, 0 }),
                "Original pixel light matrix differs from its four-column MUL/MAD/MAD/ADD program");
            int destination = reads[0].Arguments[0].Register; int coordinate = reads[0].Arguments[1].Register;
            Require(destination >= 0 && coordinate >= 0, "Original pixel light matrix lacks static source/destination registers");
            var firstDestination = reads[0].Arguments[0]; var firstMatrix = reads[0].Arguments[2];
            Require(firstDestination.Kind == 0 && firstDestination.Selection == 0 && firstDestination.Modifier == 0
                && firstMatrix.Kind == 8 && firstMatrix.Static && firstMatrix.Selection == 1 && firstMatrix.Modifier == 0,
                "Original pixel matrix lacks its static destination/component-read mapping");
            int writeMask = firstDestination.Components;
            var lanes = new[] { -1, -1, -1, -1 };
            for (int physical = 0; physical < 4; physical++)
            {
                if ((writeMask & 1 << physical) == 0) continue;
                int logical = firstMatrix.Component(physical);
                Require((ReadableMatrixMask & 1 << logical) != 0 && lanes[logical] == -1,
                    "Original pixel matrix repeats or widens its logical component-read domain");
                lanes[logical] = physical;
            }
            Require(Enumerable.Range(0, 4).All(logical => (lanes[logical] >= 0) == ((ReadableMatrixMask & 1 << logical) != 0)),
                "Original pixel matrix omits a required logical result component");
            for (int column = 0; column < 4; column++)
            {
                var instruction = reads[column]; var args = instruction.Arguments;
                Require(args[0].Kind == 0 && args[0].Register == destination && args[0].Selection == 0
                    && args[0].Components == writeMask && args[0].Modifier == 0, "Original pixel light matrix destination domain differs");
                int matrixArgument = column == 0 || column == 3 ? 2 : 1;
                var matrix = args[matrixArgument]; int row = column == 0 ? 1 : column == 1 ? 0 : column;
                Require(matrix.Kind == 8 && matrix.Static && matrix.Indices.Length == 2 && matrix.Buffer == globalsSlot
                    && matrix.Indices[1] == firstRow + row && matrix.Selection == 1 && matrix.Modifier == 0
                    && Enumerable.Range(0, 4).Where(logical => lanes[logical] >= 0).All(logical => matrix.Component(lanes[logical]) == logical),
                    "Original pixel light matrix read row/component domain differs");
                if (column < 3)
                {
                    var coefficient = args[column == 0 ? 1 : 2]; int component = column == 0 ? 1 : column == 1 ? 0 : 2;
                    Require(coefficient.Kind == 1 && coefficient.Register == coordinate && coefficient.Selection == 1
                        && coefficient.Components == component * 0x55 && coefficient.Modifier == 0,
                        "Original pixel light matrix coordinate domain differs");
                }
                if (column > 0)
                {
                    var accumulator = args[column == 3 ? 1 : 3];
                    Require(accumulator.Kind == 0 && accumulator.Register == destination && accumulator.Selection == 1
                        && accumulator.Modifier == 0
                        && lanes.Where(physical => physical >= 0).All(physical => accumulator.Component(physical) == physical),
                        "Original pixel light matrix accumulator differs");
                }
            }
            RequireCoordinateSignature(input, coordinate);
            resultLanes = lanes;
            programValidated = true;
        }

        private static void RequireCoordinateSignature(byte[] input, int register)
        {
            int matched = 0;
            for (int i = 0; i < Word(input, 0); i++)
            {
                int record = 8 + i * 24;
                if (Word(input, record + 16) != register) continue;
                int start = checked((int)Word(input, record)), end = start;
                while (input[end] != 0) end++;
                uint index = Word(input, record + 4);
                Require(Encoding.ASCII.GetString(input, start, end - start) == "TEXCOORD" && index >= 1 && index <= 4
                    && register == index + 1 && Word(input, record + 8) == 0 && Word(input, record + 12) == 3 && input[record + 20] == 7,
                    "Original pixel light matrix requires its exact Float32 coordinate input");
                matched++;
            }
            Require(matched == 1, "Original pixel light matrix coordinate input is absent or ambiguous");
        }

        private sealed class Operand
        {
            internal int Kind, Selection, Components, Modifier;
            internal uint[] Indices;
            internal bool Static;
            internal int Register => Static && Indices.Length == 1 ? checked((int)Indices[0]) : -1;
            internal int Buffer => Kind == 8 && Indices.Length == 2 ? checked((int)Indices[0]) : -1;
            internal int Component(int lane) => Selection == 2 ? Components : Selection == 1 ? Components >> (lane * 2) & 3 : lane;
        }
        private sealed class Instruction
        {
            internal int Index, Opcode, Depth;
            internal DxbcFormat.WordView Words;
            internal Operand[] Arguments;
        }

        private static List<Instruction> Decode(byte[] code)
        {
            var result = new List<Instruction>(); int depth = 0;
            foreach (var source in LegacyForwardAddProofProgram.Decode(code).Instructions)
            {
                int opcode = source.Opcode;
                if (opcode == 21 || opcode == 22 || opcode == 23) depth--;
                result.Add(new Instruction { Index = result.Count, Opcode = opcode, Depth = depth,
                    Words = source.Words, Arguments = source.Operands.Select(OperandFrom).ToArray() });
                if (opcode == 31 || opcode == 48 || opcode == 76) depth++;
            }
            return result;
        }

        private static Operand OperandFrom(D.Operand source)
            => new Operand { Kind = source.Kind, Selection = source.Selection, Components = source.Components,
                Modifier = source.Modifier, Static = source.Indices.All(index => index.Relative == null),
                Indices = source.Indices.Select(index => index.Immediate).ToArray() };

        private static uint Word(byte[] bytes, int offset)
            => (uint)bytes[offset] | (uint)bytes[offset + 1] << 8 | (uint)bytes[offset + 2] << 16 | (uint)bytes[offset + 3] << 24;
    }
}
