using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Derives original array declarations and exact consumed lanes from typed metadata and unmodified checked DXBC.</summary>
    /// <remarks>Full stage conversion must independently prove every V+B reaching definition, stride, array address and stage link.
    /// This is an offline descriptor path; original producers, complete buffer bits, native capacity/draw bounds and runtime admission remain unfulfilled.</remarks>
    public static class D3D11OriginalInstanceMetadataContract
    {
        /// <summary>Builds an immutable indexed vertex/fragment plan with exact original array extents and observed member reads.</summary>
        /// <param name="program">Original DXBC with valid checksum, stage signatures and declarations; copied, never modified.</param>
        /// <param name="stage">Original vertex (1) or fragment (0).</param>
        /// <param name="mode">Original MONO or paired physical stereo mode.</param>
        /// <param name="baseRegister">Original singleton Int32 base buffer register. Its metadata and producer remain caller obligations.</param>
        /// <param name="arrays">Complete two-element Float32 array metadata, with distinct registers separate from the base.</param>
        /// <param name="textures">Original texture slots needed to determine coordinate read widths. Full conversion must prove their declaration/metadata agreement.</param>
        /// <returns>A metadata-derived plan. No array values are repacked, defaulted, copied or synthesized.</returns>
        /// <remarks>Conditional fragment returns outside loops require definite writes of every required signature output lane at each exit.
        /// Fragment loops remain opaque and cannot read the native base or instance arrays or establish exit outputs.
        /// Pixel SWITCH arms retain every syntactic read but establish no definite exit outputs; full source conversion separately proves native index facts.
        /// Structured CONTINUE targets remain inside their original loops; no loop-local fact is used by this descriptor.
        /// Observed member lanes include all syntactic reads; this descriptor does not prove their native index definitions or qualify loop execution.</remarks>
        /// <exception cref="ArgumentNullException">An input or collection is null.</exception>
        /// <exception cref="ArgumentException">The stage, carrier, metadata, declarations, operand form or member reads disagree.</exception>
        public static OriginalInstanceStagePlan Describe(byte[] program, int stage, OriginalObjectInstanceMode mode, int baseRegister,
            IEnumerable<OriginalInstanceArrayMetadata> arrays, IEnumerable<TextureSlot> textures)
            => DescribeCore(program, stage, mode, baseRegister, arrays, textures, false);

        internal static OriginalInstanceStagePlan DescribeMeshEyes(byte[] program, int stage, OriginalObjectInstanceMode mode, int baseRegister,
            IEnumerable<OriginalInstanceArrayMetadata> arrays, IEnumerable<TextureSlot> textures)
            => DescribeCore(program, stage, mode, baseRegister, arrays, textures, true);

        private static OriginalInstanceStagePlan DescribeCore(byte[] program, int stage, OriginalObjectInstanceMode mode, int baseRegister,
            IEnumerable<OriginalInstanceArrayMetadata> arrays, IEnumerable<TextureSlot> textures, bool allowIndependentLoops)
        {
            if (program == null || arrays == null || textures == null) throw new ArgumentNullException();
            try
            {
                Require(stage == 0 || stage == 1, "Metadata-derived instances require vertex/fragment ownership");
                var metadata = arrays.ToArray();
                Require(metadata.Length > 0 && metadata.Length <= 14 && metadata.All(array => array != null)
                    && metadata.Select(array => array.Register).Distinct().Count() == metadata.Length
                    && metadata.All(array => array.Register != baseRegister), "Invalid metadata-derived original instance array slots");
                var sections = ParseContainer((byte[])program.Clone()); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); DxbcProgramModel.RequireStage(shader.Version, stage);
                int returns = shader.Instructions.Count(instruction => instruction.Opcode == Ret);
                bool independentLoops = (stage == 0 || allowIndependentLoops) && shader.Instructions.Any(instruction => instruction.Opcode == 48)
                    && !shader.Instructions.Any(instruction => instruction.Opcode == Cut || instruction.Opcode == 19);
                bool pixelSwitch = stage == 0 && shader.Instructions.Any(instruction => instruction.Opcode == Switch);
                Require((returns == 1 || stage == 0 && returns > 1) && shader.Instructions.Last().Opcode == Ret
                    && (independentLoops || !shader.Instructions.Any(instruction => instruction.Opcode == Continue || instruction.Opcode == 48 || instruction.Opcode == 22))
                    && (independentLoops || pixelSwitch || !shader.Instructions.Any(instruction => DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode)
                        || instruction.Opcode == Break || instruction.Opcode == 3)),
                    "Metadata-derived instance arrays require bounded IF/ELSE flow and a terminal return");
                var flow = DxbcStructuredControlFlow.Create(shader);
                var inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
                var outputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data);
                if (stage == 0 && (returns > 1 || independentLoops || pixelSwitch))
                    DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(shader, outputs, flow);
                if (independentLoops)
                    for (int index = 0; index < shader.Instructions.Length; index++)
                        if (flow.EnclosingLoops[index] >= 0)
                            Require(!shader.Instructions[index].Operands.SelectMany(operand => operand.Walk()).Any(operand => operand.Kind == Cb
                                && (operand.Indices[0].Immediate == baseRegister || metadata.Any(array => array.Register == operand.Indices[0].Immediate))),
                                stage == 0 ? "Metadata-derived fragment loops cannot read the native base or instance arrays"
                                    : "Metadata-derived packed vertex loops cannot read the native base or instance arrays");
                if (stage == 1) DxbcInstanceStageProof.Carrier(inputs, true);
                bool transfer = (stage == 1 ? outputs : inputs).Any(input => input.SystemValue == InstanceId || input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
                    && !DxbcInstanceStageProof.IsSignatureOnlyCarrier(shader, stage == 1 ? outputs : inputs, stage == 1);
                Require(stage == 1 || transfer, "Metadata-derived fragment arrays require the original flat instance carrier");
                if (transfer) DxbcInstanceStageProof.Carrier(stage == 1 ? outputs : inputs, false);
                var textureSlots = textures.ToArray();
                Require(textureSlots.All(texture => texture != null && !texture.StereoArray)
                    && textureSlots.Select(texture => texture.Register).Distinct().Count() == textureSlots.Length,
                    "Metadata read widths require distinct original texture slots");
                foreach (var sample in shader.Instructions.Where(instruction => instruction.Opcode == 69 || instruction.Opcode == 71
                    || instruction.Opcode == 72 || instruction.Opcode == SampleD || instruction.Opcode == SampleB))
                    Require(textureSlots.Any(texture => texture.Register == sample.Operands[2].Indices[0].Immediate),
                        "Original texture metadata is missing from the instance read-width proof");
                var readPlan = new ProgramRetargetingPlan(stage, new ConstantBufferSlot[0], textureSlots, new int[0], new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false);
                var bindings = metadata.Select(array => DescribeArray(shader, array, readPlan, false)).ToArray();
                return allowIndependentLoops
                    ? OriginalInstanceStagePlan.PackedMesh(stage, mode, baseRegister, bindings, transfer, independentLoops)
                    : new OriginalInstanceStagePlan(stage, mode, baseRegister, bindings, transfer);
            }
            catch (UnsupportedProgramException error) when (!allowIndependentLoops)
            { throw new ArgumentException(error.Message, nameof(program), error); }
        }

        /// <summary>Describes unchanged typed fragment arrays accessed only through fixed source rows, without an instance-stage or base contract.</summary>
        /// <param name="program">Original fragment DXBC, copied before parsing and never changed or retained.</param>
        /// <param name="arrays">Complete original two-element Float32 array metadata. Each distinct slot must have an observed source read.</param>
        /// <param name="textures">Distinct original texture slots used to determine source read widths; full conversion must prove native declaration agreement.</param>
        /// <returns>Immutable bindings with exact static observed rows and full original metadata, never a producer, instance plan or runtime admission.</returns>
        /// <exception cref="ArgumentNullException">A program or collection is null.</exception>
        /// <exception cref="ArgumentException">Metadata, fixed declarations/reads, optional unused carrier, flow or output proof disagree.</exception>
        /// <remarks>IF/ELSE pixel flow and opaque loops are retained; only writes outside loops prove required outputs at each return.
        /// Every relative array address rejects. An optional flat instance carrier must have no consumed lane.
        /// All original fields and padding remain owned by their original producer. Calls are independent; keep inputs unchanged while they are copied.</remarks>
        public static IReadOnlyList<OriginalInstanceArrayBinding> DescribeStaticFragmentArrays(byte[] program,
            IEnumerable<OriginalInstanceArrayMetadata> arrays, IEnumerable<TextureSlot> textures)
        {
            if (program == null || arrays == null || textures == null) throw new ArgumentNullException();
            try
            {
                var metadata = arrays.ToArray();
                Require(metadata.Length > 0 && metadata.Length <= 14 && metadata.All(array => array != null)
                    && metadata.Select(array => array.Register).Distinct().Count() == metadata.Length,
                    "Invalid static original array metadata slots");
                var bytes = (byte[])program.Clone(); var sections = ParseContainer(bytes); ValidateChecksum(bytes);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); DxbcProgramModel.RequireStage(shader.Version, 0);
                Require(shader.Instructions.Last().Opcode == Ret && !shader.Instructions.Any(instruction => instruction.Opcode == Continue
                    || instruction.Opcode == Cut || instruction.Opcode == 19 || DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode)),
                    "Static original arrays require fragment IF/ELSE flow with opaque loops");
                var flow = DxbcStructuredControlFlow.Create(shader);
                var inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
                var outputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data);
                DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(shader, outputs, flow);
                Require(!outputs.Any(output => output.SystemValue == InstanceId || output.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)),
                    "Static original fragment arrays cannot produce an instance carrier");
                var carriers = inputs.Where(input => input.SystemValue == InstanceId || input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(carriers.Length <= 1, "Ambiguous static original fragment instance carrier");
                if (carriers.Length != 0)
                    Require(DxbcInstanceStageProof.Carrier(inputs, false).UsedMask == 0, "Static original array carrier must be unconsumed");
                var textureSlots = textures.ToArray();
                Require(textureSlots.All(texture => texture != null && !texture.StereoArray)
                    && textureSlots.Select(texture => texture.Register).Distinct().Count() == textureSlots.Length,
                    "Metadata read widths require distinct original texture slots");
                foreach (var sample in shader.Instructions.Where(instruction => instruction.Opcode == 69 || instruction.Opcode == 71
                    || instruction.Opcode == 72 || instruction.Opcode == SampleD || instruction.Opcode == SampleB))
                    Require(textureSlots.Any(texture => texture.Register == sample.Operands[2].Indices[0].Immediate),
                        "Original texture metadata is missing from the static array read-width proof");
                var readPlan = new ProgramRetargetingPlan(0, new ConstantBufferSlot[0], textureSlots, new int[0], new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false);
                foreach (var instruction in shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)))
                    for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < instruction.Operands.Length; position++)
                        foreach (var operand in instruction.Operands[position].Walk().Where(operand => operand.Kind == Input))
                            Require(carriers.All(carrier => operand.Indices.Last().Immediate != carrier.Register
                                || (D3D11ProgramRetargeter.ReadMask(instruction, position, readPlan) & carrier.Mask) == 0),
                                "Static original array carrier has an executable read");
                return Array.AsReadOnly(metadata.Select(array => DescribeArray(shader, array, readPlan, true)).ToArray());
            }
            catch (UnsupportedProgramException error) { throw new ArgumentException(error.Message, nameof(program), error); }
        }

        private static OriginalInstanceArrayBinding DescribeArray(Shader shader, OriginalInstanceArrayMetadata array, ProgramRetargetingPlan readPlan, bool staticIndices)
        {
            var declarations = shader.Instructions.Where(instruction => instruction.Opcode == DclCb
                && instruction.Operands[0].Indices[0].Immediate == array.Register).ToArray();
            Require(declarations.Length == 1 && declarations[0].Operands[0].Indices.All(index => index.Relative == null)
                && (declarations[0].Words[0] & 0x00fff800u) == (staticIndices ? 0u : 0x800u),
                staticIndices ? "Static original metadata array requires one original immediate declaration"
                    : "Original metadata array requires one original dynamic declaration");
            uint declaredRows = declarations[0].Operands[0].Indices[1].Immediate;
            Require(declaredRows > 0 && declaredRows <= array.ByteSize / 16, "Original metadata array declaration leaves its complete group");
            var observed = new int[array.ByteSize / 16];
            foreach (var instruction in shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)))
            for (int position = 0; position < instruction.Operands.Length; position++)
            {
                var operand = instruction.Operands[position];
                foreach (var read in operand.Walk().Where(read => read.Kind == Cb && read.Indices[0].Immediate == array.Register))
                {
                    Require(read == operand && position >= DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)
                        && read.Indices[0].Relative == null && (read.Indices[1].Relative == null) == staticIndices && read.Modifier <= 3,
                        "Metadata array requires an unchanged direct source member operand");
                    uint row = read.Indices[1].Immediate;
                    int mask = D3D11ProgramRetargeter.ReadMask(instruction, position, readPlan);
                    if (staticIndices)
                    {
                        Require(row < declaredRows && (mask & ~array.DeclaredMasks[(int)row]) == 0,
                            "Static original metadata array read crosses its declaration or reads padding");
                        observed[(int)row] |= mask;
                        continue;
                    }
                    Require(row < array.ElementStrideBytes / 16, "Original metadata array offset crosses an element");
                    for (int element = 0; element < 2; element++)
                    {
                        ulong address = row + (ulong)element * (uint)(array.ElementStrideBytes / 16);
                        Require(address < declaredRows && (mask & ~array.DeclaredMasks[(int)address]) == 0,
                            "Original metadata array read crosses its declaration or reads padding");
                        observed[(int)address] |= mask;
                    }
                }
            }
            Require(observed.Any(mask => mask != 0), "Metadata-derived array has no actual original read");
            return new OriginalInstanceArrayBinding(array, checked((int)declaredRows), observed, staticIndices);
        }
    }
}
