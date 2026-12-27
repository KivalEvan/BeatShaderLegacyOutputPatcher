using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Original metadata addresses for a paired-camera projected depth sample.</summary>
    /// <remarks>The caller must bind these addresses to exact typed original fields. This does not supply native camera data or admit a draw.</remarks>
    public sealed class CameraDepthArraySourceLayout
    {
        /// <summary>Creates a separate immutable source descriptor; no existing retargeting plan is changed.</summary>
        /// <param name="textureRegister">Original Texture2DArray resource register.</param>
        /// <param name="samplerRegister">Original ordinary sampler register.</param>
        /// <param name="stereoRegister">Original paired view and view-projection buffer register.</param>
        /// <param name="viewRow">First row of the two original four-row view matrices.</param>
        /// <param name="viewProjectionRow">First row of the two original four-row view-projection matrices.</param>
        /// <param name="projectionSign">Original Float32 projection-sign x word.</param>
        /// <param name="pixelCameraRegister">Original pixel camera buffer register.</param>
        /// <param name="zBufferRow">Original Float32 ZBufferParams row; z/w linearize raw depth.</param>
        /// <exception cref="ArgumentOutOfRangeException">A register, row or component is invalid.</exception>
        /// <exception cref="ArgumentNullException">Projection sign is null.</exception>
        public CameraDepthArraySourceLayout(int textureRegister, int samplerRegister, int stereoRegister,
            int viewRow, int viewProjectionRow, BufferScalarLocation projectionSign, int pixelCameraRegister, int zBufferRow)
        {
            if (projectionSign == null) throw new ArgumentNullException(nameof(projectionSign));
            if (textureRegister < 0 || textureRegister >= 128 || samplerRegister < 0 || samplerRegister >= 16
                || stereoRegister < 0 || stereoRegister >= 15 || pixelCameraRegister < 0 || pixelCameraRegister >= 15
                || viewRow < 0 || viewRow > 4088 || viewProjectionRow < 0 || viewProjectionRow > 4088
                || projectionSign.Component != 0 || zBufferRow < 0 || zBufferRow >= 4096)
                throw new ArgumentOutOfRangeException();
            TextureRegister = textureRegister; SamplerRegister = samplerRegister; StereoRegister = stereoRegister;
            ViewRow = viewRow; ViewProjectionRow = viewProjectionRow; ProjectionSign = projectionSign;
            PixelCameraRegister = pixelCameraRegister; ZBufferRow = zBufferRow;
        }
        /// <summary>Original resource register.</summary>
        public int TextureRegister { get; }
        /// <summary>Original sampler register.</summary>
        public int SamplerRegister { get; }
        /// <summary>Original paired camera register.</summary>
        public int StereoRegister { get; }
        /// <summary>Original first view-matrix row.</summary>
        public int ViewRow { get; }
        /// <summary>Original first view-projection row.</summary>
        public int ViewProjectionRow { get; }
        /// <summary>Original projection-sign word.</summary>
        public BufferScalarLocation ProjectionSign { get; }
        /// <summary>Original pixel camera register.</summary>
        public int PixelCameraRegister { get; }
        /// <summary>Original ZBufferParams row.</summary>
        public int ZBufferRow { get; }
    }

    /// <summary>Checks unchanged paired-camera VS/PS depth-array addressing, without generating code or camera resources.</summary>
    public static class D3D11CameraDepthArrayContract
    {
        /// <summary>Proves every depth sample uses projected full-eye UV and the linked physical eye layer, with matching view depth and raw-depth linearization.</summary>
        /// <param name="vertex">Original SM4 vertex DXBC, copied before proof and never retained; keep stable during the copy.</param>
        /// <param name="pixel">Original SM4 pixel DXBC, copied before proof and never retained; keep stable during the copy.</param>
        /// <param name="vertexPlan">Exact original vertex buffer/resource metadata.</param>
        /// <param name="pixelPlan">Exact original pixel buffer/resource metadata.</param>
        /// <param name="layout">Typed source addresses independently established by the caller.</param>
        /// <returns>A typed rejection or a successful source proof. Success grants no runtime or producer admission.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <remarks>Only straight-line programs and ordinary FLOAT Texture2DArray SAMPLE operations qualify. DP3 retains all six source lanes. Pure SQRT, ROUND_NI, LT, IADD, ITOF, MOVC, EXP and MAX nodes retain every operand dependency without evaluation or simplification; integer negate remains distinct from floating-point negate. Source arrays, matrices, UVs and instructions remain immutable.</remarks>
        public static ProgramValidationResult Validate(byte[] vertex, byte[] pixel, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, CameraDepthArraySourceLayout layout)
            => Validate(vertex, pixel, vertexPlan, pixelPlan, layout, false);

        /// <summary>Checks the same projected depth contract with optional exact symbolic DP2 dependencies.</summary>
        /// <param name="vertex">Unchanged vertex DXBC.</param>
        /// <param name="pixel">Unchanged pixel DXBC.</param>
        /// <param name="vertexPlan">Exact vertex buffer/resource metadata.</param>
        /// <param name="pixelPlan">Exact pixel buffer/resource metadata.</param>
        /// <param name="layout">Independently proved typed depth and camera addresses.</param>
        /// <param name="allowDot2">Retain both source x/y dependencies of a pure DP2 node. This does not weaken depth, eye, projection or resource matching.</param>
        /// <returns>A proof result only; no producer or draw admission is supplied. With allowDot2, malformed-source and resource-limit rejections retain their categories.</returns>
        public static ProgramValidationResult Validate(byte[] vertex, byte[] pixel, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, CameraDepthArraySourceLayout layout, bool allowDot2)
        {
            if (vertex == null || pixel == null || vertexPlan == null || pixelPlan == null || layout == null) throw new ArgumentNullException();
            vertex = (byte[])vertex.Clone(); pixel = (byte[])pixel.Clone();
            try
            {
                Require(vertexPlan.Stage == 1 && pixelPlan.Stage == 0 && vertexPlan.Stereo && pixelPlan.Stereo
                    && !vertexPlan.BaseBuffer.HasValue && !pixelPlan.BaseBuffer.HasValue,
                    "Camera array depth requires a non-object-instanced original paired VS/PS.");
                if (allowDot2)
                {
                    RequireValidProgram(vertex, "vertex");
                    RequireValidProgram(pixel, "pixel");
                }
                RequireProof(D3D11Original2021Source.Preserve(vertex, vertexPlan), "vertex metadata", allowDot2);
                RequireProof(D3D11Original2021Source.Preserve(pixel, pixelPlan), "pixel metadata", allowDot2);
                var link = D3D11Original2021Source.ValidateLink(vertex, vertexPlan, pixel, pixelPlan);
                if (!link.Success) throw new UnsupportedProgramException("Camera array depth source link: " + string.Join("; ", link.Diagnostics),
                    allowDot2 ? link.RejectionKind : ProgramRejectionKind.Unsupported);
                Require(vertexPlan.StereoBuffer == layout.StereoRegister
                    && new[] { layout.ViewRow, layout.ViewProjectionRow }.All(row => vertexPlan.StereoBanks.Any(bank => bank.SourceRow == row && bank.RowCount == 8))
                    && pixelPlan.Textures.Any(texture => texture.Register == layout.TextureRegister && texture.Dimension == 8 && !texture.StereoArray)
                    && pixelPlan.Samplers.Contains(layout.SamplerRegister), "Camera array depth addresses differ from exact original metadata.");
                var nodes = new Nodes(); var vs = new Trace(vertex, 1, nodes, allowDot2); var ps = new Trace(pixel, 0, nodes, allowDot2);
                var instance = Unique(vs.Inputs, InstanceId, 1, 1); var vertexLayer = Unique(vs.Outputs, RenderTargetArrayIndex, 1, 1);
                var pixelLayer = Unique(ps.Inputs, RenderTargetArrayIndex, 1, 1);
                Require(pixelLayer.UsedMask == 1 && instance.UsedMask == 1, "Camera array depth requires actual scalar instance/layer reads.");
                ps.RequireInterpolation(pixelLayer, 1);
                var eye = nodes.Make("and", vs.Input(instance.Register, 0), nodes.Literal(1));
                Require(ReferenceEquals(vs.Output(vertexLayer.Register, 0), eye), "Camera array depth vertex layer is not physical instance parity.");
                var samples = ps.Samples.Where(sample => sample.Resource == layout.TextureRegister).ToArray();
                Require(samples.Length > 0, "Camera array depth has no actual original resource sample.");
                foreach (var sample in samples)
                {
                    var linkedLayer = ps.Input(pixelLayer.Register, 0);
                    // The exact linked vertex producer above constrains this flat input to
                    // physical instance parity (0 or 1), so its retained &1 is redundant.
                    bool sameLayer = ReferenceEquals(sample.Coordinates[2], nodes.Make("utof", linkedLayer))
                        || ReferenceEquals(sample.Coordinates[2], nodes.Make("utof", nodes.Make("and", linkedLayer, nodes.Literal(1))));
                    Require(sample.Sampler == layout.SamplerRegister && sample.Dimension == 8 && sample.Opcode == 69
                        && sameLayer,
                        "Camera array depth sample has a different sampler, operation, dimension or eye layer.");
                    var x = sample.Coordinates[0]; var y = sample.Coordinates[1];
                    Require(x.Kind == "div" && y.Kind == "div" && x.Children[0].Kind == "input" && y.Children[0].Kind == "input"
                        && x.Children[1].Kind == "input" && ReferenceEquals(x.Children[1], y.Children[1])
                        && x.Children[0].Register == y.Children[0].Register && x.Children[0].Register == x.Children[1].Register
                        && x.Children[0].Lane == 0 && y.Children[0].Lane == 1 && x.Children[1].Lane == 3,
                        "Camera array depth UV is not an unchanged projected xy/w varying.");
                    var varying = ps.Inputs.SingleOrDefault(input => input.Register == x.Children[0].Register && input.SystemValue == 0
                        && input.ComponentType == 3 && input.Mask == 15);
                    Require(varying != null, "Camera array depth projected input lacks its complete Float32 signature.");
                    ps.RequireInterpolation(varying, 2);
                    var producer = vs.Outputs.SingleOrDefault(output => output.Name == varying.Name && output.SemanticIndex == varying.SemanticIndex
                        && output.SystemValue == 0 && output.ComponentType == 3 && output.Mask == 15);
                    Require(producer != null, "Camera array depth projected input lacks its exact vertex producer.");
                    var position = Unique(vs.Outputs, Position, 3, 15);
                    var clip = Enumerable.Range(0, 4).Select(lane => vs.Output(position.Register, lane)).ToArray();
                    Require(ReferenceEquals(vs.Output(producer.Register, 3), clip[3])
                        && HalfSum(vs.Output(producer.Register, 0), clip[0], clip[3], nodes)
                        && HalfSum(vs.Output(producer.Register, 1), nodes.Make("mul", clip[1], nodes.Buffer(layout.ProjectionSign.Register, layout.ProjectionSign.Row, 0)), clip[3], nodes),
                        "Camera array depth vertex varying is not the full-eye projected position.");
                    var stride = nodes.Make("shl", eye, nodes.Literal(2));
                    var world = MatrixInputs(clip, layout.StereoRegister, layout.ViewProjectionRow, stride);
                    var viewZ = vs.Output(producer.Register, 2);
                    Require(viewZ.Kind == "neg" && MatrixLane(viewZ.Children[0], layout.StereoRegister, layout.ViewRow, stride, 2, world),
                        "Camera array depth varying does not carry matching negative eye-view Z.");
                    var linear = nodes.Make("div", nodes.Literal(0x3f800000), nodes.Make("mad",
                        nodes.Buffer(layout.PixelCameraRegister, layout.ZBufferRow, 2), sample.Values[0],
                        nodes.Buffer(layout.PixelCameraRegister, layout.ZBufferRow, 3)));
                    var difference = nodes.Make("add", linear, nodes.Make("neg", ps.Input(varying.Register, 2)));
                    Require(ps.OutputValues.Any(output => Contains(output, difference)), "Camera array depth lacks consumed original linear-depth minus eye-view-depth attenuation.");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, Array.Empty<string>());
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        // A constant clip-space quad is interchangeable with the per-eye inverse-VP quad only
        // when the fragment cannot observe the different homogeneous scale or any world values.
        // This check follows source stage/link validation and the independent physical-layer proof.
        internal static bool HasFullscreenTransform(byte[] vertex, byte[] pixel, int objectSlot, int vpSlot, bool stereo)
        {
            if (objectSlot < 0 || vpSlot < 0 || objectSlot == vpSlot) return false;
            try
            {
                var nodes = new Nodes();
                var vs = new Trace(vertex, 1, nodes, false);
                var ps = DxbcOriginalPipelineFormat.Parse(pixel, 0);
                var position = Unique(vs.Outputs, Position, 3, 15);
                var xyz = vs.Inputs.SingleOrDefault(input => input.Name == "POSITION" && input.SemanticIndex == 0);
                var uv = vs.Inputs.SingleOrDefault(input => input.Name == "TEXCOORD" && input.SemanticIndex == 0);
                var tex = vs.Outputs.SingleOrDefault(output => output.Name == "TEXCOORD" && output.SemanticIndex == 0);
                if (xyz == null || uv == null || tex == null || (tex.Mask & 3) != 3
                    || !ReferenceEquals(vs.Output(tex.Register, 0), vs.Input(uv.Register, 0))
                    || !ReferenceEquals(vs.Output(tex.Register, 1), vs.Input(uv.Register, 1))) return false;

                // Unread, stripped varyings may remain in the signatures. Inspect actual input declarations.
                var pixelUv = ps.Inputs.SingleOrDefault(input => input.Name == "TEXCOORD" && input.SemanticIndex == 0);
                if (pixelUv == null || pixelUv.ComponentType != 3 || (pixelUv.Mask & 3) != 3) return false;
                int found = 0;
                foreach (var declaration in ps.Shader.Instructions)
                {
                    if (declaration.Opcode < 98 || declaration.Opcode > 100) continue;
                    var input = declaration.Operands[0];
                    int mode = (int)(declaration.Words[0] >> 11 & 15);
                    if (declaration.Opcode == 98 && input.Indices[0].Immediate == pixelUv.Register
                        && input.Components == 3 && mode == 2) found++;
                    else if (!stereo || mode != 1 || !ps.Inputs.Any(element => element.Register == input.Indices[0].Immediate
                        && element.SystemValue == RenderTargetArrayIndex && element.Mask == input.Components)) return false;
                }
                if (found != 1) return false;

                Node stride = null;
                if (stereo)
                {
                    var instance = Unique(vs.Inputs, InstanceId, 1, 1);
                    var eye = nodes.Make("and", vs.Input(instance.Register, 0), nodes.Literal(1));
                    stride = nodes.Make("shl", eye, nodes.Literal(2));
                }
                var clip = Enumerable.Range(0, 4).Select(lane => vs.Output(position.Register, lane)).ToArray();
                var world = MatrixInputs(clip, vpSlot, stereo ? 24 : 17, stride);
                for (int lane = 0; lane < 4; lane++)
                {
                    var value = nodes.Make("mul", vs.Input(xyz.Register, 1), nodes.Buffer(objectSlot, 1, lane));
                    value = nodes.Make("mad", nodes.Buffer(objectSlot, 0, lane), vs.Input(xyz.Register, 0), value);
                    value = nodes.Make("mad", nodes.Buffer(objectSlot, 2, lane), vs.Input(xyz.Register, 2), value);
                    if (!ReferenceEquals(world[lane], nodes.Make("add", value, nodes.Buffer(objectSlot, 3, lane)))) return false;
                }
                return true;
            }
            catch (UnsupportedProgramException) { return false; }
        }

        private static void RequireValidProgram(byte[] program, string stage)
        {
            var validity = D3D11ProgramValidator.Validate(program);
            if (!validity.Success) throw new UnsupportedProgramException("Camera array depth " + stage + " DXBC: " + string.Join("; ", validity.Diagnostics), validity.RejectionKind);
        }

        private static void RequireProof(StageConversionResult proof, string name, bool preserveRejectionKind)
        {
            if (!proof.Success) throw new UnsupportedProgramException("Camera array depth " + name + ": " + string.Join("; ", proof.Diagnostics),
                preserveRejectionKind ? proof.RejectionKind : ProgramRejectionKind.Unsupported);
        }
        private static SignatureElement Unique(SignatureElement[] signature, uint system, uint type, int mask)
        {
            var found = signature.Where(element => element.SystemValue == system).ToArray();
            Require(found.Length == 1 && found[0].ComponentType == type && found[0].SemanticIndex == 0 && found[0].Mask == mask,
                "Camera array depth has an ambiguous or mistyped system signature.");
            return found[0];
        }
        private static bool HalfSum(Node value, Node axis, Node w, Nodes nodes)
        {
            // Converted legacy SPS can retain its explicit identity screen transform.
            // Match these exact operands without rewriting shader code or accepting an
            // arbitrary scale, offset, clip producer or recursive algebraic reduction.
            if (value.Kind == "mad" && value.Children.Length == 3
                && ReferenceEquals(value.Children[1], nodes.Literal(0x3f800000))
                && ReferenceEquals(value.Children[2], nodes.Make("mul", w, nodes.Literal(0))))
                value = value.Children[0];
            var a = nodes.Make("mul", axis, nodes.Literal(0x3f000000)); var b = nodes.Make("mul", w, nodes.Literal(0x3f000000));
            return ReferenceEquals(value, nodes.Make("add", a, b)) || ReferenceEquals(value, nodes.Make("add", b, a));
        }
        private static Node[] MatrixInputs(Node[] components, int register, int row, Node stride)
        {
            var world = new Node[4];
            Require(ReadMatrix(components[0], register, row, stride, 0, world), "Camera array depth clip position is not the declared paired VP transform.");
            Require(Enumerable.Range(1, 3).All(lane => MatrixLane(components[lane], register, row, stride, lane, world)),
                "Camera array depth clip components use different camera or world definitions.");
            return world;
        }
        private static bool MatrixLane(Node value, int register, int row, Node stride, int lane, Node[] world)
        {
            var actual = new Node[4];
            return ReadMatrix(value, register, row, stride, lane, actual) && actual.Zip(world, ReferenceEquals).All(equal => equal);
        }
        private static bool ReadMatrix(Node value, int register, int row, Node stride, int lane, Node[] world)
        {
            for (int element = 3; element >= 0; element--)
            {
                if (element == 1) continue;
                if (value.Kind != "mad" || !MatrixWord(value.Children[0], register, row + element, stride, lane)) return false;
                world[element] = value.Children[1]; value = value.Children[2];
            }
            if (value.Kind != "mul" || !MatrixWord(value.Children[1], register, row + 1, stride, lane)) return false;
            world[1] = value.Children[0]; return true;
        }
        private static bool MatrixWord(Node value, int register, int row, Node stride, int lane)
            => value.Kind == "buffer" && value.Register == register && value.Row == row && value.Lane == lane
                && (stride == null ? value.Children.Length == 0 : value.Children.Length == 1 && ReferenceEquals(value.Children[0], stride));
        private static bool Contains(Node root, Node target)
        {
            var pending = new Stack<Node>(); var visited = new HashSet<int>(); pending.Push(root);
            while (pending.Count != 0) { var node = pending.Pop(); if (ReferenceEquals(node, target)) return true; if (visited.Add(node.Id)) foreach (var child in node.Children) pending.Push(child); }
            return false;
        }
        private sealed class Node
        { internal int Id, Register, Row, Lane; internal string Kind; internal Node[] Children; }
        private sealed class Nodes
        {
            private readonly Dictionary<string, Node> values = new Dictionary<string, Node>();
            internal Node Make(string kind, params Node[] children) => Get(kind, 0, 0, 0, children);
            internal Node Literal(uint value) => Get("literal" + value, 0, 0, 0, Array.Empty<Node>());
            internal Node Input(int stage, uint register, int lane) => Get("input", (int)register, stage, lane, Array.Empty<Node>());
            internal Node Buffer(int register, int row, int lane, Node relative = null) => Get("buffer", register, row, lane, relative == null ? Array.Empty<Node>() : new[] { relative });
            private Node Get(string kind, int register, int row, int lane, Node[] children)
            {
                string key = kind + ":" + register + ":" + row + ":" + lane + ":" + string.Join(",", children.Select(child => child.Id));
                if (!values.TryGetValue(key, out var value)) { value = new Node { Id = values.Count, Kind = kind, Register = register, Row = row, Lane = lane, Children = children }; values.Add(key, value); }
                return value;
            }
        }
        private sealed class Sample
        { internal int Resource, Sampler, Dimension, Opcode; internal Node[] Coordinates, Values; }
        private sealed class Trace
        {
            internal SignatureElement[] Inputs, Outputs;
            internal readonly List<Sample> Samples = new List<Sample>();
            private readonly Nodes nodes;
            private readonly int stage;
            private readonly Instruction[] instructions;
            private readonly Dictionary<ulong, Node> temps = new Dictionary<ulong, Node>(), outputs = new Dictionary<ulong, Node>();
            internal IEnumerable<Node> OutputValues => outputs.Values;
            internal Node Input(uint register, int lane) => nodes.Input(stage, register, lane);
            internal Node Output(uint register, int lane)
            { Require(outputs.TryGetValue(register * 4UL + (uint)lane, out var value), "Camera array depth has an undefined vertex output."); return value; }
            internal void RequireInterpolation(SignatureElement input, int mode)
            {
                var declarations = instructions.Where(instruction => instruction.Opcode >= 98 && instruction.Opcode <= 100
                    && instruction.Operands[0].Indices[0].Immediate == input.Register).ToArray();
                Require(declarations.Length == 1 && declarations[0].Operands[0].Components == input.Mask
                    && (declarations[0].Words[0] >> 11 & 15) == mode,
                    "Camera array depth requires unchanged perspective projected inputs and a flat eye layer.");
            }
            internal Trace(byte[] bytes, int stage, Nodes nodes, bool allowDot2)
            {
                this.nodes = nodes; this.stage = stage;
                var sections = ParseContainer((byte[])bytes.Clone()); ValidateChecksum(bytes);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                instructions = shader.Instructions;
                Require(shader.Version == ((uint)stage << 16 | 0x40u), "Camera array depth requires original SM4 stages.");
                Inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data); Outputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data);
                Require(shader.Instructions.Count(instruction => instruction.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret
                    && !shader.Instructions.Any(instruction => instruction.Opcode == 31 || instruction.Opcode == 18 || instruction.Opcode == 21
                        || instruction.Opcode == 48 || instruction.Opcode == 22 || instruction.Opcode == Break || instruction.Opcode == Continue
                        || DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode)), "Camera array depth requires straight-line reaching definitions.");
                var dimensions = shader.Instructions.Where(instruction => instruction.Opcode == 88).ToDictionary(
                    instruction => (int)instruction.Operands[0].Indices[0].Immediate, instruction => (int)(instruction.Words[0] >> 11 & 31));
                Require(shader.Instructions.Where(instruction => instruction.Opcode == 90)
                    .All(instruction => (instruction.Words[0] >> 11 & 15) == 0),
                    "Camera array depth requires original ordinary sampler declarations.");
                foreach (var instruction in shader.Instructions.Where(instruction => !IsDeclaration(instruction.Opcode) && instruction.Opcode != Ret))
                {
                    int count = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                    Require(count == 1 && (instruction.Opcode == Mov || instruction.Opcode == Add || instruction.Opcode == Mul
                        || instruction.Opcode == Mad || instruction.Opcode == 14 || instruction.Opcode == And
                        || instruction.Opcode == Ishl || instruction.Opcode == 86 || instruction.Opcode == 69
                        || instruction.Opcode == 25 || instruction.Opcode == 52 || instruction.Opcode == 16 || allowDot2 && instruction.Opcode == 15
                        || instruction.Opcode == 75 || instruction.Opcode == 65 || instruction.Opcode == 49
                        || instruction.Opcode == 30 || instruction.Opcode == 43 || instruction.Opcode == 55),
                        "Camera array depth source has an unqualified arithmetic or side-effect instruction.");
                    int consumed = instruction.Opcode == 15 ? 3 : instruction.Opcode == 16 ? 7 : instruction.Operands[0].Components;
                    if (instruction.Opcode == 69)
                    {
                        int dimension = dimensions[(int)instruction.Operands[2].Indices[0].Immediate];
                        Require(dimension == 3 || dimension == 8, "Camera array depth source has an unqualified sampled resource dimension.");
                        consumed = dimension == 8 ? 7 : 3;
                    }
                    var source = new Dictionary<int, Node[]>();
                    for (int position = count; position < instruction.Operands.Length; position++)
                        if (instruction.Operands[position].Kind != Resource && instruction.Operands[position].Kind != Sampler)
                        {
                            Require((instruction.Opcode != And && instruction.Opcode != Ishl && instruction.Opcode != 86)
                                || instruction.Operands[position].Modifier == 0,
                                "Camera array depth integer-bit source operands require no modifiers.");
                            Require(instruction.Opcode != 55 || position != 1 || instruction.Operands[position].Modifier == 0,
                                "Camera array depth MOVC requires an unmodified bit predicate.");
                            source.Add(position, Enumerable.Range(0, 4).Select(lane => (consumed & 1 << lane) == 0
                                ? null : Read(instruction.Operands[position], lane, instruction.Opcode == 30 || instruction.Opcode == 43)).ToArray());
                        }
                    Sample sample = null;
                    if (instruction.Operands.Any(operand => operand.Kind == Resource))
                    {
                        Require(instruction.Opcode == 69 && (instruction.Words[0] & 0x80000000u) == 0,
                            "Camera array depth source has an unqualified resource operation or sample offset.");
                        sample = new Sample { Resource = (int)instruction.Operands[2].Indices[0].Immediate,
                            Sampler = (int)instruction.Operands[3].Indices[0].Immediate, Opcode = instruction.Opcode,
                            Coordinates = source[1].Take(consumed == 7 ? 3 : 2).ToArray(), Values = new Node[4] };
                        sample.Dimension = dimensions[sample.Resource];
                        Require(instruction.Operands[2].Selection == 1 && instruction.Operands[2].Components == 228,
                            "Camera array depth source requires unchanged FLOAT sample result channels.");
                        for (int lane = 0; lane < 4; lane++) sample.Values[lane] = nodes.Make("sample" + stage + ":" + instruction.Offset + ":" + lane, sample.Coordinates);
                        Samples.Add(sample);
                    }
                    foreach (var destination in instruction.Operands.Take(count))
                    {
                        Require((destination.Kind == Temp || destination.Kind == DxbcFormat.Output) && destination.Selection == 0
                            && destination.Indices.Length == 1 && destination.Indices[0].Relative == null,
                            "Camera array depth source has an unqualified destination.");
                        for (int lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0)
                        {
                            string kind = instruction.Opcode == Mov ? null : instruction.Opcode == Add ? "add" : instruction.Opcode == Mul ? "mul"
                                : instruction.Opcode == Mad ? "mad" : instruction.Opcode == 14 ? "div" : instruction.Opcode == And ? "and"
                                : instruction.Opcode == Ishl ? "shl" : instruction.Opcode == 25 ? "exp" : instruction.Opcode == 52 ? "max"
                                : instruction.Opcode == 75 ? "sqrt" : instruction.Opcode == 65 ? "round_ni" : instruction.Opcode == 49 ? "lt"
                                : instruction.Opcode == 30 ? "iadd" : instruction.Opcode == 43 ? "itof" : instruction.Opcode == 55 ? "movc" : "utof";
                            var value = sample != null ? sample.Values[lane] : instruction.Opcode == 15
                                ? nodes.Make("dp2", source[1][0], source[1][1], source[2][0], source[2][1]) : instruction.Opcode == 16
                                ? nodes.Make("dp3", source[1][0], source[1][1], source[1][2], source[2][0], source[2][1], source[2][2])
                                : kind == null ? source[1][lane]
                                : nodes.Make(kind, source.Values.Select(values => values[lane]).ToArray());
                            if ((instruction.Words[0] & 0x2000u) != 0) value = nodes.Make("sat", value);
                            (destination.Kind == Temp ? temps : outputs)[destination.Indices[0].Immediate * 4UL + (uint)lane] = value;
                        }
                    }
                }
            }
            private Node Read(Operand operand, int position, bool integer = false)
            {
                int lane = operand.Selection == 1 ? operand.Components >> (position * 2) & 3 : operand.Selection == 2 ? operand.Components : position;
                Node value;
                if (operand.Kind == Immediate32) value = nodes.Literal(operand.Literals.Length == 1 ? operand.Literals[0] : operand.Literals[lane]);
                else if (operand.Kind == DxbcFormat.Input) value = Input(operand.Indices[0].Immediate, lane);
                else if (operand.Kind == Temp)
                { Require(temps.TryGetValue(operand.Indices[0].Immediate * 4UL + (uint)lane, out value), "Camera array depth reads an undefined temporary lane."); }
                else if (operand.Kind == Cb)
                {
                    Require(operand.Indices[0].Relative == null, "Camera array depth uses a relative buffer register.");
                    var index = operand.Indices[1]; value = nodes.Buffer((int)operand.Indices[0].Immediate, (int)index.Immediate, lane,
                        index.Relative == null ? null : Read(index.Relative, 0));
                }
                else throw new UnsupportedProgramException("Camera array depth uses an unqualified source operand.");
                // IADD and ITOF source negation uses two's complement, not floating-point sign negation.
                if (operand.Modifier == 1) return nodes.Make(integer ? "ineg" : "neg", value);
                if (!integer && (operand.Modifier == 2 || operand.Modifier == 3))
                {
                    value = nodes.Make("abs", value);
                    return operand.Modifier == 3 ? nodes.Make("neg", value) : value;
                }
                Require(operand.Modifier == 0, "Camera array depth uses an unqualified source modifier."); return value;
            }
        }
    }
}
