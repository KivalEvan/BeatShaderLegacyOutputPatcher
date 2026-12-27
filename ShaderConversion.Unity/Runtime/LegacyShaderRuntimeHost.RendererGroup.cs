using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LegacyShaderRuntimeHost
    {
        private static bool HasPendingRendererScope(OwnedRootShaderScope scope)
            => PendingRoots.Any(value => OverlapsRendererScope(scope, value.root, value.preparedPlan?.Scope))
                || PendingCameraSetRoots.Any(value => OverlapsRendererScope(scope, value.root, value.ordinaryPlan?.Scope))
                || PendingRetainedStockRoots.Any(value => OverlapsRendererScope(scope, value.Root, value.Plan?.Scope));

        private static bool OverlapsRendererScope(OwnedRootShaderScope scope, GameObject root, OwnedRootShaderScope other)
        {
            if (!root || !(scope.Root.transform.IsChildOf(root.transform) || root.transform.IsChildOf(scope.Root.transform))) return false;
            // Only one common parent inventory can prove pending peers disjoint.
            return !scope.SharesInventory(other) || scope.Renderers.Any(renderer => other.Renderers.Contains(renderer));
        }

        public sealed partial class CameraAttachment
        {
            // Internal compatibility plans supply exact peer ownership and a shared parent
            // inventory. Public whole-root registrations retain their existing contract.
            internal Registration RegisterPreparedRendererGroup(LoadedCurrentUrpForwardBundle bundle,
                PreparedForwardRootPlan plan, IReadOnlyDictionary<Renderer, bool> authoredForceOff,
                CancellationToken cancellationToken = default)
                => client.host.Mutate(() =>
                {
                    CheckOpen();
                    if (plan == null || !plan.Scope.IsRendererGroup)
                        throw new ArgumentException("An exact prepared renderer-group plan is required.", nameof(plan));
                    return client.host.RegisterPrepared(this, plan.Scope.Root, bundle, authoredForceOff,
                        cancellationToken, suppliedPlan: plan);
                });
        }

        public sealed partial class CameraSet
        {
            internal CameraSetRegistration RegisterPreparedRendererGroup(LoadedCurrentUrpForwardBundle bundle,
                PreparedForwardRootPlan plan, IReadOnlyDictionary<Renderer, bool> authoredForceOff,
                CancellationToken cancellationToken = default)
                => client.host.Mutate(() =>
                {
                    if (plan == null || !plan.Scope.IsRendererGroup)
                        throw new ArgumentException("An exact prepared ordinary renderer-group plan is required.", nameof(plan));
                    return RegisterCore(plan.Scope.Root, bundle?.Prepared.OriginalConversion, bundle?.ShaderReports,
                        cancellationToken, true, bundle, authoredForceOff, suppliedPlan: plan);
                });
        }

        public sealed partial class PreparedCameraSet
        {
            internal Registration RegisterPreparedRendererGroup(LoadedCurrentUrpForwardBundle bundle,
                PreparedForwardRootPlan plan, IReadOnlyDictionary<Renderer, bool> authoredForceOff,
                CancellationToken cancellationToken = default)
                => client.host.Mutate(() =>
                {
                    CheckOpen(); cancellationToken.ThrowIfCancellationRequested();
                    if (plan == null || !plan.Scope.IsRendererGroup || plan.Kind != PreparedForwardRootPlanKind.PreparedCameraSet
                        || plan.PreparedCameraRoles == null)
                        throw new ArgumentException("An exact prepared camera-cohort renderer-group plan is required.", nameof(plan));
                    return RegisterPlan(plan.Scope.Root, bundle, plan, plan.PreparedCameraRoles, authoredForceOff, cancellationToken);
                });
        }
    }
}
