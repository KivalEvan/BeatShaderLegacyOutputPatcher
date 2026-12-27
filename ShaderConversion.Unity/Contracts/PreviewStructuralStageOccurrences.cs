using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal sealed class StructuralStageOccurrenceMap
        {
            internal ShaderConversionReport Report;
            internal Dictionary<Tuple<int, int, string>, int[]> Programs;

            internal int[] Expected(ShaderConversionReport report, int pass, string stage)
            {
                Require(ReferenceEquals(report, Report), "Structural occurrence map belongs to another report.");
                return Programs.TryGetValue(Tuple.Create(0, pass, stage), out var indices) ? indices : Array.Empty<int>();
            }
        }

        private sealed class StructuralRecordScope
        {
            internal AssetTypeValueField Pass;
            internal List<AssetTypeValueField> Records;
            internal Dictionary<long, string> Names;
        }

        private sealed class StructuralProgramIdentity
        {
            internal UnityProgram Envelope;
            internal string CodeSha256;
            internal uint Version;
        }

        private static StructuralStageOccurrenceMap ReadStructuralStageOccurrences(AssetTypeValueField tree,
            AssetsFileInstance assets, ShaderConversionReport report, byte[][] programs)
        {
            var proof = report.StructuralStageOccurrences;
            // Unknown optional formats grant no association authority. Existing readers
            // and their strict physical-record fallback remain responsible for them.
            if (proof == null || proof.FormatVersion != 1) return null;
            Require(proof.SourceUnityVersion == assets.file.Metadata.UnityVersion && proof.Stages != null
                && report.OriginalProgramCount > 0 && report.OutputProgramCount == programs.Length
                && report.StageConversions.Count == programs.Length - report.OriginalProgramCount
                && proof.Stages.Count == report.StageConversions.Count && proof.Stages.Count != 0,
                "Structural occurrences differ from the exact source version or complete stage report.");
            bool legacy = UsesLegacyKeywordSchema(tree);
            var schema = ReadSerializationSchema(tree);
            var scopes = new Dictionary<Tuple<int, int, string>, StructuralRecordScope>();
            var remaining = new HashSet<Tuple<int, int, string, int>>();
            var addedPrograms = new HashSet<int>();
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            for (int sub = 0; sub < subs.Count; sub++)
            {
                var passes = Items(subs[sub], "m_Passes");
                for (int pass = 0; pass < passes.Count; pass++)
                {
                    var names = Items(passes[pass], "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    {
                        if (!passes[pass].Children.Any(field => field.FieldName == stage)) continue;
                        var records = Items(Get(passes[pass], stage), "m_SubPrograms");
                        scopes.Add(Tuple.Create(sub, pass, stage), new StructuralRecordScope { Pass = passes[pass], Records = records, Names = names });
                        for (int record = 0; record < records.Count; record++)
                        {
                            int type = Number(records[record], "m_GpuProgramType");
                            if (type < 15 || type > 22 || !Keywords(records[record], names, legacy).Contains(SupportContract.Keyword)) continue;
                            int index = Number(records[record], "m_BlobIndex");
                            Require(index >= report.OriginalProgramCount && index < programs.Length && addedPrograms.Add(index),
                                "Structural occurrences have an absent or repeated added target program.");
                            remaining.Add(Tuple.Create(sub, pass, stage, record));
                        }
                    }
                }
            }
            Require(remaining.Count == proof.Stages.Count
                && addedPrograms.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.StageConversions.Count)),
                "Structural occurrences do not cover every added target record and program.");
            var cache = new Dictionary<int, StructuralProgramIdentity>();
            StructuralProgramIdentity Program(int index)
            {
                if (cache.TryGetValue(index, out var known)) return known;
                var envelope = ShaderMetadataAccess.ParseProgram(programs[index]);
                var code = envelope.Dxbc;
                Require(D3D11ProgramValidator.Validate(code).Success, "Structural occurrence executable is not completely understood.");
                var format = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcFormat", true);
                var sections = ((IEnumerable)InvokeProof(format, "ParseContainer", code)).Cast<object>();
                var section = sections.Single(value => (string)ProofMember(value, "Tag") == "SHDR" || (string)ProofMember(value, "Tag") == "SHEX");
                var bytes = (byte[])ProofMember(section, "Data");
                known = new StructuralProgramIdentity { Envelope = envelope, CodeSha256 = PreviewCameraCaptureArtifact.Hash(code),
                    Version = (uint)(bytes[0] | bytes[1] << 8 | bytes[2] << 16 | bytes[3] << 24) };
                cache.Add(index, known); return known;
            }
            var selected = new Dictionary<Tuple<int, int, string>, List<int>>();
            for (int position = 0; position < proof.Stages.Count; position++)
            {
                var occurrence = proof.Stages[position]; var conversion = report.StageConversions[position];
                Require(occurrence != null && conversion != null && occurrence.SubShaderIndex >= 0 && occurrence.PassIndex >= 0
                    && occurrence.OriginalProgramIndex >= 0 && occurrence.OriginalProgramIndex < report.OriginalProgramCount
                    && occurrence.AddedProgramIndex == report.OriginalProgramCount + position
                    && occurrence.OriginalProgramIndex == conversion.OriginalProgramIndex
                    && occurrence.Stage == conversion.Stage && occurrence.StereoInstancing == conversion.StereoInstancing,
                    "Structural occurrence differs from its exact stage/code append association.");
                string stage = occurrence.Stage == "Vertex" ? "progVertex" : occurrence.Stage == "Fragment" ? "progFragment"
                    : occurrence.Stage == "Geometry" ? "progGeometry" : null;
                var key = Tuple.Create(occurrence.SubShaderIndex, occurrence.PassIndex, stage);
                scopes.TryGetValue(key, out var scope);
                Require(stage != null && scope != null, "Structural occurrence has no exact authored stage.");
                Require(Number(scope.Pass, "m_Type") == 0 && occurrence.OriginalRecordIndex >= 0
                    && occurrence.OriginalRecordIndex < occurrence.AddedRecordIndex && occurrence.AddedRecordIndex < scope.Records.Count
                    && remaining.Remove(Tuple.Create(occurrence.SubShaderIndex, occurrence.PassIndex, stage, occurrence.AddedRecordIndex)),
                    "Structural occurrence has a missing, repeated or non-appended record.");
                var before = scope.Records[occurrence.OriginalRecordIndex]; var after = scope.Records[occurrence.AddedRecordIndex];
                Require(Number(before, "m_BlobIndex") == occurrence.OriginalProgramIndex
                    && Number(after, "m_BlobIndex") == occurrence.AddedProgramIndex
                    && !Keywords(before, scope.Names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(before, scope.Names, legacy).Contains("UNITY_SINGLE_PASS_STEREO") == occurrence.StereoInstancing
                    && AssociatedCameraSelectorsMatch(before, after, scope.Names, legacy, occurrence.StereoInstancing, true)
                    && PreviewCameraCaptureArtifact.Hash(before.WriteToByteArray(false)) == occurrence.OriginalRecordSha256
                    && PreviewCameraCaptureArtifact.Hash(after.WriteToByteArray(false)) == occurrence.AddedRecordSha256,
                    "Structural occurrence full source/added record identity or ordered selector scope differs.");
                var original = Program(occurrence.OriginalProgramIndex); var added = Program(occurrence.AddedProgramIndex);
                int kind = occurrence.Stage == "Vertex" ? 1 : occurrence.Stage == "Geometry" ? 2 : 0;
                uint token = conversion.VersionToken;
                int type = (token & 0xffff) == 0x40 ? (kind == 1 ? 15 : kind == 2 ? 19 : 17)
                    : (token & 0xffff) == 0x50 ? (kind == 1 ? 16 : kind == 2 ? 20 : 18) : -1;
                Require(type >= 0 && token >> 16 == kind && original.Version == token && added.Version == token
                    && Number(before, "m_GpuProgramType") == type && Number(after, "m_GpuProgramType") == type
                    && original.CodeSha256 == conversion.OriginalProgramSha256 && added.CodeSha256 == conversion.OutputProgramSha256,
                    "Structural occurrence executable, stage or model differs from its exact report.");
                ValidateAssociatedCameraEnvelope(original.Envelope, programs[occurrence.OriginalProgramIndex], before, scope.Names, legacy, schema);
                ValidateAssociatedCameraEnvelope(added.Envelope, programs[occurrence.AddedProgramIndex], after, scope.Names, legacy, schema);
                if (!occurrence.StereoInstancing) continue;
                if (!selected.TryGetValue(key, out var indices)) selected.Add(key, indices = new List<int>());
                indices.Add(occurrence.AddedProgramIndex);
            }
            Require(remaining.Count == 0, "Structural occurrence coverage is incomplete.");
            return new StructuralStageOccurrenceMap { Report = report, Programs = selected.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()) };
        }
    }
}
