using System;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Private static camera execution authenticated by complete retained original-SPI replay.</summary>
    public sealed class OriginalSpiStaticCameraArtifact : NativeCameraArtifact
    {
        private OriginalSpiStaticCameraArtifact(OriginalPrivateShaderProjection projection, OriginalSpiStaticCameraRoleProof proof)
            : base(projection, proof.Report, proof.SourceShaderSha256, proof.PrivateShaderSha256,
                NativeCameraSourceLineage.OriginalSpiStatic, proof.OccurrenceCount, proof.HeldRequirements)
        {
            Proof = proof;
            AuthoredFallback = projection.SourceTree["m_ParsedForm"]["m_FallbackName"].AsString;
            if (AuthoredFallback != projection.PrivateTree["m_ParsedForm"]["m_FallbackName"].AsString)
                throw new NotSupportedException("The static camera projection changed its authenticated fallback declaration.");
        }
        /// <summary>Retained original-SPI stage associations and private static camera replay.</summary>
        public OriginalSpiStaticCameraRoleProof Proof { get; }
        internal override int SourcePassIndex(int executionPass) => Proof.PassAt(executionPass).Proof.SourcePassIndex;
        /// <summary>Authenticated auxiliary passes omitted from this original-SPI color projection.</summary>
        public override System.Collections.Generic.IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses => Proof.OmittedPasses;
        internal string AuthoredFallback { get; }
        internal override OriginalSpiCameraPreviewProof OriginalSpiExecutionProof(int executionPass) => Proof.PassAt(executionPass).Proof;
        internal override System.Collections.Generic.IReadOnlyList<string> RetainedObjectSelectors => Proof.ObjectSelectors;
        internal override bool RetainsSourceInstancingCapability => true;
        internal override AssetTypeValueField CopyPrivateTree() => Proof.CopyPrivateTree();
        internal static OriginalSpiStaticCameraArtifact Create(PreparationArchive bytes, ShaderConversionReport report, out PreparationArchive output,
            bool allowUnlitColorProjection = false, bool allowSceneCube = false)
        {
            OriginalSpiStaticCameraRoleProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(bytes, report, (tree, version, bigEndian) =>
            {
                proof = OriginalSpiStaticCameraRoleProof.Create(tree, report, version, bigEndian, exposeDepth: true,
                    allowUnlitColorProjection: allowUnlitColorProjection, allowSceneCube: allowSceneCube);
                return proof.CopyPrivateTree();
            });
            var artifact = new OriginalSpiStaticCameraArtifact(projection, proof);
            output = projection.Archive;
            return artifact;
        }
        internal override void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe)
            => ValidateNativeSelection(owner, source, copy, originalProbe, privateProbe, 1, 1);
        internal void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe, NativeCameraPrimarySelection selection)
        {
            selection.Validate(owner, source);
            ValidateNativeSelection(owner, source, copy, originalProbe, privateProbe,
                selection.OriginalSubshaderCount, selection.PrivateSubshaderCount);
        }
        private void ValidateNativeSelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe, int originalSubshaders, int privateSubshaders)
        {
            if (ExecutionPassCount > 1)
            {
                ValidateFamilySelection(owner, source, copy, originalProbe, privateProbe);
                return;
            }
            var original = owner.OriginalShader; var execution = owner.PrivateShader;
            var modeTag = new ShaderTagId(Proof.SourceLightModeTagName);
            int sourcePass = Proof.SourcePassIndex;
            // Unity gives unnamed passes a native display name; the exact Shader probes own that spelling.
            bool MatchesPassName(Material material, Material probe, int pass) => material.GetPassName(pass) == probe.GetPassName(pass)
                && (Proof.SourcePassName.Length == 0 || probe.GetPassName(pass) == Proof.SourcePassName);
            if (!original || !original.isSupported || original.subshaderCount != originalSubshaders || original.GetPassCountInSubshader(0) != Proof.SourcePassCount
                || source.passCount != Proof.SourcePassCount || owner.Source.passCount != Proof.SourcePassCount || originalProbe.passCount != Proof.SourcePassCount
                || !execution || execution.subshaderCount != privateSubshaders || execution.GetPassCountInSubshader(0) != 1
                || copy.passCount != 1 || privateProbe.passCount != 1
                || original.FindPassTagValue(0, sourcePass, modeTag).name != Proof.SourceLightMode
                || execution.FindPassTagValue(0, 0, modeTag).name != Proof.SourceLightMode
                || !MatchesPassName(source, originalProbe, sourcePass) || !MatchesPassName(owner.Source, originalProbe, sourcePass)
                || !MatchesPassName(copy, privateProbe, 0)
                || !source.GetShaderPassEnabled(Proof.SourceLightMode) || !copy.GetShaderPassEnabled(Proof.SourceLightMode)
                || !source.GetShaderPassEnabled(Proof.SourcePassName) || !copy.GetShaderPassEnabled(Proof.SourcePassName))
            {
                string ShaderState(Shader shader) => !shader ? "missing" : "supported=" + shader.isSupported
                    + ", subshaders=" + shader.subshaderCount
                    + (shader.subshaderCount == 0 ? "" : ", passes=" + shader.GetPassCountInSubshader(0)
                        + (shader.GetPassCountInSubshader(0) == 0 ? "" : ", mode='" + shader.FindPassTagValue(0, 0, modeTag).name + "'"));
                string MaterialState(Material material) => !material ? "missing" : "passes=" + material.passCount
                    + (material.passCount == 0 ? "" : ", name='" + material.GetPassName(0) + "'")
                    + ", modeEnabled=" + material.GetShaderPassEnabled(Proof.SourceLightMode)
                    + ", nameEnabled=" + material.GetShaderPassEnabled(Proof.SourcePassName);
                throw new NotSupportedException("Original-SPI static camera lost its exact complete source/private ordinary pass identity."
                    + " Expected source pass=" + sourcePass + "/" + Proof.SourcePassCount + ", name='" + Proof.SourcePassName + "', " + Proof.SourceLightModeTagName + "='" + Proof.SourceLightMode
                    + "'; source Shader [" + ShaderState(original) + "], private Shader [" + ShaderState(execution)
                    + "], source [" + MaterialState(source) + "], owner [" + MaterialState(owner.Source)
                    + "], original probe [" + MaterialState(originalProbe) + "], copy [" + MaterialState(copy)
                    + "], private probe [" + MaterialState(privateProbe) + "].");
            }
            ValidateOmissions(owner, source, originalProbe);
            RequireStaticCopy(copy);
        }

        private void ValidateOmissions(LoadedNativeAuthoredCameraMaterial owner, Material source, Material originalProbe)
        {
            var original = owner.OriginalShader;
            foreach (var omitted in Proof.OmittedPasses)
            {
                int pass = omitted.SourcePassIndex;
                if ((omitted.Kind != CameraAuxiliaryPassKind.ShadowCasting && omitted.Kind != CameraAuxiliaryPassKind.InertColor
                        && !(ExecutionPassCount > 1 && omitted.Kind == CameraAuxiliaryPassKind.AdditionalLights))
                    || !string.Equals(original.FindPassTagValue(0, pass, new ShaderTagId(omitted.LightModeTagName)).name,
                        omitted.LightMode, StringComparison.OrdinalIgnoreCase)
                    || source.GetPassName(pass) != originalProbe.GetPassName(pass)
                    || owner.Source.GetPassName(pass) != originalProbe.GetPassName(pass))
                    throw new NotSupportedException("An omitted camera pass does not resolve to its exact original native role.");
            }
        }

        private void ValidateFamilySelection(LoadedNativeAuthoredCameraMaterial owner, Material source,
            Material copy, Material originalProbe, Material privateProbe)
        {
            var original = owner.OriginalShader; var execution = owner.PrivateShader;
            int count = ExecutionPassCount, sourceCount = Proof.SourcePassCount;
            if (sourceCount != count + OmittedPasses.Count)
                throw new NotSupportedException("Incomplete ordered camera pass coverage.");
            if (!original || !original.isSupported || original.subshaderCount != 1 || original.GetPassCountInSubshader(0) != sourceCount
                || !execution || execution.subshaderCount != 1 || execution.GetPassCountInSubshader(0) != count
                || source.passCount != sourceCount || owner.Source.passCount != sourceCount || originalProbe.passCount != sourceCount
                || copy.passCount != count || privateProbe.passCount != count)
                throw new NotSupportedException("The ordered original-SPI camera family lost its complete native pass sequence.");
            for (int pass = 0; pass < count; pass++)
            {
                var role = Proof.PassAt(pass);
                var modeTag = new ShaderTagId(role.ModeTag);
                int ordinal = role.Proof.SourcePassIndex;
                string name = originalProbe.GetPassName(ordinal);
                if (role.Name.Length != 0 && name != role.Name
                    || original.FindPassTagValue(0, ordinal, modeTag).name != role.Mode
                    || execution.FindPassTagValue(0, pass, modeTag).name != role.Mode
                    || source.GetPassName(ordinal) != name || owner.Source.GetPassName(ordinal) != name
                    || privateProbe.GetPassName(pass) != name || copy.GetPassName(pass) != name
                    || !source.GetShaderPassEnabled(role.Mode) || !copy.GetShaderPassEnabled(role.Mode)
                    || !source.GetShaderPassEnabled(role.Name) || !copy.GetShaderPassEnabled(role.Name))
                    throw new NotSupportedException("An ordered original-SPI pass lost its authored ordinal, name, routing or enabled state.");
            }
            ValidateOmissions(owner, source, originalProbe);
            RequireStaticCopy(copy);
        }

        private static void RequireStaticCopy(Material copy)
        {
            if (copy.IsKeywordEnabled("INSTANCING_ON") || copy.IsKeywordEnabled("PROCEDURAL_INSTANCING_ON")
                || copy.IsKeywordEnabled("DOTS_INSTANCING_ON"))
                throw new NotSupportedException("Original-SPI static camera selected an object-instancing keyword on its owned execution copy.");
        }
    }
}
