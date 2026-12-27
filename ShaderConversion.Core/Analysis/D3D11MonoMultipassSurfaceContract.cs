using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Checks the exact original SM4 four-pass surface source without modifying its bytes or supplying native values.</summary>
    public static class D3D11MonoMultipassSurfaceContract
    {
        /// <summary>Proves the bounded original opcode sequence, static buffer prefixes and complete component-read domain.</summary>
        /// <param name="program">Complete original DXBC, copied before inspection and not retained.</param>
        /// <param name="sourcePlan">Independently qualified original metadata, resource and native binding layout; must be MONO.</param>
        /// <param name="pass">Original ordered pass: ForwardBase0, ForwardAdd1, Deferred2, ShadowCaster3.</param>
        /// <param name="cube">True only for the original SHADOWS_CUBE ShadowCaster selector.</param>
        /// <returns>Typed validation; no conversion or partial output.</returns>
        /// <exception cref="ArgumentNullException">Program or sourcePlan is null.</exception>
        /// <remarks>Call ValidateOriginalParticleLink for every original selector pair as well. The contract does not prove
        /// original draw producers, Deferred targets, shadow scheduling, paired-eye values or runtime admission.
        /// Concurrent calls are independent. The caller must not mutate input bytes during their copy.</remarks>
        public static ProgramValidationResult Validate(byte[] program, ProgramRetargetingPlan sourcePlan, int pass, bool cube)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (sourcePlan == null) throw new ArgumentNullException(nameof(sourcePlan));
            try
            {
                Require(pass >= 0 && pass <= 3 && (!cube || pass == 3) && !sourcePlan.StereoInstancing
                    && (sourcePlan.Stage == 0 || sourcePlan.Stage == 1), "Unqualified original multipass surface stage");
                var bytes = (byte[])program.Clone(); var sections = ParseContainer(bytes); ValidateChecksum(bytes);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(shader.Version == (sourcePlan.Stage == 1 ? 0x10040u : 0x40u)
                    && shader.Instructions.Select(i => i.Opcode).SequenceEqual(Opcodes(pass, sourcePlan.Stage, cube)),
                    "Unqualified original multipass surface opcode sequence/model");
                var declarations = sourcePlan.Stage == 1 ? pass == 3 ? new[] { 1, 6, 7, 21 } : pass == 2 ? new[] { 4, 21 } : new[] { 7, 21 }
                    : pass < 2 ? new[] { 6, 1 } : pass == 3 ? new[] { 6 } : new int[0];
                var declared = shader.Instructions.Where(i => i.Opcode == DclCb).ToArray();
                Require(sourcePlan.Buffers.Count == declarations.Length && declared.Length == declarations.Length,
                    "Unqualified multipass surface source buffer count");
                for (int i = 0; i < declared.Length; i++)
                {
                    var operand = declared[i].Operands[0];
                    Require((declared[i].Words[0] & 0x800) == 0 && operand.Indices.Length == 2
                        && operand.Indices[0].Immediate == i && operand.Indices[1].Immediate == declarations[i],
                        "Unqualified multipass surface static declaration prefix");
                }
                var reads = sourcePlan.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
                foreach (var instruction in shader.Instructions)
                {
                    Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null)), "Relative multipass surface source input is unsupported");
                    if (instruction.Opcode == DclCb) continue;
                    for (int index = 0; index < instruction.Operands.Length; index++)
                    {
                        var operand = instruction.Operands[index]; if (operand.Kind != Cb) continue;
                        RequireValid(operand.Indices.Length == 2 && reads.TryGetValue((int)operand.Indices[0].Immediate, out var masks)
                            && operand.Indices[1].Immediate < masks.Length, "Multipass surface read leaves original source buffer");
                        reads[(int)operand.Indices[0].Immediate][operand.Indices[1].Immediate] |= ReadMask(instruction, operand);
                    }
                    if (instruction.Opcode == 13) Require((instruction.Words[0] & (1u << 18)) != 0, "Multipass surface requires original discard NZ");
                }
                Require(sourcePlan.Buffers.All(b => b.ReadableMasks != null && reads[b.Register].SequenceEqual(b.ReadableMasks)),
                    "Unqualified multipass surface original component-read closure");
                if (pass == 2 && sourcePlan.Stage == 0)
                    Require(shader.Instructions.Where(i => i.Opcode == Mov).All(i => i.Operands[0].Kind == Output
                        && i.Operands[1].Kind == Immediate32 && i.Operands[1].Literals.Length == 4 && i.Operands[1].Literals.All(v => v == 0)),
                        "Deferred multipass surface must preserve four original zero MRT values");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException exception) { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }

        private static int ReadMask(Instruction instruction, Operand operand)
        {
            if (operand.Selection == 2) return 1 << operand.Components;
            Require(operand.Selection == 1, "Unsupported multipass surface component selection");
            int active = instruction.Opcode == 13 ? 1 : instruction.Opcode == Dp3 ? 7 : instruction.Operands[0].Components;
            int mask = 0;
            for (int lane = 0; lane < 4; lane++) if ((active & (1 << lane)) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3);
            return mask;
        }

        private static int[] Opcodes(int pass, int stage, bool cube)
        {
            if (pass < 2) return stage == 1
                ? new[] { 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 54, 54, 56, 50, 50, 0, 54, 16, 16, 16, 16, 68, 56, 54, 62 }
                : new[] { 89, 89, 90, 90, 88, 88, 98, 101, 104, 49, 13, 56, 57, 55, 50, 69, 57, 55, 56, 69, 56, 54, 62 };
            if (pass == 2) return stage == 1 ? new[] { 89, 89, 95, 103, 104, 56, 50, 50, 0, 56, 50, 50, 50, 62 }
                : new[] { 101, 101, 101, 101, 54, 54, 54, 54, 62 };
            if (stage == 0) return new[] { 89, 101, 104, 49, 13, 54, 62 };
            return cube
                ? new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 54, 56, 50, 50, 0, 54, 54, 62 }
                : new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 54, 56, 50, 50, 0, 54, 54, 62 };
        }
    }
}
