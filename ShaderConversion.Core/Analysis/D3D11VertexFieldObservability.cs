using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11ProgramRetargeter
    {
        /// <summary>Proves that an exact vertex constant-buffer byte range affects no rasterizer system output or consumed fragment semantic.</summary>
        /// <param name="vertexProgram">Complete original or generated vertex DXBC; copied during this call.</param>
        /// <param name="fragmentPrograms">One through 2048 relevant linked fragment DXBC occurrences, including exclusive selectors; each is copied and decoded in turn.</param>
        /// <param name="bufferRegister">The vertex constant-buffer register, from 0 through 14.</param>
        /// <param name="byteOffset">Nonnegative four-byte-aligned start of the field.</param>
        /// <param name="byteCount">Positive four-byte-aligned extent of the complete field, within its declared buffer and the 65536-byte limit.</param>
        /// <param name="fieldRead">True only on success when an executable vertex operand reads the range; false on failure or when it is unread.</param>
        /// <returns>Success for an unread or read-but-unobservable range. InvalidData denotes malformed DXBC or a bad range/stage;
        /// Unsupported denotes missing consumers, ambiguous candidate/index addressing, unsupported flow or an observable dependency; ResourceLimit preserves bounded-input failures.</returns>
        /// <remarks>Callers must independently prove typed field ownership and the complete relevant selector/link set. This supplies no value,
        /// provider, native ownership or runtime admission. Any consumed matching fragment semantic conservatively observes all producer lanes
        /// for that semantic, even when registers are packed differently. Candidate-buffer relative rows, dynamic buffer registers and indexable
        /// temporaries reject. Scalar index dependencies of other fixed buffers are tracked without granting their range or provider contract.
        /// Only closed linear vertex propagation is proved; no algebraic cancellation or conditional value is assumed. Use again on regenerated
        /// programs. DXBC validation is independent of caller metadata ownership. The occurrence-count limit precedes entry inspection.
        /// Do not mutate the program collection or input arrays during this call.</remarks>
        /// <exception cref="ArgumentNullException">A program or program collection is null.</exception>
        public static ProgramValidationResult ValidateUnobservableVertexField(byte[] vertexProgram,
            IReadOnlyList<byte[]> fragmentPrograms, int bufferRegister, int byteOffset, int byteCount, out bool fieldRead)
            => CheckVertexField(vertexProgram, fragmentPrograms, bufferRegister, byteOffset, byteCount, false, out fieldRead);

        // Use only after independent address and link validation. A whole-buffer dependency
        // includes every relative row regardless of its computed index.
        internal static ProgramValidationResult ValidateUnobservableVertexBuffer(byte[] vertexProgram,
            IReadOnlyList<byte[]> fragmentPrograms, int bufferRegister, out bool fieldRead)
            => CheckVertexField(vertexProgram, fragmentPrograms, bufferRegister, 0, sizeof(uint), true, out fieldRead);

        private static ProgramValidationResult CheckVertexField(byte[] vertexProgram,
            IReadOnlyList<byte[]> fragmentPrograms, int bufferRegister, int byteOffset, int byteCount, bool wholeBuffer, out bool fieldRead)
        {
            if (vertexProgram == null || fragmentPrograms == null) throw new ArgumentNullException();
            fieldRead = false;
            try
            {
                RequireValid(bufferRegister >= 0 && bufferRegister < 15 && byteOffset >= 0 && byteOffset % 4 == 0
                    && byteCount > 0 && byteCount % 4 == 0 && (long)byteOffset + byteCount <= 65536,
                    "Invalid vertex field register or byte range");
                RequireLimit(fragmentPrograms.Count <= 2048, "Field observability fragment count exceeds its bound");
                if (fragmentPrograms.Any(program => program == null)) throw new ArgumentNullException(nameof(fragmentPrograms));
                Require(fragmentPrograms.Count != 0, "A complete linked fragment set is required for field observability");
                var vertex = ReadFieldProgram(vertexProgram, 1, bufferRegister, wholeBuffer);
                var declaration = vertex.Shader.Instructions.SingleOrDefault(instruction => instruction.Opcode == DclCb
                    && instruction.Operands[0].Indices[0].Immediate == bufferRegister);
                RequireValid(declaration != null && (long)byteOffset + byteCount <= declaration.Operands[0].Indices[1].Immediate * 16L,
                    "Vertex field byte range leaves its declared constant buffer");
                var observable = new Dictionary<uint, int>();
                foreach (var output in vertex.Outputs)
                {
                    observable.TryGetValue(output.Register, out int previous);
                    observable[output.Register] = previous | (output.SystemValue != 0 ? output.Mask : 0);
                }
                foreach (var bytes in fragmentPrograms)
                {
                    var pixel = ReadFieldProgram(bytes, 0, bufferRegister, wholeBuffer);
                    var inputReads = FieldInputReadMasks(pixel);
                    foreach (var output in vertex.Outputs)
                    foreach (var input in pixel.Inputs.Where(input => input.Name.Equals(output.Name, StringComparison.OrdinalIgnoreCase)
                        && input.SemanticIndex == output.SemanticIndex))
                        if (inputReads.TryGetValue(input.Register, out int readMask) && (readMask & input.Mask) != 0)
                            observable[output.Register] |= output.Mask;
                }
                var tainted = new Dictionary<Tuple<int, uint>, int>(); bool read = false;
                foreach (var instruction in vertex.Shader.Instructions)
                {
                    if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                    bool lowProduct = wholeBuffer && instruction.Opcode == Imul && instruction.Operands[0].Kind == Null;
                    const int lessThan = 49, sinCos = 77, unsignedShiftRight = 85;
                    bool trigonometry = wholeBuffer && instruction.Opcode == sinCos;
                    Require(LinearFieldPropagation(instruction.Opcode) || lowProduct || trigonometry ||
                        wholeBuffer && (instruction.Opcode == lessThan || instruction.Opcode == unsignedShiftRight),
                        "Vertex field observability does not prove opcode "
                        + instruction.Opcode + " at word " + instruction.Offset);
                    var operands = instruction.Operands;
                    Require(operands.Length >= 2, "Vertex field observability requires one linear destination");
                    int sourceStart = lowProduct || trigonometry ? 2 : 1;
                    bool depends = false;
                    for (int index = sourceStart; index < operands.Length; index++)
                    {
                        foreach (var operand in operands[index].Walk())
                        {
                            if (operand.Kind == Cb && operand.Indices[0].Immediate == bufferRegister)
                            {
                                if (wholeBuffer) { depends = read = true; continue; }
                                long row = operand.Indices[1].Immediate; int mask = FieldOperandReadMask(instruction, index, operand, vertex.AnalysisPlan);
                                for (int lane = 0; lane < 4; lane++)
                                    if ((mask & 1 << lane) != 0 && row * 16 + lane * 4 >= byteOffset
                                        && row * 16 + lane * 4 < (long)byteOffset + byteCount) { depends = true; read = true; }
                            }
                            if (operand.Kind != Temp && operand.Kind != Output) continue;
                            Require(operand.Indices.Length == 1, "Vertex field observability does not prove this register index");
                            if (tainted.TryGetValue(Tuple.Create(operand.Kind, operand.Indices[0].Immediate), out int lanes))
                                depends |= (lanes & (trigonometry ? 15 : FieldOperandReadMask(instruction, index, operand, vertex.AnalysisPlan))) != 0;
                        }
                    }
                    for (int index = lowProduct ? 1 : 0; index < sourceStart; ++index)
                    {
                        var destination = operands[index];
                        if (trigonometry && destination.Kind == Null) continue;
                        Require((destination.Kind == Temp || destination.Kind == Output) && destination.Indices.Length == 1
                            && destination.Selection == 0, "Vertex field observability does not prove this destination");
                        uint register = destination.Indices[0].Immediate; int written = destination.Components;
                        var key = Tuple.Create(destination.Kind, register); tainted.TryGetValue(key, out int old);
                        tainted[key] = old & ~written | (depends ? written : 0);
                        Require(destination.Kind != Output || !depends || !observable.TryGetValue(register, out int used) || (used & written) == 0,
                            "Vertex field reaches an observable output at word " + instruction.Offset);
                    }
                }
                fieldRead = read;
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Proves that a fragment stage never reads a constant-buffer byte range, including through bounded relative rows.</summary>
        /// <param name="fragmentProgram">Complete fragment DXBC; copied and not retained.</param>
        /// <param name="bufferRegister">Exact fragment constant-buffer register in 0..14.</param>
        /// <param name="byteOffset">Four-byte-aligned nonnegative start of the candidate range.</param>
        /// <param name="byteCount">Positive four-byte-aligned size, with the range ending at or before byte65536.</param>
        /// <returns>Success only when every read excludes the range. Unsupported preserves unsupported resource declarations, unknown indexing or any overlapping read;
        /// InvalidData and ResourceLimit retain the program validator's failure categories.</returns>
        /// <remarks>The range may lie beyond this stage's shorter declaration. Relative reads must still prove their complete
        /// bounds within that declaration using the existing closed induction proof. No field values, metadata ownership,
        /// producer, selector completeness or native delivery are supplied. Do not mutate the program during its copy.</remarks>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        public static ProgramValidationResult ValidateUnreadFragmentField(byte[] fragmentProgram, int bufferRegister,
            int byteOffset, int byteCount)
        {
            if (fragmentProgram == null) throw new ArgumentNullException(nameof(fragmentProgram));
            try
            {
                RequireValid(bufferRegister >= 0 && bufferRegister < 15 && byteOffset >= 0 && byteOffset % 4 == 0
                    && byteCount > 0 && byteCount % 4 == 0 && (long)byteOffset + byteCount <= 65536,
                    "Invalid fragment field register or byte range");
                FieldProgram program;
                try { program = ReadFieldProgram(fragmentProgram, 0, bufferRegister); }
                catch (ArgumentOutOfRangeException)
                { return new ProgramValidationResult(ProgramRejectionKind.Unsupported,
                    new[] { "Fragment field observability does not prove this resource declaration shape" }); }
                var declaration = program.Shader.Instructions.SingleOrDefault(instruction => instruction.Opcode == DclCb
                    && instruction.Operands[0].Kind == Cb && instruction.Operands[0].Indices.Length == 2
                    && instruction.Operands[0].Indices.All(index => index.Relative == null)
                    && instruction.Operands[0].Indices[0].Immediate == bufferRegister);
                RequireValid(declaration != null, "Fragment field buffer has no declaration");
                uint rows = declaration.Operands[0].Indices[1].Immediate;
                var masks = Enumerable.Repeat(15, (int)rows).ToArray();
                for (int offset = byteOffset; offset < Math.Min((long)byteOffset + byteCount, rows * 16L); offset += 4)
                    masks[offset / 16] &= ~(1 << (offset % 16 / 4));
                DxbcStructuredControlFlow control = null;
                var ranges = new Dictionary<ulong, SignedScalarInputRange>();
                foreach (var instruction in program.Shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)))
                for (int index = 0; index < instruction.Operands.Length; index++)
                foreach (var operand in instruction.Operands[index].Walk().Where(operand => operand.Kind == Cb
                    && operand.Indices[0].Immediate == bufferRegister))
                {
                    int read = FieldOperandReadMask(instruction, index, operand, program.AnalysisPlan);
                    if (operand.Indices[1].Relative != null)
                    {
                        if (control == null) control = DxbcStructuredControlFlow.Create(program.Shader);
                        DxbcRelativeBufferProof.RequireReadable(program.Shader, control, instruction, operand, rows, masks, read, ranges);
                    }
                    else
                    {
                        uint row = operand.Indices[1].Immediate;
                        RequireValid(row < rows, "Fragment field read leaves its declared buffer");
                        Require((read & ~masks[(int)row]) == 0, "Fragment stage reads the candidate field at word " + instruction.Offset);
                    }
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private sealed class FieldProgram
        {
            internal Shader Shader;
            internal SignatureElement[] Inputs, Outputs;
            internal ProgramRetargetingPlan AnalysisPlan;
        }

        private static FieldProgram ReadFieldProgram(byte[] bytes, int stage, int fieldBuffer, bool wholeBuffer = false)
        {
            var snapshot = (byte[])bytes.Clone(); var validated = D3D11ProgramValidator.Validate(snapshot);
            if (!validated.Success) throw new UnsupportedProgramException(string.Join("; ", validated.Diagnostics), validated.RejectionKind);
            var sections = ParseContainer(snapshot);
            var shader = DecodeShader(sections.Single(section => section.Tag == "SHDR" || section.Tag == "SHEX").Data);
            RequireValid(shader.Version >> 16 == stage, "Field observability requires exact vertex/fragment stages");
            foreach (var operand in shader.Instructions.SelectMany(instruction => instruction.Operands).SelectMany(operand => operand.Walk()))
            {
                Require(operand.Kind != IndexableTemp, "Field observability does not prove indexable temporaries");
                if (operand.Kind == Cb)
                {
                    RequireValid(operand.Indices.Length == 2, "Invalid field-observability constant-buffer operand");
                    Require(operand.Indices[0].Relative == null && (stage != 1 || operand.Indices[0].Immediate != fieldBuffer
                        || wholeBuffer || operand.Indices[1].Relative == null), "Field observability does not prove dynamic candidate-buffer addressing");
                }
                // The validated PS constant table has no writable lanes. Walk() still
                // includes the exact input component used for the row selection.
                else if (!(wholeBuffer && stage == 0 && operand.Kind == ImmediateCb))
                    Require(!operand.Indices.Any(index => index.Relative != null), "Field observability does not prove dynamic register addressing");
                if (operand.Kind == Input || operand.Kind == Temp || operand.Kind == Output)
                    RequireValid(operand.Indices.Length == 1, "Invalid field-observability register operand");
            }
            // These declaration-only dimensions support ReadMask. This opaque analysis
            // plan grants no readable buffer, provider, conversion or native binding.
            var textures = shader.Instructions.Where(instruction => instruction.Opcode == 88)
                .Select(instruction => (instruction.Words[0] >> 11 & 31) == 8
                    ? TextureSlot.ForOriginalTexture2DArray((int)instruction.Operands[0].Indices[0].Immediate)
                    : new TextureSlot((int)instruction.Operands[0].Indices[0].Immediate,
                        (int)(instruction.Words[0] >> 11 & 31))).ToArray();
            var samplers = shader.Instructions.Where(instruction => instruction.Opcode == 90)
                .Select(instruction => (int)instruction.Operands[0].Indices[0].Immediate).ToArray();
            return new FieldProgram { Shader = shader,
                Inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data),
                Outputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data),
                AnalysisPlan = new ProgramRetargetingPlan(stage, new ConstantBufferSlot[0], textures, samplers,
                    new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false) };
        }

        private static Dictionary<uint, int> FieldInputReadMasks(FieldProgram program)
        {
            var masks = new Dictionary<uint, int>();
            foreach (var instruction in program.Shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)))
            for (int index = 0; index < instruction.Operands.Length; index++)
            foreach (var operand in instruction.Operands[index].Walk())
                if (operand.Kind == Input)
                {
                    uint register = operand.Indices[0].Immediate;
                    masks.TryGetValue(register, out int previous);
                    masks[register] = previous | FieldOperandReadMask(instruction, index, operand, program.AnalysisPlan);
                }
            return masks;
        }

        private static int FieldOperandReadMask(Instruction instruction, int index, Operand operand, ProgramRetargetingPlan plan)
        {
            if (ReferenceEquals(instruction.Operands[index], operand)) return ReadMask(instruction, index, plan);
            Require(operand.Selection == 2, "Field observability requires scalar address dependencies");
            return 1 << operand.Components;
        }

        private static bool LinearFieldPropagation(int opcode) => opcode == 0 || opcode == 1 || opcode == 14 || opcode == 15
            || opcode == 16 || opcode == 17 || opcode == 24 || opcode == 25 || opcode == 26 || opcode == 27 || opcode == 29 || opcode == 30
            || opcode == 32 || opcode == 34 || opcode == 39 || opcode == 41 || opcode == 42 || opcode == 43
            || opcode == 50 || opcode == 51 || opcode == 52 || opcode == 54 || opcode == 55 || opcode == 56 || opcode == 57
            || opcode == 59 || opcode == 64 || opcode == 65 || opcode == 66 || opcode == 67 || opcode == 68
            || opcode == 72 || opcode == 75 || opcode == 79 || opcode == 80 || opcode == 81 || opcode == 83 || opcode == 84
            || opcode == 86 || opcode == 87 || opcode == Bfi;
    }
}
