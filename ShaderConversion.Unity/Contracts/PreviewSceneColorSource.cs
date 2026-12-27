namespace ShaderConversion.Unity
{
    /// <summary>The camera color supplied to a converted effect's original capture sampler.</summary>
    public enum PreviewSceneColorSource
    {
        /// <summary>Copy the controlled color at the effect's named first use or per-object continuation.</summary>
        ControlledFirstUse,
        /// <summary>Use URP's opaque texture, excluding transparent objects and earlier controlled effects.</summary>
        /// <remarks>This intentionally changes GrabPass timing. Matching 2D/array samplers borrow URP's texture;
        /// a packed stereo sampler shares one additional packing copy per camera frame.</remarks>
        UrpOpaqueTexture
    }
}
