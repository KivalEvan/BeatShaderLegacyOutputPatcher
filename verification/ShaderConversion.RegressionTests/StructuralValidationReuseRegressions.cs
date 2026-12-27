using System.Reflection;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class StructuralValidationReuseRegressions
{
    private static readonly Type ScopeType = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcParsingScope", true)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Completed structural validation reuses exact bytes with fresh results", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program();
            var first = D3D11ProgramValidator.Validate(bytes);
            var second = D3D11ProgramValidator.Validate((byte[])bytes.Clone());
            Check(first.Success && second.Success && !ReferenceEquals(first, second)
                && !ReferenceEquals(first.Diagnostics, second.Diagnostics), "Cached validation did not return fresh caller-owned results.");
            Check(Count(session, "proof.program-structural-validation.attempts") == 2
                && Count(session, "dxbc.validator.instruction-scan.attempts") == 1
                && Count(session, "dxbc.cache.structural-validation.hits") == 1, "Exact bytes were not reused within their owner.");
        }));
        run("Caller mutation cannot change a retained structural validation key", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program();
            Check(D3D11ProgramValidator.Validate(bytes).Success, "Warm source failed.");
            bytes[0] ^= 1;
            var invalid = D3D11ProgramValidator.Validate(bytes);
            Check(!invalid.Success && invalid.RejectionKind == ProgramRejectionKind.InvalidData, "Changed bytes borrowed structural success.");
            bytes[0] ^= 1;
            Check(D3D11ProgramValidator.Validate(bytes).Success
                && Count(session, "dxbc.cache.structural-validation.hits") == 1, "Caller mutation corrupted the original key snapshot.");
        }));
        run("Structural validation reuse ends at owner disposal", () => Measured(session =>
        {
            var bytes = Program();
            using (Scope()) Check(D3D11ProgramValidator.Validate(bytes).Success && D3D11ProgramValidator.Validate(bytes).Success, "First owner failed.");
            using (Scope()) Check(D3D11ProgramValidator.Validate(bytes).Success, "Second owner failed.");
            Check(D3D11ProgramValidator.Validate(bytes).Success && D3D11ProgramValidator.Validate(bytes).Success, "Unscoped validation failed.");
            Check(Count(session, "dxbc.validator.instruction-scan.attempts") == 4
                && Count(session, "dxbc.cache.structural-validation.hits") == 1, "Structural success crossed an owner or unscoped lifetime.");
        }));
        run("Invalid unsupported and resource-limited structural proofs stay uncached", () => Measured(session =>
        {
            using var owner = Scope();
            var invalid = Program(); invalid[0] ^= 1;
            foreach (var item in new[] {
                (Bytes: invalid, Kind: ProgramRejectionKind.InvalidData),
                (Bytes: Program(Instruction(2000)), Kind: ProgramRejectionKind.Unsupported),
                (Bytes: Program(TemporaryDeclaration(4097)), Kind: ProgramRejectionKind.ResourceLimit) })
            {
                var first = D3D11ProgramValidator.Validate(item.Bytes); var second = D3D11ProgramValidator.Validate(item.Bytes);
                Check(!first.Success && first.RejectionKind == item.Kind && second.RejectionKind == item.Kind
                    && first.Diagnostics.SequenceEqual(second.Diagnostics), "A structural rejection changed on repetition.");
            }
            Check(Count(session, "dxbc.cache.structural-validation.hits") == 0
                && Count(session, "dxbc.cache.structural-validation.admissions") == 0, "A failed proof was retained as structural success.");
        }));
        run("A full owner budget preserves uncached structural validation", () => Measured(session =>
        {
            using var owner = Scope(); var keyType = ScopeType.GetNestedType("ByteKey", All)!;
            var key = Invoke(keyType.GetConstructor(All, null, [typeof(byte[])], null)!, null, Array.Empty<byte>())!;
            const long maximum = 16L * 1024 * 1024;
            Check(Invoke(ScopeType.GetMethod("Admit", All)!, owner, key, maximum - 320, "regression-budget") != null, "Budget reservation failed.");
            var bytes = Program(); Check(D3D11ProgramValidator.Validate(bytes).Success && D3D11ProgramValidator.Validate(bytes).Success, "Budget bypass changed validity.");
            Check(Count(session, "dxbc.cache.structural-validation.hits") == 0
                && Count(session, "dxbc.cache.structural-validation.budget-bypasses") == 2
                && (long)ScopeType.GetField("retainedBytes", All)!.GetValue(owner)! == maximum, "Structural success exceeded or bypassed the accounting contract.");
        }));
        run("Structural success never approves a mismatched current stage plan", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program();
            Check(D3D11ProgramValidator.Validate(bytes).Success, "Warm source failed.");
            var result = D3D11Original2021Source.Preserve(bytes, new Original2021StagePlan(1, false, [], [], [], null, [], null));
            Check(!result.Success && result.RejectionKind == ProgramRejectionKind.Unsupported
                && Count(session, "dxbc.cache.structural-validation.hits") == 1, "Structural reuse authorized incompatible current metadata.");
        }));
    }

    private static IDisposable Scope() => (IDisposable)Invoke(ScopeType.GetMethod("Begin", All)!, null)!;
    private static void Measured(Action<ConversionMeasurementSession> action)
    { using var session = ConversionMeasurements.CreateRequest("structural-reuse-regression"); using var active = session.Activate(); action(session); }
    private static long Count(ConversionMeasurementSession session, string name)
        => session.Capture().Counters.TryGetValue(name, out long count) ? count : 0;
    private static byte[] Program(params uint[][] extra)
    {
        var instructions = new List<uint[]> { OutputDeclaration(15) };
        instructions.AddRange(extra);
        instructions.Add(Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)));
        instructions.Add(Instruction(62));
        return BuildProgram(0, [], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], instructions);
    }
}
