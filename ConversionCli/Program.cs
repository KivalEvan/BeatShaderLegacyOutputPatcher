using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using ShaderConversion;
using ShaderConversion.Core;

internal static class Program
{
    private static int Main(string[] args)
    {
        var options = new BundleConversionOptions();
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var valid = args.Length >= 2;
        string measurementsPath = null;
        for (var index = 2; index < args.Length && valid; index++)
        {
            valid = flags.Add(args[index]);
            if (args[index] == "--add-urp-tags") options.AddUrpTags = true;
            else if (args[index] == "--allow-partial") options.AllowPartialConversion = true;
            else if (args[index] == "--measurements" && index + 1 < args.Length) measurementsPath = args[++index];
            else valid = false;
        }
        if (!valid)
        {
            Console.Error.WriteLine("Usage: ConversionCli INPUT_BUNDLE OUTPUT_BUNDLE [--add-urp-tags] [--allow-partial] [--measurements NEW_JSON_FILE]");
            return 2;
        }
        var source = Path.GetFullPath(args[0]);
        var destination = Path.GetFullPath(args[1]);
        if (source == destination || File.Exists(destination))
        {
            Console.Error.WriteLine("Choose a new output path. In-place changes and overwrites are not allowed.");
            return 2;
        }
        if (measurementsPath != null)
        {
            measurementsPath = Path.GetFullPath(measurementsPath);
            if (measurementsPath == source || measurementsPath == destination || File.Exists(measurementsPath))
            { Console.Error.WriteLine("Choose a new, separate measurement output path."); return 2; }
        }
        var measurements = measurementsPath == null ? null : ConversionMeasurements.CreateRequest("cli.convert");
        long allocatedBefore = measurements == null ? 0 : GC.GetTotalAllocatedBytes(false);
        var collectionsBefore = measurements == null ? null : new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        using (var activation = measurements?.Activate())
        {
            if (measurements != null)
            {
                measurements.SetUnavailable("unique-complete-dxbc-containers", "Actual decode attempts are counted without extra telemetry hashing or input retention.");
                measurements.SetUnavailable("peak-retained-stage-bytes", "No exhaustive object/buffer ownership ledger is maintained.");
                measurements.SetUnavailable("native-load-render-retirement", "CLI does not load Unity objects or execute camera/eye work.");
                measurements.SetUnavailable("gpu-and-native-allocation-bytes", "Managed allocation totals exclude native/GPU memory.");
                measurements.SetUnavailable("gc-pause-duration", "No runtime event collector is attached by this command.");
            }
            try
            {
                byte[] input;
                using (ConversionMeasurements.BeginSpan("preparation.source-read")) input = File.ReadAllBytes(source);
                ConversionMeasurements.Add("io.input.bytes", input.LongLength);
                BundleConversionResult result;
                using (ConversionMeasurements.BeginSpan("conversion.request")) result = BundleConverter.Convert(input, options);
                object report;
                using (ConversionMeasurements.BeginSpan("diagnostics.capture"))
                {
                    // Retain existing strict-mode fields and complete schema/provenance reporting.
                    report = new
                    {
                        result.Success, result.SourceSha256, result.OutputSha256, result.Target,
                        result.PreservedNonShaderObjects, result.Shaders, result.Diagnostics,
                        result.RuntimeBufferPlans, result.RuntimeBufferPlanOccurrences, result.RuntimeBufferPlanGroups,
                        result.RuntimeBufferPlanConflicts, result.RuntimeRequirements
                    };
                    if (options.AllowPartialConversion)
                        report = new
                        {
                            result.Success, result.HasOutput, result.IsPartial,
                            options.AllowPartialConversion, options.AddUrpTags,
                            ConvertedShaders = result.Shaders.Count, result.PreservedUnconvertedShaders,
                            result.SourceSha256, result.OutputSha256, result.Target,
                            result.PreservedNonShaderObjects, result.Shaders, result.Diagnostics,
                            result.RuntimeBufferPlans, result.RuntimeBufferPlanOccurrences, result.RuntimeBufferPlanGroups,
                            result.RuntimeBufferPlanConflicts, result.RuntimeRequirements
                        };
                }
                string json;
                using (ConversionMeasurements.BeginSpan("diagnostics.serialization"))
                    json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
                ConversionMeasurements.Add("diagnostics.constructed-utf16-code-units", json.Length);
                using (ConversionMeasurements.BeginSpan("diagnostics.stdout-write")) Console.WriteLine(json);
                if (!result.HasOutput) return 1;
                using (ConversionMeasurements.BeginSpan("packaging.output-file-write"))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write)) output.Write(result.BundleBytes, 0, result.BundleBytes.Length);
                }
                ConversionMeasurements.Add("io.output.bytes", result.BundleBytes.LongLength);
                return 0;
            }
            catch (IOException exception) { Console.Error.WriteLine(exception.Message); return 2; }
            catch (UnauthorizedAccessException exception) { Console.Error.WriteLine(exception.Message); return 2; }
            finally
            {
                if (measurements != null)
                {
                    try
                    {
                        measurements.Dispose();
                        // These are process-wide managed totals, including recorder overhead and
                        // other managed threads. The measurement sidecar's own output is excluded.
                        using var process = Process.GetCurrentProcess();
                        var envelope = new
                        {
                            Measurements = measurements.Capture(),
                            Host = new { Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                                OS = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                                ProcessId = Environment.ProcessId, Stopwatch.Frequency,
                                ManagedAllocatedBytesDelta = GC.GetTotalAllocatedBytes(false) - allocatedBefore,
                                Gen0Collections = GC.CollectionCount(0) - collectionsBefore[0],
                                Gen1Collections = GC.CollectionCount(1) - collectionsBefore[1],
                                Gen2Collections = GC.CollectionCount(2) - collectionsBefore[2],
                                ObservedWorkingSetBytes = process.WorkingSet64,
                                ObservationScope = "Process-wide managed totals through snapshot; includes recorder cost, excludes sidecar serialization/I/O. Working set is one observation, not peak or owned/native allocation.",
                                ProcessCacheState = "Fresh CLI process; OS file cache state unknown; no converter cache added." }
                        };
                        using (var output = new FileStream(measurementsPath, FileMode.CreateNew, FileAccess.Write))
                            JsonSerializer.Serialize(output, envelope, new JsonSerializerOptions { WriteIndented = true });
                    }
                    catch (Exception error) { Console.Error.WriteLine("Measurement output failed: " + error.Message); }
                }
            }
        }
    }
}
