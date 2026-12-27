using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LegacyShaderRuntimeHost
    {
        private readonly List<PreviewMonoShaderRuntime> retiredCurrent = new List<PreviewMonoShaderRuntime>();
        private readonly List<PreviewMonoShaderRegistration> pendingCurrent = new List<PreviewMonoShaderRegistration>();
        private readonly List<Registration> graphSourceRoots = new List<Registration>();
        private readonly Dictionary<CameraGroup, Exception> currentAttachmentFailures = new Dictionary<CameraGroup, Exception>();

        private static bool PendingCurrent(List<PreviewMonoShaderRegistration> values)
        { values.RemoveAll(value => value == null || value.IsReleased); return values.Count != 0; }
        private bool CurrentCleanupPending => graphSourceRoots.Any(root => root.IsPreparedSourceClosing) || preparedCameraSets.Any(set => set.PendingViews) || pendingCurrent.Any(value => value != null && !value.IsReleased) || retiredCurrent.Any(value => value.HasOutstandingOwnership)
            || cameras.Values.Any(group => group.CurrentForward?.PendingSharedCurrentCleanup == true)
            || cameras.Values.SelectMany(group => group.Attachments).SelectMany(attachment => attachment.registrations).Any(registration => registration.PreparedCleanupPending);
        private void CheckCurrentMutations()
        {
            foreach (var group in cameras.Values) group.CurrentForward?.CheckMutation();
            foreach (var runtime in retiredCurrent) runtime.CheckMutation();
        }
        private void PumpCurrentCleanup()
        {
            // CollectCleanup excludes reentry. Only this pump removes roots.
            // Bound each pass to its original count in case a callback appends one.
            int count = graphSourceRoots.Count;
            for (int i = 0; i < count; i++)
            {
                var root = graphSourceRoots[i];
                if (!root.preparedPlan.SourceBundle.NativeObjectsAvailable && !root.IsDisposed) root.Close();
            }
            foreach (var runtime in cameras.Values.Select(group => group.CurrentForward).Where(value => value != null)
                .Concat(retiredCurrent).Distinct().ToArray())
                if (runtime.OutsideRenderScopes) runtime.PumpCleanup();
            retiredCurrent.RemoveAll(runtime => !runtime.HasOutstandingOwnership);
            PendingCurrent(pendingCurrent);
            count = graphSourceRoots.Count;
            for (int i = 0; i < count;)
            {
                var root = graphSourceRoots[i];
                if (root.IsDisposed && !Pending(root.pending) && !root.PreparedCleanupPending)
                {
                    root.preparedSourceBorrow.Dispose(); root.preparedSourceBorrow = null;
                    graphSourceRoots.RemoveAt(i);
                    count--;
                }
                else i++;
            }
        }
        private void EnsureCurrentCamera(CameraGroup group)
        {
            if (currentAttachmentFailures.TryGetValue(group, out var previous))
                throw new NotSupportedException("The shared current-forward camera still needs attachment cleanup.", previous);
            if (group.CurrentForward != null) return;
            group.CurrentForward = PreviewMonoShaderRuntime.CreateSharedCurrentForward(group.Bit, nativeResources);
            try { group.CurrentForwardAttachment = group.CurrentForward.Attach(group.Camera); }
            catch (Exception failure) { currentAttachmentFailures.Add(group, failure); throw; }
        }
        private void ClosePreparedCamera(CameraGroup group)
        {
            if (group.CurrentForward == null) return;
            group.CurrentForward.Dispose();
            if (group.CurrentForward.HasOutstandingOwnership && !retiredCurrent.Contains(group.CurrentForward)) retiredCurrent.Add(group.CurrentForward);
            currentAttachmentFailures.Remove(group);
            group.CurrentForwardAttachment = null; group.CurrentForward = null;
        }
        private void TrackPreparedCleanup(Registration registration)
        {
            var current = registration.currentForwardInner;
            if (current == null || !current.CleanupRequested || current.IsReleased) return;
            registration.preparedCohort?.RetainRetiringHead(current);
            if (!pendingCurrent.Contains(current)) pendingCurrent.Add(current);
            if (!registration.attachment.currentPending.Contains(current)) registration.attachment.currentPending.Add(current);
            if (!registration.attachment.client.currentPending.Contains(current)) registration.attachment.client.currentPending.Add(current);
        }
        private void BeginPreparedCamera(Camera camera)
        {
            foreach (var group in cameras.Values)
                foreach (var attachment in group.Attachments)
                    foreach (var registration in attachment.registrations)
                        registration.ValidatePreparedBeforeCull(camera);
        }

        private Registration RegisterPrepared(CameraAttachment attachment, GameObject root, LoadedCurrentUrpForwardBundle bundle,
            IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken cancellation,
            PreparedInactiveDescendantPolicy policy = PreparedInactiveDescendantPolicy.RequireAllRenderers,
            PreparedCurrentTransparencyPolicy transparencyPolicy = PreparedCurrentTransparencyPolicy.RequireOpaque,
            PreparedForwardRootPlan suppliedPlan = null, PreparedCameraSet cohort = null)
        {
            cancellation.ThrowIfCancellationRequested();
            var group = attachment.group; ValidateGroup(group);
            var plan = suppliedPlan ?? bundle.CreatePlan(root, nativeResources, policy: policy, transparencyPolicy: transparencyPolicy);
            if (plan.Scope.IsRendererGroup) plan.ClaimRendererGroup(bundle, root, cohort == null
                ? PreparedForwardRootPlanKind.Selected : PreparedForwardRootPlanKind.PreparedCameraSet);
            if (!root.scene.IsValid()) throw new ArgumentException("Register an owned scene clone, never the cached prefab.", nameof(root));
            if (authoredForceOff == null || authoredForceOff.Count != plan.Scope.Renderers.Length
                || plan.Scope.Renderers.Any(renderer => !authoredForceOff.ContainsKey(renderer)))
                throw new ArgumentException("Supply the complete renderer forceRenderingOff snapshot from before consumer loading suppression.", nameof(authoredForceOff));
            if (plan.CurrentRenderers.Any(renderer => authoredForceOff[renderer]))
                throw new NotSupportedException("The current-forward service cannot expose an authored forceRenderingOff renderer.");
            if (plan.Scope.IsRendererGroup ? HasPendingRendererScope(plan.Scope) : HasPendingRoot(root))
                throw new InvalidOperationException("This root overlaps an owner whose deferred cleanup is still pending.");
            var registration = new Registration(attachment, root) { preparedPlan = plan, preparedCohort = cohort };
            plan.Failure = registration.QuarantinePrepared;
            cleanupClient = attachment.client; cleanupAttachment = attachment; cleanupRegistration = registration;
            try
            {
                registration.preparedSourceBorrow = bundle.BorrowNativeObjects();
                if (registration.preparedSourceBorrow != null) graphSourceRoots.Add(registration);
                var currentForceOff = plan.ApplyMixedProjection(bundle.Prepared.Source, authoredForceOff, group.Bit, DestroyOwnedObject);
                if (plan.DormantStaticDescendants.Count != 0) plan.DormantStaticDescendants.Apply(authoredForceOff, group.Bit);
                if (plan.CurrentMaterials.Count != 0) EnsureCurrentCamera(group);
                registration.inner = group.Runtime.RegisterPreparedOwnedRoot(bundle.Prepared.Source, plan);
                foreach (var publication in plan.PublishedCurrentArrays.Values) publication.BindAfterLegacy(currentForceOff, group.Bit);
                if (plan.CurrentMaterials.Count != 0)
                {
                    // Only the caller's recorded temporary suppression is restored, synchronously
                    // before this private runtime takes source-renderer suppression ownership.
                    foreach (var renderer in plan.CurrentRenderers) renderer.forceRenderingOff = currentForceOff[renderer];
                    group.CurrentForward.RegisterSharedCurrentForward(root, plan.CurrentMaterials,
                        allocated => registration.currentForwardInner = allocated,
                        (owner, failure) => registration.QuarantinePrepared(failure), plan.Scope, plan.CurrentRenderers, plan.NamedCaptureArrays, plan.PublishedCurrentArrays,
                        preparedCameraRoles: plan.PreparedCameraRoles, pairedParticleCapture: plan.PairedParticleCapture);
                    if (plan.CurrentRenderers.Any(renderer => !registration.currentForwardInner.CoversSharedCurrentSource(renderer)))
                        throw new NotSupportedException("A prepared current-forward renderer acquired neither its complete private camera role nor an exact original empty-mesh or absent-MeshFilter guard.");
                    foreach (var renderer in registration.currentForwardInner.SharedCurrentEmptySources)
                        registration.preparedEmptySuppression.Add(renderer, currentForceOff[renderer]);
                    registration.MaintainOwnedSuppression();
                }
                registration.validation = plan.Scope.Validation;
                registration.currentForwardInner?.SetPreparedValidationState(plan.Scope.Validation);
                registration.inner.SetPreparedValidationState(plan.Scope.Validation);
                plan.Scope.Validate();
                foreach (var publication in plan.PublishedCurrentArrays.Values) publication.Validate();
                registration.currentForwardInner?.ValidatePreparedAdmission();
                if (registration.preparedFailure != null)
                    throw new NotSupportedException("Prepared root admission failed before structural approval.", registration.preparedFailure);
                attachment.registrations.Add(registration);
                cancellation.ThrowIfCancellationRequested();
                plan.Scope.Validation.Approve(validationPolicy);
                return registration;
            }
            catch (Exception failure)
            {
                try { registration.Close(); }
                catch (Exception cleanup)
                {
                    if (!attachment.registrations.Contains(registration)) attachment.registrations.Add(registration);
                    throw new AggregateException("Prepared root registration failed and cleanup requires retry before releasing its bundle.", failure, cleanup);
                }
                if (registration.PreparedCleanupPending || Pending(registration.pending)) PendingRoots.Add(registration);
                throw;
            }
        }

        public sealed partial class CameraAttachment
        {
            /// <summary>Checks complete selected Material roles against their exact prepared/native owners.</summary>
            public bool CanSupportPreparedOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle, out string reason,
                IEnumerable<Material> additionalMaterials = null)
            {
                string failure = null;
                bool supported = client.host.Mutate(() => {
                    CheckOpen(); client.host.ValidateGroup(group);
                    return bundle.CanSupportOwnedRoot(root, client.host.nativeResources, out failure, additionalMaterials);
                });
                reason = failure; return supported;
            }

            /// <summary>Checks exact prepared roles with explicit inactive static-descendant deferral.</summary>
            public bool CanSupportPreparedOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle, out string reason,
                PreparedInactiveDescendantPolicy policy, IEnumerable<Material> additionalMaterials = null)
            {
                string failure = null;
                bool supported = client.host.Mutate(() => {
                    CheckOpen(); client.host.ValidateGroup(group);
                    return bundle.CanSupportOwnedRoot(root, client.host.nativeResources, out failure, policy, additionalMaterials);
                });
                reason = failure; return supported;
            }

            /// <summary>Checks exact owners with a separate opt-in native transparent scheduling policy.</summary>
            public bool CanSupportPreparedOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle, out string reason,
                PreparedInactiveDescendantPolicy policy, PreparedCurrentTransparencyPolicy transparencyPolicy,
                IEnumerable<Material> additionalMaterials = null)
            {
                string failure = null;
                bool supported = client.host.Mutate(() => {
                    CheckOpen(); client.host.ValidateGroup(group);
                    return bundle.CanSupportOwnedRoot(root, client.host.nativeResources, out failure, policy, transparencyPolicy, additionalMaterials);
                });
                reason = failure; return supported;
            }

            /// <summary>Owns the prepared camera role alongside ordinary legacy services on this shared camera.</summary>
            /// <remarks>Retain the exact native bundle and source objects through successful disposal and deferred cleanup.
            /// authoredForceOff is the caller's complete pre-suppression snapshot, not permission to expose authored-hidden content.</remarks>
            public Registration RegisterPreparedOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => { CheckOpen(); return client.host.RegisterPrepared(this, root, bundle, authoredForceOff, cancellationToken); });
            /// <summary>Owns exact prepared roles and explicitly suppresses qualifying inactive static descendants.</summary>
            /// <remarks>Keep deferred source data immutable; maintain suppression after consumer visibility updates.
            /// Activation or feature/ownership changes hold the whole root and require drain and registration again.</remarks>
            public Registration RegisterPreparedOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, PreparedInactiveDescendantPolicy policy,
                CancellationToken cancellationToken = default)
                => client.host.Mutate(() => { CheckOpen(); return client.host.RegisterPrepared(this, root, bundle, authoredForceOff, cancellationToken, policy); });
            /// <summary>Owns exact prepared roles with a separately authenticated static transparent stock policy.</summary>
            /// <remarks>Keep the original queue, RGBA, raster state and complete source owners unchanged through registration drain.
            /// Unknown manual-transparent composition or native pass ordering holds this opt-in; default registration remains opaque.</remarks>
            public Registration RegisterPreparedOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, PreparedInactiveDescendantPolicy policy,
                PreparedCurrentTransparencyPolicy transparencyPolicy, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => { CheckOpen(); return client.host.RegisterPrepared(this, root, bundle, authoredForceOff,
                    cancellationToken, policy, transparencyPolicy); });
        }

        public sealed partial class Registration
        {
            internal PreviewMonoShaderRegistration currentForwardInner;
            internal IDisposable preparedSourceBorrow;
            internal bool IsPreparedSourceClosing => closing;
            internal PreparedForwardRootPlan preparedPlan;
            internal PreparedRegistrationValidation validation;
            internal Exception preparedFailure;
            internal readonly Dictionary<Renderer, bool> preparedEmptySuppression = new Dictionary<Renderer, bool>();
            private bool PreparedReady => preparedFailure == null && (currentForwardInner == null || currentForwardInner.IsReady)
                && (preparedCohort?.ServicesDormant(this) != true || preparedCohort.DormantFrameReady(this, attachment.group.Camera));
            private string PreparedError => preparedFailure?.ToString() ?? currentForwardInner?.Error;
            private bool CanExposeOrdinaryProjection => !disposed && !closing && preparedCohort?.IsRootDraining(this) != true
                && preparedFailure == null && (inner == null || inner.IsReady)
                && (currentForwardInner == null || currentForwardInner.Error == null
                    && (!currentForwardInner.HasDraws || currentForwardInner.HasFreshCompletedSharedSchedulingFrame));
            internal bool CanExposePreparedOrdinary => CanExposeOrdinaryProjection;
            private int PreparedMaterialCount => currentForwardInner?.AppliedMaterialCount ?? 0;
            private int PreparedPassCount => currentForwardInner?.LegacyPassRendererCount ?? 0;
            internal bool PreparedCleanupPending => closing && !disposed
                || currentForwardInner != null && currentForwardInner.CleanupRequested && !currentForwardInner.IsReleased
                || preparedPlan?.DormantStaticDescendants.HasPendingRestoration == true;
            private int PreparedBoundFrames(int legacyFrames)
            {
                if (preparedCohort?.ServicesDormant(this) == true)
                {
                    int frames = preparedCohort.DormantFramesFor(this, attachment.group.Camera);
                    return currentForwardInner?.HasDraws == true ? Math.Min(frames, currentForwardInner.BoundFrameCount) : frames;
                }
                return currentForwardInner == null || !currentForwardInner.HasDraws ? legacyFrames : preparedPlan?.LegacyNeedsFrames == true
                    ? Math.Min(legacyFrames, currentForwardInner.BoundFrameCount) : currentForwardInner.BoundFrameCount;
            }
            private void ClosePrepared()
            {
                if (inner == null) preparedPlan?.DormantStaticDescendants.Retire();
                currentForwardInner?.Dispose();
                if (preparedPlan != null)
                    foreach (var publication in preparedPlan.PublishedCurrentArrays.Values) publication.Retire();
                foreach (var pair in preparedEmptySuppression)
                    if (pair.Key && pair.Key.forceRenderingOff) pair.Key.forceRenderingOff = pair.Value;
            }
            internal void QuarantinePrepared(Exception failure)
            {
                if (preparedFailure == null)
                {
                    preparedFailure = failure;
                    preparedCohort?.QuarantineRoot(this, failure);
                    inner?.QuarantineOwnedRoot(failure);
                    if (currentForwardInner != null && !currentForwardInner.IsQuarantinedSharedCurrentForward)
                        currentForwardInner.QuarantineSharedCurrentForward(failure);
                }
                foreach (var publication in preparedPlan.PublishedCurrentArrays.Values) publication.MaintainSuppression(true);
                foreach (var renderer in preparedPlan.Scope.CollectQuarantineRenderers()) if (renderer) renderer.forceRenderingOff = true;
            }
            internal void ValidatePreparedBeforeCull(Camera camera)
            {
                if (disposed || preparedPlan == null) return;
                if (preparedFailure != null) { QuarantinePrepared(preparedFailure); return; }
                try
                {
                    if (!preparedPlan.SourceBundle.NativeObjectsAvailable)
                        throw new InvalidOperationException("The prepared graph source is closing; retire this root outside the rendering scope.");
                    if (preparedCohort != null)
                        preparedPlan.DormantStaticDescendants.Validate(true, preparedPlan.Scope.Validation.RequiresStructuralValidation);
                    if (preparedPlan.Scope.Validation.RequiresStructuralValidation)
                    {
                        preparedPlan.Scope.Validate();
                        foreach (var publication in preparedPlan.PublishedCurrentArrays.Values) publication.Validate();
                    }
                    foreach (var publication in preparedPlan.PublishedCurrentArrays.Values)
                        if (!publication.IsSkinned) publication.PrepareStaticCamera(camera == attachment.group.Camera);
                    if (preparedCohort != null)
                        preparedPlan.MixedStaticProjection?.PrepareBeforeCull(preparedCohort.CanExposeOrdinaryFor(this, camera));
                    else if (camera == attachment.group.Camera) preparedPlan.MixedStaticProjection?.PrepareBeforeCull(CanExposeOrdinaryProjection);
                    if (preparedCohort == null && preparedPlan.Scope.Validation.RequiresStructuralValidation && camera != attachment.group.Camera && camera && camera.isActiveAndEnabled)
                    {
                        int cullingMask = camera.cullingMask;
                        foreach (var renderer in preparedPlan.Scope.Renderers)
                            if (renderer && (cullingMask & (1 << renderer.gameObject.layer)) != 0)
                                throw new NotSupportedException("Another active camera can see the finalized prepared root.");
                    }
                    preparedCohort?.RecordDormantBeforeCull(this, camera);
                }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                { QuarantinePrepared(failure); }
            }
            internal void ValidatePreparedDormantFrame()
                => preparedPlan.DormantStaticDescendants.Validate(false, preparedPlan.Scope.Validation.RequiresStructuralValidation);
            private void ClosePreparedProjection() => preparedPlan?.MixedStaticProjection?.Retire();
            /// <summary>Complete original static slot maps and exact owned current/ordinary descriptor subsets.</summary>
            public IReadOnlyList<IReadOnlyDictionary<string, object>> PreparedSlotPartitions
            {
                get { attachment.client.host.CheckThread(); return preparedPlan?.MixedStaticProjection?.Diagnostics()
                    ?? Array.Empty<IReadOnlyDictionary<string, object>>(); }
            }
            /// <summary>Deferred source owners and unfulfilled role diagnostics; no draw/input fulfillment is implied.</summary>
            public IReadOnlyList<IReadOnlyDictionary<string, object>> DeferredInactiveDescendants
            {
                get
                {
                    attachment.client.host.CheckThread();
                    return preparedPlan?.DormantStaticDescendants.Diagnostics() ?? Array.Empty<IReadOnlyDictionary<string, object>>();
                }
            }

            /// <summary>Reasserts private current-source suppression after the consumer restores its own ready-state visibility.</summary>
            public void MaintainOwnedSuppression()
            {
                attachment.client.host.CheckThread();
                if (!disposed)
                {
                    currentForwardInner?.MaintainSharedCurrentSuppression();
                    preparedPlan?.DormantStaticDescendants.MaintainSuppression();
                    preparedPlan?.MixedStaticProjection?.MaintainSuppression(CanExposeOrdinaryProjection);
                    if (preparedPlan != null) foreach (var publication in preparedPlan.PublishedCurrentArrays.Values)
                        publication.MaintainSuppression(preparedFailure != null);
                }
            }
        }
    }
}
