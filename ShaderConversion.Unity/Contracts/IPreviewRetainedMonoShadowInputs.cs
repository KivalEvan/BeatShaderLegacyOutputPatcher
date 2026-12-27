using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Both source-MONO shapes share the same actual atlas scheduling and deferred ownership.
    internal interface IPreviewRetainedMonoShadowInputs
    {
        PreviewMonoShaderRegistration.Draw CameraDraw { get; }
        bool IsReleased { get; }
        bool IsCurrent { get; }
        void Validate(string phase);
        bool Casts(Camera camera, Light light, bool lightLayers);
        void CollectBuffers(int cascade, List<GraphicsBuffer> buffers);
        void Upload(UnsafeCommandBuffer command, Camera camera, VisibleLight visible, int lightIndex, ShadowSliceData slice,
            int cascade, int cascadeCount, int width, int height);
        void Submit(RasterCommandBuffer command, int cascade);
        void Executed();
        void Skipped(string reason);
        void Retire();
        bool TryRelease();
        IReadOnlyDictionary<string, object> Diagnostics();
    }
}
