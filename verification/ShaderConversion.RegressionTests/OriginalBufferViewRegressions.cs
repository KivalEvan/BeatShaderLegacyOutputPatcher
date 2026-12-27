using ShaderConversion.Core;
using static TestSupport;

internal static class OriginalBufferViewRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Existing buffer constructor keeps original-view preservation opt-in", () =>
            Check(!new Original2021Buffer(0, 1, [15]).PreserveOriginalView, "Existing callers gained a view obligation."));
        run("View eligibility cannot be attached to object-array storage", () =>
            Check(Catch(() => new Original2021Buffer(0, 2, [15, 15], 1, true)) is ArgumentOutOfRangeException,
                "Object-array stride accepted the ordinary view contract."));
        run("Paired stereo banks cannot borrow ordinary view preservation", () =>
            Check(Catch(() => new Original2021StagePlan(0, true,
                [new Original2021Buffer(0, 2, [15, 15], 0, true)], [], [], 0, [new(0, 2, 0)], null)) is ArgumentException,
                "A paired camera bank accepted ordinary view eligibility."));
        run("Native base slots cannot borrow ordinary view preservation", () =>
            Check(Catch(() => new Original2021StagePlan(1, true,
                [new Original2021Buffer(0, 1, [15], 0, true)], [], [], null, [], 0)) is ArgumentException,
                "A native base slot accepted ordinary view eligibility."));
        run("Original-view records copy declaration and read words", () =>
        {
            uint[] declaration = [0x04000859, 0x002080f2, 0, 4];
            uint[] instruction = [0x0200003e, 0];
            var record = new OriginalConstantBufferViewRead(0, 4, 6, 15, declaration, instruction);
            declaration[0] = 0; instruction[0] = 0;
            Check(record.DeclarationWords[0] == 0x04000859 && record.InstructionWords[0] == 0x0200003e,
                "Caller mutation changed an original-view record.");
            Check(Catch(() => ((IList<uint>)record.InstructionWords)[0] = 0) is NotSupportedException,
                "A consumer can mutate the original read words.");
        });
        run("Original-view equality distinguishes each protected occurrence field", () =>
        {
            OriginalConstantBufferViewRead Read(int register = 0, uint rows = 4, int offset = 6, int mask = 15,
                uint declarationWord = 1, uint instructionWord = 2)
                => new(register, rows, offset, mask, [declarationWord, 0], [instructionWord, 0]);
            var original = Read();
            Check(original.Equals(Read()) && original.GetHashCode() == Read().GetHashCode(), "Equal records differ.");
            foreach (var other in new[] { Read(register: 1), Read(rows: 5), Read(offset: 7), Read(mask: 7),
                Read(declarationWord: 3), Read(instructionWord: 3) })
                Check(!original.Equals(other), "A changed source occurrence compares equal.");
        });
        run("Original-view records reject invalid slot and empty read mask", () =>
        {
            Check(Catch(() => new OriginalConstantBufferViewRead(15, 1, 2, 15, [1, 2], [1, 2]))
                is ArgumentOutOfRangeException, "Invalid source slot accepted.");
            Check(Catch(() => new OriginalConstantBufferViewRead(0, 1, 2, 0, [1, 2], [1, 2]))
                is ArgumentOutOfRangeException, "An unused read acquired a view obligation.");
        });
    }
}
