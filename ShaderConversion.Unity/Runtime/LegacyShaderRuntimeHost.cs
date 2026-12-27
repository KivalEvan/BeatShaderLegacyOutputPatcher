using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Shares ordinary shader runtime support between independent consumers.</summary>
    /// <remarks>Create one host and pass it to the consumers that share the session. Use the creating Unity main thread, outside rendering callbacks.
    /// Each camera uses one supplied rendering-layer bit. Registrations remain scoped to one camera and the existing visibility rules.
    /// The host does not load assets, own the cameras or change camera masks. Prepared current-forward registrations are explicit camera roles and retain their separate proof and cleanup owners.</remarks>
    public sealed partial class LegacyShaderRuntimeHost : IDisposable
    {
        private const int RenderingLayerCount = 32;
        private static readonly List<Registration> PendingRoots = new List<Registration>();
        private readonly int threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly uint reservedBits;
        private readonly PreparedShaderValidationPolicy validationPolicy;
        private INativeShaderResources nativeResources;
        private readonly List<Client> clients = new List<Client>();
        private readonly Dictionary<Camera, CameraGroup> cameras = new Dictionary<Camera, CameraGroup>();
        private readonly List<Object> pending = new List<Object>();
        private readonly Dictionary<ScriptableRenderer, LegacyCameraSetRendererFeature.RendererLease> sharedRendererFeatures
            = new Dictionary<ScriptableRenderer, LegacyCameraSetRendererFeature.RendererLease>();
        private bool disposed, closing, changing, callbacksAttached, collectingCleanup;
        private int renderingCameras;
        private Client cleanupClient;
        private CameraAttachment cleanupAttachment;
        private Registration cleanupRegistration;

        internal sealed class CameraGroup
        {
            internal Camera Camera;
            internal ScriptableRenderer Renderer;
            internal uint Bit;
            internal LegacyShaderRuntime Runtime;
            internal PreviewMonoShaderRuntime CurrentForward;
            internal IDisposable CurrentForwardAttachment;
            internal bool AttachmentFailed;
            internal readonly List<CameraAttachment> Attachments = new List<CameraAttachment>();
        }

        /// <summary>Creates a host without installing renderer features or loading assets.</summary>
        /// <param name="reservedRenderingLayerBits">One or more bits reserved for runtime-owned lists. Legacy ForwardBase attachments require no unowned native ForwardBase use; ordinary camera sets isolate their private color-pass tag. One bit is used per attachment or camera set.</param>
        /// <param name="nativeResources">Optional caller-owned native resource verifier, shared by all clients. Keep it alive until host disposal succeeds and pending cleanup ends. The host never disposes it.</param>
        /// <exception cref="ArgumentException">No rendering-layer bit was supplied.</exception>
        public LegacyShaderRuntimeHost(uint reservedRenderingLayerBits, INativeShaderResources nativeResources = null)
            : this(reservedRenderingLayerBits, nativeResources, PreparedShaderValidationPolicy.AdmissionOnly) { }

        /// <summary>Creates a host with an explicit structural validation policy for its registrations.</summary>
        public LegacyShaderRuntimeHost(uint reservedRenderingLayerBits, INativeShaderResources nativeResources,
            PreparedShaderValidationPolicy validationPolicy)
        {
            if (reservedRenderingLayerBits == 0) throw new ArgumentException("Supply at least one unused rendering-layer bit.", nameof(reservedRenderingLayerBits));
            if (validationPolicy != PreparedShaderValidationPolicy.AdmissionOnly && validationPolicy != PreparedShaderValidationPolicy.ContinuousDiagnostics)
                throw new ArgumentOutOfRangeException(nameof(validationPolicy));
            reservedBits = reservedRenderingLayerBits;
            this.nativeResources = nativeResources;
            this.validationPolicy = validationPolicy;
        }

        /// <summary>Number of clients that have not been disposed.</summary>
        public int ClientCount { get { CheckThread(); return clients.Count; } }
        /// <summary>Number of cameras with at least one live attachment.</summary>
        public int CameraCount { get { CheckThread(); return cameras.Keys.Concat(cameraSets.SelectMany(set => set.contexts.Keys)).Concat(preparedCameraSets.SelectMany(set => set.views.Keys)).Concat(retainedStockCameraSets.SelectMany(set => set.views.Keys)).Distinct().Count(); } }
        /// <summary>True while a requested close or deferred destruction remains unfinished.</summary>
        /// <remarks>Polling outside rendering callbacks advances deferred cleanup. May be read after disposal. This is not a GPU-idle or asset-unload fence. It does not include caller-owned assets or provider resources.</remarks>
        public bool HasPendingCleanup { get { CheckThread(); CollectCleanup(); return closing && !disposed || pending.Count != 0 || NativeStockParticleCleanupPending(null) || OffscreenCleanupPending(null) || CurrentCleanupPending || CompatibilityCleanupPending || retainedStockCameraSets.Any(set => set.PendingCleanup); } }

        /// <summary>Creates an independently owned client. The name is only a diagnostic label.</summary>
        /// <param name="name">Nonempty label shown in diagnostics. It is not an ownership key.</param>
        /// <returns>A handle that can close only its own camera attachments and registrations.</returns>
        public Client CreateClient(string name)
            => Mutate(() =>
            {
                if (closing) throw new ObjectDisposedException(nameof(LegacyShaderRuntimeHost));
                if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Supply a client name.", nameof(name));
                var client = new Client(this, name); clients.Add(client); return client;
            });

        private T Mutate<T>(Func<T> action)
        {
            CheckThread();
            if (disposed) throw new ObjectDisposedException(nameof(LegacyShaderRuntimeHost));
            if (changing) throw new InvalidOperationException("Do not reenter the runtime host while ownership is changing.");
            if (renderingCameras != 0) throw new InvalidOperationException("Change runtime ownership outside rendering callbacks.");
            PruneEmptyRenderContexts();
            foreach (var group in cameras.Values) group.Runtime.CheckSharedMutation();
            foreach (var set in cameraSets) set.CheckMutation();
            foreach (var set in preparedCameraSets) set.CheckMutation();
            foreach (var set in retainedStockCameraSets) set.CheckMutation();
            CheckCurrentMutations();
            CollectCleanup();
            changing = true;
            try { return action(); }
            finally
            {
                cleanupClient = null; cleanupAttachment = null; cleanupRegistration = null; changing = false;
                MaintainCompatibilitySuppression();
            }
        }

        private void MaintainCompatibilitySuppression()
        {
            // Child rollback can restore authored flags before the parent closes.
            // Reassert held groups without revalidating or changing ready siblings.
            foreach (var client in clients)
                foreach (var composite in client.compatibilityRegistrations)
                    composite.MaintainHeldSuppression();
        }

        private void CheckThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId)
                throw new InvalidOperationException("Use the runtime host on its creating Unity main thread.");
        }

        private void DestroyOwnedObject(Object value)
        {
            if (!value) return;
            TrackDestruction(value);
            Object.Destroy(value);
        }

        private LegacyCameraSetRendererFeature.Attachment AttachShaderCameraPasses(ScriptableRenderer renderer, Camera camera, IShaderCameraPasses passes)
        {
            if (!sharedRendererFeatures.TryGetValue(renderer, out var lease))
            {
                lease = LegacyCameraSetRendererFeature.Retain(renderer, DestroyOwnedObject);
                sharedRendererFeatures.Add(renderer, lease);
            }
            return lease.Attach(camera, passes);
        }

        private void TrackDestruction(Object value)
        {
            AddPending(pending, value);
            AttachCallbacks();
            if (cleanupClient != null) AddPending(cleanupClient.pending, value);
            if (cleanupAttachment != null) AddPending(cleanupAttachment.pending, value);
            if (cleanupRegistration != null) AddPending(cleanupRegistration.pending, value);
        }

        private static void AddPending(List<Object> list, Object value)
        { if (value && !list.Contains(value)) list.Add(value); }
        private static bool Pending(List<Object> list)
        { list.RemoveAll(value => !value); return list.Count != 0; }
        private void CollectCleanup()
        {
            if (changing || collectingCleanup || renderingCameras != 0 || renderContextScopes.Count != 0
                || cameras.Values.Any(group => group.CurrentForward?.OutsideRenderScopes == false)
                || retiredCurrent.Any(runtime => !runtime.OutsideRenderScopes)
                || preparedCameraSets.Any(set => set.Runtimes.Any(runtime => !runtime.OutsideRenderScopes))) return;
            collectingCleanup = true;
            try
            {
                Pending(pending);
                PumpNativeStockParticleCleanup();
                PumpOffscreenCleanup();
                PumpCurrentCleanup();
                foreach (var set in preparedCameraSets.ToArray()) set.PumpCleanup();
                foreach (var set in retainedStockCameraSets.ToArray()) set.PumpCleanup();
                foreach (var set in cameraSets.Where(set => set.Closing).ToArray()) set.Close();
                PumpCompatibilityCleanup();
                preparedCameraSets.RemoveAll(set => set.IsDisposed && !set.PendingViews && !set.Runtimes.Any(runtime => runtime.HasOutstandingOwnership));
                PendingRoots.RemoveAll(value => !Pending(value.pending) && !value.PreparedCleanupPending);
                PendingCameraSetRoots.RemoveAll(value => value.IsDisposed && !Pending(value.pending));
                PendingRetainedStockRoots.RemoveAll(value => value.IsDisposed && !Pending(value.pending));
                if (closing && cameras.Count == 0 && cameraSets.Count == 0 && preparedCameraSets.Count == 0 && retainedStockCameraSets.Count == 0)
                    foreach (var pair in sharedRendererFeatures.ToArray())
                    { pair.Value.Dispose(); sharedRendererFeatures.Remove(pair.Key); }
                if (pending.Count != 0 || nativeStockParticles.Count != 0 || mappedTrailRoots.Count != 0 || offscreenGraphics.Count != 0 || CurrentCleanupPending || cameras.Count != 0 || cameraSets.Count != 0 || preparedCameraSets.Count != 0 || retainedStockCameraSets.Count != 0) return;
                if (disposed) nativeResources = null;
                if (callbacksAttached)
                {
                    RenderPipelineManager.beginCameraRendering -= BeginCamera;
                    RenderPipelineManager.endCameraRendering -= EndCamera;
                    RenderPipelineManager.beginContextRendering -= BeginContext;
                    RenderPipelineManager.endContextRendering -= EndContext;
                    if (renderCameraScopes.Count == 0) renderContextScopes.Clear();
                    callbacksAttached = false;
                }
            }
            finally { collectingCleanup = false; MaintainCompatibilitySuppression(); }
        }

        private void BeginCamera(ScriptableRenderContext context, Camera camera)
        {
            RestoreNativeStockParticles();
            int scopeIndex = OpenRenderCameraScope(context, camera);
            for (int index = 0; index < cameraSets.Count; index++)
            {
                RecordCameraBegin(scopeIndex, index + 1, false);
                cameraSets[index].BeginCamera(camera);
            }
            BeginPreparedCamera(camera);
            for (int index = 0; index < retainedStockCameraSets.Count; index++)
            {
                RecordCameraBegin(scopeIndex, index + 1, true);
                retainedStockCameraSets[index].BeginCamera(camera);
            }
            // A native-only registration has no camera service to maintain its
            // dynamic trail inputs. Check only the indexed owners before culling.
            for (int i = 0; i < mappedTrailRoots.Count; i++)
                mappedTrailRoots[i].GuardMappedTrails();
            BeginNativeStockParticles(camera);
        }
        private void EndCamera(ScriptableRenderContext context, Camera camera)
        {
            if (!MatchesOpenRenderCamera(context, camera))
            {
                HoldRetainedCameraScopes(new NotSupportedException("A camera end did not match the exact open context/camera receipt; retain its CPU scope until its actual context closes."));
                return;
            }
            CloseRenderCameraScope(false);
        }

        private void AttachCallbacks()
        {
            if (callbacksAttached) return;
            _ = PinnedUrpContract.RenderContextsEqual;
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            RenderPipelineManager.endCameraRendering += EndCamera;
            RenderPipelineManager.beginContextRendering += BeginContext;
            RenderPipelineManager.endContextRendering += EndContext;
            callbacksAttached = true;
        }

        private static ScriptableRenderer RendererFor(Camera camera)
        {
            if (!camera) throw new ArgumentException("A live camera is required.", nameof(camera));
            CompatibilityRuntime.ValidateEnvironment();
            var settings = camera.GetComponent<UniversalAdditionalCameraData>();
            var asset = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            return settings ? settings.scriptableRenderer : asset.GetRenderer(-1);
        }

        private uint DrawBitForCamera()
        {
            for (int index = 0; index < RenderingLayerCount; index++)
            {
                uint candidate = 1u << index;
                if ((reservedBits & candidate) != 0 && !CompatibilityRuntime.IsRenderingLayerClaimed(candidate)) return candidate;
            }
            throw new InvalidOperationException("All supplied rendering-layer bits are in use. Close a camera attachment or supply more unused bits.");
        }

        private CameraAttachment Attach(Client client, Camera camera, bool stockInputsOnly = false)
        {
            var renderer = RendererFor(camera);
            cleanupClient = client;
            if (!cameras.TryGetValue(camera, out var group))
            {
                uint bit = stockInputsOnly ? 0u : DrawBitForCamera();
                group = new CameraGroup { Camera = camera, Renderer = renderer, Bit = bit,
                    Runtime = LegacyShaderRuntime.CreateShared(bit, nativeResources, TrackDestruction) };
                try { group.Runtime.Attach(camera); }
                catch (Exception failure)
                {
                    try { group.Runtime.Dispose(); }
                    catch (Exception cleanup)
                    {
                        // Keep an internal handle so client disposal can retry incomplete attachment cleanup.
                        group.AttachmentFailed = true;
                        cameras.Add(camera, group);
                        var retained = new CameraAttachment(client, group);
                        group.Attachments.Add(retained); client.attachments.Add(retained);
                        throw new AggregateException("Camera attachment failed and cleanup needs another attempt. Close the client before releasing its resources.", failure, cleanup);
                    }
                    throw;
                }
                cameras.Add(camera, group);
                AttachCallbacks();
            }
            else if (preparedCameraSets.Any(set => !set.IsDisposed && ReferenceEquals(set.primary.group, group)))
                throw new NotSupportedException("This primary camera belongs to a prepared camera set; attach extra views through that set.");
            else if (group.AttachmentFailed)
                throw new InvalidOperationException("An earlier camera attachment still needs cleanup. Close that client before attaching again.");
            else if (!ReferenceEquals(group.Renderer, renderer))
                throw new InvalidOperationException("The camera's renderer changed. Close its existing attachments before attaching it again.");
            else if (!stockInputsOnly && group.Bit == 0)
            {
                // Promote the same feature only after validating the bit. A rejected draw attach does not tear down stock inputs.
                uint bit = DrawBitForCamera();
                group.Runtime.ReserveSharedDrawLayer(bit);
                group.Bit = bit;
            }
            var attachment = new CameraAttachment(client, group);
            group.Attachments.Add(attachment); client.attachments.Add(attachment);
            return attachment;
        }

        private void ValidateGroup(CameraGroup group)
        {
            if (group.AttachmentFailed) throw new InvalidOperationException("Camera attachment cleanup is incomplete. Close its client before registering roots.");
            if (!ReferenceEquals(RendererFor(group.Camera), group.Renderer))
                throw new InvalidOperationException("The camera's renderer changed. Close its attachments before registering more roots.");
        }

        private Registration Register(CameraAttachment attachment, GameObject root, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> mapping, CancellationToken cancellationToken, bool ownedRootScope = false,
            IReadOnlyList<Material> stockCameraMaterials = null, int visibilityLayers = 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!root && stockCameraMaterials == null) throw new ArgumentNullException(nameof(root));
            var group = attachment.group;
            ValidateGroup(group);
            if (root && HasPendingRoot(root))
                throw new InvalidOperationException("This root overlaps a registration whose Unity cleanup is still pending. Wait for HasPendingCleanup to become false.");
            cleanupClient = attachment.client; cleanupAttachment = attachment;
            cancellationToken.ThrowIfCancellationRequested();
            var registration = new Registration(attachment, root);
            cleanupRegistration = registration;
            try
            {
                registration.inner = stockCameraMaterials != null
                    ? group.Runtime.RegisterStockCameraMaterials(result, mapping, stockCameraMaterials, visibilityLayers)
                    : ownedRootScope ? group.Runtime.RegisterOwnedRoot(root, result, mapping)
                    : group.Runtime.Register(root, result, mapping);
                registration.validation = new PreparedRegistrationValidation();
                registration.inner.SetPreparedValidationState(registration.validation);
                attachment.registrations.Add(registration);
                cancellationToken.ThrowIfCancellationRequested();
                registration.validation.Approve(validationPolicy);
                return registration;
            }
            catch (Exception failure)
            {
                if (registration.inner != null)
                {
                    try { registration.Close(); }
                    catch (Exception cleanup) { throw new AggregateException("Registration failed and cleanup needs another attempt. Close the client before unloading its assets.", failure, cleanup); }
                }
                else if (Pending(registration.pending)) PendingRoots.Add(registration);
                throw;
            }
        }

        /// <summary>Returns a detached snapshot of client, camera and ordinary runtime state.</summary>
        /// <remarks>The snapshot contains no Unity objects and does not advance cleanup. Poll HasPendingCleanup outside rendering callbacks to advance retirement. Execution counts are diagnostics, not proof of correct pixels or GPU completion.</remarks>
        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            CheckThread();
            return new Dictionary<string, object> {
                ["Disposed"] = disposed, ["Closing"] = closing, ["ClientCount"] = clients.Count, ["CameraCount"] = CameraCount,
                ["HasPendingCleanup"] = closing && !disposed || pending.Any(value => value) || CurrentCleanupPending || CompatibilityCleanupPending || retainedStockCameraSets.Any(set => set.PendingCleanup), ["ReservedRenderingLayerBits"] = reservedBits,
                ["NativeResourceProviderBorrowed"] = nativeResources != null,
                ["OpenCameraScopes"] = renderCameraScopes.Count, ["ObservedContextScopes"] = renderContextScopes.Count,
                ["ContextCameraRecoveries"] = contextCameraRecoveries, ["RenderScopeError"] = renderScopeError,
                ["SharedRendererFeatures"] = sharedRendererFeatures.Values.Select(lease => new Dictionary<string, object> {
                    ["FeatureId"] = lease.Feature ? lease.Feature.GetInstanceID() : 0,
                    ["CameraCount"] = lease.Feature ? lease.Feature.CameraCount : 0,
                    ["RouteCount"] = lease.Feature ? lease.Feature.RouteCount : 0 }).ToArray(),
                ["CameraSets"] = cameraSets.Select(set => set.GetDiagnostics()).ToArray(),
                ["PreparedCameraSets"] = preparedCameraSets.Select(set => set.GetDiagnostics()).ToArray(),
                ["RetainedStockCameraSets"] = retainedStockCameraSets.Select(set => set.GetDiagnostics()).ToArray(),
                ["Clients"] = clients.Select(client => new Dictionary<string, object> {
                    ["Name"] = client.Name, ["Closing"] = client.closing, ["AttachmentCount"] = client.attachments.Count,
                    ["RegistrationCount"] = client.attachments.Sum(attachment => attachment.registrations.Count),
                    ["CompatibilityRegistrationCount"] = client.compatibilityRegistrations.Count,
                    ["CompatibilityPendingCleanup"] = client.CompatibilityCleanupPending,
                    ["HasPendingCleanup"] = client.closing && !client.disposed || client.CompatibilityCleanupPending || client.pending.Any(value => value) || client.currentPending.Any(value => value != null && !value.IsReleased)
                        || preparedCameraSets.Any(set => set.client == client && set.PendingViews)
                        || client.attachments.SelectMany(attachment => attachment.registrations).Any(registration => registration.PreparedCleanupPending) }).ToArray(),
                ["Cameras"] = cameras.Values.Select(group => new Dictionary<string, object> {
                    ["CameraId"] = group.Camera ? group.Camera.GetInstanceID() : 0, ["RenderingLayerBit"] = group.Bit,
                    ["AttachmentCount"] = group.Attachments.Count, ["AttachmentFailed"] = group.AttachmentFailed,
                    ["Runtime"] = group.Runtime.GetDiagnostics(),
                    ["CurrentForwardRuntime"] = group.CurrentForward?.GetDiagnostics() ?? new Dictionary<string, object>() }).ToArray()
            };
        }

        /// <summary>Closes all clients and releases the host's features and buffers. It never disposes the borrowed provider or caller assets.</summary>
        /// <remarks>Retry while ClientCount is nonzero or cleanup throws; unfinished handles retain ownership. Wait until HasPendingCleanup is false before releasing the provider.
        /// Unity object destruction is deferred. Completed disposal does not prove GPU idle. Use outside rendering callbacks on the creating thread.</remarks>
        public void Dispose()
        {
            if (disposed) return;
            Mutate(() => { closing = true; foreach (var client in clients.ToArray()) client.Close(); disposed = clients.Count == 0; return true; });
            CollectCleanup();
        }

        /// <summary>Owns one consumer's attachments and registrations.</summary>
        public sealed partial class Client : IDisposable
        {
            internal readonly LegacyShaderRuntimeHost host;
            internal readonly List<CameraAttachment> attachments = new List<CameraAttachment>();
            internal readonly List<Object> pending = new List<Object>();
            internal readonly List<PreviewMonoShaderRegistration> currentPending = new List<PreviewMonoShaderRegistration>();
            internal bool disposed, closing;
            internal Client(LegacyShaderRuntimeHost host, string name) { this.host = host; Name = name; }
            /// <summary>Diagnostic label supplied when the client was created.</summary>
            public string Name { get; }
            /// <summary>True after this client has successfully closed all its attachments.</summary>
            public bool IsDisposed { get { host.CheckThread(); return disposed; } }
            /// <summary>True while this client's requested close or deferred destruction remains unfinished.</summary>
            public bool HasPendingCleanup { get { host.CheckThread(); host.CollectCleanup(); return closing && !disposed || host.NativeStockParticleCleanupPending(this) || host.OffscreenCleanupPending(this) || CompatibilityCleanupPending || Pending(pending) || PendingCurrent(currentPending) || host.preparedCameraSets.Any(set => set.client == this && set.PendingViews) || host.retainedStockCameraSets.Any(set => set.client == this && set.PendingCleanup) || attachments.SelectMany(attachment => attachment.registrations).Any(registration => registration.PreparedCleanupPending); } }
            /// <summary>Shares the host's ordinary runtime for this camera.</summary>
            /// <param name="camera">A caller-owned camera. Each distinct camera needs one supplied unused rendering-layer bit.</param>
            /// <returns>An independent attachment; disposing it leaves other attachments active.</returns>
            public CameraAttachment Attach(Camera camera)
                => host.Mutate(() => { CheckOpen(); return host.Attach(this, camera); });
            /// <summary>Shares the camera's stock input service without requiring a compatibility draw layer.</summary>
            /// <remarks>This handle cannot schedule custom draws. Ordinary attachments still reserve and validate a draw layer.
            /// Both routes use the same renderer feature when they share one camera.</remarks>
            public StockCameraAttachment AttachStockCameraInputs(Camera camera)
                => host.Mutate(() => { CheckOpen(); return new StockCameraAttachment(host.Attach(this, camera, stockInputsOnly: true)); });
            internal void CheckOpen() { if (disposed || closing || host.closing) throw new ObjectDisposedException(nameof(Client)); }
            internal void Close()
            {
                if (disposed) return;
                closing = true;
                foreach (var particle in host.nativeStockParticles)
                    if (particle.Owner == this) particle.Close();
                host.CloseOffscreenGraphics(this);
                foreach (var composite in compatibilityRegistrations.ToArray()) composite.CloseOwned();
                if (compatibilityRegistrations.Any(composite => !composite.IsDisposed)) return;
                foreach (var set in host.cameraSets.Where(value => value.client == this).ToArray()) set.Close();
                foreach (var set in host.preparedCameraSets.Where(value => value.client == this).ToArray()) set.Close();
                foreach (var set in host.retainedStockCameraSets.Where(value => value.client == this).ToArray()) set.Close();
                if (host.cameraSets.Any(value => value.client == this && !value.IsDisposed)
                    || host.preparedCameraSets.Any(value => value.client == this && !value.IsDisposed)
                    || host.retainedStockCameraSets.Any(value => value.client == this && !value.IsDisposed)) return;
                foreach (var attachment in attachments.ToArray()) attachment.Close();
                if (attachments.Count != 0) return;
                host.clients.Remove(this); disposed = true;
            }
            /// <summary>Closes only this client's registrations and attachments. Other clients remain active.</summary>
            /// <remarks>Retry until IsDisposed is true. Keep borrowed assets alive until HasPendingCleanup is also false.</remarks>
            public void Dispose() { if (!disposed) host.Mutate(() => { Close(); return true; }); }
        }

        /// <summary>Owns one client's use of a camera and its registrations.</summary>
        public sealed partial class CameraAttachment : IDisposable
        {
            internal readonly Client client;
            internal readonly CameraGroup group;
            internal readonly List<Registration> registrations = new List<Registration>();
            internal readonly List<Object> pending = new List<Object>();
            internal readonly List<PreviewMonoShaderRegistration> currentPending = new List<PreviewMonoShaderRegistration>();
            private bool disposed, closing;
            internal CameraAttachment(Client client, CameraGroup group) { this.client = client; this.group = group; }
            /// <summary>The borrowed camera. It may become unavailable if the caller destroys it too soon.</summary>
            public Camera Camera { get { client.host.CheckThread(); return group.Camera; } }
            /// <summary>True after this attachment has closed its own registrations.</summary>
            public bool IsDisposed { get { client.host.CheckThread(); return disposed; } }
            /// <summary>True while this attachment's requested close or deferred destruction remains unfinished.</summary>
            public bool HasPendingCleanup { get { client.host.CheckThread(); client.host.CollectCleanup(); return closing && !disposed || Pending(pending) || PendingCurrent(currentPending) || registrations.Any(registration => registration.PreparedCleanupPending); } }
            /// <summary>Checks ordinary runtime support for this result. Registration still checks actual native shader and renderer identities.</summary>
            /// <param name="result">A real conversion output.</param>
            /// <param name="reason">Reason for rejection, or null when the check succeeds.</param>
            /// <returns>True when the result's ordinary runtime requirements and exact camera-buffer layouts are supported.</returns>
            public bool CanSupport(BundleConversionResult result, out string reason)
            {
                string failure = null;
                bool supported = client.host.Mutate(() => {
                    CheckOpen(); client.host.ValidateGroup(group);
                    return group.Runtime.CanSupport(result, out failure);
                });
                reason = failure; return supported;
            }

            /// <summary>Checks all current renderer slots, including inactive children, against their complete owning reports.</summary>
            /// <remarks>The full conversion and its complete exact native Shader map remain required. Additional Materials describe
            /// consumer-known non-renderer uses only; registration independently captures the finalized actual root.</remarks>
            public bool CanSupportOwnedRoot(GameObject root, BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, out string reason,
                IEnumerable<Material> additionalMaterials = null)
            {
                string failure = null;
                bool supported = client.host.Mutate(() => {
                    CheckOpen(); client.host.ValidateGroup(group);
                    return group.Runtime.CanSupportOwnedRoot(root, result, shaderReports, out failure, additionalMaterials);
                });
                reason = failure; return supported;
            }

            /// <summary>Registers one finalized owned clone with whole-report selection and per-frame owner guards.</summary>
            /// <remarks>Default Register remains whole-result admission. Retire this handle before renderer, Material-slot or Shader
            /// identity changes. Keep the complete bundle/catalog and all borrowed resources alive through deferred cleanup.</remarks>
            public Registration RegisterOwnedRoot(GameObject consumerOwnedRoot, BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => { CheckOpen(); return client.host.Register(this, consumerOwnedRoot, result,
                    shaderReports, cancellationToken, ownedRootScope: true); });
            /// <summary>Registers a caller-owned clone for this camera without transferring asset ownership.</summary>
            /// <param name="consumerOwnedRoot">A clone created from this conversion output. Other active cameras must not see its layer when it needs runtime services.</param>
            /// <param name="result">The conversion result that owns these reports.</param>
            /// <param name="shaderReports">Optional exact native Shader-to-report map; required for partial or mixed contracts. Never infer it from names or load order.</param>
            /// <param name="cancellationToken">Checked before changes and again after synchronous registration. Cancellation restores the owned changes.</param>
            /// <returns>An independent registration. Dispose it before destroying the clone or unloading its bundle.</returns>
            /// <exception cref="OperationCanceledException">Cancellation was requested; successful rollback leaves no registration.</exception>
            /// <exception cref="AggregateException">Registration rollback failed. The attachment retains ownership so disposal can retry.</exception>
            public Registration Register(GameObject consumerOwnedRoot, BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports = null, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => { CheckOpen(); return client.host.Register(this, consumerOwnedRoot, result, shaderReports, cancellationToken); });

            /// <summary>Prepares reusable stock URP Material copies with camera-scoped inputs without registering renderers.</summary>
            /// <remarks>Supply the complete exact native Shader map and distinct source Materials from that conversion. Only stock
            /// single-pass shaders with supported camera inputs are admitted, including opt-in native pre-transparent depth. Assign borrowed copies
            /// to pooled templates only after success. Their renderers must stay on the declared layers, visible only to this
            /// camera for the registration lifetime. Retire the renderers or remove the copies before closing this handle.
            /// Do not mutate the copies or unload their sources while borrowed.</remarks>
            public Registration RegisterStockCameraMaterials(BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, IReadOnlyList<Material> materials,
                int visibilityLayers, CancellationToken cancellationToken = default)
                => client.host.Mutate(() =>
                {
                    CheckOpen();
                    if (materials == null) throw new ArgumentNullException(nameof(materials));
                    return client.host.Register(this, null, result, shaderReports, cancellationToken,
                        stockCameraMaterials: materials, visibilityLayers: visibilityLayers);
                });
            private void CheckOpen()
            {
                client.CheckOpen();
                if (disposed || closing) throw new ObjectDisposedException(nameof(CameraAttachment));
            }
            internal void Close()
            {
                if (disposed) return;
                closing = true;
                var host = client.host;
                foreach (var registration in registrations.ToArray()) registration.Close();
                if (registrations.Count != 0) return;
                if (exclusiveTrails != null)
                {
                    exclusiveTrails.Close();
                    if (!exclusiveTrails.IsDisposed) return;
                    exclusiveTrails = null;
                }
                host.cleanupClient = client; host.cleanupAttachment = this; host.cleanupRegistration = null;
                if (group.Attachments.Count == 1)
                {
                    host.ClosePreparedCamera(group);
                    group.Runtime.Dispose();
                    host.cameras.Remove(group.Camera);
                }
                group.Attachments.Remove(this); client.attachments.Remove(this); disposed = true;
            }
            /// <summary>Closes this attachment's registrations and releases its camera use. The final attachment releases the shared runtime.</summary>
            /// <remarks>Retry until IsDisposed is true; retain borrowed assets until HasPendingCleanup is also false.</remarks>
            public void Dispose() { if (!disposed) client.host.Mutate(() => { Close(); return true; }); }
        }

        /// <summary>Supplies camera-scoped inputs for stock materials without admitting any renderer-list registrations.</summary>
        public sealed class StockCameraAttachment : IDisposable
        {
            private readonly CameraAttachment attachment;
            internal StockCameraAttachment(CameraAttachment attachment) { this.attachment = attachment; }
            /// <summary>The borrowed camera.</summary>
            public Camera Camera => attachment.Camera;
            /// <summary>True after the attachment retires its registrations.</summary>
            public bool IsDisposed => attachment.IsDisposed;
            /// <summary>True while this attachment's deferred cleanup is pending.</summary>
            public bool HasPendingCleanup => attachment.HasPendingCleanup;
            /// <summary>Checks whether an exact report requests only services this route can supply.</summary>
            /// <remarks>May be called during background preparation. Native Material, queue, camera and combined layout checks still run at registration.</remarks>
            public static bool CanPrepareReport(ShaderConversionReport report, out string reason)
                => SupportContract.ValidateStockCameraReport(report, out _, out reason);
            /// <summary>Prepares stock URP Material copies for the exact conversion reports and camera visibility layers.</summary>
            /// <remarks>Assign the borrowed copies only to renderers visible to this camera on the declared layers. Remove all uses
            /// before closing the registration, and keep the original bundle alive until deferred cleanup has drained. Depth consumers
            /// must remain transparent and must not override the camera depth input on the material or renderer.</remarks>
            public Registration RegisterStockCameraMaterials(BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, IReadOnlyList<Material> materials,
                int visibilityLayers, CancellationToken cancellationToken = default)
                => attachment.RegisterStockCameraMaterials(result, shaderReports, materials, visibilityLayers, cancellationToken);
            /// <summary>Closes only this attachment's registrations.</summary>
            public void Dispose() => attachment.Dispose();
        }

        /// <summary>Owns one reversible registration on one camera.</summary>
        public sealed partial class Registration : IShaderRootRegistration
        {
            internal readonly CameraAttachment attachment;
            internal readonly GameObject root;
            internal LegacyShaderRegistration inner;
            internal readonly List<Object> pending = new List<Object>();
            private bool disposed, closing;
            internal Registration(CameraAttachment attachment, GameObject root)
            { this.attachment = attachment; this.root = root; }
            /// <summary>True after owned renderer changes were restored successfully.</summary>
            public bool IsDisposed { get { attachment.client.host.CheckThread(); return disposed; } }
            /// <summary>Structural audit policy selected for this registration.</summary>
            public PreparedShaderValidationPolicy ValidationPolicy
            {
                get
                {
                    attachment.client.host.CheckThread();
                    return inner?.IsExperimentalPilot == true ? PreparedShaderValidationPolicy.ContinuousDiagnostics
                        : validation?.Policy ?? attachment.client.host.validationPolicy;
                }
            }
            /// <summary>True while this registration's source close or deferred destruction remains unfinished.</summary>
            public bool HasPendingCleanup { get { attachment.client.host.CheckThread(); attachment.client.host.CollectCleanup(); return Pending(pending) || PreparedCleanupPending; } }
            /// <summary>Current ordinary runtime readiness. It does not prove correct pixels or GPU completion.</summary>
            public bool IsReady { get { attachment.client.host.CheckThread(); return !disposed && !closing && (inner == null || inner.IsReady) && PreparedReady; } }
            /// <summary>Current runtime failure, or a disposed-registration reason.</summary>
            public string Error { get { attachment.client.host.CheckThread(); return disposed ? "Registration is disposed." : inner?.Error ?? PreparedError; } }
            /// <summary>Number of owned marker-material copies.</summary>
            public int AppliedMaterialCount { get { attachment.client.host.CheckThread(); return (inner?.AppliedMaterialCount ?? 0) + PreparedMaterialCount; } }
            /// <summary>Successful camera frames servicing this registration.</summary>
            public int BoundFrameCount { get { attachment.client.host.CheckThread(); return PreparedBoundFrames(inner?.BoundFrameCount ?? 0); } }
            /// <summary>Borrows the prepared Material corresponding to an exact source of a stock camera material registration.</summary>
            public Material BorrowStockCameraMaterial(Material source)
            {
                attachment.client.host.CheckThread();
                if (disposed || closing) throw new ObjectDisposedException(nameof(Registration));
                if (inner == null) throw new InvalidOperationException("This registration does not publish stock camera materials.");
                return inner.BorrowStockCameraMaterial(source);
            }
            /// <summary>Registered renderers with a verified single ForwardBase pass.</summary>
            public int LegacyPassRendererCount { get { attachment.client.host.CheckThread(); return inner?.LegacyPassRendererCount ?? 0; } }
            /// <summary>Current-forward camera-role renderers owned by this registration.</summary>
            public int CurrentForwardPassRendererCount { get { attachment.client.host.CheckThread(); return PreparedPassCount; } }
            internal void Close()
            {
                if (disposed) return;
                closing = true;
                using (preparedPlan?.SourceBundle.BeginNativeRetirement())
                {
                    if (preparedCohort != null && !preparedCohort.RetireViewsFor(this)) return;
                    validation?.BeginRetirement();
                    var host = attachment.client.host;
                    host.cleanupClient = attachment.client; host.cleanupAttachment = attachment; host.cleanupRegistration = this;
                    ClosePrepared();
                    inner?.Dispose();
                    ClosePreparedProjection();
                    host.TrackPreparedCleanup(this);
                    attachment.registrations.Remove(this); disposed = true;
                    if (Pending(pending) || PreparedCleanupPending) PendingRoots.Add(this);
                }
            }
            /// <summary>Restores only this registration. The camera and other registrations stay active.</summary>
            /// <remarks>Retry until IsDisposed is true. Keep the clone, bundle and borrowed assets alive until HasPendingCleanup is also false.</remarks>
            public void Dispose() { if (!disposed) attachment.client.host.Mutate(() => { Close(); return true; }); }
        }
    }
}
