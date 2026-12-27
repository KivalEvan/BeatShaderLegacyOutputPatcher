using System.Reflection;
using AssetsTools.NET;
using ShaderConversion;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class MixedSourcePreservationRegressions
{
    private static readonly Type Retention = typeof(BundleConverter).Assembly.GetType("ShaderConversion.OriginalMixedSpiRetention", true)!;
    private static readonly MethodInfo Verify = Retention.GetMethod("VerifyOriginals", All)!;
    private static readonly MethodInfo Prove = Retention.GetMethod("Prove", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Mixed source appends compatibility records while retaining both original modes", () =>
        {
            var before = Tree(); var after = Addition(before); byte[] source = before.WriteToByteArray(), converted = after.WriteToByteArray();
            Invoke(Verify, null, before, after);
            Check(source.SequenceEqual(before.WriteToByteArray()) && converted.SequenceEqual(after.WriteToByteArray()), "Preservation check changed an input tree.");
        });
        run("Mixed source cannot mutate an original MONO record", () =>
        {
            var before = Tree(); var after = Addition(before); Records(after)[0]["m_BlobIndex"].AsInt = 7; Rejected(before, after);
        });
        run("Mixed source cannot mutate an original stored SPI record", () =>
        {
            var before = Tree(); var after = Addition(before); Records(after)[1]["m_BlobIndex"].AsInt = 7; Rejected(before, after);
        });
        run("Mixed source cannot reorder original selector occurrences", () =>
        {
            var before = Tree(); var after = Addition(before); var records = Records(after); (records[0], records[1]) = (records[1], records[0]); Rejected(before, after);
        });
        run("Mixed source cannot discard an original record", () =>
        {
            var before = Tree(); var after = before.Clone(); Records(after).RemoveAt(1); Rejected(before, after);
        });
        run("Mixed source cannot rebind an original keyword index", () =>
        {
            var before = Tree(); var after = Addition(before); Names(after)[0]["second"].AsInt = 7; Rejected(before, after);
        });
        run("Mixed source cannot duplicate an original keyword occurrence", () =>
        {
            var before = Tree(); var after = Addition(before); Names(after).Add(Names(after)[0].Clone()); Rejected(before, after);
        });
        run("Mixed source cannot append a conflicting original keyword index", () =>
        {
            var before = Tree(); var after = Addition(before); Names(after).Add(Node("data", Text("first", "DIFFERENT"), Number("second", 0))); Rejected(before, after);
        });
        run("Mixed source cannot change authored pass state", () =>
        {
            var before = Tree(); var after = Addition(before); Pass(after)["m_State"].AsInt = 7; Rejected(before, after);
        });
        run("Mixed source cannot append an unrequested pass", () =>
        {
            var before = Tree(); var after = Addition(before); after["m_ParsedForm"]["m_SubShaders"]["Array"].Children[0]["m_Passes"]["Array"].Children.Add(Pass(after).Clone()); Rejected(before, after);
        });
        run("Mixed source cannot alter stage metadata outside appended records", () =>
        {
            var before = Tree(); var after = Addition(before); Pass(after)["progVertex"]["m_CommonParameters"].AsInt = 7; Rejected(before, after);
        });
        run("Stored SPI retention proves an actually unused rasterizer-layer input", () =>
        {
            var source = Pixel(); var before = (byte[])source.Clone();
            var result = (StageConversionResult)Invoke(Prove, null, EmptyRecord(), (Func<long, string>)(_ => throw new InvalidOperationException()), 0, source)!;
            Check(result.Success && result.Program.SequenceEqual(source) && source.SequenceEqual(before), "Stored SPI retention changed source bytes or rejected its unused layer.");
        });
        run("Stored SPI retention cannot bypass a missing output write", () =>
        {
            var error = Catch(() => Invoke(Prove, null, EmptyRecord(), (Func<long, string>)(_ => throw new InvalidOperationException()), 0, Pixel(missingOutput: true)));
            Check(error.GetType().Name == "UnsupportedShaderException" || error.GetType().Name == "ShaderValidationException", "Stored SPI retention bypassed the strict source proof.");
        });
    }

    private static void Rejected(AssetTypeValueField before, AssetTypeValueField after)
        => Check(Catch(() => Invoke(Verify, null, before, after)).GetType().Name == "ShaderValidationException", "Changed original metadata did not retain a fatal preservation rejection.");
    private static AssetTypeValueField Pass(AssetTypeValueField tree) => tree["m_ParsedForm"]["m_SubShaders"]["Array"].Children[0]["m_Passes"]["Array"].Children[0];
    private static List<AssetTypeValueField> Records(AssetTypeValueField tree) => Pass(tree)["progVertex"]["m_SubPrograms"]["Array"].Children;
    private static List<AssetTypeValueField> Names(AssetTypeValueField tree) => Pass(tree)["m_NameIndices"]["Array"].Children;
    private static AssetTypeValueField Addition(AssetTypeValueField tree)
    {
        var after = tree.Clone(); Records(after).Add(Node("data", Number("m_BlobIndex", 3)));
        Names(after).Add(Node("data", Text("first", "ASSET_PIPELINE_COMPATIBILITY"), Number("second", 2))); return after;
    }
    private static AssetTypeValueField Tree()
    {
        var vertex = Node("progVertex", Number("m_CommonParameters", 0), Array("m_SubPrograms", Node("data", Number("m_BlobIndex", 0)), Node("data", Number("m_BlobIndex", 1))));
        var fragment = Node("progFragment", Number("m_CommonParameters", 0), Array("m_SubPrograms"));
        var names = Array("m_NameIndices", Node("data", Text("first", "MONO"), Number("second", 0)), Node("data", Text("first", "STEREO_INSTANCING_ON"), Number("second", 1)));
        var pass = Node("data", names, Number("m_State", 42), vertex, fragment);
        return Node("Shader", Node("m_ParsedForm", Array("m_SubShaders", Node("data", Array("m_Passes", pass)))));
    }
    private static AssetTypeValueField EmptyRecord() => Node("data", new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_ConstantBuffers", "m_ConstantBufferBindings", "m_TextureParams", "m_Samplers" }.Select(name => Array(name)).ToArray());
    private static byte[] Pixel(bool missingOutput = false)
    {
        var code = new List<uint[]> { InstructionWithSuffix(99 | 1u << 11, [4], RegisterOperand(1, 2, 0, 1, 0)), OutputDeclaration(15) };
        if (missingOutput) code.Add(InstructionWithSuffix(31 | 1u << 18, [], ImmediateScalar(1)));
        code.Add(Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)));
        if (missingOutput) { code.Add(Instruction(62)); code.Add(Instruction(21)); }
        code.Add(Instruction(62));
        return BuildProgram(0, [new SignatureEntry("SV_RenderTargetArrayIndex", 0, 4, 1, 0, 1, 0)], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], code);
    }
    private static AssetTypeValueField Number(string name, int value) => new() { TemplateField = new() { Name = name, Type = "int", ValueType = AssetValueType.Int32 }, Value = new(value), Children = [] };
    private static AssetTypeValueField Text(string name, string value) => new() { TemplateField = new() { Name = name, Type = "string", ValueType = AssetValueType.String }, Value = new(value), Children = [] };
    private static AssetTypeValueField Node(string name, params AssetTypeValueField[] children) => new() { TemplateField = new() { Name = name, Type = name, ValueType = AssetValueType.None }, Children = children.ToList() };
    private static AssetTypeValueField Array(string name, params AssetTypeValueField[] children) => Node(name, new AssetTypeValueField {
        TemplateField = new() { Name = "Array", Type = "Array", IsArray = true, ValueType = AssetValueType.Array },
        Value = new(AssetValueType.Array, new AssetTypeArrayInfo(children.Length)), Children = children.ToList() });
}
