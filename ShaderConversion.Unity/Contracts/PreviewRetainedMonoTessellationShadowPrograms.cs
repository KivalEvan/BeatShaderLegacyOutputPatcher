using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    /// <summary>Exact retained-Mono stage and independently generated shadow compatibility program.</summary>
    /// <remarks>Native groups describe required original inputs; they supply no values, bindings or GPU admission.</remarks>
    public sealed class PreviewRetainedMonoShadowStage
    {
        internal readonly AssetTypeValueField Record;
        internal readonly byte[] OriginalEnvelope, DerivedEnvelope, OriginalCode, DerivedCode;
        internal readonly OriginalSpiPipelineStagePlan Plan;
        internal readonly string[] Global, Local;
        internal PreviewRetainedMonoShadowStage(int original, int added, int stage, AssetTypeValueField record,
            byte[] sourceEnvelope, byte[] targetEnvelope, byte[] sourceCode, byte[] targetCode,
            OriginalSpiPipelineStagePlan plan, string[] global, string[] local,
            IReadOnlyList<OriginalSpsSourceBuffer> buffers, IReadOnlyList<OriginalSpsSourceTexture> textures,
            IReadOnlyList<OriginalSpsSourceSampler> samplers, IEnumerable<int> changed,
            IReadOnlyList<PreviewRetainedMonoShadowBufferAlias> aliases)
        {
            OriginalProgramIndex = original; CompatibilityProgramIndex = added; Stage = stage; Record = record.Clone();
            HardwareTier = PreviewMonoShaderContract.Number(record, "m_ShaderHardwareTier");
            OriginalEnvelope = (byte[])sourceEnvelope.Clone(); DerivedEnvelope = (byte[])targetEnvelope.Clone();
            OriginalCode = (byte[])sourceCode.Clone(); DerivedCode = (byte[])targetCode.Clone(); Plan = plan;
            Global = (string[])global.Clone(); Local = (string[])local.Clone();
            GlobalKeywords = Array.AsReadOnly(Global); LocalKeywords = Array.AsReadOnly(Local);
            NativeBuffers = Array.AsReadOnly(buffers.ToArray()); NativeTextures = Array.AsReadOnly(textures.ToArray());
            BufferAliases = Array.AsReadOnly(aliases.ToArray());
            InlineSamplers = Array.AsReadOnly(samplers.ToArray()); ChangedInstructionOffsets = Array.AsReadOnly(changed.ToArray());
            SourceRecordSha256 = PreviewCameraCaptureArtifact.Hash(record.WriteToByteArray(false));
            SourceEnvelopeSha256 = PreviewCameraCaptureArtifact.Hash(sourceEnvelope); DerivedEnvelopeSha256 = PreviewCameraCaptureArtifact.Hash(targetEnvelope);
            SourceDxbcSha256 = PreviewCameraCaptureArtifact.Hash(sourceCode); DerivedDxbcSha256 = PreviewCameraCaptureArtifact.Hash(targetCode);
        }
        /// <summary>Original table index, retained byte-for-byte in both Shader objects.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>New table index in the private Shader only.</summary>
        public int CompatibilityProgramIndex { get; }
        /// <summary>PS0, VS1, GS2, HS3 or DS4.</summary>
        public int Stage { get; }
        /// <summary>Unchanged original native hardware-tier annotation, from zero through three.</summary>
        public int HardwareTier { get; }
        /// <summary>Complete original global selector sequence, without the private compatibility marker.</summary>
        public IReadOnlyList<string> GlobalKeywords { get; }
        /// <summary>Complete original local selector sequence.</summary>
        public IReadOnlyList<string> LocalKeywords { get; }
        /// <summary>Hash of the original record serialized in normalized little-endian form.</summary>
        public string SourceRecordSha256 { get; }
        /// <summary>Hash of the exact retained original program envelope.</summary>
        public string SourceEnvelopeSha256 { get; }
        /// <summary>Hash of the appended private program envelope.</summary>
        public string DerivedEnvelopeSha256 { get; }
        /// <summary>Hash of the complete original DXBC.</summary>
        public string SourceDxbcSha256 { get; }
        /// <summary>Hash of the complete appended DXBC.</summary>
        public string DerivedDxbcSha256 { get; }
        /// <summary>Only the independently repaired Hull declaration may differ.</summary>
        public IReadOnlyList<int> ChangedInstructionOffsets { get; }
        /// <summary>Exact original whole native groups and slots, without supplied values.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> NativeBuffers { get; }
        /// <summary>Exact private bindings for serviced external groups; authored native Material groups remain unaliased.</summary>
        public IReadOnlyList<PreviewRetainedMonoShadowBufferAlias> BufferAliases { get; }
        /// <summary>Exact original resources and native view obligations.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> NativeTextures { get; }
        /// <summary>Exact original inline sampler descriptors.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> InlineSamplers { get; }
        /// <summary>Always false; native material words, light inputs, topology and delivery remain separately owned.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>One complete retained-Mono VS/HS/DS/GS/PS shadow tuple after explicit point-output repair.</summary>
    public sealed class PreviewRetainedMonoShadowTuple
    {
        internal PreviewRetainedMonoShadowTuple(IEnumerable<PreviewRetainedMonoShadowStage> stages)
        { Stages = Array.AsReadOnly(stages.ToArray()); }
        /// <summary>Complete stage order: VS, HS, DS, GS, PS.</summary>
        public IReadOnlyList<PreviewRetainedMonoShadowStage> Stages { get; }
        /// <summary>Always false; linkage proves no native producer or shadow scheduling.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal sealed class RetainedMonoTessellationShadowPrograms
        {
            internal byte[] ShaderBytes;
            internal PreviewRetainedMonoShadowStage[] Stages;
            internal PreviewRetainedMonoShadowTuple[] Tuples;
            internal int PassCount;
        }
        private sealed class RetainedMonoShadowEntry
        {
            internal AssetTypeValueField Record;
            internal int Index, Stage, Tier;
            internal string[] Global, Local;
            internal byte[] Code;
            internal OriginalSpiPipelineStagePlan Plan;
            internal IReadOnlyList<OriginalSpsSourceBuffer> Buffers;
            internal IReadOnlyList<OriginalSpsSourceTexture> Textures;
            internal IReadOnlyList<OriginalSpsSourceSampler> Samplers;
        }
        private static readonly string[] RetainedMonoShadowStageNames = { "progVertex", "progHull", "progDomain", "progGeometry", "progFragment" };
        private static readonly int[] RetainedMonoShadowStageKinds = { 1, 3, 4, 2, 0 };

        internal static RetainedMonoTessellationShadowPrograms BuildRetainedMonoTessellationShadow(AssetTypeValueField source,
            ShaderConversionReport report, string version, int selectedPass, string privateName, bool bigEndian, bool allowPointOutputRepair, bool nativeBuiltIns = false)
        {
            if (source == null || report == null || version == null || privateName == null) throw new ArgumentNullException();
            Require(allowPointOutputRepair, "Retained Mono tessellation shadow requires the explicit point-output approximation opt-in.");
            var schema = ReadSerializationSchema(source);
            var subs = Items(Get(source, "m_ParsedForm"), "m_SubShaders");
            Require(!schema.IsPlayer && subs.Count == 1 && !string.IsNullOrEmpty(privateName), "Retained Mono shadow requires one embedded flat original subshader.");
            var passes = Items(subs[0], "m_Passes");
            Require(selectedPass >= 0 && selectedPass < passes.Count && passes.Count <= 64, "Retained Mono shadow pass index is outside its original subshader.");
            var required = report.RuntimeRequirements.Where(requirement => requirement.OriginalTessellationSource != null).ToArray();
            Require(required.Length != 0 && required.Length == report.StageConversions.Count
                && required.Length == report.OutputProgramCount - report.OriginalProgramCount
                && required.All(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex.HasValue
                    && requirement.PassIndex.Value >= 0 && requirement.PassIndex.Value < passes.Count
                    && requirement.OriginalTessellationSource.PreservesOriginalPipeline
                    && requirement.OriginalTessellationSource.UsesTessellation && requirement.OriginalTessellationSource.UsesGeometry
                    && requirement.OriginalTessellationSource.StereoInstancing
                    && requirement.OriginalTessellationSource.OriginalPipelineStages.SequenceEqual(RetainedMonoShadowStageKinds)
                    && requirement.OriginalTessellationSource.SourceControl == null
                    && requirement.OriginalTessellationSource.StructuredSource == null
                    && requirement.OriginalTessellationSource.OriginalInstanceArrays != null
                    && requirement.OriginalTessellationSource.OriginalInstanceArrays.Count == 0
                    && requirement.OriginalTessellationSource.StaticFirstEye == null
                    && requirement.OriginalTessellationSource.PairedStaticGeometryCorrection == null
                    && requirement.OriginalTessellationSource.NativeFreeStaticCorrection == null
                    && !requirement.OriginalTessellationSource.RuntimeAdmissionAllowed),
                "Retained Mono shadow requires its complete unmixed original five-stage source report.");
            bool legacy = UsesLegacyKeywordSchema(source);
            var pure = typeof(ShaderConversionReport).Assembly;
            var layout = ShaderMetadataAccess.ReadLayout(source, schema.EntrySize, version, true, false);
            Require(!layout.IsMixed, "Retained Mono shadow requires a complete D3D11-only private program table.");
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount && report.OriginalProgramCount > 0, "Retained Mono shadow table differs from its exact report.");
            var covered = new HashSet<int>();
            // Reuse the strict report/native-metadata/camera-correction/topology replay for
            // every complete SPI cohort, including unselected authored camera passes.
            foreach (var group in required.GroupBy(requirement => requirement.PassIndex.Value))
            {
                var pass = passes[group.Key];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 62
                    && !(bool)InvokeProof(pure.GetType("ShaderConversion.ShaderSerializationSchema", true), "ProceduralInstancing", pass),
                    "Retained Mono shadow has an unsupported reported source pass shape.");
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var cohorts = ReadTessellationFeatureCohorts(pass, legacy);
                foreach (var states in cohorts.States)
                {
                    ValidateTessellationGeometryPrograms(source, report, group.Key, states, version);
                    foreach (string stage in RetainedMonoShadowStageNames)
                    {
                        var added = Items(Get(pass, stage), "m_SubPrograms").Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                            && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                        var domain = new HashSet<string>(added.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                        var record = added.Single(candidate => states.All(state => !domain.Contains(state.Key)
                            || Keywords(candidate, names, legacy).Contains(state.Key) == state.Value));
                        covered.Add(Number(record, "m_BlobIndex"));
                    }
                }
            }
            Require(covered.OrderBy(index => index).SequenceEqual(Enumerable.Range(report.OriginalProgramCount, programs.Length - report.OriginalProgramCount)),
                "Retained Mono shadow report has an unqualified compatibility occurrence outside complete replay.");
            var selected = passes[selectedPass];
            var modes = Items(Get(Get(selected, "m_State"), "m_Tags"), "tags").Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).ToArray();
            Require(modes.Length == 1 && modes[0].Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase), "Retained Mono tessellation requires an explicit authored ShadowCaster pass.");
            var nameMap = Items(selected, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var marker = nameMap.Single(pair => pair.Value == SupportContract.Keyword).Key;
            var entries = new List<RetainedMonoShadowEntry>();
            var nativeLayout = pure.GetType("ShaderConversion.OriginalSpiPipelineSourceLayout", true);
            for (int at = 0; at < RetainedMonoShadowStageNames.Length; at++)
            {
                var records = ShaderMetadataAccess.TargetRecords(layout, selected, RetainedMonoShadowStageNames[at])
                    .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToArray();
                var stageRequirements = required.Where(requirement => requirement.PassIndex == selectedPass && requirement.OriginalTessellationSource.Stage == RetainedMonoShadowStageKinds[at])
                    .Select(requirement => requirement.OriginalTessellationSource).ToArray();
                foreach (var reported in stageRequirements)
                {
                    var stereo = records.Single(record => Number(record, "m_BlobIndex") == reported.OriginalProgramIndex);
                    var global = Items(stereo, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(index => nameMap[(long)index.AsInt]).ToArray();
                    var local = legacy ? Array.Empty<string>() : Items(stereo, "m_LocalKeywordIndices").Select(index => nameMap[(long)index.AsInt]).ToArray();
                    var partners = records.Where(record => Number(record, "m_ShaderHardwareTier") == Number(stereo, "m_ShaderHardwareTier")
                        && Number(record, "m_GpuProgramType") == Number(stereo, "m_GpuProgramType")
                        && Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(index => nameMap[(long)index.AsInt]).SequenceEqual(global.Where(key => key != "STEREO_INSTANCING_ON"))
                        && (legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(index => nameMap[(long)index.AsInt]).ToArray()).SequenceEqual(local))
                        .Select(record => Number(record, "m_BlobIndex")).Distinct().OrderBy(index => index).ToArray();
                    Require(partners.SequenceEqual(reported.PairedMonoProgramIndices), "Retained Mono shadow paired source family differs from independent selector/tier replay.");
                }
                var expected = new HashSet<int>(stageRequirements.SelectMany(requirement => requirement.PairedMonoProgramIndices));
                var mono = records.Where(record => !Keywords(record, nameMap, legacy).Contains("STEREO_INSTANCING_ON")
                    && !Keywords(record, nameMap, legacy).Contains(SupportContract.Keyword)).ToArray();
                Require(mono.Length != 0 && mono.Select(record => Number(record, "m_BlobIndex")).OrderBy(index => index).SequenceEqual(expected.OrderBy(index => index)),
                    "Retained Mono shadow cannot omit an original target stage selector, tier or occurrence.");
                foreach (var record in mono)
                {
                    Require(!Keywords(record, nameMap, legacy).Any(IsObjectInstancingSelector), "Retained Mono shadow has no original object-instancing producer.");
                    int index = Number(record, "m_BlobIndex");
                    var envelope = ReadTessellationEnvelope(programs[index], record, nameMap, legacy, schema);
                    byte[] code = envelope.Dxbc;
                    Require(Number(record, "m_GpuProgramType") == new[] { 16, 21, 22, 20, 18 }[at],
                        "Retained Mono tessellation shadow requires its exact native SM5 stage model.");
                    var native = InvokeProof(nativeLayout, "Read", record, (Func<long, string>)(key => nameMap[key]), RetainedMonoShadowStageKinds[at], false, false, false, code);
                    entries.Add(new RetainedMonoShadowEntry { Record = record, Index = index, Stage = RetainedMonoShadowStageKinds[at], Tier = Number(record, "m_ShaderHardwareTier"),
                        Global = envelope.Keywords.ToArray(), Local = envelope.LocalKeywords.ToArray(),
                        Code = code, Plan = (OriginalSpiPipelineStagePlan)ProofMember(native, "Plan"),
                        Buffers = ((IEnumerable)ProofMember(native, "Buffers")).Cast<OriginalSpsSourceBuffer>().ToArray(),
                        Textures = ((IEnumerable)ProofMember(native, "Textures")).Cast<OriginalSpsSourceTexture>().ToArray(),
                        Samplers = ((IEnumerable)ProofMember(native, "Samplers")).Cast<OriginalSpsSourceSampler>().ToArray() });
                }
            }
            Require(entries.Count <= 2048, "Retained Mono shadow stage count exceeds its profile.");
            Require(!entries.SelectMany(entry => entry.Global).Intersect(entries.SelectMany(entry => entry.Local), StringComparer.Ordinal).Any(),
                "Retained Mono shadow cannot merge global and local selector namespaces.");
            bool Compatible(RetainedMonoShadowEntry a, RetainedMonoShadowEntry b)
            {
                var left = entries.Where(entry => entry.Stage == a.Stage).ToArray(); var right = entries.Where(entry => entry.Stage == b.Stage).ToArray();
                var global = new HashSet<string>(left.SelectMany(entry => entry.Global), StringComparer.Ordinal); global.IntersectWith(right.SelectMany(entry => entry.Global));
                var local = new HashSet<string>(left.SelectMany(entry => entry.Local), StringComparer.Ordinal); local.IntersectWith(right.SelectMany(entry => entry.Local));
                return a.Tier == b.Tier && a.Global.Where(global.Contains).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(b.Global.Where(global.Contains).OrderBy(key => key, StringComparer.Ordinal))
                    && a.Local.Where(local.Contains).OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(b.Local.Where(local.Contains).OrderBy(key => key, StringComparer.Ordinal));
            }
            var tuples = new List<RetainedMonoShadowEntry[]>(); var current = new List<RetainedMonoShadowEntry>();
            void Visit(int at)
            {
                if (at == RetainedMonoShadowStageKinds.Length) { Require(tuples.Count < 4096, "Retained Mono shadow complete tuple budget exceeded."); tuples.Add(current.ToArray()); return; }
                foreach (var entry in entries.Where(entry => entry.Stage == RetainedMonoShadowStageKinds[at] && current.All(peer => Compatible(peer, entry))))
                { current.Add(entry); Visit(at + 1); current.RemoveAt(current.Count - 1); }
            }
            Visit(0); Require(tuples.Count != 0 && entries.All(entry => tuples.Any(tuple => tuple.Contains(entry))), "Retained Mono shadow has an orphaned original stage.");
            var repaired = new Dictionary<RetainedMonoShadowEntry, StageConversionResult>();
            foreach (var tuple in tuples)
            {
                var original = D3D11OriginalSpiPipelineSource.ValidateLink(tuple.Select(entry => entry.Code).ToArray(), tuple.Select(entry => entry.Plan).ToArray(), out _);
                var repair = D3D11OriginalSpiPointTopology.Convert(tuple[1].Code, tuple[3].Code);
                Require(!original.Success && repair.Success, "Retained Mono shadow requires its independently demonstrated triangle-to-point contradiction.");
                Require(!repaired.TryGetValue(tuple[1], out var previous) || previous.Program.SequenceEqual(repair.Program), "Retained Mono Hull has conflicting complete GS partners.");
                repaired[tuple[1]] = repair;
                var code = tuple.Select(entry => entry == tuple[1] ? repair.Program : entry.Code).ToArray();
                var linked = D3D11OriginalSpiPipelineSource.ValidateLink(code, tuple.Select(entry => entry.Plan).ToArray(), out _);
                Require(linked.Success, "Retained Mono shadow complete repaired chain cannot replay: " + string.Join("; ", linked.Diagnostics));
            }
            RequireFreshRetainedShadowAliases(source, RetainedShadowBufferAliases(entries.SelectMany(entry => entry.Buffers), nativeBuiltIns), nativeBuiltIns);
            var derived = source.Clone(); var passCopy = Items(Items(Get(derived, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[selectedPass];
            var output = programs.Select(bytes => (byte[])bytes.Clone()).ToList(); var witnesses = new Dictionary<RetainedMonoShadowEntry, PreviewRetainedMonoShadowStage>();
            foreach (string stage in RetainedMonoShadowStageNames)
            {
                var subPrograms = Get(Get(passCopy, stage), "m_SubPrograms");
                var array = subPrograms.TemplateField.IsArray ? subPrograms : Get(subPrograms, "Array");
                var added = new List<AssetTypeValueField>();
                foreach (var entry in entries.Where(entry => entry.Stage == RetainedMonoShadowStageKinds[Array.IndexOf(RetainedMonoShadowStageNames, stage)]))
                {
                    int index = output.Count; var record = entry.Record.Clone(); Get(record, "m_BlobIndex").AsInt = index;
                    var keywordField = Get(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices");
                    var keys = keywordField.TemplateField.IsArray ? keywordField : Get(keywordField, "Array");
                    var key = keys.Children.Count != 0 ? keys.Children[0].Clone() : ValueBuilder.DefaultValueFieldFromArrayTemplate(keys.TemplateField);
                    key.AsInt = checked((int)marker); keys.Children.Add(key); keys.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(keys.Children.Count));
                    var envelope = ReadTessellationEnvelope(programs[entry.Index], entry.Record, nameMap, legacy, schema);
                    byte[] code = entry.Stage == 3 ? repaired[entry].Program : entry.Code;
                    envelope.Dxbc = code;
                    envelope.Keywords = entry.Global.Concat(new[] { SupportContract.Keyword }).ToArray();
                    var aliases = AliasRetainedShadowBindings(passCopy, entry.Record, record, envelope, entry.Buffers, nativeBuiltIns);
                    byte[] encoded = EncodeTessellationEnvelope(envelope); output.Add(encoded); added.Add(record);
                    witnesses.Add(entry, new PreviewRetainedMonoShadowStage(entry.Index, index, entry.Stage, entry.Record, programs[entry.Index], encoded, entry.Code, code,
                        entry.Plan, entry.Global, entry.Local, entry.Buffers, entry.Textures, entry.Samplers,
                        entry.Stage == 3 ? repaired[entry].Report.ChangedOriginalInstructionOffsets : Array.Empty<int>(), aliases));
                }
                array.Children = added; array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(added.Count));
            }
            var privateMode = Items(Get(Get(passCopy, "m_State"), "m_Tags"), "tags").Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase));
            Get(privateMode, "second").AsString = nativeBuiltIns ? "ShadowCaster" : PreviewRetainedMonoTessellationShadowReceipt.PrivateLightMode;
            Get(derived, "m_Name").AsString = privateName; Get(Get(derived, "m_ParsedForm"), "m_Name").AsString = privateName;
            var outputLayout = ShaderMetadataAccess.ReadLayout(derived, schema.EntrySize, version, true, false);
            ShaderMetadataAccess.WritePrograms(outputLayout, output.ToArray());
            byte[] result = derived.WriteToByteArray(bigEndian);
            // Restore the exact changed lists/tag/names/table and recover all source bytes.
            var originalPass = selected;
            foreach (string stage in RetainedMonoShadowStageNames)
            {
                var targetField = Get(Get(passCopy, stage), "m_SubPrograms");
                var originalField = Get(Get(originalPass, stage), "m_SubPrograms");
                var target = targetField.TemplateField.IsArray ? targetField : Get(targetField, "Array");
                var old = originalField.TemplateField.IsArray ? originalField : Get(originalField, "Array");
                target.Children = old.Children; target.Value = old.Value;
            }
            Get(privateMode, "second").AsString = modes[0]; Get(derived, "m_Name").AsString = Get(source, "m_Name").AsString;
            var privateNames = Get(passCopy, "m_NameIndices"); var originalNames = Get(originalPass, "m_NameIndices");
            var privateNameArray = privateNames.TemplateField.IsArray ? privateNames : Get(privateNames, "Array");
            var originalNameArray = originalNames.TemplateField.IsArray ? originalNames : Get(originalNames, "Array");
            privateNameArray.Children = originalNameArray.Children; privateNameArray.Value = originalNameArray.Value;
            Get(Get(derived, "m_ParsedForm"), "m_Name").AsString = Get(Get(source, "m_ParsedForm"), "m_Name").AsString;
            var restoreLayout = ShaderMetadataAccess.ReadLayout(derived, schema.EntrySize, version, true, false);
            ShaderMetadataAccess.WritePrograms(restoreLayout, programs);
            Require(derived.WriteToByteArray(bigEndian).SequenceEqual(source.WriteToByteArray(bigEndian)), "Retained Mono shadow copy changes unrelated source Shader bytes.");
            return new RetainedMonoTessellationShadowPrograms { ShaderBytes = result, Stages = witnesses.Values.OrderBy(stage => stage.CompatibilityProgramIndex).ToArray(),
                Tuples = tuples.Select(tuple => new PreviewRetainedMonoShadowTuple(tuple.Select(entry => witnesses[entry]))).ToArray(), PassCount = passes.Count };
        }
    }
}
