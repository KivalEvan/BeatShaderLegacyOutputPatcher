using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Owns reversible suppression of exact source-proven TextMesh draws while fonts are ignored.</summary>
    /// <remarks>TextMesh is a geometry producer. This registration supplies no font rendering and never
    /// changes Material/Shader/Font objects. Source/native identity is proved before construction; the exact
    /// clone components, Font, full Material slots and ancestry remain guarded. Text content/style/color, enabled state and activity may animate.
    /// Create and dispose on the Unity main thread outside rendering, retiring the clone before disposal.</remarks>
    public sealed class PreviewIgnoredTextRendererRegistration : IDisposable
    {
        internal sealed class TextState
        {
            private readonly Font font;
            private readonly string text;
            private readonly FontStyle style;
            private readonly TextAnchor anchor;
            private readonly TextAlignment alignment;
            private readonly int fontSize;
            private readonly float characterSize, lineSpacing, offsetZ, tabSize;
            private readonly bool richText;
            private readonly Color color;

            internal TextState(TextMesh source)
            {
                if (!source || !source.font) throw new NotSupportedException("Ignored text requires its exact live TextMesh and Font owners.");
                font = source.font; text = source.text; style = source.fontStyle; anchor = source.anchor;
                alignment = source.alignment; fontSize = source.fontSize; characterSize = source.characterSize;
                lineSpacing = source.lineSpacing; offsetZ = source.offsetZ; tabSize = source.tabSize;
                richText = source.richText; color = source.color;
            }
            internal bool Matches(TextMesh current) => current && current.font == font && current.text == text
                && current.fontStyle == style && current.anchor == anchor && current.alignment == alignment
                && current.fontSize == fontSize && current.characterSize.Equals(characterSize)
                && current.lineSpacing.Equals(lineSpacing) && current.offsetZ.Equals(offsetZ) && current.tabSize.Equals(tabSize)
                && current.richText == richText && current.color.Equals(color);
        }

        private sealed class Entry
        {
            internal readonly MeshRenderer Renderer;
            private readonly GameObject root;
            private readonly GameObject owner;
            private readonly Transform rootParent;
            private readonly Component[] components;
            private readonly Material[] materials;
            private readonly TextMesh text;
            private readonly Font font;
            private readonly Shader[] shaders;
            private readonly Transform[] ancestors;
            private readonly bool originalForceOff;
            private bool applied, ownsSuppression;

            internal Entry(GameObject root, MeshRenderer renderer, PreviewRendererValidationScratch scratch)
            {
                this.root = root; Renderer = renderer; owner = renderer.gameObject; rootParent = root.transform.parent;
                components = renderer.GetComponents<Component>();
                text = renderer.GetComponent<TextMesh>(); font = text ? text.font : null;
                materials = renderer.sharedMaterials; shaders = materials.Select(m => m ? m.shader : null).ToArray();
                originalForceOff = renderer.forceRenderingOff;
                var chain = new List<Transform>(); var current = renderer.transform;
                while (current && current != root.transform) { chain.Add(current); current = current.parent; }
                if (!current) throw new NotSupportedException("Ignored-text renderer is outside its exact registration root.");
                chain.Add(root.transform); ancestors = chain.ToArray();
                ValidateState(scratch);
            }

            internal void ValidateState(PreviewRendererValidationScratch scratch)
            {
                if (!root || !Renderer || root.transform.parent != rootParent
                    || !ReferenceEquals(rootParent, null) && !rootParent
                    || Renderer.GetType() != typeof(MeshRenderer)
                    || !text || !font || text.font != font || !scratch.ComponentsMatch(Renderer, components, text)
                    || Renderer.GetComponent<MeshFilter>() || Renderer.additionalVertexStreams || Renderer.isPartOfStaticBatch
                    || !scratch.MaterialsMatch(Renderer, materials, shaders))
                    throw new NotSupportedException("Ignored-text renderer changed its original components, geometry producer or Material/Shader owners.");
                for (int index = 0; index < ancestors.Length; index++)
                    if (!ancestors[index] || ancestors[index].parent != (index + 1 < ancestors.Length ? ancestors[index + 1] : rootParent))
                        throw new NotSupportedException("Ignored-text renderer changed its exact original ancestry.");
            }

            internal void Apply(PreviewRendererValidationScratch scratch)
            {
                ValidateState(scratch);
                if (applied || Renderer.forceRenderingOff != originalForceOff)
                    throw new NotSupportedException("Ignored-text suppression ownership changed before registration.");
                applied = true; ownsSuppression = true; Renderer.forceRenderingOff = true;
            }

            internal void Validate(PreviewRendererValidationScratch scratch)
            {
                if (applied && (!Renderer || !Renderer.forceRenderingOff)) ownsSuppression = false;
                if (!applied || !Renderer || !Renderer.forceRenderingOff)
                    throw new NotSupportedException("Ignored-text renderer lost owned stock-draw suppression.");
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
                ["TextMeshId"] = text ? text.GetInstanceID() : 0,
                ["FontId"] = text && text.font ? text.font.GetInstanceID() : 0,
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
        private readonly GameObject root;
        private readonly Camera camera;
        private readonly int threadId;
        private bool disposed;
        private string error;
        private int boundFrames, lastFrame = -1, beforeCullValidations;

        private PreviewIgnoredTextRendererRegistration(GameObject root, Camera camera, MeshRenderer[] renderers)
        {
            this.root = root; this.camera = camera; threadId = Thread.CurrentThread.ManagedThreadId;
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
        /// <param name="graph">Exact successful graph explicitly preserving Font records and shared non-font demand.</param>
        /// <param name="sourceProvenRenderers">Unique exact clone renderer identities with source-proven TextMesh,
        /// Font and complete original Material/Shader ownership. Text generation is intentionally suppressed.</param>
        /// <returns>A caller-owned registration. Dispose after clone retirement; no owned source objects are destroyed.</returns>
        /// <exception cref="ArgumentException">A required input is null, empty or duplicated.</exception>
        /// <exception cref="NotSupportedException">A native producer, owner or activity differs from the proved shape.</exception>
        public static PreviewIgnoredTextRendererRegistration Create(GameObject root, Camera camera,
            OriginalUnadmittedShaderGraphResult graph, IReadOnlyList<MeshRenderer> sourceProvenRenderers)
        {
            if (graph?.FontRecordsPreserved != true)
                throw new ArgumentException("Ignored text requires explicit successful Font-record preservation provenance.", nameof(graph));
            if (!root || !root.activeInHierarchy || !camera || sourceProvenRenderers == null
                || sourceProvenRenderers.Count == 0 || sourceProvenRenderers.Any(r => !r)
                || sourceProvenRenderers.Distinct().Count() != sourceProvenRenderers.Count)
                throw new ArgumentException("Ignored-text ownership requires an active root, camera and unique source-proven renderers.");
            return new PreviewIgnoredTextRendererRegistration(root, camera, sourceProvenRenderers.ToArray());
        }

        /// <summary>True only after the selected camera rendered with every owner still guarded.</summary>
        public bool IsReady => !disposed && error == null && boundFrames != 0;
        /// <summary>First latched producer/owner/suppression error, or null.</summary>
        public string Error => error;
        /// <summary>Distinct selected-camera frames validated before rendering.</summary>
        public int BoundFrameCount => boundFrames;

        /// <summary>Compares initial source and clone author state without mutating either TextMesh.</summary>
        /// <remarks>This is an initial preservation check, not a lifetime immutability requirement.</remarks>
        public static bool SourceStateMatches(TextMesh source, TextMesh clone) => new TextState(source).Matches(clone);

        internal void ValidateForRoot(GameObject expectedRoot)
        {
            bool creatingThread = Thread.CurrentThread.ManagedThreadId == threadId;
            try
            {
                if (disposed) throw new NotSupportedException("Ignored-text ownership was disposed before its runtime registration.");
                if (!creatingThread)
                    throw new NotSupportedException("Ignored-text validation moved off its creating Unity main thread.");
                if (error != null) throw new NotSupportedException(error);
                if (!root || root != expectedRoot || !camera)
                    throw new NotSupportedException("Ignored-text handoff changed its exact root or camera owner.");
                foreach (var entry in entries) entry.Validate(scratch);
            }
            catch (NotSupportedException failure)
            {
                error = error ?? failure.Message;
                SuppressAfterFailure(creatingThread && !disposed ? scratch : null);
                throw;
            }
        }

        private void SuppressAfterFailure(PreviewRendererValidationScratch validationScratch)
        {
            foreach (var entry in entries) entry.SuppressAfterFailure(validationScratch);
        }

        internal bool ContainsRenderer(Renderer renderer)
        {
            var entry = entries.SingleOrDefault(candidate => candidate.Renderer == renderer);
            if (entry == null) return false;
            ValidateForRoot(root);
            return true;
        }

        internal Renderer[] FilterCandidates(GameObject expectedRoot, Renderer[] candidates)
        {
            ValidateForRoot(expectedRoot);
            return candidates.Where(candidate => !ContainsRenderer(candidate)).ToArray();
        }

        private void BeforeCamera(ScriptableRenderContext context, Camera target)
        {
            if (disposed) return;
            try
            {
                if (error != null)
                {
                    SuppressAfterFailure(Thread.CurrentThread.ManagedThreadId == threadId ? scratch : null);
                    return;
                }
                ValidateForRoot(root);
                beforeCullValidations++;
                if (target == camera && lastFrame != Time.frameCount) { lastFrame = Time.frameCount; boundFrames++; }
            }
            catch (NotSupportedException) { }
        }

        /// <summary>Captures pinned owners and the before-camera mutation latch without changing them.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object>
        {
            ["RendererCount"] = entries.Length, ["Ready"] = IsReady, ["Error"] = error,
            ["BeforeCullValidations"] = beforeCullValidations, ["BoundFrameCount"] = boundFrames,
            ["Owners"] = entries.Select(e => e.Diagnostics()).ToArray(),
            ["FontRenderingSupplied"] = false, ["TextDrawSuppressed"] = true, ["Geometryless"] = false
        };

        /// <summary>Unsubscribes callbacks and restores only suppression values still owned by this registration.</summary>
        /// <remarks>Retire/destroy the borrowed clone first. A competing suppression writer loses restoration ownership;
        /// rejection keeps affected added/replacement renderers suppressed without claiming restoration ownership.</remarks>
        /// <exception cref="InvalidOperationException">The creating thread differs, or the borrowed clone is still active.</exception>
        public void Dispose()
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId)
                throw new InvalidOperationException("Dispose ignored-text ownership on its creating Unity main thread.");
            if (disposed) return;
            if (root && root.activeInHierarchy)
                throw new InvalidOperationException("Retire the ignored-text clone before restoring its original visibility.");
            disposed = true; RenderPipelineManager.beginCameraRendering -= BeforeCamera;
            foreach (var entry in entries) entry.Retire();
            scratch.Release();
        }
    }
}
