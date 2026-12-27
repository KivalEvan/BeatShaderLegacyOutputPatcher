using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class PipelinePreservationRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        foreach (int lane in new[] { 1, 2, 3 })
        {
            int packedLane = lane;
            run($"Whole VS/GS/PS chain preserves packed UInt32 eye in lane {lane}", () =>
            {
                var programs = Chain(packedLane); var before = programs.Select(program => (byte[])program.Clone()).ToArray();
                var proof = Prove(programs);
                Check(proof.Success, Describe(proof));
                Check(programs.Zip(before, (a, b) => a.SequenceEqual(b)).All(same => same), "Whole-chain proof changed source bytes.");
            });
        }
        run("Whole VS/PS chain retains direct same-eye layer routing", () =>
            Check(Prove([Vertex(1, directLayer: true), Pixel(1)], [1, 0]).Success, "Direct rasterizer stage chain failed."));
        run("Whole VS/PS chain accepts an undeclared unused VertexID signature", () =>
        {
            var proof = Prove([Vertex(1, directLayer: true, unusedVertexId: true), Pixel(1)], [1, 0]);
            Check(proof.Success, Describe(proof));
        });
        run("Whole VS/PS chain rejects a VertexID declaration without a source-control owner", () =>
        {
            var proof = Prove([Vertex(1, directLayer: true, unusedVertexId: true, declareVertexId: true), Pixel(1)], [1, 0]);
            Check(!proof.Success, "The ordinary link accepted a declared VertexID without its source-control owner.");
        });
        run("Whole-chain integer fragment inputs require flat interpolation", () =>
            Rejected(Chain(1, flat: false), "flat interpolation"));
        run("Whole-chain missing producer semantic rejects", () =>
            Rejected(Chain(1, wrongSemantic: true), "matching producer"));
        run("Whole-chain constant layer cannot replace same-eye propagation", () =>
            Rejected(Chain(1, constantLayer: true), "same physical input eye"));
        run("Every geometry emission requires fresh complete output writes", () =>
            Rejected(Chain(1, omitSecondPosition: true), "definite at every EMIT"));
        run("Geometry output maximum is checked across all emissions", () =>
            Rejected(Chain(1, maximum: 2), "maximum output count"));
        run("Geometry input declaration retains exact source topology", () =>
            Rejected(Chain(1, inputPoints: 1), "input array differs"));
        run("Whole-chain proof requires the terminal pixel stage", () =>
        {
            var proof = Prove([Vertex(1), Geometry(1)], [1, 2]);
            Check(!proof.Success, "Incomplete graphics stage chain was accepted.");
        });
        run("Consumed rasterizer front face needs no vertex varying producer", () =>
        {
            var proof = Prove([Vertex(1), Geometry(1), Pixel(1, face: true)]);
            Check(proof.Success, Describe(proof));
        });
        run("Rasterizer front face requires its system-generated declaration", () =>
            Rejected([Vertex(1), Geometry(1), Pixel(1, face: true, faceOpcode: 100)], "rasterizer-generated declaration"));
        foreach (int lane in new[] { 1, 2, 3 })
        {
            int faceLane = lane;
            run($"Static pixel pair restores consumed front face in packed lane {lane}", () =>
            {
                var mono = StaticPixel(false); var stereo = StaticPixel(true, faceLane);
                var a = (byte[])mono.Clone(); var b = (byte[])stereo.Clone();
                var result = D3D11OriginalStaticFirstEyeSource.Convert(mono, stereo, StaticPair());
                Check(result.Success, string.Join("; ", result.Diagnostics));
                Check(mono.SequenceEqual(a) && stereo.SequenceEqual(b), "Paired correction changed original inputs.");
                Check(result.Report.EyeInputRegister == 0, "Generated eye did not return to its exact original register.");
                var face = result.Report.OriginalInputs.Single(input => input.Semantic == "SV_IsFrontFace");
                Check(face.SignatureMask == 1 << faceLane && face.Register == 0 && face.DeclaredMask == 1 << faceLane && face.ConsumedMask == 1 << faceLane,
                    "Front-face source report lost its register/lane identity.");
                Check(result.Report.OriginalInputs.Single(input => input.Semantic == "SV_RenderTargetArrayIndex").Register == 0,
                    "Original packed layer signature was not restored.");
                var expectedSignature = Chunk(stereo, "ISGN"); expectedSignature[29] = 1;
                Check(Chunk(result.Program, "ISGN").SequenceEqual(expectedSignature),
                    "Generated signature changed bytes outside the original unused eye's active mask.");
            });
        }
        run("Static packed pixel pair rejects a read from the unused layer", () =>
            StaticRejected(StaticPixel(true, wrongFaceRead: true)));
        run("Static packed pixel pair rejects a newly consumed source layer", () =>
            StaticRejected(StaticPixel(true, usedLayer: true)));
        run("Static packed pixel pair rejects unrelated original instruction changes", () =>
            StaticRejected(StaticPixel(true, changedOutput: true)));
        run("Disabled proxy-volume proof accepts independent occlusion and lighting guards", () =>
            Check(VerifyProxyGuards(secondTest: 0x3f800000) == null, "Repeated exact enable tests failed."));
        run("Disabled proxy-volume proof rejects an independently reachable volume read", () =>
            Check(VerifyProxyGuards(secondTest: 0) != null, "A zero-enable branch could still read the proxy volume."));
        run("Current URP stereo relocation preserves the relative register and operand modifier", () => VerifyStereoRelocation(16));
        run("Current URP stereo relocation keeps implicit zero when its base row is unchanged", () => VerifyStereoRelocation(0));
        run("Current URP color-only relocation preserves SH reads and extends the declaration", () => VerifyColorAndShRelocation(false));
        run("Current URP color-only relocation rejects an occupied destination row", () => VerifyColorAndShRelocation(true));
    }

    private static void VerifyColorAndShRelocation(bool occupied)
    {
        byte[] Program(uint rowCount, uint colorBuffer, uint colorRow) => BuildProgram(0, [],
            [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
            [Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, 4)),
             Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 1, rowCount)),
             OutputDeclaration(15),
             Instruction(56, OutputDestination(15, 0), RegisterOperand(8, 2, 1, 0xe4, colorBuffer, colorRow),
                 RegisterOperand(8, 2, 1, 0xe4, 1, occupied ? 46u : 45u)),
             Instruction(62)]);
        var source = Program(occupied ? 47u : 46u, 0, 2);
        var adapt = typeof(D3D11OriginalSpiPipelineSource).Assembly
            .GetType("ShaderConversion.Core.D3D11CurrentUrpForwardAdapter", true)!
            .GetMethod("AdaptUnshadowedColorAndSh", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        try
        {
            var result = (byte[])adapt.Invoke(null, [source, 0, 2, 1, 46, 48, null])!;
            Check(!occupied && result.SequenceEqual(Program(47, 1, 46)), "Color relocation changed unexpected DXBC words.");
            Check(source.SequenceEqual(Program(46, 0, 2)), "Color relocation modified source bytes.");
        }
        catch (System.Reflection.TargetInvocationException error) when (occupied &&
            error.InnerException?.Message.Contains("existing consumer", StringComparison.Ordinal) == true) { }
    }

    private static void VerifyStereoRelocation(uint targetRow)
    {
        // MUL contains one pure-relative row and one explicit base plus the same eye index.
        uint[] Read(uint row, bool implicitBase, bool negate) =>
            new[] { 0x0020800au | (implicitBase ? 2u : 3u) << 25 | (negate ? 0x80000000u : 0) }
                .Concat(negate ? new[] { 0x41u } : []).Append(0u)
                .Concat(implicitBase ? [] : new[] { row }).Concat(RegisterOperand(0, 2, 2, 0, 0)).ToArray();
        byte[] Program(uint bufferRows, uint baseRow, bool implicitBase) => BuildProgram(1, [],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)],
            [InstructionWithSuffix(89 | 0x800, [], RegisterOperand(8, 2, 1, 0xe4, 0, bufferRows)),
             InstructionWithSuffix(103, [1], OutputDestination(15, 0)), TemporaryDeclaration(1),
             Instruction(54, Destination(1, 0), ImmediateScalar(4)),
             Instruction(56, OutputDestination(15, 0), Read(baseRow, implicitBase, true), Read(baseRow + 3, false, false)),
             Instruction(62)]);
        var source = Program(8, 0, true);
        var rows = Enumerable.Range(0, 8).ToDictionary(row => row, row => row + (int)targetRow);
        var relocate = typeof(D3D11OriginalSpiPipelineSource).Assembly
            .GetType("ShaderConversion.Core.D3D11CurrentUrpStereoAdapter", true)!
            .GetMethod("Relocate", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var result = (byte[])relocate.Invoke(null, [source, 1, 0, rows])!;
        Check(result.SequenceEqual(Program(66, targetRow, targetRow == 0)), "Relocation changed unexpected DXBC words.");
        Check(source.SequenceEqual(Program(8, 0, true)), "Relocation modified source bytes.");
    }

    private static Exception? VerifyProxyGuards(uint secondTest)
    {
        uint[] Buffer(int slot, int row, int selection, int components) =>
            RegisterOperand(8, 2, selection, components, (uint)slot, (uint)row);
        uint[] Test(int register, uint literal) =>
            Instruction(24, Destination(1, (uint)register), Buffer(0, 0, 2, 0), ImmediateScalar(literal));
        uint[] If(int register) =>
            InstructionWithSuffix(31 | 0x40000, [], RegisterOperand(0, 2, 2, 0, (uint)register));
        const uint one = 0x3f800000;
        var program = BuildProgram(0, [], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
        [
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, 2)),
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 1, 1)),
            TemporaryDeclaration(3), OutputDeclaration(15),
            Test(0, one), If(0),
            Instruction(54, Destination(15, 1), Buffer(0, 1, 1, 0xe4)),
            Instruction(18), Instruction(54, Destination(15, 1), ImmediateVector(one, one, one, one)), Instruction(21),
            InstructionWithSuffix(17 | 8192, [], OutputDestination(15, 0), RegisterOperand(0, 2, 1, 0xe4, 1), Buffer(1, 0, 1, 0xe4)),
            Test(2, secondTest), If(2),
            Instruction(54, OutputDestination(15, 0), Buffer(0, 1, 1, 0xe4)), Instruction(21), Instruction(62)
        ]);
        var method = typeof(D3D11OriginalSpiPipelineSource).Assembly
            .GetType("ShaderConversion.Core.DxbcDisabledProxyVolumeReadProof", true)!
            .GetMethod("Verify", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var plan = new OriginalSpiPipelineStagePlan(0, true, [], [], [], null, [], null);
        try { method.Invoke(null, [program, plan, 0, 1, 0, 0]); return null; }
        catch (System.Reflection.TargetInvocationException error) when (error.InnerException?.GetType().Name == "UnsupportedProgramException")
        { return error.InnerException; }
    }

    private static ProgramValidationResult Prove(byte[][] programs, int[]? stages = null)
        => D3D11OriginalSpiPipelineSource.ValidateLink(programs,
            (stages ?? [1, 2, 0]).Select(stage => new OriginalSpiPipelineStagePlan(stage, true, [], [], [], null, [], null)).ToArray(), out _);

    private static string Describe(ProgramValidationResult proof) => $"{proof.RejectionKind}: {string.Join("; ", proof.Diagnostics)}";
    private static void Rejected(byte[][] programs, string diagnostic)
    {
        var proof = Prove(programs);
        Check(!proof.Success && proof.Diagnostics.Any(message => message.Contains(diagnostic, StringComparison.Ordinal)), Describe(proof));
    }
    private static byte[][] Chain(int lane, bool flat = true, bool wrongSemantic = false, bool constantLayer = false,
        bool omitSecondPosition = false, uint maximum = 3, uint inputPoints = 3)
        => [Vertex(lane), Geometry(lane, wrongSemantic, constantLayer, omitSecondPosition, maximum, inputPoints), Pixel(lane, flat)];

    private static byte[] Vertex(int lane, bool directLayer = false, bool unusedVertexId = false, bool declareVertexId = false)
    {
        int mask = 1 << lane;
        var inputs = new List<SignatureEntry> { new("SV_InstanceID", 0, 8, 1, 0, 1, 1) };
        if (unusedVertexId) inputs.Add(new("SV_VertexID", 0, 6, 1, 1, 1, 0));
        uint[][] declarations = declareVertexId ? [InstructionWithSuffix(96, [6], RegisterOperand(1, 2, 0, 1, 1))] : [];
        return BuildProgram(1, inputs,
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0),
             new SignatureEntry(directLayer ? "SV_RenderTargetArrayIndex" : "BLENDINDICES", 0, directLayer ? 4u : 0u, 1, 1, mask, 0),
             new SignatureEntry("TEXCOORD", 0, 0, 3, 1, 1, 0)],
            [InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)),
             ..declarations,
             InstructionWithSuffix(103, [1], OutputDestination(15, 0)),
             directLayer ? InstructionWithSuffix(103, [4], OutputDestination(mask, 1)) : OutputDeclaration(mask, 1),
             OutputDeclaration(1, 1), TemporaryDeclaration(1),
             Instruction(1, Destination(1, 0), InputSelectOne(0, 0), ImmediateScalar(1)),
             Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0x3f800000)),
             Instruction(54, OutputDestination(mask, 1), RegisterOperand(0, 2, 2, 0, 0)),
             Instruction(54, OutputDestination(1, 1), ImmediateScalar(0x3f800000)), Instruction(62)]);
    }

    private static byte[] Geometry(int lane, bool wrongSemantic = false, bool constantLayer = false,
        bool omitSecondPosition = false, uint maximum = 3, uint inputPoints = 3)
    {
        int mask = 1 << lane;
        var code = new List<uint[]> {
            InstructionWithSuffix(97, [1], RegisterOperand(1, 2, 0, 15, inputPoints, 0)),
            Instruction(95, RegisterOperand(1, 2, 0, mask, inputPoints, 1)),
            Instruction(95, RegisterOperand(1, 2, 0, 1, inputPoints, 1)),
            InstructionWithSuffix(93 | 3u << 11, []), InstructionWithSuffix(92 | 5u << 11, []),
            InstructionWithSuffix(94, [maximum]), InstructionWithSuffix(103, [1], OutputDestination(15, 0)),
            InstructionWithSuffix(103, [4], OutputDestination(mask, 1)), OutputDeclaration(1, 1)
        };
        for (uint vertex = 0; vertex < 3; vertex++)
        {
            if (!omitSecondPosition || vertex != 1) code.Add(Instruction(54, OutputDestination(15, 0), RegisterOperand(1, 2, 1, 0xe4, vertex, 0)));
            code.Add(Instruction(54, OutputDestination(mask, 1), constantLayer ? ImmediateScalar(0) : RegisterOperand(1, 2, 2, lane, vertex, 1)));
            code.Add(Instruction(54, OutputDestination(1, 1), RegisterOperand(1, 2, 2, 0, vertex, 1)));
            code.Add(Instruction(19));
        }
        code.Add(Instruction(62));
        return BuildProgram(2,
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 15),
             new SignatureEntry("BLENDINDICES", 0, 0, 1, 1, mask, mask),
             new SignatureEntry(wrongSemantic ? "OTHER" : "TEXCOORD", 0, 0, 3, 1, 1, 1)],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0),
             new SignatureEntry("SV_RenderTargetArrayIndex", 0, 4, 1, 1, mask, 0),
             new SignatureEntry("TEXCOORD", 0, 0, 3, 1, 1, 0)], code);
    }

    private static byte[] Pixel(int lane, bool flat = true, bool face = false, uint faceOpcode = 99)
    {
        int mask = 1 << lane;
        var inputs = new List<SignatureEntry> {
            new("SV_RenderTargetArrayIndex", 0, 4, 1, 1, mask, mask), new("TEXCOORD", 0, 0, 3, 1, 1, 1) };
        var code = new List<uint[]> {
            InstructionWithSuffix(100 | (flat ? 1u : 2u) << 11, [4], RegisterOperand(1, 2, 0, mask, 1)),
            InstructionWithSuffix(98 | 2u << 11, [], RegisterOperand(1, 2, 0, 1, 1)) };
        if (face)
        {
            inputs.Add(new("SV_IsFrontFace", 0, 9, 1, 2, 2, 2));
            code.Add(InstructionWithSuffix(faceOpcode | 1u << 11, [9], RegisterOperand(1, 2, 0, 2, 2)));
        }
        code.Add(OutputDeclaration(15));
        code.Add(Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0x3f800000)));
        code.Add(Instruction(54, OutputDestination(1, 0), InputSelectOne(0, 1)));
        code.Add(Instruction(54, OutputDestination(2, 0), InputSelectOne(lane, 1)));
        if (face) code.Add(Instruction(54, OutputDestination(4, 0), InputSelectOne(1, 2)));
        code.Add(Instruction(62));
        return BuildProgram(0, inputs, [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], code);
    }

    private static OriginalStaticFirstEyePlan StaticPair()
    {
        var masks = new int[66]; masks[64] = masks[65] = 7;
        return new(new Original2021StagePlan(0, false, [new(0, 1, [7])], [], [], null, [], null),
            new Original2021StagePlan(0, true, [new(0, 66, masks)], [], [], 0, [new(64, 2, 64)], null),
            [new OriginalStaticFirstEyeField(0, 0, 0, 64, 1, 7, 1)]);
    }

    private static byte[] StaticPixel(bool stereo, int faceLane = 1, bool wrongFaceRead = false, bool usedLayer = false, bool changedOutput = false)
    {
        int lane = stereo ? faceLane : 0, mask = 1 << lane;
        var inputs = new List<SignatureEntry>();
        if (stereo) inputs.Add(new("SV_RenderTargetArrayIndex", 0, 4, 1, 0, 1, usedLayer ? 1 : 0));
        inputs.Add(new("SV_IsFrontFace", 0, 9, 1, 0, mask, mask));
        return BuildProgram(0, inputs, [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
            [Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, stereo ? 66u : 1u)),
             InstructionWithSuffix(99 | 1u << 11, [9], RegisterOperand(1, 2, 0, mask, 0)),
             OutputDeclaration(15), TemporaryDeclaration(1),
             Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, changedOutput ? 0u : 0x3f800000)),
             Instruction(54, OutputDestination(7, 0), RegisterOperand(8, 2, 1, 0xe4, 0, stereo ? 64u : 0u)),
             Instruction(55, OutputDestination(8, 0), InputSelectOne(wrongFaceRead ? 0 : lane, 0), ImmediateScalar(0x3f800000), ImmediateScalar(0)), Instruction(62)]);
    }
    private static byte[] Chunk(byte[] program, string tag)
    {
        uint Read(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(program.AsSpan(offset, 4));
        for (int index = 0; index < Read(28); index++)
        {
            int offset = checked((int)Read(32 + index * 4));
            if (System.Text.Encoding.ASCII.GetString(program, offset, 4) == tag)
                return program.AsSpan(offset + 8, checked((int)Read(offset + 4))).ToArray();
        }
        throw new InvalidOperationException("Missing requested DXBC chunk.");
    }
    private static void StaticRejected(byte[] stereo)
    {
        var proof = D3D11OriginalStaticFirstEyeSource.Convert(StaticPixel(false), stereo, StaticPair());
        Check(!proof.Success && proof.Program == null, "Invalid static packed source pair was accepted.");
    }
}
