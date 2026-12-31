using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Retargets the bounded original camera/object/VP vertex layout while preserving all arithmetic and outputs.</summary>
        /// <param name="program">Complete original SM4 vertex DXBC, copied before validation and not retained.</param>
        /// <param name="fragmentProgram">Original paired SM4 fragment DXBC; copied for structural and signature-link validation.</param>
        /// <param name="plan">Immutable bindings independently proved against original metadata and envelope.</param>
        /// <returns>Caller-owned SPI bytes and original-instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, fragment program or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Static MOV/MUL/MAD/ADD/DP3/RSQ arithmetic and exact source reads are required. cb1/176 and cb0/144 remain
        /// declared unchanged; original camera.xyz reads move from cb0 row4 to cb2 row64+eye. cb2 becomes the native
        /// 1056-byte UnityStereoViewBuffer, with VP rows32..35+4*eye. Offsets use sixteen-byte rows. The otherwise
        /// unconsumed camera-derived output is retained. No camera derivation, inverse reconstruction or dead-output
        /// pruning occurs. Native equivalent camera/VP values, per-eye alignment, source buffer words/padding/lifetime,
        /// paired-eye selection, instance parity and OPTIONS3 layer delivery remain unfulfilled caller obligations.
        /// Preserve original MONO variants and append separate SPI variants. Calls share no mutable state.
        /// </remarks>
        public static StageConversionResult ConvertLitGlow(byte[] program, byte[] fragmentProgram, MonoToSpiLitGlowVertexPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (fragmentProgram == null) throw new ArgumentNullException(nameof(fragmentProgram));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteLitGlow((byte[])program.Clone(), (byte[])fragmentProgram.Clone(), plan); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult RewriteLitGlow(byte[] data, byte[] fragment, MonoToSpiLitGlowVertexPlan plan)
        {
            int[] sizes = { 9, 11, 23 }, prefixes = { 5, 7, 21 };
            RequireValid(plan.Buffers.Count == 3 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(new[] { 0, 1, 2 }),
                "Lit Glow MONO requires its complete distinct source slots");
            foreach (var b in plan.Buffers)
            {
                Require(b.Rows == sizes[b.Register], "Unsupported Lit Glow source buffer size");
                var masks = Enumerable.Range(0, b.Rows).Select(r => b.Register == 0 ? (r == 4 ? 7 : 0)
                    : b.Register == 1 ? (r < 4 ? 15 : r < 7 ? 7 : 0) : r >= 17 && r <= 20 ? 15 : 0);
                RequireValid(b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(masks),
                    "Lit Glow masks must match the exact observed camera, object, inverse and VP fields");
            }
            var stagePlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;
            var sections = ParseContainer(data); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == 0x10040 && DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data).All(s => s.SystemValue == 0),
                "Lit Glow MONO requires SM4 vertex input without draw-generated semantics");
            var pixelValidation = D3D11ProgramValidator.Validate(fragment);
            if (!pixelValidation.Success) return new StageConversionResult(null, null, pixelValidation.Diagnostics.ToArray(), pixelValidation.RejectionKind);
            var pixelSections = ParseContainer(fragment);
            Require(DecodeShader(DxbcProgramModel.ShaderSection(pixelSections).Data).Version == 0x40, "Lit Glow MONO requires a paired SM4 fragment");
            var producer = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            var consumer = DecodeSignature(pixelSections.Single(s => s.Tag == "ISGN").Data);
            foreach (var input in consumer)
            {
                var matches = producer.Where(s => s.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == input.SemanticIndex).ToArray();
                Require(matches.Length == 1 && matches[0].SystemValue == input.SystemValue && matches[0].ComponentType == input.ComponentType
                    && matches[0].Mask == input.Mask && (input.UsedMask & matches[0].UsedMask) == 0,
                    "Lit Glow fragment signature requires its complete original vertex producer");
            }
            Require(shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "Lit Glow MONO requires one terminal return");
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var o = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0 && o.Indices[1].Immediate == prefixes[o.Indices[0].Immediate],
                        "Lit Glow source declarations must retain their exact static prefixes");
                    if (o.Indices[0].Immediate == 2) changed.Add(instruction.Offset);
                }
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                int op = instruction.Opcode;
                Require(op == Mov || op == Mul || op == Mad || op == Add || op == Dp3 || op == 68,
                    "Unsupported Lit Glow source arithmetic or control flow");
                foreach (var o in instruction.Operands)
                {
                    Require(o.Indices.All(i => i.Relative == null), "Lit Glow source indices must be static");
                    if (o.Kind != Cb) continue;
                    int mask = o.Selection == 2 ? 1 << o.Components : 0;
                    if (o.Selection != 2)
                    {
                        Require(o.Selection == 1, "Unsupported Lit Glow source component selection");
                        for (int lane = 0; lane < (op == Dp3 ? 3 : 4); lane++)
                            if (op == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (o.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(o.Indices[0].Immediate, o.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                    if (key.Item1 == 0 || key.Item1 == 2) changed.Add(instruction.Offset);
                }
            }
            Require(plan.Buffers.All(b => Enumerable.Range(0, b.Rows).All(r =>
                (reads.TryGetValue(Tuple.Create((uint)b.Register, (uint)r), out int mask) ? mask : 0) == b.ReadableMasks[r])),
                "Lit Glow MONO requires complete observed camera, object, inverse and VP reads");
            converted = RewriteMatrixAddresses(converted, 2, false, shader.Instructions.Length, changed);
            return RewriteLitGlowCamera(converted);
        }

        private static StageConversionResult RewriteLitGlowCamera(StageConversionResult converted)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); var temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var output = new List<Instruction>();
            foreach (var instruction in shader.Instructions)
            {
                var words = new List<uint> { instruction.Words[0] }; bool edited = false;
                foreach (var operand in instruction.Operands)
                {
                    if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == 0)
                    {
                        var address = operand.Words.ToList(); address[0] |= 3u << 25;
                        address[operand.Indices[0].WordOffset - operand.Start] = 2;
                        address[operand.Indices[1].WordOffset - operand.Start] = 64;
                        address.AddRange(Register(Temp, temporary, false)); words.AddRange(address); edited = true;
                    }
                    else words.AddRange(operand.Words);
                }
                words.AddRange(instruction.Suffix);
                if (edited) words[0] = words[0] & 0x00ffffffu | (uint)words.Count << 24;
                output.Add(edited ? DecodeOwnedInstruction(words.ToArray()) : instruction);
            }
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());
            var validation = D3D11ProgramValidator.Validate(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            RequireValid(output.Count == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount,
                "Lit Glow final instruction count differs from its report");
            return new StageConversionResult(bytes, converted.Report, new string[0]);
        }
    }
}
