using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // A selected source capability belongs to the complete native pair, not to an
    // arbitrary trail contract. The existing role owner still guards its geometry,
    // streams, sorting, property blocks, private pass state and deferred lifetime.
    internal sealed class PreviewNativeParticleRolePairCapability
    {
        private readonly ParticleSystemRenderer renderer;
        private readonly ParticleSystem particle;
        private readonly Material[] sources, copies;
        private readonly Shader[] shaders;
        private readonly bool[] instancing;
        private readonly ParticleSystemRenderSpace alignment;
        private readonly bool gpuInstancing;
        private readonly string rendererFile;
        private readonly long rendererPathId;
        private readonly PreviewNativeParticleRoleReceipt[][] receipts;
        private readonly PreviewMaterialPassSelection[][] selections;
        private readonly KeyValuePair<string, bool>[][][] states;
        private readonly PreviewMonoShaderContract[][] contracts;

        private PreviewNativeParticleRolePairCapability(ParticleSystemRenderer renderer, ParticleSystem particle,
            Material[] sources, Material[] copies, PreviewMonoShaderContract[][] slots)
        {
            this.renderer = renderer; this.particle = particle; this.sources = (Material[])sources.Clone(); this.copies = copies;
            shaders = sources.Select(source => source.shader).ToArray(); instancing = sources.Select(source => source.enableInstancing).ToArray();
            alignment = renderer.alignment; gpuInstancing = renderer.enableGPUInstancing;
            var request = slots[0][0].ParticleRole.Request; rendererFile = request.RendererFile; rendererPathId = request.RendererPathId;
            receipts = slots.Select(row => row.Select(contract => contract.ParticleRole).ToArray()).ToArray();
            selections = slots.Select(row => row.Select(contract => contract.MaterialPassSelection).ToArray()).ToArray();
            states = slots.Select(row => row.Select(contract => contract.MaterialPassSelection?.States.ToArray()).ToArray()).ToArray();
            contracts = slots.Select(row => row.Select(contract => contract.WithNativeParticleRolePairCapability(this)).ToArray()).ToArray();
        }

        // This is the metadata half of the actual binding boundary. Runtime binding
        // additionally requires live original slot identities and the mixed group owner.
        internal static bool HasCompleteSelectedPair(PreviewMonoShaderContract[][] slots, bool[] sourceInstancing)
        {
            if (slots == null || slots.Length != 2 || sourceInstancing == null || sourceInstancing.Length != 2
                || slots.Any(row => row == null || row.Length == 0 || row.Any(contract => contract == null))
                || !slots.SelectMany(row => row).Any(contract => contract.NativeMixedCameraParticleGroupsDiagnostic)) return false;
            var first = slots[0][0].ParticleRole?.Request;
            if (first == null) return false;
            for (int slot = 0; slot < 2; slot++)
            {
                var owner = slots[slot][0].ParticleRole?.Request;
                if (owner == null || slots[slot].Select(contract => contract.PassIndex).Distinct().Count() != slots[slot].Length
                    || !slots[slot].Select(contract => contract.PassIndex).SequenceEqual(slots[slot].Select(contract => contract.PassIndex).OrderBy(index => index))) return false;
                foreach (var contract in slots[slot])
                {
                    var role = contract.ParticleRole; var request = role?.Request;
                    if (request == null || request.StaticMaterialSlot || request.Slot != slot
                        || request.RendererFile != first.RendererFile || request.RendererPathId != first.RendererPathId
                        || request.MaterialFile != owner.MaterialFile || request.MaterialPathId != owner.MaterialPathId
                        || contract.Report.SerializedFile != request.Report.SerializedFile || contract.Report.ShaderPathId != request.Report.ShaderPathId
                        || contract.PassIndex < 0 || contract.PassIndex >= role.Tags.Count || contract.PrimaryPassCount != role.Tags.Count
                        || role.SourceLightModes.Count != role.Tags.Count || contract.LightMode != role.SourceLightModes[contract.PassIndex]
                        || !PreviewNativeParticleProfiles.CameraPass(contract) || contract.NativeVertexInputInheritance?.Matches(contract) != true
                        || contract.MaterialPassSelection != null && contract.MaterialPassSelection.States.Any(state => state.Value && IsObjectSelector(state.Key))
                        || sourceInstancing[slot] && (!contract.HasRetainedInstancingCapabilityProfile
                            || contract.MaterialPassSelection?.RetainsSourceInstancingCapability != true
                            || !contract.MaterialPassSelection.States.TryGetValue("INSTANCING_ON", out bool enabled) || enabled)) return false;
                }
            }
            return true;
        }

        internal static PreviewMonoShaderContract[][] Bind(ParticleSystemRenderer renderer, ParticleSystem particle,
            Material[] sources, Material[] copies, PreviewMonoShaderContract[][] slots)
        {
            if (!renderer || !particle || renderer.GetComponent<ParticleSystem>() != particle || !particle.trails.enabled
                || renderer.renderMode != ParticleSystemRenderMode.Billboard || sources == null || sources.Length != 2
                || copies == null || copies.Length != 2 || sources.Any(source => !source || !source.shader)
                || !renderer.sharedMaterials.SequenceEqual(sources) || renderer.trailMaterial != sources[1]
                || !HasCompleteSelectedPair(slots, sources.Select(source => source.enableInstancing).ToArray())
                || !slots.SelectMany(row => row).Any(contract => contract.HasNativeMixedCameraParticleMaterialGroups)
                || slots.Select((row, slot) => row.Any(contract => contract.ParticleRoleRenderer != renderer
                    || contract.MaterialPassSelection != null && contract.MaterialPassSelection.Source != sources[slot])).Any(value => value)) return slots;
            foreach (var contract in slots.SelectMany(row => row)) contract.MaterialPassSelection?.Validate(sources[contract.ParticleRole.Request.Slot]);
            return new PreviewNativeParticleRolePairCapability(renderer, particle, sources, copies, slots).contracts;
        }

        internal bool Allows(PreviewMonoShaderContract selected)
        {
            if (!renderer || !particle || renderer.GetComponent<ParticleSystem>() != particle || !particle.trails.enabled
                || renderer.renderMode != ParticleSystemRenderMode.Billboard || renderer.alignment != alignment || renderer.enableGPUInstancing != gpuInstancing
                || sources.Where((source, slot) => !source || source.shader != shaders[slot] || source.enableInstancing != instancing[slot]).Any()
                || !HasCompleteSelectedPair(contracts, instancing)) return false;
            var current = renderer.sharedMaterials;
            if (!current.SequenceEqual(sources) && !current.SequenceEqual(copies)) return false;
            bool found = false;
            for (int slot = 0; slot < 2; slot++)
                for (int pass = 0; pass < contracts[slot].Length; pass++)
                {
                    var contract = contracts[slot][pass]; var selection = selections[slot][pass];
                    if (contract.ParticleRoleRenderer != renderer || !ReferenceEquals(contract.ParticleRole, receipts[slot][pass])
                        || contract.ParticleRole.Request.RendererFile != rendererFile || contract.ParticleRole.Request.RendererPathId != rendererPathId
                        || !ReferenceEquals(contract.MaterialPassSelection, selection)
                        || selection != null && (selection.Source != sources[slot] || selection.States.Count != states[slot][pass].Length
                            || !states[slot][pass].All(state => selection.States.TryGetValue(state.Key, out bool value) && value == state.Value))) return false;
                    found |= ReferenceEquals(contract, selected);
                }
            return found;
        }

        private static bool IsObjectSelector(string keyword)
            => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON";
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private PreviewNativeParticleRolePairCapability nativeParticleRolePairCapability;
        internal bool HasNativeParticleRolePairInstancingCapability => nativeParticleRolePairCapability?.Allows(this) == true;
        internal PreviewMonoShaderContract WithNativeParticleRolePairCapability(PreviewNativeParticleRolePairCapability capability)
        {
            var copy = (PreviewMonoShaderContract)MemberwiseClone(); copy.nativeParticleRolePairCapability = capability; return copy;
        }
    }
}
