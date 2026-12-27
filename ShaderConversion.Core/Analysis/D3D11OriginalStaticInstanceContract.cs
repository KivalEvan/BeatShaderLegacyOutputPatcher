using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Qualifies original typed vertex instance arrays read only through unchanged static source addresses.</summary>
    public static class D3D11OriginalStaticInstanceContract
    {
        /// <summary>Describes every static array read while retaining its complete original two-element metadata.</summary>
        /// <param name="program">Exact original vertex DXBC, never modified or retained.</param>
        /// <param name="mode">Original MONO or static stereo selector mode.</param>
        /// <param name="arrays">Complete typed original instance-array metadata; copied.</param>
        /// <param name="textures">Original texture dimensions required to prove source operand widths; copied.</param>
        /// <returns>A preservation-only static-array profile with no base buffer or flat instance transfer.</returns>
        /// <remarks>The caller must prove absent base metadata. An optional genuine input must be undeclared and unread.
        /// Every declared member, unread word and padding bit remains original. No dynamic index, instance count, producer,
        /// physical eye, derivative or native draw permission is inferred; complete original-source and stereo proofs remain required.</remarks>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentException">The metadata, identity signature, static address or member read is unsupported.</exception>
        public static OriginalInstanceStagePlan DescribeVertex(byte[] program, OriginalObjectInstanceMode mode,
            IEnumerable<OriginalInstanceArrayMetadata> arrays, IEnumerable<TextureSlot> textures)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (arrays == null) throw new ArgumentNullException(nameof(arrays));
            if (textures == null) throw new ArgumentNullException(nameof(textures));
            try
            {
                var metadata = arrays.ToArray();
                Require(metadata.Length > 0 && metadata.Length <= 14 && metadata.All(array => array != null)
                    && metadata.Select(array => array.Register).Distinct().Count() == metadata.Length, "Invalid static original vertex array slots");
                var sections = ParseContainer((byte[])program.Clone()); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); DxbcProgramModel.RequireStage(shader.Version, 1);
                Require(shader.Instructions.Count(instruction => instruction.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret
                    && !shader.Instructions.Any(instruction => instruction.Opcode == 48 || instruction.Opcode == 22 || instruction.Opcode == Continue
                        || instruction.Opcode == Break || instruction.Opcode == 3 || DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode)),
                    "Static original vertex arrays require acyclic IF/ELSE flow and one terminal return");
                DxbcStructuredControlFlow.Create(shader);
                var inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
                var outputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data);
                Require(!inputs.Any(element => element.SystemValue == InstanceId || element.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
                    || DxbcInstanceStageProof.IsSignatureOnlyCarrier(shader, inputs, false, true),
                    "Static original vertex arrays cannot consume or declare an instance input");
                Require(!outputs.Any(element => element.SystemValue == InstanceId || element.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)),
                    "Static original vertex arrays cannot transfer an instance carrier");
                var textureSlots = textures.ToArray();
                Require(textureSlots.All(texture => texture != null && !texture.StereoArray)
                    && textureSlots.Select(texture => texture.Register).Distinct().Count() == textureSlots.Length,
                    "Static original vertex arrays require distinct original texture slots");
                foreach (var sample in shader.Instructions.Where(instruction => instruction.Opcode == 69 || instruction.Opcode == 71
                    || instruction.Opcode == 72 || instruction.Opcode == SampleD || instruction.Opcode == SampleB))
                    Require(textureSlots.Any(texture => texture.Register == sample.Operands[2].Indices[0].Immediate),
                        "Original texture metadata is missing from the static array read-width proof");
                var readPlan = new ProgramRetargetingPlan(1, new ConstantBufferSlot[0], textureSlots, new int[0],
                    new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false);
                var bindings = metadata.Select(array => DescribeArray(shader, array, readPlan)).ToArray();
                return OriginalInstanceStagePlan.StaticVertexArrays(mode, bindings);
            }
            catch (UnsupportedProgramException error) { throw new ArgumentException(error.Message, nameof(program), error); }
        }

        private static OriginalInstanceArrayBinding DescribeArray(Shader shader, OriginalInstanceArrayMetadata array, ProgramRetargetingPlan readPlan)
        {
            var declarations = shader.Instructions.Where(instruction => instruction.Opcode == DclCb
                && instruction.Operands[0].Indices[0].Immediate == array.Register).ToArray();
            Require(declarations.Length == 1 && declarations[0].Operands[0].Indices.All(index => index.Relative == null)
                && (declarations[0].Words[0] & 0x00fff800u) == 0, "Static original vertex array requires one immediate declaration");
            uint rows = declarations[0].Operands[0].Indices[1].Immediate;
            Require(rows > 0 && rows <= array.ByteSize / 16, "Static original vertex array declaration leaves its complete group");
            var observed = new int[array.ByteSize / 16];
            foreach (var instruction in shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)))
            for (int position = 0; position < instruction.Operands.Length; position++)
            {
                var operand = instruction.Operands[position];
                foreach (var read in operand.Walk().Where(value => value.Kind == Cb && value.Indices[0].Immediate == array.Register))
                {
                    Require(read == operand && position >= DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)
                        && read.Indices.All(index => index.Relative == null) && read.Modifier <= 3,
                        "Static original vertex array requires unchanged direct member operands");
                    uint row = read.Indices[1].Immediate; int mask = D3D11ProgramRetargeter.ReadMask(instruction, position, readPlan);
                    Require(row < rows && (mask & ~array.DeclaredMasks[(int)row]) == 0,
                        "Static original vertex array read crosses its declaration or reads padding");
                    observed[(int)row] |= mask;
                }
            }
            Require(observed.Any(mask => mask != 0), "Static original vertex array has no compiled read");
            return new OriginalInstanceArrayBinding(array, checked((int)rows), observed, true);
        }
    }
}
