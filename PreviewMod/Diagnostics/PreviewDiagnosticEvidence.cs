using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShaderConversion.Core;

namespace AssetBundlePreview
{
    // Normalization is a publication operation. Live summary objects, attempt records
    // and runtime observations retain their existing shape and ownership.
    internal static class PreviewDiagnosticEvidence
    {
        private const int EvidenceHashWriterBufferCharacters = 8192;
        internal const string MetadataName = "$diagnosticEvidence";
        internal const string ReferenceName = "$diagnosticReference";
        internal const string Format = "AssetBundlePreview.ImmutableEvidence/1";

        internal static bool ReadOption(JObject request)
        {
            var token = request["diagnosticFormat"];
            if (token == null) return false;
            if (token.Type != JTokenType.String || ((string)token != "inline" && (string)token != "definitions"))
                throw new ArgumentException("diagnosticFormat must be 'inline' or 'definitions'.");
            return (string)token == "definitions";
        }

        internal static void Write(JsonWriter writer, JObject report, bool normalize)
        {
            if (!normalize) { report.WriteTo(writer); return; }
            if (report.Property(MetadataName) != null)
                throw new InvalidDataException("The report already contains diagnostic evidence metadata.");
            using (ConversionMeasurements.BeginSpan("diagnostics.evidence-normalization-and-write"))
            {
                var publication = new Publication();
                publication.Index(report);
                writer.WriteStartObject();
                foreach (var property in report.Properties())
                {
                    writer.WritePropertyName(property.Name);
                    publication.Write(writer, property.Value, "/" + Escape(property.Name));
                }
                writer.WritePropertyName(MetadataName);
                publication.WriteMetadata(writer);
                writer.WriteEndObject();
            }
        }

        private static string Escape(string name) => name.Replace("~", "~0").Replace("/", "~1");

        private sealed class Definition
        {
            internal string Id, Json;
        }

        private sealed class Occurrence
        {
            internal string Path, Id;
        }

        private sealed class StringReferenceComparer : IEqualityComparer<string>
        {
            internal static readonly StringReferenceComparer Instance = new StringReferenceComparer();
            public bool Equals(string left, string right) => ReferenceEquals(left, right);
            public int GetHashCode(string value) => RuntimeHelpers.GetHashCode(value);
        }

        private sealed class TokenReferenceComparer : IEqualityComparer<JToken>
        {
            internal static readonly TokenReferenceComparer Instance = new TokenReferenceComparer();
            public bool Equals(JToken left, JToken right) => ReferenceEquals(left, right);
            public int GetHashCode(JToken value) => RuntimeHelpers.GetHashCode(value);
        }

        private sealed class Publication
        {
            // JRaw clones share an immutable string. Hash each distinct string object
            // once in this publication; no cross-request state or extra payload copy.
            private readonly Dictionary<string, Definition> byReference = new Dictionary<string, Definition>(StringReferenceComparer.Instance);
            private readonly Dictionary<string, Definition> byId = new Dictionary<string, Definition>(StringComparer.Ordinal);
            private readonly List<Definition> definitions = new List<Definition>();
            private readonly List<Occurrence> occurrences = new List<Occurrence>();
            private readonly HashSet<JToken> snapshotBranches = new HashSet<JToken>(TokenReferenceComparer.Instance);

            internal void Index(JObject report)
            {
                using (ConversionMeasurements.BeginSpan("diagnostics.evidence.index"))
                {
                    // Walk linked tokens without materializing descendants or paths.
                    // Unaffected branches can then use Newtonsoft's ordinary writer.
                    JToken current = report;
                    while (current != null)
                    {
                        if (current is JRaw raw && raw.Value is string)
                            for (JToken owner = current; owner != null && snapshotBranches.Add(owner); owner = owner.Parent) { }
                        if (current is JContainer container && container.First != null) { current = container.First; continue; }
                        while (current != report && current.Next == null) current = current.Parent;
                        current = current == report ? null : current.Next;
                    }
                }
            }

            internal void Write(JsonWriter writer, JToken token, string path)
            {
                if (!snapshotBranches.Contains(token)) token.WriteTo(writer);
                else if (token is JRaw raw && raw.Value is string json)
                {
                    var definition = Intern(json);
                    occurrences.Add(new Occurrence { Path = path, Id = definition.Id });
                    ConversionMeasurements.Add("diagnostics.evidence.occurrences");
                    writer.WriteStartObject();
                    writer.WritePropertyName(ReferenceName);
                    writer.WriteValue(definition.Id);
                    writer.WriteEndObject();
                }
                else if (token is JObject obj)
                {
                    writer.WriteStartObject();
                    foreach (var property in obj.Properties())
                    {
                        writer.WritePropertyName(property.Name);
                        Write(writer, property.Value, path + "/" + Escape(property.Name));
                    }
                    writer.WriteEndObject();
                }
                else if (token is JArray array)
                {
                    writer.WriteStartArray();
                    for (var index = 0; index < array.Count; index++)
                        Write(writer, array[index], path + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    writer.WriteEndArray();
                }
                else token.WriteTo(writer);
            }

            private Definition Intern(string json)
            {
                if (byReference.TryGetValue(json, out var definition)) return definition;
                string id;
                using (var hash = SHA256.Create())
                {
                    // Stream UTF-8 into the hash instead of allocating a second copy
                    // of a potentially multi-megabyte serialized shader payload.
                    using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
                    using (var text = new StreamWriter(stream, new UTF8Encoding(false), EvidenceHashWriterBufferCharacters)) text.Write(json);
                    id = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
                }
                ConversionMeasurements.Add("diagnostics.evidence.hashes");
                if (byId.TryGetValue(id, out definition))
                {
                    if (!string.Equals(json, definition.Json, StringComparison.Ordinal))
                        throw new InvalidDataException("Different diagnostic payloads have the same evidence identity.");
                }
                else
                {
                    definition = new Definition { Id = id, Json = json };
                    byId.Add(id, definition);
                    definitions.Add(definition);
                    ConversionMeasurements.Add("diagnostics.evidence.definitions");
                    ConversionMeasurements.Add("diagnostics.evidence.unique-json-code-units", json.Length);
                }
                byReference.Add(json, definition);
                return definition;
            }

            internal void WriteMetadata(JsonWriter writer)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("format"); writer.WriteValue(Format);
                writer.WritePropertyName("definitions"); writer.WriteStartObject();
                foreach (var definition in definitions)
                {
                    writer.WritePropertyName(definition.Id);
                    writer.WriteRawValue(definition.Json);
                }
                writer.WriteEndObject();
                writer.WritePropertyName("occurrences"); writer.WriteStartArray();
                foreach (var occurrence in occurrences)
                {
                    writer.WriteStartObject();
                    writer.WritePropertyName("path"); writer.WriteValue(occurrence.Path);
                    writer.WritePropertyName("definition"); writer.WriteValue(occurrence.Id);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray(); writer.WriteEndObject();
            }
        }
    }
}
