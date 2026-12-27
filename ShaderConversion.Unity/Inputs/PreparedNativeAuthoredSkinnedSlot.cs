using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // This is a separate delivery authority, not a change to the sealed family's
    // native property-block capability. No renderer block or object bank is replaced.
    internal sealed class PreparedNativeAuthoredSkinnedSlot : INativeMeshInputReceipt
    {
        private readonly SkinnedMeshRenderer renderer;
        private readonly Mesh mesh;
        private readonly Material[] originals;
        private readonly Material source;
        private readonly PreviewMonoShaderContract contract;
        private readonly int slot, submeshes, vertices, blendShapes;
        private readonly uint[] indexCounts;
        private readonly List<Material> currentMaterials;
        private Material copy;
        private bool copyBound;

        internal PreparedNativeAuthoredSkinnedSlot(SkinnedMeshRenderer renderer, Mesh mesh, Material[] originals,
            int slot, Material source, PreviewMonoShaderContract contract)
        {
            if (!renderer || !mesh || originals == null || slot < 0 || slot >= originals.Length || originals[slot] != source
                || !PreviewMonoBindings.CanUsePreparedNativeAuthoredSkinnedGroupsLayout(contract))
                throw new NotSupportedException("Native-authored skinned groups require an exact original renderer, complete Material array, source slot and sealed native-prefix family.");
            this.renderer = renderer; this.mesh = mesh; this.originals = originals;
            this.slot = slot; this.source = source; this.contract = contract;
            submeshes = mesh.subMeshCount; vertices = mesh.vertexCount; blendShapes = mesh.blendShapeCount;
            indexCounts = Enumerable.Range(0, submeshes).Select(submesh => mesh.GetIndexCount(submesh)).ToArray();
            currentMaterials = new List<Material>(originals.Length);
            ValidateSource(source, contract);
        }

        internal void ValidateSource(Material actualSource, PreviewMonoShaderContract actualContract)
        {
            if (actualSource != source || !ReferenceEquals(actualContract, contract)
                || !PreviewMonoBindings.CanUsePreparedNativeAuthoredSkinnedGroupsLayout(contract))
                throw new NotSupportedException("The native-authored skinned slot lost its exact sealed Material/group/prefix authority.");
            PreviewMonoShaderRegistration.ValidateSkinnedProfile(renderer, mesh);
            if (mesh.subMeshCount != submeshes || mesh.vertexCount != vertices || mesh.blendShapeCount != blendShapes
                || originals.Length < submeshes)
                throw new NotSupportedException("The original native skinned mesh or complete slot/submesh shape changed; re-establish its owner.");
            for (int submesh = 0; submesh < submeshes; submesh++)
                if (mesh.GetIndexCount(submesh) != indexCounts[submesh])
                    throw new NotSupportedException("The original native skinned submesh index count changed; re-establish its owner.");
            currentMaterials.Clear(); renderer.GetSharedMaterials(currentMaterials);
            if (currentMaterials.Count != originals.Length)
                throw new NotSupportedException("The original native skinned Material array length changed.");
            for (int index = 0; index < originals.Length; index++)
                if (currentMaterials[index] != originals[index])
                    throw new NotSupportedException("An original native skinned Material slot changed; no source array is replaced.");
            contract.NativeAuthoredCamera.Validate(contract, source);
            foreach (var field in contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields)
                if (source.HasProperty(field.Name))
                    throw new NotSupportedException("An authored skinned Material property cannot replace the native object prefix: " + field.Name + ".");
            RequireNativeObjectBank(source);
            RequireNativeObjectBank(contract.NativeMaterialColorCopy?.Original);
        }

        internal void BindCopy(Material value)
        {
            if (copyBound || !value || value == source)
                throw new NotSupportedException("The native-authored skinned slot requires one distinct owned submission Material.");
            copy = value; copyBound = true;
            ValidateCopy();
        }

        internal void ValidateCopy()
        {
            // Source groups are checked once before the binding allocates its copy.
            if (!copyBound) return;
            if (!copy || copy.shader != contract.NativeAuthoredCamera.SubmissionShader || copy.enableInstancing)
                throw new NotSupportedException("The native-authored skinned submission lost its exact non-instanced Material/Shader owner.");
            RequireNativeObjectBank(copy);
        }

        internal void ValidateSubmission(Renderer actualRenderer, int actualSlot)
        {
            if (actualRenderer != renderer || actualSlot != slot || !copyBound || !renderer || !renderer.forceRenderingOff)
                throw new NotSupportedException("The native-authored skinned binding requires its exact suppressed renderer and original Material slot.");
            ValidateSource(source, contract);
            ValidateCopy();
        }

        void INativeMeshInputReceipt.Validate(Mesh actualMesh, PreviewMonoShaderContract selected) => ValidateNativeInputs(actualMesh, selected);

        private void ValidateNativeInputs(Mesh actualMesh, PreviewMonoShaderContract selected)
        {
            if (actualMesh != mesh || !ReferenceEquals(selected, contract) || !renderer || renderer.sharedMesh != mesh
                || contract.NativeVertexInputInheritance?.Matches(contract) != true
                || !PreviewMonoBindings.CanUsePreparedNativeAuthoredSkinnedGroupsLayout(contract))
                throw new NotSupportedException("Prepared native-authored skinned mesh inputs lost their exact original renderer, shared mesh, selected contract or vertex input ABI proof.");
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

        private static void RequireNativeObjectBank(Material material)
        {
            if (ReferenceEquals(material, null)) return;
            if (!material || !material.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Native-authored skinned groups require engine-owned UnityPerDraw without source, tint-original or submission constant-buffer overrides.");
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0,
            ["MeshId"] = mesh ? mesh.GetInstanceID() : 0,
            ["OriginalMaterialSlot"] = slot, ["OriginalSubmesh"] = Math.Min(slot, submeshes - 1),
            ["OriginalMaterialSlotCount"] = originals.Length, ["OriginalSubmeshCount"] = submeshes,
            ["OriginalVertexCount"] = vertices, ["OriginalBlendShapeCount"] = blendShapes,
            ["SourceMaterialId"] = source ? source.GetInstanceID() : 0,
            ["SubmissionMaterialId"] = copy ? copy.GetInstanceID() : 0,
            ["NativePropertyBlockCapabilityRetained"] = contract.NativeRendererPropertyBlocks,
            ["UnityPerDrawBytes"] = contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Bytes,
            ["NativeSkinned176ReadProofMatches"] = contract.NativeSkinned176ReadProof?.Matches(contract) == true,
            ["NativeMaterialGroups"] = contract.NativeAuthoredMaterialGroups,
            ["RendererPropertyBlocksReplaced"] = false, ["ObjectBufferPrivatelyReplaced"] = false,
            ["OriginalGeometryBakedOrCloned"] = false,
            ["InputAbi"] = contract.NativeVertexInputInheritance?.Diagnostics("Prepared native-authored skinned DrawRenderer input recipe"),
            ["MissingInputPolicy"] = "Original renderer, shared Mesh, bones, weights and complete Material array retained; absent non-Position attributes remain native-owned without supplied values or streams",
            ["NativeGpuDeliveryVerified"] = false
        };
    }
}
