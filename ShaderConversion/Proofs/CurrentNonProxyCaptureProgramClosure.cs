using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Optional current-engine producer for separately certified capture fallback-color reads.</summary>
    public enum CurrentIndirectSpecularPolicy
    {
        /// <summary>No alternate producer; original native requirements remain required.</summary>
        Disabled,
        /// <summary>Use the current URP ambient-probe/intensity formula at the owned camera upload boundary.</summary>
        UrpEnvironmentFallback
    }

    /// <summary>Separate current-scene probe migration of every added camera cohort; not historical native-bank admission.</summary>
    public sealed partial class CurrentNonProxyCaptureProgramClosure
    {
        private readonly AssetTypeValueField tree;
        private readonly ShaderConversionReport report;
        /// <summary>SHA-256 of the complete private capture projection before this migration, serialized with the recorded byte order.</summary>
        public string CaptureSourceShaderSha256 { get; }
        /// <summary>SHA-256 of the complete converted source Shader from which the capture continuation was qualified.</summary>
        public string ConvertedSourceShaderSha256 { get; }
        /// <summary>SHA-256 of the complete migrated capture Shader, serialized with the recorded byte order.</summary>
        public string MigratedShaderSha256 { get; }
        /// <summary>Whether the Shader trees used to compute the recorded hashes were serialized in big-endian order.</summary>
        public bool BigEndian { get; }
        /// <summary>Compatibility buffer plans for migrated spherical-harmonic bindings, ordered by binding name.</summary>
        public IReadOnlyList<RuntimeBufferPlan> ShBanks { get; }
        /// <summary>Original native spherical-harmonic buffer layouts retained by source-buffer routes. Empty when no original SH plan is used.</summary>
        public IReadOnlyList<RuntimeNativeBufferPlan> SourceShBanks { get; }
        /// <summary>Original native probe-volume constant-buffer layout whose authored enable read was disabled in the qualified fragment.</summary>
        public RuntimeNativeBufferPlan DisabledVolumeBank { get; }
        /// <summary>Original probe-volume Texture3D declaration paired with the disabled volume bank.</summary>
        public RuntimeNativeTexturePlan DisabledVolumeTexture { get; }
        /// <summary>Exact added fragment occurrences whose probe-volume enable operand was changed.</summary>
        public IReadOnlyList<CurrentNonProxyCaptureProgramOccurrence> Occurrences { get; }
        /// <summary>All qualified added camera occurrences in report order, including untouched alternatives.</summary>
        public IReadOnlyList<CurrentNonProxyCaptureCandidate> Candidates { get; }
        /// <summary>Compact report-bound certificate containing migration evidence without the mutable Shader tree or program bytes.</summary>
        public CurrentNonProxyCaptureCertificate Certificate { get; }
        /// <summary>Optional certificate for independently proved current URP fallback-color reads. Null when no such input is certified.</summary>
        public CurrentIndirectSpecularCertificate IndirectSpecular { get; }
        /// <summary>Number of added camera stage occurrences covered by the closure, including unchanged programs.</summary>
        public int AddedCameraOccurrenceCount { get; }
        /// <summary>Always false. Native selection, producer binding and draw ownership require separate qualification.</summary>
        public bool RuntimeAdmissionAllowed => false;
        private CurrentNonProxyCaptureProgramClosure(AssetTypeValueField tree, ShaderConversionReport report,
            string before, string after, IEnumerable<RuntimeBufferPlan> banks,
            IEnumerable<CurrentNonProxyCaptureProgramOccurrence> occurrences, int count,
            RuntimeNativeBufferPlan volume, RuntimeNativeTexturePlan texture, string convertedHash, bool bigEndian,
            IEnumerable<CurrentNonProxyCaptureCandidate> candidates, IEnumerable<RuntimeNativeBufferPlan> sourceShBanks = null,
            CurrentIndirectSpecularCertificate indirectSpecular = null)
        {
            SourceShBanks = System.Array.AsReadOnly((sourceShBanks ?? System.Array.Empty<RuntimeNativeBufferPlan>()).ToArray());
            this.tree = tree.Clone(); this.report = report; CaptureSourceShaderSha256 = before; MigratedShaderSha256 = after;
            ShBanks = System.Array.AsReadOnly(banks.OrderBy(bank => bank.BindingName, StringComparer.Ordinal).ToArray());
            Occurrences = System.Array.AsReadOnly(occurrences.ToArray()); AddedCameraOccurrenceCount = count;
            DisabledVolumeBank = volume; DisabledVolumeTexture = texture;
            ConvertedSourceShaderSha256 = convertedHash; BigEndian = bigEndian;
            Candidates = System.Array.AsReadOnly(candidates.ToArray());
            IndirectSpecular = indirectSpecular;
            Certificate = new CurrentNonProxyCaptureCertificate(this, report);
        }
        /// <summary>Returns an independent mutable copy of the migrated capture Shader tree.</summary>
        public AssetTypeValueField CopyShaderTree() => tree.Clone();
        /// <summary>Checks whether the candidate is the exact report instance used to create this closure.</summary>
        public bool BelongsTo(ShaderConversionReport candidate) => ReferenceEquals(report, candidate);

        /// <summary>Authenticates the pre-existing capture projection, retains originals and migrates only exact added fragments.</summary>
        /// <remarks>Call before private Shader renaming/tagging. The runtime must retain its genuine compatibility/stereo camera
        /// selection and actual classic nonproxy renderer premise. No keyword snapshot excludes an SH alternative.</remarks>
        public static CurrentNonProxyCaptureProgramClosure Create(AssetTypeValueField converted,
            AssetTypeValueField capture, ShaderConversionReport report, string version, bool bigEndian)
            => CreateWithIndirectSpecularPolicy(converted, capture, report, version, bigEndian, CurrentIndirectSpecularPolicy.Disabled);

        /// <summary>Additionally attempts an exact xyz-only current-URP fallback-color certificate when explicitly requested.</summary>
        public static CurrentNonProxyCaptureProgramClosure CreateWithIndirectSpecularPolicy(AssetTypeValueField converted,
            AssetTypeValueField capture, ShaderConversionReport report, string version, bool bigEndian, CurrentIndirectSpecularPolicy indirectSpecularPolicy)
        {
            if (indirectSpecularPolicy != CurrentIndirectSpecularPolicy.Disabled && indirectSpecularPolicy != CurrentIndirectSpecularPolicy.UrpEnvironmentFallback)
                throw new ArgumentOutOfRangeException(nameof(indirectSpecularPolicy));
            if (converted == null || capture == null || report == null || version == null) throw new ArgumentNullException();
            if (!report.RuntimeBufferPlans.Any(bank => bank.SourceBufferName == "UnityLighting")
                && !report.RuntimeRequirements.Any(requirement => requirement.Kind == "NativeProbeVolumeBuffer")) return null;
            try
            {
                Require(report.StructuralStageOccurrences != null, "Current nonproxy capture needs complete structural occurrence provenance");
                var schema = ShaderSerializationSchema.Read(converted);
                Require(!schema.IsPlayer, "Current nonproxy capture requires complete editor-schema occurrence provenance");
                var originalPrograms = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true).TargetPrograms.ToArray();
                CurrentUrpForwardAdapterProof.VerifyStructuralReplay(converted, report, version, originalPrograms);
                var sourceSubs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
                var targetSubs = Items(Field(capture, "m_ParsedForm"), "m_SubShaders");
                Require(sourceSubs.Count == 1 && targetSubs.Count == 1, "Current nonproxy capture requires one authored SubShader");
                var sourcePasses = Items(sourceSubs[0], "m_Passes"); var targetPasses = Items(targetSubs[0], "m_Passes");
                Require(sourcePasses.Count == 2 && Number(sourcePasses[0], "m_Type") == 2
                    && Text(sourcePasses[0], "m_TextureName").Length != 0 && Number(sourcePasses[1], "m_Type") == 0
                    && targetPasses.Count == 1 && Number(targetPasses[0], "m_Type") == 0,
                    "Current nonproxy capture requires the authenticated initial named capture and sole continuation");
                RequirePreserved(sourcePasses[1].WriteToByteArray(bigEndian).SequenceEqual(targetPasses[0].WriteToByteArray(bigEndian)),
                    "Current nonproxy input differs from the unmodified complete capture continuation");
                var target = capture.Clone(); var pass = Items(Items(Field(target, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                string Name(long value) => names[value];
                var programs = ShaderProgramLayout.Read(target, schema.EntrySize, version, true).TargetPrograms.ToArray();
                RequirePreserved(programs.Length == originalPrograms.Length
                    && programs.Zip(originalPrograms, (left, right) => left.SequenceEqual(right)).All(same => same),
                    "Current nonproxy capture projection unexpectedly changed its program table");
                Require(Number(pass, "m_ProgramMask") == 6 && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .Where(stage => pass.Children.Any(field => field.FieldName == stage)).All(stage => Items(Field(pass, stage), "m_SubPrograms").Count == 0),
                    "Current nonproxy capture requires a sole complete V/F camera continuation");
                var all = report.StructuralStageOccurrences.Stages.ToArray();
                Require(all.Length != 0 && all.All(item => item.SubShaderIndex == 0 && item.PassIndex == 1
                    && (item.Stage == "Vertex" || item.Stage == "Fragment") && item.RuntimeBufferPlans != null),
                    "Current nonproxy closure needs complete per-program plans for its sole added camera pass");
                var aliases = RuntimeBufferPlanAggregation.Create(all.SelectMany(item => item.RuntimeBufferPlans)
                    .Where(bank => bank.SourceBufferName == "UnityLighting"));
                Require(aliases.ConflictingBindings.Count == 0,
                    "Current nonproxy lighting cohorts require incompatible same-binding layouts");
                var reportedAliases = report.RuntimeBufferPlans.Where(bank => bank.SourceBufferName == "UnityLighting").ToArray();
                RequirePreserved(reportedAliases.Length == aliases.Plans.Count
                    && reportedAliases.Zip(aliases.Plans, (left, right) =>
                        new RuntimeBufferPlanSchema(left).Equals(new RuntimeBufferPlanSchema(right))).All(same => same),
                    "Current nonproxy reported lighting differs from its complete authenticated occurrence union");
                var volumePlans = report.RuntimeRequirements.Where(requirement => requirement.Kind == "NativeProbeVolumeBuffer"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 1).Select(requirement => requirement.NativeBuffer).ToArray();
                var volumeTextures = report.RuntimeRequirements.Where(requirement => requirement.Kind == "NativeProbeVolumeTexture"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 1).Select(requirement => requirement.NativeTexture).ToArray();
                Require(volumePlans.Length != 0 && volumePlans.All(plan => plan != null && plan.SourceBufferName == "UnityProbeVolume"
                    && plan.LayoutId == volumePlans[0].LayoutId) && volumeTextures.Length != 0
                    && volumeTextures.All(texture => texture != null && texture.BindingName == "unity_ProbeVolumeSH" && texture.TextureDimension == 3),
                    "Current nonproxy capture requires the exact paired typed original volume descriptors");
                var banks = new HashSet<string>(StringComparer.Ordinal);
                var indirectPlans = indirectSpecularPolicy == CurrentIndirectSpecularPolicy.Disabled ? System.Array.Empty<RuntimeBufferPlan>()
                    : ReadIndirectSpecularPlans(report, all);
                var indirectReads = new List<CurrentIndirectSpecularRead>();
                var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray();
                var patches = new List<CurrentNonProxyCaptureProgramOccurrence>();
                var candidates = new List<CurrentNonProxyCaptureCandidate>();
                var covered = new HashSet<Tuple<string, int>>();
                foreach (var occurrence in all)
                {
                    int stage = occurrence.Stage == "Vertex" ? 1 : 0;
                    var records = Items(Field(pass, stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms");
                    Require(occurrence.AddedRecordIndex >= 0 && occurrence.AddedRecordIndex < records.Count
                        && covered.Add(Tuple.Create(occurrence.Stage, occurrence.AddedRecordIndex)), "Repeated or absent current probe occurrence");
                    var record = records[occurrence.AddedRecordIndex];
                    RequirePreserved(Number(record, "m_BlobIndex") == occurrence.AddedProgramIndex
                        && Hash(record.WriteToByteArray(false)) == occurrence.AddedRecordSha256,
                        "Current probe occurrence changed its exact added record");
                    var program = UnityProgram.Parse(programs[occurrence.AddedProgramIndex]);
                    RequirePreserved(program.Encode().SequenceEqual(programs[occurrence.AddedProgramIndex]),
                        "Current probe program cannot roundtrip its exact existing envelope");
                    var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, stage, occurrence.StereoInstancing, false, false, program.Dxbc);
                    if (indirectPlans.Length != 0)
                        Require(layout.Buffers.All(bank => !bank.Layout.Members.Any(member => member.Parameter.Semantic == "unity_IndirectSpecColor")
                            || occurrence.RuntimeBufferPlans.Any(plan => plan.BindingName == bank.Layout.SourceBufferName
                                && indirectPlans.Any(supplied => supplied.BindingName == plan.BindingName))),
                            "Current indirect specular has an unreported added camera alias");
                    foreach (var supplied in occurrence.RuntimeBufferPlans.Where(plan => indirectPlans.Any(value => value.BindingName == plan.BindingName)))
                    {
                        Require(stage == 0, "Current indirect specular requires a fragment-only fallback input");
                        var bank = layout.Buffers.SingleOrDefault(value => value.Layout.SourceBufferName == supplied.BindingName);
                        Require(bank != null && bank.Layout.ByteSize == supplied.ByteSize && bank.Layout.Members.Count == 1
                            && !bank.Layout.Members[0].IsMaterialProperty && Same(bank.Layout.Members[0].Parameter, supplied.Parameters[0]),
                            "Current indirect specular changed its exact native alias declaration");
                        var masks = new int[supplied.ByteSize / 16]; masks[supplied.Parameters[0].ByteOffset / 16] = 7;
                        DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, bank.Register, masks, layout.Plan.Textures);
                        var decoded = DxbcOriginalPipelineFormat.Parse(program.Dxbc, stage);
                        int observed = 0;
                        foreach (var instruction in decoded.Shader.Instructions.Where(value => !DxbcOriginalPipelineFormat.IsDeclaration(value.Opcode)))
                        for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < instruction.Operands.Length; position++)
                        {
                            var operand = instruction.Operands[position];
                            if (operand.Kind == 8 && operand.Indices[0].Immediate == bank.Register)
                                observed |= D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, layout.Plan.Textures);
                        }
                        if (observed == 0) continue;
                        indirectReads.Add(new CurrentIndirectSpecularRead(occurrence, supplied.BindingName, bank.Register, observed, Hash(program.Dxbc)));
                    }
                    var stagePlans = RuntimeBufferPlanAggregation.Create(occurrence.RuntimeBufferPlans
                        .Where(bank => bank.SourceBufferName == "UnityLighting"));
                    Require(stagePlans.ConflictingBindings.Count == 0 && stagePlans.Plans.Count <= 1,
                        "Current probe stage has incompatible or multiple lighting aliases");
                    var stageAliases = stagePlans.Plans.ToDictionary(bank => bank.BindingName, StringComparer.Ordinal);
                    var lighting = layout.Buffers.Where(bank => stageAliases.ContainsKey(bank.Layout.SourceBufferName)).ToArray();
                    Require(lighting.Length == stageAliases.Count && layout.Buffers.All(bank => !bank.Layout.Members.Any(member => IsSh(member.Parameter.Semantic))
                        || stageAliases.ContainsKey(bank.Layout.SourceBufferName)), "Current probe stage has an absent or unauthenticated lighting alias");
                    if (lighting.Length == 1)
                    {
                        var bank = lighting[0]; var supplied = stageAliases[bank.Layout.SourceBufferName];
                        RequireShLayout(bank.Layout, supplied);
                        var masks = new int[supplied.ByteSize / 16];
                        foreach (var parameter in supplied.Parameters) masks[parameter.ByteOffset / 16] = 15;
                        DxbcCurrentNonProxyVolume.RequireOnlyProvidedBufferReads(program.Dxbc, stage, bank.Register, masks, layout.Plan.Textures);
                        banks.Add(supplied.BindingName);
                    }
                    var volumes = layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "UnityProbeVolume").ToArray();
                    var textures = layout.Textures.Where(texture => texture.BindingName == "unity_ProbeVolumeSH").ToArray();
                    if (volumes.Length == 0 && textures.Length == 0)
                    {
                        candidates.Add(new CurrentNonProxyCaptureCandidate(occurrence, Hash(program.Dxbc), Hash(program.Dxbc),
                            lighting.Length == 0 ? null : lighting[0].Layout.SourceBufferName, false));
                        continue;
                    }
                    Require(stage == 0 && lighting.Length == 1 && volumes.Length == 1 && textures.Length == 1
                        && textures[0].UnityDimension == 3, "Current nonproxy volume needs its paired fragment SH and exact Texture3D declaration");
                    RequireVolumeLayout(volumes[0].Layout);
                    Require(volumes[0].Layout.LayoutId == volumePlans[0].LayoutId,
                        "Current nonproxy record differs from the typed original volume-bank descriptor");
                    var changed = DxbcCurrentNonProxyVolume.Adapt(program.Dxbc, layout.Plan, volumes[0].Register, textures[0].Register, out var proof);
                    string before = Hash(program.Dxbc); program.Dxbc = changed;
                    output[occurrence.AddedProgramIndex] = program.Encode();
                    patches.Add(new CurrentNonProxyCaptureProgramOccurrence(occurrence.AddedProgramIndex, occurrence.AddedRecordIndex,
                        occurrence.StereoInstancing, before, Hash(changed), volumes[0].Register, textures[0].Register,
                        proof.EnableInstruction, proof.EnableSourceOperand));
                    candidates.Add(new CurrentNonProxyCaptureCandidate(occurrence, before, Hash(changed), lighting[0].Layout.SourceBufferName, true));
                }
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Field(pass, stage), "m_SubPrograms");
                    for (int index = 0; index < records.Count; index++)
                        if (Number(records[index], "m_BlobIndex") >= report.OriginalProgramCount)
                            Require(covered.Contains(Tuple.Create(stage == "progVertex" ? "Vertex" : "Fragment", index)),
                                "Current probe closure omitted an added native camera candidate");
                }
                if (banks.Count == 0 && patches.Count == 0) return null;
                Require(banks.Count == aliases.Plans.Count && aliases.Plans.All(bank => banks.Contains(bank.BindingName)),
                    "Current probe closure omitted a reported lighting-bank producer");
                Require(patches.Count != 0 && patches.Select(patch => patch.ProgramIndex).Distinct().Count() == patches.Count,
                    "Current probe closure needs unique migrated volume occurrences");
                Require(candidates.Count == all.Length, "Current probe closure omitted a complete added camera candidate");
                CurrentIndirectSpecularCertificate indirectSpecular = null;
                if (indirectReads.Count != 0)
                {
                    Require(indirectReads.All(read => candidates.Count(candidate => candidate.Stage == "Fragment" && candidate.ProgramIndex == read.ProgramIndex
                            && candidate.RecordIndex == read.RecordIndex && candidate.BeforeDxbcSha256 == read.SourceDxbcSha256) == 1),
                        "Current indirect specular lost an exact added camera occurrence");
                    indirectSpecular = new CurrentIndirectSpecularCertificate(report,
                        indirectPlans.Where(plan => indirectReads.Any(read => read.BindingName == plan.BindingName)), indirectReads);
                }
                RequirePreserved(output.Take(report.OriginalProgramCount).Zip(programs, (left, right) => left.SequenceEqual(right)).All(same => same),
                    "Current probe migration changed an original program");
                var changedIndices = new HashSet<int>(patches.Select(patch => patch.ProgramIndex));
                RequirePreserved(programs.Select((bytes, index) => changedIndices.Contains(index) || bytes.SequenceEqual(output[index])).All(same => same),
                    "Current probe migration changed an untouched cohort");
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
                var restored = target.Clone(); var normalized = capture.Clone();
                ShaderProgramLayout.Read(restored, schema.EntrySize, version, true).Write(programs);
                ShaderProgramLayout.Read(normalized, schema.EntrySize, version, true).Write(programs);
                RequirePreserved(restored.WriteToByteArray(bigEndian).SequenceEqual(normalized.WriteToByteArray(bigEndian)),
                    "Current probe migration changed metadata outside the exact program-table delta");
                return new CurrentNonProxyCaptureProgramClosure(target, report, Hash(capture.WriteToByteArray(bigEndian)),
                    Hash(target.WriteToByteArray(bigEndian)), aliases.Plans, patches, all.Length, volumePlans[0], volumeTextures[0],
                    Hash(converted.WriteToByteArray(bigEndian)), bigEndian, candidates, indirectSpecular: indirectSpecular);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }
        private static RuntimeBufferPlan[] ReadIndirectSpecularPlans(ShaderConversionReport report, StructuralShaderStageOccurrence[] all)
        {
            var requirements = report.RuntimeRequirements.Where(value => value.Kind == "LegacyIndirectSpecularFrameProducer").ToArray();
            if (requirements.Length == 0) return System.Array.Empty<RuntimeBufferPlan>();
            Require(requirements.All(value => value.SubShaderIndex == 0 && value.PassIndex == 1),
                "Current indirect specular belongs to another source pass");
            var aliases = RuntimeBufferPlanAggregation.Create(all.SelectMany(value => value.RuntimeBufferPlans)
                .Where(plan => requirements.Any(requirement => requirement.BindingName == plan.BindingName)));
            Require(aliases.ConflictingBindings.Count == 0 && aliases.Plans.Count == requirements.Select(value => value.BindingName).Distinct().Count(),
                "Current indirect specular lost its complete reported occurrence union");
            foreach (var plan in aliases.Plans)
            {
                Require(plan.SourceBufferName == "UnityPerFrame" && plan.BindingName != plan.SourceBufferName
                    && plan.Lifetime == RuntimeBufferLifetime.Draw && plan.EyeStrideBytes == 0
                    && plan.ByteSize > 0 && plan.ByteSize <= 65536 && plan.ByteSize % 16 == 0 && plan.Parameters.Count == 1,
                    "Current indirect specular needs its exact private draw alias");
                var field = plan.Parameters[0];
                Require(field.Semantic == "unity_IndirectSpecColor" && field.NumericType == UnityShaderNumericType.Float32
                    && field.ComponentCount == 4 && field.MatrixRows == 0 && field.ArrayCount == 0
                    && field.ByteOffset >= 0 && field.ByteOffset % 16 == 0 && field.ByteOffset <= plan.ByteSize - 16
                    && report.RuntimeBufferPlans.Count(value => value.BindingName == plan.BindingName
                        && new RuntimeBufferPlanSchema(value).Equals(new RuntimeBufferPlanSchema(plan))) == 1,
                    "Current indirect specular changed its complete native float4 field/report association");
            }
            return aliases.Plans.ToArray();
        }
        private static void RequireShLayout(RuntimeNativeBufferPlan actual, RuntimeBufferPlan supplied)
        {
            Require(supplied.BindingName != "UnityLighting" && supplied.Lifetime == RuntimeBufferLifetime.Draw && supplied.EyeStrideBytes == 0
                && actual.ByteSize == supplied.ByteSize && supplied.ByteSize > 0 && supplied.ByteSize <= 65536
                && supplied.ByteSize % 16 == 0 && supplied.Parameters.Count != 0
                && actual.Members.Count == supplied.Parameters.Count, "Current probe requires an exact private draw-lifetime lighting alias");
            foreach (var parameter in supplied.Parameters)
            {
                Require(IsSh(parameter.Semantic) && parameter.NumericType == UnityShaderNumericType.Float32
                    && parameter.ComponentCount == 4 && parameter.MatrixRows == 0 && parameter.ArrayCount == 0
                    && parameter.ByteOffset >= 0 && parameter.ByteOffset % 16 == 0 && parameter.ByteOffset <= supplied.ByteSize - 16
                    && supplied.Parameters.Count(peer => peer.Semantic == parameter.Semantic || peer.ByteOffset == parameter.ByteOffset) == 1
                    && actual.Members.Count(member => !member.IsMaterialProperty && Same(member.Parameter, parameter)) == 1,
                    "Current probe alias contains an unsupported, overlapping or changed SH field");
            }
        }
        private static void RequireVolumeLayout(RuntimeNativeBufferPlan actual)
        {
            string[] names = { "unity_ProbeVolumeParams", "unity_ProbeVolumeWorldToObject", "unity_ProbeVolumeSizeInv", "unity_ProbeVolumeMin" };
            int[] offsets = { 0, 16, 80, 96 };
            Require(actual.ByteSize == 112 && actual.Members.Count == names.Length, "Current nonproxy volume requires its complete 112-byte declaration");
            for (int index = 0; index < names.Length; index++)
                Require(actual.Members.Count(member => !member.IsMaterialProperty && member.Parameter.Semantic == names[index]
                    && member.Parameter.ByteOffset == offsets[index] && member.Parameter.NumericType == UnityShaderNumericType.Float32
                    && member.Parameter.ArrayCount == 0 && member.Parameter.ComponentCount == (index < 2 ? 4 : 3)
                    && member.Parameter.MatrixRows == (index == 1 ? 4 : 0)) == 1,
                    "Current nonproxy volume declaration changed its exact engine ABI");
        }
        private static bool IsSh(string name) => new[] { "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb", "unity_SHC" }.Contains(name);
        private static bool Same(RuntimeBufferParameter left, RuntimeBufferParameter right) => left.Semantic == right.Semantic
            && left.ByteOffset == right.ByteOffset && left.ComponentCount == right.ComponentCount && left.MatrixRows == right.MatrixRows
            && left.ArrayCount == right.ArrayCount && left.NumericType == right.NumericType;
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2"))); }
    }

    /// <summary>Compact runtime source certificate, retaining no Shader tree or program byte arrays.</summary>
    public sealed class CurrentNonProxyCaptureCertificate
    {
        private readonly ShaderConversionReport report;
        /// <summary>SHA-256 of the complete private capture projection before migration.</summary>
        public string CaptureSourceShaderSha256 { get; }
        /// <summary>SHA-256 of the complete converted source Shader that qualified the capture continuation.</summary>
        public string ConvertedSourceShaderSha256 { get; }
        /// <summary>SHA-256 of the complete migrated capture Shader.</summary>
        public string MigratedShaderSha256 { get; }
        /// <summary>Byte order used when serializing the Shader trees for the recorded hashes. True denotes big-endian order.</summary>
        public bool BigEndian { get; }
        /// <summary>Compatibility buffer plans for migrated spherical-harmonic bindings, ordered by binding name.</summary>
        public IReadOnlyList<RuntimeBufferPlan> ShBanks { get; }
        /// <summary>Original native spherical-harmonic buffer layouts retained by source-buffer routes. Empty for other routes.</summary>
        public IReadOnlyList<RuntimeNativeBufferPlan> SourceShBanks { get; }
        /// <summary>Original native constant-buffer layout for the disabled probe-volume input.</summary>
        public RuntimeNativeBufferPlan DisabledVolumeBank { get; }
        /// <summary>Original probe-volume Texture3D declaration paired with the disabled volume bank.</summary>
        public RuntimeNativeTexturePlan DisabledVolumeTexture { get; }
        /// <summary>Exact added fragments whose probe-volume enable operand was changed.</summary>
        public IReadOnlyList<CurrentNonProxyCaptureProgramOccurrence> Occurrences { get; }
        /// <summary>All qualified added camera occurrences in report order, including untouched alternatives.</summary>
        public IReadOnlyList<CurrentNonProxyCaptureCandidate> Candidates { get; }
        /// <summary>Number of added camera stage occurrences covered by the certificate.</summary>
        public int AddedCameraOccurrenceCount { get; }
        /// <summary>Separately qualified current URP fallback-color evidence, or null when none is available.</summary>
        public CurrentIndirectSpecularCertificate IndirectSpecular { get; }
        /// <summary>Always false. A consumer must separately qualify runtime selection, resource binding and ownership.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal CurrentNonProxyCaptureCertificate(CurrentNonProxyCaptureProgramClosure source, ShaderConversionReport report)
        {
            this.report = report; CaptureSourceShaderSha256 = source.CaptureSourceShaderSha256;
            ConvertedSourceShaderSha256 = source.ConvertedSourceShaderSha256; MigratedShaderSha256 = source.MigratedShaderSha256;
            BigEndian = source.BigEndian; ShBanks = source.ShBanks; SourceShBanks = source.SourceShBanks; DisabledVolumeBank = source.DisabledVolumeBank;
            DisabledVolumeTexture = source.DisabledVolumeTexture; Occurrences = source.Occurrences; Candidates = source.Candidates;
            AddedCameraOccurrenceCount = source.AddedCameraOccurrenceCount;
            IndirectSpecular = source.IndirectSpecular;
        }
        /// <summary>Checks report instance identity as recorded during migration.</summary>
        public bool BelongsTo(ShaderConversionReport candidate) => ReferenceEquals(report, candidate);
    }

    /// <summary>Separate xyz-only current fallback producer authority; original raw frame requirements remain unfulfilled.</summary>
    public sealed class CurrentIndirectSpecularCertificate
    {
        private readonly ShaderConversionReport report;
        /// <summary>Current URP environment fallback policy for the certified xyz-only input.</summary>
        public CurrentIndirectSpecularPolicy Policy => CurrentIndirectSpecularPolicy.UrpEnvironmentFallback;
        /// <summary>Compatibility layouts for bindings with at least one certified fallback-color read.</summary>
        public IReadOnlyList<RuntimeBufferPlan> Banks { get; }
        /// <summary>Added fragment occurrences and exact binding reads that qualify for the fallback input.</summary>
        public IReadOnlyList<CurrentIndirectSpecularRead> Reads { get; }
        /// <summary>Always false. The consumer still owns the native producer and camera draw.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal CurrentIndirectSpecularCertificate(ShaderConversionReport report, IEnumerable<RuntimeBufferPlan> banks,
            IEnumerable<CurrentIndirectSpecularRead> reads)
        { this.report = report; Banks = System.Array.AsReadOnly(banks.ToArray()); Reads = System.Array.AsReadOnly(reads.ToArray()); }
        /// <summary>Checks identity against the exact source report instance used for this proof.</summary>
        public bool BelongsTo(ShaderConversionReport candidate) => ReferenceEquals(report, candidate);
    }

    /// <summary>Exact added fragment and native binding whose only observable bank words are within xyz.</summary>
    public sealed class CurrentIndirectSpecularRead
    {
        /// <summary>Zero-based index of the added fragment program in the target program table.</summary>
        public int ProgramIndex { get; }
        /// <summary>Zero-based index of the added record within its fragment stage.</summary>
        public int RecordIndex { get; }
        /// <summary>Exact compatibility constant-buffer binding name used by this read.</summary>
        public string BindingName { get; }
        /// <summary>D3D11 constant-buffer slot used by this occurrence.</summary>
        public int Register { get; }
        /// <summary>Bitwise union of the consumed Float32 lanes, with bit zero denoting x. Only x, y and z qualify.</summary>
        public int ReadMask { get; }
        /// <summary>SHA-256 of the added fragment DXBC before capture migration.</summary>
        public string SourceDxbcSha256 { get; }
        internal CurrentIndirectSpecularRead(StructuralShaderStageOccurrence occurrence, string binding, int register, int mask, string hash)
        { ProgramIndex = occurrence.AddedProgramIndex; RecordIndex = occurrence.AddedRecordIndex; BindingName = binding;
            Register = register; ReadMask = mask; SourceDxbcSha256 = hash; }
    }

    /// <summary>One retained added camera candidate, including untouched alternatives, in report occurrence order.</summary>
    public sealed class CurrentNonProxyCaptureCandidate
    {
        /// <summary>Shader stage of the added camera occurrence.</summary>
        public string Stage { get; }
        /// <summary>Zero-based index of the added record in that pass and stage.</summary>
        public int RecordIndex { get; }
        /// <summary>Zero-based index of the added program in the target program table.</summary>
        public int ProgramIndex { get; }
        /// <summary>Whether the stored compatibility selector uses Single Pass Instanced stereo.</summary>
        public bool StereoInstancing { get; }
        /// <summary>SHA-256 of the original serialized stage record before the compatibility append.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>SHA-256 of the serialized compatibility record before the private projection.</summary>
        public string AddedRecordSha256 { get; }
        /// <summary>SHA-256 of the stage record in the private projection. Equals the added record hash when metadata is unchanged.</summary>
        public string ProjectedRecordSha256 { get; }
        /// <summary>SHA-256 of the added DXBC before the projection.</summary>
        public string BeforeDxbcSha256 { get; }
        /// <summary>SHA-256 of the DXBC retained by the projection, including unchanged programs.</summary>
        public string AfterDxbcSha256 { get; }
        /// <summary>Exact spherical-harmonic buffer name used by this candidate, or null when it has no SH binding.</summary>
        public string ShBindingName { get; }
        /// <summary>Whether the projected fragment replaces its proved native probe-volume enable operand with zero.</summary>
        public bool VolumeDisabled { get; }
        internal CurrentNonProxyCaptureCandidate(StructuralShaderStageOccurrence occurrence, string before, string after,
            string alias, bool volume, string projectedRecordHash = null)
        {
            Stage = occurrence.Stage; RecordIndex = occurrence.AddedRecordIndex; ProgramIndex = occurrence.AddedProgramIndex;
            StereoInstancing = occurrence.StereoInstancing; OriginalRecordSha256 = occurrence.OriginalRecordSha256;
            AddedRecordSha256 = occurrence.AddedRecordSha256; ProjectedRecordSha256 = projectedRecordHash ?? occurrence.AddedRecordSha256;
            BeforeDxbcSha256 = before; AfterDxbcSha256 = after;
            ShBindingName = alias; VolumeDisabled = volume;
        }
    }

    /// <summary>Exact added fragment occurrence changed only at its proved disabled-volume enable operand.</summary>
    public sealed class CurrentNonProxyCaptureProgramOccurrence
    {
        /// <summary>Zero-based target program-table index of the migrated added fragment.</summary>
        public int ProgramIndex { get; }
        /// <summary>Zero-based index of the migrated added record in its fragment stage.</summary>
        public int RecordIndex { get; }
        /// <summary>Whether this fragment uses a Single Pass Instanced compatibility selector.</summary>
        public bool StereoInstancing { get; }
        /// <summary>SHA-256 of the complete original compatibility fragment DXBC before migration.</summary>
        public string BeforeDxbcSha256 { get; }
        /// <summary>SHA-256 of the complete fragment DXBC after replacing the enable operand.</summary>
        public string AfterDxbcSha256 { get; }
        /// <summary>D3D11 constant-buffer slot of the qualified original probe-volume group.</summary>
        public int VolumeRegister { get; }
        /// <summary>D3D11 shader-resource slot of the paired original probe-volume Texture3D.</summary>
        public int TextureRegister { get; }
        /// <summary>Zero-based decoded instruction index where the proved volume-enable operand is replaced.</summary>
        public int EnableInstruction { get; }
        /// <summary>Zero-based operand index within the decoded instruction, including any destination operands.</summary>
        public int EnableSourceOperand { get; }
        internal CurrentNonProxyCaptureProgramOccurrence(int program, int record, bool stereo, string before, string after,
            int volume, int texture, int instruction, int operand)
        {
            ProgramIndex = program; RecordIndex = record; StereoInstancing = stereo; BeforeDxbcSha256 = before; AfterDxbcSha256 = after;
            VolumeRegister = volume; TextureRegister = texture; EnableInstruction = instruction; EnableSourceOperand = operand;
        }
    }
}
