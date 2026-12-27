using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Main-thread owner for independent experimental load-only leases and their deferred native cleanup.</summary>
    /// <remarks>Create on the Unity main thread outside rendering callbacks. Call Pump once per Update from a host that outlives
    /// all leases and caller coroutines. Dispose requests release but does not interrupt native work or stop Pump.
    /// Keep the host alive until HasOutstandingOwnership is false. CleanupBlocked retains ownership until RetryCleanup succeeds.
    /// No renderer registration, spawning, object destruction, global builtin routing, or automatic production routing occurs.
    /// On the native Windows6000.3.19f1 backend, Begin methods reject a verified legacy AnimationClip inline read
    /// exceeding its sixteen-page cache before acquiring a lease. This temporary NotSupportedException boundary preserves
    /// the complete source; passing it does not qualify other native cache lifetimes or AnimationClip compatibility.</remarks>
    public sealed class OriginalContentLoader : IDisposable
    {
        private readonly int threadId, maximumLeases;
        private readonly string workspace, validationBoundary;
        private static readonly StringComparison PathComparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        private readonly IOriginalContentBackend backend;
        private readonly Func<string> token;
        private readonly OriginalContentDiagnostics diagnostics;
        private readonly bool guardNativeInlineReads;
        private readonly List<OriginalContentLease> leases = new List<OriginalContentLease>();
        private bool disposed, pumping;

        /// <summary>Creates an owner staging only unique child directories beneath an existing explicit workspace.</summary>
        /// <param name="workspaceDirectory">Absolute existing workspace directory, outside the running game's installation tree and without symlink ancestors.</param>
        /// <param name="maximumConcurrentLeases">Positive limit including loading, live and cleanup-blocked leases; default eight.</param>
        /// <exception cref="ArgumentException">Invalid, linked or running-game path.</exception>
        public OriginalContentLoader(string workspaceDirectory, int maximumConcurrentLeases = 8)
            : this(workspaceDirectory, new UnityOriginalContentBackend(), maximumConcurrentLeases,
                () => Guid.NewGuid().ToString("N").Substring(0, 13), Directory.GetParent(Application.dataPath)?.FullName) { }

        /// <summary>Creates an owner checking workspace paths only through an explicit caller-trusted anchor, inclusive.</summary>
        /// <param name="workspaceDirectory">Absolute existing owned workspace, equal to or beneath the anchor and outside the running game's installation tree.</param>
        /// <param name="trustedWorkspaceAnchor">Absolute existing directory whose physical location and parents the caller has verified and trusts.
        /// The anchor must not alias the game's installation tree. The anchor, workspace and intervening directories must not be symlinks or reparse points.</param>
        /// <param name="maximumConcurrentLeases">Positive limit including loading, live and cleanup-blocked leases; default eight.</param>
        /// <remarks>Ancestors above the anchor are not inspected. The caller owns their trust, including filesystem mappings and aliases.
        /// Checks repeat before staging and owned cleanup, but do not provide atomic protection against path swaps (TOCTOU) or adversarial confinement.</remarks>
        /// <exception cref="ArgumentException">Invalid, outside-anchor, linked or running-game path.</exception>
        public OriginalContentLoader(string workspaceDirectory, string trustedWorkspaceAnchor, int maximumConcurrentLeases = 8)
            : this(workspaceDirectory, trustedWorkspaceAnchor ?? throw new ArgumentNullException(nameof(trustedWorkspaceAnchor)),
                new UnityOriginalContentBackend(), maximumConcurrentLeases,
                () => Guid.NewGuid().ToString("N").Substring(0, 13), Directory.GetParent(Application.dataPath)?.FullName) { }

        internal OriginalContentLoader(string workspaceDirectory, IOriginalContentBackend backend, int maximumConcurrentLeases,
            Func<string> token, string protectedGameDirectory)
            : this(workspaceDirectory, null, backend, maximumConcurrentLeases, token, protectedGameDirectory) { }

        internal OriginalContentLoader(string workspaceDirectory, string trustedWorkspaceAnchor, IOriginalContentBackend backend,
            int maximumConcurrentLeases, Func<string> token, string protectedGameDirectory)
            : this(workspaceDirectory, trustedWorkspaceAnchor, backend, maximumConcurrentLeases, token, protectedGameDirectory, null) { }

        /// <summary>Creates an explicitly anchored owner with opt-in synchronous lifecycle diagnostics.</summary>
        /// <param name="workspaceDirectory">Absolute existing owned workspace outside the running game's installation.</param>
        /// <param name="trustedWorkspaceAnchor">Absolute existing caller-trusted physical anchor; intervening paths must not be links.</param>
        /// <param name="diagnostics">Non-null per-loader sink. Keep it alive until all leases drain; inspect its retained Error before claiming success.</param>
        /// <param name="maximumConcurrentLeases">Positive outstanding lease limit, including blocked cleanup.</param>
        /// <remarks>Creating Unity main thread only. Sink exceptions never interrupt acquired-handle storage or cleanup.
        /// Failed diagnostics refuse further acquisition and getters and request ordered release at the next safe boundary.</remarks>
        /// <exception cref="ArgumentException">Invalid workspace or anchor path.</exception>
        /// <exception cref="ArgumentNullException">The diagnostics or anchor is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The lease limit is not positive.</exception>
        public OriginalContentLoader(string workspaceDirectory, string trustedWorkspaceAnchor, OriginalContentDiagnostics diagnostics,
            int maximumConcurrentLeases = 8)
            : this(workspaceDirectory, trustedWorkspaceAnchor ?? throw new ArgumentNullException(nameof(trustedWorkspaceAnchor)),
                new UnityOriginalContentBackend(), maximumConcurrentLeases, () => Guid.NewGuid().ToString("N").Substring(0, 13),
                Directory.GetParent(Application.dataPath)?.FullName, diagnostics ?? throw new ArgumentNullException(nameof(diagnostics))) { }

        internal OriginalContentLoader(string workspaceDirectory, string trustedWorkspaceAnchor, IOriginalContentBackend backend,
            int maximumConcurrentLeases, Func<string> token, string protectedGameDirectory, OriginalContentDiagnostics diagnostics)
        {
            if (maximumConcurrentLeases <= 0) throw new ArgumentOutOfRangeException(nameof(maximumConcurrentLeases));
            workspace = ExistingAbsoluteDirectory(workspaceDirectory, nameof(workspaceDirectory));
            validationBoundary = trustedWorkspaceAnchor == null ? Path.GetPathRoot(workspace)
                : ExistingAbsoluteDirectory(trustedWorkspaceAnchor, nameof(trustedWorkspaceAnchor));
            ValidateWorkspacePath(workspace);
            if (!string.IsNullOrEmpty(protectedGameDirectory))
            {
                string game = CanonicalDirectory(protectedGameDirectory);
                if (IsSameOrBeneath(workspace, game, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Archive staging inside the running game's installation tree is forbidden: " + workspace, nameof(workspaceDirectory));
            }
            this.backend = backend ?? throw new ArgumentNullException(nameof(backend)); this.token = token;
            guardNativeInlineReads = backend is UnityOriginalContentBackend && Application.platform == RuntimePlatform.WindowsPlayer
                && Application.unityVersion == "6000.3.19f1";
            this.diagnostics = diagnostics;
            maximumLeases = maximumConcurrentLeases; threadId = Thread.CurrentThread.ManagedThreadId;
        }

        /// <summary>Starts a load-only lease. No files or native handles are allocated until Pump; an already canceled request acquires nothing.</summary>
        /// <param name="plan">Verified immutable pair and original container selection.</param>
        /// <param name="cancellationToken">Cancellation, including stale successful requests, requests ordered deferred release. It cannot abort native work.
        /// After successful loading, cancel only after caller-created instances and other borrowed asset users are gone, exactly as for Release.</param>
        /// <param name="whenLoaded">Optional main-thread callback. Exceptions are recorded as LoadError and request ordered release.</param>
        /// <param name="maximumLoadPolls">Positive bound on loading Pump calls, not milliseconds. Expiry retains native ownership and requests cleanup.</param>
        /// <returns>A caller lease retained by this owner until complete release.</returns>
        /// <exception cref="InvalidOperationException">Wrong thread, reentrancy or lease budget exhaustion.</exception>
        /// <exception cref="ObjectDisposedException">This owner has been disposed.</exception>
        public OriginalContentLease BeginLoad(OriginalContentLoadPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls);

        /// <summary>Begins a separately released experimental LOAD-ONLY observation of a verified unadmitted graph snapshot.</summary>
        /// <param name="plan">Distinct graph qualification plan; never renderer admission or source-history certification.</param>
        /// <param name="cancellationToken">Requests deferred ordered release, including after loading. Cannot abort native work.</param>
        /// <param name="whenLoaded">Optional creating-thread callback for load-only observation. Exceptions request release.</param>
        /// <param name="maximumLoadPolls">Positive loading Pump-call bound, not milliseconds. Expiry retains uncertain native ownership.</param>
        /// <returns>A lease retained until all native ownership and staged files drain.</returns>
        /// <remarks>The caller needs a separate live-run release. This API does not permit rendering, spawning, registration,
        /// dependency execution, font/script recovery or whole-asset recovery. Keep the host pumping after cancellation or Dispose.
        /// Use on the creating Unity main thread outside rendering callbacks. Never destroy returned source objects.</remarks>
        /// <exception cref="ArgumentNullException">The plan is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The loading poll bound is not positive.</exception>
        /// <exception cref="InvalidOperationException">Wrong thread, reentrancy, invalid isolation token or lease budget exhaustion.</exception>
        /// <exception cref="ObjectDisposedException">This owner has been disposed.</exception>
        public OriginalContentLease BeginQualificationLoad(OriginalGraphLoadQualificationPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls);

        /// <summary>Begins an explicitly opted-in development preview lease of a verified original dependency graph.</summary>
        /// <param name="plan">Separate controlled-preview snapshot, not a production admission or load-only qualification plan.</param>
        /// <param name="cancellationToken">Requests deferred release. After loading, cancel only after preview clones and other borrowed users are gone.</param>
        /// <param name="whenLoaded">Optional creating-thread callback; exceptions retain LoadError and request cleanup.</param>
        /// <param name="maximumLoadPolls">Positive loading Pump-call budget. Expiry cannot interrupt native work.</param>
        /// <returns>A retained lease allowing caller-owned preview clones and exact-identity registration under a separately configured preview runtime.</returns>
        /// <remarks>Never destroys source objects, recovers scripts/fonts, certifies dependency execution or grants production
        /// runtime admission. The caller must still prepare and fulfill every Shader runtime requirement before registration.
        /// Destroy caller-created clones before Release and continue independent Pump calls until all ownership drains.</remarks>
        /// <exception cref="ArgumentNullException">The plan is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The loading budget is not positive.</exception>
        /// <exception cref="InvalidOperationException">Wrong thread, reentrancy or exhausted outstanding lease budget.</exception>
        /// <exception cref="ObjectDisposedException">This owner has been disposed.</exception>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalGraphPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true);

        /// <summary>Begins a controlled preview of the complete consumer with only its verified required shared dependency projection.</summary>
        /// <param name="plan">Distinct projection plan; omits unrelated shared objects and never claims complete shared resource preservation.</param>
        /// <param name="cancellationToken">Requests deferred release; destroy caller-owned clones and release borrowed users before canceling a loaded lease.</param>
        /// <param name="whenLoaded">Optional creating-thread callback; exceptions retain LoadError and request cleanup.</param>
        /// <param name="maximumLoadPolls">Positive loading Pump-call budget; cannot interrupt native work.</param>
        /// <returns>A retained controlled-preview lease with exact owning getters for retained identities only.</returns>
        /// <remarks>Production runtime admission remains false. Shader requirements, native execution and visual correctness
        /// require separate verification. After content unloads, this route closes exact issued virtual content and verified
        /// stream cache keys before archive unmount, then retains ordinary physical closes and deletion guards.
        /// Destroy caller-owned clones before Release; keep pumping until all ownership drains.</remarks>
        /// <exception cref="ArgumentNullException">The plan is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The loading budget is not positive.</exception>
        /// <exception cref="InvalidOperationException">Wrong thread, reentrancy or exhausted lease budget.</exception>
        /// <exception cref="ObjectDisposedException">This owner has been disposed.</exception>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalSharedDependencyPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads the complete original consumer plus one receipt-bound private opaque depth Shader.</summary>
        /// <param name="plan">Exact original tuple and Material association; original objects and projected shared bytes remain intact.</param>
        /// <param name="cancellationToken">Requests deferred release after all borrowed users have retired.</param>
        /// <param name="whenLoaded">Optional creating-thread callback; exceptions request normal ordered cleanup.</param>
        /// <param name="maximumLoadPolls">Positive loading poll budget; cannot interrupt native work.</param>
        /// <returns>A controlled lease whose exact plan identity is required by the private Shader and owner getters.</returns>
        /// <remarks>Native program selection, input delivery and depth drawing remain unqualified. Retire borrowed users before
        /// Release and keep pumping until native ownership, cache closes and staged files drain.</remarks>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalOpaqueDepthPreviewPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads a verified selected-prefab ContentFile projection by its authenticated original PathID.</summary>
        /// <param name="plan">Distinct recursive owner-closure snapshot; not an AssetBundle/address-enumeration artifact.</param>
        /// <param name="cancellationToken">Requests deferred release after borrowed users are destroyed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive loading poll budget; native work is not interrupted.</param>
        /// <returns>A controlled lease with getters for retained objects only; release and pump until ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalSelectedPrefabPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads a safety-checked independent Material closure by its authenticated object identities.</summary>
        /// <remarks>Use the plan's matching typed asset catalog. Release after all native draw/material users retire.</remarks>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalSelectedMaterialPreviewPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads the private Shader of a prepared legacy graphics family in a fresh owned namespace.</summary>
        /// <remarks>Use the plan's GetPrivateShader once loaded. Retire all Material and render users before release.
        /// Keep pumping until all native handles and staged files are released.</remarks>
        public OriginalContentLease BeginControlledPreviewLoad(PreparedLegacyGraphicsPasses plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads an exact selected-prefab closure plus its one receipt-bound private five-stage shadow Shader.</summary>
        /// <param name="plan">Verified selected closure/private Shader composition and explicit getter manifest.</param>
        /// <param name="cancellationToken">Requests deferred release after borrowed users are destroyed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive loading poll budget; native work is not interrupted.</param>
        /// <returns>A controlled lease. Retire camera/shadow registrations and clones before release; pump until ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalRetainedMonoTessellationShadowPreviewPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads the original verified graph closure plus one receipt-bound private retained-MONO Texture3D Shader.</summary>
        /// <param name="plan">Exact source-plan composition with the private Shader present in its owning getter manifest.</param>
        /// <param name="cancellationToken">Requests deferred release after all borrowed users are retired.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive loading poll budget; native work is not interrupted.</param>
        /// <returns>A controlled lease. Retire shadow/camera registrations and clones before release; pump until ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalRetainedMonoShadowTexturePropertyPreviewPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads an explicit owned capture derivative through the existing controlled lifetime and cache-close contract.</summary>
        /// <param name="plan">Verified derivative plan; does not claim unchanged consumer bytes or production admission.</param>
        /// <param name="cancellationToken">Requests deferred release after borrowed renderer users are destroyed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive loading poll budget.</param>
        /// <returns>A retained lease; destroy clones before release and pump until all ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalCameraCapturePreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads a receipt-proved private scheduling derivative with the controlled lease and deferred cache-close lifetime.</summary>
        /// <param name="plan">Owned preview-only plan preserving object identities and input metadata.</param>
        /// <param name="cancellationToken">Requests release after borrowed users have been destroyed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive load-poll budget.</param>
        /// <returns>A retained lease that must be pumped until all ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalNativeSchedulingPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads a private tag-only SubShader identity derivative through the existing controlled lease lifetime.</summary>
        /// <param name="plan">Verified composed plan; identifying a primary grants no alternate-input or production privilege.</param>
        /// <param name="cancellationToken">Requests deferred release after borrowed users are destroyed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive load-poll budget.</param>
        /// <returns>A retained lease; release and pump until all native ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalSubshaderIdentityPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads a proved private equivalent-camera-variant derivative through the existing controlled lease lifetime.</summary>
        /// <param name="plan">Verified composed plan retaining original objects, reports, programs and native selection policy.</param>
        /// <param name="cancellationToken">Requests deferred release after borrowed users have been destroyed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive load-poll budget.</param>
        /// <returns>A retained controlled preview lease; release and pump until native ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalNativeVariantSelectionPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads a receipt-bound hidden-depth-property derivative through the existing controlled lease lifetime.</summary>
        /// <param name="plan">Verified property-only composition retaining all original Shader/Material objects and pass programs.</param>
        /// <param name="cancellationToken">Requests deferred release after borrowed users are destroyed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive load-poll budget.</param>
        /// <returns>A retained controlled preview lease; release and pump until all native ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalNativeDepthPropertyPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Begins an explicitly selected property-only Vertex bloom preview with exact typed added-Shader getters.</summary>
        /// <param name="plan">Verified bounded archive/report/property lineage; no texture or rendering permission is supplied.</param>
        /// <param name="cancellationToken">Requests deferred release; continue pumping until all owners drain.</param>
        /// <param name="whenLoaded">Optional creating-thread callback after the complete owning graph loads.</param>
        /// <param name="maximumLoadPolls">Positive Pump-call loading budget; does not interrupt native work.</param>
        /// <returns>A controlled lease retaining original and added objects, archives, caches and staging through normal release.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalVertexBloomPropertyPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return BeginOwnedLoad(plan.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);
        }

        /// <summary>Loads exact private named-global texture declarations through the existing controlled graph lease.</summary>
        /// <param name="plan">Verified property-only composition retaining every original program, Material and source object.</param>
        /// <param name="cancellationToken">Requests deferred release; continue pumping until all native owners drain.</param>
        /// <param name="whenLoaded">Optional creating-thread callback after complete graph loading.</param>
        /// <param name="maximumLoadPolls">Positive Pump-call budget; native pending work is not interrupted.</param>
        /// <returns>A controlled lease retaining original/private objects, archives and caches through normal release.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalNamedGlobalTexturePropertyPreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return BeginOwnedLoad(plan.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);
        }

        /// <summary>Loads an explicitly authenticated shared-viewport0 controlled-preview derivative; production admission remains false.</summary>
        /// <param name="plan">Verified derivative and exact expanded object membership.</param>
        /// <param name="cancellationToken">Cancels preparation through the normal pending-load lifecycle.</param>
        /// <param name="whenLoaded">Optional creating-thread callback after complete graph loading.</param>
        /// <param name="maximumLoadPolls">Positive Pump-call budget; native pending work is not interrupted.</param>
        /// <returns>The normal deferred-release controlled content lease.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalSharedViewport0PreviewPlan plan, CancellationToken cancellationToken = default,
            Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return BeginOwnedLoad(plan.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);
        }

        /// <summary>Stages the complete verified pair, mounts only its shared archive and loads only projected shared dependency ContentFiles for a separately owned preview consumer.</summary>
        /// <param name="plan">Complete consumer and exact required shared projection; no source bytes are changed.</param>
        /// <param name="cancellationToken">Requests deferred release. Do not cancel until the separate consumer's pending loads, asset users,
        /// unload and cached-file close have completed.</param>
        /// <param name="whenLoaded">Optional creating-thread callback; only shared owning getters are available.</param>
        /// <param name="maximumLoadPolls">Positive loading Pump-call budget; cannot interrupt native work.</param>
        /// <returns>A controlled shared-only lease with IncludesConsumerContentFiles=false. Consumer native getters always reject.</returns>
        /// <remarks>This explicit development route does not bind or qualify a separately loaded consumer's native dependencies.
        /// No consumer namespace or archive mount is acquired. Production admission remains false.
        /// Keep both staged archives owned until that consumer fully releases;
        /// continue independent Pump calls after Release until all shared/native/staging ownership drains.</remarks>
        /// <exception cref="ArgumentNullException">The plan is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The loading budget is not positive.</exception>
        /// <exception cref="InvalidOperationException">Wrong thread, reentrancy or exhausted lease budget.</exception>
        /// <exception cref="ObjectDisposedException">This owner has been disposed.</exception>
        public OriginalContentLease BeginControlledSharedDependencyPreviewLoad(OriginalSharedDependencyPreviewPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true,
                closeVirtualReadCache: true, sharedDependenciesOnly: true);

        /// <summary>Stages an exact tag-only identity pair while acquiring only its projected shared native handles.</summary>
        /// <param name="plan">An identity-only plan; capture and scheduling compositions are rejected.</param>
        /// <param name="cancellationToken">Deferred shared release request; a separate consumer owner must retain staging until its requests, unload and cache close drain.</param>
        /// <param name="whenLoaded">Optional creating-thread callback.</param>
        /// <param name="maximumLoadPolls">Positive shared loading poll budget.</param>
        /// <returns>A retained controlled shared-only lease; consumer signed-PathID getters remain unavailable.</returns>
        /// <exception cref="ArgumentNullException">The plan is null.</exception>
        /// <exception cref="NotSupportedException">The plan contains a preceding derivative.</exception>
        public OriginalContentLease BeginControlledSharedDependencyIdentityPreviewLoad(OriginalSubshaderIdentityPreviewPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (!plan.IsTagOnly) throw new NotSupportedException("Separate consumer ownership accepts identity tags only.");
            return BeginOwnedLoad(plan.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true,
                closeVirtualReadCache: true, sharedDependenciesOnly: true);
        }

        /// <summary>Loads a separately owned current-URP camera projection. Original scene objects stay in the source lease.</summary>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalCurrentUrpForwardPreviewPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data,cancellationToken,whenLoaded,maximumLoadPolls,controlledPreview:true,closeVirtualReadCache:true);

        /// <summary>Loads an append-only prepared camera-role graph through its exact original ContentFile ownership.</summary>
        /// <param name="plan">Verified actual final archives, complete original inventory and exact typed added-Shader lineage.</param>
        /// <param name="cancellationToken">Requests deferred release after caller-owned clones and borrowed users retire.</param>
        /// <param name="whenLoaded">Optional creating-thread callback; exceptions retain LoadError and request ordered cleanup.</param>
        /// <param name="maximumLoadPolls">Positive Pump-call budget; native operations are not interrupted.</param>
        /// <returns>A controlled full-graph lease; keep pumping until native, cache and staging ownership drains.</returns>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalPreparedGraphContentPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        /// <summary>Loads an owned capture-removal derivative, retaining its distinct predecessor and Shader lineage.</summary>
        /// <remarks>This is controlled preview ownership only. Rendering requirements and native capture safety remain independent.</remarks>
        public OriginalContentLease BeginControlledPreviewLoad(OriginalPreparedGraphCaptureLoadPlan plan,
            CancellationToken cancellationToken = default, Action<OriginalContentLease> whenLoaded = null, int maximumLoadPolls = 600)
            => BeginOwnedLoad(plan?.Data, cancellationToken, whenLoaded, maximumLoadPolls, controlledPreview: true, closeVirtualReadCache: true);

        private OriginalContentLease BeginOwnedLoad(OriginalContentPlanData plan, CancellationToken cancellationToken,
            Action<OriginalContentLease> whenLoaded, int maximumLoadPolls, bool controlledPreview = false, bool closeVirtualReadCache = false, bool sharedDependenciesOnly = false)
        {
            CheckThread(); if (disposed) throw new ObjectDisposedException(nameof(OriginalContentLoader));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (maximumLoadPolls <= 0) throw new ArgumentOutOfRangeException(nameof(maximumLoadPolls));
            if (leases.Count >= maximumLeases) throw new InvalidOperationException("Outstanding original-content lease budget exhausted.");
            string id = token();
            if (id == null || id.Length != 13 || id.Any(c => "0123456789abcdef".IndexOf(c) < 0)) throw new InvalidOperationException("Invalid isolation token.");
            if (diagnostics?.Error != null) throw new InvalidOperationException("Original-content diagnostics failed; new acquisition is refused.", diagnostics.Error);
            if (guardNativeInlineReads && !cancellationToken.IsCancellationRequested)
                OriginalContentInlineReadSafety.Validate(plan, sharedDependenciesOnly);
            var lease = new OriginalContentLease(this, backend, workspace, id, plan, cancellationToken, whenLoaded, maximumLoadPolls,
                diagnostics, controlledPreview, closeVirtualReadCache, sharedDependenciesOnly);
            leases.Add(lease); return lease;
        }

        /// <summary>Polls each owned lease once, without blocking or busy waits. Continue after Dispose and after caller coroutine disposal.</summary>
        public void Pump()
        {
            CheckThread(); pumping = true;
            try
            {
                // Lease callbacks can change lease state, while the owner guard prevents changes to the list.
                foreach (var lease in leases) lease.Advance();
                leases.RemoveAll(l => l.IsReleased);
            }
            finally { pumping = false; }
        }

        /// <summary>True until every content file, native operation, archive, namespace and staged file is actually released.</summary>
        public bool HasOutstandingOwnership { get { CheckThread(); return leases.Count != 0; } }
        /// <summary>Returns the first retained cleanup error in lease order, or null. Poll outside Pump on the owning thread.</summary>
        public string GetFirstCleanupError()
        {
            CheckThread();
            foreach (var lease in leases)
                if (lease.CleanupError != null) return lease.CaptureDiagnostics().CleanupError;
            return null;
        }
        /// <summary>Captures immutable managed diagnostics for currently retained leases, including errors swallowed by ordered cleanup.</summary>
        /// <returns>Snapshots bounded by this owner's configured lease budget. Each error text is capped at 4096 characters;
        /// no native handles, mutable plans or exception objects are exposed. Released leases are removed by Pump.</returns>
        /// <remarks>Call on the creating main thread outside Pump callbacks. A snapshot does not release or retry ownership.</remarks>
        /// <exception cref="InvalidOperationException">Wrong thread or reentry during Pump.</exception>
        public IReadOnlyList<OriginalContentLeaseDiagnosticSnapshot> CaptureLeases()
        { CheckThread(); return Array.AsReadOnly(leases.Select(lease => lease.CaptureDiagnostics()).ToArray()); }
        /// <summary>Requests idempotent release of every lease. Pump remains required; no native operation is treated as canceled/completed.</summary>
        public void Dispose()
        {
            CheckThread(); disposed = true;
            foreach (var lease in leases) lease.Release();
        }
        internal void CheckThread(bool allowPumpCallback = false)
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId) throw new InvalidOperationException("Original-content APIs require their creating Unity main thread.");
            if (pumping && !allowPumpCallback) throw new InvalidOperationException("Original-content owner APIs cannot be reentered during Pump.");
        }
        internal void ValidateWorkspacePath(string path)
        {
            path = CanonicalDirectory(path);
            if (!IsSameOrBeneath(path, validationBoundary, PathComparison))
                throw new ArgumentException("Archive staging path is outside the trusted workspace boundary '" + validationBoundary + "': " + path);
            for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Archive staging cannot traverse symlink/reparse-point directory: " + directory.FullName);
                if (!directory.Exists)
                    throw new ArgumentException("Archive staging directory no longer exists: " + directory.FullName);
                if (directory.FullName.Equals(validationBoundary, PathComparison)) return;
            }
            throw new ArgumentException("Archive staging path did not reach its trusted workspace boundary: " + path);
        }

        private static string ExistingAbsoluteDirectory(string path, string parameterName)
        {
            // IsPathRooted also accepts drive-relative and current-drive paths on Windows; those are not explicit absolute paths.
            if (path == null || !Path.IsPathRooted(path) ||
                (Path.DirectorySeparatorChar == '\\' && Path.GetPathRoot(path).Length < 3) || !Directory.Exists(path))
                throw new ArgumentException("An existing absolute directory is required: " + (path ?? "<null>"), parameterName);
            return CanonicalDirectory(path);
        }

        private static string CanonicalDirectory(string path)
        {
            string fullPath = Path.GetFullPath(path);
            string trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < Path.GetPathRoot(fullPath).Length ? Path.GetPathRoot(fullPath) : trimmed;
        }

        private static bool IsSameOrBeneath(string path, string boundary, StringComparison comparison)
        {
            string prefix = boundary.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? boundary : boundary + Path.DirectorySeparatorChar;
            return path.Equals(boundary, comparison) || path.StartsWith(prefix, comparison);
        }
    }
}
