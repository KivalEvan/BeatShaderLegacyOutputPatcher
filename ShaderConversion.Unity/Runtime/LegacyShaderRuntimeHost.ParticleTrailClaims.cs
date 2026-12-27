using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LegacyShaderRuntimeHost
    {
        private static readonly Dictionary<Renderer, RetainedStockCameraSetRegistration> RetainedStockParticleClaims
            = new Dictionary<Renderer, RetainedStockCameraSetRegistration>();
        internal static void ClaimRetainedStockParticle(Renderer renderer, RetainedStockCameraSetRegistration owner)
        {
            if (!renderer || owner == null || RetainedStockParticleClaims.ContainsKey(renderer))
                throw new NotSupportedException("Each native particle trail requires its one exact registration owner.");
            RetainedStockParticleClaims.Add(renderer, owner);
        }
        internal static void ReleaseRetainedStockParticle(Renderer renderer, RetainedStockCameraSetRegistration owner)
        {
            if (ReferenceEquals(renderer, null)) return;
            if (RetainedStockParticleClaims.TryGetValue(renderer, out var actual) && ReferenceEquals(actual, owner))
                RetainedStockParticleClaims.Remove(renderer);
        }
        private static bool OwnsRetainedStockParticle(Renderer renderer)
        {
            if (!renderer || !RetainedStockParticleClaims.TryGetValue(renderer, out var owner)
                || owner.IsDisposed || !owner.Set.registrations.Contains(owner)
                || !owner.ParticleTrails.Any(particle => ReferenceEquals(particle.Renderer, renderer) && !particle.IsReleased)) return false;
            // One stable Material publication belongs to the source set. Only that
            // set's current camera exposes it; it has no per-view Material handles.
            return renderer.forceRenderingOff || owner.Set.views.Values.Any(view =>
                RetainedStockCameraClaims.TryGetValue(view.Camera, out var actual) && ReferenceEquals(actual, view));
        }
    }
}
