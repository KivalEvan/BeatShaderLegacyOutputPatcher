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
    /// <summary>Immutable lineage for a private retained-Mono five-stage ShadowCaster compatibility Shader.</summary>
    /// <remarks>The exact original conversion report, Shader and Material objects remain authoritative. This receipt
    /// supplies no native input values, light projection, stage delivery, patch draw, shadow atlas or runtime admission.</remarks>
    public sealed class PreviewRetainedMonoTessellationShadowReceipt
    {
        /// <summary>Private scheduling tag on the selected pass only; this is not a URP automatic shadow-pass tag.</summary>
        public const string PrivateLightMode = "ShaderConversionRetainedMonoTessellationShadow";
        private readonly ShaderConversionReport report;
        private readonly string[] features;
        internal PreviewRetainedMonoTessellationShadowReceipt(ShaderConversionReport report, int pass, int passCount,
            long derivedId, string nativeName, string sourceArchive, string archive, string sourceShader, string derivedShader,
            IReadOnlyDictionary<long, string> materials, PreviewMonoShaderContract.RetainedMonoTessellationShadowPrograms proof, bool nativeBuiltIns = false)
        {
            UsesNativeBuiltInBindings = nativeBuiltIns;
            this.report = report; PassIndex = pass; OriginalPassCount = passCount; DerivedShaderPathId = derivedId;
            NativeShaderName = nativeName; SourceArchiveSha256 = sourceArchive; ArchiveSha256 = archive;
            SourceShaderSha256 = sourceShader; DerivedShaderSha256 = derivedShader;
            SourceMaterialSha256 = new ReadOnlyDictionary<long, string>(materials.ToDictionary(pair => pair.Key, pair => pair.Value));
            Stages = Array.AsReadOnly(proof.Stages); Tuples = Array.AsReadOnly(proof.Tuples);
            BufferAliases = Array.AsReadOnly(proof.Stages.SelectMany(stage => stage.BufferAliases)
                .GroupBy(alias => nativeBuiltIns ? alias.Identity : alias.BindingName, StringComparer.Ordinal).Select(group => group.First())
                .OrderBy(alias => nativeBuiltIns ? alias.Identity : alias.BindingName, StringComparer.Ordinal).ToArray());
            features = Stages.SelectMany(stage => stage.GlobalKeywords.Concat(stage.LocalKeywords)).Distinct(StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal).ToArray();
            FeatureKeywords = Array.AsReadOnly(features);
        }
        /// <summary>True when native URP supplies the unchanged original built-in bindings; no explicit buffer bank is permitted.</summary>
        public bool UsesNativeBuiltInBindings { get; }
        /// <summary>Actual selected native pass tag for this artifact's explicit scheduling route.</summary>
        public string NativeLightMode => UsesNativeBuiltInBindings ? "ShadowCaster" : PrivateLightMode;
        /// <summary>Exact member owning the original and added private Shader.</summary>
        public string SerializedFile => report.SerializedFile;
        /// <summary>Unchanged original Shader PathID.</summary>
        public long ShaderPathId => report.ShaderPathId;
        /// <summary>Added private Shader PathID; resolve with the exact member getter, never Shader.Find.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>Original selected ShadowCaster pass index; pass order and count are retained.</summary>
        public int PassIndex { get; }
        /// <summary>Complete unchanged authored pass count.</summary>
        public int OriginalPassCount { get; }
        /// <summary>Deterministic collision-checked private name, used for integrity rather than ownership lookup.</summary>
        public string NativeShaderName { get; }
        /// <summary>Hash of the exact input converted archive.</summary>
        public string SourceArchiveSha256 { get; }
        /// <summary>Hash of the exact archive containing the one added private Shader.</summary>
        public string ArchiveSha256 { get; }
        /// <summary>Hash of the complete unchanged original Shader object.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Hash of the complete independently reproduced private Shader object.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>Complete local Material owner snapshots; their Shader PPtrs and all other bytes are unchanged.</summary>
        public IReadOnlyDictionary<long, string> SourceMaterialSha256 { get; }
        /// <summary>Every retained-Mono candidate and its exact appended envelope, native metadata and DXBC identity.</summary>
        public IReadOnlyList<PreviewRetainedMonoShadowStage> Stages { get; }
        /// <summary>Complete deterministic private alias map, independently reproduced with the appended native envelopes.</summary>
        public IReadOnlyList<PreviewRetainedMonoShadowBufferAlias> BufferAliases { get; }
        /// <summary>Every compatible complete five-stage tuple; no original target cohort is omitted.</summary>
        public IReadOnlyList<PreviewRetainedMonoShadowTuple> Tuples { get; }
        /// <summary>Complete source feature domain, including constant labels but excluding the added compatibility marker.</summary>
        public IReadOnlyList<string> FeatureKeywords { get; }
        /// <summary>Always true: the explicit Hull topology approximation can change density or placement.</summary>
        public bool MayChangeDensityAndPlacement => true;
        /// <summary>Always false; producer, ownership, draw, device and shadow scheduling contracts remain separate.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Selects one exact complete tuple without choosing a default selector or hardware tier.</summary>
        /// <param name="featureStates">Every FeatureKeywords key exactly once, with the requested original native state.</param>
        /// <param name="hardwareTier">Exact original native tier annotation, from zero through three.</param>
        /// <returns>The unique complete VS/HS/DS/GS/PS tuple for those states and tier.</returns>
        /// <exception cref="ArgumentNullException">The selector map is null.</exception>
        /// <exception cref="InvalidDataException">A state is missing/extra, or the tuple is absent or ambiguous.</exception>
        /// <remarks>The owned private Material must separately enable ASSET_PIPELINE_COMPATIBILITY, disable viewer stereo
        /// and object instancing, and preserve strict native variant selection. This method does not change a Material.</remarks>
        public PreviewRetainedMonoShadowTuple SelectPrograms(IReadOnlyDictionary<string, bool> featureStates, int hardwareTier)
        {
            if (featureStates == null) throw new ArgumentNullException(nameof(featureStates));
            Require(hardwareTier >= 0 && hardwareTier <= 3 && featureStates.Count == features.Length
                && features.All(featureStates.ContainsKey), "Retained Mono shadow requires its complete exact feature domain and native tier.");
            var domains = Stages.GroupBy(stage => stage.Stage).ToDictionary(group => group.Key,
                group => new HashSet<string>(group.SelectMany(stage => stage.GlobalKeywords.Concat(stage.LocalKeywords)), StringComparer.Ordinal));
            var selected = Tuples.Where(tuple => tuple.Stages.All(stage => stage.HardwareTier == hardwareTier
                && featureStates.All(state => !domains[stage.Stage].Contains(state.Key)
                    || (stage.GlobalKeywords.Contains(state.Key) || stage.LocalKeywords.Contains(state.Key)) == state.Value))).ToArray();
            Require(selected.Length == 1, "Retained Mono shadow has no unique complete original selector/tier tuple.");
            return selected[0];
        }

        /// <summary>Replays the complete report and private Shader against the exact delivered archive snapshot.</summary>
        /// <param name="artifactBytes">Exact bytes returned by the creating artifact; composition needs a separate receipt.</param>
        /// <param name="exactReport">The same immutable conversion report instance used by Create.</param>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Archive, member, Shader, Material owners, program cohort or provenance differs.</exception>
        /// <remarks>This is CPU archive evidence. It neither observes native buffer words nor proves GPU delivery.</remarks>
        public void ValidateArchive(byte[] artifactBytes, ShaderConversionReport exactReport)
        {
            if (artifactBytes == null || exactReport == null) throw new ArgumentNullException();
            Require(ReferenceEquals(exactReport, report), "Retained Mono shadow requires its exact original conversion report instance.");
            Require(artifactBytes.Length >= 32 && artifactBytes.Length <= 512 * 1024 * 1024
                && PreviewCameraCaptureArtifact.Hash(artifactBytes) == ArchiveSha256,
                "Retained Mono shadow archive differs from its exact private artifact.");
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(artifactBytes, 256 * 1024 * 1024, 4096);
                int index = raw.FindIndex(member => member.Name == SerializedFile);
                Require(index >= 0, "Retained Mono shadow report member is absent.");
                var bundle = manager.LoadBundleFile(new MemoryStream(artifactBytes, false), "retained-mono-shadow-replay", true);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var source = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == ShaderPathId);
                var derived = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == DerivedShaderPathId);
                Require(PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, source)) == SourceShaderSha256
                    && PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, derived)) == DerivedShaderSha256,
                    "Retained Mono shadow original or private Shader identity differs.");
                var owners = PreviewRetainedMonoTessellationShadowArtifact.ReadOwners(assets, manager, ShaderPathId);
                Require(owners.Count == SourceMaterialSha256.Count && owners.All(pair => SourceMaterialSha256.TryGetValue(pair.Key, out var hash)
                    && PreviewCameraCaptureArtifact.Hash(pair.Value) == hash), "Retained Mono shadow complete original Material owner set differs.");
                var tree = manager.GetBaseField(assets, source);
                var replay = PreviewMonoShaderContract.BuildRetainedMonoTessellationShadow(tree, report, assets.file.Metadata.UnityVersion,
                    PassIndex, NativeShaderName, assets.file.Header.Endianness, true, UsesNativeBuiltInBindings);
                Require(replay.PassCount == OriginalPassCount && PreviewCameraCaptureArtifact.Hash(replay.ShaderBytes) == DerivedShaderSha256
                    && replay.Stages.Select(StageIdentity).SequenceEqual(Stages.Select(StageIdentity))
                    && replay.Tuples.Select(TupleIdentity).SequenceEqual(Tuples.Select(TupleIdentity)),
                    "Retained Mono shadow full original report or private cohort cannot independently replay.");
            }
            finally { manager.UnloadAll(); }
        }
        private static string StageIdentity(PreviewRetainedMonoShadowStage stage) => string.Join(":", stage.Stage,
            stage.OriginalProgramIndex, stage.CompatibilityProgramIndex, stage.HardwareTier, stage.SourceRecordSha256,
            stage.SourceEnvelopeSha256, stage.DerivedEnvelopeSha256, stage.SourceDxbcSha256, stage.DerivedDxbcSha256,
            string.Join("|", stage.BufferAliases.Select(alias => alias.Identity)));
        private static string TupleIdentity(PreviewRetainedMonoShadowTuple tuple) => string.Join("|", tuple.Stages.Select(StageIdentity));
        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }

    /// <summary>Owned bounded archive adding one explicitly repaired retained-Mono five-stage ShadowCaster Shader.</summary>
    /// <remarks>Only the private selected pass exposes the new Mono compatibility records, layout-specific external buffer
    /// aliases and private scheduling tag. Authored native Material groups are not aliased.
    /// Every original object, Material PPtr and original program is preserved. All other authored passes of the private
    /// Shader retain their exact source bytes. Native input and shadow producers remain unqualified.</remarks>
    public sealed class PreviewRetainedMonoTessellationShadowArtifact
    {
        private readonly byte[] bytes;
        private PreviewRetainedMonoTessellationShadowArtifact(byte[] bytes, PreviewRetainedMonoTessellationShadowReceipt receipt)
        { this.bytes = bytes; Receipt = receipt; }
        /// <summary>Exact source, complete cohort and independent replay witness.</summary>
        public PreviewRetainedMonoTessellationShadowReceipt Receipt { get; }
        /// <summary>Hash of the complete input archive.</summary>
        public string OriginalSha256 => Receipt.SourceArchiveSha256;
        /// <summary>Hash of the complete private artifact archive.</summary>
        public string Sha256 => Receipt.ArchiveSha256;
        /// <summary>Returns a caller-owned independent copy of the artifact bytes.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();

        /// <summary>Adds a private Shader only after complete original SPI/report replay and independent Mono topology/link proof.</summary>
        /// <param name="convertedBytes">Exact bounded converted archive retaining the complete original Shader and Material owners.</param>
        /// <param name="report">Exact original five-stage preserved-source conversion report instance.</param>
        /// <param name="passIndex">Explicit authored ShadowCaster pass; no pass is inferred or removed.</param>
        /// <param name="allowPointOutputRepair">Explicit approval of the existing triangle-Hull to point-GS approximation.</param>
        /// <returns>An independent archive containing one new Shader and an immutable replay receipt.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Bounds, source/report identity, stage pairing, full link or preservation disagrees.</exception>
        /// <exception cref="NotSupportedException">The original source shape has no supported retained-Mono proof.</exception>
        /// <remarks>No report, original object or property value is rewritten. Depth and Cube cohorts are independently linked;
        /// their structural presence does not authorize any light kind, atlas layout, Material binding or native draw.</remarks>
        public static PreviewRetainedMonoTessellationShadowArtifact Create(byte[] convertedBytes, ShaderConversionReport report,
            int passIndex, bool allowPointOutputRepair)
            => CreateCore(convertedBytes, report, passIndex, allowPointOutputRepair, false);

        /// <summary>Builds the same authenticated retained-MONO chain for native URP renderer-list scheduling.</summary>
        /// <param name="convertedBytes">Exact converted archive; original objects and program prefix are retained.</param>
        /// <param name="report">The exact original report instance for the owning Shader.</param>
        /// <param name="passIndex">Unique original directional ShadowCaster index from stored pass metadata.</param>
        /// <param name="allowPointOutputRepair">Explicit existing point-topology approximation opt-in.</param>
        /// <returns>A separately named private artifact retaining original built-in binding names and the ShadowCaster role.</returns>
        /// <remarks>This does not enable a renderer. Native source ownership, scene eligibility and camera/retirement gates remain required.
        /// The existing Create method retains its explicit-bank bytes and private tag.</remarks>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">Source, complete stage chain, layout or preservation differs.</exception>
        /// <exception cref="NotSupportedException">The retained source requires an unavailable producer.</exception>
        public static PreviewRetainedMonoTessellationShadowArtifact CreateForNativeRenderer(byte[] convertedBytes, ShaderConversionReport report,
            int passIndex, bool allowPointOutputRepair)
            => CreateCore(convertedBytes, report, passIndex, allowPointOutputRepair, true);

        private static PreviewRetainedMonoTessellationShadowArtifact CreateCore(byte[] convertedBytes, ShaderConversionReport report,
            int passIndex, bool allowPointOutputRepair, bool nativeBuiltIns)
        {
            if (convertedBytes == null || report == null) throw new ArgumentNullException();
            Require(convertedBytes.Length >= 32 && convertedBytes.Length <= 512 * 1024 * 1024, "Retained Mono shadow archive exceeds its byte bound.");
            Require(allowPointOutputRepair, "Retained Mono shadow requires explicit point-output approximation approval.");
            var source = (byte[])convertedBytes.Clone();
            string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                int index = raw.FindIndex(member => member.Name == report.SerializedFile);
                Require(index >= 0, "Retained Mono shadow report member is absent.");
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "retained-mono-shadow-input", true);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var expected = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                var tree = manager.GetBaseField(assets, info);
                Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(expected[info.PathId]),
                    "Retained Mono shadow source Shader cannot round-trip exactly.");
                var owners = ReadOwners(assets, manager, report.ShaderPathId);
                Require(owners.Count > 0, "Retained Mono shadow requires its complete local stored Material owners.");
                long derivedId = long.MinValue;
                while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                string nativeName = "Hidden/ShaderConversionPreview/RetainedMonoTessellationShadow/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                    sourceHash + "\n" + report.SerializedFile + "\n" + report.ShaderPathId.ToString(CultureInfo.InvariantCulture)
                    + "\n" + passIndex.ToString(CultureInfo.InvariantCulture) + (nativeBuiltIns ? "\nnative-shadow-builtins-v1" : "\nshadow-cb-alias-v1")));
                Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == nativeName),
                    "Retained Mono shadow deterministic private name already exists.");
                var proof = PreviewMonoShaderContract.BuildRetainedMonoTessellationShadow(tree, report, assets.file.Metadata.UnityVersion,
                    passIndex, nativeName, assets.file.Header.Endianness, allowPointOutputRepair, nativeBuiltIns);
                var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                    ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                added.SetNewData(proof.ShaderBytes); assets.file.AssetInfos.Add(added); expected.Add(derivedId, proof.ShaderBytes);
                using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                byte[] output = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "retained-mono-shadow-output", true);
                var result = manager.LoadAssetsFileFromBundle(reopened, index, false);
                Require(result.file.AssetInfos.Count == expected.Count, "Retained Mono shadow changes object count outside its one private Shader addition.");
                foreach (var item in result.file.AssetInfos)
                    Require(expected.TryGetValue(item.PathId, out var bytes) && PreviewNativeSchedulingArtifact.ReadObject(result.file, item).SequenceEqual(bytes),
                        "Retained Mono shadow changes an original object or unexpected payload.");
                var receipt = new PreviewRetainedMonoTessellationShadowReceipt(report, passIndex, proof.PassCount, derivedId, nativeName,
                    sourceHash, PreviewCameraCaptureArtifact.Hash(output), PreviewCameraCaptureArtifact.Hash(expected[info.PathId]),
                    PreviewCameraCaptureArtifact.Hash(proof.ShaderBytes), owners.ToDictionary(pair => pair.Key, pair => PreviewCameraCaptureArtifact.Hash(pair.Value)), proof, nativeBuiltIns);
                return new PreviewRetainedMonoTessellationShadowArtifact(output, receipt);
            }
            finally { manager.UnloadAll(); }
        }

        internal static Dictionary<long, byte[]> ReadOwners(AssetsFileInstance assets, AssetsManager manager, long shader)
        {
            var owners = new Dictionary<long, byte[]>();
            foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Material))
            {
                var material = manager.GetBaseField(assets, info);
                var pointer = PreviewMonoShaderContract.Get(material, "m_Shader");
                if (PreviewMonoShaderContract.Number(pointer, "m_FileID") == 0
                    && PreviewMonoShaderContract.Get(pointer, "m_PathID").AsLong == shader)
                    owners.Add(info.PathId, PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
            }
            return owners;
        }
        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }
}
