using System.Reflection;
using AssetsTools.NET;
using ShaderConversion;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class VertexLightingBankRegressions
{
    private static readonly Type Profile = typeof(BundleConverter).Assembly.GetType("ShaderConversion.LegacyVertexLightingProfile", true)!;
    private static readonly string[] Names = ["$Globals", "UnityLighting", "unity_VertexLightParams", "unity_LightColor", "unity_LightPosition",
        "unity_LightAtten", "unity_SpotDirection", "POINT", "SPOT", "FOG_LINEAR", "UNQUALIFIED_FEATURE"];

    internal static void Run(Action<string, Action> run)
    {
        run("Original banks retain an explicit signed count precondition", () => Accepted(false));
        run("Source-slot original banks retain the same signed count precondition", () => Accepted(true));
        run("Original-bank array declarations do not supply a count bound", () => Rejected(Plan([])));
        run("Original-bank count preconditions cannot exceed the actual readable array", () => Rejected(Plan([Range(maximum: 9)])));
        run("Original-bank range locations must match the actual loop bound", () => Rejected(Plan([Range(row: 5)])));
        run("Original-bank range use cannot hide a clobbered induction lane", () => Rejected(Plan([Range()]), clobber: true));
        run("Original-bank range preconditions cannot be unused", () => Rejected(Plan([Range()]), read: false));
        run("Original-bank signed negative counts preserve the original skipped loop", () =>
        {
            var program = Program(); var result = D3D11MonoToSpiRetargeter.ConvertOriginalBanks(program,
                Plan([Range(maximum: -1)]), Banks(false));
            Check(result.Success, Describe(result));
        });
        run("Original vertex-light fog selectors retain the exact count contract", () =>
        {
            foreach (int family in new[] { 0, 1, 2 })
            {
                var profile = Read(Record(family, true)); var range = (SignedScalarInputRange)Profile.GetProperty("CountRange", All)!.GetValue(profile)!;
                Check(range.Register == 0 && range.Row == 6 && range.Component == 0 && range.Minimum == int.MinValue && range.Maximum == 8,
                    "The established original signed count precondition changed.");
                var requirement = (ShaderRuntimeRequirement)Invoke(Profile.GetMethod("OriginalBankRequirement", All)!, profile, 4, 0, 0)!;
                Check(requirement.Kind == "LegacyVertexLightingRangeProducer" && requirement.BindingName == "OriginalProgram4"
                    && requirement.Detail.Contains("UNFULFILLED", StringComparison.Ordinal)
                    && requirement.Detail.Contains("each original source eye", StringComparison.Ordinal), "Banking lost its unfulfilled per-eye producer obligation.");
            }
        });
        run("Orthogonal fog does not relax the exact original count numeric type", () =>
        {
            var record = Record(0, true); record["m_ConstantBuffers"].Children[0]["m_VectorParams"].Children[0]["m_Type"].AsInt = 0;
            RejectMetadata(() => Read(record));
        });
        run("Orthogonal fog does not relax the exact original count location", () =>
        {
            var record = Record(0, true); record["m_ConstantBuffers"].Children[0]["m_VectorParams"].Children[0]["m_Index"].AsInt = 80;
            RejectMetadata(() => Read(record));
        });
        run("Original vertex-light bounds cannot replace a material count property", () => RejectMetadata(() => Read(Record(0, true), material: true)));
        run("Original vertex-light bounds reject unrelated feature selectors", () =>
        {
            var record = Record(0, true); record["m_GlobalKeywordIndices"].Children.Add(Number("data", 10));
            RejectMetadata(() => Read(record));
        });
        run("Original vertex-light counts cannot infer a bound from a different array shape", () =>
        {
            var record = Record(0, true); record["m_ConstantBuffers"].Children[1]["m_VectorParams"].Children[0]["m_ArraySize"].AsInt = 9;
            RejectMetadata(() => Read(record));
        });
        run("Original bank input-range descriptors are copied immutable and never admit drawing", () =>
        {
            var ranges = new List<SignedScalarInputRange> { Range() }; var bank = Bank(ranges); ranges.Clear();
            Check(bank.SignedScalarInputRanges.Count == 1 && !bank.RuntimeAdmissionAllowed && bank.ShouldSerializeSignedScalarInputRanges(),
                "The range descriptor was lost or admitted native drawing.");
            Check(Catch(() => ((IList<SignedScalarInputRange>)bank.SignedScalarInputRanges).Clear()) is NotSupportedException,
                "The retained original range collection remained mutable.");
            Check(!Bank(null).ShouldSerializeSignedScalarInputRanges(), "Unused ranges changed existing report serialization.");
        });
        run("Original bank range preservation reproduces exact source preconditions", () => Verify(Report()));
        run("Original bank range preservation rejects a removed precondition", () => RejectPreservation(() => Verify(Report(ranges: []))));
        run("Original bank range preservation rejects an enlarged precondition", () => RejectPreservation(() => Verify(Report(ranges: [Range(maximum: 9)]))));
        run("Original bank range preservation rejects an omitted producer", () => RejectPreservation(() => Verify(Report(producer: false))));
        run("Original bank range preservation rejects a modified producer", () => RejectPreservation(() => Verify(Report(changedProducer: true))));
    }

    private static void Accepted(bool reused)
    {
        var program = Program(); var original = (byte[])program.Clone();
        var preserved = D3D11ProgramRetargeter.Convert(program, Plan([Range()]));
        Check(preserved.Success && preserved.Program!.SequenceEqual(original), Describe(preserved));
        var converted = D3D11MonoToSpiRetargeter.ConvertOriginalBanks(program, Plan([Range()]), Banks(reused));
        Check(converted.Success && program.SequenceEqual(original) && D3D11ProgramValidator.Validate(converted.Program!).Success, Describe(converted));
    }

    private static void Rejected(ProgramRetargetingPlan plan, bool clobber = false, bool read = true)
    {
        var result = D3D11MonoToSpiRetargeter.ConvertOriginalBanks(Program(clobber, read), plan, Banks(false));
        Check(!result.Success && result.RejectionKind == ProgramRejectionKind.Unsupported, Describe(result));
    }
    private static SignedScalarInputRange Range(int maximum = 8, int row = 6) => new(0, row, 0, int.MinValue, maximum);
    private static ProgramRetargetingPlan Plan(IEnumerable<SignedScalarInputRange> ranges) => new(1,
        [new(0, 8, Enumerable.Repeat(15, 8)), new(1, 8, Enumerable.Repeat(15, 8))], [], [], [], null, [], false, false, null, ranges);
    private static MonoOriginalBufferBank[] Banks(bool reused) => reused
        ? [MonoOriginalBufferBank.ReuseSourceSlot(0, 8), MonoOriginalBufferBank.ReuseSourceSlot(1, 8)] : [new(0, 2, 8), new(1, 3, 8)];
    private static string Describe(StageConversionResult result) => result.RejectionKind + ": " + string.Join("; ", result.Diagnostics);

    private static byte[] Program(bool clobber = false, bool read = true)
    {
        var body = new List<uint[]> {
            Instruction(89, RegisterOperand(8, 2, 1, 0xe4, 0, 8)),
            InstructionWithSuffix(89u | 0x800u, [], RegisterOperand(8, 2, 1, 0xe4, 1, 8)),
            InstructionWithSuffix(103, [1], OutputDestination(15, 0)), TemporaryDeclaration(3),
            Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)),
            Instruction(54, Destination(1, 0), ImmediateScalar(0)), Instruction(48),
            Instruction(33, Destination(1, 1), Temp(0), RegisterOperand(8, 2, 2, 0, 0, 6)),
            InstructionWithSuffix(3u | 0x40000u, [], Temp(1)) };
        if (clobber) body.Add(Instruction(54, Destination(1, 0), ImmediateScalar(99)));
        if (read)
        {
            var buffer = RegisterOperand(8, 2, 1, 0xe4, 1, 0); buffer[0] |= 3u << 25;
            body.Add(Instruction(54, Destination(15, 2), buffer.Concat(Temp(0)).ToArray()));
        }
        body.AddRange([Instruction(30, Destination(1, 0), Temp(0), ImmediateScalar(1)), Instruction(22), Instruction(62)]);
        return BuildProgram(1, [], [new SignatureEntry("SV_POSITION", 0, 1, 3, 0, 15, 0)], body);
    }
    private static uint[] Temp(uint index) => RegisterOperand(0, 2, 2, 0, index);

    private static object Read(AssetTypeValueField record, bool material = false) => Invoke(Profile.GetMethod("CreateIfPresent", All)!, null,
        record, 1, false, "2019.4.28f1", Pass(record), (Func<long, string>)(index => Names[(int)index]), material)!;
    private static AssetTypeValueField Record(int family = 0, bool fog = true)
    {
        AssetTypeValueField Group(int name, int size, params AssetTypeValueField[] fields) => Node("data", Number("m_NameIndex", name), Number("m_Size", size),
            List("m_VectorParams", fields), List("m_MatrixParams"), List("m_StructParams"));
        AssetTypeValueField Vector(int name, int offset, int type, int count) => Node("data", Number("m_NameIndex", name), Number("m_Index", offset),
            Number("m_Type", type), Number("m_Dim", 4), Number("m_ArraySize", count));
        var lights = Enumerable.Range(0, family + 2).Select(i => Vector(3 + i, 112 + i * 128, 0, 8)).ToArray();
        var keys = new List<AssetTypeValueField>(); if (family != 0) keys.Add(Number("data", family == 1 ? 7 : 8)); if (fog) keys.Add(Number("data", 9));
        return Node("data", Number("m_BlobIndex", 0), Number("m_GpuProgramType", 15), Number("m_ShaderHardwareTier", 3),
            List("m_GlobalKeywordIndices", keys.ToArray()), List("m_LocalKeywordIndices"),
            List("m_ConstantBuffers", Group(0, 128, Vector(2, 96, 1, 0)), Group(1, 768, lights)),
            List("m_ConstantBufferBindings", Node("data", Number("m_NameIndex", 0), Number("m_Index", 0)),
                Node("data", Number("m_NameIndex", 1), Number("m_Index", 1))));
    }
    private static AssetTypeValueField Pass(AssetTypeValueField record) => Node("data",
        Node("m_State", Node("m_Tags", List("tags", Node("data", Text("first", "LightMode"), Text("second", "Vertex"))))),
        List("m_NameIndices", Names.Select((name, index) => Node("data", Text("first", name), Number("second", index))).ToArray()),
        Node("progVertex", List("m_SubPrograms", record)), Node("progFragment", List("m_SubPrograms")));
    private static AssetTypeValueField Tree(bool added)
    {
        var pass = Pass(Record());
        if (added) { var record = Record(); record["m_BlobIndex"].AsInt = 1; pass["progVertex"]["m_SubPrograms"].Children.Add(record); }
        return Node("Shader", Node("m_ParsedForm", Node("m_PropInfo", List("m_Props")), List("m_SubShaders", Node("data", List("m_Passes", pass)))));
    }
    private static OriginalMonoInstanceBankData Bank(IEnumerable<SignedScalarInputRange>? ranges) => (OriginalMonoInstanceBankData)Invoke(
        typeof(OriginalMonoInstanceBankData).GetConstructors(All).Single(), null, 0, 1, null, Array.Empty<OriginalSpsSourceBuffer>(),
        Array.Empty<OriginalInstanceSourceArray>(), Array.Empty<OriginalSpsSourceTexture>(), Array.Empty<int>(), null, null, null, ranges)!;
    private static ShaderConversionReport Report(IEnumerable<SignedScalarInputRange>? ranges = null, bool producer = true, bool changedProducer = false)
    {
        var bank = (ShaderRuntimeRequirement)Invoke(typeof(ShaderRuntimeRequirement).GetConstructors(All).Single(), null,
            "UnadmittedOriginalMonoInstanceBanks", "OriginalProgram0", "Unfulfilled source-eye banks.", 0, 0, null, null)!;
        typeof(ShaderRuntimeRequirement).GetProperty("OriginalMonoInstanceBank")!.SetValue(bank, Bank(ranges ?? [Range()]));
        var requirements = new List<ShaderRuntimeRequirement> { bank };
        if (producer)
        {
            var requirement = (ShaderRuntimeRequirement)Invoke(Profile.GetMethod("OriginalBankRequirement", All)!, Read(Record()), 0, 0, 0)!;
            if (changedProducer) requirement = (ShaderRuntimeRequirement)Invoke(typeof(ShaderRuntimeRequirement).GetConstructors(All).Single(), null,
                requirement.Kind, requirement.BindingName, "Pretend the count is always eight.", 0, 0, null, null)!;
            requirements.Add(requirement);
        }
        var stage = (StageConversionReport)Invoke(typeof(StageConversionReport).GetConstructors(All).Single(), null)!;
        Invoke(typeof(StageConversionReport).GetMethod("AssociatePrograms", All)!, stage, 0, new byte[] { 0 }, new byte[] { 1 });
        return (ShaderConversionReport)Invoke(typeof(ShaderConversionReport).GetConstructors(All).Single(), null, "fixture", 1, 2,
            Array.Empty<ConversionReport>(), new[] { stage }, Array.Empty<RuntimeBufferPlan>(), requirements, null, null)!;
    }
    private static void Verify(ShaderConversionReport report) => Invoke(typeof(BundleConverter).Assembly
        .GetType("ShaderConversion.OriginalSourceSignedScalarRanges", true)!.GetMethod("Verify", All)!, null, Tree(false), Tree(true), report, "2019.4.28f1");
    private static void RejectMetadata(Action action) => Check(Catch(action).GetType().Name == "UnsupportedShaderException", "The exact source metadata contract was relaxed.");
    private static void RejectPreservation(Action action) => Check(Catch(action).GetType().Name == "ShaderValidationException", "The source input precondition was not enforced during preservation.");
    private static AssetTypeValueField Number(string name, int value) => new() { TemplateField = new() { Name = name, Type = "int", ValueType = AssetValueType.Int32 }, Value = new(value), Children = [] };
    private static AssetTypeValueField Text(string name, string value) => new() { TemplateField = new() { Name = name, Type = "string", ValueType = AssetValueType.String }, Value = new(value), Children = [] };
    private static AssetTypeValueField Node(string name, params AssetTypeValueField[] children) => new()
    { TemplateField = new() { Name = name, Type = name, ValueType = AssetValueType.None, Children = children.Select(c => c.TemplateField).ToList() }, Children = children.ToList() };
    private static AssetTypeValueField List(string name, params AssetTypeValueField[] entries) => new()
    { TemplateField = new() { Name = name, Type = "Array", IsArray = true, ValueType = AssetValueType.Array }, Value = new(AssetValueType.Array, new AssetTypeArrayInfo(entries.Length)), Children = entries.ToList() };
}
