using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    // Only an unsupported per-program depth proof may be deferred. Malformed data and
    // errors in ownership or the keyword domain still fail the entire family.
    internal sealed class CameraDepthSelectionException : NotSupportedException
    {
        internal CameraDepthSelectionException(string reason) : base(reason) { }
    }

    internal sealed class PreparedNativeCameraPass
    {
        private readonly Entry[] entries;
        private readonly string[] requiredEnabled;

        internal PreparedNativeCameraPass(IReadOnlyDictionary<string, bool>[] states, Func<IReadOnlyDictionary<string, bool>, PreviewMonoShaderContract> prepare,
            string[] requiredEnabled = null, bool independentStates = false)
        {
            this.requiredEnabled = requiredEnabled ?? Array.Empty<string>();
            entries = new Entry[states.Length];
            int ready = 0;
            for (int i = 0; i < states.Length; i++)
            {
                var state = states[i];
                var keys = state.ToArray();
                try { entries[i] = new Entry(keys, prepare(state)); ready++; }
                catch (CameraDepthSelectionException failure)
                {
                    if (!independentStates || states.Length == 1) throw new InvalidDataException(failure.Message, failure);
                    entries[i] = new Entry(keys, null, failure.Message);
                }
            }
            if (ready == 0) throw new InvalidDataException(entries.Length == 0 ? "Missing native camera states." : entries[0].Hold);
            HasHeldStates = ready != entries.Length;
        }

        internal bool HasHeldStates { get; }
        internal bool EveryState(Func<PreviewMonoShaderContract, bool> predicate)
        {
            if (HasHeldStates) return false;
            foreach (var entry in entries)
                if (!predicate(entry.Prototype)) return false;
            return true;
        }

        internal PreviewMonoShaderContract Select(IReadOnlyDictionary<string, bool> states)
        {
            foreach (string name in requiredEnabled)
                if (!states.TryGetValue(name, out bool enabled) || !enabled)
                    throw new InvalidDataException("A selected native camera keyword is required by another pass: " + name + ".");
            foreach (var entry in entries)
            {
                if (!entry.Matches(states)) continue;
                if (entry.Hold != null) throw new NotSupportedException(entry.Hold);
                var selected = entry.Prototype.CopySerializedCohort();
                selected.RequiresLiveCameraSelector = HasHeldStates;
                return selected;
            }
            throw new InvalidDataException("The selected native camera keywords have no complete prepared pass cohort.");
        }

        private readonly struct Entry
        {
            private readonly KeyValuePair<string, bool>[] states;
            internal readonly PreviewMonoShaderContract Prototype;
            internal readonly string Hold;
            internal Entry(KeyValuePair<string, bool>[] states, PreviewMonoShaderContract prototype, string hold = null)
            { this.states = states; Prototype = prototype; Hold = hold; }

            internal bool Matches(IReadOnlyDictionary<string, bool> current)
            {
                foreach (var state in states)
                    if (!current.TryGetValue(state.Key, out bool enabled) || enabled != state.Value) return false;
                return true;
            }
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal bool RequiresLiveCameraSelector;
        internal NativeCameraArtifact NativeCameraExecutionArtifact;
        internal ISet<string> NativeCameraUnexposedInputs;

        // Proof-aware private readers never relax the ordinary whole-source family.
        internal static PreviewMaterialPassFamily ReadNativeCameraFamily(PreparationArchive bytes, ShaderConversionReport report,
            NativeCameraArtifact artifact, bool readLocalMaterialOwners, bool independentStates = false)
        {
            if (bytes == null || report == null || artifact == null) throw new ArgumentNullException();
            if (artifact is Original2021PlayerCameraArtifact player)
                return ReadOriginal2021PlayerCameraFamily(bytes, report, player, readLocalMaterialOwners);
            return WithMaterialTree(bytes, report, (source, assets, manager) =>
            {
                artifact.ValidateSource(source, report);
                var executionTree = artifact.CopyPrivateTree();
                // Hybrid associations use absolute source record ordinals. Replay
                // them on the complete Shader, then select only proved typed states.
                // The separately verified execution Shader contains no opaque record.
                bool hybrid = artifact is StaticMonoCameraArtifact && artifact.RetainsSourceInstancingCapability;
                var tree = hybrid ? source : executionTree;
                var parsed = Get(tree, "m_ParsedForm");
                var passes = Items(Items(parsed, "m_SubShaders")[0], "m_Passes");
                var hybridLighting = hybrid && artifact.OmittedPasses.Count == 1
                    && artifact.OmittedPasses[0].Kind == CameraAuxiliaryPassKind.AdditionalLights;
                if (hybridLighting)
                {
                    Require(passes.Count == 2 && artifact.ExecutionPassCount == 1 && artifact.OmittedPasses[0].SourcePassIndex == 1,
                        "A hybrid camera can omit only its second, additive role.");
                    passes = new List<AssetTypeValueField> { passes[0] };
                }
                Require(passes.Count == artifact.ExecutionPassCount, "Native camera family lost its complete execution partition.");
                Require(HasNoNonModifiableTextures(tree), "Native camera role has immutable texture overrides requiring another native policy.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var cohorts = passes.Select(pass => ReadMaterialFeatureCohorts(pass, legacy)).ToArray();
                Require(hybrid || cohorts.All(cohort => !cohort.RetainsInstancing), "Native camera role has an original object-instancing selector.");
                var properties = ReadNativeMaterialPropertyTypes(artifact is OriginalSpiStaticCameraArtifact ? Get(source, "m_ParsedForm") : parsed);
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Native camera Material property type is unsupported.");
                var owners = new Lazy<StoredMaterialOwner[]>(() => ReadStoredMaterialOwners(assets, manager, report.ShaderPathId));
                // Graph owners are bound from the verified index when the prepared pass is selected.
                var localMaterialOwners = readLocalMaterialOwners ? owners.Value.Select(owner => owner.PathId).ToArray() : null;
                var features = cohorts.SelectMany(cohort => cohort.Features).Concat(artifact.RetainedObjectSelectors).Distinct(StringComparer.Ordinal).ToArray();
                var prepared = new PreparedNativeCameraPass[passes.Count];
                for (int pass = 0; pass < passes.Count; pass++)
                {
                    int execution = pass;
                    var cohort = cohorts[pass];
                    var states = hybrid ? cohort.States.Where(state => state.TryGetValue("INSTANCING_ON", out bool enabled) && !enabled).ToArray()
                        : cohort.States;
                    Require(states.Length != 0, "Native hybrid camera has no complete non-object-instanced state.");
                    // A keyword exposed by a different pass can be fixed on in this one.
                    var requiredEnabled = features.Where(cohort.CommonKeywords.Contains).ToArray();
                    prepared[pass] = new PreparedNativeCameraPass(states, state =>
                    {
                        var contract = artifact.UsesTypedGlobals
                            ? ReadTree(tree, report, legacy, execution, state, NativeMaterialGroup.TypedGlobals, sourceReportPass: artifact.SourcePassIndex(execution))
                            : ReadTree(tree, report, legacy, execution, state,
                                nativeMaterialGroup: artifact is OriginalSpiStaticCameraArtifact ? NativeMaterialGroup.AuthoredGroups : NativeMaterialGroup.None,
                                originalSpiCamera: artifact.OriginalSpiExecutionProof(execution),
                                staticSpiVersion: artifact is OriginalSpiStaticCameraArtifact ? assets.file.Metadata.UnityVersion : null,
                                sourceReportPass: artifact.SourcePassIndex(execution));
                        if (hybridLighting)
                        {
                            // Associations above use both source passes and absolute record indices.
                            // The execution layout belongs to the private base-only Shader.
                            Require(contract.NativeMonoCohortView && contract.PassIndex == 0 && contract.PrimaryPassCount == 2,
                                "Hybrid camera lost the complete original base/additive partition.");
                            contract.NativePassLayouts = ReadNativePassLayouts(executionTree);
                            contract.AuthoredSubshaderPassCounts = new[] { contract.NativePassLayouts.Single().Length };
                            contract.PrimaryPassCount = contract.AuthoredSubshaderPassCounts[0];
                            contract.SerializedPassTypes = new[] { contract.NativePassLayouts[0].Single().Type };
                        }
                        SetNativeCameraGroups(contract, source, executionTree, artifact, properties, owners);
                        if (!(artifact.UsesTypedGlobals ? IsNativeTypedGlobals(contract) : IsNativeAuthoredMaterialGroups(contract)))
                            throw new NotSupportedException("Native camera role cannot retain its complete typed Material groups. Declared groups: "
                                + string.Join(", ", contract.Buffers.Where(buffer => !PreviewMonoBindings.IsDiagnosticBuffer(buffer.Name))
                                    .Select(buffer => buffer.Name + " (" + string.Join(", ", buffer.Fields.Select(field => field.Name)) + ")")) + ".");
                        Require(PreviewMonoBindings.NativeStaticPrefix(contract), "Native camera role requires its canonical per-draw object-matrix prefix.");
                        Require(!contract.RequiresNativeGlobalArrayProvider && (!contract.RequiresCurrentCameraArrayDepth || contract.HasStaticCameraDepth)
                            && !contract.LegacyParticleArrayDepth && !contract.Original2021DiagnosticView && !contract.TriangleGeometryStage,
                            "Native camera role requires another native input producer.");
                        PrepareNativeCameraPassInputs(contract, source, tree, assets, manager, artifact, localMaterialOwners, owners);
                        return contract;
                    }, requiredEnabled, independentStates && passes.Count == 1 && artifact.OmittedPasses.Count == 0
                        && artifact is OriginalSpiStaticCameraArtifact camera && camera.Proof.SourcePassCount == 1
                        && (camera.Proof.SourceLightMode.Length == 0 || camera.Proof.SourceLightMode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)));
                }
                var scopes = artifact.RetainsSourceInstancingCapability
                    ? ReadAssociatedCameraKeywordScopes(Enumerable.Range(0, passes.Count).Select(pass =>
                        Items(Items(Get(source, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes")[artifact.SourcePassIndex(pass)]),
                        UsesLegacyKeywordSchema(source), features) : null;
                bool noShadow = !features.Any(IsShadowOrLightmapSelector)
                    && (artifact is StructuralMaterialCameraArtifact structural
                        && ProvesStructuralNoShadowPassOrInputs(structural, source, report, prepared)
                        || artifact is OriginalSpiStaticCameraArtifact stereo
                        && ProvesUnlitCameraDepthOnly(stereo, source, prepared));
                // A shadow caster can be explicitly omitted only on the controlled
                // color copy. No selectable primary may sample shadow/lightmap data.
                // The selected state and the complete force-off slot are checked live.
                bool unlitColors = artifact is OriginalSpiStaticCameraArtifact primary
                    && primary.OriginalSpiExecutionProof(0).ProjectsUnlitColors;
                bool omittedCaster = artifact is OriginalSpiStaticCameraArtifact
                    && (unlitColors ? !features.Any(IsShadowOrLightmapSelector) : passes.Count > 1)
                    && artifact.OmittedPasses.Any(omitted => omitted.Kind == CameraAuxiliaryPassKind.ShadowCasting)
                    && prepared.All(pass => pass.EveryState(contract => !HasShadowOrLightmapExecutionInputs(contract, includeSelectors: unlitColors)));
                return new PreviewMaterialPassFamily(bytes.IsUnpacked ? null : bytes.Packed, report, Enumerable.Range(0, passes.Count).ToArray(), features, Array.Empty<string>(),
                    nativeMaterialGlobals: artifact.UsesTypedGlobals ? NativeMaterialGroup.TypedGlobals : NativeMaterialGroup.AuthoredGroups,
                    nativePropertyTypes: properties, nativeRendererPropertyBlocks: true, nativeCameraArtifact: artifact,
                    completeNativeAuthoredCameraPasses: passes.Count > 1, nativeAuthoredPrimaryPassCount: passes.Count,
                    retainOriginalInstancingCapability: artifact.RetainsSourceInstancingCapability, keywordOverridability: scopes,
                    expandedSnapshot: bytes.IsUnpacked ? bytes : null, preparedNativeCameraPasses: prepared,
                    hasNoShadowPassOrInputs: noShadow, suppressesForceOffShadowlessExecution: omittedCaster);
            });
        }

        internal long[] StaticCameraInputOwners;
        internal bool UsesStaticMainLightDirection;
        internal bool NeutralWithoutMainLight;
        internal bool UsesStaticSceneCube;
        internal bool IsStaticSceneDecode(string bank, Field field)
            => UsesStaticSceneCube && bank == "UnityReflectionProbes" && field.Name == "unity_SpecCube0_HDR";
        internal bool UsesStaticMainLightColor;
        internal bool UsesStaticSceneSh;
        internal bool UsesDisabledStaticVolume;
        internal bool IsDisabledStaticVolume(TextureInput input)
            => UsesDisabledStaticVolume && input.Name == "unity_ProbeVolumeSH" && input.Dimension == 3;

        internal bool IsStaticProjection(string buffer, Field field)
            => NativeCameraExecutionArtifact is OriginalSpiStaticCameraArtifact && buffer == "UnityStereoGlobals"
                && IsOriginalSpsProjectionField(field);

        internal bool IsStaticLightingField(Buffer buffer, Field field)
            => buffer.Name == "UnityLighting" && (UsesStaticMainLightDirection && field.Name == "_WorldSpaceLightPos0"
                || UsesStaticSceneSh && PreviewCurrentSceneShInputs.HasFieldLayout(buffer.Name, buffer.Bytes, field));

        internal bool HasStaticCameraDepth => NativeCameraExecutionArtifact is OriginalSpiStaticCameraArtifact
            && Textures.Length == 1 && Textures[0].CurrentCameraArrayResourceDepth != null;

        // OriginalSpiSourceLayout has checked the 1088-byte Unity 2021 bank.
        // The URP stereo bank has different offsets and no CameraToWorld pair.
        internal bool IsStaticDepthViewMatrix(string buffer, Field field)
            => buffer == "UnityStereoGlobals" && HasStaticCameraDepth
                && (IsOriginalSpsInverseViewField(field)
                    || field.Name == "unity_StereoCameraToWorld" && field.Offset == 896 && field.Type == 0
                        && field.Rows == 4 && field.Components == 4 && field.Count == 2 && field.ArraySize == 2);

        // The caller has replayed the complete static SPI source and selected a
        // linked VS/PS pair. Prove the array index from those exact programs.
        private static void ReadStaticCameraDepth(AssetTypeValueField tree, ShaderConversionReport report,
            Dictionary<long, string> names, IReadOnlyDictionary<string, AssetTypeValueField[]> records,
            TextureInput input, string version)
        {
            var vertex = records["progVertex"].Single();
            var pixel = records["progFragment"].Single();
            var textures = Items(pixel, "m_TextureParams");
            Require(input.Dimension == 5 && Items(vertex, "m_TextureParams").Count == 0
                && textures.Count == 1 && Name(textures[0], names) == input.Name
                && Number(textures[0], "m_Dim") == 5 && !Get(textures[0], "m_MultiSampled").AsBool,
                "Static camera depth needs one resolved fragment-only array input.");
            var texture = textures[0];
            int sampler = Number(texture, "m_SamplerIndex");
            int resource = Number(texture, "m_Index");
            Require(resource >= 0 && resource < 128 && sampler >= 0 && sampler < 16,
                "Static camera depth requires its exact texture and sampler registers.");
            var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            byte[] Program(AssetTypeValueField record)
                => ShaderMetadataAccess.ParseProgram(programs[Number(record, "m_BlobIndex")]).Dxbc;
            var vs = Program(vertex);
            var ps = Program(pixel);
            var proof = Core.D3D11CaptureDepthArrayContract.Validate(vs, ps, resource, sampler);
            if (!proof.Success)
            {
                string reason = "Static camera depth eye selection: " + string.Join("; ", proof.Diagnostics);
                if (proof.RejectionKind == Core.ProgramRejectionKind.Unsupported) throw new CameraDepthSelectionException(reason);
                throw new InvalidDataException(reason);
            }
            input.CurrentCameraArrayResourceDepth = new CameraArrayResourceDepthProof(report,
                PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)),
                new[] { PreviewCameraCaptureArtifact.Hash(vs), PreviewCameraCaptureArtifact.Hash(ps) });
        }

        private static void PrepareNativeCameraPassInputs(PreviewMonoShaderContract contract, AssetTypeValueField source,
            AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager, NativeCameraArtifact artifact,
            long[] localMaterialOwners, Lazy<StoredMaterialOwner[]> owners)
        {
            if (artifact is OriginalSpiStaticCameraArtifact spi && spi.Proof.ExposesSceneCube
                && contract.Textures.Length == 1 && contract.Textures[0].Name == OriginalSpiStaticCameraRoleProof.SceneCubeAlias && contract.Textures[0].Dimension == 4)
            {
                var reflection = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityReflectionProbes");
                if (reflection?.Bytes == 128 && reflection.Fields.Length == 1)
                {
                    var hdr = reflection.Fields[0];
                    contract.UsesStaticSceneCube = hdr.Name == "unity_SpecCube0_HDR" && hdr.Offset == 48
                        && hdr.Type == 0 && hdr.Rows == 0 && hdr.Components == 4 && hdr.Count == 1 && hdr.ArraySize == 0
                        && !hdr.UnreadByProgram && !hdr.UnconsumedVarying && HasNoNonModifiableTextures(source);
                }
            }
            contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(contract.HasStaticCameraDepth || contract.UsesStaticSceneCube
                ? source : tree, new[] { contract }, includeConsumedTextures: true);
            ReadNativeLineTextureDefaults(contract, tree, assets, manager, owners);
            contract.StoredMaterialOwners = localMaterialOwners;
            if (artifact is OriginalSpiStaticCameraArtifact)
            {
                // The current URP light vector already travels with each camera upload.
                // Leave any unknown lighting members to the ordinary input check.
                var lighting = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityLighting");
                if (lighting != null && lighting.Bytes == 768)
                {
                    contract.UsesStaticSceneSh = lighting.Fields.Any(field => PreviewCurrentSceneShInputs.HasFieldLayout(lighting.Name, lighting.Bytes, field));
                    var field = lighting.Fields.SingleOrDefault(value => value.Name == "_WorldSpaceLightPos0");
                    contract.UsesStaticMainLightDirection = field != null && field.Offset == 0
                        && field.Type == 0 && field.Rows == 0 && field.Components == 4 && field.ArraySize == 0
                        && field.Count == 1 && !field.UnreadByProgram && !field.UnconsumedVarying;
                    contract.NeutralWithoutMainLight = contract.UsesStaticMainLightDirection && !contract.UsesStaticMainLightColor
                        && artifact.OriginalSpiExecutionProof(contract.PassIndex).UsesOnlyUnlitDirectionDots;
                }
            }
            if (contract.HasStaticCameraDepth || contract.UsesStaticSceneCube || contract.UsesStaticMainLightDirection || contract.UsesStaticSceneSh
                || contract.UsesStaticMainLightColor || contract.UsesDisabledStaticVolume)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                if (contract.HasStaticCameraDepth)
                {
                    names.Add("_CameraDepthTexture");
                    names.Add("_CameraDepthTexture_TexelSize");
                }
                if (contract.UsesStaticSceneCube)
                {
                    names.Add(OriginalSpiStaticCameraRoleProof.SceneCubeAlias);
                    names.Add("unity_SpecCube0");
                    names.Add("unity_SpecCube0_HDR");
                }
                if (contract.UsesStaticMainLightDirection) names.Add("_WorldSpaceLightPos0");
                if (contract.UsesStaticMainLightColor) names.Add("_LightColor0");
                if (contract.UsesStaticSceneSh || contract.UsesDisabledStaticVolume)
                    foreach (var bank in contract.Buffers)
                        foreach (var field in bank.Fields)
                            if (contract.IsStaticLightingField(bank, field) || contract.UsesDisabledStaticVolume && bank.Name == "UnityProbeVolume")
                                names.Add(field.Name);
                if (contract.UsesDisabledStaticVolume) names.Add("unity_ProbeVolumeSH");
                Require(!names.Any(contract.RetainedNativePropertyTypes.ContainsKey),
                    "Static camera inputs cannot replace authored properties.");
                RequireStoredUnexposedInputAbsence(owners.Value.Select(owner => owner.Tree).ToArray(), names);
                contract.StaticCameraInputOwners = owners.Value.Select(owner => owner.PathId).ToArray();
            }
            if (artifact is OriginalSpiStaticCameraArtifact)
                ReadOptionalNativeGlobalTextures(contract, source, assets, manager, owners);
            if (artifact.Lineage == NativeCameraSourceLineage.IntrinsicMono || artifact.Lineage == NativeCameraSourceLineage.StaticMono)
                contract.NativeAuthoredTrailHasNoObjectInstancingPrograms = true;
            // WithMaterialTree supplies this for contract results, but here it returns a pass family.
            contract.LegacyParticleChannels = PreviewLegacyParticleChannels.TryRead(source, contract.Report, contract, assets.file.Metadata.UnityVersion);
        }

        private static void SetNativeCameraGroups(PreviewMonoShaderContract contract, AssetTypeValueField source,
            AssetTypeValueField privateTree, NativeCameraArtifact artifact, IReadOnlyDictionary<string, int> properties,
            Lazy<StoredMaterialOwner[]> owners)
        {
            contract.NativeCameraExecutionArtifact = artifact;
            // The artifact owns the static execution proof; the legacy direct-SPI runtime profile remains separate.
            if (artifact is OriginalSpiStaticCameraArtifact) contract.OriginalSpiCamera = null;
            if (artifact.UsesTypedGlobals)
            {
                ConfigureTypedCameraContract(contract, source, privateTree, artifact, properties);
                return;
            }
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
            contract.RetainedNativePropertyTypes = properties;
            if (artifact is OriginalSpiStaticCameraArtifact)
            {
                contract.UsesDisabledStaticVolume = artifact.OriginalSpiExecutionProof(contract.PassIndex).ProvesDisabledVolume
                    && contract.Textures.Any(input => input.Name == "unity_ProbeVolumeSH" && input.Dimension == 3)
                    && contract.Buffers.Any(buffer => buffer.Name == "UnityProbeVolume" && buffer.Bytes == 112);
                var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
                if (group != null)
                {
                    contract.UsesStaticMainLightColor = string.Equals(contract.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                        && !properties.ContainsKey("_LightColor0") && group.Fields.Any(field => field.Name == "_LightColor0"
                            && field.Type == 0 && field.Components == 4 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                            && field.Offset % 16 == 0 && !field.UnreadByProgram && !field.UnconsumedVarying);
                    HashSet<string> names = null;
                    foreach (var field in group.Fields)
                    {
                        if (field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0
                            || properties.ContainsKey(field.Name) || field.Name.StartsWith("unity_", StringComparison.Ordinal)
                            || PreviewMonoBindings.IsCurrentInput(field.Name, true)) continue;
                        if (field.Components == 1 || field.Components == 4 && IsCubemapDecode(field.Name, contract.Textures, properties))
                            (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(field.Name);
                    }
                    if (names != null && HasStoredUnexposedInputAbsence(owners.Value.Select(owner => owner.Tree).ToArray(), names, out _))
                    {
                        // Unity resolves these fields through the unchanged native group.
                        contract.NativeCameraUnexposedInputs = names;
                    }
                }
            }
            contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties);
            contract.NativeRendererPropertyBlocks = true;
        }

        // Unity supplies the decode vector alongside the effective Cube texture. Keep
        // both in the original material bank. Live binding verifies the declaration
        // and texture dimensions before the private shader can draw.
        private static bool IsCubemapDecode(string name, TextureInput[] textures, IReadOnlyDictionary<string, int> properties)
        {
            const string suffix = "_HDR";
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) return false;
            foreach (var input in textures)
                if (input.Dimension == 4 && input.Name.Length + suffix.Length == name.Length
                    && name.StartsWith(input.Name, StringComparison.Ordinal)
                    && properties.TryGetValue(input.Name, out int type) && type == 4) return true;
            return false;
        }

        internal static bool IsShadowOrLightmapExecutionName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Lightmap", StringComparison.OrdinalIgnoreCase)
                || IsShadowOrLightmapSelector(name);
        }

        internal static bool HasShadowOrLightmapExecutionInputs(PreviewMonoShaderContract contract, bool includeSelectors = true)
        {
            if (contract == null) return true;
            foreach (var buffer in contract.Buffers)
                if (IsShadowOrLightmapExecutionName(buffer.Name)
                    || buffer.Fields.Any(field => IsShadowOrLightmapExecutionName(field.Name))) return true;
            foreach (var texture in contract.Textures)
                if (IsShadowOrLightmapExecutionName(texture.Name)) return true;
            return includeSelectors && (contract.SelectedStaticShadowOrLightmap || contract.RequiredViewerKeywords.Any(IsShadowOrLightmapSelector));
        }

        private static bool HasFallbackOrDependencies(AssetTypeValueField source, AssetTypeValueField parsed)
            => !string.IsNullOrEmpty(ValueOrEmpty(Get(parsed, "m_FallbackName")))
                || Items(source, "m_Dependencies").Count != 0 || Items(parsed, "m_Dependencies").Count != 0;

        // Renderer flags alone do not add a caster pass or a shadow sampler. Check
        // every admitted state, including the original pass from which it came.
        private static bool ProvesUnlitCameraDepthOnly(OriginalSpiStaticCameraArtifact artifact,
            AssetTypeValueField source, PreparedNativeCameraPass[] prepared)
        {
            var proof = artifact.Proof;
            if (proof.SourcePassCount != 1 || proof.OmittedPasses.Count != 0 || prepared.Length != 1
                || proof.SourceLightMode.Length != 0 && !proof.SourceLightMode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase))
                return false;
            var parsed = Get(source, "m_ParsedForm");
            if (HasFallbackOrDependencies(source, parsed)) return false;
            return prepared[0].EveryState(contract => contract.HasStaticCameraDepth
                && !contract.UsesStaticMainLightDirection && !HasShadowOrLightmapExecutionInputs(contract));
        }

        // A structural projection with no fallback/dependency or ShadowCaster role executes
        // one replayed ForwardBase pass whose selected canonical stages, variants and prepared
        // keyword contracts prove no shadow/lightmap input or resource is consumed.
        private static bool ProvesStructuralNoShadowPassOrInputs(StructuralMaterialCameraArtifact artifact,
            AssetTypeValueField source, ShaderConversionReport report, PreparedNativeCameraPass[] prepared)
        {
            if (artifact == null || source == null || report == null || prepared == null) return false;
            if (artifact.FamilyProof != null || artifact.ExecutionPassCount != 1 || artifact.OmittedPasses.Count != 0
                || artifact.UrpMainLightBinding != null) return false;
            var proof = artifact.Proof;
            if (!ReferenceEquals(proof.Report, report) || proof.SourcePassIndex != 0
                || proof.AuthoredPrimarySelection != null) return false;
            var parsed = Get(source, "m_ParsedForm");
            if (HasFallbackOrDependencies(source, parsed)) return false;
            var subs = Items(parsed, "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count == 0 || passes.Count != proof.SourceLightModes.Count
                || proof.SourcePassIndex < 0 || proof.SourcePassIndex >= passes.Count) return false;
            string primaryMode = proof.SourceLightModes[proof.SourcePassIndex];
            if (!string.Equals(primaryMode, "FORWARDBASE", StringComparison.OrdinalIgnoreCase)) return false;
            if (proof.SourceLightModes.Any(mode => mode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))) return false;
            foreach (var plan in proof.SelectedBufferPlans)
                if (IsShadowOrLightmapExecutionName(plan.SourceBufferName) || IsShadowOrLightmapExecutionName(plan.BindingName)
                    || plan.Parameters.Any(parameter => IsShadowOrLightmapExecutionName(parameter.Semantic))) return false;
            foreach (var requirement in report.RuntimeRequirements)
            {
                if (requirement.PassIndex.HasValue && requirement.PassIndex != 0) continue;
                if (requirement.Kind.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
                    || requirement.Kind.Contains("Lightmap", StringComparison.OrdinalIgnoreCase)
                    || IsShadowOrLightmapSelector(requirement.BindingName)
                    || requirement.PassIndex == 0 && IsShadowOrLightmapExecutionName(requirement.BindingName)
                    || requirement.NativeTexture != null && IsShadowOrLightmapExecutionName(requirement.NativeTexture.BindingName)
                    || requirement.NativeBuffer != null && requirement.NativeBuffer.Members.Any(member =>
                        IsShadowOrLightmapExecutionName(member.Parameter.Semantic))) return false;
            }
            return prepared.Length == 1 && prepared[0].EveryState(contract =>
                !HasShadowOrLightmapExecutionInputs(contract)
                && string.Equals(contract.LightMode, primaryMode, StringComparison.OrdinalIgnoreCase));
        }
    }
}
