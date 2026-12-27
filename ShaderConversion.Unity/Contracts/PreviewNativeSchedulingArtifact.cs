using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Native renderer ownership for a source-preserving private scheduling derivative.</summary>
    public enum PreviewNativeSchedulingOwnerKind
    {
        /// <summary>The sole active trail slot of an enabled None-mode ParticleSystemRenderer.</summary>
        NoneModeTrail,
        /// <summary>Both active slots of one enabled-trail Billboard ParticleSystemRenderer.</summary>
        BillboardBodyAndTrail
    }

    /// <summary>Exact preview-only pass-tag and optional current-depth declaration lineage. Programs and authored inputs are unchanged.</summary>
    public sealed class PreviewNativeSchedulingReceipt
    {
        internal const string Tag = "ShaderConversionPreviewTrail";
        internal const string BillboardBodyTrailTag = "ShaderConversionPreviewBillboardBodyTrail";
        internal PreviewNativeSchedulingReceipt(PreviewNativeSchedulingOwnerKind ownerKind, string member, long shader, long derivedId, string nativeName, string passName, long[] materialIds, string sourceShader, string derivedShader, string sourcePass, string derivedPass, string cameraDepthProperty)
        { OwnerKind = ownerKind; SerializedFile = member; ShaderPathId = shader; DerivedShaderPathId = derivedId; NativeShaderName = nativeName; AuthoredPassName = passName; StoredLocalMaterialIds = Array.AsReadOnly(materialIds); SourceShaderSha256 = sourceShader; DerivedShaderSha256 = derivedShader; SourcePassSha256 = sourcePass; DerivedPassSha256 = derivedPass; CameraDepthMaterialPropertySha256 = cameraDepthProperty; }
        /// <summary>Exact renderer and material-slot owner required to use this derivative.</summary>
        public PreviewNativeSchedulingOwnerKind OwnerKind { get; }
        internal bool IsBillboardBodyAndTrail => OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail;
        /// <summary>Serialized bundle member containing the original and private Shaders.</summary>
        public string SerializedFile { get; }
        /// <summary>Signed PathID of the original Shader in the member.</summary>
        public long ShaderPathId { get; }
        /// <summary>Signed PathID of the private scheduling Shader in the same member.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>Expected serialized Shader name on the native scheduling path.</summary>
        public string NativeShaderName { get; }
        /// <summary>Pass name retained from the original authored pass.</summary>
        public string AuthoredPassName { get; }
        /// <summary>Signed PathIDs of local stored Materials associated with this scheduling receipt.</summary>
        public IReadOnlyList<long> StoredLocalMaterialIds { get; }
        /// <summary>Zero-based index of the qualified sole pass, always zero.</summary>
        public int PassIndex => 0;
        /// <summary>Authored LightMode value, empty for this qualified untagged pass.</summary>
        public string AuthoredLightMode => "";
        /// <summary>Private LightMode value chosen for this receipt's renderer ownership kind.</summary>
        public string NativeLightMode => IsBillboardBodyAndTrail ? BillboardBodyTrailTag : Tag;
        /// <summary>SHA-256 of the original Shader payload.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the private tagged Shader payload.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>SHA-256 of the original serialized pass.</summary>
        public string SourcePassSha256 { get; }
        /// <summary>SHA-256 of the private tagged serialized pass.</summary>
        public string DerivedPassSha256 { get; }
        /// <summary>Hash of the hidden Texture2DArray declaration added for proved legacy trail depth, or null when none is added.</summary>
        public string CameraDepthMaterialPropertySha256 { get; }

        internal bool ValidateSource(byte[] source, PreviewMonoShaderContract contract)
        {
            bool currentSpiMonoDepth = contract?.CurrentSpiMonoDepth != null;
            if (currentSpiMonoDepth && !contract.CurrentSpiMonoDepth.Matches(contract))
                throw new InvalidDataException("Native trail scheduling lost its exact selected current SPI MONO proof.");
            if (contract == null || contract.Report.SerializedFile != SerializedFile || contract.Report.ShaderPathId != ShaderPathId
                || !contract.IsSoleUntaggedPrimaryPass
                || !(IsBillboardBodyAndTrail ? contract.NativeBillboardBodyTrailFamily && PreviewNativeParticleProfiles.BillboardBodyTrail(contract)
                    : PreviewNativeParticleProfiles.TrailOnly(contract))
                || (IsBillboardBodyAndTrail
                    ? contract.UsesLegacyParticleArrayDepthLayout && CameraDepthMaterialPropertySha256 == null
                    : currentSpiMonoDepth ? CameraDepthMaterialPropertySha256 == null
                    : (CameraDepthMaterialPropertySha256 != null) != contract.UsesLegacyParticleArrayDepthLayout))
                throw new InvalidDataException("Native scheduling lineage requires its exact sole untagged owner-kind input contract.");
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "native-scheduling-source-check", true);
                int index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count).Single(i => bundle.file.GetFileName(i) == SerializedFile);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(i => i.PathId == ShaderPathId);
                if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, info)) != SourceShaderSha256)
                    throw new InvalidDataException("The native scheduling receipt belongs to another source Shader object.");
                var tree = manager.GetBaseField(assets, info);
                if (currentSpiMonoDepth && !PreviewMonoShaderContract.TryReadCurrentSpiMonoDepthTrailSource(source, contract.Report, out _))
                    throw new InvalidDataException("Native trail scheduling source lost its complete current SPI MONO feature-cohort proof.");
                return IsBillboardBodyAndTrail
                    ? PreviewMonoShaderContract.HasNoObjectInstancingProgramsForBillboardBodyTrail(tree, contract.Report)
                    : PreviewMonoShaderContract.HasNoObjectInstancingPrograms(tree, contract.Report);
            }
            finally { manager.UnloadAll(); }
        }
    }

    /// <summary>Private native scheduling bytes with added Shader objects; every pre-existing object and PPtr remains byte-identical.</summary>
    public sealed class PreviewNativeSchedulingArtifact
    {
        private readonly byte[] bytes;
        private PreviewNativeSchedulingArtifact(byte[] bytes, string sourceHash, PreviewNativeSchedulingReceipt[] receipts,
            PreviewNativeParticleRoleReceipt[] particleRoles = null)
        { this.bytes = bytes; OriginalSha256 = sourceHash; Sha256 = PreviewCameraCaptureArtifact.Hash(bytes); Receipts = Array.AsReadOnly(receipts);
            ParticleRoles = Array.AsReadOnly(particleRoles ?? Array.Empty<PreviewNativeParticleRoleReceipt>()); }
        /// <summary>SHA-256 of the input archive before adding private scheduling Shaders.</summary>
        public string OriginalSha256 { get; }
        /// <summary>SHA-256 of the prepared archive bytes.</summary>
        public string Sha256 { get; }
        /// <summary>Exact source and private Shader associations for the verified scheduling roles.</summary>
        public IReadOnlyList<PreviewNativeSchedulingReceipt> Receipts { get; }
        /// <summary>Separate source renderer/role/pass projections; no existing source object or pointer is changed.</summary>
        public IReadOnlyList<PreviewNativeParticleRoleReceipt> ParticleRoles { get; }
        /// <summary>Returns caller-owned bytes of the complete prepared scheduling archive.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();
        internal byte[] Snapshot => bytes;
        internal static PreviewNativeSchedulingArtifact Compose(byte[] finalBytes, string originalHash,
            IEnumerable<PreviewNativeSchedulingReceipt> receipts, IEnumerable<PreviewNativeParticleRoleReceipt> particleRoles = null)
            => new PreviewNativeSchedulingArtifact((byte[])finalBytes.Clone(), originalHash, receipts.ToArray(), particleRoles?.ToArray());

        /// <summary>Checks selected native trail reports for a structurally supported private scheduling derivative.</summary>
        /// <param name="convertedBytes">Converted archive; inspected through an owned snapshot without changing caller bytes.</param>
        /// <param name="selectedTrailReports">Exact reports selected by original None-mode trail slots in the selected prefab.</param>
        /// <returns>True when at least one selected Shader needs the existing private scheduling route and its typed graph getters.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Archive bounds, exact report identity or selected Shader metadata are invalid.</exception>
        /// <remarks>Metadata inspection creates no derived objects or native handles and grants no runtime admission.</remarks>
        public static bool HasSchedulingCandidates(byte[] convertedBytes, IEnumerable<ShaderConversionReport> selectedTrailReports)
        {
            if (convertedBytes == null || selectedTrailReports == null) throw new ArgumentNullException();
            var reports = SelectReports(selectedTrailReports);
            if (reports.Length == 0) return false;
            if (convertedBytes.Length > 512 * 1024 * 1024) throw new InvalidDataException("Native scheduling artifact exceeds its bounded input profile.");
            var source = (byte[])convertedBytes.Clone();
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "native-scheduling-candidates", true);
                foreach (var group in reports.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Native scheduling report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        if (TryReadSchedulingPass(source, report, manager.GetBaseField(assets, info), out _, out _, out _)) return true;
                    }
                }
                return false;
            }
            finally { manager.UnloadAll(); }
        }

        /// <summary>Checks source-selected Billboard body-and-trail Shader reports for the separate private scheduling route.</summary>
        /// <param name="convertedBytes">Converted archive inspected without modifying caller bytes.</param>
        /// <param name="selectedReports">Exact Shader reports selected from source Billboard renderer Material slots 0 and 1.</param>
        /// <returns>True if at least one selected Shader has the complete selector-aware untagged particle profile.</returns>
        /// <remarks>This is metadata eligibility only; live renderer, slots, source streams, input values, resource lifetime and registration ownership remain separate checks.</remarks>
        public static bool HasBillboardBodyAndTrailCandidates(byte[] convertedBytes, IEnumerable<ShaderConversionReport> selectedReports)
        {
            if (convertedBytes == null || selectedReports == null) throw new ArgumentNullException();
            var reports = SelectReports(selectedReports);
            if (reports.Length == 0) return false;
            if (convertedBytes.Length > 512 * 1024 * 1024) throw new InvalidDataException("Native scheduling artifact exceeds its bounded input profile.");
            var source = (byte[])convertedBytes.Clone();
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "native-billboard-body-trail-candidates", true);
                foreach (var group in reports.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Native scheduling report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        if (TryReadBillboardBodyTrailPass(source, report, manager.GetBaseField(assets, info), out _, out _, out _)) return true;
                    }
                }
                return false;
            }
            finally { manager.UnloadAll(); }
        }

        /// <summary>Adds private copies of structurally qualified sole untagged ordinary primary trail Shaders with recorded names and scheduling tags.</summary>
        /// <param name="convertedBytes">Verified converted or already-audited capture derivative bytes.</param>
        /// <param name="selectedTrailReports">Exact reports selected by original None-mode trail slots in the selected prefab. Other users of each unchanged original Shader remain allowed.</param>
        /// <returns>Owned bytes and immutable exact pass/object lineage. No native admission is granted.</returns>
        /// <remarks>The consumer must revalidate the complete live added-Shader consumer closure before registration and submission.
        /// Every original object and PPtr is preserved. A proved legacy trail depth input gains one hidden typed texture declaration only on the added Shader.
        /// Removing that recorded declaration and reversing the private names and pass tag recovers all source bytes, including programs, selectors, authored properties and render state.</remarks>
        public static PreviewNativeSchedulingArtifact Create(byte[] convertedBytes, IEnumerable<ShaderConversionReport> selectedTrailReports)
            => Create(convertedBytes, selectedTrailReports, PreviewNativeSchedulingOwnerKind.NoneModeTrail);

        /// <summary>Adds private copies of source-qualified single-pass Shaders for exact enabled-trail Billboard body/trail owners.</summary>
        /// <param name="convertedBytes">Verified converted archive or an already-audited private derivative.</param>
        /// <param name="selectedReports">Exact source Shader reports used by candidate Billboard body and enabled trail slots.</param>
        /// <returns>Owned bytes and immutable Shader/pass/material lineage. No renderer state is changed and no native admission is granted.</returns>
        /// <remarks>Only the added copies receive the reserved BillboardBodyAndTrail LightMode and any source-proved hidden array-depth declaration.
        /// Original Shader objects, local Material pointers, programs, selectors, tags, properties and render state remain unchanged. Runtime must
        /// establish both active slots, selected effective feature cohorts, exact original owners, the complete added-Shader consumer closure,
        /// source stream stability, frame-depth lifetime and cleanup before submission.</remarks>
        public static PreviewNativeSchedulingArtifact CreateBillboardBodyAndTrail(byte[] convertedBytes,
            IEnumerable<ShaderConversionReport> selectedReports)
            => Create(convertedBytes, selectedReports, PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail);

        private static PreviewNativeSchedulingArtifact Create(byte[] convertedBytes, IEnumerable<ShaderConversionReport> selectedTrailReports,
            PreviewNativeSchedulingOwnerKind ownerKind)
        {
            if (convertedBytes == null || selectedTrailReports == null) throw new ArgumentNullException();
            var source = (byte[])convertedBytes.Clone();
            var receipts = new List<PreviewNativeSchedulingReceipt>();
            string artifactHash = PreviewCameraCaptureArtifact.Hash(source);
            var reports = SelectReports(selectedTrailReports);
            if (reports.Length == 0) return new PreviewNativeSchedulingArtifact(source, PreviewCameraCaptureArtifact.Hash(source), receipts.ToArray());
            if (source.Length > 512 * 1024 * 1024) throw new InvalidDataException("Native scheduling artifact exceeds its bounded input profile.");
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "native-scheduling-input", true);
                foreach (var group in reports.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Native scheduling report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => ReadObject(assets.file, info));
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        AssetTypeValueField pass, array;
                        PreviewMonoShaderContract contract = null;
                        bool arrayDepth = false;
                        bool eligible;
                        if (ownerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail)
                        {
                            eligible = TryReadSchedulingPass(source, report, tree, out pass, out array, out contract);
                            if (eligible) arrayDepth = contract.UsesLegacyParticleArrayDepthLayout;
                        }
                        else
                            eligible = TryReadBillboardBodyTrailPass(source, report, tree, out pass, out array, out arrayDepth);
                        if (!eligible) continue;
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Native scheduling Shader roundtrip changes source bytes.");
                        var materialIds = new List<long>();
                        foreach (var materialInfo in assets.file.GetAssetsOfType(AssetClassID.Material))
                        {
                            var material = manager.GetBaseField(assets, materialInfo);
                            var shader = PreviewMonoShaderContract.Get(material, "m_Shader");
                            if (PreviewMonoShaderContract.Number(shader, "m_FileID") == 0 && PreviewMonoShaderContract.Get(shader, "m_PathID").AsLong == report.ShaderPathId)
                            {
                                Require(PreviewMonoShaderContract.Items(material, "disabledShaderPasses").Count == 0,
                                    "Native scheduling cannot reinterpret stored disabled pass entries.");
                                materialIds.Add(materialInfo.PathId);
                            }
                        }
                        long derivedId = long.MinValue;
                        while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                        string privateName = "Hidden/ShaderConversionPreview/" + (ownerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail ? "Trail/" : "BillboardBodyTrail/")
                            + PreviewCameraCaptureArtifact.Hash(System.Text.Encoding.UTF8.GetBytes(ownerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                                ? artifactHash + "\n" + group.Key + "\n" + info.PathId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                : artifactHash + "\nBillboardBodyAndTrail\n" + group.Key + "\n" + info.PathId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                        Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == privateName),
                            "This member already contains the deterministic private scheduling Shader; do not apply the derivative twice.");
                        var parsed = PreviewMonoShaderContract.Get(tree, "m_ParsedForm");
                        var parsedName = PreviewMonoShaderContract.Get(parsed, "m_Name");
                        var objectName = PreviewMonoShaderContract.Get(tree, "m_Name");
                        string sourceParsedName = parsedName.AsString, sourceObjectName = objectName.AsString;
                        var properties = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(parsed, "m_PropInfo"), "m_Props");
                        var propertyArray = properties.TemplateField.IsArray ? properties : PreviewMonoShaderContract.Get(properties, "Array");
                        var originalProperties = propertyArray.Children.ToList();
                        string depthPropertyHash = null;
                        if (arrayDepth)
                        {
                            var property = ownerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                                ? CreateCurrentArrayDepthProperty(propertyArray, contract)
                                : OriginalSpiStaticCameraRoleProof.CreateDepthProperty(propertyArray);
                            depthPropertyHash = PreviewCameraCaptureArtifact.Hash(property.WriteToByteArray(assets.file.Header.Endianness));
                            propertyArray.Children = originalProperties.Concat(new[] { property }).ToList();
                            propertyArray.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(propertyArray.Children.Count));
                        }
                        byte[] oldPass = pass.WriteToByteArray(assets.file.Header.Endianness);
                        var addition = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
                        Require(addition.Children.Select(field => field.FieldName).SequenceEqual(new[] { "first", "second" }), "Unsupported native pass-tag pair schema.");
                        PreviewMonoShaderContract.Get(addition, "first").AsString = "LightMode";
                        PreviewMonoShaderContract.Get(addition, "second").AsString = ownerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                            ? PreviewNativeSchedulingReceipt.Tag : PreviewNativeSchedulingReceipt.BillboardBodyTrailTag;
                        var originals = array.Children.ToList();
                        array.Children = originals.Concat(new[] { addition }).ToList();
                        array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                        parsedName.AsString = privateName; objectName.AsString = privateName;
                        var changed = tree.WriteToByteArray(assets.file.Header.Endianness);
                        var changedPass = pass.WriteToByteArray(assets.file.Header.Endianness);
                        // Remove only the recorded declaration, private names and appended tag.
                        propertyArray.Children = originalProperties;
                        propertyArray.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(originalProperties.Count));
                        array.Children = originals; array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(originals.Count));
                        parsedName.AsString = sourceParsedName; objectName.AsString = sourceObjectName;
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Native scheduling changed more than its recorded private names, appended tag and optional depth declaration.");
                        receipts.Add(new PreviewNativeSchedulingReceipt(ownerKind, group.Key, info.PathId, derivedId, privateName, PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(pass, "m_State"), "m_Name").AsString, materialIds.ToArray(), PreviewCameraCaptureArtifact.Hash(objects[info.PathId]),
                            PreviewCameraCaptureArtifact.Hash(changed), PreviewCameraCaptureArtifact.Hash(oldPass), PreviewCameraCaptureArtifact.Hash(changedPass), depthPropertyHash));
                        var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                            ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                        added.SetNewData(changed); assets.file.AssetInfos.Add(added); objects.Add(derivedId, changed);
                    }
                    if (receipts.Any(receipt => receipt.SerializedFile == group.Key))
                    {
                        expected.Add(group.Key, objects);
                        using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                        { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                    }
                }
                if (receipts.Count == 0) return new PreviewNativeSchedulingArtifact(source, PreviewCameraCaptureArtifact.Hash(source), receipts.ToArray());
                var derived = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(derived, false), "native-scheduling-output", true);
                foreach (var pair in expected)
                {
                    int index = raw.FindIndex(member => member.Name == pair.Key);
                    var assets = manager.LoadAssetsFileFromBundle(reopened, index, false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count, "Native scheduling changed object count.");
                    foreach (var info in assets.file.AssetInfos)
                        Require(pair.Value.TryGetValue(info.PathId, out var expectedBytes) && ReadObject(assets.file, info).SequenceEqual(expectedBytes),
                            "Native scheduling changed an object identity or unexpected bytes.");
                }
                return new PreviewNativeSchedulingArtifact(derived, PreviewCameraCaptureArtifact.Hash(source), receipts.ToArray());
            }
            finally { manager.UnloadAll(); }
        }

        private static ShaderConversionReport[] SelectReports(IEnumerable<ShaderConversionReport> reports)
            => reports.Where(report => report.StageConversions.Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing))
                .Distinct().OrderBy(report => report.SerializedFile, StringComparer.Ordinal).ThenBy(report => report.ShaderPathId).ToArray();

        private static bool TryReadSchedulingPass(byte[] source, ShaderConversionReport report, AssetTypeValueField tree,
            out AssetTypeValueField pass, out AssetTypeValueField tags, out PreviewMonoShaderContract contract)
        {
            pass = null; tags = null; contract = null;
            var subs = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders");
            var passes = PreviewMonoShaderContract.Items(subs[0], "m_Passes");
            if (passes.Count != 1 || PreviewMonoShaderContract.Number(passes[0], "m_Type") != 0) return false;
            pass = passes[0];
            var records = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(pass, "m_State"), "m_Tags"), "tags");
            tags = records.TemplateField.IsArray ? records : PreviewMonoShaderContract.Get(records, "Array");
            if (tags.Children.Any(tag => PreviewMonoShaderContract.Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))) return false;
            if (PreviewMonoShaderContract.TryReadCurrentSpiMonoDepthTrailSource(source, report, out contract)) return true;
            contract = PreviewMonoShaderContract.Read(source, report);
            return PreviewNativeParticleProfiles.TrailOnly(contract);
        }

        private static bool TryReadBillboardBodyTrailPass(byte[] source, ShaderConversionReport report, AssetTypeValueField tree,
            out AssetTypeValueField pass, out AssetTypeValueField tags, out bool arrayDepth)
        {
            pass = null; tags = null; arrayDepth = false;
            var subs = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = PreviewMonoShaderContract.Items(subs[0], "m_Passes");
            if (passes.Count != 1 || PreviewMonoShaderContract.Number(passes[0], "m_Type") != 0) return false;
            pass = passes[0];
            var records = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(pass, "m_State"), "m_Tags"), "tags");
            tags = records.TemplateField.IsArray ? records : PreviewMonoShaderContract.Get(records, "Array");
            if (tags.Children.Any(tag => PreviewMonoShaderContract.Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)))
                return false;
            PreviewMaterialPassFamily family;
            try { family = PreviewMonoShaderContract.ReadBillboardParticleBodyTrailFeatureFamily(source, report); }
            catch (NotSupportedException) { return false; }
            if (!family.IsNativeBillboardBodyTrailFamily) return false;
            arrayDepth = family.NativeBillboardBodyTrailArrayDepth;
            return true;
        }

        internal static AssetTypeValueField CreateCurrentArrayDepthProperty(AssetTypeValueField array, PreviewMonoShaderContract contract)
        {
            var depth = contract.Textures.Where(input => input.UsesCurrentCameraArrayDepth).ToArray();
            Require(contract.UsesLegacyParticleArrayDepthLayout && depth.Length == 1
                && depth[0].Name == "_CameraDepthTexture" && depth[0].Dimension == 5,
                "Native trail depth exposure requires its exact proved unexposed Texture2DArray input.");
            return OriginalSpiStaticCameraRoleProof.CreateDepthProperty(array);
        }

        internal static byte[] ReadObject(AssetsFile file, AssetFileInfo info)
        { Require(info.ByteSize <= int.MaxValue, "Oversized native scheduling object."); file.Reader.Position = info.GetAbsoluteByteOffset(file); return file.Reader.ReadBytes((int)info.ByteSize); }
        private static void Require(bool value, string message) { if (!value) throw new InvalidDataException(message); }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNativeSchedulingReceipt NativeScheduling;
        internal Shader NativeSchedulingShader;
        internal Shader NativeSchedulingSourceShader;
        private bool NativeSchedulingHasNoObjectInstancingPrograms;
        internal bool StoredShaderHasNoObjectInstancingPrograms;
        internal bool HasNonInstancedStaticCapability => StoredShaderHasNoObjectInstancingPrograms
            && NativeScheduling == null && Capture == null && HasNonInstancedViewer
            && !Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                || buffer.Name == "UnityDrawCallInfo");
        // This whole-Shader absence proof retains a source capability flag only. The
        // existing private None/trail route still owns non-instanced Material copies.
        internal bool HasNonInstancedNativeTrailCapability => NativeScheduling != null
            && NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
            && NativeSchedulingHasNoObjectInstancingPrograms && PreviewNativeParticleProfiles.TrailOnly(this)
            && !Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                || buffer.Name == "UnityDrawCallInfo");
        internal bool HasNonInstancedNativeBillboardBodyTrailCapability => NativeScheduling != null
            && NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
            && NativeSchedulingHasNoObjectInstancingPrograms && NativeBillboardBodyTrailFamily
            && PreviewNativeParticleProfiles.BillboardBodyTrail(this)
            && !Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                || buffer.Name == "UnityDrawCallInfo");

        internal static bool HasNoObjectInstancingPrograms(AssetTypeValueField tree, ShaderConversionReport report)
            => HasNoObjectInstancingPrograms(tree, report, allowStereoInstancingCapability: false);

        internal static bool HasNoObjectInstancingProgramsForBillboardBodyTrail(AssetTypeValueField tree, ShaderConversionReport report)
            => HasNoObjectInstancingPrograms(tree, report, allowStereoInstancingCapability: true);

        internal static bool HasNoObjectInstancingProgramsWithStereoCapability(AssetTypeValueField tree, ShaderConversionReport report)
            => HasNoObjectInstancingPrograms(tree, report, allowStereoInstancingCapability: true);

        private static bool HasNoObjectInstancingPrograms(AssetTypeValueField tree, ShaderConversionReport report,
            bool allowStereoInstancingCapability)
        {
            const uint instanceIdSystemValue = 8;
            if (report.OriginalProgramCount <= 0 || report.StageConversions.Count != report.OriginalProgramCount
                || report.OutputProgramCount != 2L * report.OriginalProgramCount
                || report.RuntimeRequirements.Any(requirement => requirement.ObjectInstancing != null || requirement.InstanceStage != null || requirement.OriginalInstanceSource != null
                    || requirement.OriginalMonoInstanceBank != null || requirement.Kind.StartsWith("OriginalProceduralParticle", StringComparison.Ordinal))
                || report.StageConversions.Any(stage => stage.OriginalInputs == null)
                || report.StageConversions.SelectMany(stage => stage.OriginalInputs).Any(input => input.ConsumedMask != 0
                    && (input.SystemValue == instanceIdSystemValue || input.Semantic.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)))) return false;
            var schema = ReadSerializationSchema(tree);
            bool legacy = UsesLegacyKeywordSchema(tree);
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count != 1) return false;
            var pass = passes[0];
            bool hasInstancingCapability = Get(pass, "m_HasInstancingVariant").AsBool;
            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                || hasInstancingCapability && !allowStereoInstancingCapability
                || schema.HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool) return false;
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var blobs = new HashSet<int>();
            bool hasStereoInstancingVariant = false;
            foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                if (!pass.Children.Any(child => child.FieldName == stage)) continue;
                var records = Items(Get(pass, stage), "m_SubPrograms");
                if (stage == "progVertex" || stage == "progFragment" ? records.Count == 0 : records.Count != 0) return false;
                foreach (var record in records)
                {
                    var keywords = Keywords(record, names, legacy);
                    if (keywords.Any(IsObjectInstancingSelector)) return false;
                    hasStereoInstancingVariant |= keywords.Contains("STEREO_INSTANCING_ON");
                    int blob = Number(record, "m_BlobIndex");
                    if (blob < 0 || blob >= report.OutputProgramCount) return false;
                    blobs.Add(blob);
                }
            }
            // Every original and added executable has a selector record. The Billboard
            // route may retain Unity's aggregate flag only when a stored stereo variant
            // backs it; every object-instancing selector and input remains unsupported.
            return blobs.SetEquals(Enumerable.Range(0, report.OutputProgramCount))
                && (!hasInstancingCapability || allowStereoInstancingCapability && hasStereoInstancingVariant);
        }

        internal string NativeLightMode => PreparedMonoCaptureSlot != null ? PreparedMonoCaptureSlot.NativeLightMode
            : PreparedNamedCaptureSlot != null ? PreparedNamedCaptureSlot.NativeLightMode
            : ParticleRole != null ? ParticleRole.Tags[PassIndex]
            : NativeScheduling?.NativeLightMode ?? (NativeAuthoredCamera?.UsesImplicitVertexPass == true ? "Vertex" : LightMode);
        /// <summary>Associates exact source input metadata with a receipt-proved private native scheduling Shader.</summary>
        /// <param name="receipt">Immutable source-to-added-object lineage from the private artifact writer.</param>
        /// <param name="originalConvertedArtifact">Unchanged source artifact retaining this report's exact original Shader object.</param>
        /// <param name="sourceShader">Borrowed original Shader from its exact member/PathID getter.</param>
        /// <param name="nativeShader">Borrowed added private Shader from its recorded member/PathID getter; retain through registration release.</param>
        /// <returns>A contract copy preserving authored inputs and policy, with separate native scheduling lineage.</returns>
        /// <remarks>The caller establishes both native Shader identities through exact member/PathID getters, never by name.
        /// This preserves authored LightMode and all input/provider policies. The receipt's explicit owner kind controls which native particle handoff may use it.</remarks>
        public PreviewMonoShaderContract WithNativeScheduling(PreviewNativeSchedulingReceipt receipt, byte[] originalConvertedArtifact, Shader sourceShader, Shader nativeShader)
        {
            if (receipt == null || originalConvertedArtifact == null || !sourceShader || !nativeShader || sourceShader == nativeShader) throw new ArgumentNullException();
            bool noObjectInstancingPrograms = receipt.ValidateSource(originalConvertedArtifact, this);
            Original2021NativeTrailCohort?.RequireScheduling(receipt, this);
            if (receipt.CameraDepthMaterialPropertySha256 != null)
            {
                int index = new PreviewNativeShaderPropertyLookup(nativeShader).GetIndex("_CameraDepthTexture");
                if (nativeShader.GetPropertyType(index) != UnityEngine.Rendering.ShaderPropertyType.Texture
                    || nativeShader.GetPropertyTextureDimension(index) != UnityEngine.Rendering.TextureDimension.Tex2DArray
                    || nativeShader.GetPropertyFlags(index) != UnityEngine.Rendering.ShaderPropertyFlags.HideInInspector)
                    throw new InvalidDataException("The private native trail Shader lacks its recorded hidden array-depth texture declaration.");
            }
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.NativeScheduling = receipt; copy.NativeSchedulingShader = nativeShader; copy.NativeSchedulingSourceShader = sourceShader;
            copy.NativeSchedulingHasNoObjectInstancingPrograms = noObjectInstancingPrograms;
            return copy;
        }
    }
}
