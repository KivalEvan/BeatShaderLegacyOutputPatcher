using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Qualifies the measured extended dither fragments and native shadow receiver reads without changing source words.</summary>
    public static class D3D11ExtendedShadowSourceContract
    {
        /// <summary>Checks the original SM4 dither fragment, exact component reads, interpolation and discard convention.</summary>
        /// <remarks>The caller separately proves the paired original vertex producer and all metadata/resource declarations.</remarks>
        /// <exception cref="ArgumentNullException">Program or plan is null.</exception>
        public static ProgramValidationResult ValidateFragment(byte[] program, ProgramRetargetingPlan plan, bool glow)
        {
            if (program == null || plan == null) throw new ArgumentNullException();
            try
            {
                var sections = ParseContainer(program); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                var opcodes = glow
                    ? new[] { 89,89,90,90,90,90,88,88,88,88,100,98,101,104,57,55,56,50,50,69,56,57,55,50,69,54,54,54,56,50,0,69,50,69,56,50,56,50,0,50,49,15,55,56,56,69,0,49,13,54,62 }
                    : new[] { 89,89,90,90,90,90,88,88,88,88,100,98,101,104,56,57,54,1,55,0,50,69,0,0,56,57,1,55,50,69,0,0,56,56,50,0,69,0,0,56,56,50,69,0,0,56,56,56,69,0,49,13,54,62 };
                Require(plan.Stage == 0 && shader.Version == 0x40u && shader.Instructions.Select(i => i.Opcode).SequenceEqual(opcodes),
                    "Unqualified extended shadow original fragment instructions");
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb).ToArray();
                Require(declarations.Length == 2 && plan.Buffers.Count == 2, "Extended shadow fragment requires two original buffers");
                for (int i = 0; i < 2; i++)
                {
                    var d = declarations[i]; var a = d.Operands[0];
                    Require((d.Words[0] & 0x800u) == 0 && a.Indices.Length == 2 && a.Indices.All(x => x.Relative == null)
                        && a.Indices[0].Immediate == i && a.Indices[1].Immediate == (i == 0 ? glow ? 13 : 10 : 1),
                        "Unqualified extended shadow fragment static buffer declaration");
                }
                var reads = plan.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
                foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                for (int j = 0; j < instruction.Operands.Length; j++)
                {
                    var a = instruction.Operands[j];
                    Require(a.Indices.All(x => x.Relative == null), "Extended shadow fragment has an unqualified relative input");
                    if (a.Kind != Cb) continue;
                    int slot = checked((int)a.Indices[0].Immediate), row = checked((int)a.Indices[1].Immediate);
                    Require(a.Indices.Length == 2 && reads.TryGetValue(slot, out var masks) && row >= 0 && row < masks.Length,
                        "Extended shadow fragment leaves original buffer metadata");
                    reads[slot][row] |= ReadMask(instruction, j, plan);
                }
                Require(plan.Buffers.All(b => b.ReadableMasks != null && reads[b.Register].SequenceEqual(b.ReadableMasks)),
                    "Unqualified extended shadow fragment component-read closure");
                var input = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
                Require(input.Length == 4 && Signature(input[0], "SV_POSITION", 0, 1, 0, 15, 3)
                    && Signature(input[1], "TEXCOORD", 1, 0, 1, 3, 3) && Signature(input[2], "TEXCOORD", 2, 0, 2, 7, 0)
                    && Signature(input[3], "COLOR", 0, 0, 3, 15, 0), "Unqualified extended shadow fragment interpolation");
                var output = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
                Require(output.Length == 1 && Signature(output[0], "SV_Target", 0, 0, 0, 15, 0),
                    "Extended shadow fragment requires its original color-only output");
                var writes = shader.Instructions.Where(i => i.Opcode == Mov && i.Operands[0].Kind == Output).ToArray();
                Require(writes.Length == 1 && writes[0].Operands[1].Kind == Immediate32
                    && writes[0].Operands[1].Literals.Length == 4 && writes[0].Operands[1].Literals.All(v => v == 0)
                    && shader.Instructions.Where(i => i.Opcode == 13).All(i => (i.Words[0] & (1u << 18)) != 0),
                    "Extended shadow fragment must retain original zero color and discard NZ");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException e) { return new ProgramValidationResult(e.Kind, new[] { e.Message }); }
        }

        /// <summary>Checks the original receiver's static cb3 declaration and exact native fade/first-matrix read domain.</summary>
        /// <remarks>Other groups, resources and instructions remain subject to the unchanged conversion coordinator.</remarks>
        /// <exception cref="ArgumentNullException">Program or masks is null.</exception>
        public static ProgramValidationResult ValidateReceiver(byte[] program, int[] masks)
            => ValidateReceiver(program, 3, masks);

        internal static ProgramValidationResult ValidateReceiver(byte[] program, int register, int[] masks)
        {
            if (program == null || masks == null) throw new ArgumentNullException();
            try
            {
                var sections = ParseContainer(program); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(shader.Version == 0x40u && register >= 0 && register < 15 && masks.Length == 26, "Unqualified native shadow receiver stage/size");
                var declared = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == register).ToArray();
                Require(declared.Length == 1 && (declared[0].Words[0] & 0x800u) == 0
                    && declared[0].Operands[0].Indices.All(x => x.Relative == null) && declared[0].Operands[0].Indices[1].Immediate == 26,
                    "Unqualified native shadow receiver cb" + register + " static declaration");
                var actual = new int[26];
                foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                for (int j = 0; j < instruction.Operands.Length; j++)
                {
                    var a = instruction.Operands[j];
                    if (a.Kind != Cb || a.Indices[0].Immediate != register) continue;
                    Require(a.Indices.Length == 2 && a.Indices.All(x => x.Relative == null) && a.Indices[1].Immediate < 26,
                        "Unqualified native shadow receiver cb" + register + " addressing");
                    actual[(int)a.Indices[1].Immediate] |= ReadMask(instruction, j, null);
                }
                Require(actual.SequenceEqual(masks), "Unqualified native shadow receiver exact component-read closure");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException e) { return new ProgramValidationResult(e.Kind, new[] { e.Message }); }
        }

        private static bool Signature(SignatureElement e, string name, uint semantic, uint system, uint register, byte mask, byte used)
            => e.Name == name && e.SemanticIndex == semantic && e.SystemValue == system && e.ComponentType == 3
                && e.Register == register && e.Mask == mask && e.UsedMask == used;

        private static int ReadMask(Instruction instruction, int index, ProgramRetargetingPlan plan)
        {
            var a = instruction.Operands[index];
            if (a.Selection == 2) return 1 << a.Components;
            Require(a.Selection == 1, "Extended shadow native input requires declared source lanes");
            int op = instruction.Opcode;
            int active = op == 13 ? 1 : op == 15 ? 3 : op == Dp3 ? 7 : op == 17 ? 15
                : instruction.Operands[0].Kind == Null ? 0 : instruction.Operands[0].Components;
            if (op == 77 || op == Imul || op == Udiv) active |= instruction.Operands[1].Kind == Null ? 0 : instruction.Operands[1].Components;
            if (op == 69 || op == 70 || op == 71 || op == 72 || op == 73 || op == 74)
            {
                Require(plan != null, "Unqualified direct receiver native sample operand");
                var texture = plan.Textures.Single(t => t.Register == instruction.Operands[2].Indices[0].Immediate);
                active = index == 1 ? texture.Dimension == 3 ? 3 : 7 : 1;
            }
            int mask = 0;
            for (int lane = 0; lane < 4; lane++) if ((active & (1 << lane)) != 0) mask |= 1 << (a.Components >> (2 * lane) & 3);
            return mask;
        }
    }
}
