using System.Reflection;
using ShaderConversion;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class BloomFogRegressions
{
    private const string UvSemantic = "FOG_UV";
    private const int UvSemanticIndex = 3;
    private static readonly Type NativeRequirements = typeof(BundleConverter).Assembly.GetType("ShaderConversion.NativeBindingRequirements", true)!;
    private static readonly MethodInfo NativeValue = NativeRequirements.GetMethods(All).Single(method => method.Name == "GameValue" && method.GetParameters().Length == 4);
    private static readonly MethodInfo NativeTexture = NativeRequirements.GetMethod("Texture", All)!;
    private static readonly MethodInfo HasNativeValue = NativeRequirements.GetMethod("HasGameValue", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Legacy fog coordinates qualify from metadata across different buffer rows and registers", () =>
        {
            foreach (var layout in new[] { new FogLayout(2, 4), new FogLayout(4, 8) })
            {
                var source = Vertex(layout); var before = (byte[])source.Clone();
                var result = Coordinates(source, layout, out string semantic, out int index);
                Check(result.Success && semantic == UvSemantic && index == UvSemanticIndex, Describe(result));
                Check(source.SequenceEqual(before), "Source coordinate proof changed the original bytes.");
            }
        });
        run("Legacy fog eye arithmetic cannot lose its original negated correction", () =>
            UnsupportedCoordinates(Vertex(new FogLayout(), negateOffset: false), new FogLayout()));
        run("Legacy fog values cannot escape the qualified UV output", () =>
            UnsupportedCoordinates(Vertex(new FogLayout(), escape: true), new FogLayout()));
        run("Legacy fog coordinates cannot guess a different metadata word", () =>
        {
            var layout = new FogLayout();
            var result = D3D11ProgramRetargeter.ValidateLegacyBloomFogCoordinates(Vertex(layout),
                new BufferScalarLocation(layout.RatioX.Register, layout.RatioX.Row, 3), layout.RatioY, layout.Offset, layout.Eye, layout.Sign,
                out string semantic, out int index);
            Check(result.RejectionKind == ProgramRejectionKind.Unsupported && semantic == null && index == -1, Describe(result));
        });
        run("Original Float32 Texture2D sampling retains linked UVs and packed non-UV reads", () =>
        {
            foreach (int interpolation in new[] { 2, 4 })
            {
                var source = Pixel(interpolation: interpolation, packedRead: true); var before = (byte[])source.Clone();
                var result = Sample(source);
                Check(result.Success && source.SequenceEqual(before), Describe(result));
            }
        });
        run("Bloom sampling rejects changed UV lane order", () => UnsupportedSample(Pixel(coordinateSwizzle: 0xe1)));
        run("Bloom sampling cannot infer a different sampler owner", () => UnsupportedSample(Pixel(actualSampler: 6)));
        run("Bloom sampling preserves its Float32 Texture2D resource contract", () =>
        {
            UnsupportedSample(Pixel(dimension: 5));
            UnsupportedSample(Pixel(floatTexture: false));
        });
        run("Bloom resource reads cannot acquire an additional non-SAMPLE use", () => UnsupportedSample(Pixel(extraResourceRead: true)));
        run("Bloom UV lanes cannot acquire an unrelated fragment use", () => UnsupportedSample(Pixel(uvEscape: true)));
        run("Current bloom moves packed reads without changing authored operands and rejects a mixed read", () =>
        {
            var relocate = typeof(D3D11ProgramRetargeter).Assembly.GetType("ShaderConversion.Core.D3D11CurrentUrpForwardAdapter", true)!
                .GetMethod("RelocateBloomFog", All)!;
            var plan = new OriginalSpiPipelineStagePlan(0, false, [], [], [], null, [], null);
            var map = new Dictionary<BufferScalarLocation, BufferScalarLocation> { [new(0, 1, 2)] = new(1, 2, 1) };
            uint[] Bank(uint slot, uint rows) => Instruction(89, RegisterOperand(8, 2, 1, 0xe4, slot, rows));
            uint[] Authored() => Instruction(54, OutputDestination(4, 0), BufferWord(new(0, 1, 0)));
            uint[] Fog(int slot, int row, int lane) => Instruction(54, OutputDestination(1, 0), Negated(BufferWord(new(slot, row, lane))));
            byte[] Fragment(uint lightingRows, uint[] fog) => BuildProgram(0, [],
                [new SignatureEntry("SV_Target", 0, 64, 3, 0, 5, 0)],
                [Bank(0, 2), Bank(1, lightingRows), OutputDeclaration(5), Authored(), fog, Instruction(62)]);

            var source = Fragment(1, Fog(0, 1, 2));
            var before = (byte[])source.Clone();
            var migrated = (byte[])Invoke(relocate, null, source, plan, map, 1, 3, false)!;
            Check(before.SequenceEqual(source) && Fragment(3, Fog(1, 2, 1)).SequenceEqual(migrated),
                "The fog move changed an authored instruction, signature, or arithmetic modifier.");

            var mixed = Fragment(1, Instruction(54, OutputDestination(5, 0), RegisterOperand(8, 2, 1, 0xe4, 0, 1)));
            var rejection = Catch(() => Invoke(relocate, null, mixed, plan, map, 1, 3, false));
            Check(rejection?.Message.Contains("also reads authored lanes", StringComparison.Ordinal) == true,
                "A read spanning authored and migrated lanes was accepted: " + rejection);
        });
        run("Null bloom-sample arguments retain argument errors", () =>
        {
            Check(Catch(() => Sample(null!)) is ArgumentNullException, "Null fragment did not retain its argument error.");
            Check(Catch(() => D3D11ProgramRetargeter.ValidateLegacyBloomFogSample(Pixel(), null!, UvSemanticIndex, 5, 7)) is ArgumentNullException,
                "Null semantic did not retain its argument error.");
        });
        run("Null fog-coordinate arguments retain argument errors", () =>
        {
            var layout = new FogLayout();
            for (int missing = 0; missing < 6; missing++)
            {
                var fields = new[] { layout.RatioX, layout.RatioY, layout.Offset, layout.Eye, layout.Sign };
                var source = Vertex(layout);
                if (missing == 0) source = null!; else fields[missing - 1] = null!;
                Check(Catch(() => D3D11ProgramRetargeter.ValidateLegacyBloomFogCoordinates(source,
                    fields[0], fields[1], fields[2], fields[3], fields[4], out _, out _)) is ArgumentNullException,
                    "Null coordinate argument did not retain its argument error.");
            }
        });
        run("Malformed fog programs remain InvalidData and expose no coordinate outputs", () =>
        {
            var layout = new FogLayout(); var vertex = Vertex(layout); vertex[^1] ^= 1;
            var result = Coordinates(vertex, layout, out string semantic, out int index);
            Check(result.RejectionKind == ProgramRejectionKind.InvalidData && semantic == null && index == -1, Describe(result));
            var pixel = Pixel(); pixel[^1] ^= 1;
            Check(Sample(pixel).RejectionKind == ProgramRejectionKind.InvalidData && Sample([]).RejectionKind == ProgramRejectionKind.InvalidData,
                "Malformed sample input lost its fatal classification.");
        });
        run("Fog proof preserves existing temporary resource-budget failures", () =>
        {
            var layout = new FogLayout();
            var result = Coordinates(Vertex(layout, temporaries: 4097), layout, out string semantic, out int index);
            Check(result.RejectionKind == ProgramRejectionKind.ResourceLimit && semantic == null && index == -1, Describe(result));
            Check(Sample(Pixel(temporaries: 4097)).RejectionKind == ProgramRejectionKind.ResourceLimit,
                "Fragment resource budget was converted into a pattern refusal.");
        });
        run("Known fog vector and scalar layouts retain explicit native obligations", () =>
        {
            foreach (var field in FogFields())
            {
                Check((bool)Invoke(HasNativeValue, null, field.Name)!, "Known fog field lost its semantic classification.");
                Check(!string.IsNullOrWhiteSpace(Value(field.Name, field.Components, 0, 0)), "Known fog field lost its native value obligation.");
            }
        });
        run("Known fog semantics cannot reinterpret numeric type, dimensions or arrays", () =>
        {
            foreach (var field in FogFields())
            {
                UnsupportedNative(() => Value(field.Name, field.Components, 1, 0));
                UnsupportedNative(() => Value(field.Name, field.Components + 1, 0, 0));
                UnsupportedNative(() => Value(field.Name, field.Components, 0, 1));
            }
        });
        run("Unknown fog-like names do not acquire native values or textures", () =>
        {
            const string unknown = "_UnprovenFogInput";
            Check(!(bool)Invoke(HasNativeValue, null, unknown)!, "Unknown name acquired a native semantic.");
            UnsupportedNative(() => Value(unknown, 1, 0, 0));
            Check(Invoke(NativeTexture, null, unknown, 2) == null, "Unknown texture acquired a provider contract.");
        });
        run("Native Bloom texture metadata retains exactly its Texture2D obligation", () =>
        {
            var texture = (RuntimeNativeTexturePlan)Invoke(NativeTexture, null, "_BloomPrePassTexture", 2)!;
            Check(texture.BindingName == "_BloomPrePassTexture" && texture.TextureDimension == 2 && !string.IsNullOrWhiteSpace(texture.RequiredValue),
                "Bloom texture identity, dimensionality or native obligation changed.");
            UnsupportedNative(() => Invoke(NativeTexture, null, "_BloomPrePassTexture", 3));
            UnsupportedNative(() => Invoke(NativeTexture, null, "_BloomPrePassTexture", 4));
        });
    }

    private static IEnumerable<(string Name, int Components)> FogFields()
        => [("_CustomFogTextureToScreenRatio", 2), ("_StereoCameraEyeOffset", 1), ("_CustomFogOffset", 1),
            ("_CustomFogAttenuation", 1), ("_CustomFogHeightFogStartY", 1), ("_CustomFogHeightFogHeight", 1)];
    private static string Value(string name, int components, int type, int array)
        => (string)Invoke(NativeValue, null, name, components, type, array)!;
    private static void UnsupportedNative(Action action)
        => Check(Catch(action).GetType().Name == "UnsupportedShaderException", "Native layout refusal changed classification.");
    private static ProgramValidationResult Coordinates(byte[] program, FogLayout layout, out string semantic, out int index)
        => D3D11ProgramRetargeter.ValidateLegacyBloomFogCoordinates(program, layout.RatioX, layout.RatioY, layout.Offset,
            layout.Eye, layout.Sign, out semantic, out index);
    private static ProgramValidationResult Sample(byte[] program)
        => D3D11ProgramRetargeter.ValidateLegacyBloomFogSample(program, UvSemantic, UvSemanticIndex, 5, 7);
    private static void UnsupportedCoordinates(byte[] program, FogLayout layout)
    {
        var result = Coordinates(program, layout, out string semantic, out int index);
        Check(result.RejectionKind == ProgramRejectionKind.Unsupported && semantic == null && index == -1, Describe(result));
    }
    private static void UnsupportedSample(byte[] program)
    {
        var result = Sample(program); Check(result.RejectionKind == ProgramRejectionKind.Unsupported, Describe(result));
    }
    private static string Describe(ProgramValidationResult result) => result.RejectionKind + ": " + string.Join("; ", result.Diagnostics);

    private sealed class FogLayout
    {
        internal readonly BufferScalarLocation RatioX, RatioY, Offset;
        internal readonly BufferScalarLocation Eye = new(1, 0, 0), Sign = new(6, 0, 0);
        internal FogLayout(int register = 2, int row = 4)
        { RatioX = new(register, row, 0); RatioY = new(register, row, 1); Offset = new(register, row, 2); }
    }
    private static uint[] BufferWord(BufferScalarLocation location)
        => RegisterOperand(8, 2, 2, location.Component, (uint)location.Register, (uint)location.Row);
    private static uint[] BufferBroadcast(BufferScalarLocation location)
        => RegisterOperand(8, 2, 1, location.Component * 0x55, (uint)location.Register, (uint)location.Row);
    private static uint[] Temp(int lane, uint register) => RegisterOperand(0, 2, 2, lane, register);
    private static uint[] Negated(uint[] operand) => new[] { operand[0] | 0x80000000u, 0x41u }.Concat(operand.Skip(1)).ToArray();

    // A synthetic clip-space input keeps camera/VP provisioning outside this source-expression fixture.
    private static byte[] Vertex(FogLayout layout, bool negateOffset = true, bool escape = false, uint temporaries = 5)
    {
        const uint half = 0x3f000000, negativeHalf = 0xbf000000;
        var instructions = new List<uint[]>
        {
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, (uint)layout.RatioX.Register, (uint)layout.RatioX.Row + 1)),
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 1, 1)), Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 6, 1)),
            InputDeclaration(15), InstructionWithSuffix(103, [1], OutputDestination(15, 0)), OutputDeclaration(3, 1), TemporaryDeclaration(temporaries)
        };
        if (escape) instructions.Add(OutputDeclaration(1, 2));
        instructions.AddRange([
            Instruction(54, Destination(15, 0), InputSwizzle(0)), Instruction(54, OutputDestination(15, 0), RegisterOperand(0, 2, 1, 0xe4, 0)),
            Instruction(56, Destination(1, 1), Temp(3, 0), ImmediateScalar(half)),
            Instruction(56, Destination(2, 1), Temp(0, 0), ImmediateScalar(half)),
            Instruction(0, Destination(1, 2), Temp(0, 1), Temp(1, 1)), Instruction(14, Destination(1, 3), Temp(0, 2), Temp(3, 0)),
            Instruction(56, Destination(2, 1), Temp(1, 0), BufferWord(layout.Sign)),
            Instruction(56, Destination(2, 1), Temp(1, 1), ImmediateScalar(half)),
            Instruction(0, Destination(2, 2), Temp(0, 1), Temp(1, 1)), Instruction(14, Destination(2, 3), Temp(1, 2), Temp(3, 0)),
            Instruction(43, Destination(1, 4), BufferWord(layout.Eye)),
            Instruction(15, Destination(2, 4), BufferBroadcast(layout.Offset), RegisterOperand(0, 2, 1, 0, 4)),
            Instruction(0, Destination(2, 4), Temp(1, 4), negateOffset ? Negated(BufferWord(layout.Offset)) : BufferWord(layout.Offset)),
            Instruction(0, Destination(1, 3), Temp(0, 3), Temp(1, 4)),
            Instruction(0, Destination(3, 3), RegisterOperand(0, 2, 1, 0xe4, 3), ImmediateVector(negativeHalf, negativeHalf, 0, 0)),
            Instruction(50, OutputDestination(2, 1), Temp(1, 3), BufferWord(layout.RatioY), ImmediateScalar(half)),
            Instruction(50, OutputDestination(1, 1), Temp(0, 3), BufferWord(layout.RatioX), ImmediateScalar(half))
        ]);
        if (escape) instructions.Add(Instruction(56, OutputDestination(1, 2), Temp(1, 4), ImmediateScalar(0x40000000)));
        instructions.Add(Instruction(62));
        var outputs = new List<SignatureEntry> { new("SV_POSITION", 0, 1, 3, 0, 15, 0), new(UvSemantic, UvSemanticIndex, 0, 3, 1, 3, 0) };
        if (escape) outputs.Add(new("OTHER", 0, 0, 3, 2, 1, 0));
        return BuildProgram(1, [new SignatureEntry("POSITION", 0, 0, 3, 0, 15, 15)], outputs, instructions);
    }

    private static byte[] Pixel(int coordinateSwizzle = 0xe4, uint actualSampler = 7, int dimension = 3, bool floatTexture = true,
        bool extraResourceRead = false, bool uvEscape = false, bool packedRead = false, int interpolation = 2, uint temporaries = 1)
    {
        var instructions = new List<uint[]>
        {
            InstructionWithSuffix(98 | (uint)interpolation << 11, [], RegisterOperand(1, 2, 0, 15, 2)), OutputDeclaration(15),
            TemporaryDeclaration(temporaries), InstructionWithSuffix(88 | (uint)dimension << 11, [floatTexture ? 0x5555u : 0x4444u], ResourceOperand(5, true)),
            SamplerDeclaration(7)
        };
        if (actualSampler != 7) instructions.Add(SamplerDeclaration(actualSampler));
        instructions.Add(Instruction(69, OutputDestination(15, 0), InputSwizzle(2, coordinateSwizzle), ResourceOperand(5), SamplerOperand(actualSampler)));
        if (extraResourceRead) instructions.Add(Instruction(45, Destination(15, 0), ImmediateVector(0, 0, 0, 0), ResourceOperand(5)));
        if (uvEscape || packedRead) instructions.Add(Instruction(54, Destination(1, 0), InputSelectOne(uvEscape ? 0 : 2, 2)));
        instructions.Add(Instruction(62));
        return BuildProgram(0, [new SignatureEntry(UvSemantic, UvSemanticIndex, 0, 3, 2, 15, packedRead ? 7 : 3)],
            [new SignatureEntry("COLOR", 0, 0, 3, 0, 15, 0)], instructions);
    }
}
