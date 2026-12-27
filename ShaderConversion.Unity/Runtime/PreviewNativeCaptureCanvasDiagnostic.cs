using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        private string DescribeNullableCaptureCanvas(Canvas canvas)
        {
            const int rendererLimit = 12, materialLimit = 4, ancestorLimit = 8, textLimit = 32768;
            int canvasId = 0;
            string Text(string value, int limit = 128) => value == null ? "<null>"
                : value.Length <= limit ? value : value.Substring(0, limit) + "<truncated>";
            string PathOf(Transform transform)
            {
                var parts = new Stack<string>();
                var current = transform;
                for (; current && parts.Count < 16; current = current.parent)
                    parts.Push(Text(current.name, 64) + "[" + current.GetSiblingIndex() + "]");
                return (current ? "<path-truncated>/" : "") + string.Join("/", parts);
            }
            string Identity(Component value) => value ? "'" + PathOf(value.transform) + "'#" + value.GetInstanceID() : "<null>";
            string CanvasFacts(Canvas value) => value ? Identity(value) + ",scene='" + Text(value.gameObject.scene.name)
                + "',enabled=" + value.enabled + ",active=" + value.gameObject.activeInHierarchy + ",mode=" + value.renderMode
                + ",camera=" + Identity(value.worldCamera) + ",root=" + Identity(value.rootCanvas)
                + ",isRoot=" + value.isRootCanvas + ",overrideSorting=" + value.overrideSorting
                + ",sortLayer=" + value.sortingLayerID + ",sortValue=" + SortingLayer.GetLayerValueFromID(value.sortingLayerID)
                + ",cachedSortValue=" + value.cachedSortingLayerValue + ",sortOrder=" + value.sortingOrder
                + ",renderOrder=" + value.renderOrder + ",gameLayer=" + value.gameObject.layer
                + ",targetDisplay=" + value.targetDisplay + ",planeDistance=" + value.planeDistance : "<null>";
            string MaterialFacts(Material material) => material ? "'" + Text(material.name) + "'#" + material.GetInstanceID()
                + ",queue=" + material.renderQueue + ",shader='" + (material.shader ? Text(material.shader.name) : "<null>")
                + "'#" + (material.shader ? material.shader.GetInstanceID() : 0) : "<null>";
            try
            {
                if (!canvas) return "Canvas=<destroyed>";
                canvasId = canvas.GetInstanceID();
                var ancestors = canvas.GetComponentsInParent<Canvas>(true);
                var renderers = canvas.GetComponentsInChildren<CanvasRenderer>(true);
                var result = new StringBuilder("Canvas=").Append(CanvasFacts(canvas))
                    .Append(",expectedCaptureLayer=").Append(nullableCaptureSortingLayer)
                    .Append(",expectedCaptureValue=").Append(SortingLayer.GetLayerValueFromID(nullableCaptureSortingLayer))
                    .Append(",expectedCaptureOrder=").Append(nullableCaptureSortingOrder)
                    .Append(",captureQueue=").Append(nullableCapturePartition?.CaptureQueue)
                    .Append(",targetCamera=").Append(Identity(camera))
                    .Append(",cameraMask=").Append(camera ? camera.cullingMask.ToString() : "<null>")
                    .Append(",ancestorCount=").Append(ancestors.Length)
                    .Append(",ancestors=[").Append(string.Join(";", ancestors.Take(ancestorLimit).Select(CanvasFacts)))
                    .Append("],ancestorsTruncated=").Append(ancestors.Length > ancestorLimit)
                    .Append(",canvasRendererCount=").Append(renderers.Length)
                    .Append(",canvasRenderersShown=").Append(Math.Min(renderers.Length, rendererLimit))
                    .Append(",canvasRenderers=[");
                for (int index = 0; index < Math.Min(renderers.Length, rendererLimit); index++)
                {
                    if (index != 0) result.Append(';');
                    var renderer = renderers[index];
                    if (!renderer) { result.Append(index).Append(":<destroyed>"); continue; }
                    int count = renderer.materialCount, pops = renderer.popMaterialCount;
                    result.Append(index).Append(':').Append(Identity(renderer))
                        .Append(",active=").Append(renderer.gameObject.activeInHierarchy)
                        .Append(",gameLayer=").Append(renderer.gameObject.layer)
                        .Append(",nearestCanvas=").Append(Identity(renderer.GetComponentInParent<Canvas>(true)))
                        .Append(",cull=").Append(renderer.cull)
                        .Append(",cullTransparentMesh=").Append(renderer.cullTransparentMesh)
                        .Append(",hasPopInstruction=").Append(renderer.hasPopInstruction)
                        .Append(",absoluteDepth=").Append(renderer.absoluteDepth)
                        .Append(",relativeDepth=").Append(renderer.relativeDepth)
                        .Append(",materialCount=").Append(count).Append(",popMaterialCount=").Append(pops)
                        .Append(",materials=[");
                    for (int slot = 0; slot < Math.Min(count, materialLimit); slot++)
                    { if (slot != 0) result.Append(';'); result.Append(slot).Append(':').Append(MaterialFacts(renderer.GetMaterial(slot))); }
                    result.Append("],materialsTruncated=").Append(count > materialLimit).Append(",popMaterials=[");
                    for (int slot = 0; slot < Math.Min(pops, materialLimit); slot++)
                    { if (slot != 0) result.Append(';'); result.Append(slot).Append(':').Append(MaterialFacts(renderer.GetPopMaterial(slot))); }
                    result.Append("],popMaterialsTruncated=").Append(pops > materialLimit);
                }
                result.Append("],canvasRenderersTruncated=").Append(renderers.Length > rendererLimit)
                    .Append(",nativeListMembershipProved=false,").Append(nullableCapturePartition?.DiagnosticScope);
                return result.Length <= textLimit ? result.ToString()
                    : result.ToString(0, textLimit) + "<diagnosticTextTruncated=true,nativeListMembershipProved=false>";
            }
            catch (Exception error)
            {
                return "CanvasId=" + canvasId + ",CanvasDiagnosticReadFailed=" + error.GetType().Name + ":" + Text(error.Message, 256);
            }
        }
    }
}
