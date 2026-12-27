using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Identifies caller-owned inactive staging objects that only supply prefab copies.</summary>
    public static class InactiveCompatibilitySourceCache
    {
        private static readonly object Marker = new object();
        private static readonly ConditionalWeakTable<GameObject, object> Roots = new ConditionalWeakTable<GameObject, object>();

        /// <summary>Registers an exact scene container whose authored rendering layers are needed for later instantiation.</summary>
        /// <remarks>Call on the Unity main thread. Retain the container and keep its activeSelf false until destruction.
        /// Instantiate its children into the destination scene. Register neither live renderers nor containers intended for activation.</remarks>
        public static void Register(GameObject container)
        {
            if (!container || !container.scene.IsValid() || container.activeSelf)
                throw new ArgumentException("Supply an owned scene cache container kept explicitly inactive until destruction.", nameof(container));
            if (!Roots.TryGetValue(container, out _)) Roots.Add(container, Marker);
        }

        /// <summary>Checks whether this renderer is inside an exact registered, still inactive cache.</summary>
        public static bool Contains(Renderer renderer)
        {
            if (!renderer || renderer.gameObject.activeInHierarchy) return false;
            for (var node = renderer.transform; node; node = node.parent)
            {
                var container = node.gameObject;
                if (!container.activeSelf && Roots.TryGetValue(container, out _)) return true;
            }
            return false;
        }
    }
}
