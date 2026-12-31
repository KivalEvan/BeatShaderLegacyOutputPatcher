using System.Reflection;
using ShaderConversion.Core;

internal static class ResourcePreservationRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        foreach (uint modifier in new[] { 0u, 0x40u, 0x80u, 0xc0u })
        {
            var captured = modifier;
            run("Immediate CB standard source modifier " + modifier + " preserves exact words", () =>
                Accepted(ImmediateProgram(1u | captured), EmptyPlan()));
        }
        run("Immediate CB dynamic modified source preserves exact address and payload", () =>
            Accepted(ImmediateProgram(0xc1u, dynamic: true), EmptyPlan()));
        run("Immediate CB source modifier cannot turn its value into a native eye proof", RejectImmediateEyeFact);
        run("Immediate CB unknown extension bits remain unsupported", () => Rejected(ImmediateProgram(0x101u), EmptyPlan(), "Unsupported operand extension"));
        run("Immediate CB min-precision extension remains unsupported", () => Rejected(ImmediateProgram(0x4001u), EmptyPlan(), "Unsupported operand extension"));
        run("Immediate CB nonuniform extension remains unsupported", () => Rejected(ImmediateProgram(0x20001u), EmptyPlan(), "Unsupported operand extension"));
        run("Immediate CB chained operand extension remains unsupported", () => Rejected(ImmediateProgram(0x80000041u), EmptyPlan(), "Unsupported operand extension"));
        run("Immediate CB modified source still needs its declaration", () => Rejected(ImmediateProgram(0x41u, declared: false), EmptyPlan(), "Undeclared immediate constant buffer"));
        run("Immediate CB modified source still checks static base extent", () => Rejected(ImmediateProgram(0x41u, row: 1), EmptyPlan(), "base row is out of bounds"));
        run("Immediate CB cannot become an instruction destination", RejectImmediateDestination);
        foreach (int dimension in new[] { 3, 6, 8 })
        {
            var captured = dimension;
            run("RESINFO FLOAT view " + dimension + " preserves complete array/cube query", () =>
                Accepted(ResourceProgram(captured, captured), TexturePlan(captured)));
        }
        foreach (uint representation in new[] { 0x800u, 0x1000u })
        {
            var control = representation;
            foreach (int dimension in new[] { 3, 6, 8 })
            {
                var captured = dimension;
                run("RESINFO representation " + control + " preserves extended view " + dimension, () =>
                    Accepted(ResourceProgram(captured, captured, representation: control), TexturePlan(captured)));
            }
            run("RESINFO representation " + control + " preserves ordinary SM4 Texture2D", () =>
                Accepted(ResourceProgram(3, 3, representation: control, extended: false, sm5: false), TexturePlan(3)));
            run("Tessellation decoder retains RESINFO representation " + control, () => CheckTessellationRepresentation(control));
        }
        run("RESINFO reserved representation rejects", () =>
            Rejected(ResourceProgram(3, 3, representation: 0x1800u), TexturePlan(3), "Unsupported RESINFO return representation"));
        run("RESINFO saturation remains unsupported", () =>
            Rejected(ResourceProgram(3, 3, representation: 0x2000u), TexturePlan(3), "Unsupported instruction controls"));
        run("Tessellation RESINFO reserved representation rejects", () => CheckTessellationRepresentation(0x1800u, true));
        run("Tessellation RESINFO saturation rejects", () => CheckTessellationRepresentation(0x2000u, true));
        run("RESINFO UINT cannot establish native eye identity", RejectResourceEyeFact);
        foreach (int dimension in new[] { 6, 8 })
        foreach (uint representation in new[] { 0u, 0x800u, 0x1000u })
        {
            var capturedDimension = dimension; var capturedRepresentation = representation;
            run("RESINFO ordinary view " + dimension + " preserves representation " + representation, () =>
                Accepted(ResourceProgram(capturedDimension, capturedDimension, representation: capturedRepresentation, extended: false),
                    TexturePlan(capturedDimension)));
        }
        run("RESINFO ordinary array still requires matching metadata", () =>
            Rejected(ResourceProgram(8, 8, representation: 0x1000u, extended: false), TexturePlan(3), "texture declaration/metadata mismatch"));
        run("RESINFO array query requires matching dimension declaration", () => Rejected(ResourceProgram(8, 6), TexturePlan(6), "dimension mismatch"));
        run("RESINFO array query requires matching FLOAT return declaration", () => Rejected(ResourceProgram(8, 8, returnType: 0x4444u), TexturePlan(8), "return type mismatch"));
        run("RESINFO array query rejects unknown extension bits", () => Rejected(ResourceProgram(8, 8, dimensionExtra: 0x800000u), TexturePlan(8), "Unsupported sample extension chain"));
        run("RESINFO array query rejects unknown return extension", () => Rejected(ResourceProgram(8, 8, returnExtra: 0x400000u), TexturePlan(8), "Unsupported sample extension chain"));
        run("RESINFO array query requires one original view", () => Rejected(ResourceProgram(8, 8, declared: false), TexturePlan(8), "one declared resource view"));
        run("RESINFO array query rejects duplicate view declarations", () => Rejected(ResourceProgram(8, 8, duplicate: true), TexturePlan(8), "one declared resource view"));
        run("RESINFO array query requires SM5", () => Rejected(ResourceProgram(8, 8, sm5: false), TexturePlan(8), "SM5.0"));
        run("RESINFO array metadata cannot be rebound as Texture2D", () => Rejected(ResourceProgram(8, 8), TexturePlan(3), "texture declaration/metadata mismatch"));
        run("Resource source modifier remains unsupported", RejectResourceModifier);
        run("Sample still requires declared sampler binding", RejectMissingSampler);
    }

    private static Original2021StagePlan EmptyPlan() => new(0, false, [], [], [], null, [], null);
    private static Original2021StagePlan TexturePlan(int dimension) => new(0, false, [],
        [dimension == 8 ? TextureSlot.ForOriginalTexture2DArray(0) : new TextureSlot(0, dimension)], [], null, [], null);
    private static byte[] ImmediateProgram(uint extension, bool dynamic = false, bool declared = true, uint row = 0)
    {
        var instructions = new List<uint[]> { OperandFixtureBuilder.OutputDeclaration(15), OperandFixtureBuilder.TemporaryDeclaration(1) };
        if (declared) instructions.Add([3u << 11 | 53u, 6, 0x3f800000u, 0x80000000u, 0x7fc12345u, 0xffffffffu]);
        if (dynamic) instructions.Add(OperandFixtureBuilder.Instruction(54, OperandFixtureBuilder.Destination(1, 0), OperandFixtureBuilder.ImmediateScalar(uint.MaxValue)));
        uint token = 0x80000000u | 9u << 12 | 1u << 20 | 2u | 1u << 2 | 0xe4u << 4;
        uint[] source = dynamic
            ? [token | 3u << 22, extension, row, 0x0010000au, 0]
            : [token, extension, row];
        instructions.Add(OperandFixtureBuilder.Instruction(54, OperandFixtureBuilder.OutputDestination(15, 0), source));
        instructions.Add(OperandFixtureBuilder.Instruction(62));
        return Program(instructions);
    }

    private static byte[] ResourceProgram(int extensionDimension, int declarationDimension, uint returnType = 0x5555u,
        uint dimensionExtra = 0, uint returnExtra = 0, bool declared = true, bool duplicate = false, bool sm5 = true,
        uint representation = 0, bool extended = true)
    {
        var instructions = new List<uint[]> { OperandFixtureBuilder.OutputDeclaration(15) };
        if (declared) instructions.Add(OperandFixtureBuilder.InstructionWithSuffix((uint)(88 | declarationDimension << 11), [returnType], OperandFixtureBuilder.ResourceOperand(0, true)));
        if (duplicate) instructions.Add(OperandFixtureBuilder.ResourceDeclaration(declarationDimension));
        var words = new List<uint> { 0 };
        if (extended) words.AddRange([0x80000002u | (uint)extensionDimension << 6 | dimensionExtra, 3u | 0x5555u << 6 | returnExtra]);
        words.AddRange(OperandFixtureBuilder.OutputDestination(15, 0));
        words.AddRange(OperandFixtureBuilder.ImmediateScalar(0));
        words.AddRange(OperandFixtureBuilder.ResourceOperand(0));
        words[0] = (extended ? 0x80000000u : 0) | (uint)words.Count << 24 | representation | 61u;
        instructions.Add(words.ToArray()); instructions.Add(OperandFixtureBuilder.Instruction(62));
        return Program(instructions, sm5);
    }

    private static void CheckTessellationRepresentation(uint representation, bool reject = false)
    {
        var instruction = OperandFixtureBuilder.Instruction(61 | checked((int)representation), OperandFixtureBuilder.OutputDestination(15, 0),
            OperandFixtureBuilder.ImmediateScalar(0), OperandFixtureBuilder.ResourceOperand(0));
        var method = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcTessellationFormat", true)!
            .GetMethod("DecodeInstruction", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(uint[]), typeof(int)], null)!;
        try
        {
            var decoded = method.Invoke(null, [instruction, 0])!;
            var retained = (IReadOnlyList<uint>)decoded.GetType().GetField("Words", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(decoded)!;
            if (reject || !instruction.SequenceEqual(retained)) throw new InvalidOperationException("Unexpected RESINFO decoder result");
        }
        catch (TargetInvocationException error) when (reject && error.InnerException?.GetType().Name == "UnsupportedProgramException") { }
    }

    private static void RejectResourceEyeFact()
    {
        var program = Program([
            OperandFixtureBuilder.OutputDeclaration(15), OperandFixtureBuilder.TemporaryDeclaration(1),
            OperandFixtureBuilder.ResourceDeclaration(3),
            OperandFixtureBuilder.InstructionWithSuffix(89u | 0x800u, [], OperandFixtureBuilder.RegisterOperand(8, 2, 0, 15, 0, 2)),
            OperandFixtureBuilder.Instruction(61 | 0x1000, OperandFixtureBuilder.Destination(1, 0),
                OperandFixtureBuilder.ImmediateScalar(0), OperandFixtureBuilder.ResourceOperand(0)),
            OperandFixtureBuilder.Instruction(54, OperandFixtureBuilder.OutputDestination(15, 0), [0x06208e46u, 0, 0, 0x0010000au, 0]),
            OperandFixtureBuilder.Instruction(62)]);
        var plan = new Original2021StagePlan(0, true, [new Original2021Buffer(0, 2, [15, 15])],
            [new TextureSlot(0, 3)], [], 0, [new StereoRowMapping(0, 2, 0)], null);
        Rejected(program, plan, "unknown reaching definition");
    }

    private static void RejectImmediateDestination()
    {
        var program = Program([
            OperandFixtureBuilder.OutputDeclaration(15),
            [3u << 11 | 53u, 6, 0, 0, 0, 0],
            OperandFixtureBuilder.Instruction(54, [0x801090f2u, 0x41u, 0], OperandFixtureBuilder.ImmediateVector(0, 0, 0, 0)),
            OperandFixtureBuilder.Instruction(62)]);
        Rejected(program, EmptyPlan(), "read-only source");
    }

    private static void RejectImmediateEyeFact()
    {
        // The source is shader-owned, even if its literal equals an eye index.
        var program = Program([
            OperandFixtureBuilder.OutputDeclaration(15), OperandFixtureBuilder.TemporaryDeclaration(1),
            OperandFixtureBuilder.InstructionWithSuffix(89u | 0x800u, [], OperandFixtureBuilder.RegisterOperand(8, 2, 0, 15, 0, 2)),
            [3u << 11 | 53u, 6, 0, 0, 0, 0],
            OperandFixtureBuilder.Instruction(54, OperandFixtureBuilder.Destination(1, 0), [0x8010900au, 0x41u, 0]),
            OperandFixtureBuilder.Instruction(54, OperandFixtureBuilder.OutputDestination(15, 0), [0x06208e46u, 0, 0, 0x0010000au, 0]),
            OperandFixtureBuilder.Instruction(62)]);
        var plan = new Original2021StagePlan(0, true, [new Original2021Buffer(0, 2, [15, 15])], [], [], 0,
            [new StereoRowMapping(0, 2, 0)], null);
        Rejected(program, plan, "unknown reaching definition");
    }

    private static void RejectResourceModifier()
    {
        var source = OperandFixtureBuilder.ResourceOperand(0);
        source = new[] { source[0] | 0x80000000u, 0x41u }.Concat(source.Skip(1)).ToArray();
        var program = Program([OperandFixtureBuilder.OutputDeclaration(15), OperandFixtureBuilder.ResourceDeclaration(3),
            OperandFixtureBuilder.Instruction(61, OperandFixtureBuilder.OutputDestination(15, 0), OperandFixtureBuilder.ImmediateScalar(0), source),
            OperandFixtureBuilder.Instruction(62)]);
        Rejected(program, TexturePlan(3), "Unsupported operand extension");
    }

    private static void RejectMissingSampler()
    {
        var program = Program([OperandFixtureBuilder.OutputDeclaration(15), OperandFixtureBuilder.ResourceDeclaration(3),
            OperandFixtureBuilder.Instruction(69, OperandFixtureBuilder.OutputDestination(15, 0), OperandFixtureBuilder.ImmediateVector(0, 0, 0, 0),
                OperandFixtureBuilder.ResourceOperand(0), OperandFixtureBuilder.SamplerOperand(0)), OperandFixtureBuilder.Instruction(62)]);
        Rejected(program, TexturePlan(3), "Undeclared original 2021 sampler");
    }

    private static byte[] Program(IEnumerable<uint[]> instructions, bool sm5 = true)
    {
        var bytes = OperandFixtureBuilder.BuildProgram(0, [],
            [new OperandFixtureBuilder.SignatureEntry("COLOR", 0, 0, 3, 0, 15, 15)], instructions);
        if (sm5)
        {
            int code = checked((int)BitConverter.ToUInt32(bytes, 32));
            bytes[code + 2] = (byte)'E'; bytes[code + 3] = (byte)'X';
            BitConverter.GetBytes(0x50u).CopyTo(bytes, code + 8);
            var checksum = (uint[])typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcChecksum", true)!
                .GetMethod("Compute", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [bytes])!;
            for (int i = 0; i < checksum.Length; i++) BitConverter.GetBytes(checksum[i]).CopyTo(bytes, 4 + i * 4);
        }
        return bytes;
    }

    private static void Accepted(byte[] bytes, Original2021StagePlan plan)
    {
        var original = (byte[])bytes.Clone();
        var result = D3D11Original2021Source.Preserve(bytes, plan);
        if (!result.Success || !bytes.SequenceEqual(original) || !result.Program.SequenceEqual(original))
            throw new InvalidOperationException("Expected byte-identical original source; " + string.Join(" | ", result.Diagnostics));
    }

    private static void Rejected(byte[] bytes, Original2021StagePlan plan, string diagnostic)
    {
        var original = (byte[])bytes.Clone();
        var result = D3D11Original2021Source.Preserve(bytes, plan);
        if (result.Success || result.Program != null || !bytes.SequenceEqual(original)
            || !result.Diagnostics.Any(message => message.Contains(diagnostic, StringComparison.Ordinal)))
            throw new InvalidOperationException("Expected rejection containing '" + diagnostic + "'; " + string.Join(" | ", result.Diagnostics));
    }
}
