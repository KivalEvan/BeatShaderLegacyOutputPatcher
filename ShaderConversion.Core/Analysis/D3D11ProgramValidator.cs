using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Checks understood DXBC structures without requesting a conversion or runtime binding plan.</summary>
    public static class D3D11ProgramValidator
    {
        /// <summary>Checks the container, checksum, known signatures, supported token encodings and structured IF/LOOP/SWITCH flow.</summary>
        /// <param name="program">Complete DXBC bytes, copied immediately and not retained. Do not modify them while this method snapshots them.</param>
        /// <returns>Typed structural validation. Unsupported layouts are not certified as valid. No Unity or device validation is performed.</returns>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        public static ProgramValidationResult Validate(byte[] program)
        {
            ConversionMeasurements.Add("proof.program-structural-validation.attempts");

            if (program == null) throw new ArgumentNullException(nameof(program));
            var data = (byte[])program.Clone();
            var scope = DxbcParsingScope.Current;
            var key = scope == null ? default : new DxbcParsingScope.ByteKey(data);
            if (scope != null)
            {
                ConversionMeasurements.Add("dxbc.cache.structural-validation.requests");
                if (scope.Find(key)?.StructurallyValid == true)
                {
                    ConversionMeasurements.Add("dxbc.cache.structural-validation.hits");
                    return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
                }
            }
            try
            {
                var sections = ParseContainer(data);
                ValidateChecksum(data);
                UnsupportedProgramException unsupported = null;
                try { DxbcProgramModel.ShaderSection(sections); }
                catch (UnsupportedProgramException exception) when (exception.Kind == ProgramRejectionKind.Unsupported)
                { unsupported = exception; }
                foreach (var section in sections)
                {
                    try
                    {
                        if (section.Tag == "ISGN" || section.Tag == "OSGN" || section.Tag == "PCSG") DecodeSignature(section.Data);
                        else if (section.Tag == "SHDR" || section.Tag == "SHEX")
                            DxbcStructuredControlFlow.Create(ValidateTokenRanges(section.Data, sections));
                        else if (section.Tag == "SFI0") RequireValid(section.Data.Length == 8, "Invalid shader feature flag length");
                    }
                    catch (UnsupportedProgramException exception) when (exception.Kind == ProgramRejectionKind.Unsupported)
                    { if (unsupported == null) unsupported = exception; }
                }
                // Only complete structural success is reusable for these exact bytes.
                // Metadata, native origins and resource plans are proved by callers.
                if (unsupported == null && scope != null)
                {
                    var retained = scope.Admit(key, 0, "structural-validation");
                    if (retained != null) retained.StructurallyValid = true;
                }
                return unsupported == null ? new ProgramValidationResult(ProgramRejectionKind.None, new string[0])
                    : new ProgramValidationResult(unsupported.Kind, new[] { unsupported.Message });
            }
            catch (UnsupportedProgramException exception)
            { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }

        private static Shader ValidateTokenRanges(byte[] data, Section[] sections)
        {
            ConversionMeasurements.Add("dxbc.validator.instruction-scan.attempts");
            ConversionMeasurements.Add("dxbc.validator.instruction-scan.input-bytes", data?.LongLength ?? 0);
            RequireValid(data.Length >= 8 && data.Length % 4 == 0, "Token data is not DWORD-aligned");
            var count = data.Length / 4;
            RequireValid(ReadUInt32(data, 4) == count, "Invalid shader token count");
            uint version = ReadUInt32(data, 0);
            DxbcProgramModel.RequireSupported(version);
            var hasTemporaryDeclaration = false;
            uint temporaryCount = 0;
            var indexableTemps = new IndexableTemporaryLayout();
            var understood = new List<Instruction>();
            UnsupportedProgramException unsupported = null;
            for (var cursor = 2; cursor < count;)
            {
                var token = ReadUInt32(data, cursor * 4);
                int length = InstructionLength(token, count - cursor > 1 ? ReadUInt32(data, (cursor + 1) * 4) : 0, count - cursor);
                // Check this known declaration even when an unrelated opcode later
                // prevents full decoding. Feature rejection must not hide its budget.
                if ((token & 0x7ff) == DclTemps)
                {
                    RequireValid(length == 2, "Invalid temporary declaration length");
                    RequireValid(!hasTemporaryDeclaration, "Duplicate or invalid temporary declaration");
                    RequireLimit(ReadUInt32(data, (cursor + 1) * 4) <= 4096, "Temporary count exceeds the 4096-register budget");
                    temporaryCount = ReadUInt32(data, (cursor + 1) * 4);
                    hasTemporaryDeclaration = true;
                }
                else if ((token & 0x7ff) == DclIndexableTemp)
                {
                    RequireValid(length == 4, "Invalid indexable temporary declaration length");
                    indexableTemps.Declare(ReadUInt32(data, (cursor + 1) * 4), ReadUInt32(data, (cursor + 2) * 4), ReadUInt32(data, (cursor + 3) * 4));
                }
                indexableTemps.RequireBudget(temporaryCount);
                var words = new uint[length];
                for (var i = 0; i < length; i++) words[i] = ReadUInt32(data, (cursor + i) * 4);
                try { understood.Add(DecodeInstruction(words, cursor)); }
                catch (UnsupportedProgramException exception) when (exception.Kind == ProgramRejectionKind.Unsupported)
                { if (unsupported == null) unsupported = exception; }
                cursor += length;
            }
            ConversionMeasurements.Add("dxbc.validator.instruction-scan.reached-token-end");
            // Known contracts remain checked even if an unrelated instruction is unsupported.
            DxbcImmediateConstantBuffer.Validate(understood);
            var input = sections.SingleOrDefault(s => s.Tag == "ISGN");
            var output = sections.SingleOrDefault(s => s.Tag == "OSGN");
            var shader = new Shader { Version = version, Instructions = understood.ToArray() };
            DxbcDepthOutput.Validate(shader,
                input == null ? new SignatureElement[0] : DecodeSignature(input.Data),
                output == null ? new SignatureElement[0] : DecodeSignature(output.Data), unsupported == null);
            ValidateKnownBindings(understood, version, unsupported == null);
            if (unsupported != null) throw unsupported;
            ConversionMeasurements.Add("dxbc.validator.instruction-scan.known-bindings-accepted");
            foreach (var instruction in shader.Instructions) ValidateInstructionModel(version, instruction);
            return shader;
        }

        private static void ValidateKnownBindings(List<Instruction> instructions, uint version, bool complete)
        {
            if (version >> 16 != 2)
                foreach (var instruction in instructions)
                    RequireValid(instruction.Opcode != Cut, "CUT requires a geometry stage");

            var buffers = new Dictionary<uint, (uint Rows, bool Dynamic)>();
            foreach (var instruction in instructions)
            {
                if (instruction.Opcode != DclCb) continue;
                var operand = instruction.Operands[0];
                if (operand.Kind != Cb || operand.Modifier != 0 || operand.HasRelativeIndex) continue;
                var slot = operand.Indices[0].Immediate; var rows = operand.Indices[1].Immediate;
                RequireValid(slot < 15 && rows > 0 && !buffers.ContainsKey(slot), "Invalid or duplicate constant-buffer declaration");
                RequireLimit(rows <= 4096, "Constant-buffer declaration exceeds the 4096-row limit");
                buffers.Add(slot, (rows, (instruction.Words[0] & 0x800u) != 0));
            }
            // These are the same understood direct bounds as the retargeter's
            // access validator. No relative value or draw range is inferred here.
            foreach (var instruction in instructions)
            {
                if (IsDeclaration(instruction.Opcode)) continue;
                foreach (var operand in instruction.Operands) ValidateBufferOperand(operand, buffers);
            }

            ValidateResourceInfo(instructions);

            // SM4 has only the texture/sampler declarations understood below.
            // Unknown encodings or SM5 resource forms cannot establish their absence.
            if (!complete || (version & 0xffffu) != 0x40u) return;
            var resources = new HashSet<uint>(); var samplers = new HashSet<uint>();
            foreach (var instruction in instructions)
            {
                if (instruction.Opcode != 88 && instruction.Opcode != 90) continue;
                var operand = instruction.Operands[0]; bool resource = instruction.Opcode == 88;
                if (!IsRegister(operand, resource ? Resource : Sampler)) return;
                uint slot = operand.Indices[0].Immediate;
                RequireValid(slot < (resource ? 128u : 16u) && (resource ? resources : samplers).Add(slot), "Invalid or duplicate texture/sampler declaration");
            }
            foreach (var instruction in instructions)
            {
                if (IsDeclaration(instruction.Opcode)) continue;
                foreach (var operand in instruction.Operands) ValidateResourceOperand(operand, resources, samplers);
            }
        }

        private static void ValidateBufferOperand(Operand operand, Dictionary<uint, (uint Rows, bool Dynamic)> buffers)
        {
            if (operand.Kind == Cb)
                RequireValid(buffers.TryGetValue(operand.Indices[0].Immediate, out var buffer)
                    && operand.Indices[1].Immediate < buffer.Rows && (operand.Indices[1].Relative == null || buffer.Dynamic), "Undeclared buffer row or indexing mode");
            foreach (var index in operand.Indices)
                if (index.Relative != null) ValidateBufferOperand(index.Relative, buffers);
        }

        private static void ValidateResourceOperand(Operand operand, HashSet<uint> resources, HashSet<uint> samplers)
        {
            if (IsRegister(operand, Resource)) RequireValid(resources.Contains(operand.Indices[0].Immediate), "Undeclared texture resource");
            if (IsRegister(operand, Sampler)) RequireValid(samplers.Contains(operand.Indices[0].Immediate), "Undeclared sampler");
            foreach (var index in operand.Indices)
                if (index.Relative != null) ValidateResourceOperand(index.Relative, resources, samplers);
        }
    }

    /// <summary>Typed structural validation, without converted bytes or runtime evidence.</summary>
    public sealed class ProgramValidationResult
    {
        internal ProgramValidationResult(ProgramRejectionKind kind, string[] diagnostics)
        { RejectionKind = kind; Diagnostics = diagnostics; }
        /// <summary>True when all inspected known structures passed. This is not conversion or rendering success.</summary>
        public bool Success => RejectionKind == ProgramRejectionKind.None;
        /// <summary>Unsupported means the decoder could not establish validity of an unknown feature or layout.</summary>
        public ProgramRejectionKind RejectionKind { get; }
        /// <summary>First rejection text, or an empty caller-owned array on success.</summary>
        public IReadOnlyList<string> Diagnostics { get; }
    }
}
