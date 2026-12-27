using Newtonsoft.Json.Linq;
using ShaderConversion.Unity;
using UnityEngine;

namespace AssetBundlePreview
{
    internal sealed class PreviewVertexOffscreenRegistration
    {
        private readonly PreparedVertexOffscreenRegistration registration;

        internal PreviewVertexOffscreenRegistration(GameObject root, PreviewLoadedBundle loaded,
            Camera display, LegacyShaderRuntimeHost.Client client)
        {
            registration = loaded.RegisterVertexOffscreen(client, display.depth, 1, root);
            registration.SetEnabled(root.activeInHierarchy);
        }

        internal bool IsReady => registration.SubmittedFrames != 0 || registration.Error != null;
        internal void SetVisible(bool visible) => registration.SetEnabled(visible);
        internal bool PumpRetirement()
        {
            registration.Dispose();
            return registration.IsReleased;
        }

        internal JObject Capture() => new JObject
        {
            ["status"] = registration.Error != null ? "held" : registration.SubmittedFrames == 0 ? "pending" : "submitted",
            ["reason"] = registration.Error, ["cameraId"] = registration.CameraId, ["textureId"] = registration.Target.GetInstanceID(),
            ["submittedFrames"] = registration.SubmittedFrames, ["lastSubmittedFrame"] = registration.LastSubmittedFrame
        };
    }
}
