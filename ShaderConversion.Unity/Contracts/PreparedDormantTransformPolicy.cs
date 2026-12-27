namespace ShaderConversion.Unity
{
    /// <summary>Local-transform permission for certified non-drawing static descendants; independent of deferral eligibility.</summary>
    public enum PreparedDormantTransformPolicy
    {
        /// <summary>Preserve the existing captured local-transform requirements, including the empty-geometry exception.</summary>
        Fixed = 0,
        /// <summary>Allow local position, rotation and scale changes while preserving parent, activity and structural ownership.</summary>
        /// <remarks>No deferred draw or Shader inputs are supplied. Other owners retain their stricter transform requirements.</remarks>
        AllowLocalMotion = 1
    }
}
