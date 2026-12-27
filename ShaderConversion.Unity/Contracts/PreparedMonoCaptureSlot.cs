using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // The head owns suppression and its full native array. A mono view borrows
    // that owner and submits every admitted slot explicitly, without an array swap.
    internal sealed class PreparedMonoCaptureGroup
    {
        internal readonly PreviewMonoShaderRegistration Head, View;
        internal readonly PreviewMonoShaderRegistration.RendererState SourceState, State;
        internal readonly PreparedRegistrationValidation Validation;
        private readonly Material[] originals;
        private readonly MeshFilter filter;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly SubMeshDescriptor[] submeshes;
        private readonly int vertexCount;
        private readonly IndexFormat indexFormat;
        private readonly Dictionary<int, PreparedMonoCaptureSlot> slots = new Dictionary<int, PreparedMonoCaptureSlot>();
        private bool complete;

        internal PreparedMonoCaptureGroup(PreviewMonoShaderRegistration head, PreviewMonoShaderRegistration view,
            PreviewMonoShaderRegistration.RendererState sourceState, PreviewMonoShaderRegistration.RendererState state,
            PreparedRegistrationValidation validation)
        {
            Head = head; View = view; SourceState = sourceState; State = state; Validation = validation;
            originals = sourceState.Originals;
            var renderer = sourceState.Renderer as MeshRenderer;
            var mesh = sourceState.Mesh;
            filter = renderer ? renderer.GetComponent<MeshFilter>() : null;
            if (!renderer || renderer.GetType() != typeof(MeshRenderer) || !mesh || mesh.subMeshCount == 0
                || originals == null || originals.Length < mesh.subMeshCount || originals.Any(material => !material)
                || sourceState.NullableStatic == null || sourceState.Retained != null || sourceState.CurrentPublication != null
                || sourceState.StaticNativeCompanions || sourceState.Draws.Length != originals.Length
                || !sourceState.Draws.Select(draw => draw.Slot).OrderBy(slot => slot).SequenceEqual(Enumerable.Range(0, originals.Length))
                || sourceState.Draws.Any(draw => draw.State != sourceState || draw.Source != originals[draw.Slot]
                    || draw.Bindings?.Contract.PreparedNamedCaptureSlot == null || draw.NullablePassContracts?.Length != 1
                    || !ReferenceEquals(draw.NullablePassContracts[0], draw.Bindings.Contract))
                || state.Renderer != renderer || state.Mesh != mesh || !state.Originals.SequenceEqual(originals)
                || renderer.HasPropertyBlock() || renderer.isPartOfStaticBatch || renderer.additionalVertexStreams
                || renderer.enlightenVertexStream)
                throw new NotSupportedException("A retained-MONO capture view requires one complete proved static capture array; null slots and unrelated companions need their own execution owners.");
            attributes = mesh.GetVertexAttributes();
            submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray();
            vertexCount = mesh.vertexCount; indexFormat = mesh.indexFormat;
            ValidateSource();
        }

        internal void ValidateSource()
        {
            Head.RequirePreparedMonoCaptureBorrow(View);
            var renderer = State.Renderer as MeshRenderer;
            if (!renderer || !filter || !State.Mesh || !renderer.forceRenderingOff)
                throw new NotSupportedException("The mono capture view lost its suppressed original renderer or borrowed Mesh.");
            if (!Validation.RequiresStructuralValidation) return;
            SourceState.NullableStatic.Validate();
            if (filter.sharedMesh != State.Mesh || State.Mesh != SourceState.Mesh || !State.Originals.SequenceEqual(originals)
                || State.Mesh.vertexCount != vertexCount || State.Mesh.indexFormat != indexFormat
                || State.Mesh.subMeshCount != submeshes.Length || !State.Mesh.GetVertexAttributes().SequenceEqual(attributes)
                || !Enumerable.Range(0, submeshes.Length).Select(State.Mesh.GetSubMesh).SequenceEqual(submeshes))
                throw new NotSupportedException("The mono capture group changed its complete original array or native geometry schema.");
        }

        internal void Add(PreparedMonoCaptureSlot slot)
        {
            if (complete || slots.ContainsKey(slot.Slot) || slot.Slot < 0 || slot.Slot >= originals.Length
                || slot.Source != originals[slot.Slot])
                throw new NotSupportedException("A mono capture slot must belong once to its exact complete source group.");
            slots.Add(slot.Slot, slot);
        }

        internal void Complete()
        {
            ValidateSource();
            if (complete || slots.Count != originals.Length || State.Draws == null || State.Draws.Length != originals.Length
                || State.Draws.Where((draw, ordinal) => draw.Slot != ordinal || !slots.TryGetValue(ordinal, out var slot)
                    || !slot.IsSealedTo(draw)).Any())
                throw new NotSupportedException("The mono capture group did not retain every original slot in native array order.");
            complete = true;
        }

        internal void RequireComplete()
        {
            if (!complete) throw new NotSupportedException("A mono capture slot cannot submit before its complete group is admitted.");
            ValidateSource();
        }
    }

    internal sealed class PreparedMonoCaptureSlot : INativeMeshInputReceipt
    {
        private static readonly string[] ObjectKeywords = { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" };
        private readonly PreparedMonoCaptureGroup group;
        private readonly PreparedNamedCaptureSlot headSlot;
        private PreviewMonoShaderRegistration.Draw draw;
        internal readonly PreviewMonoShaderContract Contract;
        internal readonly PreparedMonoCameraRoleBinding Role;
        internal readonly Material Source;
        internal readonly MeshRenderer Renderer;
        internal readonly Mesh Mesh;
        internal readonly int Slot, Submesh;
        internal readonly bool SourceInstancing;
        internal PreparedRegistrationValidation Validation => group.Validation;
        internal Shader MonoShader => Role.MonoShader;
        internal Shader SourceShader => Role.Owner.Shader.OriginalShader;
        internal string[] Tags => headSlot.Tags;
        internal string[] SourceLightModes => headSlot.SourceLightModes;
        internal string NativeLightMode => Tags[0];

        internal PreparedMonoCaptureSlot(PreparedMonoCaptureGroup group, int slot,
            PreviewMonoShaderContract contract, PreparedMonoCameraRoleBinding role)
        {
            this.group = group; Contract = contract; Role = role; Slot = slot;
            Renderer = (MeshRenderer)group.State.Renderer; Mesh = group.State.Mesh;
            Source = group.State.Originals[slot]; Submesh = Math.Min(slot, Mesh.subMeshCount - 1);
            var original = group.SourceState.Draws.Single(draw => draw.Slot == slot);
            headSlot = original.Bindings.Contract.PreparedNamedCaptureSlot;
            if (contract.PreparedMonoCaptureSlot != null || !ReferenceEquals(contract.PreparedMonoCaptureRole, role)
                || role.HeadRole.Contracts.Length != 1 || !ReferenceEquals(role.HeadRole.Contracts[0], original.Bindings.Contract)
                || headSlot.Renderer != Renderer || headSlot.Slot != slot || headSlot.Source != Source
                || headSlot.Owner.Prepared.Shader.SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture
                || role.Artifact.Proof.RetainedCapture == null || contract.Capture?.TextureDimension != 2
                || !contract.Capture.RequiresSingleViewCamera || contract.PreparedNamedCaptureSlot != null
                || contract.PreparedCaptureOrdinaryDispatch != null || contract.HasPreparedNativeCameraStaticCapability
                || role.Artifact.Proof.RetainedCapture.Occurrences.Any(row => row.CaptureTexelSizeRequirements.Count != 0))
                throw new NotSupportedException("Retained-MONO capture needs its distinct static source, real mono continuation and URP opaque-image contract without another texel-size obligation.");
            SourceInstancing = Source.enableInstancing;
            contract.PreparedMonoCaptureSlot = this;
            group.Add(this); ValidateSource(); Validate(Mesh, contract);
        }

        internal bool Supports(PreviewMonoShaderContract contract)
            => ReferenceEquals(contract, Contract) && ReferenceEquals(contract.PreparedMonoCaptureSlot, this)
                && ReferenceEquals(contract.PreparedMonoCaptureRole, Role);

        internal void ValidateSource()
        {
            group.ValidateSource();
            if (!Source || !SourceShader || Source.shader != SourceShader || !MonoShader || !Role.Camera
                || Source.enableInstancing != SourceInstancing)
                throw new NotSupportedException("Retained-MONO capture lost its source capability, camera or native object lifetime.");
            if (!Validation.RequiresStructuralValidation) return;
            Contract.PreparedMonoCaptureRecipe.ValidateBoundSource(Contract);
            foreach (string keyword in ObjectKeywords)
                if (Source.IsKeywordEnabled(keyword) || Shader.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("Retained-MONO capture cannot select object-instancing inputs: " + keyword + ".");
        }

        internal void ValidateCopy(Material copy)
        {
            ValidateSource();
            if (!copy || copy == Source || copy.shader != MonoShader || copy.enableInstancing)
                throw new NotSupportedException("Retained-MONO capture requires its distinct non-instanced mono submission copy.");
            if (Validation.RequiresStructuralValidation) Role.Artifact.RequireConfiguredCopy(copy, MonoShader);
        }

        internal void Validate(Mesh mesh, PreviewMonoShaderContract contract)
        {
            if (!Supports(contract) || mesh != Mesh || !Mesh || Contract.NativeVertexInputInheritance?.Matches(Contract) != true)
                throw new NotSupportedException("Retained-MONO capture geometry lost its exact source Mesh and cached native vertex ABI.");
            group.ValidateSource();
        }
        void INativeMeshInputReceipt.Validate(Mesh mesh, PreviewMonoShaderContract contract) => Validate(mesh, contract);
        bool INativeMeshInputReceipt.RetainsMissing(VertexAttribute attribute) => false;

        internal void Seal(PreviewMonoShaderRegistration.Draw selected)
        {
            if (draw != null || selected == null || selected.State != group.State || selected.Renderer != Renderer
                || selected.Slot != Slot || selected.Submesh != Submesh || selected.Source != Source
                || !ReferenceEquals(selected.Bindings?.Contract, Contract) || !selected.NativeStaticRenderer)
                throw new NotSupportedException("Seal the exact mono capture slot and its native direct-draw binding once.");
            ValidateCopy(selected.Material); draw = selected;
        }
        internal bool IsSealedTo(PreviewMonoShaderRegistration.Draw selected) => ReferenceEquals(draw, selected);
        internal void RequireSubmission(PreviewMonoShaderRegistration.Draw selected)
        {
            group.RequireComplete();
            if (!IsSealedTo(selected)) throw new NotSupportedException("A mono capture submission names another group slot.");
            ValidateCopy(selected.Material);
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreparedMonoCaptureSlot PreparedMonoCaptureSlot;
        internal bool HasPreparedMonoCaptureStaticCapability => PreparedMonoCaptureSlot?.Supports(this) == true;
    }
}
