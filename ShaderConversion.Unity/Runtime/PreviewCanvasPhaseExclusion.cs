using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        private readonly Dictionary<Canvas, CanvasPhaseExclusion> canvasPhaseExclusions = new Dictionary<Canvas, CanvasPhaseExclusion>();
        private readonly Stack<CanvasPhaseExclusion> canvasPhasePool = new Stack<CanvasPhaseExclusion>();
        private readonly HashSet<Canvas> canvasPhaseSnapshotMembers = new HashSet<Canvas>();

        private bool CanvasUsesCaptureCamera(Canvas canvas) => canvas && canvas.gameObject.scene.IsValid() && canvas.isActiveAndEnabled
            && (canvas.renderMode == RenderMode.ScreenSpaceCamera && canvas.worldCamera == camera
                || canvas.renderMode == RenderMode.WorldSpace && (camera.cullingMask & (1 << canvas.gameObject.layer)) != 0);

        private void RequireCanvasOutsideCapturePhase(Canvas canvas)
        {
            var root = canvas.rootCanvas;
            if (!root || !root.isRootCanvas || root.rootCanvas != root || !CanvasUsesCaptureCamera(root))
                throw new NotSupportedException("The Canvas has no exact active root on this current capture camera.");
            if (root.renderMode != RenderMode.WorldSpace)
                throw new NotSupportedException("This capture-phase exclusion proves current WorldSpace Canvas roots; another mode retains its prior hold.");
            if (canvasPhaseExclusions.ContainsKey(root)) return;
            var proof = canvasPhasePool.Count == 0 ? new CanvasPhaseExclusion() : canvasPhasePool.Pop();
            try
            {
                proof.Capture(root, camera, nullableCapturePartition);
                canvasPhaseExclusions.Add(root, proof);
            }
            catch
            {
                proof.Clear(); canvasPhasePool.Push(proof); throw;
            }
        }

        private void CompleteCanvasPhaseSnapshot()
        {
            if (canvasPhaseExclusions.Count == 0) return;
            foreach (var state in nullableCaptureCanvases) canvasPhaseSnapshotMembers.Add(state.Canvas);
        }

        private void ValidateCanvasPhaseExclusions()
        {
            if (canvasPhaseExclusions.Count == 0) return;
            foreach (var canvas in Resources.FindObjectsOfTypeAll<Canvas>())
                if (CanvasUsesCaptureCamera(canvas) && !canvasPhaseSnapshotMembers.Contains(canvas))
                    throw new NotSupportedException("A new or newly active current-camera Canvas entered after the complete capture-phase snapshot.");
            foreach (var proof in canvasPhaseExclusions.Values) proof.Validate(camera, nullableCapturePartition);
        }

        private void RecycleCanvasPhaseExclusions()
        {
            foreach (var proof in canvasPhaseExclusions.Values) { proof.Clear(); canvasPhasePool.Push(proof); }
            canvasPhaseExclusions.Clear(); canvasPhaseSnapshotMembers.Clear();
        }
        private void ClearCanvasPhaseExclusions()
        {
            RecycleCanvasPhaseExclusions(); canvasPhasePool.Clear();
        }

        private sealed class CanvasPhaseExclusion
        {
            private static readonly Guid VerifiedUiModule = new Guid("2a5827ec-15b5-46c2-8032-1d0671b81e0c");
            private Canvas root;
            private Camera camera;
            private PreviewNativeStockCapturePartition partition;
            private RenderQueueRange queues;
            private int frame, canvasCount, rendererCount;
            private readonly List<Canvas> currentCanvases = new List<Canvas>();
            private readonly List<CanvasRenderer> currentRenderers = new List<CanvasRenderer>();
            private readonly List<CanvasPhaseState> canvasStates = new List<CanvasPhaseState>();
            private readonly List<CanvasRendererPhaseState> rendererStates = new List<CanvasRendererPhaseState>();
            private readonly Dictionary<Canvas, CanvasPhaseState> canvases = new Dictionary<Canvas, CanvasPhaseState>();
            private readonly Dictionary<CanvasRenderer, CanvasRendererPhaseState> renderers = new Dictionary<CanvasRenderer, CanvasRendererPhaseState>();

            internal void Capture(Canvas source, Camera target, PreviewNativeStockCapturePartition owner)
            {
                if (typeof(Canvas).Module.ModuleVersionId != VerifiedUiModule)
                    throw new NotSupportedException("Canvas phase exclusion has no verified current UI-module accessor contract.");
                root = source; camera = target; partition = owner; queues = owner.OriginalFilter.renderQueueRange;
                source.gameObject.GetComponentsInChildren(true, currentCanvases);
                source.gameObject.GetComponentsInChildren(true, currentRenderers);
                canvasCount = currentCanvases.Count; rendererCount = currentRenderers.Count;
                for (int index = 0; index < canvasCount; index++)
                {
                    if (currentCanvases[index].isActiveAndEnabled && currentCanvases[index].renderMode != RenderMode.WorldSpace)
                        throw new NotSupportedException("A live nested Canvas uses another rendering mode; its native emission domain is unqualified.");
                    if (index == canvasStates.Count) canvasStates.Add(new CanvasPhaseState());
                    var state = canvasStates[index]; state.Capture(currentCanvases[index]); canvases.Add(state.Canvas, state);
                }
                for (int index = 0; index < rendererCount; index++)
                {
                    if (index == rendererStates.Count) rendererStates.Add(new CanvasRendererPhaseState());
                    var state = rendererStates[index]; state.Capture(currentRenderers[index], queues); renderers.Add(state.Renderer, state);
                }
                frame = Time.frameCount; currentCanvases.Clear(); currentRenderers.Clear();
            }

            internal void Validate(Camera target, PreviewNativeStockCapturePartition owner)
            {
                if (!root || camera != target || partition != owner || frame != Time.frameCount
                    || queues.lowerBound != owner.OriginalFilter.renderQueueRange.lowerBound
                    || queues.upperBound != owner.OriginalFilter.renderQueueRange.upperBound)
                    throw new NotSupportedException("The Canvas phase proof lost its exact current root, camera, native partition or queue interval.");
                try
                {
                    root.gameObject.GetComponentsInChildren(true, currentCanvases);
                    root.gameObject.GetComponentsInChildren(true, currentRenderers);
                    if (currentCanvases.Count != canvasCount || currentRenderers.Count != rendererCount)
                        throw new NotSupportedException("The complete Canvas phase domain changed its Canvas/CanvasRenderer membership after culling.");
                    foreach (var canvas in currentCanvases)
                    {
                        if (!canvas || !canvases.TryGetValue(canvas, out var state))
                            throw new NotSupportedException("A Canvas phase member was replaced after culling.");
                        state.Validate();
                    }
                    foreach (var renderer in currentRenderers)
                    {
                        if (!renderer || !renderers.TryGetValue(renderer, out var state))
                            throw new NotSupportedException("A CanvasRenderer phase member was replaced after culling.");
                        state.Validate(queues);
                    }
                }
                finally { currentCanvases.Clear(); currentRenderers.Clear(); }
            }

            internal void Clear()
            {
                root = null; camera = null; partition = null; frame = -1;
                foreach (var state in canvasStates) state.Clear();
                foreach (var state in rendererStates) state.Clear();
                canvases.Clear(); renderers.Clear(); currentCanvases.Clear(); currentRenderers.Clear(); canvasCount = rendererCount = 0;
            }
        }

        private sealed class CanvasPhaseState
        {
            internal Canvas Canvas;
            private Transform parent;
            private Canvas root;
            private Camera worldCamera;
            private RenderMode mode;
            private bool enabled, active, isRoot, overrides;
            private int layer, sortingLayer, sortingValue, cachedValue, order;
            internal void Capture(Canvas canvas)
            {
                Canvas = canvas; parent = canvas.transform.parent; root = canvas.rootCanvas; worldCamera = canvas.worldCamera;
                mode = canvas.renderMode; enabled = canvas.enabled; active = canvas.gameObject.activeInHierarchy;
                isRoot = canvas.isRootCanvas; overrides = canvas.overrideSorting; layer = canvas.gameObject.layer;
                sortingLayer = canvas.sortingLayerID; sortingValue = SortingLayer.GetLayerValueFromID(sortingLayer);
                cachedValue = canvas.cachedSortingLayerValue; order = canvas.sortingOrder;
            }
            internal void Validate()
            {
                var canvas = Canvas;
                if (!canvas || canvas.transform.parent != parent || canvas.rootCanvas != root || canvas.worldCamera != worldCamera
                    || canvas.renderMode != mode || canvas.enabled != enabled || canvas.gameObject.activeInHierarchy != active
                    || canvas.isRootCanvas != isRoot || canvas.overrideSorting != overrides || canvas.gameObject.layer != layer
                    || canvas.sortingLayerID != sortingLayer || SortingLayer.GetLayerValueFromID(sortingLayer) != sortingValue
                    || canvas.cachedSortingLayerValue != cachedValue || canvas.sortingOrder != order)
                    throw new NotSupportedException("A Canvas changed its exact root, ancestry, activity, mode, camera or sorting state after the capture-phase snapshot.");
            }
            internal void Clear() { Canvas = null; parent = null; root = null; worldCamera = null; }
        }

        private sealed class CanvasRendererPhaseState
        {
            internal CanvasRenderer Renderer;
            private Transform parent;
            private Canvas canvas;
            private bool active, hasPop, emptyBody;
            private int layer, materialCount, popCount;
            private Mesh emptyMesh;
            private readonly List<CanvasMaterialPhaseState> materials = new List<CanvasMaterialPhaseState>();
            private readonly List<CanvasMaterialPhaseState> pops = new List<CanvasMaterialPhaseState>();

            internal void Capture(CanvasRenderer renderer, RenderQueueRange queues)
            {
                Renderer = renderer; parent = renderer.transform.parent; canvas = renderer.GetComponentInParent<Canvas>(true);
                active = renderer.gameObject.activeInHierarchy; layer = renderer.gameObject.layer; hasPop = renderer.hasPopInstruction;
                materialCount = renderer.materialCount; popCount = renderer.popMaterialCount; emptyBody = active && materialCount == 0;
                if (!active) return;
                if (emptyBody)
                {
                    emptyMesh = renderer.GetMesh();
                    if (emptyMesh && emptyMesh.vertexCount != 0)
                        throw new NotSupportedException("An active zero-material CanvasRenderer has nonempty current geometry; no default queue is inferred. CanvasRenderer#" + renderer.GetInstanceID());
                }
                if (hasPop && popCount == 0)
                    throw new NotSupportedException("A CanvasRenderer pop instruction has no resolved material table. CanvasRenderer#" + renderer.GetInstanceID());
                for (int slot = 0; slot < materialCount; slot++)
                {
                    if (slot == materials.Count) materials.Add(new CanvasMaterialPhaseState());
                    materials[slot].Capture(renderer.GetMaterial(slot), queues, renderer, slot, false);
                }
                for (int slot = 0; slot < popCount; slot++)
                {
                    if (slot == pops.Count) pops.Add(new CanvasMaterialPhaseState());
                    pops[slot].Capture(renderer.GetPopMaterial(slot), queues, renderer, slot, true);
                }
            }

            internal void Validate(RenderQueueRange queues)
            {
                var renderer = Renderer;
                if (!renderer || renderer.transform.parent != parent || renderer.GetComponentInParent<Canvas>(true) != canvas
                    || renderer.gameObject.activeInHierarchy != active || renderer.gameObject.layer != layer)
                    throw new NotSupportedException("A CanvasRenderer changed its exact ancestry, activation or layer after the capture-phase snapshot.");
                if (!active) return;
                if (renderer.hasPopInstruction != hasPop || renderer.materialCount != materialCount || renderer.popMaterialCount != popCount)
                    throw new NotSupportedException("A CanvasRenderer changed its complete normal/pop material table after culling.");
                if (emptyBody)
                {
                    var current = renderer.GetMesh();
                    if (current != emptyMesh || current && current.vertexCount != 0)
                        throw new NotSupportedException("A zero-material CanvasRenderer gained or changed its current geometry after culling.");
                }
                for (int slot = 0; slot < materialCount; slot++) materials[slot].Validate(renderer.GetMaterial(slot), queues);
                for (int slot = 0; slot < popCount; slot++) pops[slot].Validate(renderer.GetPopMaterial(slot), queues);
            }

            internal void Clear()
            {
                Renderer = null; parent = null; canvas = null; emptyMesh = null;
                foreach (var state in materials) state.Clear();
                foreach (var state in pops) state.Clear();
            }
        }

        private sealed class CanvasMaterialPhaseState
        {
            private Material material;
            private Shader shader;
            private int queue;
            internal void Capture(Material source, RenderQueueRange queues, CanvasRenderer renderer, int slot, bool pop)
            {
                if (!source || !source.shader || source.renderQueue < 0)
                    throw new NotSupportedException("Canvas phase exclusion has an unresolved " + (pop ? "pop" : "normal") + " material/queue. CanvasRenderer#"
                        + renderer.GetInstanceID() + ",slot=" + slot);
                material = source; shader = source.shader; queue = source.renderQueue;
                if (queue >= queues.lowerBound && queue <= queues.upperBound)
                    throw new NotSupportedException("Canvas geometry has a material inside the native capture phase; no same-layer order or list membership is inferred. CanvasRenderer#"
                        + renderer.GetInstanceID() + ",slot=" + slot + ",pop=" + pop + ",queue=" + queue);
            }
            internal void Validate(Material current, RenderQueueRange queues)
            {
                if (!material || !shader || current != material || current.shader != shader || current.renderQueue != queue
                    || queue >= queues.lowerBound && queue <= queues.upperBound)
                    throw new NotSupportedException("A Canvas phase-excluded material changed its exact identity, Shader or effective queue after culling.");
            }
            internal void Clear() { material = null; shader = null; }
        }
    }
}
