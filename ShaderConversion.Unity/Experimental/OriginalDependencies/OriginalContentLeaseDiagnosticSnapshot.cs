using System;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Immutable managed observation of one currently retained lease; contains no native handles or cleanup authority.</summary>
    public sealed class OriginalContentLeaseDiagnosticSnapshot
    {
        internal OriginalContentLeaseDiagnosticSnapshot(string leaseId, OriginalContentLeaseState state, bool controlledPreview,
            string member, string address, string directory, Exception loadError, Exception cleanupError,
            int contentFiles, int archives, int namespaces, int cacheCloses, int stagedFiles)
        {
            LeaseId = leaseId; State = state; ControlledPreviewAllowed = controlledPreview;
            ConsumerMemberId = member; ContainerAddress = address; StagingDirectory = directory;
            LoadError = ErrorText(loadError); LoadErrorHResult = loadError?.HResult;
            CleanupError = ErrorText(cleanupError); CleanupErrorHResult = cleanupError?.HResult;
            OwnedContentFileCount = contentFiles; OwnedArchiveCount = archives; OwnedNamespaceCount = namespaces;
            OwnedCachedFileCloseCount = cacheCloses; OwnedStagedFileCount = stagedFiles;
        }
        /// <summary>Fresh native namespace isolation token for this lease.</summary>
        public string LeaseId { get; }
        /// <summary>Lifecycle state at capture; CleanupBlocked still retains ownership.</summary>
        public OriginalContentLeaseState State { get; }
        /// <summary>Controlled-preview opt-in only; never production admission.</summary>
        public bool ControlledPreviewAllowed { get; }
        /// <summary>Exact selected consumer member key.</summary>
        public string ConsumerMemberId { get; }
        /// <summary>Exact selected original container address.</summary>
        public string ContainerAddress { get; }
        /// <summary>Exact owned staging directory.</summary>
        public string StagingDirectory { get; }
        /// <summary>Load/cancellation error text, at most 4096 characters; null when no error was retained.</summary>
        public string LoadError { get; }
        /// <summary>Retained load exception HResult, or null.</summary>
        public int? LoadErrorHResult { get; }
        /// <summary>Cleanup error text, at most 4096 characters; null when no error was retained.</summary>
        public string CleanupError { get; }
        /// <summary>Retained cleanup exception HResult, or null.</summary>
        public int? CleanupErrorHResult { get; }
        /// <summary>Retained content handles, including pending operations.</summary>
        public int OwnedContentFileCount { get; }
        /// <summary>Retained archive handles, including pending operations.</summary>
        public int OwnedArchiveCount { get; }
        /// <summary>Retained native namespaces.</summary>
        public int OwnedNamespaceCount { get; }
        /// <summary>Retained physical and opted-in virtual cache-close jobs.</summary>
        public int OwnedCachedFileCloseCount { get; }
        /// <summary>Owned staged path records retained until nonrecursive directory removal succeeds.</summary>
        public int OwnedStagedFileCount { get; }
        private static string ErrorText(Exception error)
        { if (error == null) return null; string text = error.ToString(); return text.Length <= 4096 ? text : text.Substring(0, 4093) + "..."; }
    }
}
