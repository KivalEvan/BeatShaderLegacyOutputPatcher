using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Exact None-mode emitters whose active trails retain the existing service-free native route.</summary>
    /// <remarks>The caller establishes every Material/Shader report association from the selected prefab's serialized graph.
    /// Only dormant body0 is excluded from the controlled viewer on each selected emitter. Original trail geometry,
    /// slots, Materials, Shader selectors and instancing flags remain unchanged. This owner supplies no source inputs
    /// and grants no instanced, capture or custom pass service. Retain the root and source objects until retirement.</remarks>
    public sealed class PreviewNativeLegacyTrailHandoff
    {
        private sealed class Entry
        {
            internal readonly ParticleSystemRenderer Renderer;
            internal readonly ParticleSystem Particle;
            internal readonly Material[] Materials;
            internal readonly Shader[] Shaders;
            internal readonly ShaderConversionReport TrailReport;
            private readonly GameObject root;
            private readonly bool originalForceOff, bodyInstancing, originalGpuInstancing;
            private readonly Transform[] ancestors;
            private readonly ParticleSystemVertexStream[] bodyStreams, trailStreams;
            private readonly string[][] keywords;
            private readonly int[] queues;
            private readonly List<Material> currentMaterials = new List<Material>();
            private readonly List<ParticleSystemVertexStream> currentBodyStreams = new List<ParticleSystemVertexStream>();
            private readonly List<ParticleSystemVertexStream> currentTrailStreams = new List<ParticleSystemVertexStream>();
            private bool ownsSuppression, lostSuppression;
            private string failure;

            internal Entry(GameObject root, ParticleSystemRenderer renderer, ShaderConversionReport trailReport)
            {
                this.root = root; Renderer = renderer; TrailReport = trailReport;
                Particle = renderer.GetComponent<ParticleSystem>(); Materials = renderer.sharedMaterials;
                if (Materials.Length != 2 || Materials.Any(material => !material || !material.shader))
                    throw new NotSupportedException("A native legacy trail handoff requires complete original body0 and trail1 Materials and Shader identities.");
                Shaders = Materials.Select(material => material.shader).ToArray();
                originalForceOff = renderer.forceRenderingOff; bodyInstancing = Materials[0].enableInstancing;
                originalGpuInstancing = renderer.enableGPUInstancing;
                var hierarchy = new List<Transform>();
                for (var current = renderer.transform; current; current = current.parent)
                {
                    hierarchy.Add(current);
                    if (current == root.transform) break;
                }
                ancestors = hierarchy.ToArray();
                var streams = new List<ParticleSystemVertexStream>();
                renderer.GetActiveVertexStreams(streams); bodyStreams = streams.ToArray(); streams.Clear();
                renderer.GetActiveTrailVertexStreams(streams); trailStreams = streams.ToArray();
                keywords = Materials.Select(material => material.shaderKeywords.OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray()).ToArray();
                queues = Materials.Select(material => material.renderQueue).ToArray();
                ValidateState();
            }

            private void ValidateState()
            {
                if (!root || !Renderer || !Particle)
                    throw new NotSupportedException("A native legacy trail handoff lost its exact live root, renderer or ParticleSystem.");
                Renderer.GetSharedMaterials(currentMaterials);
                if (Renderer.GetComponent<ParticleSystem>() != Particle
                    || Renderer.transform != root.transform && !Renderer.transform.IsChildOf(root.transform)
                    || Renderer.renderMode != ParticleSystemRenderMode.None || !Particle.trails.enabled
                    || !currentMaterials.SequenceEqual(Materials)
                    || Renderer.sharedMaterial != Materials[0] || Renderer.trailMaterial != Materials[1]
                    || !Materials[0] || !Materials[1] || !Shaders[0] || !Shaders[1]
                    || Materials[0].shader != Shaders[0] || Materials[1].shader != Shaders[1]
                    || Materials[0].enableInstancing != bodyInstancing || Materials[1].enableInstancing
                    || Renderer.enableGPUInstancing != originalGpuInstancing
                    || Renderer.forceRenderingOff != (ownsSuppression || originalForceOff))
                    throw new NotSupportedException("A native legacy trail handoff changed its exact root, emitter, None/trail mode, source slots, Material/Shader identities, instancing or visibility state; unregister before exposing its dormant body.");
                for (int slot = 0; slot < Materials.Length; slot++)
                {
                    var currentKeywords = Materials[slot].shaderKeywords;
                    if (Materials[slot].renderQueue != queues[slot] || currentKeywords.Length != keywords[slot].Length
                        || currentKeywords.Any(keyword => !keywords[slot].Contains(keyword, StringComparer.Ordinal)))
                        throw new NotSupportedException("A native legacy trail handoff changed its exact Material keyword/queue profile.");
                }
                for (int index = 0; index < ancestors.Length; index++)
                    if (!ancestors[index] || (index + 1 < ancestors.Length ? ancestors[index].parent != ancestors[index + 1] : ancestors[index] != root.transform))
                        throw new NotSupportedException("A native legacy trail handoff changed its exact renderer-to-root ancestry.");
                Renderer.GetActiveVertexStreams(currentBodyStreams);
                if (!currentBodyStreams.SequenceEqual(bodyStreams)) throw new NotSupportedException("A native legacy trail handoff changed its original body streams.");
                Renderer.GetActiveTrailVertexStreams(currentTrailStreams);
                if (!currentTrailStreams.SequenceEqual(trailStreams)) throw new NotSupportedException("A native legacy trail handoff changed its original trail streams.");
                PreviewMonoShaderRuntime.ValidateServiceFreeNativeShader(Shaders[1], TrailReport);
            }

            internal void Validate(bool failClosed)
            {
                if (ownsSuppression && Renderer && !Renderer.forceRenderingOff)
                {
                    ownsSuppression = false; lostSuppression = true;
                    failure = failure ?? "A failed native legacy trail handoff lost its owned stock-draw suppression; unregister before further drawing.";
                }
                try
                {
                    if (failure != null) throw new NotSupportedException(failure);
                    ValidateState();
                }
                catch (NotSupportedException exception)
                {
                    failure = failure ?? exception.Message;
                    if (failClosed && Renderer && !Renderer.forceRenderingOff)
                    {
                        Renderer.forceRenderingOff = true;
                        // Once another writer replaces our visibility state, never restore
                        // a later value as though uninterrupted ownership had survived.
                        if (!lostSuppression) ownsSuppression = true;
                    }
                    throw;
                }
            }

            internal void Retire()
            {
                if (ownsSuppression && Renderer && Renderer.forceRenderingOff)
                    Renderer.forceRenderingOff = originalForceOff;
                ownsSuppression = false;
            }

            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
                ["ParticleSystemId"] = Particle ? Particle.GetInstanceID() : 0,
                ["ParticleCount"] = Particle ? Particle.particleCount : 0,
                ["RegistrationRootId"] = root ? root.GetInstanceID() : 0,
                ["OriginalAncestorIds"] = ancestors.Select(value => value ? value.GetInstanceID() : 0).ToArray(),
                ["OriginalBodyStreams"] = bodyStreams.Select(value => value.ToString()).ToArray(),
                ["OriginalTrailStreams"] = trailStreams.Select(value => value.ToString()).ToArray(),
                ["OriginalGpuInstancing"] = originalGpuInstancing,
                ["OriginalMaterialIds"] = Materials.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["OriginalShaderIds"] = Shaders.Select(shader => shader ? shader.GetInstanceID() : 0).ToArray(),
                ["CurrentMaterialIds"] = Renderer ? Renderer.sharedMaterials.Select(material => material ? material.GetInstanceID() : 0).ToArray() : Array.Empty<int>(),
                ["BodyMaterialId"] = Materials[0] ? Materials[0].GetInstanceID() : 0,
                ["TrailMaterialId"] = Materials[1] ? Materials[1].GetInstanceID() : 0,
                ["TrailSerializedFile"] = TrailReport.SerializedFile, ["TrailShaderPathId"] = TrailReport.ShaderPathId,
                ["BodyViewerExcludedOnThisEmitterOnly"] = true,
                ["ActiveTrailRoute"] = "Unchanged native service-free narrow Shader; no controlled draw or source-input producer",
                ["OriginalForceRenderingOff"] = originalForceOff, ["OwnsFailureSuppression"] = ownsSuppression,
                ["LostFailureSuppression"] = lostSuppression, ["Error"] = failure
            };
        }

        private readonly GameObject root;
        private readonly Entry[] entries;
        private object owner;
        private bool applied, retired;
        private int beforeCullValidationCount, lastBeforeCullFrame = -1;

        private PreviewNativeLegacyTrailHandoff(GameObject root, Entry[] entries) { this.root = root; this.entries = entries; }

        /// <summary>Captures selected complete None-mode body/trail emitters and their exact service-free trail reports.</summary>
        /// <param name="root">Borrowed owned-clone root. Each selected renderer must remain under it.</param>
        /// <param name="reports">Exact native trail Shader/report associations already proved from the source prefab graph.</param>
        /// <param name="renderers">Distinct emitters with enabled trails and unchanged complete body0/trail1 Materials.</param>
        /// <returns>A single-use handoff. Transfer it only to its matching controlled registration.</returns>
        /// <exception cref="ArgumentException">A renderer is duplicated or no exact report belongs to its trail.</exception>
        /// <exception cref="NotSupportedException">A source slot, emitter mode or native narrow-pass contract is unsupported.</exception>
        public static PreviewNativeLegacyTrailHandoff Create(GameObject root,
            IReadOnlyDictionary<Shader, ShaderConversionReport> reports, IEnumerable<ParticleSystemRenderer> renderers)
        {
            if (!root || reports == null || renderers == null) throw new ArgumentNullException();
            var selected = renderers.ToArray();
            if (selected.Length == 0 || selected.Any(renderer => !renderer) || selected.Distinct().Count() != selected.Length)
                throw new ArgumentException("A native legacy trail handoff requires distinct live selected emitters.");
            var entries = selected.Select(renderer =>
            {
                var materials = renderer.sharedMaterials;
                if (materials.Length != 2 || !materials[1] || !materials[1].shader
                    || !reports.TryGetValue(materials[1].shader, out var report))
                    throw new ArgumentException("A native legacy trail has no exact selected Shader/report association.");
                return new Entry(root, renderer, report);
            }).ToArray();
            return new PreviewNativeLegacyTrailHandoff(root, entries);
        }

        internal bool VisibleTo(Camera camera) => entries.Any(entry => entry.Renderer && entry.Renderer.enabled
            && entry.Renderer.gameObject.activeInHierarchy && (camera.cullingMask & (1 << entry.Renderer.gameObject.layer)) != 0);
        internal bool Owns(Renderer renderer) => !retired && entries.Any(entry => entry.Renderer == renderer);
        internal void Claim(GameObject expectedRoot, object registration)
        {
            if (retired || owner != null || !root || root != expectedRoot || registration == null)
                throw new InvalidOperationException("A native legacy trail handoff belongs to one matching root and registration.");
            foreach (var entry in entries) entry.Validate(false);
            owner = registration;
        }
        internal void Apply(object registration)
        {
            if (retired || applied || owner != registration) throw new InvalidOperationException("The native legacy trail handoff has no matching pending owner.");
            foreach (var entry in entries) entry.Validate(false);
            applied = true;
        }
        internal void ValidateBeforeCull(bool beforeNativeCull = false)
        {
            if (beforeNativeCull) { beforeCullValidationCount++; lastBeforeCullFrame = Time.frameCount; }
            if (retired || !applied) throw new InvalidOperationException("The native legacy trail handoff is not applied.");
            NotSupportedException first = null;
            foreach (var entry in entries)
                try { entry.Validate(true); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            if (first != null) throw first;
        }
        internal void Retire(object registration)
        {
            if (owner != registration || retired) return;
            retired = true;
            foreach (var entry in entries) entry.Retire();
        }
        /// <summary>Requires this handoff's exact applied controlled lifetime before exposing its native trails.</summary>
        /// <param name="registration">The new registration returned by a native trail registration overload.</param>
        /// <exception cref="NotSupportedException">The handoff was not transferred to this registration.</exception>
        public void RequireRegistration(PreviewMonoShaderRegistration registration)
        {
            if (retired || !applied || owner != registration || registration == null || !registration.OwnsNativeLegacyTrails(root, this))
                throw new NotSupportedException("The native legacy trail handoff has no exact applied controlled registration; dispose both registrations.");
            ValidateBeforeCull();
        }
        /// <summary>Returns detached exact-owner, pre-cull validation and latched failure evidence.</summary>
        /// <returns>A detached snapshot; counts show CPU validation only, not native geometry or GPU delivery.</returns>
        /// <remarks>Read on the creating Unity main thread while borrowed source objects remain alive.</remarks>
        public IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object>
        {
            ["RendererCount"] = entries.Length, ["RegistrationRootId"] = root ? root.GetInstanceID() : 0,
            ["Applied"] = applied, ["Retired"] = retired,
            ["BeforeCullValidationCount"] = beforeCullValidationCount, ["LastBeforeCullFrame"] = lastBeforeCullFrame,
            ["Entries"] = entries.Select(entry => (object)entry.Diagnostics()).ToArray(),
            ["GeometryOrInputServiceSupplied"] = false
        };
        internal object[] Diagnostics() => new object[] { GetDiagnostics() };
    }
}
