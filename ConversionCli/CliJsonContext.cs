using System.Text.Json.Serialization;
using ShaderConversion.Core;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(CliConversionReport), GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(CliMeasurementEnvelope))]
internal sealed partial class CliJsonContext : JsonSerializerContext;

internal sealed record CliMeasurementEnvelope(ConversionMeasurementSnapshot Measurements, CliMeasurementHost Host);

internal sealed record CliMeasurementHost(
    string Runtime,
    string OS,
    int ProcessId,
    long Frequency,
    long ManagedAllocatedBytesDelta,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    long ObservedWorkingSetBytes,
    string ObservationScope,
    string ProcessCacheState);
