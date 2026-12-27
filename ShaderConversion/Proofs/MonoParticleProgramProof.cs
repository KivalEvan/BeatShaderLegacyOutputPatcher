using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A bounded scalar DAG proves this producer/consumer convention without a
    // bytecode identity gate. Core first validates all token/container bounds.
    internal static class MonoParticleProgramProof
    {
        private sealed class Signature
        {
            internal string Name;
            internal uint Index, System, Type, Register;
            internal int Mask, Used;
        }
        private sealed class Instruction
        {
            internal uint[] Words;
            internal int Opcode => (int)(Words[0] & 0x7ff);
        }
        private sealed class Program
        {
            internal readonly List<Signature> Inputs = new List<Signature>(), Outputs = new List<Signature>();
            internal readonly List<Instruction> Instructions = new List<Instruction>();
            internal Program(byte[] bytes)
            {
                RequireProgram(D3D11ProgramValidator.Validate(bytes).RejectionKind, "Invalid particle proof input");
                for (int i = 0; i < BitConverter.ToUInt32(bytes, 28); i++)
                {
                    int at = checked((int)BitConverter.ToUInt32(bytes, 32 + 4 * i));
                    string tag = Encoding.ASCII.GetString(bytes, at, 4); int data = at + 8;
                    if (tag == "ISGN" || tag == "OSGN")
                    {
                        var entries = tag == "ISGN" ? Inputs : Outputs;
                        for (int n = 0; n < BitConverter.ToUInt32(bytes, data); n++)
                        {
                            int p = data + 8 + 24 * n, text = data + checked((int)BitConverter.ToUInt32(bytes, p)), end = text;
                            while (bytes[end] != 0) end++;
                            entries.Add(new Signature { Name = Encoding.ASCII.GetString(bytes, text, end - text), Index = BitConverter.ToUInt32(bytes, p + 4),
                                System = BitConverter.ToUInt32(bytes, p + 8), Type = BitConverter.ToUInt32(bytes, p + 12), Register = BitConverter.ToUInt32(bytes, p + 16),
                                Mask = bytes[p + 20], Used = bytes[p + 21] });
                        }
                    }
                    else if (tag == "SHDR" || tag == "SHEX")
                    {
                        int count = checked((int)BitConverter.ToUInt32(bytes, at + 4)) / 4;
                        for (int n = 2; n < count;)
                        {
                            int length = (int)(BitConverter.ToUInt32(bytes, data + 4 * n) >> 24 & 127);
                            RequireValid(length > 0 && length <= count - n, "Invalid particle instruction range");
                            Instructions.Add(new Instruction { Words = Enumerable.Range(n, length).Select(w => BitConverter.ToUInt32(bytes, data + 4 * w)).ToArray() });
                            n += length;
                        }
                    }
                }
            }
        }
        private sealed class Operand
        {
            internal int Kind, Size, Selection, Components, Modifier;
            internal uint[] Indices, Literals;
            internal static Operand Read(uint[] words, ref int cursor)
            {
                Require(cursor < words.Length, "Unsupported particle operand"); uint token = words[cursor++];
                var o = new Operand { Kind = (int)(token >> 12 & 255), Size = (int)(token & 3), Selection = (int)(token >> 2 & 3), Components = (int)(token >> 4 & 255) };
                if ((token & 0x80000000) != 0)
                {
                    Require(cursor < words.Length, "Unsupported particle operand extension"); var extension = words[cursor++];
                    Require((extension & ~0x3fc0u) == 1 && (extension >> 6 & 255) <= 3, "Unsupported particle operand modifier");
                    o.Modifier = (int)(extension >> 6 & 255);
                }
                int dimensions = (int)(token >> 20 & 3); o.Indices = new uint[dimensions];
                for (int i = 0; i < dimensions; i++)
                {
                    Require((token >> (22 + 3 * i) & 7) == 0 && cursor < words.Length, "Particle proof requires static operand indices");
                    o.Indices[i] = words[cursor++];
                }
                if (o.Kind == 4)
                {
                    Require((o.Size == 1 || o.Size == 2) && dimensions == 0, "Unsupported particle literal");
                    int count = o.Size == 1 ? 1 : 4; Require(count <= words.Length - cursor, "Truncated particle literal");
                    o.Literals = words.Skip(cursor).Take(count).ToArray(); cursor += count;
                }
                return o;
            }
        }
        private sealed class Graph
        {
            private readonly Dictionary<Tuple<string, int, int, int>, int> ids = new Dictionary<Tuple<string, int, int, int>, int>();
            private readonly List<Tuple<string, int, int, int>> nodes = new List<Tuple<string, int, int, int>>();
            internal int Node(string op, int a = 0, int b = 0, int c = 0)
            {
                var key = Tuple.Create(op, a, b, c);
                if (!ids.TryGetValue(key, out int id)) { id = nodes.Count + 1; nodes.Add(key); ids.Add(key, id); }
                return id;
            }
            internal bool Contains(int root, int wanted)
            {
                var pending = new Stack<int>(); var seen = new HashSet<int>(); pending.Push(root);
                while (pending.Count != 0)
                {
                    int id = pending.Pop(); if (id == wanted) return true;
                    if (id == 0 || !seen.Add(id)) continue;
                    var n = nodes[id - 1]; pending.Push(n.Item2); pending.Push(n.Item3); pending.Push(n.Item4);
                }
                return false;
            }
        }
        private sealed class Execution
        {
            private readonly string stage;
            private readonly Dictionary<Tuple<int, uint, int>, int> values = new Dictionary<Tuple<int, uint, int>, int>();
            internal readonly Graph Graph = new Graph();
            internal readonly List<Tuple<uint, uint, int, int>> Samples = new List<Tuple<uint, uint, int, int>>();
            internal readonly Dictionary<Tuple<uint, uint>, int> BufferReads = new Dictionary<Tuple<uint, uint>, int>();
            internal Execution(string stage) { this.stage = stage; }
            internal int Constant(uint bits) => Graph.Node("float:" + bits);
            internal int Input(uint register, int lane) => Graph.Node(stage + ":in:" + register + ":" + lane);
            internal int Buffer(uint slot, uint row, int lane) => Graph.Node(stage + ":cb:" + slot + ":" + row + ":" + lane);
            internal int Output(uint register, int lane)
            { Require(values.TryGetValue(Tuple.Create(2, register, lane), out var value), "Particle output has no proved producer"); return value; }
            private int Read(Operand o, int lane)
            {
                int component = o.Size == 1 ? 0 : o.Selection == 2 ? o.Components : o.Components >> (lane * 2) & 3;
                Require(o.Size == 1 || o.Size == 2 && (o.Selection == 1 || o.Selection == 2) || o.Kind == 4, "Unsupported particle source lanes");
                int value;
                if (o.Kind == 4) value = Constant(o.Literals[o.Size == 1 ? 0 : lane]);
                else if (o.Kind == 1 && o.Indices.Length == 1) value = Input(o.Indices[0], component);
                else if (o.Kind == 8 && o.Indices.Length == 2)
                {
                    var key = Tuple.Create(o.Indices[0], o.Indices[1]); BufferReads.TryGetValue(key, out var mask); BufferReads[key] = mask | 1 << component;
                    value = Buffer(key.Item1, key.Item2, component);
                }
                else
                {
                    Require(o.Kind == 0 && o.Indices.Length == 1 && values.TryGetValue(Tuple.Create(0, o.Indices[0], component), out value),
                        "Particle coordinate has an unproved temporary producer");
                    value = values[Tuple.Create(0, o.Indices[0], component)];
                }
                if (o.Modifier == 2 || o.Modifier == 3) value = Graph.Node("abs", value);
                if (o.Modifier == 1 || o.Modifier == 3) value = Graph.Node("neg", value);
                return value;
            }
            internal void Run(Program program, bool surface = false)
            {
                foreach (var instruction in program.Instructions)
                {
                    int opcode = instruction.Opcode;
                    if (opcode >= 88 && opcode <= 104)
                    {
                        if (opcode == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "Particle depth requires original default samplers");
                        continue;
                    }
                    if (opcode == 62) { Require(instruction == program.Instructions.Last(), "Particle proof requires a terminal return"); continue; }
                    int count = opcode == 54 || surface && opcode == 68 ? 2 : opcode == 0 || opcode == 14 || opcode == 56 || surface && opcode == 16 ? 3 : opcode == 50 || opcode == 69 ? 4 : 0;
                    Require(count != 0 && (instruction.Words[0] & 0x80ffd800) == 0, "Unsupported particle coordinate instruction/control");
                    int cursor = 1; var operands = new List<Operand>();
                    for (int i = 0; i < count; i++) operands.Add(Operand.Read(instruction.Words, ref cursor));
                    Require(cursor == instruction.Words.Length, "Unsupported particle instruction suffix");
                    var dest = operands[0];
                    Require((dest.Kind == 0 || dest.Kind == 2) && dest.Indices.Length == 1 && dest.Selection == 0 && dest.Modifier == 0,
                        "Unsupported particle destination");
                    int[] result = new int[4];
                    int u = 0, v = 0;
                    if (opcode == 69)
                    {
                        Require(operands[2].Kind == 7 && operands[3].Kind == 6 && operands[2].Indices.Length == 1 && operands[3].Indices.Length == 1
                            && operands[2].Modifier == 0 && operands[3].Modifier == 0 && (instruction.Words[0] & 0x2000) == 0,
                            "Unsupported particle sample operands");
                        u = Read(operands[1], 0); v = Read(operands[1], 1);
                        Samples.Add(Tuple.Create(operands[2].Indices[0], operands[3].Indices[0], u, v));
                    }
                    for (int lane = 0; lane < 4; lane++)
                    {
                        if ((dest.Components & 1 << lane) == 0) continue;
                        if (opcode == 69)
                        {
                            int channel = operands[2].Components >> (lane * 2) & 3;
                            result[lane] = Graph.Node("sample:" + operands[2].Indices[0] + ":" + operands[3].Indices[0] + ":" + channel, u, v);
                        }
                        else if (surface && opcode == 16)
                        {
                            result[lane] = Graph.Node("dp3", Graph.Node("mul", Read(operands[1], 0), Read(operands[2], 0)),
                                Graph.Node("mul", Read(operands[1], 1), Read(operands[2], 1)), Graph.Node("mul", Read(operands[1], 2), Read(operands[2], 2)));
                        }
                        else if (surface && opcode == 68) result[lane] = Graph.Node("rsq", Read(operands[1], lane));
                        else
                        {
                            int a = Read(operands[1], lane), b = count > 2 ? Read(operands[2], lane) : 0, c = count > 3 ? Read(operands[3], lane) : 0;
                            result[lane] = opcode == 54 ? a : Graph.Node(opcode == 0 ? "add" : opcode == 14 ? "div" : opcode == 56 ? "mul" : "mad", a, b, c);
                        }
                        if ((instruction.Words[0] & 0x2000) != 0) result[lane] = Graph.Node("sat", result[lane]);
                    }
                    // All reads precede all writes, including swizzled self-assignment.
                    for (int lane = 0; lane < 4; lane++) if ((dest.Components & 1 << lane) != 0)
                        values[Tuple.Create(dest.Kind, dest.Indices[0], lane)] = result[lane];
                }
            }
        }

        private static Signature Semantic(IEnumerable<Signature> signature, string name, uint index)
        {
            var found = signature.Where(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && s.Index == index).ToArray();
            Require(found.Length == 1, "Particle stage is missing an unambiguous semantic " + name); return found[0];
        }

        internal static void ValidateSurfacePair(byte[] vertexBytes, byte[] pixelBytes, StageConversionResult vertexResult, StageConversionResult pixelResult)
        {
            var vertex = new Program(vertexBytes); var pixel = new Program(pixelBytes);
            Require(vertex.Inputs.Count == 4 && vertex.Outputs.Count == 6 && pixel.Inputs.Count == 6 && pixel.Outputs.Count == 1
                && !pixelResult.Report.UsesFragmentDiscard && !pixelResult.Report.WritesFragmentDepth, "Unqualified surface signatures");
            Signature Float(IEnumerable<Signature> signature, string name, uint index, int mask, uint system = 0)
            {
                var s = Semantic(signature, name, index);
                Require(s.Type == 3 && s.System == system && s.Mask == mask, "Unqualified surface semantic: " + name);
                return s;
            }
            var position = Float(vertex.Inputs, "POSITION", 0, 15);
            var normal = Float(vertex.Inputs, "NORMAL", 0, 7);
            var tangent = Float(vertex.Inputs, "TANGENT", 0, 15);
            var uv = Float(vertex.Inputs, "TEXCOORD", 0, 3);
            var clip = Float(vertex.Outputs, "SV_POSITION", 0, 15, 1);
            Float(pixel.Inputs, "SV_POSITION", 0, 15, 1); Float(pixel.Outputs, "SV_Target", 0, 15);
            var varyings = new Signature[5];
            for (uint i = 0; i < 5; i++)
            {
                int mask = i == 0 ? 3 : i == 1 ? 15 : 7;
                varyings[i] = Float(vertex.Outputs, "TEXCOORD", i, mask);
                Float(pixel.Inputs, "TEXCOORD", i, mask);
            }
            Link(vertex, pixel, pixelResult.Report);
            var vx = new Execution("vs"); vx.Run(vertex, surface: true);
            foreach (var input in pixelResult.Report.OriginalInputs.Where(i => i.ConsumedMask != 0))
            {
                var producer = Semantic(vertex.Outputs, input.Semantic, input.SemanticIndex);
                for (int lane = 0; lane < 4; lane++)
                    if ((input.ConsumedMask & 1 << lane) != 0) vx.Output(producer.Register, lane);
            }
            Require(pixelResult.Report.OriginalInputs.Where(i => i.ConsumedMask != 0).Count() == 5
                && Enumerable.Range(0, 5).All(i => pixelResult.Report.OriginalInputs.Single(s => s.Semantic.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase)
                    && s.SemanticIndex == i).ConsumedMask == (i == 0 ? 3 : 7)), "Unqualified surface consumed input lanes");
            var g = vx.Graph; var world = new int[4];
            for (int c = 0; c < 4; c++)
            {
                int linear = g.Node("mad", vx.Buffer(0, 2, c), vx.Input(position.Register, 2),
                    g.Node("mad", vx.Buffer(0, 0, c), vx.Input(position.Register, 0), g.Node("mul", vx.Input(position.Register, 1), vx.Buffer(0, 1, c))));
                world[c] = g.Node("add", linear, vx.Buffer(0, 3, c));
                Require(vx.Output(varyings[1].Register, c) == g.Node("mad", vx.Buffer(0, 3, c), vx.Input(position.Register, 3), linear),
                    "Unproved surface POSITION.w world-position producer");
            }
            for (int c = 0; c < 4; c++)
                Require(vx.Output(clip.Register, c) == g.Node("mad", vx.Buffer(1, 20, c), world[3], g.Node("mad", vx.Buffer(1, 19, c), world[2],
                    g.Node("mad", vx.Buffer(1, 17, c), world[0], g.Node("mul", world[1], vx.Buffer(1, 18, c))))), "Unproved surface static object/VP subpath");
            for (int c = 0; c < 2; c++) Require(vx.Output(varyings[0].Register, c) == vx.Input(uv.Register, c), "Unproved surface UV producer");
            int Dot(int[] a, int[] b) => g.Node("dp3", g.Node("mul", a[0], b[0]), g.Node("mul", a[1], b[1]), g.Node("mul", a[2], b[2]));
            int[] Normalize(int[] a)
            {
                int reciprocal = g.Node("rsq", Dot(a, a));
                return a.Select(c => g.Node("mul", reciprocal, c)).ToArray();
            }
            var n = Normalize(Enumerable.Range(0, 3).Select(r => Dot(Enumerable.Range(0, 3).Select(c => vx.Input(normal.Register, c)).ToArray(),
                Enumerable.Range(0, 3).Select(c => vx.Buffer(0, (uint)(4 + r), c)).ToArray())).ToArray());
            var t = Normalize(Enumerable.Range(0, 3).Select(c => g.Node("mad", vx.Buffer(0, 2, c), vx.Input(tangent.Register, 2),
                g.Node("mad", vx.Buffer(0, 0, c), vx.Input(tangent.Register, 0), g.Node("mul", vx.Input(tangent.Register, 1), vx.Buffer(0, 1, c))))).ToArray());
            var b = Normalize(Enumerable.Range(0, 3).Select(c => g.Node("mul", g.Node("mad", n[(c + 1) % 3], t[(c + 2) % 3],
                g.Node("neg", g.Node("mul", n[(c + 2) % 3], t[(c + 1) % 3]))), vx.Input(tangent.Register, 3))).ToArray());
            for (int c = 0; c < 3; c++) Require(vx.Output(varyings[2].Register, c) == n[c] && vx.Output(varyings[3].Register, c) == t[c]
                && vx.Output(varyings[4].Register, c) == b[c], "Unproved surface original normal/tangent/bitangent normalization");
            var addedVertex = new Program(vertexResult.Program); var addedPixel = new Program(pixelResult.Program);
            Link(addedVertex, addedPixel, pixelResult.Report); LayerLink(addedVertex, addedPixel, vertexResult.Report, pixelResult.Report);
        }
        private static void Link(Program vertex, Program pixel, StageConversionReport pixelReport)
        {
            foreach (var input in pixelReport.OriginalInputs.Where(i => i.ConsumedMask != 0))
            {
                var producer = Semantic(vertex.Outputs, input.Semantic, input.SemanticIndex);
                var consumer = Semantic(pixel.Inputs, input.Semantic, input.SemanticIndex);
                Require(producer.Type == consumer.Type && producer.Type == input.ComponentType && producer.System == consumer.System
                    && producer.System == input.SystemValue && (input.ConsumedMask & ~producer.Mask) == 0 && (input.ConsumedMask & producer.Used) == 0,
                    "Particle original consumed input lacks a matching written vertex output");
            }
        }
        private static void LayerLink(Program vertex, Program pixel, StageConversionReport vs, StageConversionReport ps)
        {
            var producer = Semantic(vertex.Outputs, "SV_RenderTargetArrayIndex", 0); var consumer = Semantic(pixel.Inputs, "SV_RenderTargetArrayIndex", 0);
            Require(producer.Register == vs.EyeOutputRegister && consumer.Register == ps.EyeInputRegister
                && producer.Type == 1 && consumer.Type == 1 && producer.System == 4 && consumer.System == 4
                && (producer.Mask & 1) != 0 && (producer.Used & 1) == 0 && consumer.Mask == 1 && consumer.Used == 1,
                "Particle added eye/layer signature is not flat UInt32 x");
            bool Declared(Program program, int opcode, uint register, uint controls)
                => program.Instructions.Any(i => i.Opcode == opcode && i.Words.Length == 4
                    && (i.Words[0] & 0x00fff800) == controls && (i.Words[1] & 0xfff) == 0x12
                    && i.Words[2] == register && i.Words[3] == 4);
            Require(Declared(vertex, 103, producer.Register, 0) && Declared(pixel, 100, consumer.Register, 0x800),
                "Particle added layer declarations do not match the flat UInt32 interface");
        }
        internal static void ValidatePair(byte[] vertexBytes, byte[] pixelBytes, StageConversionResult vertexResult, StageConversionResult pixelResult, bool soft)
        {
            var vertex = new Program(vertexBytes); var pixel = new Program(pixelBytes);
            Require(!pixelResult.Report.UsesFragmentDiscard && !pixelResult.Report.WritesFragmentDepth,
                "Particle fragment discard/depth output is unqualified");
            Link(vertex, pixel, pixelResult.Report);
            var vx = new Execution("vs"); vx.Run(vertex);
            // Signature written flags are declarations, not evidence of execution.
            // The straight-line source must actually produce every consumed lane.
            foreach (var input in pixelResult.Report.OriginalInputs.Where(i => i.ConsumedMask != 0))
            {
                var producer = Semantic(vertex.Outputs, input.Semantic, input.SemanticIndex);
                for (int lane = 0; lane < 4; lane++)
                    if ((input.ConsumedMask & 1 << lane) != 0) vx.Output(producer.Register, lane);
            }
            var px = new Execution("ps"); px.Run(pixel);
            if (!soft)
            {
                RequirePreserved(pixelBytes.SequenceEqual(pixelResult.Program), "Plain particle fragment changed");
                Require(px.Samples.Count == 1 && px.Samples[0].Item1 == 0 && px.Samples[0].Item2 == 0, "Plain particle sample differs");
                return;
            }
            var position = Semantic(vertex.Inputs, "POSITION", 0); var clip = Semantic(vertex.Outputs, "SV_POSITION", 0);
            var screen = Semantic(vertex.Outputs, "TEXCOORD", 2); var screenInput = Semantic(pixel.Inputs, "TEXCOORD", 2);
            Require(clip.Type == 3 && screen.Type == 3 && screenInput.Type == 3 && screen.Mask == 15 && screenInput.Mask == 15,
                "Particle screen convention requires float4 clip/screen values");
            var g = vx.Graph; var world = new int[4]; var projected = new int[4];
            for (int c = 0; c < 4; c++)
            {
                world[c] = g.Node("add", g.Node("mad", vx.Buffer(2, 2, c), vx.Input(position.Register, 2),
                    g.Node("mad", vx.Buffer(2, 0, c), vx.Input(position.Register, 0), g.Node("mul", vx.Input(position.Register, 1), vx.Buffer(2, 1, c)))), vx.Buffer(2, 3, c));
            }
            for (int c = 0; c < 4; c++)
            {
                projected[c] = g.Node("mad", vx.Buffer(3, 20, c), world[3], g.Node("mad", vx.Buffer(3, 19, c), world[2],
                    g.Node("mad", vx.Buffer(3, 17, c), world[0], g.Node("mul", world[1], vx.Buffer(3, 18, c)))));
                Require(vx.Output(clip.Register, c) == projected[c], "Unproved particle object-to-world/clip producer");
            }
            int half = vx.Constant(0x3f000000), halfW = g.Node("mul", projected[3], half);
            int x = g.Node("add", halfW, g.Node("mul", projected[0], half));
            int y = g.Node("add", halfW, g.Node("mul", g.Node("mul", projected[1], vx.Buffer(1, 5, 0)), half));
            int depth = g.Node("neg", g.Node("mad", vx.Buffer(3, 12, 2), world[3], g.Node("mad", vx.Buffer(3, 11, 2), world[2],
                g.Node("mad", vx.Buffer(3, 9, 2), world[0], g.Node("mul", world[1], vx.Buffer(3, 10, 2))))));
            Require(vx.Output(screen.Register, 0) == x && vx.Output(screen.Register, 1) == y && vx.Output(screen.Register, 2) == depth
                && vx.Output(screen.Register, 3) == projected[3], "Unproved particle projection-sign/half-scale/clip-w screen producer");
            var pg = px.Graph; int u = pg.Node("div", px.Input(screenInput.Register, 0), px.Input(screenInput.Register, 3));
            int v = pg.Node("div", px.Input(screenInput.Register, 1), px.Input(screenInput.Register, 3));
            Require(px.Samples.Count == 2 && px.Samples.Count(s => s.Item1 == 0 && s.Item2 == 1 && s.Item3 == u && s.Item4 == v) == 1
                && px.Samples.Count(s => s.Item1 == 1 && s.Item2 == 0) == 1, "Unproved particle screen divide/depth sample consumer");
            int linear = pg.Node("div", px.Constant(0x3f800000), pg.Node("mad", px.Buffer(1, 7, 2), pg.Node("sample:0:1:0", u, v), px.Buffer(1, 7, 3)));
            int fade = pg.Node("sat", pg.Node("mul", pg.Node("add", linear, pg.Node("neg", px.Input(screenInput.Register, 2))), px.Buffer(0, 5, 0)));
            var color = Semantic(pixel.Outputs, "SV_Target", 0);
            Require(pg.Contains(px.Output(color.Register, 3), fade), "Unproved particle original depth linearization/fade consumer");
            Require(pixelResult.Report.StereoTextureSampleCount == 1, "Particle array rewrite must affect only depth");
            var addedVertex = new Program(vertexResult.Program); var addedPixel = new Program(pixelResult.Program);
            Link(addedVertex, addedPixel, pixelResult.Report); LayerLink(addedVertex, addedPixel, vertexResult.Report, pixelResult.Report);
        }
    }
}
