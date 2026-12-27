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
        internal bool NativeStaticMixedMaterialGroupsDiagnostic;
        private Shader nativeMixedSourceShader;
        private Func<long, UnityEngine.Object> nativeMixedOwnerGetter;

        /// <summary>Tries a diagnostic native trail family retaining complete typed groups containing both Material and unexposed global fields.</summary>
        /// <param name="bytes">Verified converted artifact retaining its exact source objects and programs.</param>
        /// <param name="report">Exact ordinary conversion report with complete original/added program and native group metadata.</param>
        /// <param name="family">A separate explicit diagnostic family on success; otherwise null.</param>
        /// <returns>False when the default camera pass has no eligible mixed group or needs another native geometry/input service.</returns>
        /// <remarks>Only the existing unchanged None-mode ForwardBase trail route may use this family. Resolve with the exact owning
        /// getter for both the stored Material and report Shader, retaining them through release. Complete source/SPI group layouts and
        /// bindings must be unchanged. Unity keeps current Material/global/renderer precedence; no field value is read or supplied.
        /// This does not fulfill an original external producer, prove numeric/source fidelity, or change default admission.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Exact source/report, program, selector, group or binding provenance disagrees.</exception>
        public static bool TryReadDiagnosticNativeMixedMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadNativeMixedMaterialGroupsFamily(bytes, report, out family, nativeStatic: false);

        /// <summary>Tries complete typed mixed Material/global groups for the default ordinary camera pass on controlled static DrawRenderer slots.</summary>
        /// <param name="bytes">Verified converted artifact retaining exact source objects, selectors, programs and buffer bindings.</param>
        /// <param name="report">Exact ordinary conversion report with complete typed native groups.</param>
        /// <param name="family">A separate diagnostic static family on success; otherwise null.</param>
        /// <returns>False when the default pass needs another native topology or input service, or has no eligible mixed group.</returns>
        /// <remarks>Every camera cohort must retain the complete typed groups and canonical engine-owned object prefix. Resolve requires
        /// the exact local Material/Shader owning getter. Registration separately requires complete controlled static slot/submesh ownership.
        /// Unity retains current Material/global/renderer precedence. No unexposed value is read or supplied; external producers remain unfulfilled.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Source, report, selector, program, group or binding provenance disagrees.</exception>
        public static bool TryReadDiagnosticNativeStaticMixedMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadNativeMixedMaterialGroupsFamily(bytes, report, out family, nativeStatic: true);

        private static bool TryReadNativeMixedMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, bool nativeStatic)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!HasNativeAuthoredMaterialGroupReport(report) || !report.RuntimeRequirements.Any(requirement => requirement.NativeBuffer != null
                && requirement.NativeBuffer.Members.Any(member => member.IsMaterialProperty)
                && requirement.NativeBuffer.Members.Any(member => !member.IsMaterialProperty))) return false;
            try
            {
                family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var parsed = Get(tree, "m_ParsedForm");
                    var initial = ReadTree(tree, report, legacy);
                    var pass = Items(Items(parsed, "m_SubShaders")[0], "m_Passes")[initial.PassIndex];
                    if (!HasNoNonModifiableTextures(tree) || Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                        || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)
                        || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool)
                        throw new NotSupportedException("Diagnostic mixed native groups require ordinary non-object-instanced camera stages without immutable textures.");
                    Require(report.MonoToSpi == null || assets.file.Metadata.UnityVersion == report.MonoToSpi.SourceVersion,
                        "Diagnostic mixed native groups differ from their exact MONO source version.");
                    if (report.MonoToSpi != null) ValidateMonoFeatureAssociations(pass, report, legacy);
                    var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                    if (cohorts.RetainsInstancing) throw new NotSupportedException("Diagnostic mixed native groups cannot supply object instancing.");
                    var properties = ReadNativeMaterialPropertyTypes(parsed);
                    if (properties.Any(property => property.Value < 0 || property.Value > 4))
                        throw new NotSupportedException("Diagnostic mixed native groups require supported complete Material property declarations.");
                    foreach (var states in cohorts.States)
                    {
                        var contract = ReadTree(tree, report, legacy, initial.PassIndex, states);
                        QualifyNativeMixedMaterialGroups(contract, properties, nativeStatic);
                    }
                    // This validates complete source/added envelopes, selectors, hashes and
                    // byte-identical retained CB metadata and bindings on every camera record.
                    ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, assets.file.Metadata.UnityVersion,
                        properties, requireWholeShaderCoverage: false, mixedGroups: true, passIndex: initial.PassIndex);
                    Require(StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId).Length != 0,
                        "Diagnostic mixed native groups require local stored Material owners.");
                    return new PreviewMaterialPassFamily(bytes, report, new[] { initial.PassIndex }, cohorts.Features, Array.Empty<string>(),
                        nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups, nativePropertyTypes: properties,
                        nativeRendererPropertyBlocks: true, nativeMixedMaterialGroups: true, nativeStaticMixedMaterialGroups: nativeStatic);
                });
                return true;
            }
            catch (NotSupportedException) { return false; }
        }

        private static bool NativeGroupMaterialField(Field field, IReadOnlyDictionary<string, int> properties)
            => properties.TryGetValue(field.Name, out int type)
                    && ((type == 0 || type == 1) || (type == 2 || type == 3) && field.Components == 1)
                || field.Components == 4 && field.Name.EndsWith("_ST", StringComparison.Ordinal)
                    && properties.TryGetValue(field.Name.Substring(0, field.Name.Length - 3), out int texture) && texture == 4;

        private static bool HasNativeMixedMaterialGroupShape(Buffer group, IReadOnlyDictionary<string, int> properties)
        {
            if (PreviewMonoBindings.IsDiagnosticBuffer(group.Name) || group.DeferredOriginalInstancing || group.Bytes <= 0
                || group.Bytes > 65536 || group.Bytes % 16 != 0 || group.Fields.Length == 0 || group.MergedDeclaredExtents) return false;
            foreach (var field in group.Fields)
                if (PreviewMonoBindings.IsCurrentInput(field.Name, true) || field.Name.StartsWith("unity_", StringComparison.Ordinal)
                    || field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0 || field.Components < 1 || field.Components > 4
                    || field.Offset < 0 || field.Offset % 4 != 0 || field.Offset % 16 + field.Components * 4 > 16
                    || (long)field.Offset + field.Components * 4 > group.Bytes || field.RequiresUnreadProof) return false;
            var ordered = group.Fields.OrderBy(field => field.Offset).ToArray();
            if (ordered.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != ordered.Length
                || ordered.Zip(ordered.Skip(1), (left, right) => left.Offset + left.Components * 4 <= right.Offset).Any(value => !value)
                || !ordered.Any(field => NativeGroupMaterialField(field, properties))
                || !ordered.Any(field => !NativeGroupMaterialField(field, properties))) return false;
            return true;
        }

        private static bool IsNativeMixedMaterialGroup(Buffer group, IReadOnlyDictionary<string, int> properties,
            ShaderConversionReport report, int pass)
        {
            if (!HasNativeMixedMaterialGroupShape(group, properties)) return false;
            var ordered = group.Fields.OrderBy(field => field.Offset).ToArray();
            return report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == pass
                    && requirement.NativeBuffer?.SourceBufferName == group.Name && requirement.NativeBuffer.ByteSize == group.Bytes)
                .Select(requirement => requirement.NativeBuffer).Any(buffer => buffer.Members.Count == ordered.Length
                    && buffer.Members.Zip(ordered, (member, field) => SameNativeField(member.Parameter, field)
                        && member.IsMaterialProperty == NativeGroupMaterialField(field, properties)
                        && (member.IsMaterialProperty || !string.IsNullOrEmpty(member.RequiredValue))).All(value => value));
        }

        internal static string[] ReadNativeMixedMaterialGroupNames(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, int> properties)
            => contract.NativeMixedCameraParticleGroupsDiagnostic ? contract.NativeMixedCameraParticleGroupNames(properties)
                : contract.Buffers.Where(group => IsNativeAuthoredMaterialGroup(group, properties)
                    || IsNativeMixedMaterialGroup(group, properties, contract.Report, contract.PassIndex))
                .Select(group => group.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        private static void QualifyNativeMixedMaterialGroups(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, int> properties, bool nativeStatic = false)
        {
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
            contract.NativeMixedMaterialGroupsDiagnostic = true;
            contract.NativeStaticMixedMaterialGroupsDiagnostic = nativeStatic;
            contract.RetainedNativePropertyTypes = properties;
            contract.NativeAuthoredMaterialGroups = ReadNativeMixedMaterialGroupNames(contract, properties);
            contract.NativeRendererPropertyBlocks = true;
            if (!contract.Buffers.Any(group => IsNativeMixedMaterialGroup(group, properties, contract.Report, contract.PassIndex))
                || !IsNativeAuthoredMaterialGroups(contract)
                || !(nativeStatic ? NativeMixedStaticLayout(contract) : NativeMixedTrailLayout(contract)))
                throw new NotSupportedException("Diagnostic mixed native groups require a complete typed unchanged group and their exact no-depth ForwardBase static or native trail input path.");
        }

        /// <summary>Tests whether the current default camera contract consumes an unexposed native field in a reported mixed group.</summary>
        /// <param name="source">Exact borrowed source Material associated with this contract's Shader.</param>
        /// <returns>Eligibility only; complete typed source/cohort proofs and static consumer ownership are required independently.</returns>
        /// <remarks>Inspects field declarations and Material property presence only. It does not read, select or supply any field value.</remarks>
        /// <exception cref="ArgumentException">The source Material or Shader is unavailable.</exception>
        public bool NeedsDiagnosticNativeMixedMaterialGroups(Material source)
        {
            if (!source || !source.shader) throw new ArgumentException("A live exact source Material/Shader is required.", nameof(source));
            if (!HasNativeAuthoredMaterialGroupReport(Report)) return false;
            foreach (var requirement in Report.RuntimeRequirements)
            {
                var buffer = requirement.NativeBuffer;
                if (requirement.SubShaderIndex != 0 || requirement.PassIndex != PassIndex || buffer == null
                    || !buffer.Members.Any(member => member.IsMaterialProperty)) continue;
                var group = Buffers.SingleOrDefault(value => value.Name == buffer.SourceBufferName && value.Bytes == buffer.ByteSize);
                if (group != null && buffer.Members.Any(member => !member.IsMaterialProperty && !source.HasProperty(member.Parameter.Semantic)
                    && group.Fields.Any(field => !field.UnreadByProgram && !field.UnconsumedVarying
                        && SameNativeField(member.Parameter, field)))) return true;
            }
            return false;
        }

        private static bool NativeMixedTrailLayout(PreviewMonoShaderContract contract)
            => NativeMixedCameraLayout(contract)
                && contract.Buffers.Single(group => group.Name == "UnityPerDraw").Fields
                    .All(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject");

        private static bool NativeMixedStaticLayout(PreviewMonoShaderContract contract)
            => NativeMixedCameraLayout(contract) && PreviewMonoBindings.NativeStaticPrefix(contract);

        private static bool NativeMixedCameraLayout(PreviewMonoShaderContract contract)
            => contract.HasNonInstancedViewer
                && contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                && !contract.OriginalSpsView && !contract.Original2021DiagnosticView && !contract.CurrentCameraViewport0Diagnostic
                && contract.Capture == null && contract.NativeScheduling == null && contract.NativeVariantSelection == null
                && !contract.RequiresNativeGlobalArrayProvider && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && !contract.Textures.Any(input => input.Name == "_CameraDepthTexture")
                && !contract.Buffers.Any(group => group.DeferredOriginalInstancing || group.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                    || group.Name == "UnityDrawCallInfo")
                && PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract);

        internal static PreviewMonoShaderContract[] ReadNativeMixedMaterialGroupPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties, int pass, bool nativeStatic = false)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), pass, states);
                contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
                ReadNativeLineTextureDefaults(contract, tree, assets, manager);
                QualifyNativeMixedMaterialGroups(contract, properties, nativeStatic);
                contract.StoredMaterialOwners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
                return new[] { contract };
            });

        internal bool HasNativeMixedParticleMaterialGroups => HasNativeMixedMaterialGroupOwner
            && !NativeMixedCameraParticleGroupsDiagnostic && !NativeStaticMixedMaterialGroupsDiagnostic && NativeMixedTrailLayout(this);
        internal bool HasNativeStaticMixedMaterialGroups => HasNativeMixedMaterialGroupOwner
            && NativeStaticMixedMaterialGroupsDiagnostic && NativeMixedStaticLayout(this);
        private bool HasNativeMixedMaterialGroupOwner => NativeMixedMaterialGroupsDiagnostic
            && NativeAuthoredMaterialOwnerFamily != null && NativeAuthoredMaterialOwnerFamily.OwnsNativeAuthoredMaterialContract(this)
            && nativeMixedSourceShader && nativeMixedOwnerGetter != null;

        internal void AssociateNativeMixedShaderOwner(Shader shader, Func<long, UnityEngine.Object> getter)
        {
            if (!NativeMixedMaterialGroupsDiagnostic || !shader || getter == null || getter(Report.ShaderPathId) != shader)
                throw new InvalidDataException("Diagnostic mixed native groups require the exact stored report Shader owning getter.");
            nativeMixedSourceShader = shader;
            nativeMixedOwnerGetter = getter;
        }

        internal void ValidateNativeMixedOwner(Material material)
        {
            if (!(HasNativeMixedParticleMaterialGroups || HasNativeStaticMixedMaterialGroups || HasNativeMixedCameraParticleMaterialGroups) || !material || material.shader != nativeMixedSourceShader
                || material.enableInstancing && !(HasNativeMixedCameraParticleMaterialGroups && HasRetainedInstancingCapabilityProfile)
                || nativeMixedOwnerGetter(Report.ShaderPathId) != nativeMixedSourceShader || !NativeMaterialOwner(material).HasValue)
                throw new InvalidDataException("Diagnostic mixed native Material/Shader ownership changed after exact source association.");
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private readonly bool nativeStaticMixedMaterialGroups;
        /// <summary>True only for the explicit diagnostic native mixed-group family; default readers never enable it.</summary>
        public bool UsesDiagnosticNativeMixedMaterialGroups => nativeMixedMaterialGroups;
    }

    public sealed partial class PreviewMaterialPassSet
    {
        internal bool CanCoexistWithNativeMixedGroupDefault(PreviewMonoShaderContract contract)
            => Contracts.Length == 1 && (Contracts[0].HasNativeMixedParticleMaterialGroups || Contracts[0].HasNativeStaticMixedMaterialGroups
                || Contracts[0].HasNativeMixedCameraParticleMaterialGroups) && contract != null
                && contract.MaterialPassSelection == null && !contract.NativeMaterialGlobalsDiagnostic && contract.Capture == null
                && contract.NativeScheduling == null && ReferenceEquals(contract.Report, Contracts[0].Report)
                && contract.PassIndex == Contracts[0].PassIndex && contract.PrimaryPassCount == Contracts[0].PrimaryPassCount;
    }

    internal sealed partial class PreviewMonoBindings
    {
        private void ValidateNativeMixedGroupSource()
        {
            if (!contract.NativeMixedMaterialGroupsDiagnostic) return;
            contract.ValidateNativeMixedOwner(source);
            if (contract.NativeMixedCameraParticleGroupsDiagnostic)
            {
                ValidateNativeMixedCameraParticleSource();
                return;
            }
            if (contract.NativeStaticMixedMaterialGroupsDiagnostic)
            {
                if (!diagnosticInputs || !nativeStaticRendererDraw || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw
                    || nativeParticleCameraPassDraw || !contract.HasNativeStaticMixedMaterialGroups || nativeMixedGroupRenderer)
                    throw new NotSupportedException("Diagnostic static mixed native groups require their complete controlled static DrawRenderer route.");
                return;
            }
            var particle = nativeMixedGroupRenderer ? nativeMixedGroupRenderer.GetComponent<ParticleSystem>() : null;
            var slots = nativeMixedGroupRenderer ? nativeMixedGroupRenderer.sharedMaterials : null;
            if (!diagnosticInputs || !nativeParticleDraw || !nativeTrailOnlyDraw || !nativeParticleMaterialGroups
                || nativeStaticRendererDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                || !particle || nativeMixedGroupRenderer.renderMode != ParticleSystemRenderMode.None || !particle.trails.enabled
                || slots == null || slots.Length != 2 || slots[1] != source && (!Copy || slots[1] != Copy)
                || source.enableInstancing != nativeTrailSourceInstancing
                || Copy && (Copy.shader != shader || Copy.enableInstancing))
                throw new NotSupportedException("Diagnostic mixed native groups lost their exact unchanged None-mode trail slot1 owner.");
        }
    }
}
