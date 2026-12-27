using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal sealed partial class OwnedRootShaderScope
    {
        private readonly Dictionary<Renderer, PreviewNativeReflectionInputs> currentForwardCompanions
            = new Dictionary<Renderer, PreviewNativeReflectionInputs>();
        private readonly List<Renderer> releasedCurrentForwardCompanions = new List<Renderer>();

        internal void BindCurrentForwardCompanion(PreviewNativeReflectionInputs owner)
        {
            if (owner == null || !Root || appliedRenderers == null || !owner.Renderer
                || !Renderers.Contains(owner.SourceRenderer) || !appliedRenderers.Contains(owner.SourceRenderer)
                || currentForwardCompanions.ContainsKey(owner.Renderer))
                throw new NotSupportedException("An inherited current-forward helper requires its one exact finalized original source owner.");
            ValidateCurrentForwardCompanionCamera(owner, owner.CameraContext);
            owner.ValidateOwnedCompanionMembership(this);
            currentForwardCompanions.Add(owner.Renderer, owner);
        }

        internal void ValidateCurrentForwardCompanionCamera(PreviewNativeReflectionInputs owner, Camera camera)
        {
            RemoveReleasedCurrentForwardCompanions();
            foreach (var other in currentForwardCompanions.Values)
            {
                if (ReferenceEquals(other, owner) || other.SourceRenderer != owner.SourceRenderer) continue;
                if (other.IsRetired)
                {
                    if (other.Renderer && other.Renderer.enabled && !other.Renderer.forceRenderingOff)
                        throw new NotSupportedException("A retiring current-forward helper must remain suppressed before admitting another camera.");
                    continue;
                }
                if (!camera || !other.CameraContext || other.CameraContext == camera)
                    throw new NotSupportedException("Same-source current-forward helpers require distinct exact live camera contexts; legacy context-free ownership remains unique.");
            }
        }

        internal void ValidateCurrentForwardCompanionOwnership() => ValidateCurrentForwardCompanions();

        internal void ExcludeValidatedCurrentForwardCompanions(List<Renderer> renderers)
        {
            ValidateCurrentForwardCompanions();
            for (int index = renderers.Count - 1; index >= 0; index--)
                if (currentForwardCompanions.ContainsKey(renderers[index])) renderers.RemoveAt(index);
        }

        internal void ValidateOnlyRegisteredCurrentForwardChildren(MeshRenderer source)
        {
            if (!source) return;
            for (int index = 0; index < source.transform.childCount; index++)
            {
                var child = source.transform.GetChild(index);
                var renderer = child.GetComponent<MeshRenderer>();
                if (!renderer || !currentForwardCompanions.TryGetValue(renderer, out var owner)
                    || !ReferenceEquals(owner.SourceRenderer, source) || owner.Renderer != renderer
                    || renderer.gameObject != child.gameObject)
                    throw new NotSupportedException("A prepared current slot acquired an unowned child instead of its exact inherited companion.");
                owner.ValidateOwnedCompanionMembership(this);
            }
        }

        private void RemoveReleasedCurrentForwardCompanions()
        {
            releasedCurrentForwardCompanions.Clear();
            foreach (var pair in currentForwardCompanions)
                if (pair.Value.IsRetired && pair.Value.IsReleased) releasedCurrentForwardCompanions.Add(pair.Key);
            foreach (var renderer in releasedCurrentForwardCompanions) currentForwardCompanions.Remove(renderer);
        }

        private void ValidateCurrentForwardCompanions()
        {
            RemoveReleasedCurrentForwardCompanions();
            foreach (var pair in currentForwardCompanions)
            {
                if (!ReferenceEquals(pair.Value.Renderer, pair.Key))
                    throw new NotSupportedException("An inherited current-forward helper lost its exact private Renderer identity.");
                pair.Value.ValidateOwnedCompanionMembership(this);
            }
        }
    }
}
