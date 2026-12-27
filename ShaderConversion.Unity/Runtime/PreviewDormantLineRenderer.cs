using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // An inactive descendant has no generated line draw to service. Suppress it for
    // this registration and require a fresh live contract before any activation.
    internal sealed class PreviewDormantLineRenderer
    {
        internal readonly LineRenderer Renderer;
        private readonly GameObject root;
        private readonly Transform rootParent;
        private readonly Transform[] ancestors;
        private readonly bool[] ancestorActivity;
        private readonly Material[] materials;
        private readonly Shader[] shaders;
        private readonly bool originalEnabled, originalForceOff;
        private bool applied, ownsSuppression;
        private string failure;
        private int beforeCullValidations, lastBeforeCullFrame = -1;

        private PreviewDormantLineRenderer(GameObject root, LineRenderer renderer, Material[] materials, Transform[] ancestors)
        {
            this.root = root; Renderer = renderer; this.materials = materials;
            rootParent = root.transform.parent; this.ancestors = ancestors;
            ancestorActivity = ancestors.Select(ancestor => ancestor.gameObject.activeSelf).ToArray();
            shaders = materials.Select(material => material.shader).ToArray();
            originalEnabled = renderer.enabled; originalForceOff = renderer.forceRenderingOff;
        }

        internal static PreviewDormantLineRenderer TryCreate(GameObject root, LineRenderer renderer, Material[] originals, bool diagnosticInputs)
        {
            if (!diagnosticInputs || !root || !root.activeInHierarchy || !renderer || originals.Length != 1
                || !originals[0] || !originals[0].shader) return null;
            var ancestors = new List<Transform>();
            var current = renderer.transform;
            while (current && current != root.transform) { ancestors.Add(current); current = current.parent; }
            // Outside staging inactivity never qualifies a renderer. Keep all active
            // lines on the unchanged generated-geometry and resource checks.
            if (!current || !ancestors.Any(ancestor => !ancestor.gameObject.activeSelf)) return null;
            return new PreviewDormantLineRenderer(root, renderer, originals, ancestors.ToArray());
        }

        private void ValidateState()
        {
            if (!root || !root.activeInHierarchy || !ReferenceEquals(rootParent, null) && !rootParent
                || root.transform.parent != rootParent || !Renderer
                || Renderer.enabled != originalEnabled || !Renderer.sharedMaterials.SequenceEqual(materials)
                || materials.Where((material, slot) => !material || !shaders[slot] || material.shader != shaders[slot]).Any())
                throw new NotSupportedException("A dormant line renderer changed its original root, enabled state or Material/Shader owners; unregister before drawing.");
            for (int index = 0; index < ancestors.Length; index++)
                if (!ancestors[index] || ancestors[index].parent != (index + 1 < ancestors.Length ? ancestors[index + 1] : root.transform)
                    || ancestors[index].gameObject.activeSelf != ancestorActivity[index])
                    throw new NotSupportedException("A dormant line renderer changed original ancestry or activity; unregister and establish its live generated-line contract before drawing.");
        }

        internal void Apply()
        {
            ValidateState();
            if (applied || Renderer.forceRenderingOff != originalForceOff)
                throw new NotSupportedException("Dormant line visibility ownership changed before registration.");
            applied = true; ownsSuppression = true; Renderer.forceRenderingOff = true;
        }

        internal void Validate(bool beforeNativeCull = false)
        {
            if (applied && (!Renderer || !Renderer.forceRenderingOff)) ownsSuppression = false;
            try
            {
                if (failure != null) throw new NotSupportedException(failure);
                if (!applied || !Renderer || !Renderer.forceRenderingOff)
                    throw new NotSupportedException("A dormant line renderer lost owned stock-draw suppression; unregister before drawing.");
                ValidateState();
                if (beforeNativeCull) { beforeCullValidations++; lastBeforeCullFrame = Time.frameCount; }
            }
            catch (NotSupportedException exception)
            {
                failure = failure ?? exception.Message;
                // Do not restore another writer's visibility value on retirement,
                // but keep unsupported activation suppressed before native Cull.
                if (applied && Renderer && !Renderer.forceRenderingOff) Renderer.forceRenderingOff = true;
                throw;
            }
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
            ["RegistrationRootId"] = root ? root.GetInstanceID() : 0,
            ["OriginalAncestorIds"] = ancestors.Select(ancestor => ancestor ? ancestor.GetInstanceID() : 0).ToArray(),
            ["OriginalAncestorActiveSelf"] = ancestorActivity.ToArray(),
            ["OriginalRendererEnabled"] = originalEnabled,
            ["OriginalMaterialIds"] = materials.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
            ["OriginalShaderIds"] = shaders.Select(shader => shader ? shader.GetInstanceID() : 0).ToArray(),
            ["OriginalForceRenderingOff"] = originalForceOff,
            ["StockDrawsSuppressed"] = applied && Renderer && Renderer.forceRenderingOff,
            ["OwnsSuppressionRestoration"] = ownsSuppression,
            ["BeforeCullValidationCount"] = beforeCullValidations, ["LastBeforeCullFrame"] = lastBeforeCullFrame,
            ["DeferredDrawSupplied"] = false, ["LiveLineInputDeliveryQualified"] = false,
            ["Error"] = failure,
            ["Policy"] = "Explicit diagnostic only. Original inactive-descendant line components, Materials, geometry and inputs remain untouched. No shader input or draw is supplied; original ancestry/activity and owner drift latch rejection before native Cull. Re-register to activate."
        };
    }
}
