using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Complete original/generated source-control VS/PS or VS/GS/PS replay for a controlled preview.</summary>
    /// <remarks>No native admission or runtime producer is supplied. The report, retained originals, native Material,
    /// direct mesh draw and current paired-camera attachments require their independent owners.</remarks>
    public sealed class SourceControlGeometryPreviewProof
    {
        private readonly ShaderConversionReport report;
        private readonly string shaderHash;
        private SourceControlGeometryPreviewProof(ShaderConversionReport report, string hash, int[] programs, int passIndex, SourceControlConditionalInputProof conditional, SourceControlDirectionalAdditiveProof directional)
        { ConditionalInputs = conditional; DirectionalAdditive = directional; this.report = report; shaderHash = hash; ProgramIndices = System.Array.AsReadOnly(programs); PassIndex = passIndex; }
        /// <summary>Explicit original ordinary camera pass index; other passes retain their independent holds.</summary>
        public int PassIndex { get; }
        /// <summary>All appended program indices covered by complete original/generated cohort replay.</summary>
        public IReadOnlyList<int> ProgramIndices { get; }
        /// <summary>Additional positive-zero CPU premises for an unchanged VS/PS camera cohort; null for the existing VS/GS/PS route.</summary>
        public SourceControlConditionalInputProof ConditionalInputs { get; }
        /// <summary>Additional current renderer/realtime-light premises for an explicit directional ForwardAdd cohort; null for ordinary camera passes.</summary>
        public SourceControlDirectionalAdditiveProof DirectionalAdditive { get; }
        /// <summary>Always false; this proof is for the separately owned controlled preview only.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Replays all source-control source stages from the exact retained prefix without changing the Shader.</summary>
        /// <param name="converted">Borrowed converted Shader tree; unchanged during this synchronous call.</param>
        /// <param name="report">Exact conversion report whose complete selected occurrences must reproduce.</param>
        /// <param name="version">Owning serialized member's Unity version.</param>
        /// <param name="passIndex">Explicit selected ordinary source camera pass; all other pass obligations remain retained.</param>
        /// <returns>An immutable exact-tree/report witness; no GPU operation is performed.</returns>
        /// <exception cref="ArgumentNullException">An input is missing.</exception>
        /// <exception cref="NotSupportedException">The source is outside the flat source-control geometry profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, selector, interface, bytecode or report replay disagrees.</exception>
        public static SourceControlGeometryPreviewProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version, int passIndex)
            => Create(converted, report, version, passIndex, false);

        /// <summary>Replays an explicit ForwardAdd pass and its independently checked directional no-proxy/unoccluded consumer cohort.</summary>
        /// <remarks>All source/generated programs still replay. Only the directional no-cookie/no-shadow selected cohort receives this additional witness.
        /// Actual current additional realtime Lights, renderer selection, scheduling, target and lifetime remain separate runtime obligations.</remarks>
        /// <param name="converted">Unchanged converted Shader tree.</param>
        /// <param name="report">Exact complete original/generated report.</param>
        /// <param name="version">Owning member Unity version.</param>
        /// <param name="passIndex">Explicit authored ForwardAdd pass index.</param>
        /// <returns>A controlled witness with general admission=false.</returns>
        /// <exception cref="System.IO.InvalidDataException">Exact replay or selected producer shape disagrees.</exception>
        /// <exception cref="NotSupportedException">The pass requires another light/resource producer.</exception>
        public static SourceControlGeometryPreviewProof CreateDirectionalAdditive(AssetTypeValueField converted, ShaderConversionReport report, string version, int passIndex)
            => Create(converted, report, version, passIndex, true);

        private static SourceControlGeometryPreviewProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version, int passIndex, bool directionalAdditive)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                var schema = ShaderSerializationSchema.Read(converted);
                var subs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
                Require(!schema.IsPlayer && subs.Count == 1, "Source-control geometry preview requires one flat editor-schema subshader");
                var passes = Items(subs[0], "m_Passes");
                Require(passIndex >= 0 && passIndex < passes.Count && Number(passes[passIndex], "m_Type") == 0
                    && (Number(passes[passIndex], "m_ProgramMask") == 14 || Number(passes[passIndex], "m_ProgramMask") == 6) && !ShaderSerializationSchema.ProceduralInstancing(passes[passIndex])
                    && new[] { "progHull", "progDomain" }.All(stage => Items(Field(passes[passIndex], stage), "m_SubPrograms").Count == 0),
                    "Source-control preview requires an explicit ordinary non-procedural VS/PS or VS/GS/PS pass");
                var sources = report.RuntimeRequirements.Where(r => r.Kind == OriginalPipelineSourceControlProfile.Kind
                    || r.OriginalTessellationSource?.SourceControl != null).ToArray();
                Require(sources.Length != 0 && sources.Length == report.StageConversions.Count
                    && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                    && sources.All(r => r.Kind == OriginalPipelineSourceControlProfile.Kind && r.SubShaderIndex == 0 && r.PassIndex.HasValue
                        && r.OriginalTessellationSource?.SourceControl != null
                        && r.OriginalTessellationSource.PairedStaticGeometryCorrection == null && !r.OriginalTessellationSource.RuntimeAdmissionAllowed)
                    && !report.RuntimeRequirements.Any(r => r.OriginalSpiSource != null || r.OriginalSpsSource != null
                        || r.OriginalInstanceSource != null || r.Original2021Source != null || r.ObjectInstancing != null
                        || r.InstanceStage != null || r.OriginalMonoInstanceBank != null),
                    "Source-control geometry preview requires a complete unmixed original/generated cohort");
                var programs = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true).TargetPrograms.ToArray();
                Require(programs.Length == report.OutputProgramCount && report.OriginalProgramCount > 0,
                    "Source-control geometry preview program table differs from its report");
                var before = OriginalPipelineSourceControlReplay.RebuildOriginalPrefix(converted, report, version);
                OriginalPipelineSourceControlReplay.Verify(before, converted, report, version);
                sources = sources.Where(r => r.PassIndex == passIndex).ToArray();
                Require(sources.Length != 0, "Selected camera pass lacks a source-control cohort");
                Require(sources.Where(r => r.OriginalTessellationSource.Stage == 2).All(r =>
                    r.OriginalTessellationSource.SourceControl.DeclaredLimitTermination?.TargetHasExplicitInvocationTermination == true),
                    "Source-control geometry preview requires replayed explicit invocation termination; native output capacity alone is insufficient");
                foreach (var source in sources.Select(r => r.OriginalTessellationSource))
                {
                    foreach (int index in new[] { source.OriginalProgramIndex, source.SourceControl.CompatibilityProgramIndex })
                    {
                        var parsed = ShaderConversion.Core.DxbcOriginalPipelineFormat.Parse(UnityProgram.Parse(programs[index]).Dxbc, source.Stage);
                        Require(parsed.Inputs.Concat(parsed.Outputs).All(item => item.SystemValue != 5),
                            "Source-control geometry preview cannot supply authored viewport-index semantics");
                    }
                }
                var indices = sources.Select(r => r.OriginalTessellationSource.SourceControl.CompatibilityProgramIndex).ToArray();
                RequirePreserved(indices.Distinct().Count() == indices.Length,
                    "Source-control preview repeats an appended source occurrence");
                var selectedSources = sources.Select(source => source.OriginalTessellationSource).ToArray();
                if (directionalAdditive) selectedSources = SourceControlDirectionalAdditiveProof.SelectSources(passes[passIndex], selectedSources);
                var directional = directionalAdditive ? SourceControlDirectionalAdditiveProof.Create(passes[passIndex], selectedSources, programs) : null;
                SourceControlConditionalInputProof conditional = null;
                if (Number(passes[passIndex], "m_ProgramMask") == 6)
                {
                    var properties = Items(Field(Field(converted, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                        .GroupBy(property => Text(property, "m_Name"), StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => checked((int)Number(group.First(), "m_Type")), StringComparer.Ordinal);
                    conditional = SourceControlConditionalInputProof.Create(passes[passIndex],
                        selectedSources, programs, report.OriginalProgramCount, properties);
                }
                Require(sources.All(r => r.OriginalTessellationSource.SourceControl.Tuples.Where(tuple => tuple.Programs.Any(program =>
                    program.OriginalProgramIndex == r.OriginalTessellationSource.OriginalProgramIndex && program.Stage == r.OriginalTessellationSource.Stage))
                    .All(tuple => tuple.SourceViewportRoute == null && (conditional != null || !tuple.RequiresSourceAndTargetD3D11PositiveWClipping))),
                    "Selected source-control preview cannot supply unqualified final-VS clipping or source viewport routing");
                return new SourceControlGeometryPreviewProof(report, Hash(converted.WriteToByteArray(false)), selectedSources.Select(source => source.SourceControl.CompatibilityProgramIndex).ToArray(), passIndex, conditional, directional);
            }
            catch (ShaderConversion.Core.UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        /// <summary>Checks association with the exact tree and report used by Create.</summary>
        /// <param name="converted">Unchanged selected Shader tree.</param>
        /// <param name="candidate">The same conversion report object; equal-content replacements do not establish identity.</param>
        /// <exception cref="System.IO.InvalidDataException">The tree or report identity differs.</exception>
        public void Validate(AssetTypeValueField converted, ShaderConversionReport candidate)
        {
            if (converted == null || !ReferenceEquals(report, candidate) || shaderHash != Hash(converted.WriteToByteArray(false)))
                throw new System.IO.InvalidDataException("Source-control geometry proof belongs to another exact tree or report");
        }
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static void ReplaceArray(AssetTypeValueField field, List<AssetTypeValueField> values)
        { field.Children = values; field.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(values.Count)); }
    }
}
