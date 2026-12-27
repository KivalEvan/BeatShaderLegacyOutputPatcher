using System;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // Only the runtime can issue this certificate from its live original-depth list.
    // It distinguishes deliberate depth-owner suppression from caller-hidden content.
    internal sealed class PreviewCurrentUrpForwardDepthVisibility
    {
        private readonly PreviewOriginalOpaqueDepthRegistration depth;
        private readonly PreviewCurrentUrpForwardProfile profile;
        private readonly GameObject root;
        private readonly Renderer renderer;
        private readonly Material material;
        private readonly int slot;
        internal PreviewCurrentUrpForwardDepthVisibility(PreviewOriginalOpaqueDepthRegistration depth,
            PreviewCurrentUrpForwardProfile profile, GameObject root, Renderer renderer, Material material, int slot)
        {
            this.depth = depth; this.profile = profile; this.root = root;
            this.renderer = renderer; this.material = material; this.slot = slot;
            if (!IsCurrent) throw new NotSupportedException("Current forward requires a live exact original-depth suppression owner.");
        }
        internal bool IsCurrent
        {
            get
            {
                if (depth.IsSuspended || depth.IsReleased) return false;
                depth.ValidateSource(); profile.ValidateDepth(depth);
                if (!root || depth.PreviewRoot != root || !renderer || depth.Source.DrawRenderer != renderer
                    || depth.Source.Material != material || depth.Source.Slot != slot
                    || !renderer.forceRenderingOff || !depth.Source.AllowsManualRenderer)
                    throw new NotSupportedException("Current forward lost its exact owned-depth root/renderer/Material/slot suppression certificate.");
                return true;
            }
        }
    }
}
