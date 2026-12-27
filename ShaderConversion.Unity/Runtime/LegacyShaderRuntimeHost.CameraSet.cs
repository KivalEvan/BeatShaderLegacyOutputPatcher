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
    public sealed partial class LegacyShaderRuntimeHost
    {
        private readonly List<CameraSet> cameraSets = new List<CameraSet>();
        private static readonly List<CameraSetRegistration> PendingCameraSetRoots = new List<CameraSetRegistration>();

        private static bool HasPendingRoot(GameObject root)
            => PendingRoots.Any(value => value.root && (root.transform.IsChildOf(value.root.transform) || value.root.transform.IsChildOf(root.transform)))
                || PendingCameraSetRoots.Any(value => value.root && (root.transform.IsChildOf(value.root.transform) || value.root.transform.IsChildOf(root.transform)))
                || PendingRetainedStockRoots.Any(value => value.Root && (root.transform.IsChildOf(value.Root.transform) || value.Root.transform.IsChildOf(root.transform)));

        public sealed partial class Client
        {
            /// <summary>Creates an explicit ordinary camera cohort with one source publication and one reserved bit.</summary>
            /// <remarks>The primary camera is attached until set disposal. Extra camera handles do not own roots.
            /// Existing single-camera attachments keep their separate contracts. Prepared camera roles are not admitted here.</remarks>
            public CameraSet CreateCameraSet(Camera primaryCamera)
                => host.Mutate(() =>
                {
                    CheckOpen();
                    uint bit = 0;
                    for (int index = 0; index < RenderingLayerCount; index++)
                    {
                        uint candidate = 1u << index;
                        if ((host.reservedBits & candidate) != 0 && !CompatibilityRuntime.IsRenderingLayerClaimed(candidate)) { bit = candidate; break; }
                    }
                    if (bit == 0) throw new InvalidOperationException("All supplied rendering-layer bits are in use.");
                    var set = new CameraSet(this, primaryCamera, bit);
                    host.cameraSets.Add(set); host.AttachCallbacks(); return set;
                });
        }

        /// <summary>One ordinary source cohort, with independently attached camera input and execution contexts.</summary>
        /// <remarks>Mutate on the creating main thread outside rendering callbacks. Cameras and assets remain caller-owned.
        /// Partitions, owned multipass and prepared/native camera-role selections retain their other explicit APIs.</remarks>
        public sealed partial class CameraSet : IDisposable
        {
            internal readonly Client client;
            private readonly CompatibilityRuntime source;
            internal readonly Dictionary<Camera, CameraContext> contexts = new Dictionary<Camera, CameraContext>();
            internal readonly List<CameraSetRegistration> registrations = new List<CameraSetRegistration>();
            private readonly List<Object> pending = new List<Object>();
            internal CameraSetRegistration closingRegistration;
            private Renderer[] gateRenderers = Array.Empty<Renderer>();
            private bool[] gatePrevious = Array.Empty<bool>();
            private RuntimeBufferPlan[] plans = Array.Empty<RuntimeBufferPlan>();
            internal List<ShaderTagId> PassTags { get; private set; } = new List<ShaderTagId>();
            private bool disposed, gated;
            internal bool Closing;
            private RetainedStockCameraSet retainedCompanion;
            internal RetainedStockCameraSet RetainedCompanionForRetirement => retainedCompanion;
            private readonly Dictionary<Camera, RetainedStockCameraSetAttachment> retainedContexts = new Dictionary<Camera, RetainedStockCameraSetAttachment>();
            private int scopeDepth;
            private Camera scopeCamera;
            private long sequence, generation;
            private CameraExecution execution;
            private ExecutionProgress progress;

            internal CameraSet(Client client, Camera primaryCamera, uint bit)
            {
                this.client = client; PrimaryCamera = primaryCamera; RenderingLayerBit = bit;
                source = new CompatibilityRuntime(primaryCamera, bit, client.host.nativeResources,
                    destructionQueued: TrackDestruction, ordinaryCameraSet: true);
                try { AttachContext(primaryCamera); }
                catch { source.Dispose(); throw; }
            }

            /// <summary>Primary camera attached for the lifetime of this set.</summary>
            public Camera PrimaryCamera { get; }
            /// <summary>Reserved rendering-layer bit shared by the set's source and attached views.</summary>
            public uint RenderingLayerBit { get; }
            /// <summary>Whether the set's close operation has released its source and camera contexts.</summary>
            public bool IsDisposed { get { client.host.CheckThread(); return disposed; } }
            /// <summary>Pumps host cleanup and reports whether the set or its retained companion still owns retiring resources.</summary>
            public bool HasPendingCleanup { get { client.host.CheckThread(); client.host.CollectCleanup(); return Closing && !disposed || Pending(pending) || retainedCompanion?.PendingCleanup == true; } }
            /// <summary>The optional borrowed retained owner shares this set's source claim and drains before this set.</summary>
            public RetainedStockCameraSet RetainedStockCompanion { get { client.host.CheckThread(); return retainedCompanion?.Closing == true ? null : retainedCompanion; } }
            /// <summary>Creates or returns the retained owner sharing this set's source claim and attached cameras.</summary>
            /// <remarks>This set owns the companion. Retire individual roots through their registrations and dispose this
            /// set to close shared resources. Every attached camera must support the retained camera contract.</remarks>
            public RetainedStockCameraSet GetOrCreateRetainedStockCompanion()
                => client.host.Mutate(() => { CheckOpen(); return EnsureRetainedCompanion(); });
            internal IEnumerable<string> GlobalWriteNames => source.CameraSetPlans.Select(plan => plan.BindingName)
                .Concat(contexts.Values.SelectMany(context => context.Bindings.AllocatedGlobalWriteNames))
                .Concat(source.RequiresDepth ? new[] { PreparedRetainedStockDepthInput.TextureName } : Array.Empty<string>());
            internal bool RequiresDepth { get; private set; }
            internal bool HasForwardBase { get; private set; }
            internal bool HasOrdinaryShell => PassTags.Count == 2;
            internal bool NeedsFrameService { get; private set; }

            private void TrackDestruction(Object value)
            {
                client.host.TrackDestruction(value); AddPending(client.pending, value); AddPending(pending, value);
                if (closingRegistration != null) AddPending(closingRegistration.pending, value);
            }
            private void CheckOpen()
            {
                client.CheckOpen();
                if (disposed || Closing) throw new ObjectDisposedException(nameof(CameraSet));
            }
            internal void CheckMutation()
            {
                if (scopeDepth != 0 || execution.IsValid) throw new InvalidOperationException("Change camera-set ownership outside camera execution.");
                source.CheckMutation();
            }

            /// <summary>Checks all reports in a conversion result against the ordinary camera-set input and pass contract.</summary>
            /// <remarks>The reason output describes the first unsupported requirement. Camera readiness is checked during use.</remarks>
            public bool CanSupport(BundleConversionResult result, out string reason)
            {
                string failure = null;
                bool supported = client.host.Mutate(() =>
                {
                    CheckOpen();
                    if (!source.CanSupport(result, out failure)) return false;
                    try { foreach (var report in result.Shaders) CompatibilityRuntime.RequireOrdinaryCameraSetReport(report); return true; }
                    catch (NotSupportedException error) { failure = error.Message; return false; }
                });
                reason = failure; return supported;
            }

            /// <summary>Checks the reports selected by the exact root and any additional materials against the ordinary camera-set contract.</summary>
            /// <remarks>The reason output describes the first unsupported requirement. The check leaves registration to the caller.</remarks>
            public bool CanSupportOwnedRoot(GameObject root, BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, out string reason,
                IEnumerable<Material> additionalMaterials = null)
            {
                string failure = null;
                bool supported = client.host.Mutate(() =>
                {
                    CheckOpen();
                    try
                    {
                        var scope = OwnedRootShaderScope.Capture(root, result, shaderReports, additionalMaterials);
                        foreach (var report in scope.Reports) CompatibilityRuntime.RequireOrdinaryCameraSetReport(report);
                        return SupportContract.ValidateReports(scope.Reports, out failure, client.host.nativeResources, false);
                    }
                    catch (NotSupportedException error) { failure = error.Message; return false; }
                });
                reason = failure; return supported;
            }

            /// <summary>Registers the root's exact owned Shader scope for all attached views. Dispose the returned handle before releasing the root or its assets.</summary>
            public CameraSetRegistration RegisterOwnedRoot(GameObject root, BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => RegisterCore(root, result, shaderReports, cancellationToken, true));

            /// <summary>Registers a conversion result and its optional exact native Shader mapping for all attached views.</summary>
            public CameraSetRegistration Register(GameObject root, BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports = null, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => RegisterCore(root, result, shaderReports, cancellationToken, false));

            /// <summary>Publishes exact prepared ordinary pass projections once for every attached camera.</summary>
            public CameraSetRegistration Register(GameObject root, LoadedCurrentUrpForwardBundle bundle, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => RegisterCore(root, bundle?.Prepared.OriginalConversion, bundle?.ShaderReports, cancellationToken, false, bundle));

            /// <summary>Publishes the exact selected ordinary owner scope from a complete loaded bundle.</summary>
            public CameraSetRegistration RegisterOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle, CancellationToken cancellationToken = default)
                => client.host.Mutate(() => RegisterCore(root, bundle?.Prepared.OriginalConversion, bundle?.ShaderReports, cancellationToken, true, bundle));

            /// <summary>Owns exact ordinary drawing arrays and explicitly deferred static descendants across every attached camera.</summary>
            public CameraSetRegistration RegisterOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, PreparedInactiveDescendantPolicy policy,
                CancellationToken cancellationToken = default)
                => client.host.Mutate(() => RegisterCore(root, bundle?.Prepared.OriginalConversion, bundle?.ShaderReports,
                    cancellationToken, true, bundle, authoredForceOff, policy));

            private CameraSetRegistration RegisterCore(GameObject root, BundleConversionResult result,
                IReadOnlyDictionary<Shader, ShaderConversionReport> reports, CancellationToken token, bool ownedRoot, LoadedCurrentUrpForwardBundle ordinaryBundle = null,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff = null,
                PreparedInactiveDescendantPolicy policy = PreparedInactiveDescendantPolicy.RequireAllRenderers,
                PreparedForwardRootPlan suppliedPlan = null)
            {
                CheckOpen(); token.ThrowIfCancellationRequested();
                if (!root) throw new ArgumentNullException(nameof(root));
                if (suppliedPlan != null) suppliedPlan.ClaimRendererGroup(ordinaryBundle, root, PreparedForwardRootPlanKind.OrdinaryCameraSet);
                if (suppliedPlan != null ? HasPendingRendererScope(suppliedPlan.Scope) : HasPendingRoot(root))
                    throw new InvalidOperationException("This root overlaps a registration whose deferred cleanup has not drained.");
                var registration = new CameraSetRegistration(this, root, sequence);
                closingRegistration = registration;
                try
                {
                    if (ordinaryBundle == null) throw new NotSupportedException("Prepare and load exact ordinary private-pass projections before camera-set publication.");
                    if (suppliedPlan != null || policy != PreparedInactiveDescendantPolicy.RequireAllRenderers)
                    {
                        registration.ordinaryPlan = suppliedPlan ?? ordinaryBundle.CreateOrdinaryCameraSetPlan(root, client.host.nativeResources, null, policy);
                        var plan = registration.ordinaryPlan;
                        if (authoredForceOff == null || authoredForceOff.Count != plan.Scope.Renderers.Length
                            || plan.Scope.Renderers.Any(renderer => !authoredForceOff.ContainsKey(renderer)))
                            throw new ArgumentException("Supply the complete renderer forceRenderingOff snapshot from before consumer loading suppression.", nameof(authoredForceOff));
                        plan.DormantStaticDescendants.Apply(authoredForceOff, RenderingLayerBit);
                    }
                    registration.inner = source.RegisterCameraSetRoot(root, ordinaryBundle, ownedRoot, registration.ordinaryPlan);
                    registration.inner.SetPreparedValidationState(registration.validation);
                    retainedCompanion?.ValidateAdmission(null,
                        GlobalWriteNames,
                        source.PassTags);
                    registrations.Add(registration); RefreshSources();
                    token.ThrowIfCancellationRequested();
                    registration.validation.Approve(client.host.validationPolicy); return registration;
                }
                catch (Exception failure)
                {
                    try { registration.Close(); }
                    catch (Exception cleanup)
                    {
                        if (!registrations.Contains(registration)) registrations.Add(registration);
                        if (!PendingCameraSetRoots.Contains(registration)) PendingCameraSetRoots.Add(registration);
                        throw new AggregateException("Camera-set registration failed and cleanup needs another attempt; retain its client and source assets.", failure, cleanup);
                    }
                    throw;
                }
                finally { closingRegistration = null; }
            }

            internal void RefreshSources()
            {
                var passTags = source.PassTags.Select(tag => new ShaderTagId(tag)).ToList();
                var ordinaryTag = new ShaderTagId(PreparedOrdinaryCameraShader.ColorPassTag);
                // Keep the complete tag set visible to mixed-material admission. Each list selects one tag.
                if (passTags.Count > 2 || passTags.Count > 0 && passTags[0] != ordinaryTag
                    || passTags.Count == 2 && passTags[1] != new ShaderTagId(PreparedOrdinaryCameraShader.ShellPassTag))
                    throw new NotSupportedException("Ordinary camera sets require the private body tag before any shell tag.");
                gateRenderers = registrations.SelectMany(value => value.inner.CameraSetRenderers).Distinct().ToArray();
                gatePrevious = new bool[gateRenderers.Length];
                plans = source.CameraSetPlans; PassTags = passTags;
                RequiresDepth = source.RequiresDepth; HasForwardBase = source.HasForwardBase;
                if (retainedCompanion != null && !retainedCompanion.IsDisposed) retainedCompanion.Refresh();
                NeedsFrameService = registrations.Any(value => value.inner?.NeedsFrameService == true);
                generation++;
            }

            /// <summary>Attaches an extra view without registering or republishing any source root.</summary>
            public CameraSetAttachment Attach(Camera camera)
                => client.host.Mutate(() => { CheckOpen(); return new CameraSetAttachment(this, AttachContext(camera)); });

            private CameraContext AttachContext(Camera camera)
            {
                var renderer = RendererFor(camera);
                if (contexts.TryGetValue(camera, out var existing))
                {
                    if (!ReferenceEquals(existing.Renderer, renderer)) throw new InvalidOperationException("Detach the old camera context before changing its renderer.");
                    existing.Users++; return existing;
                }
                PinnedUrpContract.ValidateRenderer(renderer, false);
                RequirePrivateTagExclusion(renderer);
                var context = new CameraContext(camera, renderer);
                context.Dispatcher = client.host.AttachShaderCameraPasses(renderer, camera, new OrdinaryCameraSetPasses(this, camera));
                contexts.Add(camera, context); generation++;
                try
                {
                    if (retainedCompanion != null && !retainedCompanion.IsDisposed && camera != PrimaryCamera)
                        retainedContexts.Add(camera, new RetainedStockCameraSetAttachment(retainedCompanion, retainedCompanion.AddView(camera)));
                    return context;
                }
                catch { ReleaseContext(context); throw; }
            }

            internal RetainedStockCameraSetRegistration RegisterRetainedGroup(LoadedCurrentUrpForwardBundle bundle,
                RetainedStockRootPlan plan, IReadOnlyDictionary<Renderer, bool> authoredForceOff,
                IReadOnlyDictionary<Renderer, uint> authoredMasks, CancellationToken token)
            {
                if (authoredMasks == null || plan.Scope.Renderers.Any(renderer => !authoredMasks.ContainsKey(renderer)))
                    throw new NotSupportedException("Composed retained groups require the exact complete parent native-mask snapshot from before staging.");
                var companion = client.host.Mutate(() => { CheckOpen(); return EnsureRetainedCompanion(); });
                return companion.RegisterPreparedRendererGroup(bundle, plan, authoredForceOff, authoredMasks, token);
            }
            private RetainedStockCameraSet EnsureRetainedCompanion()
            {
                var retainedTag = new ShaderTagId(PreparedRetainedStockCameraShader.ColorPassTag);
                if (new ShaderTagId(PreparedOrdinaryCameraShader.ColorPassTag) == retainedTag
                    || new ShaderTagId(PreparedOrdinaryCameraShader.ShellPassTag) == retainedTag)
                    throw new NotSupportedException("Ordinary and retained private pass domains collide.");
                if (retainedCompanion != null && !retainedCompanion.IsDisposed)
                {
                    if (retainedCompanion.Closing) throw new NotSupportedException("The retained companion is still draining a previous admission.");
                    return retainedCompanion;
                }
                foreach (var context in retainedContexts.Values) context.Close(); retainedContexts.Clear();
                retainedCompanion = new RetainedStockCameraSet(client, PrimaryCamera, RenderingLayerBit,
                    RetainedStockFailureIsolationPolicy.QuarantineRootBeforeCull, source, this);
                client.host.retainedStockCameraSets.Add(retainedCompanion); client.host.AttachCallbacks();
                try
                {
                    retainedCompanion.AddView(PrimaryCamera);
                    foreach (var context in contexts.Values.Where(context => context.Camera != PrimaryCamera))
                        retainedContexts.Add(context.Camera, new RetainedStockCameraSetAttachment(retainedCompanion, retainedCompanion.AddView(context.Camera)));
                    return retainedCompanion;
                }
                catch
                {
                    retainedCompanion.Close(); throw;
                }
            }
            internal bool RetainedContextRequiresReattachment(Camera camera)
                => retainedContexts.TryGetValue(camera, out var retained) && retained.RequiresReattachment;

            private static void RequirePrivateTagExclusion(ScriptableRenderer renderer)
            {
                const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var passType = typeof(UniversalRenderer).Assembly.GetType("UnityEngine.Rendering.Universal.Internal.DrawObjectsPass", true);
                var tagsField = passType.GetField("m_ShaderTagIdList", fields);
                if (tagsField?.FieldType != typeof(List<ShaderTagId>)) throw new NotSupportedException("The pinned stock color-list tag owner changed.");
                foreach (string name in new[] { "m_RenderOpaqueForwardPass", "m_RenderOpaqueForwardOnlyPass", "m_RenderOpaqueForwardWithRenderingLayersPass", "m_RenderTransparentForwardPass" })
                {
                    var field = typeof(UniversalRenderer).GetField(name, fields);
                    if (field == null || !passType.IsAssignableFrom(field.FieldType)) throw new NotSupportedException("The pinned stock color-pass owner changed: " + name);
                    var pass = field.GetValue(renderer);
                    if (pass == null) continue;
                    var tags = (List<ShaderTagId>)tagsField.GetValue(pass);
                    if (tags == null || tags.Any(tag => tag.name == PreparedOrdinaryCameraShader.ColorPassTag || tag.name == PreparedOrdinaryCameraShader.ShellPassTag))
                        throw new NotSupportedException("Stock color lists must exclude the private ordinary camera-set tag.");
                }
            }

            internal static ScriptableRenderer CurrentRenderer(Camera camera)
            {
                if (!camera) return null;
                var settings = camera.GetComponent<UniversalAdditionalCameraData>();
                return settings ? settings.scriptableRenderer
                    : (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset)?.GetRenderer(-1);
            }

            internal void ReleaseContext(CameraContext context)
            {
                if (context.Retired) return;
                if (context.Users > 1) { context.Users--; return; }
                if (retainedContexts.TryGetValue(context.Camera, out var retained))
                { retained.Close(); retainedContexts.Remove(context.Camera); }
                // Retain the final context until every cleanup step succeeds so disposal can retry.
                context.Bindings.Dispose();
                context.Dispatcher.Dispose();
                context.Users = 0; context.Retired = true; contexts.Remove(context.Camera); generation++;
            }

            private void Gate()
            {
                if (gated) return;
                for (int index = 0; index < gateRenderers.Length; index++)
                    if (gateRenderers[index]) { gatePrevious[index] = gateRenderers[index].forceRenderingOff; gateRenderers[index].forceRenderingOff = true; }
                gated = true;
            }
            private void RestoreGate()
            {
                if (!gated) return;
                for (int index = 0; index < gateRenderers.Length; index++)
                    if (gateRenderers[index]) gateRenderers[index].forceRenderingOff = gatePrevious[index];
                gated = false;
                foreach (var registration in registrations) registration.MaintainOwnedSuppression();
            }

            internal void BeginCamera(Camera camera)
            {
                if (disposed || Closing || !NeedsFrameService) return;
                if (scopeDepth++ != 0)
                {
                    if (execution.IsValid) Fail(execution, new NotSupportedException("Camera-set executions cannot overlap or nest."));
                    Gate(); return;
                }
                scopeCamera = camera;
                if (!contexts.TryGetValue(camera, out var context) || context.Retired) { Gate(); return; }
                execution = new CameraExecution(context, ++sequence, generation);
                context.LastError = null;
                try
                {
                    if (!ReferenceEquals(CurrentRenderer(camera), context.Renderer))
                        throw new NotSupportedException("The camera renderer changed; detach and reattach this view.");
                    if (!context.Dispatcher.IsActive)
                        throw new NotSupportedException("The camera-set renderer feature is unavailable or inactive.");
                }
                catch (Exception error) { Fail(execution, error); }
            }

            internal void EndCamera(Camera camera)
            {
                if (scopeDepth == 0) return;
                if (--scopeDepth != 0) return;
                if (execution.IsValid)
                {
                    if (camera != scopeCamera) Fail(execution, new NotSupportedException("Camera-set execution ended with another camera identity."));
                    if (!progress.Failed && NeedsFrameService && !progress.Completed)
                        Fail(execution, new NotSupportedException("This camera did not complete both ordinary input/draw phases."));
                    execution = default; progress = default;
                }
                RestoreGate(); scopeCamera = null;
            }

            internal void PreCull(ScriptableRenderer renderer, in CameraData camera)
            {
                var current = Current(camera.camera, renderer);
                if (!current.IsValid) return;
                try
                {
                    if (camera.renderType != CameraRenderType.Base)
                        throw new NotSupportedException("Ordinary camera sets require a Base camera.");
                    if (camera.xr.enabled && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2
                        || camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2DArray || camera.cameraTargetDescriptor.volumeDepth != 2))
                        throw new NotSupportedException("XR support requires a paired single-pass Texture2DArray camera.");
                    if (!camera.xr.enabled && camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2D)
                        throw new NotSupportedException("The mono camera must retain its native Texture2D target.");
                    source.ValidateCameraSetSources();
                    if (execution.Matches(current)) progress.PreCullReady = true;
                }
                catch (Exception error) { Fail(current, error); }
            }

            internal CameraExecution Current(Camera camera, ScriptableRenderer renderer)
                => !Closing && execution.IsValid && !progress.Failed && scopeDepth == 1
                    && execution.Context.Camera == camera && ReferenceEquals(execution.Context.Renderer, renderer) ? execution : default;

            internal bool Authorize(CameraExecution current)
                => !disposed && !Closing && execution.Matches(current) && !progress.Failed
                    && progress.PreCullReady && current.Generation == generation && scopeDepth == 1 && !current.Context.Retired;

            internal void RecordPhase(CameraExecution current, bool transparent)
            {
                if (!Authorize(current)) throw new NotSupportedException("The ordinary camera graph lost its exact live camera execution.");
                if (transparent ? progress.TransparentRecorded : progress.OpaqueRecorded)
                    throw new NotSupportedException("This camera execution recorded an ordinary phase twice.");
                if (transparent) progress.TransparentRecorded = true; else progress.OpaqueRecorded = true;
            }

            internal void Bind(CameraExecution current, CommandBuffer command, UniversalCameraData camera, bool flipped)
            {
                if (!Authorize(current) || camera.camera != current.Context.Camera || !ReferenceEquals(camera.renderer, current.Context.Renderer))
                    throw new NotSupportedException("The ordinary input upload lost its exact camera execution.");
                source.BindCameraSetInputs(command, camera, flipped, current.Context.Bindings, plans);
                current.Context.LastStereo = camera.xr.enabled; current.Context.LastInputToken = current.Token;
                if (source.HasCameraSetNativeResources) current.Context.LastNativeResourceToken = current.Token;
            }

            internal DrawingSettings PrepareNativePerObject(DrawingSettings settings, UniversalRenderingData rendering)
                => source.PrepareNativePerObject(settings, rendering);
            internal void ValidateNativePerObject(CameraExecution current, bool transparent)
            {
                if (!Authorize(current)) throw new NotSupportedException("The native object inputs lost their exact camera execution.");
                source.ValidateNativePerObject(transparent); current.Context.LastNativeObjectToken = current.Token;
            }
            internal void CompletePhase(CameraExecution current, bool transparent)
            {
                if (!Authorize(current) || current.Context.LastInputToken != current.Token)
                    throw new NotSupportedException("The ordinary phase has no matching camera input upload.");
                if (transparent)
                {
                    if (!progress.OpaqueCompleted) throw new NotSupportedException("Transparent completion has no matching opaque execution.");
                    progress.Completed = true; current.Context.LastCompletedToken = current.Token;
                    current.Context.LastCompletedFrame = Time.frameCount; current.Context.Frames++;
                    foreach (var registration in registrations) registration.RecordFrame(current.Context.Camera, current.Token);
                }
                else progress.OpaqueCompleted = true;
            }
            internal void Fail(CameraExecution current, Exception error)
            {
                if (!execution.Matches(current)) return;
                progress.Failed = true; current.Context.LastError = error.ToString(); current.Context.LastCompletedFrame = -1;
                Gate();
            }

            /// <summary>Returns a snapshot of the set's registrations, reserved bit and per-camera execution diagnostics.</summary>
            public IReadOnlyDictionary<string, object> GetDiagnostics()
            {
                client.host.CheckThread();
                return new Dictionary<string, object> { ["Disposed"] = disposed, ["RenderingLayerBit"] = RenderingLayerBit,
                    ["PrimaryCameraId"] = PrimaryCamera ? PrimaryCamera.GetInstanceID() : 0,
                    ["RetainedCompanion"] = retainedCompanion?.GetDiagnostics(),
                    ["RegistrationCount"] = registrations.Count, ["AppliedMaterialCount"] = registrations.Sum(value => value.AppliedMaterialCount), ["RendererFeatureCount"] = contexts.Values.Select(context => context.Dispatcher.Feature).Distinct().Count(),
                    ["ExecutionSequence"] = sequence, ["OpenCameraScopes"] = scopeDepth,
                    ["Cameras"] = contexts.Values.Select(context => context.Diagnostics()).ToArray() };
            }

            internal void Close()
            {
                if (disposed) return;
                Closing = true;
                foreach (var registration in registrations.ToArray()) registration.Close();
                retainedCompanion?.Close();
                if (retainedCompanion != null && (!retainedCompanion.IsDisposed || retainedCompanion.PendingCleanup)) return;
                foreach (var context in contexts.Values.ToArray()) { context.Users = 1; ReleaseContext(context); }
                source.Dispose(); client.host.cameraSets.Remove(this); disposed = true;
            }
            /// <summary>Closes the set and its root and view registrations. Keep borrowed objects alive while cleanup is pending.</summary>
            public void Dispose() { if (!disposed) client.host.Mutate(() => { Close(); return true; }); }

            internal sealed class CameraContext
            {
                internal readonly Camera Camera;
                internal readonly ScriptableRenderer Renderer;
                internal readonly CameraBindings Bindings = new CameraBindings();
                internal LegacyCameraSetRendererFeature.Attachment Dispatcher;
                internal int Users = 1, Frames, LastCompletedFrame = -1;
                internal long LastCompletedToken, LastInputToken, LastNativeObjectToken, LastNativeResourceToken;
                internal bool Retired, LastStereo;
                internal string LastError;
                internal UrpCameraDepthFrame.DiagnosticSnapshot? Depth;
                internal CameraContext(Camera camera, ScriptableRenderer renderer) { Camera = camera; Renderer = renderer; }
                internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
                {
                    ["CameraId"] = Camera ? Camera.GetInstanceID() : 0, ["CameraName"] = Camera ? Camera.name : null,
                    ["Retired"] = Retired, ["Users"] = Users, ["Frames"] = Frames, ["LastCompletedFrame"] = LastCompletedFrame,
                    ["LastCompletedToken"] = LastCompletedToken, ["LastInputToken"] = LastInputToken,
                    ["LastNativeObjectToken"] = LastNativeObjectToken, ["LastFrameWasStereo"] = LastStereo,
                    ["LastNativeResourceToken"] = LastNativeResourceToken,
                    ["SharedRendererFeatureId"] = Dispatcher?.Feature ? Dispatcher.Feature.GetInstanceID() : 0,
                    ["SharedRendererCameraCount"] = Dispatcher?.Feature ? Dispatcher.Feature.CameraCount : 0,
                    ["SharedRendererRouteCount"] = Dispatcher?.Feature ? Dispatcher.Feature.RouteCount : 0,
                    ["Error"] = LastError, ["DepthDescriptor"] = Depth?.ToDictionary(), ["Aliases"] = Bindings.GetDiagnostics()
                };
            }
            // RenderGraph callbacks take the immutable identity by value. Progress lives only
            // on this camera set and cannot be read or changed by a retired recording.
            private struct ExecutionProgress
            {
                internal bool Failed, PreCullReady, OpaqueRecorded, TransparentRecorded, OpaqueCompleted, Completed;
            }
            internal readonly struct CameraExecution
            {
                internal readonly CameraContext Context;
                internal readonly long Token, Generation;
                internal bool IsValid => Context != null;
                internal bool Matches(CameraExecution other) => IsValid && Token == other.Token && Generation == other.Generation
                    && ReferenceEquals(Context, other.Context);
                internal CameraExecution(CameraContext context, long token, long generation) { Context = context; Token = token; Generation = generation; }
            }
        }

        /// <summary>Owns an attachment to an additional camera in an ordinary camera set.</summary>
        public sealed class CameraSetAttachment : IDisposable
        {
            private readonly CameraSet set;
            private readonly CameraSet.CameraContext context;
            private bool disposed;
            internal CameraSetAttachment(CameraSet set, CameraSet.CameraContext context) { this.set = set; this.context = context; }
            /// <summary>Camera borrowed by this attachment.</summary>
            public Camera Camera => context.Camera;
            /// <summary>Whether this handle or its underlying camera context has retired.</summary>
            public bool IsDisposed => disposed || context.Retired;
            /// <summary>True when renderer identity changed. Retire this handle, drain cleanup, and attach the view again outside rendering.</summary>
            public bool RequiresReattachment { get { set.client.host.CheckThread(); return !IsDisposed && (!ReferenceEquals(CameraSet.CurrentRenderer(context.Camera), context.Renderer)
                || set.RetainedContextRequiresReattachment(context.Camera)); } }
            /// <summary>Whether cleanup is still pending anywhere in the owning set.</summary>
            public bool HasPendingCleanup => set.HasPendingCleanup;
            /// <summary>Returns a snapshot of the attached camera's execution, depth and binding diagnostics.</summary>
            public IReadOnlyDictionary<string, object> GetDiagnostics() { set.client.host.CheckThread(); return context.Diagnostics(); }
            /// <summary>Releases this handle's use of the view. The shared context is retired when its final use is released.</summary>
            public void Dispose()
            {
                if (IsDisposed) return;
                set.client.host.Mutate(() => { set.ReleaseContext(context); disposed = true; return true; });
            }
        }

        /// <summary>Owns one source root's ordinary bindings across the camera set.</summary>
        public sealed class CameraSetRegistration : IShaderRootRegistration
        {
            private readonly CameraSet set;
            internal RetainedStockCameraSet RetainedCompanionForRetirement => set.RetainedCompanionForRetirement;
            internal readonly GameObject root;
            internal CompatibilityRuntime.Registration inner;
            internal PreparedForwardRootPlan ordinaryPlan;
            internal readonly List<Object> pending = new List<Object>();
            internal readonly PreparedRegistrationValidation validation = new PreparedRegistrationValidation();
            private readonly Dictionary<Camera, int> frames = new Dictionary<Camera, int>();
            private readonly long admissionToken;
            private bool disposed;
            internal CameraSetRegistration(CameraSet set, GameObject root, long admissionToken)
            { this.set = set; this.root = root; this.admissionToken = admissionToken; }
            /// <summary>Whether this root's registration has been closed.</summary>
            public bool IsDisposed => disposed;
            /// <summary>Pumps cleanup and reports whether this root's owned objects still await destruction.</summary>
            public bool HasPendingCleanup { get { set.client.host.CheckThread(); set.client.host.CollectCleanup(); return Pending(pending); } }
            /// <summary>Validation policy in effect for this root registration.</summary>
            public PreparedShaderValidationPolicy ValidationPolicy => validation.Policy;
            /// <summary>Whether this root is ready for the set's primary camera.</summary>
            public bool IsReady => IsReadyFor(set.PrimaryCamera);
            /// <summary>Current error for the primary camera, or null when none has been recorded.</summary>
            public string Error => ErrorFor(set.PrimaryCamera);
            /// <summary>Number of material copies currently owned for this root.</summary>
            public int AppliedMaterialCount => inner?.MaterialCopyCount ?? 0;
            /// <summary>Completed binding frame count for the primary camera.</summary>
            public int BoundFrameCount => BoundFrameCountFor(set.PrimaryCamera);
            /// <summary>Number of renderer occurrences assigned to legacy passes.</summary>
            public int LegacyPassRendererCount => inner?.LegacyPassRendererCount ?? 0;
            /// <summary>Always zero. The ordinary camera-set route owns legacy passes.</summary>
            public int CurrentForwardPassRendererCount => 0;
            /// <summary>Checks source readiness and camera attachment. Routes that use frame services also require a fresh completed publication for that camera.</summary>
            public bool IsReadyFor(Camera camera)
            {
                set.client.host.CheckThread();
                return !disposed && inner?.CameraSetSourceReady == true && set.contexts.TryGetValue(camera, out var context)
                    && !context.Retired && context.Camera && context.Camera.isActiveAndEnabled
                    && (!inner.NeedsFrameService || context.LastError == null && context.LastCompletedToken > admissionToken
                        && context.LastCompletedFrame >= Time.frameCount - 1 && BoundFrameCountFor(camera) > 0);
            }
            /// <summary>Returns a root error, the selected camera's last error, or null when no error is recorded for that view.</summary>
            public string ErrorFor(Camera camera)
            {
                set.client.host.CheckThread();
                if (disposed) return "Registration is disposed.";
                if (inner?.CameraSetSourceError != null) return inner.CameraSetSourceError;
                return set.contexts.TryGetValue(camera, out var context) ? context.LastError : "Camera is not attached to this set.";
            }
            /// <summary>Counts this root's completed binding frames for the specified camera. An unrecorded camera returns zero.</summary>
            public int BoundFrameCountFor(Camera camera) { set.client.host.CheckThread(); return frames.TryGetValue(camera, out int count) ? count : 0; }
            internal void RecordFrame(Camera camera, long token)
            {
                if (!disposed && inner.NeedsFrameService && token > admissionToken)
                    frames[camera] = BoundFrameCountFor(camera) + 1;
            }
            /// <summary>Reasserts suppression owned by this registration on Unity's main thread.</summary>
            public void MaintainOwnedSuppression() { set.client.host.CheckThread(); if (!disposed) inner?.MaintainCameraSetSuppression(); }
            /// <summary>Returns the owning camera set's diagnostic snapshot, including all attached views.</summary>
            public IReadOnlyDictionary<string, object> GetDiagnostics() => set.GetDiagnostics();
            internal void Close()
            {
                if (disposed) return;
                validation.BeginRetirement(); set.closingRegistration = this;
                try
                {
                    if (inner != null) inner.Dispose(); else ordinaryPlan?.DormantStaticDescendants.Retire();
                    set.registrations.Remove(this); set.RefreshSources(); disposed = true;
                }
                finally { set.closingRegistration = null; }
                if (Pending(pending)) PendingCameraSetRoots.Add(this);
            }
            /// <summary>Retires this source root and its owned bindings. Keep the borrowed root and assets alive through pending cleanup.</summary>
            public void Dispose() { if (!disposed) set.client.host.Mutate(() => { Close(); return true; }); }
        }
    }
}
