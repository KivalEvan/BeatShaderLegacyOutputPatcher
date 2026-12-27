namespace ShaderConversion.Unity
{
    /// <summary>Controls the scope of a retained stock root-owned failure discovered before native culling.</summary>
    public enum RetainedStockFailureIsolationPolicy
    {
        /// <summary>Keep the existing permanent camera-view hold for every failure.</summary>
        StrictView,
        /// <summary>Abort the current camera, then detach a failed root outside rendering. Shared and later failures still hold the view.</summary>
        QuarantineRootBeforeCull
    }
}
