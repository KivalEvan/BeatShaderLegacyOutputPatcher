using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Read-only renderer partition for source-certified native no-geometry particle owners.</summary>
    /// <remarks>Create on Unity's main thread outside rendering, before either registration changes Materials.
    /// Keep both source and clone owners alive through registration release. This handoff supplies no draw,
    /// input, Material copy or simulation change. Complete <see cref="RequireRegistration"/> before exposing the clone.</remarks>
    public sealed class PreviewNativeNoGeometryParticleHandoff
    {
        private sealed class Entry
        {
            internal ParticleSystemRenderer Source, Clone;
            internal ParticleSystem SourceSystem, CloneSystem;
            internal Material[] SourceSlots, CloneSlots;
            internal Shader[] SourceShaders;
            internal bool[] SourceInstancing;
            internal PreviewMaterialColorCopy ColorCopy;
            internal Action RequireSourceCertificate;
        }

        private readonly GameObject root;
        private readonly Entry[] entries;
        private bool completed;

        private PreviewNativeNoGeometryParticleHandoff(GameObject root, Entry[] entries)
        { this.root = root; this.entries = entries; }

        /// <summary>Number of exact certified renderers excluded from the explicit legacy companion route.</summary>
        public int RendererCount => entries.Length;

        /// <summary>Pins certified native one-body-slot owners and their complete unchanged source arrays.</summary>
        /// <param name="root">Borrowed complete owned clone.</param>
        /// <param name="sourceOrigins">Exact clone-to-source Renderer getters established by the loader.</param>
        /// <param name="sourceCertificates">Matching per-clone checks for the original activation, current source,
        /// root, slots, Shader, capability and native state lineage. Checks must throw when proof is lost.</param>
        /// <param name="materialColorCopies">Existing exact immutable _Color copy witnesses, or null. Other Material aliases reject.</param>
        /// <returns>A one-use partition. Other consumers of the same Material or Shader retain their route.</returns>
        /// <exception cref="ArgumentNullException">An input is unavailable.</exception>
        /// <exception cref="NotSupportedException">The exact nonempty certified owner set or native getters do not match.</exception>
        public static PreviewNativeNoGeometryParticleHandoff Create(GameObject root,
            IReadOnlyDictionary<ParticleSystemRenderer, ParticleSystemRenderer> sourceOrigins,
            IReadOnlyDictionary<ParticleSystemRenderer, Action> sourceCertificates,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies = null)
        {
            if (!root || sourceOrigins == null || sourceCertificates == null) throw new ArgumentNullException();
            if (sourceOrigins.Count == 0 || sourceOrigins.Count != sourceCertificates.Count
                || sourceCertificates.Any(pair => pair.Value == null || !sourceOrigins.ContainsKey(pair.Key)))
                throw new NotSupportedException("A no-geometry handoff requires the same nonempty exact source and certificate owner set.");
            var entries = sourceOrigins.Select(pair =>
            {
                if (!pair.Key || !pair.Value || pair.Key == pair.Value)
                    throw new NotSupportedException("A no-geometry handoff requires distinct live source and clone getters.");
                var slots = pair.Value.sharedMaterials;
                var cloneSlots = pair.Key.sharedMaterials;
                PreviewMaterialColorCopy colorCopy = null;
                if (cloneSlots.Length == 1 && cloneSlots[0]) materialColorCopies?.TryGetValue(cloneSlots[0], out colorCopy);
                return new Entry { Source = pair.Value, Clone = pair.Key,
                    SourceSystem = pair.Value.GetComponent<ParticleSystem>(), CloneSystem = pair.Key.GetComponent<ParticleSystem>(),
                    SourceSlots = slots, CloneSlots = cloneSlots, ColorCopy = colorCopy,
                    SourceShaders = slots.Select(material => material ? material.shader : null).ToArray(),
                    SourceInstancing = slots.Select(material => material && material.enableInstancing).ToArray(),
                    RequireSourceCertificate = sourceCertificates[pair.Key] };
            }).ToArray();
            var handoff = new PreviewNativeNoGeometryParticleHandoff(root, entries);
            handoff.ValidatePending(root);
            return handoff;
        }

        internal void ValidatePending(GameObject expectedRoot)
        {
            if (completed || !root || expectedRoot != root)
                throw new NotSupportedException("The no-geometry handoff is completed or lost its exact preview root.");
            foreach (var entry in entries)
            {
                entry.RequireSourceCertificate();
                entry.ColorCopy?.Validate();
                if (!entry.Source || !entry.Clone || !entry.SourceSystem || !entry.CloneSystem
                    || entry.Source.GetComponent<ParticleSystem>() != entry.SourceSystem
                    || entry.Clone.GetComponent<ParticleSystem>() != entry.CloneSystem
                    || entry.Source.renderMode != ParticleSystemRenderMode.None || entry.Clone.renderMode != ParticleSystemRenderMode.None
                    || entry.SourceSystem.trails.enabled || entry.CloneSystem.trails.enabled
                    || entry.Clone.transform != root.transform && !entry.Clone.transform.IsChildOf(root.transform)
                    || entry.SourceSlots.Length <= 1 || entry.CloneSlots.Length != 1 || !entry.CloneSlots[0]
                    || (entry.ColorCopy?.Original ?? entry.CloneSlots[0]) != entry.SourceSlots[0]
                    || entry.ColorCopy != null && entry.ColorCopy.Material != entry.CloneSlots[0]
                    || !entry.Source.sharedMaterials.SequenceEqual(entry.SourceSlots)
                    || !entry.Clone.sharedMaterials.SequenceEqual(entry.CloneSlots))
                    throw new NotSupportedException("A certified no-geometry handoff lost its exact source, native sole-body slot or renderer ownership.");
                for (int slot = 0; slot < entry.SourceSlots.Length; slot++)
                {
                    var material = entry.SourceSlots[slot];
                    if (ReferenceEquals(material, null)) continue;
                    if (!material || material.shader != entry.SourceShaders[slot]
                        || material.enableInstancing != entry.SourceInstancing[slot])
                        throw new NotSupportedException("A certified no-geometry source Material changed its exact Shader or capability.");
                }
            }
        }

        internal bool Owns(Renderer renderer) => entries.Any(entry => entry.Clone == renderer);

        /// <summary>Requires each exact one-slot native state owner in the returned controlled registration.</summary>
        /// <param name="registration">Applied controlled registration for the same root, before exposure.</param>
        /// <exception cref="NotSupportedException">An owner is absent, changed, failed or already handed off.</exception>
        /// <remarks>Failure requires disposing both registrations. Successful completion supplies no geometry and
        /// retains the existing runtime's before-Cull mode, trail, array, Shader, capability and ancestry guards.</remarks>
        public void RequireRegistration(PreviewMonoShaderRegistration registration)
        {
            ValidatePending(root);
            if (registration == null) throw new NotSupportedException("Certified no-geometry particles require their actual controlled registration.");
            foreach (var entry in entries)
                registration.RequireNativeNoGeometryOwner(root, entry.Clone, entry.CloneSystem, entry.CloneSlots);
            completed = true;
        }
    }
}
