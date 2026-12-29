using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        private static readonly int[] MonoShadowFadeOps = { Mov, Mov, Mov, Dp3, Add, Dp3, 75, Add, Mad, Mad };

        // The host establishes the original legacy fallback and a zero fade.
        // Keep the original texture operation, attenuation arithmetic and binding.
        internal static byte[] RemoveZeroLegacyShadowFade(byte[] program, OriginalSpiPipelineStagePlan plan,
            int camera, int view, int shadows, int texture, int sampler)
        {
            var decoded = DxbcOriginalPipelineFormat.Parse(program, 0);
            var shader = decoded.Shader;
            var code = shader.Instructions;
            Require(code.All(i => i.Opcode != 4 && i.Opcode != 5 && i.Opcode != 44 &&
                i.Operands.SelectMany(o => o.Walk()).All(o => o.Kind != IndexableTemp &&
                    (o.Kind != Temp || Direct(o, Temp)))), "MONO shadow fallback excludes calls and indirect temporaries");
            var flow = DxbcStructuredControlFlow.Create(shader);
            var definitions = new FadeDefinitions(shader, flow);
            const int scaleRow = 24, centerRow = 25, cameraPositionRow = 4, viewStartRow = 9;
            int start = -1;
            for (int at = MonoShadowFadeOps.Length - 1; at < code.Length; ++at)
            {
                var last = code[at];
                if (last.Opcode != Mad || last.Words[0] != ((uint)(Mad | 8192) | ((uint)last.Words.Length << 24)) ||
                    !At(last.Operands[2], shadows, scaleRow) || !At(last.Operands[3], shadows, scaleRow)) continue;
                int first = at + 1 - MonoShadowFadeOps.Length;
                int i = 0;
                while (i < MonoShadowFadeOps.Length && code[first + i].Opcode == MonoShadowFadeOps[i]) ++i;
                if (i != MonoShadowFadeOps.Length) continue;
                Require(start < 0, "Ambiguous MONO screen-shadow fade");
                start = first;
            }
            Require(start >= 0, "No original MONO screen-shadow fade");
            int end = start + MonoShadowFadeOps.Length - 1;
            Require(definitions.Reachable(start) && code.Skip(start).Take(MonoShadowFadeOps.Length).All(i =>
                    Direct(i.Operands[0], Temp) && i.Operands[0].Selection == 0 && i.Operands[0].Modifier == 0) &&
                ScalarDestination(code[end].Operands[0]),
                "MONO shadow fade is unreachable or writes outside direct temporaries");
            for (int at = 0; at < code.Length; at++)
            {
                foreach (int next in flow.Successors[at])
                    Require(next <= start || next > end || next == at + 1, "Other control flow enters legacy shadow fade");
                if (at >= start && at <= end || IsDeclaration(code[at].Opcode)) continue;
                foreach (var operand in code[at].Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == Cb))
                    Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null &&
                        operand.Indices[0].Immediate != shadows, "Another instruction reads the legacy shadow bank");
            }
            var cameraDelta = new FadeExpression[3];
            var centerDelta = new FadeExpression[3];
            var axis = new FadeExpression[3];
            for (int lane = 0; lane < 3; lane++)
            {
                var world = definitions.Read(start + 4, code[start + 4].Operands[1], lane);
                Require(world != null && world.Kind == FadeExpressionKind.Input, "MONO shadow fade world coordinate is modified");
                cameraDelta[lane] = definitions.Operation(Add, definitions.Negate(world),
                    definitions.Buffer(camera, cameraPositionRow, lane, null));
                centerDelta[lane] = definitions.Operation(Add, world, definitions.Negate(definitions.Buffer(shadows, centerRow, lane, null)));
                axis[lane] = definitions.Buffer(view, viewStartRow + lane, 2, null);
            }
            var viewDistance = definitions.Operation(Dp3, cameraDelta.Concat(axis).ToArray());
            var radius = definitions.Operation(75, definitions.Operation(Dp3, centerDelta.Concat(centerDelta).ToArray()));
            var difference = definitions.Operation(Add, definitions.Negate(viewDistance), radius);
            var distance = definitions.Operation(Mad, definitions.Buffer(shadows, centerRow, 3, null), difference, viewDistance);
            var expected = definitions.Operation(Mad | 8192, distance, definitions.Buffer(shadows, scaleRow, 2, null),
                definitions.Buffer(shadows, scaleRow, 3, null));
            var destination = code[end].Operands[0];
            int register = Register(destination), component = ScalarLane(destination.Components);
            Require(ReferenceEquals(definitions.Storage(end + 1, Temp, register, component), expected),
                "Legacy shadow fade does not resolve to the original MONO view/center expression");
            var samples = Enumerable.Range(0, code.Length).Where(i => !IsDeclaration(code[i].Opcode) && code[i].Operands.SelectMany(o => o.Walk())
                .Any(o => Direct(o, Resource) && Register(o) == texture)).ToArray();
            Require(samples.Length == 1, "MONO shadow fallback has no unique original sample");
            int sample = samples[0];
            Require(sample > end && sample + 2 < code.Length && code[sample].Opcode == 69 && code[sample].Operands.Length == 4 &&
                Direct(code[sample].Operands[3], Sampler) && Register(code[sample].Operands[3]) == sampler &&
                plan.Samplers.Contains(sampler) && code[sample + 1].Opcode == Add && code[sample + 2].Opcode == Mad &&
                ReferenceEquals(definitions.Read(sample + 2, code[sample + 2].Operands[1], 0), expected),
                "MONO shadow fade is not the live attenuation of the original sampled resource");
            var sampled = code[sample];
            var resource = sampled.Operands[2];
            var combined = code[sample + 2];
            var realtime = combined.Operands[3];
            Require(ScalarDestination(sampled.Operands[0]) && Direct(realtime, Temp) &&
                Register(sampled.Operands[0]) == Register(realtime) && realtime.Selection == 2 &&
                sampled.Operands[0].Components == 1 << realtime.Components &&
                resource.Selection == 1 && (resource.Components >> (realtime.Components * 2) & 3) == 0,
                "Legacy fallback does not retain the sampled red channel");
            var blend = code[sample + 1];
            Require(ScalarDestination(blend.Operands[0]) && ScalarDestination(combined.Operands[0]),
                "Legacy fallback attenuation does not use scalar temporaries");
            var negative = Neg(realtime.Words);
            bool subtractFirst = blend.Operands[1].Words.SequenceEqual(negative);
            var baked = blend.Operands[subtractFirst ? 2 : 1];
            var differenceOperand = Scalar(Temp, Register(blend.Operands[0]), ScalarLane(blend.Operands[0].Components));
            Require(Direct(baked, Temp) && baked.Selection == 2 && baked.Modifier == 0 &&
                blend.Words.SequenceEqual(Ins(Add, blend.Operands[0].Words,
                    subtractFirst ? negative : baked.Words, subtractFirst ? baked.Words : negative).Words) &&
                combined.Words.SequenceEqual(Ins(Mad, combined.Operands[0].Words,
                    Scalar(Temp, register, component), differenceOperand, realtime.Words).Words),
                "Legacy fallback does not preserve the exact realtime-to-baked interpolation");
            foreach (var writes in code.Skip(start).Take(MonoShadowFadeOps.Length).Select(i => i.Operands[0]).GroupBy(Register))
            {
                int mask = writes.Aggregate(0, (merged, operand) => merged | operand.Components);
                if (writes.Key == register) mask &= ~destination.Components;
                DeadUntilWritten(code, flow, end + 1, writes.Key, mask, plan.Textures);
            }
            var output = code.Take(start).Append(Ins(Mov, destination.Words, Literal(0))).Concat(code.Skip(end + 1)).ToList();
            var sections = decoded.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, EncodeShader(shader.Version, output)) : section).ToArray();
            var result = SerializeContainer(sections);
            RequireStructuralUnusedBuffer(result, 0, shadows);
            return result;
        }
    }
}
