using System.Reflection;
using System.Linq.Expressions;
using ShaderConversion;
using ShaderConversion.Core;
using static TestSupport;
using static OperandFixtureBuilder;

internal static class FlatBufferViewRegressions
{
    private static readonly Type LayoutType = typeof(BundleConverter).Assembly.GetType("ShaderConversion.OriginalSpiSourceLayout", true)!;
    private static readonly MethodInfo Views = LayoutType.GetMethod("WithOriginalViews", All)!;
    internal static void Run(Action<string, Action> run)
    {
        run("Flat view fallback records actual unknown-address reads without changing code", () =>
        {
            var source = Program(false); var layout = Layout(new(0, false, [new(0, 4, [15, 15, 15, 15])], [], [], null, [], null));
            var result = Prove(layout, source, out var selected);
            Check(result.Success && result.Program!.SequenceEqual(source) && result.Report!.OriginalBufferViewReads?.Count == 1
                && Plan(selected).Buffers[0].PreserveOriginalView && !Plan(layout).Buffers[0].PreserveOriginalView,
                "Flat source fallback lost an actual read, changed source code or mutated its strict input.");
        });
        run("Flat proved indices retain the existing strict plan and no view contract", () =>
        {
            var layout = Layout(new(0, false, [new(0, 4, [15, 15, 15, 15])], [], [], null, [], null));
            var result = Prove(layout, Program(true), out var selected);
            Check(result.Success && ReferenceEquals(layout, selected) && result.Report!.OriginalBufferViewReads == null,
                "A bounded source gained new view eligibility or obligations.");
        });
        run("Invalid flat source checksums cannot activate original-view fallback", () =>
        {
            var source = Program(false); source[^1] ^= 1;
            var layout = Layout(new(0, false, [new(0, 4, [15, 15, 15, 15])], [], [], null, [], null));
            var result = Prove(layout, source, out var selected);
            Check(!result.Success && result.RejectionKind == ProgramRejectionKind.InvalidData && ReferenceEquals(layout, selected),
                "Malformed source bytes were converted into a view obligation.");
        });
        run("Flat source view eligibility excludes stereo base and object storage", () =>
        {
            var plan = new Original2021StagePlan(0, true,
                [new(0, 4, [15, 15, 15, 15]), new(1, 68, Enumerable.Repeat(15, 68)), new(2, 2, [15, 15], 1), new(3, 1, [1])],
                [TextureSlot.ForOriginalTexture2DArray(2)], [3], 1, [new(64, 2, 64)], 3);
            var source = Layout(plan); var preserved = Plan(Invoke(Views, source, true)!);
            Check(preserved.Buffers.Single(b => b.Register == 0).PreserveOriginalView
                && preserved.Buffers.Where(b => b.Register != 0).All(b => !b.PreserveOriginalView), "Reserved source storage acquired ordinary view eligibility.");
            Check(plan.Buffers.All(b => !b.PreserveOriginalView), "Original plan was mutated.");
            Check(preserved.StereoBuffer == plan.StereoBuffer && preserved.BaseBuffer == plan.BaseBuffer
                && preserved.StereoBanks.SequenceEqual(plan.StereoBanks) && preserved.Textures.SequenceEqual(plan.Textures)
                && preserved.Samplers.SequenceEqual(plan.Samplers), "Eligibility changed original stage/resource associations.");
        });
        run("Strict flat correction layouts remove every ordinary view waiver", () =>
        {
            var original = Layout(new(0, false, [new(0, 4, [15, 0, 7, 15], 0, true)], [], [], null, [], null));
            var strict = Plan(Invoke(Views, original, false)!);
            Check(strict.Buffers.Count == 1 && !strict.Buffers[0].PreserveOriginalView
                && strict.Buffers[0].Rows == 4 && strict.Buffers[0].ReadableMasks.SequenceEqual(new[] { 15, 0, 7, 15 }),
                "Strict correction changed the original layout or retained a waiver.");
        });
        run("Flat unchanged view descriptors retain exact occurrence identity", () =>
        {
            var read = Read(); var reads = new List<OriginalConstantBufferViewRead> { read };
            var mono = Paired(4, reads); var pairs = new List<OriginalSpiPairedMonoBufferViews> { mono };
            var source = Data(reads, pairs); reads.Clear(); pairs.Clear();
            Check(source.OriginalBufferViewReads.SequenceEqual(new[] { read }) && source.PairedMonoBufferViews.Single().Reads.SequenceEqual(new[] { read })
                && source.PairedMonoBufferViews[0].OriginalProgramIndex == 4, "Source collections were retained or occurrence identity was lost.");
            Check(!source.RuntimeAdmissionAllowed && source.RequiresAllOriginalBufferBits && source.RequiresOriginalNativeDispatch,
                "Original view preservation supplied native admission or dropped whole-buffer delivery.");
        });
        run("Flat view occurrence collections are immutable to consumers", () =>
        {
            var source = Data([Read()], [Paired(4, [Read()])]);
            Check(Catch(() => ((IList<OriginalConstantBufferViewRead>)source.OriginalBufferViewReads).Clear()) is NotSupportedException,
                "SPI occurrence list can be mutated.");
            Check(Catch(() => ((IList<OriginalSpiPairedMonoBufferViews>)source.PairedMonoBufferViews).Clear()) is NotSupportedException,
                "Paired MONO source list can be mutated.");
            Check(Catch(() => ((IList<OriginalConstantBufferViewRead>)source.PairedMonoBufferViews[0].Reads).Clear()) is NotSupportedException,
                "Paired MONO occurrence list can be mutated.");
        });
        run("Unused flat view obligations remain omitted from existing reports", () =>
        {
            var source = Data([], []);
            Check(!source.ShouldSerializeOriginalBufferViewReads() && !source.ShouldSerializePairedMonoBufferViews(),
                "An unused view contract changed legacy report serialization.");
        });
        run("Actual flat view obligations remain visible independently for SPI and paired MONO", () =>
        {
            var stereo = Data([Read()], []); var mono = Data([], [Paired(4, [Read()])]);
            Check(stereo.ShouldSerializeOriginalBufferViewReads() && !stereo.ShouldSerializePairedMonoBufferViews()
                && !mono.ShouldSerializeOriginalBufferViewReads() && mono.ShouldSerializePairedMonoBufferViews(),
                "Actual occurrence obligations were inferred from eligibility or hidden.");
        });
    }
    private static StageConversionResult Prove(object layout, byte[] program, out object selected)
    {
        var owner = typeof(BundleConverter).Assembly.GetType("ShaderConversion.OriginalSpiSourceRule", true)!;
        var variantType = owner.GetNestedType("Variant", All)!; var variant = Activator.CreateInstance(variantType, true)!;
        variantType.GetField("Layout", All)!.SetValue(variant, layout);
        Func<object, StageConversionResult> prove = value => D3D11Original2021Source.Preserve(program, Plan(value));
        var input = Expression.Parameter(LayoutType); var lambda = Expression.Lambda(
            typeof(Func<,>).MakeGenericType(LayoutType, typeof(StageConversionResult)),
            Expression.Invoke(Expression.Constant(prove), Expression.Convert(input, typeof(object))), input).Compile();
        var result = (StageConversionResult)Invoke(owner.GetMethod("ProveOriginalViews", All)!, null, variant, lambda)!;
        selected = variantType.GetField("Layout", All)!.GetValue(variant)!; return result;
    }
    private static byte[] Program(bool bounded)
    {
        var buffer = RegisterOperand(8, 2, 1, 0xe4, 0, 0); buffer[0] |= 3u << 25;
        return BuildProgram(0, [new SignatureEntry("TEXCOORD", 0, 0, 3, 0, 3, 3)],
            [new SignatureEntry("SV_Target", 0, 0, 3, 0, 15, 0)],
            [InstructionWithSuffix(89u | 0x800u, [], RegisterOperand(8, 2, 0, 15, 0, 4)),
             InputDeclaration(3), OutputDeclaration(15), TemporaryDeclaration(1),
             Instruction(54, Destination(1, 0), bounded ? ImmediateScalar(2) : InputSelectOne(0, 0)),
             Instruction(54, OutputDestination(15, 0), buffer.Concat(RegisterOperand(0, 2, 2, 0, 0)).ToArray()), Instruction(62)]);
    }
    private static object Layout(Original2021StagePlan plan)
    {
        var value = Activator.CreateInstance(LayoutType, true)!;
        LayoutType.GetField("Plan", All)!.SetValue(value, plan);
        LayoutType.GetField("Buffers", All)!.SetValue(value, Array.Empty<OriginalSpsSourceBuffer>());
        LayoutType.GetField("Textures", All)!.SetValue(value, Array.Empty<OriginalSpsSourceTexture>());
        LayoutType.GetField("Samplers", All)!.SetValue(value, Array.Empty<OriginalSpsSourceSampler>());
        LayoutType.GetField("InstanceArrays", All)!.SetValue(value, Array.Empty<OriginalInstanceSourceArray>());
        return value;
    }
    private static Original2021StagePlan Plan(object layout) => (Original2021StagePlan)LayoutType.GetField("Plan", All)!.GetValue(layout)!;
    private static OriginalConstantBufferViewRead Read() => new(0, 4, 6, 15, [0x04000859, 0x002080f2, 0, 4], [0x0200003e, 0]);
    private static OriginalSpiPairedMonoBufferViews Paired(int index, IEnumerable<OriginalConstantBufferViewRead> reads)
        => (OriginalSpiPairedMonoBufferViews)Invoke(typeof(OriginalSpiPairedMonoBufferViews).GetConstructors(All).Single(), null, index, reads)!;
    private static OriginalSpiSourceData Data(IReadOnlyList<OriginalConstantBufferViewRead> reads, IEnumerable<OriginalSpiPairedMonoBufferViews> pairs)
        => (OriginalSpiSourceData)Invoke(typeof(OriginalSpiSourceData).GetConstructors(All).Single(c => c.GetParameters().Length == 8), null,
            1, Layout(new(0, true, [new(0, 4, [15, 15, 15, 15], 0, true)], [], [], null, [], null)), new[] { 4 }, new[] { 7 }, null, null, reads, pairs)!;
}
