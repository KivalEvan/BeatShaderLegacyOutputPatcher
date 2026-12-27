using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal static class PreviewNullableCaptureQueueBoundary
    {
        internal static int Read(IReadOnlyList<int> queues, IReadOnlyList<bool> captures)
        {
            if (queues == null || captures == null || queues.Count == 0 || queues.Count != captures.Count)
                throw new ArgumentException("Complete effective source queues and capture associations are required.");
            int boundary = -1;
            for (int slot = 0; slot < queues.Count; slot++)
            {
                if (queues[slot] < 0) throw new NotSupportedException("The actual native effective source queue is required.");
                if (!captures[slot]) continue;
                if (boundary >= 0 && boundary != queues[slot])
                    throw new NotSupportedException("Named nullable captures do not share one effective native queue boundary.");
                boundary = queues[slot];
            }
            if (boundary < 0) throw new NotSupportedException("The native nullable queue boundary has no capture consumer.");
            for (int slot = 0; slot < queues.Count; slot++)
                if (!captures[slot] && (boundary > RenderQueueRange.opaque.upperBound ? queues[slot] >= boundary : queues[slot] == boundary))
                    throw new NotSupportedException("A noncapture controlled slot crosses the proved first-use native capture boundary.");
            return boundary;
        }
    }
    public sealed partial class PreviewMonoShaderRuntime
    {
        private PreviewNativeStockCapturePartition nullableCapturePartition;
        private PreviewCameraCapturePlan nullableCapturePlan;
        private int nullableCaptureSortingLayer, nullableCaptureSortingOrder, nullableCapturePreparedFrame = -1;
        private readonly List<CanvasState> nullableCaptureCanvases = new List<CanvasState>();
        private readonly Dictionary<Renderer, VisibilityState> nullableCaptureVisibility = new Dictionary<Renderer, VisibilityState>();
        private int nullableCaptureVisibilityFrame = -1, nullableCaptureCullingMask;
        private struct VisibilityState
        {
            internal bool Enabled, Active;
            internal int Layer;
            internal Matrix4x4 Transform, Inverse;
        }
        private struct CanvasState
        {
            internal Canvas Canvas;
            internal RenderMode Mode;
            internal Camera Camera;
            internal int Layer, Order, GameLayer;
            internal bool Override;
            internal void Validate()
            {
                if (!Canvas || !Canvas.isActiveAndEnabled || !Canvas.gameObject.scene.IsValid()
                    || Canvas.renderMode != Mode || Canvas.worldCamera != Camera || Canvas.sortingLayerID != Layer
                    || Canvas.sortingOrder != Order || Canvas.overrideSorting != Override || Canvas.gameObject.layer != GameLayer)
                    throw new NotSupportedException("A current-camera Canvas changed its native sorting scope after culling.");
            }
        }

        /// <summary>Registers complete nullable static arrays with a separately proved named current-camera capture boundary.</summary>
        /// <remarks>Explicit diagnostics on the creating Unity main thread, outside rendering. Every non-null role, genuine null slot,
        /// original Mesh, Material, Shader, selector and owning getter must remain alive and unchanged through deferred release.
        /// One named capture/dimension and one live native queue boundary are supported. Opaque capture retains its complete
        /// native opaque domain and later transparent slots; transparent capture requires noncapture slots to precede it.
        /// Native stock lists retain the complete arrays and their null/overlay behavior. Current camera sorting and pass order,
        /// native boundary/error/layer lists, frame/eye textures and exact stock filter restoration are checked independently.
        /// No original pixels, global capture provider or native rendering qualification is implied.</remarks>
        /// <returns>A reversible registration; source owners remain borrowed until IsReleased.</returns>
        /// <exception cref="ArgumentException">The complete nullable capture slot map is absent.</exception>
        /// <exception cref="NotSupportedException">A source, input, ordering, ownership or pinned native pipeline contract is unsupported.</exception>
        public PreviewMonoShaderRegistration RegisterWithNativeNullableStaticCaptureSlots(GameObject root,
            PreviewIgnoredTextRendererRegistration ignoredTextOwners, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> nullableStaticSlots,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots = null,
            IReadOnlyDictionary<ParticleSystemRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> particleRoles = null,
            PreviewNativeSchedulingHandoff scheduling = null, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null,
            PreviewNonParticipatingShaderInputs nonParticipatingInputs = null, bool enableDiagnosticNativeSkinnedPerDraw = false,
            bool enableGeneratedTrailLighting = false, bool inheritOriginalNativeVertexInputs = false)
        {
            if (nullableStaticSlots == null || nullableStaticSlots.Count == 0
                || !nullableStaticSlots.Values.SelectMany(slots => slots.Values).Any(selection => selection.Contracts.Any(contract => contract.Capture != null)))
                throw new ArgumentException("A complete separately proved nullable capture owner is required.", nameof(nullableStaticSlots));
            if (nullableStaticSlots.Values.SelectMany(slots => slots.Values).Any(selection => selection.Contracts.Any(contract => contract.ParticleRole?.Request.IsCompleteStaticCaptureArray == true)))
                throw new NotSupportedException("The nullable capture API retains genuine-null ownership; complete static capture arrays require their distinct API.");
            return RegisterNativeParticleScheduling(root, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports,
                nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw,
                enableGeneratedTrailLighting, false, inheritOriginalNativeVertexInputs, nonParticipatingInputs, ignoredTextOwners,
                staticMaterialSlots, particleRoles, nullableStaticSlots);
        }

        private IEnumerable<PreviewMonoShaderRegistration.Draw> NullableCaptureDomain(PreviewMonoShaderRegistration pending = null)
            => (pending == null ? registrations : registrations.Concat(new[] { pending })).SelectMany(registration => registration.Draws);
        private void EnsureNullableCapturePartition(PreviewMonoShaderRegistration pending, bool create = true)
        {
            if (!create)
            {
                if (nullableCapturePartition == null) throw new NotSupportedException("The complete nullable capture native partition was released.");
                foreach (var registration in registrations)
                    foreach (var draw in registration.Draws)
                        ValidateNullableCaptureDraw(draw, nullableCapturePartition.CaptureQueue, nullableCapturePlan,
                            nullableCaptureSortingLayer, nullableCaptureSortingOrder);
                if (pending != null)
                    foreach (var draw in pending.Draws)
                        ValidateNullableCaptureDraw(draw, nullableCapturePartition.CaptureQueue, nullableCapturePlan,
                            nullableCaptureSortingLayer, nullableCaptureSortingOrder);
                nullableCapturePartition.RequireReflectionProducer(NullableCaptureDomain(pending)
                    .Any(draw => draw.NativeNullableStatic && draw.Bindings?.Contract.PreparedNamedCaptureReflection != null));
                nullableCapturePartition.Validate(); return;
            }
            var all = NullableCaptureDomain(pending).ToArray();
            bool nativeUrp = all.Any(draw => draw.NativeNullableStatic && draw.Bindings.Contract.UsesNativeUrpSceneColor);
            bool legacy = all.Any(draw => draw.NativeNullableStatic && draw.Bindings.Contract.Capture != null && !draw.Bindings.Contract.UsesNativeUrpSceneColor);
            if (nativeUrp && legacy) throw new NotSupportedException("A camera must retire its first-use capture owners before changing to URP opaque scene color.");
            if (nativeUrp) { nullableStockTags.PrepareNullableTransparentSupplement(); return; }
            var captures = all.Where(draw => draw.NativeNullableStatic && draw.Bindings.Contract.Capture != null).ToArray();
            if (captures.Length == 0) return;
            var first = captures[0];
            int queue = PreviewNullableCaptureQueueBoundary.Read(all.Select(draw => draw.Source.renderQueue).ToArray(),
                all.Select(draw => draw.Bindings?.Contract.Capture != null).ToArray());
            var plan = first.Bindings.Contract.Capture;
            foreach (var draw in all)
                ValidateNullableCaptureDraw(draw, queue, plan, first.Renderer.sortingLayerID, first.Renderer.sortingOrder);
            if (nullableCapturePartition == null)
            {
                nullableCapturePartition = new PreviewNativeStockCapturePartition(nullableStockTags, queue,
                    SortingLayer.GetLayerValueFromID(first.Renderer.sortingLayerID), ObservePreparedCaptureReflection);
                nullableCapturePlan = plan; nullableCaptureSortingLayer = first.Renderer.sortingLayerID;
                nullableCaptureSortingOrder = first.Renderer.sortingOrder;
            }
            if (nullableCapturePartition.CaptureQueue != queue || nullableCapturePlan.TextureName != plan.TextureName
                || nullableCapturePlan.TextureDimension != plan.TextureDimension || nullableCaptureSortingLayer != first.Renderer.sortingLayerID
                || nullableCaptureSortingOrder != first.Renderer.sortingOrder)
                throw new NotSupportedException("A later nullable capture owner differs from the live native stock partition.");
            nullableCapturePartition.RequireReflectionProducer(captures.Any(draw => draw.Bindings.Contract.PreparedNamedCaptureReflection != null));
            nullableCapturePartition.Validate();
        }
        private void ObservePreparedCaptureReflection(PinnedStockCaptureReflectionProducer.Observation observation)
        {
            foreach (var registration in registrations)
            {
                var draws = registration.ActiveDraws;
                if (draws == null) continue;
                foreach (var draw in draws)
                    draw.Bindings?.Contract.PreparedNamedCaptureReflection?.ObserveProducer(observation);
            }
        }
        private static void ValidateNullableCaptureDraw(PreviewMonoShaderRegistration.Draw draw, int queue,
            PreviewCameraCapturePlan plan, int sortingLayer, int sortingOrder)
        {
            var capture = draw.Bindings?.Contract.Capture;
            if (capture == null)
            {
                bool opaque = queue <= RenderQueueRange.opaque.upperBound;
                if (opaque && draw.Source.renderQueue <= RenderQueueRange.opaque.upperBound && !draw.NativeNullableStatic)
                    throw new NotSupportedException("Opaque capture requires every controlled opaque slot on its complete native stock array; a later controlled draw cannot supply the capture prefix.");
                if (opaque ? draw.Source.renderQueue == queue : draw.Source.renderQueue >= queue)
                    throw new NotSupportedException("A noncapture controlled slot crosses the native capture queue boundary.");
                return;
            }
            if (!draw.NativeNullableStatic || !PreviewMonoShaderContract.HasNullableStaticCaptureGroups(draw.Bindings.Contract)
                || !capture.Named || capture.TextureName != plan.TextureName || capture.TextureDimension != plan.TextureDimension
                || capture.RequiresPairedCamera != plan.RequiresPairedCamera || capture.RequiresSingleViewCamera != plan.RequiresSingleViewCamera
                || draw.Source.renderQueue != queue || draw.Renderer.sortingLayerID != sortingLayer || draw.Renderer.sortingOrder != sortingOrder)
                throw new NotSupportedException("Named nullable captures need one closed complete native consumer domain, resource dimension, sorting scope and effective queue boundary.");
        }
        private void ReleaseUnusedNullableCapturePartition()
        {
            if (NullableCaptureDomain().Any(draw => draw.NativeNullableStatic && draw.Bindings.Contract.Capture != null))
            {
                nullableCapturePartition?.RequireReflectionProducer(NullableCaptureDomain()
                    .Any(draw => draw.NativeNullableStatic && draw.Bindings?.Contract.PreparedNamedCaptureReflection != null));
                return;
            }
            ReleaseNullableCapturePartition();
        }
        private void ReleaseNullableCapturePartition()
        {
            nullableCapturePartition?.Dispose(); nullableCapturePartition = null; nullableCapturePlan = null;
            nullableCaptureCanvases.Clear(); nullableCapturePreparedFrame = -1;
            nullableCaptureVisibility.Clear(); nullableCaptureVisibilityFrame = -1;
            ClearForeignCaptureSortSnapshots();
            ClearCanvasPhaseExclusions();
        }
        internal bool HasNullableStockCaptures => nullableCapturePartition != null;
        internal PreviewCameraCapturePlan NullableStockCapturePlan => nullableCapturePlan;
        internal PreviewNativeStockCapturePartition NullableStockCapturePartition => nullableCapturePartition;
        internal void CollectNullableStockCaptureUsers(List<PreviewMonoBindings> users)
        {
            foreach (var registration in registrations)
            {
                var draws = registration.ActiveDraws;
                if (draws == null) continue;
                foreach (var draw in draws)
                    if (draw.NativeNullableStatic && draw.Bindings.Contract.Capture != null) users.Add(draw.Bindings);
            }
        }

        private void ValidateNullableCaptureRenderer(Renderer candidate, List<Material> slots, PreviewMonoShaderRegistration pending)
        {
            if (nullableCapturePartition == null || !IsPotentialNullableCaptureRenderer(candidate, slots)) return;
            if (candidate.GetComponentInParent<SortingGroup>())
                throw new NotSupportedException("The native capture sorting domain contains an unqualified SortingGroup. "
                    + DescribeNullableCaptureRenderer(candidate, slots, pending));
            int relation;
            if (nullableCapturePartition.IsOpaque)
            {
                relation = SortingLayer.GetLayerValueFromID(candidate.sortingLayerID)
                    .CompareTo(SortingLayer.GetLayerValueFromID(nullableCaptureSortingLayer));
                if (relation == 0)
                {
                    if (candidate.sortingOrder != nullableCaptureSortingOrder)
                        throw new NotSupportedException("Opaque capture cannot isolate another order within the same native sorting layer. "
                            + DescribeNullableCaptureRenderer(candidate, slots, pending));
                    return;
                }
                nullableCapturePartition.RequireOpaqueLayerQueueSorting();
            }
            else
            {
                relation = CompareNullableCaptureSortKey(candidate);
                if (relation == 0) return;
                nullableCapturePartition.RequireCommonTransparentSorting();
            }
            foreach (var material in slots)
            {
                if (!material || !material.shader || material.renderQueue < 0)
                    throw new NotSupportedException("An unequal capture sorting key has an unknown native Material/Shader queue. "
                        + DescribeNullableCaptureRenderer(candidate, slots, pending));
                int queue = material.renderQueue;
                var range = nullableCapturePartition.OriginalFilter.renderQueueRange;
                if (queue < range.lowerBound || queue > range.upperBound) continue;
                if (relation < 0 ? queue >= nullableCapturePartition.CaptureQueue : queue < nullableCapturePartition.CaptureQueue)
                    throw new NotSupportedException("A source sorting key and its queue partition lie on opposite sides of the native capture boundary. "
                        + DescribeNullableCaptureRenderer(candidate, slots, pending));
            }
            if (nullableCapturePartition.HasOpenCameraScope) ValidateForeignCaptureSortSnapshot(candidate, slots);
        }
        private void SnapshotNullableCaptureCanvases()
        {
            nullableCaptureCanvases.Clear();
            RecycleCanvasPhaseExclusions();
            if (nullableCapturePartition == null) return;
            foreach (Canvas canvas in Resources.FindObjectsOfTypeAll(typeof(Canvas)))
            {
                if (!canvas || !canvas.gameObject.scene.IsValid() || !canvas.isActiveAndEnabled
                    || canvas.renderMode == RenderMode.ScreenSpaceOverlay
                    || !(canvas.renderMode == RenderMode.ScreenSpaceCamera && canvas.worldCamera == camera
                        || canvas.renderMode == RenderMode.WorldSpace && (camera.cullingMask & (1 << canvas.gameObject.layer)) != 0)) continue;
                if (canvas.sortingLayerID != nullableCaptureSortingLayer || canvas.sortingOrder != nullableCaptureSortingOrder)
                {
                    try { RequireCanvasOutsideCapturePhase(canvas); }
                    catch (NotSupportedException reason)
                    {
                        throw new NotSupportedException("A same-camera Canvas has no complete capture-phase exclusion: " + reason.Message + " "
                            + DescribeNullableCaptureCanvas(canvas), reason);
                    }
                }
                nullableCaptureCanvases.Add(new CanvasState { Canvas = canvas, Mode = canvas.renderMode, Camera = canvas.worldCamera,
                    Layer = canvas.sortingLayerID, Order = canvas.sortingOrder, GameLayer = canvas.gameObject.layer, Override = canvas.overrideSorting });
            }
            CompleteCanvasPhaseSnapshot();
        }
        private void SnapshotNullableCaptureVisibility()
        {
            nullableCaptureVisibility.Clear();
            if (nullableCapturePartition == null) return;
            foreach (var registration in registrations)
            {
                var draws = registration.ActiveDraws;
                if (draws == null) continue;
                foreach (var draw in draws)
                {
                    if (!draw.NativeNullableStatic) continue;
                    var renderer = draw.Renderer;
                    if (nullableCaptureVisibility.ContainsKey(renderer)) continue;
                    nullableCaptureVisibility[renderer] = new VisibilityState { Enabled = renderer.enabled,
                        Active = renderer.gameObject.activeInHierarchy, Layer = renderer.gameObject.layer,
                        Transform = renderer.localToWorldMatrix, Inverse = renderer.worldToLocalMatrix };
                }
            }
            SnapshotForeignCaptureSortDomain();
            nullableCaptureCullingMask = camera.cullingMask; nullableCaptureVisibilityFrame = Time.frameCount;
        }
        internal void ValidateNullableCaptureFrameOwners()
        {
            if (nullableCapturePartition == null || nullableCaptureVisibilityFrame != Time.frameCount || camera.cullingMask != nullableCaptureCullingMask)
                throw new NotSupportedException("Nullable capture has no exact current-camera before-cull publication.");
            foreach (var pair in nullableCaptureVisibility)
                if (!pair.Key || pair.Key.enabled != pair.Value.Enabled || pair.Key.gameObject.activeInHierarchy != pair.Value.Active
                    || pair.Key.gameObject.layer != pair.Value.Layer || !pair.Key.localToWorldMatrix.Equals(pair.Value.Transform)
                    || !pair.Key.worldToLocalMatrix.Equals(pair.Value.Inverse))
                    throw new NotSupportedException("A complete nullable source Renderer changed visibility or transform after native culling.");
            foreach (var canvas in nullableCaptureCanvases) canvas.Validate();
            ValidateCanvasPhaseExclusions();
            ValidateForeignCaptureSortSnapshots();
        }
        internal void ValidateNullableCapturePublication(UniversalCameraData data, List<PreviewMonoShaderRegistration.Draw> prepared, Texture capture)
        {
            if (nullableCapturePartition == null) throw new NotSupportedException("The native nullable capture partition was released.");
            ValidateNullableCaptureFrameOwners();
            foreach (var draw in prepared)
            {
                if (!draw.Visible(data.camera) || draw.Source.ComputeCRC() != draw.SourceCrc
                    || !draw.Renderer.localToWorldMatrix.Equals(draw.UploadedTransform)
                    || !draw.UploadedRendererInverse.HasValue || !draw.Renderer.worldToLocalMatrix.Equals(draw.UploadedRendererInverse.Value))
                    throw new NotSupportedException("Nullable capture source publication changed after current-camera input preparation.");
                if (draw.Bindings.Contract.Capture != null) draw.Bindings.ValidateNativeStockCaptureMaterial(data, capture);
            }
        }
        internal void NullableCapturePrepared() { nullableCapturePreparedFrame = Time.frameCount; }
        internal void ValidateNullableCapturePassQueue(ScriptableRenderPass upper)
        {
            if (nullableCapturePartition == null) return;
            var queue = CurrentStockQueueSource.ReadNativeQueue?.Invoke(renderer);
            var continuation = nullableCapturePartition.ContinuationEvent;
            int index = queue?.IndexOf(upper) ?? -1;
            if (index < 0 || upper.renderPassEvent != continuation)
                throw new NotSupportedException("The exact current-camera custom-pass queue or native upper pass changed.");
            for (int i = 0; i < index; i++)
                if (queue[i].renderPassEvent >= continuation)
                    throw new NotSupportedException("A custom pass interposes between the original stock lower list and its capture/upper continuation.");
            RenderPassEvent? firstReader = null;
            foreach (var pass in queue)
                if ((pass.input & (ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion)) != 0
                    && (!firstReader.HasValue || pass.renderPassEvent < firstReader.Value))
                    firstReader = pass.renderPassEvent;
            if (firstReader == continuation)
                throw new NotSupportedException("The pinned depth/motion copy would interpose before the native upper continuation.");
        }
    }
}
