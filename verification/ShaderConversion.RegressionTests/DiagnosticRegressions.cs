using System.Linq.Expressions;
using AssetsTools.NET;
using ShaderConversion;
using static TestSupport;

internal static class DiagnosticRegressions
{
    private static readonly System.Reflection.Assembly Library = typeof(BundleConverter).Assembly;
    private static readonly Type Unsupported = Library.GetType("ShaderConversion.UnsupportedShaderException", true)!;
    private static readonly Type Rewrite = Library.GetType("ShaderConversion.ShaderRewrite", true)!;
    private static readonly System.Reflection.MethodInfo Fallback = Library.GetType("ShaderConversion.MonoToSpiShaderRule", true)!
        .GetMethod("WithNativeFieldFallback", All)!;

    internal static void Run(Action<string, Action> run)
    {
        run("Fallback attempts retain their names and order", () =>
        {
            var tree = Tree();
            var error = Catch(() => Try(tree, () => throw Rejection("first"), () => throw Rejection("second")));
            var attempts = Attempts(error);
            Check(attempts.Count == 2 && attempts[0].Rule == "profiles" && attempts[1].Rule == "native fields", "Attempt order changed.");
            Check(error.Message.Contains("first") && error.Message.Contains("second"), "Text diagnostics lost a rejection.");
        });
        run("Nested fallback attempts remain structured", () =>
        {
            var tree = Tree();
            var error = Catch(() => Try(tree, () => Try(tree, () => throw Rejection("inner first"), () => throw Rejection("inner second")),
                () => throw Rejection("outer second")));
            Check(Attempts(error)[0].Attempts.Count == 2, "Nested alternatives were flattened or discarded.");
        });
        run("Unsupported first route restores state before fallback", () =>
        {
            var tree = Tree();
            Try(tree, () => { Set(tree, 20); throw Rejection("first"); }, () => { Check(Value(tree) == 7, "Fallback received mutated state."); return Result(); });
        });
        run("Successful fallback commits its changes", () =>
        {
            var tree = Tree(); var result = Result();
            Check(ReferenceEquals(Try(tree, () => throw Rejection("first"), () => { Set(tree, 30); return result; }), result), "Successful result was replaced.");
            Check(Value(tree) == 30, "Successful fallback changes were rolled back.");
        });
        run("Final unsupported route restores the original root state", () =>
        {
            var tree = Tree(); var root = tree;
            Catch(() => Try(tree, () => { Set(tree, 20); throw Rejection("first"); }, () => { Set(tree, 30); throw Rejection("second"); }));
            Check(ReferenceEquals(root, tree) && Value(tree) == 7, "Failed attempts changed the graph-bound root or its original value.");
        });
        run("Fatal first route propagates without trying fallback", () => Fatal(false, new InvalidDataException("invalid")));
        run("Fatal fallback restores state and retains exception identity", () => Fatal(true, new InvalidDataException("invalid")));
        run("Resource-limit rejection cannot select another route", () => Fatal(false, ValidationFailure("ResourceLimit")));
        run("Preservation rejection in fallback remains fatal", () => Fatal(true, ValidationFailure("Preservation")));
        run("Cancellation in first route restores state without fallback", () => Fatal(false, new OperationCanceledException("cancelled")));
        run("Cancellation in fallback restores state and propagates", () => Fatal(true, new OperationCanceledException("cancelled")));
        run("BundleDiagnostic exposes the structured attempt trace", () =>
        {
            var error = Catch(() => Try(Tree(), () => throw Rejection("first"), () => throw Rejection("second")));
            var attempts = Attempts(error);
            var constructor = typeof(BundleDiagnostic).GetConstructors(All).Single();
            var diagnostic = (BundleDiagnostic)Invoke(constructor, null, "UnsupportedShader", error.Message, "member", (long?)42, attempts)!;
            Check(diagnostic.Code == "UnsupportedShader" && diagnostic.ShaderPathId == 42 && diagnostic.RuleAttempts.SequenceEqual(attempts), "Public diagnostic lost provenance or attempts.");
        });
    }

    private static void Fatal(bool inFallback, Exception fatal)
    {
        var tree = Tree(); bool fallbackCalled = false;
        var error = Catch(() => Try(tree, () => { Set(tree, 20); throw inFallback ? Rejection("unsupported") : fatal; },
            () => { fallbackCalled = true; Check(Value(tree) == 7, "Fatal fallback did not start from original state."); Set(tree, 30); throw fatal; }));
        Check(ReferenceEquals(error, fatal), "Fatal exception identity/type was lost.");
        Check(fallbackCalled == inFallback && Value(tree) == 7, "Fatal failure changed state or tried an unauthorized alternative.");
    }

    private static Exception Rejection(string message) => (Exception)Activator.CreateInstance(Unsupported, All, null, [message], null)!;
    private static Exception ValidationFailure(string name)
    {
        var failure = Library.GetType("ShaderConversion.ShaderValidationFailure", true)!;
        var type = Library.GetType("ShaderConversion.ShaderValidationException", true)!;
        return (Exception)Activator.CreateInstance(type, All, null, [name, Enum.Parse(failure, name)], null)!;
    }
    private static IReadOnlyList<ShaderRuleAttempt> Attempts(Exception error)
        => (IReadOnlyList<ShaderRuleAttempt>)Unsupported.GetProperty("RuleAttempts", All)!.GetValue(error)!;
    private static object Result() => Activator.CreateInstance(Rewrite, true)!;
    private static object Try(AssetTypeValueField tree, Func<object> first, Func<object> second)
    {
        Delegate Adapt(Func<object> callback) => Expression.Lambda(typeof(Func<>).MakeGenericType(Rewrite),
            Expression.Convert(Expression.Invoke(Expression.Constant(callback)), Rewrite)).Compile();
        return Invoke(Fallback, null, tree, Adapt(first), Adapt(second), "profiles", "native fields")!;
    }
    private static AssetTypeValueField Tree() => new()
    {
        TemplateField = new AssetTypeTemplateField { Name = "root", Type = "Root", ValueType = AssetValueType.None },
        Children = [new AssetTypeValueField
        {
            TemplateField = new AssetTypeTemplateField { Name = "value", Type = "int", ValueType = AssetValueType.Int32 },
            Value = new AssetTypeValue(7), Children = []
        }]
    };
    private static int Value(AssetTypeValueField tree) => tree.Children.Single().AsInt;
    private static void Set(AssetTypeValueField tree, int value) => tree.Children.Single().AsInt = value;
}
