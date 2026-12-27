using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;
namespace ShaderConversion.Core
{
    /// <summary>Explicit original-source viewport routing for an already-qualified SPI vertex stage; never a native viewport provider.</summary>
    public static class D3D11OriginalSourceViewport
    {
        /// <summary>Appends a fresh UInt32 SV_ViewportArrayIndex=E to a previously validated SPI vertex stage.</summary>
        /// <param name="result">Successful SPI VS conversion with an OPTIONS3-dependent layer output. Its original buffers, input and eye proof must remain valid.</param>
        /// <returns>Copied bytes/report with one additional declaration and write, or a typed rejection. The input result is unchanged.</returns>
        /// <remarks>Only one final RET and structured paths are qualified; loop-body writes never establish a required output. The sole layer source must be the fresh scalar eye temporary defined by unmodified genuine UInt32 SV_InstanceID AND1, with no later eye writes. Existing viewport semantics, conflicts and exhausted outputs reject. Native viewport[E] must equal the exact corresponding original source origin, extent, depth and scissor mapping. This function supplies no viewport values or runtime admission.</remarks>
        public static StageConversionResult Convert(StageConversionResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            try { return Route(result); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        // Source-control pipeline composition uses this separate route. Its Core-issued proof
        // authenticates the original full VS/PS link, the pixel coordinate read and source eye layer.
        internal static StageConversionResult RouteOriginalPipelineSource(byte[] vertexProgram,
            StageConversionReport originalReport, DxbcOriginalPipelineViewportProof proof)
        {
            if (vertexProgram == null) throw new ArgumentNullException(nameof(vertexProgram));
            if (originalReport == null) throw new ArgumentNullException(nameof(originalReport));
            if (proof == null) throw new ArgumentNullException(nameof(proof));
            try { return RouteOriginalPipelineSourceCore(vertexProgram, originalReport, proof); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        // Rebuild the exact authorized two-instruction route before a generated pipeline proof may
        // reuse an original guarded-exit witness. This authenticates both the new prologue and the
        // unchanged original instruction stream, rather than treating a matching IF as sufficient.
        internal static int RequireExactOriginalPipelineSourceRoute(byte[] originalVertexProgram,
            byte[] generatedVertexProgram, StageConversionReport originalReport, DxbcOriginalPipelineViewportProof proof)
        {
            Require(originalVertexProgram != null && generatedVertexProgram != null && originalReport != null && proof != null,
                "Original source viewport replay requires complete source and generated evidence");
            var expected = RouteOriginalPipelineSource(originalVertexProgram, originalReport, proof);
            Require(expected.Success && expected.Program.SequenceEqual(generatedVertexProgram),
                "Generated original source viewport program differs from its exact source-qualified route");
            var original = DxbcOriginalPipelineFormat.Parse(originalVertexProgram, 1).Shader.Instructions;
            var generated = DxbcOriginalPipelineFormat.Parse(generatedVertexProgram, 1).Shader.Instructions;
            Require(generated.Length == original.Length + 2, "Generated original source viewport prologue has an unexpected instruction count");
            // DxbcFormat instruction offsets are DWORD indices, so keep this token-unit delta.
            return checked(generated.Sum(instruction => instruction.Words.Length)
                - original.Sum(instruction => instruction.Words.Length));
        }

        private static StageConversionResult RouteOriginalPipelineSourceCore(byte[] vertexProgram,
            StageConversionReport originalReport, DxbcOriginalPipelineViewportProof proof)
        {
            Require(proof.StereoInstancing && originalReport.Stage == "Vertex" && originalReport.StereoInstancing,
                "Original pipeline viewport output requires the qualified SPI vertex source");
            Require(Hash(vertexProgram) == proof.VertexSha256 && proof.InstanceInputRegister >= 0
                && proof.LayerOutputRegister >= 0 && (proof.LayerOutputMask == 1 || proof.LayerOutputMask == 2
                    || proof.LayerOutputMask == 4 || proof.LayerOutputMask == 8)
                && proof.PositionInputRegister >= 0 && (proof.PositionConsumedMask & 3) != 0,
                "Original pipeline viewport proof does not match its exact source tuple");
            var sections = ParseContainer(vertexProgram); ValidateChecksum(vertexProgram);
            var code = DxbcProgramModel.ShaderSection(sections); var shader = DecodeShader(code.Data);
            var inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
            var outputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data);
            const uint viewportSystemValue = 5;
            Require(!outputs.Any(output => output.SystemValue == viewportSystemValue
                || output.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)),
                "Original pipeline source already declares viewport-array routing");
            var layer = outputs.SingleOrDefault(output => output.SystemValue == RenderTargetArrayIndex
                && output.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase));
            Require(layer != null && layer.Register == proof.LayerOutputRegister && layer.Mask == proof.LayerOutputMask
                && layer.ComponentType == 1 && layer.SemanticIndex == 0,
                "Original pipeline source layer output differs from its complete-link proof");
            var instance = inputs.SingleOrDefault(input => input.SystemValue == InstanceId
                && input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase));
            Require(instance != null && instance.Register == proof.InstanceInputRegister && instance.ComponentType == 1
                && instance.SemanticIndex == 0 && instance.Mask == 1,
                "Original pipeline source viewport requires the proved genuine UInt32 instance input");
            Require(shader.Instructions.Count(instruction => instruction.Opcode == DclInputSgv
                && instruction.Suffix.SequenceEqual(new[] { InstanceId }) && IsRegister(instruction.Operands[0], Input, (uint)proof.InstanceInputRegister)
                && instruction.Operands[0].Components == 1 && instruction.Operands[0].Modifier == 0) == 1,
                "Original pipeline source instance input declaration differs from its signature");
            int register = Enumerable.Range(0, 32).FirstOrDefault(candidate => outputs.All(output => output.Register != candidate));
            Require(!outputs.Any(output => output.Register == register), "Original pipeline source viewport output exceeds the DXBC register budget");
            int insertion = Array.FindIndex(shader.Instructions, instruction => !IsDeclaration(instruction.Opcode));
            Require(insertion >= 0, "Original pipeline source viewport cannot find the executable prologue");
            var declaration = NewInstruction(DclOutputSiv, new[] { Register(Output, (uint)register, true) }, new[] { viewportSystemValue });
            var write = NewInstruction(And, new[] { Register(Output, (uint)register, true),
                Register(Input, (uint)proof.InstanceInputRegister, false), new uint[] { 0x4001u, 1u } });
            var instructions = new List<Instruction>(shader.Instructions.Length + 2);
            instructions.AddRange(shader.Instructions.Take(insertion)); instructions.Add(declaration); instructions.Add(write);
            instructions.AddRange(shader.Instructions.Skip(insertion));
            var chunks = sections.Select(section => new Section(section.Tag,
                section == code ? EncodeShader(shader.Version, instructions)
                    : section.Tag == "OSGN" ? AppendSignature(section.Data, "SV_ViewportArrayIndex", viewportSystemValue, register, 14)
                    : section.Data)).ToArray();
            var bytes = SerializeContainer(chunks); ValidateChecksum(bytes);
            var finalSections = ParseContainer(bytes); var finalShader = DecodeShader(DxbcProgramModel.ShaderSection(finalSections).Data);
            Require(finalSections.Length == chunks.Length && finalSections.Zip(chunks,
                (actual, expected) => actual.Tag == expected.Tag && actual.Data.SequenceEqual(expected.Data)).All(matches => matches),
                "Original pipeline viewport route changed an unrelated DXBC section");
            var finalOutputs = DecodeSignature(finalSections.Single(section => section.Tag == "OSGN").Data);
            var viewport = finalOutputs.SingleOrDefault(output => output.SystemValue == viewportSystemValue
                && output.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase));
            Require(viewport != null && viewport.Register == register && viewport.Mask == 1 && viewport.ComponentType == 1
                && viewport.SemanticIndex == 0 && finalShader.Instructions.Count(instruction => instruction.Opcode == DclOutputSiv
                    && instruction.Suffix.SequenceEqual(new[] { viewportSystemValue }) && IsRegister(instruction.Operands[0], Output, (uint)register)
                    && instruction.Operands[0].Components == 1) == 1,
                "Original pipeline generated viewport signature/declaration is invalid");
            var written = finalShader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)
                && instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode))
                    .Any(operand => operand.Kind == Output && operand.Indices[0].Immediate == (uint)register)).ToArray();
            Require(written.Length == 1 && written[0].Opcode == And && written[0].Operands.Length == 3
                && written[0].Operands[0].Components == 1 && IsRegister(written[0].Operands[1], Input, (uint)proof.InstanceInputRegister)
                && ScalarX(written[0].Operands[1]) && written[0].Operands[1].Modifier == 0
                && written[0].Operands[2].Kind == Immediate32 && written[0].Operands[2].Literals.SequenceEqual(new[] { 1u }),
                "Original pipeline viewport output is not the proved physical instance parity");
            // This generated scalar is written before the first executable authored instruction.
            // The general acyclic proof rejects otherwise valid shaders with switch/loop flow,
            // but it is unnecessary for this fresh prologue output: no branch can bypass it.
            int firstExecutable = Array.FindIndex(finalShader.Instructions, instruction => !IsDeclaration(instruction.Opcode));
            Require(firstExecutable == insertion + 1 && finalShader.Instructions[firstExecutable].Opcode == And,
                "Original pipeline viewport output is not initialized in the unconditional executable prologue");
            int sourceIndex = 0;
            for (int i = 0; i < finalShader.Instructions.Length; i++)
            {
                if (i == insertion || i == insertion + 1) continue;
                Require(finalShader.Instructions[i].Words.SequenceEqual(shader.Instructions[sourceIndex++].Words),
                    "Original pipeline viewport routing modified an authored instruction");
            }
            Require(sourceIndex == shader.Instructions.Length, "Original pipeline viewport route lost an authored instruction");
            var previous = originalReport;
            var report = new StageConversionReport {
                VersionToken = previous.VersionToken, Stage = previous.Stage, StereoInstancing = previous.StereoInstancing,
                OriginalInstructionCount = previous.OriginalInstructionCount, UnchangedOriginalInstructionCount = previous.UnchangedOriginalInstructionCount,
                ChangedOriginalInstructionOffsets = previous.ChangedOriginalInstructionOffsets, InsertedInstructionCount = previous.InsertedInstructionCount + 2,
                EyeInputRegister = proof.InstanceInputRegister, EyeOutputRegister = register, EyeReadCount = previous.EyeReadCount,
                IdentityScaleOffsetReadCount = previous.IdentityScaleOffsetReadCount, StereoTextureSampleCount = previous.StereoTextureSampleCount,
                RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = true, UsesFragmentDiscard = previous.UsesFragmentDiscard,
                WritesFragmentDepth = previous.WritesFragmentDepth, OriginalInputs = previous.OriginalInputs
            };
            return new StageConversionResult(bytes, report, new string[0]);
        }

        private static string Hash(byte[] bytes)
        { using (var sha = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }

        private static StageConversionResult Route(StageConversionResult result)
        {
            Require(result.Success && result.Report != null && result.Report.Stage == "Vertex" && result.Report.StereoInstancing
                && result.Report.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer && result.Report.EyeInputRegister >= 0,
                "Original source viewport requires a previously qualified SPI vertex result");
            const uint viewportSystemValue = 5;
            var sections = ParseContainer(result.Program); ValidateChecksum(result.Program);
            var code = DxbcProgramModel.ShaderSection(sections); var shader = DecodeShader(code.Data);
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            Require(!outputs.Any(o => o.SystemValue == viewportSystemValue || o.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)), "Original procedural source viewport routing must use a fresh output");
            Require(outputs.Count(o => o.SystemValue == RenderTargetArrayIndex) == 1, "Original source viewport requires one layer signature");
            var layer = outputs.Single(o => o.SystemValue == RenderTargetArrayIndex);
            Require(layer.ComponentType == 1 && layer.SemanticIndex == 0 && layer.Mask == 1 && layer.UsedMask == 14
                && layer.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase), "Original source viewport layer signature is invalid");
            int register = checked((int)outputs.Max(o => o.Register) + 1);
            Require(register < 32 && layer.Register == result.Report.EyeOutputRegister, "Original source viewport output exceeds the qualified register budget");
            var declaration = shader.Instructions.Single(i => i.Opcode == DclOutputSiv && i.Suffix[0] == RenderTargetArrayIndex);
            var writes = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Operands.Take(DxbcStructuredControlFlow.DestinationCount(i.Opcode))
                .Any(o => o.Kind == Output && o.Indices[0].Immediate == layer.Register)).ToArray();
            Require(writes.Length == 1 && writes[0].Opcode == Mov && writes[0].Operands[0].Components == 1
                && writes[0].Operands[1].Kind == Temp && ScalarX(writes[0].Operands[1]) && writes[0].Operands[1].Modifier == 0,
                "Original source viewport requires the sole proved scalar eye layer write");
            Require(shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret
                && shader.Instructions[shader.Instructions.Length - 2] == writes[0],
                "Original source viewport routing requires the original single qualified exit");
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            Require(inputs.Count(i => i.SystemValue == InstanceId) == 1, "Original source viewport requires one physical instance input");
            var input = inputs.Single(i => i.SystemValue == InstanceId);
            Require(input != null && input.ComponentType == 1 && input.Mask == 1 && input.SemanticIndex == 0
                && input.Register == result.Report.EyeInputRegister && input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase), "Original source viewport requires the genuine scalar UInt32 physical instance signature");
            Require(shader.Instructions.Count(i => i.Opcode == DclInputSgv && i.Suffix[0] == InstanceId
                && i.Operands[0].Kind == Input && i.Operands[0].Indices[0].Immediate == input.Register
                && i.Operands[0].Components == 1 && i.Operands[0].Modifier == 0) == 1,
                "Original source viewport physical input declaration is invalid");
            uint eyeRegister = writes[0].Operands[1].Indices[0].Immediate;
            var eyeWrites = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Operands.Take(DxbcStructuredControlFlow.DestinationCount(i.Opcode))
                .Any(o => o.Kind == Temp && o.Indices[0].Immediate == eyeRegister && (o.Components & 1) != 0)).ToArray();
            Require(eyeWrites.Length == 1 && eyeWrites[0] == shader.Instructions.First(i => !IsDeclaration(i.Opcode)) && eyeWrites[0].Opcode == And && eyeWrites[0].Operands[0].Components == 1
                && eyeWrites[0].Operands[1].Kind == Input && ScalarX(eyeWrites[0].Operands[1]) && eyeWrites[0].Operands[1].Modifier == 0
                && eyeWrites[0].Operands[1].Indices[0].Immediate == input.Register && eyeWrites[0].Operands[2].Kind == Immediate32
                && eyeWrites[0].Operands[2].Literals.SequenceEqual(new[] { 1u }), "Original source viewport requires the unchanged physical instance parity definition");
            var definite = DxbcAcyclicOutputProof.RequireWrittenOutsideLoops(shader);
            Require(definite.TryGetValue(layer.Register, out int writtenMask) && (writtenMask & 1) != 0,
                "Original source viewport layer is not written on every qualified exit");
            var appended = new List<Instruction>();
            foreach (var instruction in shader.Instructions)
            {
                appended.Add(instruction);
                if (instruction == declaration) appended.Add(NewInstruction(DclOutputSiv, new[] { Register(Output, (uint)register, true) }, new[] { viewportSystemValue }));
                if (instruction == writes[0]) appended.Add(NewInstruction(Mov, new[] { Register(Output, (uint)register, true), instruction.Operands[1].Words }));
            }
            var chunks = sections.Select(section => new Section(section.Tag, section == code ? EncodeShader(shader.Version, appended)
                : section.Tag == "OSGN" ? AppendSignature(section.Data, "SV_ViewportArrayIndex", viewportSystemValue, register, 14) : section.Data)).ToArray();
            var bytes = SerializeContainer(chunks); ValidateChecksum(bytes);
            var finalSections = ParseContainer(bytes);
            var finalShader = DecodeShader(DxbcProgramModel.ShaderSection(finalSections).Data);
            var finalOutputs = DecodeSignature(finalSections.Single(s => s.Tag == "OSGN").Data);
            var addedDeclaration = finalShader.Instructions.Single(i => i.Opcode == DclOutputSiv && i.Suffix[0] == viewportSystemValue);
            var addedWrite = finalShader.Instructions.Single(i => i.Opcode == Mov && i.Operands[0].Kind == Output && i.Operands[0].Indices[0].Immediate == register);
            RequireValid(addedDeclaration.Operands[0].Components == 1 && addedWrite.Operands[1].Words.SequenceEqual(writes[0].Operands[1].Words)
                && finalOutputs.Single(o => o.SystemValue == viewportSystemValue).Register == register,
                "Original source viewport declaration/signature/eye write preservation failed");
            var previous = result.Report;
            var report = new StageConversionReport {
                VersionToken = previous.VersionToken, Stage = previous.Stage, StereoInstancing = previous.StereoInstancing,
                OriginalInstructionCount = previous.OriginalInstructionCount, UnchangedOriginalInstructionCount = previous.UnchangedOriginalInstructionCount,
                ChangedOriginalInstructionOffsets = previous.ChangedOriginalInstructionOffsets, InsertedInstructionCount = previous.InsertedInstructionCount + 2,
                EyeInputRegister = previous.EyeInputRegister, EyeOutputRegister = previous.EyeOutputRegister, EyeReadCount = previous.EyeReadCount,
                IdentityScaleOffsetReadCount = previous.IdentityScaleOffsetReadCount, StereoTextureSampleCount = previous.StereoTextureSampleCount,
                RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = previous.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer,
                UsesFragmentDiscard = previous.UsesFragmentDiscard, WritesFragmentDepth = previous.WritesFragmentDepth, OriginalInputs = previous.OriginalInputs
            };
            return new StageConversionResult(bytes, report, new string[0]);
        }

    }
}
