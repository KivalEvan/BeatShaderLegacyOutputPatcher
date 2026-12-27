using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AssetBundlePreview
{
    // Explicit FPFC diagnostic for the two reviewed source/member profiles.
    internal static class PreviewCherryParticleProbe
    {
        private sealed class ReportIdentity
        {
            public string SerializedFile { get; set; }
            public long ShaderPathId { get; set; }
            public string ShaderName { get; set; }
            public int OriginalProgramCount { get; set; }
            public int OutputProgramCount { get; set; }
        }

        private sealed class IdentitySnapshot
        {
            internal string Json;
            internal ReportIdentity[] Reports;
        }

        internal static bool Enabled(JObject diagnostics)
        {
            if (!Environment.GetCommandLineArgs().Any(argument => argument.Equals("fpfc", StringComparison.OrdinalIgnoreCase))) return false;
            string member; int original, output;
            switch ((string)diagnostics["sourceSha256"])
            {
                case "5f2a717d6150ef49dcc9bcd0aeaf4ae36b57398f2f26cc5139b9a2f9fd11cea1":
                    member = "content/CAB-15be79c259734fe43dd17a8d1fc324dd"; original = 332; output = 736; break;
                case "21ac672dbade002e372b62398776f0a013985633cfd4ba2dadaf5d84648535a2":
                    member = "content/CAB-8c5ba2df030896d8fb5fec686df3909d"; original = 500; output = 1108; break;
                default: return false;
            }
            var graph = diagnostics["dependencyGraphConversion"] as JObject;
            if ((bool?)graph?["selectedClosureComplete"] != true) return false;
            if (graph["shaders"] is JRaw raw)
            {
                var json = (string)raw.Value;
                var snapshot = raw.Annotation<IdentitySnapshot>();
                if (snapshot == null || snapshot.Json != json)
                {
                    snapshot = new IdentitySnapshot { Json = json, Reports = JsonConvert.DeserializeObject<ReportIdentity[]>(json) };
                    raw.RemoveAnnotations<IdentitySnapshot>();
                    raw.AddAnnotation(snapshot);
                }
                return snapshot.Reports != null && snapshot.Reports.Count(report => report != null && report.SerializedFile == member
                    && report.ShaderPathId == 5797005718063725385L && report.ShaderName == ".poiyomi/Poiyomi 7.3/• Poiyomi Toon •"
                    && report.OriginalProgramCount == original && report.OutputProgramCount == output) == 1;
            }
            var reports = graph["shaders"] as JArray;
            return reports != null && reports.OfType<JObject>().Count(report =>
                (string)report["SerializedFile"] == member && (long?)report["ShaderPathId"] == 5797005718063725385L
                && (string)report["ShaderName"] == ".poiyomi/Poiyomi 7.3/• Poiyomi Toon •"
                && (int?)report["OriginalProgramCount"] == original && (int?)report["OutputProgramCount"] == output) == 1;
        }

        internal static bool PreserveEmitter(ParticleSystem particle, JObject diagnostics)
        {
            if (!Enabled(diagnostics)) return false;
            var renderer = particle.GetComponent<ParticleSystemRenderer>();
            return renderer && renderer.renderMode == ParticleSystemRenderMode.Mesh && renderer.sharedMaterial
                && renderer.sharedMaterial.shader && renderer.sharedMaterial.shader.name == ".poiyomi/Poiyomi 7.3/• Poiyomi Toon •";
        }

        internal static void NormalizeLocalEmitterScale(GameObject clone, float wrapperScale, JObject diagnostics)
        {
            if (!Enabled(diagnostics)) return;
            var changes = new JArray();
            foreach (var particle in clone.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (!PreserveEmitter(particle, diagnostics)) continue;
                if (particle.main.scalingMode != ParticleSystemScalingMode.Local || particle.transform.childCount != 0)
                    throw new InvalidOperationException("Cherry scale diagnostic requires its unchanged Local leaf emitter.");
                var before = particle.transform.localScale;
                // Local emitters ignore the gallery wrapper's scale. Apply the same
                // preview factor on the owned leaf; authored modules remain intact.
                particle.transform.localScale = before * wrapperScale;
                var after = particle.transform.localScale;
                changes.Add(new JObject
                {
                    ["path"] = PreviewDiagnostics.Path(particle.transform),
                    ["wrapperScale"] = wrapperScale,
                    ["before"] = new JArray(before.x, before.y, before.z),
                    ["after"] = new JArray(after.x, after.y, after.z),
                    ["policy"] = "Owned preview leaf scale only; original bundle, borrowed prefab, particle modules, geometry, material and vertex streams unchanged"
                });
            }
            diagnostics["particleLocalScaleNormalization"] = changes;
        }
    }
}
