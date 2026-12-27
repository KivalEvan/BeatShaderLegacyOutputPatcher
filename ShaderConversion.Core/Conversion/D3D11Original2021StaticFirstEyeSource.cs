using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Qualifies paired static first-eye sources and adds only SPI routing and proved eye-indexed native reads.</summary>
    public static class D3D11Original2021StaticFirstEyeSource
    {
        /// <summary>Checks both original sources, then adds proved eye-indexed native reads and stage-specific SPI routing.</summary>
        /// <param name="mono">Exact paired original MONO stage bytes, copied and not modified.</param>
        /// <param name="stereo">Exact original static stereo stage bytes, copied and not modified.</param>
        /// <param name="plan">Independently qualified canonical vertex object/VP metadata or complete pixel field associations.</param>
        /// <returns>A caller-owned derivative and preservation report, or a typed rejection with no output.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <remarks>The canonical vertex route qualifies only object/VP layouts and adds physical-instance parity and layer output.
        /// The pixel field route reuses the complete paired-source proof and consumes the flat rasterizer eye. Both require matching signatures and arithmetic
        /// after proved native address mappings; other fixed eyes, relative original native reads and existing eye mechanics reject.
        /// A canonical signature-only unused instance or pixel-layer tail may be activated only in the derivative.
        /// Native values, resource producers, selection, paired dispatch and same-eye layer delivery remain unfulfilled.</remarks>
        public static StageConversionResult Convert(byte[] mono, byte[] stereo, Original2021StaticFirstEyePlan plan)
        {
            if (mono == null) throw new ArgumentNullException(nameof(mono));
            if (stereo == null) throw new ArgumentNullException(nameof(stereo));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (plan.PairedFields != null) return D3D11OriginalStaticFirstEyeSource.Convert(mono, stereo, plan.PairedFields);
            try
            {
                var source = RequirePair((byte[])mono.Clone(), (byte[])stereo.Clone(), plan);
                var vertexPlan = StaticPlan(plan.Stereo, true);
                var converted = D3D11ProgramRetargeter.Convert(source.ProjectedStereo, vertexPlan);
                Require(converted.Success, "Static first-eye mechanics: " + string.Join("; ", converted.Diagnostics));
                var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
                var shader = DecodeShader(code.Data); uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
                var instructions = new List<Instruction>(); bool initialized = false;
                foreach (var instruction in shader.Instructions)
                {
                    if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == 1)
                    {
                        var words = (uint[])instruction.Words.Clone(); words[0] |= 0x800u;
                        words[instruction.Operands[0].Indices[1].WordOffset] = Math.Max(32u, instruction.Operands[0].Indices[1].Immediate);
                        instructions.Add(DecodeInstruction(words)); continue;
                    }
                    var output = new List<uint> { instruction.Words[0] }; bool edited = false;
                    foreach (var operand in instruction.Operands)
                    {
                        if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == 1)
                        {
                            var address = operand.Words.ToList(); address[0] = address[0] & ~(7u << 25) | 3u << 25;
                            address.AddRange(new uint[] { 0x10001au, temporary }); output.AddRange(address); edited = true;
                        }
                        else output.AddRange(operand.Words);
                    }
                    output.AddRange(instruction.Suffix);
                    if (edited) output[0] = output[0] & 0x00ffffffu | (uint)output.Count << 24;
                    instructions.Add(edited ? DecodeInstruction(output.ToArray()) : instruction);
                    if (!initialized && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, temporary))
                    {
                        instructions.Add(NewInstruction(Ishl, new[] { new uint[] { 0x100022u, temporary },
                            Register(Temp, temporary, false), new uint[] { 0x4001u, 2u } })); initialized = true;
                    }
                }
                RequireValid(initialized, "Static first-eye derivative has no generated parity initialization");
                byte[] inputSignature = source.InputSignature;
                if (source.UnusedInstanceTail)
                {
                    inputSignature = (byte[])inputSignature.Clone();
                    inputSignature[8 + (DecodeSignature(inputSignature).Length - 1) * 24 + 21] = 1;
                }
                else inputSignature = sections.Single(s => s.Tag == "ISGN").Data;
                byte[] result = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, instructions))
                    : s.Tag == "ISGN" ? new Section(s.Tag, inputSignature) : s).ToArray());
                var finalProof = D3D11Original2021Source.Preserve(result, plan.Stereo);
                Require(finalProof.Success, "Static first-eye derivative: " + string.Join("; ", finalProof.Diagnostics));
                var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
                foreach (var instruction in source.Shader.Instructions)
                    if (instruction.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == 1)) changed.Add(instruction.Offset);
                var report = converted.Report;
                report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(o => o).ToArray());
                report.UnchangedOriginalInstructionCount = source.Shader.Instructions.Length - changed.Count; report.InsertedInstructionCount++;
                if (source.UnusedInstanceTail)
                {
                    var unused = DecodeSignature(source.InputSignature).Last();
                    report.OriginalInputs = Array.AsReadOnly(report.OriginalInputs.Concat(new[] { new StageInput(unused.Name, unused.SemanticIndex,
                        unused.SystemValue, unused.ComponentType, unused.Register, unused.Mask, unused.UsedMask, 0, 0) }).ToArray());
                }
                RequireValid(instructions.Count == source.Shader.Instructions.Length + report.InsertedInstructionCount,
                    "Static first-eye derivative/report instruction count differs");
                return new StageConversionResult(result, report, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Proves the original static stereo vertex/fragment linkage using the exact paired source qualification.</summary>
        /// <param name="mono">Exact original paired MONO vertex bytes.</param>
        /// <param name="stereo">Exact original static stereo vertex bytes.</param>
        /// <param name="plan">Qualified immutable canonical native layouts.</param>
        /// <param name="fragment">Exact original stereo fragment bytes.</param>
        /// <param name="fragmentPlan">Its unchanged original resource and buffer metadata.</param>
        /// <returns>Typed link evidence without native values, selection or draw admission.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static ProgramValidationResult ValidateLink(byte[] mono, byte[] stereo, Original2021StaticFirstEyePlan plan,
            byte[] fragment, Original2021StagePlan fragmentPlan)
        {
            if (mono == null || stereo == null || plan == null || fragment == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                Require(plan.PairedFields == null, "Static first-eye vertex link requires a canonical vertex plan");
                var source = RequirePair((byte[])mono.Clone(), (byte[])stereo.Clone(), plan);
                Require(fragmentPlan.Stage == 0 && fragmentPlan.Stereo && !fragmentPlan.StereoBuffer.HasValue && !fragmentPlan.BaseBuffer.HasValue,
                    "Static first-eye source requires a static original stereo fragment");
                var preserved = D3D11Original2021Source.Preserve(fragment, fragmentPlan);
                Require(preserved.Success, "Static first-eye fragment: " + string.Join("; ", preserved.Diagnostics));
                return D3D11ProgramRetargeter.ValidateOriginalStaticLink(source.ProjectedStereo, StaticPlan(plan.Stereo, false), fragment,
                    new ProgramRetargetingPlan(0, fragmentPlan.Buffers.Select(b => new ConstantBufferSlot(b.Register, b.Rows, b.ReadableMasks)),
                        fragmentPlan.Textures, fragmentPlan.Samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false));
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static ProgramRetargetingPlan StaticPlan(Original2021StagePlan plan, bool addMechanics)
            => new ProgramRetargetingPlan(1, plan.Buffers.Select(b => new ConstantBufferSlot(b.Register, b.Rows,
                b.Register == 1 ? Enumerable.Range(0, b.Rows).Select(row => row >= 24 && row < 28 ? 15 : 0) : b.ReadableMasks)),
                new TextureSlot[0], new int[0], new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: addMechanics);

        private sealed class Source
        {
            internal Shader Shader;
            internal byte[] ProjectedStereo, InputSignature;
            internal bool UnusedInstanceTail;
        }

        private static Source RequirePair(byte[] mono, byte[] stereo, Original2021StaticFirstEyePlan plan)
        {
            var monoProof = D3D11Original2021Source.Preserve(mono, plan.Mono);
            Require(monoProof.Success, "Static first-eye MONO source: " + string.Join("; ", monoProof.Diagnostics));
            var monoSections = ParseContainer(mono); var stereoSections = ParseContainer(stereo);
            ValidateChecksum(stereo);
            var monoCode = DxbcProgramModel.ShaderSection(monoSections); var stereoCode = DxbcProgramModel.ShaderSection(stereoSections);
            byte[] monoSignature = monoSections.Single(section => section.Tag == "ISGN").Data;
            byte[] stereoSignature = stereoSections.Single(section => section.Tag == "ISGN").Data;
            var inputs = DecodeSignature(monoSignature);
            Require(inputs.Length > 0, "Static first-eye source requires original vertex inputs");
            int freshInput = checked((int)inputs.Max(input => input.Register) + 1);
            var stereoInputs = DecodeSignature(stereoSignature);
            Require(stereoInputs.Length == inputs.Length || stereoInputs.Length == inputs.Length + 1,
                "Static first-eye source input count differs from its paired MONO selector");
            bool Same(SignatureElement a, SignatureElement b) => a.Name == b.Name && a.SemanticIndex == b.SemanticIndex
                && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Register == b.Register
                && a.Mask == b.Mask && a.UsedMask == b.UsedMask;
            bool sharedInputs = stereoInputs.Take(inputs.Length).Zip(inputs, Same).All(same => same);
            var tail = stereoInputs.Last();
            bool unusedTail = stereoInputs.Length == inputs.Length + 1 && sharedInputs
                && tail.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && tail.SystemValue == InstanceId
                && tail.SemanticIndex == 0 && tail.ComponentType == 1 && tail.Register == freshInput && tail.Mask == 1 && tail.UsedMask == 0;
            Require(stereoInputs.Length == inputs.Length && sharedInputs || unusedTail,
                "Static first-eye source permits only identical inputs or one canonical unused instance signature tail");
            Require(monoSections.Where(section => section != monoCode && section.Tag != "ISGN").Select(section => section.Tag)
                    .SequenceEqual(stereoSections.Where(section => section != stereoCode && section.Tag != "ISGN").Select(section => section.Tag))
                && monoSections.Where(section => section != monoCode && section.Tag != "ISGN")
                    .Zip(stereoSections.Where(section => section != stereoCode && section.Tag != "ISGN"), (a, b) => a.Data.SequenceEqual(b.Data)).All(same => same),
                "Static first-eye source output signatures/opaque sections differ across selectors");
            // A checked, unused signature tail has no source instruction. Project it out only for the existing static checker;
            // the derivative retains every original element and activates that exact tail instead of adding a duplicate.
            byte[] projected = SerializeContainer(stereoSections.Select(section => section.Tag == "ISGN"
                ? new Section(section.Tag, monoSignature) : section).ToArray());
            var stereoProof = D3D11ProgramRetargeter.Convert(projected, StaticPlan(plan.Stereo, false));
            Require(stereoProof.Success && stereoProof.Program.SequenceEqual(projected),
                "Static first-eye stereo source: " + string.Join("; ", stereoProof.Diagnostics));
            var m = DecodeShader(monoCode.Data); var s = DecodeShader(stereoCode.Data);
            Require(m.Version == 0x10040 && s.Version == m.Version && m.Instructions.Length == s.Instructions.Length
                && s.Instructions.Last().Opcode == Ret && s.Instructions.Count(i => i.Opcode == Ret) == 1
                && !s.Instructions.Any(i => i.Opcode == 31 || i.Opcode == 18 || i.Opcode == 21),
                "Static first-eye source requires paired straight-line SM4 vertex programs");
            var reads = new int[68]; var staticPlan = StaticPlan(plan.Stereo, false);
            for (int index = 0; index < s.Instructions.Length; index++)
            {
                var a = m.Instructions[index]; var b = s.Instructions[index]; var expected = (uint[])a.Words.Clone(); var actual = (uint[])b.Words.Clone();
                Require(a.Operands.All(o => o.Indices.All(i => i.Relative == null)) && b.Operands.All(o => o.Indices.All(i => i.Relative == null)),
                    "Static first-eye source excludes relative native addresses");
                if (a.Opcode == DclCb && a.Operands[0].Indices[0].Immediate == 1)
                {
                    Require(b.Opcode == DclCb && b.Operands[0].Indices[0].Immediate == 1 && (a.Words[0] & 0x800u) == 0 && (b.Words[0] & 0x800u) == 0,
                        "Static first-eye source requires original static VP declarations");
                    expected[a.Operands[0].Indices[1].WordOffset] = 4; actual[b.Operands[0].Indices[1].WordOffset] = 4;
                }
                else if (!IsDeclaration(a.Opcode))
                {
                    foreach (var operand in a.Operands.Where(o => o.Kind == Cb && o.Indices[0].Immediate == 1))
                    {
                        Require(operand.Indices[1].Immediate >= 17 && operand.Indices[1].Immediate < 21, "Static MONO source read leaves canonical VP rows");
                        expected[operand.Indices[1].WordOffset] += 7;
                    }
                    for (int operandIndex = 0; operandIndex < b.Operands.Length; operandIndex++)
                    {
                        var operand = b.Operands[operandIndex]; if (operand.Kind != Cb || operand.Indices[0].Immediate != 1) continue;
                        Require(operand.Indices[1].Immediate >= 24 && operand.Indices[1].Immediate < 28, "Static stereo source reads another eye or private camera field");
                        reads[operand.Indices[1].Immediate] |= D3D11ProgramRetargeter.ReadMask(b, operandIndex, staticPlan);
                    }
                }
                Require(expected.SequenceEqual(actual), "Static first-eye selectors differ outside canonical VP addresses/declaration extents");
            }
            Require(reads.SequenceEqual(Enumerable.Range(0, 68).Select(row => row >= 24 && row < 28 ? 15 : 0)),
                "Static first-eye source does not consume the complete first-eye VP matrix");
            return new Source { Shader = s, ProjectedStereo = projected, InputSignature = stereoSignature, UnusedInstanceTail = unusedTail };
        }
    }
}
