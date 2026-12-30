using System.Collections.Generic;
using System.Text.Json.Serialization;
using ShaderConversion;

internal sealed class CliConversionReport
{
    // Declaration order and omission of the partial-mode fields are part of the CLI output.
    public bool Success { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HasOutput { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsPartial { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowPartialConversion { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AddUrpTags { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ConvertedShaders { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PreservedUnconvertedShaders { get; }
    public string SourceSha256 { get; }
    public string OutputSha256 { get; }
    public string Target { get; }
    public int PreservedNonShaderObjects { get; }
    public IReadOnlyList<ShaderConversionReport> Shaders { get; }
    public IReadOnlyList<BundleDiagnostic> Diagnostics { get; }
    public IReadOnlyList<RuntimeBufferPlan> RuntimeBufferPlans { get; }
    public IReadOnlyList<RuntimeBufferPlanOccurrence> RuntimeBufferPlanOccurrences { get; }
    public IReadOnlyList<RuntimeBufferPlanGroup> RuntimeBufferPlanGroups { get; }
    public IReadOnlyList<RuntimeBufferPlanConflict> RuntimeBufferPlanConflicts { get; }
    public IReadOnlyList<ShaderRuntimeRequirement> RuntimeRequirements { get; }

    internal CliConversionReport(BundleConversionResult result, BundleConversionOptions options)
    {
        Success = result.Success;
        if (options.AllowPartialConversion)
        {
            HasOutput = result.HasOutput;
            IsPartial = result.IsPartial;
            AllowPartialConversion = options.AllowPartialConversion;
            AddUrpTags = options.AddUrpTags;
            ConvertedShaders = result.Shaders.Count;
            PreservedUnconvertedShaders = result.PreservedUnconvertedShaders;
        }
        SourceSha256 = result.SourceSha256;
        OutputSha256 = result.OutputSha256;
        Target = result.Target;
        PreservedNonShaderObjects = result.PreservedNonShaderObjects;
        Shaders = result.Shaders;
        Diagnostics = result.Diagnostics;
        RuntimeBufferPlans = result.RuntimeBufferPlans;
        RuntimeBufferPlanOccurrences = result.RuntimeBufferPlanOccurrences;
        RuntimeBufferPlanGroups = result.RuntimeBufferPlanGroups;
        RuntimeBufferPlanConflicts = result.RuntimeBufferPlanConflicts;
        RuntimeRequirements = result.RuntimeRequirements;
    }
}
