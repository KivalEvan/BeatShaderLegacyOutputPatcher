using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Explicit engine migration, separate from source-native retargeting. The backend
    // authenticates every named address against retained metadata before calling this.
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        private const int Divide = 14, UnsignedToFloat = 86;

        internal sealed class Addresses
        {
            internal int Shadows, ColorBuffer, ColorRow, LightBuffer, LightRow;
            internal int Volume, SelectorBuffer, SelectorRow, VolumeTexture, ShadowTexture, ShadowSampler;
        }

        internal sealed class Result
        {
            internal byte[] Program;
            internal int FadeStart, SampleIndex, ScreenInput;
            internal int[] WorldInputs, WorldLanes;
            internal int EyeInput, EyeLane;
            internal bool InstanceCarrierEye, MainLight;
        }

        internal static Result Adapt(byte[] original, OriginalSpiPipelineStagePlan plan, Addresses a)
            => Adapt(original, plan, a, null);

        private static Result Adapt(byte[] original, OriginalSpiPipelineStagePlan plan, Addresses a, MainLightReceiver receiver)
        {
            Require(plan != null && plan.Stage == 0 && plan.Stereo && plan.StereoBuffer.HasValue
                && plan.StereoBanks.Any(bank => bank.SourceRow == 64 && bank.RowCount == 2),
                "Current URP forward requires the original paired eye-camera bank");
            var source = DxbcOriginalPipelineFormat.Parse(original, 0);
            var code = source.Shader.Instructions;
            var flow = DxbcStructuredControlFlow.Create(source.Shader);
            Require(code.All(i => i.Opcode != 4 && i.Opcode != 5 && i.Opcode != 44
                && i.Operands.SelectMany(o => o.Walk()).All(o => o.Kind != IndexableTemp)
                && i.Operands.Take(IsDeclaration(i.Opcode) ? 0 : DxbcStructuredControlFlow.DestinationCount(i.Opcode))
                    .All(o => o.Kind != Temp || Direct(o, Temp))),
                "Current URP forward excludes calls and indirect temporary writes");
            var enables = DxbcDisabledProxyVolumeReadProof.Verify(original, plan, a.Volume, a.SelectorBuffer,
                checked(a.SelectorRow * 16), a.VolumeTexture);

            var fadeBlock = FindFadeBlock(source.Shader, source.Inputs, plan, a, flow);
            int start = fadeBlock.Start, end = fadeBlock.End;
            int fade = fadeBlock.Register, fadeLane = fadeBlock.Lane;
            uint[] f = fadeBlock.Read, d = fadeBlock.Delta.Words;
            var inputs = fadeBlock.WorldInputs; var lanes = fadeBlock.WorldLanes;
            for (int at = 0; at < code.Length; at++)
            foreach (int next in flow.Successors[at])
                Require(next < start || next > end || at == next - 1,
                    "Another control-flow edge enters the replaced fade block");
            foreach (var pair in fadeBlock.DiscardedWrites.Where(pair => pair.Value != 0))
                DeadUntilWritten(code, flow, end + 1, pair.Key, pair.Value, plan.Textures);
            // All removed writes other than the fade result are dead. No hidden legacy bank read
            // outside that exact block can be silently replaced by the new engine ABI.
            Require(code.Select((instruction, at) => new { instruction, at }).All(item => IsDeclaration(item.instruction.Opcode)
                || item.instruction.Operands.SelectMany(o => o.Walk()).All(o => o.Kind != Cb
                    || o.Indices[0].Relative == null && (o.Indices[0].Immediate != a.Shadows || item.at >= start && item.at <= end))),
                "Legacy shadow data has another consumer outside the recognized engine block");

            Require(code.Where(instruction => !IsDeclaration(instruction.Opcode)).SelectMany(instruction => instruction.Operands).SelectMany(operand => operand.Walk())
                .Where(operand => operand.Kind == Cb && operand.Indices[0].Relative == null
                    && (operand.Indices[0].Immediate == a.ColorBuffer || operand.Indices[0].Immediate == a.LightBuffer))
                .All(operand => operand.Indices.Length == 2 && operand.Indices[1].Relative == null),
                "Current main-light fields cannot have an additional indirectly addressed consumer");
            var samples = Enumerable.Range(0, code.Length).Where(at => !IsDeclaration(code[at].Opcode)
                && code[at].Operands.SelectMany(o => o.Walk()).Any(o => Direct(o, Resource) && Register(o) == a.ShadowTexture)).ToArray();
            Require(samples.Length == 1, "Current screen shadows require exactly one original resource consumer");
            int sample = samples.Single(); var sampled = code[sample];
            Require(sample > end && sample + 2 < code.Length && sampled.Opcode == 69 && sampled.Operands.Length == 4
                && sampled.Operands[0].Selection == 0 && Direct(sampled.Operands[0], Temp),
                "Current screen shadows require a direct original SAMPLE result");
            Require(Direct(sampled.Operands[3], Sampler) && Register(sampled.Operands[3]) == a.ShadowSampler
                && plan.Samplers.Contains(a.ShadowSampler), "Current screen SAMPLE does not use its exact native texture-associated sampler");
            int shadowResult = Register(sampled.Operands[0]); var blend = code[sample + 1];
            Require(blend.Opcode == Add && blend.Operands.Length == 3 && Direct(blend.Operands[0], Temp)
                && blend.Operands[0].Selection == 0 && new[]{1,2,4,8}.Contains(blend.Operands[0].Components),
                "Current screen shadows lost their original baked/realtime subtraction");
            var combined = code[sample + 2];
            Require(combined.Opcode == Mad && combined.Operands.Length == 4 && ScalarDestination(combined.Operands[0]),
                "Current screen shadows lost their original lerp result");
            var realtime = combined.Operands[3]; var resource = sampled.Operands[2];
            Require(Direct(realtime, Temp) && Register(realtime) == shadowResult && realtime.Selection == 2
                && (sampled.Operands[0].Components & (1 << realtime.Components)) != 0
                && Direct(resource, Resource) && Register(resource) == a.ShadowTexture && resource.Selection == 1
                && (resource.Components >> (realtime.Components * 2) & 3) == 0,
                "Current screen shadows must blend the original sample's red channel");
            var red = Scalar(Temp, shadowResult, realtime.Components);
            var negativeRed = Neg(red);
            bool subtractFirst = blend.Operands[1].Words.SequenceEqual(negativeRed);
            var baked = blend.Operands[subtractFirst ? 2 : 1];
            Require(Direct(baked, Temp) && baked.Selection == 2 && baked.Modifier == 0
                && (Register(baked) != shadowResult || baked.Components != realtime.Components),
                "Current screen shadows require their unchanged original scalar baked value");
            int difference = Register(blend.Operands[0]), differenceLane = ScalarLane(blend.Operands[0].Components);
            Require(blend.Words.SequenceEqual(Ins(Add, blend.Operands[0].Words,
                    subtractFirst ? negativeRed : baked.Words, subtractFirst ? baked.Words : negativeRed).Words)
                && (difference != shadowResult || differenceLane != realtime.Components)
                && combined.Words.SequenceEqual(Ins(Mad, combined.Operands[0].Words, f, Scalar(Temp, difference, differenceLane), red).Words),
                "Current screen shadows lost their original lerp(realtime,baked,fade) computation");
            fadeBlock.RequireFade(sample + 2);
            Require(!code.Skip(end+1).Take(sample-end).Any(instruction => instruction.Operands.Take(IsDeclaration(instruction.Opcode)?0:DxbcStructuredControlFlow.DestinationCount(instruction.Opcode))
                .Any(dst=>Direct(dst,Temp)&&Register(dst)==fade&&dst.Selection==0&&(dst.Components&(1 << fadeLane))!=0)),
                "Original fade result is overwritten before its recognized blend");
            int screen = ProveScreenCoordinates(source.Inputs, fadeBlock, sample, sampled.Operands[1]);
            DeadUntilWritten(code, flow, sample + 1, shadowResult, sampled.Operands[0].Components & ~(1 << realtime.Components), plan.Textures);
            int selector = Enumerable.Range(0, code.Length).Single(at => !IsDeclaration(code[at].Opcode)
                && code[at].Operands.Any(o => At(o, a.SelectorBuffer, a.SelectorRow)));

            int scratch = receiver == null ? -1 : MainLightReceiver.Verify(source.Shader, plan, a, sample, selector, baked, fadeBlock, screen, flow);
            var output = new List<Instruction>(); int colorReads = 0, lightReads = 0;
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at];
                if (receiver != null)
                {
                    if (IsDeclaration(instruction.Opcode))
                    {
                        output.Add(receiver.RewriteDeclaration(instruction, a, scratch));
                        continue;
                    }
                    if (at == start)
                    {
                        receiver.EmitFade(output, a.Shadows, fadeBlock);
                        at = end; continue;
                    }
                    if (at == sample)
                    {
                        receiver.EmitSample(output, a, fadeBlock, sampled, scratch);
                        continue;
                    }
                }
                if (at == start)
                {
                    output.Add(Ins(31 | 0x40000, Scalar(Cb, a.Shadows, 2, 0)));
                    output.Add(Ins(Dp3, fadeBlock.Destination, d, d));
                    output.Add(Ins(Mad | 8192, fadeBlock.Destination, f, Scalar(Cb, a.Shadows, 0, 0), Scalar(Cb, a.Shadows, 1, 0)));
                    output.Add(Ins(18)); output.Add(Ins(Mov, fadeBlock.Destination, Literal(0))); output.Add(Ins(21));
                    at = end; continue;
                }
                if (instruction.Opcode == DclCb && Register(instruction.Operands[0]) == a.Shadows)
                {
                    var words = (uint[])instruction.Words.Clone();
                    words[instruction.Operands[0].Indices[1].WordOffset] = 3;
                    output.Add(DecodeInstruction(words)); continue;
                }
                if (at == sample)
                {
                    output.Add(Ins(31 | 0x40000, Scalar(Cb, a.Shadows, 2, 0)));
                    output.Add(instruction); output.Add(Ins(18));
                    output.Add(Ins(Mov, instruction.Operands[0].Words, Literal(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000)));
                    output.Add(Ins(21)); continue;
                }
                var operands = instruction.Operands.Select(o => o.Words).ToArray();
                if (!IsDeclaration(instruction.Opcode))
                for (int pos = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); pos < operands.Length; pos++)
                {
                    var operand = instruction.Operands[pos];
                    if (pos == 1 && enables.Contains(at)) operands[pos] = Literal(0);
                    else if (at == selector && At(operand, a.SelectorBuffer, a.SelectorRow))
                        operands[pos] = Literal(0x3f800000, 0, 0, 0);
                    else if (At(operand, a.ColorBuffer, a.ColorRow) || At(operand, a.LightBuffer, a.LightRow))
                    {
                        bool color = At(operand, a.ColorBuffer, a.ColorRow);
                        if (color) colorReads++; else lightReads++;
                        if (receiver != null) continue;
                        var words = (uint[])operand.Words.Clone();
                        words[operand.Indices[0].WordOffset - operand.Start] = (uint)a.Shadows;
                        words[operand.Indices[1].WordOffset - operand.Start] = color ? 1u : 2u;
                        operands[pos] = words;
                    }
                }
                output.Add(operands.SelectMany(o => o).SequenceEqual(instruction.Operands.SelectMany(o => o.Words))
                    ? instruction : ReplaceOperands(instruction, operands));
            }
            Require(colorReads > 0 && lightReads > 0, "Current forward lacks its exact direct main-light color/direction consumers");
            var sections = source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, output)) : section).ToArray();
            var result = SerializeContainer(sections);
            DxbcOriginalPipelineFormat.Parse(result, 0);
            return new Result { Program = result, FadeStart = start, SampleIndex = sample, ScreenInput = screen, WorldInputs = inputs, WorldLanes = lanes,
                EyeInput = fadeBlock.EyeInput, EyeLane = fadeBlock.EyeLane, InstanceCarrierEye = fadeBlock.InstanceCarrierEye, MainLight = receiver != null };
        }

        private static int ProveScreenCoordinates(SignatureElement[] inputs, FadeBlock fade, int sample, Operand coordinates)
        {
            var definitions = fade.Definitions;
            var x = definitions.Read(sample, coordinates, 0);
            Require(x != null && x.Kind == FadeExpressionKind.Operation && x.Opcode == Divide
                && x.Arguments[0].Kind == FadeExpressionKind.Input && x.Arguments[0].Lane == 0,
                "Current screen shadows need the original projected screen-coordinate consumer");
            uint screen = x.Arguments[0].Register;
            var w = definitions.InputValue(screen, 3);
            Require(ReferenceEquals(x.Arguments[1], w)
                && ReferenceEquals(definitions.Read(sample, coordinates, 1),
                    definitions.Operation(Divide, definitions.InputValue(screen, 1), w))
                && ReferenceEquals(definitions.Read(sample, coordinates, 2), definitions.Operation(UnsignedToFloat, fade.Eye))
                && inputs.Count(input => input.Register == screen && input.ComponentType == 3 && (input.Mask & 11) == 11) == 1,
                "Original screen shadow coordinates are not screen.xy/screen.w with the same actual eye");
            return checked((int)screen);
        }

        // Rebind only the observed ComputeScreenPos projection sign. This verifies
        // complete clip-to-screen producer/consumer linkage, not a camera-bank name.
        internal static byte[] AdaptVertexCamera(byte[] vertex, int cameraSlot, int projectionRow, byte[] pixel, Result result)
        {
            var vs=DxbcOriginalPipelineFormat.Parse(vertex,1); var ps=DxbcOriginalPipelineFormat.Parse(pixel,0); var code=vs.Shader.Instructions;
            var reads=code.Select((instruction,index)=>new{instruction,index}).Where(item=>!IsDeclaration(item.instruction.Opcode)
                && item.instruction.Operands.SelectMany(operand=>operand.Walk()).Any(operand=>operand.Kind==Cb
                    && (operand.Indices[0].Relative!=null||operand.Indices[0].Immediate==cameraSlot))).ToArray();
            Require(reads.Length==1,"Current forward camera bank has another consumer");
            int at=reads[0].index;var multiply=code[at];
            Require(multiply.Operands.Length==3 && Direct(multiply.Operands[0],Temp) && at+3<code.Length,
                "Current forward camera sign has no exact screen-position producer");
            int clip=Register(multiply.Operands[0]);int scratch=Register(code[at+1].Operands[0]);int screen=Register(code[at+2].Operands[0]);
            uint[] O(int register,int mask)=>new[]{0x00102002u|(uint)mask<<4,(uint)register};
            Require(clip!=scratch && code[at].Words.SequenceEqual(Ins(Mul,Dst(clip,2),Scalar(Temp,clip,1),Scalar(Cb,cameraSlot,0,projectionRow)).Words)
                && code[at+1].Words.SequenceEqual(Ins(Mul,Dst(scratch,13),Vector(Temp,clip,112),Literal(0x3f000000,0,0x3f000000,0x3f000000)).Words)
                && code[at+2].Words.SequenceEqual(Ins(Mov,O(screen,12),Vector(Temp,clip,234)).Words)
                && code[at+3].Words.SequenceEqual(Ins(Add,O(screen,3),Vector(Temp,scratch,170),Vector(Temp,scratch,12)).Words),
                "Original clip-to-screen expression differs from ComputeScreenPos");
            var output=vs.Outputs.Single(value=>value.SystemValue==Position);int position=(int)output.Register;
            var clipMoves=Enumerable.Range(0,at).Where(index=>code[index].Words.SequenceEqual(Ins(Mov,O(position,15),Vector(Temp,clip,228)).Words)).ToArray();
            Require(clipMoves.Length==1,"Current forward screen position does not share the actual original raster clip output");
            for(int index=clipMoves[0]+1;index<code.Length;index++)
            foreach(var destination in code[index].Operands.Take(IsDeclaration(code[index].Opcode)?0:DxbcStructuredControlFlow.DestinationCount(code[index].Opcode)))
                Require(!(Direct(destination,Output)&&Register(destination)==position)
                    && !(index<at && Direct(destination,Temp)&&Register(destination)==clip),
                    "Original raster/screen clip value is overwritten outside the recognized sign operation");
            var input=ps.Inputs.Single(value=>value.Register==result.ScreenInput && (value.Mask&11)==11);
            Require(vs.Outputs.Count(value=>value.Register==screen && value.Name.Equals(input.Name,StringComparison.OrdinalIgnoreCase)
                && value.SemanticIndex==input.SemanticIndex && value.ComponentType==input.ComponentType && value.SystemValue==input.SystemValue)==1,
                "Screen shadow consumer does not link to its exact ComputeScreenPos output");
            var rewritten=new List<Instruction>();
            foreach(var instruction in code)
            {
                var words=(uint[])instruction.Words.Clone();
                foreach(var operand in instruction.Operands.SelectMany(value=>value.Walk()).Where(value=>value.Kind==Cb && value.Indices[0].Relative==null && value.Indices[0].Immediate==cameraSlot))
                {
                    Require(operand.Indices.Length==2 && operand.Indices[1].Relative==null,"Current camera bank has an indirect read");
                    words[operand.Indices[1].WordOffset]=instruction.Opcode==DclCb?1u:0u;
                }
                rewritten.Add(DecodeInstruction(words));
            }
            return SerializeContainer(vs.Sections.Select(section=>section.Tag=="SHDR"||section.Tag=="SHEX"
                ?new Section(section.Tag,EncodeShader(vs.Shader.Version,rewritten)):section).ToArray());
        }

        // Authenticate the three values fed to the recognized fragment expression against
        // the unchanged VS: the exact column-major ObjectToWorld multiply/MAD tree, with
        // original operation ordering and position.w, followed only by lane moves.
        internal static void VerifyWorldLink(byte[] vertex, int objectBuffer, byte[] pixel, Result result,
            int stereoBuffer = -1, int cameraBuffer = -1)
        {
            var vs = DxbcOriginalPipelineFormat.Parse(vertex, 1); var ps = DxbcOriginalPipelineFormat.Parse(pixel, 0);
            var definitions = RequireFadeEyeLink(vs.Shader, vs.Inputs, vs.Outputs, ps.Inputs, result, out var physical);
            var positions = vs.Inputs.Where(input => input.Name.Equals("POSITION", StringComparison.OrdinalIgnoreCase)
                && input.SemanticIndex == 0 && input.ComponentType == 3 && input.Mask == 15).ToArray();
            Require(positions.Length == 1, "Current forward world proof requires the exact original Float32 POSITION0.xyzw");
            int position = (int)positions[0].Register;
            if (result.MainLight)
            {
                MainLightReceiver.VerifyProjection(vs, ps.Inputs, result, definitions, physical, position, objectBuffer, stereoBuffer, cameraBuffer);
                return;
            }
            var values = new Dictionary<string, string>();
            string Key(int kind, int register, int lane) => kind + ":" + register + ":" + lane;
            string Atom(int kind, int register, int row, int lane) => kind + ":" + register + ":" + row + ":" + lane;
            string Read(Operand operand, int lane)
            {
                if (operand.Modifier != 0 || operand.Indices.Any(index => index.Relative != null)) return null;
                int component = operand.Selection == 2 ? operand.Components : operand.Selection == 1 ? operand.Components >> (2 * lane) & 3 : lane;
                if (operand.Kind == Temp) return values.TryGetValue(Key(Temp, Register(operand), component), out var value) ? value : null;
                if (operand.Kind == Input) return Atom(Input, Register(operand), 0, component);
                if (operand.Kind == Cb) return Atom(Cb, Register(operand), (int)operand.Indices[1].Immediate, component);
                return null;
            }
            string Operation(int op, params string[] args) => args.Any(value => value == null) ? null
                : op + "(" + string.Join(",", args) + ")";
            foreach (var instruction in vs.Shader.Instructions)
            {
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                int destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                Require(destinations > 0, "World-position proof cannot infer values across vertex control flow");
                foreach (var dst in instruction.Operands.Take(destinations))
                {
                    Require((dst.Kind == Temp || dst.Kind == Output) && Direct(dst, dst.Kind) && dst.Selection == 0,
                        "World-position proof cannot infer indirect vertex writes");
                    var assigned = new Dictionary<int, string>();
                    for (int lane = 0; lane < 4; lane++) if ((dst.Components & 1 << lane) != 0)
                    {
                        string expression = null;
                        if (destinations == 1 && (instruction.Words[0] & 0x00ffffffu) == instruction.Opcode)
                        {
                            if (instruction.Opcode == Mov) expression = Read(instruction.Operands[1], lane);
                            else if (instruction.Opcode == Add || instruction.Opcode == Mul)
                                expression = Operation(instruction.Opcode, Read(instruction.Operands[1], lane), Read(instruction.Operands[2], lane));
                            else if (instruction.Opcode == Mad) expression = Operation(Mad, Read(instruction.Operands[1], lane),
                                Read(instruction.Operands[2], lane), Read(instruction.Operands[3], lane));
                        }
                        Require(expression == null || expression.Length <= 8192, "World-position expression exceeds the bounded proof");
                        assigned[lane] = expression;
                    }
                    foreach (var pair in assigned) values[Key(dst.Kind, Register(dst), pair.Key)] = pair.Value;
                }
            }
            for (int lane = 0; lane < 3; lane++)
            {
                var input = ps.Inputs.Single(item => item.Register == result.WorldInputs[lane] && (item.Mask & 1 << result.WorldLanes[lane]) != 0);
                var output = vs.Outputs.Single(item => item.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase)
                    && item.SemanticIndex == input.SemanticIndex && item.ComponentType == input.ComponentType && item.SystemValue == input.SystemValue);
                string I(int component) => Atom(Input, position, 0, component);
                string C(int row) => Atom(Cb, objectBuffer, row, lane);
                string expected = Operation(Mad, C(3), I(3), Operation(Mad, C(2), I(2), Operation(Mad, C(0), I(0), Operation(Mul, I(1), C(1)))));
                Require(values.TryGetValue(Key(Output, (int)output.Register, result.WorldLanes[lane]), out var actual) && actual == expected,
                    "Fragment world position does not link to the exact original ObjectToWorld expression");
            }
        }

        internal static void DeadUntilWritten(Instruction[] code, DxbcStructuredControlFlow flow, int start,
            int register, int mask, IReadOnlyList<TextureSlot> textures, Operand permitted = null, Operand second = null)
        {
            for (int lane = 0; lane < 4; lane++) if ((mask & 1 << lane) != 0)
            {
                var seen = new HashSet<int>(); var work = new Stack<int>(); work.Push(start);
                while (work.Count != 0)
                {
                    int at = work.Pop(); if (at == code.Length || !seen.Add(at)) continue;
                    var instruction = code[at]; int count = IsDeclaration(instruction.Opcode) ? 0 : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                    if (!IsDeclaration(instruction.Opcode))
                    for (int pos = count; pos < instruction.Operands.Length; pos++)
                    {
                        var operand = instruction.Operands[pos];
                        if (operand == permitted || operand == second) continue;
                        Require(!(Direct(operand, Temp) && Register(operand) == register
                            && (D3D11OriginalSpiPipelineSource.ReadMask(instruction, pos, textures) & 1 << lane) != 0)
                            && operand.Walk().Skip(1).All(nested => !Direct(nested, Temp) || Register(nested) != register
                                || nested.Selection == 2 && nested.Components != lane),
                            permitted == null ? "A discarded engine temporary is live outside the replaced block"
                                : "Another instruction uses an intermediate shadow scalar");
                    }
                    if (instruction.Operands.Take(count).Any(dst => Direct(dst, Temp) && Register(dst) == register
                        && dst.Selection == 0 && (dst.Components & 1 << lane) != 0)) continue;
                    foreach (int next in flow.Successors[at]) work.Push(next);
                }
            }
        }
        private static bool Direct(Operand value, int kind) => value.Kind == kind && value.Indices.Length == 1 && value.Indices[0].Relative == null;
        private static int Register(Operand value) => checked((int)value.Indices[0].Immediate);
        private static bool At(Operand value, int slot, int row) => value.Kind == Cb && value.Indices.Length == 2
            && value.Indices.All(index => index.Relative == null) && value.Indices[0].Immediate == slot && value.Indices[1].Immediate == row;
        private static uint[] Dst(int register, int mask) => new[] { 0x00100002u | (uint)mask << 4, (uint)register };
        private static uint[] Scalar(int kind, int register, int lane, int row = 0)
            => kind == Cb ? new[] { 0x0020800au | (uint)lane << 4, (uint)register, (uint)row }
                : new[] { 0x0010000au | (uint)kind << 12 | (uint)lane << 4, (uint)register };
        private static uint[] Vector(int kind, int register, int swizzle, int row = 0)
            => kind == Cb ? new[] { 0x00208006u | (uint)swizzle << 4, (uint)register, (uint)row }
                : new[] { 0x00100006u | (uint)kind << 12 | (uint)swizzle << 4, (uint)register };
        private static uint[] RelativeCb(int slot, int row, int components, uint[] relative, bool vector = false)
            => new[] { (vector ? 0x06208006u : 0x0620800au) | (uint)components << 4, (uint)slot, (uint)row }.Concat(relative).ToArray();
        private static uint[] Neg(uint[] words) => new[] { words[0] | 0x80000000u, 65u }.Concat(words.Skip(1)).ToArray();
        private static uint[] Literal(params uint[] values) => new[] { values.Length == 1 ? 0x4001u : 0x4002u }.Concat(values).ToArray();
        private static Instruction Ins(int opcodeAndControls, params uint[][] operands)
        {
            var words = new[] { (uint)opcodeAndControls | (uint)(1 + operands.Sum(value => value.Length)) << 24 }
                .Concat(operands.SelectMany(value => value)).ToArray();
            return DecodeInstruction(words);
        }
    }
}
