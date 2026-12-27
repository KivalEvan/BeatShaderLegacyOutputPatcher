using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11ProgramRetargeter
    {
        /// <summary>Proves an unchanged original-SPI homogeneous bloom numerator and its linked fragment projection and sample.</summary>
        /// <param name="program">Complete original or independently byte-identical added SM4/SM5 vertex DXBC; copied before inspection.</param>
        /// <param name="plan">Exact independently associated original non-object-instanced SPI vertex metadata.</param>
        /// <param name="fragments">Every compatible original fragment, or independently byte-identical added companion, in the complete model, tier and shared-selector cohort.</param>
        /// <param name="fragmentPlans">Complete original fragment plans in matching order.</param>
        /// <param name="textureRegisters">Each fragment's metadata-derived Float32 Texture2D bloom register, in matching order.</param>
        /// <param name="samplerRegisters">Each fragment's metadata-derived ordinary bloom sampler register, in matching order.</param>
        /// <param name="ratioX">Metadata-derived Float32 horizontal ratio word.</param>
        /// <param name="ratioY">Metadata-derived Float32 vertical ratio word.</param>
        /// <param name="offset">Metadata-derived Float32 horizontal eye-offset word.</param>
        /// <param name="projectionSign">Metadata-derived Float32 projection-sign word.</param>
        /// <param name="varyingSemantic">Proved ordinary Float32 homogeneous varying, or null on rejection.</param>
        /// <param name="varyingSemanticIndex">Its original semantic index, or -1 on rejection.</param>
        /// <returns>Success only after complete source/link proof, exact physical-eye numerator arithmetic, unchanged clip z/w,
        /// and every companion's exact DIV xy/w and exclusive original Texture2D sample pass. Malformed and resource-limit failures retain their kinds.</returns>
        /// <remarks>The caller must derive the complete original companion cohort from immutable original records and prove source/added
        /// program, model, tier, selector and metadata associations. This method cannot establish that a supplied subset is complete.
        /// It retains each arithmetic node and the original perspective interpolation; it does not move division between stages or simplify floating-point operations.
        /// BFI is limited to the independently source-proved BFI(1,2,physical instance,0) stereo index. Extended SAMPLE accepts only the existing
        /// SM5 resource-dimension and Float32-return chain, checked against the unchanged Texture2D declaration. Unknown flags and offsets reject.
        /// No bytes are changed or retained, and no resource, draw, camera, native ownership or same-frame publication capability is supplied.
        /// Inputs must remain stable during their copies. Existing normalized-coordinate and strict source APIs retain their contracts.</remarks>
        /// <exception cref="ArgumentNullException">A program, plan, collection, companion entry or field location is null.</exception>
        public static ProgramValidationResult ValidateOriginalSpiProjectedBloomFog(byte[] program, Original2021StagePlan plan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans,
            IReadOnlyList<int> textureRegisters, IReadOnlyList<int> samplerRegisters, BufferScalarLocation ratioX,
            BufferScalarLocation ratioY, BufferScalarLocation offset, BufferScalarLocation projectionSign,
            out string varyingSemantic, out int varyingSemanticIndex)
        {
            varyingSemantic = null; varyingSemanticIndex = -1;
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (fragments == null) throw new ArgumentNullException(nameof(fragments));
            if (fragmentPlans == null) throw new ArgumentNullException(nameof(fragmentPlans));
            if (textureRegisters == null) throw new ArgumentNullException(nameof(textureRegisters));
            if (samplerRegisters == null) throw new ArgumentNullException(nameof(samplerRegisters));
            if (ratioX == null) throw new ArgumentNullException(nameof(ratioX));
            if (ratioY == null) throw new ArgumentNullException(nameof(ratioY));
            if (offset == null) throw new ArgumentNullException(nameof(offset));
            if (projectionSign == null) throw new ArgumentNullException(nameof(projectionSign));
            var bytes = (byte[])program.Clone();
            var peers = fragments.Select(fragment => fragment == null ? throw new ArgumentNullException(nameof(fragments))
                : (byte[])fragment.Clone()).ToArray();
            var plans = fragmentPlans.ToArray();
            if (plans.Any(peer => peer == null)) throw new ArgumentNullException(nameof(fragmentPlans));
            var textures = textureRegisters.ToArray(); var samplers = samplerRegisters.ToArray();
            var validity = D3D11ProgramValidator.Validate(bytes);
            if (!validity.Success) return validity;
            try
            {
                Require(peers.Length != 0 && peers.Length == plans.Length && peers.Length == textures.Length && peers.Length == samplers.Length,
                    "Projective bloom requires complete nonempty companion programs, plans and resource locations.");
                Require(plan.Stage == 1 && plan.Stereo && plan.StereoBuffer.HasValue && !plan.BaseBuffer.HasValue
                    && !plan.StructuredBufferRegister.HasValue, "Projective bloom requires a complete original non-object-instanced SPI vertex plan.");
                var source = ValidateCompleteBloomSpiSources(bytes, plan, peers, plans);
                if (!source.Success) return new ProgramValidationResult(source.RejectionKind, source.Diagnostics);
                var fields = new[] { ratioX, ratioY, offset, projectionSign };
                Require(fields.Select(BloomFogAddress).Distinct().Count() == fields.Length, "Projective bloom metadata locations overlap.");
                var sections = ParseContainer(bytes); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(shader.Version == 0x10040u || shader.Version == 0x10050u, "Projective bloom requires a source-proved SM4/SM5 vertex program.");
                foreach (var field in fields)
                    Require(shader.Instructions.Any(instruction => instruction.Opcode == DclCb
                        && instruction.Operands[0].Indices[0].Immediate == field.Register
                        && instruction.Operands[0].Indices[1].Immediate > field.Row), "Projective bloom metadata word is outside its declared buffer.");
                var instances = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data)
                    .Where(input => input.SystemValue == InstanceId).ToArray();
                Require(instances.Length == 1 && instances[0].Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                    && instances[0].SemanticIndex == 0 && instances[0].ComponentType == 1 && instances[0].Mask == 1,
                    "Projective bloom requires its genuine unsigned physical SV_InstanceID input.");
                var declarations = shader.Instructions.Where(instruction => instruction.Opcode == DclInputSgv
                    && IsRegister(instruction.Operands[0], Input, instances[0].Register)).ToArray();
                Require(declarations.Length == 1 && declarations[0].Operands[0].Components == 1
                    && declarations[0].Suffix.SequenceEqual(new[] { InstanceId }), "Projective bloom instance input has no exact system declaration.");
                var nodes = new BloomFogNodes(ratioX, ratioY, offset);
                var trace = new BloomFogTrace(shader, DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data), nodes, plan);
                var position = trace.Signatures.Where(signature => signature.SystemValue == Position).ToArray();
                Require(position.Length == 1 && position[0].SemanticIndex == 0 && position[0].ComponentType == 3 && position[0].Mask == 15,
                    "Projective bloom requires one complete Float32 SV_Position.");
                var clip = Enumerable.Range(0, 4).Select(lane => trace.Output(position[0].Register, lane)).ToArray();
                var half = nodes.Literal(0x3f000000); var negativeHalf = nodes.Literal(0xbf000000);
                var halfW = nodes.Make("mul", clip[3], half);
                var eye = nodes.Make("utof", nodes.Make("and", nodes.Make("input:" + instances[0].Register + ":0"), nodes.Literal(1)));
                var eyeOffset = nodes.Buffer(offset);
                var dot = nodes.Make("dp2", eyeOffset, eyeOffset, eye, eye);
                var correction = nodes.Make("add", dot, nodes.Make("neg", eyeOffset));
                var centeredX = nodes.Make("add", nodes.Make("mul", clip[0], half), halfW);
                var centeredY = nodes.Make("add", nodes.Make("mul", nodes.Make("mul", clip[1], nodes.Buffer(projectionSign)), half), halfW);
                var numeratorX = nodes.Make("mad", nodes.Make("mad", clip[3], negativeHalf,
                    nodes.Make("mad", clip[3], correction, centeredX)), nodes.Buffer(ratioX), halfW);
                var numeratorY = nodes.Make("mad", nodes.Make("mad", clip[3], negativeHalf, centeredY), nodes.Buffer(ratioY), halfW);
                var x = trace.Writes.Where(write => write.Kind == Output && ReferenceEquals(write.Value, numeratorX)).ToArray();
                var y = trace.Writes.Where(write => write.Kind == Output && ReferenceEquals(write.Value, numeratorY)).ToArray();
                Require(x.Length == 1 && y.Length == 1 && x[0].Register == y[0].Register && x[0].Lane == 0 && y[0].Lane == 1,
                    "Projective bloom lacks its exact homogeneous numerator arithmetic.");
                uint register = x[0].Register;
                Require(ReferenceEquals(trace.Output(register, 0), numeratorX) && ReferenceEquals(trace.Output(register, 1), numeratorY)
                    && ReferenceEquals(trace.Output(register, 2), clip[2]) && ReferenceEquals(trace.Output(register, 3), clip[3]),
                    "Projective bloom must retain its numerator and original clip z/w without overwrite.");
                var varying = trace.Signatures.Where(signature => signature.Register == register && signature.SystemValue == 0
                    && signature.ComponentType == 3 && signature.Mask == 15).ToArray();
                Require(varying.Length == 1 && varying[0].SemanticIndex <= int.MaxValue, "Projective bloom lacks one ordinary homogeneous Float32 varying.");
                var dotWrites = trace.Writes.Where(write => ReferenceEquals(write.Value, dot)).ToArray();
                var correctionWrites = trace.Writes.Where(write => ReferenceEquals(write.Value, correction)).ToArray();
                Require(dotWrites.Length == 1 && correctionWrites.Length == 1, "Projective bloom eye correction is ambiguous.");
                var fogReads = trace.Reads.Where(read => BloomFogSame(read.Location, ratioX) || BloomFogSame(read.Location, ratioY)
                    || BloomFogSame(read.Location, offset)).ToArray();
                Require(fogReads.Length == 4
                    && fogReads.Count(read => BloomFogReadMatches(read, ratioX, x[0].Word, Mad, 2, 0)) == 1
                    && fogReads.Count(read => BloomFogReadMatches(read, ratioY, y[0].Word, Mad, 2, 0)) == 1
                    && fogReads.Count(read => BloomFogReadMatches(read, offset, dotWrites[0].Word, 15, 1, 0)) == 1
                    && fogReads.Count(read => BloomFogReadMatches(read, offset, correctionWrites[0].Word, Add, 2, 1)) == 1,
                    "Projective bloom fields have additional or different executable uses.");
                Require(trace.OutputValues.All(pair => !pair.Value.FogDependent || pair.Key == register * 4UL || pair.Key == register * 4UL + 1),
                    "Projective bloom fields escape their proved numerator pair.");
                for (int index = 0; index < peers.Length; index++)
                {
                    var sample = ValidateOriginalSpiProjectedBloomSample(peers[index], plans[index], varying[0].Name,
                        (int)varying[0].SemanticIndex, textures[index], samplers[index]);
                    if (!sample.Success) return sample;
                }
                varyingSemantic = varying[0].Name; varyingSemanticIndex = (int)varying[0].SemanticIndex;
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static ProgramValidationResult ValidateOriginalSpiProjectedBloomSample(byte[] bytes, Original2021StagePlan plan,
            string semantic, int semanticIndex, int texture, int sampler)
        {
            var validity = D3D11ProgramValidator.Validate(bytes);
            if (!validity.Success) return validity;
            Require(plan.Stage == 0 && plan.Stereo && !plan.BaseBuffer.HasValue && !plan.StructuredBufferRegister.HasValue
                && plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                && plan.Textures.Count(resource => resource.Register == texture && resource.Dimension == 3 && !resource.StereoArray) == 1
                && plan.Samplers.Contains(sampler), "Projective bloom requires complete original SPI Texture2D fragment metadata.");
            var source = D3D11Original2021Source.Preserve(bytes, plan);
            if (!source.Success) return new ProgramValidationResult(source.RejectionKind, source.Diagnostics);
            var sections = ParseContainer(bytes); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == 0x40u || shader.Version == 0x50u, "Projective bloom requires an original SM4/SM5 fragment program.");
            Require(shader.Instructions.Count(instruction => instruction.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "Projective bloom fragment projection requires one final return.");
            var inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
            var varying = inputs.Where(input => input.Name.Equals(semantic, StringComparison.OrdinalIgnoreCase)
                && input.SemanticIndex == semanticIndex).ToArray();
            Require(varying.Length == 1 && varying[0].SystemValue == 0 && varying[0].ComponentType == 3
                && (varying[0].Mask & 11) == 11 && (varying[0].UsedMask & 11) == 11,
                "Projective bloom lacks its linked consumed Float32 x/y/w varying.");
            uint register = varying[0].Register;
            var input = shader.Instructions.Where(instruction => instruction.Opcode >= 98 && instruction.Opcode <= 100
                && IsRegister(instruction.Operands[0], Input, register)).ToArray();
            Require(input.Length == 1 && input[0].Opcode == 98 && input[0].Operands[0].Modifier == 0
                && (input[0].Operands[0].Components & 11) == 11 && (input[0].Words[0] >> 11 & 15) == 2,
                "Projective bloom requires its unchanged ordinary perspective-linear interpolation.");
            var resources = shader.Instructions.Where(instruction => instruction.Opcode == 88
                && IsRegister(instruction.Operands[0], Resource, (uint)texture)).ToArray();
            var samplers = shader.Instructions.Where(instruction => instruction.Opcode == 90
                && IsRegister(instruction.Operands[0], Sampler, (uint)sampler)).ToArray();
            Require(resources.Length == 1 && (resources[0].Words[0] >> 11 & 31) == 3 && resources[0].Suffix[0] == 0x5555u
                && samplers.Length == 1 && (samplers[0].Words[0] & 0x00fff800u) == 0,
                "Projective bloom requires the unchanged Float32 Texture2D and ordinary sampler declarations.");
            var readPlan = BloomFogSampleReadPlan(shader);
            var normalized = new Dictionary<ulong, int>(); int divisions = 0, samples = 0;
            ulong Key(Operand operand, int lane) => operand.Indices[0].Immediate * 4UL + (uint)lane;
            int Lane(Operand operand, int lane) => operand.Selection == 2 ? operand.Components : operand.Components >> (lane * 2) & 3;
            foreach (var instruction in shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode)))
            {
                if (instruction.Opcode == Ret) continue;
                int destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                Require(destinations != 0, "Projective bloom fragment projection requires straight-line source control flow.");
                bool divide = instruction.Opcode == 14 && (instruction.Words[0] & (0x80000000u | 0x2000u)) == 0
                    && IsRegister(instruction.Operands[0], Temp) && instruction.Operands[0].Selection == 0
                    && IsRegister(instruction.Operands[1], Input, register) && instruction.Operands[1].Modifier == 0
                    && IsRegister(instruction.Operands[2], Input, register) && instruction.Operands[2].Modifier == 0;
                var divided = new Dictionary<ulong, int>();
                if (divide)
                {
                    var destination = instruction.Operands[0];
                    var lanes = Enumerable.Range(0, 4).Where(lane => (destination.Components & 1 << lane) != 0).ToArray();
                    Require(lanes.Length == 2 && destination.Modifier == 0 && Lane(instruction.Operands[1], lanes[0]) == 0
                        && Lane(instruction.Operands[1], lanes[1]) == 1 && lanes.All(lane => Lane(instruction.Operands[2], lane) == 3),
                        "Projective bloom division must retain the exact x/y numerator and common w denominator.");
                    divided.Add(Key(destination, lanes[0]), 0); divided.Add(Key(destination, lanes[1]), 1); divisions++;
                }
                bool sample = instruction.Opcode == 69 && IsRegister(instruction.Operands[2], Resource, (uint)texture)
                    && instruction.Operands[2].Modifier == 0 && IsRegister(instruction.Operands[3], Sampler, (uint)sampler)
                    && instruction.Operands[3].Modifier == 0;
                if (sample)
                {
                    DxbcSampleExtensions.ValidateResource(instruction, 3);
                    var coordinate = instruction.Operands[1];
                    Require(IsRegister(coordinate, Temp) && coordinate.Modifier == 0 && coordinate.Selection == 1
                        && normalized.TryGetValue(Key(coordinate, Lane(coordinate, 0)), out int x) && x == 0
                        && normalized.TryGetValue(Key(coordinate, Lane(coordinate, 1)), out int y) && y == 1,
                        "Projective bloom SAMPLE must consume the exact surviving DIV x/y results.");
                    samples++;
                }
                bool copy = instruction.Opcode == Mov && (instruction.Words[0] & (0x80000000u | 0x2000u)) == 0
                    && IsRegister(instruction.Operands[0], Temp) && instruction.Operands[0].Selection == 0
                    && instruction.Operands[0].Modifier == 0 && IsRegister(instruction.Operands[1], Temp)
                    && instruction.Operands[1].Modifier == 0;
                var copied = new Dictionary<ulong, int>();
                if (copy)
                    for (int lane = 0; lane < 4; lane++)
                        if ((instruction.Operands[0].Components & 1 << lane) != 0
                            && normalized.TryGetValue(Key(instruction.Operands[1], Lane(instruction.Operands[1], lane)), out int value))
                            copied.Add(Key(instruction.Operands[0], lane), value);
                for (int index = destinations; index < instruction.Operands.Length; index++)
                foreach (var operand in instruction.Operands[index].Walk())
                {
                    if (operand.Kind == Resource && operand.Indices[0].Immediate == texture)
                        Require(sample && index == 2 && ReferenceEquals(operand, instruction.Operands[2]),
                            "Projective bloom resource has an additional, non-SAMPLE or different-sampler use.");
                    if (IsRegister(operand, Input, register) && (ReadMask(instruction, index, readPlan) & 11) != 0)
                        Require(divide && (index == 1 || index == 2) && ReferenceEquals(operand, instruction.Operands[index]),
                            "Projective bloom x/y/w varying has an unrelated fragment use.");
                    if (!IsRegister(operand, Temp)) continue;
                    int read = ReferenceEquals(operand, instruction.Operands[index]) ? ReadMask(instruction, index, readPlan)
                        : operand.Selection == 2 ? 1 << operand.Components : 15;
                    for (int lane = 0; lane < 4; lane++)
                        if ((read & 1 << lane) != 0 && normalized.ContainsKey(Key(operand, lane)))
                            Require(ReferenceEquals(operand, instruction.Operands[index]) && index == 1 && (sample || copy),
                                "Projective bloom DIV results have an unrelated use or relative address.");
                }
                for (int index = 0; index < destinations; index++)
                {
                    var destination = instruction.Operands[index];
                    if (!IsRegister(destination, Temp)) continue;
                    for (int lane = 0; lane < 4; lane++)
                        if ((destination.Components & 1 << lane) != 0) normalized.Remove(Key(destination, lane));
                }
                foreach (var value in divided.Concat(copied)) normalized[value.Key] = value.Value;
            }
            Require(divisions == 1 && samples != 0, "Projective bloom requires one exclusive xy/w division and an actual original sample.");
            return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
        }
    }
}
