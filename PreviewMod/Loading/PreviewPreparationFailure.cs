using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace AssetBundlePreview
{
    internal static class PreviewPreparationFailure
    {
        private const string GraphPreviewMode = "Controlled original dependency graph preview";

        internal static string AddContext(JObject diagnostics, string message)
        {
            if (diagnostics == null) return message;

            var graphCause = ReadRuntimeRejection(diagnostics["dependencyGraphConversion"] as JObject);
            var conversion = diagnostics["conversion"] as JObject;
            var standaloneCause = string.Equals((string)conversion?["mode"], GraphPreviewMode, StringComparison.Ordinal)
                ? null
                : ReadRuntimeRejection(conversion);

            var graphCauseAlreadyReported = ContainsExactCause(message, graphCause);
            var standaloneCauseAlreadyReported = ContainsExactCause(message, standaloneCause);
            var combinedMessage = Combine(message, graphCause, standaloneCause,
                graphCauseAlreadyReported, standaloneCauseAlreadyReported);

            diagnostics["preparationFailureContext"] = new JObject
            {
                ["graphPreparationCause"] = graphCause,
                ["standalonePreparationCause"] = standaloneCause,
                ["finalSelectedBufferFailure"] = message,
                ["combinedMessage"] = combinedMessage
            };

            return combinedMessage;
        }

        private static string ReadRuntimeRejection(JObject diagnostics)
        {
            var rejection = (string)diagnostics?["runtimeRejection"];
            if (!string.IsNullOrWhiteSpace(rejection)) return rejection;
            if ((bool?)diagnostics?["hasOutput"] != false || !(diagnostics?["diagnostics"] is JArray entries)) return null;
            foreach (var entry in entries)
            {
                var message = (string)entry["Message"];
                if (string.IsNullOrWhiteSpace(message)) continue;
                var member = (string)entry["SerializedFile"] ?? (string)entry["MemberId"];
                var shader = entry["ShaderPathId"];
                var subject = string.IsNullOrEmpty(member) ? "" : " at " + member;
                if (shader != null && shader.Type != JTokenType.Null) subject += ":" + shader;
                return "Conversion rejected (" + ((string)entry["Code"] ?? "unknown") + ")" + subject + ": " + message;
            }
            return null;
        }

        private static bool ContainsExactCause(string message, string cause)
        {
            return !string.IsNullOrEmpty(message) && !string.IsNullOrEmpty(cause)
                && message.IndexOf(cause, StringComparison.Ordinal) >= 0;
        }

        private static string Combine(string message, string graphCause, string standaloneCause,
            bool graphCauseAlreadyReported, bool standaloneCauseAlreadyReported)
        {
            var earlierRejections = new List<string>(2);
            var reportGraph = !string.IsNullOrEmpty(graphCause) && !graphCauseAlreadyReported;
            var reportStandalone = !string.IsNullOrEmpty(standaloneCause) && !standaloneCauseAlreadyReported;
            if (reportGraph && reportStandalone
                && string.Equals(graphCause, standaloneCause, StringComparison.Ordinal))
            {
                earlierRejections.Add("Dependency-graph and standalone preview preparation were both rejected: " + graphCause);
                reportGraph = false;
                reportStandalone = false;
            }
            if (reportGraph)
                earlierRejections.Add("Dependency-graph preview preparation was rejected: " + graphCause);
            if (reportStandalone)
                earlierRejections.Add("Standalone preview preparation was rejected: " + standaloneCause);

            if (earlierRejections.Count == 0) return message;

            var finalFailure = string.IsNullOrWhiteSpace(message)
                ? "Final selected-buffer failure was not supplied."
                : "Final selected-buffer failure: " + message;
            earlierRejections.Add(finalFailure);
            return string.Join(" ", earlierRejections);
        }
    }
}
