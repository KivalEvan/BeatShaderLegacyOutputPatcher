using System;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original MONO static/procedural particle vertex and paired fragment contracts.</summary>
    /// <remarks>The caller qualifies complete source metadata, selectors and envelopes. Native structured data,
    /// base bits, capture, light/view projection, paired draw delivery and runtime admission remain unfulfilled.</remarks>
    public sealed class MonoProceduralParticleVertexPlan
    {
        /// <summary>Retains immutable original plans and explicit original pass features.</summary>
        /// <param name="vertex">Original vertex plan, with stereo adaptation disabled.</param>
        /// <param name="fragment">Original paired fragment plan, with stereo adaptation disabled.</param>
        /// <param name="frameRegister">Original UnityPerFrame constant-buffer slot.</param>
        /// <param name="shadowCaster">Retain original light/face/slice projection as compatibility MONO.</param>
        /// <param name="alphaBlend">Original alpha-blend selector.</param>
        /// <param name="cubeShadow">Original cube-shadow selector; false uses depth-shadow bias.</param>
        /// <param name="softParticles">Original ForwardBase soft-coordinate selector.</param>
        /// <exception cref="ArgumentNullException">A source plan is null.</exception>
        /// <exception cref="ArgumentException">Source dispatch or features are inconsistent.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Frame slot is outside0..14.</exception>
        public MonoProceduralParticleVertexPlan(ProgramRetargetingPlan vertex, ProgramRetargetingPlan fragment,
            int frameRegister, bool shadowCaster, bool alphaBlend, bool cubeShadow, bool softParticles)
            : this(vertex, fragment, frameRegister, shadowCaster, alphaBlend, cubeShadow, softParticles, false) { }

        /// <summary>Retains immutable original plans and the authored alpha-blend color-overlay family.</summary>
        /// <param name="vertex">Original vertex plan, with stereo adaptation disabled.</param>
        /// <param name="fragment">Original paired fragment plan, with stereo adaptation disabled.</param>
        /// <param name="frameRegister">Original UnityPerFrame constant-buffer slot.</param>
        /// <param name="shadowCaster">Retain original light/face/slice projection as compatibility MONO.</param>
        /// <param name="alphaBlend">Original alpha-blend selector.</param>
        /// <param name="cubeShadow">Original cube-shadow selector; false uses depth-shadow bias.</param>
        /// <param name="softParticles">Original ForwardBase soft-coordinate selector.</param>
        /// <param name="colorOverlay">Original alpha-blend color-overlay selector; its fragment arithmetic remains intact.</param>
        /// <exception cref="ArgumentNullException">A source plan is null.</exception>
        /// <exception cref="ArgumentException">Source dispatch or features are inconsistent.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Frame slot is outside0..14.</exception>
        public MonoProceduralParticleVertexPlan(ProgramRetargetingPlan vertex, ProgramRetargetingPlan fragment,
            int frameRegister, bool shadowCaster, bool alphaBlend, bool cubeShadow, bool softParticles, bool colorOverlay)
        {
            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (frameRegister < 0 || frameRegister >= 15) throw new ArgumentOutOfRangeException(nameof(frameRegister));
            if (vertex.Stage != 1 || fragment.Stage != 0 || vertex.StereoInstancing || fragment.StereoInstancing
                || fragment.ProceduralParticle != null || shadowCaster && softParticles || !shadowCaster && cubeShadow || colorOverlay && !alphaBlend)
                throw new ArgumentException("Original MONO particle dispatch/features are inconsistent.");
            Vertex = vertex; Fragment = fragment; FrameRegister = frameRegister;
            ShadowCaster = shadowCaster; AlphaBlend = alphaBlend; CubeShadow = cubeShadow; SoftParticles = softParticles;
            ColorOverlay = colorOverlay;
        }
        /// <summary>Immutable original vertex metadata plan.</summary>
        public ProgramRetargetingPlan Vertex { get; }
        /// <summary>Immutable original paired fragment metadata plan.</summary>
        public ProgramRetargetingPlan Fragment { get; }
        /// <summary>Original UnityPerFrame slot, in constant-buffer registers.</summary>
        public int FrameRegister { get; }
        /// <summary>True retains original shadow projection and entry instance IDs.</summary>
        public bool ShadowCaster { get; }
        /// <summary>Original alpha-blend selector.</summary>
        public bool AlphaBlend { get; }
        /// <summary>Original cube-shadow bias/clamp selector.</summary>
        public bool CubeShadow { get; }
        /// <summary>Original compiled projected/depth-coordinate path; no depth resource is invented.</summary>
        public bool SoftParticles { get; }
        /// <summary>Original alpha-blend color-overlay selector; its fragment remains unchanged.</summary>
        public bool ColorOverlay { get; }
    }
}
