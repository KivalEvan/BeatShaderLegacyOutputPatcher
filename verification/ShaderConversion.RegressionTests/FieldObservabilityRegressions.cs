using System.Collections;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class FieldObservabilityRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Read field reaching only an unused varying needs no value proof", () =>
        {
            var vertex = Vertex(); var pixel = Pixel();
            var beforeVertex = (byte[])vertex.Clone(); var beforePixel = (byte[])pixel.Clone();
            var result = Prove(vertex, [pixel], 0, 8, out bool read);
            Check(result.Success && read, Describe(result));
            Check(vertex.SequenceEqual(beforeVertex) && pixel.SequenceEqual(beforePixel), "Read-only proof changed the source programs.");
        });
        run("Unread field range is distinguished from an unobservable read", () =>
        {
            var result = Prove(Vertex(), [Pixel()], 8, 8, out bool read);
            Check(result.Success && !read, Describe(result));
        });
        run("A consumed linked varying retains the field obligation", () => Rejected(Vertex(), [Pixel(consume: true)]));
        run("One consuming fragment defeats an otherwise unused selector set", () => Rejected(Vertex(), [Pixel(), Pixel(consume: true)]));
        run("Linked semantics remain observable across different registers", () => Rejected(Vertex(), [Pixel(consume: true, inputRegister: 2)]));
        run("Rasterizer position cannot depend on an unserviced field", () => Rejected(Vertex(positionUsesField: true), [Pixel()]));
        run("Unknown vertex control flow cannot establish field unobservability", () => Rejected(Vertex(conditional: true), [Pixel()]));
        run("Field-dependent indexing of another buffer remains observable", () => Rejected(IndirectVertex(true), [Pixel()]));
        run("An independent other-buffer index does not taint an unused varying", () =>
        {
            var result = Prove(IndirectVertex(false), [Pixel()], 0, 8, out bool read);
            Check(result.Success && read, Describe(result));
        });
        run("Field range must remain within the declared constant buffer", () => InvalidRange(12, 8));
        run("Field range requires four-byte alignment", () => InvalidRange(1, 4));
        run("Field proof requires a nonempty linked fragment set", () => Rejected(Vertex(), []));
        run("Fragment budget is checked before enumerating programs", () =>
        {
            var result = Prove(Vertex(), new OverBudgetPrograms(), 0, 8, out bool read);
            Check(result.RejectionKind == ProgramRejectionKind.ResourceLimit && !read, Describe(result));
        });
        run("Field proof rejects a corrupted source checksum", () =>
        {
            var source = Vertex(); source[^1] ^= 1;
            var result = Prove(source, [Pixel()], 0, 8, out bool read);
            Check(result.RejectionKind == ProgramRejectionKind.InvalidData && !read, Describe(result));
        });
        run("Field proof cannot reinterpret a fragment as a vertex", () =>
        {
            var result = Prove(Pixel(), [Pixel()], 0, 8, out bool read);
            Check(result.RejectionKind == ProgramRejectionKind.InvalidData && !read, Describe(result));
        });
        run("Null field-proof inputs retain argument errors", () =>
        {
            Check(Catch(() => Prove(null!, [Pixel()], 0, 8, out _)) is ArgumentNullException, "Null vertex did not retain its argument error.");
            Check(Catch(() => Prove(Vertex(), [null!], 0, 8, out _)) is ArgumentNullException, "Null fragment did not retain its argument error.");
        });
    }

    private static ProgramValidationResult Prove(byte[] vertex, IReadOnlyList<byte[]> pixels, int offset, int count, out bool read)
        => D3D11ProgramRetargeter.ValidateUnobservableVertexField(vertex, pixels, 0, offset, count, out read);

    private static void Rejected(byte[] vertex, IReadOnlyList<byte[]> pixels)
    {
        var result = Prove(vertex, pixels, 0, 8, out bool read);
        Check(result.RejectionKind == ProgramRejectionKind.Unsupported && !read, Describe(result));
    }
    private static void InvalidRange(int offset, int count)
    {
        var result = Prove(Vertex(), [Pixel()], offset, count, out bool read);
        Check(result.RejectionKind == ProgramRejectionKind.InvalidData && !read, Describe(result));
    }
    private static string Describe(ProgramValidationResult result)
        => $"Expected field proof outcome was not established: {result.RejectionKind}; {string.Join("; ", result.Diagnostics)}";

    private static byte[] Vertex(bool positionUsesField = false, bool conditional = false)
    {
        var instructions = new List<uint[]>
        {
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, 1)),
            InstructionWithSuffix(103, [1], OutputDestination(15, 0)),
            OutputDeclaration(3, 1),
            Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0x3f800000))
        };
        if (conditional) instructions.Add(InstructionWithSuffix(31 | 1u << 18, [], ImmediateScalar(1)));
        instructions.Add(Instruction(54, OutputDestination(3, positionUsesField ? 0u : 1u), RegisterOperand(8, 2, 1, 0xe4, 0, 0)));
        if (conditional) instructions.Add(Instruction(21));
        instructions.Add(Instruction(62));
        return BuildProgram(1, [], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0),
            new SignatureEntry("TEXCOORD", 9, 0, 3, 1, 3, positionUsesField ? 3 : 0)], instructions);
    }

    private static byte[] Pixel(bool consume = false, uint inputRegister = 1)
    {
        var instructions = new List<uint[]> { OutputDeclaration(15) };
        if (consume) instructions.Insert(0, InstructionWithSuffix(98 | 2u << 11, [], RegisterOperand(1, 2, 0, 3, inputRegister)));
        instructions.Add(Instruction(54, OutputDestination(15, 0), ImmediateVector(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000)));
        if (consume) instructions.Add(Instruction(54, OutputDestination(3, 0), InputSwizzle(inputRegister)));
        instructions.Add(Instruction(62));
        return BuildProgram(0, [new SignatureEntry("TEXCOORD", 9, 0, 3, inputRegister, 3, consume ? 3 : 0)],
            [new SignatureEntry("SV_Target", 0, 64, 3, 0, 15, 0)], instructions);
    }

    private static byte[] IndirectVertex(bool fieldControlsIndex)
    {
        var relativeRow = RegisterOperand(0, 2, 2, 0, 0);
        var dynamicBuffer = new[] { RegisterOperand(8, 2, 1, 0xe4, 1, 0)[0] | 2u << 25, 1u }
            .Concat(relativeRow).ToArray();
        return BuildProgram(1, [], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0),
            new SignatureEntry("TEXCOORD", 9, 0, 3, 1, 3, 0)],
            [Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, 1)),
             InstructionWithSuffix(89 | 1u << 11, [], RegisterOperand(8, 2, 1, 0xe4, 1, 1)),
             InstructionWithSuffix(103, [1], OutputDestination(15, 0)), OutputDeclaration(3, 1), TemporaryDeclaration(1),
             Instruction(54, Destination(1, 0), fieldControlsIndex ? RegisterOperand(8, 2, 2, 0, 0, 0) : ImmediateScalar(0)),
             Instruction(54, OutputDestination(3, 1), RegisterOperand(8, 2, 1, 0xe4, 0, 0)),
             Instruction(54, OutputDestination(15, 0), dynamicBuffer), Instruction(62)]);
    }

    private sealed class OverBudgetPrograms : IReadOnlyList<byte[]>
    {
        public int Count => 2049;
        public byte[] this[int index] => throw new InvalidOperationException("Over-budget input was indexed.");
        public IEnumerator<byte[]> GetEnumerator() => throw new InvalidOperationException("Over-budget input was enumerated.");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
