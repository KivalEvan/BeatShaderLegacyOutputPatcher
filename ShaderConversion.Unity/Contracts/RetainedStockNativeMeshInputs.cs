using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal interface INativeMeshInputReceipt
    {
        void Validate(Mesh actualMesh, PreviewMonoShaderContract selected);
        bool RetainsMissing(VertexAttribute attribute);
    }

    // This stock receipt owns no input values and makes no DrawRenderer claim.
    // Native stock helpers retain the exact source Mesh and its certified vertex ABI.
    internal sealed class RetainedStockNativeMeshInputs : INativeMeshInputReceipt
    {
        private readonly OwnedRootShaderScope scope;
        private readonly bool requireScene;
        private readonly MeshRenderer renderer;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly RetainedStockMeshProducer producer;
        private readonly int generation;
        private readonly Material[] materials;
        private readonly RetainedStockMaterialUse use;
        private readonly PreviewMonoShaderContract contract;
        private readonly NativeAuthoredCameraProfile owner;
        private readonly PreviewNativeVertexInputProof inputProof;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly int[] offsets, strides;
        private readonly int slot, submesh, submeshCount;
        private readonly RetainedStockSourceRenderer retainedSource;
        private readonly RetainedStockCameraHelper helper;
        private readonly MeshFilter helperFilter;
        private readonly Material[] privateMaterials;
        private readonly List<Material> currentMaterials = new List<Material>();

        internal RetainedStockNativeMeshInputs(OwnedRootShaderScope scope, MeshRenderer renderer, Material[] materials,
            int slot, RetainedStockMaterialUse use, bool requireScene = true, RetainedStockMeshProducer producer = null)
        {
            this.requireScene = requireScene;
            this.producer = producer; generation = producer?.Generation ?? 0;
            RetainedStockSourceRenderer.RequireSupported(renderer, producer, requireScene);
            this.scope = scope; this.renderer = renderer; filter = renderer.GetComponent<MeshFilter>(); mesh = filter.sharedMesh;
            this.materials = (Material[])materials.Clone(); this.slot = slot; this.use = use;
            contract = use.NativeContract; owner = contract?.NativeAuthoredCamera; inputProof = contract?.NativeVertexInputInheritance;
            submeshCount = mesh.subMeshCount; submesh = Math.Min(slot, submeshCount - 1);
            attributes = mesh.GetVertexAttributes();
            offsets = attributes.Select(attribute => mesh.GetVertexAttributeOffset(attribute.attribute)).ToArray();
            strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
        }

        private RetainedStockNativeMeshInputs(RetainedStockNativeMeshInputs source, RetainedStockSourceRenderer retainedSource,
            RetainedStockCameraHelper helper, MeshFilter helperFilter, Material[] privateMaterials)
        {
            producer = source.producer; generation = source.generation;
            scope = source.scope; requireScene = source.requireScene; renderer = source.renderer; filter = source.filter; mesh = source.mesh;
            materials = source.materials; slot = source.slot; submesh = source.submesh; submeshCount = source.submeshCount;
            use = source.use; contract = source.contract; owner = source.owner; inputProof = source.inputProof;
            attributes = source.attributes; offsets = source.offsets; strides = source.strides;
            this.retainedSource = retainedSource; this.helper = helper; this.helperFilter = helperFilter;
            this.privateMaterials = privateMaterials;
        }

        internal RetainedStockNativeMeshInputs ForHelper(RetainedStockSourceRenderer source, RetainedStockCameraHelper selected,
            MeshFilter selectedFilter, Material[] copies)
        {
            if (!requireScene || helper != null || source == null || selected == null || !selectedFilter || copies == null)
                throw new NotSupportedException("Retained stock native inputs bind each private camera helper from its exact source receipt.");
            return new RetainedStockNativeMeshInputs(this, source, selected, selectedFilter, copies);
        }

        void INativeMeshInputReceipt.Validate(Mesh actualMesh, PreviewMonoShaderContract selected)
        {
            var projection = use.Shader.PreparedShader;
            if (scope == null || !scope.Root || !renderer || renderer.GetType() != typeof(MeshRenderer)
                || !scope.Renderers.Contains(renderer) || renderer.transform != scope.Root.transform && !renderer.transform.IsChildOf(scope.Root.transform)
                || !filter || renderer.GetComponent<MeshFilter>() != filter || !mesh || actualMesh != mesh || filter.sharedMesh != mesh
                || mesh.subMeshCount != submeshCount || materials.Length < submeshCount || slot < 0 || slot >= materials.Length
                || submesh < 0 || submesh != Math.Min(slot, submeshCount - 1) || materials[slot] != use.Source
                || !ReferenceEquals(selected, contract) || !ReferenceEquals(use.NativeContract, contract) || owner == null
                || !ReferenceEquals(contract.NativeAuthoredCamera, owner) || !contract.NativeRendererPropertyBlocks
                || contract.MaterialPassSelection?.Source != use.Source || !use.Source || use.Source.enableInstancing
                || contract.Capture != null || contract.CurrentMonoLineDepth != null || owner.MonoCameraRole != null
                || projection.Role != RetainedStockCameraShaderRole.NativeAuthoredSoleCamera || projection.NativeRole == null
                || !ReferenceEquals(projection.NativeRole.Report, contract.Report) || !ReferenceEquals(use.Shader.Report, contract.Report)
                || !scope.Mapping.TryGetValue(use.Shader.OriginalShader, out var report) || !ReferenceEquals(report, contract.Report)
                || projection.NativeRole.SourceShaderSha256 != projection.SourceShaderSha256
                || inputProof == null || !ReferenceEquals(contract.NativeVertexInputInheritance, inputProof) || !inputProof.Matches(contract))
                throw new NotSupportedException("Retained stock native inputs lost their exact source renderer, Mesh, Material slot, sole camera proof or selected vertex ABI.");
            RetainedStockSourceRenderer.RequireSupported(renderer, producer, requireScene);
            // A producer can rewrite vertex values and counts, never replace the
            // initialized layout, generation or Mesh beneath an admitted helper.
            if (producer != null && (producer.Generation != generation || producer.SourceMesh != mesh))
                throw new NotSupportedException("The source mesh producer changed its initialized generation.");
            use.Validate();
            renderer.GetSharedMaterials(currentMaterials);
            if (!currentMaterials.SequenceEqual(materials))
                throw new NotSupportedException("Retained stock native inputs changed their complete original Material array.");
            if (!mesh.HasVertexAttribute(VertexAttribute.Position) || mesh.vertexAttributeCount != attributes.Length
                || mesh.vertexBufferCount != strides.Length)
                throw new NotSupportedException("Retained stock native inputs changed their original Position or immutable native attribute schema.");
            for (int index = 0; index < attributes.Length; index++)
                if (!mesh.GetVertexAttribute(index).Equals(attributes[index])
                    || mesh.GetVertexAttributeOffset(attributes[index].attribute) != offsets[index])
                    throw new NotSupportedException("Retained stock native inputs changed an original native attribute offset.");
            for (int index = 0; index < strides.Length; index++)
                if (mesh.GetVertexBufferStride(index) != strides[index])
                    throw new NotSupportedException("Retained stock native inputs changed an original native stream stride.");
            if (helper == null) return;
            var privateRenderer = helper.MeshCopy;
            if (!ReferenceEquals(helper.Source, retainedSource) || retainedSource.Source != renderer || retainedSource.Filter != filter
                || retainedSource.Mesh != mesh || !ReferenceEquals(retainedSource.MeshProducer, producer) || !retainedSource.Materials.SequenceEqual(materials)
                || helper.IsRetired || !privateRenderer || !helperFilter || privateRenderer.GetComponent<MeshFilter>() != helperFilter
                || helperFilter.sharedMesh != mesh || privateRenderer.additionalVertexStreams || privateRenderer.enlightenVertexStream
                || privateRenderer.HasPropertyBlock() || privateRenderer.isPartOfStaticBatch || privateRenderer.gameObject.isStatic
                || privateRenderer.staticShadowCaster || privateRenderer.LODGroup || privateMaterials == null
                || privateMaterials.Length != materials.Length || !privateMaterials[slot] || privateMaterials[slot] == use.Source
                || privateMaterials[slot].shader != use.Shader.PrivateShader || privateMaterials[slot].enableInstancing)
                throw new NotSupportedException("Retained stock native inputs lost their exact private camera helper, unchanged shared Mesh or private Material slot.");
            privateRenderer.GetSharedMaterials(currentMaterials);
            if (!currentMaterials.SequenceEqual(privateMaterials))
                throw new NotSupportedException("Retained stock native inputs changed their complete private camera Material array.");
        }

        bool INativeMeshInputReceipt.RetainsMissing(VertexAttribute attribute)
        {
            switch (attribute)
            {
                case VertexAttribute.Normal: case VertexAttribute.Tangent: case VertexAttribute.Color:
                case VertexAttribute.TexCoord0: case VertexAttribute.TexCoord1:
                case VertexAttribute.TexCoord2: case VertexAttribute.TexCoord3:
                    return true;
                default: return false;
            }
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["MeshId"] = mesh ? mesh.GetInstanceID() : 0,
            ["MaterialSlot"] = slot, ["Submesh"] = submesh,
            ["SourceMaterialId"] = use.Source ? use.Source.GetInstanceID() : 0,
            ["HelperRendererId"] = helper != null && helper.Renderer ? helper.Renderer.GetInstanceID() : 0,
            ["PrivateMaterialId"] = privateMaterials != null && privateMaterials[slot] ? privateMaterials[slot].GetInstanceID() : 0,
            ["SourceShaderSha256"] = use.Shader.PreparedShader.SourceShaderSha256,
            ["SourceNativeVertexAttributes"] = (VertexAttributeDescriptor[])attributes.Clone(),
            ["InputAbi"] = inputProof.Diagnostics("Exact retained stock original-Mesh native input recipe"),
            ["NumericInputValuesVerified"] = false, ["AuthoredMeshOriginVerified"] = false,
            ["Policy"] = "Native stock uses the unchanged original shared Mesh; absent non-Position attributes remain native-owned without supplied values or streams"
        };
    }
}
