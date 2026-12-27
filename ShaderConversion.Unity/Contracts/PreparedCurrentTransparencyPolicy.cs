namespace ShaderConversion.Unity
{
    /// <summary>Explicit scheduling policy for exact prepared current-engine Material roles.</summary>
    public enum PreparedCurrentTransparencyPolicy
    {
        /// <summary>Preserve the existing opaque-only current-forward admission.</summary>
        RequireOpaque,
        /// <summary>Allow separately authenticated static premultiplied owners on the native stock transparent continuation.</summary>
        /// <remarks>No manual-transparent composition, skinned geometry, shadow demand or whole-report fulfillment is granted.</remarks>
        StockPremultipliedStatic,
        /// <summary>Also allow original SkinnedMeshRenderer arrays with qualified opaque current passes or the native stock transparent continuation.</summary>
        /// <remarks>Explicit original-renderer ownership; no copied geometry, skeleton, manual draw or whole-report admission.</remarks>
        StockPremultipliedStaticAndSkinned
    }
}
