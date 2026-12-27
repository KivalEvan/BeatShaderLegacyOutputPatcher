using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Deliberately separate from native RendererList routing. DrawMesh does NOT supply lighting/probe data.
    // The closed report predicate below is the proof boundary; do not admit native requirements here.
    internal static class OwnedUnlitMultipass
    {
        internal static bool IsScheduled(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(r => r.Kind == "PassScheduling");

        internal static bool ValidateReport(ShaderConversionReport report, out string reason)
        {
            reason = null;
            var schedule = report.RuntimeRequirements.Where(r => r.Kind == "PassScheduling").OrderBy(r => r.PassIndex).ToArray();
            if (schedule.Length != 2 || schedule.Any(r => r.SubShaderIndex != 0 || r.BindingName != "")
                || schedule[0].PassIndex != 0 || schedule[1].PassIndex != 1
                || report.RuntimeRequirements.Any(r => r.Kind != "PassScheduling" && r.Kind != "ConstantBuffer" && r.Kind != "MaterialKeyword")
                || report.RuntimeRequirements.Count(r => r.Kind == "MaterialKeyword" && r.BindingName == SupportContract.Keyword) != 1
                || report.RuntimeBufferPlans.Count != 1 || report.RuntimeBufferPlans[0].BindingName != SupportContract.Frame368
                || report.StageConversions.Count == 0 || report.StageConversions.Any(s => s.Stage != "Vertex" && s.Stage != "Fragment"))
            {
                reason = "Owned multipass currently requires two untagged passes with only material properties, object transforms and the verified legacy per-frame matrix alias; native lighting/probes, geometry stages and other services are not supported.";
                return false;
            }
            return SupportContract.ValidatePlan(report.RuntimeBufferPlans[0], out reason);
        }

        internal static void ValidateNativeShader(Shader shader, ShaderConversionReport report)
        {
            if (!ValidateReport(report, out var reason)) throw new NotSupportedException(reason);
            if (!shader || !shader.isSupported || shader.subshaderCount != 1 || shader.GetPassCountInSubshader(0) != 2)
                throw new NotSupportedException("Owned multipass requires exactly two supported native executable passes in one subshader.");
            for (int pass = 0; pass < 2; pass++)
                if (shader.FindPassTagValue(0, pass, new ShaderTagId("LightMode")).name != "")
                    throw new NotSupportedException("Native multipass LightMode differs from the two untagged serialized passes.");
        }

        internal sealed class Slot
        {
            internal MeshRenderer Renderer;
            internal MeshFilter Filter;
            internal Mesh Mesh;
            internal Material Material;
            internal Shader Shader;
            private bool applied;
            private PreparedRegistrationValidation preparedValidation;
            internal void SetPreparedValidationState(PreparedRegistrationValidation validation) => preparedValidation = validation;

            internal void Apply(IReadOnlyDictionary<Material, Material> copies)
            {
                if (!copies.TryGetValue(Material, out var copy)) throw new NotSupportedException("Scheduled materials must have an owned compatibility copy.");
                Material = copy;
                Renderer.forceRenderingOff = true;
                applied = true;
            }

            internal void Validate(Camera activeCamera, List<Material> materials, ref int? otherCameraLayers)
            {
                if (preparedValidation?.RequiresStructuralValidation == false)
                {
                    if (!Renderer || !Mesh || !Material)
                        throw new NotSupportedException("An owned multipass draw owner was released before retirement.");
                    return;
                }
                ValidateRenderer(Renderer, Filter, Mesh);
                if (!applied || !Renderer.forceRenderingOff || !Material || Material.shader != Shader)
                    throw new NotSupportedException("An owned multipass renderer/material/mesh slot changed. Unregister before changing its identity or forceRenderingOff ownership.");
                Renderer.GetSharedMaterials(materials);
                if (materials.Count != 1 || materials[0] != Material)
                    throw new NotSupportedException("An owned multipass renderer/material/mesh slot changed. Unregister before changing its identity or forceRenderingOff ownership.");
                if (!Material.IsKeywordEnabled(SupportContract.Keyword) || !Shader.isSupported || Material.passCount != 2
                    || Material.renderQueue <= RenderQueueRange.opaque.upperBound || Material.renderQueue > RenderQueueRange.transparent.upperBound)
                    throw new NotSupportedException("Owned multipass requires an enabled compatibility material in the native transparent queue range.");
                // SetShaderPassEnabled keys are LightMode tags, not ShaderLab pass names.
                if (!Material.GetShaderPassEnabled("") || !Material.GetShaderPassEnabled("SRPDefaultUnlit"))
                    throw new NotSupportedException("An authored untagged multipass was disabled on the owned material.");
                otherCameraLayers ??= GetOtherCameraLayers(activeCamera);
                if ((otherCameraLayers.Value & (1 << Renderer.gameObject.layer)) != 0)
                    throw new NotSupportedException("Another active camera can see an owned multipass renderer's layer. Visibility must remain exclusive to the attached camera.");
            }

            internal int Draw(RasterCommandBuffer command)
            {
                var matrix = Renderer.localToWorldMatrix;
                // DrawMesh's documented matrix/material/submesh/pass contract supplies exactly this
                // unlit profile. No cropped mesh, replacement pass or synthesized per-object light data.
                for (int pass = 0; pass < 2; pass++) command.DrawMesh(Mesh, matrix, Material, 0, pass);
                return 2;
            }

            internal void Restore()
            {
                if (applied && Renderer && Renderer.forceRenderingOff) Renderer.forceRenderingOff = false;
                applied = false;
            }
        }

        internal static Slot CreateSlot(Renderer renderer, IReadOnlyList<Material> materials)
        {
            var meshRenderer = renderer as MeshRenderer;
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = filter ? filter.sharedMesh : null;
            ValidateRenderer(meshRenderer, filter, mesh);
            if (materials.Count != 1 || !materials[0] || materials[0].passCount != 2
                || materials[0].renderQueue <= RenderQueueRange.opaque.upperBound || materials[0].renderQueue > RenderQueueRange.transparent.upperBound
                || meshRenderer.forceRenderingOff)
                throw new NotSupportedException("Owned multipass requires one two-pass transparent material and an initially visible renderer; mixed material slots are not supported.");
            return new Slot { Renderer = meshRenderer, Filter = filter, Mesh = mesh, Material = materials[0], Shader = materials[0].shader };
        }

        private static void ValidateRenderer(MeshRenderer renderer, MeshFilter filter, Mesh mesh)
        {
            if (renderer && renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                throw new NotSupportedException("Owned multipass cannot submit ShadowsOnly renderers as visible color geometry.");
            if (renderer && (renderer.additionalVertexStreams || renderer.enlightenVertexStream))
                throw new NotSupportedException("Owned multipass does not support renderer-specific additional or Enlighten vertex streams; DrawMesh cannot preserve these overrides.");
            if (!renderer || !filter || !mesh || filter.sharedMesh != mesh || mesh.subMeshCount != 1 || renderer.isPartOfStaticBatch
                || renderer.sortingLayerID != 0 || renderer.sortingOrder != 0 || renderer.rendererPriority != 0
                || renderer.GetComponentInParent<LODGroup>() || renderer.GetComponentInParent<SortingGroup>() || renderer.HasPropertyBlock())
                throw new NotSupportedException("Owned multipass requires an unchanged single-submesh MeshRenderer without static batching, LOD/sorting groups, custom sorting priority, or renderer property blocks. Material properties remain unchanged.");
        }

        private static int GetOtherCameraLayers(Camera activeCamera)
        {
            int layers = 0;
            foreach (Camera camera in Resources.FindObjectsOfTypeAll(typeof(Camera)))
                if (camera && camera.gameObject.scene.IsValid() && camera.isActiveAndEnabled && camera != activeCamera)
                    layers |= camera.cullingMask;
            return layers;
        }

        internal static void ValidateCamera(UniversalCameraData camera, HashSet<LegacyShaderRendererFeature> ownedFeatures)
        {
            var target = camera.camera;
            if (camera.xr.enabled || camera.renderType != CameraRenderType.Base || !camera.resolveFinalTarget || !target.targetTexture
                || target.targetTexture.dimension != TextureDimension.Tex2D || target.targetTexture.volumeDepth != 1
                || target.useOcclusionCulling || target.transparencySortMode != TransparencySortMode.Default || GraphicsSettings.transparencySortMode != TransparencySortMode.Default
                || target.cameraType != CameraType.Game)
                throw new NotSupportedException("Owned multipass is MONO-only and requires a base Game camera with a 2D RenderTexture, default transparency sorting and occlusion culling disabled.");
            if (target.layerCullSpherical)
                throw new NotSupportedException("Owned multipass requires zero per-layer cull distances and spherical layer culling disabled; only the camera's culling frustum is supported.");
            foreach (float distance in target.layerCullDistances)
                if (distance != 0f)
                    throw new NotSupportedException("Owned multipass requires zero per-layer cull distances and spherical layer culling disabled; only the camera's culling frustum is supported.");
            var features = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(camera.renderer);
            if (features == null)
                throw new NotSupportedException("Owned multipass cannot prove ordering with other active renderer features on this camera.");
            foreach (var feature in features)
                if (feature && feature.isActive && !ownedFeatures.Contains(feature as LegacyShaderRendererFeature))
                    throw new NotSupportedException("Owned multipass cannot prove ordering with other active renderer features on this camera.");
            foreach (Canvas canvas in Resources.FindObjectsOfTypeAll(typeof(Canvas)))
                if (canvas && canvas.gameObject.scene.IsValid() && canvas.isActiveAndEnabled
                    && (canvas.renderMode == RenderMode.ScreenSpaceCamera && canvas.worldCamera == target
                        || canvas.renderMode == RenderMode.WorldSpace && (target.cullingMask & (1 << canvas.gameObject.layer)) != 0))
                    throw new NotSupportedException("Owned multipass camera must not include canvas draws outside its registered renderer schedule.");
        }

        internal sealed class DrawSchedule
        {
            internal readonly List<Slot> Slots = new List<Slot>();
            private readonly Plane[] planes = new Plane[6];
            private readonly List<SortedSlot> visible = new List<SortedSlot>();
            private static readonly Comparison<SortedSlot> CompareSlots = static (left, right) => left.CompareTo(right);

            internal int Draw(RasterCommandBuffer command, Camera camera)
            {
                // A camera may supply a custom culling matrix independent of its projection.
                FrustumIntersection.FillPlanes(camera.cullingMatrix, planes);
                var transform = camera.transform;
                var position = transform.position;
                var forward = transform.forward;
                bool orthographic = camera.orthographic;
                int mask = camera.cullingMask;
                try
                {
                    for (int index = 0; index < Slots.Count; index++)
                    {
                        var slot = Slots[index];
                        var renderer = slot.Renderer;
                        if (!renderer.enabled) continue;
                        var owner = renderer.gameObject;
                        if (!owner.activeInHierarchy || (mask & (1 << owner.layer)) == 0) continue;
                        var bounds = renderer.bounds;
                        if (!FrustumIntersection.TestBounds(planes, bounds)) continue;
                        var offset = bounds.center - position;
                        float distance = orthographic ? Vector3.Dot(offset, forward) : offset.sqrMagnitude;
                        visible.Add(new SortedSlot(slot, slot.Material.renderQueue, distance, renderer.GetInstanceID(), index));
                    }
                    visible.Sort(CompareSlots);
                    int draws = 0;
                    foreach (var entry in visible) draws += entry.Slot.Draw(command);
                    return draws;
                }
                finally
                {
                    // RenderGraph uses the recorded commands; it does not retain this work list.
                    visible.Clear();
                }
            }

            private readonly struct SortedSlot
            {
                internal readonly Slot Slot;
                private readonly int queue, rendererId, sequence;
                private readonly float distance;

                internal SortedSlot(Slot slot, int queue, float distance, int rendererId, int sequence)
                {
                    Slot = slot; this.queue = queue; this.distance = distance;
                    this.rendererId = rendererId; this.sequence = sequence;
                }

                internal int CompareTo(SortedSlot other)
                {
                    int comparison = queue.CompareTo(other.queue);
                    if (comparison != 0) return comparison;
                    comparison = other.distance.CompareTo(distance);
                    if (comparison != 0) return comparison;
                    comparison = rendererId.CompareTo(other.rendererId);
                    // Keep the original stable tie-break even if two slots have the same renderer.
                    return comparison != 0 ? comparison : sequence.CompareTo(other.sequence);
                }
            }
        }

        private static class FrustumIntersection
        {
            // Unity 6000.3.19 also exposes a Span overload which net472 cannot resolve.
            // Bind the verified public array overload once, retaining Unity's actual AABB
            // test rather than substituting our own visibility algorithm. Lazy type setup
            // keeps this binding out of the unchanged, non-multipass runtime paths.
            internal static readonly Func<Plane[], Bounds, bool> TestBounds = (Func<Plane[], Bounds, bool>)Delegate.CreateDelegate(
                typeof(Func<Plane[], Bounds, bool>), typeof(GeometryUtility).GetMethod("TestPlanesAABB", new[] { typeof(Plane[]), typeof(Bounds) })
                    ?? throw new NotSupportedException("The pinned Unity GeometryUtility array/bounds overload is unavailable."));
            internal static readonly Action<Matrix4x4, Plane[]> FillPlanes = (Action<Matrix4x4, Plane[]>)Delegate.CreateDelegate(
                typeof(Action<Matrix4x4, Plane[]>), typeof(GeometryUtility).GetMethod(nameof(GeometryUtility.CalculateFrustumPlanes), new[] { typeof(Matrix4x4), typeof(Plane[]) })
                    ?? throw new NotSupportedException("The pinned Unity GeometryUtility matrix/plane-array overload is unavailable."));
        }
    }
}
