using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.XR;

namespace AssetBundlePreview
{
    internal static class PreviewDiagnostics
    {
        internal static JObject Environment() => new JObject
        {
            ["gameVersion"] = Application.version, ["unityVersion"] = Application.unityVersion,
            ["graphicsApi"] = SystemInfo.graphicsDeviceType.ToString(), ["graphicsDevice"] = SystemInfo.graphicsDeviceName,
            ["xrEnabled"] = XRSettings.enabled, ["screenWidth"] = Screen.width, ["screenHeight"] = Screen.height,
            ["colorSpace"] = QualitySettings.activeColorSpace.ToString(),
            ["legacyLightingGlobalKeywords"] = new JObject
            {
                ["LIGHTPROBE_SH"] = Shader.IsKeywordEnabled("LIGHTPROBE_SH"),
                ["VERTEXLIGHT_ON"] = Shader.IsKeywordEnabled("VERTEXLIGHT_ON")
            }
        };

        internal static JObject CameraInfo(Camera camera) => new JObject
        {
            ["path"] = Path(camera.transform), ["scene"] = camera.gameObject.scene.name,
            ["instanceId"] = camera.GetInstanceID(), ["enabled"] = camera.enabled,
            ["active"] = camera.gameObject.activeInHierarchy, ["stereoEnabled"] = camera.stereoEnabled,
            ["position"] = Vector(camera.transform.position), ["rotation"] = Rotation(camera.transform.rotation),
            ["forward"] = Vector(camera.transform.forward), ["up"] = Vector(camera.transform.up),
            ["cullingMask"] = camera.cullingMask, ["depth"] = camera.depth,
            ["pixelWidth"] = camera.pixelWidth, ["pixelHeight"] = camera.pixelHeight,
            ["fieldOfView"] = camera.fieldOfView, ["orthographic"] = camera.orthographic,
            ["renderingPath"] = camera.actualRenderingPath.ToString(), ["targetDisplay"] = camera.targetDisplay,
            ["targetTexture"] = camera.targetTexture == null ? null : camera.targetTexture.name
        };

        internal static JObject Pose(Transform transform) => new JObject
        {
            ["position"] = Vector(transform.position), ["rotation"] = Rotation(transform.rotation),
            ["localPosition"] = Vector(transform.localPosition), ["localRotation"] = Rotation(transform.localRotation),
            ["localScale"] = Vector(transform.localScale), ["lossyScale"] = Vector(transform.lossyScale)
        };

        internal static JArray Renderers(GameObject root, bool meshRenderersOnly = false)
        {
            return new JArray(root.GetComponentsInChildren<Renderer>(true)
                .Where(renderer => !meshRenderersOnly || renderer is MeshRenderer).Select(renderer => new JObject
            {
            ["path"] = Path(renderer.transform), ["instanceId"] = renderer.GetInstanceID(), ["enabled"] = renderer.enabled,
            ["rendererType"] = renderer.GetType().Name,
            ["active"] = renderer.gameObject.activeInHierarchy, ["layer"] = renderer.gameObject.layer,
            ["renderingLayerMask"] = renderer.renderingLayerMask, ["forceRenderingOff"] = renderer.forceRenderingOff,
            ["layerName"] = LayerMask.LayerToName(renderer.gameObject.layer),
            ["boundsCenter"] = Vector(renderer.bounds.center), ["boundsSize"] = Vector(renderer.bounds.size),
            ["rendererLocalToWorldMatrix"] = Matrix(renderer.localToWorldMatrix),
            ["transformLocalToWorldMatrix"] = Matrix(renderer.transform.localToWorldMatrix),
            ["isPartOfStaticBatch"] = renderer.isPartOfStaticBatch,
            ["staticBatchRootTransformObservation"] = "Unavailable: target Renderer.staticBatchRootTransform getter is internal; no public readable accessor.",
            ["materials"] = new JArray(renderer.sharedMaterials.Select(MaterialInfo)),
            ["particleProfile"] = renderer is ParticleSystemRenderer particle ? ParticleProfile(particle) : null,
            ["lineProfile"] = renderer is LineRenderer line ? LineProfile(line) : null
            }));
        }

        private static JObject LineProfile(LineRenderer renderer) => new JObject
        {
            ["generateLightingData"] = renderer.generateLightingData, ["positionCount"] = renderer.positionCount,
            ["alignment"] = renderer.alignment.ToString(), ["useWorldSpace"] = renderer.useWorldSpace,
            ["loop"] = renderer.loop, ["textureMode"] = renderer.textureMode.ToString(),
            ["shadowCastingMode"] = renderer.shadowCastingMode.ToString(), ["receiveShadows"] = renderer.receiveShadows
        };

        private static JObject ParticleProfile(ParticleSystemRenderer renderer)
        {
            var system = renderer.GetComponent<ParticleSystem>();
            var streams = new List<ParticleSystemVertexStream>();
            var trailStreams = new List<ParticleSystemVertexStream>();
            renderer.GetActiveVertexStreams(streams);
            renderer.GetActiveTrailVertexStreams(trailStreams);
            var meshes = new Mesh[renderer.meshCount];
            int meshCount = renderer.GetMeshes(meshes);
            bool dormantTrail = system && !system.trails.enabled;
            return new JObject
            {
                ["renderMode"] = renderer.renderMode.ToString(), ["alignment"] = renderer.alignment.ToString(),
                ["enableGPUInstancing"] = renderer.enableGPUInstancing, ["meshCount"] = meshCount,
                ["activeStreams"] = new JArray(streams.Select(stream => stream.ToString())),
                ["activeTrailStreams"] = new JArray(trailStreams.Select(stream => stream.ToString())),
                // The shared slot is sufficient for a disabled trail. Avoid an unnecessary
                // native trail getter during source diagnostics.
                ["trailMaterial"] = MaterialInfo(dormantTrail
                    ? renderer.sharedMaterials.ElementAtOrDefault(1) : renderer.trailMaterial),
                ["trailMaterialObservation"] = dormantTrail ? "shared-slot-1-disabled-trails" : "native-trail-getter",
                ["simulationSpace"] = system ? system.main.simulationSpace.ToString() : null,
                ["scalingMode"] = system ? system.main.scalingMode.ToString() : null,
                ["maxParticles"] = system ? (int?)system.main.maxParticles : null,
                ["trailsEnabled"] = system ? (bool?)system.trails.enabled : null,
                ["trailMode"] = system ? system.trails.mode.ToString() : null,
                ["trailGenerateLightingData"] = system ? (bool?)system.trails.generateLightingData : null,
                ["sortMode"] = renderer.sortMode.ToString(), ["sortingLayerId"] = renderer.sortingLayerID,
                ["sortingOrder"] = renderer.sortingOrder, ["rendererPriority"] = renderer.rendererPriority,
                ["meshes"] = new JArray(meshes.Take(meshCount).Select(mesh => mesh ? new JObject
                {
                    ["name"] = mesh.name, ["instanceId"] = mesh.GetInstanceID(),
                    ["vertexCount"] = mesh.vertexCount, ["submeshCount"] = mesh.subMeshCount,
                    ["vertexAttributes"] = new JArray(mesh.GetVertexAttributes().Select(attribute => new JObject
                    {
                        ["attribute"] = attribute.attribute.ToString(), ["format"] = attribute.format.ToString(),
                        ["dimension"] = attribute.dimension, ["stream"] = attribute.stream
                    }))
                } : null))
            };
        }

        internal static void CaptureNoGeometryParticleMaterials(JObject diagnostics, string stage,
            ParticleSystemRenderer source, ParticleSystemRenderer clone = null,
            Material[] sourceMaterials = null, Material[] cloneMaterials = null)
        {
            if (!(diagnostics["noGeometryParticleMaterialStages"] is JArray stages))
                diagnostics["noGeometryParticleMaterialStages"] = stages = new JArray();
            stages.Add(new JObject
            {
                ["stage"] = stage, ["frame"] = Time.frameCount,
                ["source"] = ParticleMaterialState(source, sourceMaterials),
                ["clone"] = clone ? ParticleMaterialState(clone, cloneMaterials) : null
            });
        }

        private static JObject ParticleMaterialState(ParticleSystemRenderer renderer, Material[] materials)
        {
            var system = renderer.GetComponent<ParticleSystem>();
            var observed = materials ?? renderer.sharedMaterials;
            var ancestors = new JArray();
            for (var transform = renderer.transform; transform != null; transform = transform.parent)
                ancestors.Add(new JObject { ["gameObjectId"] = transform.gameObject.GetInstanceID(),
                    ["activeSelf"] = transform.gameObject.activeSelf, ["activeInHierarchy"] = transform.gameObject.activeInHierarchy });
            return new JObject
            {
                ["rendererId"] = renderer.GetInstanceID(), ["path"] = Path(renderer.transform),
                ["renderMode"] = renderer.renderMode.ToString(), ["trailsEnabled"] = system ? (bool?)system.trails.enabled : null,
                ["rendererEnabled"] = renderer.enabled, ["forceRenderingOff"] = renderer.forceRenderingOff,
                ["ancestors"] = ancestors, ["materialSlotCount"] = observed.Length,
                ["materials"] = new JArray(observed.Select(material => new JObject
                {
                    ["referenceIsNull"] = ReferenceEquals(material, null), ["nativeAlive"] = material != null,
                    ["materialId"] = material ? material.GetInstanceID() : 0,
                    ["shaderReferenceIsNull"] = material ? (bool?)ReferenceEquals(material.shader, null) : null,
                    ["shaderId"] = material && material.shader ? material.shader.GetInstanceID() : 0
                }))
            };
        }

        private static JToken MaterialInfo(Material material)
        {
            if (material == null) return JValue.CreateNull();
            var shader = material.shader;
            return new JObject
            {
                ["name"] = material.name, ["instanceId"] = material.GetInstanceID(),
                ["shader"] = shader == null ? null : shader.name,
                ["shaderInstanceId"] = shader == null ? (int?)null : shader.GetInstanceID(),
                ["shaderSupported"] = shader != null && shader.isSupported,
                ["compatibilityKeywordEnabled"] = material.IsKeywordEnabled("ASSET_PIPELINE_COMPATIBILITY"),
                ["passCount"] = material.passCount,
                ["passes"] = new JArray(Enumerable.Range(0, material.passCount).Select(material.GetPassName)),
                ["renderQueue"] = material.renderQueue,
                ["renderTypeTag"] = material.GetTag("RenderType", false, ""),
                ["queueTag"] = material.GetTag("Queue", false, ""),
                ["materialColor"] = material.HasProperty("_Color") ? ColorValue(material.GetColor("_Color")) : null,
                ["keywords"] = new JArray(material.shaderKeywords)
            };
        }

        internal static int MissingScripts(GameObject root) => root.GetComponentsInChildren<Transform>(true)
            .Sum(transform => transform.GetComponents<Component>().Count(component => component == null));

        internal static string Path(Transform transform)
        {
            var path = transform.name;
            for (var parent = transform.parent; parent != null; parent = parent.parent) path = parent.name + "/" + path;
            return path;
        }

        private static JArray Vector(Vector3 value) => new JArray(value.x, value.y, value.z);
        // JSON matrices contain rows; the fourth column contains translation.
        private static JArray Matrix(Matrix4x4 value)
        {
            var rows = new JArray();
            for (var row = 0; row < 4; row++)
            {
                var columns = new JArray();
                for (var column = 0; column < 4; column++) columns.Add(value[row, column]);
                rows.Add(columns);
            }
            return rows;
        }
        private static JArray Rotation(Quaternion value) => new JArray(value.x, value.y, value.z, value.w);
        internal static JArray ColorValue(Color value) => new JArray(value.r, value.g, value.b, value.a);
    }
}
