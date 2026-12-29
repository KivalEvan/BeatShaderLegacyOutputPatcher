using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Validates the resource ABI for an explicitly degraded ordinary Float32 texture input.</summary>
    public static class D3D11OptionalFloatTexture
    {
        private const uint AudioLinkWidth = 128;

        /// <summary>Requires a valid V/F program and one direct non-MS Texture2D Float32x4 resource declaration.</summary>
        /// <remarks>This proves resource/read type only, not neutral content, original appearance or native binding.</remarks>
        public static void RequireTexture2D(byte[] program, int stage, int register)
            => ReadShape(program, stage, register, false);

        // A 1x1 zero texture supplies silence to direct loads and leaves a proved
        // mip-zero AudioLink availability predicate false. Other uses need their
        // own fallback contract.
        internal static bool SupportsInactiveAudioLink(byte[] program, int stage, int register)
            => ReadShape(program, stage, register, true);

        private static bool ReadShape(byte[] program, int stage, int register, bool allowAvailability)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (stage != 0 && stage != 1 || register < 0 || register >= 128) throw new ArgumentOutOfRangeException();
            try { return RequireCore(program, stage, register, allowAvailability); }
            catch (UnsupportedProgramException failure) { throw new NotSupportedException(failure.Message, failure); }
        }

        private static bool RequireCore(byte[] program, int stage, int register, bool allowAvailability)
        {
            var validation = D3D11ProgramValidator.Validate(program);
            Require(validation.Success, "Optional Float32 resource program: " + string.Join("; ", validation.Diagnostics));
            var shader = DxbcOriginalPipelineFormat.Parse((byte[])program.Clone(), stage).Shader;
            return CheckReads(shader, register, allowAvailability);
        }

        // The geometry link proof has already checked the stream declarations,
        // OSG5 signature and executable. Only unsampled Float32 loads qualify.
        internal static void RequireLinkedGeometryLoads(byte[] program, int register)
        {
            var shader = DxbcOriginalPipelineFormat.BorrowForValidation(program, 2).Shader;
            Require(CheckReads(shader, register, false), "Geometry texture needs direct float loads");
        }

        private static bool CheckReads(Shader shader, int register, bool allowAvailability)
        {
            var code = shader.Instructions;
            var declarations = code.Where(value => value.Opcode == 88 && value.Operands.Length == 1
                && IsRegister(value.Operands[0], Resource, (uint)register)).ToArray();
            Require(declarations.Length == 1 && declarations[0].Operands[0].Modifier == 0
                && (declarations[0].Words[0] >> 11 & 31) == 3
                && declarations[0].Suffix.SequenceEqual(new uint[] { 0x5555 }),
                "Optional input requires one direct non-MS Float32x4 Texture2D declaration");
            bool used = false;
            bool supported = true;
            DxbcStructuredControlFlow flow = null;
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at];
                if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                foreach (var resource in instruction.Operands.SelectMany(value => value.Walk()).Where(value => value.Kind == Resource))
                {
                    Require(IsRegister(resource, Resource) && resource.Modifier == 0,
                        "Optional texture resource aliases must be direct and unmodified");
                    if (resource.Indices[0].Immediate != register) continue;
                    used = true;
                    if (instruction.Opcode == 45 && instruction.Operands.Length == 3
                        && ReferenceEquals(instruction.Operands[2], resource)) continue;
                    if (allowAvailability && instruction.Opcode == ResInfo && instruction.Operands.Length == 3
                        && ReferenceEquals(instruction.Operands[2], resource)
                        && IsAudioLinkAvailability(shader, at, resource, ref flow)) continue;
                    supported = false;
                }
            }
            Require(used, "Optional texture declaration has no executable resource consumer");
            return supported;
        }

        private static bool IsAudioLinkAvailability(Shader shader, int at, Operand resource, ref DxbcStructuredControlFlow flow)
        {
            var code = shader.Instructions;
            var query = code[at];
            var destination = query.Operands[0];
            if (at + 2 >= code.Length || !Plain(query)
                || !IsLiteral(query.Operands[1], 0) || resource.Selection != 1
                || !IsRegister(destination, Temp) || destination.Selection != 0 || destination.Modifier != 0)
                return false;

            var cast = code[at + 1];
            var compare = code[at + 2];
            if (cast.Opcode != Ftoi || cast.Operands.Length != 2 || !Plain(cast)
                || compare.Opcode != Ieq || compare.Operands.Length != 3 || !Plain(compare))
                return false;

            // The compiler may cast the width into another lane or temporary.
            // Prove which query lane was consumed and that the compare replaces
            // the entire cast result. Every surviving query lane must die unread.
            uint register = destination.Indices[0].Immediate;
            var source = cast.Operands[1];
            var castResult = cast.Operands[0];
            if (!IsRegister(source, Temp, register) || source.Modifier != 0
                || source.Selection != 1 && source.Selection != 2 || !IsRegister(castResult, Temp)) return false;
            uint temporary = castResult.Indices[0].Immediate;
            int mask = castResult.Components;
            if (mask == 0 || (mask & (mask - 1)) != 0
                || !WritesMask(castResult, temporary, mask) || !WritesMask(compare.Operands[0], temporary, mask))
                return false;

            int width = D3D11ProgramRetargeter.ReadMask(cast, 1, null);
            if (width == 0 || (width & (width - 1)) != 0 || (destination.Components & width) == 0) return false;
            int lane = width == 1 ? 0 : width == 2 ? 1 : width == 4 ? 2 : 3;
            if ((resource.Components >> (2 * lane) & 3) != 0) return false;
            var operands = compare.Operands;
            if (!(ReadsLane(compare, 1, temporary, mask) && IsLiteral(operands[2], AudioLinkWidth)
                || ReadsLane(compare, 2, temporary, mask) && IsLiteral(operands[1], AudioLinkWidth)))
                return false;

            int remaining = temporary == register ? destination.Components & ~mask : destination.Components;
            if (remaining == 0) return true;
            flow = flow ?? DxbcStructuredControlFlow.Create(shader);
            return UnobservedQueryLanes(code, flow, at + 3, register, remaining);
        }

        private static bool UnobservedQueryLanes(Instruction[] code, DxbcStructuredControlFlow flow, int first, uint register, int lanes)
        {
            var seen = new int[code.Length];
            var pending = new Queue<(int Index, int Lanes)>();
            pending.Enqueue((first, lanes));
            while (pending.Count != 0)
            {
                var state = pending.Dequeue();
                if (state.Index == code.Length) continue;
                int live = state.Lanes & ~seen[state.Index];
                if (live == 0) continue;
                seen[state.Index] |= live;
                var instruction = code[state.Index];
                if (!IsDeclaration(instruction.Opcode))
                {
                    int destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                    for (int index = 0; index < instruction.Operands.Length; index++)
                    {
                        var operand = instruction.Operands[index];
                        foreach (var part in operand.Walk())
                        {
                            if (part.Kind != Temp) continue;
                            if (!IsRegister(part, Temp)) return false;
                            if (part.Indices[0].Immediate != register) continue;
                            if (index < destinations && ReferenceEquals(part, operand)) continue;
                            if ((PossibleSourceLanes(part) & live) != 0) return false;
                        }
                    }
                    for (int index = 0; index < destinations; index++)
                    {
                        var operand = instruction.Operands[index];
                        if (IsRegister(operand, Temp, register) && operand.Selection == 0) live &= ~operand.Components;
                    }
                }
                if (live != 0)
                    foreach (int next in flow.Successors[state.Index]) pending.Enqueue((next, live));
            }
            return true;
        }

        private static bool Plain(Instruction value) => (value.Words[0] & 0x80fff800u) == 0;

        // Overestimate the read for arbitrary instructions, including texture
        // addresses and nested relative operands. No opcode-specific lane rule
        // can accidentally hide a query result from the proof.
        private static int PossibleSourceLanes(Operand operand)
        {
            if (operand.Selection == 2) return 1 << operand.Components;
            if (operand.Selection != 1) return 15;
            int lanes = 0;
            for (int lane = 0; lane < 4; lane++) lanes |= 1 << (operand.Components >> (lane * 2) & 3);
            return lanes;
        }

        private static bool WritesMask(Operand operand, uint register, int mask)
            => IsRegister(operand, Temp, register) && operand.Selection == 0 && operand.Modifier == 0 && operand.Components == mask;

        private static bool ReadsLane(Instruction instruction, int index, uint register, int mask)
            => IsRegister(instruction.Operands[index], Temp, register) && instruction.Operands[index].Modifier == 0
                && D3D11ProgramRetargeter.ReadMask(instruction, index, null) == mask;

        private static bool IsLiteral(Operand operand, uint value)
            => operand.Kind == Immediate32 && operand.Modifier == 0 && operand.Literals.Length == 1 && operand.Literals[0] == value;
    }
}
