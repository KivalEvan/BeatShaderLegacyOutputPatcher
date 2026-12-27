using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    /// <summary>A separate SPI ForwardBase carrier containing only explicitly verified original non-instanced stage pairs.</summary>
    /// <remarks>The source archive and its reports remain unchanged. This artifact supplies no native renderer, camera, or resource owner.</remarks>
    public sealed class PreviewParticleForwardCohortArtifact
    {
        internal const string ForwardTag = "ShaderConversionParticleForward";
        private readonly byte[] archive;

        private PreviewParticleForwardCohortArtifact(OriginalPrivateShaderProjection projection, int sourcePass,
            (int Vertex, int Fragment)[] originalPairs, (int Vertex, int Fragment)[] privatePairs)
        {
            archive = projection.Bytes;
            PrivateShaderPathId = projection.PrivateId;
            SourcePass = sourcePass;
            OriginalProgramPairs = Array.AsReadOnly(originalPairs);
            PrivateProgramPairs = Array.AsReadOnly(privatePairs);
        }

        /// <summary>Original authored ForwardBase ordinal. The private shader has only pass zero.</summary>
        public int SourcePass { get; }
        /// <summary>Proof-backed linked stage indices in the original program table.</summary>
        public IReadOnlyList<(int Vertex, int Fragment)> OriginalProgramPairs { get; }
        /// <summary>Corresponding linked stage indices in the compact private table, in the same order.</summary>
        public IReadOnlyList<(int Vertex, int Fragment)> PrivateProgramPairs { get; }
        /// <summary>The appended private Shader's object identity. No Material is reassigned.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>Compact derivative archive length without allocating a copy.</summary>
        public int ArchiveByteLength => archive.Length;
        /// <summary>Always false. The consumer must separately qualify actual Material selection and particle input delivery.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Copies the isolated derivative archive. It still contains the intact original Shader and is not a native-load recipe.</summary>
        public byte[] CopyBytes() => (byte[])archive.Clone();

        /// <summary>Projects immutable, linked source pairs from a shader with an authenticated unused-capture receipt.</summary>
        public static PreviewParticleForwardCohortArtifact Create(OriginalSelectedPrefabPreviewPlan source,
            ShaderConversionReport report, IEnumerable<(int Vertex, int Fragment)> pairs, CancellationToken cancellation = default)
            => CreateCore(source, report, pairs, false, cancellation);

        /// <summary>Proves a private particle carrier with the URP 17.3 stereo bank, retaining its experimental pass tag.</summary>
        /// <remarks>This does not bind legacy camera or material inputs, select a native pass, or admit a renderer.</remarks>
        public static PreviewParticleForwardCohortArtifact CreateWithStockStereoBank(OriginalSelectedPrefabPreviewPlan source,
            ShaderConversionReport report, IEnumerable<(int Vertex, int Fragment)> pairs, CancellationToken cancellation = default)
            => CreateCore(source, report, pairs, true, cancellation);

        private static PreviewParticleForwardCohortArtifact CreateCore(OriginalSelectedPrefabPreviewPlan source,
            ShaderConversionReport report, IEnumerable<(int Vertex, int Fragment)> pairs, bool stockStereo, CancellationToken cancellation)
        {
            if (source == null || report == null || pairs == null) throw new ArgumentNullException();
            cancellation.ThrowIfCancellationRequested();
            var omission = source.CaptureScope?.FindOmission(report)
                ?? throw new NotSupportedException("An exact selected graph must first prove its authored capture unused.");
            var members = source.Data.Files.Where(member => member.Name == report.SerializedFile
                && member.Objects.TryGetValue(report.ShaderPathId, out var type) && type == 48).ToArray();
            Require(members.Length == 1, "Particle ForwardBase has no exact retained Shader occurrence.");
            var archive = members[0].Role == ShaderConversion.Experimental.OriginalDependencies.OriginalArchiveRole.Consumer
                ? source.Data.ConsumerBytes : source.Data.SharedBytes;
            var projection = Prepare(archive, omission, pairs, cancellation, null, out int sourcePass,
                out var sourcePairs, out var privatePairs, stockStereo);
            return new PreviewParticleForwardCohortArtifact(projection, sourcePass, sourcePairs, privatePairs);
        }

        internal static OriginalPrivateShaderProjection Prepare(PreparationArchive archive, PreviewCameraCaptureOmission omission,
            IEnumerable<(int Vertex, int Fragment)> pairs, CancellationToken cancellation, OriginalPrivateShaderProjection.ArchiveBatch batch,
            out int sourcePass, out (int Vertex, int Fragment)[] sourcePairs, out (int Vertex, int Fragment)[] privatePairs,
            bool stockStereo = false, bool nativeTransparent = false)
        {
            cancellation.ThrowIfCancellationRequested();
            var report = omission.Report;
            int provedLinkCount = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource?.Plan.Stage == 1)
                .Sum(requirement => requirement.OriginalSpiSource.LinkedOriginalProgramIndices.Count);
            var sorted = pairs.Take(checked(provedLinkCount + 1)).OrderBy(pair => pair.Vertex).ThenBy(pair => pair.Fragment).ToArray();
            Require(sorted.Length > 0 && sorted.Length <= provedLinkCount && sorted.Distinct().Count() == sorted.Length,
                "Particle ForwardBase needs a nonempty distinct pair set within the original report's link inventory.");
            int pass = -1;
            (int Vertex, int Fragment)[] remapped = null;
            var projection = OriginalPrivateShaderProjection.Create(archive, report, (tree, version, bigEndian) =>
            {
                Require(!bigEndian && PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)) == omission.SourceShaderSha256,
                    "Particle ForwardBase source differs from its exact capture-omission receipt.");
                return ProjectParticleForwardCohort(tree, report, version, sorted, cancellation, out pass, out remapped, stockStereo, nativeTransparent);
            }, batch: batch);
            cancellation.ThrowIfCancellationRequested();
            sourcePass = pass; sourcePairs = sorted; privatePairs = remapped;
            return projection;
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static AssetTypeValueField ProjectParticleForwardCohort(AssetTypeValueField original, ShaderConversionReport report,
            string version, (int Vertex, int Fragment)[] pairs, CancellationToken token, out int sourcePass,
            out (int Vertex, int Fragment)[] remappedPairs, bool stockStereo = false, bool nativeTransparent = false)
        {
            var schema = ReadSerializationSchema(original);
            var pass = ReadParticleForwardPass(original, schema.IsPlayer, out int ordinal);
            sourcePass = ordinal;
            Require(pass.Children.Where(stage => stage.FieldName.StartsWith("prog", StringComparison.Ordinal)
                && stage.FieldName != "progVertex" && stage.FieldName != "progFragment")
                .All(stage => Items(stage, "m_SubPrograms").Count == 0), "Particle ForwardBase has other executable stages.");
            bool legacy = UsesLegacyKeywordSchema(original);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var programs = ReadFlatSpiCapturePrograms(original, schema.EntrySize);
            var requirements = report.RuntimeRequirements.Where(r => r.OriginalSpiSource != null).ToArray();
            Require(report.OriginalProgramCount > 0 && programs.Length == report.OutputProgramCount
                && requirements.Length == programs.Length - report.OriginalProgramCount
                && requirements.Length == report.StageConversions.Count, "Particle ForwardBase has no complete original program association.");
            var bySource = requirements.Select((req, index) => (req, index)).Where(entry => entry.req.SubShaderIndex == 0
                && entry.req.PassIndex == ordinal).ToDictionary(entry => entry.req.OriginalSpiSource.OriginalProgramIndex);

            var vRecords = Items(Get(pass, "progVertex"), "m_SubPrograms");
            var fRecords = Items(Get(pass, "progFragment"), "m_SubPrograms");
            var stages = new Dictionary<int, (OriginalSpiSourceData Source, AssetTypeValueField Record, byte[] Code, byte[] Envelope)>();
            foreach (var requested in pairs.SelectMany(pair => new[] { (Index: pair.Vertex, Stage: 1), (Index: pair.Fragment, Stage: 0) }).Distinct())
            {
                token.ThrowIfCancellationRequested();
                Require(bySource.TryGetValue(requested.Index, out var entry), "Selected particle program has no exact original ForwardBase occurrence.");
                var source = entry.req.OriginalSpiSource;
                Require(source.Plan.Stage == requested.Stage && source.Plan.Stereo && !source.Plan.BaseBuffer.HasValue
                    && !source.Plan.StructuredBufferRegister.HasValue && source.Plan.StructuredBufferByteStride == 0
                    && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                    && source.StaticFirstEye == null && source.CameraPosition == null && source.LayerParityRepair == null
                    && source.ArrayBoundsRepair == null && source.ConstantCarrier == null && source.UniformClippedExit == null
                    && source.NativeFreeVaryingPair == null && source.OriginalBufferViewReads.Count == 0,
                    "Selected particle program needs an instance producer or other unqualified derivative service.");
                int added = report.OriginalProgramCount + entry.index;
                var records = requested.Stage == 1 ? vRecords : fRecords;
                var sourceRecords = records.Where(record => Number(record, "m_BlobIndex") == requested.Index).ToArray();
                var appended = records.Where(record => Number(record, "m_BlobIndex") == added).ToArray();
                Require(requested.Index >= 0 && requested.Index < report.OriginalProgramCount && sourceRecords.Length == 1 && appended.Length == 1
                    && MatchesFlatSpiCaptureRecord(sourceRecords[0], appended[0], names, legacy, source),
                    "Particle ForwardBase does not have one metadata-identical appended occurrence.");
                var keys = Keywords(sourceRecords[0], names, legacy);
                Require(keys.Contains("STEREO_INSTANCING_ON") && !keys.Any(key => IsObjectInstancingSelector(key)
                    || key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON"),
                    "Selected particle program is not the genuine nonprocedural SPI selector.");
                var dxbc = ValidateFlatSpiCaptureProgram(programs, sourceRecords[0], added, source, names, legacy);
                var replay = D3D11Original2021Source.Preserve(dxbc, source.Plan);
                Require(replay.Success && replay.Program.SequenceEqual(dxbc), "Particle ForwardBase failed exact DXBC source replay.");
                stages.Add(requested.Index, (source, appended[0], dxbc, programs[added]));
            }
            var linked = new HashSet<(int Vertex, int Fragment)>(pairs);
            foreach (var v in stages.Where(stage => stage.Value.Source.Plan.Stage == 1))
            {
                token.ThrowIfCancellationRequested();
                foreach (var f in stages.Where(stage => stage.Value.Source.Plan.Stage == 0))
                {
                    bool associated = v.Value.Source.LinkedOriginalProgramIndices.Contains(f.Key)
                        && f.Value.Source.LinkedOriginalProgramIndices.Contains(v.Key);
                    Require(associated == linked.Contains((v.Key, f.Key)), "Particle ForwardBase selection changes the complete reciprocal link set.");
                    if (associated)
                        Require(D3D11Original2021Source.ValidateLink(v.Value.Code, v.Value.Source.Plan, f.Value.Code, f.Value.Source.Plan).Success,
                            "Particle ForwardBase selected vertex/fragment pair failed exact executable link replay.");
                }
            }

            var derivative = original.Clone();
            var targetForm = Get(derivative, "m_ParsedForm");
            var targetSub = Items(targetForm, "m_SubShaders")[0];
            var targetPass = Items(targetSub, "m_Passes")[ordinal];
            var envelopes = new List<byte[]>();
            var newIndices = new Dictionary<int, int>();
            foreach (var stage in new[] { "progVertex", "progFragment" })
            {
                int kind = stage == "progVertex" ? 1 : 0;
                var selected = new List<AssetTypeValueField>();
                foreach (var item in stages.Where(item => item.Value.Source.Plan.Stage == kind).OrderBy(item => item.Key))
                {
                    var record = item.Value.Record.Clone();
                    Get(record, "m_BlobIndex").AsInt = envelopes.Count;
                    newIndices.Add(item.Key, envelopes.Count);
                    envelopes.Add(item.Value.Envelope);
                    selected.Add(record);
                }
                SetParticleArray(Get(Get(targetPass, stage), "m_SubPrograms"), selected);
            }
            Get(targetPass, "m_HasInstancingVariant").AsBool = false;
            Get(targetPass, "m_HasProceduralInstancingVariant").AsBool = false;
            var state = Get(targetPass, "m_State");
            Get(Items(Get(state, "m_Tags"), "tags").Single(IsForwardBase), "second").AsString = nativeTransparent
                ? "SRPDefaultUnlit" : PreviewParticleForwardCohortArtifact.ForwardTag;
            SetParticleArray(Get(targetSub, "m_Passes"), new List<AssetTypeValueField> { targetPass });
            Get(targetForm, "m_FallbackName").AsString = "";
            remappedPairs = pairs.Select(pair => (newIndices[pair.Vertex], newIndices[pair.Fragment])).ToArray();
            if (stockStereo)
            {
                try { ParticleStockStereoProjection.Apply(targetPass, envelopes, remappedPairs, token); }
                catch (Exception failure) when (failure is UnsupportedShaderException || failure is ShaderValidationException
                    || failure is UnsupportedProgramException)
                { throw new NotSupportedException("Stock particle stereo: " + failure.Message, failure); }
            }
            var layout = ShaderMetadataAccess.ReadLayout(derivative, schema.EntrySize, version, true);
            ShaderMetadataAccess.WritePrograms(layout, envelopes);
            var replayed = ReadFlatSpiCapturePrograms(derivative, schema.EntrySize);
            Require(envelopes.Count == replayed.Length && envelopes.Zip(replayed, (a, b) => a.SequenceEqual(b)).All(equal => equal),
                "Private particle program table did not preserve the exact isolated bytes.");
            string name = "Hidden/ShaderConversion/ParticleForward/" + PreviewCameraCaptureArtifact.Hash(derivative.WriteToByteArray(false));
            Get(derivative, "m_Name").AsString = name;
            Get(targetForm, "m_Name").AsString = name;
            return derivative;
        }

        private static bool IsForwardBase(AssetTypeValueField tag) => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
            && Get(tag, "second").AsString.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase);

        private static AssetTypeValueField ReadParticleForwardPass(AssetTypeValueField shader, bool isPlayer, out int ordinal)
        {
            var subs = Items(Get(shader, "m_ParsedForm"), "m_SubShaders");
            Require(!isPlayer && subs.Count == 1, "Particle ForwardBase requires one flat original subshader.");
            var passes = Items(subs[0], "m_Passes");
            var forwards = passes.Select((pass, index) => (pass, index)).Where(entry => Number(entry.pass, "m_Type") == 0
                && Items(Get(Get(entry.pass, "m_State"), "m_Tags"), "tags").Count(IsForwardBase) == 1).ToArray();
            Require(forwards.Length == 1 && Number(forwards[0].pass, "m_ProgramMask") == 6,
                "Particle ForwardBase needs one exact ordinary VS/PS pass.");
            ordinal = forwards[0].index;
            return forwards[0].pass;
        }

        private static void SetParticleArray(AssetTypeValueField field, List<AssetTypeValueField> children)
        {
            var array = field.TemplateField.IsArray ? field : Get(field, "Array");
            array.Children = children;
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(children.Count));
        }
    }
}
