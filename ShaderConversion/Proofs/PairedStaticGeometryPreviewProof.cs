using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Complete original/generated paired-static VS/GS/PS replay for a controlled preview.</summary>
    /// <remarks>No native admission or runtime producer is supplied. The report, retained originals, native Material,
    /// direct mesh draw and current paired-camera attachments require their independent owners.</remarks>
    public sealed class PairedStaticGeometryPreviewProof
    {
        private readonly ShaderConversionReport report;
        private readonly string shaderHash;
        private PairedStaticGeometryPreviewProof(ShaderConversionReport report, string hash, int[] programs)
        { this.report = report; shaderHash = hash; ProgramIndices = System.Array.AsReadOnly(programs); }
        /// <summary>All appended program indices covered by complete original/generated cohort replay.</summary>
        public IReadOnlyList<int> ProgramIndices { get; }
        /// <summary>Always false; this proof is for the separately owned controlled preview only.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Replays all paired-static source stages from the exact retained prefix without changing the Shader.</summary>
        /// <param name="converted">Borrowed converted Shader tree; unchanged during this synchronous call.</param>
        /// <param name="report">Exact conversion report whose complete selected occurrences must reproduce.</param>
        /// <param name="version">Owning serialized member's Unity version.</param>
        /// <returns>An immutable exact-tree/report witness; no GPU operation is performed.</returns>
        /// <exception cref="ArgumentNullException">An input is missing.</exception>
        /// <exception cref="NotSupportedException">The source is outside the flat paired-static geometry profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, selector, interface, bytecode or report replay disagrees.</exception>
        public static PairedStaticGeometryPreviewProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                var schema = ShaderSerializationSchema.Read(converted);
                var subs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
                Require(!schema.IsPlayer && subs.Count == 1, "Paired geometry preview requires one flat editor-schema subshader");
                var passes = Items(subs[0], "m_Passes");
                Require(passes.Count == 1 && Number(passes[0], "m_Type") == 0 && Number(passes[0], "m_ProgramMask") == 14
                    && !ShaderSerializationSchema.ProceduralInstancing(passes[0])
                    && new[] { "progHull", "progDomain" }.All(stage => Items(Field(passes[0], stage), "m_SubPrograms").Count == 0),
                    "Paired geometry preview requires one ordinary non-procedural VS/GS/PS pass");
                var sources = report.RuntimeRequirements.Where(r => r.Kind == OriginalPairedStaticGeometryReplay.Kind
                    || r.OriginalTessellationSource?.PairedStaticGeometryCorrection != null).ToArray();
                Require(sources.Length != 0 && sources.Length == report.StageConversions.Count
                    && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                    && sources.All(r => r.Kind == OriginalPairedStaticGeometryReplay.Kind && r.SubShaderIndex == 0 && r.PassIndex == 0
                        && r.OriginalTessellationSource?.PairedStaticGeometryCorrection != null
                        && r.OriginalTessellationSource.SourceControl == null && !r.OriginalTessellationSource.RuntimeAdmissionAllowed)
                    && !report.RuntimeRequirements.Any(r => r.OriginalSpiSource != null || r.OriginalSpsSource != null
                        || r.OriginalInstanceSource != null || r.Original2021Source != null || r.ObjectInstancing != null
                        || r.InstanceStage != null || r.OriginalMonoInstanceBank != null),
                    "Paired geometry preview requires a complete unmixed original/generated cohort");
                var programs = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true).TargetPrograms.ToArray();
                Require(programs.Length == report.OutputProgramCount && report.OriginalProgramCount > 0,
                    "Paired geometry preview program table differs from its report");
                var before = converted.Clone();
                var pass = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                var names = Items(pass, "m_NameIndices");
                Require(names.Count > 0 && Text(names.Last(), "first") == "ASSET_PIPELINE_COMPATIBILITY",
                    "Paired geometry preview lacks the exact appended selector");
                ReplaceArray(Array(Field(pass, "m_NameIndices")), names.Take(names.Count - 1).ToList());
                foreach (string stage in new[] { "progVertex", "progGeometry", "progFragment" })
                {
                    var records = Array(Field(Field(pass, stage), "m_SubPrograms"));
                    ReplaceArray(records, records.Children.Where(r => Number(r, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                }
                ShaderProgramLayout.Read(before, schema.EntrySize, version, true).Write(programs.Take(report.OriginalProgramCount).ToArray());
                OriginalPairedStaticGeometryReplay.Verify(before, converted, report, version);
                Require(sources.Where(r => r.OriginalTessellationSource.Stage == 2).All(r =>
                    r.OriginalTessellationSource.PairedStaticGeometryCorrection.DeclaredLimitTermination?.TargetHasExplicitInvocationTermination == true),
                    "Paired geometry preview requires replayed explicit invocation termination; native output capacity alone is insufficient");
                foreach (var source in sources.Select(r => r.OriginalTessellationSource))
                {
                    foreach (int index in new[] { source.OriginalProgramIndex, source.PairedStaticGeometryCorrection.MonoProgramIndex,
                        source.PairedStaticGeometryCorrection.CompatibilityProgramIndex })
                    {
                        var parsed = ShaderConversion.Core.DxbcOriginalPipelineFormat.Parse(UnityProgram.Parse(programs[index]).Dxbc, source.Stage);
                        Require(parsed.Inputs.Concat(parsed.Outputs).All(item => item.SystemValue != 5),
                            "Paired geometry preview cannot supply authored viewport-index semantics");
                    }
                }
                var indices = sources.Select(r => r.OriginalTessellationSource.PairedStaticGeometryCorrection.CompatibilityProgramIndex).ToArray();
                RequirePreserved(indices.Distinct().Count() == indices.Length
                    && indices.OrderBy(i => i).SequenceEqual(Enumerable.Range(report.OriginalProgramCount, sources.Length)),
                    "Paired geometry preview does not cover every appended program exactly once");
                return new PairedStaticGeometryPreviewProof(report, Hash(converted.WriteToByteArray(false)), indices);
            }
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
                throw new System.IO.InvalidDataException("Paired geometry proof belongs to another exact tree or report");
        }
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static void ReplaceArray(AssetTypeValueField field, List<AssetTypeValueField> values)
        { field.Children = values; field.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(values.Count)); }
    }
}
