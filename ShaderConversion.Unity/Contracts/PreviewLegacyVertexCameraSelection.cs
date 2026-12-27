using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewLegacyVertexCameraSelection LegacyVertexCameraSelection;

        /// <summary>Reads an explicit nonlightmapped legacy Vertex alternative without scheduling its lightmapped alternatives.</summary>
        /// <param name="convertedArtifactBytes">Verified converted artifact containing the exact report member and Shader.</param>
        /// <param name="report">Complete preserved original-SPS report; original providers remain unfulfilled.</param>
        /// <param name="contract">The selected typed Vertex layout, or null outside this profile.</param>
        /// <returns>True only for one Vertex pass among complete VertexLM/VertexLMRGBM alternatives.</returns>
        /// <remarks>Registration still requires the original static/skinned renderer, exact Material/Shader getters,
        /// absent baked and realtime lightmap indices throughout its lifetime, and existing input/read-confinement proofs.
        /// Relevant current Material/global lightmap selectors must remain disabled. No selector is changed.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Complete source, output or report associations disagree.</exception>
        /// <exception cref="NotSupportedException">A selected input has no existing typed provider.</exception>
        public static bool TryReadNonLightmappedLegacyVertex(byte[] convertedArtifactBytes, ShaderConversionReport report,
            out PreviewMonoShaderContract contract)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            contract = null;
            if (report.MonoToSpi != null || !report.RuntimeRequirements.Any(requirement => requirement.OriginalSpsSource != null)) return false;
            contract = WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager)
                => ReadNonLightmappedLegacyVertexTree(tree, assets, report));
            return contract != null;
        }

        private static PreviewMonoShaderContract ReadNonLightmappedLegacyVertexTree(AssetsTools.NET.AssetTypeValueField tree,
            AssetsTools.NET.Extra.AssetsFileInstance assets, ShaderConversionReport report)
        {
            var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
            if (subs.Count != 1 || Get(parsed, "m_FallbackName").AsString.Length != 0) return null;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count < 2 || passes.Count > 3) return null;
            var modes = passes.Select(pass => Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).SingleOrDefault() ?? "").ToArray();
            int selected = PreviewLegacyVertexCameraSelection.SelectedPass(modes);
            if (selected < 0) return null;
            bool legacy = UsesLegacyKeywordSchema(tree);
            // This independent complete-source proof also checks every unscheduled LM
            // program, selector, physical record, executable hash, link and pass flag.
            if (!HasRetainedSourceWithoutObjectInstancing(tree, assets, report)) return null;
            foreach (var pass in passes)
            {
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (var stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    var original = records.Where(record => !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                    // Feature-dependent/lightmapped executable cohorts need their own
                    // selection proof; this route has only MONO and original SPS views.
                    if (original.Length != 2 || original.Count(record => Keywords(record, names, legacy).Length == 0) != 1
                        || original.Count(record => Keywords(record, names, legacy).SequenceEqual(new[] { "UNITY_SINGLE_PASS_STEREO" })) != 1) return null;
                    foreach (var record in original)
                    {
                        var source = report.RuntimeRequirements.Single(requirement => requirement.OriginalSpsSource != null
                            && requirement.OriginalSpsSource.OriginalProgramIndex == Number(record, "m_BlobIndex")).OriginalSpsSource;
                        Require(source.StereoInstancing == Keywords(record, names, legacy).Contains("UNITY_SINGLE_PASS_STEREO"),
                            "Legacy camera alternative source view disagrees with its exact original selector.");
                    }
                }
            }
            var selection = new PreviewLegacyVertexCameraSelection(report, selected, modes);
            var result = ReadTree(tree, report, legacy, selected, legacyVertexSelection: selection);
            Require(result.OriginalSpsView && result.HasNonInstancedViewer && result.Capture == null
                && !result.TriangleGeometryStage && !result.Textures.Any(input => input.Name.StartsWith("unity_Lightmap", StringComparison.Ordinal))
                && !result.Buffers.Any(buffer => buffer.Name == "UnityLightmaps"),
                "The nonlightmapped Vertex alternative retained an unqualified lightmap or stage input.");
            result.LegacyVertexCameraSelection = selection;
            return result;
        }
    }

    // Renderer lightmap indices are checked by the existing static/skinned profile at
    // registration and recurring validation. Bindings separately guard current selectors.
    internal sealed class PreviewLegacyVertexCameraSelection
    {
        private static readonly string[] LightmapKeywords = { "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON", "DIRLIGHTMAP_COMBINED", "DIRLIGHTMAP_SEPARATE" };
        private readonly ShaderConversionReport report;
        private readonly int pass;
        private readonly string[] alternatives;
        internal PreviewLegacyVertexCameraSelection(ShaderConversionReport report, int pass, string[] alternatives)
        { this.report = report; this.pass = pass; this.alternatives = (string[])alternatives.Clone(); }

        internal static int SelectedPass(string[] modes)
        {
            if (modes == null || modes.Length < 2 || modes.Length > 3
                || modes.Count(mode => string.Equals(mode, "Vertex", StringComparison.OrdinalIgnoreCase)) != 1
                || modes.Any(mode => !string.Equals(mode, "Vertex", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(mode, "VertexLM", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(mode, "VertexLMRGBM", StringComparison.OrdinalIgnoreCase))
                || modes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != modes.Length) return -1;
            return Array.FindIndex(modes, mode => mode.Equals("Vertex", StringComparison.OrdinalIgnoreCase));
        }

        internal bool Owns(ShaderConversionReport sourceReport, int index, string mode)
            => ReferenceEquals(report, sourceReport) && index == pass && mode.Equals("Vertex", StringComparison.OrdinalIgnoreCase)
                && SelectedPass(alternatives) == pass;

        internal void Validate(PreviewMonoShaderContract contract, Material source, Material copy, Shader shader)
        {
            if (!Owns(contract.Report, contract.PassIndex, contract.LightMode) || !source || source.shader != shader
                || !copy || copy.shader != shader || source.enableInstancing || copy.enableInstancing)
                throw new NotSupportedException("Legacy Vertex selection lost its exact non-instanced source/report/pass Material owner.");
            foreach (var keyword in LightmapKeywords)
                if (source.IsKeywordEnabled(keyword) || copy.IsKeywordEnabled(keyword) || Shader.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("The nonlightmapped legacy Vertex alternative has an active Material/global lightmap selector: " + keyword + ".");
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SerializedFile"] = report.SerializedFile, ["ShaderPathId"] = report.ShaderPathId,
            ["SelectedPass"] = pass, ["AuthoredAlternatives"] = alternatives.ToArray(),
            ["LightmapSelectorGuard"] = LightmapKeywords.ToArray(),
            ["Scope"] = "Nonlightmapped static/skinned renderer only; original LM alternatives retained unscheduled. Existing renderer indices, exact slot ownership and native input/read proofs remain required."
        };
    }
}
