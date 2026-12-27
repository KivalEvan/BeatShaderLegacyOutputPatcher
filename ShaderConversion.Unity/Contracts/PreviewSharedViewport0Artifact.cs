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
    /// <summary>Exact source and private Shader lineage for a controlled shared-viewport0 derivative.</summary>
    /// <remarks>Original Shader/Material objects, pass scheduling and input obligations remain unchanged. No general native admission is supplied.</remarks>
    public sealed class PreviewSharedViewport0Receipt
    {
        internal readonly ShaderConversionReport Report;
        internal PreviewSharedViewport0Receipt(ShaderConversionReport report, int passIndex, long derivedId, string nativeName,
            string sourceHash, string derivedHash, IReadOnlyList<SharedViewport0ProgramWitness> programs, IReadOnlyDictionary<long, string> materials,
            string reflectionCubeProperty)
        {
            Report = report; CameraPassIndex = passIndex; DerivedShaderPathId = derivedId; NativeShaderName = nativeName;
            SourceShaderSha256 = sourceHash; DerivedShaderSha256 = derivedHash; SelectedCohort = Array.AsReadOnly(programs.ToArray());
            SourceMaterialSha256 = new ReadOnlyDictionary<long, string>(materials.ToDictionary(pair => pair.Key, pair => pair.Value));
            ReflectionCubePropertySha256 = reflectionCubeProperty;
        }
        /// <summary>Exact report member containing both Shader objects and unchanged Material owners.</summary>
        public string SerializedFile => Report.SerializedFile;
        /// <summary>Unchanged original Shader identity.</summary>
        public long ShaderPathId => Report.ShaderPathId;
        /// <summary>Added private Shader identity; resolve only through the owning member getter.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>Collision-checked private integrity name, never an ownership resolver.</summary>
        public string NativeShaderName { get; }
        /// <summary>Unchanged source camera pass index; its tag and authored order are retained.</summary>
        public int CameraPassIndex { get; }
        /// <summary>Complete unchanged original Shader object hash.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Complete added private Shader object hash.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>Complete independently reproduced selected vertex/fragment program cohort.</summary>
        public IReadOnlyList<SharedViewport0ProgramWitness> SelectedCohort { get; }
        /// <summary>Complete unchanged local Material snapshots retaining source Shader PPtrs, inputs and defaults.</summary>
        public IReadOnlyDictionary<long, string> SourceMaterialSha256 { get; }
        /// <summary>Exact added hidden unity_SpecCube0 Cube property record hash, or null when no property was added.</summary>
        public string ReflectionCubePropertySha256 { get; }

        internal void ValidateSource(byte[] source, PreviewMonoShaderContract contract)
        {
            if (!ReferenceEquals(contract.Report, Report) || contract.PassIndex != CameraPassIndex
                || !PreviewMonoShaderContract.CanUseSharedViewport0(contract))
                throw new InvalidDataException("Shared viewport0 exposure requires its exact source report, pass, input proof and Material owners.");
            PreviewMonoShaderContract.WithSharedViewport0Tree(source, Report, contract, (tree, assets, manager) =>
            {
                var shader = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == ShaderPathId);
                if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, shader)) != SourceShaderSha256)
                    throw new InvalidDataException("Shared viewport0 receipt belongs to another original Shader object.");
                if (!contract.StoredMaterialOwners.OrderBy(id => id).SequenceEqual(SourceMaterialSha256.Keys.OrderBy(id => id)))
                    throw new InvalidDataException("Shared viewport0 receipt differs from the complete stored Material owner set.");
                foreach (var material in SourceMaterialSha256)
                {
                    var owner = assets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == material.Key);
                    if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, owner)) != material.Value)
                        throw new InvalidDataException("Shared viewport0 receipt belongs to another stored Material/default snapshot.");
                }
                var derived = PreviewSharedViewport0Artifact.CreatePrivateShader(tree, Report, contract, assets, manager, NativeShaderName,
                    out var programs, out var cubeProperty);
                if (PreviewCameraCaptureArtifact.Hash(derived) != DerivedShaderSha256 || cubeProperty != ReflectionCubePropertySha256
                    || !programs.Select(ProgramIdentity).SequenceEqual(SelectedCohort.Select(ProgramIdentity)))
                    throw new InvalidDataException("Shared viewport0 private Shader, complete cohort or hidden Cube property cannot independently replay.");
                return true;
            });
        }
        private static Tuple<int, int, int, string, string> ProgramIdentity(SharedViewport0ProgramWitness program)
            => Tuple.Create(program.ProgramIndex, program.OriginalProgramIndex, program.Stage, program.SourceDxbcSha256, program.DerivedDxbcSha256);

        internal void ValidateDerivedShader(byte[] shader)
        {
            if (PreviewCameraCaptureArtifact.Hash(shader) != DerivedShaderSha256)
                throw new InvalidDataException("Shared viewport0 delivered Shader differs from its complete private program/property receipt.");
        }
    }

    /// <summary>Private Shader copies regenerated before converter-added viewport routing for an explicitly controlled shared-viewport0 camera.</summary>
    /// <remarks>Every pre-existing object and PPtr remains unchanged. All pass tags, states, order and selectors are retained; private copies change only proved compatibility
    /// vertex programs and optionally append one authenticated hidden Cube property for an unexposed current-scene reflection input.
    /// This artifact supplies no camera inputs, renderer admission or scheduling policy.</remarks>
    public sealed class PreviewSharedViewport0Artifact
    {
        private sealed class SourceSnapshot
        {
            internal byte[] Shader;
            internal Dictionary<long, byte[]> Materials;
        }
        private readonly byte[] bytes;
        private PreviewSharedViewport0Artifact(byte[] bytes, string source, PreviewSharedViewport0Receipt[] receipts)
        { this.bytes = bytes; OriginalSha256 = source; Sha256 = PreviewCameraCaptureArtifact.Hash(bytes); Receipts = Array.AsReadOnly(receipts); }
        /// <summary>Hash of the complete archive immediately before this derivative.</summary>
        public string OriginalSha256 { get; }
        /// <summary>Hash of the archive containing the added private Shader objects.</summary>
        public string Sha256 { get; }
        /// <summary>Immutable exact source and complete program-cohort lineage.</summary>
        public IReadOnlyList<PreviewSharedViewport0Receipt> Receipts { get; }
        /// <summary>Returns an independent caller-owned copy of the derivative bytes.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();
        internal byte[] Snapshot => bytes;

        /// <summary>Adds source-qualified private shared-viewport0 Shaders without changing pass scheduling.</summary>
        /// <param name="convertedBytes">Owned converted archive or a separately audited preview derivative whose original Shader objects are retained.</param>
        /// <param name="qualificationBytes">Unchanged converted report archive, before private preview derivatives.</param>
        /// <param name="reports">Exact original conversion report instances. Unsupported profiles and already-modified original Shader objects are left unchanged.</param>
        /// <returns>An independent bounded archive and exact receipts. No native handles or rendering admission are created.</returns>
        /// <exception cref="ArgumentNullException">The source, report collection or a report is null.</exception>
        /// <exception cref="InvalidDataException">Archive bounds, source/report identity, executable structure or preservation checks disagree.</exception>
        public static PreviewSharedViewport0Artifact Create(byte[] convertedBytes, byte[] qualificationBytes, IEnumerable<ShaderConversionReport> reports)
        {
            if (convertedBytes == null || qualificationBytes == null || reports == null) throw new ArgumentNullException();
            Require(qualificationBytes.Length >= 32 && qualificationBytes.Length <= 512 * 1024 * 1024, "Shared viewport0 qualification archive exceeds bounded limits.");
            Require(convertedBytes.Length >= 32 && convertedBytes.Length <= 512 * 1024 * 1024, "Native shared viewport0 artifact exceeds bounded archive limits.");
            var selected = reports.ToArray();
            if (selected.Any(report => report == null)) throw new ArgumentNullException(nameof(reports));
            selected = selected.Distinct().OrderBy(report => report.SerializedFile, StringComparer.Ordinal)
                .ThenBy(report => report.ShaderPathId).ToArray();
            Require(selected.GroupBy(report => new { report.SerializedFile, report.ShaderPathId }).All(group => group.Count() == 1),
                "Native shared viewport0 source identity has multiple report instances.");
            selected = selected.Where(IsSourceCandidate).ToArray();
            var source = (byte[])convertedBytes.Clone();
            string sourceHash = PreviewCameraCaptureArtifact.Hash(source);
            var receipts = new List<PreviewSharedViewport0Receipt>();
            if (selected.Length == 0) return new PreviewSharedViewport0Artifact(source, sourceHash, receipts.ToArray());
            var qualification = ReferenceEquals(convertedBytes, qualificationBytes) ? source : (byte[])qualificationBytes.Clone();
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096);
                var expected = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "shared-viewport0-input", true);
                foreach (var group in selected.GroupBy(report => report.SerializedFile, StringComparer.Ordinal))
                {
                    int index = raw.FindIndex(member => member.Name == group.Key);
                    Require(index >= 0, "Native shared viewport0 report member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => PreviewNativeSchedulingArtifact.ReadObject(assets.file, info));
                    foreach (var report in group)
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                        var tree = manager.GetBaseField(assets, info);
                        PreviewMonoShaderContract contract;
                        try { contract = PreviewMonoShaderContract.Read(qualification, report); }
                        catch (NotSupportedException) { continue; }
                        if (!PreviewMonoShaderContract.CanUseSharedViewport0(contract)) continue;
                        SourceSnapshot original;
                        try { original = PreviewMonoShaderContract.WithSharedViewport0Tree(qualification, report, contract, (originalTree, originalAssets, originalManager) =>
                        {
                            var originalInfo = originalAssets.file.GetAssetsOfType(AssetClassID.Shader).Single(item => item.PathId == report.ShaderPathId);
                            return new SourceSnapshot { Shader = PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file, originalInfo),
                                Materials = contract.StoredMaterialOwners.ToDictionary(owner => owner, owner => PreviewNativeSchedulingArtifact.ReadObject(originalAssets.file,
                                    originalAssets.file.GetAssetsOfType(AssetClassID.Material).Single(item => item.PathId == owner))) };
                        }); }
                        catch (NotSupportedException) { continue; }
                        // Earlier identity derivatives can modify the original Shader.
                        // They need their own composition proof; never overwrite or bypass one.
                        if (!objects[info.PathId].SequenceEqual(original.Shader)) continue;
                        // A projected member can omit unrelated owners. Exact native
                        // ownership of the full source set remains unsupported in that case.
                        if (original.Materials.Keys.Any(owner => !objects.ContainsKey(owner))) continue;
                        Require(original.Materials.All(pair => objects[pair.Key].SequenceEqual(pair.Value)),
                            "Shared viewport0 derivative changed a qualified source Material/default snapshot.");
                        Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(objects[info.PathId]), "Shared viewport0 source Shader does not roundtrip exactly.");
                        long derivedId = long.MinValue;
                        while (assets.file.AssetInfos.Any(item => item.PathId == derivedId)) derivedId++;
                        string nativeName = "Hidden/ShaderConversionPreview/SharedViewport0/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(
                            sourceHash + "\n" + group.Key + "\n" + info.PathId.ToString(CultureInfo.InvariantCulture)));
                        Require(!assets.file.GetAssetsOfType(AssetClassID.Shader).Any(item => manager.GetBaseField(assets, item)["m_Name"].AsString == nativeName),
                            "Shared viewport0 derivative already exists; do not apply it twice.");
                        byte[] changed; IReadOnlyList<SharedViewport0ProgramWitness> programs; string cubeProperty;
                        try { changed = CreatePrivateShader(tree, report, contract, assets, manager, nativeName, out programs, out cubeProperty); }
                        catch (NotSupportedException) { continue; }
                        receipts.Add(new PreviewSharedViewport0Receipt(report, contract.PassIndex, derivedId, nativeName,
                            PreviewCameraCaptureArtifact.Hash(original.Shader), PreviewCameraCaptureArtifact.Hash(changed), programs,
                            original.Materials.ToDictionary(pair => pair.Key, pair => PreviewCameraCaptureArtifact.Hash(pair.Value)), cubeProperty));
                        var added = new AssetFileInfo { PathId = derivedId, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                            ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                        added.SetNewData(changed); assets.file.AssetInfos.Add(added); objects.Add(derivedId, changed);
                    }
                    if (!receipts.Any(receipt => receipt.SerializedFile == group.Key)) continue;
                    expected.Add(group.Key, objects);
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[index].Bytes = stream.ToArray(); }
                }
                if (receipts.Count == 0) return new PreviewSharedViewport0Artifact(source, sourceHash, receipts.ToArray());
                var output = OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
                manager.UnloadAll();
                var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "shared-viewport0-output", true);
                foreach (var pair in expected)
                {
                    int index = raw.FindIndex(member => member.Name == pair.Key);
                    var assets = manager.LoadAssetsFileFromBundle(reopened, index, false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count, "Native shared viewport0 derivative changes object count outside its additions.");
                    foreach (var info in assets.file.AssetInfos)
                        Require(pair.Value.TryGetValue(info.PathId, out var bytes) && PreviewNativeSchedulingArtifact.ReadObject(assets.file, info).SequenceEqual(bytes),
                            "Native shared viewport0 derivative changes an original object or unexpected bytes.");
                    foreach (var receipt in receipts.Where(value => value.SerializedFile == pair.Key))
                        receipt.ValidateDerivedShader(pair.Value[receipt.DerivedShaderPathId]);
                }
                return new PreviewSharedViewport0Artifact(output, sourceHash, receipts.ToArray());
            }
            finally { manager.UnloadAll(); }
        }

        internal static bool IsSourceCandidate(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource?.StaticFirstEye != null);

        internal static byte[] CreatePrivateShader(AssetTypeValueField source, ShaderConversionReport report, PreviewMonoShaderContract contract,
            AssetsFileInstance assets, AssetsManager manager, string nativeName, out IReadOnlyList<SharedViewport0ProgramWitness> programs,
            out string cubeProperty)
        {
            var derived = SharedViewport0ShaderArtifact.Create(source, report, assets.file.Metadata.UnityVersion, nativeName, assets.file.Header.Endianness);
            programs = derived.Programs; cubeProperty = null;
            var bytes = derived.CopyShaderBytes();
            var owners = contract.ReadCurrentSceneReflectionOwners(source, assets, manager);
            if (owners == null || owners.Length == 0) return bytes;
            AssetTypeValueField tree;
            using (var reader = new AssetsFileReader(new MemoryStream(bytes, false)) { BigEndian = assets.file.Header.Endianness })
            {
                tree = source.TemplateField.MakeValue(reader);
                Require(reader.Position == bytes.Length, "Private reflection Shader has trailing payload.");
            }
            var properties = PropertyArray(tree);
            var property = CreateReflectionCubeProperty(properties);
            int count = properties.Children.Count;
            var previousValue = properties.Value;
            properties.Children.Add(property);
            properties.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(count + 1));
            var changed = tree.WriteToByteArray(assets.file.Header.Endianness);
            cubeProperty = PreviewCameraCaptureArtifact.Hash(property.WriteToByteArray(assets.file.Header.Endianness));
            // The original Shader and complete compiled table were proved above. Only
            // this property is appended to the owned private copy, without any slot/name rewrite.
            properties.Children.RemoveAt(count); properties.Value = previousValue;
            Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(bytes),
                "Private reflection property changed bytes outside its exact appended declaration.");
            return changed;
        }

        private static AssetTypeValueField PropertyArray(AssetTypeValueField tree)
        {
            var field = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            return field.TemplateField.IsArray ? field : PreviewMonoShaderContract.Get(field, "Array");
        }

        private static AssetTypeValueField CreateReflectionCubeProperty(AssetTypeValueField array)
        {
            const string name = PreviewCurrentSceneReflectionProfile.CubeName;
            Require(!array.Children.Any(property => PreviewMonoShaderContract.Get(property, "m_Name").AsString == name),
                "Private reflection Cube declaration cannot replace an authored property.");
            var result = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
            Require(result.Children.Select(field => field.FieldName).SequenceEqual(new[] {
                "m_Name", "m_Description", "m_Attributes", "m_Type", "m_Flags", "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]", "m_DefTexture"
            }), "Unsupported hidden reflection Cube property schema.");
            PreviewMonoShaderContract.Get(result, "m_Name").AsString = name;
            PreviewMonoShaderContract.Get(result, "m_Description").AsString = name;
            PreviewMonoShaderContract.Get(result, "m_Type").AsInt = 4;
            PreviewMonoShaderContract.Get(result, "m_Flags").AsUInt = 1;
            var texture = PreviewMonoShaderContract.Get(result, "m_DefTexture");
            Require(texture.Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_DefaultName", "m_TexDim" }),
                "Unsupported hidden reflection Cube default schema.");
            PreviewMonoShaderContract.Get(texture, "m_DefaultName").AsString = "";
            PreviewMonoShaderContract.Get(texture, "m_TexDim").AsInt = 4;
            return result;
        }

        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidDataException(reason); }
    }
}
