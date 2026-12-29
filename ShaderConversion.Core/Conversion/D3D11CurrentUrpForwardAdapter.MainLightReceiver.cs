using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // Only the hard, single-cascade _MAIN_LIGHT_SHADOWS variant. The caller owns
        // the Unity bindings, the no-LPPV/realtime premises, VerifyWorldLink for each
        // paired vertex program and the usual current-light/stereo relocations.
        internal static Result AdaptMainLightReceiver(byte[] original, OriginalSpiPipelineStagePlan plan,
            Addresses a, int matrixRow, int paramsRow, int bufferRows)
            => Adapt(original, plan, a, new MainLightReceiver(matrixRow, paramsRow, bufferRows));

        private sealed class MainLightReceiver
        {
            private const int DclResource = 88, DclSampler = 90, ComparisonSampler = 1 << 11;
            private const int Texture2D = 3, Texture2DArray = 8, SampleCmpLevelZero = 71, LessThan = 49;
            private const int Xyzx = 36, Xyxx = 4;
            private readonly int matrixRow, paramsRow, bufferRows;

            internal MainLightReceiver(int matrixRow, int paramsRow, int bufferRows)
            {
                Require(bufferRows >= 5 && bufferRows <= 4096 && matrixRow >= 0 && matrixRow <= bufferRows - 4
                    && paramsRow >= 0 && paramsRow < bufferRows && (paramsRow < matrixRow || paramsRow >= matrixRow + 4),
                    "Main-light receiver requires disjoint matrix and shadow parameters in the same buffer");
                this.matrixRow = matrixRow;
                this.paramsRow = paramsRow;
                this.bufferRows = bufferRows;
            }

            internal static int Verify(Shader shader, OriginalSpiPipelineStagePlan plan, Addresses a,
                int sampleIndex, int selector, Operand baked, FadeBlock fade, int screen, DxbcStructuredControlFlow flow)
            {
                var code = shader.Instructions;
                var sample = code[sampleIndex];
                Require(shader.Version == 0x50 && plan.Textures.Any(t => t.Register == a.ShadowTexture && t.Dimension == Texture2DArray)
                    && plan.Buffers.Any(b => b.Register == a.Shadows && b.Rows == 26)
                    && a.Shadows != a.ColorBuffer && a.Shadows != a.LightBuffer && a.Shadows != a.Volume
                    && a.Shadows != plan.StereoBuffer && a.Shadows < BindableConstantBufferCount
                    && a.ShadowTexture != a.VolumeTexture && a.SelectorBuffer == a.LightBuffer && a.SelectorRow != a.LightRow,
                    "Main-light receiver requires an isolated original SM5 screen-shadow bank and array texture");
                Require(ScalarDestination(sample.Operands[0]) && sample.Operands[2].Modifier == 0
                    && sample.Operands[3].Words[0] == 0x00106000u && DxbcSampleExtensions.OperandStart(sample.Words, 69) <= 3,
                    "Main-light receiver requires one plain red-channel SAMPLE without offsets");
                // The disabled-proxy proof establishes ones at the selector DP4_SAT.
                // Require that exact scalar to reach the baked side of this lerp.
                var selected = code[selector].Operands[0];
                Require(ScalarDestination(selected) && Register(selected) == Register(baked)
                    && selected.Components == 1 << baked.Components && selector < sampleIndex,
                    "Main-light receiver baked attenuation is not the proved selector result");
                for (int at = selector + 1; at < sampleIndex; at++)
                {
                    var instruction = code[at];
                    Require((instruction.Opcode == Divide || instruction.Opcode == UnsignedToFloat)
                        && Direct(instruction.Operands[0], Temp) && instruction.Operands[0].Selection == 0
                        && (Register(instruction.Operands[0]) != Register(baked)
                            || (instruction.Operands[0].Components & selected.Components) == 0),
                        "Main-light receiver selector is not preserved through screen-coordinate setup");
                }
                for (int lane = 0; lane < 3; lane++)
                    RequirePerspective(code, fade.WorldInputs[lane], fade.WorldLanes[lane]);
                RequirePerspective(code, screen, 0);
                RequirePerspective(code, screen, 1);
                RequirePerspective(code, screen, 3);

                // Only the final attenuation may escape the lerp. Follow each intermediate
                // through control-flow joins, including reads by an overwriting instruction.
                var difference = code[sampleIndex + 1].Operands;
                var lerp = code[sampleIndex + 2].Operands;
                void Exclusive(int at, Operand use, Operand other = null)
                {
                    var dst = code[at].Operands[0];
                    DeadUntilWritten(code, flow, at + 1, Register(dst), dst.Components, plan.Textures, use, other);
                }
                Exclusive(fade.End, lerp[1]);
                Exclusive(selector, baked);
                Exclusive(sampleIndex, difference[1] == baked ? difference[2] : difference[1], lerp[3]);
                Exclusive(sampleIndex + 1, lerp[2]);
                int buffers = 0, resources = 0, samplers = 0, temps = -1;
                foreach (var instruction in shader.Instructions)
                {
                    Require(instruction.Opcode != DclIndexableTemp, "Main-light receiver excludes indexable temporary banks");
                    var words = instruction.Words;
                    if (instruction.Opcode == DclTemps)
                    {
                        Require(temps == -1 && words[1] > 0 && words[1] < 4096,
                            "Main-light receiver needs one free temporary register");
                        temps = (int)words[1];
                    }
                    else if (instruction.Opcode == DclCb && Register(instruction.Operands[0]) == a.Shadows)
                    {
                        Require(words[0] == (4u << 24 | DclCb) && words[1] == 0x00208e46u && words[3] == 26,
                            "Main-light receiver lost its original immediate shadow buffer");
                        ++buffers;
                    }
                    else if (instruction.Opcode == DclResource && Register(instruction.Operands[0]) == a.ShadowTexture)
                    {
                        Require(words[0] == (4u << 24 | Texture2DArray << 11 | DclResource)
                            && words[1] == 0x00107000u && words[3] == 0x5555,
                            "Main-light receiver requires the original float Texture2DArray");
                        ++resources;
                    }
                    else if (instruction.Opcode == DclSampler && Register(instruction.Operands[0]) == a.ShadowSampler)
                    {
                        Require(words[0] == (3u << 24 | DclSampler) && words[1] == 0x00106000u,
                            "Main-light receiver requires the original default sampler");
                        ++samplers;
                    }
                    else if (!IsDeclaration(instruction.Opcode))
                    {
                        foreach (var root in instruction.Operands)
                        foreach (var operand in root.Walk())
                        {
                            if (operand.Kind == Sampler)
                                Require(Direct(operand, Sampler) && (Register(operand) != a.ShadowSampler || operand == sample.Operands[3]),
                                    "Main-light receiver cannot convert a shared sampler");
                            if (operand.Kind == Temp)
                                Require(Direct(operand, Temp) && Register(operand) < temps,
                                    "Main-light receiver cannot reserve a temporary with indirect or undeclared uses");
                        }
                    }
                }
                Require(temps > 0 && buffers == 1 && resources == 1 && samplers == 1,
                    "Main-light receiver lost its unique shadow declarations");
                return temps;
            }

            private static void RequirePerspective(Instruction[] code, int register, int lane)
            {
                const int inputPs = 98, linear = 2;
                int matches = 0;
                foreach (var instruction in code)
                {
                    if (instruction.Opcode < inputPs || instruction.Opcode > 100) continue;
                    var input = instruction.Operands[0];
                    if (!Direct(input, Input) || Register(input) != register || (input.Components & 1 << lane) == 0) continue;
                    Require(instruction.Words[0] == (3u << 24 | linear << 11 | inputPs) && input.Selection == 0,
                        "Main-light receiver needs perspective-linear world and screen inputs");
                    ++matches;
                }
                Require(matches == 1, "Main-light receiver lacks a unique interpolated input declaration");
            }

            // The caller verifies the mesh supplies POSITION.w = 1, the same convention
            // the compiler uses implicitly in the raster path and explicitly in the varying.
            internal static void VerifyProjection(DxbcOriginalPipelineFormat.Decoded vs, SignatureElement[] inputs,
                Result result, FadeDefinitions d, FadeExpression physical, int position, int draw, int stereo, int camera)
            {
                var code = vs.Shader.Instructions;
                int end = code.Length - 1;
                Require(stereo >= 0 && camera >= 0 && draw != stereo && draw != camera && stereo != camera
                    && vs.Shader.Version == 0x10050, "Main-light receiver needs the original vertex stereo and projection banks");
                for (int at = 0; at < end; at++)
                {
                    var op = code[at];
                    if (IsDeclaration(op.Opcode)) continue;
                    int count = DxbcStructuredControlFlow.DestinationCount(op.Opcode);
                    Require(count > 0, "Main-light receiver needs straight-line vertex code");
                    for (int i = 0; i < count; i++)
                    {
                        var dst = op.Operands[i];
                        Require((dst.Kind == Temp || dst.Kind == Output) && Direct(dst, dst.Kind) && dst.Selection == 0,
                            "Main-light receiver needs direct vertex writes");
                    }
                }
                FadeExpression Linked(int register, int lane)
                {
                    int bit = 1 << lane;
                    var matches = inputs.Where(i => i.Register == register && (i.Mask & bit) != 0).ToArray();
                    Require(matches.Length == 1 && matches[0].SystemValue == 0 && matches[0].ComponentType == 3
                        && (matches[0].UsedMask & bit) != 0, "Main-light receiver lacks a unique Float32 input");
                    var input = matches[0];
                    var output = vs.Outputs.SingleOrDefault(o => o.Name.Equals(input.Name, System.StringComparison.OrdinalIgnoreCase)
                        && o.SemanticIndex == input.SemanticIndex);
                    Require(output != null && output.SystemValue == 0 && output.ComponentType == 3
                        && (output.Mask & bit) != 0 && (output.UsedMask & bit) == 0, "Main-light receiver lacks a matching Float32 varying");
                    return d.Storage(end, Output, checked((int)output.Register), lane);
                }
                var shift = d.Operation(Bfi, d.Constant(1), d.Constant(2), physical, d.Constant(0));
                var raster = vs.Outputs.Where(o => o.SystemValue == Position).ToArray();
                Require(raster.Length == 1 && raster[0].Mask == 15 && raster[0].ComponentType == 3 && raster[0].UsedMask == 0,
                    "Main-light receiver needs one float4 raster position");
                var world = new FadeExpression[4];
                var clip = new FadeExpression[4];
                FadeExpression P(int lane) => d.InputValue((uint)position, lane);
                for (int lane = 0; lane < 4; lane++)
                {
                    FadeExpression C(int row) => d.Buffer(draw, row, lane, null);
                    var xyz = d.Operation(Mad, C(2), P(2), d.Operation(Mad, C(0), P(0), d.Operation(Mul, P(1), C(1))));
                    world[lane] = d.Operation(Add, xyz, C(3));
                    if (lane < 3)
                        Require(Linked(result.WorldInputs[lane], result.WorldLanes[lane]) == d.Operation(Mad, C(3), P(3), xyz),
                            "Main-light receiver world input differs from the original object transform");
                }
                for (int lane = 0; lane < 4; lane++)
                {
                    FadeExpression V(int row) => d.Buffer(stereo, 24 + row, lane, shift);
                    clip[lane] = d.Operation(Mad, V(3), world[3], d.Operation(Mad, V(2), world[2],
                        d.Operation(Mad, V(0), world[0], d.Operation(Mul, world[1], V(1)))));
                    Require(d.Storage(end, Output, checked((int)raster[0].Register), lane) == clip[lane],
                        "Main-light receiver raster position differs from the same-eye world-to-clip transform");
                }
                FadeExpression Half(FadeExpression value) => d.Operation(Mul, value, d.Constant(0x3f000000));
                var signedY = d.Operation(Mul, clip[1], d.Buffer(camera, 4, 0, null));
                Require(Linked(result.ScreenInput, 0) == d.Operation(Add, Half(clip[3]), Half(clip[0]))
                    && Linked(result.ScreenInput, 1) == d.Operation(Add, Half(clip[3]), Half(signedY))
                    && Linked(result.ScreenInput, 3) == clip[3],
                    "Main-light receiver screen coordinates differ from ComputeScreenPos of the raster position");
            }

            internal Instruction RewriteDeclaration(Instruction instruction, Addresses a, int scratch)
            {
                var op = instruction.Opcode;
                if (op == DclTemps) return Ins(DclTemps, new[] { (uint)(scratch + 1) });
                if (op == DclResource && Register(instruction.Operands[0]) == a.ShadowTexture)
                    return Ins(DclResource | Texture2D << 11, instruction.Operands[0].Words, instruction.Suffix);
                if (op == DclSampler && Register(instruction.Operands[0]) == a.ShadowSampler)
                    return Ins(DclSampler | ComparisonSampler, instruction.Operands[0].Words);
                if (op == DclCb && Register(instruction.Operands[0]) == a.Shadows)
                    return Ins(DclCb, Vector(Cb, a.Shadows, 228, bufferRows));
                return instruction;
            }

            internal void EmitFade(List<Instruction> output, int slot, FadeBlock fade)
            {
                // GetMainLightShadowFade uses squared distance to the same eye.
                output.Add(Ins(Dp3, fade.Destination, fade.Delta.Words, fade.Delta.Words));
                output.Add(Ins(Mad | 8192, fade.Destination, fade.Read, Scalar(Cb, slot, 2, paramsRow), Scalar(Cb, slot, 3, paramsRow)));
            }

            internal void EmitSample(List<Instruction> output, Addresses a, FadeBlock fade, Instruction sample, int scratch)
            {
                uint[] World(int i) => Scalar(Input, fade.WorldInputs[i], fade.WorldLanes[i]);
                uint[] Column(int i) => Vector(Cb, a.Shadows, Xyzx, matrixRow + i);
                uint[] Lane(int i) => Scalar(Temp, scratch, i);
                var xyz = Dst(scratch, 7);
                var position = Vector(Temp, scratch, Xyzx);
                // TransformWorldToShadowCoord is orthographic. The atlas is common to both eyes.
                output.Add(Ins(Mul, xyz, World(1), Column(1)));
                output.Add(Ins(Mad, xyz, Column(0), World(0), position));
                output.Add(Ins(Mad, xyz, Column(2), World(2), position));
                output.Add(Ins(Add, xyz, position, Column(3)));
                var comparison = Dst(scratch, 8);
                output.Add(Ins(SampleCmpLevelZero, comparison, Vector(Temp, scratch, Xyxx),
                    Vector(Resource, a.ShadowTexture, 0), sample.Operands[3].Words, Lane(2)));

                // URP 17.3 Shadows.hlsl: LerpWhiteTo(comparison, strength), then
                // BEYOND_SHADOW_FAR. Leave the original realtime-to-baked lerp intact.
                var one = Literal(0x3f800000);
                var strength = Scalar(Cb, a.Shadows, 0, paramsRow);
                output.Add(Ins(LessThan, Dst(scratch, 1), Literal(0), Lane(2)));
                output.Add(Ins(LessThan, Dst(scratch, 2), Lane(2), one));
                output.Add(Ins(And, Dst(scratch, 1), Lane(0), Lane(1)));
                output.Add(Ins(Add, Dst(scratch, 2), one, Neg(strength)));
                output.Add(Ins(Mad, comparison, Lane(3), strength, Lane(1)));
                output.Add(Ins(MovC, sample.Operands[0].Words, Lane(0), Lane(3), one));
            }
        }
    }
}
