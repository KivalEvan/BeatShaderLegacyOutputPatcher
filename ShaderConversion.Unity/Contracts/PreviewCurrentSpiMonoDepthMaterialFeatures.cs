using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private sealed class CurrentSpiMonoDepthNotApplicableException : NotSupportedException
        { internal CurrentSpiMonoDepthNotApplicableException(string message) : base(message) { } }
        private static void RequireCurrentSpiMonoDepthProfile(bool condition, string message)
        { if (!condition) throw new CurrentSpiMonoDepthNotApplicableException(message); }

        internal CurrentSpiMonoDepthProof CurrentSpiMonoDepth;
        internal bool HasCurrentSpiMonoDepthInputs => CurrentSpiMonoDepth?.Matches(this) == true
            && LegacyParticleArrayDepth && LegacyParticleArrayDepthUnexposed
            && Textures.Any(input => input.Name == "_CameraDepthTexture" && input.CurrentCameraArrayDepth != null);

        internal sealed class CurrentSpiMonoDepthProof
        {
            private readonly ShaderConversionReport report;
            private readonly int pass;
            private readonly string states, metadata;
            internal readonly string SourceVersion;
            internal CurrentSpiMonoDepthProof(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states, string sourceVersion)
            { report = contract.Report; pass = contract.PassIndex; this.states = StateKey(states); metadata = MetadataKey(contract); SourceVersion = sourceVersion; }
            internal bool Matches(PreviewMonoShaderContract contract) => ReferenceEquals(report, contract.Report) && pass == contract.PassIndex
                && metadata == MetadataKey(contract) && contract.SinglePassNativeInputs && contract.MaterialPassSelection != null
                && states == StateKey(contract.MaterialPassSelection.States) && contract.HasNonInstancedViewer
                && contract.Capture == null && !contract.OriginalSpsView && !contract.Original2021DiagnosticView
                && !contract.NativeMaterialGlobalsDiagnostic && !contract.NativeRendererPropertyBlocks;
            internal static string StateKey(IReadOnlyDictionary<string, bool> values)
                => string.Join("|", values.OrderBy(value => value.Key, StringComparer.Ordinal).Select(value => value.Key + "=" + value.Value));
            private static string MetadataKey(PreviewMonoShaderContract contract)
                => string.Join("|", contract.Buffers.Select(buffer => buffer.Name + ":" + buffer.Bytes + ":" + buffer.DeferredOriginalInstancing + ":"
                    + string.Join(",", buffer.Fields.Select(field => field.Key + ":" + field.ArraySize + ":" + field.UnreadByProgram + ":" + field.UnconsumedVarying))))
                    + ";" + string.Join("|", contract.Textures.Select(input => input.Name + ":" + input.Dimension))
                    + ";" + string.Join(",", contract.Channels);
        }

        /// <summary>Reads an explicit generated-SPI MONO feature family using proved current camera and depth inputs.</summary>
        /// <param name="bytes">Exact converted artifact containing this report's unchanged retained originals and associated added stages.</param>
        /// <param name="report">Original-MONO report with complete original/output program-index and raw-DXBC hash provenance.</param>
        /// <param name="family">The separate current-input family, or null outside its source/provenance profile.</param>
        /// <returns>True after every stored feature cohort proves its exact selected input providers; false for a valid source outside the current-provider profile.</returns>
        /// <remarks>No original MONO camera/depth producer or unread source-group words are supplied. Resolve observes actual effective native selectors;
        /// source/global selector changes reject until re-registration. Current native depth still requires its exact stored Material owner, physical eye,
        /// camera, frame, projection/Z convention, extent/origin, resolve and submission lifetime. Default readers and original requirements are unchanged.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, program provenance or ownership disagrees.</exception>
        /// <exception cref="NotSupportedException">A selected component has no proved current or authored input provider.</exception>
        public static bool TryReadCurrentSpiMonoDepthFeatureFamily(byte[] bytes, ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => TryReadCurrentSpiMonoDepthFeatureFamily(bytes, report, out family, null);

        internal static bool TryReadCurrentSpiMonoDepthFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (report.MonoToSpi == null || !report.RuntimeRequirements.Any(requirement => requirement.Kind == "MonoToSpiParticleDepth"
                || requirement.Kind == "MonoToSpiAdditiveDepth") || report.StageConversions.Any(stage => !stage.OriginalProgramIndex.HasValue
                    || stage.OriginalProgramSha256 == null || stage.OutputProgramSha256 == null)) return false;
            try
            {
                family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                    if (subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1) return null;
                    var pass = Items(subs[0], "m_Passes")[0];
                    if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 || Get(pass, "m_HasInstancingVariant").AsBool
                        || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool
                        || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return null;
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    ValidateCurrentMonoSpiPrograms(tree, pass, report, assets.file.Metadata.UnityVersion, legacy);
                    var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                    if (cohorts.RetainsInstancing || !cohorts.Features.Contains("SOFTPARTICLES_ON")) return null;
                    var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                    var unexposed = new HashSet<string>(StringComparer.Ordinal); bool hasDepth = false;
                    foreach (var states in cohorts.States)
                    {
                        var contract = ReadCurrentMonoSpiDepthTree(tree, pass, report, assets, manager, states);
                        hasDepth |= contract.RequiresCurrentCameraArrayDepth;
                        foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name).Concat(contract.Textures.Select(input => input.Name)))
                            if (!properties.ContainsKey(name)) unexposed.Add(name);
                    }
                    if (!hasDepth) return null;
                    var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                        .Where(owner => Number(Get(owner, "m_Shader"), "m_FileID") == 0 && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                    RequireCurrentSpiMonoDepthProfile(owners.Length != 0 && HasNoNonModifiableTextures(tree), "Current SPI MONO inputs require exact local owners without immutable overrides.");
                    foreach (var owner in owners)
                    {
                        var saved = Get(owner, "m_SavedProperties");
                        foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                            foreach (var entry in Items(saved, bank)) RequireCurrentSpiMonoDepthProfile(!unexposed.Contains(Get(entry, "first").AsString), "An unexposed current SPI input has an authored override: " + Get(entry, "first").AsString);
                    }
                    return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, unexposed.ToArray(),
                        singlePassNativeInputs: true, snapshot: snapshot, currentSpiMonoDepthFeatures: true);
                });
            }
            catch (CurrentSpiMonoDepthNotApplicableException) { family = null; return false; }
            return family != null;
        }

        internal static bool TryReadCurrentSpiMonoDepthTrailSource(byte[] bytes, ShaderConversionReport report,
            out PreviewMonoShaderContract depthContract)
        {
            depthContract = null;
            if (!TryReadCurrentSpiMonoDepthFeatureFamily(bytes, report, out _)) return false;
            var contracts = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                return ReadMaterialFeatureCohorts(pass, UsesLegacyKeywordSchema(tree)).States
                    .Select(states => ReadCurrentMonoSpiDepthTree(tree, pass, report, assets, manager, states)).ToArray();
            });
            if (!contracts.All(PreviewNativeParticleProfiles.TrailOnly)) return false;
            // Planning needs the union's declaration, while runtime retains the exact
            // effective cohort. This witness never substitutes for native selection.
            depthContract = contracts.First(contract => contract.RequiresCurrentCameraArrayDepth);
            return true;
        }

        internal static PreviewMonoShaderContract[] ReadCurrentSpiMonoDepthMaterialPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(passes.Length == 1 && passes[0] == 0, "Current SPI MONO depth requires its exact sole primary pass.");
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                ValidateCurrentMonoSpiPrograms(tree, pass, report, assets.file.Metadata.UnityVersion, UsesLegacyKeywordSchema(tree));
                return new[] { ReadCurrentMonoSpiDepthTree(tree, pass, report, assets, manager, states) };
            });

        private static PreviewMonoShaderContract ReadCurrentMonoSpiDepthTree(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report, AssetsFileInstance assets, AssetsManager manager, IReadOnlyDictionary<string, bool> states)
        {
            bool legacy = UsesLegacyKeywordSchema(tree);
            Require(states != null && new HashSet<string>(ReadMaterialFeatureCohorts(pass, legacy).Features, StringComparer.Ordinal).SetEquals(states.Keys),
                "Current SPI MONO depth requires every effective source feature state.");
            var contract = ReadTree(tree, report, legacy, 0, states, currentSpiMonoDepth: true, currentSpiMonoSourceVersion: assets.file.Metadata.UnityVersion);
            RequireCurrentMonoSpiProducerLayout(contract, tree);
            if (contract.LegacyParticleArrayDepth) ReadLegacyArrayDepthOwners(contract, tree, assets, manager, currentSpiMonoDepth: true);
            contract.CurrentSpiMonoDepth = new CurrentSpiMonoDepthProof(contract, states, assets.file.Metadata.UnityVersion);
            return contract;
        }

        private static void ValidateCurrentMonoSpiPrograms(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report, string version, bool legacy)
        {
            Require(report.MonoToSpi != null && report.MonoToSpi.SourceVersion == version, "Current SPI MONO proof differs from the exact source version.");
            ValidateMonoFeatureAssociations(pass, report, legacy);
            var schema = ReadSerializationSchema(tree);
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Current SPI MONO program count differs from its report.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            for (int index = 0; index < report.MonoToSpi.Variants.Count; index++)
            {
                var variant = report.MonoToSpi.Variants[index]; var stage = report.StageConversions[index];
                var stageRecords = Items(Get(pass, variant.Vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                var added = stageRecords.Single(record => Number(record, "m_BlobIndex") == report.OriginalProgramCount + index);
                var originals = stageRecords.Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount
                        && Number(record, "m_GpuProgramType") == Number(added, "m_GpuProgramType")
                        && Number(record, "m_ShaderHardwareTier") == variant.HardwareTier
                        && Keywords(record, names, legacy).OrderBy(key => key, StringComparer.Ordinal)
                            .SequenceEqual(variant.GlobalKeywords.Concat(variant.LocalKeywords).OrderBy(key => key, StringComparer.Ordinal))).ToArray();
                Require(originals.Length == 1 && stage.OriginalProgramIndex == Number(originals[0], "m_BlobIndex"), "Current SPI MONO retained source index is missing or ambiguous.");
                byte[] Code(int at) => ShaderMetadataAccess.ParseProgram(programs[at]).Dxbc;
                Require(stage.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(Code(stage.OriginalProgramIndex.Value))
                    && stage.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(Code(report.OriginalProgramCount + index)),
                    "Current SPI MONO raw-DXBC source/output association differs from its exact retained programs.");
            }
        }

        private static void RequireCurrentMonoSpiProducerLayout(PreviewMonoShaderContract contract, AssetTypeValueField tree)
        {
            RequireCurrentSpiMonoDepthProfile(contract.HasNonInstancedViewer && !contract.OriginalSpsView && !contract.Original2021DiagnosticView
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing) && PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract),
                "Current SPI MONO inputs require their existing canonical object prefix and non-object-instanced cohort.");
            var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
            foreach (var field in contract.Buffers.Where(buffer => buffer.Name == "UnityPerCamera" || buffer.Name == "UnityStereoViewBuffer")
                .SelectMany(buffer => buffer.Fields))
                RequireCurrentSpiMonoDepthProfile(!properties.ContainsKey(field.Name), "Current SPI camera inputs cannot replace an authored Shader property: " + field.Name);
            foreach (var buffer in contract.Buffers)
            foreach (var field in buffer.Fields.Where(field => !field.UnreadByProgram && !field.UnconsumedVarying))
            {
                bool vector = field.Type == 0 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0;
                bool camera = buffer.Name == "UnityPerCamera" && buffer.Bytes == 144 && vector && field.Components == 4
                    && (field.Name == "_ProjectionParams" && field.Offset == 80 || field.Name == "_ZBufferParams" && field.Offset == 112);
                bool paired = buffer.Name == "UnityStereoViewBuffer" && buffer.Bytes == 1056 && field.Type == 0 && field.Rows == 4
                    && field.Components == 4 && field.Count == 2 && field.ArraySize == 2
                    && (field.Name == "unity_StereoMatrixV" && field.Offset == 256 || field.Name == "unity_StereoMatrixVP" && field.Offset == 512);
                bool material = buffer.Name == "$Globals" && vector && (properties.TryGetValue(field.Name, out int type)
                    && (field.Components == 1 && (type == 2 || type == 3) || field.Components >= 2 && field.Components <= 4 && (type == 0 || type == 1))
                    || field.Name.EndsWith("_ST", StringComparison.Ordinal) && field.Components == 4
                        && properties.TryGetValue(field.Name.Substring(0, field.Name.Length - 3), out int textureType) && textureType == 4);
                RequireCurrentSpiMonoDepthProfile(buffer.Name == "UnityPerDraw" || camera || paired || material,
                    "Selected generated SPI field has no proved current camera or authored Material producer: " + buffer.Name + "/" + field.Name);
            }
            foreach (var input in contract.Textures)
                RequireCurrentSpiMonoDepthProfile(input.Name == "_CameraDepthTexture" && input.Dimension == 5 && input.CurrentCameraArrayDepth != null
                    || input.Dimension == 2 && properties.TryGetValue(input.Name, out int type) && type == 4,
                    "Selected generated SPI resource has no current depth or authored Texture2D owner: " + input.Name);
        }
    }
}
