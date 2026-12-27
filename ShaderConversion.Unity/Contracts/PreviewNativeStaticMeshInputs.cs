using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMaterialPassFamily
    {
        private PreviewNativeVertexInputInheritance staticMeshInheritance;

        internal PreviewMaterialPassSet CertifyNativeStaticMeshInputs(PreviewMaterialPassSet selected)
        {
            if (selected == null || selected.Contracts.Length == 0
                || selected.Contracts.Any(contract => !ReferenceEquals(contract.Report, Report)
                    || !contract.NativeRendererPropertyBlocks || contract.Capture != null)
                || selected.Contracts.Length != 1 && (nativeCameraArtifact == null
                    || selected.Contracts.Length != nativeCameraArtifact.ExecutionPassCount
                    || !selected.Contracts.Select(contract => contract.PassIndex).SequenceEqual(Enumerable.Range(0, selected.Contracts.Length))
                    || selected.Contracts.Any(contract => !nativeCameraArtifact.OwnsExecutionContract(contract))))
                throw new NotSupportedException("Native static mesh inputs require this family's exact selected camera cohort.");
            var inheritance = staticMeshInheritance ?? (staticMeshInheritance = new PreviewNativeVertexInputInheritance());
            try { return inheritance.Apply(artifact.Archive, selected); }
            catch (NotSupportedException)
            {
                // This optional input capability must not remove an already supported strict geometry route.
                return selected;
            }
        }
    }

    // Current native input delivery only: this receipt supplies no attribute values
    // and makes no claim about authored serialization or source-engine defaults.
    internal sealed class PreviewNativeStaticMeshInputs : INativeMeshInputReceipt
    {
        private readonly PreviewMonoShaderRegistration.RendererState state;
        private readonly MeshRenderer renderer;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly Material source;
        private readonly PreviewMonoShaderContract contract;
        private readonly NativeAuthoredCameraProfile owner;
        private readonly int slot, submesh;
        private PreviewMonoShaderRegistration.Draw draw;

        internal PreviewNativeStaticMeshInputs(PreviewMonoShaderRegistration.RendererState state, int slot,
            Material source, PreviewMonoShaderContract contract)
        {
            this.state = state; renderer = state.Renderer as MeshRenderer;
            filter = renderer ? renderer.GetComponent<MeshFilter>() : null;
            mesh = state.Mesh; this.slot = slot; this.source = source; this.contract = contract;
            owner = contract.NativeAuthoredCamera;
            submesh = mesh ? Math.Min(slot, mesh.subMeshCount - 1) : -1;
            Validate(mesh, contract);
        }

        internal void Validate(Mesh actualMesh, PreviewMonoShaderContract selected)
        {
            if (!renderer || !filter || !mesh || !source || !source.shader
                || state.Renderer != renderer || state.Mesh != mesh || actualMesh != mesh
                || renderer.GetComponent<MeshFilter>() != filter || filter.sharedMesh != mesh
                || state.StaticNativeCompanions || state.Retained != null
                || state.Originals == null || state.OriginalSubmeshCount != mesh.subMeshCount
                // Unity draws only assigned slots when a static mesh has extra submeshes.
                // Keep the exact prefix for a complete directly controlled camera draw.
                || state.Originals.Length < mesh.subMeshCount && (state.Routed.Length != state.Originals.Length
                    || contract.NativeCameraExecutionArtifact?.ExecutionPassCount != 1)
                || slot < 0 || slot >= state.Originals.Length || state.Originals[slot] != source
                || submesh < 0 || submesh != Math.Min(slot, mesh.subMeshCount - 1)
                || !ReferenceEquals(selected, contract) || owner == null
                || !ReferenceEquals(contract.NativeAuthoredCamera, owner)
                || !contract.NativeRendererPropertyBlocks || contract.MaterialPassSelection?.Source != source
                || source.enableInstancing && !contract.HasPreparedNativeCameraStaticCapability
                || contract.NativeVertexInputInheritance?.Matches(contract) != true)
                throw new NotSupportedException("Native static mesh inputs lost their exact renderer, shared mesh, source slot or certified camera cohort.");
            if (!mesh.HasVertexAttribute(VertexAttribute.Position))
                throw new NotSupportedException("Native static mesh inputs require the original Position attribute.");
            if (draw != null) ValidateRoute(draw);
        }

        internal void Seal(PreviewMonoShaderRegistration.Draw selected)
        {
            if (draw != null) throw new InvalidOperationException("Native static mesh inputs already have their exact draw owner.");
            ValidateRoute(selected); draw = selected;
        }

        private void ValidateRoute(PreviewMonoShaderRegistration.Draw selected)
        {
            if (selected == null || selected.State != state || selected.Renderer != renderer
                || selected.Slot != slot || selected.Submesh != submesh || selected.Source != source
                || selected.Bindings == null || !ReferenceEquals(selected.Bindings.Contract, contract)
                || !ReferenceEquals(selected.NativeStaticMeshInputs, this) || !selected.Material || selected.Material.enableInstancing
                || !selected.NativeStaticRenderer || selected.State.GeneratedTrailLighting != null
                || selected.Bindings.HasDirectionalAdditive || contract.OriginalSpiInstancedCamera != null
                || selected.NativeParticleRole || selected.NativeReflection)
                throw new NotSupportedException("Native static mesh inputs require their sealed direct native DrawRenderer route.");
        }

        internal bool RetainsMissing(VertexAttribute attribute)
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

        void INativeMeshInputReceipt.Validate(Mesh actualMesh, PreviewMonoShaderContract selected) => Validate(actualMesh, selected);
        bool INativeMeshInputReceipt.RetainsMissing(VertexAttribute attribute) => RetainsMissing(attribute);

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0,
            ["MeshId"] = mesh ? mesh.GetInstanceID() : 0, ["MaterialSlot"] = slot, ["Submesh"] = submesh,
            ["Submission"] = "Native DrawRenderer with the unchanged current MeshFilter.sharedMesh and source slot",
            ["SourceChannels"] = (int[])contract.Channels.Clone(),
            ["CurrentNativeVertexAttributes"] = mesh ? mesh.GetVertexAttributes() : null,
            ["InputAbi"] = contract.NativeVertexInputInheritance.Diagnostics("Exact native static DrawRenderer input recipe"),
            ["NumericInputValuesVerified"] = false, ["AuthoredMeshOriginVerified"] = false,
            ["Policy"] = "Recognized absent non-Position attributes remain entirely native-owned; no values, streams or geometry are supplied"
        };
    }
}
