using System;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal enum PreparedCaptureDispatchRole { RetainedStockUrp, OriginalSpiPaired }

    // Preserve source capability while selecting a separately proved static execution role.
    internal sealed class PreparedCaptureOrdinaryDispatch
    {
        private static readonly string[] ObjectKeywords = { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" };
        private readonly LoadedNamedCaptureMaterial owner;
        private readonly Material source, original;
        private readonly bool sourceInstancing, originalInstancing;
        private readonly PreparedCaptureDispatchRole role;
        private readonly OriginalSpiCaptureCameraAliasProof originalSpi;
        private PreviewMaterialPassSelection selection;
        private int[] vertices, pixels;
        internal PreparedCaptureOrdinaryDispatch(LoadedNamedCaptureMaterial owner, Material source,
            NamedCaptureMaterialColorAssociation association, PreparedCaptureDispatchRole role)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            this.role = role;
            this.source = source; original = association?.ColorCopy.Original ?? source;
            owner.Validate(); association?.Validate();
            if (!source || !original || !source.enableInstancing || !original.enableInstancing
                || (association == null ? source != owner.Source : !ReferenceEquals(association.Owner, owner) || association.Copy != source)
                || !owner.Prepared.Shader.Capture.Named)
                throw new NotSupportedException("Source-enabled capture dispatch requires its exact private camera proof and original/caller-copy Material owner.");
            if (role == PreparedCaptureDispatchRole.RetainedStockUrp)
            {
                QualifyCameraProof(owner.Prepared.Shader);
                if (owner.Prepared.Shader.SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture
                    || owner.Prepared.Shader.Capture.TextureDimension != 2)
                    throw new NotSupportedException("Retained-stock source-enabled capture requires its exact URP Texture2D role.");
            }
            else if (role == PreparedCaptureDispatchRole.OriginalSpiPaired)
            {
                originalSpi = QualifyOriginalSpiRole(owner.Prepared.Shader);
            }
            else throw new ArgumentOutOfRangeException(nameof(role));
            sourceInstancing = source.enableInstancing; originalInstancing = original.enableInstancing;
            ValidateSource();
        }
        private static CurrentNamedCaptureCameraProof QualifyCameraProof(PreparedNamedCaptureShader shader)
        {
            var proof = shader.CurrentCameraClosure?.Proof;
            if (proof == null || !ReferenceEquals(proof.Report, shader.Report)
                || proof.SourceShaderSha256 != shader.SourceShaderSha256 || proof.PrivateShaderSha256 != shader.PrivateShaderSha256)
                throw new NotSupportedException("Source-enabled capture lost its exact source/private current-camera proof.");
            return proof;
        }
        internal static OriginalSpiCaptureCameraAliasProof QualifyOriginalSpiRole(PreparedNamedCaptureShader shader)
        {
            var proof = QualifyCameraProof(shader);
            var original = shader.OriginalSpiCamera;
            if (original == null || !ReferenceEquals(proof.OriginalSpiSource, original)
                || !ReferenceEquals(original.Report, shader.Report) || original.SourceShaderSha256 != shader.SourceShaderSha256)
                throw new NotSupportedException("Original-SPI capture lost its exact source/current-camera association.");
            if (!shader.Capture.Named || original.RequiresSingleViewCamera || original.CaptureTextureDimension != 5
                || original.CaptureTextureName != shader.Capture.TextureName || original.CaptureTextureDimension != shader.Capture.TextureDimension)
                throw new NotSupportedException("Original-SPI source-enabled capture requires its exact named paired-array dimension and identity.");
            return original;
        }
        internal void QualifySelection(PreviewMonoShaderContract contract)
        {
            if (role != PreparedCaptureDispatchRole.OriginalSpiPaired) return;
            if (selection != null)
            {
                if (!OwnsSelection(contract))
                    throw new NotSupportedException("Original-SPI capture dispatch cannot change its selected static cohort.");
                return;
            }
            QualifyOriginalSpiSelection(originalSpi, contract.CaptureVertexPrograms, contract.CapturePixelPrograms);
            selection = contract.MaterialPassSelection; vertices = contract.CaptureVertexPrograms; pixels = contract.CapturePixelPrograms;
        }
        internal static void QualifyOriginalSpiSelection(OriginalSpiCaptureCameraAliasProof proof, int[] vertices, int[] pixels)
        {
            if (proof == null || vertices == null || pixels == null || vertices.Length == 0 || pixels.Length == 0
                || vertices.Distinct().Count() != vertices.Length || pixels.Distinct().Count() != pixels.Length)
                throw new NotSupportedException("Original-SPI capture requires complete distinct selected vertex/fragment occurrences.");
            var selectedVertices = proof.SelectedOccurrences.Where(item => item.Stage == 1 && vertices.Contains(item.ProgramIndex)).ToArray();
            var selectedPixels = proof.SelectedOccurrences.Where(item => item.Stage == 0 && pixels.Contains(item.ProgramIndex)).ToArray();
            if (selectedVertices.Length != vertices.Length || selectedPixels.Length != pixels.Length
                || !selectedVertices.Select(item => item.Tier).Distinct().OrderBy(tier => tier)
                    .SequenceEqual(selectedPixels.Select(item => item.Tier).Distinct().OrderBy(tier => tier)))
                throw new NotSupportedException("Original-SPI capture selected stages lack exact same-tier source occurrences.");
            int pairs = 0;
            foreach (var vertex in selectedVertices)
                foreach (var pixel in selectedPixels.Where(item => item.Tier == vertex.Tier))
                {
                    if (++pairs > proof.LinkedPairs)
                        throw new NotSupportedException("Original-SPI capture exceeds its complete source-linked pair domain.");
                    proof.ValidateSelection(new[] { vertex.ProgramIndex, pixel.ProgramIndex });
                }
        }
        private bool OwnsSelection(PreviewMonoShaderContract contract)
            => selection != null && ReferenceEquals(contract.MaterialPassSelection, selection)
                && ReferenceEquals(contract.CaptureVertexPrograms, vertices) && ReferenceEquals(contract.CapturePixelPrograms, pixels);
        internal bool Owns(PreviewMonoShaderContract contract, Material actualSource, Material actualOriginal)
            => contract != null && ReferenceEquals(contract.Report, owner.Prepared.Report)
                && actualSource == source && actualOriginal == original
                && contract.PassIndex == 0 && contract.PrimaryPassCount == contract.Capture?.DerivativePassCount && contract.HasNonInstancedViewer
                && contract.Capture != null && contract.Capture.SourceCapturePass == 0 && contract.Capture.SourceOrdinaryPass == 1
                && contract.Capture.DerivativeOrdinaryPass == 0
                && contract.Capture.TextureName == owner.Prepared.Shader.Capture.TextureName
                && (role == PreparedCaptureDispatchRole.RetainedStockUrp ? contract.Capture.TextureDimension == 2
                    : contract.Capture.TextureDimension == 5 && OwnsSelection(contract))
                && contract.NativeRendererPropertyBlocks && !contract.RetainsOriginalInstancingCapability
                && contract.MaterialPassSelection?.Source == source
                && contract.MaterialPassSelection.States.Where(pair => ObjectKeywords.Contains(pair.Key)).All(pair => !pair.Value)
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing || buffer.Name == "UnityDrawCallInfo"
                    || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal));
        internal void Validate(PreviewMonoShaderContract contract)
        {
            if (!ReferenceEquals(contract.PreparedCaptureOrdinaryDispatch, this) || !Owns(contract, source, original))
                throw new NotSupportedException("Prepared ordinary capture dispatch lost its exact selected non-object-instanced source cohort.");
            ValidateSource();
        }
        internal void ValidateSource()
        {
            if (!source || !original || source.shader != owner.OriginalShader || original.shader != owner.OriginalShader
                || source.enableInstancing != sourceInstancing || original.enableInstancing != originalInstancing)
                throw new NotSupportedException("Prepared ordinary capture dispatch lost its original instancing capability or source lifetime; re-register the changed source.");
            foreach (string keyword in ObjectKeywords)
                if (Shader.IsKeywordEnabled(keyword) || source.IsKeywordEnabled(keyword)
                    || original != source && original.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("Prepared ordinary capture dispatch cannot select an original object-instancing keyword: " + keyword + ".");
        }
        internal bool SupportsBinding(PreviewMonoShaderContract contract)
        {
            var slot = contract.PreparedNamedCaptureSlot;
            return ReferenceEquals(contract.PreparedCaptureOrdinaryDispatch, this)
                && ReferenceEquals(contract.PreparedNamedCaptureMaterial, owner) && slot != null && ReferenceEquals(slot.Owner, owner)
                && (role == PreparedCaptureDispatchRole.RetainedStockUrp ? slot.RetainedPublication != null
                    : slot.RetainedPublication == null && (slot.Renderer is MeshRenderer || slot.ParticleBody != null));
        }
        internal void ValidateCopy(PreviewMonoShaderContract contract, Material actualSource, Material copy)
        {
            ValidateSource();
            if (!ReferenceEquals(contract.PreparedCaptureOrdinaryDispatch, this) || actualSource != source
                || !SupportsBinding(contract)
                || !copy || copy == source || copy.shader != owner.PrivateShader || copy.enableInstancing
                || !copy.IsKeywordEnabled(SupportContract.Keyword))
                throw new NotSupportedException("Prepared ordinary capture dispatch needs its exact qualified slot and non-object-instanced private Material.");
            foreach (string keyword in ObjectKeywords)
                if (copy.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("The private prepared capture Material enabled an original object-instancing selector: " + keyword + ".");
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreparedCaptureOrdinaryDispatch PreparedCaptureOrdinaryDispatch;
    }
}
