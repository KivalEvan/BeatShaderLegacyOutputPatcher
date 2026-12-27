using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // CPU provenance only. Native renderer-list data remains the value/resource provider;
    // a matching CPU snapshot is not proof of a GPU slot, selected variant or draw.
    internal static class LegacyRendererProbeEvidence
    {
        private static readonly string[] ShNames = { "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb", "unity_SHC" };

        internal static IReadOnlyDictionary<string, object> Capture(Renderer renderer, int materialIndex, Camera camera)
        {
            if (renderer == null) throw new ArgumentNullException(nameof(renderer));
            if (camera == null) throw new ArgumentNullException(nameof(camera));
            var block = ReadEffectivePropertyBlock(renderer, materialIndex, out bool perMaterial);
            var sh = new Dictionary<string, object>(StringComparer.Ordinal);
            string source;
            if (renderer.lightProbeUsage == LightProbeUsage.CustomProvided)
            {
                source = perMaterial ? "CustomProvided/per-material property block" : "CustomProvided/per-renderer property block";
                foreach (var semantic in ShNames)
                {
                    var array = block.GetVectorArray(semantic);
                    if (array != null && array.Length > 1)
                        throw new NotSupportedException("Multi-instance custom SH requires a separately proved instance range/stride.");
                    // CustomProvided explicitly defines absent SH properties as zero.
                    var value = array != null && array.Length == 1 ? array[0] : block.HasVector(semantic) ? block.GetVector(semantic) : Vector4.zero;
                    sh[semantic] = Components(value);
                }
            }
            else if (renderer.lightProbeUsage == LightProbeUsage.UseProxyVolume)
            {
                source = "LPPV/native per-object Texture3D route; CPU probe interpolation is not this value source";
            }
            else
            {
                SphericalHarmonicsL2 probe;
                if (renderer.lightProbeUsage == LightProbeUsage.Off)
                { probe = RenderSettings.ambientProbe; source = "RenderSettings.ambientProbe"; }
                else
                {
                    var position = renderer.probeAnchor != null ? renderer.probeAnchor.position : renderer.bounds.center;
                    LightProbes.GetInterpolatedProbe(position, renderer, out probe);
                    source = renderer.probeAnchor != null ? "Interpolated probe at renderer probeAnchor" : "Interpolated probe at renderer bounds center";
                }
                var packed = new MaterialPropertyBlock();
                packed.CopySHCoefficientArraysFrom(new[] { probe });
                foreach (var semantic in ShNames) sh[semantic] = Components(packed.GetVectorArray(semantic)[0]);
            }
            var selected = new List<ReflectionProbeBlendInfo>();
            renderer.GetClosestReflectionProbes(selected);
            var reflections = new List<object>();
            foreach (var info in selected)
            {
                var probe = info.probe;
                reflections.Add(new Dictionary<string, object>
                {
                    ["ProbeInstanceId"] = probe != null ? probe.GetInstanceID() : 0,
                    ["Weight"] = info.weight,
                    ["TextureInstanceId"] = probe != null && probe.texture != null ? probe.texture.GetInstanceID() : 0,
                    ["TextureDimension"] = probe != null && probe.texture != null ? probe.texture.dimension.ToString() : "missing",
                    ["HdrDecode"] = probe != null ? Components(probe.textureHDRDecodeValues) : null,
                    ["BoxProjection"] = probe != null && probe.boxProjection,
                    ["BoundsMin"] = probe != null ? Components(probe.bounds.min) : null,
                    ["BoundsMax"] = probe != null ? Components(probe.bounds.max) : null,
                    ["Position"] = probe != null ? Components(probe.transform.position) : null,
                    ["Rotation"] = probe != null ? Components(new Vector4(probe.transform.rotation.x, probe.transform.rotation.y, probe.transform.rotation.z, probe.transform.rotation.w)) : null
                });
            }
            return new Dictionary<string, object>
            {
                ["RendererInstanceId"] = renderer.GetInstanceID(), ["MaterialIndex"] = materialIndex,
                ["CameraInstanceId"] = camera.GetInstanceID(), ["Frame"] = Time.frameCount,
                ["LightProbeUsage"] = renderer.lightProbeUsage.ToString(), ["ShSource"] = source, ["PackedProbeSH"] = sh,
                ["LightProbeProxyVolumeOverride"] = renderer.lightProbeProxyVolumeOverride != null ? renderer.lightProbeProxyVolumeOverride.GetInstanceID() : 0,
                ["LightProbeProxyVolumeHardwareSupported"] = LightProbeProxyVolume.isFeatureSupported,
                ["LightProbeProxyVolumeResourceEvidence"] = "Native per-object volume flags are required; CPU global texture reads cannot identify a renderer's queued Texture3D binding",
                ["ReflectionProbeUsage"] = renderer.reflectionProbeUsage.ToString(), ["SelectedReflectionProbes"] = reflections,
                ["DefaultReflectionTextureInstanceId"] = ReflectionProbe.defaultTexture != null ? ReflectionProbe.defaultTexture.GetInstanceID() : 0,
                ["DefaultReflectionHdrDecode"] = Components(ReflectionProbe.defaultTextureHDRDecodeValues),
                ["PerMaterialOverridesTakePrecedence"] = perMaterial,
                ["LodValues"] = "Preserved from native UnityPerDraw; not reconstructed from LODGroup or CPU globals",
                ["NativeGpuBindingVerified"] = false,
                ["Scope"] = "CPU probe provenance only; selected-light residual SH, GPU resource slots and actual draw/variant require separate acceptance"
            };
        }

        internal static MaterialPropertyBlock ReadEffectivePropertyBlock(Renderer renderer, int materialIndex, out bool perMaterial)
        {
            if (renderer == null) throw new ArgumentNullException(nameof(renderer));
            if (materialIndex < 0 || materialIndex >= renderer.sharedMaterials.Length) throw new ArgumentOutOfRangeException(nameof(materialIndex));
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block, materialIndex);
            perMaterial = !block.isEmpty;
            // Unity selects one entire block. Merging missing material fields from the
            // per-renderer block would resurrect overrides that Unity itself ignores.
            if (!perMaterial) renderer.GetPropertyBlock(block);
            return block;
        }

        private static float[] Components(Vector4 value) => new[] { value.x, value.y, value.z, value.w };
        private static float[] Components(Vector3 value) => new[] { value.x, value.y, value.z };
    }
}
