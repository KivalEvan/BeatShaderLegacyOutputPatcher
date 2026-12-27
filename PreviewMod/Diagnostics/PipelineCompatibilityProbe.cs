using System;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace AssetBundlePreview
{
    // Observations only: this probe does not configure XR, change shader globals, or modify the renderer.
    internal static class PipelineCompatibilityProbe
    {
        internal static JObject Capture(Camera camera)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            var result = new JObject
            {
                ["pipelineAssetType"] = pipeline == null ? null : pipeline.GetType().FullName,
                ["pipelineAssetName"] = pipeline == null ? null : pipeline.name,
                ["xrStereoRenderingMode"] = XRSettings.stereoRenderingMode.ToString(),
                ["xrDeviceActive"] = XRSettings.isDeviceActive,
                ["xrLoadedDevice"] = XRSettings.loadedDeviceName,
                ["stereoInstancingKeyword"] = Shader.IsKeywordEnabled("STEREO_INSTANCING_ON"),
                ["legacyStereoKeyword"] = Shader.IsKeywordEnabled("UNITY_SINGLE_PASS_STEREO"),
                ["shaderGlobalValues"] = new JObject(),
                ["shaderGlobalTextures"] = new JObject(),
                ["globalGetterBoundary"] = "Shader.GetGlobal values do not establish the contents of Unity-owned constant buffers."
            };
            foreach (var name in new[] { "_WorldSpaceCameraPos", "_ProjectionParams", "_ScreenParams", "_ZBufferParams", "unity_OrthoParams", "_LightColor0", "_WorldSpaceLightPos0", "_MainLightColor", "_MainLightPosition" })
            {
                var value = Shader.GetGlobalVector(name);
                result["shaderGlobalValues"][name] = new JArray(value.x, value.y, value.z, value.w);
            }
            foreach (var name in new[] { "_CameraDepthTexture", "_CameraOpaqueTexture", "_GrabTexture", "_MainLightShadowmapTexture" })
            {
                var texture = Shader.GetGlobalTexture(name);
                result["shaderGlobalTextures"][name] = texture == null ? null : new JObject
                {
                    ["name"] = texture.name, ["type"] = texture.GetType().FullName,
                    ["dimension"] = texture.dimension.ToString(), ["width"] = texture.width, ["height"] = texture.height,
                    ["arrayDepth"] = texture is RenderTexture renderTexture ? renderTexture.volumeDepth : 1
                };
            }
            if (pipeline != null)
            {
                var renderGraph = pipeline.GetType().GetProperty("enableRenderGraph", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (renderGraph != null && renderGraph.PropertyType == typeof(bool))
                    result["assetEnableRenderGraph"] = (bool)renderGraph.GetValue(pipeline, null);
            }
            if (camera != null && camera.stereoEnabled)
            {
                result["leftEyeWorldPosition"] = Position(camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left).inverse);
                result["rightEyeWorldPosition"] = Position(camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right).inverse);
            }
            return result;
        }

        private static JArray Position(Matrix4x4 matrix)
        {
            var position = matrix.GetColumn(3);
            return new JArray(position.x, position.y, position.z);
        }
    }
}
