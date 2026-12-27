using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Owns stock-draw suppression for source-proven geometryless MeshRenderer owners.</summary>
    /// <remarks>Exploratory preview contract. The caller must prove the original serialized GameObject has exactly
    /// its Transform and MeshRenderer, no static batch or additional vertex stream, and exact original full Material
    /// and Shader getters. This registration supplies no geometry, shader conversion or inputs. Use on the creating
    /// Unity main thread, outside rendering. Keep borrowed owners alive; destroy/retire the clone before disposal.
    /// Authored enabled/activity and component/material identities are preserved. Producer or owner drift latches
    /// rejection before camera rendering while owned forceRenderingOff suppression prevents a new producer drawing.</remarks>
    public sealed class PreviewNoGeometryRendererRegistration : IDisposable
    {
        private sealed class Entry
        {
            internal readonly MeshRenderer Renderer;
            private readonly GameObject root;
            private readonly GameObject owner;
            private readonly Transform rootParent;
            private readonly Component[] components;
            private readonly Material[] materials;
            private readonly Shader[] shaders;
            private readonly Transform[] ancestors;
            private readonly bool[] activity;
            private readonly bool enabled, originalForceOff;
            private bool applied, ownsSuppression;

            internal Entry(GameObject root, MeshRenderer renderer, PreviewRendererValidationScratch scratch)
            {
                this.root = root; Renderer = renderer; owner = renderer.gameObject; rootParent = root.transform.parent;
                components = renderer.GetComponents<Component>();
                materials = renderer.sharedMaterials; shaders = materials.Select(m => m ? m.shader : null).ToArray();
                enabled = renderer.enabled; originalForceOff = renderer.forceRenderingOff;
                var chain = new List<Transform>(); var current = renderer.transform;
                while (current && current != root.transform) { chain.Add(current); current = current.parent; }
                if (!current) throw new NotSupportedException("No-geometry renderer is outside its exact registration root.");
                chain.Add(root.transform); ancestors = chain.ToArray();
                activity = ancestors.Select(t => t.gameObject.activeSelf).ToArray();
                ValidateState(scratch);
            }

            internal void ValidateState(PreviewRendererValidationScratch scratch)
            {
                if (!root || !Renderer || root.transform.parent != rootParent
                    || !ReferenceEquals(rootParent, null) && !rootParent
                    || Renderer.GetType() != typeof(MeshRenderer)
                    || !scratch.ComponentsMatch(Renderer, components)
                    || Renderer.GetComponent<MeshFilter>() || Renderer.additionalVertexStreams || Renderer.isPartOfStaticBatch
                    || Renderer.enabled != enabled || !scratch.MaterialsMatch(Renderer, materials, shaders))
                    throw new NotSupportedException("No-geometry renderer changed its original components, geometry producer, enabled state or Material/Shader owners.");
                for (int index = 0; index < ancestors.Length; index++)
                    if (!ancestors[index] || ancestors[index].gameObject.activeSelf != activity[index]
                        || ancestors[index].parent != (index + 1 < ancestors.Length ? ancestors[index + 1] : rootParent))
                        throw new NotSupportedException("No-geometry renderer changed its exact original ancestry or activity.");
            }

            internal void Apply(PreviewRendererValidationScratch scratch)
            {
                ValidateState(scratch);
                if (applied || Renderer.forceRenderingOff != originalForceOff)
                    throw new NotSupportedException("No-geometry suppression ownership changed before registration.");
                applied = true; ownsSuppression = true; Renderer.forceRenderingOff = true;
            }

            internal void Validate(PreviewRendererValidationScratch scratch)
            {
                if (applied && (!Renderer || !Renderer.forceRenderingOff)) ownsSuppression = false;
                if (!applied || !Renderer || !Renderer.forceRenderingOff)
                    throw new NotSupportedException("No-geometry renderer lost owned stock-draw suppression.");
                ValidateState(scratch);
            }

            internal void SuppressAfterFailure(PreviewRendererValidationScratch scratch)
            {
                if (!Renderer || !Renderer.forceRenderingOff) ownsSuppression = false;
                // A replacement/added Renderer has no source proof or restoration ownership.
                // Reject and suppress it before culling; clone retirement removes it.
                PreviewRendererValidationScratch.Suppress(owner, scratch);
            }

            internal void Retire()
            {
                if (applied && ownsSuppression && Renderer && Renderer.forceRenderingOff)
                    Renderer.forceRenderingOff = originalForceOff;
                ownsSuppression = false;
            }

            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
                ["ComponentIds"] = components.Select(c => c ? c.GetInstanceID() : 0).ToArray(),
                ["MaterialIds"] = materials.Select(m => m ? m.GetInstanceID() : 0).ToArray(),
                ["ShaderIds"] = shaders.Select(s => s ? s.GetInstanceID() : 0).ToArray(),
                ["OriginalForceRenderingOff"] = originalForceOff,
                ["StockDrawSuppressed"] = Renderer && Renderer.forceRenderingOff,
                ["OwnsSuppressionRestoration"] = ownsSuppression
            };
        }

        private readonly Entry[] entries;
        private readonly PreviewRendererValidationScratch scratch = new PreviewRendererValidationScratch();
        private readonly Camera camera;
        private readonly int threadId;
        private bool disposed;
        private string error;
        private int boundFrames, lastFrame = -1, beforeCullValidations;

        private PreviewNoGeometryRendererRegistration(GameObject root, Camera camera, MeshRenderer[] renderers)
        {
            this.camera = camera; threadId = Thread.CurrentThread.ManagedThreadId;
            entries = renderers.Select(r => new Entry(root, r, scratch)).ToArray();
            try
            {
                foreach (var entry in entries) entry.Apply(scratch);
                RenderPipelineManager.beginCameraRendering += BeforeCamera;
            }
            catch { foreach (var entry in entries) entry.Retire(); throw; }
        }

        /// <summary>Pins proven original owners and applies reversible suppression before exposing the clone.</summary>
        /// <param name="root">Complete caller-owned clone with its source hierarchy and active root.</param>
        /// <param name="camera">Preview camera whose observed frames establish readiness.</param>
        /// <param name="sourceProvenRenderers">Unique exact clone renderer identities, proven from serialized
        /// source and original full Material/Shader owning getters. Never infer this proof from native absence alone.</param>
        /// <returns>A caller-owned registration. Dispose after clone retirement; no owned source objects are destroyed.</returns>
        /// <exception cref="ArgumentException">A required input is null, empty or duplicated.</exception>
        /// <exception cref="NotSupportedException">A native producer, owner or activity differs from the proved shape.</exception>
        public static PreviewNoGeometryRendererRegistration Create(GameObject root, Camera camera,
            IReadOnlyList<MeshRenderer> sourceProvenRenderers)
        {
            if (!root || !root.activeInHierarchy || !camera || sourceProvenRenderers == null
                || sourceProvenRenderers.Count == 0 || sourceProvenRenderers.Any(r => !r)
                || sourceProvenRenderers.Distinct().Count() != sourceProvenRenderers.Count)
                throw new ArgumentException("No-geometry ownership requires an active root, camera and unique source-proven renderers.");
            return new PreviewNoGeometryRendererRegistration(root, camera, sourceProvenRenderers.ToArray());
        }

        /// <summary>True only after the selected camera rendered with every owner still guarded.</summary>
        public bool IsReady => !disposed && error == null && boundFrames != 0;
        /// <summary>First latched producer/owner/suppression error, or null.</summary>
        public string Error => error;
        /// <summary>Distinct selected-camera frames validated before rendering.</summary>
        public int BoundFrameCount => boundFrames;

        private void BeforeCamera(ScriptableRenderContext context, Camera target)
        {
            if (disposed) return;
            bool creatingThread = Thread.CurrentThread.ManagedThreadId == threadId;
            if (error != null)
            {
                SuppressAfterFailure(creatingThread ? scratch : null);
                return;
            }
            try
            {
                if (!creatingThread)
                    throw new NotSupportedException("No-geometry validation moved off its creating Unity main thread.");
                if (!camera) throw new NotSupportedException("No-geometry preview camera was destroyed.");
                foreach (var entry in entries) entry.Validate(scratch);
                beforeCullValidations++;
                if (target == camera && lastFrame != Time.frameCount) { lastFrame = Time.frameCount; boundFrames++; }
            }
            catch (NotSupportedException failure)
            {
                error = error ?? failure.Message;
                SuppressAfterFailure(creatingThread ? scratch : null);
            }
        }

        private void SuppressAfterFailure(PreviewRendererValidationScratch validationScratch)
        {
            foreach (var entry in entries) entry.SuppressAfterFailure(validationScratch);
        }

        /// <summary>Captures pinned owners and the before-camera mutation latch without changing them.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object>
        {
            ["RendererCount"] = entries.Length, ["Ready"] = IsReady, ["Error"] = error,
            ["BeforeCullValidations"] = beforeCullValidations, ["BoundFrameCount"] = boundFrames,
            ["Owners"] = entries.Select(e => e.Diagnostics()).ToArray(),
            ["DrawSupplied"] = false, ["ShaderReportAssociated"] = false
        };

        /// <summary>Unsubscribes callbacks and restores only suppression values still owned by this registration.</summary>
        /// <remarks>Retire/destroy the borrowed clone first. A competing suppression writer loses restoration ownership;
        /// rejection keeps affected added/replacement renderers suppressed without claiming restoration ownership.</remarks>
        public void Dispose()
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId)
                throw new InvalidOperationException("Dispose no-geometry ownership on its creating Unity main thread.");
            if (disposed) return;
            disposed = true; RenderPipelineManager.beginCameraRendering -= BeforeCamera;
            foreach (var entry in entries) entry.Retire();
            scratch.Release();
        }
    }
}
