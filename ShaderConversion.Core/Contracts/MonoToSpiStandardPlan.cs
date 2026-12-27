using System;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original SM4 Standard viewer bindings and the two source camera semantic slots.</summary>
    /// <remarks>
    /// The caller must independently qualify the exact source version, complete pass/feature links, metadata and envelopes.
    /// Vertex source camera/144 has Float32 camera.xyz at byte64 and frame/368 has VP at272. Shadow-fade fragments
    /// have the same camera field and V at144; fragments without those fields leave both slots null. The frame slot
    /// becomes native UnityStereoViewBuffer/1056, with VP[2] at512 or V[2] at256 and camera.xyz[2] at1024.
    /// Original camera groups, projection scalars, material/native words, resources and all other arithmetic remain intact.
    /// Screen attenuation alone may request a per-eye Texture2DArray. No values, native producer or runtime admission are supplied.
    /// </remarks>
    public sealed class MonoToSpiStandardPlan
    {
        /// <summary>Retains an immutable original binding plan and copies the nullable source slot identifiers.</summary>
        /// <param name="source">Original vertex1 or fragment0 bindings with complete readable masks and original resource dimensions.</param>
        /// <param name="cameraBuffer">Original camera slot, or null only for a fragment without camera/frame reads.</param>
        /// <param name="frameBuffer">Original VP or V slot, paired with the camera slot; never a shadow light projection.</param>
        /// <exception cref="ArgumentNullException">The source plan is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A stage or provided slot is outside its supported range.</exception>
        public MonoToSpiStandardPlan(ProgramRetargetingPlan source, int? cameraBuffer, int? frameBuffer)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
            if (source.Stage < 0 || source.Stage > 1 || cameraBuffer < 0 || cameraBuffer >= 15 || frameBuffer < 0 || frameBuffer >= 15)
                throw new ArgumentOutOfRangeException();
            CameraBuffer = cameraBuffer; FrameBuffer = frameBuffer;
        }
        /// <summary>Immutable original stage, complete native sizes/readable masks, texture and sampler bindings.</summary>
        public ProgramRetargetingPlan Source { get; }
        /// <summary>Original camera register; only camera.xyz reads move, while its complete group is preserved.</summary>
        public int? CameraBuffer { get; }
        /// <summary>Original viewer VP or shadow-fade V register, reused for the native per-eye frame group.</summary>
        public int? FrameBuffer { get; }
    }
}
