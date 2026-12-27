using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class OriginalPipelineRetainedMonoShadowCasterProof
    {
        /// <summary>Replays a complete flat original-SPI report and selects one unchanged original MONO depth ShadowCaster.</summary>
        /// <param name="converted">Borrowed unchanged converted editor-schema Shader tree with one source subshader.</param>
        /// <param name="report">Its exact complete conversion report; retain this object unchanged with the proof.</param>
        /// <param name="version">Unity version of the owning serialized member.</param>
        /// <param name="passIndex">Original ordinary vertex/fragment ShadowCaster index.</param>
        /// <param name="featureStates">Complete variable non-stereo keyword state for both retained stages.</param>
        /// <returns>Byte-bound source stage identities and typed bindings; no native scheduling or input producer.</returns>
        /// <exception cref="ArgumentNullException">An argument is absent.</exception>
        /// <exception cref="NotSupportedException">The complete report, pass or selection is outside this flat profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">Prefix, conversion replay, source selector or native metadata differs.</exception>
        /// <remarks>The existing source-control Create method retains its original report-family restriction.
        /// This separate path independently replays all original-SPI occurrences before selecting MONO. The caller
        /// must not mutate the borrowed tree or report during this call or while retaining its proof. This path supplies
        /// no original instance service, runtime buffer values, native UsePass association or admission. Call outside rendering.</remarks>
        public static OriginalPipelineRetainedMonoShadowCasterProof CreateFlatSpi(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex, IReadOnlyDictionary<string, bool> featureStates)
        {
            if (converted == null || report == null || version == null || featureStates == null) throw new ArgumentNullException();
            try
            {
                var original = OriginalFlatSpiRetainedMonoShadowReplay.RebuildAndVerify(converted, report, version);
                return SelectFlatSpiFromReplay(converted, report, version, passIndex, featureStates, original);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        // Only callers that just completed RebuildAndVerify may borrow the reconstructed tree.
        internal static OriginalPipelineRetainedMonoShadowCasterProof SelectFlatSpiFromReplay(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex, IReadOnlyDictionary<string, bool> featureStates,
            AssetTypeValueField original)
        {
            var sources = report.RuntimeRequirements.Where(requirement => requirement.PassIndex == passIndex
                && requirement.OriginalSpiSource != null).Select(requirement => requirement.OriginalSpiSource).ToArray();
            Require(sources.All(source => source.StaticFirstEye == null && source.CameraPosition == null
                && source.LayerParityRepair == null && source.ConstantCarrier == null && source.NativeFreeVaryingPair == null
                && !source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                && source.OriginalBufferViewReads.Count == 0 && source.PairedMonoBufferViews.Count == 0),
                "Retained-MONO flat shadow requires an unchanged non-instanced source cohort without adapted views or routing");
            return SelectRetainedMono(converted, report, version, passIndex, featureStates, original,
                sources.Select(source => new MonoLineage(source.Plan.Stage, source.PairedMonoProgramIndices)).ToArray(), sourceControl: false);
        }
    }

    // Reconstruct only the appended target records, then reuse the complete flat-SPI preservation replay.
    // Non-target backends, source UsePass entries, original selectors and all original arrays remain unchanged.
    internal static class OriginalFlatSpiRetainedMonoShadowReplay
    {
        internal static AssetTypeValueField RebuildAndVerify(AssetTypeValueField converted, ShaderConversionReport report, string version)
        {
            var schema = ShaderSerializationSchema.Read(converted);
            var subshaders = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
            Require(!schema.IsPlayer && subshaders.Count == 1, "Retained-MONO flat replay requires one editor-schema source subshader");
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048 && sources.Length > 0
                && sources.Length == report.StageConversions.Count && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                && sources.All(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex.HasValue
                    && !requirement.OriginalSpiSource.RuntimeAdmissionAllowed)
                && !report.RuntimeRequirements.Any(requirement => requirement.OriginalSpsSource != null || requirement.Original2021Source != null
                    || requirement.OriginalTessellationSource != null || requirement.NativeMonoCohort != null
                    || requirement.OriginalMonoInstanceBank != null || requirement.OriginalInstanceSource != null
                    || requirement.ObjectInstancing != null || requirement.InstanceStage != null),
                "Retained-MONO flat replay requires a complete unmixed original-SPI report without instance services");
            var programs = ShaderProgramLayout.Read(converted, schema.EntrySize, version, converted: true).TargetPrograms.ToArray();
            RequirePreserved(programs.Length == report.OutputProgramCount, "Retained-MONO flat replay program count differs from its report");
            var before = converted.Clone();
            var originalStorage = ShaderProgramLayout.Read(before, schema.EntrySize, version, converted: true);
            var passes = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
            foreach (int index in sources.Select(requirement => requirement.PassIndex.Value).Distinct())
            {
                Require(index >= 0 && index < passes.Count, "Retained-MONO flat replay source pass index is invalid");
                var pass = passes[index];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && !ShaderSerializationSchema.ProceduralInstancing(pass)
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(stage => pass[stage].IsDummy
                        || Items(Field(pass, stage), "m_SubPrograms").Count == 0),
                    "Retained-MONO flat replay requires ordinary non-procedural vertex/fragment source passes");
                var names = Items(pass, "m_NameIndices");
                RequirePreserved(names.Count > 0 && Text(names.Last(), "first") == "ASSET_PIPELINE_COMPATIBILITY"
                    && names.Count(name => Text(name, "first") == "ASSET_PIPELINE_COMPATIBILITY") == 1,
                    "Retained-MONO flat replay lacks its unique appended selector");
                ReplaceArray(Array(Field(pass, "m_NameIndices")), names.Take(names.Count - 1).Select(name => name.Clone()).ToList());
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Array(Field(Field(pass, stage), "m_SubPrograms"));
                    ReplaceArray(records, records.Children.Where(record => !originalStorage.IsTarget(record)
                        || Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                }
            }
            originalStorage.Write(programs.Take(report.OriginalProgramCount).ToArray());
            OriginalSpiSourcePreservation.Verify(before, converted, report, version);
            return before;
        }
    }
}
