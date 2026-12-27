using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using System.Runtime.ExceptionServices;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LegacyShaderRuntimeHost
    {
        private readonly List<PreparedRootCompatibilityRegistration> mappedTrailRoots = new List<PreparedRootCompatibilityRegistration>();
        private bool pumpingCompatibilityCleanup;
        private bool CompatibilityCleanupPending => clients.Any(client => client.CompatibilityCleanupPending);
        private void PumpCompatibilityCleanup()
        {
            if (pumpingCompatibilityCleanup) return;
            pumpingCompatibilityCleanup = true;
            try
            {
                foreach (var client in clients)
                {
                    foreach (var composite in client.compatibilityRegistrations)
                        if ((composite.Closing || !composite.NativeSourceAvailable) && !composite.IsDisposed) composite.CloseOwned();
                    client.compatibilityRegistrations.RemoveAll(composite => composite.IsDisposed);
                }
                mappedTrailRoots.RemoveAll(composite => composite.IsDisposed);
            }
            finally { pumpingCompatibilityCleanup = false; }
        }

        private static void CloseCompatibilityChild(IShaderRootRegistration child)
        {
            if (child is Registration selected) selected.Close();
            else if (child is CameraSetRegistration ordinary) ordinary.Close();
            else if (child is RetainedStockCameraSetRegistration retained) retained.Close();
            else throw new InvalidOperationException("A compatibility child has no exact host retirement owner.");
        }

        private static void CloseCompatibilityChildren(PreparedRootCompatibilityBinding.Group[] groups)
        {
            using var escapeAudit = RendererEscapeAuditScope.Enter();
            var sets = new List<RetainedStockCameraSet>();
            foreach (var group in groups)
            {
                var set = group.Registration is RetainedStockCameraSetRegistration retained ? retained.Set
                    : (group.Registration as CameraSetRegistration)?.RetainedCompanionForRetirement;
                if (set != null && !sets.Contains(set)) sets.Add(set);
            }
            foreach (var set in sets) set.BeginRetirementBatch();
            Exception failure = null;
            try
            {
                foreach (var group in groups)
                    if (group.Registration != null) CloseCompatibilityChild(group.Registration);
            }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            { failure = error; }
            finally
            {
                foreach (var set in sets)
                    try { set.EndRetirementBatch(); }
                    catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
                    {
                        failure = failure == null ? error
                            : new AggregateException("Compatibility retirement and its pending view refresh did not complete; retain the existing owners for retry.", failure, error);
                    }
            }
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        internal static bool HasPermanentCompatibilityFailure(IShaderRootRegistration child)
        {
            if (child is Registration selected) return selected.preparedFailure != null || selected.inner?.IsQuarantinedOwnedRoot == true
                || selected.currentForwardInner?.IsQuarantinedSharedCurrentForward == true;
            if (child is CameraSetRegistration ordinary) return ordinary.inner?.IsQuarantinedOwnedRoot == true;
            return child is RetainedStockCameraSetRegistration retained && retained.SourceFailure != null;
        }

        public sealed partial class Client
        {
            internal readonly List<PreparedRootCompatibilityRegistration> compatibilityRegistrations = new List<PreparedRootCompatibilityRegistration>();
            internal bool CompatibilityCleanupPending => compatibilityRegistrations.Any(composite => composite.Closing && !composite.IsDisposed);
            internal PreparedRootCompatibilityRegistration CreateCompatibility(PreparedRootCompatibilityBinding binding,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff,
                Func<PreparedCompatibilityCandidate, IReadOnlyDictionary<Renderer, bool>, IShaderRootRegistration> register,
                Action<PreparedRootCompatibilityRegistration> acquired)
            {
                var composite = new PreparedRootCompatibilityRegistration(binding, authoredForceOff, host.validationPolicy,
                    action => host.Mutate(() => { action(); return true; }), CloseCompatibilityChildren);
                compatibilityRegistrations.Add(composite);
                try
                {
                    acquired?.Invoke(composite);
                    composite.Initialize(register);
                    if (composite.HasMappedTrails)
                    {
                        host.AttachCallbacks();
                        host.mappedTrailRoots.Add(composite);
                    }
                    return composite;
                }
                catch (Exception failure)
                {
                    try { host.Mutate(() => { composite.CloseOwned(); return true; }); }
                    catch (Exception cleanup) { throw new AggregateException("Compatibility admission failed; its client retains unfinished group and mapping ownership.", failure, cleanup); }
                    throw;
                }
            }

            /// <summary>Owns native-only mapped/blocked groups without attaching a shader-service camera.</summary>
            public PreparedRootCompatibilityRegistration RegisterNativeCompatibility(PreparedRootCompatibilityBinding binding,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, Action<PreparedRootCompatibilityRegistration> acquired = null)
            {
                host.Mutate(() => { CheckOpen(); if (binding.HasOriginalGroups) throw new ArgumentException("Original groups need their selected camera cohort.", nameof(binding)); return true; });
                return CreateCompatibility(binding, authoredForceOff,
                    (candidate, flags) => { throw new InvalidOperationException("A native-only plan acquired an original child."); }, acquired);
            }
        }
        public sealed partial class CameraAttachment
        {
            private RetainedStockCameraSet exclusiveTrails;
            internal RetainedStockCameraSet TrailCompanion => exclusiveTrails;

            /// <summary>Registers the selected camera binding and independently qualified supplemental groups.</summary>
            /// <remarks>Pass the authored force-off states from before staging. The optional acquisition callback receives the composite owner before its individual groups are installed.</remarks>
            public PreparedRootCompatibilityRegistration RegisterCompatibility(PreparedRootCompatibilityBinding binding,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken token = default,
                Action<PreparedRootCompatibilityRegistration> acquired = null)
            {
                client.host.Mutate(() => { CheckOpen(); RequireCompatibilityCohort(binding, PreparedCompatibilityCohort.ExclusiveCamera); return true; });
                return client.CreateCompatibility(binding, authoredForceOff,
                    (candidate, flags) => candidate.Retained != null
                        ? RegisterExclusiveCompanion(binding.Recipe.Bundle, candidate.Retained, flags, token)
                        : RegisterPreparedRendererGroup(binding.Recipe.Bundle, candidate.Forward, flags, token), acquired);
            }

            internal IShaderRootRegistration RegisterExclusiveCompanion(LoadedCurrentUrpForwardBundle bundle,
                RetainedStockRootPlan plan, IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken token, PreparedCameraSet prepared = null)
            {
                if (!plan.IsExclusiveTrailCompanion && !plan.IsNativeStockCompanion)
                    throw new NotSupportedException("The primary camera can share only a qualified particle group or a complete native stock mesh.");
                var companion = client.host.Mutate(() =>
                {
                    CheckOpen(); client.host.ValidateGroup(group);
                    if (group.CurrentForward?.HasCurrentTransparentStock == true)
                        throw new NotSupportedException(RetainedStockCameraSet.ParentStockConflict);
                    if (exclusiveTrails != null && !exclusiveTrails.IsDisposed)
                    {
                        if (exclusiveTrails.Closing) throw new NotSupportedException("The previous exclusive trail companion is still draining.");
                        return exclusiveTrails;
                    }
                    // One supplemental query per camera and shared rendering-layer bit.
                    // Other attachments must not submit this companion's renderer list again.
                    if (client.host.retainedStockCameraSets.Any(set => ReferenceEquals(set.ExclusiveParent, group)))
                        throw new NotSupportedException("The primary camera already has an exclusive trail companion on another attachment.");
                    // Establish the existing primary feature before the retained queue witness.
                    client.host.EnsureCurrentCamera(group);
                    var set = new RetainedStockCameraSet(client, Camera, group.Bit,
                        RetainedStockFailureIsolationPolicy.QuarantineRootBeforeCull, group.Runtime.BorrowAttachedCore(Camera))
                        { ExclusiveParent = group };
                    exclusiveTrails = set;
                    client.host.retainedStockCameraSets.Add(set);
                    try { set.AddView(Camera); prepared?.AttachTrailViews(set); return set; }
                    catch { set.Close(); throw; }
                });
                return companion.RegisterPreparedRendererGroup(bundle, plan, authoredForceOff, null, token);
            }
        }
        public sealed partial class CameraSet
        {
            /// <summary>Registers a compatibility binding selected for the ordinary camera set and its retained companion, if required.</summary>
            /// <remarks>Pass the authored force-off states from before staging. Dispose the returned composite and drain its pending cleanup before releasing its source root.</remarks>
            public PreparedRootCompatibilityRegistration RegisterCompatibility(PreparedRootCompatibilityBinding binding,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken token = default,
                Action<PreparedRootCompatibilityRegistration> acquired = null)
                => RegisterCompatibility(binding, authoredForceOff, token, acquired, null);

            /// <summary>Registers composed groups with the exact parent native-mask snapshot from before staging.</summary>
            public PreparedRootCompatibilityRegistration RegisterCompatibility(PreparedRootCompatibilityBinding binding,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken token,
                Action<PreparedRootCompatibilityRegistration> acquired, IReadOnlyDictionary<Renderer, uint> authoredRenderingLayerMasks)
            {
                client.host.Mutate(() => { CheckOpen(); RequireCompatibilityCohort(binding, PreparedCompatibilityCohort.OrdinaryCameraSet); return true; });
                return client.CreateCompatibility(binding, authoredForceOff,
                    (candidate, flags) => candidate.Retained != null
                        ? RegisterRetainedGroup(binding.Recipe.Bundle, candidate.Retained, flags, authoredRenderingLayerMasks, token)
                        : RegisterPreparedRendererGroup(binding.Recipe.Bundle, candidate.Forward, flags, token), acquired);
            }
        }
        public sealed partial class PreparedCameraSet
        {
            /// <summary>Registers a compatibility binding selected for the prepared camera set and its independent views.</summary>
            /// <remarks>Pass the authored force-off states from before staging. Dispose the composite and drain its pending cleanup before releasing the source root.</remarks>
            public PreparedRootCompatibilityRegistration RegisterCompatibility(PreparedRootCompatibilityBinding binding,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken token = default,
                Action<PreparedRootCompatibilityRegistration> acquired = null)
            {
                client.host.Mutate(() => { CheckOpen(); RequireCompatibilityCohort(binding, PreparedCompatibilityCohort.PreparedCameraSet); return true; });
                return client.CreateCompatibility(binding, authoredForceOff,
                    (candidate, flags) => candidate.Retained != null
                        ? primary.RegisterExclusiveCompanion(binding.Recipe.Bundle, candidate.Retained, flags, token, this)
                        : RegisterPreparedRendererGroup(binding.Recipe.Bundle, candidate.Forward, flags, token), acquired);
            }
        }
        public sealed partial class RetainedStockCameraSet
        {
            /// <summary>Registers a compatibility binding selected for the retained stock camera set.</summary>
            /// <remarks>Supply the authored force-off states and rendering-layer masks from before staging. The composite owns all accepted renderer groups until retirement.</remarks>
            public PreparedRootCompatibilityRegistration RegisterCompatibility(PreparedRootCompatibilityBinding binding,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, IReadOnlyDictionary<Renderer, uint> masks,
                CancellationToken token = default, Action<PreparedRootCompatibilityRegistration> acquired = null)
            {
                client.host.Mutate(() => { CheckOpen(); RequireCompatibilityCohort(binding, PreparedCompatibilityCohort.RetainedStockCameraSet); return true; });
                return client.CreateCompatibility(binding, authoredForceOff,
                    (candidate, flags) => RegisterPreparedRendererGroup(binding.Recipe.Bundle, candidate.Retained, flags, masks, token), acquired);
            }
        }
        private static void RequireCompatibilityCohort(PreparedRootCompatibilityBinding binding, PreparedCompatibilityCohort cohort)
        {
            if (binding == null || binding.RegistrationCohort != cohort) throw new ArgumentException("The instance plan requires its selected existing camera cohort.", nameof(binding));
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        internal PreparedCompatibilityStrategy ActualPreparedInputStrategy => optionalAudioInput?.UsesFallback == true
            || CurrentForwardInputs?.AdditionalLightsOmitted == true
            ? PreparedCompatibilityStrategy.SafeOptionalDisable : nativeTexelSizeDefaults.Count != 0 || nativeShaderTextureDefaults.Count != 0
                ? PreparedCompatibilityStrategy.MeaningfulDefault : PreparedCompatibilityStrategy.Direct;
    }
    public sealed partial class PreviewMonoShaderRegistration
    {
        internal bool AdditionalLightsOmitted
        {
            get
            {
                foreach (var binding in bindings)
                    if (binding.CurrentForwardInputs?.AdditionalLightsOmitted == true) return true;
                return false;
            }
        }

        internal PreparedCompatibilityStrategy ActualPreparedInputStrategy
        {
            get
            {
                var value = PreparedCompatibilityStrategy.Direct;
                foreach (var binding in bindings) if (binding.ActualPreparedInputStrategy > value) value = binding.ActualPreparedInputStrategy;
                return value;
            }
        }
    }
    public sealed partial class LegacyShaderRuntimeHost
    {
        public sealed partial class RetainedStockCameraSetRegistration
        {
            internal string PreparedInputDegradationReason
            {
                get
                {
                    foreach (var helper in Helpers)
                    {
                        var bindings = helper.CaptureBindings;
                        for (int index = 0; index < bindings.Count; index++)
                            if (bindings[index].CurrentForwardInputs?.AdditionalLightsOmitted == true)
                                return PreviewCurrentUrpForwardInputs.AdditionalLightingDegradation;
                    }
                    return Plan.RetainsMissingUvs
                        ? "Retained Forward uses native binding for missing mesh UV channels." : null;
                }
            }

            internal PreparedCompatibilityStrategy ActualPreparedInputStrategy
            {
                get
                {
                    var value = ColorOrderingDegradationReason == null
                        ? PreparedCompatibilityStrategy.Direct : PreparedCompatibilityStrategy.UrpEquivalent;
                    foreach (var helper in Helpers)
                    {
                        var bindings = helper.CaptureBindings;
                        for (int index = 0; index < bindings.Count; index++)
                        {
                            var strategy = bindings[index].ActualPreparedInputStrategy;
                            if (strategy > value) value = strategy;
                        }
                    }
                    return value;
                }
            }
        }
        public sealed partial class Registration
        {
            internal PreparedCompatibilityStrategy ActualPreparedInputStrategy => currentForwardInner?.ActualPreparedInputStrategy ?? PreparedCompatibilityStrategy.Direct;
            internal string PreparedInputDegradationReason => currentForwardInner?.AdditionalLightsOmitted == true
                ? PreviewCurrentUrpForwardInputs.AdditionalLightingDegradation : null;
        }
    }
}
