using System;
using System.Collections;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private bool nativeForwardBaseParticleAuthoredMaterialGroups;
        private Shader nativeForwardBaseTrailSourceShader;
        private Func<long, UnityEngine.Object> nativeForwardBaseTrailOwnerGetter;

        /// <summary>Reads complete authored Material groups for an unchanged native ForwardBase trail pass.</summary>
        /// <param name="bytes">Exact converted archive retaining every original program, selector and Material owner.</param>
        /// <param name="report">Complete ordinary source/stage association for the sole primary pass.</param>
        /// <returns>An owner-resolved family candidate; no renderer, input value or native resource is changed.</returns>
        /// <remarks>Every feature cohort must retain its typed authored groups and matrix-only native draw prefix, without depth,
        /// capture, object instancing or another producer. Resolve with exact owning getters, then use the separate ForwardBase
        /// trail composition. Registration must retain the exact None-mode body/trail role and original property-block precedence.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, program, selector, ABI or owner metadata disagrees.</exception>
        /// <exception cref="NotSupportedException">A source cohort requires another native topology or input producer.</exception>
        public static PreviewMaterialPassFamily ReadNativeForwardBaseTrailMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (report.StructuralStageOccurrences != null)
                WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, assets.file.Metadata.UnityVersion, true, false);
                    var programs = layout.TargetPrograms.ToArray();
                    return ReadStructuralStageOccurrences(tree, assets, report, programs);
                });
            var family = ReadNativeAuthoredMaterialGroupsFamily(bytes, report);
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm");
                var pass = Items(Items(parsed, "m_SubShaders")[0], "m_Passes")[0];
                var cohorts = ReadMaterialFeatureCohorts(pass, UsesLegacyKeywordSchema(tree));
                var properties = ReadNativeMaterialPropertyTypes(parsed);
                foreach (var states in cohorts.States)
                {
                    var contracts = ReadNativeAuthoredMaterialPasses(bytes, report, states, properties, 0);
                    if (contracts.Length != 1 || !NativeForwardBaseAuthoredTrailLayout(contracts[0]))
                        throw new NotSupportedException("Native ForwardBase authored trails require every source cohort to retain complete typed Material groups and its matrix-only native draw prefix without another producer.");
                }
                family.CertifyNativeForwardBaseTrailCohorts(report);
                return family;
            });
        }

        internal static bool NativeForwardBaseAuthoredTrailLayout(PreviewMonoShaderContract contract)
            => contract != null && contract.HasNonInstancedViewer && contract.PrimaryPassCount == 1 && contract.PassIndex == 0
                && contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                && contract.NativeAuthoredTrailHasNoObjectInstancingPrograms
                && contract.NativeRendererPropertyBlocks && contract.NativeMaterialGlobals == NativeMaterialGroup.AuthoredGroups
                && IsNativeAuthoredMaterialGroups(contract)
                && !contract.NativeMixedMaterialGroupsDiagnostic && !contract.OriginalSpsView && !contract.Original2021DiagnosticView
                && !contract.CurrentCameraViewport0Diagnostic && contract.Capture == null && contract.NativeScheduling == null
                && contract.NativeVariantSelection == null && !contract.RequiresNativeGlobalArrayProvider
                && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && !contract.Textures.Any(input => input.Name == "_CameraDepthTexture")
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing
                    || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal) || buffer.Name == "UnityDrawCallInfo")
                && PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract)
                && contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields
                    .All(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject");

        internal bool HasNativeForwardBaseParticleAuthoredMaterialGroups => nativeForwardBaseParticleAuthoredMaterialGroups
            && NativeAuthoredMaterialOwnerFamily != null && NativeAuthoredMaterialOwnerFamily.OwnsNativeForwardBaseTrailContract(this)
            && nativeForwardBaseTrailSourceShader && nativeForwardBaseTrailOwnerGetter != null
            && nativeForwardBaseTrailOwnerGetter(Report.ShaderPathId) == nativeForwardBaseTrailSourceShader
            && NativeForwardBaseAuthoredTrailLayout(this);

        internal PreviewMonoShaderContract WithNativeForwardBaseParticleAuthoredMaterialGroups(Shader shader, Func<long, UnityEngine.Object> getStoredObject)
        {
            if (NativeAuthoredMaterialOwnerFamily == null || !NativeAuthoredMaterialOwnerFamily.OwnsNativeForwardBaseTrailContract(this)
                || !NativeForwardBaseAuthoredTrailLayout(this))
                throw new NotSupportedException("Native ForwardBase trail groups require their exact complete owner-resolved authored family and unchanged source pass.");
            if (!shader || getStoredObject == null || getStoredObject(Report.ShaderPathId) != shader)
                throw new System.IO.InvalidDataException("Native ForwardBase trail Shader differs from its exact stored report getter.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeForwardBaseParticleAuthoredMaterialGroups = true;
            copy.nativeForwardBaseTrailSourceShader = shader;
            copy.nativeForwardBaseTrailOwnerGetter = getStoredObject;
            return copy;
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private bool nativeForwardBaseTrailCohortsProved;

        // Called only while the new reader still owns the unpublished family,
        // after all cohorts and the exact source/report associations have passed.
        internal void CertifyNativeForwardBaseTrailCohorts(ShaderConversionReport report)
        {
            if (!ReferenceEquals(Report, report) || nativeForwardBaseTrailCohortsProved)
                throw new System.IO.InvalidDataException("ForwardBase trail cohort proof belongs to another immutable family.");
            nativeForwardBaseTrailCohortsProved = true;
        }

        internal bool OwnsNativeForwardBaseTrailContract(PreviewMonoShaderContract contract)
            => nativeForwardBaseTrailCohortsProved && OwnsNativeAuthoredMaterialContract(contract);
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Retains native authored Material groups for the existing None-mode ForwardBase trail delivery.</summary>
        /// <param name="getStoredObject">Exact report-member getter for original Shader and Material objects; retain its content until release.</param>
        /// <returns>A separate pass set retaining the exact borrowed source, owner, effective selectors and group ABI.</returns>
        /// <remarks>The source must keep object instancing disabled. This creates no private scheduling receipt, changes no source
        /// state, and supplies no inputs. Registration still requires exact dormant body0, native trail1 and renderer lifetime proof.</remarks>
        /// <exception cref="NotSupportedException">The source or selected pass lacks the complete typed native trail policy.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact native Material/Shader owner or selectors changed.</exception>
        public PreviewMaterialPassSet WithNativeForwardBaseTrailMaterialGroups(Func<long, UnityEngine.Object> getStoredObject)
        {
            if (!Source || Source.enableInstancing || Contracts.Length != 1)
                throw new NotSupportedException("Native ForwardBase authored trails require one exact non-instanced source Material pass.");
            var contract = Contracts[0];
            contract.MaterialPassSelection?.Validate(Source);
            contract.NativeMaterialColorCopy?.Validate();
            if (!contract.NativeMaterialOwner(Source).HasValue)
                throw new System.IO.InvalidDataException("Native ForwardBase trail groups lost their exact stored/native Material owner.");
            return new PreviewMaterialPassSet(Source, new[] { contract.WithNativeForwardBaseParticleAuthoredMaterialGroups(Source.shader, getStoredObject) });
        }
    }
}
