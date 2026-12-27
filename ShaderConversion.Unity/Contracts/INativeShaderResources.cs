using System.Collections.Generic;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Consumer-owned verification of preserved native game properties and resources.</summary>
    /// <remarks>The adapter neither creates nor owns this provider. Calls run on the Unity main thread.
    /// Keep authored material and renderer overrides and Unity's native property resolution. Never replace a reported native group with a custom constant buffer.</remarks>
    public interface INativeShaderResources
    {
        /// <summary>Checks whether the complete reported native contract has an implemented source provider, without creating resources.</summary>
        /// <param name="requirement">A NativeGlobalBuffer or NativeGlobalTexture requirement. Validate its exact layout, semantics and resource meaning, not just its binding name.</param>
        /// <param name="reason">Actionable rejection, or null on success.</param>
        /// <returns>True when all non-material members or the exact texture contract can be supplied. This does not prove current-frame availability.</returns>
        bool CanSupport(ShaderRuntimeRequirement requirement, out string reason);

        /// <summary>Requires every supplied native contract to be fulfilled for the current camera frame before drawing.</summary>
        /// <param name="camera">The adapter's live target camera.</param>
        /// <param name="requirements">Deduplicated contracts for the selected native shader identities. Borrowed for this call; do not mutate them.</param>
        /// <exception cref="System.NotSupportedException">A producer, exact resource, current-frame value or source contract is unavailable.</exception>
        /// <remarks>Called during both opaque and transparent rendering. Verify producer freshness and source meaning; a matching dimension, stale global or default texture is not fulfillment.
        /// A normal return records only consumer verification, not GPU or visual correctness. Do not mutate adapter registrations from this callback.</remarks>
        void ValidateFrame(Camera camera, IReadOnlyList<ShaderRuntimeRequirement> requirements);
    }
}
