using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Only unchanged legacy reflection/LPPV groups are admitted here. The dormant
    // UnityPerDraw752 profile is not target-player proof and cannot be requested.
    internal static class LegacyNativePerDrawServices
    {
        internal const string BufferRequirement = "NativePerDrawBuffer";
        internal const string ReflectionBufferRequirement = "NativeReflectionProbeBuffer";
        internal const string TextureRequirement = "NativeReflectionProbeTexture";
        internal const string VolumeBufferRequirement = "NativeProbeVolumeBuffer";
        internal const string VolumeTextureRequirement = "NativeProbeVolumeTexture";
        internal const int NativeByteSize = 752;

        internal static bool Validate(ShaderRuntimeRequirement requirement, out string reason)
        {
            reason = null;
            if (requirement == null) return Reject("Missing native per-object requirement.", out reason);
            if (requirement.Kind == TextureRequirement || requirement.Kind == VolumeTextureRequirement)
            {
                var texture = requirement.NativeTexture;
                bool volumeTexture = requirement.Kind == VolumeTextureRequirement;
                if (texture == null || texture.BindingName != requirement.BindingName
                    || texture.TextureDimension != (volumeTexture ? 3 : 4)
                    || (volumeTexture ? texture.BindingName != "unity_ProbeVolumeSH"
                        : texture.BindingName != "unity_SpecCube0" && texture.BindingName != "unity_SpecCube1"))
                    return Reject("Unverified native reflection/LPPV resource binding.", out reason);
                return true;
            }
            var plan = requirement.NativeBuffer;
            bool preservedReflection = requirement.Kind == ReflectionBufferRequirement;
            bool volume = requirement.Kind == VolumeBufferRequirement;
            if (!preservedReflection && !volume)
                return Reject("Native UnityPerDraw752/SH relocation is not an admitted target-player service.", out reason);
            string source = volume ? "UnityProbeVolume" : preservedReflection ? "UnityReflectionProbes" : "UnityPerDraw";
            var offsets = volume ? VolumeOffsets : preservedReflection ? ReflectionOffsets : Offsets;
            if ((!volume && !preservedReflection && requirement.Kind != BufferRequirement) || requirement.BindingName != source
                || plan == null || plan.SourceBufferName != source || plan.ByteSize != (volume ? 112 : preservedReflection ? 128 : NativeByteSize)
                || plan.Members == null || plan.Members.Count == 0)
                return Reject("Missing exact native per-object group metadata: " + source + ".", out reason);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in plan.Members)
            {
                var p = member?.Parameter;
                if (p == null || member.IsMaterialProperty || string.IsNullOrEmpty(member.RequiredValue) || !seen.Add(p.Semantic)
                    || !offsets.TryGetValue(p.Semantic, out var offset) || p.ByteOffset != offset
                    || p.NumericType != UnityShaderNumericType.Float32 || p.ArrayCount != 0
                    || p.ComponentCount != (p.Semantic == "unity_ProbeVolumeSizeInv" || p.Semantic == "unity_ProbeVolumeMin" ? 3 : 4)
                    || p.MatrixRows != (p.Semantic == "unity_ObjectToWorld" || p.Semantic == "unity_WorldToObject" || p.Semantic == "unity_ProbeVolumeWorldToObject" ? 4 : 0))
                    return Reject("Unverified native per-object member: " + (p?.Semantic ?? "null") + ".", out reason);
            }
            return true;
        }

        internal static PerObjectData ResolvePerObjectData(IEnumerable<ShaderRuntimeRequirement> requirements)
        {
            var flags = PerObjectData.None;
            bool requiresSphericalHarmonics = false;
            foreach (var value in requirements)
            {
                if (!IsNativeRequirement(value)) continue;
                if (!Validate(value, out var reason)) throw new NotSupportedException(reason);
                if (value.Kind == VolumeBufferRequirement || value.Kind == VolumeTextureRequirement)
                    flags |= PerObjectData.LightProbeProxyVolume | PerObjectData.OcclusionProbeProxyVolume;
                if (value.Kind == TextureRequirement) flags |= PerObjectData.ReflectionProbes;
                if (value.NativeBuffer == null) continue;
                foreach (var member in value.NativeBuffer.Members)
                {
                    string semantic = member.Parameter.Semantic;
                    requiresSphericalHarmonics |= IsSH(semantic);
                    if (semantic == "unity_ProbesOcclusion") flags |= PerObjectData.OcclusionProbe;
                    if (IsReflection(semantic)) flags |= PerObjectData.ReflectionProbes;
                }
            }
            if (requiresSphericalHarmonics)
                throw new NotSupportedException("Legacy SH/residual-light selection has no admitted per-object service.");
            return flags;
        }

        internal static DrawingSettings ApplyPerObjectData(DrawingSettings settings, UniversalRenderPipelineAsset asset, PerObjectData flags)
        {
            if ((flags & PerObjectData.LightProbeProxyVolume) != 0
                && (asset == null || asset.lightProbeSystem != LightProbeSystem.LegacyLightProbes))
                throw new NotSupportedException("Legacy SH/LPPV requires the classic light-probe system. APV sampling is not this ABI.");
            settings.perObjectData |= flags;
            return settings;
        }

        internal static void ValidateRenderer(Renderer renderer, int materialIndex, IEnumerable<ShaderRuntimeRequirement> requirements)
        {
            if (renderer == null) throw new ArgumentNullException(nameof(renderer));
            var values = requirements.Where(IsNativeRequirement).ToArray();
            foreach (var value in values)
                if (!Validate(value, out var reason)) throw new NotSupportedException(reason);
            var fields = values.Where(r => r.NativeBuffer != null).SelectMany(r => r.NativeBuffer.Members).Select(m => m.Parameter.Semantic).ToArray();
            if (fields.Contains("unity_RenderingLayer"))
                throw new NotSupportedException("The compatibility runtime adds a reserved rendering-layer routing bit. A source shader reading unity_RenderingLayer needs original-mask preservation before this native profile can be drawn.");
            bool volume = values.Any(r => r.Kind == VolumeBufferRequirement || r.Kind == VolumeTextureRequirement);
            if ((fields.Any(IsSH) || fields.Contains("unity_ProbesOcclusion")) && renderer.lightProbeUsage == LightProbeUsage.UseProxyVolume && !volume)
                throw new NotSupportedException("This renderer uses LPPV. A single interpolated SH probe does not preserve its per-pixel volume sampling.");
            if (volume) ValidateVolume(renderer, materialIndex, values);
            if (!fields.Any(IsReflection) && !values.Any(r => r.Kind == TextureRequirement)) return;
            var block = LegacyRendererProbeEvidence.ReadEffectivePropertyBlock(renderer, materialIndex, out _);
            bool nativeCube = fields.Any(IsReflection);
            foreach (var texture in values.Where(r => r.Kind == TextureRequirement).Select(r => r.NativeTexture))
            {
                if (!block.HasTexture(texture.BindingName)) { nativeCube = true; continue; }
                var resource = block.GetTexture(texture.BindingName);
                if (!ReadyTexture(resource, TextureDimension.Cube))
                    throw new NotSupportedException("Authored reflection override is not a ready cube: " + texture.BindingName + ".");
            }
            bool boxCoordinates = fields.Any(s => s.Contains("_Box") || s.Contains("_ProbePosition"));
            if (!nativeCube && !boxCoordinates) return;
            ValidateSelectedReflection(renderer, nativeCube, null, RequiresAxisAlignedProbe());
        }

        // A transform rotation only changes URP's probe coordinates when rotation
        // is enabled. Without a settings record keep the legacy guard.
        private static bool RequiresAxisAlignedProbe()
            => !GraphicsSettings.TryGetRenderPipelineSettings<URPReflectionProbeSettings>(out var settings)
                || settings == null || settings.UseReflectionProbeRotation;

        // Current full-array helpers have one native reflection producer per view,
        // independent of Material slots. Their closed publication owns the renderer
        // and never installs property blocks; source/property audits remain cold.
        internal static PreparedOwnedReflection PrepareOwnedReflection(RetainedStockCurrentPublication publication,
            PreparedOwnedReflection existing)
        {
            publication.RequireLive();
            if (publication.Helper.Renderer.HasPropertyBlock())
                throw new NotSupportedException("Prepared owned reflection requires the closed helper without property-block overrides.");
            var result = existing ?? new PreparedOwnedReflection(publication.Helper.MeshCopy, publication.Camera);
            result.Include(publication);
            return result;
        }

        internal static PreparedOwnedReflection PrepareTextureOnlyReflection(MeshRenderer renderer, Camera camera,
            ShaderRuntimeRequirement requirement)
        {
            if (!renderer || !camera || renderer.HasPropertyBlock() || requirement?.Kind != TextureRequirement
                || requirement.BindingName != "unity_SpecCube0" || !Validate(requirement, out _))
                throw new NotSupportedException("The texture-only stock probe lost its exact renderer, camera or cube requirement.");
            var input = new PreparedOwnedReflection(renderer, camera);
            input.RequireNativeCube();
            return input;
        }

        internal sealed class PreparedOwnedReflection
        {
            private readonly MeshRenderer renderer;
            private readonly Camera camera;
            private readonly List<ReflectionProbeBlendInfo> probes = new List<ReflectionProbeBlendInfo>();
            private readonly bool requireAxisAlignedProbe = RequiresAxisAlignedProbe();
            private bool nativeCube, needsReflection;
            private int validatedFrame = -1;
            internal PreparedOwnedReflection(MeshRenderer renderer, Camera camera)
            { this.renderer = renderer; this.camera = camera; }

            internal void RequireNativeCube() => nativeCube = needsReflection = true;

            // Admission only: validate each exact immutable schema, then retain
            // only the native field/resource classification needed at submission.
            internal void Include(RetainedStockCurrentPublication publication)
            {
                if (publication.Helper.Renderer != renderer || publication.Camera != camera)
                    throw new NotSupportedException("Prepared owned reflection cannot move to another helper or view.");
                foreach (var requirement in publication.Contract.CurrentUrpForward.Requirements)
                {
                    if (!IsNativeRequirement(requirement))
                        throw new NotSupportedException("Prepared owned reflection has another native input role.");
                    if (!Validate(requirement, out var reason)) throw new NotSupportedException(reason);
                    if (requirement.Kind == VolumeBufferRequirement || requirement.Kind == VolumeTextureRequirement)
                        throw new NotSupportedException("Current owned reflection cannot supply a native proxy-volume input.");
                    if (requirement.Kind == TextureRequirement)
                    {
                        // The helper has no authored MPB override. Its exact typed
                        // current proof also rejects Material engine-input overrides.
                        nativeCube = needsReflection = true;
                    }
                    if (requirement.NativeBuffer == null) continue;
                    foreach (var member in requirement.NativeBuffer.Members)
                    {
                        string field = member.Parameter.Semantic;
                        if (field == "unity_RenderingLayer" || IsSH(field) || field == "unity_ProbesOcclusion")
                            throw new NotSupportedException("Current owned reflection cannot replace a rendering-layer or SH/occlusion producer.");
                        if (IsReflection(field)) nativeCube = needsReflection = true;
                        if (field.Contains("_Box") || field.Contains("_ProbePosition")) needsReflection = true;
                    }
                }
            }

            // Called at each actual pre-cull scope, including a second rendering of
            // the same camera in one Unity frame. All slots share this invalidation.
            internal void BeginCamera() { validatedFrame = -1; }
            internal void ValidateRaster(UniversalCameraData actual)
            {
                if (!renderer || actual == null || actual.camera != camera)
                    throw new NotSupportedException("Prepared owned reflection lost its actual helper/view draw boundary.");
                if (validatedFrame == Time.frameCount) return;
                if (needsReflection) ValidateSelectedReflection(renderer, nativeCube, probes, requireAxisAlignedProbe);
                validatedFrame = Time.frameCount;
            }
        }

        private static void ValidateSelectedReflection(Renderer renderer, bool nativeCube, List<ReflectionProbeBlendInfo> probes, bool requireAxisAlignedProbe)
        {
            probes?.Clear();
            var defaultTexture = ReflectionProbe.defaultTexture;
            bool defaultCubeReady = ReadyTexture(defaultTexture, TextureDimension.Cube);
            if (renderer.reflectionProbeUsage == ReflectionProbeUsage.Off)
            {
                if (nativeCube && !defaultCubeReady)
                    throw new NotSupportedException("ReflectionProbeUsage.Off requires the native sky reflection cube; no fabricated environment texture is accepted.");
                return;
            }
            if (probes == null) probes = new List<ReflectionProbeBlendInfo>();
            renderer.GetClosestReflectionProbes(probes);
            if (nativeCube && probes.Count == 0 && !defaultCubeReady)
                throw new NotSupportedException("No renderer-selected or native default reflection cube is ready. A fabricated environment texture is not fulfillment.");
            // Do not re-sort, truncate, normalize weights or select another probe.
            foreach (var info in probes)
            {
                if (info.probe == null || !ReadyTexture(info.probe.texture, TextureDimension.Cube))
                    throw new NotSupportedException("The native renderer-selected reflection probe has no ready cube resource.");
                if (requireAxisAlignedProbe && info.probe.transform.rotation != Quaternion.identity)
                    throw new NotSupportedException("A rotated reflection probe requires a proved legacy cube/box-coordinate contract; the original programs have no URP rotation field.");
            }
        }

        internal static bool IsSH(string semantic) => semantic.StartsWith("unity_SH", StringComparison.Ordinal);
        internal static bool IsNativeRequirement(ShaderRuntimeRequirement requirement)
            => requirement.Kind == ReflectionBufferRequirement || requirement.Kind == TextureRequirement
                || requirement.Kind == VolumeBufferRequirement || requirement.Kind == VolumeTextureRequirement;

        private static void ValidateVolume(Renderer renderer, int materialIndex, ShaderRuntimeRequirement[] requirements)
        {
            if (renderer.lightProbeUsage != LightProbeUsage.UseProxyVolume)
                throw new NotSupportedException("The reported LPPV program requires UseProxyVolume. Disabled/fallback probe SH has no verified residual-light service.");
            if (!LightProbeProxyVolume.isFeatureSupported)
                throw new NotSupportedException("The active graphics device cannot supply the native LPPV Texture3D/filtering contract.");
            var source = renderer.lightProbeProxyVolumeOverride != null ? renderer.lightProbeProxyVolumeOverride : renderer.gameObject;
            var volume = source.GetComponent<LightProbeProxyVolume>();
            if (volume == null || !volume.isActiveAndEnabled)
                throw new NotSupportedException("The renderer's selected LPPV component is missing or disabled; restore its authored volume before drawing.");
            var size = volume.boundsGlobal.size;
            if (!PositiveFinite(size.x) || !PositiveFinite(size.y) || !PositiveFinite(size.z))
                throw new NotSupportedException("The selected LPPV bounds are empty or non-finite.");
            if (volume.resolutionMode == LightProbeProxyVolume.ResolutionMode.Custom
                && (volume.gridResolutionX <= 0 || volume.gridResolutionY <= 0 || volume.gridResolutionZ <= 0))
                throw new NotSupportedException("The selected LPPV grid resolution is empty.");
            var block = LegacyRendererProbeEvidence.ReadEffectivePropertyBlock(renderer, materialIndex, out _);
            if (block.HasTexture("unity_ProbeVolumeSH") && !ReadyTexture(block.GetTexture("unity_ProbeVolumeSH"), TextureDimension.Tex3D))
                throw new NotSupportedException("The effective authored unity_ProbeVolumeSH override is not a ready Texture3D.");
            // The pinned API exposes configuration, not the per-renderer native atlas or
            // update frame. An MPB texture alone also cannot prove its paired native
            // Params/transform/quarter-atlas selection. Do not inspect last-draw globals.
            throw new NotSupportedException("Native LPPV flags are wired, but the current renderer's Texture3D/params freshness is not observable through the pinned API. Supply verified native resource evidence before enabling this draw; a component or global texture is not fulfillment.");
        }

        private static bool ReadyTexture(Texture texture, TextureDimension dimension)
            => texture != null && texture.dimension == dimension && texture.width > 0 && texture.height > 0
                && (!(texture is RenderTexture renderTexture) || renderTexture.IsCreated());
        private static bool PositiveFinite(float value) => value > 0 && !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool IsReflection(string semantic) => semantic.StartsWith("unity_SpecCube", StringComparison.Ordinal);
        private static bool Reject(string text, out string reason) { reason = text; return false; }

        private static readonly Dictionary<string, int> Offsets = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["unity_ObjectToWorld"] = 0, ["unity_WorldToObject"] = 64, ["unity_LODFade"] = 128,
            ["unity_WorldTransformParams"] = 144, ["unity_RenderingLayer"] = 160, ["unity_ProbesOcclusion"] = 224,
            ["unity_SpecCube0_HDR"] = 240, ["unity_SpecCube1_HDR"] = 256,
            ["unity_SpecCube0_BoxMax"] = 272, ["unity_SpecCube0_BoxMin"] = 288, ["unity_SpecCube0_ProbePosition"] = 304,
            ["unity_SpecCube1_BoxMax"] = 336, ["unity_SpecCube1_BoxMin"] = 352, ["unity_SpecCube1_ProbePosition"] = 368,
            ["unity_SHAr"] = 432, ["unity_SHAg"] = 448, ["unity_SHAb"] = 464, ["unity_SHBr"] = 480,
            ["unity_SHBg"] = 496, ["unity_SHBb"] = 512, ["unity_SHC"] = 528
        };

        private static readonly Dictionary<string, int> ReflectionOffsets = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["unity_SpecCube0_BoxMax"] = 0, ["unity_SpecCube0_BoxMin"] = 16,
            ["unity_SpecCube0_ProbePosition"] = 32, ["unity_SpecCube0_HDR"] = 48,
            ["unity_SpecCube1_BoxMax"] = 64, ["unity_SpecCube1_BoxMin"] = 80,
            ["unity_SpecCube1_ProbePosition"] = 96, ["unity_SpecCube1_HDR"] = 112
        };

        private static readonly Dictionary<string, int> VolumeOffsets = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["unity_ProbeVolumeParams"] = 0, ["unity_ProbeVolumeWorldToObject"] = 16,
            ["unity_ProbeVolumeSizeInv"] = 80, ["unity_ProbeVolumeMin"] = 96
        };
    }
}
