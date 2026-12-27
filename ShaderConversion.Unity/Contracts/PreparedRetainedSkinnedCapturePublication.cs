using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // The existing array owner keeps native deformation and publishes every slot.
    // This receipt owns only one capture Material's per-view inputs and native ABI.
    internal sealed class PreparedRetainedSkinnedCapturePublication : IPreparedRetainedCapturePublication, INativeMeshInputReceipt
    {
        private readonly RetainedStockSkinnedPlan plan;
        private readonly RetainedStockSkinnedArray array;
        private readonly RetainedStockSkinnedArray.ViewUse view;
        private readonly PreparedRetainedSkinnedInputs input;
        private readonly int slot, submeshCount;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly int[] offsets, strides;
        private readonly LocalKeyword[] features;
        private readonly bool[] featureStates;
        private PreparedNamedCaptureSlot owner;
        private Material copy;
        private string passName;
        private bool modeEnabled, nameEnabled;
        internal LoadedCurrentUrpForwardBundle Bundle => input.Use.CaptureOwner.Bundle;
        public Renderer Renderer => plan.Renderer;
        public bool IsSealed => copy;

        internal PreparedRetainedSkinnedCapturePublication(RetainedStockSkinnedPlan plan, int slot,
            RetainedStockSkinnedArray array = null, RetainedStockSkinnedArray.ViewUse view = null)
        {
            this.plan = plan ?? throw new ArgumentNullException(nameof(plan)); this.slot = slot;
            this.array = array; this.view = view;
            if (!plan.Renderer || plan.Renderer.GetType() != typeof(SkinnedMeshRenderer) || slot < 0 || slot >= plan.Materials.Length
                || plan.Inputs[slot]?.Capture == null || (array == null) != (view == null))
                throw new NotSupportedException("Prepared skinned capture needs its exact original complete-array slot and per-view owner.");
            input = plan.Inputs[slot]; submeshCount = plan.Mesh.subMeshCount;
            attributes = plan.Mesh.GetVertexAttributes();
            offsets = attributes.Select(attribute => plan.Mesh.GetVertexAttributeOffset(attribute.attribute)).ToArray();
            strides = Enumerable.Range(0, plan.Mesh.vertexBufferCount).Select(plan.Mesh.GetVertexBufferStride).ToArray();
            var states = input.Capture.Contracts[0].MaterialPassSelection.States
                .Where(pair => !input.Use.Shader.IsOwnedCameraKeyword(pair.Key)).ToArray();
            features = states.Select(pair => input.Use.Shader.PrivateShader.keywordSpace.FindKeyword(pair.Key)).ToArray();
            featureStates = states.Select(pair => pair.Value).ToArray();
            if (features.Any(keyword => !keyword.isValid))
                throw new NotSupportedException("Prepared skinned capture lost an exact selected feature declaration.");
        }

        internal static void RequireSource(RetainedStockSkinnedPlan plan, int slot)
        {
            var publication = new PreparedRetainedSkinnedCapturePublication(plan, slot);
            var selected = PreparedNamedCaptureSlot.BindRetainedSkinnedView(plan.Scope, plan, slot,
                plan.Inputs[slot].Capture, publication);
            using (PreviewMonoShaderRuntime.PrepareNativeLayout(plan.Materials[slot].shader, selected.Contracts[0])) { }
        }
        internal void Bind(PreparedNamedCaptureSlot selected)
        {
            if (owner != null || selected.Renderer != plan.Renderer || selected.Slot != slot || selected.Source != plan.Materials[slot]
                || !ReferenceEquals(selected.Owner, input.Use.CaptureOwner)
                || !PreviewMonoBindings.CanUsePreparedCaptureSkinnedSourceLayout(selected.Contract))
                throw new NotSupportedException("Prepared skinned capture lost its exact source/private/slot and native matrix-input proof.");
            owner = selected;
            NativeAuthoredCameraRole.RequireMesh(plan.Mesh, owner.Contract, this);
        }
        internal void ValidateSource(PreviewMonoShaderContract contract)
        {
            if (!plan.Scope.Root || !plan.Renderer || !plan.Mesh || plan.Renderer.sharedMesh != plan.Mesh
                || !ReferenceEquals(contract.PreparedNamedCaptureSlot?.RetainedPublication, this)
                || contract.PreparedNamedCaptureSlot.Renderer != plan.Renderer || contract.PreparedNamedCaptureSlot.Slot != slot
                || contract.PreparedNamedCaptureSlot.Source != plan.Materials[slot])
                throw new NotSupportedException("Prepared skinned capture lost its original renderer, Mesh or complete-array source slot.");
            if (array != null) array.RequireCaptureSource(view, slot, copy, false);
            else if (!plan.Renderer.sharedMaterials.SequenceEqual(plan.Materials))
                throw new NotSupportedException("Prepared skinned capture planning changed its original complete Material array.");
            if (contract.PreparedNamedCaptureSlot.Validation.RequiresStructuralValidation)
            {
                PreviewMonoShaderRegistration.ValidateSkinnedProfile(plan.Renderer, plan.Mesh);
                if (slot >= submeshCount && plan.Renderer.HasPropertyBlock())
                    throw new NotSupportedException("A skinned capture overlay cannot independently select an original slot property block.");
                ValidateMesh(plan.Mesh, contract);
            }
        }
        public void Seal(Material material)
        {
            if (copy || array == null || !material) throw new NotSupportedException("Seal one exact per-view skinned capture Material once.");
            ValidateCopy(material); copy = material;
            passName = material.GetPassName(0); nameEnabled = input.Use.Source.GetShaderPassEnabled(passName);
            modeEnabled = input.Use.Source.GetShaderPassEnabled(owner.Contract.LightMode);
            ValidateLive(material);
        }
        public void ValidateCopy(Material material)
        {
            if (owner == null || array == null || !material || material == input.Use.Source || material.shader != owner.Owner.PrivateShader
                || view.Copies[slot] != material || material.renderQueue != input.ExecutionQueue
                || material.doubleSidedGI != input.Use.Source.doubleSidedGI
                || material.globalIlluminationFlags != input.Use.Source.globalIlluminationFlags
                || material.GetShaderPassEnabled(owner.NativeLightMode) != input.Use.Source.GetShaderPassEnabled(owner.Contract.LightMode)
                || material.GetShaderPassEnabled(material.GetPassName(0)) != input.Use.Source.GetShaderPassEnabled(material.GetPassName(0))
                || copy && copy != material)
                throw new NotSupportedException("Prepared skinned capture lost its exact per-view private Material and source pass state.");
            ValidateSource(owner.Contract);
        }
        public void ValidateLive(Material material)
        {
            if (!copy || material != copy || !Renderer || !input.Use.Source || material.shader != owner.Owner.PrivateShader
                || material.enableInstancing || material.renderQueue != input.ExecutionQueue
                || material.GetShaderPassEnabled(owner.NativeLightMode) != modeEnabled
                || input.Use.Source.GetShaderPassEnabled(owner.Contract.LightMode) != modeEnabled
                || material.GetShaderPassEnabled(passName) != nameEnabled || input.Use.Source.GetShaderPassEnabled(passName) != nameEnabled)
                throw new NotSupportedException("Prepared skinned capture lost its live per-view Material, queue or enabled-pass state.");
            array.RequireCaptureSource(view, slot, copy, false);
            input.Use.ValidateLiveNativeSelection();
            for (int index = 0; index < features.Length; index++)
            {
                var keyword = features[index];
                bool selected = keyword.isOverridable && Shader.IsKeywordEnabled(keyword.name) || material.IsKeywordEnabled(keyword);
                if (selected != featureStates[index])
                    throw new NotSupportedException("Prepared skinned capture changed its cached effective feature: " + keyword.name + ".");
            }
        }
        internal void RequireActiveCamera(Camera camera)
        {
            if (array == null || view.View.Camera != camera) throw new NotSupportedException("Skinned capture cannot borrow another view's camera inputs.");
            array.RequireCaptureSource(view, slot, copy, true);
        }
        public void ValidatePublishedNativeState() => ValidateCopy(copy);
        public IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SourceRendererId"] = plan.Renderer ? plan.Renderer.GetInstanceID() : 0,
            ["PublishedRendererId"] = plan.Renderer ? plan.Renderer.GetInstanceID() : 0,
            ["SourceMeshId"] = plan.Mesh ? plan.Mesh.GetInstanceID() : 0,
            ["ViewCameraId"] = view != null && view.View.Camera ? view.View.Camera.GetInstanceID() : 0,
            ["MaterialSlot"] = slot, ["CompleteMaterialCount"] = plan.Materials.Length,
            ["SourceMaterialId"] = input.Use.Source ? input.Use.Source.GetInstanceID() : 0,
            ["PrivateMaterialId"] = copy ? copy.GetInstanceID() : 0,
            ["SerializedFile"] = input.Use.Shader.Report.SerializedFile,
            ["ShaderPathId"] = input.Use.Shader.Report.ShaderPathId,
            ["SourceQueue"] = input.Use.Source ? input.Use.Source.renderQueue : -1,
            ["PreparedExecutionQueue"] = input.ExecutionQueue,
            ["OriginalSkinnedDeformationOwnerRetained"] = true,
            ["OriginalGeometryBakedOrCloned"] = false, ["GpuDeformationQualified"] = false,
            ["RuntimeAdmissionAllowed"] = false,
            ["InputAbi"] = owner?.Contract.NativeVertexInputInheritance?.Diagnostics("Exact prepared capture original native skinned array")
        };
        private void ValidateMesh(Mesh mesh, PreviewMonoShaderContract contract)
        {
            if (mesh != plan.Mesh || contract.NativeVertexInputInheritance?.Matches(contract) != true
                || !PreviewMonoBindings.CanUsePreparedCaptureSkinnedSourceLayout(contract)
                || mesh.subMeshCount != submeshCount || !mesh.GetVertexAttributes().SequenceEqual(attributes)
                || mesh.vertexBufferCount != strides.Length)
                throw new NotSupportedException("Prepared skinned capture changed its certified original native input ABI.");
            for (int index = 0; index < attributes.Length; index++)
                if (mesh.GetVertexAttributeOffset(attributes[index].attribute) != offsets[index])
                    throw new NotSupportedException("Prepared skinned capture changed an original native attribute offset.");
            for (int index = 0; index < strides.Length; index++)
                if (mesh.GetVertexBufferStride(index) != strides[index])
                    throw new NotSupportedException("Prepared skinned capture changed an original native stream stride.");
        }
        void INativeMeshInputReceipt.Validate(Mesh mesh, PreviewMonoShaderContract contract) => ValidateMesh(mesh, contract);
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
    }
}
