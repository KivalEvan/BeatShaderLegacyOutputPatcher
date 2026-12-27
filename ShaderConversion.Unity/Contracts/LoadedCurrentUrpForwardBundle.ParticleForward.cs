using System;
using System.Collections.Generic;
using UnityEngine;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>One live Billboard body matched to its exact stored Material and compact Shader carrier.</summary>
    /// <remarks>This resolves ownership and records authored input streams. It neither validates their delivered GPU values
    /// nor changes renderer visibility, keyword state, or material assignment.</remarks>
    public sealed class PreparedStoredParticleBody
    {
        internal PreparedStoredParticleBody(PreparedDrawingParticleBody body, PreparedParticleForwardMaterial material,
            PreparedParticleForwardCohort carrier, ParticleSystemVertexStream[] streams)
        {
            Renderer = body.Renderer;
            SourceMaterial = body.OriginalSlots[0];
            MaterialPlan = material;
            Carrier = carrier;
            RenderMode = body.Renderer.renderMode;
            RendererRequestsGpuInstancing = body.Renderer.enableGPUInstancing;
            VertexStreams = Array.AsReadOnly(streams);
        }
        /// <summary>Exact caller-owned particle renderer whose live body slot was checked.</summary>
        public ParticleSystemRenderer Renderer { get; }
        /// <summary>Live source Material in body slot zero.</summary>
        public Material SourceMaterial { get; }
        /// <summary>Stored Material receipt and selected original program pairs for this source.</summary>
        public PreparedParticleForwardMaterial MaterialPlan { get; }
        /// <summary>Prepared execution carrier associated with the selected original programs.</summary>
        public PreparedParticleForwardCohort Carrier { get; }
        /// <summary>Renderer mode captured when this body was prepared.</summary>
        public ParticleSystemRenderMode RenderMode { get; }
        /// <summary>The authored renderer flag, not proof that the active geometry path uses object instancing.</summary>
        public bool RendererRequestsGpuInstancing { get; }
        /// <summary>Active vertex streams in the order captured from the renderer.</summary>
        public IReadOnlyList<ParticleSystemVertexStream> VertexStreams { get; }
    }

    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private Dictionary<Material, PreparedParticleForwardMaterial> storedParticleOwners;
        private Dictionary<ShaderConversionReport, PreparedParticleForwardCohort> particleForwardCarriers;

        /// <summary>Matches a complete owned Billboard body to its exact stored Material and prepared private pass at setup.</summary>
        /// <remarks>Call on the loaded graph thread. A successful match is not draw admission. The consumer still owns
        /// attachment, input providers, lifetime and scheduling. Reprepare if the source Material or renderer role changes.</remarks>
        public bool TryPrepareStoredParticleBody(GameObject root, ParticleSystemRenderer renderer,
            out PreparedStoredParticleBody prepared, out string reason)
        {
            CheckOwnerThread();
            RequireNativeObjectsAvailable();
            prepared = null;
            reason = null;
            if (CaptureLoadPlan == null || CaptureLoadPlan.ParticleForwardMaterials.Count == 0 || !root || !renderer)
                return false;
            var material = renderer.sharedMaterial;
            if (!material) return false;
            EnsureParticleForwardOwners();
            if (!storedParticleOwners.TryGetValue(material, out var owner)) return false;
            if (owner.HoldReason != null) { reason = owner.HoldReason; return false; }
            if (!material.shader || !ShaderReports.TryGetValue(material.shader, out var report) || !ReferenceEquals(report, owner.Report)
                || material.enableInstancing || !material.GetShaderPassEnabled("ForwardBase"))
            {
                reason = "Live particle Material differs from its prepared Shader, non-instanced role or ForwardBase state.";
                return false;
            }
            foreach (var selector in owner.MaterialKeywordStates)
                if (material.IsKeywordEnabled(selector.Key) != selector.Value)
                {
                    reason = "Live particle Material changed its stored selector " + selector.Key + ".";
                    return false;
                }
            if (!particleForwardCarriers.TryGetValue(report, out var carrier))
            {
                reason = "The exact stored particle owner has no published Shader carrier.";
                return false;
            }
            try
            {
                // Performs the original shared array, owned root and disabled-trail checks.
                var body = new PreparedDrawingParticleBody(root, renderer, root.scene.IsValid(), null, null,
                    allowOrdinaryModes: false, allowCameraBillboardModes: true);
                if (body.OriginalSlots[0] != material)
                {
                    reason = "The live Billboard body does not retain its exact stored Material slot.";
                    return false;
                }
                var streams = new List<ParticleSystemVertexStream>();
                renderer.GetActiveVertexStreams(streams);
                prepared = new PreparedStoredParticleBody(body, owner, carrier, streams.ToArray());
                return true;
            }
            catch (NotSupportedException failure)
            {
                reason = failure.Message;
                return false;
            }
        }

        private void EnsureParticleForwardOwners()
        {
            if (storedParticleOwners != null) return;
            var owners = new Dictionary<Material, PreparedParticleForwardMaterial>();
            var carriers = new Dictionary<ShaderConversionReport, PreparedParticleForwardCohort>();
            foreach (var owner in CaptureLoadPlan.ParticleForwardMaterials)
            {
                var native = Get(owner.MemberId, owner.PathId) as Material;
                if (!native) continue;
                if (owners.ContainsKey(native))
                    throw new System.IO.InvalidDataException("Stored particle owners resolved to the same native Material.");
                owners.Add(native, owner);
            }
            foreach (var carrier in CaptureLoadPlan.ParticleForwardCohorts) carriers.Add(carrier.Report, carrier);
            particleForwardCarriers = carriers;
            storedParticleOwners = owners;
        }
    }
}
