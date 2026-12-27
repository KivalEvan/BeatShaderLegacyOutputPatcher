using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class CameraPositionRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Authored binocular ADD/MAD retains its exact floating source words", () =>
        {
            var source = Program(); var before = (byte[])source.Clone();
            var result = D3D11Original2021Source.Preserve(source, Plan());
            Check(result.Success && source.SequenceEqual(before) && source.SequenceEqual(result.Program!), string.Join("; ", result.Diagnostics));
        });
        run("Packed yzw binocular expression retains exact active-lane correspondence", () =>
        {
            var source = Program(words =>
            {
                words[3] = [0x0a000000, 0x001000e2, 0, 0x80208906, 0x41, 0, 64, 0x00208906, 0, 65];
                words[4] = [0x0d000032, 0x001000e2, 0, 0x00100e56, 0, 0x00004002, 0, 0x3f000000, 0x3f000000, 0x3f000000, 0x00208906, 0, 64];
            });
            var result = D3D11Original2021Source.Preserve(source, Plan());
            Check(result.Success && source.SequenceEqual(result.Program!), string.Join("; ", result.Diagnostics));
        });
        run("Binocular expression cannot change the first camera sign", () => Rejected(words => words[3][4] = 0x81));
        run("Binocular expression cannot change its second camera swizzle", () => Rejected(words => words[3][7] ^= 0x10));
        run("Binocular expression retains the exact half literal", () => Rejected(words => words[4][6] = 0x3e800000));
        run("Binocular expression cannot borrow a camera from another buffer", () => Rejected(words => words[3][8] = 1));
        run("Binocular expression cannot repeat the first-eye row", () => Rejected(words => words[3][9] = 64));
        run("Binocular expression cannot hide an intervening temporary write", () => Rejected(words =>
            words.Insert(4, Instruction(54, Destination(7, 0), ImmediateVector(0, 0, 0, 0)))));
        run("Binocular expression must overwrite its entire difference destination", () => Rejected(words => words[4][1] = 0x00100032));
        run("Binocular expression must consume its actual difference temporary", () => Rejected(words => words[4][4] = 1));
        run("Binocular expression cannot gain an unrelated static paired read", () => Rejected(words =>
            words.Insert(5, Instruction(54, Destination(7, 1), RegisterOperand(8, 2, 1, 0x24, 0, 64)))));
        run("Binocular expression requires both complete typed xyz camera fields", () =>
        {
            var result = D3D11Original2021Source.Preserve(Program(), Plan(secondMask: 15));
            Check(!result.Success, "A wider unrelated camera field qualified the expression.");
        });
        run("Binocular floating result never becomes a same-eye index", () => Rejected(words =>
            words.Insert(5, [0x08000036, 0x00100012, 1, 0x0620800a, 0, 64, 0x0010000a, 0])));
        run("Camera-only plan retains independent original resource dimensions and slots", () =>
        {
            var mono = ResourceMono(); var stereo = ResourceStereo();
            var plan = new OriginalSpiCameraFieldPlan(mono, stereo, [Camera()]);
            Check(ReferenceEquals(plan.Mono, mono) && ReferenceEquals(plan.Stereo, stereo)
                && plan.Mono.Textures.Single().Dimension == 3 && plan.Stereo.Textures.Single().Dimension == 8
                && plan.Mono.Textures.Single().Register == 0 && plan.Stereo.Textures.Single().Register == 3,
                "Independent original resources were repacked or substituted.");
        });
        run("Legacy complete first-eye pairs still reject distinct resource contracts", () =>
            Check(Catch(() => new OriginalStaticFirstEyePlan(ResourceMono(), ResourceStereo(), [Camera()])) is ArgumentException,
                "The legacy full-pair resource equality gate changed."));
        run("Camera-only association requires the complete1088-byte stereo extent", () =>
            InvalidCamera(stereo: ResourceStereo(rows: 67)));
        run("Camera-only association cannot borrow camera padding", () =>
            InvalidCamera(stereo: ResourceStereo(mask: 15)));
        run("Camera-only association cannot change the MONO camera row", () =>
            InvalidCamera(camera: new(0, 3, 0, 64, 1, 7, 1)));
        run("Camera-only association cannot change the paired field row", () =>
            InvalidCamera(camera: new(0, 4, 0, 63, 1, 7, 1)));
        run("Camera-only association requires both original eye elements", () =>
            InvalidCamera(camera: new(0, 4, 0, 64, 1, 7)));
        run("Camera-only association cannot change the original Float3 footprint", () =>
            InvalidCamera(camera: new(0, 4, 0, 64, 1, 3, 1)));
        run("Camera-only plan retains explicit null argument errors", () =>
            Check(Catch(() => new OriginalSpiCameraFieldPlan(null!, ResourceStereo(), [Camera()])) is ArgumentNullException,
                "Null original metadata gained a fallback contract."));
        run("Associated camera matrix activates only its existing unused packed rasterizer layer", () =>
        {
            var mono = MatrixPixel(false); var stereo = MatrixPixel(true, layerMask: 4); var vertex = LayerVertex();
            var monoBefore = (byte[])mono.Clone(); var stereoBefore = (byte[])stereo.Clone(); var vertexBefore = (byte[])vertex.Clone();
            var result = D3D11OriginalSpiCameraPositionSource.ConvertWithOriginalResources(mono, stereo, MatrixPlan(), [vertex], [VertexPlan()]);
            Check(result.Success && mono.SequenceEqual(monoBefore) && stereo.SequenceEqual(stereoBefore) && vertex.SequenceEqual(vertexBefore),
                string.Join("; ", result.Diagnostics));
            Check(!result.Program!.SequenceEqual(stereo) && result.Report.InsertedInstructionCount == 3,
                "The derivative did not retain the exact layer declaration, eye copy and stride-four scale additions.");
        });
        run("Associated matrix selection requires an actual fixed canonical matrix read", () =>
        {
            Check(D3D11OriginalSpiCameraPositionSource.HasFixedOriginalCameraMatrixRead(MatrixPixel(true), MatrixPlan()), "Canonical fixed read was missed.");
            var invalid = MatrixPixel(true); invalid[^1] ^= 1;
            Check(!D3D11OriginalSpiCameraPositionSource.HasFixedOriginalCameraMatrixRead(invalid, MatrixPlan()), "Invalid bytecode selected the matrix route.");
        });
        run("Associated matrix cannot treat a constant vertex layer as the source eye", () =>
        {
            var result = D3D11OriginalSpiCameraPositionSource.ConvertWithOriginalResources(MatrixPixel(false), MatrixPixel(true), MatrixPlan(), [LayerVertex(true)], [VertexPlan()]);
            Check(!result.Success && result.Program == null, "Constant layer acquired a physical-eye proof.");
        });
        run("Every compatible camera-matrix vertex peer must prove actual layer delivery", () =>
        {
            var result = D3D11OriginalSpiCameraPositionSource.ConvertWithOriginalResources(MatrixPixel(false), MatrixPixel(true), MatrixPlan(),
                [LayerVertex(), LayerVertex(true)], [VertexPlan(), VertexPlan()]);
            Check(!result.Success, "One proved producer concealed an invalid compatible peer.");
        });
        run("Camera-matrix derivative cannot infer a missing original vertex cohort", () =>
        {
            var result = D3D11OriginalSpiCameraPositionSource.ConvertWithOriginalResources(MatrixPixel(false), MatrixPixel(true), MatrixPlan(), [], []);
            Check(!result.Success, "No original producer was required.");
        });
        run("Camera-matrix correction requires the corresponding original MONO row use", () =>
        {
            var result = D3D11OriginalSpiCameraPositionSource.ConvertWithOriginalResources(MatrixPixel(false, monoRow: 10), MatrixPixel(true), MatrixPlan(), [LayerVertex()], [VertexPlan()]);
            Check(!result.Success && result.Diagnostics.Any(d => d.Contains("corresponding original field row")), "Unrelated MONO row qualified an association.");
        });
    }

    private static OriginalSpiCameraFieldPlan MatrixPlan()
    {
        var monoMasks = new int[23]; for (int row = 9; row < 13; row++) monoMasks[row] = 15;
        var stereoMasks = new int[68]; for (int row = 8; row < 16; row++) stereoMasks[row] = 15;
        return new(new(0, false, [new Original2021Buffer(0, 23, monoMasks)], [], [], null, [], null),
            new(0, true, [new Original2021Buffer(0, 68, stereoMasks)], [], [], 0, [new(8, 8, 8)], null), [new(0, 9, 0, 8, 4, 15, 4)]);
    }
    private static Original2021StagePlan VertexPlan() => new(1, true, [], [], [], null, [], null);
    private static byte[] MatrixPixel(bool stereo, int layerMask = 1, uint monoRow = 9)
        => BuildProgram(0, stereo ? new[] { new SignatureEntry("SV_RenderTargetArrayIndex", 0, 4, 1, 1, layerMask, 0) } : [],
            [new("SV_Target", 0, 0, 3, 0, 15, 0)], [
                InstructionWithSuffix(89, [], RegisterOperand(8, 2, 1, 0xe4, 0, stereo ? 12u : 23u)),
                OutputDeclaration(15), TemporaryDeclaration(1),
                Instruction(54, Destination(15, 0), RegisterOperand(8, 2, 1, 0xe4, 0, stereo ? 8u : monoRow)),
                Instruction(54, OutputDestination(15, 0), RegisterOperand(0, 2, 1, 0xe4, 0)), Instruction(62)
            ]);
    private static byte[] LayerVertex(bool constant = false)
    {
        var source = BuildProgram(1, [new("SV_InstanceID", 0, 8, 1, 0, 1, 1)],
            [new("SV_Position", 0, 1, 3, 0, 15, 0), new("SV_RenderTargetArrayIndex", 0, 4, 1, 1, 1, 14)], [
                InstructionWithSuffix(96, [8], RegisterOperand(1, 2, 0, 1, 0)),
                InstructionWithSuffix(103, [1], RegisterOperand(2, 2, 0, 15, 0)),
                InstructionWithSuffix(103, [4], RegisterOperand(2, 2, 0, 1, 1)), TemporaryDeclaration(1),
                Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)),
                Instruction(1, Destination(1, 0), InputSelectOne(0, 0), ImmediateScalar(1)),
                Instruction(54, OutputDestination(1, 1), constant ? ImmediateScalar(0) : RegisterOperand(0, 2, 2, 0, 0)), Instruction(62)
            ]);
        var core = typeof(D3D11ProgramValidator).Assembly;
        var format = core.GetType("ShaderConversion.Core.DxbcFormat", true)!;
        var sectionType = core.GetType("ShaderConversion.Core.DxbcFormat+Section", true)!;
        var sections = (Array)Invoke(format.GetMethod("ParseContainer", All)!, null, source)!;
        var entries = Array.CreateInstance(sectionType, sections.Length + 1); Array.Copy(sections, entries, sections.Length);
        entries.SetValue(Activator.CreateInstance(sectionType, All, null, new object[] { "SFI0", BitConverter.GetBytes(0x2000UL) }, null), sections.Length);
        return (byte[])Invoke(format.GetMethod("SerializeContainer", All)!, null, entries)!;
    }

    private static Original2021StagePlan ResourceMono()
    {
        var masks = new int[9]; masks[4] = 7;
        return new(0, false, [new Original2021Buffer(0, 9, masks)], [new TextureSlot(0, 3)], [0], null, [], null);
    }
    private static Original2021StagePlan ResourceStereo(int rows = 68, int mask = 7)
    {
        var masks = new int[rows]; masks[64] = masks[65] = mask;
        return new(0, true, [new Original2021Buffer(0, rows, masks)], [TextureSlot.ForOriginalTexture2DArray(3)], [0], 0, [new(64, 2, 64)], null);
    }
    private static OriginalStaticFirstEyeField Camera() => new(0, 4, 0, 64, 1, 7, 1);
    private static void InvalidCamera(Original2021StagePlan? stereo = null, OriginalStaticFirstEyeField? camera = null)
        => Check(Catch(() => new OriginalSpiCameraFieldPlan(ResourceMono(), stereo ?? ResourceStereo(), [camera ?? Camera()])) is ArgumentException,
            "An invalid native camera association qualified.");

    private static Original2021StagePlan Plan(int secondMask = 7)
    {
        var masks = new int[68]; masks[64] = 7; masks[65] = secondMask;
        return new(0, true, [new Original2021Buffer(0, 68, masks)], [], [], 0, [new(64, 2, 64)], null);
    }

    private static byte[] Program(Action<List<uint[]>>? edit = null)
    {
        List<uint[]> words = [
            [0x04000859, 0x00208e46, 0, 66],
            OutputDeclaration(15), TemporaryDeclaration(2),
            [0x0a000000, 0x00100072, 0, 0x80208246, 0x41, 0, 64, 0x00208246, 0, 65],
            [0x0d000032, 0x00100072, 0, 0x00100246, 0, 0x00004002, 0x3f000000, 0x3f000000, 0x3f000000, 0, 0x00208246, 0, 64],
            Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)), Instruction(62)
        ];
        edit?.Invoke(words);
        return BuildProgram(0, [], [new("SV_Target", 0, 0, 3, 0, 15, 0)], words);
    }

    private static void Rejected(Action<List<uint[]>> edit)
    {
        var source = Program(edit); var before = (byte[])source.Clone();
        var result = D3D11Original2021Source.Preserve(source, Plan());
        Check(!result.Success && source.SequenceEqual(before), "A changed binocular expression was accepted or mutated its source.");
    }
}
