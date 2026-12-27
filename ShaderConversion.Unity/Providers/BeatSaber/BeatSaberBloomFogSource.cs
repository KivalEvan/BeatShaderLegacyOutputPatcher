using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    /// <summary>Observes the pinned Beat Saber camera bloom/fog publication without replacing its values or resources.</summary>
    /// <remarks>Create, observe, query and dispose on Unity's main thread. This class installs no game hooks. The consuming
    /// mod must subscribe to the exact methods exposed below, forward their actual arguments and original-run results,
    /// and call each matching End method from a finalizer while preserving the original exception. Never simulate successful
    /// callbacks. Keep the subscriptions, producer and borrowed render-graph destination alive until all consuming registrations
    /// have drained. This verifier neither owns nor retains a native texture lease, copies GPU data, nor proves native view/content
    /// identity. Select it only after compiled-read and binding proof identifies these game bloom/fog inputs. It does not supply
    /// Unity/BiRP lighting, fog, SH, reflection, shadow or fade inputs; mixed consumers retain those separate obligations.</remarks>
    public sealed class BeatSaberBloomFogSource : ICurrentBloomFogSource, IDisposable
    {
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private MethodInfo executePass, setData, setFog;
        private Type passDataType;
        private FieldInfo cameraField, rendererField, fogProducerField;
        private Func<object, TextureHandle> readDestination;
        private PassObservation current;
        private Publication latest;
        private string failure = "The current camera has no completed bloom prepass publication.", resolutionFailure;
        private long publications, fogParamPublications, outsideContextInvalidations;
        private CompletedDiagnostic lastCompleted;
        private object lastCompletedDiagnostic;
        private bool disposed;

        /// <summary>Subscribes only to render-context retirement; no producer callbacks are installed.</summary>
        public BeatSaberBloomFogSource() { RenderPipelineManager.endContextRendering += EndContext; }

        /// <summary>Gets the exact original ExecutePass method for the consuming mod's prefix/postfix/finalizer bridge.</summary>
        /// <exception cref="NotSupportedException">The installed producer module or signature does not match.</exception>
        /// <exception cref="ObjectDisposedException">The source has retired.</exception>
        public MethodInfo ExecuteCallback => RequireMethod(0);
        /// <summary>Gets the exact original SetDataToShaders method for the consuming mod's observation bridge.</summary>
        /// <exception cref="NotSupportedException">The installed producer module or signature does not match.</exception>
        /// <exception cref="ObjectDisposedException">The source has retired.</exception>
        public MethodInfo PublicationCallback => RequireMethod(1);
        /// <summary>Gets the exact original BloomFogSO.SetParams method for the consuming mod's observation bridge.</summary>
        /// <exception cref="NotSupportedException">The installed producer module or signature does not match.</exception>
        /// <exception cref="ObjectDisposedException">The source has retired.</exception>
        public MethodInfo FogCallback => RequireMethod(2);

        /// <summary>Opaque per-pass invocation state, owned by the source that created it.</summary>
        public sealed class PassObservation
        {
            internal BeatSaberBloomFogSource Owner;
            internal PassObservation Previous;
            internal object PassData, Renderer, FogProducer;
            internal UniversalCameraData Camera;
            internal Camera CameraIdentity;
            internal int Frame, Started, Completed;
            internal TextureHandle Destination;
            internal RenderTexture Texture;
            internal RenderTextureDescriptor Descriptor;
            internal TextureUVOrigin Origin;
            internal CommandBuffer Commands;
            internal Vector2 Ratio;
            internal Vector4 EyeOffsets;
            internal Vector4? FogValues;
            internal PublicationObservation ActivePublication;
            internal FogObservation ActiveFog;
            internal bool PostfixObserved, Ended;
            internal string Failure;
            internal PassObservation() { }
        }

        /// <summary>Opaque state for one actual SetDataToShaders invocation, including its finalizer.</summary>
        public sealed class PublicationObservation
        {
            internal BeatSaberBloomFogSource Owner;
            internal PassObservation Pass;
            internal bool PostfixObserved, Ended;
            internal PublicationObservation() { }
        }

        /// <summary>Opaque state for one actual BloomFogSO.SetParams invocation, including its finalizer.</summary>
        public sealed class FogObservation
        {
            internal BeatSaberBloomFogSource Owner;
            internal PassObservation Pass;
            internal FogObservation Previous;
            internal Vector4? Values, NestedValues;
            internal bool PostfixObserved, Ended, Retired;
            internal FogObservation() { }
        }

        private struct Publication
        {
            internal object PassData, Renderer, FogProducer;
            internal UniversalCameraData Camera;
            internal Camera CameraIdentity;
            internal TextureHandle Destination;
            internal RenderTexture Texture;
            internal RenderTextureDescriptor Descriptor;
            internal TextureUVOrigin Origin;
            internal Vector2 Ratio;
            internal Vector4 EyeOffsets;
            internal Vector4? FogValues;
            internal int Frame;
            internal long Sequence;
            internal CurrentBloomFogFrame BorrowedFrame;
        }

        private readonly struct CompletedDiagnostic
        {
            internal readonly long Publication;
            private readonly int frame, cameraId, textureId, depthBufferBits, successfulGlobalPublicationsInPass;
            private readonly string cameraName, textureName;
            private readonly CameraType cameraType;
            private readonly TextureUVOrigin origin;
            private readonly bool created, sRGB;
            private readonly RenderTextureDescriptor descriptor;
            private readonly Vector2 ratio;
            private readonly Vector4 eyeOffsets;
            private readonly Vector4? fogValues;

            internal CompletedDiagnostic(PassObservation state, long publication)
            {
                Publication = publication;
                frame = state.Frame;
                cameraId = state.CameraIdentity.GetInstanceID();
                cameraName = state.CameraIdentity.name;
                cameraType = state.CameraIdentity.cameraType;
                textureId = state.Texture.GetInstanceID();
                textureName = state.Texture.name;
                origin = state.Origin;
                created = state.Texture.IsCreated();
                descriptor = state.Descriptor;
                depthBufferBits = descriptor.depthBufferBits;
                sRGB = descriptor.sRGB;
                ratio = state.Ratio;
                eyeOffsets = state.EyeOffsets;
                fogValues = state.FogValues;
                successfulGlobalPublicationsInPass = state.Completed;
            }

            internal object Format()
            {
                var descriptor = this.descriptor;
                return new { frame, publication = Publication,
                    camera = new { instanceId = cameraId, name = cameraName, type = cameraType.ToString() },
                    texture = new { instanceId = textureId, name = textureName, origin = origin.ToString(), created,
                        descriptor = new { descriptor.width, descriptor.height, descriptor.volumeDepth, descriptor.msaaSamples,
                            dimension = descriptor.dimension.ToString(), graphicsFormat = descriptor.graphicsFormat.ToString(),
                            depthStencilFormat = descriptor.depthStencilFormat.ToString(), depthBufferBits,
                            descriptor.mipCount, sRGB, vrUsage = descriptor.vrUsage.ToString(),
                            descriptor.useMipMap, descriptor.autoGenerateMips, descriptor.enableRandomWrite,
                            descriptor.bindMS, descriptor.useDynamicScale, memoryless = descriptor.memoryless.ToString() } },
                    ratio = new[] { ratio.x, ratio.y }, eyeOffsets = new[] { eyeOffsets.x, eyeOffsets.y, eyeOffsets.z, eyeOffsets.w },
                    fogValues = fogValues.HasValue ? new[] { fogValues.Value.x, fogValues.Value.y, fogValues.Value.z, fogValues.Value.w } : null,
                    successfulGlobalPublicationsInPass, gpuPixelsVerified = false };
            }
        }

        /// <inheritdoc />
        /// <remarks>Capability only: the consuming mod still has to install and maintain the three observation bridges.</remarks>
        public bool CanSupportBloomFog(out string reason)
        {
            CheckThread();
            if (disposed) { reason = "The game bloom verifier is disposed."; return false; }
            if (executePass != null) { reason = null; return true; }
            if (resolutionFailure != null) { reason = resolutionFailure; return false; }
            try
            {
                var modules = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "HMRendering").ToArray();
                if (modules.Length != 1
                    || !BeatSaberRenderingContract.SupportsLightAndBloomProducers(modules[0].ManifestModule.ModuleVersionId))
                    throw new NotSupportedException("HMRendering does not match the verified current bloom producer module.");
                var module = modules[0];
                var passType = module.GetType("BloomPrePassRenderPass", true);
                passDataType = passType.GetNestedType("PassData", BindingFlags.NonPublic);
                var rendererType = module.GetType("BloomPrePassRendererSO", true);
                var fogType = module.GetType("BloomFogSO", true);
                var toneMapping = module.GetType("ToneMapping", true);
                const BindingFlags fields = BindingFlags.Public | BindingFlags.Instance;
                cameraField = passDataType?.GetField("cameraData", fields);
                var destinationField = passDataType?.GetField("destinationTexture", fields);
                rendererField = passDataType?.GetField("renderer", fields);
                fogProducerField = rendererType.GetField("_bloomFog", BindingFlags.Instance | BindingFlags.NonPublic);
                if (cameraField?.FieldType != typeof(UniversalCameraData) || destinationField?.FieldType != typeof(TextureHandle)
                    || rendererField?.FieldType != rendererType || fogProducerField?.FieldType != fogType)
                    throw new NotSupportedException("The verified bloom pass camera/destination fields are unavailable.");
                var execute = passType.GetMethod("ExecutePass", BindingFlags.NonPublic | BindingFlags.Static, null,
                    new[] { passDataType, typeof(UnsafeGraphContext) }, null);
                var data = rendererType.GetMethod("SetDataToShaders", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(CommandBuffer), typeof(Vector4), typeof(Vector2), toneMapping }, null);
                var fog = fogType.GetMethod("SetParams", BindingFlags.NonPublic | BindingFlags.Instance, null,
                    new[] { typeof(float), typeof(float), typeof(float), typeof(float), typeof(float), typeof(float) }, null);
                if (execute?.ReturnType != typeof(void) || data?.ReturnType != typeof(void) || fog?.ReturnType != typeof(void))
                    throw new NotSupportedException("The verified bloom producer method signatures are unavailable.");
                readDestination = PinnedUrpContract.BindFieldGetter<object, TextureHandle>(destinationField);
                setData = data; setFog = fog; executePass = execute;
                reason = null; return true;
            }
            catch (Exception error)
            {
                resolutionFailure = "Cannot observe the verified game bloom producer: " + error.GetType().Name + ": " + error.Message;
                reason = resolutionFailure; return false;
            }
        }

        private MethodInfo RequireMethod(int method)
        {
            CheckThread(); ThrowIfDisposed();
            if (!CanSupportBloomFog(out var reason)) throw new NotSupportedException(reason);
            return method == 0 ? executePass : method == 1 ? setData : setFog;
        }

        /// <summary>Records the actual ExecutePass entry while its render-graph registry is current.</summary>
        /// <param name="passData">The exact original callback argument.</param>
        /// <param name="context">The exact original callback graph context; its destination is resolved only during execution.</param>
        /// <returns>Opaque state for this invocation's postfix and finalizer.</returns>
        public PassObservation BeginPass(object passData, UnsafeGraphContext context)
        {
            RequireMethod(0); latest = default;
            var state = new PassObservation { Owner = this, Previous = current, PassData = passData, Frame = Time.frameCount };
            if (current != null) current.Failure = state.Failure = "Nested bloom passes cannot establish one camera publication.";
            current = state;
            try
            {
                if (passData == null || passData.GetType() != passDataType || context == null)
                    throw new NotSupportedException("The bloom execution context does not match the pinned pass data.");
                state.Camera = (UniversalCameraData)cameraField.GetValue(passData); state.CameraIdentity = state.Camera?.camera;
                state.Renderer = rendererField.GetValue(passData); state.FogProducer = fogProducerField.GetValue(state.Renderer);
                state.Destination = readDestination(passData);
                if (state.Camera == null || !state.CameraIdentity || !state.Destination.IsValid())
                    throw new NotSupportedException("The bloom producer has no live camera or destination handle.");
                state.Commands = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                state.Texture = state.Destination; state.Origin = context.GetTextureUVOrigin(in state.Destination);
                if (state.Commands == null || !state.Texture || !state.Texture.IsCreated())
                    throw new NotSupportedException("The current graph destination has no live producer texture and command buffer.");
                state.Descriptor = state.Texture.descriptor;
            }
            catch (Exception error) { Fail("Bloom execution observation failed", error, state); }
            return state;
        }

        /// <summary>Records entry to an actual SetDataToShaders invocation.</summary>
        /// <param name="commands">Its original command-buffer argument.</param>
        /// <returns>Matching postfix/finalizer state, or null for an outside-pass publication that invalidates the current frame.</returns>
        public PublicationObservation BeginPublication(CommandBuffer commands)
        {
            CheckThread(); ThrowIfDisposed(); latest = default;
            if (current == null) { Outside("The game published bloom globals outside the observed camera pass, including mirror or temporary state."); return null; }
            var state = new PublicationObservation { Owner = this, Pass = current };
            if (current.ActivePublication != null) Fail("Nested bloom global publications cannot establish final values", null, current);
            current.ActivePublication = state;
            if (!ReferenceEquals(commands, current.Commands) || current.Frame != Time.frameCount || current.Started == int.MaxValue)
                Fail("Bloom publication changed command buffer/frame or exceeded its counter", null, current);
            else current.Started++;
            return state;
        }

        /// <summary>Records final arguments only after the matching original SetDataToShaders completed.</summary>
        /// <param name="state">This invocation's prefix state.</param>
        /// <param name="commands">Its actual original command buffer.</param>
        /// <param name="eyeOffsets">Its actual original stereo-offset argument, including authentic zero values.</param>
        /// <param name="ratio">Its actual original texture-to-screen ratio.</param>
        /// <param name="originalRan">The bridge's actual original-run flag.</param>
        public void CompletePublication(PublicationObservation state, CommandBuffer commands, Vector4 eyeOffsets, Vector2 ratio, bool originalRan)
        {
            CheckThread(); ThrowIfDisposed(); if (state == null) return; RequireOwner(state.Owner);
            var pass = state.Pass;
            if (state.Ended || state.PostfixObserved || pass == null || !ReferenceEquals(current, pass)
                || !ReferenceEquals(pass.ActivePublication, state) || !originalRan || !ReferenceEquals(commands, pass.Commands)
                || pass.Frame != Time.frameCount || pass.Completed >= pass.Started)
            { Fail("The original bloom publication did not complete in its unchanged invocation/context", null, pass); return; }
            state.PostfixObserved = true; pass.Completed++; pass.EyeOffsets = eyeOffsets; pass.Ratio = ratio;
        }

        /// <summary>Ends the original publication invocation without swallowing or replacing its exception.</summary>
        /// <param name="state">Matching prefix state, or null when no pass was active.</param>
        /// <param name="originalException">The original exception, or null.</param>
        public void EndPublication(PublicationObservation state, Exception originalException)
        {
            CheckThread(); if (state == null || disposed) return; RequireOwner(state.Owner);
            var pass = state.Pass;
            if (state.Ended || pass == null || !ReferenceEquals(current, pass) || !ReferenceEquals(pass.ActivePublication, state)
                || !state.PostfixObserved || originalException != null)
                Fail("The original bloom publication failed or lost its observation order", originalException, pass);
            if (pass != null && ReferenceEquals(pass.ActivePublication, state)) pass.ActivePublication = null;
            state.Ended = true; state.Pass = null;
        }

        /// <summary>Records entry to the actual BloomFogSO.SetParams instance.</summary>
        /// <param name="producer">The original method instance.</param>
        /// <returns>Matching postfix/finalizer state, or null for an outside-pass invalidation.</returns>
        public FogObservation BeginFog(object producer)
        {
            CheckThread(); ThrowIfDisposed(); latest = default;
            if (current == null) { Outside("The game published fog scalars outside the observed camera pass."); return null; }
            var state = new FogObservation { Owner = this, Pass = current, Previous = current.ActiveFog };
            if (state.Previous == null) current.FogValues = null;
            current.ActiveFog = state;
            if (!ReferenceEquals(producer, current.FogProducer) || current.Frame != Time.frameCount)
                Fail("The fog publisher is not this camera pass's original BloomFogSO", null, current);
            return state;
        }

        /// <summary>Records the four consumed fog scalars after the original SetParams completes.</summary>
        /// <remarks>Nested originals must publish identical Float32 words. This accepts the pinned producer's recursive
        /// refresh without inferring global-write order from postfix order when another hook reenters with different values.</remarks>
        /// <param name="state">Matching prefix state.</param>
        /// <param name="producer">The actual original instance.</param>
        /// <param name="attenuation">Original argument 0.</param>
        /// <param name="offset">Original argument 1.</param>
        /// <param name="heightStart">Original argument 2.</param>
        /// <param name="height">Original argument 3.</param>
        /// <param name="originalRan">The bridge's actual original-run flag.</param>
        public void CompleteFog(FogObservation state, object producer, float attenuation, float offset, float heightStart, float height, bool originalRan)
        {
            CheckThread(); ThrowIfDisposed(); if (state == null) return; RequireOwner(state.Owner);
            if (state.Retired) return;
            var pass = state.Pass;
            if (state.Ended || state.PostfixObserved || pass == null || !ReferenceEquals(current, pass) || !ReferenceEquals(pass.ActiveFog, state)
                || !originalRan || !ReferenceEquals(producer, pass.FogProducer) || pass.Frame != Time.frameCount)
            { Fail("The original fog publication did not complete in its unchanged invocation/context", null, pass); return; }
            state.PostfixObserved = true;
            state.Values = new Vector4(offset, attenuation, heightStart, height);
            if (fogParamPublications < long.MaxValue) fogParamPublications++;
        }

        /// <summary>Ends the fog invocation, rejecting a missing postfix, original exception or lost order.</summary>
        /// <param name="state">Matching prefix state, or null when no pass was active.</param>
        /// <param name="originalException">The unchanged original exception, or null.</param>
        public void EndFog(FogObservation state, Exception originalException)
        {
            CheckThread(); if (state == null || disposed) return; RequireOwner(state.Owner);
            if (state.Retired) return;
            var pass = state.Pass;
            if (state.Ended || pass == null || !ReferenceEquals(current, pass) || !ReferenceEquals(pass.ActiveFog, state))
            { Fail("The original fog publication failed or lost its observation order", originalException, pass); return; }
            if (!state.PostfixObserved || !state.Values.HasValue || originalException != null)
                Fail("The original fog publication failed or lost its observation order", originalException, pass);
            else if (state.NestedValues.HasValue && !SameFogWords(state.Values.Value, state.NestedValues.Value))
                Fail("Nested fog publications have different scalar words; final write order is unproved", null, pass);
            else if (state.Previous != null) state.Previous.NestedValues = state.Values;
            else pass.FogValues = state.Values;
            pass.ActiveFog = state.Previous;
            state.Ended = true; state.Pass = null; state.Previous = null;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FogWord
        {
            [FieldOffset(0)] internal float Value;
            [FieldOffset(0)] internal int Bits;
        }
        private static bool SameFogWords(Vector4 left, Vector4 right)
        {
            bool Same(float a, float b) => new FogWord { Value = a }.Bits == new FogWord { Value = b }.Bits;
            return Same(left.x, right.x) && Same(left.y, right.y) && Same(left.z, right.z) && Same(left.w, right.w);
        }

        /// <summary>Observes successful original ExecutePass completion, after its final SetDataToShaders call.</summary>
        /// <param name="state">Matching prefix state.</param>
        /// <param name="passData">The unchanged original pass-data argument.</param>
        /// <param name="originalRan">The bridge's actual original-run flag.</param>
        public void CompletePass(PassObservation state, object passData, bool originalRan)
        {
            CheckThread(); ThrowIfDisposed(); if (state == null) return; RequireOwner(state.Owner);
            try
            {
                if (state.Ended || state.PostfixObserved || !ReferenceEquals(current, state) || state.Previous != null || !originalRan
                    || state.Failure != null || !ReferenceEquals(passData, state.PassData) || state.ActivePublication != null || state.ActiveFog != null
                    || state.Frame != Time.frameCount || state.Started < 2 || state.Started != state.Completed || publications == long.MaxValue
                    || !MatchesPass(state.PassData, state.Camera, state.CameraIdentity, state.Renderer, state.FogProducer, state.Destination)
                    || !ReferenceEquals((RenderTexture)state.Destination, state.Texture)
                    || !LiveTexture(state.Texture, state.Descriptor))
                    throw new NotSupportedException(state.Failure ?? "The original bloom pass did not complete its temporary and final publications in one unchanged camera/resource context.");
                state.PostfixObserved = true;
                // The pinned original ends with SetDataToShaders after RenderAndSetData;
                // its last completed call is final, even when extensions make extra calls.
                latest = new Publication { PassData = state.PassData, Renderer = state.Renderer, FogProducer = state.FogProducer,
                    Camera = state.Camera, CameraIdentity = state.CameraIdentity, Destination = state.Destination, Texture = state.Texture,
                    Descriptor = state.Descriptor, Origin = state.Origin, Ratio = state.Ratio, EyeOffsets = state.EyeOffsets,
                    FogValues = state.FogValues, Frame = state.Frame, Sequence = ++publications };
                // Native names and descriptor metadata describe completion, even if the camera or texture retires before a read.
                lastCompleted = new CompletedDiagnostic(state, publications);
                lastCompletedDiagnostic = null;
                failure = null;
            }
            catch (Exception error) { Fail("Bloom completion observation failed", error, state); }
        }

        /// <summary>Ends ExecutePass, invalidating failed or incomplete observation and releasing invocation references.</summary>
        /// <param name="state">Matching prefix state, or null when the bridge did not enter.</param>
        /// <param name="originalException">The original exception, which the bridge must preserve.</param>
        public void EndPass(PassObservation state, Exception originalException)
        {
            CheckThread(); if (state == null || disposed) return; RequireOwner(state.Owner);
            if (state.Ended || !ReferenceEquals(current, state))
            { Fail("Bloom execution observation lost its invocation order", originalException, state); return; }
            if (originalException != null || !state.PostfixObserved || state.ActivePublication != null || state.ActiveFog != null)
                Fail("The original bloom pass failed or did not complete its observation", originalException, state);
            current = state.Previous; Release(state);
        }

        /// <inheritdoc />
        /// <exception cref="NotSupportedException">No unchanged completed publication exists for the exact current camera/frame.</exception>
        /// <remarks>The returned RT is borrowed, not leased. The consuming mod owns its producer/draw lifetime. This checks
        /// managed RT identity, live allocation and descriptor, not an unobserved native allocation generation or GPU contents.</remarks>
        public CurrentBloomFogFrame RequireBloomFogFrame(UniversalCameraData camera)
        {
            CheckThread();
            if (!CanSupportBloomFog(out var reason)) throw new NotSupportedException(reason);
            ref var value = ref latest;
            if (camera == null || current != null || value.Sequence == 0 || value.Frame != Time.frameCount
                || !ReferenceEquals(value.Camera, camera) || !value.CameraIdentity || !ReferenceEquals(value.CameraIdentity, camera.camera))
            {
                if (value.Sequence != 0 && value.Frame != Time.frameCount) latest = default;
                throw new NotSupportedException("No completed final game bloom publication for this exact current camera/frame. " + failure);
            }
            if (!MatchesPass(value.PassData, camera, value.CameraIdentity, value.Renderer, value.FogProducer, value.Destination)
                || !LiveTexture(value.Texture, value.Descriptor))
            { Fail("The completed bloom producer/resource publication changed or retired", null, null); throw new NotSupportedException(failure); }
            return value.BorrowedFrame ??= new CurrentBloomFogFrame(value.Camera, value.Frame, value.Sequence,
                value.Texture, value.Origin, value.Ratio, value.EyeOffsets, value.FogValues);
        }

        private bool MatchesPass(object passData, UniversalCameraData camera, Camera identity, object renderer, object fog, TextureHandle destination)
            => passData != null && ReferenceEquals(cameraField.GetValue(passData), camera) && ReferenceEquals(camera.camera, identity)
                && ReferenceEquals(rendererField.GetValue(passData), renderer) && ReferenceEquals(fogProducerField.GetValue(renderer), fog)
                && readDestination(passData).Equals(destination);

        private static bool LiveTexture(RenderTexture texture, RenderTextureDescriptor expected)
        {
            if (!texture || !texture.IsCreated()) return false;
            var actual = texture.descriptor;
            return actual.width == expected.width && actual.height == expected.height && actual.volumeDepth == expected.volumeDepth
                && actual.msaaSamples == expected.msaaSamples && actual.dimension == expected.dimension && actual.graphicsFormat == expected.graphicsFormat
                && actual.depthStencilFormat == expected.depthStencilFormat && actual.stencilFormat == expected.stencilFormat
                && actual.mipCount == expected.mipCount && actual.shadowSamplingMode == expected.shadowSamplingMode && actual.vrUsage == expected.vrUsage
                && actual.memoryless == expected.memoryless && actual.useMipMap == expected.useMipMap && actual.autoGenerateMips == expected.autoGenerateMips
                && actual.enableRandomWrite == expected.enableRandomWrite && actual.bindMS == expected.bindMS
                && actual.useDynamicScale == expected.useDynamicScale && actual.useDynamicScaleExplicit == expected.useDynamicScaleExplicit;
        }

        /// <summary>Captures managed counters/metadata only, without retaining camera/texture objects in diagnostics.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            CheckThread();
            if (lastCompleted.Publication != 0 && lastCompletedDiagnostic == null)
                lastCompletedDiagnostic = lastCompleted.Format();
            return new Dictionary<string, object> { ["disposed"] = disposed, ["resolutionFailure"] = resolutionFailure,
                ["observationFailure"] = failure, ["completedCameraPublications"] = publications,
                ["fogParamPublications"] = fogParamPublications, ["outsideContextInvalidations"] = outsideContextInvalidations,
                ["source"] = "BloomPrePassRenderPass.ExecutePass; independent PlanarMirrorBloomPass is excluded",
                ["hasBorrowedCurrentPublication"] = latest.Sequence != 0, ["gpuPixelsVerified"] = false, ["lastCompleted"] = lastCompletedDiagnostic };
        }

        private void Outside(string message)
        { if (outsideContextInvalidations < long.MaxValue) outsideContextInvalidations++; Fail(message, null, null); }
        private void Fail(string message, Exception error, PassObservation state)
        {
            failure = message;
            try { failure += error == null ? "." : ": " + error.GetType().Name + ": " + error.Message; }
            catch { /* Diagnostics must not interrupt finalization or replace the game's exception. */ }
            latest = default; if (state != null) state.Failure = failure;
        }
        private void RequireOwner(BeatSaberBloomFogSource owner)
        { if (!ReferenceEquals(owner, this)) throw new ArgumentException("Observation belongs to a different bloom source."); }
        private void CheckThread()
        { if (thread != Thread.CurrentThread.ManagedThreadId) throw new InvalidOperationException("Observe game bloom/fog on its owning Unity main thread."); }
        private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException(nameof(BeatSaberBloomFogSource)); }

        private static void Release(PassObservation state)
        {
            if (state.ActivePublication != null) { state.ActivePublication.Ended = true; state.ActivePublication.Pass = null; }
            while (state.ActiveFog != null)
            {
                var fog = state.ActiveFog; state.ActiveFog = fog.Previous;
                fog.Ended = true; fog.Retired = true; fog.Pass = null; fog.Previous = null;
            }
            state.Ended = true; state.Previous = null; state.PassData = null; state.Renderer = null; state.FogProducer = null;
            state.Camera = null; state.CameraIdentity = null; state.Texture = null; state.Commands = null;
            state.Destination = default; state.ActivePublication = null; state.ActiveFog = null;
        }
        private void Retire()
        {
            latest = default;
            while (current != null) { var state = current; current = state.Previous; Release(state); }
        }
        private void EndContext(ScriptableRenderContext context, List<Camera> cameras)
        { if (current != null) failure = "The bloom producer remained open at render-context retirement."; Retire(); }

        /// <summary>Retires borrowed observations and unsubscribes context retirement; never destroys the producer or its texture.</summary>
        /// <remarks>The consuming mod must first drain registrations and remove its own producer hooks. Disposal is idempotent.</remarks>
        public void Dispose()
        { CheckThread(); if (disposed) return; disposed = true; RenderPipelineManager.endContextRendering -= EndContext; Retire(); }
    }
}
