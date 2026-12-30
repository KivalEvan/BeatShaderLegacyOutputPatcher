using System.Reflection;
using System.Runtime.Versioning;
using ShaderConversion;
using ShaderConversion.Core;

internal static class PortableAssemblyRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("Converter assembly keeps its identity and portable boundary", () =>
            Check(typeof(BundleConverter).Assembly, "ShaderConversion"));
        run("Core assembly keeps its identity and portable boundary", () =>
            Check(typeof(ProgramRetargetingPlan).Assembly, "ShaderConversion.Core"));
    }

    private static void Check(Assembly assembly, string name)
    {
        TestSupport.Check(assembly.GetName().Name == name, $"Expected assembly identity {name}.");
        TestSupport.Check(assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName
            == ".NETStandard,Version=v2.0", $"{name} must target .NET Standard 2.0.");
        var hostReference = assembly.GetReferencedAssemblies().Select(reference => reference.Name!)
            .FirstOrDefault(reference => reference.StartsWith("Unity", StringComparison.Ordinal)
                || reference == "ShaderConversion.Unity"
                || reference == "ShaderConversion.URP"
                || reference == "Vivify"
                || reference == "BeatShaderRuntime"
                || reference == "AssetBundlePreview");
        TestSupport.Check(hostReference == null, $"{name} references host assembly {hostReference}.");
    }
}
