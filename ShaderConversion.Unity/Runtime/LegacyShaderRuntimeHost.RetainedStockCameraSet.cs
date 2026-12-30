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
        private readonly List<RetainedStockCameraSet> retainedStockCameraSets = new List<RetainedStockCameraSet>();
        private static readonly List<RetainedStockCameraSetRegistration> PendingRetainedStockRoots = new List<RetainedStockCameraSetRegistration>();
        private static readonly Dictionary<Camera, RetainedStockCameraView> RetainedStockCameraClaims = new Dictionary<Camera, RetainedStockCameraView>();
        private static readonly Dictionary<Renderer, (RetainedStockCameraView View, RetainedStockCameraHelper Helper)> RetainedStockHelperClaims
            = new Dictionary<Renderer, (RetainedStockCameraView, RetainedStockCameraHelper)>();

        internal static void ClaimRetainedStockHelper(RetainedStockCameraHelper helper, RetainedStockCameraView view)
            => RetainedStockHelperClaims.Add(helper.Renderer, (view, helper));
        internal static void ReleaseRetainedStockHelper(RetainedStockCameraHelper helper, RetainedStockCameraView view)
        {
            if (ReferenceEquals(helper.Renderer, null)) return;
            if (RetainedStockHelperClaims.TryGetValue(helper.Renderer, out var actual)
                && ReferenceEquals(actual.View, view) && ReferenceEquals(actual.Helper, helper))
                RetainedStockHelperClaims.Remove(helper.Renderer);
        }
        internal static Renderer BorrowedMappedSource(Renderer renderer, int slot, Material material)
            => RetainedStockHelperClaims.TryGetValue(renderer, out var claim) && ReferenceEquals(claim.Helper.Renderer, renderer)
                && claim.Helper.BorrowsMappedSlot(slot, material) ? claim.Helper.Source.Source : null;

        private static void RequireRetainedStockPrivateTagClosure(bool preparedCapture)
        {
            var mode = new ShaderTagId("LightMode");
            var retainedTag = new ShaderTagId(PreparedRetainedStockCameraShader.ColorPassTag);
            var captureTag = preparedCapture ? new ShaderTagId(PreviewNativeStockTagHandoff.CameraPassTag(0)) : default;
            var shaderTags = new Dictionary<Shader, bool>();
            var materials = new List<Material>();
            foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!renderer || !renderer.gameObject.scene.IsValid()) continue;
                renderer.GetSharedMaterials(materials);
                if (ExposesPrivateTag()
                    && !OwnsRetainedStockParticle(renderer) && !OwnsRetainedStockSkinned(renderer) && (!RetainedStockHelperClaims.TryGetValue(renderer, out var owner)
                    || !RetainedStockCameraClaims.TryGetValue(owner.View.Camera, out var cameraOwner) || !ReferenceEquals(cameraOwner, owner.View)))
                    throw new NotSupportedException("An unowned scene renderer exposes the reserved retained stock color tag; the complete native tag domain is not owned.");
            }

            bool ExposesPrivateTag()
            {
                foreach (var material in materials)
                {
                    var shader = material ? material.shader : null;
                    if (shader && HasPrivateTag(shader)) return true;
                }
                return false;
            }

            bool HasPrivateTag(Shader shader)
            {
                if (shaderTags.TryGetValue(shader, out bool hasTag)) return hasTag;
                for (int sub = 0; sub < shader.subshaderCount; sub++)
                {
                    int passes = shader.GetPassCountInSubshader(sub);
                    for (int pass = 0; pass < passes; pass++)
                    {
                        var tag = shader.FindPassTagValue(sub, pass, mode);
                        if (tag != retainedTag && (!preparedCapture || tag != captureTag)) continue;
                        shaderTags.Add(shader, true);
                        return true;
                    }
                }
                shaderTags.Add(shader, false);
                return false;
            }
        }

        public sealed partial class Client
        {
            /// <summary>Creates an explicit retained stock-color cohort with private full-array Materials for each camera.</summary>
            /// <remarks>This candidate uses native conditional stock dispatch. Cameras, meshes, source Materials and bundles remain borrowed.</remarks>
            public RetainedStockCameraSet CreateRetainedStockCameraSet(Camera primaryCamera)
                => CreateRetainedStockCameraSet(primaryCamera, RetainedStockFailureIsolationPolicy.StrictView);

            /// <summary>Creates a retained stock cohort with an explicit before-cull failure scope.</summary>
            /// <remarks>Root isolation keeps the failed source claimed and suppressed until caller disposal; it never supplies missing inputs.</remarks>
            public RetainedStockCameraSet CreateRetainedStockCameraSet(Camera primaryCamera, RetainedStockFailureIsolationPolicy failureIsolationPolicy)
                => host.Mutate(() =>
                {
                    CheckOpen(); uint bit = 0;
                    for (int index = 0; index < RenderingLayerCount; index++)
                    {
                        uint candidate = 1u << index;
                        if ((host.reservedBits & candidate) != 0 && !CompatibilityRuntime.IsRenderingLayerClaimed(candidate)) { bit = candidate; break; }
                    }
                    if (bit == 0) throw new InvalidOperationException("All supplied rendering-layer bits are in use.");
                    var set = new RetainedStockCameraSet(this, primaryCamera, bit, failureIsolationPolicy);
                    host.retainedStockCameraSets.Add(set); host.AttachCallbacks();
                    try { set.AddView(primaryCamera); return set; }
                    catch (Exception failure)
                    {
                        try { set.Close(); }
                        catch (Exception cleanup) { throw new AggregateException("Retained stock camera creation and cleanup failed; close the client before releasing borrowed resources.", failure, cleanup); }
                        throw;
                    }
                });
        }

        /// <summary>Owns one source suppression/reservation lease and independent retained stock-color camera views.</summary>
        /// <remarks>Use outside rendering callbacks on the host's creating thread. Structural source changes require retirement.
        /// Extra views are existing Base mono cameras; unknown cameras are gated before native culling.</remarks>
        public sealed partial class RetainedStockCameraSet : IDisposable
        {
            internal readonly Client client;
            internal readonly CompatibilityRuntime source;
            internal INativeShaderResources LightSource => client.host.nativeResources;
            internal readonly Dictionary<Camera, RetainedStockCameraView> views = new Dictionary<Camera, RetainedStockCameraView>();
            internal readonly List<RetainedStockCameraSetRegistration> registrations = new List<RetainedStockCameraSetRegistration>();
            private readonly List<Object> pending = new List<Object>();
            private readonly Stack<(Camera Camera, RetainedStockCameraView View, long Token)> scopes = new Stack<(Camera, RetainedStockCameraView, long)>();
            internal RetainedStockCameraSetRegistration cleanupRoot;
            private long generation;
            private int retirementBatchDepth;
            private bool refreshPending;
            private readonly List<RetainedStockCameraSetRegistration> rootQuarantines = new List<RetainedStockCameraSetRegistration>();
            internal RetainedStockCameraView CurrentParticleView => scopes.Count == 1 ? scopes.Peek().View : null;
            internal bool HasOpenCameraScopes => scopes.Count != 0;
            private bool disposed, closing;
            private readonly bool ownsSource;
            internal readonly CameraSet OrdinaryOwner;
            internal bool Closing => closing;
            internal CameraGroup ExclusiveParent;
            internal const string ParentStockConflict = "The primary camera already owns its native transparent stock handoff.";
            internal bool ParentTransparentStockInUse => ExclusiveParent?.CurrentForward?.HasCurrentTransparentStock == true;
            internal RetainedStockCameraSet(Client client, Camera camera, uint bit, RetainedStockFailureIsolationPolicy failureIsolationPolicy,
                CompatibilityRuntime sharedSource = null, CameraSet ordinaryOwner = null)
            {
                if (failureIsolationPolicy != RetainedStockFailureIsolationPolicy.StrictView
                    && failureIsolationPolicy != RetainedStockFailureIsolationPolicy.QuarantineRootBeforeCull)
                    throw new ArgumentOutOfRangeException(nameof(failureIsolationPolicy));
                FailureIsolationPolicy = failureIsolationPolicy;
                this.client = client; PrimaryCamera = camera; RenderingLayerBit = bit;
                ownsSource = sharedSource == null; OrdinaryOwner = ordinaryOwner;
                source = sharedSource ?? new CompatibilityRuntime(camera, bit, client.host.nativeResources, destructionQueued: TrackDestruction, ordinaryCameraSet: true);
            }
            /// <summary>Primary camera owned by the set's attachment for its lifetime.</summary>
            public Camera PrimaryCamera { get; }
            /// <summary>Policy that determines whether a failing root can be quarantined independently before culling.</summary>
            public RetainedStockFailureIsolationPolicy FailureIsolationPolicy { get; }
            /// <summary>True while at least one failed root is isolated; this is not complete fixture readiness.</summary>
            public bool IsDegraded => registrations.Any(root => root.QuarantinePending || root.IsQuarantined);
            /// <summary>Reserved rendering-layer bit shared by the retained source and its attached views.</summary>
            public uint RenderingLayerBit { get; }
            /// <summary>Whether close and deferred cleanup have fully retired this set.</summary>
            public bool IsDisposed { get { client.host.CheckThread(); return disposed; } }
            /// <summary>Pumps host cleanup and reports whether views, quarantines or other owned resources are still retiring.</summary>
            public bool HasPendingCleanup { get { client.host.CheckThread(); client.host.CollectCleanup(); return PendingCleanup; } }
            internal bool PendingCleanup => closing && !disposed || rootQuarantines.Count != 0 || pending.Any(value => value) || registrations.Any(root => root.Closing)
                || views.Values.Any(view => view.Closing || view.IsInCameraScope);

            internal void CheckMutation()
            {
                if (scopes.Count == 0)
                    foreach (var view in views.Values) if (view.IsInCameraScope) view.EndCamera();
                if (scopes.Count != 0 || RetainedStockCameraClaims.Values.Any(view => view.IsInCameraScope || view.Feature.HasOpenNativeLease))
                    throw new InvalidOperationException("Change retained stock ownership only after every camera/native scope has closed.");
                source.CheckMutation();
            }
            private void CheckOpen()
            { client.CheckOpen(); if (closing || disposed) throw new ObjectDisposedException(nameof(RetainedStockCameraSet)); }
            private void TrackDestruction(Object value)
            {
                client.host.TrackDestruction(value); AddPending(client.pending, value); AddPending(pending, value);
                if (cleanupRoot != null) AddPending(cleanupRoot.pending, value);
            }
            internal void DestroyOwnedObject(Object value)
            { if (value) { TrackDestruction(value); Object.Destroy(value); } }

            internal RetainedStockCameraView AddView(Camera camera, PreviewMonoShaderRuntime preparedView = null)
            {
                if (!camera || views.ContainsKey(camera)) throw new ArgumentException("Attach each distinct live retained stock camera once.");
                if (RetainedStockCameraClaims.ContainsKey(camera)) throw new NotSupportedException("This actual camera already has a retained stock cohort; drain it before attaching another.");
                if (RetainedStockCameraClaims.Values.Any(value => value.IsInCameraScope || value.Feature.HasOpenNativeLease))
                    throw new InvalidOperationException("Attach retained stock cameras outside every native retained scope.");
                RequireRetainedStockPrivateTagClosure(registrations.Any(root => !root.Closing
                        && root.Plan.Materials.Values.Any(use => use.CaptureOwner != null)));
                var renderer = RendererFor(camera) as UniversalRenderer;
                if (renderer == null) throw new NotSupportedException("Retained stock requires the pinned UniversalRenderer.");
                var additional = camera.GetComponent<UniversalAdditionalCameraData>();
                if (camera.allowDynamicResolution || camera.rect != new Rect(0, 0, 1, 1)
                    || additional && additional.renderType != CameraRenderType.Base
                    || camera != PrimaryCamera && !RetainedStockCameraView.IsMonoView(camera, additional))
                    throw new NotSupportedException("Retained stock views require fixed full-viewport Base cameras; extra views require XR disabled or a single-layer, non-XR 2D target.");
                if (preparedView != null && (ExclusiveParent == null || preparedView.HasCurrentTransparentStock))
                    throw new NotSupportedException(ParentStockConflict);
                var feature = ExclusiveParent == null ? new RetainedStockCameraPasses()
                    : new RetainedStockCameraPasses(() => (preparedView ?? ExclusiveParent.CurrentForward)?.ActiveNullableStockTags);
                var view = new RetainedStockCameraView(this, camera, renderer, feature);
                // Publish the cleanup owner before native allocation so partial setup remains reachable.
                views.Add(camera, view);
                RetainedStockCameraClaims.Add(camera, view);
                try
                {
                    feature.Bind(view, renderer, Array.Empty<RuntimeBufferPlan>());
                    view.Dispatcher = client.host.AttachShaderCameraPasses(renderer, camera, feature);
                    foreach (var root in registrations.Where(root => !root.Closing && root.SourceFailure == null))
                    { cleanupRoot = root; view.AddRoot(root); }
                    RequireRetainedStockPrivateTagClosure(registrations.Any(root => !root.Closing
                        && root.Plan.Materials.Values.Any(use => use.CaptureOwner != null)));
                    // A new view leaves the source generation and existing view plans intact.
                    // Authenticate the allocated aliases before admitting it so a conflict rejects this view.
                    view.Refresh(generation, revalidateMixedRoots: false);
                    foreach (var root in registrations)
                        if (!root.Closing && root.SourceFailure == null && root.Plan.Mixed != null)
                            root.Plan.Mixed.AuthenticateAdditionalWrites(feature.AllocatedGlobalWriteNames, Array.Empty<string>());
                    return view;
                }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                { view.Hold(failure); view.Close(); throw; }
                finally { cleanupRoot = null; }
            }

            /// <summary>Attaches an additional eligible camera. The returned handle retires only that view.</summary>
            public RetainedStockCameraSetAttachment Attach(Camera camera)
                => client.host.Mutate(() => { CheckOpen(); if (camera == PrimaryCamera) throw new ArgumentException("The primary camera belongs to the set."); return new RetainedStockCameraSetAttachment(this, AddView(camera)); });

            /// <summary>Claims the complete source and creates per-view static helpers, original-skinned arrays or one stable native particle publication.</summary>
            /// <remarks>Optional pre-staging native masks may differ on a suppressed source only in the reserved bookkeeping bit; static helpers receive the exact supplied native mask.
            /// Particle publications use the same native emitter and camera-global aliases, with no per-view Material handles.
            /// Typed skinned publications keep the original deformation owner and publish one stable complete array only inside its admitted camera scope.</remarks>
            public RetainedStockCameraSetRegistration RegisterOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, IReadOnlyDictionary<Renderer, uint> authoredRenderingLayerMasks = null,
                CancellationToken cancellationToken = default)
                => RegisterRoot(root, bundle, authoredForceOff, authoredRenderingLayerMasks, cancellationToken, null,
                    PreparedInactiveDescendantPolicy.RequireAllRenderers);

            /// <summary>Claims the complete source, including explicitly deferred non-drawing static descendants.</summary>
            /// <remarks>Deferred occurrences retain their original arrays and stay suppressed in every view. No draw or inputs are supplied for them.</remarks>
            public RetainedStockCameraSetRegistration RegisterOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, PreparedInactiveDescendantPolicy policy,
                IReadOnlyDictionary<Renderer, uint> authoredRenderingLayerMasks = null, CancellationToken cancellationToken = default)
                => RegisterRoot(root, bundle, authoredForceOff, authoredRenderingLayerMasks, cancellationToken, null, policy);

            /// <summary>Registers a single native sprite with an addressed retained color pass, without claiming its children.</summary>
            /// <remarks>Supply the complete original slot before suppression. The caller owns any descendants.
            /// Retire before changing the material, masks or draw mode. Animation can change the image, tint and flips.</remarks>
            public RetainedStockCameraSetRegistration RegisterOwnedSprite(SpriteRenderer renderer,
                LoadedCurrentUrpForwardBundle bundle, CancellationToken cancellationToken = default)
                => RegisterRoot(null, bundle, null, null, cancellationToken, null,
                    PreparedInactiveDescendantPolicy.RequireAllRenderers, localRenderer: renderer ?? throw new ArgumentNullException(nameof(renderer)));

            /// <summary>Registers the sole MeshRenderer on an owned object without claiming its children.</summary>
            /// <remarks>Supply the final, unsuppressed mesh with its complete addressed material array.
            /// Each slot must prove shadow independence. The caller retains responsibility for descendants,
            /// including any shared capture dependencies, and must retire before changing the source.</remarks>
            public RetainedStockCameraSetRegistration RegisterOwnedStaticMesh(MeshRenderer renderer,
                LoadedCurrentUrpForwardBundle bundle, CancellationToken cancellationToken = default)
                => RegisterRoot(null, bundle, null, null, cancellationToken, null,
                    PreparedInactiveDescendantPolicy.RequireAllRenderers, localRenderer: renderer ?? throw new ArgumentNullException(nameof(renderer)));

            /// <summary>Registers one explicitly declared, genuinely populated generated-mesh root.</summary>
            public RetainedStockCameraSetRegistration RegisterGeneratedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                RetainedStockMeshProducer meshProducer, IReadOnlyDictionary<Renderer, bool> authoredForceOff,
                IReadOnlyDictionary<Renderer, uint> authoredRenderingLayerMasks = null, CancellationToken cancellationToken = default)
                => RegisterRoot(root, bundle, authoredForceOff, authoredRenderingLayerMasks, cancellationToken,
                    meshProducer ?? throw new ArgumentNullException(nameof(meshProducer)), PreparedInactiveDescendantPolicy.RequireAllRenderers);

            internal RetainedStockCameraSetRegistration RegisterPreparedRendererGroup(LoadedCurrentUrpForwardBundle bundle,
                RetainedStockRootPlan plan, IReadOnlyDictionary<Renderer, bool> authoredForceOff,
                IReadOnlyDictionary<Renderer, uint> authoredRenderingLayerMasks = null, CancellationToken cancellationToken = default)
            {
                if (plan == null || !plan.Scope.IsRendererGroup)
                    throw new ArgumentException("An exact prepared retained renderer-group plan is required.", nameof(plan));
                return RegisterRoot(plan.Scope.Root, bundle, authoredForceOff, authoredRenderingLayerMasks,
                    cancellationToken, plan.MeshProducer, PreparedInactiveDescendantPolicy.RequireAllRenderers, plan);
            }

            private RetainedStockCameraSetRegistration RegisterRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, IReadOnlyDictionary<Renderer, uint> authoredRenderingLayerMasks,
                CancellationToken cancellationToken, RetainedStockMeshProducer meshProducer, PreparedInactiveDescendantPolicy policy,
                RetainedStockRootPlan suppliedPlan = null, Renderer localRenderer = null)
                => client.host.Mutate(() =>
                {
                    CheckOpen(); cancellationToken.ThrowIfCancellationRequested();
                    if (bundle == null) throw new ArgumentNullException(nameof(bundle));
                    if (!ReferenceEquals(localRenderer, null))
                    {
                        if (!localRenderer || localRenderer.forceRenderingOff)
                            throw new NotSupportedException("Register the live renderer before suppressing it.");
                        root = localRenderer.gameObject;
                        var inventory = new PreparedRootRendererInventory(root, bundle,
                            failure => throw new NotSupportedException("The local renderer inventory changed.", failure), localOnly: true);
                        // A single partition must account for every renderer on this object.
                        var selection = inventory.PreparePartition(new[] { new Renderer[] { localRenderer } })[0];
                        if (localRenderer is MeshRenderer)
                            foreach (var material in localRenderer.sharedMaterials)
                                if (!bundle.HasShadowlessStockPrograms(material))
                                    throw new NotSupportedException("Local stock mesh requires a complete shadow-independent material array.");
                        suppliedPlan = bundle.CreateRetainedStockRootPlan(root, rendererGroup: selection);
                    }
                    if (!root) throw new ArgumentNullException(nameof(root));
                    if (suppliedPlan != null) suppliedPlan.ClaimRendererGroup(bundle, root);
                    if (suppliedPlan != null ? HasPendingRendererScope(suppliedPlan.Scope) : HasPendingRoot(root))
                        throw new InvalidOperationException("This source overlaps a registration whose deferred native cleanup has not drained.");
                    var plan = suppliedPlan ?? bundle.CreateRetainedStockRootPlan(root, meshProducer, policy);
                    plan.RequireLightSource(LightSource);
                    ValidateAdmission(plan);
                    var registration = new RetainedStockCameraSetRegistration(this, plan); registrations.Add(registration); cleanupRoot = registration;
                    try
                    {
                        registration.Initialize(authoredForceOff, authoredRenderingLayerMasks);
                        foreach (var view in views.Values.Where(view => !view.Closing))
                        {
                            try { view.AddRoot(registration); }
                            catch (Exception failure) when (view.Camera != PrimaryCamera && !(failure is OutOfMemoryException) && !(failure is AccessViolationException)) { view.Hold(failure); }
                        }
                        RequireRetainedStockPrivateTagClosure(registrations.Any(root => !root.Closing
                        && root.Plan.Materials.Values.Any(use => use.CaptureOwner != null))); Refresh(); cancellationToken.ThrowIfCancellationRequested(); return registration;
                    }
                    catch (Exception failure)
                    {
                        try { registration.Close(); }
                        catch (Exception cleanup) { throw new AggregateException("Retained stock admission and rollback failed; retain the source until registration cleanup drains.", failure, cleanup); }
                        throw;
                    }
                    finally { cleanupRoot = null; }
                });

            internal IEnumerable<string> AllocatedGlobalWriteNames
                => views.Values.SelectMany(view => view.Feature.AllocatedGlobalWriteNames);

            internal void ValidateAdmission(RetainedStockRootPlan incoming,
                IEnumerable<string> ordinaryWrites = null, IEnumerable<string> ordinaryTags = null)
            {
                if (incoming?.Mixed == null && !registrations.Any(root => !root.Closing && root.SourceFailure == null && root.Plan.Mixed != null)) return;
                IEnumerable<RetainedStockRootPlan> selected = registrations.Where(root => !root.Closing).Select(root => root.Plan);
                if (incoming != null) selected = selected.Concat(new[] { incoming });
                var direct = selected.SelectMany(plan => plan.Materials.Values).ToArray();
                var mixed = registrations.Where(root => !root.Closing && root.SourceFailure == null && root.Plan.Mixed != null)
                    .Select(root => root.Plan.Mixed).ToList();
                if (incoming?.Mixed != null) mixed.Add(incoming.Mixed);
                var writes = ordinaryWrites ?? OrdinaryOwner?.GlobalWriteNames;
                var tags = ordinaryTags ?? OrdinaryOwner?.PassTags.Select(tag => tag.name);
                // Reject the newcomer before Refresh can quarantine an already admitted mixed owner.
                foreach (var slots in mixed)
                {
                    slots.AuthenticateDirectWrites(direct);
                    slots.AuthenticateAdditionalWrites(AllocatedGlobalWriteNames, Array.Empty<string>());
                    if (writes != null) slots.AuthenticateAdditionalWrites(writes, tags);
                }
            }

            internal void Refresh()
            {
                refreshPending = true;
                FlushPendingRefresh();
            }

            internal void BeginRetirementBatch() => retirementBatchDepth++;
            internal void EndRetirementBatch()
            {
                retirementBatchDepth--;
                FlushPendingRefresh();
            }

            internal void DetachRoot(RetainedStockCameraSetRegistration root)
            {
                foreach (var view in views.Values)
                    if (view.Roots.ContainsKey(root))
                    {
                        refreshPending = true;
                        view.RemoveRoot(root);
                    }
                FlushPendingRefresh();
            }

            private void FlushPendingRefresh()
            {
                if (!refreshPending || retirementBatchDepth != 0) return;
                generation++;
                foreach (var view in views.Values) if (!view.Closing) view.Refresh(generation);
                refreshPending = false;
            }

            internal void BeginCamera(Camera camera)
            {
                long token = client.host.CurrentOwnedCameraToken;
                if (token == 0) throw new InvalidOperationException("Retained stock culling needs its exact host camera/context receipt.");
                bool nested = scopes.Count != 0;
                RetainedStockCameraView selected = null;
                if (!nested && !closing && camera && views.TryGetValue(camera, out var current) && !current.IsHeld
                    && !ParentTransparentStockInUse) selected = current;
                // Publish cleanup ownership before any source gating or native
                // getter can throw from the camera-scope constructor callback.
                scopes.Push((camera, selected, token));
                foreach (var root in registrations) root.MaintainOwnedSuppression();
                // Private helpers start suppressed and only their own open scope can
                // expose them. EndCamera gates before releasing that scope. Reassert
                // shared arrays once for the selected view, including restored skins.
                // MaintainOwnedSuppression above covers unknown and nested cameras.
                foreach (var view in views.Values)
                    if (view == selected || view.IsInCameraScope || client.host.validationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics)
                        view.Gate();
                if (nested)
                {
                    foreach (var view in views.Values) if (view.IsInCameraScope) view.Hold(new NotSupportedException("Retained stock native camera scopes cannot overlap or nest."));
                    return;
                }
                if (selected == null) return;
                var lights = selected.RequiresSceneLightSnapshot
                    ? OriginalShadowDemandScope.SnapshotActiveSceneLights() : default;
                selected.BeforeCull(lights);
            }

            internal void EndCamera(Camera camera)
            {
                if (scopes.Count == 0) return;
                var scope = scopes.Peek();
                if (!ReferenceEquals(scope.Camera, camera) || scope.Token != client.host.CurrentOwnedCameraToken)
                {
                    var failure = new NotSupportedException("Retained stock has not received the matching host camera/context receipt; keep its array and native lease gated and owned.");
                    scope.View?.Hold(failure);
                    return;
                }
                scopes.Pop();
                if (scope.View == null) { RestoreSkinnedOutsideScopes(); return; }
                if (!scope.Camera) scope.View.Hold(new NotSupportedException("The actual camera was destroyed before its owned scope closed; restore only its array and retain its queued resources."));
                try { scope.View.EndCamera(); }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException)) { scope.View.Hold(failure); }
                RestoreSkinnedOutsideScopes();
            }

            internal void HoldCameraScopes(Exception failure, bool allViews)
            {
                foreach (var view in views.Values)
                    if (allViews || view.IsInCameraScope) view.Hold(failure); else view.Gate();
            }

            internal bool AllViewsIdle
            {
                get
                {
                    foreach (var view in views.Values)
                        if (view.IsInCameraScope || view.Feature.HasOpenNativeLease || view.IsHeld) return false;
                    return true;
                }
            }

            private void RestoreSkinnedOutsideScopes()
            {
                if (scopes.Count != 0) return;
                bool closed = !closing && AllViewsIdle;
                foreach (var root in registrations)
                    foreach (var publication in root.Skinned)
                        publication.RestoreOutsideScope(closed && !root.Closing && root.SourceFailure == null && root.IsReady);
            }

            internal bool CanQuarantineShadowDemand(RetainedStockCameraSetRegistration root)
            {
                if ((FailureIsolationPolicy != RetainedStockFailureIsolationPolicy.QuarantineRootBeforeCull && !root.Plan.Scope.IsRendererGroup)
                    || !ReferenceEquals(root.Set, this) || root.Closing || root.SourceFailure != null) return false;
                // A shared named capture has not proved its cross-root ordering after one root is removed.
                return !views.Values.Any(view => view.Captures.Length != 0
                    && view.Roots.Keys.Count(owner => !owner.Closing && owner.SourceFailure == null) > 1);
            }

            internal bool TryQuarantineBeforeCull(RetainedStockCameraSetRegistration root, Exception failure)
            {
                if (FailureIsolationPolicy != RetainedStockFailureIsolationPolicy.QuarantineRootBeforeCull && !root.Plan.Scope.IsRendererGroup
                    || !(failure is NotSupportedException) || !ReferenceEquals(root.Set, this)
                    || !ReferenceEquals(root.SourceFailure, failure) || root.Closing) return false;
                if (!root.QuarantinePending && !root.IsQuarantined)
                { root.QuarantinePending = true; rootQuarantines.Add(root); isolationRequested = true; }
                return true;
            }

            private bool isolationRequested;
            internal void CompletePendingIsolation()
            {
                if (!isolationRequested) return;
                try { PumpRootQuarantines(); }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                {
                    // The pump holds failed views. Leave retries to explicit cleanup.
                    client.host.renderScopeError = failure.ToString();
                }
            }

            private void PumpRootQuarantines()
            {
                if (rootQuarantines.Count == 0 || client.host.renderingCameras != 0 || scopes.Count != 0
                    || views.Values.Any(view => view.IsInCameraScope || view.Feature.HasOpenNativeLease)) return;
                isolationRequested = false;
                try
                {
                    bool needsRefresh = false;
                    // Detachment changes no source claim. Its existing per-view removal
                    // frontier owns all helpers, arrays and inputs until real fences pass.
                    foreach (var root in rootQuarantines)
                    {
                        cleanupRoot = root;
                        needsRefresh |= !root.Plan.SuppressionOnly;
                        foreach (var view in views.Values) view.RemoveRoot(root);
                    }
                    if (needsRefresh) Refresh();
                    foreach (var root in rootQuarantines)
                    { root.QuarantinePending = false; root.IsQuarantined = true; }
                    foreach (var view in views.Values) view.CompleteRootQuarantine();
                    rootQuarantines.Clear();
                }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                {
                    // Keep the pending owners and every partial removal reachable for retry.
                    foreach (var view in views.Values) view.Hold(failure);
                    throw;
                }
                finally { cleanupRoot = null; }
            }

            internal void PumpCleanup()
            {
                if (scopes.Count != 0) return;
                PumpRootQuarantines();
                foreach (var view in views.Values.ToArray())
                {
                    view.PumpRetiredHelpers();
                    if (view.IsInCameraScope)
                        try { view.EndCamera(); } catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException)) { view.Hold(failure); continue; }
                    if (view.Closing && view.PumpRelease()) { views.Remove(view.Camera); RetainedStockCameraClaims.Remove(view.Camera); }
                }
                foreach (var root in registrations) if (!root.Closing) root.PumpSkinnedViews();
                foreach (var root in registrations.Where(root => root.Closing).ToArray()) root.PumpCleanup();
                Pending(pending);
                if (closing && registrations.Count == 0 && views.Count == 0 && pending.Count == 0)
                { if (ownsSource) source.Dispose(); client.host.retainedStockCameraSets.Remove(this); disposed = true; }
            }

            internal void Close()
            {
                if (disposed) return;
                closing = true;
                foreach (var root in registrations.ToArray()) root.Close();
                foreach (var view in views.Values) view.Close();
                PumpCleanup();
            }
            /// <summary>Closes the retained set and requests retirement of its roots and views. Keep borrowed assets alive through cleanup.</summary>
            public void Dispose() { if (!disposed) client.host.Mutate(() => { Close(); return true; }); }

            /// <summary>Returns a snapshot of source quarantines, per-view queue state and retained publication diagnostics.</summary>
            public IReadOnlyDictionary<string, object> GetDiagnostics()
            {
                client.host.CheckThread();
                return new Dictionary<string, object> { ["Route"] = "RetainedStockFullArray", ["Generation"] = generation,
                    ["RootCount"] = registrations.Count, ["FailureIsolationPolicy"] = FailureIsolationPolicy.ToString(),
                    ["Degraded"] = IsDegraded, ["QuarantinesPending"] = rootQuarantines.Count,
                    ["QuarantinedRoots"] = registrations.Where(root => root.QuarantinePending || root.IsQuarantined)
                        .Select(root => new Dictionary<string, object> { ["RootId"] = root.Root ? root.Root.GetInstanceID() : 0,
                            ["Pending"] = root.QuarantinePending, ["Detached"] = root.IsQuarantined, ["Error"] = root.SourceFailure?.ToString(),
                            ["SourceClaimRetained"] = root.SourceClaimRetained, ["Closing"] = root.Closing }).ToArray(),
                    ["Views"] = views.Values.Select(view => new Dictionary<string, object> {
                        ["CameraId"] = view.Camera ? view.Camera.GetInstanceID() : 0, ["Held"] = view.IsHeld, ["Error"] = view.Failure?.ToString(),
                        ["TransformFailure"] = view.Failure?.Data[RetainedStockTransformDiagnostics.Key],
                        ["BeforeCullRootAbort"] = view.BeforeCullRootAbort?.ToString(),
                        ["Generation"] = view.Generation, ["Opaque"] = view.HasOpaque, ["Transparent"] = view.HasTransparent,
                        ["LastReferencedFrame"] = view.Feature.LastReferencedFrame, ["NativeLeaseOpen"] = view.Feature.HasOpenNativeLease,
                        ["SharedRendererFeatureId"] = view.Dispatcher?.Feature ? view.Dispatcher.Feature.GetInstanceID() : 0,
                        ["SharedRendererCameraCount"] = view.Dispatcher?.Feature ? view.Dispatcher.Feature.CameraCount : 0,
                        ["SharedRendererRouteCount"] = view.Dispatcher?.Feature ? view.Dispatcher.Feature.RouteCount : 0,
                        ["RetiringHelpers"] = view.RetirementDiagnostics(),
                        ["NativeFeature"] = view.Feature.GetDiagnostics() }).ToArray(),
                    ["StockNoShadowPrograms"] = registrations.Select(root => root.Plan.SourceBundle).Distinct()
                        .SelectMany(bundle => bundle.StockNoShadowProgramEvidence()).ToArray(),
                    ["StockNoShadowArrays"] = registrations.Select(root => new Dictionary<string, object> {
                        ["RootId"] = root.Root ? root.Root.GetInstanceID() : 0,
                        ["Arrays"] = root.Sources.Select(source => source.Shadow.StockNoShadowEvidence)
                            .Concat(root.Skinned.Select(publication => publication.StockNoShadowEvidence)).Where(proof => proof != null).ToArray() }).ToArray(),
                    ["NativeVariantQualified"] = false, ["GpuRetirementFenceRequired"] = true };
            }
        }

        /// <summary>Owns one extra mono camera's private full-array view, without owning its source roots.</summary>
        public sealed class RetainedStockCameraSetAttachment : IDisposable
        {
            private readonly RetainedStockCameraSet set;
            private readonly RetainedStockCameraView view;
            internal RetainedStockCameraSetAttachment(RetainedStockCameraSet set, RetainedStockCameraView view) { this.set = set; this.view = view; }
            /// <summary>Whether the view is held, its camera was destroyed, or its URP renderer identity changed.</summary>
            public bool RequiresReattachment { get { set.client.host.CheckThread(); return view.IsHeld || !view.Camera || !ReferenceEquals(CameraSet.CurrentRenderer(view.Camera), view.Renderer); } }
            /// <summary>Pumps host cleanup and reports whether this closing view is still retained.</summary>
            public bool HasPendingCleanup { get { set.client.host.CheckThread(); set.client.host.CollectCleanup(); return view.Closing && !view.Released; } }
            internal void Close()
            { if (!view.Closing) view.Close(); set.PumpCleanup(); }
            /// <summary>Closes the attached view and pumps its cleanup. Shared source roots remain registered.</summary>
            public void Dispose() { if (!view.Released) set.client.host.Mutate(() => { Close(); return true; }); }
        }

        /// <summary>Owns exact source suppression and native publications through independent camera scopes and deferred GPU retirement.</summary>
        public sealed partial class RetainedStockCameraSetRegistration : IShaderRootRegistration
        {
            internal readonly RetainedStockCameraSet Set;
            internal readonly RetainedStockRootPlan Plan;
            internal readonly List<RetainedStockCameraHelper> Helpers = new List<RetainedStockCameraHelper>();
            internal readonly List<RetainedStockParticleTrail> ParticleTrails = new List<RetainedStockParticleTrail>();
            internal readonly List<RetainedStockSkinnedArray> Skinned = new List<RetainedStockSkinnedArray>();
            internal readonly List<Object> pending = new List<Object>();
            internal RetainedStockSourceRenderer[] Sources = Array.Empty<RetainedStockSourceRenderer>();
            internal RetainedStockMeshProducer.RegistrationLease MeshLease;
            internal Exception SourceFailure;
            /// <summary>True while the failed root waits for outside-camera detachment.</summary>
            public bool QuarantinePending { get; internal set; }
            /// <summary>True after all views detached this failed source; the claim and error remain until disposal.</summary>
            public bool IsQuarantined { get; internal set; }
            internal bool Closing;
            internal int LastReferencedFrame = -1;
            private readonly List<RetainedCameraMaterialAssociation> associations = new List<RetainedCameraMaterialAssociation>();
            private readonly List<CurrentUrpForwardMaterialAssociation> currentAssociations = new List<CurrentUrpForwardMaterialAssociation>();
            private readonly List<NativeAuthoredCameraMaterialAssociation> nativeAssociations = new List<NativeAuthoredCameraMaterialAssociation>();
            private readonly List<RetainedStockMaterialAssociation> stockAssociations = new List<RetainedStockMaterialAssociation>();
            private List<NamedCaptureMaterialColorAssociation> sceneCopies;
            private readonly List<Renderer> currentRenderers = new List<Renderer>();
            private readonly List<IDisposable> mappedUses = new List<IDisposable>();
            private readonly Dictionary<Camera, int> scheduledCameras = new Dictionary<Camera, int>();
            private readonly Dictionary<Material, Color> ownedColorInputs = new Dictionary<Material, Color>();
            private readonly RetainedStockMaterialUse[] materialUses;
            private bool claimed, disposed;
            internal bool SourceClaimRetained => claimed;
            private int retirementFrame = -1, boundFrameCount, lastBoundFrame = -1;
            internal RetainedStockCameraSetRegistration(RetainedStockCameraSet set, RetainedStockRootPlan plan)
            {
                Set = set; Plan = plan;
                materialUses = plan.Materials.Values.ToArray();
            }
            internal GameObject Root => Plan.Scope.Root;
            /// <summary>Whether this root registration has completed retirement.</summary>
            public bool IsDisposed { get { Set.client.host.CheckThread(); return disposed; } }
            /// <summary>Pumps host cleanup and reports whether this root or its owned objects still await retirement.</summary>
            public bool HasPendingCleanup { get { Set.client.host.CheckThread(); Set.client.host.CollectCleanup(); return Closing && !disposed || Pending(pending); } }
            /// <summary>Whether the root is ready for the primary retained camera.</summary>
            public bool IsReady => IsReadyFor(Set.PrimaryCamera);
            /// <summary>Current source or primary-view failure, or null when neither has recorded an error.</summary>
            public string Error => SourceFailure?.ToString() ?? (Set.views.TryGetValue(Set.PrimaryCamera, out var view) ? view.Failure?.ToString() : null);
            /// <summary>Number of applied materials on live helpers, native trail draws and skinned arrays.</summary>
            public int AppliedMaterialCount => Helpers.Where(helper => !helper.IsRetired).Sum(helper => helper.MaterialCount)
                + ParticleTrails.Sum(particle => particle.MaterialCount) + Skinned.Sum(publication => publication.MaterialCount);
            /// <summary>Number of completed binding frames recorded for this retained root.</summary>
            public int BoundFrameCount => boundFrameCount;
            /// <summary>Number of registered static source, particle trail and skinned renderer occurrences.</summary>
            public int LegacyPassRendererCount => Sources.Length + ParticleTrails.Count + Skinned.Count;
            /// <summary>Always zero. This registration publishes retained stock renderer roles.</summary>
            public int CurrentForwardPassRendererCount => 0;
            /// <summary>Shader validation policy selected by the owning runtime host.</summary>
            public PreparedShaderValidationPolicy ValidationPolicy => Set.client.host.validationPolicy;

            /// <summary>Checks exact borrowed source or actual owned native publication membership without returning a private resource.</summary>
            public bool OwnsSourceMaterial(Material source)
            {
                Set.client.host.CheckThread();
                return TryGetColorUse(source, out _);
            }

            /// <summary>Returns the stable borrowed source key for an admitted source or this owner's actual native publication.</summary>
            /// <remarks>Cache this source through re-admission, rather than retaining a private publication that will be destroyed at retirement.</remarks>
            public Material GetOwnedColorSource(Material source)
            {
                Set.client.host.CheckThread();
                if (!TryGetColorUse(source, out var use)) throw new ArgumentException("The Material has no owned color source.", nameof(source));
                return use.Source;
            }

            private bool TryGetColorUse(Material source, out RetainedStockMaterialUse use)
            {
                if (source && Plan.Materials.TryGetValue(source, out use)) return true;
                foreach (var particle in ParticleTrails)
                    if (particle.TryGetMaterialUse(source, out use)) return true;
                foreach (var publication in Skinned)
                    if (publication.TryGetUse(source, out use)) return true;
                use = null; return false;
            }

            /// <summary>Checks typed tint applicability for an exact borrowed source or this owner's actual native publication.</summary>
            /// <remarks>Returns false only when the native source contract has neither a declared nor compiled _Color input.
            /// Unknown sources and unsupported declarations remain errors.</remarks>
            public bool CanUpdateOwnedColorSource(Material source)
            {
                Set.client.host.CheckThread();
                if (!TryGetColorUse(source, out var use))
                    throw new ArgumentException("The tint source is not an exact Material owned by this retained stock root.", nameof(source));
                return use.CanUseOwnedColorInput();
            }

            /// <summary>Checks an exact borrowed source's typed color authority without exposing any private submission resource.</summary>
            /// <remarks>This read-only input authority may be used during re-admission while the caller keeps the source bundle alive.</remarks>
            public void ValidateOwnedColorSource(Material source)
            {
                Set.client.host.CheckThread();
                if (!TryGetColorUse(source, out var use))
                    throw new ArgumentException("The tint source is not an exact Material owned by this retained stock root.", nameof(source));
                use.RequireOwnedColorInput();
            }

            /// <summary>Publishes only _Color to this root's admitted private copies and future camera views.</summary>
            /// <remarks>Use on the creating main thread. The associated source remains frozen. Unity manages ordinary native Material updates; no hierarchy rebind or GPU wait is introduced.</remarks>
            public void UpdateOwnedColor(Material source, Color requested)
            {
                if (disposed) throw new ObjectDisposedException(nameof(RetainedStockCameraSetRegistration));
                ValidateOwnedColorSource(source);
                TryGetColorUse(source, out var use); ownedColorInputs[use.Source] = requested;
                if (Closing) return;
                foreach (var view in Set.views.Values)
                    if (view.Roots.TryGetValue(this, out var helpers)) foreach (var helper in helpers) helper.ApplyOwnedColor(use, requested);
                foreach (var particle in ParticleTrails) particle.ApplyOwnedColor(use, requested);
                foreach (var publication in Skinned) publication.ApplyOwnedColor(use, requested);
            }
            internal void ApplyOwnedColors(RetainedStockCameraHelper helper)
            { foreach (var color in ownedColorInputs) helper.ApplyOwnedColor(Plan.Materials[color.Key], color.Value); }
            internal bool TryGetOwnedColor(Material source, out Color color) => ownedColorInputs.TryGetValue(source, out color);

            /// <summary>True after this attached camera completed all required CPU scheduling receipts.</summary>
            /// <remarks>This does not establish GPU program selection, pixel correctness or GPU completion.</remarks>
            public bool IsReadyFor(Camera camera)
            {
                Set.client.host.CheckThread();
                return !Closing && SourceFailure == null && camera && Set.views.TryGetValue(camera, out var view)
                    && !Set.ParentTransparentStockInUse && !view.IsHeld && view.Roots.ContainsKey(this) && scheduledCameras.ContainsKey(camera);
            }
            /// <summary>Separate owned-only color preserves stock membership but does not interleave cross-domain sorting.</summary>
            public string ColorOrderingDegradationReason
            {
                get
                {
                    Set.client.host.CheckThread();
                    if (!Closing && SourceFailure == null)
                        foreach (var view in Set.views.Values)
                            if (view.HasSupplementalGameLayers(this)) return RetainedStockCameraPasses.SupplementalOrderingReason;
                    return null;
                }
            }
            /// <summary>Returns the root failure or selected camera failure, including an attachment or parent-route conflict when present.</summary>
            public string ErrorFor(Camera camera)
            {
                Set.client.host.CheckThread();
                return SourceFailure?.ToString() ?? (camera && Set.views.TryGetValue(camera, out var view)
                    ? view.Failure?.ToString() ?? (Set.ParentTransparentStockInUse ? RetainedStockCameraSet.ParentStockConflict : null)
                    : "The retained stock camera is not attached.");
            }

            internal void Initialize(IReadOnlyDictionary<Renderer, bool> authoredForceOff, IReadOnlyDictionary<Renderer, uint> authoredRenderingLayerMasks)
            {
                if (Plan.Mixed != null)
                    foreach (var mapping in Plan.Mixed.Mappings) mappedUses.Add(mapping.Retain());
                Sources = Plan.StaticRenderers.Select(renderer => new RetainedStockSourceRenderer(renderer,
                    authoredForceOff != null && authoredForceOff.TryGetValue(renderer, out var forceOff) ? forceOff : renderer.forceRenderingOff,
                    Set.RenderingLayerBit, authoredRenderingLayerMasks != null && authoredRenderingLayerMasks.TryGetValue(renderer, out var mask) ? (uint?)mask : null,
                    Plan.MeshProducer, animation: Plan.Animation)).ToArray();
                foreach (var source in Sources)
                    if (source.Source.shadowCastingMode != ShadowCastingMode.Off || source.Source.receiveShadows)
                        source.Shadow.BindStockNoShadow(new RetainedStockNoShadowArray(source.Source, source.Materials, Plan));
                if (Plan.MeshProducer != null) MeshLease = Plan.MeshProducer.Retain(Plan.MeshProducer.Renderer);
                Set.source.ClaimRetainedStockSources(Plan.Scope.Renderers); claimed = true;
                if (Plan.DormantStaticDescendants.Count != 0)
                    Plan.DormantStaticDescendants.Apply(authoredForceOff, Set.RenderingLayerBit);
                // Plan.Materials has one entry per actual source or owned copy.
                foreach (var use in Plan.Materials.Values)
                {
                    if (use.Retained?.Association is { } retained) { retained.Retain(); associations.Add(retained); }
                    if (use.NativeAssociation is { } native) { native.Retain(); nativeAssociations.Add(native); }
                    if (use.StockAssociation is { } stock) { stock.Retain(); stockAssociations.Add(stock); }
                    if (use.Current?.Association is { } current) { current.Retain(); currentAssociations.Add(current); }
                    if (use.SceneCopy is { } copy)
                    {
                        sceneCopies ??= new List<NamedCaptureMaterialColorAssociation>();
                        copy.Retain(); sceneCopies.Add(copy);
                    }
                }
                foreach (var particle in Plan.ParticleTrails)
                {
                    var authored = authoredForceOff != null && authoredForceOff.TryGetValue(particle.Renderer, out var forceOff)
                        ? forceOff : particle.Renderer.forceRenderingOff;
                    new RetainedStockParticleTrail(this, particle, authored, value => ParticleTrails.Add(value));
                }
                if (Plan.Skinned.Count != 0)
                {
                    Plan.Scope.CaptureApplied();
                    foreach (var plan in Plan.Skinned)
                    {
                        bool authored = authoredForceOff != null && authoredForceOff.TryGetValue(plan.Renderer, out var forceOff)
                            ? forceOff : plan.Renderer.forceRenderingOff;
                        uint? mask = authoredRenderingLayerMasks != null && authoredRenderingLayerMasks.TryGetValue(plan.Renderer, out var originalMask)
                            ? originalMask : (uint?)null;
                        new RetainedStockSkinnedArray(this, plan, authored, mask, publication => Skinned.Add(publication));
                    }
                }
                MaintainOwnedSuppression();
            }
            /// <summary>Reasserts owned renderer suppression and gates held or closing native publications on the main thread.</summary>
            public void MaintainOwnedSuppression()
            {
                Set.client.host.CheckThread();
                if (disposed) return;
                foreach (var source in Sources) if (source.Source) source.Source.forceRenderingOff = true;
                Plan.DormantStaticDescendants.MaintainSuppression();
                if (SourceFailure != null) SuppressFailedPublications();
                var view = Set.CurrentParticleView;
                if (SourceFailure == null && (Closing || view == null || view.IsHeld)) foreach (var particle in ParticleTrails) particle.Gate();
                if (Skinned.Count != 0)
                {
                    bool outsideReady = !Set.HasOpenCameraScopes && !Closing && SourceFailure == null && IsReady && Set.AllViewsIdle;
                    foreach (var publication in Skinned) publication.Maintain(view, outsideReady);
                }
            }
            internal void ValidateSourcesIfRequested()
            {
                RequireLiveSources();
                if (ValidationPolicy != PreparedShaderValidationPolicy.ContinuousDiagnostics) return;
                try { ValidateSources(); foreach (var helper in Helpers) if (!helper.IsRetired) helper.Validate(); }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                {
                    FailSource(failure); throw;
                }
            }
            internal void RequireLiveSources()
            {
                if (SourceFailure != null) throw new NotSupportedException("The retained stock source has a permanent ownership failure; retire its registration.", SourceFailure);
                try
                {
                    Plan.Mixed?.ValidateLive();
                    if (Plan.Scope.IsRendererGroup)
                        foreach (var use in materialUses) use.ValidateLiveNativeSelection();
                }
                catch (Exception selectionFailure) when (!(selectionFailure is OutOfMemoryException) && !(selectionFailure is AccessViolationException))
                { FailSource(selectionFailure); throw; }
                if (HasLiveSources()) return;
                var failure = new NotSupportedException("A retained stock original root, Renderer, Mesh, Material or Shader was destroyed before its camera helpers drained.");
                FailSource(failure); throw failure;
            }

            private bool HasLiveSources()
            {
                if (!Root) return false;
                foreach (var source in Sources)
                    if (!source.Source || !source.HasGeometry) return false;
                foreach (var particle in ParticleTrails)
                    if (!particle.HasLiveResources) return false;
                foreach (var publication in Skinned)
                    if (!publication.HasLiveResources) return false;
                foreach (var use in materialUses)
                {
                    if (!use.Source) return false;
                    if (use.Current != null)
                    {
                        if (!use.Current.OriginalShader || !use.Current.HeadShader || !use.Current.MonoShader) return false;
                    }
                    else if (!use.Shader.OriginalShader || !use.Shader.PrivateShader) return false;
                }
                return true;
            }
            internal void ValidateDormantStaticSources(bool beforeNativeCull)
            {
                try { Plan.DormantStaticDescendants.Validate(beforeNativeCull,
                    ValidationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics); }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                { FailSource(failure); throw; }
            }
            internal void FailSource(Exception failure)
            {
                SourceFailure = SourceFailure ?? failure;
                Plan.DormantStaticDescendants.MaintainSuppression();
                SuppressFailedPublications();
            }
            private void SuppressFailedPublications()
            {
                foreach (var helper in Helpers) helper.SetVisible(false);
                foreach (var particle in ParticleTrails) particle.Gate();
                foreach (var publication in Skinned) publication.Gate();
            }
            private void ValidateSources()
            {
                if (!Root) throw new NotSupportedException("The retained stock original scene root was destroyed before its helpers drained.");
                Plan.RendererGroup?.ValidateOwnership();
                Root.GetComponentsInChildren(true, currentRenderers);
                Plan.RendererGroup?.FilterToOwnedRenderers(currentRenderers);
                var expected = Plan.Scope.Renderers;
                if (!currentRenderers.SequenceEqual(expected) || Root.GetComponentsInChildren<CanvasRenderer>(true).Length != 0)
                    throw new NotSupportedException("The retained stock source renderer membership changed; retire its complete original scope.");
                foreach (var source in Sources) source.Validate();
                foreach (var particle in ParticleTrails) particle.ValidateLive();
                foreach (var publication in Skinned) publication.ValidateForRoot();
                foreach (var use in Plan.Materials.Values) use.Validate();
            }
            internal void RecordScheduledCamera(Camera camera)
            {
                if (Closing || SourceFailure != null) return;
                scheduledCameras[camera] = Time.frameCount;
                if (camera != Set.PrimaryCamera || lastBoundFrame == Time.frameCount) return;
                lastBoundFrame = Time.frameCount; boundFrameCount++;
            }
            internal void RemoveCamera(Camera camera) => scheduledCameras.Remove(camera);
            internal void Close()
            {
                if (disposed) return;
                if (!Closing)
                {
                    Closing = true; retirementFrame = Time.frameCount;
                    foreach (var particle in ParticleTrails) particle.BeginRetirement();
                    foreach (var publication in Skinned) publication.BeginRetirement();
                }
                MaintainOwnedSuppression();
                Set.cleanupRoot = this;
                if (!PendingRetainedStockRoots.Contains(this)) PendingRetainedStockRoots.Add(this);
                try { Set.DetachRoot(this); }
                finally { Set.cleanupRoot = null; }
                PumpCleanup();
            }
            internal void PumpCleanup()
            {
                if (!Closing || disposed) return;
                foreach (var particle in ParticleTrails) particle.TryRelease();
                PumpSkinnedViews();
                if (Helpers.Any(helper => !helper.IsReleased) || ParticleTrails.Any(particle => !particle.IsReleased)
                    || Skinned.Any(publication => !publication.IsReleased) || Pending(pending)
                    || Time.frameCount <= Math.Max(retirementFrame, LastReferencedFrame)
                    || Set.views.Values.Any(view => view.IsInCameraScope || view.Feature.HasOpenNativeLease
                        || view.Feature.HasPendingGpuWorkThroughFrame(LastReferencedFrame))) return;
                Plan.DormantStaticDescendants.Retire();
                Plan.RendererGroup?.ValidateOwnership(permitDestroyedRenderers: true);
                if (claimed)
                {
                    // Each original-array publication has independently restored
                    // its source and drained every relevant view frontier above.
                    foreach (var source in Sources) if (source.Source && source.Source.forceRenderingOff) source.Source.forceRenderingOff = source.AuthoredForceOff;
                    Set.source.ReleaseRetainedStockSources(Plan.Scope.Renderers); claimed = false;
                }
                while (associations.Count != 0) { associations[0].Release(null, null, null); associations.RemoveAt(0); }
                while (currentAssociations.Count != 0) { currentAssociations[0].Release(); currentAssociations.RemoveAt(0); }
                while (nativeAssociations.Count != 0) { nativeAssociations[0].Release(); nativeAssociations.RemoveAt(0); }
                while (stockAssociations.Count != 0) { stockAssociations[0].Release(); stockAssociations.RemoveAt(0); }
                while (sceneCopies?.Count > 0) { sceneCopies[0].Release(); sceneCopies.RemoveAt(0); }
                foreach (var use in mappedUses) use.Dispose(); mappedUses.Clear();
                MeshLease?.Dispose();
                disposed = true; Set.registrations.Remove(this);
            }
            internal void PumpSkinnedViews()
            {
                if (Skinned.Count == 0) return;
                var previous = Set.cleanupRoot; Set.cleanupRoot = this;
                try { foreach (var publication in Skinned) publication.TryRelease(); }
                finally { Set.cleanupRoot = previous; }
            }
            /// <summary>Closes this root registration and pumps deferred cleanup. Keep borrowed source objects alive until ownership drains.</summary>
            public void Dispose() { if (!disposed) Set.client.host.Mutate(() => { Close(); PumpCleanup(); return true; }); }
        }
    }
}
