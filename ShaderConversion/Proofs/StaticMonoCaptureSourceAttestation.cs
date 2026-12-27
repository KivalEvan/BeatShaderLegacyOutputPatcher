using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Compact shared source identity. The temporary stage evidence never survives preparation.
    internal sealed class StaticMonoCaptureSourceAttestation
    {
        internal readonly ShaderConversionReport Report;
        internal readonly string SourceShaderSha256;
        internal readonly int SourcePassIndex;
        internal readonly IReadOnlyList<StructuralShaderStageOccurrence> Occurrences;
        private readonly ShaderRuntimeRequirement[] requirements;
        private StaticMonoCaptureSourceAttestation(ShaderConversionReport report, string hash, int pass,
            IEnumerable<StructuralShaderStageOccurrence> occurrences)
        { Report = report; SourceShaderSha256 = hash; SourcePassIndex = pass;
            Occurrences = System.Array.AsReadOnly(occurrences.ToArray()); requirements = report.RuntimeRequirements.ToArray(); }
        internal void Validate(ShaderConversionReport report, string hash, int pass)
        {
            if (!ReferenceEquals(report, Report) || hash != SourceShaderSha256 || pass != SourcePassIndex
                || report.RuntimeRequirements.Count != requirements.Length)
                throw new System.IO.InvalidDataException("Static capture lost its complete original report/Shader/pass identity.");
            for (int index = 0; index < requirements.Length; index++)
                if (!ReferenceEquals(report.RuntimeRequirements[index], requirements[index]))
                    throw new System.IO.InvalidDataException("Static capture changed an original report requirement.");
        }
        internal static StaticMonoCaptureSourceAttestation Create(AssetTypeValueField converted, ShaderConversionReport sourceReport,
            string version, int sourcePass, Action<StaticMonoCaptureStageEvidence> inspect = null)
        {
            if (converted == null || sourceReport == null) throw new ArgumentNullException();
            byte[] before = converted.WriteToByteArray(false);
            try
            {
                var requirements = sourceReport.RuntimeRequirements;
                Require(sourceReport.ShaderName == Text(Field(converted, "m_ParsedForm"), "m_Name")
                    && requirements.Count(value => value.Kind == "NamedGrabPass" && value.SubShaderIndex == 0 && value.PassIndex == 0) == 1
                    && requirements.Count(value => value.Kind == "StaticMonoOriginalPassSelection" && value.SubShaderIndex == 0 && value.PassIndex == sourcePass) == 1,
                    "Static capture needs the exact original named-capture/static continuation report.");
                var subs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
                var passes = subs.Count == 1 ? Items(subs[0], "m_Passes") : null;
                Require(sourcePass == 1 && passes != null && passes.Count == 2 && Number(passes[0], "m_Type") == 2 && Number(passes[1], "m_Type") == 0,
                    "Static capture needs one initial programless capture and one unchanged ordinary continuation.");
                var pass = passes[sourcePass];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                string Name(long index) => names[index];
                var schema = ShaderSerializationSchema.Read(converted);
                var programs = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true).TargetPrograms;
                Require(programs.Count == sourceReport.OutputProgramCount && sourceReport.OriginalProgramCount > 0
                    && sourceReport.OriginalProgramCount < programs.Count,
                    "Static capture program counts differ from the original report.");
                var envelopes = programs.Select(UnityProgram.Parse).ToArray();
                var programHashes = envelopes.Select(envelope => Hash(envelope.Dxbc)).ToArray();
                var originalIndices = new HashSet<int>(); var addedIndices = new HashSet<int>();
                var occurrences = new List<StructuralShaderStageOccurrence>();
                foreach (bool vertex in new[] { true, false })
                {
                    var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                    var indices = records.Select((record, index) => new { record, index }).ToDictionary(value => value.record, value => value.index);
                    var original = records.Where(record => Number(record, "m_BlobIndex") < sourceReport.OriginalProgramCount).ToArray();
                    var added = records.Where(record => Number(record, "m_BlobIndex") >= sourceReport.OriginalProgramCount).ToArray();
                    Require(original.Length > 0 && added.Length == original.Length,
                        "Static capture requires the complete one-to-one original/appended static stage family.");
                    foreach (var record in original)
                    {
                        int index = checked((int)Number(record, "m_BlobIndex"));
                        Require(index >= 0 && index < sourceReport.OriginalProgramCount && originalIndices.Add(index),
                            "Static capture original program association is ambiguous.");
                        var envelope = ReadEnvelope(record, index, false);
                        var candidates = added.Where(candidate =>
                        {
                            int at = checked((int)Number(candidate, "m_BlobIndex"));
                            if (at < sourceReport.OriginalProgramCount || at >= programs.Count) return false;
                            var generated = envelopes[at];
                            return generated.ProgramType == envelope.ProgramType && generated.LocalKeywords.SequenceEqual(envelope.LocalKeywords)
                                && generated.Keywords.Where(keyword => keyword != "STEREO_INSTANCING_ON" && keyword != "ASSET_PIPELINE_COMPATIBILITY")
                                    .SequenceEqual(envelope.Keywords)
                                && sourceReport.StageConversions.Any(conversion => conversion.OriginalProgramIndex == index
                                    && conversion.Stage == (vertex ? "Vertex" : "Fragment") && conversion.StereoInstancing
                                    && conversion.OriginalProgramSha256 == programHashes[index] && conversion.OutputProgramSha256 == programHashes[at]);
                        }).ToArray();
                        Require(candidates.Length == 1, "Static capture stage has no unique report-bound appended occurrence.");
                        var candidate = candidates[0]; int addedIndex = checked((int)Number(candidate, "m_BlobIndex"));
                        Require(addedIndices.Add(addedIndex), "Static capture appended program association is ambiguous.");
                        var generatedEnvelope = ReadEnvelope(candidate, addedIndex, true);
                        var occurrence = new StructuralShaderStageOccurrence(0, sourcePass, vertex ? "Vertex" : "Fragment", true,
                            index, addedIndex, indices[record], indices[candidate], record.WriteToByteArray(false), candidate.WriteToByteArray(false),
                            System.Array.Empty<RuntimeBufferPlan>());
                        inspect?.Invoke(new StaticMonoCaptureStageEvidence(occurrence, record, candidate, envelope, generatedEnvelope, Name));
                        occurrences.Add(occurrence);
                    }
                    UnityProgram ReadEnvelope(AssetTypeValueField record, int index, bool generated)
                    {
                        var envelope = envelopes[index];
                        string keywordField = schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices";
                        var local = schema.HasLocalKeywordArrays ? Items(record, "m_LocalKeywordIndices").Select(Number).Select(Name) : Enumerable.Empty<string>();
                        Require(schema.SupportsEnvelope(envelope.Version)
                            && (Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) || Number(record, "m_GpuProgramType") == (vertex ? 16 : 18))
                            && Number(record, "m_ShaderHardwareTier") >= 1 && Number(record, "m_ShaderHardwareTier") <= 3
                            && envelope.ProgramType == Number(record, "m_GpuProgramType")
                            && envelope.Keywords.SequenceEqual(Items(record, keywordField).Select(Number).Select(Name))
                            && envelope.LocalKeywords.SequenceEqual(local)
                            && envelope.Keywords.Contains("ASSET_PIPELINE_COMPATIBILITY") == generated
                            && envelope.Keywords.Contains("STEREO_INSTANCING_ON") == generated,
                            "Static capture metadata/envelope stage selector identity changed.");
                        RequirePreserved(envelope.Encode().SequenceEqual(programs[index]) && UnityBindings.Rewrite(envelope, record, Name,
                            new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings),
                            "Static capture source/appended envelope or bindings do not round-trip.");
                        var valid = D3D11ProgramValidator.Validate(envelope.Dxbc);
                        Require(valid.Success, "Static capture source/appended DXBC validation failed: " + string.Join("; ", valid.Diagnostics));
                        return envelope;
                    }
                }
                Require(originalIndices.Count == sourceReport.OriginalProgramCount && addedIndices.Count == programs.Count - sourceReport.OriginalProgramCount
                    && sourceReport.StageConversions.Count == addedIndices.Count,
                    "Static capture does not cover every exact original/appended source occurrence and resource requirement.");
                RequirePreserved(before.SequenceEqual(converted.WriteToByteArray(false)), "Static capture attestation changed its source Shader.");
                return new StaticMonoCaptureSourceAttestation(sourceReport, Hash(before), sourcePass, occurrences);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }
        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))); }
    }
    internal sealed class StaticMonoCaptureStageEvidence
    {
        internal readonly StructuralShaderStageOccurrence Occurrence;
        internal readonly AssetTypeValueField OriginalRecord, AddedRecord;
        internal readonly UnityProgram OriginalProgram, AddedProgram;
        internal readonly Func<long, string> Name;
        internal StaticMonoCaptureStageEvidence(StructuralShaderStageOccurrence occurrence, AssetTypeValueField original,
            AssetTypeValueField added, UnityProgram originalProgram, UnityProgram addedProgram, Func<long, string> name)
        { Occurrence = occurrence; OriginalRecord = original; AddedRecord = added; OriginalProgram = originalProgram; AddedProgram = addedProgram; Name = name; }
    }
}
