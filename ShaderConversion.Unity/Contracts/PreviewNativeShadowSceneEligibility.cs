using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal static class PreviewNativeShadowSceneEligibility
    {
        // This conservative pre-cull gate prevents a companion entering an unsupported punctual
        // shadow pass. The rendering pass independently validates URP's actual selected main light.
        internal static bool Allows(Camera camera, int layer, out string status)
        {
            // URP 17.3's offscreen Depth target path records native main shadows before custom
            // BeforeRenderingShadows passes. Shadowmap targets are also outside this color-camera route.
            if (camera.targetTexture && IsDepthOnlyTarget(camera.targetTexture.format))
            { status = "OffscreenDepthOnlyTargetUnsupported"; return false; }
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (!asset || !asset.supportsMainLightShadows || asset.shadowDistance <= 0)
            { status = "NoCurrentUrpMainLightShadowDemand"; return false; }
            if (camera.TryGetComponent<UniversalAdditionalCameraData>(out var data) && data.renderType != CameraRenderType.Base)
            { status = "OverlayCameraUnsupported"; return false; }
            bool demand = false;
            var lights = OriginalShadowDemandScope.SnapshotActiveSceneLights();
            for (int index = 0; index < lights.Count; index++)
            {
                var light = lights[index];
                if (!light.isActiveAndEnabled || light.shadows == LightShadows.None || light.shadowStrength <= 0
                    || (light.cullingMask & (1 << layer)) == 0) continue;
                if (light.type != LightType.Directional || light.shadows != LightShadows.Hard || light.cookie)
                { status = "UnsupportedCurrentShadowLight"; return false; }
                var bias = light.TryGetComponent<UniversalAdditionalLightData>(out var extra) && extra.usePipelineSettings
                    ? new Vector2(asset.shadowDepthBias, asset.shadowNormalBias) : new Vector2(light.shadowBias, light.shadowNormalBias);
                if (!Finite(bias.x) || !Finite(bias.y) || bias.x != 0 || bias.y != 0)
                { status = "NonzeroOrNonfiniteCurrentDirectionalBias"; return false; }
                demand = true;
            }
            status = demand ? "NativeDirectionalCandidate" : "NoCurrentDirectionalShadowDemand";
            return demand;
        }
        internal static bool IsDepthOnlyTarget(RenderTextureFormat format)
            => format == RenderTextureFormat.Depth || format == RenderTextureFormat.Shadowmap;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
