using System.Buffers.Binary;
using System.Reflection;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class VertexReturnRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Acyclic vertex conditional returns preserve the complete original bytes", () => Accepted(Vertex(ReturningArm([Position()])), Mono()));
        run("A vertex return requires every position component at that exit", () => Rejected(Vertex(ReturningArm([Position(7)])), Mono(), "definite written output"));
        run("A terminated vertex arm cannot define the continuing arm output", () => Rejected(Vertex(ReturningArm([Position()]), finalPosition: false), Mono(), "definite written output"));
        run("Vertex writes before a conditional return remain definite on both paths", () => Accepted(Vertex(new[] { Position() }.Concat(ReturningArm([])), finalPosition: false), Mono()));
        run("Nested vertex exits retain every conditional output path", () => Accepted(Vertex(ReturningArm(ReturningArm([Position()]).Concat([Position()]))), Mono()));
        run("Both terminated vertex arms do not require an unreachable output write", () =>
        {
            var body = new[] { If(), Position(), Instruction(62), Instruction(18), Position(), Instruction(62), Instruction(21) };
            Accepted(Vertex(body, finalPosition: false), Mono());
        });
        run("Nonterminal unconditional vertex returns remain unsupported", () => Rejected(Vertex([Position(), Instruction(62)]), Mono(), "conditional arm"));
        run("SPI vertex conditional exits retain the genuine eye at every return", () => Accepted(Vertex(ReturningArm([Position(), Layer()]), stereo: true), Stereo()));
        run("An SPI vertex early exit cannot omit its layer write", () => Rejected(Vertex(ReturningArm([Position()]), stereo: true), Stereo(), "definite written output"));
        run("An SPI early exit cannot replace the genuine eye with a constant", () => Rejected(Vertex(ReturningArm([Position(), Layer(constant: true)]), stereo: true), Stereo(), "layer output is not"));
        run("Vertex conditional returns preserve opaque switches without output assumptions", () => Accepted(Vertex(ReturningArm([Position()]).Concat(Switch())), Mono()));
        run("Switch-only vertex output writes do not define the final exit", () => Rejected(Vertex(Switch([Position()]), finalPosition: false), Mono(), "definite written output"));
        run("Vertex early returns inside an opaque switch stay unsupported", () => Rejected(Vertex(Switch([Position(), Instruction(62)])), Mono(), "cannot leave an opaque switch"));
        run("An untouched source eye survives an opaque vertex switch", () => Accepted(Vertex(Switch(), stereo: true), Stereo()));
        run("A switch-written source eye cannot escape into vertex layer routing", () => Rejected(Vertex(Switch([Instruction(54, Destination(1, 0), ImmediateScalar(0))]), stereo: true), Stereo(), "layer output is not"));
        run("Canonical native vertex ID is preserved without invented bounds", () => Accepted(VertexId(), Mono()));
        run("A mismatched vertex ID semantic remains unsupported", () => Rejected(VertexId(name: "TEXCOORD"), Mono(), "system semantic"));
        run("A vertex ID with floating point component type remains unsupported", () => Rejected(VertexId(type: 3), Mono(), "system semantic"));
        run("Every vertex return must define a consumed varying for stage linking", () =>
        {
            var body = ReturningArm([Position(), Varying()]);
            var vertex = Vertex(body, varying: true);
            var pixel = Pixel();
            var result = D3D11Original2021Source.ValidateLink(vertex, Mono(), pixel, new(0, false, [], [], [], null, [], null));
            Check(result.Success, string.Join("; ", result.Diagnostics));
        });
        run("A varying missing at an early vertex exit cannot be linked", () => Rejected(Vertex(ReturningArm([Position()]), varying: true), Mono(), "definite written output"));
    }

    private static void Accepted(byte[] source, Original2021StagePlan plan)
    {
        var before = (byte[])source.Clone(); var result = D3D11Original2021Source.Preserve(source, plan);
        Check(result.Success && source.SequenceEqual(before) && result.Program.SequenceEqual(before), Describe(result));
        Check(result.Report.ChangedOriginalInstructionOffsets.Count == 0 && result.Report.InsertedInstructionCount == 0, "Original return code was rewritten.");
    }
    private static void Rejected(byte[] source, Original2021StagePlan plan, string reason)
    {
        var result = D3D11Original2021Source.Preserve(source, plan);
        Check(!result.Success && result.Program == null && result.Diagnostics.Any(d => d.Contains(reason, StringComparison.Ordinal)), Describe(result));
    }
    private static string Describe(StageConversionResult result) => $"{result.RejectionKind}: {string.Join("; ", result.Diagnostics)}";
    private static Original2021StagePlan Mono() => new(1, false, [], [], [], null, [], null);
    private static Original2021StagePlan Stereo() => new(1, true, [], [], [], null, [], null);
    private static uint[] If() => InstructionWithSuffix(31 | 1u << 18, [], ImmediateScalar(1));
    private static uint[] Position(int mask = 15) => Instruction(54, OutputDestination(mask, 0), ImmediateVector(0, 0, 0, 0x3f800000));
    private static uint[] Varying() => Instruction(54, OutputDestination(1, 2), ImmediateScalar(0));
    private static uint[] Layer(bool constant = false) => Instruction(54, OutputDestination(1, 1), constant ? ImmediateScalar(0) : RegisterOperand(0, 2, 2, 0, 0));
    private static IEnumerable<uint[]> ReturningArm(IEnumerable<uint[]> writes)
        => new[] { If() }.Concat(writes).Concat([Instruction(62), Instruction(21)]);
    private static IEnumerable<uint[]> Switch(IEnumerable<uint[]>? body = null)
        => new[] { Instruction(76, ImmediateScalar(0)), Instruction(6, ImmediateScalar(0)) }
            .Concat(body ?? []).Concat([Instruction(2), Instruction(23)]);
    private static byte[] Vertex(IEnumerable<uint[]> body, bool finalPosition = true, bool stereo = false, bool varying = false)
    {
        var code = new List<uint[]> { InstructionWithSuffix(103, [1], OutputDestination(15, 0)), TemporaryDeclaration(1) };
        var inputs = new List<SignatureEntry>(); var outputs = new List<SignatureEntry> { new("SV_POSITION", 0, 1, 3, 0, 15, 0) };
        if (stereo)
        {
            code.Insert(0, InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)));
            code.Insert(1, InstructionWithSuffix(103, [4], OutputDestination(1, 1)));
            code.Add(Instruction(1, Destination(1, 0), InputSelectOne(0, 0), ImmediateScalar(1)));
            inputs.Add(new("SV_InstanceID", 0, 8, 1, 0, 1, 1)); outputs.Add(new("SV_RenderTargetArrayIndex", 0, 4, 1, 1, 1, 0));
        }
        if (varying) { code.Insert(0, OutputDeclaration(1, 2)); outputs.Add(new("TEXCOORD", 0, 0, 3, 2, 1, 14)); }
        code.AddRange(body); if (finalPosition) code.Add(Position()); if (stereo) code.Add(Layer()); if (varying) code.Add(Varying()); code.Add(Instruction(62));
        var program = BuildProgram(1, inputs, outputs, code); return stereo ? LayerFeature(program) : program;
    }
    private static byte[] VertexId(string name = "SV_VertexID", uint type = 1)
        => BuildProgram(1, [new SignatureEntry(name, 0, 6, type, 0, 1, 1)], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)],
            [InstructionWithSuffix(96, [6], RegisterOperand(1, 2, 0, 1, 0)), InstructionWithSuffix(103, [1], OutputDestination(15, 0)),
                TemporaryDeclaration(1), Instruction(54, Destination(1, 0), InputSelectOne(0, 0)), Position(), Instruction(62)]);
    private static byte[] Pixel() => BuildProgram(0, [new SignatureEntry("TEXCOORD", 0, 0, 3, 0, 1, 1)],
        [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
        [InputDeclaration(1), OutputDeclaration(15), Instruction(54, OutputDestination(15, 0), InputSelectOne(0, 0)), Instruction(62)]);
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
