namespace ShaderConversion.Unity
{
    /// <summary>Optional verification of original native vector-array producers shared by both physical camera views.</summary>
    /// <remarks>This capability extends INativeShaderResources without changing existing implementers. CanSupportXrArray must
    /// establish the complete reported layout and original producer semantics, including coordinate space and view invariance;
    /// matching names, sizes or current values alone are insufficient. It grants no renderer, camera, selector or input-bank admission.
    /// The inherited ValidateFrame must verify that the same original words are current for the supplied exact camera and frame,
    /// with its eligible original producer, during both recording and queued submission. It must reject missing, stale or changed
    /// ownership. Neither method may create replacement values or mutate registrations. Calls use Unity's creating main thread;
    /// the consumer retains this borrowed verifier and its producer through every registration release. Failure returns an actionable
    /// reason or throws NotSupportedException from ValidateFrame. GPU and both-eye delivery remain independently unverified.</remarks>
    public interface IXrNativeGlobalArrayResources : INativeShaderResources
    {
        /// <summary>Checks original, view-invariant producer support for the complete native array requirement without allocating resources.</summary>
        /// <param name="requirement">The unchanged native buffer layout and semantics for every non-material member.</param>
        /// <param name="reason">Actionable rejection, or null on success.</param>
        /// <returns>True only for an implemented original producer whose identical values apply to both physical views.</returns>
        bool CanSupportXrArray(ShaderRuntimeRequirement requirement, out string reason);
    }
}
