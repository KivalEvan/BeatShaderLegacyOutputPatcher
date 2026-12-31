using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Preserves the closed original camera-only SM4 fragment and adds same-eye camera addressing.</summary>
        /// <param name="program">Complete original fragment DXBC, copied immediately.</param>
        /// <param name="pairedVertex">Complete original paired vertex DXBC, copied and checked under unchanged Surface rules.</param>
        /// <param name="plan">Exact original fragment bindings qualified against original metadata/envelopes.</param>
        /// <returns>Caller-owned final bytes and instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, pairedVertex or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Only camera.xyz reads at source row4 move to added native cb2 or cb3/1056 row64+eye. Retain all original
        /// camera, time, material, ordinary Texture2D/cubemap, static declarations, sampling and arithmetic bytes.
        /// The caller preserves original selector links and complete native words, and proves same-eye camera/VP,
        /// native time where originally declared, material/resource precedence and OPTIONS3 layer delivery.
        /// No native values, defaults, camera/matrix reconstruction, producer or runtime admission are supplied.
        /// Calls share no mutable state. Do not mutate input arrays during their copies; returned arrays belong to the caller.
        /// </remarks>
        public static StageConversionResult ConvertCameraSurfaceFragment(byte[] program, byte[] pairedVertex,
            MonoToSpiCameraSurfaceFragmentPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (pairedVertex == null) throw new ArgumentNullException(nameof(pairedVertex));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteCameraSurfaceFragment((byte[])program.Clone(), (byte[])pairedVertex.Clone(), plan); }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult RewriteCameraSurfaceFragment(byte[] data, byte[] vertex, MonoToSpiCameraSurfaceFragmentPlan plan)
        {
            bool textured = plan.Kind == MonoToSpiCameraSurfaceKind.Inverted || plan.Kind == MonoToSpiCameraSurfaceKind.Cubemap;
            var masks = plan.Kind == MonoToSpiCameraSurfaceKind.Inverted
                ? new[] { new[] { 0, 0, 15, 15 }, new[] { 2, 0, 0, 0, 7, 0, 0, 0, 0 }, new[] { 7, 1, 7, 6, 3, 1, 3, 1 } }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Cubemap
                ? new[] { new[] { 0, 0, 15 }, new[] { 2, 0, 0, 0, 7, 0, 0, 0, 0 }, new[] { 7, 15 } }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Transparency
                ? new[] { new[] { 0, 0, 0, 0, 7, 0, 0, 0, 0 }, new[] { 7, 3 } }
                : new[] { new[] { 0, 0, 7, 1 }, new[] { 0, 0, 0, 0, 7, 0, 0, 0, 0 } };
            int[] prefixes = plan.Kind == MonoToSpiCameraSurfaceKind.Inverted ? new[] { 4, 5, 8 }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Cubemap ? new[] { 3, 5, 2 }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Transparency ? new[] { 5, 2 } : new[] { 4, 5 };
            var textures = textured ? new[] { new TextureSlot(0, 3), new TextureSlot(1, plan.Kind == MonoToSpiCameraSurfaceKind.Cubemap ? 6 : 3) } : new TextureSlot[0];
            int[] operations = plan.Kind == MonoToSpiCameraSurfaceKind.Inverted ? new[] { Add, 14, Dp3, 25, 47, Mad, 52, Mul, Rsq, 69 }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Cubemap ? new[] { Add, And, Dp3, 25, 29, 47, Mad, 52, Mov, Mul, 65, Rsq, 69 }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Transparency ? new[] { Add, Dp3, 25, 47, Mad, 52, Mov, Mul, Rsq }
                : new[] { Add, Dp3, 25, 47, 52, Mov, Mul, Rsq };
            var converted = ConvertClosedSurfaceFragment(data, vertex, plan.Buffers, masks, prefixes, textures,
                textured ? new[] { 0, 1 } : new int[0], operations, out var shader);
            if (!converted.Success) return converted;
            RequireClosedSurfaceInputs(data, vertex, false, textured, 0);
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var instruction in shader.Instructions)
                if (!IsDeclaration(instruction.Opcode) && instruction.Operands.Any(operand => operand.Kind == Cb
                    && operand.Indices[0].Immediate == plan.CameraBuffer && operand.Indices[1].Immediate == 4)) changed.Add(instruction.Offset);
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var current = DecodeShader(code.Data); uint temporary = current.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var lastBuffer = current.Instructions.Last(i => i.Opcode == DclCb);
            var declaration = lastBuffer.Words.ToArray(); declaration[0] |= 0x800;
            declaration[lastBuffer.Operands[0].Indices[0].WordOffset] = (uint)plan.StereoCameraBuffer;
            declaration[lastBuffer.Operands[0].Indices[1].WordOffset] = 66;
            var output = new List<Instruction>();
            foreach (var instruction in current.Instructions)
            {
                var words = new List<uint> { instruction.Words[0] }; bool edited = false;
                foreach (var operand in instruction.Operands)
                {
                    if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == plan.CameraBuffer && operand.Indices[1].Immediate == 4)
                    {
                        var address = operand.Words.ToList(); address[0] |= 3u << 25;
                        address[operand.Indices[0].WordOffset - operand.Start] = (uint)plan.StereoCameraBuffer;
                        address[operand.Indices[1].WordOffset - operand.Start] = 64;
                        address.AddRange(Register(Temp, temporary, false)); words.AddRange(address); edited = true;
                    }
                    else words.AddRange(operand.Words);
                }
                words.AddRange(instruction.Suffix);
                if (edited) words[0] = words[0] & 0x00ffffffu | (uint)words.Count << 24;
                output.Add(edited ? DecodeOwnedInstruction(words.ToArray()) : instruction);
                if (instruction == lastBuffer) output.Add(DecodeOwnedInstruction(declaration));
            }
            var bytes = SerializeContainer(sections.Select(section => section == code ? new Section(section.Tag, EncodeShader(current.Version, output)) : section).ToArray());
            converted.Report.InsertedInstructionCount++;
            converted.Report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(offset => offset).ToArray());
            converted.Report.UnchangedOriginalInstructionCount = shader.Instructions.Length - changed.Count;
            return FinishClosedSurfaceFragment(new StageConversionResult(bytes, converted.Report, new string[0]));
        }

        private static StageConversionResult ConvertClosedSurfaceFragment(byte[] data, byte[] vertex, IReadOnlyList<ConstantBufferSlot> buffers,
            int[][] masks, int[] prefixes, TextureSlot[] textures, int[] samplers, int[] operations, out Shader shader)
        {
            shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
            RequireValid(buffers.Count == masks.Length && buffers.All(buffer => buffer != null)
                && buffers.Select(buffer => buffer.Register).OrderBy(slot => slot).SequenceEqual(Enumerable.Range(0, masks.Length)),
                "Closed surface fragment requires complete distinct original slots");
            foreach (var buffer in buffers)
                Require(buffer.Rows == masks[buffer.Register].Length && buffer.ReadableMasks != null
                    && buffer.ReadableMasks.SequenceEqual(masks[buffer.Register]), "Closed surface fragment original lengths or masks differ");
            var vertexBuffers = new[] {
                new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(row => row < 4 ? 15 : row < 7 ? 7 : 0)),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 17 && row <= 20 ? 15 : 0)) };
            var vertexResult = ConvertSurface(vertex, new MonoToSpiSurfacePlan(1, vertexBuffers));
            if (!vertexResult.Success) return vertexResult;
            var vertexPlan = new ProgramRetargetingPlan(1, vertexBuffers, new TextureSlot[0], new int[0], new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var fragmentPlan = new ProgramRetargetingPlan(0, buffers, textures, samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vertexPlan, data, fragmentPlan);
            if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            Require(shader.Version == 0x40u && shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "Closed surface fragment requires SM4 and one terminal return");
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            foreach (var instruction in shader.Instructions)
            {
                int op = instruction.Opcode;
                if (op == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0 && operand.Indices[1].Immediate == prefixes[operand.Indices[0].Immediate],
                        "Closed surface fragment requires its exact static declaration prefixes");
                }
                if (op == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "Closed surface fragment requires original default samplers");
                if (IsDeclaration(op) || op == Ret) continue;
                Require(operations.Contains(op), "Unqualified closed surface fragment arithmetic/control");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(index => index.Relative == null), "Closed surface fragment source indices must be static");
                    if (operand.Kind != Cb) continue;
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified closed surface fragment component selection");
                        for (int lane = 0; lane < (op == Dp3 ? 3 : 4); lane++)
                            if (op == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                }
            }
            Require(buffers.All(buffer => Enumerable.Range(0, buffer.Rows).All(row =>
                (reads.TryGetValue(Tuple.Create((uint)buffer.Register, (uint)row), out int mask) ? mask : 0) == buffer.ReadableMasks[row])),
                "Closed surface fragment requires complete original compiled read closure");
            return D3D11ProgramRetargeter.Convert(data, fragmentPlan);
        }

        private static StageConversionResult FinishClosedSurfaceFragment(StageConversionResult converted)
        {
            var validation = D3D11ProgramValidator.Validate(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
            RequireValid(shader.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                "Closed surface final instruction evidence differs from final DXBC");
            return converted;
        }

        private static void RequireClosedSurfaceInputs(byte[] fragment, byte[] vertex, bool viewOnly, bool textured, uint semantic)
        {
            var vertexSignatures = ParseContainer(vertex); var pixelSignatures = ParseContainer(fragment);
            void Signature(Section[] sections, string tag, Tuple<string, uint, uint, int, int>[] expected)
            {
                var fields = DecodeSignature(sections.Single(section => section.Tag == tag).Data);
                Require(fields.Length == expected.Length && fields.Select((field, index) => field.Name == expected[index].Item1
                    && field.SemanticIndex == expected[index].Item2 && field.SystemValue == expected[index].Item3
                    && field.ComponentType == 3 && field.Register == index && field.Mask == expected[index].Item4
                    && field.UsedMask == expected[index].Item5).All(match => match), "Unqualified closed surface original signature: " + tag);
            }
            var position = Tuple.Create("POSITION", 0u, 0u, 15, viewOnly ? 7 : 15);
            var normal = Tuple.Create("NORMAL", 0u, 0u, 7, 7);
            Signature(vertexSignatures, "ISGN", viewOnly ? new[] { position, Tuple.Create("COLOR", 0u, 0u, 15, 0), normal }
                : textured ? new[] { position, normal, Tuple.Create("TEXCOORD", 0u, 0u, 3, 3) } : new[] { position, normal });
            var clip = Tuple.Create("SV_POSITION", 0u, Position, 15, 0);
            Signature(vertexSignatures, "OSGN", viewOnly ? new[] { clip, Tuple.Create("TEXCOORD", semantic, 0u, 15, 0) }
                : textured ? new[] { clip, Tuple.Create("TEXCOORD", 0u, 0u, 3, 12), Tuple.Create("TEXCOORD", 1u, 0u, 15, 0), Tuple.Create("TEXCOORD", 2u, 0u, 7, 8) }
                : new[] { clip, Tuple.Create("TEXCOORD", 0u, 0u, 15, 0), Tuple.Create("TEXCOORD", 1u, 0u, 7, 8) });
            Signature(pixelSignatures, "ISGN", viewOnly ? new[] { clip, Tuple.Create("TEXCOORD", semantic, 0u, 15, 7) }
                : textured ? new[] { clip, Tuple.Create("TEXCOORD", 0u, 0u, 3, 3), Tuple.Create("TEXCOORD", 1u, 0u, 15, 7), Tuple.Create("TEXCOORD", 2u, 0u, 7, 7) }
                : new[] { clip, Tuple.Create("TEXCOORD", 0u, 0u, 15, 7), Tuple.Create("TEXCOORD", 1u, 0u, 7, 7) });
            Signature(pixelSignatures, "OSGN", new[] { Tuple.Create("SV_Target", 0u, 0u, 15, 0) });
        }
    }
}
