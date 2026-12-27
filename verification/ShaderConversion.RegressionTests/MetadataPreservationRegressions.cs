using System.Collections;
using System.Reflection;
using AssetsTools.NET;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using static TestSupport;

internal static class MetadataPreservationRegressions
{
    private static readonly Type Table = typeof(BundleConverter).Assembly.GetType("ShaderConversion.UnityProgramTable", true)!;
    private static readonly MethodInfo DecodeTable = Table.GetMethod("Decode", All)!;
    private static readonly MethodInfo ValidateDependencies = typeof(OriginalParsedShaderDependencies).GetMethod("Validate", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Canonical empty program table records absence only under explicit policy", () =>
        {
            var compressed = Literal(new byte[4]); var before = (byte[])compressed.Clone();
            Check(Decode(compressed, 4, 12, true).Count == 0, "Empty table acquired a program.");
            Check(compressed.SequenceEqual(before), "Table decoding changed source bytes.");
        });
        run("Empty program table still requires an explicit absence policy", () =>
            Invalid(() => Decode(Literal(new byte[4]), 4, 12)));
        run("Empty program table cannot hide trailing opaque bytes", () =>
            Invalid(() => Decode(Literal(new byte[5]), 5, 12, true)));
        run("Program table still preserves every opaque program at both entry widths", () =>
        {
            foreach (int width in new[] { 8, 12 })
            {
                byte[] raw = RawTable(width, [1, 2, 3], [7, 8, 9, 10]);
                var result = Decode(Literal(raw), raw.Length, width);
                Check(result.Count == 2 && ((byte[])result[0]!).SequenceEqual(new byte[] { 1, 2, 3 })
                    && ((byte[])result[1]!).SequenceEqual(new byte[] { 7, 8, 9, 10 }), "Opaque program membership or bytes changed.");
            }
        });
        run("Program ranges cannot overlap the table or each other", () =>
        {
            byte[] tableOverlap = RawTable(12, [1, 2, 3]); Write(tableOverlap, 4, 4);
            Invalid(() => Decode(Literal(tableOverlap), tableOverlap.Length, 12));
            byte[] programsOverlap = RawTable(12, [1, 2, 3], [4, 5, 6]); Write(programsOverlap, 16, BitConverter.ToUInt32(programsOverlap, 4));
            Invalid(() => Decode(Literal(programsOverlap), programsOverlap.Length, 12));
        });
        run("Program table rejects nonzero segment references and truncated entries", () =>
        {
            byte[] segment = RawTable(12, [1]); Write(segment, 12, 1);
            Invalid(() => Decode(Literal(segment), segment.Length, 12));
            byte[] truncated = new byte[4]; Write(truncated, 0, 1);
            Invalid(() => Decode(Literal(truncated), truncated.Length, 12));
        });
        run("Rootless parsed dependency preservation remains explicitly opt in", () =>
        {
            var error = Catch(() => Validate(Declarations(("RenderType", "Opaque")), "2019.4.28f1", false, false));
            Check(error.GetType().Name == "UnsupportedShaderException", "Default policy admitted rootless labels.");
        });
        run("Rooted opaque labels retain order repetitions and bytes", () =>
        {
            var tree = Declarations(("A", "B"), ("A", "B"), ("B", "A"));
            var before = tree.WriteToByteArray(); Check(before.Length > 0, "Dependency fixture has no serialized bytes.");
            Validate(tree, "2018.1.6f1", true, false);
            Check(tree.WriteToByteArray().SequenceEqual(before), "Dependency validation changed ordered labels.");
        });
        run("Opaque dependency declarations reject empty labels", () =>
        {
            Invalid(() => Validate(Declarations(("", "A")), "2018.1.6f1", true, false));
            Invalid(() => Validate(Declarations(("A", "")), "2018.1.6f1", true, false));
        });
        run("Opaque dependency declaration work budget remains enforced", () =>
        {
            var tree = Declarations(Enumerable.Repeat(("A", "B"), 4097).ToArray());
            var error = Catch(() => Validate(tree, "2018.1.6f1", true, false));
            Check(error.GetType().Name == "ShaderValidationException"
                && error.GetType().GetProperty("Failure", All)!.GetValue(error)!.ToString() == "ResourceLimit", "Declaration count budget was bypassed.");
        });
        run("Rootless opt in cannot infer a serialization schema from an Editor version", () =>
        {
            // Deliberately lacks required storage fields: even a previously allowed
            // version cannot qualify an incomplete embedded representation.
            Invalid(() => Validate(Declarations(("A", "B")), "2019.3.1f1", false, true));
        });
    }

    private static IList Decode(byte[] bytes, int length, int width, bool allowEmpty = false)
        => (IList)Invoke(DecodeTable, null, bytes, length, width, false, allowEmpty, 1024)!;
    private static void Validate(AssetTypeValueField tree, string version, bool rooted, bool preserve)
        => Invoke(ValidateDependencies, null, tree, version,
            rooted ? new[] { new OriginalGraphPointerOccurrence() } : Array.Empty<OriginalGraphPointerOccurrence>(), preserve);
    private static void Invalid(Action action)
        => Check(Catch(action).GetType().Name == "ShaderValidationException", "Malformed metadata did not retain fatal validation.");
    private static byte[] RawTable(int width, params byte[][] programs)
    {
        var raw = new byte[4 + width * programs.Length + programs.Sum(p => p.Length)]; Write(raw, 0, (uint)programs.Length);
        int at = 4 + width * programs.Length;
        for (int i = 0; i < programs.Length; i++)
        { Write(raw, 4 + width * i, (uint)at); Write(raw, 8 + width * i, (uint)programs[i].Length); programs[i].CopyTo(raw, at); at += programs[i].Length; }
        return raw;
    }
    private static void Write(byte[] raw, int offset, uint word) => BitConverter.GetBytes(word).CopyTo(raw, offset);
    private static byte[] Literal(byte[] raw)
    {
        var bytes = new List<byte> { (byte)(Math.Min(raw.Length, 15) << 4) };
        if (raw.Length >= 15) { int extra = raw.Length - 15; while (extra >= 255) { bytes.Add(255); extra -= 255; } bytes.Add((byte)extra); }
        bytes.AddRange(raw); return bytes.ToArray();
    }
    private static AssetTypeValueField Declarations(params (string From, string To)[] declarations)
    {
        AssetTypeValueField Text(string name, string value) => new()
        { TemplateField = new() { Name = name, Type = "string", ValueType = AssetValueType.String }, Value = new(value), Children = [] };
        AssetTypeValueField Node(string name, params AssetTypeValueField[] children) => new()
        { TemplateField = new() { Name = name, Type = name, ValueType = AssetValueType.None }, Children = children.ToList() };
        var array = new AssetTypeValueField
        {
            TemplateField = new() { Name = "Array", Type = "Array", IsArray = true, ValueType = AssetValueType.Array },
            Value = new(AssetValueType.Array, new AssetTypeArrayInfo(declarations.Length)),
            Children = declarations.Select(d => Node("data", Text("from", d.From), Text("to", d.To))).ToList()
        };
        return Node("Shader", Node("m_ParsedForm", Node("m_Dependencies", array)));
    }
}
