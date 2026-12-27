using AssetsTools.NET;
using ShaderConversion;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class InlineSamplerRegressions
{
    private static readonly System.Reflection.MethodInfo Read = typeof(BundleConverter).Assembly
        .GetType("ShaderConversion.MonoToSpiNativeFieldsRule", true)!.GetMethod("ReadInlineSamplerSlots", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("A typed program without inline samplers retains its empty table", () => Check(Slots(Record()).Length == 0, "Empty table changed."));
        run("Encoded inline descriptor1 retains sampler slot0", () => Equal(Slots(Record((1, 0))), 0));
        run("Encoded inline descriptor2 retains sampler slot15", () => Equal(Slots(Record((2, 15))), 15));
        run("Inline slot analysis preserves encoded descriptors and record order", () =>
        {
            var record = Record((2, 15), (1, 0));
            var entries = record.Children[0].Children.ToArray();
            Equal(Slots(record), 0, 15);
            Check(record.Children[0].Children.SequenceEqual(entries)
                && entries[0]["sampler"].AsLong == 2 && entries[0]["bindPoint"].AsInt == 15
                && entries[1]["sampler"].AsLong == 1 && entries[1]["bindPoint"].AsInt == 0, "Inline state was rewritten.");
        });
        run("Unknown encoded sampler descriptors remain unsupported", () => Rejection(Record((3, 0)), "UnsupportedShaderException"));
        run("Inline sampler register bounds remain fatal", () =>
        {
            Rejection(Record((1, -1)), "ShaderValidationException");
            Rejection(Record((1, 16)), "ShaderValidationException");
        });
        run("Duplicate inline sampler slots remain fatal", () => Rejection(Record((1, 0), (2, 0)), "ShaderValidationException"));
        run("A typed inline sampler cannot guess texture-sampler precedence", () =>
        {
            var error = Catch(() => Slots(Record((1, 0)), [0]));
            Check(error.GetType().Name == "UnsupportedShaderException" && error.Message.Contains("texture-owned"), "Sampler alias was admitted or misclassified.");
        });
        run("The unadmitted original-bank route retains its prior alias contract", () => Equal(Slots(Record((1, 0)), [0], true), 0));
        run("An exact inline table supports unchanged original sample instructions", () =>
        {
            var source = SampleProgram();
            var result = D3D11ProgramRetargeter.Convert(source, Plan(Slots(Record((1, 0)))));
            Check(result.Success && result.Program.SequenceEqual(source), string.Join("; ", result.Diagnostics));
        });
        run("A compiled sampler declaration cannot lose its metadata owner", () => InvalidProgram([]));
        run("An inline metadata owner requires its compiled declaration", () => InvalidProgram([0, 1]));
    }

    private static int[] Slots(AssetTypeValueField record, int[]? textureSlots = null, bool originalBanks = false)
        => (int[])Invoke(Read, null, record, new HashSet<int>(textureSlots ?? []), originalBanks)!;

    private static void Rejection(AssetTypeValueField record, string type)
        => Check(Catch(() => Slots(record)).GetType().Name == type, "Sampler rejection classification changed.");

    private static void Equal(int[] actual, params int[] expected)
        => Check(actual.SequenceEqual(expected), "Inline sampler slot set changed.");

    private static void InvalidProgram(int[] slots)
    {
        var result = D3D11ProgramRetargeter.Convert(SampleProgram(), Plan(slots));
        Check(result.RejectionKind == ProgramRejectionKind.InvalidData, "Sampler declaration mismatch did not remain fatal.");
    }

    private static ProgramRetargetingPlan Plan(int[] slots)
        => new(0, [], [new TextureSlot(0, 3)], slots, [], null, [], false, false);

    private static byte[] SampleProgram() => BuildProgram(0, [], [new SignatureEntry("COLOR", 0, 0, 3, 0, 15, 0)],
        [OutputDeclaration(15), ResourceDeclaration(3), SamplerDeclaration(),
         Instruction(69, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0), ResourceOperand(0), SamplerOperand(0)), Instruction(62)]);

    private static AssetTypeValueField Record(params (long Descriptor, int Slot)[] samplers) => new()
    {
        TemplateField = new AssetTypeTemplateField { Name = "record", Type = "Record", ValueType = AssetValueType.None },
        Children = [new AssetTypeValueField
        {
            TemplateField = new AssetTypeTemplateField { Name = "m_Samplers", Type = "Array", IsArray = true, ValueType = AssetValueType.Array },
            Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(samplers.Length)),
            Children = samplers.Select(s => new AssetTypeValueField
            {
                TemplateField = new AssetTypeTemplateField { Name = "data", Type = "Sampler", ValueType = AssetValueType.None },
                Children = [new AssetTypeValueField
                {
                    TemplateField = new AssetTypeTemplateField { Name = "sampler", Type = "SInt64", ValueType = AssetValueType.Int64 },
                    Value = new AssetTypeValue(s.Descriptor), Children = []
                }, new AssetTypeValueField
                {
                    TemplateField = new AssetTypeTemplateField { Name = "bindPoint", Type = "int", ValueType = AssetValueType.Int32 },
                    Value = new AssetTypeValue(s.Slot), Children = []
                }]
            }).ToList()
        }]
    };
}
