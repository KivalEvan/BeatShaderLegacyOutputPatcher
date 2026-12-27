using UnityEngine;

namespace ShaderConversion.Unity
{
    // Native owners participate in URP culling; the legacy manual atlas service stays separate.
    internal interface IPreviewNativeShadowRendererInputs : IPreviewRetainedMonoShadowInputs
    {
        bool NativeRenderingEnabled { get; }
        void BeforeCameraCull(Camera camera);
        void CloseCamera();
    }
}
