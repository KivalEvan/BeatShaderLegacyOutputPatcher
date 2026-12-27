using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    /// <summary>Source program family established by a private camera projection.</summary>
    public enum NativeCameraSourceLineage
    {
        /// <summary>Converted intrinsic MONO camera programs.</summary>
        IntrinsicMono,
        /// <summary>Structurally verified camera programs with native Material fields.</summary>
        StructuralMaterial,
        /// <summary>Static MONO source camera programs.</summary>
        StaticMono,
        /// <summary>Static original Single Pass Instanced camera programs.</summary>
        OriginalSpiStatic,
        /// <summary>Original Unity 2021 player-format camera programs.</summary>
        Original2021Player
    }

    /// <summary>One exact private camera projection retaining its complete original report and source identity.</summary>
    /// <remarks>Source-lineage proofs remain distinct. This common ownership/selection boundary grants no historical input fulfillment.</remarks>
    public abstract class NativeCameraArtifact
    {
        internal NativeCameraArtifact(OriginalPrivateShaderProjection projection, ShaderConversionReport report,
            string sourceHash, string privateHash, NativeCameraSourceLineage lineage, int occurrenceCount,
            IReadOnlyList<ShaderRuntimeRequirement> heldRequirements, IReadOnlyList<CameraAuxiliaryPassOmission> omissions = null)
        {
            omittedPasses = omissions ?? Array.Empty<CameraAuxiliaryPassOmission>();
            Report = report; SourceShaderSha256 = sourceHash; Lineage = lineage;
            PrivateShaderPathId = projection.PrivateId; OccurrenceCount = occurrenceCount; HeldRequirements = heldRequirements;
            PrivateShaderSha256 = projection.PrivateSha256;
            PrivateShaderName = projection.PrivateTree["m_Name"].AsString;
            var passes = Items(Items(Get(projection.PrivateTree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
            ExecutionPassCount = passes.Count;
            lightModeTagNames = passes.Select(pass => Get(Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                .Single(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)), "first").AsString).ToArray();
            if (PrivateShaderSha256 != privateHash)
                throw new NotSupportedException("The private camera artifact differs from its exact source-lineage proof.");
        }
        /// <summary>Exact conversion report bound to the projection.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>SHA-256 of the authenticated source Shader payload.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Signed PathID of the projected Shader in the serialized member that owns the source.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>SHA-256 of the projected Shader payload.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Serialized name of the private Shader. Resolve its native owner by the receipt's object identity.</summary>
        public string PrivateShaderName { get; }
        /// <summary>Proof family used to derive the camera programs.</summary>
        public NativeCameraSourceLineage Lineage { get; }
        /// <summary>Count of the stage record occurrences represented by the lineage proof.</summary>
        public int OccurrenceCount { get; }
        /// <summary>Source runtime requirements retained by the proof as outstanding obligations.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> HeldRequirements { get; }
        internal bool UsesTypedGlobals => Lineage == NativeCameraSourceLineage.StructuralMaterial;
        internal virtual bool UsesCurrentMonoNativeTime => false;
        internal virtual OriginalSpiCameraPreviewProof OriginalSpiExecutionProof(int executionPass) => null;
        internal virtual IReadOnlyList<string> RetainedObjectSelectors => Array.Empty<string>();
        internal virtual bool RetainsSourceInstancingCapability => false;
        internal virtual RuntimeNativeBufferPlan AuthoredMaterialGlobals => ExecutionPassCount == 1
            ? AuthoredMaterialGlobalsForPass(0) : throw new NotSupportedException("An ordered camera family has no scalar material group.");
        internal virtual RuntimeNativeBufferPlan AuthoredMaterialGlobalsForPass(int executionPass) => null;
        private readonly string[] lightModeTagNames;
        internal int ExecutionPassCount { get; }
        internal string NativeLightModeTagName => ExecutionPassCount == 1 ? lightModeTagNames[0]
            : throw new NotSupportedException("An ordered camera family requires an explicit execution ordinal.");
        internal string LightModeTagName(int executionPass) => lightModeTagNames[executionPass];
        internal virtual int SourcePassIndex(int executionPass) => executionPass;
        internal bool OwnsExecutionContract(PreviewMonoShaderContract contract)
        {
            if (contract == null || !ReferenceEquals(contract.Report, Report)
                || !(ReferenceEquals(contract.TypedCameraMaterialGroups?.Artifact, this)
                    || this is OriginalSpiStaticCameraArtifact && ReferenceEquals(contract.NativeCameraExecutionArtifact, this)
                    || this is StaticMonoCameraArtifact && RetainsSourceInstancingCapability
                        && contract.NativeMonoCohortView && ReferenceEquals(contract.NativeCameraExecutionArtifact, this)
                    || this is Original2021PlayerCameraArtifact player && player.OwnsQualifiedContract(contract))
                || contract.PassIndex < 0 || contract.PassIndex >= ExecutionPassCount || contract.PrimaryPassCount != ExecutionPassCount
                || contract.AuthoredSubshaderPassCounts == null || contract.AuthoredSubshaderPassCounts.Length != 1
                || contract.AuthoredSubshaderPassCounts[0] != ExecutionPassCount
                || contract.SerializedPassTypes == null || contract.SerializedPassTypes.Length != ExecutionPassCount) return false;
            for (int pass = 0; pass < ExecutionPassCount; pass++) if (contract.SerializedPassTypes[pass] != 0) return false;
            return true;
        }
        private readonly IReadOnlyList<CameraAuxiliaryPassOmission> omittedPasses;
        /// <summary>Authenticated authored auxiliary passes absent from the execution projection.</summary>
        public virtual IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses => omittedPasses;
        internal abstract AssetTypeValueField CopyPrivateTree();
        internal virtual IReadOnlyList<string> DisabledEngineSelectors => Array.Empty<string>();
        internal void ValidateSource(AssetTypeValueField source, ShaderConversionReport report)
        {
            if (!ReferenceEquals(report, Report) || PreviewCameraCaptureArtifact.Hash(source.WriteToByteArray(false)) != SourceShaderSha256)
                throw new NotSupportedException("The private camera family lost its exact complete source/report identity.");
        }
        internal abstract void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe);

        internal void Configure(Material copy)
        {
            foreach (string name in DisabledEngineSelectors)
            {
                var keyword = copy.shader.keywordSpace.FindKeyword(name);
                if (keyword.isValid)
                {
                    if (keyword.isOverridable && Shader.IsKeywordEnabled(name))
                        throw new NotSupportedException("An active global selector conflicts with the proved private camera cohort: " + name);
                    copy.SetKeyword(in keyword, false);
                }
            }
        }
        internal void ValidateEngineSelectors(Material copy)
        {
            foreach (string name in DisabledEngineSelectors)
            {
                var keyword = copy.shader.keywordSpace.FindKeyword(name);
                if (copy.IsKeywordEnabled(name) || keyword.isValid && keyword.isOverridable && Shader.IsKeywordEnabled(name))
                    throw new NotSupportedException("The private camera selected an omitted engine cohort: " + name);
            }
        }
    }

    /// <summary>Private structural camera projection qualified by paired source observability. A selected main-light vector uses the URP draw input.</summary>
    public sealed class StructuralMaterialCameraArtifact : NativeCameraArtifact
    {
        private static readonly string[] DisabledSelectors = { "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "SHADOWS_SCREEN" };
        private StructuralMaterialCameraArtifact(OriginalPrivateShaderProjection projection, StructuralMaterialCameraRoleProof proof,
            IReadOnlyList<CameraAuxiliaryPassOmission> omissions = null)
            : base(projection, proof.Report, proof.SourceShaderSha256, proof.PrivateShaderSha256,
                NativeCameraSourceLineage.StructuralMaterial, proof.EquivalentEngineOccurrenceCount, proof.RetainedRequirements)
        {
            singleProof = proof; singleOmissions = omissions;
            // The structural replay admits only the legacy direction vector here.
            // Keep the selected private binding, never the engine's UnityLighting buffer.
            UrpMainLightBinding = proof.SelectedBufferPlans.SingleOrDefault(plan => plan.SourceBufferName == "UnityLighting")?.BindingName;
            // Replay authenticates every retained bank. The private role contains only
            // non-instanced program pairs. Track the source selector independently.
            RetainsSourceInstancingCapability = proof.Report.RuntimeRequirements.Any(requirement =>
                requirement.ObjectInstancingSelection?.RetainedStages.Any(stage =>
                    stage.SubShaderIndex == 0 && stage.PassIndex == proof.SourcePassIndex) == true);
        }
        private static readonly string[] ObjectInstancing = { "INSTANCING_ON" };
        internal override bool RetainsSourceInstancingCapability { get; }
        internal override IReadOnlyList<string> RetainedObjectSelectors
            => RetainsSourceInstancingCapability ? ObjectInstancing : Array.Empty<string>();
        private readonly IReadOnlyList<CameraAuxiliaryPassOmission> singleOmissions;
        private StructuralMaterialCameraArtifact(OriginalPrivateShaderProjection projection, StructuralMaterialCameraFamilyProof proof)
            : base(projection, proof.Report, proof.SourceShaderSha256, proof.PrivateShaderSha256,
                NativeCameraSourceLineage.StructuralMaterial, proof.Roles.Sum(role => role.EquivalentEngineOccurrenceCount), proof.Roles[0].RetainedRequirements)
        { FamilyProof = proof; }
        internal string UrpMainLightBinding { get; }
        private readonly StructuralMaterialCameraRoleProof singleProof;
        /// <summary>Scalar structural role proof. Throws for an ordered family with multiple execution passes.</summary>
        public StructuralMaterialCameraRoleProof Proof => singleProof ?? throw new NotSupportedException("An ordered camera family has no scalar role proof.");
        /// <summary>Ordered source and execution pass proof, or null for a scalar role.</summary>
        public StructuralMaterialCameraFamilyProof FamilyProof { get; }
        /// <summary>Structural role receipts in execution-pass order.</summary>
        public IReadOnlyList<StructuralMaterialCameraRoleProof> PassProofs => FamilyProof?.Roles ?? new[] { singleProof };
        /// <summary>Authored auxiliary passes omitted by the scalar role or ordered family projection.</summary>
        public override IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses => FamilyProof?.OmittedPasses ?? singleOmissions ?? base.OmittedPasses;
        internal override RuntimeNativeBufferPlan AuthoredMaterialGlobals => Proof.AuthoredMaterialGlobals;
        internal override RuntimeNativeBufferPlan AuthoredMaterialGlobalsForPass(int executionPass) => PassProofs[executionPass].AuthoredMaterialGlobals;
        internal override int SourcePassIndex(int executionPass) => PassProofs[executionPass].SourcePassIndex;
        internal override AssetTypeValueField CopyPrivateTree() => FamilyProof?.CopyPrivateTree() ?? Proof.CopyPrivateTree();
        internal override IReadOnlyList<string> DisabledEngineSelectors => DisabledSelectors;
        internal static StructuralMaterialCameraArtifact Create(PreparationArchive bytes, ShaderConversionReport report, out PreparationArchive output)
        {
            StructuralMaterialCameraRoleProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(bytes, report, (tree, version) =>
            {
                proof = StructuralMaterialCameraRoleProof.Create(tree, report, version, 0);
                return proof.CopyPrivateTree();
            });
            var artifact = new StructuralMaterialCameraArtifact(projection, proof);
            output = projection.Archive;
            return artifact;
        }
        internal static StructuralMaterialCameraArtifact CreateCompleteFamily(PreparationArchive bytes, ShaderConversionReport report, out PreparationArchive output)
        {
            StructuralMaterialCameraFamilyProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(bytes, report, (tree, version) =>
            { proof = StructuralMaterialCameraFamilyProof.Create(tree, report, version); return proof.CopyPrivateTree(); });
            var artifact = proof.Roles.Count == 1 ? new StructuralMaterialCameraArtifact(projection, proof.Roles[0], proof.OmittedPasses)
                : new StructuralMaterialCameraArtifact(projection, proof);
            output = projection.Archive;
            return artifact;
        }
        internal override void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe)
        {
            if (FamilyProof != null) { ValidateFamilyNativeSelection(owner, source, copy, originalProbe, privateProbe); return; }
            var original = owner.OriginalShader; var projected = owner.PrivateShader;
            int count = Proof.SourceRoleSha256.Count;
            var authored = Proof.AuthoredPrimarySelection;
            if ((authored == null ? original.subshaderCount != 1 : !original.isSupported || original.subshaderCount < 1)
                || original.GetPassCountInSubshader(0) != count
                || source.passCount != count || owner.Source.passCount != count || originalProbe.passCount != count)
                throw new NotSupportedException("The structural camera source no longer exposes its complete exact sole authored role family.");
            for (int pass = 0; pass < count; pass++)
            {
                // Query the exact source key/value; uppercase LIGHTMODE is authentic source data.
                var tag = new ShaderTagId(Proof.SourceLightModeTagNames[pass]);
                if (original.FindPassTagValue(0, pass, tag).name != Proof.SourceLightModes[pass]
                    || source.GetPassName(pass) != Proof.SourcePassNames[pass]
                    || originalProbe.GetPassName(pass) != Proof.SourcePassNames[pass])
                    throw new NotSupportedException("The structural camera native source role differs from its complete replayed metadata.");
            }
            if (authored != null)
            {
                var authoredTag = new ShaderTagId(authored.TagName);
                string expected = authored.TagValues.Single();
                if (original.FindSubshaderTagValue(0, authoredTag).name != expected
                    || source.GetTag(authored.TagName, false, "") != expected
                    || owner.Source.GetTag(authored.TagName, false, "") != expected
                    || originalProbe.GetTag(authored.TagName, false, "") != expected
                    || copy.GetTag(authored.TagName, false, "") != expected
                    || privateProbe.GetTag(authored.TagName, false, "") != expected)
                    throw new NotSupportedException("The private camera lost its exact source-bound authored primary witness.");
                for (int subshader = 1; subshader < original.subshaderCount; subshader++)
                    if (!string.IsNullOrEmpty(original.FindSubshaderTagValue(subshader, authoredTag).name))
                        throw new NotSupportedException("A native fallback tail acquired the source-bound authored-primary marker.");
            }
            int primary = Proof.SourcePassIndex;
            var primaryTag = new ShaderTagId(Proof.SourceLightModeTagNames[primary]);
            if (projected.subshaderCount != 1 || projected.GetPassCountInSubshader(0) != 1 || copy.passCount != 1 || privateProbe.passCount != 1
                || projected.FindPassTagValue(0, 0, primaryTag).name != Proof.SourceLightModes[primary]
                || copy.GetPassName(0) != Proof.SourcePassNames[primary] || privateProbe.GetPassName(0) != Proof.SourcePassNames[primary])
                throw new NotSupportedException("The structural private camera exposes another native role or pass identity.");
            if (authored != null && projected.FindSubshaderTagValue(0, new ShaderTagId(authored.TagName)).name != authored.TagValues.Single())
                throw new NotSupportedException("The private camera projection changed its exact authored primary witness.");
            if (!source.GetShaderPassEnabled(Proof.SourceLightModes[primary]) || !source.GetShaderPassEnabled(Proof.SourcePassNames[primary])
                || !copy.GetShaderPassEnabled(Proof.SourceLightModes[primary]) || !copy.GetShaderPassEnabled(Proof.SourcePassNames[primary]))
                throw new NotSupportedException("The structural camera cannot reinterpret a disabled authored primary pass.");
        }
        private void ValidateFamilyNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe)
        {
            var first = FamilyProof.Roles[0]; var original = owner.OriginalShader; var projected = owner.PrivateShader;
            int count = first.SourceRoleSha256.Count; var authored = first.AuthoredPrimarySelection;
            if ((authored == null ? original.subshaderCount != 1 : !original.isSupported || original.subshaderCount < 1)
                || original.GetPassCountInSubshader(0) != count || source.passCount != count || owner.Source.passCount != count
                || originalProbe.passCount != count || projected.subshaderCount != 1
                || projected.GetPassCountInSubshader(0) != ExecutionPassCount || copy.passCount != ExecutionPassCount
                || privateProbe.passCount != ExecutionPassCount)
                throw new NotSupportedException("The ordered camera family lost its exact original/private pass partition.");
            for (int pass = 0; pass < count; pass++)
                if (original.FindPassTagValue(0, pass, new ShaderTagId(first.SourceLightModeTagNames[pass])).name != first.SourceLightModes[pass]
                    || source.GetPassName(pass) != first.SourcePassNames[pass] || owner.Source.GetPassName(pass) != first.SourcePassNames[pass]
                    || originalProbe.GetPassName(pass) != first.SourcePassNames[pass])
                    throw new NotSupportedException("The ordered camera source role metadata changed.");
            for (int execution = 0; execution < ExecutionPassCount; execution++)
            {
                int pass = FamilyProof.SourcePassIndices[execution]; string mode = first.SourceLightModes[pass];
                if (projected.FindPassTagValue(0, execution, new ShaderTagId(first.SourceLightModeTagNames[pass])).name != mode
                    || copy.GetPassName(execution) != first.SourcePassNames[pass] || privateProbe.GetPassName(execution) != first.SourcePassNames[pass]
                    || !source.GetShaderPassEnabled(mode) || !owner.Source.GetShaderPassEnabled(mode) || !copy.GetShaderPassEnabled(mode))
                    throw new NotSupportedException("An ordered primary lost its exact ordinal/tag identity or enabled LightMode selector.");
            }
            if (authored == null) return;
            string expected = authored.TagValues.Single(); var tag = new ShaderTagId(authored.TagName);
            if (original.FindSubshaderTagValue(0, tag).name != expected || projected.FindSubshaderTagValue(0, tag).name != expected
                || source.GetTag(authored.TagName, false, "") != expected || owner.Source.GetTag(authored.TagName, false, "") != expected
                || originalProbe.GetTag(authored.TagName, false, "") != expected || copy.GetTag(authored.TagName, false, "") != expected
                || privateProbe.GetTag(authored.TagName, false, "") != expected)
                throw new NotSupportedException("The ordered family lost its complete authored-subshader witness.");
            for (int sub = 1; sub < original.subshaderCount; sub++)
                if (!string.IsNullOrEmpty(original.FindSubshaderTagValue(sub, tag).name))
                    throw new NotSupportedException("A fallback tail acquired the ordered family's authored marker.");
        }

    }
}
