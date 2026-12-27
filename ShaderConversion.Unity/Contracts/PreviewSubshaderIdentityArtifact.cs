using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Exact private SubShader-tag lineage. It grants no input provider or alternate-pass scheduling privilege.</summary>
    public sealed class PreviewSubshaderIdentityReceipt
    {
        internal readonly ShaderConversionReport Report;
        internal PreviewSubshaderIdentityReceipt(ShaderConversionReport report, string originalShader, string inputShader,
            string derivedShader, string tag, string[] values)
        { Report = report; SourceShaderSha256 = originalShader; InputShaderSha256 = inputShader; DerivedShaderSha256 = derivedShader;
            TagName = tag; Values = Array.AsReadOnly(values); }
        /// <summary>Exact converted report member.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Unchanged signed Shader object identity.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>Complete original converted Shader object hash, before any separate capture derivative.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Complete Shader object hash immediately before these private tags.</summary>
        public string InputShaderSha256 { get; }
        /// <summary>Complete Shader object hash after appending only these tags.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>Collision-checked private key, independent of Shader and asset names.</summary>
        public string TagName { get; }
        /// <summary>Distinct values in authored SubShader order. Only value zero may identify the supported primary.</summary>
        public IReadOnlyList<string> Values { get; }

        internal void ValidateSource(byte[] originalArtifact, PreviewMonoShaderContract contract)
        {
            if (contract == null || !ReferenceEquals(contract.Report, Report))
                throw new InvalidDataException("SubShader identity requires its exact conversion report instance.");
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(originalArtifact, false), "subshader-identity-source-check", true);
                int index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                    .Single(i => bundle.file.GetFileName(i) == SerializedFile);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(i => i.PathId == ShaderPathId);
                if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, info)) != SourceShaderSha256)
                    throw new InvalidDataException("SubShader identity receipt belongs to another original Shader object.");
            }
            finally { manager.UnloadAll(); }
        }

        internal void ValidateTags(Shader shader)
        {
            if (!shader || shader.subshaderCount < Values.Count)
                throw new NotSupportedException("The identity-tagged native Shader has fewer authored SubShaders than its receipt.");
            var tag = new ShaderTagId(TagName);
            for (int index = 0; index < Values.Count; index++)
                if (shader.FindSubshaderTagValue(index, tag).name != Values[index])
                    throw new NotSupportedException("Native SubShader identity tags differ from their exact derivative receipt.");
            for (int index = Values.Count; index < shader.subshaderCount; index++)
                if (!string.IsNullOrEmpty(shader.FindSubshaderTagValue(index, tag).name))
                    throw new NotSupportedException("A native appended fallback SubShader carries the private identity key; primary identity is ambiguous.");
        }
    }

    /// <summary>Owned preview-only archive copy appending private identity tags to multi-SubShader converted Shaders.</summary>
    /// <remarks>Every original object identity, executable, property, state, original tag and Material byte is retained.
    /// Reversing only the recorded tag additions recovers each complete input Shader object byte for byte.</remarks>
    public sealed class PreviewSubshaderIdentityArtifact
    {
        private readonly byte[] bytes;
        private PreviewSubshaderIdentityArtifact(byte[] bytes, string source, PreviewSubshaderIdentityReceipt[] receipts)
        { this.bytes = bytes; OriginalSha256 = source; Sha256 = PreviewCameraCaptureArtifact.Hash(bytes); Receipts = Array.AsReadOnly(receipts); }
        /// <summary>Hash immediately before the private tag additions.</summary>
        public string OriginalSha256 { get; }
        /// <summary>Hash of the archive copy delivered to native loading.</summary>
        public string Sha256 { get; }
        /// <summary>Exact Shader identities and reversible metadata lineage.</summary>
        public IReadOnlyList<PreviewSubshaderIdentityReceipt> Receipts { get; }
        /// <summary>Returns a caller-owned copy of the derivative.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();
        internal byte[] Snapshot => bytes;

        /// <summary>Appends one distinct private identity tag per authored SubShader on selected converted Shaders with multiple SubShaders.</summary>
        /// <param name="originalConvertedBytes">Original report artifact, unchanged.</param>
        /// <param name="reports">Exact unchanged conversion reports. Reports do not authorize alternate SubShader execution.</param>
        /// <param name="capture">Optional separately audited capture derivative from exactly this original archive.</param>
        /// <param name="scheduling">Optional separately audited scheduling derivative of capture, or of the original when capture is absent.</param>
        /// <returns>An independent copy with immutable receipts. No native resource is created.</returns>
        /// <exception cref="ArgumentNullException">An input or selected report is null.</exception>
        /// <exception cref="InvalidDataException">Bounds, report/object identity, roundtrip preservation or a tag-key collision fails.</exception>
        public static PreviewSubshaderIdentityArtifact Create(byte[] originalConvertedBytes, IEnumerable<ShaderConversionReport> reports,
            PreviewCameraCaptureArtifact capture = null, PreviewNativeSchedulingArtifact scheduling = null)
        {
            if (originalConvertedBytes == null || reports == null) throw new ArgumentNullException();
            Require(originalConvertedBytes.Length >= 32 && originalConvertedBytes.Length <= 512 * 1024 * 1024, "SubShader identity original exceeds bounded archive limits.");
            var original = (byte[])originalConvertedBytes.Clone();
            string originalHash = PreviewCameraCaptureArtifact.Hash(original);
            if (capture != null) Require(capture.OriginalSha256 == originalHash, "SubShader identity capture belongs to another original archive.");
            if (scheduling != null) Require(scheduling.OriginalSha256 == (capture?.Sha256 ?? originalHash), "SubShader identity scheduling belongs to another input archive.");
            var source = scheduling?.Snapshot ?? capture?.Snapshot ?? original;
            var selected = reports.ToArray();
            if (selected.Any(report => report == null)) throw new ArgumentNullException(nameof(reports));
            selected = selected.Where(report => report.StageConversions.Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing))
                .Distinct().OrderBy(report => report.SerializedFile, StringComparer.Ordinal).ThenBy(report => report.ShaderPathId).ToArray();
            Require(selected.GroupBy(report => new { report.SerializedFile, report.ShaderPathId }).All(group => group.Count() == 1),
                "SubShader identity has duplicate report identities.");
            var receipts = new List<PreviewSubshaderIdentityReceipt>();
            string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            if (selected.Length == 0) return new PreviewSubshaderIdentityArtifact(source, sourceHash, receipts.ToArray());
            var manager = new AssetsManager(); var originalManager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "subshader-identity-input", true);
                Require((bundle.file.Header.Version == 6 || bundle.file.Header.Version == 7)
                    && bundle.file.BlockAndDirInfo.DirectoryInfos.Count <= 4096,
                    "SubShader identity requires the converted UnityFS6 or UnityFS7 archive convention.");
                // Most archives have no ambiguous authored SubShader family. Inspect only
                // selected Shader metadata before copying every member and object payload.
                selected = selected.Where(report =>
                {
                    int index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(i => bundle.file.GetFileName(i) == report.SerializedFile);
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                    return PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(manager.GetBaseField(assets, info), "m_ParsedForm"), "m_SubShaders").Count > 1;
                }).ToArray();
                if (selected.Length == 0) return new PreviewSubshaderIdentityArtifact(source, sourceHash, receipts.ToArray());
                // Match the capture derivative's bounded member extraction: standalone
                // converter output need not already use the final writer's 128 KiB blocks.
                var raw = new List<OriginalContentArchive.Member>(); long expanded = 0;
                for (int index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                {
                    bundle.file.GetFileRange(index, out long offset, out long size); expanded += size;
                    Require(size >= 0 && expanded <= 256 * 1024 * 1024, "SubShader identity exceeds its expanded archive budget.");
                    bundle.file.DataReader.Position = offset;
                    var payload = bundle.file.DataReader.ReadBytes(checked((int)size));
                    Require(payload.LongLength == size, "Truncated SubShader identity archive member.");
                    raw.Add(new OriginalContentArchive.Member { Name = bundle.file.GetFileName(index),
                        Flags = bundle.file.BlockAndDirInfo.DirectoryInfos[index].Flags, Bytes = payload });
                }
                var existingTagKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int index = 0; index < raw.Count; index++)
                {
                    // Only SerializedFile nodes own tag maps; resource streams remain opaque.
                    if ((raw[index].Flags & 4) == 0) continue;
                    var memberAssets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    if (memberAssets == null) continue;
                    foreach (var shaderInfo in memberAssets.file.GetAssetsOfType(AssetClassID.Shader))
                        foreach (string key in ShaderTagKeys(manager.GetBaseField(memberAssets, shaderInfo))) existingTagKeys.Add(key);
                    foreach (var materialInfo in memberAssets.file.GetAssetsOfType(AssetClassID.Material))
                        foreach (var pair in PreviewMonoShaderContract.Items(manager.GetBaseField(memberAssets, materialInfo), "stringTagMap"))
                            existingTagKeys.Add(PreviewMonoShaderContract.Get(pair, "first").AsString);
                }
                var originalBundle = originalManager.LoadBundleFile(new MemoryStream(original, false), "subshader-identity-original", true);
                var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
                foreach (var group in selected.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "SubShader identity report member is absent.");
                    int originalIndex = Enumerable.Range(0, originalBundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(i => originalBundle.file.GetFileName(i) == group.Key);
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var originalAssets = originalManager.LoadAssetsFileFromBundle(originalBundle, originalIndex, false);
                    Require(assets.file.Metadata.TypeTreeEnabled && originalAssets.file.Metadata.TypeTreeEnabled,
                        "SubShader identity requires exact serialized type trees.");
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                    bool changed = false;
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        var subs = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders");
                        if (subs.Count < 2) continue;
                        Require(!ShaderTagKeys(tree).Any(name => name.StartsWith("ShaderConversionSubshader_", StringComparison.OrdinalIgnoreCase)), "This Shader already contains private SubShader identity metadata; do not apply it twice.");
                        Require(subs.Count <= 64, "SubShader identity exceeds the existing bounded authored SubShader count.");
                        var originalInfo = originalAssets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var originalTree = originalManager.GetBaseField(originalAssets, originalInfo);
                        Require(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_Name").AsString == report.ShaderName
                            && PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(originalTree, "m_ParsedForm"), "m_Name").AsString == report.ShaderName
                            && PreviewMonoShaderContract.Get(tree, "m_Name").AsString == PreviewMonoShaderContract.Get(originalTree, "m_Name").AsString
                            && PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(originalTree, "m_ParsedForm"), "m_SubShaders").Count == subs.Count,
                            "SubShader identity report and original/current Shader association differ.");
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]),
                            "SubShader identity input Shader does not roundtrip exactly.");
                        string originalShaderHash = PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file, originalInfo));
                        string key = "ShaderConversionSubshader_" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                            originalShaderHash + "\n" + group.Key + "\n" + info.PathId.ToString(CultureInfo.InvariantCulture)));
                        Require(existingTagKeys.Add(key), "SubShader identity key collides with an existing Shader tag or stored Material override in this archive.");
                        var arrays = subs.Select(sub => TagArray(sub)).ToArray();
                        var prior = arrays.Select(array => array.Children.ToList()).ToArray();
                        var values = Enumerable.Range(0, subs.Count).Select(sub => sub.ToString(CultureInfo.InvariantCulture) + ":" + originalShaderHash).ToArray();
                        for (int sub = 0; sub < subs.Count; sub++)
                        {
                            var addition = ValueBuilder.DefaultValueFieldFromArrayTemplate(arrays[sub].TemplateField);
                            Require(addition.Children.Select(field => field.FieldName).SequenceEqual(new[] { "first", "second" }),
                                "Unsupported SubShader identity tag pair schema.");
                            PreviewMonoShaderContract.Get(addition, "first").AsString = key;
                            PreviewMonoShaderContract.Get(addition, "second").AsString = values[sub];
                            SetChildren(arrays[sub], prior[sub].Concat(new[] { addition }).ToList());
                        }
                        byte[] derivedShader = tree.WriteToByteArray(assets.file.Header.Endianness);
                        for (int sub = 0; sub < subs.Count; sub++) SetChildren(arrays[sub], prior[sub]);
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]),
                            "SubShader identity changed more than its appended private tags.");
                        receipts.Add(new PreviewSubshaderIdentityReceipt(report, originalShaderHash, PreviewCameraCaptureArtifact.Hash(objects[info.PathId]),
                            PreviewCameraCaptureArtifact.Hash(derivedShader), key, values));
                        info.SetNewData(derivedShader); objects[info.PathId] = derivedShader; changed = true;
                    }
                    if (!changed) continue;
                    expected.Add(group.Key, objects);
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                }
                if (receipts.Count == 0) return new PreviewSubshaderIdentityArtifact(source, sourceHash, receipts.ToArray());
                var derived = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(derived, false), "subshader-identity-output", true);
                foreach (var pair in expected)
                {
                    int index = raw.FindIndex(member => member.Name == pair.Key);
                    var assets = manager.LoadAssetsFileFromBundle(reopened, index, false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count, "SubShader identity changed object count.");
                    foreach (var info in assets.file.AssetInfos)
                        Require(pair.Value.TryGetValue(info.PathId, out var bytes) && PreviewNativeSchedulingArtifact.ReadObject(assets.file, info).SequenceEqual(bytes),
                            "SubShader identity changed an object identity or unexpected bytes.");
                }
                return new PreviewSubshaderIdentityArtifact(derived, sourceHash, receipts.ToArray());
            }
            finally { manager.UnloadAll(); originalManager.UnloadAll(); }
        }

        private static AssetTypeValueField TagArray(AssetTypeValueField sub)
        {
            var tags = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(sub, "m_Tags"), "tags");
            return tags.TemplateField.IsArray ? tags : PreviewMonoShaderContract.Get(tags, "Array");
        }
        private static void SetChildren(AssetTypeValueField array, List<AssetTypeValueField> values)
        { array.Children = values; array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(values.Count)); }
        private static IEnumerable<string> ShaderTagKeys(AssetTypeValueField tree)
        {
            foreach (var sub in PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders"))
            {
                foreach (var tag in TagArray(sub).Children) yield return PreviewMonoShaderContract.Get(tag, "first").AsString;
                foreach (var pass in PreviewMonoShaderContract.Items(sub, "m_Passes"))
                    foreach (var tag in PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(pass, "m_State"), "m_Tags"), "tags"))
                        yield return PreviewMonoShaderContract.Get(tag, "first").AsString;
            }
        }
        private static void Require(bool value, string message) { if (!value) throw new InvalidDataException(message); }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewSubshaderIdentityReceipt SubshaderIdentity;
        internal Shader SubshaderIdentityShader;
        /// <summary>Associates exact source inputs with a private tag-only copy of that same native Shader object.</summary>
        /// <param name="receipt">Reversible tag-only derivative receipt tied to this report instance.</param>
        /// <param name="originalConvertedArtifact">Original report artifact, before preview-only derivatives.</param>
        /// <param name="nativeShader">Borrowed native Shader already associated through the owning member/PathID getter.</param>
        /// <returns>A contract copy retaining all input policies. Registration still proves the active primary with native GetTag(false).</returns>
        /// <remarks>Call on Unity's main thread outside rendering and retain the exact borrowed native content through registration release.</remarks>
        /// <exception cref="InvalidDataException">Source hash or exact report association disagrees.</exception>
        /// <exception cref="NotSupportedException">Native identity tags differ; no alternate SubShader is admitted.</exception>
        public PreviewMonoShaderContract WithSubshaderIdentity(PreviewSubshaderIdentityReceipt receipt, byte[] originalConvertedArtifact, Shader nativeShader)
            => BindSubshaderIdentity(receipt, originalConvertedArtifact, nativeShader);

        private PreviewMonoShaderContract BindSubshaderIdentity(PreviewSubshaderIdentityReceipt receipt, byte[] originalConvertedArtifact, Shader nativeShader)
        {
            if (receipt == null || originalConvertedArtifact == null || !nativeShader) throw new ArgumentNullException();
            receipt.ValidateSource(originalConvertedArtifact, this); receipt.ValidateTags(nativeShader);
            if (receipt.Values.Count != AuthoredSubshaderPassCounts.Length)
                throw new InvalidDataException("SubShader identity receipt differs from this contract's exact authored SubShader count.");
            if (NativeScheduling != null) throw new NotSupportedException("Private trail scheduling and SubShader identity are separate contracts.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone(); copy.SubshaderIdentity = receipt; copy.SubshaderIdentityShader = nativeShader;
            return copy;
        }
    }
}
