using System;
using System.Linq;
using Unity.Collections;
using Unity.Content;
using Unity.IO.Archive;
using Unity.IO.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Loading;
using UObject = UnityEngine.Object;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    internal enum OriginalNativeStatus { Pending, Complete, Failed }
    internal sealed class OriginalNativeMember { internal string Name; internal ulong Bytes; }

    // Internal injection boundary for offline lifecycle probes, not a public alternate loading policy.
    internal interface IOriginalContentBackend
    {
        object CreateNamespace(string name);
        object Mount(object ns, string path, string prefix);
        OriginalNativeStatus MountStatus(object archive);
        string MountPath(object archive);
        OriginalNativeMember[] Members(object archive);
        object Load(object ns, string path, object[] dependencies);
        object[] GetContentFiles(object ns);
        OriginalNativeStatus LoadStatus(object file);
        UObject GetObject(object file, ulong pathId);
        object Unload(object file);
        bool UnloadComplete(object operation);
        object Unmount(object archive);
        bool UnmountComplete(object operation);
        void DeleteNamespace(object ns);
        object CloseCachedFileAsync(string path);
        bool CachedFileCloseComplete(object operation);
    }

    // Optional completion boundary, not an alternate backend or loading policy.
    internal interface IOriginalContentJobDiagnostics
    {
        bool UnmountComplete(object operation, Action beforeComplete, Action afterComplete);
        bool CachedFileCloseComplete(object operation, Action beforeComplete, Action afterComplete);
    }

    internal sealed class UnityOriginalContentBackend : IOriginalContentBackend, IOriginalContentJobDiagnostics
    {
        public object CreateNamespace(string name)
        {
            // All calls are serialized on the host main thread. Never claim an existing namespace.
            if (ContentNamespace.GetAll().Any(n => n.GetName() == name))
                throw new InvalidOperationException("Original-content namespace collision: " + name);
            return ContentNamespace.GetOrCreateNamespace(name);
        }
        public object Mount(object ns, string path, string prefix) => ArchiveFileInterface.MountAsync((ContentNamespace)ns, path, prefix);
        public OriginalNativeStatus MountStatus(object archive)
        {
            switch (((ArchiveHandle)archive).Status)
            {
                case ArchiveStatus.InProgress: return OriginalNativeStatus.Pending;
                case ArchiveStatus.Complete: return OriginalNativeStatus.Complete;
                default: return OriginalNativeStatus.Failed;
            }
        }
        public string MountPath(object archive) => ((ArchiveHandle)archive).GetMountPath().TrimEnd('/') + "/";
        public OriginalNativeMember[] Members(object archive) => ((ArchiveHandle)archive).GetFileInfo()
            .Select(m => new OriginalNativeMember { Name = m.Filename, Bytes = m.FileSize }).ToArray();
        public object Load(object ns, string path, object[] dependencies)
        {
            if (dependencies.Length == 0)
                return ContentLoadInterface.LoadContentFileAsync((ContentNamespace)ns, path, default(NativeArray<ContentFile>));
            using (var array = new NativeArray<ContentFile>(dependencies.Select(d => (ContentFile)d).ToArray(), Allocator.Temp))
                return ContentLoadInterface.LoadContentFileAsync((ContentNamespace)ns, path, array);
        }
        public OriginalNativeStatus LoadStatus(object file)
        {
            var handle = (ContentFile)file;
            if (!handle.IsValid) throw new InvalidOperationException("An owned ContentFile became invalid before ordered release.");
            switch (handle.LoadingStatus)
            {
                case LoadingStatus.InProgress: return OriginalNativeStatus.Pending;
                case LoadingStatus.Completed: return OriginalNativeStatus.Complete;
                default: return OriginalNativeStatus.Failed;
            }
        }
        public object[] GetContentFiles(object ns)
        {
            var handle = (ContentNamespace)ns;
            if (ContentLoadInterface.GetSceneFiles(handle).Length != 0)
                throw new InvalidOperationException("Unexpected scene content in an owned load-only namespace; cleanup is blocked.");
            return ContentLoadInterface.GetContentFiles(handle).Select(f => (object)f).ToArray();
        }
        public UObject GetObject(object file, ulong pathId) => ((ContentFile)file).GetObject(pathId);
        public object Unload(object file) => ((ContentFile)file).UnloadAsync();
        public bool UnloadComplete(object operation) => ((ContentFileUnloadHandle)operation).IsCompleted;
        public object Unmount(object archive) => ((ArchiveHandle)archive).Unmount();
        public bool UnmountComplete(object operation)
            => UnmountComplete(operation, null, null);
        public bool UnmountComplete(object operation, Action beforeComplete, Action afterComplete)
        {
            var job = (JobHandle)operation;
            if (!job.IsCompleted) return false;
            beforeComplete?.Invoke();
            job.Complete(); // IsCompleted alone does not release the JobHandle's safety/lifetime bookkeeping.
            afterComplete?.Invoke();
            return true;
        }
        public void DeleteNamespace(object ns)
        {
            var handle = (ContentNamespace)ns;
            if (ContentLoadInterface.GetContentFiles(handle).Length != 0 || ContentLoadInterface.GetSceneFiles(handle).Length != 0 ||
                ArchiveFileInterface.GetMountedArchives(handle).Length != 0)
                throw new InvalidOperationException("Owned namespace still contains native handles; deletion is blocked.");
            handle.Delete();
        }
        // These are unique staged disk paths read through the VFS, not FileHandles acquired by OpenFileAsync.
        public object CloseCachedFileAsync(string path) => AsyncReadManager.CloseCachedFileAsync(path);
        public bool CachedFileCloseComplete(object operation)
            => CachedFileCloseComplete(operation, null, null);
        public bool CachedFileCloseComplete(object operation, Action beforeComplete, Action afterComplete)
        {
            var job = (JobHandle)operation;
            if (!job.IsCompleted) return false;
            beforeComplete?.Invoke();
            job.Complete();
            afterComplete?.Invoke();
            return true;
        }
    }
}
