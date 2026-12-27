using System;
using System.Collections.Generic;
using System.IO;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Optional evidence for a consumer-owned material. Never changes serialized values,
    // shader programs, or admission. Recognize a direct, unguarded normalize(v.xyz).
    internal static class NormalizedDirection
    {
        private const int If = 31, EndIf = 21, Loop = 48, EndLoop = 22, ReturnConditional = 63, Discard = 13;

        internal static string Find(AssetTypeValueField shader, List<byte[]> programs)
        {
            if (programs == null) return null;
            try
            {
                var parsed = Field(shader, "m_ParsedForm");
                var subs = Items(parsed, "m_SubShaders");
                if (subs.Count != 1) return null;
                AssetTypeValueField pass = null;
                foreach (var item in Items(subs[0], "m_Passes"))
                {
                    if (Number(item, "m_Type") == 2) continue; // GrabPass has no program.
                    if (pass != null || Number(item, "m_Type") != 0 || Number(item, "m_ProgramMask") != 6) return null;
                    pass = item;
                }
                if (pass == null) return null;
                string name = null;
                foreach (var property in Items(Field(parsed, "m_PropInfo"), "m_Props"))
                {
                    if (Number(property, "m_Type") != 1 || Number(property, "m_Flags") != 0
                        || Items(property, "m_Attributes").Count != 0) continue;
                    if (Field(property, "m_DefValue[0]").AsFloat == 0 && Field(property, "m_DefValue[1]").AsFloat == 0
                        && Field(property, "m_DefValue[2]").AsFloat == 0) continue;
                    if (name != null) return null;
                    name = Text(property, "m_Name");
                }
                if (string.IsNullOrEmpty(name)) return null;
                long key = -1;
                foreach (var pair in Items(pass, "m_NameIndices"))
                {
                    if (Text(pair, "first") != name) continue;
                    if (key >= 0) return null;
                    key = Number(pair, "second");
                }
                if (key < 0) return null;
                foreach (var vertex in Items(Field(pass, "progVertex"), "m_SubPrograms"))
                    if (Binding(vertex, key, out _, out _)) return null;
                var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms");
                if (pixels.Count == 0) return null;
                foreach (var pixel in pixels)
                {
                    if (!Binding(pixel, key, out var slot, out var row) || slot < 0) return null;
                    long index = Number(pixel, "m_BlobIndex");
                    if (index < 0 || index >= programs.Count) return null;
                    var program = UnityProgram.Parse(programs[(int)index]);
                    if (program.ProgramType != Number(pixel, "m_GpuProgramType")
                        || !OnlyNormalizes(program.Dxbc, slot, row)) return null;
                }
                return name;
            }
            catch (Exception e) when (e is UnsupportedProgramException || e is UnsupportedShaderException
                || e is ShaderValidationException || e is InvalidDataException || e is ArgumentException
                || e is NotSupportedException || e is OverflowException)
            { return null; }
        }

        private static bool Binding(AssetTypeValueField record, long key, out long slot, out long row)
        {
            var nested = record["m_Parameters"];
            var parameters = nested.IsDummy ? record : nested;
            slot = row = -1;
            foreach (var buffer in Items(parameters, "m_ConstantBuffers"))
            foreach (var vector in Items(buffer, "m_VectorParams"))
            {
                if (Number(vector, "m_NameIndex") != key) continue;
                long offset = Number(vector, "m_Index");
                if (row >= 0 || offset < 0 || offset % 16 != 0 || Number(vector, "m_ArraySize") != 0
                    || Number(vector, "m_Dim") < 3 || Number(vector, "m_Dim") > 4 || Number(vector, "m_Type") != 0)
                { slot = -1; return true; }
                row = offset / 16;
                foreach (var binding in Items(parameters, "m_ConstantBufferBindings"))
                {
                    if (Number(binding, "m_NameIndex") != Number(buffer, "m_NameIndex")) continue;
                    if (slot >= 0) { slot = -1; return true; }
                    slot = Number(binding, "m_Index");
                }
            }
            return row >= 0;
        }

        private static bool OnlyNormalizes(byte[] dxbc, long slot, long row)
        {
            var code = DxbcOriginalPipelineFormat.Parse(dxbc, 0).Shader.Instructions;
            bool found = false;
            int depth = 0;
            for (int i = 0; i < code.Length; i++)
            {
                var dot = code[i];
                if (DxbcOriginalPipelineFormat.IsDeclaration(dot.Opcode)) continue;
                // A completed lighting loop does not guard a later normalization.
                if (dot.Opcode == If || dot.Opcode == Switch || dot.Opcode == Loop) depth++;
                if (dot.Opcode == EndIf || dot.Opcode == EndSwitch || dot.Opcode == EndLoop) depth--;
                if (depth < 0 || dot.Opcode == ReturnConditional || dot.Opcode == Discard
                    || dot.Opcode == Ret && i != code.Length - 1) return false;
                foreach (var operand in dot.Operands)
                {
                    if (operand.Kind != Cb) continue;
                    if (operand.Indices.Length != 2 || operand.Indices[0].Relative != null) return false;
                    if (operand.Indices[0].Immediate != slot) continue;
                    if (operand.Indices[1].Relative != null) return false;
                    if (operand.Indices[1].Immediate != row) continue;
                    if (depth != 0 || dot.Opcode != Dp3 || i + 2 >= code.Length || !Direction(dot.Operands[1]) || !Direction(dot.Operands[2])) return false;
                    var rsq = code[i + 1];
                    var mul = code[i + 2];
                    if (rsq.Opcode != Rsq || mul.Opcode != Mul || !Feeds(dot.Operands[0], rsq.Operands[1])
                        || mul.Operands[0].Selection != 0 || mul.Operands[0].Components != 7
                        || !((Direction(mul.Operands[1]) && Feeds(rsq.Operands[0], mul.Operands[2]))
                        || (Direction(mul.Operands[2]) && Feeds(rsq.Operands[0], mul.Operands[1])))) return false;
                    found = true;
                    i += 2;
                    break;
                }
            }
            return found && depth == 0;

            bool Direction(Operand o) => o.Kind == Cb && o.Modifier == 0 && o.Selection == 1 && (o.Components & 63) == 0x24
                && o.Indices.Length == 2 && o.Indices[0].Relative == null && o.Indices[1].Relative == null
                && o.Indices[0].Immediate == slot && o.Indices[1].Immediate == row;
        }

        // A scalar may be encoded either as select-one or a broadcast swizzle (.xxxx/.wwww).
        private static bool Feeds(Operand write, Operand read)
        {
            if (!IsRegister(write, Temp) || !IsRegister(read, Temp, write.Indices[0].Immediate)
                || write.Selection != 0 || read.Modifier != 0) return false;
            int lane = read.Components & 3;
            return write.Components == 1 << lane && (read.Selection == 2
                || read.Selection == 1 && read.Components == lane * 0x55);
        }
    }
}
