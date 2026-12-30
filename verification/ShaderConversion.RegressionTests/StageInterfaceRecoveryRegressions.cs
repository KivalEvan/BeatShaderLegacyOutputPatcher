using System.Buffers.Binary;
using System.Reflection;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class StageInterfaceRecoveryRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Stereo camera reads respect branch order and nested loop writes", CheckBranchEyeReads);
        run("Only a complete double-wide screen transform becomes a full-view stereo projection", CheckDoubleWideProjection);
        run("Native capture can sample a saved eye after a fragment early return", () =>
        {
            var proof = D3D11NativeCaptureArrayContract.Validate(LayerVertex(0), CaptureAfterBranch(), 0, 0);
            Check(proof.Success, string.Join("; ", proof.Diagnostics));
        });
        run("A capture exit must write the fragment output", () =>
        {
            var proof = D3D11NativeCaptureArrayContract.Validate(LayerVertex(0), CaptureAfterBranch(omitColor: true), 0, 0);
            Check(!proof.Success && proof.Diagnostics.Any(s => s.Contains("definite written output")), string.Join("; ", proof.Diagnostics));
        });
        run("Scalar face and eye inputs retain distinct registers across capture stages", () =>
        {
            var vertex = LayerVertex(0);
            var pixel = CaptureAfterBranch(frontFace: true);
            Check(!D3D11NativeCaptureArrayContract.Validate(vertex, pixel, 0, 0).Success, "Accepted the front-face slot as the eye.");
            var align = typeof(D3D11MonoToSpiRetargeter).GetMethod("AlignCaptureFrontFace", BindingFlags.Static | BindingFlags.NonPublic)!;
            var aligned = (byte[])align.Invoke(null, [pixel, 1])!;
            var proof = D3D11NativeCaptureArrayContract.Validate(vertex, aligned, 0, 0);
            Check(proof.Success, string.Join("; ", proof.Diagnostics));
            // The conditional still tests the face while the texture lookup uses the eye.
            uint[] branch = Instruction(31, InputSelectOne(0, 2));
            Check(aligned.AsSpan().IndexOf(System.Runtime.InteropServices.MemoryMarshal.AsBytes(branch.AsSpan())) >= 0,
                "The branch lost its front-face input.");
            Check(Catch(() => align.Invoke(null, [pixel, 0])) is TargetInvocationException,
                "An unrelated register was available for exchange.");
        });
        run("A branch overwrite invalidates saved capture parity", () =>
        {
            var proof = D3D11NativeCaptureArrayContract.Validate(LayerVertex(0), CaptureAfterBranch(overwrite: true), 0, 0);
            Check(!proof.Success && proof.Diagnostics.Any(s => s.Contains("linked physical-eye layer")), string.Join("; ", proof.Diagnostics));
        });
        run("A converted capture coordinate can reach a sample past an early return", () =>
        {
            var proof = D3D11NativeCaptureArrayContract.Validate(LayerVertex(0), HoistedCaptureCoordinate(false), 0, 0);
            Check(proof.Success, string.Join("; ", proof.Diagnostics));
        });
        run("A late declaration cannot hide an overwrite on one incoming path", () =>
        {
            var proof = D3D11NativeCaptureArrayContract.Validate(LayerVertex(0), HoistedCaptureCoordinate(true), 0, 0);
            Check(!proof.Success, "A declaration disconnected the clobbered eye coordinate from the sample.");
        });
        run("Writing saved parity after a loop sample invalidates the next iteration", () =>
        {
            var proof = D3D11NativeCaptureArrayContract.Validate(LayerVertex(0), CaptureAfterBranch(loop: true, overwrite: true), 0, 0);
            Check(!proof.Success && proof.Diagnostics.Any(s => s.Contains("linked physical-eye layer")), string.Join("; ", proof.Diagnostics));
        });
        run("A loop can sample an immutable entry eye", () =>
        {
            var proof = D3D11NativeCaptureArrayContract.Validate(LayerVertex(0), CaptureAfterBranch(loop: true), 0, 0);
            Check(proof.Success, string.Join("; ", proof.Diagnostics));
        });
        run("Signature-only float output lanes may share a declared varying register", () =>
        {
            var source = FloatVertex(); var result = D3D11Original2021Source.Preserve(source, Mono(1));
            Check(result.Success && result.Program.SequenceEqual(source), Describe(result));
        });
        run("A missing written float varying declaration still rejects", () =>
            RejectPreserve(FloatVertex(neverWritten: false), Mono(1)));
        run("Never-written output metadata cannot authorize an undeclared write", () =>
            RejectPreserve(FloatVertex(writeUndeclared: true), Mono(1)));
        run("Position cannot become an undeclared signature-only varying", () =>
            RejectPreserve(FloatVertex(omitPositionDeclaration: true), Mono(1)));
        foreach (int outputLane in new[] { 0, 1, 2, 3 })
        foreach (int inputLane in new[] { 0, 1, 2, 3 })
        {
            int producerLane = outputLane, consumerLane = inputLane;
            run($"Native layer linkage preserves independent scalar packing {outputLane} to {inputLane}", () =>
            {
                var vertex = LayerVertex(producerLane); var pixel = LayerPixel(consumerLane, camera: true);
                var proof = D3D11OriginalSpiPipelineSource.ValidateLink([vertex, pixel], [Pipeline(1), Pipeline(0, camera: true)], out _);
                Check(proof.Success, string.Join("; ", proof.Diagnostics));
            });
        }
        run("Native layer packing cannot turn a constant into source eye", () =>
        {
            var proof = D3D11OriginalSpiPipelineSource.ValidateLink([LayerVertex(1, constantLayer: true), LayerPixel(0)], [Pipeline(1), Pipeline(0)], out _);
            Check(!proof.Success, "Constant layer acquired an eye fact.");
        });
        run("Uniform-count vertex loops preserve untouched eye lanes only", () =>
        {
            var plan = new OriginalSpiPipelineStagePlan(1, true, [new Original2021Buffer(0, 1, [4])], [], [], null, [], null);
            ProgramValidationResult Link(uint step, bool overwriteEye = false) =>
                D3D11OriginalSpiPipelineSource.ValidateLink([CountedVertex(step, overwriteEye), LayerPixel(0)], [plan, Pipeline(0)], out _);
            var valid = Link(1);
            Check(valid.Success, string.Join("; ", valid.Diagnostics));
            Check(!Link(0).Success && !Link(2).Success, "A stalled or wrapping counter was accepted.");
            Check(!Link(1, true).Success, "A write in the loop retained the old eye fact.");
        });
        run("Native layer packing does not remap ordinary varying components", () =>
        {
            var proof = D3D11Original2021Source.ValidateLink(FloatVertex(ordinaryLane: 1), Mono(1), FloatPixel(ordinaryLane: 0), Mono(0));
            Check(!proof.Success, "Ordinary varying components inherited system-layer mapping.");
        });
        run("Absent pixel carrier proves unobserved source carrier", () =>
        {
            var vertex = LayerVertex(1, constantCarrier: true); var pixel = LayerPixel(0);
            var proof = D3D11Original2021Source.PreserveWithUnobservedCarrier(vertex, Stereo(1), [pixel], [Stereo(0)]);
            Check(proof.Success && proof.Program.SequenceEqual(vertex), Describe(proof));
        });
        run("Signature-only UInt32 carrier requires complete unobserved cohort proof", () =>
        {
            var vertex = LayerVertex(0, phantomCarrier: true); var pixel = LayerPixel(2);
            Check(!D3D11Original2021Source.Preserve(vertex, Stereo(1)).Success, "Default source proof accepted undefined carrier.");
            var proof = D3D11Original2021Source.PreserveWithUnobservedCarrier(vertex, Stereo(1), [pixel], [Stereo(0)]);
            Check(proof.Success && proof.Program.SequenceEqual(vertex), Describe(proof));
        });
        run("One consuming peer defeats signature-only carrier qualification", () =>
        {
            var vertex = LayerVertex(0, phantomCarrier: true); var pixel = LayerPixel(2, consumedCarrier: true);
            var proof = D3D11Original2021Source.PreserveWithUnobservedCarrier(vertex, Stereo(1), [pixel], [Stereo(0)]);
            Check(!proof.Success && proof.Program == null, "Consumed source carrier was treated as unobserved.");
        });
        run("Signature-only carrier declaration is not an instance transfer", () =>
        {
            var plan = D3D11SimpleObjectInstancingContract.Describe(InstanceVertex(), 1, OriginalObjectInstanceMode.OriginalMono, 1, 0);
            Check(!plan.TransfersInstanceId && plan.RequiresGenuineVertexInstanceId, "Phantom output changed genuine indexed-input ownership.");
        });
        run("A carrier declaration prevents signature-only classification", () =>
            RejectDescriptor(InstanceVertex(declareCarrier: true)));
        run("A carrier write prevents signature-only classification", () =>
            RejectDescriptor(InstanceVertex(writeCarrier: true)));
        run("A float carrier cannot enter UInt32 signature-only classification", () =>
            RejectDescriptor(InstanceVertex(carrierType: 3)));
        run("Fixed object matrix may retain an unused undeclared instance signature", () =>
        {
            var plan = D3D11SimpleObjectInstancingContract.Describe(FixedVertex(), 1, OriginalObjectInstanceMode.OriginalMono, null, 0);
            Check(plan.UsesFixedFirstObjectElement && !plan.TransfersInstanceId && !plan.RequiresGenuineVertexInstanceId,
                "Unused signature manufactured a fixed-element input value.");
        });
        run("Fixed matrix descriptor rejects a consumed genuine input", () =>
            RejectDescriptor(FixedVertex(consumed: true), fixedFirst: true));
        run("Fixed matrix descriptor rejects an instance input declaration", () =>
            RejectDescriptor(FixedVertex(declared: true), fixedFirst: true));
        run("Identity-only MONO selector retains no synthetic array or base", () =>
        {
            var profile = D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(FixedVertex(), OriginalObjectInstanceMode.OriginalMono);
            Check(profile.UsesIdentityOnlyVertex && profile.Arrays.Count == 0 && profile.BaseBufferRegister == null
                && !profile.TransfersInstanceId && !profile.RequiresGenuineVertexInstanceId, "Identity-only profile invented object-address ownership.");
            Check(profile.ContainsDraw(0, 50, 500, 50, 500) && !profile.ContainsDraw(1, 50, 500, 50, 500),
                "Identity-only draw relation invented a two-element capacity or base.");
        });
        run("Identity-only SPI selector retains exact physical input shape", () =>
        {
            var profile = D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(LayerVertex(1), OriginalObjectInstanceMode.PairedStereo);
            Check(profile.UsesIdentityOnlyVertex && profile.ContainsDraw(0, 50, 500, 100, 1000)
                && !profile.ContainsDraw(0, 50, 500, 50, 500), "Identity-only profile lost paired-entry relation.");
        });
        run("Identity-only MONO selector may omit the unused genuine signature", () =>
        {
            var source = IdentityVertex();
            var profile = D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(source, OriginalObjectInstanceMode.OriginalMono);
            Check(profile.UsesIdentityOnlyVertex && profile.Arrays.Count == 0, "Absent genuine signature invented array ownership.");
        });
        run("Identity-only descriptor cannot authorize generic instance retargeting", () =>
        {
            var source = IdentityVertex();
            var profile = D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(source, OriginalObjectInstanceMode.OriginalMono);
            var plan = new ProgramRetargetingPlan(1, [], [], [], [], null, [], false, false, null, [], null, profile);
            var result = D3D11ProgramRetargeter.Convert(source, plan);
            Check(!result.Success && result.Program == null && result.Diagnostics.Any(message => message.Contains("complete original-source preservation proof")),
                "Preservation-only profile escaped through generic retargeting: " + Describe(result));
        });
        run("Identity-only MONO selector rejects an executable identity read", () =>
            Check(Catch(() => D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(FixedVertex(consumed: true), OriginalObjectInstanceMode.OriginalMono)) is ArgumentException,
                "Identity-only MONO accepted an executable identity read."));
        run("Unused metadata cannot conceal an executable MONO identity read", () =>
            Check(Catch(() => D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(FixedVertex(hiddenRead: true), OriginalObjectInstanceMode.OriginalMono)) is ArgumentException,
                "Unused signature metadata concealed an executable identity read."));
        run("Identity-only MONO selector rejects a declared identity", () =>
            Check(Catch(() => D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(FixedVertex(declared: true), OriginalObjectInstanceMode.OriginalMono)) is ArgumentException,
                "Identity-only MONO accepted an identity declaration."));
        run("Identity-only SPI selector rejects a flat identity transfer", () =>
            Check(Catch(() => D3D11SimpleObjectInstancingContract.DescribeIdentityOnly(LayerVertex(1, constantCarrier: true), OriginalObjectInstanceMode.PairedStereo)) is ArgumentException,
                "Identity-only SPI accepted a flat identity transfer."));
        run("Existing vertex-array constructor does not become identity-only", () =>
            Check(Catch(() => new OriginalInstanceStagePlan(1, OriginalObjectInstanceMode.OriginalMono, null, [], false)) is ArgumentException,
                "Existing constructor silently acquired an empty vertex profile."));
        run("Static vertex arrays preserve complete metadata and exact seven-row reads", () =>
        {
            var source = StaticArrayVertex(); var before = source.ToArray();
            var profile = D3D11OriginalStaticInstanceContract.DescribeVertex(source, OriginalObjectInstanceMode.OriginalMono, [StaticArrayMetadata()], []);
            Check(profile.UsesStaticInstanceArrays && profile.BaseBufferRegister == null && !profile.TransfersInstanceId
                && !profile.RequiresGenuineVertexInstanceId && profile.Arrays.Single().UsesStaticIndices
                && profile.Arrays.Single().DeclaredRows == 7 && profile.Arrays.Single().ByteSize == 256
                && profile.Arrays.Single().ReadableMasks.SequenceEqual(new[] { 15, 15, 15, 15, 7, 7, 7, 0, 0, 0, 0, 0, 0, 0, 0, 0 })
                && source.SequenceEqual(before), "Static metadata descriptor invented indexing or discarded original rows.");
        });
        run("Static vertex arrays reject a dynamic declaration", () => RejectStaticArray(StaticArrayVertex(dynamicDeclaration: true)));
        run("Static vertex arrays reject a hidden instance input read", () => RejectStaticArray(StaticArrayVertex(hiddenRead: true)));
        run("Static vertex arrays reject a read beyond the exact declared prefix", () => RejectStaticArray(StaticArrayVertex(outsidePrefix: true)));
        run("Static vertex arrays reject undeclared member lanes", () =>
            RejectStaticArray(StaticArrayVertex(), new OriginalInstanceArrayMetadata(0, 128, [new OriginalInstanceArrayField(0, 3, 0)])));
        run("Static vertex arrays reject a relative source address", () => RejectStaticArray(StaticArrayVertex(relative: true)));
        run("Static vertex derivative activates shared unused identity and replaces only literal-zero routing", () =>
        {
            var mono = StaticPairVertex(false); var stereo = StaticPairVertex(true); var a = mono.ToArray(); var b = stereo.ToArray();
            var result = D3D11OriginalStaticFirstEyeSource.Convert(mono, stereo, StaticVertexPair());
            Check(result.Success, Describe(result));
            Check(mono.SequenceEqual(a) && stereo.SequenceEqual(b), "Static derivative modified an original input.");
            Check(result.Report.EyeInputRegister == 1 && result.Report.EyeOutputRegister == 1
                && result.Report.OriginalInputs.Single(input => input.SystemValue == 8).UsedMask == 0,
                "Static derivative lost original unused input or layer slot identity.");
        });
        run("Static vertex derivative rejects an original nonzero layer", () => RejectStaticVertex(StaticPairVertex(true, layerValue: 1)));
        run("Static vertex derivative rejects a conditionally missing original layer", () => RejectStaticVertex(StaticPairVertex(true, conditionalLayer: true)));
        run("Static vertex derivative rejects a hidden original instance read", () => RejectStaticVertex(StaticPairVertex(true, hiddenRead: true)));
        run("Static vertex derivative rejects unrelated arithmetic changes", () => RejectStaticVertex(StaticPairVertex(true, changedMath: true)));
        foreach (var registers in new[] { new uint[] { 2, 3 }, new uint[] { 2, 1 } })
        {
            var mapping = registers;
            run($"Static pixel pair restores simultaneous original register mapping {registers[0]},{registers[1]}", () =>
            {
                var mono = MappedPixel(false); var stereo = MappedPixel(true, mapping); var before = stereo.ToArray();
                var proof = D3D11OriginalStaticFirstEyeSource.Convert(mono, stereo, StaticPixelPair());
                Check(proof.Success, Describe(proof));
                Check(stereo.SequenceEqual(before) && proof.Report.EyeInputRegister == 0,
                    "Pixel register correspondence changed an original or invented a new original eye slot.");
                var input = proof.Report.OriginalInputs.Single(value => value.SemanticIndex == 0 && value.Semantic == "TEXCOORD");
                Check(input.Register == registers[0] && input.SignatureMask == 3 && input.DeclaredMask == 3 && input.ConsumedMask == 3,
                    "Pixel input evidence retained checker registers instead of original registers.");
            });
        }
        run("Pixel register correspondence rejects a split packed group", () => RejectMappedPixel(MappedPixel(true, [2, 2])));
        run("Pixel register correspondence rejects changed interpolation", () => RejectMappedPixel(MappedPixel(true, interpolation: 1)));
        run("Pixel register correspondence rejects changed semantic identity", () => RejectMappedPixel(MappedPixel(true, changedSemantic: true)));
        run("Pixel register correspondence rejects changed complete lane masks", () => RejectMappedPixel(MappedPixel(true, changedMask: true)));
        run("Pixel register correspondence rejects a hidden source layer read", () => RejectMappedPixel(MappedPixel(true, hiddenLayerRead: true)));
        run("Unsigned literal loop guard proves exact original geometry indices", () =>
        {
            var proof = ProveGeometryLoop(GeometryLoop());
            Check(proof.Success, string.Join("; ", proof.Diagnostics));
        });
        run("Unsigned geometry comparison retains high-bit UInt32 ordering", () =>
        {
            var proof = ProveGeometryLoop(GeometryLoop(highBitBranch: true));
            Check(proof.Success, string.Join("; ", proof.Diagnostics));
        });
        run("Unsigned geometry loop guard cannot enlarge the original primitive", () =>
        {
            var proof = ProveGeometryLoop(GeometryLoop(bound: 4));
            Check(!proof.Success && proof.Diagnostics.Any(message => message.Contains("index is out of bounds")),
                "Literal loop bound enlarged the three-point source primitive.");
        });
    }

    private static Original2021StagePlan Mono(int stage) => new(stage, false, [], [], [], null, [], null);
    private static Original2021StagePlan Stereo(int stage) => new(stage, true, [], [], [], null, [], null);
    private static OriginalSpiPipelineStagePlan Pipeline(int stage, bool camera = false)
    {
        var masks = new int[66]; masks[64] = masks[65] = 7;
        return new(stage, true, camera ? [new Original2021Buffer(0, 66, masks)] : [], [], [], camera ? 0 : null,
            camera ? [new StereoRowMapping(64, 2, 64)] : [], null);
    }
    private static string Describe(StageConversionResult proof) => $"{proof.RejectionKind}: {string.Join("; ", proof.Diagnostics)}";
    private static void RejectPreserve(byte[] program, Original2021StagePlan plan)
        => Check(!D3D11Original2021Source.Preserve(program, plan).Success, "Source declaration mismatch was accepted.");
    private static uint[] Position() => Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0x3f800000));
    private static byte[] IdentityVertex() => BuildProgram(1, [], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)],
        [InstructionWithSuffix(103, [1], OutputDestination(15, 0)), Position(), Instruction(62)]);
    private static OriginalInstanceArrayMetadata StaticArrayMetadata() => new(0, 128,
        [new OriginalInstanceArrayField(0, 4, 4), new OriginalInstanceArrayField(64, 4, 4)]);
    private static void RejectStaticArray(byte[] source, OriginalInstanceArrayMetadata? metadata = null)
        => Check(Catch(() => D3D11OriginalStaticInstanceContract.DescribeVertex(source, OriginalObjectInstanceMode.OriginalMono,
            [metadata ?? StaticArrayMetadata()], [])) is ArgumentException, "Invalid static vertex array qualified.");
    private static byte[] StaticArrayVertex(bool dynamicDeclaration = false, bool hiddenRead = false, bool outsidePrefix = false, bool relative = false)
    {
        var code = new List<uint[]> { InstructionWithSuffix(89 | (dynamicDeclaration ? 1u << 11 : 0), [], RegisterOperand(8, 2, 1, 0xe4, 0, 7)),
            InstructionWithSuffix(103, [1], OutputDestination(15, 0)), TemporaryDeclaration(1), Instruction(54, Destination(1, 0), ImmediateScalar(0)) };
        for (uint row = 0; row < 7; row++)
        {
            var operand = RegisterOperand(8, 2, 1, 0xe4, 0, outsidePrefix && row == 6 ? 7u : row);
            if (relative && row == 0) operand = new[] { operand[0] | 3u << 25, 0u, row }.Concat(RegisterOperand(0, 2, 2, 0, 0)).ToArray();
            code.Add(Instruction(54, OutputDestination(row < 4 ? 15 : 7, 0), operand));
        }
        if (hiddenRead) code.Add(Instruction(54, OutputDestination(1, 0), InputSelectOne(0, 0)));
        code.Add(Instruction(62));
        return BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, 0)],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)], code);
    }
    private static OriginalStaticFirstEyePlan StaticVertexPair()
    {
        var masks = new int[32]; for (int row = 24; row < 32; row++) masks[row] = 15;
        return new(new Original2021StagePlan(1, false, [new Original2021Buffer(0, 4, [15, 15, 15, 15])], [], [], null, [], null),
            new Original2021StagePlan(1, true, [new Original2021Buffer(0, 32, masks)], [], [], 0, [new StereoRowMapping(24, 8, 24)], null),
            [new OriginalStaticFirstEyeField(0, 0, 0, 24, 4, 15, 4)]);
    }
    private static byte[] StaticPairVertex(bool stereo, uint layerValue = 0, bool conditionalLayer = false, bool hiddenRead = false, bool changedMath = false)
    {
        var outputs = new List<SignatureEntry> { new("SV_POSITION", 0, 1, 3, 0, 15, 0) };
        var code = new List<uint[]> { Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, stereo ? 28u : 4u)),
            Instruction(95, RegisterOperand(1, 2, 0, 15, 0)), InstructionWithSuffix(103, [1], OutputDestination(15, 0)) };
        if (stereo)
        {
            outputs.Add(new("SV_RenderTargetArrayIndex", 0, 4, 1, 1, 1, 14));
            code.Add(InstructionWithSuffix(103, [4], OutputDestination(1, 1)));
        }
        code.Add(TemporaryDeclaration(1));
        for (uint row = 0; row < 4; row++) code.Add(Instruction(17, OutputDestination(1 << (int)row, 0),
            RegisterOperand(1, 2, 1, 0xe4, 0), RegisterOperand(8, 2, 1, 0xe4, 0, (stereo ? 24u : 0u) + row)));
        if (stereo)
        {
            if (conditionalLayer) code.Add(Instruction(31, InputSelectOne(0, 0)));
            code.Add(Instruction(54, OutputDestination(1, 1), ImmediateScalar(layerValue)));
            if (conditionalLayer) code.Add(Instruction(21));
        }
        if (hiddenRead) code.Add(Instruction(54, Destination(1, 0), InputSelectOne(0, 1)));
        if (changedMath) code.Add(Instruction(54, OutputDestination(1, 0), ImmediateScalar(0)));
        code.Add(Instruction(62));
        var bytes = BuildProgram(1, [new SignatureEntry("POSITION", 0, 0, 3, 0, 15, 15), new SignatureEntry("SV_InstanceID", 0, 8, 1, 1, 1, 0)], outputs, code);
        return stereo ? LayerFeature(bytes) : bytes;
    }
    private static void RejectStaticVertex(byte[] stereo)
    {
        var proof = D3D11OriginalStaticFirstEyeSource.Convert(StaticPairVertex(false), stereo, StaticVertexPair());
        Check(!proof.Success && proof.Program == null, "Invalid static vertex derivative qualified.");
    }
    private static OriginalStaticFirstEyePlan StaticPixelPair()
    {
        var masks = new int[66]; masks[64] = masks[65] = 7;
        return new(new Original2021StagePlan(0, false, [new Original2021Buffer(0, 1, [7])], [], [], null, [], null),
            new Original2021StagePlan(0, true, [new Original2021Buffer(0, 66, masks)], [], [], 0, [new StereoRowMapping(64, 2, 64)], null),
            [new OriginalStaticFirstEyeField(0, 0, 0, 64, 1, 7, 1)]);
    }
    private static byte[] MappedPixel(bool stereo, uint[]? registers = null, uint interpolation = 2, bool changedSemantic = false,
        bool changedMask = false, bool hiddenLayerRead = false)
    {
        uint first = stereo ? (registers ?? [2, 3])[0] : 0, second = stereo ? (registers ?? [2, 3])[1] : 1;
        int mask = changedMask ? 7 : 3;
        var inputs = new List<SignatureEntry>();
        if (stereo) inputs.Add(new("SV_RenderTargetArrayIndex", 0, 4, 1, 0, 1, 0));
        inputs.Add(new(changedSemantic ? "OTHER" : "TEXCOORD", 0, 0, 3, first, mask, mask));
        inputs.Add(new("TEXCOORD", 2, 0, 3, first, 8, 0)); inputs.Add(new("TEXCOORD", 1, 0, 3, second, 4, 4));
        var code = new List<uint[]> { Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, stereo ? 66u : 1u)),
            InstructionWithSuffix(98 | interpolation << 11, [], RegisterOperand(1, 2, 0, mask, first)),
            InstructionWithSuffix(98 | 2u << 11, [], RegisterOperand(1, 2, 0, 4, second)), OutputDeclaration(15), TemporaryDeclaration(1),
            Position(), Instruction(54, OutputDestination(mask, 0), RegisterOperand(1, 2, 1, 0xe4, first)),
            Instruction(54, OutputDestination(4, 0), InputSelectOne(2, second)),
            Instruction(54, OutputDestination(7, 0), RegisterOperand(8, 2, 1, 0xe4, 0, stereo ? 64u : 0u)) };
        if (hiddenLayerRead) code.Add(Instruction(54, OutputDestination(1, 0), InputSelectOne(0, 0)));
        code.Add(Instruction(62));
        return BuildProgram(0, inputs, [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], code);
    }
    private static void RejectMappedPixel(byte[] stereo)
    {
        var proof = D3D11OriginalStaticFirstEyeSource.Convert(MappedPixel(false), stereo, StaticPixelPair());
        Check(!proof.Success && proof.Program == null, "Invalid ordinary pixel input correspondence qualified.");
    }
    private static ProgramValidationResult ProveGeometryLoop(byte[] geometry)
    {
        var pixel = BuildProgram(0, [], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], [OutputDeclaration(15), Position(), Instruction(62)]);
        return D3D11OriginalSpiPipelineSource.ValidateLink([IdentityVertex(), geometry, pixel],
            new[] { 1, 2, 0 }.Select(stage => new OriginalSpiPipelineStagePlan(stage, false, [], [], [], null, [], null)).ToArray(), out _);
    }
    private static byte[] GeometryLoop(uint bound = 3, bool highBitBranch = false)
    {
        var operand = RegisterOperand(1, 2, 1, 0xe4, 0, 0);
        var indexed = new[] { operand[0] | 3u << 22, 0u }.Concat(RegisterOperand(0, 2, 2, 0, 0)).Concat(new[] { 0u }).ToArray();
        var code = new List<uint[]> { InstructionWithSuffix(97, [1], RegisterOperand(1, 2, 0, 15, 3, 0)),
            InstructionWithSuffix(93 | 3u << 11, []), InstructionWithSuffix(92 | 5u << 11, []), InstructionWithSuffix(94, [3]),
            InstructionWithSuffix(103, [1], OutputDestination(15, 0)), TemporaryDeclaration(1),
            Instruction(54, Destination(1, 0), ImmediateScalar(0)), Instruction(48),
            Instruction(80, Destination(2, 0), RegisterOperand(0, 2, 2, 0, 0), ImmediateScalar(bound)),
            InstructionWithSuffix(3 | 0x40000u, [], RegisterOperand(0, 2, 2, 1, 0)) };
        if (highBitBranch)
        {
            code.Add(Instruction(80, Destination(4, 0), ImmediateScalar(0x80000000u), ImmediateScalar(1)));
            code.Add(InstructionWithSuffix(31 | 0x40000u, [], RegisterOperand(0, 2, 2, 2, 0)));
        }
        code.Add(Instruction(54, OutputDestination(15, 0), indexed));
        if (highBitBranch)
        {
            code.Add(Instruction(18));
            code.Add(Instruction(54, OutputDestination(15, 0), RegisterOperand(1, 2, 1, 0xe4, 3, 0)));
            code.Add(Instruction(21));
        }
        code.Add(Instruction(19)); code.Add(Instruction(30, Destination(1, 0), RegisterOperand(0, 2, 2, 0, 0), ImmediateScalar(1)));
        code.Add(Instruction(22)); code.Add(Instruction(9)); code.Add(Instruction(62));
        return BuildProgram(2, [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 15)], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)], code);
    }

    private static byte[] FloatVertex(bool neverWritten = true, bool writeUndeclared = false, bool omitPositionDeclaration = false, int ordinaryLane = 0)
    {
        int mask = 1 << ordinaryLane;
        var code = new List<uint[]> { OutputDeclaration(mask, 1), Instruction(54, OutputDestination(mask, 1), ImmediateScalar(0)) };
        if (!omitPositionDeclaration) code.Insert(0, InstructionWithSuffix(103, [1], OutputDestination(15, 0)));
        code.Add(Position()); if (writeUndeclared) code.Add(Instruction(54, OutputDestination(8, 1), ImmediateScalar(0))); code.Add(Instruction(62));
        return BuildProgram(1, [], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, omitPositionDeclaration ? 15 : 0),
            new SignatureEntry("TEXCOORD", 0, 0, 3, 1, mask, 15 & ~mask), new SignatureEntry("TEXCOORD", 7, 0, 3, 1, 8, neverWritten ? 15 : 7)], code);
    }
    private static byte[] FloatPixel(int ordinaryLane)
    {
        int mask = 1 << ordinaryLane;
        return BuildProgram(0, [new SignatureEntry("TEXCOORD", 0, 0, 3, 1, mask, mask)], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
            [InstructionWithSuffix(98 | 2u << 11, [], RegisterOperand(1, 2, 0, mask, 1)), OutputDeclaration(15), Position(),
             Instruction(54, OutputDestination(1, 0), InputSelectOne(ordinaryLane, 1)), Instruction(62)]);
    }

    private static byte[] CountedVertex(uint step, bool overwriteEye)
    {
        var counter = RegisterOperand(0, 2, 2, 1, 0);
        return LayerFeature(BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, 1)],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0), new SignatureEntry("SV_RenderTargetArrayIndex", 0, 4, 1, 1, 1, 14)],
            [Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, 1)),
             InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)),
             InstructionWithSuffix(103, [1], OutputDestination(15, 0)), InstructionWithSuffix(103, [4], OutputDestination(1, 1)),
             TemporaryDeclaration(1), Instruction(1, Destination(1, 0), InputSelectOne(0, 0), ImmediateScalar(1)),
             Instruction(54, Destination(2, 0), ImmediateScalar(0)), Instruction(48),
             Instruction(33, Destination(4, 0), counter, RegisterOperand(8, 2, 2, 2, 0, 0)),
             InstructionWithSuffix(3 | 1u << 18, [], RegisterOperand(0, 2, 2, 2, 0)),
             Instruction(54, Destination(overwriteEye ? 1 : 8, 0), ImmediateScalar(0)),
             Instruction(30, Destination(2, 0), counter, ImmediateScalar(step)), Instruction(22),
             Position(), Instruction(54, OutputDestination(1, 1), RegisterOperand(0, 2, 2, 0, 0)), Instruction(62)]));
    }
    private static byte[] HoistedCaptureCoordinate(bool clobber)
    {
        var code = new List<uint[]>
        {
            ResourceDeclaration(8), SamplerDeclaration(),
            InstructionWithSuffix(100 | 0x800, [4], RegisterOperand(1, 2, 0, 1, 1)),
            OutputDeclaration(15), TemporaryDeclaration(1),
            Instruction(54, Destination(15, 0), ImmediateVector(0, 0, 0, 0)),
            Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)),
            Instruction(86, Destination(4, 0), InputSelectOne(0, 1)),
            Instruction(31, InputSelectOne(0, 1))
        };
        if (clobber)
        {
            code.Add(Instruction(54, Destination(4, 0), ImmediateScalar(0)));
            code.Add(Instruction(106)); // dcl_globalFlags inside the executable
        }
        else code.Add(Instruction(62));
        code.Add(Instruction(21));
        code.Add(Instruction(69, OutputDestination(15, 0), RegisterOperand(0, 2, 1, 0xe4, 0), ResourceOperand(0), SamplerOperand(0)));
        code.Add(Instruction(62));
        return BuildProgram(0, [new SignatureEntry("SV_RenderTargetArrayIndex", 0, 4, 1, 1, 1, 1)],
            [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], code);
    }

    private static byte[] CaptureAfterBranch(bool loop = false, bool overwrite = false, bool omitColor = false, bool frontFace = false)
    {
        uint eye = frontFace ? 2u : 1u;
        var layer = InputSelectOne(0, eye);
        var inputs = new List<SignatureEntry> { new("SV_RenderTargetArrayIndex", 0, 4, 1, eye, 1, 1) };
        var changeEye = Instruction(54, Destination(1, 0), ImmediateScalar(0));
        var code = new List<uint[]>
        {
            ResourceDeclaration(8), SamplerDeclaration(),
            InstructionWithSuffix(100 | 0x800, [4], RegisterOperand(1, 2, 0, 1, eye)),
            OutputDeclaration(15), TemporaryDeclaration(2),
            Instruction(1, Destination(1, 0), layer, ImmediateScalar(1)),
            Instruction(54, Destination(15, 1), ImmediateVector(0, 0, 0, 0))
        };
        if (!omitColor) code.Add(Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)));
        if (frontFace)
        {
            inputs.Insert(0, new("SV_IsFrontFace", 0, 9, 1, 1, 1, 1));
            code.Insert(2, InstructionWithSuffix(99 | 0x800, [9], RegisterOperand(1, 2, 0, 1, 1)));
        }
        if (loop) code.Add(Instruction(48));
        code.Add(Instruction(31, InputSelectOne(0, 1)));
        code.Add(loop ? Instruction(2) : overwrite ? changeEye : Instruction(62));
        code.Add(Instruction(21));
        code.Add(Instruction(86, Destination(4, 1), RegisterOperand(0, 2, 2, 0, 0)));
        code.Add(Instruction(69, OutputDestination(15, 0), RegisterOperand(0, 2, 1, 0xe4, 1), ResourceOperand(0), SamplerOperand(0)));
        if (loop)
        {
            if (overwrite) code.Add(changeEye);
            code.Add(Instruction(22));
        }
        code.Add(Instruction(62));
        return BuildProgram(0, inputs,
            [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], code);
    }

    private static void CheckDoubleWideProjection()
    {
        // The same input W reaches clip position and both lanes of the UV offset.
        // Only the packed screen transform is an identity on a full-eye target.
        var convert = typeof(D3D11ProgramRetargeter).GetMethod("ConvertDoubleWide", All)!;
        var plan = new ProgramRetargetingPlan(1, [new ConstantBufferSlot(0, 68), new ConstantBufferSlot(1, 1, [1])],
            [], [], [new BufferScalarLocation(1, 0, 0)], 0, [new StereoRowMapping(66, 2, 0, true)], forwardEye: true);
        uint[] Viewport(int swizzle) => [0x00208006u | (uint)swizzle << 4 | 3u << 25, 0, 66, .. RegisterOperand(0, 2, 2, 3, 0)];
        StageConversionResult Project(int component = 3, int offset = 0xee, params uint[][] beforeScale)
        {
            var vertex = BuildProgram(1, [new SignatureEntry("POSITION", 0, 0, 3, 0, 15, 15)],
                [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0), new SignatureEntry("TEXCOORD", 0, 0, 3, 1, 3, 12)],
                [Instruction(89 | 0x800, RegisterOperand(8, 2, 1, 0xe4, 0, 68)),
                 Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 1, 1)), InputDeclaration(15),
                 InstructionWithSuffix(103, [1], OutputDestination(15, 0)), OutputDeclaration(3, 1), TemporaryDeclaration(2),
                 Instruction(54, Destination(8, 0), RegisterOperand(8, 2, 2, 0, 1, 0)),
                 Instruction(54, OutputDestination(15, 0), InputSwizzle(0)),
                 Instruction(54, Destination(3, 0), InputSwizzle(0)),
                 Instruction(56, Destination(3, 1), InputSelectOne(component, 0), Viewport(offset)), .. beforeScale,
                 Instruction(50, OutputDestination(3, 1), RegisterOperand(0, 2, 1, 0xe4, 0), Viewport(0xe4),
                     RegisterOperand(0, 2, 1, 0xe4, 1)), Instruction(62)]);
            return (StageConversionResult)Invoke(convert, null, vertex, plan)!;
        }
        var result = Project();
        Check(result.Success && result.Report.EyeOutputRegister >= 0, Describe(result));
        Check(!Project(component: 2).Success, "Accepted Z in place of clip W.");
        Check(!Project(offset: 0xeb).Success, "Accepted exchanged viewport offsets.");
        Check(!Project(3, 0xee, Instruction(54, Destination(1, 1), ImmediateScalar(0))).Success,
            "Accepted an overwritten offset component.");
        Check(!Project(3, 0xee, Instruction(54, Destination(1, 0), RegisterOperand(0, 2, 2, 3, 0))).Success,
            "Accepted a packed-eye clamp outside the screen transform.");
    }

    private static void CheckBranchEyeReads()
    {
        var plan = new ProgramRetargetingPlan(0, [new ConstantBufferSlot(0, 66), new ConstantBufferSlot(1, 2)],
            [], [], [new BufferScalarLocation(1, 0, 0)], 0, [new StereoRowMapping(64, 2, 64)]);
        var eye = RegisterOperand(8, 2, 2, 0, 1, 0);
        var condition = RegisterOperand(8, 2, 2, 0, 1, 1);
        uint[] camera = [0x0020800au | 3u << 25, 0, 64, .. RegisterOperand(0, 2, 2, 3, 0)];
        var read = Instruction(54, OutputDestination(1, 0), camera);
        var write = Instruction(54, Destination(8, 0), ImmediateScalar(2));
        var loop = Instruction(48);
        var stop = Instruction(3, RegisterOperand(0, 2, 2, 0, 0));
        var start = Instruction(54, Destination(1, 0), ImmediateScalar(1));
        var next = Instruction(54, Destination(1, 0), ImmediateScalar(0));
        var end = Instruction(22);
        var join = Instruction(21);
        void Verify(bool valid, params uint[][] tail)
        {
            var pixel = BuildProgram(0, [], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 1, 14)],
                [InstructionWithSuffix(89 | 0x800, [], RegisterOperand(8, 2, 1, 0xe4, 0, 66)),
                 Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 1, 2)), OutputDeclaration(1), TemporaryDeclaration(1),
                 Instruction(54, Destination(8, 0), eye), start,
                 Instruction(54, OutputDestination(1, 0), ImmediateScalar(0)),
                 loop, stop, next, end, Instruction(31, condition), .. tail, Instruction(62)]);
            var result = D3D11ProgramRetargeter.Convert(pixel, plan);
            Check(valid ? result.Success && result.Report.EyeInputRegister >= 0 :
                !result.Success && result.Diagnostics.Any(s => s.Contains("proved straight-line eye index")), Describe(result));
        }
        Verify(true, read, write, join);
        Verify(false, write, read, join);
        Verify(false, write, join, read);
        Verify(false, start, loop, read, write, stop, next, end, join);
    }

    private static byte[] LayerVertex(int layerLane, bool constantLayer = false, bool constantCarrier = false, bool phantomCarrier = false)
    {
        int mask = 1 << layerLane, carrierMask = layerLane == 0 ? 2 : 1;
        var outputs = new List<SignatureEntry> { new("SV_POSITION", 0, 1, 3, 0, 15, 0), new("SV_RenderTargetArrayIndex", 0, 4, 1, 1, mask, 15 & ~mask) };
        var code = new List<uint[]> { InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)),
            InstructionWithSuffix(103, [1], OutputDestination(15, 0)), InstructionWithSuffix(103, [4], OutputDestination(mask, 1)), TemporaryDeclaration(1),
            Instruction(1, Destination(1, 0), InputSelectOne(0, 0), ImmediateScalar(1)), Position(),
            Instruction(54, OutputDestination(mask, 1), constantLayer ? ImmediateScalar(0) : RegisterOperand(0, 2, 2, 0, 0)) };
        if (constantCarrier || phantomCarrier)
        {
            outputs.Add(new("SV_InstanceID", 0, 0, 1, 1, carrierMask, phantomCarrier ? 15 : 15 & ~carrierMask));
            if (constantCarrier)
            {
                code.Insert(3, OutputDeclaration(carrierMask, 1));
                code.Add(Instruction(54, OutputDestination(carrierMask, 1), ImmediateScalar(0)));
            }
        }
        code.Add(Instruction(62));
        return LayerFeature(BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, 1)], outputs, code));
    }
    private static byte[] LayerPixel(int layerLane, bool camera = false, bool consumedCarrier = false)
    {
        int mask = 1 << layerLane;
        var inputs = new List<SignatureEntry> { new("SV_RenderTargetArrayIndex", 0, 4, 1, 1, mask, mask) };
        var code = new List<uint[]>();
        if (camera) code.Add(InstructionWithSuffix(89 | 1u << 11, [], RegisterOperand(8, 2, 1, 0xe4, 0, 66)));
        code.Add(InstructionWithSuffix(100 | 1u << 11, [4], RegisterOperand(1, 2, 0, mask, 1)));
        if (consumedCarrier)
        {
            inputs.Add(new("SV_InstanceID", 0, 0, 1, 2, 1, 1));
            code.Add(InstructionWithSuffix(98 | 1u << 11, [], RegisterOperand(1, 2, 0, 1, 2)));
        }
        code.Add(OutputDeclaration(15)); code.Add(TemporaryDeclaration(1)); code.Add(Position());
        code.Add(Instruction(54, Destination(1, 0), InputSelectOne(layerLane, 1)));
        if (camera)
        {
            var relative = new[] { RegisterOperand(8, 2, 1, 0xe4, 0, 64)[0] | 3u << 25, 0u, 64u }.Concat(RegisterOperand(0, 2, 2, 0, 0)).ToArray();
            code.Add(Instruction(54, OutputDestination(7, 0), relative));
        }
        if (consumedCarrier) code.Add(Instruction(54, OutputDestination(1, 0), InputSelectOne(0, 2)));
        code.Add(Instruction(62));
        return BuildProgram(0, inputs, [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], code);
    }
    private static byte[] InstanceVertex(bool declareCarrier = false, bool writeCarrier = false, uint carrierType = 1)
    {
        var code = new List<uint[]> { InstructionWithSuffix(89 | 1u << 11, [], RegisterOperand(8, 2, 1, 0xe4, 0, 12)),
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 1, 1)), InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)),
            InstructionWithSuffix(103, [1], OutputDestination(15, 0)) };
        if (declareCarrier) code.Add(OutputDeclaration(2, 2));
        code.Add(Position()); if (writeCarrier) code.Add(Instruction(54, OutputDestination(2, 2), ImmediateScalar(0))); code.Add(Instruction(62));
        return BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, 1)],
            [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0), new SignatureEntry("SV_InstanceID", 0, 0, carrierType, 2, 2, 15)], code);
    }
    private static byte[] FixedVertex(bool consumed = false, bool declared = false, bool hiddenRead = false)
    {
        var code = new List<uint[]> { Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, 4)), InstructionWithSuffix(103, [1], OutputDestination(15, 0)) };
        if (declared) code.Insert(1, InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)));
        code.Add(Position());
        if (consumed || hiddenRead) code.Add(Instruction(54, OutputDestination(1, 0), InputSelectOne(0, 0)));
        code.Add(Instruction(62));
        return BuildProgram(1, [new SignatureEntry("SV_InstanceID", 0, 8, 1, 0, 1, consumed ? 1 : 0)], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)], code);
    }
    private static void RejectDescriptor(byte[] source, bool fixedFirst = false)
        => Check(Catch(() => D3D11SimpleObjectInstancingContract.Describe(source, 1, OriginalObjectInstanceMode.OriginalMono,
            fixedFirst ? null : 1, 0)) is ArgumentException, "Invalid signature-only instance descriptor was accepted.");
    private static byte[] LayerFeature(byte[] program)
    {
        uint Read(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(program.AsSpan(offset, 4));
        int count = checked((int)Read(28)), offset = (program.Length + 7) & ~3; var result = new byte[offset + 16];
        void Write(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at, 4), value);
        Buffer.BlockCopy(program, 0, result, 0, 32); Write(24, (uint)result.Length); Write(28, (uint)count + 1);
        for (int index = 0; index < count; index++) Write(32 + index * 4, Read(32 + index * 4) + 4);
        int oldChunks = 32 + count * 4; Buffer.BlockCopy(program, oldChunks, result, oldChunks + 4, program.Length - oldChunks);
        Write(32 + count * 4, (uint)offset); System.Text.Encoding.ASCII.GetBytes("SFI0").CopyTo(result, offset); Write(offset + 4, 8); Write(offset + 8, 0x2000);
        var checksum = (uint[])typeof(D3D11ProgramRetargeter).Assembly.GetType("ShaderConversion.Core.DxbcChecksum", true)!
            .GetMethod("Compute", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [result])!;
        for (int index = 0; index < checksum.Length; index++) Write(4 + index * 4, checksum[index]); return result;
    }
}
