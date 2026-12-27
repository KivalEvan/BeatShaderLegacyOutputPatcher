using System.Collections.Generic;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // A registration reuses these lists for each synchronous owner check on its creating thread.
    internal sealed class PreviewRendererValidationScratch
    {
        private const int MaximumRetainedSuppressionRenderers = 32;
        private readonly List<Component> components = new List<Component>(3);
        private readonly List<Material> materials = new List<Material>();
        private readonly List<Renderer> suppressionRenderers = new List<Renderer>();

        internal bool ComponentsMatch(MeshRenderer renderer, Component[] expected, TextMesh text = null)
        {
            bool hasText = !ReferenceEquals(text, null);
            if (expected.Length != (hasText ? 3 : 2)) return false;
            int transforms = 0, renderers = 0, texts = 0;
            try
            {
                renderer.GetComponents(components);
                if (components.Count != expected.Length) return false;
                for (int index = 0; index < expected.Length; index++)
                {
                    var component = expected[index];
                    if (!component || !Equals(component, components[index])) return false;
                    if (component.GetType() == typeof(Transform)) transforms++;
                    if (component == renderer) renderers++;
                    if (hasText && component == text) texts++;
                }
                return transforms == 1 && renderers == 1 && (!hasText || texts == 1);
            }
            finally
            {
                components.Clear();
                if (components.Capacity > 3) components.Capacity = 0;
            }
        }

        internal bool MaterialsMatch(MeshRenderer renderer, Material[] expected, Shader[] shaders)
        {
            int previousCapacity = materials.Capacity;
            try
            {
                renderer.GetSharedMaterials(materials);
                if (materials.Count != expected.Length) return false;
                for (int index = 0; index < expected.Length; index++)
                {
                    var material = expected[index];
                    var shader = shaders[index];
                    if (!Equals(material, materials[index]) || !ReferenceEquals(material, null) && !material
                        || !ReferenceEquals(shader, null) && !shader || material && material.shader != shader)
                        return false;
                }
                return true;
            }
            finally
            {
                bool unexpectedGrowth = materials.Count > expected.Length && materials.Capacity > previousCapacity;
                materials.Clear();
                if (unexpectedGrowth) materials.Capacity = 0;
            }
        }

        internal static void Suppress(GameObject owner, PreviewRendererValidationScratch scratch)
        {
            if (!owner) return;
            if (scratch == null)
            {
                foreach (var renderer in owner.GetComponents<Renderer>())
                    if (renderer) renderer.forceRenderingOff = true;
                return;
            }
            var renderers = scratch.suppressionRenderers;
            try
            {
                owner.GetComponents(renderers);
                foreach (var renderer in renderers)
                    if (renderer) renderer.forceRenderingOff = true;
            }
            finally
            {
                renderers.Clear();
                if (renderers.Capacity > MaximumRetainedSuppressionRenderers) renderers.Capacity = 0;
            }
        }

        internal void Release()
        {
            components.Capacity = 0;
            materials.Capacity = 0;
            suppressionRenderers.Capacity = 0;
        }
    }
}
