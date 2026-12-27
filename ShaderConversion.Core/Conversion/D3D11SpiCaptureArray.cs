using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11SpiCaptureArray
    {
        private const int DclResource = 88, DclSampler = 90, DclPixelInput = 98, DclPixelInputSiv = 100;
        private const int Div = 14, RoundNegativeInfinity = 65, Sample = 69, Utof = 86, Linear = 2, Constant = 1;
        private const uint Texture2D = 3, Texture2DArray = 8, ResourceDimensionMask = 31u << 11;
        private const uint ControlsMask = 0x80fff800u;
        private const uint Half = 0x3f000000, NegativeHalf = 0xbf000000;
        private const int InputSignatureHeader = 8, InputSignatureStride = 24, InputSignatureReadMask = 21;

        // The caller supplies the independently validated binding and native field metadata.
        // The current full-eye viewport, orientation and resource lifetime remain runtime requirements.
        internal static byte[] Convert(byte[] vertex, byte[] pixel, int texture, int sampler,
            (int Register, int Row)? projectionSign, int stereoVpRegister,
            IReadOnlyList<(int Register, int Row, int Lane)> floatScalars, (int Register, int Row)? sharedTexels = null)
        {
            Require(texture is >= 0 and < 128 && sampler is >= 0 and < 16, "Invalid capture slots.");
            Validate(vertex);
            Validate(pixel);
            var vsSections = ParseContainer(vertex);
            var psSections = ParseContainer(pixel);
            Require(psSections.All(section => section.Tag is "ISGN" or "OSGN" or "SHDR" or "SHEX"),
                "Pixel contains reflection or additional chunks requiring independent update.");
            var vs = DecodeShader(DxbcProgramModel.ShaderSection(vsSections).Data);
            var code = DxbcProgramModel.ShaderSection(psSections);
            var ps = DecodeShader(code.Data);
            DxbcProgramModel.RequireStage(vs.Version, 1);
            DxbcProgramModel.RequireStage(ps.Version, 0);
            var vsInputs = DecodeSignature(vsSections.Single(section => section.Tag == "ISGN").Data);
            var vsOutputs = DecodeSignature(vsSections.Single(section => section.Tag == "OSGN").Data);
            var inputSignature = psSections.Single(section => section.Tag == "ISGN");
            var psInputs = DecodeSignature(inputSignature.Data);

            var vertexLayers = vsOutputs.Where(element => element.SystemValue == RenderTargetArrayIndex).ToArray();
            Require(vertexLayers.Length == 1 && vertexLayers[0].Mask == 1 && vertexLayers[0].ComponentType == 1
                && vertexLayers[0].SemanticIndex == 0, "Capture needs a unique scalar vertex array-layer output.");
            var vertexLayer = vertexLayers[0];
            var layers = psInputs.Where(element => element.SystemValue == RenderTargetArrayIndex).ToArray();
            Require(layers.Length <= 1, "Capture needs an unambiguous pixel array-layer semantic.");
            uint layer = vertexLayer.Register;
            Require(psInputs.Count(element => element.Register == layer) == layers.Length
                && (layers.Length == 0 || layers[0].Register == layer && layers[0].Mask == 1 && layers[0].UsedMask is 0 or 1),
                "Pixel array-layer input conflicts with the linked vertex layer.");
            bool alreadyReadLayer = layers.Length == 1 && layers[0].UsedMask == 1;
            Require(alreadyReadLayer || ps.Instructions.All(instruction => instruction.Operands.SelectMany(operand => operand.Walk())
                .All(operand => !IsRegister(operand, Input, layer))), "Original code already refers to the array-layer input.");
            var declarations = ps.Instructions.Where(instruction => (instruction.Opcode == DclResource
                    && IsRegister(instruction.Operands[0], Resource, (uint)texture))
                || (instruction.Opcode == DclSampler && IsRegister(instruction.Operands[0], Sampler, (uint)sampler))).ToArray();
            Require(declarations.Length == 2 && declarations.Count(instruction => instruction.Opcode == DclResource) == 1,
                "Expected one texture declaration and one sampler declaration.");
            var resource = declarations.Single(instruction => instruction.Opcode == DclResource);
            var samplerDeclaration = declarations.Single(instruction => instruction.Opcode == DclSampler);
            Require((resource.Words[0] & ControlsMask) == Texture2D << 11 && resource.Suffix[0] == 0x5555u
                && (samplerDeclaration.Words[0] & ControlsMask) == 0,
                "Expected an ordinary FLOAT Texture2D declaration and ordinary sampler.");

            var vertexValues = new StraightValues(vs);
            var position = vsOutputs.Single(element => element.SystemValue == Position);
            Require(position.ComponentType == 3 && (position.Mask & 11) == 11, "Linked vertex position requires Float32 XYW.");
            var clipX = vertexValues.Read(Output, position.Register, 0);
            var clipY = vertexValues.Read(Output, position.Register, 1);
            var clipW = vertexValues.Read(Output, position.Register, 3);

            var captureSamples = new Dictionary<Instruction, bool>();
            bool proveTexelReads = false;

            for (int index = 0; index < ps.Instructions.Length; index++)
            {
                var instruction = ps.Instructions[index];
                if (IsDeclaration(instruction.Opcode)) continue;
                var uses = instruction.Operands.SelectMany(operand => operand.Walk())
                    .Where(operand => IsRegister(operand, Resource, (uint)texture)).ToArray();
                if (uses.Length == 0) continue;
                Require(uses.Length == 1 && Plain(instruction, Sample, 4) && uses[0] == instruction.Operands[2]
                    && IsRegister(instruction.Operands[3], Sampler, (uint)sampler),
                    "Capture resource use is not a plain sample on the pinned sampler.");
                var coordinates = instruction.Operands[1];
                Require(coordinates.Modifier == 0 && coordinates.Selection == 1 && IsRegister(coordinates, Temp),
                    "Capture sample needs direct unmodified temporary coordinates.");
                int uLane = Lane(coordinates, 0), vLane = Lane(coordinates, 1);
                if (!proveTexelReads)
                {
                    try
                    {
                        var division = ps.Instructions[index - 1];
                        Require(Plain(division, Div, 3) && IsRegister(division.Operands[0], Temp, coordinates.Indices[0].Immediate)
                            && (division.Operands[0].Components & ((1 << uLane) | (1 << vLane))) == ((1 << uLane) | (1 << vLane)),
                            "Capture sample must immediately use a projective divide.");
                        if (IsRegister(division.Operands[1], Input))
                            RequireLinkedViewport(division, uLane, vLane, vertexValues, ps, psInputs, vsOutputs,
                                clipX, clipY, clipW, projectionSign);
                        else if (!alreadyReadLayer)
                            RequireCroppedViewport(division, uLane, vLane, vertexValues, ps, psInputs, vsInputs,
                                vsOutputs, clipX, clipY, clipW, projectionSign, texture);
                        else
                            RequireReprojectedViewport(stereoVpRegister, floatScalars, ps, psInputs, vsOutputs,
                                coordinates, layer, instruction);
                    }
                    catch (UnsupportedProgramException error) when (error.Kind == ProgramRejectionKind.Unsupported
                        && !alreadyReadLayer && sharedTexels.HasValue)
                    {
                        // Recheck every read together. Divided lanes can be consumed after other samples.
                        proveTexelReads = true;
                    }
                }
                // Reuse z only if it has no subsequent observer on the current execution path.
                var destination = instruction.Operands[0];
                bool immediatelyReturns = index + 1 < ps.Instructions.Length && ps.Instructions[index + 1].Opcode == Ret;
                bool overwritesZ = IsRegister(destination, Temp, coordinates.Indices[0].Immediate) && (destination.Components & 4) != 0;
                captureSamples.Add(instruction, uLane != 2 && vLane != 2 && (overwritesZ || immediatelyReturns));
            }
            Require(captureSamples.Count != 0, "Capture resource has no proved sample.");

            if (proveTexelReads)
                RequireTexelReads(ps, psInputs, vsOutputs, vertexValues, clipX, clipY, clipW, projectionSign,
                    sharedTexels.Value, captureSamples);

            uint fresh = 0;
            bool needsFresh = captureSamples.Values.Any(inPlace => !inPlace);
            if (needsFresh)
            {
                var temps = ps.Instructions.Single(instruction => instruction.Opcode == DclTemps);
                fresh = temps.Suffix[0];
                Require(fresh < 4096 && ps.Instructions.All(instruction => instruction.Opcode != DclIndexableTemp),
                    "Capture coordinate temporary would exceed the bounded register layout.");
            }

            var instructions = new List<Instruction>(ps.Instructions.Length + 1 + captureSamples.Count * 2);
            var lastInput = alreadyReadLayer ? null : ps.Instructions.Last(instruction => instruction.Opcode is >= DclPixelInput and <= DclPixelInputSiv);
            foreach (var instruction in ps.Instructions)
            {
                if (instruction == resource)
                    instructions.Add(WithFirstWord(instruction, (instruction.Words[0] & ~ResourceDimensionMask) | Texture2DArray << 11));
                else if (needsFresh && instruction.Opcode == DclTemps)
                    instructions.Add(NewInstruction(DclTemps, Array.Empty<uint[]>(), new[] { fresh + 1 }));
                else if (captureSamples.TryGetValue(instruction, out bool inPlace))
                {
                    var coordinate = instruction.Operands[1];
                    uint register = inPlace ? coordinate.Indices[0].Immediate : fresh;
                    if (!inPlace)
                        instructions.Add(NewInstruction(Mov, new[] { Destination(register, 3), coordinate.Words }));
                    instructions.Add(NewInstruction(Utof, new[] { Destination(register, 4), Register(Input, layer, false) }));
                    var words = (uint[])instruction.Words.Clone();
                    if (inPlace)
                        words[coordinate.Start] = (words[coordinate.Start] & ~(3u << 8)) | (2u << 8);
                    else
                        words[coordinate.Start] = (words[coordinate.Start] & ~(255u << 4)) | (36u << 4);
                    words[coordinate.Start + 1] = register;
                    instructions.Add(DecodeInstruction(words));
                }
                else instructions.Add(instruction);

                if (instruction == lastInput)
                {
                    var declaration = NewInstruction(DclPixelInputSiv, new[] { Register(Input, layer, true) }, new[] { RenderTargetArrayIndex });
                    instructions.Add(WithFirstWord(declaration, declaration.Words[0] | (uint)Constant << 11));
                }
            }
            if (layers.Length == 0)
                inputSignature.Data = AppendSignature(inputSignature.Data, vertexLayer.Name, RenderTargetArrayIndex, (int)layer, 1);
            else if (!alreadyReadLayer)
                inputSignature.Data[InputSignatureHeader + Array.IndexOf(psInputs, layers[0]) * InputSignatureStride + InputSignatureReadMask] = 1;
            code.Data = EncodeDecodedShader(ps.Version, instructions);
            return SerializeContainer(psSections);
        }

        // Only a full, undistorted projection can be replaced by reading the
        // destination in the output merger. Share the array conversion's value proof.
        internal static void RequireSpriteProjection(byte[] vertex, Shader pixel, SignatureElement[] inputs,
            Instruction division, (int Register, int Row)? projectionSign)
        {
            var sections = ParseContainer(vertex);
            var outputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data);
            var position = outputs.Single(element => element.SystemValue == Position);
            Require(position.ComponentType == 3 && (position.Mask & 11) == 11, "Sprite clip position requires Float32 XYW.");
            var values = new StraightValues(BorrowDecodedShader(DxbcProgramModel.ShaderSection(sections).Data));
            RequireLinkedViewport(division, 0, 1, values, pixel, inputs, outputs, values.Read(Output, position.Register, 0),
                values.Read(Output, position.Register, 1), values.Read(Output, position.Register, 3), projectionSign);
        }

        private static void RequireLinkedViewport(Instruction division, int uLane, int vLane, StraightValues vertex, Shader pixel,
            SignatureElement[] pixelInputs, SignatureElement[] vertexOutputs, Value clipX, Value clipY, Value clipW,
            (int Register, int Row)? projectionSign)
        {
            var numerator = division.Operands[1];
            var denominator = division.Operands[2];
            Require(IsRegister(numerator, Input) && IsRegister(denominator, Input, numerator.Indices[0].Immediate)
                && numerator.Modifier == 0 && denominator.Modifier == 0 && Lane(numerator, uLane) == 0
                && Lane(numerator, vLane) == 1 && Lane(denominator, uLane) == 3 && Lane(denominator, vLane) == 3,
                "Capture sample does not divide the linked varying XY by its W.");
            var producer = LinkedVarying(numerator.Indices[0].Immediate, 11, pixel, pixelInputs, vertexOutputs);
            RequireFullEyeVarying(vertex, producer, clipX, clipY, clipW, projectionSign);
        }

        private static void RequireFullEyeVarying(StraightValues vertex, SignatureElement producer,
            Value clipX, Value clipY, Value clipW, (int Register, int Row)? projectionSign)
        {
            var x = vertex.Read(Output, producer.Register, 0);
            var y = vertex.Read(Output, producer.Register, 1);
            var w = vertex.Read(Output, producer.Register, 3);
            var halfW = Product(clipW, Literal(Half));
            Require(Value.Compare(w, clipW) == 0 && Value.Compare(x, Sum(Product(clipX, Literal(Half)), halfW)) == 0,
                "Capture U is not the full-width clip-space projection.");
            if (Value.Compare(y, Sum(Product(clipY, Literal(NegativeHalf)), halfW)) == 0)
                return;
            Require(projectionSign.HasValue && Value.Compare(y, Sum(Product(Product(clipY,
                BufferValue((uint)projectionSign.Value.Register, (uint)projectionSign.Value.Row, 0)), Literal(Half)), halfW)) == 0,
                "Capture V requires a canonical flip or the native camera projection sign.");
        }

        // Some original programs project a fixed quadrant of the full-eye screen
        // varying and add mesh-UV refraction. Keep that crop and offset exactly.
        private static void RequireCroppedViewport(Instruction division, int uLane, int vLane, StraightValues vertex,
            Shader pixel, SignatureElement[] pixelInputs, SignatureElement[] vertexInputs, SignatureElement[] vertexOutputs,
            Value clipX, Value clipY, Value clipW, (int Register, int Row)? projectionSign, int captureTexture)
        {
            var divisor = division.Operands[2];
            Require(IsRegister(divisor, Input) && divisor.Modifier == 0 && Lane(divisor, uLane) == 3 && Lane(divisor, vLane) == 3,
                "Capture offset requires division by the linked screen W.");
            uint screen = divisor.Indices[0].Immediate;
            var producer = LinkedVarying(screen, 11, pixel, pixelInputs, vertexOutputs);
            RequireFullEyeVarying(vertex, producer, clipX, clipY, clipW, projectionSign);
            var pixelValues = new StraightValues(pixel, division);
            var w = InputValue(screen, 3);
            var translatedW = Product(w, Literal(Half));
            RequireAxis(uLane, Sum(Product(InputValue(screen, 0), Literal(Half)), translatedW));
            RequireAxis(vLane, Sum(Product(InputValue(screen, 1), Literal(NegativeHalf)), translatedW));

            void RequireAxis(int lane, Value basis)
            {
                var value = pixelValues.ReadBefore(division.Operands[1], lane, division);
                Require(value.Kind == MultiplyAddKind && Value.Compare(value.B, basis) == 0,
                    "Capture offset must add to the original fixed screen crop.");
                var offset = value.A;
                if (!SplitW(offset, out var other))
                {
                    // Original shader may gate a homogeneous refraction displacement before the add.
                    Require(offset.Kind == ProductKind, "Capture refraction lacks its linked homogeneous scale.");
                    if (SplitW(offset.A, out other)) other = Product(other, offset.B);
                    else if (SplitW(offset.B, out other)) other = Product(other, offset.A);
                    else throw new UnsupportedProgramException("Capture refraction lacks its linked homogeneous scale.");
                }
                Require(pixelValues.DependsOnlyOn(other, MeshVarying, captureTexture),
                    "Capture refraction uses screen or unqualified inputs outside its projected crop.");
            }

            bool SplitW(Value product, out Value other)
            {
                other = null;
                if (product.Kind != ProductKind) return false;
                if (Value.Compare(product.A, w) == 0) other = product.B;
                else if (Value.Compare(product.B, w) == 0) other = product.A;
                return other != null;
            }

            bool MeshVarying(uint register, int lane)
            {
                if (register == screen) return false;
                var input = pixelInputs.SingleOrDefault(element => element.Register == register
                    && element.SystemValue == 0 && element.ComponentType == 3 && (element.UsedMask & (1 << lane)) != 0);
                if (input == null || !input.Name.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase)) return false;
                var linked = LinkedVarying(register, 1 << lane, pixel, pixelInputs, vertexOutputs);
                return vertex.DependsOnlyOn(vertex.Read(Output, linked.Register, lane), (id, component) =>
                    vertexInputs.Any(element => element.Register == id && element.SystemValue == 0 && element.ComponentType == 3
                        && (element.UsedMask & (1 << component)) != 0
                        && element.Name.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase)), -1);
            }
        }

        private static void RequireReprojectedViewport(int stereoVpRegister,
            IReadOnlyList<(int Register, int Row, int Lane)> floatScalars, Shader pixel, SignatureElement[] pixelInputs,
            SignatureElement[] vertexOutputs, Operand coordinate, uint layer, Instruction sample)
        {
            Require(stereoVpRegister >= 0 && floatScalars != null && floatScalars.Count <= 64,
                "World reprojection needs qualified stereo VP and bounded float scalar fields.");
            var values = new StraightValues(pixel);
            var actualX = values.ReadBefore(coordinate, 0, sample);
            var actualY = values.ReadBefore(coordinate, 1, sample);
            var offset = Binary(Ishl, Binary(And, InputValue(layer, 0), Literal(1)), Literal(2));
            Value Matrix(int column, uint lane) => BufferValue((uint)stereoVpRegister, (uint)(24 + column), lane, offset);
            foreach (var input in pixelInputs.Where(element => element.SystemValue == 0 && (element.UsedMask & 7) == 7))
            foreach (var scalar in floatScalars)
            {
                var step = BufferValue((uint)scalar.Register, (uint)scalar.Row, (uint)scalar.Lane);
                Value Grid(uint lane) => Product(Unary(RoundNegativeInfinity, Binary(Div, InputValue(input.Register, lane), step)), step);
                var gx = Grid(0);
                var gy = Grid(1);
                var gz = Grid(2);
                Value Clip(uint lane)
                {
                    var y = Product(gy, Matrix(1, lane));
                    var xy = MultiplyAdd(Matrix(0, lane), gx, y);
                    var xyz = MultiplyAdd(Matrix(2, lane), gz, xy);
                    return Sum(xyz, Matrix(3, lane));
                }
                var w = Clip(3);
                var halfW = Product(w, Literal(Half));
                var x = Binary(Div, Sum(halfW, Product(Clip(0), Literal(Half))), w);
                var y = Binary(Div, Sum(halfW, Product(Clip(1), Literal(NegativeHalf))), w);
                if (Value.Compare(actualX, x) != 0 || Value.Compare(actualY, y) != 0) continue;
                LinkedVarying(input.Register, 7, pixel, pixelInputs, vertexOutputs);
                return;
            }
            throw new UnsupportedProgramException("Capture samples do not use the same-eye world-grid screen reprojection.");
        }

        private static SignatureElement LinkedVarying(uint register, int mask, Shader pixel,
            SignatureElement[] pixelInputs, SignatureElement[] vertexOutputs)
        {
            var varying = pixelInputs.Single(element => element.Register == register && (element.UsedMask & mask) == mask);
            var producer = vertexOutputs.Single(element => element.Name.Equals(varying.Name, StringComparison.OrdinalIgnoreCase)
                && element.SemanticIndex == varying.SemanticIndex);
            Require(varying.ComponentType == 3 && varying.SystemValue == 0 && producer.ComponentType == 3 && producer.SystemValue == 0
                && producer.Register == varying.Register && (producer.Mask & ~producer.UsedMask & mask) == mask
                && pixel.Instructions.Count(candidate => candidate.Opcode == DclPixelInput
                    && (candidate.Words[0] >> 11 & 15) == Linear && IsRegister(candidate.Operands[0], Input, register)
                    && (candidate.Operands[0].Components & mask) == mask) == 1,
                "Projective sample requires a linked perspective-interpolated varying.");
            return producer;
        }

        private static void Validate(byte[] bytes)
        {
            var proof = D3D11ProgramValidator.Validate(bytes);
            Require(proof.Success, "Original DXBC validation failed: " + string.Join("; ", proof.Diagnostics));
        }

        private static Instruction WithFirstWord(Instruction original, uint word)
        {
            var words = (uint[])original.Words.Clone();
            words[0] = word;
            return DecodeInstruction(words);
        }

        private static uint[] Destination(uint register, uint mask) => new[] { 0x100002u | (mask << 4), register };
        private static bool Plain(Instruction instruction, int opcode, int arity)
            => instruction.Opcode == opcode && instruction.Operands.Length == arity && (instruction.Words[0] & ControlsMask) == 0;

        private static int Lane(Operand operand, int lane)
        {
            Require(operand.Selection is 1 or 2, "Value needs a swizzle or one selected component.");
            return operand.Selection == 1 ? (operand.Components >> (2 * lane)) & 3 : operand.Components;
        }

        private sealed class Value
        {
            private readonly (int Kind, uint First, uint Second, uint Third) key;
            internal readonly Value A, B;
            internal int Kind => key.Kind;
            internal uint First => key.First;
            internal uint Second => key.Second;

            internal Value(int kind, uint first, uint second, uint third, Value a = null, Value b = null)
            {
                key = (kind, first, second, third);
                A = a;
                B = b;
            }

            internal static int Compare(Value left, Value right)
            {
                if (ReferenceEquals(left, right)) return 0;
                if (left == null) return -1;
                if (right == null) return 1;
                int rank = left.key.CompareTo(right.key);
                if (rank != 0) return rank;
                rank = Compare(left.A, right.A);
                return rank != 0 ? rank : Compare(left.B, right.B);
            }
        }

        private const int LiteralKind = 1, BufferKind = 2, InstructionKind = 3, ProductKind = 4, SumKind = 5, InputKind = 6,
            UnaryKind = 7, BinaryKind = 8, MultiplyAddKind = 9;
        private static Value Literal(uint bits) => new Value(LiteralKind, bits, 0, 0);
        private static Value BufferValue(uint register, uint row, uint lane, Value index = null) => new Value(BufferKind, register, row, lane, index);
        private static Value InputValue(uint register, uint lane) => new Value(InputKind, register, lane, 0);
        private static Value Unary(int opcode, Value input) => new Value(UnaryKind, (uint)opcode, 0, 0, input);
        private static Value Binary(int opcode, Value left, Value right) => new Value(BinaryKind, (uint)opcode, 0, 0, left, right);
        private static Value MultiplyAdd(Value left, Value right, Value addend)
            => new Value(MultiplyAddKind, 0, 0, 0, Product(left, right), addend);
        private static Value Product(Value left, Value right) => Commutative(ProductKind, left, right);
        private static Value Sum(Value left, Value right) => Commutative(SumKind, left, right);
        private static Value Commutative(int kind, Value left, Value right)
            => Value.Compare(left, right) > 0 ? new Value(kind, 0, 0, 0, right, left) : new Value(kind, 0, 0, 0, left, right);

        private sealed class StraightValues
        {
            private readonly Instruction[] _code;
            private readonly Shader _shader;
            private int _work;

            internal StraightValues(Shader shader, Instruction stop = null)
            {
                _shader = shader;
                int end = stop == null ? shader.Instructions.Length - 1 : Array.IndexOf(shader.Instructions, stop);
                Require(end >= 0 && (stop != null || shader.Instructions[end].Opcode == Ret),
                    "Viewport endpoint must be the exact divide or terminal return.");
                var flow = DxbcStructuredControlFlow.Create(shader);
                for (int index = 0; index < end; index++)
                {
                    var successors = flow.Successors[index];
                    Require(successors.Length == 1 && successors[0] == index + 1,
                        "Viewport value proof needs a straight-line path to the coordinate.");
                }
                _code = shader.Instructions.Take(end + 1).Where(instruction => !IsDeclaration(instruction.Opcode)).ToArray();
                Require(_code.Length is > 1 and <= 256 && _code.Take(_code.Length - 1).All(instruction =>
                    Destinations(instruction).Count(destination => destination.Kind != Null) == 1
                    && Destinations(instruction).All(destination => destination.Kind == Null
                        || (IsRegister(destination, Temp) || IsRegister(destination, Output)) && destination.Selection == 0)),
                    "Viewport value proof needs a bounded straight-line block.");
            }

            private static IEnumerable<Operand> Destinations(Instruction instruction)
                => instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode));

            internal bool DependsOnlyOn(Value value, Func<uint, int, bool> input, int captureTexture)
            {
                RequireLimit(++_work <= 4096, "Viewport offset proof exceeded its dataflow budget.");
                if (value == null || value.Kind == LiteralKind) return true;
                if (value.Kind == InputKind) return input(value.First, (int)value.Second);
                if (value.Kind == BufferKind) return value.A == null;
                if (value.Kind != InstructionKind)
                    return DependsOnlyOn(value.A, input, captureTexture) && DependsOnlyOn(value.B, input, captureTexture);

                var instruction = _code[value.First];
                int count = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                if (Plain(instruction, Sample, 4))
                {
                    var resource = instruction.Operands[2];
                    if (captureTexture < 0 || !IsRegister(resource, Resource) || resource.Indices[0].Immediate == captureTexture
                        || !_shader.Instructions.Any(op => op.Opcode == DclResource
                            && (op.Words[0] & ResourceDimensionMask) == Texture2D << 11
                            && IsRegister(op.Operands[0], Resource, resource.Indices[0].Immediate))) return false;
                    return Source(instruction.Operands[1], 0) && Source(instruction.Operands[1], 1);
                }
                if (instruction.Opcode != MovC && instruction.Opcode != Mov && instruction.Opcode != 49 && instruction.Opcode != 29)
                    return false;
                for (int operand = count; operand < instruction.Operands.Length; operand++)
                    if (!Source(instruction.Operands[operand], (int)value.Second)) return false;
                return true;

                bool Source(Operand operand, int lane) => DependsOnlyOn(ReadSource(operand, lane, (int)value.First), input, captureTexture);
            }

            internal Value Read(int kind, uint register, int lane) => Read(kind, register, lane, _code.Length - 1);

            internal Value ReadBefore(Operand operand, int lane, Instruction before)
            {
                int index = Array.IndexOf(_code, before);
                Require(index >= 0, "Sample is missing from the viewport value block.");
                return ReadSource(operand, lane, index);
            }


            private Value Read(int kind, uint register, int lane, int before)
            {
                RequireLimit(++_work <= 4096, "Vertex viewport proof exceeded its dataflow budget.");
                for (int index = before - 1; index >= 0; index--)
                {
                    var instruction = _code[index];
                    if (!Destinations(instruction).Any(destination => IsRegister(destination, kind, register)
                        && (destination.Components & (1 << lane)) != 0)) continue;
                    if (Plain(instruction, Mov, 2)) return ReadSource(instruction.Operands[1], lane, index);
                    if (Plain(instruction, Mul, 3))
                        return Product(ReadSource(instruction.Operands[1], lane, index), ReadSource(instruction.Operands[2], lane, index));
                    if (Plain(instruction, Add, 3))
                        return Sum(ReadSource(instruction.Operands[1], lane, index), ReadSource(instruction.Operands[2], lane, index));
                    if (Plain(instruction, Mad, 4))
                        return MultiplyAdd(ReadSource(instruction.Operands[1], lane, index), ReadSource(instruction.Operands[2], lane, index),
                            ReadSource(instruction.Operands[3], lane, index));
                    if ((instruction.Opcode == Div || instruction.Opcode == Ishl || instruction.Opcode == And)
                        && Plain(instruction, instruction.Opcode, 3))
                        return Binary(instruction.Opcode, ReadSource(instruction.Operands[1], lane, index),
                            ReadSource(instruction.Operands[2], lane, index));
                    if (Plain(instruction, RoundNegativeInfinity, 2))
                        return Unary(RoundNegativeInfinity, ReadSource(instruction.Operands[1], lane, index));
                    return new Value(InstructionKind, (uint)index, (uint)lane, 0);
                }
                throw new UnsupportedProgramException("Vertex viewport lane has no reaching definition.");
            }

            private Value ReadSource(Operand operand, int lane, int before)
            {
                var value = ReadUnmodifiedSource(operand, lane, before);
                return operand.Modifier == 0 ? value : Unary(256 + operand.Modifier, value);
            }

            private Value ReadUnmodifiedSource(Operand operand, int lane, int before)
            {
                if (operand.Kind == Immediate32)
                    return Literal(operand.Literals[operand.Literals.Length == 1 ? 0 : lane]);
                int component = Lane(operand, lane);
                if (IsRegister(operand, Temp)) return Read(Temp, operand.Indices[0].Immediate, component, before);
                if (operand.Kind == Cb && operand.Indices[0].Relative == null)
                {
                    var row = operand.Indices[1];
                    var relative = row.Relative == null ? null : ReadSource(row.Relative, 0, before);
                    return BufferValue(operand.Indices[0].Immediate, row.Immediate, (uint)component, relative);
                }
                if (IsRegister(operand, Input)) return InputValue(operand.Indices[0].Immediate, (uint)component);
                throw new UnsupportedProgramException("Vertex viewport arithmetic has unsupported operands.");
            }
        }
    }
}
