using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewNativeVariantSelectionArtifact
    {
        /// <summary>Adds private equivalent capture-continuation classes after an independently audited capture derivative.</summary>
        /// <param name="input">Current audited preview archive. Existing objects and full program tables remain unchanged.</param>
        /// <param name="original">Exact converted archive before capture pass removal.</param>
        /// <param name="reports">Exact original conversion report instances associated independently with their source Shaders.</param>
        /// <param name="capture">Audited capture artifact for original, including any explicit absent-input declarations.</param>
        /// <param name="equivalentKeywords">Complete one-label selector family to prove. No member is selected, enabled or assigned a default.</param>
        /// <returns>Owned archive and one immutable receipt per coherent class of non-equivalent selectors.</returns>
        /// <remarks>Only original-SPS initial-capture families without object-instanced records are eligible. Each retained class must have
        /// exact complete original and added DXBC, normalized envelopes and normalized stage records, with typed program lineage.
        /// Native strict matching, every capture/input/owner guard and the original Material capability remain authoritative.</remarks>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="InvalidDataException">Executable/report lineage, capture mapping or preservation disagrees.</exception>
        /// <exception cref="NotSupportedException">A valid source lacks a complete equal candidate class or an existing capture/input service.</exception>
        public static PreviewNativeVariantSelectionArtifact CreateCapture(byte[] input, byte[] original,
            IEnumerable<ShaderConversionReport> reports, PreviewCameraCaptureArtifact capture, IEnumerable<string> equivalentKeywords)
        {
            if (input == null || original == null || reports == null || capture == null || equivalentKeywords == null) throw new ArgumentNullException();
            var source = (byte[])input.Clone(); var originalBytes = (byte[])original.Clone();
            var keywords = equivalentKeywords.Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray();
            Require(keywords.Length >= 2 && keywords.Length <= 8 && keywords.All(key => !string.IsNullOrEmpty(key)
                && key != SupportContract.Keyword && key != "STEREO_INSTANCING_ON" && key != "UNITY_SINGLE_PASS_STEREO"
                && key != "INSTANCING_ON" && key != "PROCEDURAL_INSTANCING_ON" && key != "DOTS_INSTANCING_ON"),
                "Capture equivalent selector family is outside its bounded non-instance domain.");
            Require(source.Length >= 32 && source.Length <= 512 * 1024 * 1024 && capture.OriginalSha256 == PreviewCameraCaptureArtifact.Hash(originalBytes),
                "Capture variant derivative requires its exact bounded original capture archive.");
            var selected = reports.ToArray(); Require(selected.All(report => report != null), "Capture class report is null.");
            selected = selected.Distinct().OrderBy(report => report.SerializedFile, StringComparer.Ordinal).ThenBy(report => report.ShaderPathId).ToArray();
            Require(selected.GroupBy(report => new { report.SerializedFile, report.ShaderPathId }).All(group => group.Count() == 1), "Capture class source has multiple report instances.");
            var receipts = new List<PreviewNativeVariantSelectionReceipt>(); string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
            var originalRaw = OriginalContentArchive.Read(originalBytes, 256 * 1024 * 1024, 4096);
            long expandedBytes = raw.Sum(member => (long)member.Bytes.Length), addedBytes = 0;
            var manager = new AssetsManager(); var originalManager = new AssetsManager(); var captureManager = new AssetsManager();
            var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "capture-variant-input", true);
                var originalBundle = originalManager.LoadBundleFile(new MemoryStream(originalBytes, false), "capture-variant-original", true);
                var captureRaw = OriginalContentArchive.Read(capture.Snapshot, 256 * 1024 * 1024, 4096);
                var captureBundle = captureManager.LoadBundleFile(new MemoryStream(capture.Snapshot, false), "capture-variant-audited", true);
                foreach (var group in selected.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key), originalIndex = originalRaw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0 && originalIndex >= 0, "Capture class report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var originalAssets = originalManager.LoadAssetsFileFromBundle(originalBundle, originalIndex, false);
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                    foreach (var report in group)
                    {
                        if (!PreviewCameraCaptureArtifact.DeclaresCapture(report)) continue;
                        var audited = capture.Contracts.Where(contract => ReferenceEquals(contract.Report, report)).Select(contract => contract.CameraCapture).ToArray();
                        Require(audited.Length != 0, "Capture class report has no exact audited capture receipt.");
                        var proofs = PreviewMonoShaderContract.ReadCaptureVariantClasses(originalBytes, report, keywords);
                        if (proofs.Length == 0) continue;
                        if (proofs.Length > 128) throw new NotSupportedException("Capture class derivative count exceeds its bound.");
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        var originalInfo = originalAssets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var originalTree = originalManager.GetBaseField(originalAssets, originalInfo);
                        var originalObject = PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file, originalInfo);
                        var captureAssets = captureManager.LoadAssetsFileFromBundle(captureBundle, captureRaw.FindIndex(member => member.Name == group.Key), false);
                        var captureInfo = captureAssets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var captureTree = captureManager.GetBaseField(captureAssets, captureInfo);
                        Require(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_PropInfo").WriteToByteArray(false)
                            .SequenceEqual(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(captureTree, "m_ParsedForm"), "m_PropInfo").WriteToByteArray(false)),
                            "Capture class changes the exact audited original and appended property declarations.");
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Capture class input Shader does not roundtrip exactly.");
                        var originalPasses = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(originalTree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                        var inputPasses = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                        var removed = new HashSet<int>(audited.Select(pass => pass.SourceCapturePass));
                        Require(audited.Length == removed.Count && proofs.All(proof => proof.Captures.Length == audited.Length
                            && proof.Captures.All(pass => audited.Any(item => pass.SourceCapturePass == item.SourceCapturePass
                                && pass.SourceOrdinaryPass == item.SourceOrdinaryPass && pass.DerivativeOrdinaryPass == item.DerivativeOrdinaryPass
                                && pass.CapturePassSha256 == item.CapturePassSha256 && pass.OrdinaryPassSha256 == item.OrdinaryPassSha256
                                && pass.TextureName == item.TextureName && pass.Named == item.Named && pass.RequiresSingleViewCamera == item.RequiresSingleViewCamera
                                && pass.OriginallyUnexposedInputs.SequenceEqual(item.OriginallyUnexposedInputs)
                                && pass.StoredUnexposedInputs.SequenceEqual(item.StoredUnexposedInputs)
                                && pass.OriginallyUnexposedTextureDimensions.Count == item.OriginallyUnexposedTextureDimensions.Count
                                && pass.OriginallyUnexposedTextureDimensions.All(pair => item.OriginallyUnexposedTextureDimensions.TryGetValue(pair.Key, out int dimension) && pair.Value == dimension)))),
                            "Capture class pass map differs from the independently audited capture derivative.");
                        var preservedPasses = originalPasses.Where((pass, passIndex) => !removed.Contains(passIndex)).ToArray();
                        Require(inputPasses.Count == preservedPasses.Length && inputPasses.Select((pass, passIndex) => pass.WriteToByteArray(false)
                            .SequenceEqual(preservedPasses[passIndex].WriteToByteArray(false))).All(equal => equal), "Capture class input changes a retained complete pass.");
                        var originalPrograms = PreviewMonoShaderContract.ReadCaptureVariantPrograms(originalTree, originalAssets);
                        var inputPrograms = PreviewMonoShaderContract.ReadCaptureVariantPrograms(tree, assets);
                        Require(inputPrograms.Length == originalPrograms.Length && inputPrograms.Select((program, programIndex) => program.SequenceEqual(originalPrograms[programIndex])).All(equal => equal),
                            "Capture class input changes the complete original/added program table.");
                        foreach (var proof in proofs)
                        {
                            proof.Properties = PreviewMonoShaderContract.ReadCaptureVariantProperties(tree);
                            foreach (long owner in proof.Owners)
                            {
                                var originalOwner = originalAssets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == owner);
                                Require(objects.TryGetValue(owner, out var stored) && stored.SequenceEqual(PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file, originalOwner)),
                                    "Capture class changed an original stored Material owner/default snapshot.");
                            }
                            long derivedId = long.MinValue; while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                            string identity = string.Join(";", proof.Stages.Select(stage => stage.Stage + ":" + string.Join(",", stage.ProgramIndices)));
                            string nativeName = "Hidden/ShaderConversionPreview/EquivalentCaptureVariants/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                                sourceHash + "\n" + group.Key + "\n" + info.PathId.ToString(CultureInfo.InvariantCulture) + "\n" + identity));
                            Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == nativeName), "Capture class derivative already exists.");
                            var derived = tree.Clone(); derived["m_Name"].AsString = nativeName; PreviewMonoShaderContract.Get(derived, "m_ParsedForm")["m_Name"].AsString = nativeName;
                            var passes = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(derived, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                            foreach (var stage in proof.Stages)
                            {
                                int passIndex = proof.Captures.Single(pass => pass.SourceOrdinaryPass == stage.PassIndex).DerivativeOrdinaryPass;
                                var array = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(passes[passIndex], stage.Stage), "m_SubPrograms")["Array"];
                                var indices = new HashSet<int>(stage.ProgramIndices); array.Children = array.Children.Where(record => indices.Contains(PreviewMonoShaderContract.Number(record, "m_BlobIndex"))).ToList();
                                Require(array.Children.Count == indices.Count, "Capture class filter loses a complete candidate occurrence.");
                                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                            }
                            byte[] changed = derived.WriteToByteArray(assets.file.Header.Endianness);
                            addedBytes += changed.LongLength;
                            if (expandedBytes + addedBytes > 256 * 1024 * 1024) throw new NotSupportedException("Capture class additions exceed the expanded archive budget.");
                            derived["m_Name"].AsString = tree["m_Name"].AsString; PreviewMonoShaderContract.Get(derived, "m_ParsedForm")["m_Name"].AsString = PreviewMonoShaderContract.Get(tree, "m_ParsedForm")["m_Name"].AsString;
                            foreach (var stage in proof.Stages)
                            {
                                int passIndex = proof.Captures.Single(pass => pass.SourceOrdinaryPass == stage.PassIndex).DerivativeOrdinaryPass;
                                var target = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(passes[passIndex], stage.Stage), "m_SubPrograms")["Array"];
                                var prior = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(inputPasses[passIndex], stage.Stage), "m_SubPrograms")["Array"];
                                target.Children = prior.Children; target.Value = prior.Value;
                            }
                            Require(derived.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Capture class changes bytes outside its private names and recorded camera lists.");
                            receipts.Add(new PreviewNativeVariantSelectionReceipt(report, derivedId, nativeName, PreviewCameraCaptureArtifact.Hash(originalObject),
                                PreviewCameraCaptureArtifact.Hash(changed), proof, proof.Owners.ToDictionary(owner => owner, owner => PreviewCameraCaptureArtifact.Hash(objects[owner]))));
                            var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId, ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                            added.SetNewData(changed); assets.file.AssetInfos.Add(added); objects.Add(derivedId, changed);
                        }
                    }
                    if (!receipts.Any(receipt => receipt.SerializedFile == group.Key)) continue;
                    expected.Add(group.Key, objects);
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                }
                if (receipts.Count == 0) return new PreviewNativeVariantSelectionArtifact(source, sourceHash, receipts.ToArray());
                byte[] output = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll(); var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "capture-variant-output", true);
                foreach (var pair in expected)
                {
                    var assets = manager.LoadAssetsFileFromBundle(reopened, raw.FindIndex(member => member.Name == pair.Key), false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count && assets.file.AssetInfos.All(info => pair.Value.TryGetValue(info.PathId, out var value)
                        && PreviewNativeSchedulingArtifact.ReadObject(assets.file, info).SequenceEqual(value)), "Capture class derivative changes an original object or unexpected addition.");
                }
                return new PreviewNativeVariantSelectionArtifact(output, sourceHash, receipts.ToArray());
            }
            finally { manager.UnloadAll(); originalManager.UnloadAll(); captureManager.UnloadAll(); }
        }

        internal static PreviewNativeVariantSelectionArtifact ComposeCapture(PreviewNativeVariantSelectionArtifact ordinary, byte[] original,
            IEnumerable<ShaderConversionReport> reports, PreviewCameraCaptureArtifact capture)
        {
            if (capture == null) return ordinary;
            var selected = reports.Where(PreviewCameraCaptureArtifact.DeclaresCapture).Distinct()
                .OrderBy(report => report.SerializedFile, StringComparer.Ordinal).ThenBy(report => report.ShaderPathId).ToArray();
            var current = ordinary;
            foreach (var report in selected)
            {
                PreviewNativeVariantSelectionArtifact added;
                try { added = CreateCapture(current.Snapshot, original, new[] { report }, capture,
                    new[] { "DIRLIGHTMAP_OFF", "DIRLIGHTMAP_COMBINED", "DIRLIGHTMAP_SEPARATE" }); }
                catch (NotSupportedException) { continue; } // Valid unequal classes keep their existing exact-selector route.
                current = new PreviewNativeVariantSelectionArtifact(added.Snapshot, ordinary.OriginalSha256, current.Receipts.Concat(added.Receipts).ToArray());
            }
            return current;
        }
    }
}
