using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        private PreviewNativeStockTagHandoff currentStockTags;
        private PreviewNativeStockCapturePartition currentStockPartition;
        private PinnedStockCaptureReflectionProducer.Observation? currentStockProducer;
        private int currentStockManualFrame = -1, currentStockSubmissionFrame = -1, currentStockSubmissions, currentStockFallbacks;
        private string currentStockError;
        private int currentStockHoldFrame = -1;
        private bool currentStockRequiresReflectionInputs;
        internal bool CurrentStockRequiresReflectionInputs => currentStockRequiresReflectionInputs;
        internal bool CurrentStockHeldThisFrame => currentStockHoldFrame == Time.frameCount;
        private readonly Dictionary<PreviewMonoShaderRegistration, PreviewMonoShaderRegistration.Draw[]> currentStockOwners
            = new Dictionary<PreviewMonoShaderRegistration, PreviewMonoShaderRegistration.Draw[]>();
        private CurrentStockQueueSource currentStockQueueSource;
        private CurrentStockClosureScratch currentStockClosureScratch;

        private sealed class CurrentStockClosureScratch
        {
            internal readonly Dictionary<(Renderer Renderer, int Slot), Material> Owners = new Dictionary<(Renderer, int), Material>();
            internal readonly List<Material> Materials = new List<Material>();
        }

        private sealed class CurrentStockQueueSource
        {
            internal int Frame;
            internal long Generation;
            internal readonly List<PassState> Passes = new List<PassState>();
            internal readonly List<FeatureState> Features = new List<FeatureState>();
            internal List<ScriptableRenderPass> NativeQueue;
            internal ScriptableRenderPass Motion, Preparation;
            internal RenderPassEvent MotionEvent;

            internal static readonly Func<ScriptableRenderer, List<ScriptableRenderPass>> ReadNativeQueue = BindNativeQueue();

            private static Func<ScriptableRenderer, List<ScriptableRenderPass>> BindNativeQueue()
            {
                var property = typeof(ScriptableRenderer).GetProperty("activeRenderPassQueue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var getter = property?.GetGetMethod(true);
                return getter == null || getter.ReturnType != typeof(List<ScriptableRenderPass>) ? null
                    : (Func<ScriptableRenderer, List<ScriptableRenderPass>>)getter.CreateDelegate(typeof(Func<ScriptableRenderer, List<ScriptableRenderPass>>));
            }
        }
        private struct PassState
        {
            internal ScriptableRenderPass Pass;
            internal RenderPassEvent Event;
            internal ScriptableRenderPassInput Input;
            internal int Order;
        }
        private struct FeatureState { internal ScriptableRendererFeature Feature; internal bool Active; }
        private static readonly Comparison<PassState> CurrentStockPassOrder = static (left, right) =>
        {
            int order = ((int)left.Event).CompareTo((int)right.Event);
            return order != 0 ? order : left.Order.CompareTo(right.Order);
        };
        private List<ScriptableRenderPass> CurrentStockNativeQueue()
            => CurrentStockQueueSource.ReadNativeQueue?.Invoke(renderer)
                ?? throw new NotSupportedException("The actual native custom-pass queue is unavailable.");
        internal void CaptureCurrentStockQueueBeforeNativeInputs(ScriptableRenderPass preparation, ScriptableRenderPass continuation)
        {
            if (!HasCurrentTransparentStock) return;
            PinnedCurrentTransparentStockScheduling.RequireAvailable();
            // Attached last and still last-active: all feature enqueue/configuration
            // precedes this snapshot, and native GetRenderPassInputs runs afterward.
            ScriptableRendererFeature lastActive = null;
            for (int index = features.Count - 1; index >= 0; index--)
            {
                var candidate = features[index];
                if (candidate && candidate.isActive) { lastActive = candidate; break; }
            }
            if (!ReferenceEquals(lastActive, feature))
                throw new NotSupportedException("Current transparent stock requires the final active feature's complete pre-input-summary queue snapshot.");
            if (preparation == null || preparation.renderPassEvent != PinnedCurrentTransparentStockScheduling.PreparationEvent)
                throw new NotSupportedException("Current stock preparation lost its final pre-native event owner.");
            var queue = CurrentStockNativeQueue(); PrioritizeStockContinuation(queue, continuation);
            var motion = PinnedCurrentTransparentStockScheduling.ReadMotionPass(renderer);
            // Reject a malformed entry before replacing the last complete receipt.
            foreach (var pass in queue)
                if (pass == null) throw new NullReferenceException();
            var source = currentStockQueueSource ?? new CurrentStockQueueSource();
            source.Passes.Clear();
            for (int index = 0; index < queue.Count; index++)
            {
                var pass = queue[index];
                source.Passes.Add(new PassState { Pass = pass, Event = pass.renderPassEvent, Input = pass.input, Order = index });
            }
            source.Passes.Sort(CurrentStockPassOrder);
            source.Features.Clear();
            foreach (var candidate in features) source.Features.Add(new FeatureState { Feature = candidate, Active = candidate && candidate.isActive });
            source.NativeQueue = queue; source.Motion = motion; source.MotionEvent = motion.renderPassEvent;
            source.Preparation = preparation; source.Frame = Time.frameCount; source.Generation = generation;
            currentStockQueueSource = source;
        }
        private static void PrioritizeStockContinuation(List<ScriptableRenderPass> queue, ScriptableRenderPass continuation)
        {
            int position = -1;
            if (continuation != null && continuation.renderPassEvent == RenderPassEvent.AfterRenderingTransparents)
                for (int index = 0; index < queue.Count; index++)
                    if (ReferenceEquals(queue[index], continuation))
                    {
                        if (position >= 0) throw new NotSupportedException("The owned stock continuation has no unique custom500 queue entry.");
                        position = index;
                    }
            if (position < 0)
                throw new NotSupportedException("The owned stock continuation has no unique custom500 queue entry.");
            // Only this owned callback moves. Native stable sort preserves every
            // foreign pass's identity, event and relative order around it.
            queue.RemoveAt(position);
            int first = 0;
            while (first < queue.Count && queue[first].renderPassEvent != RenderPassEvent.AfterRenderingTransparents) first++;
            queue.Insert(first, continuation);
        }
        private CurrentStockQueueSource ValidateCurrentStockQueueSource(List<ScriptableRenderPass> queue)
        {
            var source = currentStockQueueSource;
            if (source == null || source.Frame != Time.frameCount || source.Generation != generation || !ReferenceEquals(source.NativeQueue, queue)
                || features.Count != source.Features.Count || queue.Count != source.Passes.Count)
                throw new NotSupportedException("Current transparency lost its complete pre-native-input-summary queue receipt.");
            for (int index = 0; index < features.Count; index++)
            {
                var candidate = features[index]; var expected = source.Features[index];
                if (!ReferenceEquals(candidate, expected.Feature) || (candidate && candidate.isActive) != expected.Active)
                    throw new NotSupportedException("A renderer feature changed after the native-input-summary queue snapshot.");
            }
            for (int index = 0; index < queue.Count; index++)
            {
                var pass = queue[index]; var expected = source.Passes[index];
                if (!ReferenceEquals(pass, expected.Pass) || pass.renderPassEvent != expected.Event || pass.input != expected.Input)
                    throw new NotSupportedException("A pass identity, event or input changed after native input-summary preparation.");
            }
            var motion = PinnedCurrentTransparentStockScheduling.ReadMotionPass(renderer);
            if (!ReferenceEquals(motion, source.Motion) || motion.renderPassEvent != source.MotionEvent)
                throw new NotSupportedException("The native motion-vector producer changed after input-summary preparation.");
            return source;
        }
        private static bool IsCurrentTransparentStock(PreviewMonoShaderRegistration.Draw draw)
            => draw.Bindings?.Contract.CurrentUrpForward?.UsesTransparentStock == true;
        internal bool HasCurrentTransparentStock => currentStockPartition != null;
        internal PreviewNativeStockCapturePartition CurrentTransparentStockPartition => currentStockPartition;
        private void EnsureCurrentTransparentStock(PreviewMonoShaderRegistration pending)
        {
            var draws = pending.Draws.Where(IsCurrentTransparentStock).ToArray();
            if (draws.Length == 0) { if (HasCurrentTransparentStock) RequireCurrentStockComposition(pending); return; }
            if (!pending.IsSharedCurrentForward || pending.Draws.Any(draw => draw.NativeNullableStatic)
                || HasNullableStockOwners || nullableCapturePartition != null)
                throw new NotSupportedException("Transparent current stock requires its shared owned-root service and an exclusive no-capture stock lease.");
            RequireCurrentStockComposition(pending);
            if (currentStockTags == null)
            {
                var tags = new PreviewNativeStockTagHandoff((UniversalRenderer)renderer, currentTransparent: true);
                try
                {
                    tags.Apply(); currentStockTags = tags;
                    currentStockPartition = PreviewNativeStockCapturePartition.CreateWholeTransparent(tags, observation => currentStockProducer = observation);
                    PinnedCurrentTransparentStockExecution.RequireAvailable(); tags.Unapply();
                }
                catch { currentStockPartition?.Dispose(); currentStockPartition = null; currentStockTags = null; tags.Dispose(); throw; }
            }
            currentStockOwners.Add(pending, draws);
            currentStockRequiresReflectionInputs |= draws.Any(draw => draw.Bindings.Contract.CurrentUrpForward.RequiresReflectionInputs);
            currentStockPartition.RequireReflectionProducer(currentStockRequiresReflectionInputs);
            currentStockPartition.Validate();
        }
        private void ReleaseUnusedCurrentTransparentStock()
        {
            if (currentStockPartition == null && currentStockTags == null && currentStockOwners.Count == 0) return;
            List<PreviewMonoShaderRegistration> released = null;
            foreach (var owner in currentStockOwners.Keys)
                if (!registrations.Contains(owner)) (released ??= new List<PreviewMonoShaderRegistration>()).Add(owner);
            if (released != null)
                foreach (var owner in released) currentStockOwners.Remove(owner);
            bool requiresReflection = false;
            foreach (var ownedDraws in currentStockOwners.Values)
            {
                if (!Array.Exists(ownedDraws, static draw => draw.Bindings.Contract.CurrentUrpForward.RequiresReflectionInputs)) continue;
                requiresReflection = true; break;
            }
            currentStockRequiresReflectionInputs = requiresReflection;
            currentStockPartition?.RequireReflectionProducer(currentStockRequiresReflectionInputs);
            if (currentStockOwners.Count == 0) ReleaseCurrentTransparentStock();
        }
        private void ReleaseCurrentTransparentStock()
        {
            currentStockPartition?.CloseCamera(); currentStockTags?.Unapply();
            currentStockPartition?.Dispose(); currentStockPartition = null;
            currentStockTags?.Dispose(); currentStockTags = null; currentStockProducer = null; currentStockQueueSource = null;
            currentStockClosureScratch = null;
            // Registered owners survive a partition recovery; their prepared input demand survives with them.
        }
        internal void OpenCurrentStockCamera()
        {
            currentStockTags.Apply();
            try { currentStockPartition.OpenCamera(); }
            catch { currentStockTags.Unapply(); throw; }
        }
        private void CloseCurrentStockCamera()
        {
            currentStockPartition?.CloseCamera(); currentStockTags?.Unapply();
        }
        private void RequireCurrentStockComposition(PreviewMonoShaderRegistration pending = null)
        {
            foreach (var candidate in features)
                if (candidate is LegacyShaderRendererFeature legacy) legacy.RequireNoManualTransparentForStock(camera);
            foreach (var candidate in features)
                if (candidate is PreviewMonoShaderRendererFeature preview) preview.RequireNoManualTransparentForStock(camera);
            if (HasManualTransparentForStock(camera, pending))
                throw new NotSupportedException("A manual transparent camera role has no joint ordering proof with current stock transparency.");
            if (HasNullableStockOwners || pending?.ActiveDraws?.Exists(static draw => draw.NativeNullableStatic) == true)
                throw new NotSupportedException("Nullable native stock owners require a distinct joint filter/continuation proof.");
        }
        internal void RequireNoManualTransparentForStock(Camera target)
        {
            if (camera != target) return;
            if (HasManualTransparentForStock(target))
                throw new NotSupportedException("Another controlled manual transparent role has no joint native stock ordering proof.");
        }
        private bool HasManualTransparentForStock(Camera target, PreviewMonoShaderRegistration pending = null)
        {
            foreach (var registration in registrations)
                if (VisibleManualTransparentDraw(registration.ActiveDraws, target)) return true;
            return VisibleManualTransparentDraw(pending?.ActiveDraws, target);
        }
        private static bool VisibleManualTransparentDraw(List<PreviewMonoShaderRegistration.Draw> draws, Camera target)
        {
            if (draws == null) return false;
            int opaqueUpperBound = RenderQueueRange.opaque.upperBound;
            foreach (var draw in draws)
            {
                if (IsCurrentTransparentStock(draw) || draw.NativeNullableStatic) continue;
                var material = draw.Source;
                if (material && material.renderQueue > opaqueUpperBound && draw.Visible(target)) return true;
            }
            return false;
        }
        private bool TryHoldCurrentStockRegistration(PreviewMonoShaderRegistration registration, NotSupportedException failure)
        {
            if (!currentStockOwners.TryGetValue(registration, out var owned) || owned.Length == 0) return false;
            HoldCurrentStock(failure, owned[0].Bindings); return true;
        }
        private void ValidateCurrentStockClosure()
        {
            if (currentStockPartition == null) return;
            currentStockPartition.Validate(); RequireCurrentStockComposition();
            // This scratch is used only while inspecting live owners and is never attached to a graph.
            var scratch = currentStockClosureScratch ?? new CurrentStockClosureScratch();
            currentStockClosureScratch = null;
            try
            {
                foreach (var ownedDraws in currentStockOwners.Values)
                {
                    foreach (var draw in ownedDraws)
                    {
                        var renderer = draw.Bindings.NativeReflectionInputs.Renderer;
                        if (!renderer) continue;
                        var publication = draw.State.CurrentPublication;
                        int slot = publication == null ? 0 : draw.Slot;
                        if (publication != null)
                        {
                            if (renderer != publication.Renderer || !publication.Slots.TryGetValue(slot, out var published)
                                || published.Copy != draw.Material) throw new NotSupportedException("The current stock draw lost its exact original skinned slot.");
                        }
                        else
                        {
                            if (!(renderer is MeshRenderer)) throw new NotSupportedException("Static current stock requires its exact singleton companion.");
                            renderer.GetSharedMaterials(scratch.Materials);
                            if (scratch.Materials.Count != 1) throw new NotSupportedException("Static current stock requires its exact singleton companion.");
                        }
                        var key = (renderer, slot);
                        if (scratch.Owners.ContainsKey(key)) throw new NotSupportedException("An original current stock slot has multiple owners.");
                        scratch.Owners.Add(key, draw.Material);
                    }
                }
                var lightMode = new ShaderTagId("LightMode");
                var currentTag = new ShaderTagId(PreviewCurrentUrpForwardArtifact.CameraTag);
                int opaqueUpperBound = RenderQueueRange.opaque.upperBound;
                foreach (Renderer candidate in Resources.FindObjectsOfTypeAll(typeof(Renderer)))
                {
                    if (!candidate || !candidate.gameObject.scene.IsValid() || !candidate.enabled || !candidate.gameObject.activeInHierarchy || candidate.forceRenderingOff) continue;
                    candidate.GetSharedMaterials(scratch.Materials);
                    for (int slot = 0; slot < scratch.Materials.Count; slot++)
                    {
                        var material = scratch.Materials[slot];
                        if (!material || material.renderQueue <= opaqueUpperBound) continue;
                        var shader = material.shader;
                        if (!shader) continue;
                        int count = shader.passCount;
                        for (int pass = 0; pass < count; pass++)
                        {
                            if (shader.FindPassTagValue(pass, lightMode) != currentTag) continue;
                            if (!scratch.Owners.TryGetValue((candidate, slot), out var exact) || material != exact)
                                throw new NotSupportedException("The transparent current tag has an uncontrolled native Renderer/Material consumer.");
                            break;
                        }
                    }
                }
            }
            finally
            {
                scratch.Owners.Clear(); scratch.Materials.Clear();
                if (currentStockPartition != null) currentStockClosureScratch = scratch;
            }
        }
        internal void PrepareCurrentStockInputs(UniversalCameraData data, List<PreviewMonoShaderRegistration.Draw> result)
        {
            ValidateCurrentStockClosure();
            if (!currentStockTags.ValidateActiveTransparentConsumer())
                throw new NotSupportedException("The actual native pipeline has disabled its transparent stock consumer.");
            var target = data.camera;
            foreach (var registration in registrations)
            {
                var active = registration.ActiveDraws;
                if (active == null) continue;
                foreach (var draw in active)
                    if (IsCurrentTransparentStock(draw) && draw.Visible(target)) result.Add(draw);
            }
        }
        internal void ValidateCurrentStockQueue(ScriptableRenderPass continuation, List<ScriptableRenderPass> witness, bool capture = false)
        {
            var queue = CurrentStockNativeQueue(); var source = ValidateCurrentStockQueueSource(queue);
            int index = -1, firstRelevant = queue.Count, firstPostNative = -1;
            ScriptableRenderPass lastPreNative = null;
            var earliestDepth = RenderPassEvent.BeforeRenderingPostProcessing;
            for (int ordinal = 0; ordinal < queue.Count; ordinal++)
            {
                var pass = queue[ordinal]; var evt = pass.renderPassEvent;
                if (index < 0 && ReferenceEquals(pass, continuation)) index = ordinal;
                if (evt >= RenderPassEvent.BeforeRenderingTransparents)
                {
                    if (firstRelevant == queue.Count) firstRelevant = ordinal;
                    if (evt < RenderPassEvent.AfterRenderingTransparents) lastPreNative = pass;
                    else if (firstPostNative < 0) firstPostNative = ordinal;
                }
                if ((pass.input & ScriptableRenderPassInput.Depth) != 0 && evt < earliestDepth) earliestDepth = evt;
            }
            if (continuation.renderPassEvent != RenderPassEvent.AfterRenderingTransparents || index < 0)
                throw new NotSupportedException("The exact stock transparent continuation has no active custom-pass owner.");
            var preparation = source.Preparation;
            if (preparation.renderPassEvent != PinnedCurrentTransparentStockScheduling.PreparationEvent
                || !ReferenceEquals(lastPreNative, preparation) || firstPostNative != index)
                throw new NotSupportedException("Current inputs must be the final pre-native pass and continuation the first post-native pass."
                    + " PreparationIndex=" + queue.IndexOf(preparation) + "; continuationIndex=" + index
                    + "; phaseQueue=[" + string.Join(",", queue.Select((pass, ordinal) => new { pass, ordinal })
                        .Where(item => item.pass.renderPassEvent >= RenderPassEvent.BeforeRenderingTransparents)
                        .Select(item => item.ordinal + ":" + item.pass.GetType().FullName + "@" + (int)item.pass.renderPassEvent)) + "].");
            // Native GetRenderPassInputs minimizes Depth-only events. Engine motion
            // demand can also minimize against the native motion pass, even without
            // an explicit Motion input. An already earlier Depth event is sufficient
            // to put any copy before native transparency, for either motion state.
            if (earliestDepth == RenderPassEvent.AfterRenderingTransparents
                || earliestDepth > RenderPassEvent.AfterRenderingTransparents
                    && source.MotionEvent == RenderPassEvent.AfterRenderingTransparents)
                throw new NotSupportedException("The native depth/motion copy can interpose before the transparent continuation.");
            if (witness == null) return;
            if (capture)
            {
                witness.Clear();
                for (int ordinal = firstRelevant; ordinal < queue.Count; ordinal++) witness.Add(queue[ordinal]);
                return;
            }
            if (queue.Count - firstRelevant != witness.Count)
                throw new NotSupportedException("The stock transparent custom-pass queue changed after its early preparation witness.");
            for (int ordinal = 0; ordinal < witness.Count; ordinal++)
                if (!ReferenceEquals(queue[firstRelevant + ordinal], witness[ordinal]))
                    throw new NotSupportedException("The stock transparent custom-pass queue changed after its early preparation witness.");
        }
        internal void HoldCurrentStock(Exception failure, PreviewMonoBindings affected = null)
        {
            currentStockError = failure.Message; currentStockHoldFrame = Time.frameCount;
            foreach (var pair in currentStockOwners)
            {
                if (affected != null && !pair.Value.Any(draw => draw.Bindings == affected)) continue;
                if (!pair.Key.IsQuarantinedSharedCurrentForward) pair.Key.QuarantineSharedCurrentForward(failure);
                foreach (var draw in pair.Value)
                    if (draw.Bindings?.NativeReflectionInputs?.Renderer) draw.Bindings.NativeReflectionInputs.Renderer.forceRenderingOff = true;
            }
        }
        internal void CancelCurrentStockBeforeNativeList(Exception failure)
        {
            // This is called only by the final pre-native RecordRenderGraph preparation, before
            // the original native 450 list is constructed. Its ordinary tags/filter
            // are restored synchronously; owned helpers remain quarantined.
            HoldCurrentStock(failure); ReleaseCurrentTransparentStock();
        }
        internal void CurrentStockExecuted(bool includedCurrent, bool currentListPopulated)
        {
            currentStockSubmissionFrame = Time.frameCount;
            if (includedCurrent) { currentStockSubmissions++; currentStockError = null; }
            else currentStockFallbacks++;
            if (currentStockManualFrame != Time.frameCount || lastOpaqueFrame != Time.frameCount)
                throw new NotSupportedException("Stock transparent completion has no matching ordinary camera phases.");
            lastFrame = lastCompletedSchedulingFrame = Time.frameCount; frames++; error = null;
            foreach (var registration in registrations)
            {
                if (!includedCurrent && currentStockOwners.ContainsKey(registration))
                    registration.Suspend("Ordinary stock transparents submitted; this owned current role awaits a complete input/submission receipt.");
                else registration.FrameExecuted();
            }
            currentStockListPopulated = currentListPopulated;
        }
        private bool currentStockListPopulated;
        internal IReadOnlyDictionary<string, object> CurrentStockDiagnostics() => new Dictionary<string, object> {
            ["PreNativeInputQueueSnapshotFrame"] = currentStockQueueSource?.Frame,
            ["ActualSchedulingMethodsPinned"] = HasCurrentTransparentStock,
            ["Active"] = HasCurrentTransparentStock, ["CameraTagPublished"] = currentStockTags?.IsApplied == true,
            ["LastNativeSubmissionFrame"] = currentStockSubmissionFrame,
            ["CombinedNativeSubmissions"] = currentStockSubmissions, ["OrdinaryFallbackSubmissions"] = currentStockFallbacks,
            ["CurrentTagListPopulated"] = currentStockListPopulated, ["LastError"] = currentStockError,
            ["NativeReflectionProducer"] = currentStockProducer?.Diagnostics(), ["GpuPixelsObserved"] = false,
            ["CaptureResourceCreated"] = false, ["WholeReportAdmission"] = false };
    }
}
