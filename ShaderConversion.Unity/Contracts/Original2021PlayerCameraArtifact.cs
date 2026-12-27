using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    /// <summary>Complete ordered Original-2021 player camera source with separately qualified current static inputs.</summary>
    /// <remarks>The complete original report and source obligations remain held. Native owners, geometry and actual cameras are admitted separately.</remarks>
    public sealed class Original2021PlayerCameraArtifact : NativeCameraArtifact
    {
        private readonly AssetTypeValueField tree;
        private readonly string[] passNames, modeTagNames, modes, objectSelectors, disabledSelectors, features;
        internal Preview2021PlayerProgramReader.OrderedCameraFamily SourceFamily { get; }
        internal PreparedMonoCameraAliasProof MonoCameraProof { get; }
        internal OriginalAuthoredSubshaderSelectionData AuthoredSelection { get; }
        internal bool HasNoShadowPassOrInputs { get; }
        /// <summary>The sole untagged camera pass is shadowless while its declared fallback/dependencies cannot reach the force-off draw.</summary>
        internal bool SuppressesForceOffShadowlessExecution { get; }
        internal IReadOnlyDictionary<string, int> PropertyTypes { get; }
        internal IReadOnlyDictionary<string, bool> KeywordOverridability { get; }
        internal IReadOnlyList<string> MaterialFeatures => features;
        internal override IReadOnlyList<string> RetainedObjectSelectors => objectSelectors;
        internal override bool RetainsSourceInstancingCapability => true;
        internal override IReadOnlyList<string> DisabledEngineSelectors => disabledSelectors;
        internal override AssetTypeValueField CopyPrivateTree() => tree.Clone();

        private Original2021PlayerCameraArtifact(OriginalPrivateShaderProjection projection,
            Preview2021PlayerProgramReader.OrderedCameraFamily family, PreparedMonoCameraAliasProof mono,
            IReadOnlyDictionary<string, int> properties, OriginalAuthoredSubshaderSelectionData authoredSelection)
            : base(projection, family.Report, family.SourceShaderSha256, mono.ExecutionShaderSha256,
                NativeCameraSourceLineage.Original2021Player, mono.StageOccurrences, family.Report.RuntimeRequirements.ToArray(), family.Omissions)
        {
            tree = projection.PrivateTree.Clone(); SourceFamily = family; MonoCameraProof = mono; PropertyTypes = properties;
            AuthoredSelection = authoredSelection;
            if (!ReferenceEquals(mono.Report, Report) || mono.OriginalShaderSha256 != SourceShaderSha256
                || mono.ExecutionShaderSha256 != PrivateShaderSha256 || mono.ExecutionPassCount != ExecutionPassCount)
                throw new NotSupportedException("Player camera lost its complete source/execution/conditional mono proof identity.");
            var original = family.CopySourceTree(); var parsed = Get(original, "m_ParsedForm");
            // A complete ordinary color pass has no shadow caster or fallback. Create
            // additionally qualifies every variant against only camera, transform and material inputs.
            HasNoShadowPassOrInputs = ExecutionPassCount == 1 && !OmittedPasses.Any(pass => pass.Kind == CameraAuxiliaryPassKind.ShadowCasting)
                && !ShaderDependencyRequirements.HasDeclarations(original);
            var passes = Items(Items(parsed, "m_SubShaders").Single(), "m_Passes");
            passNames = passes.Select(pass => Get(Get(pass, "m_State"), "m_Name").AsString).ToArray();
            var tags = passes.Select(pass => Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).SingleOrDefault()).ToArray();
            modeTagNames = tags.Select(tag => tag == null ? "LightMode" : Get(tag, "first").AsString).ToArray();
            modes = tags.Select(tag => tag == null ? "" : Get(tag, "second").AsString).ToArray();
            var names = Items(parsed, "m_KeywordNames").Select(name => name.AsString).ToArray();
            var flagField = Get(parsed, "m_KeywordFlags"); var flags = flagField.TemplateField.IsArray ? flagField : Get(flagField, "Array");
            var values = flags.Value.ValueType == AssetValueType.ByteArray ? flags.AsByteArray : flags.Children.Select(flag => checked((byte)flag.AsInt)).ToArray();
            objectSelectors = names.Where(IsObjectSelector).ToArray();
            disabledSelectors = OmittedPasses.Count == 0 ? objectSelectors
                : names.Where(name => IsObjectSelector(name) || PreparedMonoCameraAliasProof.IsPlayerLightingSelector(name)).ToArray();
            features = family.Passes.SelectMany(pass => pass.Features).Concat(disabledSelectors).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            KeywordOverridability = new ReadOnlyDictionary<string, bool>(features.ToDictionary(name => name,
                name => values[System.Array.IndexOf(names, name)] == 0, StringComparer.Ordinal));
            SuppressesForceOffShadowlessExecution = ExecutionPassCount == 1 && OmittedPasses.Count == 0
                && ProvesFallbackOnlyForceOffShadowlessExecution(original, family.Report, authoredSelection, features);
        }

        // The Player route force-off draw executes only this one authored untagged pass.
        // Fallback/dependency declarations prevent the no-shadow proof, but cannot reach
        // the controlled draw or a camera pass when the owned source stays force-off.
        private static bool ProvesFallbackOnlyForceOffShadowlessExecution(AssetTypeValueField original,
            ShaderConversionReport report, OriginalAuthoredSubshaderSelectionData authoredSelection, string[] features)
        {
            if (original == null || report == null || authoredSelection == null || features == null) return false;
            if (!ShaderDependencyRequirements.HasDeclarations(original)) return false;
            var authored = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
            if (authored.Length != 1 || !ReferenceEquals(authored[0].AuthoredSubshaderSelection, authoredSelection)
                || authoredSelection.AuthoredSubshaderCount != 1 || authoredSelection.AuthoredPasses.Count != 1) return false;
            var pass = authoredSelection.AuthoredPasses[0];
            if (pass.SubShaderIndex != 0 || pass.PassIndex != 0 || pass.SerializedType != 0
                || !string.IsNullOrEmpty(pass.UseName) || !string.IsNullOrEmpty(pass.TextureName)
                || !string.IsNullOrEmpty(pass.LightMode)
                || !pass.StoredStages.SequenceEqual(new[] { "progVertex", "progFragment" })) return false;
            var form = Get(original, "m_ParsedForm");
            var subs = Items(form, "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count != 1 || Number(passes[0], "m_Type") != 0) return false;
            var tags = Items(Get(Get(passes[0], "m_State"), "m_Tags"), "tags");
            if (tags.Any(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                || Get(tag, "second").AsString.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))) return false;
            if (features.Any(PreviewMonoShaderContract.IsShadowOrLightmapSelector)) return false;
            foreach (var requirement in report.RuntimeRequirements)
            {
                if (requirement.PassIndex.HasValue && requirement.PassIndex != 0) continue;
                if (requirement.Kind.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
                    || requirement.Kind.Contains("Lightmap", StringComparison.OrdinalIgnoreCase)
                    || PreviewMonoShaderContract.IsShadowOrLightmapSelector(requirement.BindingName)
                    || requirement.PassIndex == 0 && PreviewMonoShaderContract.IsShadowOrLightmapExecutionName(requirement.BindingName)
                    || requirement.NativeTexture != null && PreviewMonoShaderContract.IsShadowOrLightmapExecutionName(requirement.NativeTexture.BindingName)
                    || requirement.NativeBuffer != null && requirement.NativeBuffer.Members.Any(member =>
                        PreviewMonoShaderContract.IsShadowOrLightmapExecutionName(member.Parameter.Semantic))) return false;
            }
            return true;
        }

        /// <summary>Cheap report eligibility only; full source, current-input, native owner and camera proofs remain separate.</summary>
        public static bool IsCandidate(ShaderConversionReport report)
        {
            if (report == null) return false;
            var sources = report.RuntimeRequirements.Where(requirement => requirement.Original2021Source != null).ToArray();
            if (report.OriginalProgramCount <= 0 || report.OutputProgramCount > 2048 || sources.Length == 0
                || sources.Length != report.StageConversions.Count || sources.Length != report.OutputProgramCount - report.OriginalProgramCount
                || report.StageConversions.Any(stage => (stage.Stage != "Vertex" && stage.Stage != "Fragment") || !stage.StereoInstancing)
                || report.RuntimeRequirements.Any(requirement => requirement.Unity2021PipelineSource != null || requirement.Unity2021MonoSource != null)
                || PreviewCameraCaptureArtifact.DeclaresCapture(report)) return false;
            var routes = report.RuntimeRequirements.Where(requirement => requirement.Kind == "PassRouting").ToArray();
            bool baseOnly = PreparedMonoCameraAliasProof.PlayerForwardSourcePassCount(report) != 0;
            if (routes.Length == 0 || routes.Length > 8 || routes.Any(route => route.SubShaderIndex != 0 || !route.PassIndex.HasValue
                || !(string.IsNullOrEmpty(route.BindingName) || route.BindingName.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || route.BindingName.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase) || baseOnly))) return false;
            var passes = routes.Select(route => route.PassIndex.Value).OrderBy(pass => pass).ToArray();
            return passes.SequenceEqual(Enumerable.Range(0, passes.Length))
                && sources.All(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex.HasValue
                    && passes.Contains(requirement.PassIndex.Value) && requirement.Original2021Source.Plan.Stereo
                    && (requirement.Original2021Source.Plan.Stage == 0 || requirement.Original2021Source.Plan.Stage == 1))
                && passes.All(pass => sources.Any(requirement => requirement.PassIndex == pass && requirement.Original2021Source.Plan.Stage == 1)
                    && sources.Any(requirement => requirement.PassIndex == pass && requirement.Original2021Source.Plan.Stage == 0));
        }

        internal static Original2021PlayerCameraArtifact Create(PreparationArchive bytes, ShaderConversionReport report, out PreparationArchive output)
        {
            Preview2021PlayerProgramReader.OrderedCameraFamily family = null;
            PreparedMonoCameraAliasProof mono = null; IReadOnlyDictionary<string, int> properties = null;
            OriginalAuthoredSubshaderSelectionData authoredSelection = null;
            var projection = OriginalPrivateShaderProjection.Create(bytes, report, (source, version, bigEndian) =>
            {
                if (bigEndian) throw new NotSupportedException("Player camera execution requires its authenticated little-endian storage.");
                family = Preview2021PlayerProgramReader.ReadCompleteOrderedCameraFamily(source, report);
                properties = ReadOriginal2021PlayerCameraPropertyTypes(source);
                var execution = source.Clone(); var form = Get(execution, "m_ParsedForm");
                string name = "Hidden/ShaderConversion/Original2021PlayerCamera/" + family.SourceShaderSha256;
                Get(execution, "m_Name").AsString = Get(form, "m_Name").AsString = name;
                foreach (var pass in Items(Items(form, "m_SubShaders").Single(), "m_Passes"))
                {
                    var tags = Get(Get(Get(pass, "m_State"), "m_Tags"), "tags");
                    if (!Items(Get(Get(pass, "m_State"), "m_Tags"), "tags").Any(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)))
                        ShaderFields.AppendPair(ShaderFields.Array(tags), "LightMode", "");
                }
                string executionHash = PreviewCameraCaptureArtifact.Hash(execution.WriteToByteArray(false));
                mono = PreparedMonoCameraAliasProof.CreateOriginal2021Player(source, execution, report, version, bigEndian, executionHash,
                    out authoredSelection);
                return execution;
            });
            var result = new Original2021PlayerCameraArtifact(projection, family, mono, properties, authoredSelection);
            output = projection.Archive;
            return result;
        }

        internal PreviewMonoShaderContract ReadQualifiedPass(int executionPass, IReadOnlyDictionary<string, bool> states,
            IReadOnlyDictionary<string, int> properties)
            => ReadOriginal2021PlayerCameraContract(this, executionPass, states, properties);

        internal bool OwnsQualifiedContract(PreviewMonoShaderContract contract)
            => contract?.Original2021PlayerCameraInputs?.Matches(this, contract) == true;

        internal void ValidatePrimaryShader(Shader shader, bool source = false)
        {
            var authored = AuthoredSelection;
            if (!shader || !shader.isSupported || shader.subshaderCount == 0
                || shader.GetPassCountInSubshader(0) != (source ? passNames.Length : ExecutionPassCount)
                || authored == null && shader.subshaderCount != 1)
                throw new NotSupportedException("Player camera lost its complete native primary pass partition.");
            if (authored == null) return;
            var tag = new ShaderTagId(authored.TagName);
            if (shader.FindSubshaderTagValue(0, tag).name != authored.TagValue)
                throw new NotSupportedException("Player camera lost its authenticated authored-primary tag.");
            for (int sub = 1; sub < shader.subshaderCount; sub++)
                if (!string.IsNullOrEmpty(shader.FindSubshaderTagValue(sub, tag).name))
                    throw new NotSupportedException("A player fallback acquired the authored-primary tag.");
        }

        internal void ValidatePrimaryMaterial(Material material, bool source = false)
        {
            if (!material || material.passCount != (source ? passNames.Length : ExecutionPassCount)
                || AuthoredSelection != null && material.GetTag(AuthoredSelection.TagName, false, "") != AuthoredSelection.TagValue)
                throw new NotSupportedException("The player camera Material does not select its authenticated authored primary.");
        }

        internal override void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe)
        {
            var original = owner.OriginalShader; var execution = owner.PrivateShader;
            if (!ReferenceEquals(owner.Prepared.CameraArtifact, this))
                throw new NotSupportedException("Player camera lost its exact source/private owner.");
            ValidatePrimaryShader(original, true); ValidatePrimaryShader(execution);
            ValidatePrimaryMaterial(source, true); ValidatePrimaryMaterial(owner.Source, true); ValidatePrimaryMaterial(originalProbe, true);
            ValidatePrimaryMaterial(copy); ValidatePrimaryMaterial(privateProbe);
            for (int pass = 0; pass < ExecutionPassCount; pass++)
            {
                var tag = new ShaderTagId(modeTagNames[pass]);
                bool MatchesName(Material material, Material probe) => material.GetPassName(pass) == probe.GetPassName(pass)
                    && (passNames[pass].Length == 0 || probe.GetPassName(pass) == passNames[pass]);
                if (original.FindPassTagValue(0, pass, tag).name != modes[pass]
                    || execution.FindPassTagValue(0, pass, tag).name != modes[pass]
                    || !MatchesName(source, originalProbe) || !MatchesName(owner.Source, originalProbe) || !MatchesName(copy, privateProbe)
                    || !source.GetShaderPassEnabled(modes[pass]) || !owner.Source.GetShaderPassEnabled(modes[pass]) || !copy.GetShaderPassEnabled(modes[pass])
                    || !source.GetShaderPassEnabled(passNames[pass]) || !owner.Source.GetShaderPassEnabled(passNames[pass]) || !copy.GetShaderPassEnabled(passNames[pass]))
                    throw new NotSupportedException("Player camera changed an exact authored ordinal, native pass name/tag or enabled selector.");
            }
            if (copy.IsKeywordEnabled("INSTANCING_ON") || copy.IsKeywordEnabled("PROCEDURAL_INSTANCING_ON") || copy.IsKeywordEnabled("DOTS_INSTANCING_ON"))
                throw new NotSupportedException("Player camera selected an original object-instancing keyword on its owned execution copy.");
        }

        private static bool IsObjectSelector(string name) => name == "INSTANCING_ON" || name == "PROCEDURAL_INSTANCING_ON" || name == "DOTS_INSTANCING_ON";
    }

    // A selected contract may be copied for native ownership, vertex proof and mono views.
    // Those copies retain these immutable metadata references; the original diagnostic reader is unchanged.
    internal sealed class Original2021PlayerCameraInputProof
    {
        private readonly Original2021PlayerCameraArtifact artifact;
        private readonly ShaderConversionReport report;
        private readonly int pass;
        private readonly PreviewMonoShaderContract.Buffer[] buffers;
        private readonly PreviewMonoShaderContract.TextureInput[] textures;
        private readonly int[] channels;
        private readonly string[] groups, keywords, deferred, stateProperties;
        private readonly IReadOnlyDictionary<string, int> properties;
        private readonly PreviewSourcePass[][] nativeLayouts;
        internal Original2021PlayerCameraInputProof(Original2021PlayerCameraArtifact artifact, PreviewMonoShaderContract contract)
        {
            this.artifact = artifact; report = contract.Report; pass = contract.PassIndex;
            buffers = contract.Buffers; textures = contract.Textures; channels = contract.Channels;
            groups = contract.NativeAuthoredMaterialGroups; keywords = contract.RequiredViewerKeywords;
            deferred = contract.DeferredRequirements; stateProperties = contract.StateProperties;
            properties = contract.RetainedNativePropertyTypes; nativeLayouts = contract.NativePassLayouts;
        }
        internal bool Matches(Original2021PlayerCameraArtifact expected, PreviewMonoShaderContract contract)
            => ReferenceEquals(expected, artifact) && ReferenceEquals(contract.NativeCameraExecutionArtifact, artifact)
                && ReferenceEquals(contract.Report, report) && contract.PassIndex == pass
                && ReferenceEquals(contract.Buffers, buffers) && ReferenceEquals(contract.Textures, textures)
                && ReferenceEquals(contract.Channels, channels) && ReferenceEquals(contract.RequiredViewerKeywords, keywords)
                && ReferenceEquals(contract.DeferredRequirements, deferred) && ReferenceEquals(contract.StateProperties, stateProperties)
                && ReferenceEquals(contract.NativePassLayouts, nativeLayouts) && ReferenceEquals(contract.RetainedNativePropertyTypes, properties)
                && ReferenceEquals(contract.NativeAuthoredMaterialGroups, groups)
                && contract.UsesNativeAuthoredMaterialGroups && contract.NativeRendererPropertyBlocks && contract.HasNonInstancedViewer
                && !contract.Original2021DiagnosticView && !contract.OriginalSpsView && !contract.CurrentCameraViewport0Diagnostic && !contract.LegacyParticleArrayDepth
                && contract.Capture == null && contract.VertexCamera == null && contract.Tessellation == null && !contract.TriangleGeometryStage;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal Original2021PlayerCameraInputProof Original2021PlayerCameraInputs;

        internal static IReadOnlyDictionary<string, int> ReadOriginal2021PlayerCameraPropertyTypes(AssetTypeValueField tree)
        {
            Require(HasNoNonModifiableTextures(tree), "Player camera native groups cannot replace immutable texture overrides.");
            var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
            Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Player camera has unsupported native Material property declarations.");
            return new ReadOnlyDictionary<string, int>(properties.ToDictionary(property => property.Key, property => property.Value, StringComparer.Ordinal));
        }

        private static PreviewMaterialPassFamily ReadOriginal2021PlayerCameraFamily(PreparationArchive bytes, ShaderConversionReport report,
            Original2021PlayerCameraArtifact artifact, bool readLocalMaterialOwners)
            => WithMaterialTree(bytes, report, (source, assets, manager) =>
            {
                artifact.ValidateSource(source, report);
                var tree = artifact.CopyPrivateTree();
                var owners = new Lazy<StoredMaterialOwner[]>(() => ReadStoredMaterialOwners(assets, manager, report.ShaderPathId));
                var localMaterialOwners = readLocalMaterialOwners ? owners.Value.Select(owner => owner.PathId).ToArray() : null;
                var prepared = new PreparedNativeCameraPass[artifact.ExecutionPassCount];
                for (int pass = 0; pass < prepared.Length; pass++)
                {
                    int execution = pass;
                    var states = artifact.SourceFamily.Passes[pass].States;
                    if (artifact.OmittedPasses.Count != 0)
                    {
                        states = states.Where(state => !state.Any(pair => pair.Value && PreparedMonoCameraAliasProof.IsPlayerLightingSelector(pair.Key))).ToArray();
                        Require(states.Length != 0, "Player base pass lacks an independently supported lighting state.");
                    }
                    prepared[pass] = new PreparedNativeCameraPass(states, state =>
                    {
                        var contract = artifact.ReadQualifiedPass(execution, state, artifact.PropertyTypes);
                        PrepareNativeCameraPassInputs(contract, source, tree, assets, manager, artifact, localMaterialOwners, owners);
                        return contract;
                    });
                }
                bool forceOffShadowless = artifact.SuppressesForceOffShadowlessExecution
                    && prepared.All(pass => pass.EveryState(contract =>
                        string.IsNullOrEmpty(contract.LightMode) && !HasShadowOrLightmapExecutionInputs(contract)));
                return new PreviewMaterialPassFamily(bytes.IsUnpacked ? null : bytes.Packed, report, Enumerable.Range(0, artifact.ExecutionPassCount).ToArray(),
                    artifact.MaterialFeatures.ToArray(), System.Array.Empty<string>(), nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups,
                    nativePropertyTypes: artifact.PropertyTypes, nativeRendererPropertyBlocks: true, nativeCameraArtifact: artifact,
                    retainOriginalInstancingCapability: true, keywordOverridability: artifact.KeywordOverridability,
                    completeNativeAuthoredCameraPasses: true, nativeAuthoredPrimaryPassCount: artifact.ExecutionPassCount,
                    expandedSnapshot: bytes.IsUnpacked ? bytes : null, preparedNativeCameraPasses: prepared,
                    suppressesForceOffShadowlessExecution: forceOffShadowless);
            }, original2021Player: true, structuralPlayerFeatures: true);

        internal static PreviewMonoShaderContract ReadOriginal2021PlayerCameraContract(Original2021PlayerCameraArtifact artifact,
            int executionPass, IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties)
        {
            var layout = artifact.SourceFamily.ReadSelected(executionPass, states);
            var tree = artifact.CopyPrivateTree();
            Require(ReferenceEquals(artifact.SourceFamily.Report, artifact.Report) && layout.Original2021DiagnosticView
                && properties.Count == artifact.PropertyTypes.Count && artifact.PropertyTypes.All(property => properties.TryGetValue(property.Key, out int type) && type == property.Value)
                && layout.VertexCamera == null && layout.HasNonInstancedViewer
                && (layout.Fallback.Length == 0 || layout.Fallback.Equals("False", StringComparison.OrdinalIgnoreCase)
                    || artifact.AuthoredSelection?.FallbackName == layout.Fallback),
                "Player camera contract lacks its exact complete current-input source qualification.");
            // Selectors and inputs were proved on the source. The runtime contract
            // describes the private execution passes, not omitted lighting roles.
            if (artifact.OmittedPasses.Count != 0)
            {
                Require(layout.PassTypes.Length == artifact.OmittedPasses.Count + 1 && layout.PassIndex == 0 && artifact.ExecutionPassCount == 1,
                    "Unexpected private player pass partition.");
                layout.PassTypes = new[] { layout.PassTypes[0] };
                layout.SubshaderPassCounts = new[] { artifact.ExecutionPassCount };
            }
            var contract = ReadPlayerLayout(tree, artifact.Report, layout);
            var cameraPlan = artifact.MonoCameraProof.Banks.Single();
            Require(cameraPlan.SourceBufferName == "UnityStereoGlobals" && cameraPlan.ByteSize == 1088,
                "Player camera current producer differs from its cached conditional camera proof.");
            contract.Buffers = layout.Buffers.Select(buffer => new Buffer
            {
                Name = buffer.Name, Bytes = buffer.Bytes, CommonBytes = buffer.CommonBytes,
                RequiredKeywords = new HashSet<string>(buffer.RequiredKeywords, StringComparer.Ordinal),
                DeferredOriginalInstancing = buffer.DeferredOriginalInstancing, MergedDeclaredExtents = buffer.MergedDeclaredExtents,
                Fields = buffer.Fields.Select(field => new Field
                {
                    Name = field.Name, Offset = field.Offset, Components = field.Components, Rows = field.Rows, Count = field.Count, Type = field.Type,
                    ArraySize = buffer.Name == "UnityStereoGlobals" ? 2 : field.ArraySize,
                    UnconsumedVarying = field.UnconsumedVarying, UnreadByProgram = field.UnreadByProgram, RequiresUnreadProof = field.RequiresUnreadProof
                }).ToArray()
            }).ToArray();
            contract.NativeCameraExecutionArtifact = artifact;
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups; contract.RetainedNativePropertyTypes = properties;
            contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties); contract.NativeRendererPropertyBlocks = true;
            Require(IsNativeAuthoredMaterialGroups(contract) && PreviewMonoBindings.NativeStaticPrefix(contract),
                "Player camera requires complete native authored groups and the current native object prefix.");
            foreach (var buffer in contract.Buffers)
            {
                Require(buffer.Bytes > 0 && buffer.Bytes <= 65536 && buffer.Bytes % 16 == 0 && buffer.Fields.Length != 0 && !buffer.DeferredOriginalInstancing,
                    "Player camera requires complete bounded non-instanced native banks.");
                if (buffer.Name == "UnityPerDraw" || contract.RetainsNativeMaterialBuffer(buffer.Name)) continue;
                if (buffer.Name == "UnityPerCamera" && buffer.Bytes == 128 && (buffer.CommonBytes == 0 || buffer.CommonBytes == 128 || buffer.CommonBytes == 144)
                    && buffer.Fields.All(field => NativeAuthoredCameraRole.CurrentCameraField(field) && !properties.ContainsKey(field.Name)
                        && (field.Name == "_Time" && field.Offset == 0
                            || field.Name == "_ProjectionParams" && field.Offset == 64))) continue;
                Require(buffer.Name == "UnityStereoGlobals" && buffer.Bytes == 1088 && (buffer.CommonBytes == 0 || buffer.CommonBytes == 1088)
                    && buffer.Fields.All(field => NativeAuthoredCameraRole.CurrentCameraField(field) && !properties.ContainsKey(field.Name)
                        && cameraPlan.Parameters.Count(parameter => parameter.Semantic == field.Name && parameter.ByteOffset == field.Offset
                            && parameter.ComponentCount == field.Components && parameter.MatrixRows == field.Rows && parameter.ArrayCount == field.Count
                            && (int)parameter.NumericType == field.Type) == 1),
                    "Player camera selected another engine bank, camera ABI or unavailable current input producer.");
            }
            Require(!contract.RequiresNativeGlobalArrayProvider && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && contract.Textures.All(input => !input.OptionalNativeGlobal && properties.TryGetValue(input.Name, out int type) && type == 4
                    && (input.Dimension == 2 || input.Dimension == 4) && input.SerializedPropertyType == 4 && input.SerializedDefaultDimension == input.Dimension),
                "Player camera requires dimension-matched authored textures without another resource producer.");
            // This new contract has separate complete current-input evidence. The source
            // layout, default diagnostic readers and every historical report obligation remain unchanged.
            contract.Original2021DiagnosticView = false;
            contract.Original2021PlayerCameraInputs = new Original2021PlayerCameraInputProof(artifact, contract);
            return contract;
        }
    }
}
