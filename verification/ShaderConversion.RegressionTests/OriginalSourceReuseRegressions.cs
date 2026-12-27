using System.Reflection;
using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class OriginalSourceReuseRegressions
{
    private static readonly Type ScopeType = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcParsingScope", true)!;
    private static readonly MethodInfo Read = typeof(D3D11Original2021Source).GetMethod("Read", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Original source analysis reuses exact bytes and immutable plan with fresh results", () => Measured(session =>
        {
            using var owner = Scope(); byte[] bytes = Program(); var plan = Plan();
            var first = D3D11Original2021Source.Preserve(bytes, plan);
            Check(first.Success, Describe(first));
            first.Program[0] ^= 1;
            Invoke(typeof(StageConversionReport).GetMethod("AssociatePrograms", All)!, first.Report, 7, bytes, bytes);
            typeof(StageConversionReport).GetProperty(nameof(StageConversionReport.VersionToken))!.SetValue(first.Report, 0u);
            var second = D3D11Original2021Source.Preserve((byte[])bytes.Clone(), plan);
            Check(second.Success && second.Program.SequenceEqual(bytes) && second.Report.VersionToken != 0 && second.Report.OriginalProgramIndex == null
                && !ReferenceEquals(first.Report, second.Report), "Caller-owned results exposed retained analysis.");
            Check(Count(session, "proof.original2021.source-read.analyses") == 1 && Hits(session) == 1,
                "Exact bytes and the same immutable plan were not reused.");
        }));
        run("Original source reuse cannot borrow success after caller program mutation", () => Measured(session =>
        {
            using var owner = Scope(); byte[] bytes = Program(); var plan = Plan();
            Check(D3D11Original2021Source.Preserve(bytes, plan).Success, "Warm source failed.");
            bytes[0] ^= 1; var invalid = D3D11Original2021Source.Preserve(bytes, plan);
            Check(!invalid.Success && invalid.RejectionKind == ProgramRejectionKind.InvalidData, "Changed bytes inherited source success.");
            bytes[0] ^= 1;
            Check(D3D11Original2021Source.Preserve(bytes, plan).Success && Hits(session) == 1, "Caller mutation changed the owned cache key.");
        }));
        run("Equivalent original source plans share only identical metadata proofs", () => Measured(session =>
        {
            using var owner = Scope(); byte[] bytes = Program(); var first = Plan();
            Check(D3D11Original2021Source.Preserve(bytes, first).Success
                && D3D11Original2021Source.Preserve(bytes, Plan()).Success, "Equivalent independent plan failed.");
            var wrong = D3D11Original2021Source.Preserve(bytes, new(1, false, [], [], [], null, [], null));
            Check(!wrong.Success && wrong.RejectionKind == ProgramRejectionKind.Unsupported && Hits(session) == 1
                && Count(session, "proof.original2021.source-read.analyses") == 2, "Another metadata plan borrowed source success.");
        }));
        run("Original source plan snapshots exclude caller-owned metadata changes", () => Measured(session =>
        {
            using var owner = Scope(); int[] masks = [15];
            var buffers = new List<Original2021Buffer> { new(0, 1, masks) };
            var plan = new Original2021StagePlan(0, false, buffers, [], [], null, [], null);
            var bytes = BuildProgram(0, [], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
                [InstructionWithSuffix(89, [], RegisterOperand(8, 2, 1, 0xe4, 0, 1)), OutputDeclaration(15),
                    Instruction(54, OutputDestination(15, 0), RegisterOperand(8, 2, 1, 0xe4, 0, 0)), Instruction(62)]);
            Check(D3D11Original2021Source.Preserve(bytes, plan).Success, "Original field plan failed.");
            masks[0] = 0; buffers.Clear();
            Check(D3D11Original2021Source.Preserve(bytes, plan).Success && Hits(session) == 1,
                "Caller collections changed an immutable plan.");
            var changed = new Original2021StagePlan(0, false, [new(0, 1, masks)], [], [], null, [], null);
            Check(!D3D11Original2021Source.Preserve(bytes, changed).Success,
                "A new unreadable field plan borrowed the former plan's success.");
        }));
        run("Alternate original source read modes always rerun their own analysis", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program(); var plan = Plan();
            for (int repeat = 0; repeat < 2; repeat++)
                for (int mode = 0; mode < 8; mode++)
                    Invoke(Read, null, bytes, plan, (mode & 1) != 0, (mode & 2) != 0, null, null, (mode & 4) != 0);
            Check(Count(session, "proof.original2021.source-read.analyses") == 16 && Hits(session) == 0,
                "An alternate read mode borrowed a strict preservation result.");
        }));
        run("Cohort literal source proofs never reuse ordinary analysis", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program(); var plan = Plan();
            Check(D3D11Original2021Source.Preserve(bytes, plan).Success, "Warm source failed.");
            for (int i = 0; i < 2; i++) Invoke(Read, null, bytes, plan, false, false, (uint?)0, null, false);
            Check(Count(session, "proof.original2021.source-read.analyses") == 3 && Hits(session) == 0,
                "A cohort-owned literal proof reused another analysis.");
        }));
        run("Original source reuse ends at each independent owner boundary", () => Measured(session =>
        {
            var bytes = Program(); var plan = Plan();
            using (Scope())
            {
                Check(D3D11Original2021Source.Preserve(bytes, plan).Success, "First owner failed.");
                using (Scope()) Check(D3D11Original2021Source.Preserve(bytes, plan).Success, "Independent owner failed.");
                Check(D3D11Original2021Source.Preserve(bytes, plan).Success, "Restored outer owner failed.");
            }
            Check(D3D11Original2021Source.Preserve(bytes, plan).Success && D3D11Original2021Source.Preserve(bytes, plan).Success,
                "Unscoped proof failed.");
            Check(Count(session, "proof.original2021.source-read.analyses") == 4 && Hits(session) == 1,
                "Source success crossed an independent or disposed scope.");
        }));
        run("Rejected original source analyses stay uncached", () => Measured(session =>
        {
            using var owner = Scope(); var bytes = Program(); var wrong = new Original2021StagePlan(1, false, [], [], [], null, [], null);
            var first = D3D11Original2021Source.Preserve(bytes, wrong); var second = D3D11Original2021Source.Preserve(bytes, wrong);
            Check(!first.Success && first.RejectionKind == second.RejectionKind && first.Diagnostics.SequenceEqual(second.Diagnostics)
                && Count(session, "proof.original2021.source-read.analyses") == 2
                && Count(session, "dxbc.cache.original2021-preserve.admissions") == 0, "Source rejection was cached or reclassified.");
        }));
        run("A full original source analysis budget preserves uncached validation", () => Measured(session =>
        {
            using var owner = Scope(); Type keyType = ScopeType.GetNestedType("ByteKey", All)!;
            var key = Invoke(keyType.GetConstructor(All, null, [typeof(byte[])], null)!, null, Array.Empty<byte>())!;
            const long maximum = 16L * 1024 * 1024;
            Check(Invoke(ScopeType.GetMethod("Admit", All)!, owner, key, maximum - 320, "regression-budget") != null, "Budget reservation failed.");
            var bytes = Program(); var plan = Plan();
            Check(D3D11Original2021Source.Preserve(bytes, plan).Success && D3D11Original2021Source.Preserve(bytes, plan).Success,
                "Cache budget changed source support.");
            Check(Hits(session) == 0 && Count(session, "dxbc.cache.original2021-preserve.budget-bypasses") == 2
                && (long)ScopeType.GetField("retainedBytes", All)!.GetValue(owner)! == maximum, "Source analysis exceeded its bounded owner cache.");
        }));
        run("Original source value key distinguishes every supported metadata shape", () =>
        {
            void Different(Original2021StagePlan first, Original2021StagePlan second)
                => Check(!Key(first).Equals(Key(second)) && !Key(second).Equals(Key(first)), "Distinct source plans acquired one value key.");
            Original2021StagePlan Make(int stage = 0, bool stereo = false, Original2021Buffer[]? buffers = null,
                TextureSlot[]? textures = null, int[]? samplers = null, int? stereoBuffer = null,
                StereoRowMapping[]? banks = null, int? baseBuffer = null, int? structured = null, int stride = 0)
                => new(stage, stereo, buffers ?? [], textures ?? [], samplers ?? [], stereoBuffer, banks ?? [], baseBuffer, structured, stride);
            Different(Make(), Make(stage: 1)); Different(Make(), Make(stereo: true));
            Different(Make(buffers: [new(0, 1, [15])]), Make(buffers: [new(1, 1, [15])]));
            Different(Make(buffers: [new(0, 1, [15])]), Make(buffers: [new(0, 2, [15, 15])]));
            Different(Make(buffers: [new(0, 1, [15])]), Make(buffers: [new(0, 1, [7])]));
            Different(Make(buffers: [new(0, 1, [15])]), Make(buffers: [new(0, 1, [15], 0, true)]));
            Different(Make(buffers: [new(0, 1, [15]), new(1, 1, [1])]), Make(buffers: [new(1, 1, [1]), new(0, 1, [15])]));
            Different(Make(textures: [new(0, 3)]), Make(textures: [new(1, 3)]));
            Different(Make(textures: [new(0, 3)]), Make(textures: [new(0, 5)]));
            Different(Make(samplers: [0]), Make(samplers: [1]));
            Different(Make(samplers: [0, 1]), Make(samplers: [1, 0]));
            var paired = new[] { new Original2021Buffer(0, 8, Enumerable.Repeat(15, 8)), new(1, 8, Enumerable.Repeat(15, 8)) };
            Different(Make(stereo: true, buffers: paired, stereoBuffer: 0, banks: [new(0, 2, 0)]), Make(stereo: true, buffers: paired, stereoBuffer: 1, banks: [new(0, 2, 0)]));
            Different(Make(stereo: true, buffers: paired, stereoBuffer: 0, banks: [new(0, 2, 0)]), Make(stereo: true, buffers: paired, stereoBuffer: 0, banks: [new(2, 2, 2)]));
            Different(Make(stereo: true, buffers: paired, stereoBuffer: 0, banks: [new(0, 2, 0)]), Make(stereo: true, buffers: paired, stereoBuffer: 0, banks: [new(0, 8, 0)]));
            var instanced = new[] { new Original2021Buffer(0, 2, [15, 15], 1), new(13, 1, [1]), new(14, 1, [1]) };
            Different(Make(buffers: instanced, baseBuffer: 13), Make(buffers: instanced, baseBuffer: 14));
            Different(Make(stage: 1, buffers: [new(14, 1, [1])], baseBuffer: 14, structured: 7, stride: 16), Make(stage: 1, buffers: [new(14, 1, [1])], baseBuffer: 14, structured: 8, stride: 16));
            Different(Make(stage: 1, buffers: [new(14, 1, [1])], baseBuffer: 14, structured: 7, stride: 16), Make(stage: 1, buffers: [new(14, 1, [1])], baseBuffer: 14, structured: 7, stride: 32));
            Check(Key(Plan()).Equals(Key(Plan())) && Key(Plan()).GetHashCode() == Key(Plan()).GetHashCode(), "Equal plan values did not match.");
        });
        run("Original source plan hash collisions retain full value comparison", () =>
        {
            object first = Key(Plan()); object second = Key(new(1, false, [], [], [], null, [], null));
            second.GetType().GetField("hash", All)!.SetValue(second, first.GetHashCode());
            Check(first.GetHashCode() == second.GetHashCode() && !first.Equals(second) && !second.Equals(first),
                "A controlled hash collision borrowed another plan's metadata.");
        });
        run("Original source key accounts for the complete current plan surface", () =>
        {
            string[] expected = ["Stage", "Stereo", "Buffers", "Textures", "Samplers", "StereoBuffer", "StereoBanks", "BaseBuffer", "StructuredBufferRegister", "StructuredBufferByteStride"];
            Check(typeof(Original2021StagePlan).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Order().SequenceEqual(expected.Order()),
                "Original stage plan gained a field requiring explicit cache-identity review.");
        });
        run("Original preservation cache accounts for retained semantic strings", () =>
        {
            StageConversionReport Report(string name)
            {
                var bytes = BuildProgram(0, [new SignatureEntry(name, 0, 0, 3, 0, 15, 15)],
                    [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
                    [InputDeclaration(15), OutputDeclaration(15), Instruction(54, OutputDestination(15, 0), InputSwizzle(0)), Instruction(62)]);
                var result = D3D11Original2021Source.Preserve(bytes, Plan()); Check(result.Success, Describe(result)); return result.Report;
            }
            var estimate = typeof(D3D11Original2021Source).GetMethod("PreservedReportBytes", All)!;
            long shortSize = (long)Invoke(estimate, null, Report("A"), Plan())!;
            long longSize = (long)Invoke(estimate, null, Report(new string('A', 4096)), Plan())!;
            Check(longSize - shortSize >= 2L * 4095, "Retained semantic text was omitted from the bounded cache estimate.");
        });
    }

    private static IDisposable Scope() => (IDisposable)Invoke(ScopeType.GetMethod("Begin", All)!, null)!;
    private static void Measured(Action<ConversionMeasurementSession> action)
    { using var session = ConversionMeasurements.CreateRequest("original-source-reuse"); using var active = session.Activate(); action(session); }
    private static long Count(ConversionMeasurementSession session, string name)
        => session.Capture().Counters.TryGetValue(name, out long count) ? count : 0;
    private static long Hits(ConversionMeasurementSession session) => Count(session, "dxbc.cache.original2021-preserve.hits");
    private static object Key(Original2021StagePlan plan)
        => Invoke(ScopeType.GetNestedType("Original2021PlanKey", All)!.GetConstructors(All).Single(), null, plan)!;
    private static string Describe(StageConversionResult result) => string.Join("; ", result.Diagnostics);
    private static Original2021StagePlan Plan() => new(0, false, [], [], [], null, [], null);
    private static byte[] Program() => BuildProgram(0, [], [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
        [OutputDeclaration(15), Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)), Instruction(62)]);
}
