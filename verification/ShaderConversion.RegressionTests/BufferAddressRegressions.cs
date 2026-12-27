using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class BufferAddressRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Ordinary CB index constants need no loop", () => Accepted([Set(0, 3)], 4));
        run("UMin bounds an otherwise unknown unsigned CB index", () => Accepted([Op(84, 0, InputSelectOne(0, 0), Imm(7))], 8));
        run("Bit masks bound original integer CB indices", () => Accepted([Op(1, 0, InputSelectOne(0, 0), Imm(7))], 8));
        run("Derived integer CB addresses preserve multiply-add ranges", () => Accepted([
            Op(84, 0, InputSelectOne(0, 0), Imm(3)),
            Instruction(35, Destination(1, 0), Temp(0), Imm(6), Imm(2))], 21));
        run("IF arm joins include every reaching index definition", () => Accepted([
            If(InputSelectOne(0, 0)), Set(0, 2), Instruction(18), Set(0, 4), Instruction(21)], 5));
        run("MOVC bounds include both original selected indices", () => Accepted([
            Instruction(55, Destination(1, 0), InputSelectOne(0, 0), Imm(1), Imm(3))], 4));
        run("An undefined IF arm cannot acquire the other arm's bound", () => Rejected([
            If(InputSelectOne(0, 0)), Set(0, 2), Instruction(21)], 4, "no bounded integer reaching definition"));
        run("MOVC cannot hide its unbounded alternative", () => Rejected([
            Instruction(55, Destination(1, 0), InputSelectOne(0, 0), Imm(1), InputSelectOne(1, 0))], 4, "no bounded integer reaching definition"));
        run("Unsigned branch guards constrain the consumed original index", () => Accepted([
            Instruction(54, Destination(1, 0), InputSelectOne(0, 0)),
            Instruction(80, Destination(1, 1), Temp(0), Imm(4)), If(Temp(1), nonzero: false), Read(), Instruction(21)], 4, addRead: false));
        run("Guard facts expire when the compared index is overwritten", () => Rejected([
            Instruction(54, Destination(1, 0), InputSelectOne(0, 0)),
            Instruction(80, Destination(1, 1), Temp(0), Imm(4)),
            Instruction(54, Destination(1, 0), InputSelectOne(1, 0)),
            If(Temp(1), nonzero: false), Read(), Instruction(21)], 4, "no bounded integer reaching definition", addRead: false));
        run("A comparison overwriting its own source cannot refine the old index", () => Rejected([
            Instruction(54, Destination(1, 0), InputSelectOne(0, 0)),
            Instruction(80, Destination(1, 0), Temp(0), Imm(4)),
            If(Temp(0), nonzero: false), Read(), Instruction(21)], 4, "negative index", addRead: false));
        run("Integer loop guards bound derived row expressions", () => Accepted([
            Set(1, 0), Instruction(48), CompareLimit(1, 4), BreakNonzero(),
            Instruction(35, Destination(1, 0), Temp(1), Imm(3), Imm(1)), Read(), Increment(1), Instruction(22)], 11, addRead: false));
        run("Nested loops retain separate original induction bounds", () => Accepted([
            Set(1, 0), Instruction(48), CompareLimit(1, 3), BreakNonzero(),
            Set(3, 0), Instruction(48), CompareLimit(3, 4), BreakNonzero(),
            Instruction(35, Destination(1, 0), Temp(1), Imm(4), Temp(3)), Read(),
            Increment(3), Instruction(22), Increment(1), Instruction(22)], 12, addRead: false));
        run("Conditional integer loop indices join before each read", () => Accepted([
            Set(1, 0), Instruction(48), CompareLimit(1, 4), BreakNonzero(),
            If(InputSelectOne(0, 0)), Instruction(54, Destination(1, 0), Temp(1)), Instruction(18), Set(0, 3), Instruction(21),
            Read(), Increment(1), Instruction(22)], 4, addRead: false));
        run("Post-loop counter bounds follow the original exit guard", () => Accepted([
            Set(0, 0), Instruction(48), CompareLimit(0, 4), BreakNonzero(), Increment(0), Instruction(22)], 5));
        run("Compound boolean loop guards retain both original bounds", () => Accepted([
            Set(1, 0), Instruction(48),
            Instruction(79, Destination(1, 2), Temp(1), Imm(4)),
            Instruction(79, Destination(1, 4), Temp(1), Imm(6)),
            Op(1, 2, Temp(2), Temp(4)), InstructionWithSuffix(3, [], Temp(2)),
            Instruction(54, Destination(1, 0), Temp(1)), Read(), Increment(1), Instruction(22)], 4, addRead: false));
        run("False AND does not establish either original component guard", () => Rejected([
            Instruction(54, Destination(1, 0), InputSelectOne(0, 0)),
            Instruction(79, Destination(1, 2), Temp(0), Imm(4)),
            Instruction(79, Destination(1, 4), InputSelectOne(1, 0), Imm(6)),
            Op(1, 2, Temp(2), Temp(4)), If(Temp(2), nonzero: false), Read(), Instruction(21)], 4, "no bounded integer reaching definition", addRead: false));
        run("Integer range arithmetic never wraps into a proved address", () => Rejected([
            Op(84, 0, InputSelectOne(0, 0), Imm(1)), Op(30, 0, Temp(0), Imm(int.MaxValue)), Op(30, 0, Temp(0), Imm(1))], 4, "no bounded integer reaching definition"));
        run("Negative original integer CB indices are rejected", () => Rejected([Set(0, uint.MaxValue)], 4, "negative index"));
        run("Bounded indices cannot escape the original declared rows", () => Rejected([
            Op(84, 0, InputSelectOne(0, 0), Imm(4))], 4, "beyond its declared/readable extent"));
        run("Bounded indices cannot include unreported field lanes", () => Rejected([
            Op(84, 0, InputSelectOne(0, 0), Imm(3))], 4, "padding", masks: [15, 15, 0, 15]));
        run("Float-to-integer casts do not infer UV or source bounds", () => Rejected([
            Instruction(27, Destination(1, 0), InputSelectOne(0, 0))], 9, "no bounded integer reaching definition"));
        run("Static padding reads require an explicit original-view obligation", () =>
        {
            var program = Program([Instruction(54, OutputDestination(15, 0), Constant(0))], 1, false);
            var strict = D3D11Original2021Source.Preserve(program, Plan(1, [0], false));
            Check(!strict.Success && strict.RejectionKind == ProgramRejectionKind.Unsupported, Describe(strict));
            var preserved = D3D11Original2021Source.Preserve(program, Plan(1, [0], true));
            Check(preserved.Success && preserved.Program!.SequenceEqual(program), Describe(preserved));
            Check(preserved.Report!.OriginalBufferViewReads?.Count == 1, "Static padding read lost its view obligation.");
        });
        run("Relative unbounded reads retain exact source-view obligations", () =>
        {
            var program = Program([Instruction(54, Destination(1, 0), InputSelectOne(0, 0))], 4, true);
            var result = D3D11Original2021Source.Preserve(program, Plan(4, null, true));
            Check(result.Success && result.Program!.SequenceEqual(program), Describe(result));
            var read = result.Report!.OriginalBufferViewReads!.Single();
            Check(read.Register == 0 && read.DeclarationRows == 4 && read.ReadMask == 15
                && read.InstructionWords.SequenceEqual(Read()), "Original view report lost exact declaration/read occurrence.");
        });
        run("Proved CB reads add no unused original-view obligation", () =>
        {
            var result = D3D11Original2021Source.Preserve(Program([Set(0, 2)], 4, true), Plan(4, null, true));
            Check(result.Success && result.Report!.OriginalBufferViewReads == null, Describe(result));
        });
        run("Malformed relative CB declarations cannot use a view fallback", () =>
        {
            var program = Program([Set(0, 0)], 4, true, declarationRows: 5);
            var result = D3D11Original2021Source.Preserve(program, Plan(4, null, true));
            Check(!result.Success && result.RejectionKind == ProgramRejectionKind.InvalidData, Describe(result));
        });
    }

    private static void Accepted(uint[][] instructions, int rows, bool addRead = true)
    {
        var source = Program(instructions, rows, addRead); var before = (byte[])source.Clone();
        var result = D3D11Original2021Source.Preserve(source, Plan(rows, null, false));
        Check(result.Success && result.Program!.SequenceEqual(before) && source.SequenceEqual(before), Describe(result));
        Check(result.Report!.OriginalBufferViewReads == null, "A bounded field proof unexpectedly acquired a view obligation.");
    }

    private static void Rejected(uint[][] instructions, int rows, string diagnostic, bool addRead = true, int[]? masks = null)
    {
        var result = D3D11Original2021Source.Preserve(Program(instructions, rows, addRead), Plan(rows, masks, false));
        Check(!result.Success && result.RejectionKind == ProgramRejectionKind.Unsupported
            && result.Diagnostics.Any(message => message.Contains(diagnostic, StringComparison.Ordinal)), Describe(result));
    }

    private static string Describe(StageConversionResult result) => result.RejectionKind + ": " + string.Join("; ", result.Diagnostics);
    private static Original2021StagePlan Plan(int rows, int[]? masks, bool view)
        => new(0, false, [new Original2021Buffer(0, rows, masks ?? Enumerable.Repeat(15, rows).ToArray(), 0, view)], [], [], null, [], null);

    private static byte[] Program(uint[][] body, int rows, bool addRead, int? declarationRows = null)
    {
        var instructions = new List<uint[]> {
            InstructionWithSuffix(89u | 0x800u, [], RegisterOperand(8, 2, 0, 15, 0, (uint)(declarationRows ?? rows))),
            InputDeclaration(3), OutputDeclaration(15), TemporaryDeclaration(5),
            Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)) };
        instructions.AddRange(body);
        if (addRead) instructions.Add(Read());
        instructions.Add(Instruction(62));
        return BuildProgram(0, [new SignatureEntry("TEXCOORD", 0, 0, 3, 0, 3, 3)],
            [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)], instructions);
    }

    private static uint[] Imm(uint value) => ImmediateScalar(value);
    private static uint[] Temp(uint register) => RegisterOperand(0, 2, 2, 0, register);
    private static uint[] Set(uint register, uint value) => Instruction(54, Destination(1, register), Imm(value));
    private static uint[] Op(int opcode, uint register, params uint[][] operands) => Instruction(opcode, new[] { Destination(1, register) }.Concat(operands).ToArray());
    private static uint[] CompareLimit(uint register, uint limit) => Instruction(33, Destination(1, 2), Temp(register), Imm(limit));
    private static uint[] BreakNonzero() => InstructionWithSuffix(3u | 0x40000u, [], Temp(2));
    private static uint[] If(uint[] condition, bool nonzero = true) => InstructionWithSuffix(31u | (nonzero ? 0x40000u : 0), [], condition);
    private static uint[] Increment(uint register) => Op(30, register, Temp(register), Imm(1));
    private static uint[] Constant(uint row) => RegisterOperand(8, 2, 1, 0xe4, 0, row);
    private static uint[] Read()
    {
        var buffer = Constant(0); buffer[0] |= 3u << 25;
        return Instruction(54, OutputDestination(15, 0), buffer.Concat(Temp(0)).ToArray());
    }
}
