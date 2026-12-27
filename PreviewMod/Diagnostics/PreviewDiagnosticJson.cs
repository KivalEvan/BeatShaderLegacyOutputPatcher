using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using Newtonsoft.Json;
using ShaderConversion.Core;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    internal static class PreviewDiagnosticJson
    {
        // Only completed immutable conversion payloads belong here, never live runtime
        // observations. The evidence writer can intern these complete snapshots. Raw JSON preserves the
        // complete output schema while cloned diagnostics share one string, rather than
        // expanding and duplicating every program/instruction as a separate JToken.
        internal static JRaw Snapshot(object value)
        {
            using var measurement = ConversionMeasurements.BeginSpan("diagnostics.snapshot-and-json");
            ConversionMeasurements.Add("diagnostics.snapshots");
            var json = JsonConvert.SerializeObject(value);
            ConversionMeasurements.Add("diagnostics.constructed-utf16-code-units", json.Length);
            return new JRaw(json);
        }

        // Never invoke a host settings factory on the worker, including one installed
        // while serialization is running. Configured hosts keep the original main-thread path.
        internal static string SerializeStandardSnapshot(object value)
        {
            if (JsonConvert.DefaultSettings != null) return null;
            var serializer = JsonSerializer.Create();
            using (var text = new StringWriter(new StringBuilder(256), CultureInfo.InvariantCulture))
            {
                using (var writer = new JsonTextWriter(text) { Formatting = serializer.Formatting })
                    serializer.Serialize(writer, value, null);
                return text.ToString();
            }
        }

        internal static JRaw AttachSerializedSnapshot(object value, string json, ExceptionDispatchInfo failure)
        {
            // Re-check after the runtime callback. Its current settings govern this snapshot,
            // even when a different standard payload or failure was prepared earlier.
            if (JsonConvert.DefaultSettings != null || (json == null && failure == null)) return Snapshot(value);
            using var measurement = ConversionMeasurements.BeginSpan("diagnostics.snapshot-attachment");
            ConversionMeasurements.Add("diagnostics.snapshots");
            failure?.Throw();
            ConversionMeasurements.Add("diagnostics.constructed-utf16-code-units", json.Length);
            return new JRaw(json);
        }
    }
}
