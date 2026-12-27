using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        // Failure-only observations. These facts do not establish native list
        // participation and must never become a substitute for its ownership proof.
        private string DescribeNullableCaptureRenderer(Renderer renderer, IReadOnlyList<Material> slots,
            PreviewMonoShaderRegistration pending)
        {
            string PathOf(Transform transform)
            {
                var parts = new Stack<string>();
                for (var current = transform; current; current = current.parent)
                    parts.Push(current.name + "[" + current.GetSiblingIndex() + "]");
                return string.Join("/", parts);
            }
            string Materials(IEnumerable<Material> materials) => materials == null ? "<none>"
                : string.Join(",", materials.Select(material => material ? material.name + "#" + material.GetInstanceID() : "<null>"));
            var groups = renderer.GetComponentsInParent<SortingGroup>(true);
            var lightMode = new ShaderTagId("LightMode");
            var materialRows = slots.Select((material, slot) =>
            {
                if (!material) return slot + ":<null>";
                var shader = material.shader;
                var passes = shader ? Enumerable.Range(0, shader.passCount).Select(pass =>
                {
                    string name = material.GetPassName(pass);
                    return pass + ":name='" + name + "',LightMode='" + shader.FindPassTagValue(pass, lightMode).name
                        + "',enabled=" + material.GetShaderPassEnabled(name);
                }) : Enumerable.Empty<string>();
                return slot + ":'" + material.name + "'#" + material.GetInstanceID() + ",queue=" + material.renderQueue
                    + ",shader='" + (shader ? shader.name : "<null>") + "'#" + (shader ? shader.GetInstanceID() : 0)
                    + ",passes=[" + string.Join(";", passes) + "]";
            });
            var ownedDraws = NullableCaptureDomain(pending).Where(draw => draw.Renderer == renderer).ToArray();
            return "Renderer='" + PathOf(renderer.transform) + "'#" + renderer.GetInstanceID() + ",type=" + renderer.GetType().Name
                + ",scene='" + renderer.gameObject.scene.name + "',active=" + renderer.gameObject.activeInHierarchy
                + ",enabled=" + renderer.enabled + ",forceOff=" + renderer.forceRenderingOff + ",layer=" + renderer.gameObject.layer
                + ",renderingLayers=" + renderer.renderingLayerMask + ",cameraMask=" + camera.cullingMask
                + ",sortLayer=" + renderer.sortingLayerID + ",sortValue=" + SortingLayer.GetLayerValueFromID(renderer.sortingLayerID)
                + ",sortOrder=" + renderer.sortingOrder + ",expectedSort=" + nullableCaptureSortingLayer + "/" + nullableCaptureSortingOrder
                + ",groups=[" + string.Join(";", groups.Select(group => PathOf(group.transform) + "#" + group.GetInstanceID()
                    + ",enabled=" + group.enabled + ",layer=" + group.sortingLayerID + ",order=" + group.sortingOrder)) + "]"
                + ",materials=[" + string.Join(";", materialRows) + "]," + nullableCapturePartition.DiagnosticScope
                + ",ownedDraws=[" + string.Join(";", ownedDraws.Select(draw =>
                    "pending=" + (pending != null && pending.Draws.Contains(draw)) + ",applied=" + draw.State.Applied
                    + ",slot=" + draw.Slot + ",nullable=" + draw.NativeNullableStatic + ",particle=" + (bool)draw.State.ParticleRenderer
                    + ",particleCamera=" + draw.State.NativeParticleCameraPasses + ",meshProbe=" + draw.State.NativeMeshParticleProbe
                    + ",originalForceOff=" + draw.State.OriginalForceOff + ",originals=[" + Materials(draw.State.Originals)
                    + "],retained=[" + Materials(draw.State.Retained) + "],copies=[" + Materials(draw.State.NativeCopies) + "]")) + "]";
        }
    }
}
