using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        private readonly Dictionary<Renderer, ForeignCaptureSortState> foreignCaptureSortSnapshots
            = new Dictionary<Renderer, ForeignCaptureSortState>();
        private readonly Stack<ForeignCaptureSortState> foreignCaptureSortPool = new Stack<ForeignCaptureSortState>();
        private readonly List<Material> foreignCaptureSortSlots = new List<Material>();
        private int foreignCaptureSortFrame = -1;

        private bool IsPotentialNullableCaptureRenderer(Renderer candidate, IReadOnlyList<Material> slots)
        {
            if (!candidate || !candidate.gameObject.scene.IsValid() || !candidate.enabled
                || !candidate.gameObject.activeInHierarchy || candidate.forceRenderingOff) return false;
            var filter = nullableCapturePartition.OriginalFilter;
            if ((camera.cullingMask & filter.layerMask & (1 << candidate.gameObject.layer)) == 0
                || (candidate.renderingLayerMask & filter.renderingLayerMask) == 0) return false;
            var queues = filter.renderQueueRange;
            if (!slots.Any(material => !material || material.renderQueue < 0
                || material.renderQueue >= queues.lowerBound && material.renderQueue <= queues.upperBound)) return false;
            if (!SortingLayer.IsValid(candidate.sortingLayerID) || !SortingLayer.IsValid(nullableCaptureSortingLayer))
                throw new NotSupportedException("The native capture sorting domain has an invalid SortingLayer identity.");
            int layer = SortingLayer.GetLayerValueFromID(candidate.sortingLayerID);
            return layer >= filter.sortingLayerRange.lowerBound && layer <= filter.sortingLayerRange.upperBound;
        }

        private int CompareNullableCaptureSortKey(Renderer candidate)
        {
            int layer = SortingLayer.GetLayerValueFromID(candidate.sortingLayerID)
                .CompareTo(SortingLayer.GetLayerValueFromID(nullableCaptureSortingLayer));
            return layer != 0 ? layer : candidate.sortingOrder.CompareTo(nullableCaptureSortingOrder);
        }

        private void SnapshotForeignCaptureSortDomain()
        {
            RecycleForeignCaptureSortSnapshots();
            if (nullableCapturePartition == null) return;
            try
            {
                foreach (var candidate in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if (!candidate || !candidate.gameObject.scene.IsValid()) continue;
                    candidate.GetSharedMaterials(foreignCaptureSortSlots);
                    if (!IsPotentialNullableCaptureRenderer(candidate, foreignCaptureSortSlots)
                        || CompareNullableCaptureSortKey(candidate) == 0) continue;
                    ValidateNullableCaptureRenderer(candidate, foreignCaptureSortSlots, null);
                    var snapshot = foreignCaptureSortPool.Count == 0 ? new ForeignCaptureSortState() : foreignCaptureSortPool.Pop();
                    snapshot.Capture(candidate, foreignCaptureSortSlots);
                    foreignCaptureSortSnapshots.Add(candidate, snapshot);
                }
                foreignCaptureSortFrame = Time.frameCount;
            }
            finally { foreignCaptureSortSlots.Clear(); }
        }

        private void ValidateForeignCaptureSortSnapshot(Renderer candidate, IReadOnlyList<Material> slots)
        {
            if (foreignCaptureSortFrame != Time.frameCount || !foreignCaptureSortSnapshots.TryGetValue(candidate, out var snapshot))
                throw new NotSupportedException("An unequal native capture sorting domain has no exact before-cull source publication.");
            snapshot.Validate(slots);
        }

        private void ValidateForeignCaptureSortSnapshots()
        {
            if (foreignCaptureSortFrame != Time.frameCount)
                throw new NotSupportedException("The native capture sorting-domain publication belongs to another frame.");
            try
            {
                foreach (var snapshot in foreignCaptureSortSnapshots.Values)
                {
                    if (!snapshot.Renderer) throw new NotSupportedException("A captured native sorting-domain Renderer was destroyed after culling.");
                    snapshot.Renderer.GetSharedMaterials(foreignCaptureSortSlots);
                    snapshot.Validate(foreignCaptureSortSlots);
                }
            }
            finally { foreignCaptureSortSlots.Clear(); }
        }

        private void RecycleForeignCaptureSortSnapshots()
        {
            foreach (var snapshot in foreignCaptureSortSnapshots.Values)
            { snapshot.Clear(); foreignCaptureSortPool.Push(snapshot); }
            foreignCaptureSortSnapshots.Clear(); foreignCaptureSortFrame = -1;
        }
        private void ClearForeignCaptureSortSnapshots()
        {
            RecycleForeignCaptureSortSnapshots(); foreignCaptureSortPool.Clear(); foreignCaptureSortSlots.Clear();
        }

        private sealed class ForeignCaptureSortState
        {
            internal Renderer Renderer { get; private set; }
            private bool enabled, active, forceOff;
            private int gameLayer, sortingLayer, sortingValue, sortingOrder, count;
            private uint renderingLayers;
            private Material[] materials = Array.Empty<Material>();
            private Shader[] shaders = Array.Empty<Shader>();
            private int[] queues = Array.Empty<int>();

            internal void Capture(Renderer renderer, IReadOnlyList<Material> slots)
            {
                Renderer = renderer; enabled = renderer.enabled; active = renderer.gameObject.activeInHierarchy;
                forceOff = renderer.forceRenderingOff; gameLayer = renderer.gameObject.layer; renderingLayers = renderer.renderingLayerMask;
                sortingLayer = renderer.sortingLayerID; sortingValue = SortingLayer.GetLayerValueFromID(sortingLayer); sortingOrder = renderer.sortingOrder;
                count = slots.Count;
                if (materials.Length < count)
                { materials = new Material[count]; shaders = new Shader[count]; queues = new int[count]; }
                for (int slot = 0; slot < count; slot++)
                { materials[slot] = slots[slot]; shaders[slot] = slots[slot] ? slots[slot].shader : null; queues[slot] = slots[slot] ? slots[slot].renderQueue : -1; }
            }

            internal void Validate(IReadOnlyList<Material> slots)
            {
                var renderer = Renderer;
                if (!renderer || renderer.enabled != enabled || renderer.gameObject.activeInHierarchy != active
                    || renderer.forceRenderingOff != forceOff || renderer.gameObject.layer != gameLayer || renderer.renderingLayerMask != renderingLayers
                    || renderer.sortingLayerID != sortingLayer || !SortingLayer.IsValid(sortingLayer)
                    || SortingLayer.GetLayerValueFromID(sortingLayer) != sortingValue || renderer.sortingOrder != sortingOrder
                    || renderer.GetComponentInParent<UnityEngine.Rendering.SortingGroup>() || slots.Count != count)
                    throw new NotSupportedException("A native capture sorting-domain Renderer changed its exact before-cull visibility, filtering or sorting state.");
                for (int slot = 0; slot < count; slot++)
                    if (slots[slot] != materials[slot] || !slots[slot] || slots[slot].shader != shaders[slot] || slots[slot].renderQueue != queues[slot])
                        throw new NotSupportedException("A native capture sorting-domain Material array, Shader or effective queue changed after culling.");
            }

            internal void Clear()
            {
                Renderer = null; Array.Clear(materials, 0, count); Array.Clear(shaders, 0, count); count = 0;
            }
        }
    }
}
