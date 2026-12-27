using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Pins dormant renderer owners whose original Materials have an exact serialized null Shader pointer.</summary>
    /// <remarks>The caller must prove each supplied Material has serialized m_Shader (0,0), retains its exact native
    /// Shader getter, and is referenced only by authored disabled renderers or inactive descendants. No executable,
    /// conversion report or Shader name is inferred. Use on the creating Unity main thread outside rendering.
    /// This handoff changes nothing; complete RequireRegistration before exposing the clone. Retain the root,
    /// original Materials, Shaders and geometry until the resulting registrations are released.</remarks>
    public sealed class PreviewDormantSourceNullShaderHandoff
    {
        private readonly GameObject root;
        internal readonly PreviewMonoShaderRegistration.DeferredInactiveNullRenderer[] Entries;
        internal readonly Shader[] OpaqueShaders;
        private bool registered;

        private PreviewDormantSourceNullShaderHandoff(GameObject root,
            PreviewMonoShaderRegistration.DeferredInactiveNullRenderer[] entries, Shader[] shaders)
        { this.root = root; Entries = entries; OpaqueShaders = shaders; }

        /// <summary>Number of complete renderer owners to suppress without supplying a draw.</summary>
        public int RendererCount => Entries.Length;

        /// <summary>Snapshots exact dormant owners before either preview runtime changes their slots.</summary>
        /// <param name="root">Active borrowed complete preview clone. Outside staging inactivity does not prove dormancy.</param>
        /// <param name="sourceNullShaders">Exact original Material keys and their live opaque native Shader getters,
        /// supported by the caller's serialized source and authored dormancy proof.</param>
        /// <returns>A single-registration handoff owning no native resources and changing no state.</returns>
        /// <exception cref="ArgumentException">The map is empty or a Material has no exact renderer use below root.</exception>
        /// <exception cref="NotSupportedException">An owner is active, unsupported, changed, or selects a converted marker Shader.</exception>
        public static PreviewDormantSourceNullShaderHandoff Create(GameObject root, IReadOnlyDictionary<Material, Shader> sourceNullShaders)
        {
            if (!root || sourceNullShaders == null) throw new ArgumentNullException();
            if (!root.activeInHierarchy || sourceNullShaders.Count == 0)
                throw new ArgumentException("Dormant source-null ownership requires an active root and exact non-empty source proof.");
            foreach (var pair in sourceNullShaders)
                if (!pair.Key || !pair.Value || pair.Key.shader != pair.Value
                    || pair.Value.keywordSpace.FindKeyword(SupportContract.Keyword).isValid)
                    throw new NotSupportedException("Source-null Shader pins require untouched live opaque Material/Shader getters without a converted marker.");
            var entries = new List<PreviewMonoShaderRegistration.DeferredInactiveNullRenderer>();
            var used = new HashSet<Material>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                if (!slots.Any(material => material && sourceNullShaders.ContainsKey(material))) continue;
                foreach (var material in slots.Where(material => material && sourceNullShaders.ContainsKey(material)))
                {
                    if (material.shader != sourceNullShaders[material])
                        throw new NotSupportedException("A source-null Material changed its opaque Shader getter before handoff.");
                    used.Add(material);
                }
                entries.Add(PreviewMonoShaderRegistration.DeferredInactiveNullRenderer.CreateSourceNull(root, renderer, slots));
            }
            if (sourceNullShaders.Keys.Any(material => !used.Contains(material)))
                throw new ArgumentException("A source-null Material has no exact original renderer use in the registered clone.");
            return new PreviewDormantSourceNullShaderHandoff(root, entries.ToArray(), sourceNullShaders.Values.Distinct().ToArray());
        }

        /// <summary>Reports exact renderer membership so a consumer can omit whole dormant owners from pass selection.</summary>
        /// <param name="renderer">An original renderer identity in the complete preview clone.</param>
        /// <returns>True only for a renderer pinned by this handoff.</returns>
        public bool ContainsRenderer(Renderer renderer) => Entries.Any(entry => entry.Renderer == renderer);

        internal void ValidatePending(GameObject expectedRoot)
        {
            if (registered || !root || expectedRoot != root)
                throw new NotSupportedException("The dormant source-null handoff is consumed, destroyed or belongs to another root.");
            foreach (var entry in Entries) entry.ValidatePending();
        }

        internal void MarkRegistered() { registered = true; }

        /// <summary>Requires applied stock-draw suppression for every selected complete renderer.</summary>
        /// <param name="registration">The new controlled registration, before exposing the clone.</param>
        /// <exception cref="NotSupportedException">Any selected owner did not obtain its exact deferred lifetime.</exception>
        public void RequireRegistration(PreviewMonoShaderRegistration registration)
        {
            if (!registered || registration == null || !registration.OwnsDormantSourceNull(root, Entries))
                throw new NotSupportedException("Dormant source-null owners have no exact applied controlled registration; dispose both registrations.");
            foreach (var entry in Entries) entry.Validate();
        }
    }
}
