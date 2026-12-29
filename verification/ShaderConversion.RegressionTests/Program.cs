using System.Reflection;
using System.Runtime.ExceptionServices;
using ShaderConversion;

internal static class Program
{
    private static int Main(string[] args)
    {
        bool operandsOnly = args.SequenceEqual(new[] { "--operands-only" });
        bool selectorFixture = args.Length == 5 && args[0] == "--selector-fixture";
        if (args.Length != 0 && !operandsOnly && !selectorFixture)
        {
            Console.Error.WriteLine("Usage: ShaderConversion.RegressionTests [--operands-only | --selector-fixture <build> <managed> <manifest.json> <output>]");
            return 2;
        }
        int passed = 0, failed = 0;
        void Run(string name, Action test)
        {
            try { test(); passed++; Console.WriteLine("PASS " + name); }
            catch (Exception error) { failed++; Console.Error.WriteLine("FAIL " + name + ": " + error); }
        }
        Console.WriteLine("Reconstructed review-contract regressions; the original recorded runner was not supplied.");
        foreach (var assembly in new[] { typeof(BundleConverter).Assembly, typeof(ShaderConversion.Core.ProgramRetargetingPlan).Assembly })
        {
            string path = assembly.Location;
            Console.WriteLine($"ASSEMBLY {assembly.GetName().Name} MVID={assembly.ManifestModule.ModuleVersionId} SHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()} PATH={path}");
        }
        OperandRegressions.Run(Run);
        if (!operandsOnly)
        {
            PortableAssemblyRegressions.Run(Run);
            GraphRegressions.Run(Run);
            OwnedPreservationRegressions.Run(Run);
            DiagnosticRegressions.Run(Run);
            FieldObservabilityRegressions.Run(Run);
            InlineSamplerRegressions.Run(Run);
            BloomFogRegressions.Run(Run);
            BufferAddressRegressions.Run(Run);
            OriginalBufferViewRegressions.Run(Run);
            PipelinePreservationRegressions.Run(Run);
            ResourcePreservationRegressions.Run(Run);
            MetadataPreservationRegressions.Run(Run);
            FlatBufferViewRegressions.Run(Run);
            VertexControlFlowRegressions.Run(Run);
            AddressReuseRegressions.Run(Run);
            StructuralValidationReuseRegressions.Run(Run);
            OriginalSourceReuseRegressions.Run(Run);
            VertexReturnRegressions.Run(Run);
            CameraPositionRegressions.Run(Run);
            StaticArrayLoopRegressions.Run(Run);
            StageInterfaceRecoveryRegressions.Run(Run);
            MetadataCohortRegressions.Run(Run);
            MixedSourcePreservationRegressions.Run(Run);
            VertexLightingBankRegressions.Run(Run);
            SerializedFieldRegressions.Run(Run);
            if (selectorFixture)
                Run("Source selector fixture preserves variants, qualified links and rollback", () =>
                    SelectorFixtureChecks.Run(args[1], args[2], args[3], args[4]));
        }
        Console.WriteLine($"Focused regressions: {passed}/{passed + failed} passed.");
        return failed == 0 ? 0 : 1;
    }
}

internal static class TestSupport
{
    internal const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    internal static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    internal static object? Invoke(MethodBase method, object? instance, params object?[] arguments)
    {
        try { return method is ConstructorInfo constructor ? constructor.Invoke(arguments) : ((MethodInfo)method).Invoke(instance, arguments); }
        catch (TargetInvocationException error) when (error.InnerException != null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
    internal static Exception Catch(Action action)
    {
        try { action(); }
        catch (Exception error) { return error; }
        throw new InvalidOperationException("Expected a rejection, but the operation succeeded.");
    }
}
