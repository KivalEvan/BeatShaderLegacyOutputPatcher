using System;
using System.Collections;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShaderConversion.Core;

namespace AssetBundlePreview
{
    // Unity pumps different coroutines on one thread. Restore the ambient context after
    // each MoveNext instead of keeping an activation alive across a yield.
    internal static class PreviewMeasurements
    {
        private const int PublicationSidecarWriterBufferCharacters = 65536;

        internal static IEnumerator Wrap(PreviewRequest request, JObject diagnostics, IEnumerator operation)
            => request?.MeasureConversion == true ? new MeasuredEnumerator(request.Id, diagnostics, operation) : operation;

        internal static void CaptureCurrent(JObject diagnostics)
        {
            var session = ConversionMeasurements.CurrentSession;
            if (session == null) return;
            try { diagnostics["conversionMeasurements"] = JToken.FromObject(session.Capture()); }
            catch (Exception error) { diagnostics["conversionMeasurementsError"] = error.Message; }
        }

        internal static void WritePublicationSidecar(ConversionMeasurementSession session, JObject identity, string path, Action<string> warning)
        {
            if (session == null) return;
            // Capture only immutable values. This sidecar's own serialization and I/O
            // are deliberately outside the measured report publication.
            try
            {
                var report = new JObject { ["identity"] = identity, ["measurements"] = JToken.FromObject(session.Capture()) };
                var temporary = path + ".tmp";
                using (var stream = new StreamWriter(temporary, false, new UTF8Encoding(false), PublicationSidecarWriterBufferCharacters))
                using (var writer = new JsonTextWriter(stream) { Formatting = Formatting.None }) report.WriteTo(writer);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            catch (Exception error) { warning("Measurement output failed: " + error.Message); }
        }

        private sealed class MeasuredEnumerator : IEnumerator, IDisposable
        {
            private readonly IEnumerator operation;
            private readonly JObject diagnostics;
            private readonly ConversionMeasurementSession session;
            private bool finished;
            internal MeasuredEnumerator(string id, JObject diagnostics, IEnumerator operation)
            {
                this.operation = operation; this.diagnostics = diagnostics;
                session = ConversionMeasurements.CreateRequest(id);
                session.SetUnavailable("first-usable-frame", "Card build or registration readiness is not proof of actual camera/eye provider fulfillment.");
                session.SetUnavailable("retirement-completed", "This request measures building. Deferred cleanup and native leases can outlive its coroutine.");
                session.SetUnavailable("request-file-publication", "Item scopes exclude owning report publication. Gallery publication has a separate sidecar; single-preview file publication is not instrumented.");
                session.SetUnavailable("native-allocation-bytes", "No player allocator or ProfilerRecorder counter is sampled by this instrumentation.");
                session.SetUnavailable("unique-complete-dxbc-containers", "Decode attempts are counted; no additional hashing or input retention is performed for identity counting.");
                session.SetUnavailable("peak-retained-stage-bytes", "Owned buffers are not exhaustively lifetime-accounted; existing managed-heap checkpoints are not stage retention.");
            }
            public object Current => operation.Current;
            public bool MoveNext()
            {
                using (session.Activate())
                {
                    try { bool more = operation.MoveNext(); if (!more) Finish(); return more; }
                    catch (OperationCanceledException) { session.Add("cancellation.observed"); Finish(); throw; }
                    catch { session.Add("termination.exception-observed"); Finish(); throw; }
                }
            }
            public void Reset() => throw new NotSupportedException();
            public void Dispose()
            {
                using (session.Activate())
                {
                    try { (operation as IDisposable)?.Dispose(); }
                    finally { Finish(); }
                }
            }
            private void Finish()
            {
                if (finished) return;
                finished = true; session.Dispose();
                // The measurement's own capture/JSON publication is excluded. Never
                // replace the underlying coroutine failure with an optional report failure.
                try { diagnostics["conversionMeasurements"] = JToken.FromObject(session.Capture()); }
                catch (Exception error) { diagnostics["conversionMeasurementsError"] = error.Message; }
            }
        }
    }
}
