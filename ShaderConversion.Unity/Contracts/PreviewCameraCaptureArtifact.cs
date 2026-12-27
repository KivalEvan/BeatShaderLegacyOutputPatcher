using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>A programless named capture removed from a private load copy after checking its entire graph for consumers.</summary>
    public sealed class PreviewCameraCaptureOmission
    {
        internal readonly ShaderConversionReport Report;
        internal PreviewCameraCaptureOmission(ShaderConversionReport report, string sourceShaderSha256, PreviewCameraCapturePlan pass,
            string[] retainedOrdinaryPassSha256, string disabledLightMode, bool legacyParticleCapture)
        {
            Report = report; SourceShaderSha256 = sourceShaderSha256; Pass = pass;
            RetainedOrdinaryPassSha256 = Array.AsReadOnly(retainedOrdinaryPassSha256);
            DisabledLightMode = disabledLightMode;
            LegacyParticleCapture = legacyParticleCapture;
        }
        internal string DisabledLightMode { get; }
        internal bool LegacyParticleCapture { get; }
        /// <summary>Exact serialized Shader member.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Exact serialized Shader identity.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>Hash of the complete Shader before omission.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Removed capture and first retained ordinary pass. No camera copy or runtime admission is granted.</summary>
        public PreviewCameraCapturePlan Pass { get; }
        /// <summary>Hashes of all retained ordinary passes in derivative ordinal order. Source ordinal is one greater.</summary>
        public IReadOnlyList<string> RetainedOrdinaryPassSha256 { get; }
    }

    /// <summary>One absent original Shader property appended only to an explicitly requested native capture preview derivative.</summary>
    public sealed class PreviewCameraCaptureMaterialInput
    {
        internal PreviewCameraCaptureMaterialInput(string member, long shader, string name, int type, int dimension, int[] passes, string metadataHash)
        { SerializedFile = member; ShaderPathId = shader; PropertyName = name; PropertyType = type; TextureDimension = dimension; SourceOrdinaryPassIndices = Array.AsReadOnly(passes); PropertyMetadataSha256 = metadataHash; }
        /// <summary>Exact original converted Shader member.</summary>
        public string SerializedFile { get; }
        /// <summary>Unchanged original Shader object identity.</summary>
        public long ShaderPathId { get; }
        /// <summary>Consumed native input absent from the original Shader property table.</summary>
        public string PropertyName { get; }
        /// <summary>Serialized property type. Original declarations are preserved.</summary>
        public int PropertyType { get; }
        /// <summary>Exact converted consumed texture dimension, or one for a vector declaration.</summary>
        public int TextureDimension { get; }
        /// <summary>Original camera continuations whose validated input metadata requires this bridge.</summary>
        public IReadOnlyList<int> SourceOrdinaryPassIndices { get; }
        /// <summary>Hash of the complete appended serialized property record.</summary>
        public string PropertyMetadataSha256 { get; }
    }

    /// <summary>Owned preview-only derivative removing audited programless capture records. No conversion artifact is mutated.</summary>
    public sealed class PreviewCameraCaptureArtifact
    {
        private readonly PreparationArchive archive, unpackedSource;
        private readonly string originalSha256;
        internal readonly IReadOnlyDictionary<Tuple<string, long>, Tuple<string, string>> ShaderLineage;
        private PreviewCameraCaptureArtifact(PreparationArchive archive, PreparationArchive source, PreviewMonoShaderContract[] contracts,
            PreviewCameraCaptureMaterialInput[] appendedMaterialInputs,
            Dictionary<Tuple<string, long>, Tuple<string, string>> shaderLineage = null, PreviewCameraCaptureOmission[] omissions = null)
        { this.archive = archive;
            if (source.IsUnpacked) unpackedSource = source;
            else originalSha256 = source.Sha256; Contracts = Array.AsReadOnly(contracts); AppendedMaterialInputs = Array.AsReadOnly(appendedMaterialInputs);
            Omissions = Array.AsReadOnly(omissions ?? Array.Empty<PreviewCameraCaptureOmission>());
            ShaderLineage = new System.Collections.ObjectModel.ReadOnlyDictionary<Tuple<string, long>, Tuple<string, string>>(
                shaderLineage == null ? new Dictionary<Tuple<string, long>, Tuple<string, string>>()
                    : new Dictionary<Tuple<string, long>, Tuple<string, string>>(shaderLineage)); }
        /// <summary>Exact converted artifact hash before preview-only pass removal.</summary>
        public string OriginalSha256 => originalSha256 ?? unpackedSource.Sha256;
        /// <summary>Exact derivative hash delivered to native loading.</summary>
        public string Sha256 => archive.Sha256;
        /// <summary>Exact removed capture and unchanged ordinary-pass lineage.</summary>
        public IReadOnlyList<PreviewMonoShaderContract> Contracts { get; }
        /// <summary>Programless captures removed solely by the closed graph's unobserved-name proof.</summary>
        public IReadOnlyList<PreviewCameraCaptureOmission> Omissions { get; }
        /// <summary>Exact native-material bridge declarations appended by explicit opt-in, otherwise empty.</summary>
        /// <remarks>These metadata declarations supply no textures or original providers. Native copies must bind the actual controlled inputs before each draw.</remarks>
        public IReadOnlyList<PreviewCameraCaptureMaterialInput> AppendedMaterialInputs { get; }
        /// <summary>Returns a caller-owned copy, independent of this snapshot.</summary>
        public byte[] CopyBytes() => (byte[])Snapshot.Clone();
        internal byte[] Snapshot => archive.Packed;
        internal PreparationArchive Archive => archive;
        internal PreviewCameraCaptureArtifact WithVerifiedShaderAdditions(PreparationArchive derivative)
            => new PreviewCameraCaptureArtifact(this, derivative);

        private PreviewCameraCaptureArtifact(PreviewCameraCaptureArtifact capture, PreparationArchive derivative)
        {
            archive = derivative;
            unpackedSource = capture.unpackedSource;
            originalSha256 = capture.originalSha256;
            Contracts = capture.Contracts;
            Omissions = capture.Omissions;
            AppendedMaterialInputs = capture.AppendedMaterialInputs;
            ShaderLineage = capture.ShaderLineage;
        }

        internal static string Hash(byte[] value) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(value)).Replace("-", "").ToLowerInvariant(); }

        /// <summary>Creates and reparses a capture derivative from a converted UnityFS6 or UnityFS7 artifact.</summary>
        /// <param name="convertedBytes">Immutable converted archive using the existing bounded final-writer convention.</param>
        /// <param name="reports">Exact reports whose capture records are owned by the preview service.</param>
        /// <returns>A private derivative, or unchanged byte snapshot when no report declares capture.</returns>
        /// <exception cref="InvalidDataException">Byte preservation, identity, schema or capture topology validation fails.</exception>
        /// <exception cref="NotSupportedException">A declared capture has no supported current-camera service.</exception>
        /// <remarks>All ordinary passes, program payloads, materials, object IDs and other object bytes are preserved.
        /// Default native GrabPass scanning must still inspect the result; unrelated or unsupported capture records remain blocked.</remarks>
        public static PreviewCameraCaptureArtifact Create(byte[] convertedBytes, IEnumerable<ShaderConversionReport> reports)
            => Create(convertedBytes, reports, false);

        /// <summary>Creates an owned capture derivative, optionally declaring absent consumed inputs for private native Material bindings.</summary>
        /// <param name="convertedBytes">Immutable complete converted archive.</param>
        /// <param name="reports">Exact reports whose capture records are owned by the preview service.</param>
        /// <param name="exposeNativeMaterialInputs">True appends only absent consumed texture declarations with exact converted dimensions and proved stored-input absence. Existing properties, material objects and programs remain unchanged.</param>
        /// <returns>A private derivative and complete appended-property audit.</returns>
        /// <exception cref="InvalidDataException">Original identity, preservation, property schema or stored input ownership validation fails.</exception>
        /// <exception cref="NotSupportedException">A declared capture has no supported current-camera service.</exception>
        public static PreviewCameraCaptureArtifact Create(byte[] convertedBytes, IEnumerable<ShaderConversionReport> reports,
            bool exposeNativeMaterialInputs)
            => Create(convertedBytes, reports, exposeNativeMaterialInputs, null);

        internal static PreviewCameraCaptureArtifact Create(byte[] convertedBytes, IEnumerable<ShaderConversionReport> reports,
            bool exposeNativeMaterialInputs, PreviewOriginalCaptureScope original2021Scope)
            => Create(convertedBytes, reports, exposeNativeMaterialInputs, original2021Scope, exposePairedCaptureInputs: false);

        internal static PreviewCameraCaptureArtifact Create(byte[] convertedBytes, IEnumerable<ShaderConversionReport> reports,
            bool exposeNativeMaterialInputs, PreviewOriginalCaptureScope original2021Scope, bool exposePairedCaptureInputs)
        {
            if (convertedBytes == null) throw new ArgumentNullException(nameof(convertedBytes));
            return CreatePrepared((byte[])convertedBytes.Clone(), reports, exposeNativeMaterialInputs, original2021Scope, exposePairedCaptureInputs);
        }

        internal static PreviewCameraCaptureArtifact CreatePrepared(PreparationArchive copy, IEnumerable<ShaderConversionReport> reports,
            bool exposeNativeMaterialInputs, PreviewOriginalCaptureScope original2021Scope, bool exposePairedCaptureInputs)
        {
            if (copy == null || reports == null) throw new ArgumentNullException();
            var contracts = new List<PreviewMonoShaderContract>();
            var omissions = new List<PreviewCameraCaptureOmission>();
            foreach (var report in reports.Where(DeclaresCapture).Distinct())
            {
                var omission = original2021Scope?.FindOmission(report);
                if (omission == null) contracts.AddRange(PreviewMonoShaderContract.ReadCameraCapturePasses(copy, report, null, original2021Scope));
                else omissions.Add(omission);
            }
            if (contracts.Count == 0 && omissions.Count == 0)
                return new PreviewCameraCaptureArtifact(copy, copy, Array.Empty<PreviewMonoShaderContract>(), Array.Empty<PreviewCameraCaptureMaterialInput>());
            var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
            var appended = new List<PreviewCameraCaptureMaterialInput>();
            var shaderLineage = new Dictionary<Tuple<string, long>, Tuple<string, string>>();
            var manager = new AssetsManager();
            try
            {
                Require(copy.IsUnpacked || copy.Packed.Length <= 512 * 1024 * 1024, "Capture artifact exceeds its bounded input profile.");
                var bundle = copy.OpenBundle(manager, "capture-preview-input");
                Require((bundle.file.Header.Version == 6 || bundle.file.Header.Version == 7)
                    && bundle.file.BlockAndDirInfo.DirectoryInfos.Count <= 4096,
                    "Capture derivative requires the converted UnityFS6 or UnityFS7 archive convention.");
                var raw = copy.IsUnpacked ? copy.Read(256 * 1024 * 1024, 4096) : new List<OriginalContentArchive.Member>();
                long expanded = 0;
                for (int index = 0; !copy.IsUnpacked && index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                {
                    bundle.file.GetFileRange(index, out long offset, out long size); expanded += size;
                    Require(size >= 0 && expanded <= 256 * 1024 * 1024, "Capture artifact exceeds its expanded byte budget.");
                    bundle.file.DataReader.Position = offset;
                    var payload = bundle.file.DataReader.ReadBytes(checked((int)size));
                    Require(payload.LongLength == size, "Truncated capture artifact member.");
                    raw.Add(new OriginalContentArchive.Member { Name = bundle.file.GetFileName(index),
                        Flags = bundle.file.BlockAndDirInfo.DirectoryInfos[index].Flags, Bytes = payload });
                }
                var plans = contracts.Select(contract => (contract.Report, Pass: contract.Capture))
                    .Concat(omissions.Select(omission => (omission.Report, omission.Pass)));
                var omittedByReport = omissions.ToDictionary(omission => omission.Report);
                var contractsByReport = contracts.ToLookup(contract => contract.Report);
                foreach (var group in plans.GroupBy(plan => plan.Report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Capture report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => ReadObject(assets.file, info));
                    expected.Add(group.Key, objects);
                    foreach (var shaderGroup in group.GroupBy(plan => plan.Report.ShaderPathId))
                    {
                        var report = shaderGroup.First().Report;
                        Require(shaderGroup.All(plan => ReferenceEquals(plan.Report, report)), "Capture Shader has conflicting source reports.");
                        var ordered = shaderGroup.Select(plan => plan.Pass).OrderBy(pass => pass.SourceCapturePass).ToArray();
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == shaderGroup.Key);
                        var tree = manager.ReadObjectTree(assets, info);
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Shader tree roundtrip changes unrelated bytes.");
                        string sourceHash = Hash(objects[info.PathId]);
                        bool omit = omittedByReport.TryGetValue(report, out var omission);
                        if (omit) Require(sourceHash == omission.SourceShaderSha256, "Omitted capture belongs to another graph Shader payload.");
                        var passes = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                        var array = passes.TemplateField.IsArray ? passes : PreviewMonoShaderContract.Get(passes, "Array");
                        if (omit)
                        {
                            var retained = omission.RetainedOrdinaryPassSha256;
                            Require(array.Children.Count == retained.Count + 1, "Omitted capture pass count changed.");
                            for (int i = 0; i < retained.Count; i++)
                                Require(PreviewMonoShaderContract.Number(array.Children[i + 1], "m_Type") == 0
                                    && Hash(array.Children[i + 1].WriteToByteArray(assets.file.Header.Endianness)) == retained[i],
                                    "Omitted capture retained an unexpected ordinary pass.");
                        }
                        var removed = new HashSet<int>(ordered.Select(pass => pass.SourceCapturePass));
                        Require(ordered.Select(pass => pass.SourceOrdinaryPass).Distinct().Count() == ordered.Length
                            && (removed.Count == ordered.Length || removed.Count == 1 && removed.Contains(0)
                                && ordered.All(pass => pass.TextureName == ordered[0].TextureName
                                    && pass.Named == ordered[0].Named && pass.CapturePassSha256 == ordered[0].CapturePassSha256))
                            && removed.Count == array.Children.Count(pass => PreviewMonoShaderContract.Number(pass, "m_Type") == 2)
                            && ordered.All(pass =>
                                pass.SourceCapturePass >= 0 && pass.SourceCapturePass < array.Children.Count
                                && pass.SourceOrdinaryPass > pass.SourceCapturePass && pass.SourceOrdinaryPass < array.Children.Count
                                && pass.DerivativeOrdinaryPass == pass.SourceOrdinaryPass - removed.Count(index => index < pass.SourceOrdinaryPass)
                                && PreviewMonoShaderContract.Number(array.Children[pass.SourceCapturePass], "m_Type") == 2
                                && PreviewMonoShaderContract.Number(array.Children[pass.SourceOrdinaryPass], "m_Type") == 0
                                && Hash(array.Children[pass.SourceCapturePass].WriteToByteArray(assets.file.Header.Endianness)) == pass.CapturePassSha256
                                && Hash(array.Children[pass.SourceOrdinaryPass].WriteToByteArray(assets.file.Header.Endianness)) == pass.OrdinaryPassSha256),
                            "Capture lineage changed before derivative creation.");
                        var nativeProbeResources = exposeNativeMaterialInputs && !omit
                            ? PreviewMonoShaderContract.NativeReflectionCaptureResources(tree, report, assets.file.Metadata.UnityVersion, assets.file.Header.Endianness)
                            : null;
                        array.Children = array.Children.Where((pass, index) => !removed.Contains(index)).ToList();
                        array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                        if (exposeNativeMaterialInputs && !omit)
                            AppendNativeMaterialInputs(tree, assets, manager, contractsByReport[report]
                                .OrderBy(contract => contract.Capture.SourceCapturePass).ToArray(), appended, nativeProbeResources);
                        else if (exposePairedCaptureInputs && !omit && ordered.Length == 1
                            && contractsByReport[report].Single() is PreviewMonoShaderContract paired
                            && paired.OriginalSpiCaptureSourceSha256 != null && paired.Capture.RequiresPairedCamera
                            && paired.Capture.OriginallyUnexposedTextureDimensions.TryGetValue(OriginalSpiCaptureCameraAliasProof.DepthTexture, out int dimension)
                            && dimension == 5)
                            AppendNativeMaterialInputs(tree, assets, manager, new[] { paired }, appended, null,
                                new HashSet<string>(StringComparer.Ordinal) { paired.Capture.TextureName, OriginalSpiCaptureCameraAliasProof.DepthTexture },
                                paired.Capture.ExposesPairedDepthTexelSize);
                        var rewritten = tree.WriteToByteArray(assets.file.Header.Endianness);
                        shaderLineage.Add(Tuple.Create(group.Key, info.PathId), Tuple.Create(sourceHash, Hash(rewritten)));
                        info.SetNewData(rewritten); objects[info.PathId] = rewritten;
                    }
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                }
                var derived = copy.Write(raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = derived.OpenBundle(manager, "capture-preview-output");
                foreach (var pair in expected)
                {
                    int index = raw.FindIndex(member => member.Name == pair.Key);
                    var assets = manager.LoadAssetsFileFromBundle(reopened, index, false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count, "Derivative changed serialized object count.");
                    foreach (var info in assets.file.AssetInfos)
                        Require(pair.Value.TryGetValue(info.PathId, out var value) && ReadObject(assets.file, info).SequenceEqual(value),
                            "Derivative changed serialized object bytes or identity at " + pair.Key + ":" + info.PathId + ".");
                }
                return new PreviewCameraCaptureArtifact(derived, copy, contracts.ToArray(), appended.ToArray(), shaderLineage, omissions.ToArray());
            }
            finally { manager.UnloadAll(); }
        }
        /// <summary>True only when the conversion report declares a named or per-object GrabPass service.</summary>
        public static bool DeclaresCapture(ShaderConversionReport report) => report != null && report.RuntimeRequirements.Any(requirement =>
            requirement.Kind == "NamedGrabPass" || requirement.Kind == "UnnamedGrabPass" || requirement.Kind == "PerObjectGrabPass" || requirement.Kind == "OriginalPerObjectPackedCapture"
            || requirement.Kind == "UnadmittedOriginalSpsCapture" || requirement.Kind == "UnadmittedOriginalSpiCapture"
            || requirement.Kind == "UnadmittedOriginalPairedCapture"
            || requirement.Kind == "OriginalFresnelPerObjectPackedCapture" || requirement.Kind == "TypedMonoArrayCapture");

        private static void AppendNativeMaterialInputs(AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager,
            PreviewMonoShaderContract[] contracts, List<PreviewCameraCaptureMaterialInput> audit, HashSet<string> nativeProbeResources,
            HashSet<string> onlyInputs = null, bool exposePairedDepthTexelSize = false)
        {
            const string depthSize = OriginalSpiCaptureCameraAliasProof.DepthTexelSize;
            var required = contracts.SelectMany(contract => contract.Capture.OriginallyUnexposedInputs)
                .Where(name => nativeProbeResources == null || !nativeProbeResources.Contains(name))
                .Where(name => onlyInputs == null || onlyInputs.Contains(name))
                .Concat(exposePairedDepthTexelSize ? new[] { depthSize } : Array.Empty<string>())
                .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            if (required.Length == 0) return;
            Require(contracts.All(contract => contract.Capture.OriginallyUnexposedInputs.All(name =>
                onlyInputs != null && !onlyInputs.Contains(name) || contract.Capture.StoredUnexposedInputs.Contains(name))),
                "A native capture bridge requires exact stored Material input-absence proof.");
            Require(!exposePairedDepthTexelSize || contracts.Length == 1 && contracts[0].Capture.StoredUnexposedInputs.Contains(depthSize),
                "The paired depth texel-size declaration requires exact stored Material input absence.");
            var properties = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var array = properties.TemplateField.IsArray ? properties : PreviewMonoShaderContract.Get(properties, "Array");
            var originals = array.Children.ToArray();
            var originalBytes = originals.Select(property => property.WriteToByteArray(assets.file.Header.Endianness)).ToArray();
            var declared = new HashSet<string>(originals.Select(property => PreviewMonoShaderContract.Get(property, "m_Name").AsString), StringComparer.Ordinal);
            Require(required.All(name => !declared.Contains(name)), "A native capture bridge cannot replace an authored Shader property.");
            if (tree.Children.Any(field => field.FieldName == "m_NonModifiableTextures"))
                Require(!PreviewMonoShaderContract.Items(tree, "m_NonModifiableTextures")
                    .Any(entry => required.Contains(PreviewMonoShaderContract.Get(entry, "first").AsString)),
                    "A native capture bridge cannot replace an immutable authored texture.");
            foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Material))
            {
                var material = manager.ReadObjectTree(assets, info); var shader = PreviewMonoShaderContract.Get(material, "m_Shader");
                if (PreviewMonoShaderContract.Number(shader, "m_FileID") != 0
                    || PreviewMonoShaderContract.Get(shader, "m_PathID").AsLong != contracts[0].Report.ShaderPathId) continue;
                var saved = PreviewMonoShaderContract.Get(material, "m_SavedProperties");
                foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    Require(!PreviewMonoShaderContract.Items(saved, bank).Any(entry => required.Contains(PreviewMonoShaderContract.Get(entry, "first").AsString)),
                        "A native capture bridge has a stored authored input override.");
            }
            var additions = new List<AssetTypeValueField>();
            foreach (string name in required)
            {
                bool isDepthSize = exposePairedDepthTexelSize && name == depthSize;
                int type = isDepthSize ? 1 : 4;
                int dimension = 1;
                if (!isDepthSize)
                {
                    var dimensions = contracts.Where(contract => contract.Capture.OriginallyUnexposedTextureDimensions.ContainsKey(name))
                        .Select(contract => contract.Capture.OriginallyUnexposedTextureDimensions[name]).Distinct().ToArray();
                    Require(dimensions.Length == 1 && dimensions[0] >= 2 && dimensions[0] <= 6, "A native capture bridge requires one exact material-bindable texture dimension.");
                    dimension = dimensions[0];
                }
                var property = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
                var expected = new[] { "m_Name", "m_Description", "m_Attributes", "m_Type", "m_Flags", "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]", "m_DefTexture" };
                Require(property.Children.Select(field => field.FieldName).SequenceEqual(expected), "Unsupported native capture property record schema.");
                PreviewMonoShaderContract.Get(property, "m_Name").AsString = name;
                PreviewMonoShaderContract.Get(property, "m_Description").AsString = name;
                PreviewMonoShaderContract.Get(property, "m_Type").AsInt = type;
                PreviewMonoShaderContract.Get(property, "m_Flags").AsUInt = 1;
                var texture = PreviewMonoShaderContract.Get(property, "m_DefTexture");
                Require(texture.Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_DefaultName", "m_TexDim" }),
                    "Unsupported native capture texture property schema.");
                PreviewMonoShaderContract.Get(texture, "m_DefaultName").AsString = "";
                PreviewMonoShaderContract.Get(texture, "m_TexDim").AsInt = dimension;
                additions.Add(property);
                var passes = contracts.Where(contract => isDepthSize || contract.Capture.OriginallyUnexposedInputs.Contains(name))
                    .Select(contract => contract.Capture.SourceOrdinaryPass).Distinct().OrderBy(index => index).ToArray();
                audit.Add(new PreviewCameraCaptureMaterialInput(contracts[0].Report.SerializedFile, contracts[0].Report.ShaderPathId,
                    name, type, dimension, passes, Hash(property.WriteToByteArray(assets.file.Header.Endianness))));
            }
            array.Children = originals.Concat(additions).ToList();
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
            Require(originals.Select((property, index) => property.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(originalBytes[index])).All(equal => equal),
                "A native capture bridge changed an original property record.");
        }
        private static byte[] ReadObject(AssetsFile file, AssetFileInfo info)
        { Require(info.ByteSize <= int.MaxValue, "Oversized object."); file.Reader.Position = info.GetAbsoluteByteOffset(file); return file.Reader.ReadBytes((int)info.ByteSize); }
        private static void Require(bool value, string reason) { if (!value) throw new InvalidDataException(reason); }
    }
}
