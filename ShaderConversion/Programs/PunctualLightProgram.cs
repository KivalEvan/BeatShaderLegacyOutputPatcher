using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion
{
    internal static class PunctualLightProgram
    {
        private const int FirstMatrixRow = 39, AttenuationRow = 43;
        private const int Sample = 69, DiscardZero = 13, Divide = 14, LessThan = 49, Maximum = 52, Saturate = 0x2000;
        private const uint One = 0x3f800000, HalfMin = 0x38800000;
        private const int TemporaryRegisterLimit = 4096;

        // The retained shader still owns its material arithmetic and fixed-function state.
        // Change only the proved per-light inputs and attenuation sample results.

        internal static byte[] Adapt(byte[] unshadowed, OriginalSpiPipelineSourceLayout ps, int globals, int matrixRow,
            int lightBuffer, OriginalSpsSourceTexture first, OriginalSpsSourceTexture radial, bool rangeRelative,
            bool allowSm4Point = false, bool projectedSpot = false)
        {
            bool spot = radial != null;
            Check(ps != null && ps.Plan.Stage == 0 && globals != lightBuffer && matrixRow >= 0,
                "Punctual migration requires distinct material and light buffers");
            Check(first != null && first.BindingName == "_LightTexture0" && first.UnityDimension == 2 &&
                ps.Textures.Contains(first) && (!spot || radial.BindingName == "_LightTextureB0" &&
                radial.UnityDimension == 2 && ps.Textures.Contains(radial) && radial.Register != first.Register &&
                radial.SamplerRegister != first.SamplerRegister), "Punctual migration requires the original 2D cookie/range bindings");
            var declared = ps.Plan.Buffers.SingleOrDefault(buffer => buffer.Register == lightBuffer);
            Check(declared != null && declared.Rows > AttenuationRow &&
                declared.ReadableMasks.Skip(FirstMatrixRow).Take(5).All(mask => mask == 0),
                "Punctual private light rows already have a source owner");
            var material = ps.Buffers.SingleOrDefault(buffer => buffer.Register == globals && buffer.Layout.SourceBufferName == "$Globals");
            Check(material != null && matrixRow <= material.Layout.ByteSize / 16 - 4 &&
                material.Layout.Members.Count(member => member.Parameter.Semantic == "unity_WorldToLight" &&
                    member.Parameter.ByteOffset == matrixRow * 16 && member.Parameter.MatrixRows == 4 &&
                    member.Parameter.ComponentCount == 4 && member.Parameter.ArrayCount == 0 &&
                    member.Parameter.NumericType == UnityShaderNumericType.Float32) == 1,
                "Punctual migration requires one aligned Float32 world-to-light matrix");
            var source = DxbcOriginalPipelineFormat.Parse(unshadowed, 0);
            bool sm4 = allowSm4Point && !spot && rangeRelative && source.Shader.Version == 0x40u;
            Check(source.Shader.Version == 0x50u || sm4, "Unsupported original punctual pixel model");
            var instructions = source.Shader.Instructions;
            var samples = VerifyExpressions(source, globals, matrixRow, first, radial, ps.Plan.Textures, sm4);
            var lightDeclarations = instructions.Where(instruction => instruction.Opcode == DclCb &&
                instruction.Operands[0].Indices[0].Immediate == lightBuffer).ToArray();
            Check(lightDeclarations.Length == 1 && lightDeclarations[0].Operands[0].Indices[1].Immediate > AttenuationRow,
                "The private attenuation row is outside the D3D declaration");
            var tempDeclarations = instructions.Where(instruction => instruction.Opcode == DclTemps).ToArray();
            Check(tempDeclarations.Length == 1 && tempDeclarations[0].Words[1] < TemporaryRegisterLimit &&
                !instructions.Any(instruction => instruction.Opcode == DclIndexableTemp),
                "Punctual attenuation needs one additional ordinary SM5 temporary");
            var temporary = tempDeclarations[0];
            int scratch = checked((int)temporary.Words[1]);
            int[] matrixReads = new int[4];
            var output = new List<Instruction>(instructions.Length + (spot ? 14 : 8));
            // DrawRendererList filters by rendering layers, not each light volume.
            // Raw color, glow or alpha can survive a zero attenuation factor. Start
            // unlit for branches that skip the light, then test the final factor at
            // exit after all authored derivatives have been evaluated.
            var gate = instructions[samples.GateAt].Operands[0];
            int gateLane = spot ? SingleLane(gate.Components) : samples.ResultLane;
            Check(gate.Kind == Temp && gate.Selection == 0 && gate.Modifier == 0 && gateLane >= 0 && Reg(gate) >= 0,
                "Punctual lighting needs a scalar attenuation result");
            bool initialized = false;
            for (int at = 0; at < instructions.Length; ++at)
            {
                var instruction = instructions[at];
                if (!initialized && !DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode))
                {
                    output.Add(InstructionOf(Mov, Destination(scratch, 4), Literal(0)));
                    initialized = true;
                }
                if (instruction.Opcode == Ret)
                    output.Add(InstructionOf(DiscardZero, Scalar(Temp, scratch, 2)));
                if (at == samples.RadialAt)
                    EmitRadial(output, instruction, samples.RadialRegister, samples.RadialLane, samples.ResultLane, lightBuffer, scratch, rangeRelative, sm4);
                else if (at == samples.CookieAt && !projectedSpot)
                    EmitCone(output, instruction, samples.LocalRegister, lightBuffer, scratch);
                else if (instruction == temporary)
                    output.Add(DecodeInstruction(new[] { temporary.Words[0], (uint)scratch + 1u }));
                else if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode))
                    output.Add(instruction);
                else
                    output.Add(RelocateMatrix(instruction, ps.Plan.Textures, globals, matrixRow, lightBuffer, spot, matrixReads));
                if (at == samples.GateAt)
                    output.Add(InstructionOf(Mov, Destination(scratch, 4), Scalar(Temp, Reg(gate), gateLane)));
            }
            Check(matrixReads.All(count => count == 1), "Punctual migration needs precisely one source read for each matrix column");
            var result = SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, output)) : section).ToArray());
            var reread = DxbcOriginalPipelineFormat.Parse(result, 0);
            ShaderFields.RequirePreserved(reread.Shader.Instructions.Length == output.Count &&
                reread.Shader.Instructions.Zip(output, (actual, expected) => actual.Words.SequenceEqual(expected.Words)).All(equal => equal) &&
                reread.Sections.Length == source.Sections.Length && reread.Sections.Zip(source.Sections, (actual, expected) =>
                    actual.Tag == expected.Tag && (actual.Tag == "SHDR" || actual.Tag == "SHEX" || actual.Data.SequenceEqual(expected.Data))).All(equal => equal),
                "Punctual pixel instruction stream did not replay");
            return result;
        }

        private static Instruction RelocateMatrix(Instruction instruction, IReadOnlyList<TextureSlot> textures, int globals,
            int matrixRow, int lightBuffer, bool spot, int[] reads)
        {
            uint[] words = null;
            for (int position = 0; position < instruction.Operands.Length; ++position)
            {
                var top = instruction.Operands[position];
                foreach (var operand in top.Walk().Where(value => value.Kind == Cb))
                {
                    Check(operand.Indices.Length == 2 && operand.Indices[0].Relative == null,
                        "Punctual migration rejects relative buffer selection");
                    int slot = checked((int)operand.Indices[0].Immediate);
                    if (slot != globals && slot != lightBuffer) continue;
                    Check(ReferenceEquals(top, operand) && operand.Indices[1].Relative == null &&
                        position >= DxbcStructuredControlFlow.DestinationCount(instruction.Opcode),
                        "Punctual migration requires direct owned constant-buffer operands");
                    int row = checked((int)operand.Indices[1].Immediate);
                    if (slot == lightBuffer)
                    {
                        Check(row < FirstMatrixRow || row > AttenuationRow, "Source reads a private punctual row");
                        continue;
                    }
                    if (row < matrixRow || row >= matrixRow + 4) continue;
                    int column = row - matrixRow;
                    Check(D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, textures) == (spot ? 15 : 7),
                        "Punctual matrix column reads a different component mask");
                    ++reads[column];
                    if (words == null) words = (uint[])instruction.Words.Clone();
                    words[operand.Indices[0].WordOffset] = (uint)lightBuffer;
                    words[operand.Indices[1].WordOffset] = (uint)(FirstMatrixRow + column);
                }
            }
            return words == null ? instruction : DecodeInstruction(words);
        }

        private static void EmitRadial(List<Instruction> output, Instruction sample, int distanceRegister,
            int distanceLane, int resultLane, int lights, int scratch, bool rangeRelative, bool sm4)
        {
            var x = Scalar(Temp, scratch, 0);
            var y = Scalar(Temp, scratch, 1);
            var setX = Destination(scratch, 1);
            var setY = Destination(scratch, 2);
            var distanceSquared = Scalar(Temp, distanceRegister, distanceLane);
            var inverseRangeSquared = Scalar(Cb, lights, 0, AttenuationRow);
            if (rangeRelative)
            {
                // Built-in samples a clamped 1024-wide radial table at u = (distance / range)^2.
                // Map texel centers to [0,1], then evaluate saturate((1-u)/0.36)/(1+25u).
                // The last 20 percent of the radius fades to zero. No texture or per-light CPU work.
                const uint centerScale = 0x3f802008, centerBias = 0xba002008; // 1024/1023, -0.5/1023
                const uint fadeScale = 0x4031c71c, falloff = 0x41c80000; // 1/(1-0.8^2), 25
                output.Add(InstructionOf(Mul, setX, distanceSquared, inverseRangeSquared));
                output.Add(InstructionOf(Mad | Saturate, setX, x, Literal(centerScale), Literal(centerBias)));
                output.Add(InstructionOf(Mad | Saturate, setY, Negate(x), Literal(fadeScale), Literal(fadeScale)));
                output.Add(InstructionOf(Mad, setX, x, Literal(falloff), Literal(One)));
            }
            else
            {
                // URP clamps squared distance before both the reciprocal and its smooth range term.
                output.Add(InstructionOf(Maximum, setX, distanceSquared, Literal(HalfMin)));
                output.Add(InstructionOf(Mul, setY, x, inverseRangeSquared));
                output.Add(InstructionOf(Mad | Saturate, setY, Negate(y), y, Literal(One)));
                output.Add(InstructionOf(Mul, setY, y, y));
            }
            output.Add(sm4 ? InstructionOf(Divide, setX, Literal(One), x)
                : InstructionOf(DxbcStructuredParticleFormat.Rcp, setX, x));
            var destination = sample.Operands[0].Components == 1 << resultLane
                ? sample.Operands[0].Words : Destination(Reg(sample.Operands[0]), 1 << resultLane);
            output.Add(InstructionOf(Mul, destination, x, y));
        }

        private static void EmitCone(List<Instruction> output, Instruction sample, int local, int lights, int scratch)
        {
            var x = Scalar(Temp, scratch, 0);
            var setX = Destination(scratch, 1);
            var localXYZ = new[] { 0x00100246u, (uint)local };
            output.Add(InstructionOf(Dp3, setX, localXYZ, localXYZ));
            output.Add(InstructionOf(Maximum, setX, x, Literal(HalfMin)));
            output.Add(InstructionOf(Rsq, setX, x));
            output.Add(InstructionOf(Mul, setX, Scalar(Temp, local, 2), x));
            output.Add(InstructionOf(Mad | Saturate, setX, x, Scalar(Cb, lights, 1, AttenuationRow), Scalar(Cb, lights, 2, AttenuationRow)));
            output.Add(InstructionOf(Mul, sample.Operands[0].Words, x, x));
        }

        private static uint[] Destination(int register, int mask) => new[] { 0x00100002u | (uint)mask << 4, (uint)register };
        private static uint[] Scalar(int kind, int register, int lane, int row = 0) => kind == Cb
            ? new[] { 0x0020800au | (uint)lane << 4, (uint)register, (uint)row }
            : new[] { 0x0010000au | (uint)lane << 4, (uint)register };
        private static uint[] Negate(uint[] words) => new[] { words[0] | 0x80000000u, 65u, words[1] };
        private static uint[] Literal(uint bits) => new[] { 0x4001u, bits };
        private static Instruction InstructionOf(int opcode, params uint[][] operands)
        {
            uint token = (uint)opcode | (uint)(1 + operands.Sum(operand => operand.Length)) << 24;
            return DecodeInstruction(new[] { token }.Concat(operands.SelectMany(operand => operand)).ToArray());
        }

        private static (int RadialAt, int RadialRegister, int RadialLane, int ResultLane, int CookieAt, int LocalRegister, int GateAt) VerifyExpressions(
            DxbcOriginalPipelineFormat.Decoded decoded, int globals, int matrixRow, OriginalSpsSourceTexture first,
            OriginalSpsSourceTexture radial, IReadOnlyList<TextureSlot> textures, bool sm4)
        {
            bool spot = radial != null;
            var code = decoded.Shader.Instructions;
            var flow = DxbcStructuredControlFlow.Create(decoded.Shader);
            var predecessors = Enumerable.Range(0, code.Length).Select(_ => new List<int>()).ToArray();
            for (int at = 0; at < code.Length; ++at)
                foreach (int next in flow.Successors[at])
                    if (next < code.Length) predecessors[next].Add(at);
            int radialAt = FindSample(spot ? radial : first, 0, out int resultLane);
            var radialSource = code[radialAt].Operands[1];
            var radius = Origin(radialSource, 0, radialAt);
            Check(radius == Origin(radialSource, 1, radialAt) && IsPlain(code[radius.At], Dp3),
                "Radial sample does not replicate its DP3");
            var radiusArgs = code[radius.At].Operands;
            int matrixAddAt = Origin(radiusArgs[1], 0, radius.At).At;
            for (int input = 1; input <= 2; ++input)
                for (int lane = 0; lane < 3; ++lane)
                    CheckMatrixOrigin(radiusArgs[input], lane, radius.At, lane);
            var add = code[matrixAddAt];
            Check(IsPlain(add, Add) && IsColumn(add.Operands[2], 3), "Native matrix is missing its affine fourth column");
            int accumulator = Reg(add.Operands[0]), coord = -1;
            int matrixYAt = -1, matrixXAt = -1, matrixZAt = -1;
            for (int lane = 0; lane < (spot ? 4 : 3); ++lane)
            {
                var mulZ = Origin(add.Operands[1], lane, matrixAddAt);
                Check(mulZ.Lane == lane && IsPlain(code[mulZ.At], Mad), "Matrix Z term is not a direct MAD");
                var z = code[mulZ.At].Operands;
                var mulX = Origin(z[3], lane, mulZ.At);
                Check(mulX.Lane == lane && IsPlain(code[mulX.At], Mad), "Matrix X term is not a direct MAD");
                var x = code[mulX.At].Operands;
                var mulY = Origin(x[3], lane, mulX.At);
                Check(mulY.Lane == lane && IsPlain(code[mulY.At], Mul), "Matrix Y term is not a direct MUL");
                var y = code[mulY.At].Operands;
                if (coord < 0) coord = Reg(y[1]);
                if (!spot)
                {
                    if (lane == 0) (matrixYAt, matrixXAt, matrixZAt) = (mulY.At, mulX.At, mulZ.At);
                    Check((mulY.At, mulX.At, mulZ.At) == (matrixYAt, matrixXAt, matrixZAt),
                        "Point matrix lanes use different accumulation instructions");
                }
                Check(IsColumn(z[1], 2) && IsColumn(x[1], 0) && IsColumn(y[2], 1) &&
                    Lane(add.Operands[2], lane) == lane && Lane(z[1], lane) == lane &&
                    Lane(x[1], lane) == lane && Lane(y[2], lane) == lane &&
                    IsCoordinate(z[2], lane, 2) && IsCoordinate(x[2], lane, 0) && IsCoordinate(y[1], lane, 1) &&
                    Reg(z[0]) == accumulator && Reg(x[0]) == accumulator && Reg(y[0]) == accumulator,
                    "Matrix does not consume one unmodified xyz interpolator and all column lanes");
            }
            Check(decoded.Inputs.Count(signature => signature.Register == coord && signature.Name == "TEXCOORD" &&
                signature.SystemValue == 0 && signature.ComponentType == 3 && (signature.Mask & 7) == 7) == 1,
                "Matrix lacks one Float32 TEXCOORD.xyz source");
            Check(flow.EnclosingLoops[radialAt] < 0, "Punctual attenuation is evaluated inside a loop");
            if (!spot)
            {
                // The host supplies unscaled matrix columns. The radial replacement applies the range scale,
                // so each changed value must be private to that expression until its lanes are overwritten.
                RequirePointUse(matrixYAt, matrixXAt, 3);
                RequirePointUse(matrixXAt, matrixZAt, 3);
                RequirePointUse(matrixZAt, matrixAddAt, 1);
                RequirePointUse(matrixAddAt, radius.At, 1, 2);
                RequirePointUse(radius.At, radialAt, 1);
                return (radialAt, Reg(radialSource), Lane(radialSource, 0), resultLane, -1, -1, radialAt);
            }
            int cookieAt = FindSample(first, 3, out _);
            for (int lane = 0; lane < 3; ++lane)
                Check(Definition(accumulator, lane, cookieAt) == (matrixAddAt, lane),
                    "Spot cookie would read overwritten matrix coordinates");
            var cookie = code[cookieAt].Operands;
            for (int lane = 0; lane < 2; ++lane)
            {
                var uv = Origin(cookie[1], lane, cookieAt);
                var uvAdd = code[uv.At];
                Check(uvAdd.Words[0] == 0x0a000000u && Literal(uvAdd.Operands[2], uv.Lane, 0x3f000000), "Spot cookie lacks exact 0.5 bias");
                var fraction = Origin(uvAdd.Operands[1], uv.Lane, uv.At);
                var div = code[fraction.At];
                Check(div.Opcode == Divide, "Spot cookie lacks projective DIV");
                CheckMatrixOrigin(div.Operands[1], fraction.Lane, fraction.At, lane);
                CheckMatrixOrigin(div.Operands[2], fraction.Lane, fraction.At, 3);
            }
            int cookieLane = SingleLane(cookie[0].Components);
            Check(cookieLane != -1, "Spot cookie lacks a single alpha result");
            int firstProduct = NextMatch(cookieAt, i => IsPlain(code[i], Mul) &&
                code[i].Operands.Skip(1).Any(operand => DirectTemp(operand, Reg(cookie[0]), cookieLane)));
            var prod = code[firstProduct].Operands;
            int scalar = SingleLane(prod[0].Components);
            var gateOperands = prod.Skip(1).Where(operand => !DirectTemp(operand, Reg(cookie[0]), cookieLane)).ToArray();
            Check(scalar >= 0 && gateOperands.Length == 1, "Spot cookie lacks one scalar gate product");
            var gate = Origin(gateOperands[0], scalar, firstProduct);
            var and = code[gate.At];
            Check(IsPlain(and, And) && Literal(and.Operands[2], gate.Lane, 0x3f800000), "Spot gate lacks exact Bool-to-Float AND");
            var zCondition = Origin(and.Operands[1], gate.Lane, gate.At);
            var lt = code[zCondition.At];
            Check(IsPlain(lt, LessThan) && Literal(lt.Operands[1], zCondition.Lane, 0), "Spot gate lacks exact positive-z comparison");
            CheckMatrixOrigin(lt.Operands[2], zCondition.Lane, zCondition.At, 2);
            var radialResult = code[radialAt].Operands[0];
            int gateAt = NextMatch(radialAt, i => IsPlain(code[i], Mul) &&
                code[i].Operands.Skip(1).Any(operand => DirectTemp(operand, Reg(radialResult), SingleLane(radialResult.Components))) &&
                code[i].Operands.Skip(1).Any(operand => DirectTemp(operand, Reg(prod[0]), scalar)));
            return (radialAt, Reg(radialSource), Lane(radialSource, 0), resultLane, cookieAt, accumulator, gateAt);

            int FindSample(OriginalSpsSourceTexture texture, int component, out int lane)
            {
                var candidates = Enumerable.Range(0, code.Length).Where(at => !DxbcOriginalPipelineFormat.IsDeclaration(code[at].Opcode)
                    && code[at].Operands.Any(o => o.Kind == Resource && Reg(o) == texture.Register)).ToArray();
                Check(candidates.Length == 1, "Texture should have exactly one executable reference");
                int at = candidates[0];
                var instruction = code[at];
                var a = instruction.Operands;
                Check(instruction.Opcode == Sample && (instruction.Words[0] & 0x00fff800u) == 0 &&
                    a.Length == 4 && a[0].Kind == Temp && a[0].Selection == 0 && a[0].Modifier == 0 &&
                    a[2].Selection == 1 && a[2].Modifier == 0 && a[3].Kind == Sampler && a[3].Modifier == 0 && Reg(a[3]) == texture.SamplerRegister &&
                    ((instruction.Words[0] & 0x80000000u) == 0 || a[0].Start == 3),
                    "Native light resource is not an ordinary SAMPLE with its own sampler");
                lane = SingleLane(a[0].Components);
                if (lane == -1 && sm4 && !spot && a[0].Components == 15 && a[2].Components == 0xe4)
                {
                    // Older compilers can write RGBA even when only the radial red result escapes.
                    D3D11CurrentUrpForwardAdapter.DeadUntilWritten(code, flow, at + 1, Reg(a[0]), 14, textures);
                    lane = 0;
                }
                Check(lane != -1 && Lane(a[2], lane) == component, "Native sample does not return its exact scalar channel");
                return at;
            }
            void RequirePointUse(int producerAt, int consumerAt, int consumerOperand, int otherConsumerOperand = -1)
            {
                var destination = code[producerAt].Operands[0];
                int register = Reg(destination);
                var visited = new HashSet<int>();
                var work = new Stack<int>();
                for (int lane = 0; lane < 4; ++lane)
                {
                    int mask = 1 << lane;
                    if ((destination.Components & mask) == 0) continue;
                    visited.Clear();
                    work.Push(producerAt + 1);
                    while (work.Count != 0)
                    {
                        int at = work.Pop();
                        if (at == code.Length || !visited.Add(at)) continue;
                        var instruction = code[at];
                        var operands = instruction.Operands;
                        int destinations = DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)
                            ? operands.Length : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                        bool overwritten = false;
                        for (int pos = 0; pos < operands.Length; ++pos)
                        {
                            var operand = operands[pos];
                            bool sameRegister = operand.Kind == Temp && Reg(operand) == register;
                            if (pos < destinations)
                                overwritten |= sameRegister && operand.Selection == 0 && (operand.Components & mask) != 0;
                            else if (sameRegister && (at != consumerAt || pos != consumerOperand && pos != otherConsumerOperand))
                                Check((D3D11OriginalSpiPipelineSource.ReadMask(instruction, pos, textures) & mask) == 0,
                                    "Point light coordinates or radius have an additional consumer");
                            Check(operand.Walk().Skip(1).All(nested => nested.Kind != Temp || Reg(nested) != register ||
                                nested.Selection == 2 && nested.Components != lane),
                                "Point light coordinates or radius feed an indirect operand");
                        }
                        if (!overwritten)
                            foreach (int next in flow.Successors[at]) work.Push(next);
                    }
                }
            }
            void CheckMatrixOrigin(Operand operand, int operandLane, int before, int matrixLane)
            {
                var origin = Origin(operand, operandLane, before);
                Check(origin == (matrixAddAt, matrixLane), "Light texture coordinate does not follow exact matrix result");
            }
            bool IsColumn(Operand o, int column) => o.Kind == Cb && o.Modifier == 0 &&
                o.Indices.Length == 2 && o.Indices.All(index => index.Relative == null) &&
                o.Indices[0].Immediate == globals && o.Indices[1].Immediate == matrixRow + column;
            bool IsCoordinate(Operand o, int logicalLane, int xyz) =>
                o.Kind == Input && o.Modifier == 0 && Reg(o) == coord && Lane(o, logicalLane) == xyz;
            (int At, int Lane) Origin(Operand o, int lane, int before)
            {
                Check(o.Kind == Temp && o.Modifier == 0 && Reg(o) >= 0, "Scoped light expression expected a direct temporary source");
                return Definition(Reg(o), Lane(o, lane), before);
            }
            (int At, int Lane) Definition(int reg, int physicalLane, int before)
            {
                if (sm4)
                {
                    // The proxy-occlusion branch may join between local coordinates and the radial DP3.
                    // Every incoming acyclic path must reach the same dominating component write.
                    int definition = -1;
                    var work = new Stack<int>();
                    var visited = new HashSet<int>();
                    work.Push(before);
                    while (work.Count != 0)
                    {
                        int at = work.Pop();
                        if (!visited.Add(at)) continue;
                        Check(predecessors[at].Count != 0, "Light expression has an undefined path");
                        foreach (int previous in predecessors[at])
                        {
                            Check(previous < at, "Light expression crosses a loop");
                            if (!Writes(code[previous])) { work.Push(previous); continue; }
                            Check(definition == -1 || definition == previous, "Light expression has more than one incoming producer");
                            definition = previous;
                        }
                    }
                    Check(definition >= 0, "Light expression has no dominating producer");
                    return (definition, physicalLane);
                }
                while (before > 0 && predecessors[before].Count == 1 && predecessors[before][0] == before - 1 &&
                    flow.Successors[before - 1].Length == 1)
                {
                    var instruction = code[--before];
                    if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) break;
                    if (Writes(instruction)) return (before, physicalLane);
                }
                ShaderFields.Require(false, "Light expression producer was outside the exact straight-line block");
                return default;

                bool Writes(Instruction instruction) => !DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)
                    && instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode))
                        .Any(dst => dst.Kind == Temp && Reg(dst) == reg && (dst.Components & (1 << physicalLane)) != 0);
            }
            int NextMatch(int at, Func<int, bool> match)
            {
                // The author variants put both scalar attenuation multiplies immediately after their samples.
                int next = at + 1;
                Check(next < code.Length && predecessors[next].SequenceEqual(new[] {at}) &&
                    flow.Successors[at].Length == 1 && match(next), "Spot attenuation sample does not feed its immediate scalar product");
                return next;
            }
        }

        private static bool IsPlain(Instruction instruction, int opcode) =>
            instruction.Opcode == opcode && (instruction.Words[0] & 0x80fff800u) == 0;
        private static bool DirectTemp(Operand o, int register, int lane) =>
            o.Kind == Temp && o.Modifier == 0 && o.Selection == 2 && Reg(o) == register && o.Components == lane;
        private static int Reg(Operand o) =>
            o.Indices.Length == 1 && o.Indices[0].Relative == null ? checked((int)o.Indices[0].Immediate) : -1;
        private static int Lane(Operand o, int lane) =>
            o.Selection == 1 ? (o.Components >> (2*lane)) & 3 : o.Selection == 2 ? o.Components : lane;
        private static bool Literal(Operand o, int lane, uint bits) =>
            o.Kind == Immediate32 && o.Modifier == 0 && o.Literals[o.Literals.Length == 1 ? 0 : Lane(o, lane)] == bits;
        private static int SingleLane(int mask) => mask switch { 1 => 0, 2 => 1, 4 => 2, 8 => 3, _ => -1 };
        private static void Check(bool condition, string reason)
        {
            ShaderFields.Require(condition, reason);
        }
    }
}
