using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Positive queue witness around the pinned native DrawObjectsPass. Only our
    // continuation is moved ahead of same-event peers; foreign order is retained.
    internal sealed class PinnedRetainedStockScheduling
    {
        internal const RenderPassEvent OpaqueInput = (RenderPassEvent)249;
        internal const RenderPassEvent TransparentInput = (RenderPassEvent)499;
        private static readonly PropertyInfo QueueProperty = typeof(ScriptableRenderer).GetProperty("activeRenderPassQueue",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private struct PassState
        {
            internal ScriptableRenderPass Pass;
            internal RenderPassEvent Event;
            internal ScriptableRenderPassInput Input;
            internal int Order;
        }
        // Mono's IComparer overload wraps Compare in a fresh delegate on every sort.
        private static readonly Comparison<PassState> PassOrder = static (a, b) =>
        {
            int order = ((int)a.Event).CompareTo((int)b.Event);
            return order != 0 ? order : a.Order.CompareTo(b.Order);
        };
        private struct FeatureState { internal ScriptableRendererFeature Feature; internal bool Active; }
        private readonly List<PassState> passes = new List<PassState>();
        private readonly List<FeatureState> features = new List<FeatureState>();
        private List<ScriptableRenderPass> queue;
        private UniversalRenderer renderer;
        private ScriptableRenderPass motion;
        private RenderPassEvent motionEvent;
        private long generation;
        private int frame = -1;

        internal void Capture(UniversalRenderer actual, LegacyCameraSetRendererFeature feature, long generation,
            ScriptableRenderPass opaqueContinuation, ScriptableRenderPass transparentContinuation)
        {
            PinnedCurrentTransparentStockExecution.RequireAvailable();
            if (QueueProperty?.PropertyType != typeof(List<ScriptableRenderPass>))
                throw new NotSupportedException("The actual retained stock queue signature changed.");
            var actualFeatures = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(actual);
            bool found = false;
            foreach (var candidate in actualFeatures)
            {
                if (ReferenceEquals(candidate, feature)) { found = true; continue; }
                // All admitted camera-set routes have already enqueued through
                // this dispatcher. A later active feature can still change inputs.
                if (found && candidate && candidate.isActive)
                    throw new NotSupportedException("Retained stock needs the final contributing feature before native input-summary preparation.");
            }
            if (!found) throw new NotSupportedException("The retained stock feature lost its actual renderer-list owner.");
            renderer = actual; queue = (List<ScriptableRenderPass>)QueueProperty.GetValue(actual, null);
            if (queue == null) throw new NotSupportedException("The actual retained stock queue is unavailable.");
            if (opaqueContinuation != null) Prioritize(opaqueContinuation);
            if (transparentContinuation != null) Prioritize(transparentContinuation);
            passes.Clear();
            for (int index = 0; index < queue.Count; index++)
                passes.Add(new PassState { Pass = queue[index], Event = queue[index].renderPassEvent, Input = queue[index].input, Order = index });
            passes.Sort(PassOrder);
            features.Clear();
            foreach (var candidate in actualFeatures) features.Add(new FeatureState { Feature = candidate, Active = candidate && candidate.isActive });
            motion = PinnedCurrentTransparentStockScheduling.ReadMotionPass(actual); motionEvent = motion.renderPassEvent;
            this.generation = generation; frame = Time.frameCount;
        }

        private void Prioritize(ScriptableRenderPass continuation)
        {
            int position = -1;
            for (int index = 0; index < queue.Count; index++)
                if (ReferenceEquals(queue[index], continuation))
                {
                    if (position >= 0) throw new NotSupportedException("Retained stock has no unique owned continuation.");
                    position = index;
                }
            if (position < 0) throw new NotSupportedException("Retained stock has no unique owned continuation.");

            queue.RemoveAt(position);
            int first = 0;
            while (first < queue.Count && queue[first].renderPassEvent != continuation.renderPassEvent) first++;
            queue.Insert(first, continuation);
        }

        internal void Validate(long expectedGeneration, bool transparent, ScriptableRenderPass input, ScriptableRenderPass continuation)
        {
            if (frame != Time.frameCount || generation != expectedGeneration || renderer == null
                || !ReferenceEquals(QueueProperty.GetValue(renderer, null), queue) || queue.Count != passes.Count)
                throw new NotSupportedException("Retained stock lost its actual same-camera queue generation.");
            var actualFeatures = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(renderer);
            if (actualFeatures.Count != features.Count) throw new NotSupportedException("The renderer feature set changed after input-summary preparation.");
            for (int index = 0; index < features.Count; index++)
                if (!ReferenceEquals(features[index].Feature, actualFeatures[index])
                    || features[index].Active != (actualFeatures[index] && actualFeatures[index].isActive))
                    throw new NotSupportedException("A renderer feature changed after retained stock input-summary preparation.");
            for (int index = 0; index < passes.Count; index++)
                if (!ReferenceEquals(queue[index], passes[index].Pass) || queue[index].renderPassEvent != passes[index].Event
                    || queue[index].input != passes[index].Input)
                    throw new NotSupportedException("A native custom-pass identity/event/input changed after retained stock preparation.");
            if (!ReferenceEquals(PinnedCurrentTransparentStockScheduling.ReadMotionPass(renderer), motion) || motion.renderPassEvent != motionEvent)
                throw new NotSupportedException("The actual native motion scheduling owner changed.");

            int before = transparent ? 450 : 210, after = transparent ? 500 : 300;
            var expectedInput = transparent ? TransparentInput : OpaqueInput;
            if (input.renderPassEvent != expectedInput || (int)continuation.renderPassEvent != after)
                throw new NotSupportedException("Retained stock lost its exact pre-native input/post-native continuation events.");
            ScriptableRenderPass lastInput = null, firstAfter = null;
            RenderPassEvent earliestDepth = RenderPassEvent.BeforeRenderingPostProcessing;
            foreach (var pass in queue)
            {
                int evt = (int)pass.renderPassEvent;
                if (evt >= before && evt < after) lastInput = pass;
                if (firstAfter == null && evt >= after) firstAfter = pass;
                if ((pass.input & ScriptableRenderPassInput.Depth) != 0 && pass.renderPassEvent < earliestDepth)
                    earliestDepth = pass.renderPassEvent;
                if (!transparent && evt >= 250 && evt < 300)
                    throw new NotSupportedException("An additional pre-opaque/custom color event has no retained stock ordering proof.");
            }
            if (!ReferenceEquals(lastInput, input) || !ReferenceEquals(firstAfter, continuation))
                throw new NotSupportedException("Retained inputs must be last before native stock and their continuation first afterward.");
            // OnMainRendering uses the same depth/motion splitter at native300
            // and native500. A boundary reader may run the copy before our list.
            if ((int)earliestDepth == after || (int)earliestDepth > after && (int)motionEvent == after)
                throw new NotSupportedException("A native depth/motion copy can interpose before the retained stock continuation.");
        }
    }
}
