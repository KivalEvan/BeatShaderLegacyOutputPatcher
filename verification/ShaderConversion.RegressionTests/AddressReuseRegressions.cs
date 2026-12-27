using System.Collections;
using System.Reflection;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class AddressReuseRegressions
{
    private static readonly Assembly Core = typeof(D3D11Original2021Source).Assembly;
    private static readonly Type ScopeType = Core.GetType("ShaderConversion.Core.DxbcParsingScope", true)!;
    private static readonly Type Format = Core.GetType("ShaderConversion.Core.DxbcFormat", true)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Exact original tokens reuse only completed address facts", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program([Set(2)]);
            var first = Preserve(bytes); var second = Preserve((byte[])bytes.Clone());
            Check(first.Success && second.Success && first.Program.SequenceEqual(second.Program), Describe(second));
            // A complete Preserve hit can bypass this lower-level lookup.
            var repeated = Analysis((byte[])bytes.Clone());
            Check(Query(repeated.Analysis, repeated.Consumer, repeated.Buffer), "Repeated address facts did not retain the readable bound.");
            Check(Count(session, "proof.integer-address.analyses") == 1 && Count(session, "dxbc.cache.integer-address.hits") == 1,
                "Exact token copies did not reuse their completed address facts.");
        }));
        run("Changed original integer tokens cannot reuse a different bound", () => Measured(session =>
        {
            using var owner = Scope(); Check(Preserve(Program([Set(2)])).Success, "Warm source failed.");
            var changed = Preserve(Program([Set(4)]));
            Check(!changed.Success && changed.RejectionKind == ProgramRejectionKind.Unsupported, "Changed address tokens borrowed the warm bound.");
            Check(Count(session, "proof.integer-address.analyses") == 2, "Changed original tokens did not run their own analysis.");
        }));
        run("Cached index ranges recheck every current readable field mask", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program([Set(2)]);
            Check(Preserve(bytes).Success, "Warm source failed.");
            var result = Preserve(bytes, masks: [15, 15, 0, 15]);
            Check(!result.Success && result.Diagnostics.Any(d => d.Contains("padding", StringComparison.Ordinal)), Describe(result));
            Check(Count(session, "proof.integer-address.analyses") == 1 && Count(session, "dxbc.cache.integer-address.hits") == 1,
                "The changed plan reused field approval or recomputed address facts.");
        }));
        run("Current declaration mismatches remain invalid after an address cache hit", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program([Set(2)]);
            Check(Preserve(bytes).Success, "Warm source failed.");
            var result = D3D11Original2021Source.Preserve(bytes, Plan(3));
            Check(!result.Success && result.RejectionKind == ProgramRejectionKind.InvalidData, Describe(result));
        }));
        run("View mode reuses intervals without caching stage admission", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program([Instruction(54, Destination(1, 0), InputSelectOne(0, 0))]);
            var strict = Preserve(bytes); var view = Preserve(bytes, view: true); var repeated = Preserve(bytes);
            Check(!strict.Success && !repeated.Success && strict.Diagnostics.SequenceEqual(repeated.Diagnostics), "Strict rejection changed after a view proof.");
            Check(view.Success && view.Report.OriginalBufferViewReads?.Count == 1 && view.Program.SequenceEqual(bytes), Describe(view));
            Check(Count(session, "proof.integer-address.analyses") == 1 && Count(session, "dxbc.cache.integer-address.hits") == 2,
                "Strict/view mode incorrectly keyed or skipped the shared address facts.");
        }));
        run("Each relative consumer retains its own reaching definition", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program([Set(1), Read(), Set(3)], appendRead: true);
            Check(Preserve(bytes).Success, "Warm source failed.");
            var result = Preserve(bytes, masks: [15, 15, 15, 0]);
            Check(!result.Success && result.Diagnostics.Any(d => d.Contains("row 3", StringComparison.Ordinal)), Describe(result));
        }));
        run("Owner disposal and nesting isolate address fact reuse", () => Measured(session =>
        {
            var bytes = Program([Set(2)]);
            using (Scope())
            {
                Check(Preserve(bytes).Success, "Parent source failed.");
                using (Scope())
                {
                    Check(Preserve(bytes).Success && Preserve(bytes).Success, "Nested source failed.");
                    var nested = Analysis(bytes); Check(Query(nested.Analysis, nested.Consumer, nested.Buffer), "Nested address lookup failed.");
                }
                Check(Preserve(bytes).Success, "Restored parent source failed.");
                var restored = Analysis(bytes); Check(Query(restored.Analysis, restored.Consumer, restored.Buffer), "Restored parent address lookup failed.");
            }
            using (Scope()) Check(Preserve(bytes).Success, "New owner source failed.");
            Check(Count(session, "proof.integer-address.analyses") == 3 && Count(session, "dxbc.cache.integer-address.hits") == 2,
                "Address facts crossed owner lifetimes or nested scopes.");
        }));
        run("A full parsing budget bypasses reuse without changing conversion", () => Measured(session =>
        {
            using var owner = Scope();
            var keyType = ScopeType.GetNestedType("ByteKey", All)!;
            var key = Invoke(keyType.GetConstructor(All, null, [typeof(byte[])], null)!, null, Array.Empty<byte>())!;
            const long maximum = 16L * 1024 * 1024;
            Check(Invoke(ScopeType.GetMethod("Admit", All)!, owner, key, maximum - 320, "regression-budget") != null,
                "Could not reserve the existing parsing budget.");
            var bytes = Program([Set(2)]); var first = Preserve(bytes); var second = Preserve(bytes);
            Check(first.Success && second.Success && first.Program.SequenceEqual(second.Program), Describe(second));
            Check(Count(session, "dxbc.cache.integer-address.hits") == 0 && Count(session, "proof.integer-address.analyses") == 2
                && Count(session, "dxbc.cache.integer-address.budget-bypasses") == 2, "A full budget did not preserve the uncached path.");
            Check((long)Get(owner, "retainedBytes")! == maximum, "Address facts exceeded the existing per-owner cap.");
        }));
        run("Cached facts cannot authorize a foreign consumer or operand", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program([Set(2)]);
            var first = Analysis(bytes); var second = Analysis(bytes);
            AssertInvalid(() => Query(first.Analysis, second.Consumer, second.Buffer));
            AssertInvalid(() => Query(first.Analysis, first.Consumer, second.Buffer));
            Check(Query(second.Analysis, second.Consumer, second.Buffer), "The matching current consumer did not use cached facts.");
            Check(Count(session, "proof.integer-address.analyses") == 1 && Count(session, "dxbc.cache.integer-address.hits") == 1,
                "The consumer-identity control did not exercise a cache hit.");
        }));
        run("Retained address facts release working CFG states and predicates", () => Measured(session =>
        {
            using var owner = Scope(); var item = Analysis(Program([Set(2)]));
            Check(Get(item.Analysis, "before") == null && Get(item.Analysis, "thresholds") == null,
                "Completed analysis retained its working CFG states.");
            var facts = Get(item.Analysis, "facts")!;
            var entries = (Array)Get(facts, "entries")!;
            Check(entries.Length == 1 && entries.GetType().GetElementType()!.IsValueType,
                "The cache did not retain compact relative-read values.");
            Check(entries.GetType().GetElementType()!.GetFields(All).All(f => f.FieldType.IsPrimitive),
                "A retained read interval contains a shader, state or predicate object.");
        }));
        run("Address work-limit failures are never cached as completed facts", () => Measured(session =>
        {
            using var owner = Scope(); var instructions = new List<uint[]> {
                Set(0), Instruction(48), Instruction(33, Destination(1, 1), Temp(), ImmediateScalar(100000)),
                InstructionWithSuffix(3u | 0x40000u, [], RegisterOperand(0, 2, 2, 0, 1)), Read() };
            for (uint i = 1; i <= 400; i++) instructions.Add(Instruction(54, OutputDestination(15, 0), ImmediateScalar(i * 16)));
            instructions.Add(Instruction(30, Destination(1, 0), Temp(), ImmediateScalar(1))); instructions.Add(Instruction(22));
            var bytes = Program(instructions.ToArray(), appendRead: false);
            var first = Preserve(bytes); var second = Preserve(bytes);
            Check(!first.Success && first.RejectionKind == ProgramRejectionKind.ResourceLimit
                && second.RejectionKind == first.RejectionKind && first.Diagnostics.SequenceEqual(second.Diagnostics), Describe(second));
            Check(Count(session, "proof.integer-address.analyses") == 2 && Count(session, "proof.integer-address.completed") == 0
                && Count(session, "dxbc.cache.integer-address.hits") == 0, "A failed fixed point populated the completed cache.");
        }));
    }

    private static void Measured(Action<ConversionMeasurementSession> action)
    { using var session = ConversionMeasurements.CreateRequest("address-reuse-regression"); using var active = session.Activate(); action(session); }
    private static long Count(ConversionMeasurementSession session, string name)
        => session.Capture().Counters.TryGetValue(name, out long value) ? value : 0;
    private static IDisposable Scope() => (IDisposable)Invoke(ScopeType.GetMethod("Begin", All)!, null)!;
    private static object? Get(object value, string name) => value.GetType().GetField(name, All)!.GetValue(value);
    private static StageConversionResult Preserve(byte[] bytes, int[]? masks = null, bool view = false)
        => D3D11Original2021Source.Preserve(bytes, Plan(4, masks, view));
    private static Original2021StagePlan Plan(int rows, int[]? masks = null, bool view = false)
        => new(0, false, [new Original2021Buffer(0, rows, masks ?? Enumerable.Repeat(15, rows).ToArray(), 0, view)], [], [], null, [], null);
    private static string Describe(StageConversionResult result) => result.RejectionKind + ": " + string.Join("; ", result.Diagnostics);
    private static uint[] Temp() => RegisterOperand(0, 2, 2, 0, 0);
    private static uint[] Set(uint value) => Instruction(54, Destination(1, 0), ImmediateScalar(value));
    private static uint[] Read()
    {
        var cb = RegisterOperand(8, 2, 1, 0xe4, 0, 0); cb[0] |= 3u << 25;
        return Instruction(54, OutputDestination(15, 0), cb.Concat(Temp()).ToArray());
    }
    private static byte[] Program(uint[][] body, bool appendRead = true)
    {
        var instructions = new List<uint[]> {
            InstructionWithSuffix(89u | 0x800u, [], RegisterOperand(8, 2, 0, 15, 0, 4)),
            InputDeclaration(1), OutputDeclaration(15), TemporaryDeclaration(2),
            Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)) };
        instructions.AddRange(body); if (appendRead) instructions.Add(Read()); instructions.Add(Instruction(62));
        return BuildProgram(0, [new SignatureEntry("TEXCOORD", 0, 0, 3, 0, 1, 1)],
            [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], instructions);
    }
    private static (object Analysis, object Consumer, object Buffer) Analysis(byte[] bytes)
    {
        var sections = (IEnumerable)Invoke(Format.GetMethod("ParseContainer", All)!, null, bytes)!;
        var code = sections.Cast<object>().Single(s => (string)Get(s, "Tag")! == "SHDR");
        var shader = Invoke(Format.GetMethod("DecodeShader", All)!, null, Get(code, "Data"))!;
        var flowType = Core.GetType("ShaderConversion.Core.DxbcStructuredControlFlow", true)!;
        var flow = Invoke(flowType.GetMethod("Create", All)!, null, shader)!;
        var type = Core.GetType("ShaderConversion.Core.DxbcIntegerAddressAnalysis", true)!;
        var analysis = Invoke(type.GetConstructors(All).Single(c => !c.IsStatic), null, shader, flow)!;
        var instructions = ((IEnumerable)Get(shader, "Instructions")!).Cast<object>();
        var consumer = instructions.Single(i => ((IEnumerable)Get(i, "Operands")!).Cast<object>().Any(o => (int)Get(o, "Kind")! == 8
            && ((Array)Get(o, "Indices")!).Length == 2 && Get(((Array)Get(o, "Indices")!).GetValue(1)!, "Relative") != null));
        var buffer = ((IEnumerable)Get(consumer, "Operands")!).Cast<object>().Single(o => (int)Get(o, "Kind")! == 8);
        return (analysis, consumer, buffer);
    }
    private static bool Query(object analysis, object consumer, object buffer)
    {
        object?[] arguments = [consumer, buffer, 4u, new[] { 15, 15, 15, 15 }, 15, null];
        return (bool)Invoke(analysis.GetType().GetMethod("TryReadable", All)!, analysis, arguments)!;
    }
    private static void AssertInvalid(Action action)
    {
        var error = Catch(action);
        Check(error.GetType().Name == "UnsupportedProgramException"
            && (ProgramRejectionKind)error.GetType().GetProperty("Kind", All)!.GetValue(error)! == ProgramRejectionKind.InvalidData,
            "A foreign consumer was not rejected as invalid.");
    }
}
