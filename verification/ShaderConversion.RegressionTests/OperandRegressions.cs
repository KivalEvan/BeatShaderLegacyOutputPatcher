using System;
using System.Linq;
using ShaderConversion.Core;

internal static class OperandRegressions
{
    private const int Texture2D = 3;
    private const int TextureCube = 6;
    private const int SampleD = 73;
    private const int SampleB = 74;

    internal static void Run(Action<string, Action> run)
    {
        if (run == null) throw new ArgumentNullException(nameof(run));

        run("SAMPLE ignores unused coordinate lanes", () => AcceptedSample(69, Texture2D, 3, 15, 3));
        run("SAMPLE requires y even for a scalar color result", () => RejectedSample(69, Texture2D, 1, 1));
        run("SAMPLE Cube ignores coordinate w", () => AcceptedSample(69, TextureCube, 7, 15, 7));
        run("SAMPLE_C_LZ requires both coordinates", () => RejectedSample(71, Texture2D, 1, 1));
        run("SAMPLE_L ignores unused coordinate lanes", () => AcceptedSample(72, Texture2D, 3, 15, 3));
        run("SAMPLE_L requires y for a scalar color result", () => RejectedSample(72, Texture2D, 1, 1));

        run("SINCOS NULL sine reads only retained cosine lanes", () => AcceptedSincos(null, 1, 1));
        run("SINCOS checks both destinations", () => RejectedSincos(1, 2, 1));
        run("SINCOS reports both destinations' consumed lanes", () => AcceptedSincos(1, 2, 3));
        run("SINCOS NULL cosine retains the sine contract", () => AcceptedSincos(1, null, 1));

        run("MOV keeps component-wise input selection", AcceptedMov);
        run("DP4 still rejects an undeclared fourth input lane", RejectedDp4);
        run("SAMPLE_D retains its existing coordinate contract", () => AcceptedSample(SampleD, Texture2D, 3, 1, 3));
        run("SAMPLE_B retains its existing coordinate contract", () => AcceptedSample(SampleB, Texture2D, 3, 1, 3));
    }

    private static void AcceptedSample(int opcode, int dimension, int inputMask, int destinationMask, int expectedReadMask)
    {
        var program = BuildSampleProgram(opcode, dimension, inputMask, destinationMask);
        AssertAccepted("sample opcode " + opcode, program, SamplePlan(dimension), expectedReadMask);
    }

    private static void RejectedSample(int opcode, int dimension, int inputMask, int destinationMask)
    {
        var program = BuildSampleProgram(opcode, dimension, inputMask, destinationMask);
        AssertRejected("sample opcode " + opcode, program, SamplePlan(dimension),
            "Read from undeclared input components");
    }

    private static void AcceptedSincos(int? sineMask, int? cosineMask, int expectedReadMask)
    {
        var program = BuildSincosProgram(sineMask, cosineMask, expectedReadMask);
        AssertAccepted("SINCOS destinations " + FormatMask(sineMask) + ", " + FormatMask(cosineMask),
            program, EmptyPlan(), expectedReadMask);
    }

    private static void RejectedSincos(int sineMask, int cosineMask, int inputMask)
    {
        var program = BuildSincosProgram(sineMask, cosineMask, inputMask);
        AssertRejected("SINCOS destinations " + FormatMask(sineMask) + ", " + FormatMask(cosineMask),
            program, EmptyPlan(), "Read from undeclared input components");
    }

    private static void AcceptedMov()
    {
        var program = Program(1, 2,
            OperandFixtureBuilder.InputDeclaration(1),
            OperandFixtureBuilder.OutputDeclaration(2),
            OperandFixtureBuilder.Instruction(54,
                OperandFixtureBuilder.OutputDestination(2, 0),
                OperandFixtureBuilder.InputSwizzle(0, 0xe1)),
            OperandFixtureBuilder.Instruction(62));
        AssertAccepted("MOV destination y selects input x", program, EmptyPlan(), 1);
    }

    private static void RejectedDp4()
    {
        var program = Program(7, 1,
            OperandFixtureBuilder.InputDeclaration(7),
            OperandFixtureBuilder.OutputDeclaration(1),
            OperandFixtureBuilder.Instruction(17,
                OperandFixtureBuilder.OutputDestination(1, 0),
                OperandFixtureBuilder.InputSwizzle(0),
                OperandFixtureBuilder.ImmediateVector(0, 0, 0, 0)),
            OperandFixtureBuilder.Instruction(62));
        AssertRejected("DP4 reads xyzw", program, EmptyPlan(), "Read from undeclared input components");
    }

    private static ProgramRetargetingPlan EmptyPlan()
        => new ProgramRetargetingPlan(0, new ConstantBufferSlot[0], new TextureSlot[0], new int[0],
            new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: false, stereoInstancing: false);

    private static ProgramRetargetingPlan SamplePlan(int dimension)
        => new ProgramRetargetingPlan(0, new ConstantBufferSlot[0],
            new[] { new TextureSlot(0, dimension) }, new[] { 0 }, new BufferScalarLocation[0], null,
            new StereoRowMapping[0], forwardEye: false, stereoInstancing: false);

    private static byte[] BuildSampleProgram(int opcode, int dimension, int inputMask, int destinationMask)
    {
        var instructions = new[]
        {
            OperandFixtureBuilder.InputDeclaration(inputMask),
            OperandFixtureBuilder.OutputDeclaration(destinationMask),
            OperandFixtureBuilder.ResourceDeclaration(dimension),
            OperandFixtureBuilder.SamplerDeclaration(),
            SampleInstruction(opcode, destinationMask),
            OperandFixtureBuilder.Instruction(62)
        };
        return Program(inputMask, destinationMask, instructions);
    }

    private static uint[] SampleInstruction(int opcode, int destinationMask)
    {
        var operands = new[]
        {
            OperandFixtureBuilder.OutputDestination(destinationMask, 0),
            OperandFixtureBuilder.InputSwizzle(0),
            OperandFixtureBuilder.ResourceOperand(0),
            OperandFixtureBuilder.SamplerOperand(0)
        };

        if (opcode == 71 || opcode == 72)
            return OperandFixtureBuilder.Instruction(opcode, operands.Concat(new[] { OperandFixtureBuilder.ImmediateScalar(0) }).ToArray());
        if (opcode == SampleD)
            return OperandFixtureBuilder.Instruction(opcode, operands.Concat(new[]
            {
                OperandFixtureBuilder.ImmediateVector(0, 0, 0, 0),
                OperandFixtureBuilder.ImmediateVector(0, 0, 0, 0)
            }).ToArray());
        if (opcode == SampleB)
            return OperandFixtureBuilder.Instruction(opcode, operands.Concat(new[] { OperandFixtureBuilder.ImmediateScalar(0) }).ToArray());
        return OperandFixtureBuilder.Instruction(opcode, operands);
    }

    private static byte[] BuildSincosProgram(int? sineMask, int? cosineMask, int inputMask)
    {
        var instructions = new[]
        {
            OperandFixtureBuilder.InputDeclaration(inputMask),
            OperandFixtureBuilder.OutputDeclaration((sineMask ?? 0) | (cosineMask ?? 0)),
            OperandFixtureBuilder.Instruction(77,
                sineMask.HasValue ? OperandFixtureBuilder.OutputDestination(sineMask.Value, 0) : OperandFixtureBuilder.NullDestination(),
                cosineMask.HasValue ? OperandFixtureBuilder.OutputDestination(cosineMask.Value, 0) : OperandFixtureBuilder.NullDestination(),
                OperandFixtureBuilder.InputSwizzle(0)),
            OperandFixtureBuilder.Instruction(62)
        };
        return Program(inputMask, (sineMask ?? 0) | (cosineMask ?? 0), instructions);
    }

    private static byte[] Program(int inputMask, int outputMask, params uint[][] instructions)
    {
        var inputs = new[]
        {
            new OperandFixtureBuilder.SignatureEntry("TEXCOORD", 0, 0, 3, 0, inputMask, inputMask)
        };
        var outputs = outputMask == 0
            ? Array.Empty<OperandFixtureBuilder.SignatureEntry>()
            : new[] { new OperandFixtureBuilder.SignatureEntry("COLOR", 0, 0, 3, 0, outputMask, outputMask) };
        return OperandFixtureBuilder.BuildProgram(0, inputs, outputs, instructions);
    }

    private static void AssertAccepted(string name, byte[] original, ProgramRetargetingPlan plan, int expectedMask)
    {
        var result = D3D11ProgramRetargeter.Convert(original, plan);
        Assert(result.Success, name, "accepted MONO program", string.Join("; ", result.Diagnostics ?? Array.Empty<string>()));
        Assert(result.Program.SequenceEqual(original), name, "byte-for-byte MONO output", "changed output bytes");

        var input = result.Report.OriginalInputs.SingleOrDefault(candidate => candidate.Semantic == "TEXCOORD");
        if (input == null)
            throw new InvalidOperationException(name + ": expected one TEXCOORD input; actual none.");
        Assert(input.ConsumedMask == expectedMask, name, "consumed input mask " + expectedMask,
            "consumed input mask " + input.ConsumedMask);
    }

    private static void AssertRejected(string name, byte[] original, ProgramRetargetingPlan plan, string expectedDiagnostic)
    {
        var result = D3D11ProgramRetargeter.Convert(original, plan);
        var actual = result.Success ? "accepted" : string.Join("; ", result.Diagnostics ?? Array.Empty<string>());
        Assert(!result.Success, name, "rejected with " + expectedDiagnostic, actual);
        Assert((result.Diagnostics ?? Array.Empty<string>()).Any(message => message.Contains(expectedDiagnostic, StringComparison.Ordinal)),
            name, "diagnostic containing " + expectedDiagnostic, actual);
    }

    private static string FormatMask(int? mask) => mask.HasValue ? mask.Value.ToString() : "NULL";

    private static void Assert(bool condition, string name, string expected, string actual)
    {
        if (!condition)
            throw new InvalidOperationException(name + ": expected " + expected + "; actual " + actual + ".");
    }
}
