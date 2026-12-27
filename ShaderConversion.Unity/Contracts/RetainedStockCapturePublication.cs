using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // The source slot stays on the original root. This separate receipt owns only
    // one view's publication on its private full-array helper, never a source swap.
    internal sealed class RetainedStockCapturePublication : INativeMeshInputReceipt, IPreparedRetainedCapturePublication
    {
        private readonly RetainedStockSourceRenderer source;
        private readonly RetainedStockCameraHelper helper;
        private readonly RetainedStockMaterialUse use;
        private readonly Material[] copies;
        private readonly int slot;
        private readonly int submeshCount, submesh, sourceQueue, executionQueue;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly int[] offsets, strides;
        private readonly LocalKeyword[] featureKeywords;
        private readonly bool[] featureStates;
        private string passName;
        private bool modeEnabled, nameEnabled;
        private PreparedNamedCaptureSlot owner;
        private Material copy;
        internal LoadedCurrentUrpForwardBundle Bundle => use.CaptureOwner.Bundle;
        internal MeshRenderer Renderer => helper?.MeshCopy;
        internal RetainedTextureAnimation Animation => source.Animation;
        internal bool IsSealed => copy;
        Renderer IPreparedRetainedCapturePublication.Renderer => Renderer;
        bool IPreparedRetainedCapturePublication.IsSealed => IsSealed;
        void IPreparedRetainedCapturePublication.Seal(Material material) => Seal(material);
        void IPreparedRetainedCapturePublication.ValidateCopy(Material material) => ValidateCopy(material);
        void IPreparedRetainedCapturePublication.ValidateLive(Material material) => ValidateLive(material);
        void IPreparedRetainedCapturePublication.ValidatePublishedNativeState() => ValidatePublishedNativeState();
        IReadOnlyDictionary<string, object> IPreparedRetainedCapturePublication.Diagnostics() => Diagnostics();
        internal RetainedStockCapturePublication(RetainedStockSourceRenderer source, RetainedStockCameraHelper helper,
            RetainedStockMaterialUse use, int slot, Material[] copies)
        {
            this.source = source; this.helper = helper; this.use = use; this.slot = slot; this.copies = copies;
            submeshCount = source.Mesh.subMeshCount; submesh = Math.Min(slot, submeshCount - 1);
            sourceQueue = use.Source.renderQueue;
            executionQueue = Math.Max(sourceQueue, RenderQueueRange.transparent.lowerBound);
            if (use.CaptureOwner == null || source.Materials.Length < source.Mesh.subMeshCount
                || slot < 0 || slot >= source.Materials.Length
                || source.Materials[slot] != use.Source || copies.Length != source.Materials.Length)
                throw new NotSupportedException("Prepared stock capture requires its complete exact source array and Material slot.");
            attributes = source.Mesh.GetVertexAttributes();
            offsets = attributes.Select(attribute => source.Mesh.GetVertexAttributeOffset(attribute.attribute)).ToArray();
            strides = Enumerable.Range(0, source.Mesh.vertexBufferCount).Select(source.Mesh.GetVertexBufferStride).ToArray();
            var states = use.CaptureSelection.Contracts[0].MaterialPassSelection.States
                .Where(pair => !use.Shader.IsOwnedCameraKeyword(pair.Key)).ToArray();
            featureKeywords = states.Select(pair => use.Shader.PrivateShader.keywordSpace.FindKeyword(pair.Key)).ToArray();
            featureStates = states.Select(pair => pair.Value).ToArray();
            if (featureKeywords.Any(keyword => !keyword.isValid))
                throw new NotSupportedException("Prepared stock capture lost a selected private feature declaration.");
        }
        internal static void RequireSource(OwnedRootShaderScope scope, MeshRenderer renderer, int slot, RetainedStockMaterialUse use,
            RetainedStockMeshProducer meshProducer, bool requireScene)
        {
            var source = new RetainedStockSourceRenderer(renderer, renderer.forceRenderingOff, 0, null, meshProducer, requireScene);
            var publication = new RetainedStockCapturePublication(source, null, use, slot, new Material[source.Materials.Length]);
            var selected = PreparedNamedCaptureSlot.BindRetainedView(scope, source, slot, use.CaptureSelection, publication);
            using (PreviewMonoShaderRuntime.PrepareNativeLayout(use.Source.shader, selected.Contracts[0])) { }
        }
        internal void Bind(PreparedNamedCaptureSlot selected)
        {
            if (owner != null || selected.Renderer != source.Source || selected.Slot != slot || selected.Source != use.Source
                || !ReferenceEquals(selected.Owner, use.CaptureOwner) || selected.Contract.Capture.TextureDimension != 2
                || !selected.Contract.UsesNativeUrpSceneColor || selected.Contract.RequiresSingleViewCamera
                || selected.Contract.RequiresNativeGlobalArrayProvider || selected.Contract.RequiresCurrentCameraArrayDepth
                || selected.Contract.LegacyParticleArrayDepth || selected.Contract.Tessellation != null
                || selected.Contract.TriangleGeometryStage)
                throw new NotSupportedException("Prepared stock capture has another geometry, resource or camera producer obligation.");
            owner = selected;
            NativeAuthoredCameraRole.RequireMesh(source.Mesh, selected.Contract, this);
        }
        internal void Seal(Material material)
        {
            if (copy || !material) throw new NotSupportedException("Seal the exact prepared stock capture copy once.");
            ValidateCopy(material); copy = material;
            passName = copy.GetPassName(0); nameEnabled = use.Source.GetShaderPassEnabled(passName);
            modeEnabled = use.Source.GetShaderPassEnabled(owner.Contract.LightMode);
            ValidateLive(copy);
        }
        internal void ValidateCopy(Material material)
        {
            if (owner == null || !material || material == use.Source || material.shader != use.Shader.PrivateShader
                || material.shader != owner.Owner.PrivateShader || copies[slot] != material
                || source.Mesh.subMeshCount != submeshCount || source.Materials[slot].renderQueue != sourceQueue
                || material.renderQueue != executionQueue || material.doubleSidedGI != use.Source.doubleSidedGI
                || material.globalIlluminationFlags != use.Source.globalIlluminationFlags
                || material.GetShaderPassEnabled(owner.NativeLightMode) != use.Source.GetShaderPassEnabled(owner.Contract.LightMode)
                || material.GetShaderPassEnabled(material.GetPassName(0)) != use.Source.GetShaderPassEnabled(material.GetPassName(0))
                || copy && copy != material || !Renderer || !source.Filter || source.Filter.sharedMesh != source.Mesh
                || Renderer.GetComponent<MeshFilter>()?.sharedMesh != source.Mesh || (Animation == null && Renderer.HasPropertyBlock())
                || Renderer.additionalVertexStreams || Renderer.enlightenVertexStream || Renderer.isPartOfStaticBatch
                || !Renderer.sharedMaterials.SequenceEqual(copies) || helper.IsRetired)
                throw new NotSupportedException("Prepared capture lost its distinct private helper, full publication array, original shared Mesh or exact Shader getter.");
            owner.Contract.PreparedCaptureOrdinaryDispatch?.ValidateCopy(owner.Contract, use.Source, material);
            source.Validate();
            source.ValidateNativeState(Renderer, source.MeshProducer == null ? (Bounds?)null : source.Source.localBounds);
            helper.ValidateWorldTransform();
        }
        internal void ValidateLive(Material material)
        {
            if (!copy || material != copy || !Renderer || !source.Source || !source.Mesh || !source.Filter || !use.Source
                || source.Filter.sharedMesh != source.Mesh || Renderer.GetComponent<MeshFilter>()?.sharedMesh != source.Mesh
                || source.Mesh.subMeshCount != submeshCount || use.Source.renderQueue != sourceQueue || material.renderQueue != executionQueue
                || !material || material.shader != owner.Owner.PrivateShader || material.enableInstancing
                || helper.IsRetired || !source.Source.forceRenderingOff
                || material.GetShaderPassEnabled(owner.NativeLightMode) != modeEnabled
                || use.Source.GetShaderPassEnabled(owner.Contract.LightMode) != modeEnabled
                || material.GetShaderPassEnabled(passName) != nameEnabled || use.Source.GetShaderPassEnabled(passName) != nameEnabled)
                throw new NotSupportedException("Prepared stock capture lost its live source/helper/Material publication.");
            owner.Contract.PreparedCaptureOrdinaryDispatch?.ValidateCopy(owner.Contract, use.Source, material);
            for (int index = 0; index < featureKeywords.Length; index++)
            {
                var keyword = featureKeywords[index];
                bool selected = keyword.isOverridable && Shader.IsKeywordEnabled(keyword.name) || material.IsKeywordEnabled(keyword);
                if (selected != featureStates[index])
                    throw new NotSupportedException("Prepared stock capture changed its cached effective private feature: " + keyword.name + ".");
            }
        }
        internal void ValidatePublishedNativeState() => ValidateCopy(copy);
        void INativeMeshInputReceipt.Validate(Mesh mesh, PreviewMonoShaderContract contract)
        {
            if (owner == null || mesh != source.Mesh || !ReferenceEquals(owner.Contract, contract)
                || contract.NativeVertexInputInheritance?.Matches(contract) != true || (Animation == null && source.Source.HasPropertyBlock()))
                throw new NotSupportedException("Prepared stock capture lost its exact source slot and certified vertex input ABI.");
            source.Validate(); use.Validate();
            if (!mesh.HasVertexAttribute(VertexAttribute.Position) || mesh.subMeshCount != submeshCount
                || !mesh.GetVertexAttributes().SequenceEqual(attributes) || mesh.vertexBufferCount != strides.Length)
                throw new NotSupportedException("Prepared stock capture changed its original native attribute schema.");
            for (int index = 0; index < attributes.Length; index++)
                if (mesh.GetVertexAttributeOffset(attributes[index].attribute) != offsets[index])
                    throw new NotSupportedException("Prepared stock capture changed an original attribute offset.");
            for (int index = 0; index < strides.Length; index++)
                if (mesh.GetVertexBufferStride(index) != strides[index])
                    throw new NotSupportedException("Prepared stock capture changed an original stream stride.");
        }
        bool INativeMeshInputReceipt.RetainsMissing(VertexAttribute attribute)
        {
            switch (attribute)
            {
                case VertexAttribute.Normal: case VertexAttribute.Tangent: case VertexAttribute.Color:
                case VertexAttribute.TexCoord0: case VertexAttribute.TexCoord1:
                case VertexAttribute.TexCoord2: case VertexAttribute.TexCoord3: return true;
                default: return false;
            }
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SourceRendererId"] = source.Source ? source.Source.GetInstanceID() : 0,
            ["PublishedRendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
            ["SourceMeshId"] = source.Mesh ? source.Mesh.GetInstanceID() : 0,
            ["MaterialSlot"] = slot, ["Submesh"] = submesh, ["CompleteMaterialCount"] = copies.Length,
            ["SourceMaterialId"] = use.Source ? use.Source.GetInstanceID() : 0, ["PrivateMaterialId"] = copy ? copy.GetInstanceID() : 0,
            ["SourceQueue"] = sourceQueue, ["PreparedExecutionQueue"] = executionQueue,
            ["SourceShaderSha256"] = use.Shader.PreparedShader.SourceShaderSha256,
            ["PreparedExecutionShaderSha256"] = use.Shader.PreparedShader.PrivateShaderSha256,
            ["PreparedProgramEnvelopeSha256"] = use.Shader.PreparedShader.ProgramEnvelopeSha256,
            ["AdditionalStockShaderProjection"] = false,
            ["PreparedCaptureOrdinaryDispatch"] = owner?.Contract.PreparedCaptureOrdinaryDispatch != null,
            ["OriginalInstancingCapability"] = use.Source && use.Source.enableInstancing,
            ["OriginalObjectInstancedExecutionAdmitted"] = false,
            ["SourceNativeVertexAttributes"] = (VertexAttributeDescriptor[])attributes.Clone(),
            ["InputAbi"] = owner?.Contract.NativeVertexInputInheritance?.Diagnostics("Exact prepared capture original-Mesh retained stock helper"),
            ["NumericInputValuesVerified"] = false,
            ["Policy"] = "Original source array stays unchanged; one view publishes its exact certified prepared Shader on a private full-array helper sharing the original native Mesh"
        };
    }
}
