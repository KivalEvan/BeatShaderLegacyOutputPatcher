using UnityEngine;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    /// <summary>Consumer-owned observation of the final current-camera bloom prepass publication.</summary>
    /// <remarks>Calls run on Unity's main thread. The producer must publish its genuine Texture2D as the RenderGraph global
    /// _BloomPrePassTexture. Observe the final camera publication, excluding temporary, mirror and other-camera state.
    /// Keep its camera, parameters and borrowed texture descriptor unchanged through the consuming pass; reusing a publication
    /// sequence does not permit a changed observation. The producer retains the texture and invalidates released observations.
    /// A CPU Shader global getter, matching dimensions or a prior-frame texture does not establish this contract.</remarks>
    public interface ICurrentBloomFogSource
    {
        /// <summary>Checks that the exact producer observation is implemented without claiming current-frame availability.</summary>
        /// <param name="reason">Actionable rejection, or null on success.</param>
        /// <returns>True when this source can observe the required producer.</returns>
        bool CanSupportBloomFog(out string reason);

        /// <summary>Requires the final publication for this exact camera-data object and current frame.</summary>
        /// <param name="camera">Borrowed current RenderGraph camera context; do not substitute the Camera overload's matrices.</param>
        /// <returns>A borrowed immutable observation valid only through the consuming pass. Never release its texture.</returns>
        /// <exception cref="System.NotSupportedException">Publication, camera, resource or lifetime cannot be established.</exception>
        CurrentBloomFogFrame RequireBloomFogFrame(UniversalCameraData camera);
    }

    /// <summary>Observed producer arguments and resource identity for one camera's final bloom prepass publication.</summary>
    /// <remarks>This supplies no ownership or rendering admission. The adapter independently checks the current context,
    /// texture shape/origin, symmetric horizontal eye mapping and original material ownership before using these values.</remarks>
    public sealed class CurrentBloomFogFrame
    {
        /// <summary>Creates a borrowed observation; all values must come from the same completed producer publication.</summary>
        /// <param name="camera">Exact UniversalCameraData used by the producer.</param>
        /// <param name="frame">Unity Time.frameCount at publication.</param>
        /// <param name="publication">Positive source-owned sequence identifying this publication.</param>
        /// <param name="texture">Actual graph destination, never a substitute, copy or legacy persistent-texture field.</param>
        /// <param name="textureOrigin">Actual RenderGraph UV origin of that destination.</param>
        /// <param name="ratio">Final producer texture-to-screen coordinate ratio, not a ratio of pixel dimensions.</param>
        /// <param name="eyeOffsets">Final horizontal left/right offsets in xy and vertical left/right offsets in zw.</param>
        /// <param name="fogValues">Observed offset, attenuation, height start and height from the same producer's initialized fog source; null when it did not publish.</param>
        public CurrentBloomFogFrame(UniversalCameraData camera, int frame, long publication, RenderTexture texture,
            TextureUVOrigin textureOrigin, Vector2 ratio, Vector4 eyeOffsets, Vector4? fogValues = null)
        {
            Camera = camera; Frame = frame; Publication = publication; Texture = texture;
            TextureOrigin = textureOrigin; Ratio = ratio; EyeOffsets = eyeOffsets;
            FogValues = fogValues;
        }
        /// <summary>Borrowed original producer context.</summary>
        public UniversalCameraData Camera { get; }
        /// <summary>Unity frame number.</summary>
        public int Frame { get; }
        /// <summary>Source-owned publication sequence.</summary>
        public long Publication { get; }
        /// <summary>Borrowed graph destination.</summary>
        public RenderTexture Texture { get; }
        /// <summary>Observed graph UV origin.</summary>
        public TextureUVOrigin TextureOrigin { get; }
        /// <summary>Observed final coordinate ratio.</summary>
        public Vector2 Ratio { get; }
        /// <summary>Observed final horizontal xy and vertical zw offsets.</summary>
        public Vector4 EyeOffsets { get; }
        /// <summary>Observed offset, attenuation, height start and height, or null without a publication witness.</summary>
        public Vector4? FogValues { get; }
    }
}
