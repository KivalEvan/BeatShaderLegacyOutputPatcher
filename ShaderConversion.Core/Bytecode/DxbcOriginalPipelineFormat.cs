using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Bounded source parser for original graphics pipelines. It preserves input bytes
    // and admits only the signature and instruction forms decoded below.
    internal static class DxbcOriginalPipelineFormat
    {
        private const int GeometryStage = 2, HullStage = 3, DomainStage = 4;
        private const int DclStream = 143, EmitStream = 117, CutStream = 118, EmitThenCutStream = 119;
        private const int StreamOperand = 16;

        internal sealed class Decoded
        {
            internal readonly Section[] Sections;
            internal readonly Shader Shader;
            internal readonly SignatureElement[] Inputs, Outputs, Patch;
            internal readonly uint[] OutputStreams;
            internal readonly uint OutputStream;

            internal Decoded(Section[] sections, Shader shader, SignatureElement[] inputs,
                SignatureElement[] outputs, SignatureElement[] patch, uint[] outputStreams, uint outputStream)
            {
                Sections = sections; Shader = shader; Inputs = inputs; Outputs = outputs;
                Patch = patch; OutputStreams = outputStreams; OutputStream = outputStream;
            }
        }

        internal static Decoded Parse(byte[] bytes, int stage) => ParseCore(bytes, stage, false);

        // Use only for synchronous checks. The shader and its nested arrays may
        // alias the parsing scope and must never be mutated or returned to callers.
        internal static Decoded BorrowForValidation(byte[] bytes, int stage) => ParseCore(bytes, stage, true);

        private static Decoded ParseCore(byte[] bytes, int stage, bool borrowShader)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            RequireValid(stage >= 0 && stage <= DomainStage, "Unsupported graphics shader stage");

            var sections = ParseContainer(bytes);
            ValidateChecksum(bytes);
            var tags = new HashSet<string>(sections.Select(section => section.Tag), StringComparer.Ordinal);
            Require(tags.IsSubsetOf(new[] { "ISGN", "OSGN", "OSG5", "PCSG", "SHDR", "SHEX", "SFI0" }),
                "Unsupported DXBC chunks");
            RequireValid(tags.Contains("ISGN") && (tags.Contains("OSGN") ^ tags.Contains("OSG5")),
                "Original pipeline requires one input and one output signature");
            Require(!tags.Contains("PCSG") || stage == HullStage || stage == DomainStage,
                "Patch-constant signatures require a hull or domain stage");

            var codeSections = sections.Where(section => section.Tag == "SHDR" || section.Tag == "SHEX").ToArray();
            RequireValid(codeSections.Length == 1, "Exactly one shader code chunk is required");
            var code = codeSections[0];
            RequireValid(code.Data.Length >= 8, "Truncated shader code chunk");
            var version = ReadUInt32(code.Data, 0);
            ValidateVersion(version, stage);
            RequireValid(code.Tag == ((version & 0xffffu) == 0x50u ? "SHEX" : "SHDR"),
                "Shader model/code chunk mismatch");
            var featureFlags = sections.SingleOrDefault(section => section.Tag == "SFI0");
            RequireValid(featureFlags == null || featureFlags.Data.Length == 8, "Invalid shader feature flag length");

            var inputSignature = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
            var outputSection = sections.Single(section => section.Tag == "OSGN" || section.Tag == "OSG5");
            SignatureElement[] outputSignature;
            uint[] outputStreams;
            if (outputSection.Tag == "OSG5")
            {
                Require(stage == GeometryStage && (version & 0xffffu) == 0x50u,
                    "OSG5 is supported only for SM5 geometry shaders");
                var decodedOutput = DecodeStreamOutputSignature(outputSection.Data);
                outputSignature = decodedOutput.Item1;
                outputStreams = decodedOutput.Item2;
            }
            else
            {
                outputSignature = DecodeSignature(outputSection.Data);
                outputStreams = new uint[outputSignature.Length];
            }

            var patchSection = sections.SingleOrDefault(section => section.Tag == "PCSG");
            var patchSignature = patchSection == null ? new SignatureElement[0] : DecodeSignature(patchSection.Data);
            var shader = DecodeShader(code.Data, stage, borrowShader);
            return new Decoded(sections, shader, inputSignature, outputSignature, patchSignature,
                outputStreams, outputStreams.Length == 0 ? 0 : outputStreams[0]);
        }

        internal static bool IsDeclaration(int opcode)
        {
            return DxbcFormat.IsDeclaration(opcode) || DxbcTessellationFormat.IsDeclaration(opcode)
                || opcode == DclStream || opcode >= 113 && opcode <= 116
                || opcode >= 147 && opcode <= 154;
        }

        internal static Instruction DecodeInstruction(uint[] words, int stage, int offset = 0)
        {
            RequireValid(words != null && words.Length > 0, "Empty instruction");
            return DecodeInstruction(new WordView((uint[])words.Clone()), stage, offset);
        }

        private static Instruction DecodeInstruction(WordView words, int stage, int offset)
        {
            RequireValid(stage >= 0 && stage <= DomainStage, "Unsupported graphics shader stage");
            var opcode = (int)(words[0] & 0x7ff);
            if (opcode == DclStream || opcode == EmitStream || opcode == CutStream || opcode == EmitThenCutStream)
            {
                Require(stage == GeometryStage, "Geometry stream instructions require a geometry shader");
                return DecodeStreamInstruction(words, offset, opcode);
            }
            if (opcode == 63)
            {
                Require(stage == GeometryStage, "Conditional return requires the bounded original geometry proof");
                var decoded = DecodeGeometryConditionalReturn(words, offset);
                Require(decoded.Operands[0].Modifier == 0 && (decoded.Operands[0].Selection == 2
                    || decoded.Operands[0].Kind == Immediate32 && decoded.Operands[0].Literals.Length == 1),
                    "Original geometry RETC requires one unmodified scalar condition");
                return decoded;
            }
            if (opcode == Cut || opcode == 19)
                Require(stage == GeometryStage, "Geometry emit/cut instructions require a geometry shader");
            if (opcode >= 113 && opcode <= 116)
                Require(stage == HullStage, "Hull phase markers require a hull shader");

            return stage == HullStage || stage == DomainStage
                ? DxbcTessellationFormat.DecodeInstructionForOriginalPipeline(words, offset)
                : DxbcFormat.DecodeInstruction(words, offset);
        }

        private static void ValidateVersion(uint version, int stage)
        {
            var model = version & 0xffffu;
            RequireValid(version >> 16 == (uint)stage, "Metadata stage does not match the shader token stream");
            if (stage <= GeometryStage)
                Require(model == 0x40u || model == 0x50u,
                    "Only SM4.0/SM5.0 vertex, pixel, and geometry token streams are supported");
            else
                Require(model == 0x50u, "Only SM5.0 hull and domain token streams are supported");
        }

        private static Shader DecodeShader(byte[] data, int stage, bool borrowShader)
        {
            if (stage == HullStage || stage == DomainStage)
                return DxbcTessellationFormat.DecodeForOriginalPipeline(data);

            var words = ReadWords(data);
            var containsStreamInstruction = ContainsStreamInstruction(words);
            if (containsStreamInstruction)
            {
                Require(stage == GeometryStage, "Bounded geometry stream/conditional-return instructions require a geometry shader");
                return DecodeStreamShader(words);
            }

            var shader = borrowShader ? DxbcFormat.BorrowDecodedShader(data) : DxbcFormat.DecodeShader(data);
            foreach (var instruction in shader.Instructions)
                if (instruction.Opcode == Cut || instruction.Opcode == 19)
                    Require(stage == GeometryStage, "Geometry emit/cut instructions require a geometry shader");
            return shader;
        }

        private static uint[] ReadWords(byte[] data)
        {
            RequireValid(data.Length >= 8 && data.Length % 4 == 0, "Invalid shader token extent");
            var words = new uint[data.Length / 4];
            for (var i = 0; i < words.Length; i++) words[i] = ReadUInt32(data, i * 4);
            RequireValid(words[1] == words.Length, "Invalid shader token count");
            return words;
        }

        private static bool ContainsStreamInstruction(uint[] words)
        {
            for (var cursor = 2; cursor < words.Length;)
            {
                var opcode = (int)(words[cursor] & 0x7ff);
                var length = InstructionLength(words[cursor], words.Length - cursor > 1 ? words[cursor + 1] : 0,
                    words.Length - cursor);
                if (opcode == DclStream || opcode == EmitStream || opcode == CutStream || opcode == EmitThenCutStream || opcode == 63)
                    return true;
                cursor += length;
            }
            return false;
        }

        private static Shader DecodeStreamShader(uint[] words)
        {
            var instructions = new List<Instruction>();
            var stream = new WordView(words);
            var sawStreamDeclaration = false;
            var sawStreamEmit = false;
            var sawExecutable = false;
            for (var cursor = 2; cursor < words.Length;)
            {
                var opcode = (int)(words[cursor] & 0x7ff);
                var length = InstructionLength(words[cursor], words.Length - cursor > 1 ? words[cursor + 1] : 0,
                    words.Length - cursor);
                var instructionWords = stream.Slice(cursor, length);
                Instruction instruction;
                if (opcode == DclStream)
                {
                    Require((words[0] & 0xffffu) == 0x50u, "Geometry stream instructions require shader model 5.0");
                    Require(!sawStreamDeclaration && !sawExecutable, "Only one leading DCL_STREAM declaration is supported");
                    instruction = DecodeInstruction(instructionWords, GeometryStage, cursor);
                    sawStreamDeclaration = true;
                }
                else if (opcode == EmitStream || opcode == CutStream || opcode == EmitThenCutStream)
                {
                    Require(sawStreamDeclaration, "Geometry stream operations require a preceding DCL_STREAM declaration");
                    instruction = DecodeInstruction(instructionWords, GeometryStage, cursor);
                    sawStreamEmit |= opcode != CutStream;
                    sawExecutable = true;
                }
                else
                {
                    instruction = DecodeInstruction(instructionWords, GeometryStage, cursor);
                    if (!IsDeclaration(opcode)) sawExecutable = true;
                }
                DxbcSampleExtensions.RequireModel(words[0], instruction);
                DxbcStructuredParticleFormat.RequireModel(words[0], instruction);
                instructions.Add(instruction);
                cursor += length;
            }
            Require(!sawStreamEmit || sawStreamDeclaration, "EMIT_STREAM requires DCL_STREAM");
            ValidateResourceInfo(instructions);
            DxbcImmediateConstantBuffer.Validate(instructions);
            return new Shader { Version = words[0], Instructions = instructions.ToArray() };
        }

        internal static byte[] EncodeGeometry(uint version, IReadOnlyList<Instruction> instructions)
            => EncodeLinkedStage(version, instructions, GeometryStage);

        // Preserve original control-point indexing and stream declarations with the same
        // bounded decoder used to admit the linked source stage.
        internal static byte[] EncodeLinkedStage(uint version, IReadOnlyList<Instruction> instructions, int stage)
        {
            RequireValid(stage is GeometryStage or HullStage or DomainStage && version >> 16 == stage, "Linked program model mismatch");
            var words = new List<uint> { version, 0 };
            foreach (var instruction in instructions) instruction.Words.AppendTo(words);
            words[1] = checked((uint)words.Count);
            var data = new byte[checked(words.Count * 4)];
            for (int i = 0; i < words.Count; ++i) WriteUInt32(data, i * 4, words[i]);
            DecodeShader(data, stage, false);
            return data;
        }

        private static Instruction DecodeStreamInstruction(WordView words, int offset, int opcode)
        {
            RequireValid(words.Length == 3 && words[0] == (3u << 24 | (uint)opcode),
                "Unsupported geometry stream instruction controls or length");
            RequireValid(words[1] == 0x00110000u,
                "Unsupported geometry stream operand encoding");
            var stream = words[2];
            Require(stream == 0, "Only geometry output stream zero is supported");
            var operand = new Operand
            {
                Words = words.Slice(1, 2), Start = 1, End = 3, Kind = StreamOperand,
                Components = 0, Selection = 0,
                Indices = new[] { new OperandIndex { Immediate = stream, WordOffset = 2 } },
                Literals = default, Modifier = 0
            };
            return new Instruction { Words = words, Offset = offset, Opcode = opcode, Operands = new[] { operand }, Suffix = default };
        }

        private static Tuple<SignatureElement[], uint[]> DecodeStreamOutputSignature(byte[] data)
        {
            RequireValid(data.Length >= 8, "Truncated OSG5 signature");
            var count = ReadUInt32(data, 0);
            Require(ReadUInt32(data, 4) == 8, "Unsupported OSG5 signature table");
            RequireLimit(count <= 32, "Unsupported OSG5 signature table");
            var sourceTableEnd = 8 + (int)count * 28;
            RequireValid(sourceTableEnd <= data.Length, "Truncated OSG5 signature table");
            var streamIds = new uint[(int)count];
            var normalized = new byte[data.Length - (int)count * 4];
            Buffer.BlockCopy(data, 0, normalized, 0, 8);
            for (var i = 0; i < count; i++)
            {
                var source = 8 + i * 28;
                var target = 8 + i * 24;
                var stream = ReadUInt32(data, source);
                Require(stream == 0, "Only OSG5 stream zero is supported");
                streamIds[i] = stream;
                Buffer.BlockCopy(data, source + 4, normalized, target, 24);
                var nameOffset = ReadUInt32(normalized, target);
                RequireValid(nameOffset >= count * 4, "Invalid OSG5 semantic name offset");
                WriteUInt32(normalized, target, nameOffset - count * 4);
            }
            var normalizedTableEnd = 8 + (int)count * 24;
            Buffer.BlockCopy(data, sourceTableEnd, normalized, normalizedTableEnd, data.Length - sourceTableEnd);
            var elements = DecodeSignature(normalized);
            RequireValid(elements.Length == count, "Invalid OSG5 signature element count");
            return Tuple.Create(elements, streamIds);
        }
    }
}
