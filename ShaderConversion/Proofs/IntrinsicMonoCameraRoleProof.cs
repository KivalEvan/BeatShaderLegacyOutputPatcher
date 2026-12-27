using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>An intrinsic MONO replay and separate camera-only projection; it grants no native admission.</summary>
    /// <remarks>The complete original report and original Shader remain unchanged. The original caster, dependencies,
    /// fallback and historical native inputs remain unfulfilled. Runtime selection, input and no-shadow-demand guards
    /// must independently qualify the separate camera role.</remarks>
    public sealed class IntrinsicMonoCameraRoleProof
    {
        /// <summary>One complete original/added occurrence authenticated by deterministic intrinsic replay.</summary>
        public sealed class Occurrence
        {
            internal Occurrence(int pass, string stage, int original, int added, int oldRecord, int newRecord,
                AssetTypeValueField before, AssetTypeValueField after, string[] globals, string[] locals,
                byte[] oldProgram, byte[] newProgram)
            {
                PassIndex = pass; Stage = stage; OriginalProgramIndex = original; AddedProgramIndex = added;
                OriginalRecordIndex = oldRecord; AddedRecordIndex = newRecord;
                HardwareTier = Number(before, "m_ShaderHardwareTier"); GpuProgramType = Number(before, "m_GpuProgramType");
                OriginalRecordSha256 = Hash(before.WriteToByteArray(false)); AddedRecordSha256 = Hash(after.WriteToByteArray(false));
                OriginalEnvelopeSha256 = Hash(oldProgram); AddedEnvelopeSha256 = Hash(newProgram);
                OriginalProgramSha256 = Hash(UnityProgram.Parse(oldProgram).Dxbc); AddedProgramSha256 = Hash(UnityProgram.Parse(newProgram).Dxbc);
                GlobalKeywords = System.Array.AsReadOnly(globals); LocalKeywords = System.Array.AsReadOnly(locals);
            }
            /// <summary>Zero-based pass index in the original subshader, before any private pass projection.</summary>
            public int PassIndex { get; }
            /// <summary>Shader stage shared by the original and appended records.</summary>
            public string Stage { get; }
            /// <summary>Zero-based index of the source envelope in the original D3D11 program table.</summary>
            public int OriginalProgramIndex { get; }
            /// <summary>Zero-based index of the appended envelope in the converted D3D11 program table.</summary>
            public int AddedProgramIndex { get; }
            /// <summary>Zero-based index of the original record within its source pass and stage.</summary>
            public int OriginalRecordIndex { get; }
            /// <summary>Zero-based index of the appended record within the converted pass and stage.</summary>
            public int AddedRecordIndex { get; }
            /// <summary>Serialized Unity hardware tier of the original record.</summary>
            public long HardwareTier { get; }
            /// <summary>Serialized Unity GPU program type of the original record.</summary>
            public long GpuProgramType { get; }
            /// <summary>SHA-256 of the complete original stage metadata record.</summary>
            public string OriginalRecordSha256 { get; }
            /// <summary>SHA-256 of the complete appended stage metadata record.</summary>
            public string AddedRecordSha256 { get; }
            /// <summary>SHA-256 of the full original Unity program envelope, including its binding metadata.</summary>
            public string OriginalEnvelopeSha256 { get; }
            /// <summary>SHA-256 of the full appended Unity program envelope, including its binding metadata.</summary>
            public string AddedEnvelopeSha256 { get; }
            /// <summary>SHA-256 of the original DXBC extracted from its Unity program envelope.</summary>
            public string OriginalProgramSha256 { get; }
            /// <summary>SHA-256 of the appended DXBC extracted from its Unity program envelope.</summary>
            public string AddedProgramSha256 { get; }
            /// <summary>Global keyword names on the appended record in stored order, including any compatibility and stereo selectors.</summary>
            public IReadOnlyList<string> GlobalKeywords { get; }
            /// <summary>Local keyword names on the appended record, in the same order as the matched original record.</summary>
            public IReadOnlyList<string> LocalKeywords { get; }
        }

        private readonly AssetTypeValueField projected;
        private IntrinsicMonoCameraRoleProof(AssetTypeValueField source, AssetTypeValueField projected, ShaderConversionReport report,
            OriginalAuthoredSubshaderSelectionData authored, string reconstructed, Occurrence[] occurrences)
        {
            this.projected = projected; Report = report; AuthoredSelection = authored;
            SourceShaderSha256 = Hash(source.WriteToByteArray(false)); PrivateShaderSha256 = Hash(projected.WriteToByteArray(false));
            ReconstructedIntrinsicSourceSha256 = reconstructed; NativeShaderName = Text(Field(projected, "m_ParsedForm"), "m_Name");
            Occurrences = System.Array.AsReadOnly(occurrences);
            HeldRequirements = System.Array.AsReadOnly(report.RuntimeRequirements.Where(requirement => requirement.PassIndex == 1).ToArray());
        }
        /// <summary>Conversion report whose full stage and runtime obligations were verified by replay.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Authored-primary witness for the source passes, fallback and dependencies.</summary>
        public OriginalAuthoredSubshaderSelectionData AuthoredSelection { get; }
        /// <summary>SHA-256 of the complete converted Shader supplied for replay.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the private camera-only Shader tree after projection.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Historical compressed source witness, not a reconstructed compression identity.</summary>
        public string ReportedOriginalShaderSha256 => AuthoredSelection.SourceShaderSha256;
        /// <summary>SHA-256 of the reconstructed Shader used to reproduce the intrinsic conversion.</summary>
        public string ReconstructedIntrinsicSourceSha256 { get; }
        /// <summary>Shader name serialized into the private projection.</summary>
        public string NativeShaderName { get; }
        /// <summary>Authenticated original and appended stage occurrences from the full two-pass source replay.</summary>
        public IReadOnlyList<Occurrence> Occurrences { get; }
        /// <summary>Original second-pass requirements retained outside the private camera role.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> HeldRequirements { get; }
        /// <summary>Always false. The consumer must qualify native execution and the absence of shadow demand.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns an independent mutable copy of the private camera projection.</summary>
        public AssetTypeValueField CopyPrivateTree() => projected.Clone();

        /// <summary>Replays the existing intrinsic two-pass MONO converter and retains its complete primary camera family.</summary>
        /// <remarks>Requires actual SPI for rendering. It does not reinterpret MONO as SPS or create a generic MonoToSpi descriptor.</remarks>
        public static IntrinsicMonoCameraRoleProof CreateTwoPass(AssetTypeValueField converted, ShaderConversionReport report, string version)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                Require(report.MonoToSpi == null && report.StructuralStageOccurrences == null
                    && report.RuntimeRequirements.Count(requirement => requirement.Kind == "OriginalStereoModeSelection"
                        && requirement.StereoModeSelection == null) == 1
                    && report.RuntimeRequirements.Count(requirement => requirement.Kind == "TwoPassViewerNativeBinding") == 1,
                    "Intrinsic camera role requires its genuine two-pass MONO report, not another source lineage");
                var source = converted.Clone(); var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer && schema.EntrySize == 12 && schema.HasLocalKeywordArrays,
                    "Intrinsic two-pass camera requires its complete original editor schema");
                var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
                RequirePreserved(report.OriginalProgramCount == 16 && report.OutputProgramCount == 32 && programs.Length == 32
                    && report.StageConversions.Count == 16, "Intrinsic two-pass camera has incomplete source/added coverage");
                var own = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
                RequirePreserved(own.Length == 1 && own[0].AuthoredSubshaderSelection != null,
                    "Intrinsic two-pass camera needs its complete authored-primary/caster/fallback witness");
                var authored = own[0].AuthoredSubshaderSelection; string history = authored.SourceShaderSha256;
                RequirePreserved(history?.Length == 64 && history.All(Uri.IsHexDigit) && !string.IsNullOrEmpty(authored.TagName)
                    && own[0].BindingName == authored.TagName && own[0].SubShaderIndex == 0 && own[0].PassIndex == 0
                    && authored.AuthoredSubshaderCount == 1 && authored.AuthoredPasses.Count == 2 && authored.TagValues.Count == 1,
                    "Intrinsic two-pass authored source witness is incomplete");
                var normalized = source.Clone(); var form = Field(normalized, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
                RequirePreserved(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2
                    && Hash(Field(normalized, "m_Dependencies").WriteToByteArray(false)) == authored.DependenciesSha256
                    && Items(normalized, "m_Dependencies").Count == authored.DependencyRootCount
                    && Hash(Field(form, "m_Dependencies").WriteToByteArray(false)) == authored.ParsedDependenciesSha256
                    && Text(form, "m_FallbackName") == authored.FallbackName
                    && Field(form, "m_DisableNoSubshadersMessage").AsBool == authored.DisableNoSubshadersMessage,
                    "Intrinsic two-pass camera changed source scope, dependencies, fallback or warnings");
                var tags = Items(Field(subs[0], "m_Tags"), "tags");
                RequirePreserved(authored.TagValues[0] == "0:" + history
                    && tags.Count(tag => Text(tag, "first").Equals(authored.TagName, StringComparison.OrdinalIgnoreCase)) == 1
                    && tags.Count(tag => Text(tag, "first") == authored.TagName && Text(tag, "second") == authored.TagValues[0]) == 1,
                    "Intrinsic two-pass camera lost its exact authored-primary tag");
                ReplaceArray(Array(Field(Field(subs[0], "m_Tags"), "tags")), tags.Where(tag => Text(tag, "first") != authored.TagName).ToList());
                var intrinsic = normalized.Clone(); var passes = Items(Items(Field(intrinsic, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                for (int at = 0; at < passes.Count; at++)
                {
                    var pass = passes[at]; var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    var markers = names.Where(pair => pair.Value == "ASSET_PIPELINE_COMPATIBILITY").ToArray();
                    RequirePreserved(markers.Length == 1, "Intrinsic two-pass source has no unique appended name boundary");
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                        ReplaceArray(Array(Field(Field(pass, stage), "m_SubPrograms")), Items(Field(pass, stage), "m_SubPrograms")
                            .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                    ReplaceArray(Array(Field(pass, "m_NameIndices")), Items(pass, "m_NameIndices").Where(pair => Number(pair, "second") < markers[0].Key).ToList());
                    var witness = authored.AuthoredPasses[at];
                    RequirePreserved(witness.SubShaderIndex == 0 && witness.PassIndex == at && witness.SerializedType == 0
                        && witness.UseName == "" && witness.TextureName == ""
                        && witness.StoredStages.SequenceEqual(new[] { "progVertex", "progFragment" })
                        && string.Equals(witness.LightMode, at == 0 ? "ForwardBase" : "ShadowCaster", StringComparison.OrdinalIgnoreCase)
                        && Hash(pass.WriteToByteArray(false)) == witness.SourcePassSha256,
                        "Intrinsic two-pass complete original pass differs from its source witness");
                }
                ShaderProgramLayout.Read(intrinsic, schema.EntrySize, version, true).Write(programs.Take(16).ToArray());
                string reconstructed = Hash(intrinsic.WriteToByteArray(false)); var replayTree = intrinsic.Clone();
                var replay = MonoToSpiTwoPassRule.PrepareIntrinsic(replayTree, version, false);
                RequirePreserved(replay.OriginalPrograms.Count == 16 && replay.OutputPrograms.Count == 32
                    && replay.OutputPrograms.Select((bytes, index) => bytes.SequenceEqual(programs[index])).All(same => same)
                    && replayTree.WriteToByteArray(false).SequenceEqual(normalized.WriteToByteArray(false)),
                    "Intrinsic two-pass complete executable/envelope/selector/metadata/header replay differs");
                RequirePreserved(replay.Report.StageConversions.Count == report.StageConversions.Count
                    && replay.Report.StageConversions.Zip(report.StageConversions, SameStage).All(same => same)
                    && replay.Report.RuntimeBufferPlans.Count == report.RuntimeBufferPlans.Count
                    && replay.Report.RuntimeBufferPlans.Zip(report.RuntimeBufferPlans,
                        (left, right) => new RuntimeBufferPlanSchema(left).Equals(new RuntimeBufferPlanSchema(right))).All(same => same),
                    "Intrinsic two-pass stage evidence or complete alias ABI differs from its replay");
                var requirements = report.RuntimeRequirements.Where(requirement => requirement.Kind != "OriginalAuthoredSubshaderSelection").ToArray();
                RequirePreserved(requirements.Length == replay.Report.RuntimeRequirements.Count
                    && requirements.Zip(replay.Report.RuntimeRequirements, (actual, expected) => actual.Kind == expected.Kind
                        && actual.BindingName == expected.BindingName && actual.Detail == expected.Detail
                        && actual.SubShaderIndex == expected.SubShaderIndex && actual.PassIndex == expected.PassIndex
                        && actual.NativeBuffer == null && actual.NativeTexture == null && actual.AuthoredSubshaderSelection == null
                        && actual.StereoModeSelection == null).All(same => same),
                    "Intrinsic two-pass complete original obligation set differs from its exact replay");
                var occurrences = new List<Occurrence>(); var originals = new HashSet<int>(); var added = new HashSet<int>();
                var sourcePasses = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                for (int pass = 0; pass < sourcePasses.Count; pass++)
                {
                    var names = Items(sourcePasses[pass], "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    string[] Keys(AssetTypeValueField record, string field) => Items(record, field).Select(Number).Select(index => names[index]).ToArray();
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                    {
                        var records = Items(Field(sourcePasses[pass], stage), "m_SubPrograms");
                        for (int index = 0; index < records.Count; index++)
                        {
                            int output = checked((int)Number(records[index], "m_BlobIndex")); if (output < 16) continue;
                            var globals = Keys(records[index], "m_GlobalKeywordIndices"); var locals = Keys(records[index], "m_LocalKeywordIndices");
                            var peers = records.Select((record, at) => new { record, at }).Where(item => Number(item.record, "m_BlobIndex") < 16
                                && Number(item.record, "m_ShaderHardwareTier") == Number(records[index], "m_ShaderHardwareTier")
                                && Number(item.record, "m_GpuProgramType") == Number(records[index], "m_GpuProgramType")
                                && Keys(item.record, "m_GlobalKeywordIndices").OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(globals
                                    .Where(key => key != "ASSET_PIPELINE_COMPATIBILITY" && key != "STEREO_INSTANCING_ON").OrderBy(key => key, StringComparer.Ordinal))
                                && Keys(item.record, "m_LocalKeywordIndices").SequenceEqual(locals)).ToArray();
                            RequirePreserved(peers.Length == 1, "Intrinsic two-pass added occurrence has no unique exact original selector/tier owner");
                            int original = checked((int)Number(peers[0].record, "m_BlobIndex"));
                            RequirePreserved(originals.Add(original) && added.Add(output), "Intrinsic two-pass occurrence association is ambiguous");
                            occurrences.Add(new Occurrence(pass, stage == "progVertex" ? "Vertex" : "Fragment", original, output,
                                peers[0].at, index, peers[0].record, records[index], globals, locals, programs[original], programs[output]));
                        }
                    }
                }
                RequirePreserved(originals.SetEquals(Enumerable.Range(0, 16)) && added.SetEquals(Enumerable.Range(16, 16)),
                    "Intrinsic two-pass replay does not cover every original and added stage occurrence");
                var projected = source.Clone(); var privateForm = Field(projected, "m_ParsedForm");
                var primary = Items(privateForm, "m_SubShaders")[0];
                ReplaceArray(Array(Field(primary, "m_Passes")), new List<AssetTypeValueField> { Items(primary, "m_Passes")[0] });
                string privateName = "Hidden/ShaderConversion/IntrinsicMonoCamera/" + Hash(source.WriteToByteArray(false));
                Field(projected, "m_Name").AsString = privateName; Field(privateForm, "m_Name").AsString = privateName;
                Field(privateForm, "m_FallbackName").AsString = "";
                ReplaceArray(Array(Field(projected, "m_Dependencies")), new List<AssetTypeValueField>());
                ReplaceArray(Array(Field(privateForm, "m_Dependencies")), new List<AssetTypeValueField>());
                var privatePrograms = ShaderProgramLayout.Read(projected, schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(privatePrograms.Count == programs.Length && privatePrograms
                    .Select((bytes, index) => bytes.SequenceEqual(programs[index])).All(same => same),
                    "Intrinsic camera projection changed a preserved original or added executable");
                return new IntrinsicMonoCameraRoleProof(source, projected, report, authored, reconstructed, occurrences.ToArray());
            }
            catch (UnsupportedShaderException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (ShaderValidationException failure) { throw new System.IO.InvalidDataException(failure.Message, failure); }
        }

        private static bool SameStage(StageConversionReport left, StageConversionReport right)
            => left != null && right != null && left.Stage == right.Stage && left.VersionToken == right.VersionToken
                && left.StereoInstancing == right.StereoInstancing && left.OriginalInstructionCount == right.OriginalInstructionCount
                && left.UnchangedOriginalInstructionCount == right.UnchangedOriginalInstructionCount
                && left.InsertedInstructionCount == right.InsertedInstructionCount && left.EyeInputRegister == right.EyeInputRegister
                && left.EyeOutputRegister == right.EyeOutputRegister && left.EyeReadCount == right.EyeReadCount
                && left.IdentityScaleOffsetReadCount == right.IdentityScaleOffsetReadCount && left.StereoTextureSampleCount == right.StereoTextureSampleCount
                && left.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer == right.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
                && left.UsesFragmentDiscard == right.UsesFragmentDiscard && left.WritesFragmentDepth == right.WritesFragmentDepth
                && left.OriginalProgramIndex == right.OriginalProgramIndex && left.OriginalProgramSha256 == right.OriginalProgramSha256
                && left.OutputProgramSha256 == right.OutputProgramSha256
                && left.ChangedOriginalInstructionOffsets.SequenceEqual(right.ChangedOriginalInstructionOffsets)
                && left.OriginalBufferViewReads == null && right.OriginalBufferViewReads == null
                && left.OriginalInputs != null && right.OriginalInputs != null && left.OriginalInputs.Count == right.OriginalInputs.Count
                && left.OriginalInputs.Zip(right.OriginalInputs, (a, b) => a.Semantic == b.Semantic && a.SemanticIndex == b.SemanticIndex
                    && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Register == b.Register
                    && a.SignatureMask == b.SignatureMask && a.UsedMask == b.UsedMask && a.DeclaredMask == b.DeclaredMask
                    && a.ConsumedMask == b.ConsumedMask).All(same => same);

        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
