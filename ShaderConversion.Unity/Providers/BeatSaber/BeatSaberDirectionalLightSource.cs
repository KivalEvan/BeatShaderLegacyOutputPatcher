using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Verifies the pinned Beat Saber HMRendering directional-light publication without replacing its values.</summary>
    /// <remarks>Create, observe, validate and dispose on Unity's main thread. The consumer must observe the exact method
    /// returned by <see cref="CameraCallback"/>: call BeginCallback before the original, CompleteCallback from its postfix
    /// with the actual original-run flag, and EndCallback from its finalizer with the original exception. Do not simulate
    /// successful callbacks. This class installs no hooks and needs no Harmony dependency. Keep both the observer subscription
    /// and this borrowed verifier alive until every consuming registration has drained. It neither owns the producer nor
    /// creates lights, values, native buffers, rendering admission or a GPU-delivery certificate. Select this source only after
    /// the consumer's compiled-read and native-binding proof identifies the exact game-global fields. It does not supply
    /// Unity/BiRP lighting, SH, reflection, shadow or fade inputs; mixed consumers retain those separate obligations.
    /// Asset names and enabled keywords alone do not qualify a producer.</remarks>
    public sealed class BeatSaberDirectionalLightSource : IXrNativeGlobalArrayResources, IDisposable
    {
        private const string Directions = "_DirectionalLightDirections", Colors = "_DirectionalLightColors", Radii = "_DirectionalLightRadii";
        private readonly List<float> radii = new List<float>(5);
        private readonly float[] publishedRadii = new float[5];
        private readonly int radiiId = Shader.PropertyToID(Radii);
        private bool radiiRequested, radiiReady;
        // Immutable requirements can outlive a root. Do not hold unloaded bundles through the provider.
        private sealed class Layout { internal bool ReadsRadii; }
        private readonly ConditionalWeakTable<ShaderRuntimeRequirement, Layout> layouts = new ConditionalWeakTable<ShaderRuntimeRequirement, Layout>();
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private readonly List<Vector4> directions = new List<Vector4>(5), colors = new List<Vector4>(5);
        private readonly Vector4[] publishedDirections = new Vector4[5], publishedColors = new Vector4[5];
        private readonly int directionsId = Shader.PropertyToID(Directions), colorsId = Shader.PropertyToID(Colors);
        private Type producerType;
        private Func<object, int> readRefreshFrame;
        private FieldInfo producerDirections, producerColors, producerRadii;
        private MethodInfo callback;
        private Behaviour publisher;
        private Camera observedCamera;
        private int publicationFrame = -1, cameraFrame = -1;
        private CallbackObservation inFlight;
        private CallbackObservation outerInvocation;
        private string failure = "No completed original game light publication has been observed.";
        private long publications, completedCallbacks, sharedCameraCallbacks, skippedOriginalCallbacks;
        private bool disposed;

        /// <summary>Creates a verifier and subscribes to context retirement. No producer callback is installed.</summary>
        public BeatSaberDirectionalLightSource() { RenderPipelineManager.endContextRendering += EndContext; }

        /// <summary>Gets the exact supported original producer method for the consumer's callback subscription.</summary>
        /// <exception cref="NotSupportedException">The installed producer module, fields or method do not match.</exception>
        /// <exception cref="ObjectDisposedException">The verifier has retired.</exception>
        public MethodInfo CameraCallback
        {
            get
            {
                CheckThread(); ThrowIfDisposed();
                if (!ResolveProducer(out var reason)) throw new NotSupportedException(reason);
                return callback;
            }
        }

        /// <summary>Opaque per-invocation state; pass only to the verifier that created it.</summary>
        public sealed class CallbackObservation
        {
            internal BeatSaberDirectionalLightSource Owner;
            internal CallbackObservation Previous;
            internal Behaviour Producer;
            internal Camera Camera;
            internal int Frame, PreviousRefreshFrame;
            internal bool PostfixObserved, Ended, Retired;
            internal long Generation;
            internal CallbackObservation() { }
        }

        /// <summary>Pass this value from the camera prefix to its matching postfix and finalizer.</summary>
        /// <remarks>Expired or context-retired invocations cannot authorize a later callback.</remarks>
        public readonly struct CallbackInvocation
        {
            private readonly CallbackObservation observation;
            private readonly long generation;

            internal CallbackInvocation(CallbackObservation observation)
            {
                this.observation = observation;
                generation = observation.Generation;
            }

            internal CallbackObservation Current => observation != null && generation == observation.Generation
                && !observation.Retired && !observation.Ended ? observation : null;
        }

        /// <summary>Begins a value-based observation of the exact original producer and camera.</summary>
        /// <remarks>Use this in a per-camera prefix with CompleteInvocation and EndInvocation.
        /// The outer callback reuses one record. Nested and reference-based observations stay independent.</remarks>
        public CallbackInvocation BeginInvocation(object producer, Camera camera)
            => new CallbackInvocation(BeginObservation(producer, camera, true));

        /// <summary>Reports the actual original-run flag from the matching postfix.</summary>
        public void CompleteInvocation(CallbackInvocation invocation, bool originalRan)
        {
            var state = invocation.Current;
            if (state != null) CompleteCallback(state, originalRan);
        }

        /// <summary>Finishes the invocation without consuming or replacing the original exception.</summary>
        public void EndInvocation(CallbackInvocation invocation, Exception originalException)
        {
            EndCallback(invocation.Current, originalException);
        }

        /// <summary>Records entry to the subscribed original callback, before it changes its frame or arrays.</summary>
        /// <param name="producer">The actual original callback instance.</param>
        /// <param name="camera">Its actual camera argument.</param>
        /// <returns>Invocation state for the matching postfix and finalizer.</returns>
        /// <exception cref="NotSupportedException">The authentic producer is unavailable.</exception>
        /// <exception cref="ArgumentException">The instance is not a supported producer.</exception>
        public CallbackObservation BeginCallback(object producer, Camera camera)
            => BeginObservation(producer, camera, false);

        private CallbackObservation BeginObservation(object producer, Camera camera, bool reuseOuter)
        {
            CheckThread(); ThrowIfDisposed();
            if (!ResolveProducer(out var reason)) throw new NotSupportedException(reason);
            if (!producerType.IsInstanceOfType(producer)) throw new ArgumentException("The instance is not the subscribed original light producer.", nameof(producer));
            if (observedCamera != camera || cameraFrame != Time.frameCount) ClearCamera();
            int refresh = readRefreshFrame(producer);
            // Never return a reusable record through the public reference-based API.
            CallbackObservation state;
            if (reuseOuter && inFlight == null)
            {
                if (outerInvocation == null || outerInvocation.Generation == long.MaxValue)
                    outerInvocation = new CallbackObservation();
                state = outerInvocation;
                state.Generation++;
                state.PostfixObserved = state.Ended = state.Retired = false;
            }
            else state = new CallbackObservation();
            state.Owner = this;
            state.Previous = inFlight;
            state.Producer = (Behaviour)producer;
            state.Camera = camera;
            state.Frame = Time.frameCount;
            state.PreviousRefreshFrame = refresh;
            inFlight = state;
            return state;
        }

        /// <summary>Observes the original callback's postfix; a skipped original cannot authorize its camera.</summary>
        /// <param name="observation">State returned by its matching prefix.</param>
        /// <param name="originalRan">The observer's actual original-run result, such as Harmony's __runOriginal.</param>
        /// <remarks>Call even when the original was skipped. Publication words are copied only after a successful original
        /// first publication; later cameras retain the same view-invariant snapshot. Context-retired invocations are ignored.
        /// No source values or globals are written.</remarks>
        public void CompleteCallback(CallbackObservation observation, bool originalRan)
        {
            CheckThread(); ThrowIfDisposed(); RequireObservation(observation);
            if (observation.Retired) return;
            if (!ReferenceEquals(inFlight, observation) || observation.PostfixObserved || observation.Frame != Time.frameCount)
            { Invalidate("The original game light callback observation lost its invocation/frame order."); return; }
            observation.PostfixObserved = true;
            if (!originalRan)
            {
                skippedOriginalCallbacks++; ClearCamera();
                failure = "The original game light callback was skipped; this camera has no completed original publication.";
                return;
            }
            if (!Eligible(observation.Producer, observation.Camera)) return;
            // The authentic producer publishes once per frame. Its frame field is set
            // before the writes, so only a completed original may establish the snapshot.
            if (observation.PreviousRefreshFrame != observation.Frame && readRefreshFrame(observation.Producer) == observation.Frame)
            {
                publicationFrame = -1;
                var sourceDirections = (Vector4[])producerDirections.GetValue(observation.Producer);
                var sourceColors = (Vector4[])producerColors.GetValue(observation.Producer);
                Shader.GetGlobalVectorArray(directionsId, directions); Shader.GetGlobalVectorArray(colorsId, colors);
                if (!Matches(sourceDirections, directions) || !Matches(sourceColors, colors))
                { ClearCamera(); failure = "The completed game light callback did not publish both original five-element arrays."; return; }
                Array.Copy(sourceDirections, publishedDirections, 5); Array.Copy(sourceColors, publishedColors, 5);
                // The scalar bank is optional for existing vector-only consumers.
                radiiReady = false;
                if (radiiRequested && producerRadii.GetValue(observation.Producer) is float[] values)
                {
                    Shader.GetGlobalFloatArray(radiiId, radii);
                    radiiReady = Matches(values, radii);
                    if (radiiReady) Array.Copy(values, publishedRadii, 5);
                }
                publisher = observation.Producer; publicationFrame = observation.Frame; publications++;
            }
            if (publicationFrame != observation.Frame || !Eligible(publisher, observation.Camera)) return;
            observedCamera = observation.Camera; cameraFrame = observation.Frame; completedCallbacks++;
            if (observation.PreviousRefreshFrame == observation.Frame) sharedCameraCallbacks++;
            failure = null;
        }

        /// <summary>Ends the matching invocation and invalidates publication on original failure or lost observation order.</summary>
        /// <param name="observation">State from this invocation's prefix; null when the observer did not enter it.</param>
        /// <param name="originalException">The original callback exception, or null. The observer must preserve that exception.</param>
        /// <remarks>This does not swallow, replace or rethrow the game's exception. A missing postfix rejects the observation.
        /// Context-retired invocations are ignored and cannot invalidate a later genuine callback.</remarks>
        public void EndCallback(CallbackObservation observation, Exception originalException)
        {
            CheckThread();
            if (disposed || observation == null) return;
            RequireObservation(observation);
            if (observation.Retired) return;
            if (!ReferenceEquals(inFlight, observation) || observation.Ended)
            { Invalidate("The original game light callback lost its observation order."); return; }
            if (originalException != null || !observation.PostfixObserved)
                Invalidate("The original game light callback failed or its observed nesting changed.");
            observation.Ended = true; inFlight = observation.Previous;
            observation.Previous = null; observation.Producer = null; observation.Camera = null;
        }

        /// <inheritdoc />
        public bool CanSupport(ShaderRuntimeRequirement requirement, out string reason)
        {
            CheckThread();
            if (disposed) return Reject("The game light verifier has been disposed.", out reason);
            return ResolveLayout(requirement, out _, out reason);
        }

        private bool ResolveLayout(ShaderRuntimeRequirement requirement, out Layout layout, out string reason)
        {
            reason = null;
            if (requirement != null && layouts.TryGetValue(requirement, out layout)) return true;
            layout = null;
            if (!SupportsLayout(requirement, out bool readsRadii, out reason) || !ResolveProducer(out reason)) return false;
            if (readsRadii && producerRadii == null) return Reject("The verified game light radius field is unavailable.", out reason);
            radiiRequested |= readsRadii;
            layout = new Layout { ReadsRadii = readsRadii };
            layouts.Add(requirement, layout);
            return true;
        }

        /// <inheritdoc />
        public bool CanSupportXrArray(ShaderRuntimeRequirement requirement, out string reason)
        {
            if (requirement?.Kind != "NativeGlobalBuffer") return Reject("XR arrays require the complete original native directional-light group.", out reason);
            return CanSupport(requirement, out reason);
        }

        /// <inheritdoc />
        /// <remarks>Null requirements verifies publication freshness only. Each supplied requirement is independently checked
        /// against this provider's supported layout. Authentic zero values and every Float32 word, including signed zero,
        /// remain preserved. The same completed camera/frame publication is required at recording and queued submission.</remarks>
        public void ValidateFrame(Camera camera, IReadOnlyList<ShaderRuntimeRequirement> requirements)
        {
            CheckThread(); ThrowIfDisposed();
            if (!camera) throw new NotSupportedException("A live target camera is required for game light verification.");
            bool readsRadii = false;
            if (requirements != null)
                for (int i = 0; i < requirements.Count; i++)
                {
                    if (!ResolveLayout(requirements[i], out var layout, out var reason)) throw new NotSupportedException(reason);
                    readsRadii |= layout.ReadsRadii;
                }
            if (!ResolveProducer(out var unavailable)) throw new NotSupportedException(unavailable);
            if (inFlight != null || observedCamera != camera || cameraFrame != Time.frameCount || publicationFrame != Time.frameCount
                || !Eligible(publisher, camera) || readRefreshFrame(publisher) != Time.frameCount)
                throw new NotSupportedException("No completed original game light callback and shared publication for this exact camera/frame. " + failure);
            Shader.GetGlobalVectorArray(directionsId, directions); Shader.GetGlobalVectorArray(colorsId, colors);
            if (!Matches(publishedDirections, (Vector4[])producerDirections.GetValue(publisher))
                || !Matches(publishedColors, (Vector4[])producerColors.GetValue(publisher))
                || !Matches(publishedDirections, directions) || !Matches(publishedColors, colors))
                throw new NotSupportedException("The completed game light publication no longer matches both original five-element arrays for this camera/frame.");
            if (readsRadii)
            {
                Shader.GetGlobalFloatArray(radiiId, radii);
                if (!radiiReady || !Matches(publishedRadii, (float[])producerRadii.GetValue(publisher)) || !Matches(publishedRadii, radii))
                    throw new NotSupportedException("The original five directional light radii were not published intact for this camera/frame.");
            }
        }

        /// <summary>Captures managed observation counters without claiming native GPU delivery or creating resources.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            CheckThread();
            return new Dictionary<string, object> {
                ["disposed"] = disposed, ["publications"] = publications, ["completedCallbacks"] = completedCallbacks,
                ["sharedCameraCallbacks"] = sharedCameraCallbacks, ["skippedOriginalCallbacks"] = skippedOriginalCallbacks,
                ["publicationFrame"] = publicationFrame, ["cameraFrame"] = cameraFrame,
                ["hasCurrentPublisher"] = publisher && publicationFrame == Time.frameCount,
                ["observationFailure"] = failure, ["gpuPixelsVerified"] = false
            };
        }

        /// <summary>Retires this verifier, clears borrowed producer/camera references and unsubscribes context retirement.</summary>
        /// <remarks>Dispose only after consuming registrations and the callback subscription have drained. Repeated disposal is harmless.</remarks>
        public void Dispose()
        {
            CheckThread(); if (disposed) return; disposed = true;
            RenderPipelineManager.endContextRendering -= EndContext;
            Invalidate("The game light verifier has been disposed."); RetirePendingObservations();
        }

        internal static bool SupportsLayout(ShaderRuntimeRequirement requirement, out bool readsRadii, out string reason)
        {
            readsRadii = false;
            var plan = requirement?.NativeBuffer;
            bool single = requirement?.Kind == "StaticMonoOriginalGameValue" && (requirement.BindingName == Directions || requirement.BindingName == Colors);
            if (requirement == null || !single && (requirement.Kind != "NativeGlobalBuffer" || requirement.BindingName != "$Globals")
                || plan == null || plan.SourceBufferName != "$Globals" || plan.ByteSize <= 0 || plan.ByteSize > 65536 || plan.ByteSize % 16 != 0 || plan.Members == null)
                return Reject("This provider implements only original directional-light arrays in a preserved native $Globals group.", out reason);
            int external = 0; bool haveDirections = false, haveColors = false;
            foreach (var member in plan.Members)
            {
                if (member == null) return Reject("The native group has a missing field.", out reason);
                if (member.IsMaterialProperty) continue;
                external++; var field = member.Parameter;
                if (field == null || field.Semantic != Directions && field.Semantic != Colors && field.Semantic != Radii || field.NumericType != UnityShaderNumericType.Float32
                    || field.ComponentCount != (field.Semantic == Radii ? 1 : 4) || field.MatrixRows != 0 || field.ArrayCount != 5 || field.ByteOffset < 0 || field.ByteOffset % 16 != 0
                    || field.ByteOffset > plan.ByteSize - 80 || string.IsNullOrEmpty(member.RequiredValue))
                    return Reject("No verified game producer for this native field: " + field?.Semantic + ".", out reason);
                bool duplicate = field.Semantic == Directions ? haveDirections : field.Semantic == Colors ? haveColors : readsRadii;
                if (duplicate) return Reject("The native group has duplicate external fields.", out reason);
                if (field.Semantic == Directions) haveDirections = true; else if (field.Semantic == Colors) haveColors = true; else readsRadii = true;
                if (single && field.Semantic != requirement.BindingName)
                    return Reject("A static original light value requires its matching external field.", out reason);
            }
            if (external == 0 || single && (plan.Members.Count != 1 || external != 1))
                return Reject("The native group lacks its exact external fields.", out reason);
            reason = null; return true;
        }

        private bool ResolveProducer(out string reason)
        {
            reason = null; if (producerType != null) return true;
            Type type = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var candidate = assembly.GetType("LightManager", false); if (candidate == null) continue;
                if (type != null) return Reject("More than one installed LightManager is available.", out reason);
                type = candidate;
            }
            if (type == null || !BeatSaberRenderingContract.SupportsLightAndBloomProducers(type.Module.ModuleVersionId)
                || !typeof(Behaviour).IsAssignableFrom(type))
                return Reject("The installed game LightManager does not match the verified HMRendering module.", out reason);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var frame = type.GetField("lastRefreshFrameNum", flags); var dirs = type.GetField("_directionalLightDirections", flags); var cols = type.GetField("_directionalLightColors", flags);
            var method = type.GetMethod("OnCameraPreRender", flags, null, new[] { typeof(ScriptableRenderContext), typeof(Camera) }, null);
            if (frame?.FieldType != typeof(int) || dirs?.FieldType != typeof(Vector4[]) || cols?.FieldType != typeof(Vector4[]) || method?.ReturnType != typeof(void))
                return Reject("The verified game light producer fields or callback are unavailable.", out reason);
            var radius = type.GetField("_directionalLightRadii", flags);
            if (radius?.FieldType == typeof(float[])) producerRadii = radius;
            readRefreshFrame = PinnedUrpContract.BindFieldGetter<object, int>(frame);
            producerDirections = dirs; producerColors = cols; callback = method; producerType = type; return true;
        }

        private void EndContext(ScriptableRenderContext context, List<Camera> cameras)
        {
            ClearCamera(); RetirePendingObservations();
        }
        private void RetirePendingObservations()
        {
            while (inFlight != null)
            {
                var observation = inFlight; inFlight = observation.Previous;
                observation.Retired = true; observation.Ended = true;
                observation.Previous = null; observation.Producer = null; observation.Camera = null;
            }
        }
        private void ClearCamera() { observedCamera = null; cameraFrame = -1; }
        private void Invalidate(string reason) { publisher = null; publicationFrame = -1; ClearCamera(); failure = reason; }
        private static bool Eligible(Behaviour producer, Camera camera) => producer && producer.isActiveAndEnabled && producer.gameObject.scene.IsValid()
            && camera && (camera.cullingMask & (1 << producer.gameObject.layer)) != 0;
        private void RequireObservation(CallbackObservation observation)
        { if (observation == null || observation.Owner != this) throw new ArgumentException("The callback state belongs to another verifier.", nameof(observation)); }
        private void CheckThread()
        { if (Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Game light observation must use its creating Unity main thread."); }
        private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException(nameof(BeatSaberDirectionalLightSource)); }
        private static bool Reject(string value, out string reason) { reason = value; return false; }
        private static bool Matches(IReadOnlyList<Vector4> source, IReadOnlyList<Vector4> actual)
        {
            if (source == null || actual == null || source.Count != 5 || actual.Count != 5) return false;
            for (int i = 0; i < 5; i++) for (int lane = 0; lane < 4; lane++)
                if (new FloatWord { Value = source[i][lane] }.Bits != new FloatWord { Value = actual[i][lane] }.Bits) return false;
            return true;
        }
        private static bool Matches(float[] source, IReadOnlyList<float> actual)
        {
            if (source == null || actual == null || source.Length != 5 || actual.Count != 5) return false;
            for (int i = 0; i < 5; i++)
                if (new FloatWord { Value = source[i] }.Bits != new FloatWord { Value = actual[i] }.Bits) return false;
            return true;
        }
        [StructLayout(LayoutKind.Explicit)] private struct FloatWord
        { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal int Bits; }
    }
}
