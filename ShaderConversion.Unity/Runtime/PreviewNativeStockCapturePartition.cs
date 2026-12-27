using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace ShaderConversion.Unity
{
    // A camera-scoped filter lease over the same stock pass. No renderer arrays,
    // Material overrides, per-object data, sorting or native pass implementation
    // are replaced. Callers must close the complete sorting/consumer domain.
    internal sealed class PreviewNativeStockCapturePartition : IDisposable
    {
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly Lazy<NativeListAccess> ListAccess = new Lazy<NativeListAccess>(() => new NativeListAccess());
        private static readonly Lazy<Func<UniversalCameraData, bool>> GpuOcclusionAccess = new Lazy<Func<UniversalCameraData, bool>>(() =>
        {
            var field = typeof(UniversalCameraData).GetField("useGPUOcclusionCulling", Members);
            if (field?.FieldType != typeof(bool))
                throw new NotSupportedException("Pinned stock capture camera signature changed.");
            return PinnedUrpContract.BindFieldGetter<UniversalCameraData, bool>(field);
        });
        private readonly PreviewNativeStockTagHandoff tags;
        private readonly DrawObjectsPass pass;
        private readonly NativeListAccess native;
        private readonly Func<UniversalCameraData, bool> readGpuOcclusion;
        private readonly MethodInfo render;
        private delegate void RenderStock(RenderGraph graph, ContextContainer frame, TextureHandle color, TextureHandle depth,
            TextureHandle mainShadows, TextureHandle additionalShadows, uint batchLayers, bool opaque);
        private readonly RenderStock renderStock;
        private readonly List<ShaderTagId> tagList;
        private readonly ShaderTagId[] ownedTags, originalTags, captureTags, retainedOnlyTags;
        private readonly FilteringSettings original, lower, upper, boundary;
        private readonly short sortingLayerValue;
        private readonly Action<PinnedStockCaptureReflectionProducer.Observation> reflectionObserved;
        private PinnedStockCaptureReflectionProducer reflectionProducer;
        private UniversalCameraData preparedCamera;
        private SortingCriteria preparedOpaqueSortFlags;
        private bool open, disposed, temporary;
        internal int CaptureQueue { get; }
        internal bool IsOpaque { get; }
        internal RenderPassEvent PreparationEvent => (RenderPassEvent)((int)(IsOpaque
            ? RenderPassEvent.BeforeRenderingOpaques : RenderPassEvent.BeforeRenderingTransparents) - 2);
        internal RenderPassEvent ContinuationEvent => IsOpaque ? RenderPassEvent.AfterRenderingOpaques : RenderPassEvent.AfterRenderingTransparents;
        internal FilteringSettings OriginalFilter => original;
        internal bool HasOpenCameraScope => open;
        private Func<DrawObjectsPass, bool> readTransparentOpaque;
        private PinnedStockCaptureReflectionProducer.OpaqueLayerQueueSorting opaqueLayerQueueSorting;
        internal void RequireOpaqueLayerQueueSorting()
        {
            if (!IsOpaque) throw new NotSupportedException("An opaque layer/queue proof cannot qualify a transparent partition.");
            Validate();
            if (opaqueLayerQueueSorting != null) return;
            if (open && preparedCamera != null)
                throw new NotSupportedException("A new opaque sorting-layer domain needs qualification before native query preparation.");
            opaqueLayerQueueSorting = PinnedStockCaptureReflectionProducer.QualifyOpaqueLayerQueueSorting(pass, native.InitLists, render);
        }
        internal void ValidatePreparedLayerQueueSorting(UniversalCameraData camera)
        {
            if (opaqueLayerQueueSorting != null) ValidateCamera(camera);
        }
        internal void RequireCommonTransparentSorting()
        {
            if (IsOpaque) throw new NotSupportedException("A transparent native sorting proof cannot qualify an opaque partition.");
            Validate();
            if (readTransparentOpaque == null)
                readTransparentOpaque = PinnedUrpContract.BindFieldGetter<DrawObjectsPass, bool>(
                    PinnedStockCaptureReflectionProducer.QualifyCommonTransparentSorting(pass, native.InitLists));
        }
        internal string DiagnosticScope => "stockPhase=" + (IsOpaque ? "opaque" : "transparent") + ", stockTags=[" + string.Join(",", originalTags.Select(tag => tag.name))
            + "], leasedTags=[" + string.Join(",", ownedTags.Select(tag => tag.name))
            + "], stockQueue=" + original.renderQueueRange.lowerBound + ".." + original.renderQueueRange.upperBound
            + ", stockLayers=" + original.layerMask + ", stockRenderingLayers=" + original.renderingLayerMask
            + ", stockSortingLayers=" + original.sortingLayerRange.lowerBound + ".." + original.sortingLayerRange.upperBound;

        internal PreviewNativeStockCapturePartition(PreviewNativeStockTagHandoff tags, int captureQueue, int sortingLayerValue,
            Action<PinnedStockCaptureReflectionProducer.Observation> reflectionObserved = null)
            : this(tags, captureQueue, sortingLayerValue, reflectionObserved, false) { }
        internal static PreviewNativeStockCapturePartition CreateWholeTransparent(PreviewNativeStockTagHandoff tags,
            Action<PinnedStockCaptureReflectionProducer.Observation> observed)
            => new PreviewNativeStockCapturePartition(tags, RenderQueueRange.transparent.lowerBound, 0, observed, true);
        internal static PreviewNativeStockCapturePartition CreateWholeRetainedColor(PreviewNativeStockTagHandoff tags, bool opaque,
            Action<PinnedStockCaptureReflectionProducer.Observation> observed = null)
        {
            if (tags == null || !tags.IsRetainedColor)
                throw new NotSupportedException("Retained color requires its exact private stock-tag owner.");
            return new PreviewNativeStockCapturePartition(tags,
                opaque ? RenderQueueRange.opaque.lowerBound : RenderQueueRange.transparent.lowerBound, 0, observed, true);
        }
        private PreviewNativeStockCapturePartition(PreviewNativeStockTagHandoff tags, int captureQueue, int sortingLayerValue,
            Action<PinnedStockCaptureReflectionProducer.Observation> reflectionObserved, bool wholeTransparent)
        {
            this.tags = tags ?? throw new ArgumentNullException(nameof(tags));
            this.reflectionObserved = reflectionObserved;
            IsOpaque = captureQueue <= RenderQueueRange.opaque.upperBound;
            pass = (DrawObjectsPass)tags.BorrowCapturePass(IsOpaque, out originalTags);
            native = ListAccess.Value;
            var type = pass.GetType();
            render = type.GetMethod("Render", Members, null, new[] { typeof(RenderGraph), typeof(ContextContainer), typeof(TextureHandle), typeof(TextureHandle),
                typeof(TextureHandle), typeof(TextureHandle), typeof(uint), typeof(bool) }, null);
            if (render == null || render.ReturnType != typeof(void))
                throw new NotSupportedException("Pinned stock capture render/camera signatures changed.");
            if (!wholeTransparent) renderStock = (RenderStock)render.CreateDelegate(typeof(RenderStock), pass);
            if (IsOpaque) readGpuOcclusion = GpuOcclusionAccess.Value;
            tagList = native.ReadTags(pass); ownedTags = tagList.ToArray();
            retainedOnlyTags = ownedTags.Skip(originalTags.Length).ToArray();
            captureTags = new[] { new ShaderTagId(PreviewNativeStockTagHandoff.CameraTag) };
            original = native.ReadFilter(pass);
            if (!wholeTransparent && (sortingLayerValue < original.sortingLayerRange.lowerBound || sortingLayerValue > original.sortingLayerRange.upperBound))
                throw new NotSupportedException("Capture sorting layer is outside the exact native stock filter.");
            this.sortingLayerValue = checked((short)sortingLayerValue);
            var range = original.renderQueueRange;
            if ((!wholeTransparent && captureQueue <= range.lowerBound) || captureQueue > range.upperBound
                || (IsOpaque ? range.upperBound > RenderQueueRange.opaque.upperBound : range.lowerBound <= RenderQueueRange.opaque.upperBound))
                throw new NotSupportedException("Capture needs a nonempty lower prefix within its exact native stock queue interval.");
            CaptureQueue = captureQueue;
            if (wholeTransparent)
            {
                lower = original; lower.layerMask = 0; upper = original; boundary = original;
            }
            else
            {
                lower = WithRange(original, range.lowerBound, captureQueue - 1);
                upper = WithRange(original, captureQueue, range.upperBound);
                boundary = WithRange(original, captureQueue, captureQueue);
            }
            Validate();
        }
        internal void RequireReflectionProducer(bool required)
        {
            Validate();
            if (required)
            {
                if (reflectionObserved == null)
                    throw new NotSupportedException("Native capture reflection requires its exact source-owner observation sink.");
                if (reflectionProducer == null) reflectionProducer = new PinnedStockCaptureReflectionProducer(pass, native.InitLists, render);
            }
            else reflectionProducer = null;
        }
        private void ValidateTemporaryLease(FilteringSettings filter, ShaderTagId[] selectedTags, RenderStateBlock state, RenderStateBlock normalized)
        {
            var currentState = native.ReadState(pass);
            if (disposed || !open || !temporary || !ReferenceEquals(native.ReadTags(pass), tagList)
                || !PreviewNativeStockTagHandoff.SameTags(tagList, selectedTags) || !SameFilter(native.ReadFilter(pass), filter)
                || !currentState.Equals(state) && !currentState.Equals(normalized))
                throw new NotSupportedException("The real stock reflection producer lost its exact temporary filter/tag/state lease.");
            tags.ValidatePartitionedCapturePass(pass, IsOpaque, selectedTags);
        }

        private static bool SameFilter(FilteringSettings left, FilteringSettings right)
            => left.Equals(right) && left.sortingLayerRange.lowerBound == right.sortingLayerRange.lowerBound
                && left.sortingLayerRange.upperBound == right.sortingLayerRange.upperBound;
        private static FilteringSettings WithRange(FilteringSettings value, int first, int last)
        { value.renderQueueRange = new RenderQueueRange { lowerBound = first, upperBound = last }; return value; }
        internal void Validate()
        {
            if (disposed) throw new ObjectDisposedException(nameof(PreviewNativeStockCapturePartition));
            tags.ValidateCapturePass(pass, IsOpaque);
            opaqueLayerQueueSorting?.ValidatePass();
            if (temporary || readTransparentOpaque != null && readTransparentOpaque(pass)
                || open && !tags.IsApplied && !tags.IsRetainedColor || !ReferenceEquals(native.ReadTags(pass), tagList)
                || !PreviewNativeStockTagHandoff.SameTags(tagList, tags.IsApplied ? ownedTags : originalTags)
                || !SameFilter(native.ReadFilter(pass), open ? lower : original))
                throw new NotSupportedException("The exact stock capture filter or tag lease changed; retire before another native list.");
        }
        internal void OpenCamera()
        {
            Validate();
            if (open) throw new InvalidOperationException("A native stock queue partition has one active camera scope.");
            if (tags.IsRetainedColor && tags.IsApplied)
                throw new NotSupportedException("Retained private color tags may only enter the temporary combined-list constructor.");
            native.WriteFilter(pass, lower); preparedCamera = null; open = true;
        }
        internal void CloseCamera()
        {
            if (disposed || !open) return;
            bool exact = !temporary && SameFilter(native.ReadFilter(pass), lower);
            if (!exact) throw new NotSupportedException("The stock camera filter changed before exact queue restoration; its open lease remains retained for retry.");
            native.WriteFilter(pass, original);
            open = false; preparedCamera = null;
            Validate();
        }
        internal struct Queries
        {
            internal RendererListHandle Captures, StockAtBoundary, FullStockErrors, LowerSortingLayers, UpperSortingLayers;
            internal bool HasLowerSortingLayers, HasUpperSortingLayers;
        }
        internal Queries PrepareQueries(RenderGraph graph, ContextContainer frameData)
        {
            Validate(); if (!open) throw new NotSupportedException("Native list queries need the exact open camera queue lease.");
            var camera = frameData.Get<UniversalCameraData>();
            ValidateCamera(camera);
            if (native.GetDebugHandler(camera) != null)
                throw new NotSupportedException("The debug renderer-list producer has no equivalent nullable capture partition.");
            var errors = PrepareLists(graph, frameData, original, ownedTags).Errors;
            var stockBoundary = boundary;
            if (opaqueLayerQueueSorting != null)
                stockBoundary.sortingLayerRange = new SortingLayerRange(sortingLayerValue, sortingLayerValue);
            var stock = PrepareLists(graph, frameData, stockBoundary, originalTags).Draw;
            var captures = PrepareLists(graph, frameData, boundary, captureTags).Draw;
            var result = new Queries { Captures = captures, StockAtBoundary = stock, FullStockErrors = errors };
            var sorting = original.sortingLayerRange;
            if (sorting.lowerBound < sortingLayerValue)
            {
                var filter = IsOpaque && opaqueLayerQueueSorting == null ? original : upper;
                filter.sortingLayerRange = new SortingLayerRange(sorting.lowerBound, checked((short)(sortingLayerValue - 1)));
                result.LowerSortingLayers = PrepareLists(graph, frameData, filter, ownedTags).Draw; result.HasLowerSortingLayers = true;
            }
            if (sorting.upperBound > sortingLayerValue)
            {
                var filter = IsOpaque && opaqueLayerQueueSorting == null ? original : lower;
                filter.sortingLayerRange = new SortingLayerRange(checked((short)(sortingLayerValue + 1)), sorting.upperBound);
                result.UpperSortingLayers = PrepareLists(graph, frameData, filter, ownedTags).Draw; result.HasUpperSortingLayers = true;
            }
            if (IsOpaque) { preparedCamera = camera; preparedOpaqueSortFlags = camera.defaultOpaqueSortFlags; }
            return result;
        }
        internal void ValidateWholeTransparentFrame(UniversalRenderingData rendering, UniversalCameraData camera)
        {
            Validate();
            if (IsOpaque || lower.layerMask != 0 || !SameFilter(upper, original) || reflectionProducer == null)
                throw new NotSupportedException("The current transparent frame has no exact native full-domain/reflection producer.");
            if (native.GetDebugHandler(camera) != null)
                throw new NotSupportedException("A debug stock list has no qualified current transparent continuation.");
            if (rendering.supportsDynamicBatching)
                throw new NotSupportedException("Current per-owner lighting buffers have no native dynamic-batch coalescing proof; the actual stock setting is retained.");
            if ((native.ReadState(pass).mask & ~RenderStateMask.Depth) != 0)
                throw new NotSupportedException("Current stock transparency has no authored/native proof for an overriding stock blend, raster or stencil state.");
            reflectionProducer.Before(pass, rendering, camera).After(pass, rendering, camera);
        }
        internal struct WholeTransparentLists
        {
            internal object CombinedData, OrdinaryData, SupplementalData;
            internal RendererListHandle Combined, Ordinary, Errors, Current, Supplemental, SupplementalErrors;
            internal bool HasSupplemental;
            internal int SupplementalGameLayers;
            internal bool HasCurrent;
            internal Exception CurrentFailure;
        }
        internal bool TryPrepareNullableTransparentSupplement(RenderGraph graph, ContextContainer frameData, int ownedGameLayers,
            out WholeTransparentLists result)
        {
            result = default;
            var camera = frameData.Get<UniversalCameraData>();
            int layers = ownedGameLayers & camera.camera.cullingMask & ~original.layerMask;
            if (layers == 0) return false;
            Validate();
            if (IsOpaque || open || !tags.IsApplied || tags.IsRetainedColor || reflectionProducer != null)
                throw new NotSupportedException("The nullable supplement needs the unpartitioned transparent stock pass and its private tag reservation.");
            if (!tags.NeedsTransparency || native.GetDebugHandler(camera) != null
                || frameData.Get<UniversalRenderingData>().supportsDynamicBatching
                || (native.ReadState(pass).mask & ~RenderStateMask.Depth) != 0)
                return false;
            PreparePrivateSupplement(graph, frameData, layers, ref result);
            return true;
        }
        private void PreparePrivateSupplement(RenderGraph graph, ContextContainer frameData, int layers,
            ref WholeTransparentLists result)
        {
            // A private-tag query must not draw the separate stock error list on these layers.
            var emptyFilter = original; emptyFilter.layerMask = 0;
            var producer = reflectionProducer; RendererListHandle emptyErrors;
            reflectionProducer = null;
            try { emptyErrors = PrepareLists(graph, frameData, emptyFilter, originalTags).Errors; }
            finally { reflectionProducer = producer; }
            var supplementalFilter = original; supplementalFilter.layerMask = layers;
            var supplemental = PrepareLists(graph, frameData, supplementalFilter, retainedOnlyTags, out var data);
            native.WriteErrors(data, emptyErrors);
            result.Supplemental = supplemental.Draw; result.SupplementalErrors = emptyErrors;
            result.SupplementalData = data; result.SupplementalGameLayers = layers; result.HasSupplemental = true;
        }
        internal void ValidateWholeRetainedFrame(UniversalRenderingData rendering, UniversalCameraData camera)
        {
            Validate();
            if (!tags.IsRetainedColor || lower.layerMask != 0 || !SameFilter(upper, original))
                throw new NotSupportedException("Retained color lost its exact camera-only full native stock domain.");
            ValidateCamera(camera);
            if (native.GetDebugHandler(camera) != null || rendering.supportsDynamicBatching)
                throw new NotSupportedException("Retained color does not admit debug replacement or native dynamic batching.");
            if ((native.ReadState(pass).mask & ~RenderStateMask.Depth) != 0)
                throw new NotSupportedException("Retained color has no source proof for an overriding stock blend, raster or stencil state.");
            if (IsOpaque && (!(camera.renderer is UniversalRenderer renderer) || renderer.depthPrimingMode != DepthPrimingMode.Disabled))
                throw new NotSupportedException("Retained opaque color requires its unprimed stock depth state.");
        }
        internal void ValidateSupplementOnlyProjection(UniversalRenderingData rendering, UniversalCameraData camera, int ownedGameLayers)
        {
            ValidateWholeRetainedFrame(rendering, camera);
            if (open || IsOpaque || (ownedGameLayers & original.layerMask) != 0)
                throw new NotSupportedException("The supplemental trail groups must stay outside the unchanged native transparent layer domain.");
        }
        internal WholeTransparentLists PrepareSupplementOnlyRetainedColor(RenderGraph graph, ContextContainer frameData, int ownedGameLayers)
        {
            var camera = frameData.Get<UniversalCameraData>();
            ValidateSupplementOnlyProjection(frameData.Get<UniversalRenderingData>(), camera, ownedGameLayers);
            var result = new WholeTransparentLists { HasCurrent = true };
            int visible = ownedGameLayers & camera.camera.cullingMask;
            if (visible != 0) PreparePrivateSupplement(graph, frameData, visible, ref result);
            return result;
        }
        internal WholeTransparentLists PrepareWholeRetainedColor(RenderGraph graph, ContextContainer frameData, bool includeOwned, int ownedGameLayers)
        {
            Validate();
            if (!tags.IsRetainedColor || !open || lower.layerMask != 0 || !SameFilter(upper, original))
                throw new NotSupportedException("Retained color has no exact open full-domain native stock filter lease.");
            var camera = frameData.Get<UniversalCameraData>();
            if (native.GetDebugHandler(camera) != null)
                throw new NotSupportedException("A newly interposed debug producer has no qualified retained stock continuation.");
            // Preserve the native ordinary domain before checking owned inputs.
            // A source-demand or private qualification failure cannot remove it.
            var producer = reflectionProducer; (RendererListHandle Draw, RendererListHandle Errors) ordinary; object ordinaryData;
            reflectionProducer = null;
            try { ordinary = PrepareLists(graph, frameData, original, originalTags, out ordinaryData); }
            finally { reflectionProducer = producer; }
            var result = new WholeTransparentLists { CombinedData = ordinaryData, OrdinaryData = ordinaryData,
                Combined = ordinary.Draw, Ordinary = ordinary.Draw, Errors = ordinary.Errors };
            if (!includeOwned) return result;
            try
            {
                ValidateWholeRetainedFrame(frameData.Get<UniversalRenderingData>(), camera);
                var combined = PrepareLists(graph, frameData, original, ownedTags, out var combinedData);
                int supplementalLayers = ownedGameLayers & camera.camera.cullingMask & ~original.layerMask;
                if (supplementalLayers != 0) PreparePrivateSupplement(graph, frameData, supplementalLayers, ref result);
                result.CombinedData = combinedData; result.Combined = combined.Draw; result.HasCurrent = true;
            }
            catch (Exception failure) { result.CurrentFailure = failure; }
            return result;
        }
        internal WholeTransparentLists PrepareWholeTransparent(RenderGraph graph, ContextContainer frameData)
        {
            Validate();
            if (IsOpaque || !open || lower.layerMask != 0 || !SameFilter(upper, original))
                throw new NotSupportedException("A complete transparent submission requires its exact no-capture full-domain lease.");
            var camera = frameData.Get<UniversalCameraData>();
            if (native.GetDebugHandler(camera) != null)
                throw new NotSupportedException("The debug renderer-list producer has no qualified transparent continuation.");
            // Build the unchanged ordinary domain first, independently of the owned
            // reflection producer. A later owned qualification failure retains this list.
            var producer = reflectionProducer; (RendererListHandle Draw, RendererListHandle Errors) ordinary; object ordinaryData;
            reflectionProducer = null;
            try { ordinary = PrepareLists(graph, frameData, original, originalTags, out ordinaryData); }
            finally { reflectionProducer = producer; }
            var result = new WholeTransparentLists { CombinedData = ordinaryData, OrdinaryData = ordinaryData,
                Combined = ordinary.Draw, Ordinary = ordinary.Draw, Errors = ordinary.Errors };
            if (producer == null) return result;
            try
            {
                var combined = PrepareLists(graph, frameData, original, ownedTags, out var combinedData);
                result.Current = PrepareLists(graph, frameData, original, native.CurrentForwardTags).Draw;
                result.CombinedData = combinedData; result.Combined = combined.Draw; result.HasCurrent = true;
            }
            catch (Exception failure) { result.CurrentFailure = failure; }
            return result;
        }
        private void ValidateCamera(UniversalCameraData camera)
        {
            if (!IsOpaque) return;
            // A repeated opaque occlusion submission also updates the depth pyramid and
            // batch masks. One lower/copy/upper continuation cannot reproduce that schedule.
            if (readGpuOcclusion(camera))
                throw new NotSupportedException("Opaque capture does not reproduce GPU-occlusion stock submissions or their depth-pyramid updates.");
            opaqueLayerQueueSorting?.Read(camera);
            if ((camera.defaultOpaqueSortFlags & SortingCriteria.RenderQueue) == 0)
                throw new NotSupportedException("Opaque capture requires the native camera's render-queue sorting criterion.");
            if (preparedCamera != null && (!ReferenceEquals(preparedCamera, camera) || preparedOpaqueSortFlags != camera.defaultOpaqueSortFlags))
                throw new NotSupportedException("The opaque capture camera or native sorting policy changed after query preparation.");
        }
        private (RendererListHandle Draw, RendererListHandle Errors) PrepareLists(RenderGraph graph, ContextContainer frameData,
            FilteringSettings filter, ShaderTagId[] selectedTags)
            => PrepareLists(graph, frameData, filter, selectedTags, out _);
        private (RendererListHandle Draw, RendererListHandle Errors) PrepareLists(RenderGraph graph, ContextContainer frameData,
            FilteringSettings filter, ShaderTagId[] selectedTags, out object nativeData)
        {
            var restoredFilter = open ? lower : original;
            var state = native.ReadState(pass);
            var normalized = state; normalized.depthState = DepthState.defaultValue; normalized.mask &= ~RenderStateMask.Depth;
            var restoredTags = tags.IsApplied ? ownedTags : originalTags;
            temporary = true;
            try
            {
                native.WriteFilter(pass, filter); tagList.Clear(); tagList.AddRange(selectedTags);
                var camera = frameData.Get<UniversalCameraData>();
                var sortObservation = opaqueLayerQueueSorting?.Observe(camera);
                var data = frameData.GetOrCreate<NativeListScratch>().Rent(native);
                native.InitializeData(pass, camera, frameData.Get<UniversalResourceData>().isActiveTargetBackBuffer, data);
                var rendering = frameData.Get<UniversalRenderingData>();
                var lights = frameData.Get<UniversalLightData>();
                if (reflectionProducer != null) ValidateTemporaryLease(filter, selectedTags, state, normalized);
                var observed = reflectionProducer?.Before(pass, rendering, camera);
                if (tags.IsRetainedColor && (ReferenceEquals(selectedTags, ownedTags) || ReferenceEquals(selectedTags, retainedOnlyTags)))
                    PinnedRetainedStockDispatch.Validate(tagList, rendering, camera, lights,
                        IsOpaque ? camera.defaultOpaqueSortFlags : SortingCriteria.CommonTransparent);
                nativeData = native.PopulateLists(pass, rendering, camera, lights, data, graph);
                sortObservation?.After(frameData.Get<UniversalCameraData>());
                if (reflectionProducer != null) ValidateTemporaryLease(filter, selectedTags, state, normalized);
                observed?.After(pass, frameData.Get<UniversalRenderingData>(), frameData.Get<UniversalCameraData>());
                if (observed.HasValue) reflectionObserved(observed.Value);
                return (native.ReadDraw(nativeData), native.ReadErrors(nativeData));
            }
            finally
            {
                bool exactTags = ReferenceEquals(native.ReadTags(pass), tagList) && PreviewNativeStockTagHandoff.SameTags(tagList, selectedTags);
                bool exactFilter = SameFilter(native.ReadFilter(pass), filter);
                var currentState = native.ReadState(pass);
                bool exactState = currentState.Equals(state) || currentState.Equals(normalized);
                if (exactFilter) native.WriteFilter(pass, restoredFilter);
                if (exactState) native.WriteState(pass, state);
                if (exactTags) { tagList.Clear(); tagList.AddRange(restoredTags); }
                temporary = false;
                if (!exactFilter || !exactTags || !exactState) throw new NotSupportedException("Stock query preparation changed state outside its exact temporary filter/tag/depth normalization lease.");
            }
        }
        internal void RecordUpper(RenderGraph graph, ContextContainer frameData)
        {
            Validate(); if (!open) throw new NotSupportedException("Upper stock submission has no exact camera queue lease.");
            var camera = frameData.Get<UniversalCameraData>(); ValidateCamera(camera);
            if (IsOpaque && !ReferenceEquals(preparedCamera, camera))
                throw new NotSupportedException("Opaque stock continuation has no matching camera query preparation.");
            var resources = frameData.Get<UniversalResourceData>();
            var state = native.ReadState(pass);
            var normalized = state; normalized.depthState = DepthState.defaultValue; normalized.mask &= ~RenderStateMask.Depth;
            temporary = true;
            try
            {
                native.WriteFilter(pass, upper);
                if (reflectionProducer != null) ValidateTemporaryLease(upper, ownedTags, state, normalized);
                var rendering = frameData.Get<UniversalRenderingData>();
                var sortObservation = opaqueLayerQueueSorting?.Observe(camera);
                var observed = reflectionProducer?.Before(pass, rendering, camera);
                renderStock(graph, frameData, resources.activeColorTexture, resources.activeDepthTexture,
                    resources.mainShadowsTexture, resources.additionalShadowsTexture, uint.MaxValue, IsOpaque);
                sortObservation?.After(frameData.Get<UniversalCameraData>());
                if (reflectionProducer != null) ValidateTemporaryLease(upper, ownedTags, state, normalized);
                observed?.After(pass, frameData.Get<UniversalRenderingData>(), frameData.Get<UniversalCameraData>());
                if (observed.HasValue) reflectionObserved(observed.Value);
            }
            finally
            {
                bool exactTags = ReferenceEquals(native.ReadTags(pass), tagList) && PreviewNativeStockTagHandoff.SameTags(tagList, ownedTags);
                bool exactFilter = SameFilter(native.ReadFilter(pass), upper);
                var currentState = native.ReadState(pass);
                bool exactState = currentState.Equals(state) || currentState.Equals(normalized);
                if (exactFilter) native.WriteFilter(pass, lower);
                if (exactState) native.WriteState(pass, state);
                temporary = false;
                if (!exactFilter || !exactTags || !exactState) throw new NotSupportedException("The upper stock pass changed its exact filter/tag/depth lease before restoration.");
            }
        }

        // Sibling lists keep distinct native pass data until their graph has executed.
        private sealed class NativeListScratch : ContextItem
        {
            private readonly List<object> items = new List<object>();
            private int used;

            internal object Rent(NativeListAccess access)
            {
                if (used == items.Count) items.Add(access.NewData());
                return items[used++];
            }

            public override void Reset()
            {
                if (used == 0) return;
                var clear = ListAccess.Value.ClearData;
                for (int index = 0; index < used; index++) clear(items[index]);
                used = 0;
            }
        }

        // Bind the pinned native methods once and build fresh graph handles per query.
        private sealed class NativeListAccess
        {
            internal readonly MethodInfo InitLists;
            internal readonly Func<DrawObjectsPass, FilteringSettings> ReadFilter;
            internal readonly Action<DrawObjectsPass, FilteringSettings> WriteFilter;
            internal readonly Func<DrawObjectsPass, RenderStateBlock> ReadState;
            internal readonly Action<DrawObjectsPass, RenderStateBlock> WriteState;
            internal readonly Func<DrawObjectsPass, List<ShaderTagId>> ReadTags;
            internal readonly Func<object, RendererListHandle> ReadDraw, ReadErrors;
            internal readonly Action<object, RendererListHandle> WriteErrors;
            internal readonly Func<UniversalCameraData, object> GetDebugHandler;
            internal readonly ShaderTagId[] CurrentForwardTags = { new ShaderTagId(PreviewCurrentUrpForwardArtifact.CameraTag) };
            internal readonly Func<object> NewData;
            internal readonly Action<object> ClearData;
            internal readonly Action<DrawObjectsPass, UniversalCameraData, bool, object> InitializeData;
            internal readonly Func<DrawObjectsPass, UniversalRenderingData, UniversalCameraData, UniversalLightData, object, RenderGraph, object> PopulateLists;

            internal NativeListAccess()
            {
                var passType = typeof(DrawObjectsPass);
                var dataType = passType.GetNestedType("PassData", BindingFlags.Public | BindingFlags.NonPublic);
                var constructor = dataType?.GetConstructor(Members, null, Type.EmptyTypes, null);
                if (constructor == null || !dataType.IsClass)
                    throw new NotSupportedException("Pinned stock capture pass-data constructor changed.");
                var dataRef = dataType.MakeByRefType();
                var initPass = passType.GetMethod("InitPassData", Members, null,
                    new[] { typeof(UniversalCameraData), dataRef, typeof(uint), typeof(bool) }, null);
                InitLists = passType.GetMethod("InitRendererLists", Members, null,
                    new[] { typeof(UniversalRenderingData), typeof(UniversalCameraData), typeof(UniversalLightData),
                        dataRef, typeof(ScriptableRenderContext), typeof(RenderGraph), typeof(bool), typeof(bool) }, null);
                if (initPass?.ReturnType != typeof(void) || InitLists?.ReturnType != typeof(void))
                    throw new NotSupportedException("Pinned stock capture list constructor signatures changed.");
                var debugHandler = typeof(ScriptableRenderPass).GetMethod("GetActiveDebugHandler",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(UniversalCameraData) }, null);
                if (debugHandler == null || !debugHandler.ReturnType.IsClass)
                    throw new NotSupportedException("Pinned stock capture debug handler signature changed.");
                GetDebugHandler = (Func<UniversalCameraData, object>)debugHandler.CreateDelegate(typeof(Func<UniversalCameraData, object>));

                var filter = RequireField<FilteringSettings>(passType, "m_FilteringSettings");
                var state = RequireField<RenderStateBlock>(passType, "m_RenderStateBlock");
                var errors = RequireField<RendererListHandle>(dataType, "objectsWithErrorRendererListHdl");
                ReadFilter = PinnedUrpContract.BindFieldGetter<DrawObjectsPass, FilteringSettings>(filter);
                WriteFilter = PinnedUrpContract.BindFieldSetter<DrawObjectsPass, FilteringSettings>(filter);
                ReadState = PinnedUrpContract.BindFieldGetter<DrawObjectsPass, RenderStateBlock>(state);
                WriteState = PinnedUrpContract.BindFieldSetter<DrawObjectsPass, RenderStateBlock>(state);
                ReadTags = PinnedUrpContract.BindFieldGetter<DrawObjectsPass, List<ShaderTagId>>(RequireField<List<ShaderTagId>>(passType, "m_ShaderTagIdList"));
                ReadDraw = PinnedUrpContract.BindFieldGetter<object, RendererListHandle>(RequireField<RendererListHandle>(dataType, "rendererListHdl"));
                ReadErrors = PinnedUrpContract.BindFieldGetter<object, RendererListHandle>(errors);
                WriteErrors = PinnedUrpContract.BindFieldSetter<object, RendererListHandle>(errors);

                var owner = Expression.Parameter(passType);
                var camera = Expression.Parameter(typeof(UniversalCameraData));
                var backBuffer = Expression.Parameter(typeof(bool));
                var data = Expression.Variable(dataType);
                var inputData = Expression.Parameter(typeof(object));
                var assignData = Expression.Assign(data, Expression.Convert(inputData, dataType));
                NewData = Expression.Lambda<Func<object>>(Expression.Convert(Expression.New(constructor), typeof(object))).Compile();
                InitializeData = Expression.Lambda<Action<DrawObjectsPass, UniversalCameraData, bool, object>>(
                    Expression.Block(new[] { data }, assignData,
                        Expression.Call(owner, initPass, camera, data, Expression.Constant(uint.MaxValue), backBuffer)),
                    owner, camera, backBuffer, inputData).Compile();

                var reset = new List<Expression> { assignData };
                foreach (var field in dataType.GetFields(Members))
                    reset.Add(Expression.Assign(Expression.Field(data, field), Expression.Default(field.FieldType)));
                reset.Add(Expression.Empty());
                ClearData = Expression.Lambda<Action<object>>(Expression.Block(new[] { data }, reset), inputData).Compile();

                var rendering = Expression.Parameter(typeof(UniversalRenderingData));
                var lights = Expression.Parameter(typeof(UniversalLightData));
                var graph = Expression.Parameter(typeof(RenderGraph));
                PopulateLists = Expression.Lambda<Func<DrawObjectsPass, UniversalRenderingData, UniversalCameraData, UniversalLightData, object, RenderGraph, object>>(
                    Expression.Block(new[] { data }, Expression.Assign(data, Expression.Convert(inputData, dataType)),
                        Expression.Call(owner, InitLists, rendering, camera, lights, data,
                            Expression.Default(typeof(ScriptableRenderContext)), graph, Expression.Constant(true), Expression.Constant(false)),
                        Expression.Convert(data, typeof(object))), owner, rendering, camera, lights, inputData, graph).Compile();
            }

            private static FieldInfo RequireField<T>(Type owner, string name)
            {
                var field = owner.GetField(name, Members);
                if (field?.FieldType != typeof(T))
                    throw new NotSupportedException("Pinned stock capture field signature changed: " + name + ".");
                return field;
            }

        }

        public void Dispose()
        {
            if (disposed) return;
            Validate();
            CloseCamera();
            disposed = true;
        }
        internal void ReleaseSupplementOnlyProjection()
        {
            if (disposed) return;
            // No filter or tags are held between supplemental queries. Their parent
            // may retire first when the scene changes. GPU resources are still fenced
            // by the feature, not by this metadata-only partition receipt.
            if (IsOpaque || !tags.IsRetainedColor || open || temporary || tags.IsApplied || reflectionProducer != null)
                throw new NotSupportedException("A supplemental projection still owns an active native filter, tag or reflection scope.");
            disposed = true;
        }
    }
}
