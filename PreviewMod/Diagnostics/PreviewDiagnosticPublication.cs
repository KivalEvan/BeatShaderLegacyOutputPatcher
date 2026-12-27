using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShaderConversion.Core;

namespace AssetBundlePreview
{
    // The worker owns only detached JSON and an exclusive staging file. The controller
    // retains the right to publish, after checking its current generation on the main thread.
    internal sealed class PreviewDiagnosticPublication : IDisposable
    {
        private const int WriterBufferCharacters = 65536;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private bool ownsFile, completionObserved, disposed;
        internal string TemporaryPath { get; }
        internal Task Writing { get; }
        internal bool IsDisposed => disposed;

        internal PreviewDiagnosticPublication(JObject result, string resultPath, bool normalize,
            ConversionMeasurementSession measurements)
        {
            JObject snapshot;
            using (measurements?.Activate())
            using (ConversionMeasurements.BeginSpan("diagnostics.gallery-detach-snapshot"))
                snapshot = (JObject)result.DeepClone();
            // JRaw clones share their immutable strings; live runtime tokens are detached.
            TemporaryPath = resultPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var token = cancellation.Token;
            Writing = Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using (measurements?.Activate())
                using (ConversionMeasurements.BeginSpan("diagnostics.gallery-serialization-and-file-write"))
                using (var file = new FileStream(TemporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    ownsFile = true;
                    Write(file, snapshot, normalize);
                }
                token.ThrowIfCancellationRequested();
            });
        }

        internal static void Write(Stream output, JObject result, bool normalize)
        {
            using (var stream = new StreamWriter(output, new UTF8Encoding(false), WriterBufferCharacters, leaveOpen: true))
            using (var writer = new JsonTextWriter(stream) { Formatting = Formatting.None })
                PreviewDiagnosticEvidence.Write(writer, result, normalize);
        }

        internal void Cancel() => cancellation.Cancel();

        internal void Complete()
        {
            try { Writing.GetAwaiter().GetResult(); }
            finally { completionObserved = true; }
        }

        public void Dispose()
        {
            if (disposed) return;
            cancellation.Cancel();
            try
            {
                if (!completionObserved)
                {
                    try { Complete(); }
                    catch (OperationCanceledException) { }
                }
            }
            finally
            {
                // Cancellation alone does not finish a write. Complete must join it before deletion.
                if (ownsFile) File.Delete(TemporaryPath);
                cancellation.Dispose();
                disposed = true;
            }
        }
    }
}
