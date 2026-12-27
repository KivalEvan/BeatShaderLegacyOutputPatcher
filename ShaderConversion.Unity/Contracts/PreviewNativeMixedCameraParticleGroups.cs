using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private string[] nativeMixedCameraParticleGroups;
        internal bool NativeMixedCameraParticleGroupsDiagnostic => nativeMixedCameraParticleGroups != null;

        /// <summary>Tries complete native mixed Material/global groups for an independently owned ordinary native particle camera pass.</summary>
        /// <param name="bytes">Converted artifact retaining the complete original Shader, programs and local Material owners.</param>
        /// <param name="report">Exact typed MONO or hybrid native-MONO conversion report.</param>
        /// <param name="family">Separate owner-resolved diagnostic family on success; otherwise null.</param>
        /// <returns>True when a complete non-object-instanced camera cohort retains its source groups and typed camera inputs.</returns>
        /// <remarks>Every declaring selected stage must retain its original group extent, fields and binding. Compatible stage declarations
        /// may describe different fields of the same unchanged group; their nonoverlapping union must equal the selected contract.
        /// Resolve with the exact stored Material/Shader getter. Registration must own either the complete disabled-trail camera body
        /// or both native body/trail roles, including original slots, geometry, streams and lifetime. Source instancing capability is
        /// retained only through the existing exact typed-MONO selected-state proof. Unity retains native Material/global/block precedence;
        /// no unexposed field value, padding, texture producer or original provider is read or supplied. Native delivery remains unverified.</remarks>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">A complete source/report, stage, selector, typed group or stored owner disagrees.</exception>
        public static bool TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily(bytes, report, out family, null);

        internal static bool TryReadDiagnosticNativeMixedParticleMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoRetainedMixedProps")
                || !(HasNativeAuthoredMaterialGroupReport(report) || report.RuntimeRequirements.Any(requirement => requirement.NativeMonoCohort != null))) return false;
            try
            {
                family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var parsed = Get(tree, "m_ParsedForm");
                    var subs = Items(parsed, "m_SubShaders");
                    if (subs.Count != 1 || !HasNoNonModifiableTextures(tree))
                        throw new NotSupportedException("Mixed native particle groups require one complete ordinary source subshader without immutable textures.");
                    var passes = Items(subs[0], "m_Passes");
                    if (passes.Any(pass => Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                        || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)
                        || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool))
                        throw new NotSupportedException("Mixed native particle groups require complete ordinary vertex/fragment source passes.");
                    var cameras = passes.Select((pass, index) => new { pass, index }).Where(item => IsAssociatedCameraPass(item.pass, legacy)).ToArray();
                    if (cameras.Length != 1) throw new NotSupportedException("Mixed native particle groups require one ordinary camera pass.");
                    int selected = cameras[0].index;
                    var cameraPass = cameras[0].pass;
                    var native = ValidateNativeMonoCohortAssociations(tree, report, legacy);
                    if (native == null)
                    {
                        if (!HasNativeAuthoredMaterialGroupReport(report)) return null;
                        if (report.MonoToSpi != null)
                        {
                            Require(assets.file.Metadata.UnityVersion == report.MonoToSpi.SourceVersion,
                                "Mixed native particle groups differ from their original MONO source version.");
                            ValidateMonoFeatureAssociations(cameraPass, report, legacy);
                        }
                    }
                    var properties = ReadNativeMaterialPropertyTypes(parsed);
                    if (properties.Any(property => property.Value < 0 || property.Value > 4))
                        throw new NotSupportedException("Mixed native particle groups require complete supported Material properties.");
                    var cohorts = ReadMaterialFeatureCohorts(cameraPass, legacy);
                    var states = cohorts.States.Where(state => !state.Any(pair => pair.Value && IsObjectInstancingSelector(pair.Key))
                        && (native == null || HasCompleteTypedNativeMonoState(cameraPass, selected, state, native))).ToArray();
                    if (states.Length == 0) throw new NotSupportedException("Mixed native particle groups have no complete typed non-instanced camera cohort.");
                    foreach (var state in states) ReadNativeMixedCameraParticleContract(tree, report, selected, state, properties, assets.file.Metadata.UnityVersion);
                    ValidateAuthoredMaterialStageAssociations(tree, cameraPass, report, legacy, assets.file.Metadata.UnityVersion,
                        properties, requireWholeShaderCoverage: false, mixedGroups: true, passIndex: selected);
                    Require(StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId).Length != 0,
                        "Mixed native particle groups require exact local stored Material owners.");
                    return new PreviewMaterialPassFamily(bytes, report, new[] { selected }, cohorts.Features, Array.Empty<string>(),
                        singlePassNativeInputs: native != null, nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups,
                        nativePropertyTypes: properties, retainOriginalInstancingCapability: native != null, snapshot: snapshot,
                        nativeRendererPropertyBlocks: true, nativeMixedMaterialGroups: true, nativeCameraMixedMaterialGroups: true);
                });
            }
            catch (NotSupportedException) { return false; }
            return family != null;
        }

        private static PreviewMonoShaderContract ReadNativeMixedCameraParticleContract(AssetTypeValueField tree,
            ShaderConversionReport report, int selected, IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties, string version)
        {
            var contract = ReadNativeMixedParticleSourceContract(tree, report, selected, states, properties, version, out _);
            if (!NativeMixedCameraParticleLayout(contract))
                throw new NotSupportedException("Mixed native particle groups require their separate complete no-capture native camera input path.");
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
            contract.NativeMixedMaterialGroupsDiagnostic = true;
            contract.RetainedNativePropertyTypes = properties;
            contract.NativeAuthoredMaterialGroups = ReadNativeMixedMaterialGroupNames(contract, properties);
            contract.NativeRendererPropertyBlocks = true;
            Require(IsNativeAuthoredMaterialGroups(contract), "Mixed native particle group ownership is incomplete.");
            return contract;
        }

        private static PreviewMonoShaderContract ReadNativeMixedParticleSourceContract(AssetTypeValueField tree,
            ShaderConversionReport report, int selected, IReadOnlyDictionary<string, bool> states,
            IReadOnlyDictionary<string, int> properties, string version, out int[] outputs)
        {
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[selected];
            bool legacy = UsesLegacyKeywordSchema(tree);
            var native = ValidateNativeMonoCohortAssociations(tree, report, legacy);
            if (states.Any(pair => pair.Value && IsObjectInstancingSelector(pair.Key))
                || native != null && !HasCompleteTypedNativeMonoState(pass, selected, states, native))
                throw new NotSupportedException("Mixed native particle groups cannot supply an original object-instancing or opaque bank producer.");
            outputs = ValidateNativeMixedParticleSource(tree, pass, report, legacy, version, states);
            var contract = ReadTree(tree, report, legacy, selected, states);
            contract.nativeMixedCameraParticleGroups = ReadNativeMixedCameraGroupUnion(pass, report, legacy, states, contract, properties);
            if (contract.nativeMixedCameraParticleGroups.Length == 0)
                throw new NotSupportedException("The selected native particle camera cohort has no complete mixed native group.");
            return contract;
        }

        private static string[] ReadNativeMixedCameraGroupUnion(AssetTypeValueField pass, ShaderConversionReport report,
            bool legacy, IReadOnlyDictionary<string, bool> states, PreviewMonoShaderContract contract, IReadOnlyDictionary<string, int> properties)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var declared = new List<Buffer>();
            var mixedNames = new HashSet<string>(report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0
                && requirement.PassIndex == contract.PassIndex && requirement.Kind == "StaticMonoRetainedMixedProps")
                .Select(requirement => requirement.BindingName), StringComparer.Ordinal);
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Get(pass, stage), "m_SubPrograms");
                var added = records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                var domain = new HashSet<string>(added.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                var selected = added.Where(record => states.All(state => !domain.Contains(state.Key)
                    || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                Require(selected.Length != 0, "Mixed native camera union lost a selected stage.");
                foreach (var record in selected)
                    foreach (var raw in Items(record, "m_ConstantBuffers").Where(group => mixedNames.Contains(Name(group, names))))
                    {
                        var group = new Buffer { Name = Name(raw, names), Bytes = Number(raw, "m_Size"), Fields =
                            Items(raw, "m_VectorParams").Select(field => ReadField(field, names, false, Name(raw, names), Number(raw, "m_Size")))
                                .Concat(Items(raw, "m_MatrixParams").Select(field => ReadField(field, names, true, Name(raw, names), Number(raw, "m_Size")))).ToArray() };
                        Require(Items(raw, "m_StructParams").Count == 0
                            && (IsNativeAuthoredMaterialGroup(group, properties) || IsNativeMixedMaterialGroup(group, properties, report, contract.PassIndex)),
                            "A selected mixed native group declaration has no complete compatible source descriptor.");
                        declared.Add(group);
                    }
            }
            var result = new List<string>();
            foreach (var declarations in declared.GroupBy(group => group.Name, StringComparer.Ordinal))
            {
                var selected = contract.Buffers.Single(group => group.Name == declarations.Key);
                Require(!selected.MergedDeclaredExtents && declarations.All(group => group.Bytes == selected.Bytes),
                    "Mixed native camera stages disagree on their unchanged full group extent.");
                var fields = declarations.SelectMany(group => group.Fields).GroupBy(field => field.Name, StringComparer.Ordinal).ToArray();
                Require(fields.All(group => group.All(field => field.Key == group.First().Key && field.ArraySize == group.First().ArraySize)),
                    "Mixed native camera stages conflict on a native field identity.");
                var union = fields.Select(group => group.First()).OrderBy(field => field.Offset).ToArray();
                Require(union.Length == selected.Fields.Length && union.All(field => selected.Fields.Any(value => value.Key == field.Key
                    && value.Name == field.Name && value.ArraySize == field.ArraySize)), "Mixed native camera stage union differs from its selected complete typed group.");
                if (HasNativeMixedMaterialGroupShape(selected, properties)) result.Add(selected.Name);
            }
            return result.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        private static bool NativeMixedCameraParticleLayout(PreviewMonoShaderContract contract)
            => contract.HasNonInstancedViewer && PreviewNativeParticleProfiles.CameraPass(contract)
                && !contract.OriginalSpsView && !contract.Original2021DiagnosticView && !contract.CurrentCameraViewport0Diagnostic
                && contract.Capture == null && contract.NativeScheduling == null && contract.NativeVariantSelection == null
                && !contract.CurrentBloomFog && contract.NamedGlobalCameraInputs == null
                && !contract.RequiresNativeGlobalArrayProvider && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && !contract.Textures.Any(input => input.Name == "_CameraDepthTexture")
                && !contract.Buffers.Any(group => group.DeferredOriginalInstancing || group.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                    || group.Name == "UnityDrawCallInfo");

        internal static PreviewMonoShaderContract[] ReadNativeMixedCameraParticlePasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties, int pass)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var contract = ReadNativeMixedCameraParticleContract(tree, report, pass, states, properties, assets.file.Metadata.UnityVersion);
                contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
                ReadNativeLineTextureDefaults(contract, tree, assets, manager);
                ReadOptionalNativeGlobalTextures(contract, tree, assets, manager);
                contract.StoredMaterialOwners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
                return new[] { contract };
            });

        private string[] NativeMixedCameraParticleGroupNames(IReadOnlyDictionary<string, int> properties)
        {
            Require(nativeMixedCameraParticleGroups.All(name => Buffers.Any(group => group.Name == name
                && HasNativeMixedMaterialGroupShape(group, properties))), "A proved mixed native particle group changed after qualification.");
            return ReadNativeAuthoredMaterialGroupNames(this, properties).Concat(nativeMixedCameraParticleGroups)
                .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        internal bool HasNativeMixedCameraParticleMaterialGroups => NativeMixedCameraParticleGroupsDiagnostic
            && HasNativeMixedMaterialGroupOwner && NativeMixedCameraParticleLayout(this);

        internal bool HasNativeMixedParticleInstancingCapability => HasNativeMixedCameraParticleMaterialGroups
            && HasRetainedInstancingCapabilityProfile;
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private readonly bool nativeCameraMixedMaterialGroups;
        /// <summary>True only for the separate exact native camera-body or complete particle-role mixed-group input family.</summary>
        public bool UsesDiagnosticNativeMixedParticleMaterialGroups => nativeCameraMixedMaterialGroups;
    }

    internal sealed partial class PreviewMonoBindings
    {
        private readonly int nativeMixedGroupSlot;

        private void ValidateNativeMixedCameraParticleSource()
        {
            var emitter = nativeMixedGroupRenderer ? nativeMixedGroupRenderer.GetComponent<ParticleSystem>() : null;
            var slots = nativeMixedGroupRenderer ? nativeMixedGroupRenderer.sharedMaterials : null;
            bool role = contract.ParticleRole != null;
            if (!diagnosticInputs || !nativeParticleCameraPassDraw || !nativeParticleMaterialGroups
                || nativeParticleDraw || nativeStaticRendererDraw || nativeSkinnedDraw || nativeMeshParticleDraw
                || !contract.HasNativeMixedCameraParticleMaterialGroups || !emitter || slots == null
                || nativeMixedGroupSlot < 0 || nativeMixedGroupSlot >= slots.Length
                || slots[nativeMixedGroupSlot] != source && (!Copy || slots[nativeMixedGroupSlot] != Copy)
                || !PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(nativeMixedGroupRenderer.renderMode)
                || (role ? !emitter.trails.enabled || slots.Length != 2
                        || contract.ParticleRoleRenderer != nativeMixedGroupRenderer || contract.ParticleRole.Request.Slot != nativeMixedGroupSlot
                    : emitter.trails.enabled || nativeMixedGroupSlot != 0 || slots.Length < 1 || slots.Length > 2)
                || source.enableInstancing && !contract.HasNativeMixedParticleInstancingCapability
                || Copy && Copy.shader != (role ? contract.ParticleRoleShader : shader))
                throw new NotSupportedException("Mixed native particle groups lost their exact complete camera-body or body/trail role owner.");
            // Registration owns and revalidates the full source geometry, slots, module,
            // alignment, GPU setting and streams. This binding adds only group retention.
        }
    }
}
