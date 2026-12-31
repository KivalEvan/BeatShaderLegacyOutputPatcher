using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Lowers the verified two-view Unity builtin protocol to a private SPI vertex derivative.</summary>
    public static class D3D11OriginalMultiviewSource
    {
        /// <summary>Replaces authentic builtin view-ordinal reads by E=P&amp;1, preserving the original float eye lookup and logical object addressing.</summary>
        /// <param name="program">Complete original SM4/SM5 DXBC. Copied; never modified or retained.</param>
        /// <param name="target">Exact original buffer/resource ABI with generated SPI addressing. It supplies no native values or admission.</param>
        /// <param name="viewRegister">Original 16-byte OVR builtin group register, whose scalar uint view ordinal is at byte zero.</param>
        /// <param name="eyeIndicesRegister">Original 32-byte Float4[2] eye-indices group register. Its values are never inferred or replaced.</param>
        /// <returns>A private derivative and precise change report, or typed rejection without partial output.</returns>
        /// <remarks>The caller must authenticate the version-matched Unity builtin metadata/protocol and complete selector cohort.
        /// This function verifies its complete executable use graph. Paired P=2V+E dispatch, original view ordering, all native
        /// field bits/views, object bounds, viewport/layer delivery and OPTIONS3 remain unfulfilled runtime obligations.</remarks>
        /// <exception cref="ArgumentNullException">Program or target is null.</exception>
        public static StageConversionResult Convert(byte[] program, Original2021StagePlan target, int viewRegister, int eyeIndicesRegister)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (target == null) throw new ArgumentNullException(nameof(target));
            try
            {
                var data = (byte[])program.Clone();
                var validity = D3D11ProgramValidator.Validate(data);
                if (!validity.Success) return new StageConversionResult(null, null, validity.Diagnostics.ToArray(), validity.RejectionKind);
                ValidateChecksum(data);
                Require(target.Stage == 1 && target.Stereo && target.StereoBuffer.HasValue
                    && target.StereoBanks.Count == 1 && target.StereoBanks[0].SourceRow == 24
                    && target.StereoBanks[0].RowCount == 8 && target.Buffers.All(b => !b.PreserveOriginalView),
                    "Builtin multiview requires its exact paired VP target ABI");
                Require(viewRegister != eyeIndicesRegister && viewRegister != target.StereoBuffer
                    && eyeIndicesRegister != target.StereoBuffer && viewRegister != target.BaseBuffer
                    && eyeIndicesRegister != target.BaseBuffer
                    && target.Buffers.Any(b => b.Register == viewRegister && b.Rows == 1 && b.ReadableMasks.SequenceEqual(new[] { 1 }))
                    && target.Buffers.Any(b => b.Register == eyeIndicesRegister && b.Rows == 2 && b.ReadableMasks.SequenceEqual(new[] { 15, 15 })),
                    "Builtin multiview view/eye-index storage differs");
                var sections = ParseContainer(data); var code = DxbcProgramModel.ShaderSection(sections);
                var shader = DecodeShader(code.Data);
                Require(shader.Version == 0x10040u || shader.Version == 0x10050u, "Builtin multiview requires an original SM4/SM5 vertex");
                Require(shader.Instructions.Last().Opcode == Ret && shader.Instructions.Count(i => i.Opcode == Ret) == 1
                    && shader.Instructions.All(i => IsDeclaration(i.Opcode) || i.Opcode == Ret || DxbcStructuredControlFlow.DestinationCount(i.Opcode) > 0),
                    "Builtin multiview requires a complete straight-line vertex use graph");
                var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
                var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
                Require(inputs.Length > 0 && outputs.Count(o => o.SystemValue == Position) == 1,
                    "Builtin multiview requires its original complete vertex interface");
                RequireLimit(inputs.All(i => i.Register < 32) && outputs.All(o => o.Register < 32),
                    "Builtin multiview source interface exceeds register limits");
                Require(shader.Instructions.SelectMany(i => i.Operands.SelectMany(o => o.Walk()))
                    .Where(o => o.Kind == Temp || o.Kind == Input || o.Kind == Output)
                    .All(o => o.Indices.Length == 1 && o.Indices[0].Relative == null),
                    "Builtin multiview has an invalid register operand shape");
                Require(shader.Instructions.SelectMany(i => i.Operands.SelectMany(o => o.Walk())).Where(o => o.Kind == Cb)
                    .All(o => o.Indices.Length == 2 && o.Indices[0].Relative == null), "Builtin multiview has an invalid buffer operand shape");
                Require(!outputs.Any(o => o.SystemValue == RenderTargetArrayIndex || o.SystemValue == 5), "Builtin multiview source already routes a rasterizer eye");
                var flags = sections.SingleOrDefault(s => s.Tag == "SFI0");
                Require(flags == null || flags.Data.Length == 8 && flags.Data.All(b => b == 0), "Builtin multiview source has unrelated native feature flags");
                var gl = shader.Instructions.Where(i => !IsDeclaration(i.Opcode))
                    .SelectMany(i => i.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == Cb && o.Indices[0].Immediate == viewRegister)
                        .Select(o => Tuple.Create(i, o))).ToArray();
                Require(gl.Length == 2 && gl.All(p => PlainScalar(p.Item2, Cb, (uint)viewRegister, 0)
                    && p.Item2.Indices.Length == 2 && p.Item2.Indices[1].Relative == null && p.Item2.Indices[1].Immediate == 0),
                    "Builtin multiview has an unqualified view-ordinal use");
                var moves = gl.Where(p => p.Item1.Opcode == Mov && p.Item1.Operands.Length == 2 && ReferenceEquals(p.Item1.Operands[1], p.Item2)).ToArray();
                var shifts = gl.Where(p => p.Item1.Opcode == Ishl && p.Item1.Operands.Length == 3 && ReferenceEquals(p.Item1.Operands[1], p.Item2)
                    && p.Item1.Operands[2].Kind == Immediate32 && p.Item1.Operands[2].Literals.SequenceEqual(new[] { 2u })).ToArray();
                Require(moves.Length == 1 && shifts.Length == 1 && ScalarDestination(moves[0].Item1.Operands[0]) && ScalarDestination(shifts[0].Item1.Operands[0]),
                    "Builtin multiview must retain its original eye lookup and VP stride");
                var move = moves[0]; var shift = shifts[0];
                var eyeReads = Reads(shader, eyeIndicesRegister);
                Require(eyeReads.Length == 1 && eyeReads[0].Item1.Opcode == Mov && eyeReads[0].Item2.Selection == 2
                    && eyeReads[0].Item2.Components == 0 && RelativeTo(eyeReads[0].Item2, move.Item1.Operands[0], 0)
                    && Unclobbered(shader, move.Item1, eyeReads[0].Item1, move.Item1.Operands[0]),
                    "Builtin multiview float eye lookup lost its original view origin");
                var eyeOutput = eyeReads[0].Item1.Operands[0];
                Require(ScalarDestination(eyeOutput) && eyeOutput.Kind == Output && outputs.Any(o => o.Name == "BLENDWEIGHT"
                    && o.SemanticIndex == 0 && o.SystemValue == 0 && o.ComponentType == 3 && o.Register == eyeOutput.Indices[0].Immediate
                    && o.Mask == eyeOutput.Components), "Builtin multiview must retain its original Float32 BLENDWEIGHT output");
                var vp = Reads(shader, target.StereoBuffer.Value);
                Require(vp.Length == 4 && vp.Select(p => p.Item2.Indices[1].Immediate).OrderBy(v => v).SequenceEqual(new[] { 24u, 25u, 26u, 27u })
                    && vp.All(p => RelativeTo(p.Item2, shift.Item1.Operands[0], p.Item2.Indices[1].Immediate)
                        && Unclobbered(shader, shift.Item1, p.Item1, shift.Item1.Operands[0])),
                    "Builtin multiview VP reads lost their original view/stride origin");
                var genuine = inputs.Where(i => i.SystemValue == InstanceId).ToArray();
                Require(genuine.Length == (target.BaseBuffer.HasValue ? 1 : 0), "Builtin multiview original object input differs");
                uint physical = genuine.Length == 1 ? genuine[0].Register : inputs.Max(i => i.Register) + 1;
                int layer = checked((int)outputs.Max(o => o.Register) + 1);
                var temps = shader.Instructions.Where(i => i.Opcode == DclTemps).ToArray();
                RequireValid(temps.Length == 1 && temps[0].Suffix.Length == 1, "Builtin multiview lacks its original temporary declaration");
                uint fresh = temps[0].Suffix[0]; RequireLimit(fresh < 4096 && physical < 32 && layer < 32, "Builtin multiview derivative exceeds register limits");
                var result = new List<Instruction>(); var changed = new HashSet<int>(); bool inserted = false;
                foreach (var instruction in shader.Instructions)
                {
                    if (instruction.Opcode == DclTemps)
                    { var words = instruction.Words.ToArray(); words[1]++; result.Add(DecodeOwnedInstruction(words)); changed.Add(instruction.Offset); continue; }
                    if (!inserted && !IsDeclaration(instruction.Opcode))
                    {
                        if (genuine.Length == 0) result.Add(NewInstruction(DclInputSgv, new[] { Register(Input, physical, true) }, new[] { InstanceId }));
                        result.Add(NewInstruction(DclOutputSiv, new[] { Register(Output, (uint)layer, true) }, new[] { RenderTargetArrayIndex }));
                        result.Add(NewInstruction(And, new[] { Lane(Temp, fresh, true, 0), Register(Input, physical, false), new[] { 0x4001u, 1u } }));
                        if (genuine.Length != 0) result.Add(NewInstruction(85, new[] { Lane(Temp, fresh, true, 1), Register(Input, physical, false), new[] { 0x4001u, 1u } }));
                        inserted = true;
                    }
                    if (instruction.Opcode == Ret) result.Add(NewInstruction(Mov, new[] { Register(Output, (uint)layer, true), Lane(Temp, fresh, false, 0) }));
                    bool edited = false;
                    var operands = instruction.Operands.Select((o, index) =>
                    {
                        if (!IsDeclaration(instruction.Opcode) && o.Kind == Cb && o.Indices[0].Immediate == viewRegister)
                        { edited = true; return Lane(Temp, fresh, false, 0); }
                        if (!IsDeclaration(instruction.Opcode) && genuine.Length != 0 && o.Kind == Input && o.Indices[0].Immediate == physical)
                        { Require(index >= DxbcStructuredControlFlow.DestinationCount(instruction.Opcode) && PlainScalar(o, Input, physical, 0), "Builtin object input has an unqualified read"); edited = true; return Lane(Temp, fresh, false, 1); }
                        return o.Words;
                    }).ToArray();
                    if (!edited) result.Add(instruction);
                    else
                    {
                        var words = new List<uint> { instruction.Words[0] & 0x80ffffffu };
                        foreach (var operand in operands) words.AddRange(operand); words.AddRange(instruction.Suffix);
                        words[0] |= (uint)words.Count << 24; result.Add(DecodeOwnedInstruction(words.ToArray())); changed.Add(instruction.Offset);
                    }
                }
                var capability = new byte[8]; WriteUInt32(capability, 0, 0x2000);
                var replaced = sections.Select(s => new Section(s.Tag, s.Tag == code.Tag ? EncodeShader(shader.Version, result)
                    : s.Tag == "ISGN" && genuine.Length == 0 ? AppendSignature(s.Data, "SV_InstanceID", InstanceId, (int)physical, 1)
                    : s.Tag == "OSGN" ? AppendSignature(s.Data, "SV_RenderTargetArrayIndex", RenderTargetArrayIndex, layer, 14)
                    : s.Tag == "SFI0" ? capability : s.Data)).ToList();
                if (flags == null) replaced.Add(new Section("SFI0", capability));
                var converted = SerializeContainer(replaced.ToArray()); var proof = D3D11Original2021Source.Preserve(converted, target);
                if (!proof.Success) return proof;
                return new StageConversionResult(converted, new StageConversionReport {
                    VersionToken = shader.Version, Stage = "Vertex", StereoInstancing = true,
                    OriginalInstructionCount = shader.Instructions.Length, UnchangedOriginalInstructionCount = shader.Instructions.Length - changed.Count,
                    ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(x => x).ToArray()), InsertedInstructionCount = result.Count - shader.Instructions.Length,
                    EyeInputRegister = (int)physical, EyeOutputRegister = layer, RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = true,
                    OriginalInputs = Array.AsReadOnly(proof.Report.OriginalInputs.Where(i => inputs.Any(s => s.Name == i.Semantic && s.Register == i.Register)).ToArray())
                }, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static bool PlainScalar(Operand o, int kind, uint register, int lane) => o.Kind == kind && o.Modifier == 0
            && o.Selection == 2 && o.Components == lane && o.Indices.Length != 0 && o.Indices[0].Relative == null && o.Indices[0].Immediate == register;
        private static bool ScalarDestination(Operand o) => (o.Kind == Temp || o.Kind == Output) && o.Selection == 0 && o.Modifier == 0
            && new[] { 1, 2, 4, 8 }.Contains(o.Components) && o.Indices.Length == 1 && o.Indices[0].Relative == null;
        private static int Component(Operand o) => o.Components == 1 ? 0 : o.Components == 2 ? 1 : o.Components == 4 ? 2 : 3;
        private static uint[] Lane(int kind, uint register, bool destination, int lane)
        { var words = Register(kind, register, destination); words[0] = words[0] & ~0xff0u | (uint)(destination ? 1 << lane : lane) << 4; return words; }
        private static Tuple<Instruction, Operand>[] Reads(Shader shader, int register) => shader.Instructions.Where(i => !IsDeclaration(i.Opcode))
            .SelectMany(i => i.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == Cb && o.Indices[0].Immediate == register).Select(o => Tuple.Create(i, o))).ToArray();
        private static bool RelativeTo(Operand o, Operand producer, uint row) => o.Indices.Length == 2 && o.Indices[1].Immediate == row
            && o.Indices[1].Relative != null && PlainScalar(o.Indices[1].Relative, Temp, producer.Indices[0].Immediate, Component(producer));
        private static bool Unclobbered(Shader shader, Instruction producer, Instruction read, Operand destination) => producer.Offset < read.Offset
            && !shader.Instructions.Where(i => i.Offset > producer.Offset && i.Offset < read.Offset)
                .SelectMany(i => i.Operands.Take(DxbcStructuredControlFlow.DestinationCount(i.Opcode)))
                .Any(o => o.Kind == Temp && o.Indices.Length == 1 && o.Indices[0].Immediate == destination.Indices[0].Immediate && (o.Components & destination.Components) != 0);
    }
}
