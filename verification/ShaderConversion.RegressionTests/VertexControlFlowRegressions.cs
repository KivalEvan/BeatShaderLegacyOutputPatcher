using System.Buffers.Binary;
using System.Reflection;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class VertexControlFlowRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Original vertex loop preserves every original byte", () =>
        {
            var source = OrdinaryVertex(Loop()); var before = (byte[])source.Clone();
            var result = D3D11Original2021Source.Preserve(source, Mono());
            Check(result.Success && result.Program.SequenceEqual(before) && source.SequenceEqual(before), Describe(result));
            Check(result.Report.ChangedOriginalInstructionOffsets.Count == 0 && result.Report.InsertedInstructionCount == 0,
                "Opaque loop preservation changed the original program.");
        });
        run("Nested vertex loops retain conditional bodies without invented counts", () =>
        {
            var body = new List<uint[]> { Instruction(48), BreakConditional(), InstructionWithSuffix(31 | 1u << 18, [], ImmediateScalar(1)) };
            body.AddRange(Loop()); body.Add(Instruction(21)); body.Add(Instruction(22));
            Accepted(OrdinaryVertex(body), Mono());
        });
        run("Loop-only output writes cannot establish a vertex exit output", () =>
            Rejected(OrdinaryVertex(Loop([Position()]), outputAfter: false), Mono(), "definite written output"));
        run("Conditional loop bypass retains its unwritten output path", () =>
        {
            var body = new List<uint[]> { InstructionWithSuffix(31 | 1u << 18, [], ImmediateScalar(1)) };
            body.AddRange(Loop([Position()])); body.Add(Instruction(21));
            Rejected(OrdinaryVertex(body, outputAfter: false), Mono(), "definite written output");
        });
        run("Vertex output written before an opaque loop stays definite", () =>
            Accepted(OrdinaryVertex(new[] { Position() }.Concat(Loop()), outputAfter: false), Mono()));
        run("Both continuing conditional arms establish the vertex exit output", () =>
        {
            var body = new List<uint[]> { InstructionWithSuffix(31 | 1u << 18, [], ImmediateScalar(1)) };
            body.AddRange(Loop()); body.Add(Position()); body.Add(Instruction(18)); body.Add(Position()); body.Add(Instruction(21));
            Accepted(OrdinaryVertex(body, outputAfter: false), Mono());
        });
        run("Vertex early return inside a loop stays unsupported", () =>
            Rejected(OrdinaryVertex(Loop([Instruction(62)])), Mono(), "terminal return"));
        run("Vertex continue requires a separate output-flow qualification", () =>
            Rejected(OrdinaryVertex(Loop([Instruction(7)])), Mono(), "does not support CONTINUE"));
        run("Vertex dynamic reads use explicit UMIN bounds outside a loop", () =>
            Accepted(IndexedVertex(bounded: true), IndexedPlan()));
        run("Unbounded original vertex index does not inherit the loop bound", () =>
            Rejected(IndexedVertex(bounded: false), IndexedPlan(), "Relative buffer address"));
        run("Explicit original-view retention preserves an unproved vertex lookup", () =>
        {
            var result = D3D11Original2021Source.Preserve(IndexedVertex(bounded: false), IndexedPlan(preserveView: true));
            Check(result.Success && result.Report.OriginalBufferViewReads?.Count == 1, Describe(result));
        });
        run("An untouched source-eye index survives the vertex loop", () =>
            Accepted(StereoVertex(Loop([CameraRead()])), Stereo()));
        run("Vertex loop writes kill a future back-edge camera index at entry", () =>
            Rejected(StereoVertex(Loop([CameraRead(), Instruction(54, Destination(1, 1), ImmediateScalar(0))])), Stereo(), "unknown reaching definition"));
        run("A fresh same-eye index can be established within every vertex iteration", () =>
            Accepted(StereoVertex(new[] { Layer() }.Concat(Loop([Eye(), MatrixIndex(), CameraRead()])), layerAfter: false), Stereo()));
        run("Loop-written source eye does not escape to vertex routing", () =>
            Rejected(StereoVertex(Loop([Instruction(54, Destination(1, 0), ImmediateScalar(0))])), Stereo(), "layer output is not"));
        run("Fresh physical parity after a vertex loop restores routing proof", () =>
            Accepted(StereoVertex(Loop([Instruction(54, Destination(1, 0), ImmediateScalar(0))]).Concat([Eye()])), Stereo()));
        run("Loop-only layer output cannot establish routing at the vertex exit", () =>
            Rejected(StereoVertex(Loop([Layer()]), layerAfter: false), Stereo(), "definite written output"));
        run("Constant vertex layer still cannot replace the physical eye", () =>
            Rejected(StereoVertex(Loop(), constantLayer: true), Stereo(), "layer output is not"));
        run("Fresh object address within a vertex loop retains original base and stride proof", () =>
            Accepted(ObjectVertex(Loop([ObjectIndex(), ObjectRead()])), ObjectPlan(1)));
        run("Loop writes kill an object index before the next vertex iteration", () =>
            Rejected(ObjectVertex(Loop([ObjectRead(), Instruction(54, Destination(1, 0), ImmediateScalar(0))])), ObjectPlan(1), "unknown reaching definition"));
        run("Pixel-loop native base and object-array prohibition stays strict", () =>
            Rejected(ObjectVertex(Loop([ObjectIndex(), ObjectRead()]), stage: 0), ObjectPlan(0), "pixel loop cannot read native base or instance arrays"));
    }

    private static StageConversionResult Accepted(byte[] source, Original2021StagePlan plan)
    {
        var result = D3D11Original2021Source.Preserve(source, plan);
        Check(result.Success && result.Program.SequenceEqual(source), Describe(result)); return result;
    }
    private static void Rejected(byte[] source, Original2021StagePlan plan, string reason)
    {
        var result = D3D11Original2021Source.Preserve(source, plan);
        Check(!result.Success && result.Program == null && result.Diagnostics.Any(message => message.Contains(reason, StringComparison.Ordinal)), Describe(result));
    }
    private static string Describe(StageConversionResult result) => $"{result.RejectionKind}: {string.Join("; ", result.Diagnostics)}";
    private static Original2021StagePlan Mono() => new(1, false, [], [], [], null, [], null);
    private static uint[] Position() => Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0x3f800000));
    private static uint[] BreakConditional() => InstructionWithSuffix(3 | 1u << 18, [], ImmediateScalar(1));
    private static IEnumerable<uint[]> Loop(IEnumerable<uint[]>? body = null)
        => new[] { Instruction(48), BreakConditional() }.Concat(body ?? []).Concat([Instruction(22)]);

    private static byte[] OrdinaryVertex(IEnumerable<uint[]> body, bool outputAfter = true)
    {
        var code = new List<uint[]> { InstructionWithSuffix(103, [1], OutputDestination(15, 0)), TemporaryDeclaration(1) };
        code.AddRange(body); if (outputAfter) code.Add(Position()); code.Add(Instruction(62));
        return BuildProgram(1, [], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)], code);
    }

    private static Original2021StagePlan IndexedPlan(bool preserveView = false)
        => new(1, false, [new Original2021Buffer(0, 2, [15, 15], 0, preserveView)], [], [], null, [], null);
    private static byte[] IndexedVertex(bool bounded)
    {
        var code = new List<uint[]> {
            InstructionWithSuffix(89 | 1u << 11, [], RegisterOperand(8, 2, 1, 0xe4, 0, 2)),
            InputDeclaration(1), InstructionWithSuffix(103, [1], OutputDestination(15, 0)), TemporaryDeclaration(2),
            bounded ? Instruction(84, Destination(1, 0), InputSelectOne(0, 0), ImmediateScalar(1))
                : Instruction(54, Destination(1, 0), InputSelectOne(0, 0)) };
        code.AddRange(Loop());
        code.Add(Instruction(54, Destination(15, 1), RelativeBuffer(0, 0, 0)));
        code.Add(Position()); code.Add(Instruction(62));
        return BuildProgram(1, [new SignatureEntry("TEXCOORD", 0, 0, 3, 0, 1, 1)],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)], code);
    }
    private static uint[] RelativeBuffer(uint register, uint row, uint temporary)
        => new[] { RegisterOperand(8, 2, 1, 0xe4, register, row)[0] | 3u << 25, register, row }
            .Concat(RegisterOperand(0, 2, 2, 0, temporary)).ToArray();

    private static Original2021StagePlan Stereo()
    {
        var masks = new int[32]; for (int row = 24; row < 32; row++) masks[row] = 15;
        return new(1, true, [new(0, 32, masks)], [], [], 0, [new(24, 8, 24)], null);
    }
    private static uint[] Eye() => Instruction(1, Destination(1, 0), InputSelectOne(0, 0), ImmediateScalar(1));
    private static uint[] MatrixIndex() => Instruction(41, Destination(1, 1), RegisterOperand(0, 2, 2, 0, 0), ImmediateScalar(2));
    private static uint[] CameraRead() => Instruction(54, Destination(15, 2), RelativeBuffer(0, 24, 1));
    private static uint[] Layer() => Instruction(54, OutputDestination(1, 1), RegisterOperand(0, 2, 2, 0, 0));
    private static byte[] StereoVertex(IEnumerable<uint[]> body, bool layerAfter = true, bool constantLayer = false)
    {
        var code = new List<uint[]> {
            InstructionWithSuffix(89 | 1u << 11, [], RegisterOperand(8, 2, 1, 0xe4, 0, 32)),
            InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)),
            InstructionWithSuffix(103, [1], OutputDestination(15, 0)), InstructionWithSuffix(103, [4], OutputDestination(1, 1)),
            TemporaryDeclaration(3), Eye(), MatrixIndex() };
        code.AddRange(body); code.Add(Position());
        if (layerAfter) code.Add(constantLayer ? Instruction(54, OutputDestination(1, 1), ImmediateScalar(0)) : Layer());
        code.Add(Instruction(62));
        return LayerFeature(BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, 1)],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0), new SignatureEntry("SV_RenderTargetArrayIndex", 0, 4, 1, 1, 1, 0)], code));
    }

    private static Original2021StagePlan ObjectPlan(int stage)
        => new(stage, false, [new(0, 2, [15, 15], 1), new(1, 1, [1])], [], [], null, [], 1);
    private static uint[] ObjectIndex() => Instruction(30, Destination(1, 0), InputSelectOne(0, 0), RegisterOperand(8, 2, 2, 0, 1, 0));
    private static uint[] ObjectRead() => Instruction(54, Destination(15, 1), RelativeBuffer(0, 0, 0));
    private static byte[] ObjectVertex(IEnumerable<uint[]> body, int stage = 1)
    {
        var code = new List<uint[]> {
            InstructionWithSuffix(89 | 1u << 11, [], RegisterOperand(8, 2, 1, 0xe4, 0, 2)),
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 1, 1)),
            stage == 1 ? InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0))
                : InstructionWithSuffix(98 | 1u << 11, [], RegisterOperand(1, 2, 0, 1, 0)),
            stage == 1 ? InstructionWithSuffix(103, [1], OutputDestination(15, 0)) : OutputDeclaration(15),
            TemporaryDeclaration(2), ObjectIndex() };
        code.AddRange(body); code.Add(Position()); code.Add(Instruction(62));
        return BuildProgram(stage, [new SignatureEntry("SV_InstanceID", 0, stage == 1 ? 8u : 0u, 1, 0, 1, 1)],
            [new SignatureEntry(stage == 1 ? "SV_POSITION" : "SV_Target", 0, stage == 1 ? 1u : 0u, 3, 0, 15, 0)], code);
    }

    private static byte[] LayerFeature(byte[] program)
    {
        uint Read(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(program.AsSpan(offset, 4));
        int count = checked((int)Read(28)); int featureOffset = (program.Length + 7) & ~3;
        var result = new byte[featureOffset + 16];
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset, 4), value);
        Buffer.BlockCopy(program, 0, result, 0, 32); Write(24, (uint)result.Length); Write(28, (uint)count + 1);
        for (int index = 0; index < count; index++) Write(32 + index * 4, Read(32 + index * 4) + 4);
        int oldChunks = 32 + count * 4;
        Buffer.BlockCopy(program, oldChunks, result, oldChunks + 4, program.Length - oldChunks);
        Write(32 + count * 4, (uint)featureOffset);
        System.Text.Encoding.ASCII.GetBytes("SFI0").CopyTo(result, featureOffset); Write(featureOffset + 4, 8); Write(featureOffset + 8, 0x2000);
        var checksum = (uint[])typeof(D3D11ProgramRetargeter).Assembly.GetType("ShaderConversion.Core.DxbcChecksum", true)!
            .GetMethod("Compute", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [result])!;
        for (int index = 0; index < checksum.Length; index++) Write(4 + index * 4, checksum[index]); return result;
    }
}
