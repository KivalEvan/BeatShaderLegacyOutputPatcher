using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        internal PreviewMonoShaderRegistration RegisterPreparedMonoView(PreviewMonoShaderRegistration head,
            IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> roles)
            => RegisterPreparedMonoView(head, roles, null);

        internal PreviewMonoShaderRegistration RegisterPreparedMonoView(PreviewMonoShaderRegistration head,
            IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> roles, Action<PreviewMonoShaderRegistration> allocated)
        {
            CheckMutation();
            if (disposeRequested || !camera || renderer == null || !feature)
                throw new InvalidOperationException("Attach the mono view's own runtime before registering its bindings.");
            if (!diagnosticNativeInputs || head == null || roles == null || roles.Count == 0)
                throw new ArgumentException("A mono view needs its admitted source registration and complete typed current-forward roles.");
            var child = new PreviewMonoShaderRegistration(this);
            child.AcquirePreparedMonoSource(head);
            try
            {
                allocated?.Invoke(child);
                child.PreparePreparedMonoView(roles);
                registrations.Add(child); PreparedMonoViewStateChanged();
                return child;
            }
            catch (Exception failure)
            {
                try { child.Retire(); child.DetachPreparedValidationState(); _ = child.IsReleased; }
                catch (Exception cleanup)
                { throw new AggregateException("Mono view acquisition failed; its allocated registration must drain before releasing the source.", failure, cleanup); }
                throw;
            }
        }
        internal bool OwnsPreparedMonoRegistration(PreviewMonoShaderRegistration registration)
            => !disposeRequested && camera && feature && registrations.Contains(registration);
        internal bool HasPreparedMonoSourceRenderer(Renderer source) => registrations.Any(registration => registration.Contains(source));
        internal void PreparedMonoViewStateChanged()
        {
            RefreshPreparedValidationPolicy(); generation++; lastFrame = lastCompletedSchedulingFrame = -1;
        }
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        private readonly List<PreviewMonoShaderRegistration> preparedMonoViews = new List<PreviewMonoShaderRegistration>();
        private PreviewMonoShaderRegistration preparedMonoSource;
        private bool isPreparedMonoView, preparedViewDraining;
        private Camera preparedCameraContext;
        private PreparedShaderValidationPolicy preparedMonoValidationPolicy;
        internal bool HasFreshPreparedCameraFrame => !disposed && !preparedViewDraining && !IsQuarantinedSharedCurrentForward
            && error == null && boundFrames > 0 && owner.HasFreshCompletedSchedulingFrame;
        internal PreparedShaderValidationPolicy ValidationPolicy => preparedValidation?.Policy ?? PreparedShaderValidationPolicy.ContinuousDiagnostics;

        internal void AcquirePreparedMonoSource(PreviewMonoShaderRegistration head)
        {
            head.owner.CheckMutation();
            if (ReferenceEquals(head.owner, owner) || head.disposed || head.isPreparedMonoView || head.preparedViewDraining
                || !head.registeredRoot || head.IsQuarantinedSharedCurrentForward || head.error != null
                || head.preparedValidation?.IsApproved != true || !head.owner.OwnsPreparedMonoRegistration(head)
                || !head.preparedCameraContext || head.preparedCameraContext != head.owner.TargetCamera
                || head.owner.TargetCamera == owner.TargetCamera
                || owner.PreparedCameraCohort == null || !ReferenceEquals(owner.PreparedCameraCohort, head.owner.PreparedCameraCohort)
                || !owner.PreparedCameraCohort.OwnsRuntime(owner) || !owner.PreparedCameraCohort.OwnsRuntime(head.owner))
                throw new NotSupportedException("A mono view needs a live approved head in the same exact camera cohort, with its head helpers already camera-bound.");
            isPreparedMonoView = true; preparedMonoSource = head; registeredRoot = head.registeredRoot;
            preparedMonoValidationPolicy = head.ValidationPolicy;
            head.preparedMonoViews.Add(this);
            SetPreparedValidationState(new PreparedRegistrationValidation());
        }

        internal void PreparePreparedMonoView(IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> roles)
        {
            var head = preparedMonoSource;
            if (!isPreparedMonoView || head == null || head.draws.Count == 0 || head.bindings.Count != head.draws.Count
                || head.states.Sum(state => state.Draws.Length) != head.draws.Count
                || head.states.Select(state => state.Renderer).Distinct().Count() != head.states.Count
                || head.states.Any(state => state.Draws.Length == 0 || state.Draws.Any(draw => draw.State != state || !head.draws.Contains(draw))))
                throw new NotSupportedException("A mono view requires the complete draw family of each uniquely owned static source.");
            var sources = new HashSet<Material>(head.draws.Select(draw => draw.Source));
            if (roles.Count != sources.Count || !sources.SetEquals(roles.Keys))
                throw new NotSupportedException("Mono view role keys must exactly cover the head's selected source Materials.");
            diagnosticInputs = true;
            foreach (var recipe in head.states)
            {
                if (recipe.Draws.All(draw => draw.Bindings?.Contract.PreparedNamedCaptureSlot != null))
                {
                    PreparePreparedMonoCaptureView(recipe, roles);
                    continue;
                }
                var meshRenderer = recipe.Renderer as MeshRenderer;
                if (!meshRenderer || meshRenderer.GetType() != typeof(MeshRenderer) || !recipe.Mesh || recipe.Mesh.subMeshCount < 1
                    || recipe.OriginalSubmeshCount != recipe.Mesh.subMeshCount || recipe.Originals == null
                    || recipe.Originals.Length < recipe.OriginalSubmeshCount
                    || recipe.Originals.Length > 1 && recipe.Draws.Length != recipe.Originals.Length
                    || recipe.Retained != null || recipe.NullableStatic != null || recipe.CurrentPublication != null || recipe.StaticNativeCompanions
                    || recipe.SkinnedRenderer || recipe.ParticleRenderer || recipe.SpriteRenderer || recipe.LineRenderer || recipe.TrailRenderer
                    || !recipe.Applied || !meshRenderer.forceRenderingOff || meshRenderer.HasPropertyBlock()
                    || !meshRenderer.GetComponent<MeshFilter>() || meshRenderer.GetComponent<MeshFilter>().sharedMesh != recipe.Mesh
                    || !meshRenderer.sharedMaterials.SequenceEqual(recipe.Originals) || owner.HasPreparedMonoSourceRenderer(meshRenderer))
                    throw new NotSupportedException("Mono views require a suppressed unchanged complete static owner.");
                var state = new RendererState { Renderer = meshRenderer, Mesh = recipe.Mesh, OriginalSubmeshCount = recipe.OriginalSubmeshCount,
                    Originals = (Material[])recipe.Originals.Clone(), OriginalForceOff = recipe.OriginalForceOff,
                    OriginalRenderingLayerMask = recipe.OriginalRenderingLayerMask, OriginalLightProbeUsage = recipe.OriginalLightProbeUsage };
                states.Add(state);
                // Replay the exact head layout. A single slot may own an ordered pass family.
                // Multiple slots each own one native pass, including overlays on the last submesh.
                bool array = state.Originals.Length > 1;
                state.Draws = new Draw[recipe.Draws.Length];
                PreparedMonoCameraRoleBinding cameraRole = null;
                for (int index = 0; index < recipe.Draws.Length; index++)
                {
                    var original = recipe.Draws[index];
                    int slot = array ? index : 0;
                    var source = state.Originals[slot];
                    var headContract = original.Bindings?.Contract;
                    if (original.Source != source || original.Slot != slot || original.Submesh != Math.Min(slot, state.OriginalSubmeshCount - 1)
                        || array && !original.NativeStaticRenderer
                        || original.OriginalSpiInstanceMembers != null || original.OriginalSpiInstanceFollower || original.NullablePassContracts != null
                        || original.CurrentForwardDepthVisibility != null || original.NativeSource || original.NativeShader || original.NativeReport != null
                        || headContract == null || !(headContract.CurrentUrpForward != null && original.Bindings.NativeReflectionInputs != null
                            && original.Bindings.CurrentForwardInputs != null && !original.NativeStaticRenderer
                            || headContract.NativeAuthoredCamera != null && headContract.CurrentUrpForward == null && original.NativeStaticRenderer))
                        throw new NotSupportedException("An ordered mono draw lost its exact native/current head route.");
                    if (index == 0 || array) cameraRole = roles[source].ForCamera(owner.TargetCamera);
                    var headRole = cameraRole.HeadRole;
                    if (headRole.Source != source || headRole.Contracts.Length != (array ? 1 : recipe.Draws.Length)
                        || headRole.Contracts[array ? 0 : index] != headContract)
                        throw new NotSupportedException("The mono role does not name this exact complete ordered head draw family.");
                    var contract = headContract.ForPreparedMonoCamera(cameraRole);
                    bool nativeDirect = contract.NativeAuthoredCamera != null;
                    PreviewNativeStaticMeshInputs nativeInputs = null;
                    if (nativeDirect && original.NativeStaticMeshInputs != null)
                    {
                        original.NativeStaticMeshInputs.Validate(recipe.Mesh, headContract);
                        nativeInputs = new PreviewNativeStaticMeshInputs(state, slot, source, contract);
                    }
                    var binding = new PreviewMonoBindings(source, contract, true, acquired => bindings.Add(acquired),
                        nativeStaticRendererDraw: nativeDirect,
                        staticPropertyRenderer: nativeDirect ? null : meshRenderer, staticPropertySlot: nativeDirect ? -1 : 0);
                    if (nativeDirect) binding.AdmitPreparedMonoDirectDraw(state, slot, nativeInputs);
                    binding.SetPreparedValidationState(preparedValidation);
                    var draw = new Draw { State = state, Slot = slot, Submesh = original.Submesh, Bindings = binding, PreparedValidation = preparedValidation,
                        NativeStaticMeshInputs = nativeInputs,
                        SourceCrc = original.SourceCrc, MissingColorAtRegistration = original.MissingColorAtRegistration,
                        MissingTexCoord0AtRegistration = original.MissingTexCoord0AtRegistration, MissingTexCoord1AtRegistration = original.MissingTexCoord1AtRegistration,
                        MissingTexCoord2AtRegistration = original.MissingTexCoord2AtRegistration, MissingTexCoord3AtRegistration = original.MissingTexCoord3AtRegistration };
                    state.Draws[index] = draw; nativeInputs?.Seal(draw); draws.Add(draw);
                }
            }
            if (states.Count != head.states.Count || draws.Count != head.draws.Count || bindings.Count != draws.Count)
                throw new NotSupportedException("Mono view acquisition did not preserve all source owners and ordered draws.");
            BindPreparedCameraContext(owner.TargetCamera);
            InitializeNativeAuthoredCamera();
            SetPreparedValidationState(preparedValidation);
        }

        internal void RequirePreparedMonoCaptureBorrow(PreviewMonoShaderRegistration view)
        {
            if (disposed || preparedViewDraining || IsQuarantinedSharedCurrentForward || error != null
                || view == null || !ReferenceEquals(view.preparedMonoSource, this) || !preparedMonoViews.Contains(view))
                throw new NotSupportedException("A mono capture view lost its exact live borrowed head registration.");
        }

        private void PreparePreparedMonoCaptureView(RendererState recipe,
            IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> roles)
        {
            var state = new RendererState { Renderer = recipe.Renderer, Mesh = recipe.Mesh,
                OriginalSubmeshCount = recipe.Mesh.subMeshCount, Originals = (Material[])recipe.Originals.Clone(),
                OriginalForceOff = recipe.OriginalForceOff, OriginalRenderingLayerMask = recipe.OriginalRenderingLayerMask,
                OriginalLightProbeUsage = recipe.OriginalLightProbeUsage };
            states.Add(state);
            var group = new PreparedMonoCaptureGroup(preparedMonoSource, this, recipe, state, preparedValidation);
            state.MonoCaptureGroup = group;
            var family = new List<Draw>();
            foreach (var original in recipe.Draws.OrderBy(draw => draw.Slot))
            {
                var source = original.Source;
                if (!roles.TryGetValue(source, out var preparedRole) || preparedRole.Artifact.Proof.RetainedCapture == null)
                    throw new NotSupportedException("The complete mono capture array has an unprepared source role.");
                // Head slot binding produces a new exact contract for each array use.
                var headContract = original.Bindings.Contract;
                var role = preparedRole.Owner.AcceptHeadRole(new PreviewMaterialPassSet(source, new[] { headContract }))
                    .ForCamera(owner.TargetCamera);
                var contract = headContract.ForPreparedMonoCamera(role);
                var slot = new PreparedMonoCaptureSlot(group, original.Slot, contract, role);
                NativeAuthoredCameraRole.RequireMesh(recipe.Mesh, contract, slot);
                var binding = new PreviewMonoBindings(source, contract, true, acquired => bindings.Add(acquired),
                    nativeStaticRendererDraw: true, nativeRendererCaptureDraw: true);
                binding.AdmitPreparedMonoCaptureDraw();
                binding.SetPreparedValidationState(preparedValidation);
                var draw = new Draw { State = state, Slot = slot.Slot, Submesh = slot.Submesh, Bindings = binding,
                    PreparedValidation = preparedValidation, SourceCrc = original.SourceCrc,
                    MissingColorAtRegistration = original.MissingColorAtRegistration,
                    MissingTexCoord0AtRegistration = original.MissingTexCoord0AtRegistration,
                    MissingTexCoord1AtRegistration = original.MissingTexCoord1AtRegistration,
                    MissingTexCoord2AtRegistration = original.MissingTexCoord2AtRegistration,
                    MissingTexCoord3AtRegistration = original.MissingTexCoord3AtRegistration };
                slot.Seal(draw); family.Add(draw); draws.Add(draw);
            }
            state.Draws = family.ToArray();
            group.Complete();
        }

        internal void CompletePreparedMonoAdmission()
        {
            owner.CheckMutation();
            if (!isPreparedMonoView || disposed || preparedViewDraining || !owner.OwnsPreparedMonoRegistration(this))
                throw new InvalidOperationException("Only a live allocated mono view can complete its own admission.");
            if (preparedValidation.IsApproved) return;
            ValidatePreparedAdmission();
            preparedValidation.Approve(preparedMonoValidationPolicy);
        }

        internal void BindPreparedCameraContext(Camera headCamera)
        {
            owner.CheckMutation();
            if (disposed || preparedViewDraining || !headCamera || owner.TargetCamera != headCamera)
                throw new NotSupportedException("Bind prepared helpers only to their own live runtime camera before view creation.");
            if (!ReferenceEquals(preparedCameraContext, null) && preparedCameraContext != headCamera)
                throw new NotSupportedException("A prepared helper context cannot be retargeted.");
            foreach (var binding in bindings) binding.NativeReflectionInputs?.SetCameraContext(headCamera);
            foreach (var state in states) state.NullableStatic?.BindPreparedCamera(headCamera);
            preparedCameraContext = headCamera;
        }

        internal void BeginPreparedViewDrain()
        {
            owner.CheckMutation();
            if (disposed || preparedViewDraining) return;
            if (ReferenceEquals(preparedCameraContext, null) && bindings.Any(binding => binding.NativeReflectionInputs != null))
                BindPreparedCameraContext(owner.TargetCamera);
            preparedViewDraining = true;
            SuppressPreparedCameraHelpers();
            if (!isPreparedMonoView) MaintainSharedCurrentSuppression();
            owner.PreparedMonoViewStateChanged();
        }
        internal void QuarantinePreparedMonoSource(Exception failure)
        {
            preparedViewDraining = true;
            error = failure.Message;
            foreach (var binding in bindings)
                if (binding.NativeReflectionInputs?.Renderer) binding.NativeReflectionInputs.Renderer.forceRenderingOff = true;
        }
        internal void SuppressPreparedCameraPublications()
        {
            foreach (var state in states) state.NullableStatic?.SuppressPreparedCameraPublication();
        }
        private void SuppressPreparedCameraHelpers()
        {
            SuppressPreparedCameraPublications();
            foreach (var binding in bindings)
                binding.NativeReflectionInputs?.SuppressPreparedCamera();
        }
        private void RequirePreparedViewsReleased()
        {
            for (int index = preparedMonoViews.Count - 1; index >= 0; index--)
                if (!preparedMonoViews[index].IsReleased)
                    throw new InvalidOperationException("Retire and drain every prepared camera view before retiring its source registration.");
        }
        private void RetirePreparedMonoView()
        {
            disposed = true;
            Exception failure = null;
            foreach (var binding in bindings)
            {
                if (binding.IsReleased) continue;
                try { binding.Retire(); }
                catch (Exception error) { failure = failure ?? error; }
                finally { owner.OwnRetired(binding); }
            }
            if (failure != null) throw new InvalidOperationException("Mono view binding retirement requires retry before releasing its source lease.", failure);
        }
        private bool CompletePreparedMonoRelease(bool released)
        {
            if (released && isPreparedMonoView && preparedMonoSource != null)
            {
                preparedMonoSource.preparedMonoViews.Remove(this); preparedMonoSource = null;
            }
            return released;
        }
    }
}
