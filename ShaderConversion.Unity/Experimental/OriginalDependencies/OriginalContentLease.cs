using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Observable ownership state; CleanupBlocked is not release and never authorizes file deletion.</summary>
    public enum OriginalContentLeaseState
    {
        /// <summary>Staging or native loading.</summary>
        Loading,
        /// <summary>All owning content files loaded; public object getters are available.</summary>
        Loaded,
        /// <summary>Ordered asynchronous release, possibly waiting indefinitely for native completion.</summary>
        Releasing,
        /// <summary>A cleanup API failed. Ownership remains retained; inspect CleanupError and explicitly retry.</summary>
        CleanupBlocked,
        /// <summary>All owned native and staging resources were actually released.</summary>
        Released
    }

    /// <summary>A lease of borrowed original source objects. Its plan determines load-only or controlled-preview use.</summary>
    /// <remarks>Use on the creating Unity main thread only. Never destroy source objects returned by this lease.
    /// Release/Dispose requests deferred cleanup; the independent OriginalContentLoader.Pump owner must remain alive.
    /// A native timeout/pending operation is not completion. A blocked cleanup retains handles/files and exposes its error.</remarks>
    public sealed class OriginalContentLease : IDisposable
    {
        private sealed class ArchiveSlot
        {
            internal object Namespace, Archive, Unmount;
            internal string Name, Prefix, Path, MountPath;
            internal OriginalArchiveRole Role;
        }
        private sealed class FileSlot
        {
            internal OriginalContentLoadPlan.Member Member;
            internal object Handle, Unload;
        }
        private sealed class StagedFileSlot
        {
            internal string Path;
            internal object CacheClose;
            internal bool CacheClosed;
        }
        private sealed class VirtualReadSlot
        {
            internal FileSlot Owner;
            internal string Path;
            internal object CacheClose;
            internal bool CacheClosed;
        }
        private readonly bool closeVirtualReadCache;
        private readonly List<VirtualReadSlot> virtualReads = new List<VirtualReadSlot>();
        private readonly OriginalContentLoader owner;
        private readonly IOriginalContentBackend backend;
        private readonly OriginalContentPlanData plan;
        private readonly CancellationToken cancellation;
        private readonly Action<OriginalContentLease> callback;
        private readonly int maximumLoadPolls;
        private readonly ArchiveSlot[] archives;
        private readonly FileSlot[] files;
        private readonly string directory;
        private readonly List<StagedFileSlot> stagedFiles = new List<StagedFileSlot>();
        private bool directoryOwned;
        private int stage, loadIndex, loadPolls;
        private OriginalContentLeaseState state;
        private Exception loadError, cleanupError;
        private readonly OriginalContentDiagnostics diagnostics;
        private readonly string leaseId;
        private readonly bool controlledPreview;
        private readonly bool sharedDependenciesOnly;
        private readonly bool hasSharedMembers;
        private int opaqueDepthBorrowers;
        private readonly HashSet<string> tracedPolls;
        private Dictionary<(string, long), (Camera Camera, RenderTexture Target)> acquiredPrefabCameras;

        internal OriginalContentLease(OriginalContentLoader owner, IOriginalContentBackend backend, string workspace, string token,
            OriginalContentPlanData plan, CancellationToken cancellation, Action<OriginalContentLease> callback, int maximumLoadPolls,
            OriginalContentDiagnostics diagnostics = null, bool controlledPreview = false, bool closeVirtualReadCache = false, bool sharedDependenciesOnly = false)
        {
            this.owner = owner; this.backend = backend; this.plan = plan; this.cancellation = cancellation;
            this.callback = callback; this.maximumLoadPolls = maximumLoadPolls;
            this.diagnostics = diagnostics; leaseId = token;
            this.controlledPreview = controlledPreview;
            this.closeVirtualReadCache = closeVirtualReadCache;
            this.sharedDependenciesOnly = sharedDependenciesOnly;
            hasSharedMembers = plan.Members.Any(member => member.Role == OriginalArchiveRole.SharedOriginal);
            if (diagnostics != null) tracedPolls = new HashSet<string>();
            directory = Path.Combine(workspace, "original-content-" + token);
            archives = new[] {
                new ArchiveSlot { Name = "OcS" + token, Prefix = plan.SharedPrefix, Role = OriginalArchiveRole.SharedOriginal, Path = Path.Combine(directory, "shared.bundle") },
                new ArchiveSlot { Name = "OcC" + token, Prefix = plan.ConsumerPrefix, Role = OriginalArchiveRole.Consumer, Path = Path.Combine(directory, "consumer.bundle") }
            };
            files = plan.Files.Where(m => !sharedDependenciesOnly || m.Role == OriginalArchiveRole.SharedOriginal)
                .Select(m => new FileSlot { Member = m }).ToArray();
        }

        /// <summary>Current main-thread lifecycle state.</summary>
        public OriginalContentLeaseState State { get { Check(); return state; } }
        /// <summary>True only while all content files are live and no release/cancellation has been requested.</summary>
        public bool IsLoaded { get { Check(); return state == OriginalContentLeaseState.Loaded && !cancellation.IsCancellationRequested; } }
        /// <summary>True only after complete native and staged-file release, never on timeout or cleanup failure.</summary>
        public bool IsReleased { get { Check(); return state == OriginalContentLeaseState.Released; } }
        /// <summary>True only for the separate controlled-preview API; never production admission or proof that Shader requirements are fulfilled.</summary>
        public bool ControlledPreviewAllowed { get { Check(); return controlledPreview; } }
        internal bool OwnsTagOnlyPair(OriginalSubshaderIdentityPreviewPlan expected)
        { Check(); return expected != null && ReferenceEquals(plan, expected.Data) && controlledPreview && sharedDependenciesOnly; }

        internal bool OwnsConsumerContent(OriginalContentPlanData expected)
        { Check(); return ReferenceEquals(plan, expected) && controlledPreview && !sharedDependenciesOnly; }

        internal bool OwnsLegacyGraphicsPlan(PreparedLegacyGraphicsPasses expected)
        {
            Check();
            return ReferenceEquals(plan, expected.Data) && controlledPreview && !sharedDependenciesOnly;
        }

        internal IDisposable BorrowLegacyGraphicsObjects(PreparedLegacyGraphicsPasses expected)
        {
            if (!OwnsLegacyGraphicsPlan(expected))
                throw new InvalidOperationException("Legacy graphics draws require the lease that owns their exact pass family.");
            RequireLive();
            return BorrowObjects();
        }

        internal bool OwnsPreparedGraphPlan(OriginalPreparedGraphContentPlan expected, PreparedBundleSource source)
        {
            Check();
            return expected != null && source != null && ReferenceEquals(expected.Source, source)
                && ReferenceEquals(plan, expected.Data) && controlledPreview && !sharedDependenciesOnly;
        }
        internal IDisposable BorrowPreparedGraphObjects(OriginalPreparedGraphContentPlan expected, PreparedBundleSource source)
        {
            Check(); RequireLive();
            if (!OwnsPreparedGraphPlan(expected, source))
                throw new InvalidOperationException("Prepared graph objects require their exact live publication plan and source inventory.");
            return BorrowObjects();
        }

        internal bool OwnsPreparedGraphPlan(OriginalPreparedGraphCaptureLoadPlan expected, PreparedBundleSource source)
        {
            Check();
            return expected != null && source != null && ReferenceEquals(expected.Source.Source, source)
                && ReferenceEquals(plan, expected.Data) && controlledPreview && !sharedDependenciesOnly;
        }
        internal IDisposable BorrowPreparedGraphObjects(OriginalPreparedGraphCaptureLoadPlan expected, PreparedBundleSource source)
        {
            Check(); RequireLive();
            if (!OwnsPreparedGraphPlan(expected, source))
                throw new InvalidOperationException("Capture-load graph objects require their exact live derivative plan and source inventory.");
            return BorrowObjects();
        }

        internal bool OwnsCurrentForwardPlan(OriginalCurrentUrpForwardPreviewPlan expected,bool projection)
        { Check(); return expected!=null && ReferenceEquals(plan,projection?expected.Data:expected.SourceData) && controlledPreview && !sharedDependenciesOnly; }
        internal IDisposable BorrowCurrentForwardObjects(OriginalCurrentUrpForwardPreviewPlan expected,bool projection)
        {
            Check(); RequireLive();
            if(!OwnsCurrentForwardPlan(expected,projection))throw new InvalidOperationException("Current forward requires its exact original/private content owner.");
            return BorrowObjects();
        }

        internal bool OwnsOpaqueDepthPlan(OriginalOpaqueDepthPreviewPlan expected)
        { Check(); return expected != null && ReferenceEquals(plan, expected.Data) && controlledPreview && !sharedDependenciesOnly; }

        internal IDisposable BorrowOpaqueDepthObjects(OriginalOpaqueDepthPreviewPlan expected)
        {
            Check(); RequireLive();
            if (!OwnsOpaqueDepthPlan(expected)) throw new InvalidOperationException("Opaque depth borrower requires the exact live full-consumer private plan.");
            return BorrowObjects();
        }

        private IDisposable BorrowObjects()
        {
            var borrow = new ContentBorrow(this);
            opaqueDepthBorrowers = checked(opaqueDepthBorrowers + 1);
            return borrow;
        }
        private sealed class ContentBorrow : IDisposable
        {
            private OriginalContentLease lease;
            internal ContentBorrow(OriginalContentLease lease) { this.lease = lease; }
            public void Dispose()
            {
                if (lease == null) return;
                lease.Check();
                if (lease.opaqueDepthBorrowers <= 0) throw new InvalidOperationException("Original content borrower ownership is inconsistent.");
                lease.opaqueDepthBorrowers--; lease = null;
            }
        }
        internal int OpaqueDepthBorrowerCount { get { Check(); return opaqueDepthBorrowers; } }

        /// <summary>Whether this route loads consumer ContentFiles. False for the explicit shared-dependency-only preview; consumer getters reject.</summary>
        public bool IncludesConsumerContentFiles { get { Check(); return !sharedDependenciesOnly; } }
        /// <summary>Load, cancellation, poll-budget or callback exception; null when no load failure occurred.</summary>
        public Exception LoadError { get { Check(); return loadError; } }
        /// <summary>Cleanup failure retaining ownership; null while cleanup is pending normally.</summary>
        public Exception CleanupError { get { Check(); return cleanupError; } }
        /// <summary>Fresh route-owned namespace names in shared, consumer order; an empty shared archive and the shared-only route's consumer are omitted. No preexisting namespace is claimed.</summary>
        public IReadOnlyList<string> NamespaceNames { get { Check(); return Array.AsReadOnly(archives
            .Where(a => (hasSharedMembers || a.Role != OriginalArchiveRole.SharedOriginal)
                && (!sharedDependenciesOnly || a.Role == OriginalArchiveRole.SharedOriginal)).Select(a => a.Name).ToArray()); } }
        /// <summary>Number of retained content handles, including pending loads and unloads.</summary>
        public int OwnedContentFileCount { get { Check(); return files.Count(f => f.Handle != null); } }
        /// <summary>Number of retained archive handles, including pending mounts and unmounts.</summary>
        public int OwnedArchiveCount { get { Check(); return archives.Count(a => a.Archive != null); } }
        /// <summary>Number of retained native namespaces.</summary>
        public int OwnedNamespaceCount { get { Check(); return archives.Count(a => a.Namespace != null); } }
        /// <summary>Number of retained physical and opted-in virtual per-path cache-close jobs, including failed completion polls.</summary>
        public int OwnedCachedFileCloseCount { get { Check(); return stagedFiles.Count(f => f.CacheClose != null) + virtualReads.Count(f => f.CacheClose != null); } }
        /// <summary>Number of owned staged archive paths retained until nonrecursive staging-directory removal confirms cleanup.
        /// These are ownership records, not a count of currently visible filesystem entries.</summary>
        public int OwnedStagedFileCount { get { Check(); return stagedFiles.Count; } }
        /// <summary>Unique owned staging directory; retained until all native ownership drains.</summary>
        public string StagingDirectory { get { Check(); return directory; } }

        internal OriginalContentLeaseDiagnosticSnapshot CaptureDiagnostics()
            => new OriginalContentLeaseDiagnosticSnapshot(leaseId, state, controlledPreview, plan.ConsumerMemberId, plan.ContainerAddress,
                directory, loadError, cleanupError, OwnedContentFileCount, OwnedArchiveCount, OwnedNamespaceCount,
                OwnedCachedFileCloseCount, OwnedStagedFileCount);

        /// <summary>Gets one original object by owning member and signed PathID. Does not search other files or substitute resources.</summary>
        /// <exception cref="InvalidOperationException">The lease is not live/loaded or ownership is being released.</exception>
        /// <exception cref="ArgumentException">The exact member/object identity is absent.</exception>
        /// <returns>The public owning ContentFile getter result, possibly null for an unavailable original script wrapper.</returns>
        public UObject GetObject(string memberId, long pathId)
        {
            Check(); RequireLive();
            if (sharedDependenciesOnly && plan.Members.Any(member => member.Id == memberId && member.Role == OriginalArchiveRole.Consumer))
                throw new InvalidOperationException("Consumer ContentFiles are intentionally not loaded by this shared-dependency-only preview lease.");
            var file = files.SingleOrDefault(f => f.Member.Id == memberId);
            if (file == null || !file.Member.Objects.ContainsKey(pathId)) throw new ArgumentException("Object identity is absent from its owning serialized member.");
            Trace("getter.enter", file: file, pathId: pathId);
            if (!CanAcquire()) throw new InvalidOperationException("Original-content diagnostic failure refuses the owning getter.", diagnostics.Error);
            try
            {
                var result = backend.GetObject(file.Handle, unchecked((ulong)pathId));
                if (plan.PrefabCameraTargets != null && plan.PrefabCameraTargets.TryGetValue((memberId, pathId), out var targets)
                    && result is GameObject prefab && prefab && !prefab.scene.IsValid())
                    RememberPrefabCameraTargets(targets);
                Trace("getter.return", file: file, pathId: pathId);
                return result;
            }
            catch { Trace("getter.exception", file: file, pathId: pathId); throw; }
        }

        private void RememberPrefabCameraTargets(OriginalGraphPointerOccurrence[] targets)
        {
            foreach (var target in targets)
            {
                var key = (target.SourceMemberId, target.OwnerPathId);
                if (acquiredPrefabCameras?.ContainsKey(key) == true) continue;
                var camera = GetObject(key.SourceMemberId, key.OwnerPathId) as Camera;
                var texture = GetObject(target.TargetMemberId, target.PathId) as RenderTexture;
                if (!camera || !texture || camera.gameObject.scene.IsValid() || camera.targetTexture != texture) continue;
                if (acquiredPrefabCameras == null)
                    acquiredPrefabCameras = new Dictionary<(string, long), (Camera, RenderTexture)>();
                acquiredPrefabCameras.Add(key, (camera, texture));
            }
        }
        /// <summary>Gets the original local GameObject selected through the plan's exact m_Container entry.</summary>
        /// <returns>The owning GameObject; throws if the native getter is missing or not a GameObject.</returns>
        public GameObject GetPrefab()
        {
            var prefab = GetObject(plan.ConsumerMemberId, plan.PrefabPathId) as GameObject;
            if (!prefab) throw new InvalidOperationException("The original container GameObject has no live public owning getter.");
            return prefab;
        }

        /// <summary>Idempotently requests release. Caller-created instances must already be destroyed; native cleanup remains deferred.</summary>
        public void Release()
        {
            Check(); TraceOnce("release.request");
            if (state != OriginalContentLeaseState.Released && state != OriginalContentLeaseState.CleanupBlocked)
                state = OriginalContentLeaseState.Releasing;
        }
        /// <summary>Equivalent to Release; does not block or abandon native ownership.</summary>
        public void Dispose() => Release();
        /// <summary>Explicitly retries a failed cleanup at its retained acquisition/operation boundary.
        /// Does not reissue a retained unload, unmount or file-cache close.</summary>
        public void RetryCleanup()
        {
            Check(); if (state != OriginalContentLeaseState.CleanupBlocked) return;
            cleanupError = null; state = OriginalContentLeaseState.Releasing;
        }

        /// <summary>Waits without driving the owner. Coroutine disposal or wait expiry requests release; the independent host must keep pumping.</summary>
        /// <param name="maximumFrames">Positive managed wait bound, default 600. Expiry does not mean native work completed.</param>
        /// <returns>A coroutine that completes only on a live loaded lease, otherwise throws its load/wait error.</returns>
        public IEnumerator WaitForLoad(int maximumFrames = 600)
        {
            Check(); if (maximumFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maximumFrames));
            return new LoadWait(this, maximumFrames);
        }
        private sealed class LoadWait : IEnumerator, IDisposable
        {
            private readonly OriginalContentLease lease;
            private readonly int maximumFrames;
            private int frames;
            private bool successful, disposed;
            internal LoadWait(OriginalContentLease lease, int maximumFrames) { this.lease = lease; this.maximumFrames = maximumFrames; }
            public object Current => null;
            public bool MoveNext()
            {
                lease.Check(); if (disposed || successful) return false;
                try
                {
                    if (lease.IsLoaded) { successful = true; return false; }
                    if (lease.State != OriginalContentLeaseState.Loading)
                        throw new InvalidOperationException("Original-content load did not produce a live lease.", lease.LoadError);
                    if (++frames > maximumFrames)
                        throw new TimeoutException("Managed original-content wait expired; native ownership is retained for deferred cleanup.");
                    return true;
                }
                catch { Dispose(); throw; }
            }
            public void Reset() => throw new NotSupportedException();
            public void Dispose()
            {
                lease.Check(); if (disposed) return;
                disposed = true; if (!successful) lease.Release();
            }
        }

        internal void Advance()
        {
            if (state == OriginalContentLeaseState.Released || state == OriginalContentLeaseState.CleanupBlocked) return;
            if (cancellation.IsCancellationRequested && state != OriginalContentLeaseState.Releasing)
            {
                TraceOnce("release.request");
                loadError = new OperationCanceledException(cancellation); state = OriginalContentLeaseState.Releasing;
            }
            if (diagnostics?.Error != null && (state == OriginalContentLeaseState.Loading || state == OriginalContentLeaseState.Loaded))
                state = OriginalContentLeaseState.Releasing;
            if (state == OriginalContentLeaseState.Loaded) return;
            if (state == OriginalContentLeaseState.Loading)
            {
                try
                {
                    if (++loadPolls > maximumLoadPolls) throw new TimeoutException("Original-content loading poll budget expired. Native operations are retained, not interrupted.");
                    AdvanceLoad();
                }
                catch (Exception error) { loadError = error; Trace("load.exception"); TraceOnce("release.request"); state = OriginalContentLeaseState.Releasing; }
                return;
            }
            try { AdvanceCleanup(); }
            catch (Exception error) { cleanupError = error; Trace("cleanup.exception"); state = OriginalContentLeaseState.CleanupBlocked; }
        }

        private void AdvanceLoad()
        {
            switch (stage)
            {
                case 0: Trace("staging.issue", path: directory); if (!CanAcquire()) return; StageFiles(); Trace("staging.return", path: directory); stage++; return;
                case 1: if (hasSharedMembers) CreateNamespace(archives[0]); stage++; return;
                case 2: if (!sharedDependenciesOnly) CreateNamespace(archives[1]); stage++; return;
                case 3: if (hasSharedMembers) Mount(archives[0]); stage++; return;
                case 4: if (!hasSharedMembers || CheckMount(archives[0])) stage++; return;
                case 5: if (!sharedDependenciesOnly) Mount(archives[1]); stage++; return;
                case 6: if (sharedDependenciesOnly || CheckMount(archives[1])) stage++; return;
            }
            if (loadIndex < files.Length)
            {
                var file = files[loadIndex];
                if (file.Handle == null)
                {
                    var archive = archives.Single(a => a.Role == file.Member.Role);
                    var dependencies = file.Member.Dependencies.Select(id => files.Single(f => f.Member.Id == id).Handle).ToArray();
                    if (dependencies.Any(d => d == null)) throw new InvalidOperationException("Ordinal dependencies are not acquired before their consumer.");
                    Trace("content.load.issue", archive, file);
                    if (!CanAcquire()) return;
                    string readPath = archive.MountPath + file.Member.Name;
                    if (closeVirtualReadCache)
                    {
                        // Record only issued read keys, before Load can throw after acquiring an internal cached reader.
                        virtualReads.Add(new VirtualReadSlot { Owner = file, Path = readPath });
                        foreach (var stream in plan.StreamReads.Where(s => s.OwnerMemberId == file.Member.Id))
                        {
                            int slash = readPath.LastIndexOf('/');
                            string streamPath = readPath.Substring(0, slash + 1) + stream.RelativePath;
                            if (!virtualReads.Any(read => read.Path == streamPath))
                                virtualReads.Add(new VirtualReadSlot { Owner = file, Path = streamPath });
                        }
                    }
                    file.Handle = backend.Load(archive.Namespace, readPath, dependencies);
                    if (file.Handle == null) throw new InvalidOperationException("Native load returned no ownership handle.");
                    Trace("content.load.owned", archive, file);
                    return;
                }
                TraceOnce("content.load.poll.enter", file: file);
                var status = backend.LoadStatus(file.Handle);
                TraceStatus("content.load", status, file: file);
                if (status == OriginalNativeStatus.Pending) return;
                if (status != OriginalNativeStatus.Complete) throw new InvalidOperationException("Original content load failed: " + file.Member.Id);
                loadIndex++; return;
            }
            state = OriginalContentLeaseState.Loaded;
            Trace("lease.loaded");
            if (!CanAcquire()) return;
            if (callback != null)
            {
                Trace("callback.enter"); if (!CanAcquire()) return;
                try { callback(this); Trace("callback.return"); }
                catch { Trace("callback.exception"); throw; }
            }
            if (cancellation.IsCancellationRequested) { loadError = new OperationCanceledException(cancellation); Release(); }
        }

        private bool CheckMount(ArchiveSlot archive)
        {
            TraceOnce("archive.mount.poll.enter", archive);
            var status = backend.MountStatus(archive.Archive);
            TraceStatus("archive.mount", status, archive);
            if (status == OriginalNativeStatus.Pending) return false;
            if (status != OriginalNativeStatus.Complete) throw new InvalidOperationException("Original archive mount failed: " + archive.Role);
            Trace("archive.members.enter", archive);
            archive.MountPath = backend.MountPath(archive.Archive);
            if (archive.MountPath != "ns:/" + archive.Name + "/" + archive.Prefix + "/") throw new InvalidOperationException("Native mount path differs from the validated relative join contract.");
            var actual = backend.Members(archive.Archive); var expected = plan.Members.Where(m => m.Role == archive.Role).ToArray();
            if (actual.Length != expected.Length || !expected.All(e => actual.Count(a => a.Name == e.Name && a.Bytes == e.Bytes) == 1))
                throw new InvalidOperationException("Native archive membership differs from the byte-bound plan.");
            Trace("archive.members.return", archive);
            return true;
        }

        private void CreateNamespace(ArchiveSlot archive)
        {
            Trace("namespace.create.issue", archive); if (!CanAcquire()) return;
            archive.Namespace = backend.CreateNamespace(archive.Name);
            Trace("namespace.create.owned", archive);
        }
        private void Mount(ArchiveSlot archive)
        {
            Trace("archive.mount.issue", archive); if (!CanAcquire()) return;
            archive.Archive = backend.Mount(archive.Namespace, archive.Path, archive.Prefix);
            Trace("archive.mount.owned", archive);
        }

        private bool CanAcquire()
        {
            if (diagnostics?.Error == null) return true;
            state = OriginalContentLeaseState.Releasing; return false;
        }
        private void Trace(string name, ArchiveSlot archive = null, FileSlot file = null, string path = null, long? pathId = null)
        {
            if (diagnostics == null || diagnostics.Error != null) return;
            try
            {
                if (file != null && archive == null) archive = archives.Single(a => a.Role == file.Member.Role);
                if (archive == null && path != null) archive = archives.SingleOrDefault(a => a.Path == path);
                diagnostics.Emit(new OriginalContentDiagnosticEvent(name, leaseId, archive?.Path, archive?.Name, archive?.Role,
                    file?.Member.Id, file?.Member.Name, path ?? (file != null ? archive.MountPath + file.Member.Name : archive?.Path),
                    file?.Member.Dependencies.ToArray(), pathId));
            }
            catch (Exception error) { diagnostics.RetainError(error); }
        }
        private void TraceOnce(string name, ArchiveSlot archive = null, FileSlot file = null, string path = null)
        {
            if (diagnostics == null || diagnostics.Error != null) return;
            try { if (tracedPolls.Add(name + ":" + (path ?? file?.Member.Id ?? archive?.Name))) Trace(name, archive, file, path); }
            catch (Exception error) { diagnostics.RetainError(error); }
        }
        private void TraceStatus(string phase, OriginalNativeStatus status, ArchiveSlot archive = null, FileSlot file = null)
            => TraceOnce(phase + (status == OriginalNativeStatus.Pending ? ".pending" : status == OriginalNativeStatus.Complete ? ".completed" : ".failed"), archive, file);

        private void StageFiles()
        {
            owner.ValidateWorkspacePath(Path.GetDirectoryName(directory));
            if (Directory.Exists(directory) || File.Exists(directory)) throw new IOException("Original-content staging identity collision.");
            Directory.CreateDirectory(directory); directoryOwned = true;
            WriteOwned(archives[0].Path, plan.SharedBytes, plan.SharedSha256);
            WriteOwned(archives[1].Path, plan.ConsumerBytes, plan.ConsumerSha256);
        }
        private void WriteOwned(string path, byte[] bytes, string hash)
        {
            if (OriginalContentLoadPlan.Hash(bytes) != hash) throw new InvalidDataException("Immutable plan bytes changed before staging.");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                stagedFiles.Add(new StagedFileSlot { Path = path }); // Retain a partially written owned file if Write/Dispose throws.
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        private void AdvanceCleanup()
        {
            // Private Materials/commands may still borrow the loaded Shaders.
            // Cancellation closes getters immediately; native unload waits for retirement.
            if (opaqueDepthBorrowers != 0) return;
            // Block before releasing native handles or bytes if an owned staging path was replaced by a link.
            if (directoryOwned) owner.ValidateWorkspacePath(directory);
            // A native call that throws without returning its acquired handle cannot supply an ordinal owner receipt.
            // Public enumeration includes pending/failed files. Block rather than unload dependencies beneath an unknown consumer.
            foreach (var archive in archives)
                if (archive.Namespace != null && backend.GetContentFiles(archive.Namespace).Any(actual => !files.Any(f => f.Handle != null && Equals(actual, f.Handle))))
                    throw new InvalidOperationException("Unaccounted native ContentFile in an owned namespace. Retain all handles, dependencies and archive bytes; no automatic recovery is safe.");
            // Unity can unload a texture before the borrowed prefab camera in the same file.
            if (acquiredPrefabCameras != null)
            {
                foreach (var binding in acquiredPrefabCameras.Values)
                    if (binding.Camera && binding.Target && binding.Camera.targetTexture == binding.Target)
                        binding.Camera.targetTexture = null;
                acquiredPrefabCameras = null;
            }
            // Reverse load order is consumer-first, then shared. Never unload a dependency while a consumer is pending.
            for (int i = files.Length - 1; i >= 0; i--)
            {
                var file = files[i]; if (file.Handle == null) continue;
                if (file.Unload == null)
                {
                    TraceOnce("content.release.load.poll.enter", file: file);
                    var status = backend.LoadStatus(file.Handle);
                    TraceStatus("content.release.load", status, file: file);
                    if (status == OriginalNativeStatus.Pending) return;
                    Trace("content.unload.issue", file: file);
                    file.Unload = backend.Unload(file.Handle);
                    if (file.Unload == null) throw new InvalidOperationException("Unload returned no completion handle.");
                    Trace("content.unload.owned", file: file);
                    return;
                }
                TraceOnce("content.unload.poll.enter", file: file);
                if (!backend.UnloadComplete(file.Unload)) { TraceOnce("content.unload.pending", file: file); return; }
                file.Handle = null; file.Unload = null; Trace("content.unload.completed", file: file); return;
            }
            // Only the projected preview route closes issued virtual read keys while their mounts still exist.
            // Completion is an ownership boundary, not proof that a cache entry matched or a physical handle disappeared.
            for (int i = virtualReads.Count - 1; i >= 0; i--)
            {
                var read = virtualReads[i]; if (read.CacheClosed) continue;
                if (read.CacheClose == null)
                {
                    Trace("virtual.cache.close.issue", file: read.Owner, path: read.Path);
                    read.CacheClose = backend.CloseCachedFileAsync(read.Path);
                    if (read.CacheClose == null) throw new InvalidOperationException("Virtual cached-file close returned no completion handle.");
                    Trace("virtual.cache.close.owned", file: read.Owner, path: read.Path); return;
                }
                TraceOnce("virtual.cache.close.poll.enter", file: read.Owner, path: read.Path);
                bool complete = diagnostics != null && backend is IOriginalContentJobDiagnostics jobs
                    ? jobs.CachedFileCloseComplete(read.CacheClose,
                        () => Trace("virtual.cache.close.job.complete.enter", file: read.Owner, path: read.Path),
                        () => Trace("virtual.cache.close.job.complete.return", file: read.Owner, path: read.Path))
                    : backend.CachedFileCloseComplete(read.CacheClose);
                if (!complete) { TraceOnce("virtual.cache.close.pending", file: read.Owner, path: read.Path); return; }
                read.CacheClosed = true; read.CacheClose = null; Trace("virtual.cache.close.completed", file: read.Owner, path: read.Path); return;
            }
            for (int i = archives.Length - 1; i >= 0; i--)
            {
                var archive = archives[i]; if (archive.Archive == null) continue;
                if (archive.Unmount == null)
                {
                    TraceOnce("archive.release.mount.poll.enter", archive);
                    var status = backend.MountStatus(archive.Archive);
                    TraceStatus("archive.release.mount", status, archive);
                    if (status == OriginalNativeStatus.Pending) return;
                    Trace("archive.unmount.issue", archive);
                    archive.Unmount = backend.Unmount(archive.Archive);
                    if (archive.Unmount == null) throw new InvalidOperationException("Unmount returned no completion handle.");
                    Trace("archive.unmount.owned", archive);
                    return;
                }
                TraceOnce("archive.unmount.poll.enter", archive);
                bool complete = diagnostics != null && backend is IOriginalContentJobDiagnostics jobs
                    ? jobs.UnmountComplete(archive.Unmount, () => Trace("archive.unmount.job.complete.enter", archive), () => Trace("archive.unmount.job.complete.return", archive))
                    : backend.UnmountComplete(archive.Unmount);
                if (!complete) { TraceOnce("archive.unmount.pending", archive); return; }
                archive.Archive = null; archive.Unmount = null; Trace("archive.unmount.completed", archive); return;
            }
            for (int i = archives.Length - 1; i >= 0; i--)
            {
                var archive = archives[i]; if (archive.Namespace == null) continue;
                Trace("namespace.delete.issue", archive);
                backend.DeleteNamespace(archive.Namespace); archive.Namespace = null; Trace("namespace.delete.return", archive); return;
            }
            // Unmount completion is not a receipt for closing AsyncReadManager's internal disk-file cache.
            // Close only our exact staged paths after all native consumers/mounts drain, including partial/failed loads.
            for (int i = stagedFiles.Count - 1; i >= 0; i--)
            {
                var file = stagedFiles[i]; if (file.CacheClosed) continue;
                if (file.CacheClose == null)
                {
                    Trace("cache.close.issue", path: file.Path);
                    file.CacheClose = backend.CloseCachedFileAsync(file.Path);
                    if (file.CacheClose == null) throw new InvalidOperationException("Cached-file close returned no completion handle.");
                    Trace("cache.close.owned", path: file.Path);
                    return;
                }
                TraceOnce("cache.close.poll.enter", path: file.Path);
                bool complete = diagnostics != null && backend is IOriginalContentJobDiagnostics jobs
                    ? jobs.CachedFileCloseComplete(file.CacheClose, () => Trace("cache.close.job.complete.enter", path: file.Path), () => Trace("cache.close.job.complete.return", path: file.Path))
                    : backend.CachedFileCloseComplete(file.CacheClose);
                if (!complete) { TraceOnce("cache.close.pending", path: file.Path); return; }
                file.CacheClosed = true; file.CacheClose = null; Trace("cache.close.completed", path: file.Path); return;
            }
            if (directoryOwned)
            {
                foreach (var file in stagedFiles) { Trace("staged.file.delete.issue", path: file.Path); File.Delete(file.Path); Trace("staged.file.delete.return", path: file.Path); }
                // Windows can accept File.Delete while an open file is still pending deletion. Keep every path
                // until nonrecursive directory removal succeeds; unknown entries still block rather than being deleted.
                Trace("staged.directory.delete.issue", path: directory);
                Directory.Delete(directory, false); directoryOwned = false; stagedFiles.Clear();
                Trace("staged.directory.delete.return", path: directory);
            }
            state = OriginalContentLeaseState.Released;
            Trace("lease.released");
        }
        private void RequireLive()
        {
            if (!IsLoaded) throw new InvalidOperationException("Original objects are available only while this lease is loaded and live.");
        }
        private void Check() => owner.CheckThread(allowPumpCallback: true);
    }
}
