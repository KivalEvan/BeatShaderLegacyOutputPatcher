using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // The consumer can move a prefab to another game layer before binding it.
    // A shader admitted by URP still needs a stock list that visits every slot.
    internal readonly struct NativeStockDomain
    {
        // URP 17.3 exposes this array as a ReadOnlySpan, unavailable on
        // the mod's .NET Framework 4.7.2 reference surface.
        private static readonly System.Reflection.FieldInfo RendererData = typeof(UniversalRenderPipelineAsset)
            .GetField("m_RendererDataList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private readonly int opaqueLayers, transparentLayers;
        private NativeStockDomain(int opaque, int transparent)
        { opaqueLayers = opaque; transparentLayers = transparent; }

        internal static NativeStockDomain Read()
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)
                || !(RendererData?.GetValue(pipeline) is ScriptableRendererData[] renderers)) return default;
            int opaque = ~0, transparent = ~0;
            bool found = false;
            foreach (var data in renderers)
            {
                if (!data) continue;
                if (!(data is UniversalRendererData forward)) return default;
                // A camera can choose a different configured renderer later.
                opaque &= forward.opaqueLayerMask.value;
                transparent &= forward.transparentLayerMask.value;
                found = true;
            }
            return found ? new NativeStockDomain(opaque, transparent) : default;
        }

        internal bool Includes(Renderer renderer, Material[] slots, int firstSlot)
        {
            int layer = 1 << renderer.gameObject.layer;
            for (int slot = firstSlot; slot < slots.Length; ++slot)
            {
                int queue = slots[slot].renderQueue;
                if (queue < 0 || queue > 5000 || ((queue <= (int)RenderQueue.GeometryLast
                    ? opaqueLayers : transparentLayers) & layer) == 0) return false;
            }
            return true;
        }

        internal bool NeedsTransparentOverlay(Renderer renderer)
        {
            int layer = 1 << renderer.gameObject.layer;
            return (opaqueLayers & layer) != 0 && (transparentLayers & layer) == 0;
        }
    }

    // Selection belongs to an exact renderer and its transparent materials. The
    // same source material may be used by an ordinary draw on another layer.
    internal sealed class PreparedNativeOverlays
    {
        private readonly HashSet<Material> materials = new HashSet<Material>();
        private readonly HashSet<Renderer> owners = new HashSet<Renderer>();
        internal bool HasSlots => materials.Count != 0;
        internal bool RoutesOverlay(Material material) => materials.Contains(material);
        internal bool Owns(Renderer renderer) => owners.Contains(renderer);
        internal void Bind(Renderer renderer) => owners.Add(renderer);

        internal void Select(Material material, LoadedCurrentUrpForwardBundle bundle)
        {
            var shader = material.shader;
            if (!bundle.ShaderReports.TryGetValue(shader, out var report)
                || !bundle.Prepared.Source.NativeUrpCameraProofs.ContainsKey(report)
                || !PreparedNativeUrpCameraSlots.MatchesShader(shader)
                || material.renderQueue < RenderQueueRange.transparent.lowerBound
                || material.renderQueue > RenderQueueRange.transparent.upperBound)
                throw new NotSupportedException("A private transparent slot needs its exact native URP shader and queue.");
            if (!bundle.Prepared.OrdinaryCameraShaders.ContainsKey(report))
                throw new NotSupportedException("A native overlay has no private color projection. "
                    + (bundle.Prepared.OrdinaryCameraProjectionFailures.TryGetValue(report, out var failure)
                        ? failure : "Prepare its private camera pass before loading."));
            materials.Add(material);
        }
    }

    internal static class PreparedNativeUrpCameraSlots
    {
        internal static bool UsesBothQueues(Material[] slots)
        {
            bool opaque = false, transparent = false;
            foreach (var material in slots)
            {
                if (!material) return false;
                if (material.renderQueue <= RenderQueueRange.opaque.upperBound) opaque = true;
                else transparent = true;
            }
            return opaque && transparent;
        }
        internal const string ChangedSlotReason = "The native URP camera group lost an exact admitted Material slot or native Shader selection.";
        private static readonly ShaderTagId PipelineTag = new ShaderTagId("RenderPipeline");
        private static readonly ShaderTagId UniversalPipeline = new ShaderTagId("UniversalPipeline");
        private static readonly ShaderTagId LightMode = new ShaderTagId("LightMode");

        internal static bool MatchesShader(Shader shader)
        {
            if (!shader || !shader.isSupported || shader.subshaderCount != 2 || shader.passCount != 1
                || shader.GetPassCountInSubshader(1) != 1
                || shader.GetPassCountInSubshader(0) != 1 || shader.FindSubshaderTagValue(0, PipelineTag) != UniversalPipeline
                || shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid)
                return false;
            var selected = shader.FindPassTagValue(0, LightMode);
            if (selected != shader.FindPassTagValue(0, 0, LightMode)) return false;
            string mode = selected.name;
            return string.IsNullOrEmpty(mode) || mode == "SRPDefaultUnlit" || mode == "UniversalForward"
                || mode == "UniversalForwardOnly";
        }

        internal static bool MatchShaders(IReadOnlyList<Material> slots, Shader[] shaders, int firstSlot)
        {
            if (slots.Count != shaders.Length) return false;
            for (int slot = firstSlot; slot < shaders.Length; slot++)
            {
                var material = slots[slot];
                if (!material || !shaders[slot] || material.shader != shaders[slot]
                    || material.GetTag("RenderPipeline", false, "") != "UniversalPipeline")
                    return false;
            }
            return true;
        }
    }

    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        internal Shader[] TryPrepareNativeUrpCameraSlots(Renderer source, Renderer planning)
        {
            if (Prepared.Source.NativeUrpCameraProofs.Count == 0
                || !(source is MeshRenderer || source is SkinnedMeshRenderer || source is ParticleSystemRenderer)
                || !(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset)) return null;
            var originalSlots = source.sharedMaterials;
            var planningSlots = planning.sharedMaterials;
            if (originalSlots.Length == 0 || originalSlots.Length != planningSlots.Length) return null;
            int firstSlot = 0;
            if (source is ParticleSystemRenderer particle)
            {
                // None disables body0 while Unity still draws trail1. Keep both slot
                // identities, and recheck this live renderer mode until retirement.
                if (!(planning is ParticleSystemRenderer planned)
                    || !PreparedNonDrawingParticleBody.HasTrailOnlyRole(particle, particle.GetComponent<ParticleSystem>(), originalSlots)
                    || !PreparedNonDrawingParticleBody.HasTrailOnlyRole(planned, planned.GetComponent<ParticleSystem>(), planningSlots)
                    || !ReferenceEquals(originalSlots[0], planningSlots[0])) return null;
                firstSlot = 1;
            }
            var shaders = new Shader[originalSlots.Length];
            for (int slot = firstSlot; slot < shaders.Length; slot++)
            {
                var material = originalSlots[slot];
                if (!material || !ReferenceEquals(material, planningSlots[slot])) return null;
                var shader = material.shader;
                if (!shader || !ShaderReports.TryGetValue(shader, out var report)
                    || !Prepared.Source.NativeUrpCameraProofs.TryGetValue(report, out var proof)
                    || !PreparedNativeUrpCameraSlots.MatchesShader(shader))
                    return null;
                try { proof.ValidateReport(report); }
                catch (InvalidDataException) { return null; }
                // Standalone's complete map comes from the exact catalog addresses.
                // A graph's same-address capture carrier can have a different payload.
                if (Prepared.GraphContentPlan != null)
                {
                    var identity = Prepared.Source.Shader(report);
                    if (Get(identity.MemberId, identity.PathId) != shader) return null;
                    if (CaptureLoadPlan != null)
                        foreach (var change in CaptureLoadPlan.CaptureShaders)
                            if (change.MemberId == identity.MemberId && change.ShaderPathId == identity.PathId
                                && change.LoadedShaderSha256 != proof.ShaderSha256) return null;
                }
                shaders[slot] = shader;
            }
            return PreparedNativeUrpCameraSlots.MatchShaders(originalSlots, shaders, firstSlot) ? shaders : null;
        }
    }
}
