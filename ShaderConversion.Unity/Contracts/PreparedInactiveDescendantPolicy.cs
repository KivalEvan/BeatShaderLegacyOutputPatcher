namespace ShaderConversion.Unity
{
    /// <summary>Explicit ownership policy for non-drawing static descendants of a prepared root.</summary>
    public enum PreparedInactiveDescendantPolicy
    {
        /// <summary>Every renderer retains its ordinary complete-role admission requirements.</summary>
        RequireAllRenderers = 0,
        /// <summary>Pin exact mapped static MeshRenderers and inactive TrailRenderers below an inactive activeSelf node strictly below the root.</summary>
        /// <remarks>The root's own inactivity never qualifies. A deferred TrailRenderer retains its original Material/Shader identity
        /// with or without a conversion report. Deferred renderers stay suppressed; activation or mutation holds the root.</remarks>
        DeferStaticMeshRenderers = 1,
        /// <summary>Also pin exact mapped static descendants with a disabled renderer, an empty Mesh or a live MeshFilter with no assigned Mesh, and inactive TrailRenderers with pinned Material/Shader identity.</summary>
        /// <remarks>An empty Mesh has zero vertices and zero indices in every actual submesh. Includes inactive-descendant deferral;
        /// root inactivity alone never qualifies. Activation, Mesh replacement or geometry growth holds the root before culling;
        /// no deferred draw or inputs are supplied.</remarks>
        DeferNonDrawingStaticMeshRenderers = 2
    }
}
