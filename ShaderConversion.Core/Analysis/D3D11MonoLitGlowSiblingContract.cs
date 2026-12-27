using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Validates the closed original static Lit Glow sibling fragment and its genuine vertex producer.</summary>
    public static class D3D11MonoLitGlowSiblingContract
    {
        /// <summary>Proves original SM4 fragment arithmetic, static read closure and consumed vertex component writes.</summary>
        /// <param name="vertex">Original paired vertex DXBC, copied during validation.</param>
        /// <param name="fragment">Original fragment DXBC, copied during validation.</param>
        /// <param name="vertexPlan">Independently qualified original camera, object and VP metadata.</param>
        /// <param name="fragmentPlan">Exact original cb0 material/read and t0/s0 resource layout; must be MONO.</param>
        /// <param name="shadowColor">True only for the qualified original authored ShadowColor/112-byte material layout.</param>
        /// <returns>Typed rejection or complete source proof; no bytes are rewritten or native values supplied.</returns>
        /// <exception cref="ArgumentNullException">An input program or plan is null.</exception>
        /// <remarks>Source ownership, same-eye camera/VP delivery, layer selection and runtime admission remain unfulfilled.
        /// Calls share no mutable state; callers must not mutate input bytes while they are copied.</remarks>
        public static ProgramValidationResult Validate(byte[] vertex, byte[] fragment, MonoToSpiLitGlowVertexPlan vertexPlan,
            ProgramRetargetingPlan fragmentPlan, bool shadowColor)
        {
            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (vertexPlan == null) throw new ArgumentNullException(nameof(vertexPlan));
            if (fragmentPlan == null) throw new ArgumentNullException(nameof(fragmentPlan));
            try
            {
                int[] masks = shadowColor ? new[] { 0, 0, 15, 3, 7, 15, 15 } : new[] { 0, 0, 15, 3, 7, 15 };
                Require(fragmentPlan.Stage == 0 && !fragmentPlan.StereoInstancing && fragmentPlan.Buffers.Count == 1
                    && fragmentPlan.Buffers[0].Register == 0 && fragmentPlan.Buffers[0].Rows == masks.Length
                    && fragmentPlan.Buffers[0].ReadableMasks != null && fragmentPlan.Buffers[0].ReadableMasks.SequenceEqual(masks),
                    "Unqualified Lit Glow sibling original fragment read plan");
                var source = (byte[])fragment.Clone(); var sections = ParseContainer(source); ValidateChecksum(source);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                int[] opcodes = shadowColor
                    ? new[] { 89, 90, 88, 98, 98, 101, 104, 16, 68, 56, 16, 52, 0, 56, 50, 69, 56, 50, 52, 51, 56, 54, 56, 62 }
                    : new[] { 89, 90, 88, 98, 98, 101, 104, 16, 68, 56, 16, 52, 50, 69, 56, 50, 56, 54, 56, 62 };
                Require(shader.Version == 0x40 && shader.Instructions.Select(i => i.Opcode).SequenceEqual(opcodes),
                    "Unqualified Lit Glow sibling original fragment opcode/model cohort");
                var declaration = shader.Instructions[0]; var address = declaration.Operands[0];
                Require((declaration.Words[0] & 0x800) == 0 && address.Indices.Length == 2
                    && address.Indices[0].Immediate == 0 && address.Indices[1].Immediate == masks.Length,
                    "Unqualified Lit Glow sibling static fragment declaration");
                var reads = new int[masks.Length];
                foreach (var instruction in shader.Instructions)
                {
                    Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null)),
                        "Relative Lit Glow sibling source input is unsupported");
                    if (instruction.Opcode == DclCb) continue;
                    foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
                    {
                        RequireValid(operand.Indices.Length == 2 && operand.Indices[0].Immediate == 0
                            && operand.Indices[1].Immediate < reads.Length, "Lit Glow sibling read leaves its original material group");
                        int mask = 0;
                        if (operand.Selection == 2) mask = 1 << operand.Components;
                        else
                        {
                            Require(operand.Selection == 1, "Unsupported Lit Glow sibling component selection");
                            int active = instruction.Opcode == Dp3 ? 7 : instruction.Operands[0].Components;
                            for (int lane = 0; lane < 4; lane++)
                                if ((active & (1 << lane)) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3);
                        }
                        reads[operand.Indices[1].Immediate] |= mask;
                    }
                }
                Require(reads.SequenceEqual(masks), "Unqualified Lit Glow sibling exact material read closure");
                var vertexSource = new ProgramRetargetingPlan(1, vertexPlan.Buffers, new TextureSlot[0], new int[0],
                    new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
                return D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vertexSource, source, fragmentPlan);
            }
            catch (UnsupportedProgramException exception)
            { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }
    }
}
