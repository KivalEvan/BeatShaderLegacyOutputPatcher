using ShaderConversion.Core;
using static OperandFixtureBuilder;
using static TestSupport;

internal static class StaticArrayLoopRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Static fragment array keeps exact second-element reads inside opaque loops", () =>
        {
            var source = Program(); var before = (byte[])source.Clone();
            var bindings = D3D11OriginalInstanceMetadataContract.DescribeStaticFragmentArrays(source, Metadata(), []);
            Check(source.SequenceEqual(before) && bindings.Count == 1 && bindings[0].UsesStaticIndices
                && bindings[0].ReadableMasks.SequenceEqual(new[] { 0, 7 }), "Static loop rows or original bytes changed.");
        });
        run("Nested opaque fragment loops retain original static array reads", () => Accepted(words =>
        {
            words.Insert(4, Instruction(48)); words.Insert(6, Instruction(2)); words.Insert(7, Instruction(22));
        }));
        run("Loop-only output writes cannot establish a static-array fragment return", () => Rejected(words =>
        {
            var output = words[7]; words.RemoveAt(7); words.Insert(4, output);
        }));
        run("A return inside a static-array loop remains unsupported", () => Rejected(words => words.Insert(4, Instruction(62))));
        run("Static-array loop cannot read undeclared padding lanes", () => Rejected(words => words[4][3] = 0x00208ff6));
        run("Static-array loop cannot leave its original declaration", () => Rejected(words => words[4][5] = 2));
        run("Static-array loop cannot borrow a dynamic native-index contract", () => Rejected(words =>
        {
            words[0][0] |= 0x800;
            words[4] = [0x08000036, 0x00100072, 0, 0x06208246, 0, 1, 0x0010000a, 0];
        }));
        run("Static-array loop does not admit CONTINUE by implication", () => Rejected(words => words.Insert(4, Instruction(7))));
    }

    private static OriginalInstanceArrayMetadata[] Metadata() => [new(0, 16, [new(0, 3)])];

    private static byte[] Program(Action<List<uint[]>>? edit = null)
    {
        List<uint[]> words = [
            [0x04000059, 0x00208e46, 0, 2], OutputDeclaration(15), TemporaryDeclaration(1),
            Instruction(48), Instruction(54, Destination(7, 0), RegisterOperand(8, 2, 1, 0x24, 0, 1)),
            Instruction(2), Instruction(22),
            Instruction(54, OutputDestination(15, 0), ImmediateVector(0, 0, 0, 0)), Instruction(62)
        ];
        edit?.Invoke(words);
        return BuildProgram(0, [], [new("SV_Target", 0, 0, 3, 0, 15, 0)], words);
    }

    private static void Accepted(Action<List<uint[]>> edit)
    {
        var source = Program(edit); var before = (byte[])source.Clone();
        var bindings = D3D11OriginalInstanceMetadataContract.DescribeStaticFragmentArrays(source, Metadata(), []);
        Check(bindings.Count == 1 && bindings[0].UsesStaticIndices && source.SequenceEqual(before), "Static source loop was changed.");
    }

    private static void Rejected(Action<List<uint[]>> edit)
    {
        var source = Program(edit); var before = (byte[])source.Clone();
        Check(Catch(() => D3D11OriginalInstanceMetadataContract.DescribeStaticFragmentArrays(source, Metadata(), [])) is ArgumentException
            && source.SequenceEqual(before), "An unsupported loop/read qualified or source bytes changed.");
    }
}
