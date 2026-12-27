using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Exact source and private Shader lineage for equivalent native camera-variant candidates.</summary>
    /// <remarks>This receipt grants no input producer, renderer admission or strict-variant override. The original report and Shader remain unchanged.</remarks>
    public sealed class PreviewNativeVariantSelectionReceipt
    {
        internal readonly ShaderConversionReport Report;
        internal readonly IReadOnlyDictionary<string, int> PropertyTypes;
        internal readonly PreviewMonoShaderContract.NativeMaterialGroup MaterialGroup;
        internal readonly string[] Features, UnexposedInputs;
        internal readonly bool SinglePassNativeInputs;
        internal readonly bool NativeRendererPropertyBlocks, CompleteNativeAuthoredCameraPasses;
        internal readonly int NativeAuthoredPrimaryPassCount;
        internal readonly string NativeVertexInputClassSha256;
        internal readonly PreviewNativeVariantMaterialPolicy NativeMaterialPolicy;
        internal readonly bool RetainsOriginalInstancingCapability, RetainedSourceWithoutObjectInstancing;
        internal PreviewNativeVariantSelectionReceipt(ShaderConversionReport report, long derivedId, string nativeName,
            string sourceHash, string derivedHash, PreviewMonoShaderContract.NativeVariantEquivalence proof, IReadOnlyDictionary<long, string> materials)
        {
            Report = report; DerivedShaderPathId = derivedId; NativeShaderName = nativeName;
            SourceShaderSha256 = sourceHash; DerivedShaderSha256 = derivedHash;
            CameraPassIndices = Array.AsReadOnly(proof.Passes); StoredLocalMaterialIds = Array.AsReadOnly(proof.Owners);
            Stages = Array.AsReadOnly(proof.Stages);
            PropertyTypes = proof.Properties.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            MaterialGroup = proof.MaterialGroup; SinglePassNativeInputs = proof.SinglePassNativeInputs; Features = proof.Features; UnexposedInputs = proof.UnexposedInputs;
            NativeMaterialPolicy = proof.NativeMaterialPolicy;
            NativeRendererPropertyBlocks = proof.NativeRendererPropertyBlocks;
            CompleteNativeAuthoredCameraPasses = proof.CompleteNativeAuthoredCameraPasses;
            NativeAuthoredPrimaryPassCount = proof.NativeAuthoredPrimaryPassCount;
            if (PreviewNativeVariantMaterialPolicy.Requires(MaterialGroup) != (NativeMaterialPolicy != null)
                || NativeMaterialPolicy != null && !NativeMaterialPolicy.Matches(proof, report, sourceHash))
                throw new InvalidDataException("Native variant material policy lacks its complete source-family certificate.");
            RetainsOriginalInstancingCapability = proof.RetainsOriginalInstancingCapability;
            RetainedSourceWithoutObjectInstancing = proof.RetainedSourceWithoutObjectInstancing;
            if (RetainsOriginalInstancingCapability != RetainedSourceWithoutObjectInstancing
                || RetainedSourceWithoutObjectInstancing && (!SinglePassNativeInputs || proof.Captures?.Length > 0))
                throw new InvalidDataException("Native variant capability policy requires its complete non-object-instanced single-pass source witness.");
            CapturePasses = Array.AsReadOnly(proof.Captures ?? Array.Empty<PreviewCameraCapturePlan>());
            EquivalentKeywords = Array.AsReadOnly(proof.EquivalentKeywords ?? Array.Empty<string>());
            RepresentativeStates = proof.RepresentativeStates == null ? null : new ReadOnlyDictionary<string, bool>(
                proof.RepresentativeStates.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
            RequiredFeatureStates = new ReadOnlyDictionary<string, bool>((proof.RepresentativeStates ?? new Dictionary<string, bool>())
                .Where(pair => !EquivalentKeywords.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
            SourceMaterialSha256 = new ReadOnlyDictionary<long, string>(materials.ToDictionary(pair => pair.Key, pair => pair.Value));
            if (CompleteNativeAuthoredCameraPasses)
                NativeVertexInputClassSha256 = PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(SourceShaderSha256 + ":" + DerivedShaderSha256
                    + ":" + string.Join(";", Stages.Select(stage => stage.PassIndex + ":" + stage.Stage + ":"
                        + string.Join(",", stage.ProgramIndices) + ":" + stage.DxbcSha256 + ":" + stage.EnvelopeSha256 + ":" + stage.MetadataSha256
                        + ":" + string.Join(",", stage.OriginalProgramIndices) + ":" + stage.OriginalDxbcSha256
                        + ":" + stage.OriginalEnvelopeSha256 + ":" + stage.OriginalMetadataSha256))));
        }
        /// <summary>Exact original report member containing both Shader objects.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Unchanged original Shader identity.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>Added private Shader identity, resolved only through its owning member getter.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>Collision-checked private name recorded for integrity, never used to resolve ownership.</summary>
        public string NativeShaderName { get; }
        /// <summary>Complete unchanged original Shader object hash.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Complete added private Shader object hash.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>Every qualified primary camera pass, in authored order.</summary>
        public IReadOnlyList<int> CameraPassIndices { get; }
        /// <summary>Original local Material identities pointing to the unchanged source Shader.</summary>
        public IReadOnlyList<long> StoredLocalMaterialIds { get; }
        /// <summary>Exact unchanged stored Material object hashes backing defaults and unexposed-input policy.</summary>
        public IReadOnlyDictionary<long, string> SourceMaterialSha256 { get; }
        /// <summary>Complete executable, envelope and serialized ABI equality witnesses for each retained camera stage.</summary>
        public IReadOnlyList<PreviewEquivalentCameraStage> Stages { get; }

        /// <summary>Audited original capture records and native continuation mapping; empty for an ordinary function-equivalence class.</summary>
        public IReadOnlyList<PreviewCameraCapturePlan> CapturePasses { get; }
        /// <summary>Selector labels proved neutral within the complete original and added class under this receipt's required selector guards. No label is enabled or given a default.</summary>
        public IReadOnlyList<string> EquivalentKeywords { get; }
        /// <summary>Every effective feature selector and disjoint partition guard constrained by this function class; empty for a complete equivalent union.</summary>
        public IReadOnlyDictionary<string, bool> RequiredFeatureStates { get; }
        internal readonly IReadOnlyDictionary<string, bool> RepresentativeStates;
        internal bool IsCapture => CapturePasses.Count != 0;
        internal bool AcceptsStates(IReadOnlyDictionary<string, bool> states) => RepresentativeStates == null
            || states.Count == RepresentativeStates.Count && states.All(pair => RepresentativeStates.ContainsKey(pair.Key)
                && (EquivalentKeywords.Contains(pair.Key) || RepresentativeStates[pair.Key] == pair.Value));

        internal void ValidateSource(byte[] source, ShaderConversionReport report)
        {
            if (!ReferenceEquals(report, Report)) throw new InvalidDataException("Native variant closure requires its exact original conversion report instance.");
            NativeMaterialPolicy?.ValidateSource(source, report, SourceShaderSha256);
            PreviewMonoShaderContract.WithNativeVariantTree(source, report, (tree, assets, manager) =>
            {
                var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == ShaderPathId);
                if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, info)) != SourceShaderSha256)
                    throw new InvalidDataException("Native variant closure belongs to another original Shader object.");
                if (RetainsOriginalInstancingCapability != RetainedSourceWithoutObjectInstancing
                    || RetainedSourceWithoutObjectInstancing && (!SinglePassNativeInputs || IsCapture
                        || !PreviewMonoShaderContract.HasRetainedSourceWithoutObjectInstancing(tree, assets, report)))
                    throw new InvalidDataException("Native variant capability policy lost its exact complete source absence witness.");
                foreach (var material in SourceMaterialSha256)
                {
                    var owner = assets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == material.Key);
                    if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, owner)) != material.Value)
                        throw new InvalidDataException("Native variant closure belongs to another stored Material default/input snapshot.");
                }
                return true;
            });
        }
    }

    /// <summary>Per-stage equivalence of every candidate left available to native closest-variant selection.</summary>
    public sealed class PreviewEquivalentCameraStage
    {
        internal readonly string[][] Selectors;
        internal PreviewEquivalentCameraStage(int pass, string stage, int[] programs, string code, string envelope, string abi, string[][] selectors,
            int[] originals = null, string originalCode = null, string originalEnvelope = null, string originalMetadata = null,
            int[] hardwareTiers = null, bool tierNeutralMetadata = false)
        { OriginalProgramIndices = Array.AsReadOnly(originals ?? Array.Empty<int>()); OriginalDxbcSha256 = originalCode;
            OriginalEnvelopeSha256 = originalEnvelope; OriginalMetadataSha256 = originalMetadata; PassIndex = pass; Stage = stage; ProgramIndices = Array.AsReadOnly(programs); DxbcSha256 = code; EnvelopeSha256 = envelope; MetadataSha256 = abi;
            if (tierNeutralMetadata && (hardwareTiers == null || hardwareTiers.Length != programs.Length
                || hardwareTiers.Distinct().Count() < 2 || hardwareTiers.Any(tier => tier < 0 || tier > 3))
                || !tierNeutralMetadata && hardwareTiers != null)
                throw new InvalidDataException("Tier-neutral stage metadata requires its complete retained native tier annotations.");
            TierNeutralMetadata = tierNeutralMetadata;
            HardwareTiers = Array.AsReadOnly(hardwareTiers ?? Array.Empty<int>());
            Selectors = selectors.Select(keys => (string[])keys.Clone()).ToArray();
            CandidateKeywords = Array.AsReadOnly(Selectors.Select(keys => (IReadOnlyList<string>)Array.AsReadOnly((string[])keys.Clone())).ToArray()); }

        internal bool HasExactSelection(IReadOnlyDictionary<string, bool> states)
        {
            var domain = new HashSet<string>(Selectors.SelectMany(keys => keys), StringComparer.Ordinal);
            return Selectors.Any(keys => states.All(state => !domain.Contains(state.Key) || keys.Contains(state.Key) == state.Value));
        }
        /// <summary>Complete added selector labels in the same order as ProgramIndices; the engine retains native selection and strict matching.</summary>
        public IReadOnlyList<IReadOnlyList<string>> CandidateKeywords { get; }
        /// <summary>Exact original program associated with each added candidate, in the same order as ProgramIndices.</summary>
        public IReadOnlyList<int> OriginalProgramIndices { get; }
        /// <summary>Common full original DXBC hash for a qualified function-equivalence class.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Common original envelope hash after clearing only keyword arrays.</summary>
        public string OriginalEnvelopeSha256 { get; }
        /// <summary>Common original record hash after clearing program/keyword indices and, only when TierNeutralMetadata is true, the retained tier annotation.</summary>
        public string OriginalMetadataSha256 { get; }
        /// <summary>True when complete source and added function/envelope/ABI equality also proves every retained hardware tier neutral. Raw tier annotations remain unchanged in the archive.</summary>
        public bool TierNeutralMetadata { get; }
        /// <summary>Retained native hardware tier for each ProgramIndices entry when TierNeutralMetadata is true; otherwise empty. Original/added paired annotations are equal.</summary>
        public IReadOnlyList<int> HardwareTiers { get; }
        /// <summary>Original authored camera pass index.</summary>
        public int PassIndex { get; }
        /// <summary>Serialized vertex or fragment stage field name.</summary>
        public string Stage { get; }
        /// <summary>Complete retained candidate indices in the unchanged full program table.</summary>
        public IReadOnlyList<int> ProgramIndices { get; }
        /// <summary>Common complete DXBC hash for every retained candidate.</summary>
        public string DxbcSha256 { get; }
        /// <summary>Complete program envelope hash after clearing only keyword arrays.</summary>
        public string EnvelopeSha256 { get; }
        /// <summary>Complete stage-record hash after clearing its program index, keyword-index arrays and, only when TierNeutralMetadata is true, the retained tier annotation.</summary>
        public string MetadataSha256 { get; }
    }

    /// <summary>Private added Shader objects exposing only proved equivalent added-SPI camera records.</summary>
    /// <remarks>All pre-existing objects, PPtrs and complete program tables remain unchanged. Other authored passes remain byte-identical.
    /// The engine keeps its native keyword selection and strict matching policy. A strict missing variant must remain a reported failure.</remarks>
    public sealed partial class PreviewNativeVariantSelectionArtifact
    {
        private readonly byte[] bytes;
        private PreviewNativeVariantSelectionArtifact(byte[] bytes, string source, PreviewNativeVariantSelectionReceipt[] receipts)
        { this.bytes = bytes; OriginalSha256 = source; Sha256 = PreviewCameraCaptureArtifact.Hash(bytes); Receipts = Array.AsReadOnly(receipts); }
        /// <summary>Hash of the complete archive immediately before this derivative.</summary>
        public string OriginalSha256 { get; }
        /// <summary>Hash of the archive containing the added private Shader objects.</summary>
        public string Sha256 { get; }
        /// <summary>Immutable exact source and candidate-closure lineage.</summary>
        public IReadOnlyList<PreviewNativeVariantSelectionReceipt> Receipts { get; }
        /// <summary>Returns an independent caller-owned copy of the derivative bytes.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();
        internal byte[] Snapshot => bytes;

        /// <summary>Adds private copies for complete equal-function camera-stage classes without changing feature keywords.</summary>
        /// <param name="convertedBytes">Owned converted archive or a separately audited preview derivative whose original Shader objects are retained.</param>
        /// <param name="reports">Exact original conversion report instances. Unsupported profiles stay unchanged; ambiguous function ownership rejects. Ordinary single-camera SPS feature profiles retain their existing input policy and conditional class guards.</param>
        /// <returns>An independent bounded archive and exact class receipts. Original records and labels remain unchanged. Native strict matching remains authoritative; no native handles, new input services or rendering admission are created.</returns>
        /// <exception cref="ArgumentNullException">The source, report collection or a report is null.</exception>
        /// <exception cref="InvalidDataException">Archive bounds, source/report identity, executable structure or preservation checks disagree.</exception>
        public static PreviewNativeVariantSelectionArtifact Create(byte[] convertedBytes, IEnumerable<ShaderConversionReport> reports)
        {
            if (convertedBytes == null || reports == null) throw new ArgumentNullException();
            var source = (byte[])convertedBytes.Clone();
            Require(source.Length >= 32 && source.Length <= 512 * 1024 * 1024, "Native variant artifact exceeds bounded archive limits.");
            var selected = reports.ToArray();
            if (selected.Any(report => report == null)) throw new ArgumentNullException(nameof(reports));
            selected = selected.Where(report => report.StageConversions.Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing)).Distinct()
                .OrderBy(report => report.SerializedFile, StringComparer.Ordinal).ThenBy(report => report.ShaderPathId).ToArray();
            Require(selected.GroupBy(report => new { report.SerializedFile, report.ShaderPathId }).All(group => group.Count() == 1),
                "Native variant source identity has multiple report instances.");
            string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            var receipts = new List<PreviewNativeVariantSelectionReceipt>();
            if (selected.Length == 0) return new PreviewNativeVariantSelectionArtifact(source, sourceHash, receipts.ToArray());
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "native-variant-input", true);
                foreach (var group in selected.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Native variant report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        var proofs = PreviewMonoShaderContract.ReadNativeVariantClasses(source, report, tree, assets, manager);
                        foreach (var proof in proofs)
                        {
                            Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Native variant source Shader does not roundtrip exactly.");
                            long derivedId = long.MinValue;
                            while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                            string nativeName = "Hidden/ShaderConversionPreview/EquivalentVariants/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                                sourceHash + "\n" + group.Key + "\n" + info.PathId.ToString(CultureInfo.InvariantCulture)
                                + (proof.RepresentativeStates == null ? "" : "\n" + string.Join(";", proof.Stages.Select(stage => stage.PassIndex + ":" + stage.Stage + ":" + string.Join(",", stage.ProgramIndices)))
                                + "\n" + string.Join(";", proof.RepresentativeStates.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value)))));
                            Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == nativeName),
                                "Native variant derivative already exists; do not apply it twice.");
                            var derived = tree.Clone();
                            derived["m_Name"].AsString = nativeName;
                            PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(derived, "m_ParsedForm"), "m_Name").AsString = nativeName;
                            var passes = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(derived, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                            foreach (var stage in proof.Stages)
                            {
                                var array = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(passes[stage.PassIndex], stage.Stage), "m_SubPrograms")["Array"];
                                var indices = new HashSet<int>(stage.ProgramIndices);
                                array.Children = array.Children.Where(record => indices.Contains(PreviewMonoShaderContract.Number(record, "m_BlobIndex"))).ToList();
                                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                            }
                            byte[] changed = derived.WriteToByteArray(assets.file.Header.Endianness);
                            // Restoring only the filtered record arrays and private names must recover the complete original object.
                            derived["m_Name"].AsString = tree["m_Name"].AsString;
                            PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(derived, "m_ParsedForm"), "m_Name").AsString = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_Name").AsString;
                            var originalPasses = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                            foreach (var stage in proof.Stages)
                            {
                                var target = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(passes[stage.PassIndex], stage.Stage), "m_SubPrograms")["Array"];
                                var original = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(originalPasses[stage.PassIndex], stage.Stage), "m_SubPrograms")["Array"];
                                target.Children = original.Children; target.Value = original.Value;
                            }
                            Require(derived.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Native variant derivative changes bytes outside recorded camera lists and private names.");
                            receipts.Add(new PreviewNativeVariantSelectionReceipt(report, derivedId, nativeName, PreviewCameraCaptureArtifact.Hash(objects[info.PathId]),
                                PreviewCameraCaptureArtifact.Hash(changed), proof, proof.Owners.ToDictionary(owner => owner,
                                    owner => PreviewCameraCaptureArtifact.Hash(objects[owner]))));
                            var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                                ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                            added.SetNewData(changed); assets.file.AssetInfos.Add(added); objects.Add(derivedId, changed);
                        }
                    }
                    if (!receipts.Any(receipt => receipt.SerializedFile == group.Key)) continue;
                    expected.Add(group.Key, objects);
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                }
                if (receipts.Count == 0) return new PreviewNativeVariantSelectionArtifact(source, sourceHash, receipts.ToArray());
                var output = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "native-variant-output", true);
                foreach (var pair in expected)
                {
                    int index = raw.FindIndex(member => member.Name == pair.Key);
                    var assets = manager.LoadAssetsFileFromBundle(reopened, index, false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count, "Native variant derivative changes object count outside its additions.");
                    foreach (var info in assets.file.AssetInfos)
                        Require(pair.Value.TryGetValue(info.PathId, out var bytes) && PreviewNativeSchedulingArtifact.ReadObject(assets.file, info).SequenceEqual(bytes),
                            "Native variant derivative changes an original object or unexpected bytes.");
                }
                return new PreviewNativeVariantSelectionArtifact(output, sourceHash, receipts.ToArray());
            }
            finally { manager.UnloadAll(); }
        }

        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }
}
