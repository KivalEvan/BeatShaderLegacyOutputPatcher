using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    // A selected-cohort fact only. The caller retains the complete pass sequence and owns its scheduling.
    internal sealed class PreviewNullableDiscardPassProof
    {
        internal int PassIndex { get; }
        internal string PassStateSha256 { get; }
        internal IReadOnlyList<int> OriginalPixelPrograms { get; }
        internal IReadOnlyList<int> SelectedPixelPrograms { get; }
        internal IReadOnlyDictionary<string, bool> FeatureStates { get; }

        internal PreviewNullableDiscardPassProof(int pass, string stateHash, IEnumerable<int> originals,
            IEnumerable<int> selected, IReadOnlyDictionary<string, bool> states)
        {
            PassIndex = pass; PassStateSha256 = stateHash;
            OriginalPixelPrograms = Array.AsReadOnly(originals.Distinct().OrderBy(value => value).ToArray());
            SelectedPixelPrograms = Array.AsReadOnly(selected.Distinct().OrderBy(value => value).ToArray());
            FeatureStates = new ReadOnlyDictionary<string, bool>(states.ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal));
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Certifies immediate unconditional pixel discard in every exact selected original/added fragment pair.</summary>
        /// <remarks>The caller must already authenticate the complete ordinary pass family and source associations.
        /// Treating this pass as inert additionally requires the existing source/selected native vertex-input certificate,
        /// whose program validator rejects writable resources and unsupported side effects, on the unchanged vertex/fragment route.
        /// This reads metadata only, preserves all pass bytes and supplies neither a draw schedule nor native acceptance.
        /// A null result means that this bounded unconditional fragment-discard proof did not succeed.</remarks>
        internal static PreviewNullableDiscardPassProof QualifyNullableDiscardPass(AssetTypeValueField tree,
            ShaderConversionReport report, int passIndex, IReadOnlyDictionary<string, bool> states, bool legacy)
        {
            if (tree == null || report == null || states == null) throw new ArgumentNullException();
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            Require(subs.Count == 1, "Nullable discard proof needs the authenticated primary subshader.");
            var passes = Items(subs[0], "m_Passes");
            Require(passIndex >= 0 && passIndex < passes.Count, "Nullable discard pass is absent.");
            var pass = passes[passIndex];
            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 || !DiscardedColorPassProof.KeepsStencil(Get(pass, "m_State"))) return null;
            var schema = ReadSerializationSchema(tree);
            if (schema.IsPlayer) return null;
            var names = Items(pass, "m_NameIndices").ToDictionary(value => (long)Number(value, "second"), value => Get(value, "first").AsString);
            var records = Items(Get(pass, "progFragment"), "m_SubPrograms");
            var candidates = records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
            var domain = new HashSet<string>(candidates.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
            var selected = candidates.Where(record => states.All(state => !domain.Contains(state.Key)
                || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
            Require(selected.Length != 0, "Nullable discard proof has no exact selected pixel cohort.");
            if (selected.Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector))) return null;

            var requirements = report.RuntimeRequirements.Where(requirement => SelectedOriginalSource(requirement) != null).ToArray();
            Require(requirements.Length == report.StageConversions.Count && requirements.Length != 0,
                "Nullable discard proof needs complete original-source associations.");
            var occurrences = requirements.Any(requirement => SelectedOriginalSource(requirement).CompatibilityOccurrence != null)
                ? ValidateOriginalSourceOccurrences(tree, report, requirements, legacy) : null;
            Require(report.OutputProgramCount - report.OriginalProgramCount == report.StageConversions.Count,
                "Nullable discard append table differs from its report.");
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, null, true, false, failureContext: null);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Nullable discard physical programs differ from their report.");
            var originalPrograms = new List<int>(); var selectedPrograms = new List<int>();
            foreach (var added in selected)
            {
                int index = Number(added, "m_BlobIndex"), conversion = index - report.OriginalProgramCount;
                Require(conversion >= 0 && conversion < report.StageConversions.Count, "Nullable discard pixel append association is absent.");
                ShaderRuntimeRequirement requirement;
                if (occurrences != null)
                    Require(occurrences.TryGetValue(Tuple.Create(0, passIndex, 0, records.IndexOf(added)), out requirement),
                        "Nullable discard pixel occurrence has no exact source association.");
                else requirement = requirements[conversion];
                var source = SelectedOriginalSource(requirement); var stage = report.StageConversions[conversion];
                Require(source != null && source.Stage == 0 && source.StereoInstancing && requirement.SubShaderIndex == 0
                    && requirement.PassIndex == passIndex && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount
                    && stage.Stage == "Fragment" && stage.StereoInstancing && stage.OriginalProgramIndex == source.OriginalProgramIndex,
                    "Nullable discard selected pixel source identity differs from its report.");
                var originals = records.Where(record => Number(record, "m_BlobIndex") == source.OriginalProgramIndex
                    && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && MatchesOriginalSourceRecord(record, added, names, legacy, source)).ToArray();
                Require(originals.Length != 0 && originals.All(record => record.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false))),
                    "Nullable discard lacks unchanged associated original pixel metadata.");
                byte[] Pixel(int program)
                {
                    var envelope = ShaderMetadataAccess.ParseProgram(programs[program], failureContext: null);
                    Require(Convert.ToInt32(envelope.ProgramType) == Number(added, "m_GpuProgramType"),
                        "Nullable discard pixel envelope differs from its metadata.");
                    return envelope.Dxbc;
                }
                var original = Pixel(source.OriginalProgramIndex); var converted = Pixel(index);
                Require(stage.OriginalProgramSha256 == NativeVertexInputAbi.Hash(original) && stage.OutputProgramSha256 == NativeVertexInputAbi.Hash(converted),
                    "Nullable discard pixel bytes differ from their authenticated source/added hashes.");
                if (!DxbcDiscardedColorPass.IsUnconditionalDiscard(original) || !DxbcDiscardedColorPass.IsUnconditionalDiscard(converted)) return null;
                originalPrograms.Add(source.OriginalProgramIndex); selectedPrograms.Add(index);
            }
            return new PreviewNullableDiscardPassProof(passIndex, NativeVertexInputAbi.Hash(Get(pass, "m_State").WriteToByteArray(false)),
                originalPrograms, selectedPrograms, states);
        }

    }
}
