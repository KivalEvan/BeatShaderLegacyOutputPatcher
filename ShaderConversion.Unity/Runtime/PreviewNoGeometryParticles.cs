using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRegistration
    {
        // None disables body geometry; a disabled Trails module supplies none either.
        // This owner leaves simulation, Lights, slots, Shader state and activity native.
        private sealed class NoGeometryParticleOwner
        {
            internal readonly ParticleSystemRenderer Renderer;
            private readonly GameObject root;
            private readonly ParticleSystem particle;
            private readonly Transform rootParent;
            private readonly Transform[] ancestors;
            private readonly Material[] materials;
            private readonly Shader[] shaders;
            private readonly bool[] instancing;
            private readonly bool originalForceOff;
            private bool suppressed;
            private string failure;
            internal NoGeometryParticleOwner(GameObject root, ParticleSystemRenderer renderer, Material[] materials)
            {
                this.root = root; Renderer = renderer; particle = renderer.GetComponent<ParticleSystem>();
                rootParent = root.transform.parent; ancestors = ParticleAncestry(renderer.transform, root.transform);
                this.materials = (Material[])materials.Clone();
                shaders = materials.Select(material => material ? material.shader : null).ToArray();
                instancing = materials.Select(material => material && material.enableInstancing).ToArray();
                originalForceOff = renderer.forceRenderingOff; Validate();
            }
            internal void Validate()
            {
                try
                {
                    if (failure != null) throw new NotSupportedException(failure);
                    if (!root || root.transform.parent != rootParent || !Renderer || !particle
                        || Renderer.GetComponent<ParticleSystem>() != particle || Renderer.renderMode != ParticleSystemRenderMode.None
                        || particle.trails.enabled || Renderer.forceRenderingOff != originalForceOff
                        || !Renderer.sharedMaterials.SequenceEqual(materials))
                        throw new NotSupportedException("A native None-mode/disabled-trails owner changed geometry, Material ownership or ancestry; unregister before enabling geometry.");
                    for (int index = 0; index < ancestors.Length; index++)
                        if (!ancestors[index] || ancestors[index].parent != (index + 1 < ancestors.Length ? ancestors[index + 1] : rootParent))
                            throw new NotSupportedException("A native no-geometry particle owner left its exact registered root.");
                    for (int slot = 0; slot < materials.Length; slot++)
                        if (materials[slot] && (materials[slot].shader != shaders[slot] || materials[slot].enableInstancing != instancing[slot])
                            || !materials[slot] && shaders[slot])
                            throw new NotSupportedException("A native no-geometry particle Material/Shader owner changed.");
                }
                catch (NotSupportedException error)
                {
                    failure = error.Message;
                    if (Renderer && !Renderer.forceRenderingOff) { Renderer.forceRenderingOff = true; suppressed = true; }
                    throw;
                }
            }
            internal void Retire()
            {
                if (suppressed && Renderer && Renderer.forceRenderingOff) Renderer.forceRenderingOff = originalForceOff;
            }
            internal void RequireMaterials(ParticleSystem expectedParticle, Material[] expectedMaterials)
            {
                if (particle != expectedParticle || !materials.SequenceEqual(expectedMaterials))
                    throw new NotSupportedException("A certified no-geometry particle did not retain its exact original Material owner.");
                Validate();
            }
            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0, ["OriginalMaterialSlotCount"] = materials.Length,
                ["BodyMode"] = "None", ["TrailsEnabled"] = false, ["DrawsSupplied"] = 0,
                ["Policy"] = "Native None body with disabled trails has no renderer geometry; simulation, Lights, activity, Materials and all settings remain unchanged. Mode/trail/owner drift suppresses before Cull and requires re-registration.",
                ["Failure"] = failure
            };
        }
        private readonly List<NoGeometryParticleOwner> noGeometryParticles = new List<NoGeometryParticleOwner>();

        internal void RequireNativeNoGeometryOwner(GameObject root, ParticleSystemRenderer renderer,
            ParticleSystem particle, Material[] materials)
        {
            if (disposed || error != null || !root || registeredRoot != root || !renderer || !particle
                || materials == null || materials.Length != 1)
                throw new NotSupportedException("A certified no-geometry particle has no live controlled registration for its exact root.");
            var matching = noGeometryParticles.Where(owner => owner.Renderer == renderer).ToArray();
            if (matching.Length != 1)
                throw new NotSupportedException("A certified no-geometry particle requires exactly its own installed native state owner.");
            matching[0].RequireMaterials(particle, materials);
        }
    }
}
