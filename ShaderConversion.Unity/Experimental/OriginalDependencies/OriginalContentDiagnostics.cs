using System;
using System.Collections.Generic;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>One immutable managed lifecycle boundary; no native handles or inferred object names.</summary>
    public sealed class OriginalContentDiagnosticEvent
    {
        /// <summary>Stable phase name. Issue/owned/pending/completed are distinct, not interchangeable.</summary>
        public string EventName { get; }
        /// <summary>Unique lease isolation token.</summary>
        public string LeaseId { get; }
        /// <summary>Exact staged archive disk path, when applicable.</summary>
        public string ArchivePath { get; }
        /// <summary>Fresh owning namespace name, when applicable.</summary>
        public string NamespaceName { get; }
        /// <summary>Declared source archive role, when applicable.</summary>
        public OriginalArchiveRole? Role { get; }
        /// <summary>Exact source member ID, when applicable.</summary>
        public string MemberId { get; }
        /// <summary>Exact source member name, when applicable.</summary>
        public string MemberName { get; }
        /// <summary>Exact native member path or owned disk path for the operation.</summary>
        public string NativePath { get; }
        /// <summary>Declared dependency member IDs in ordinal order, retaining repeats.</summary>
        public IReadOnlyList<string> DependencyMemberIds { get; }
        /// <summary>Signed owning getter path ID, without reinterpretation.</summary>
        public long? PathId { get; }
        internal OriginalContentDiagnosticEvent(string eventName, string leaseId, string archivePath,
            string namespaceName, OriginalArchiveRole? role, string memberId, string memberName,
            string nativePath, string[] dependencies, long? pathId)
        {
            EventName = eventName; LeaseId = leaseId; ArchivePath = archivePath; NamespaceName = namespaceName;
            Role = role; MemberId = memberId; MemberName = memberName; NativePath = nativePath;
            DependencyMemberIds = Array.AsReadOnly(dependencies ?? Array.Empty<string>()); PathId = pathId;
        }
    }

    /// <summary>Optional synchronous sink for one loader's managed phase records. Performs no I/O itself.</summary>
    /// <remarks>Use only on the loader's creating Unity main thread, outside rendering callbacks. The sink must not
    /// reenter owner/lease APIs. It owns persistence and flushing before returning. Keep it alive until all ownership drains.
    /// The first sink exception is retained separately from LoadError/CleanupError; subsequent emissions stop. New acquisition
    /// and getters are refused at safe boundaries, while Pump continues ordered cleanup without diagnostic exceptions.
    /// A failed sink invalidates diagnostic success, even if cleanup succeeds. Synchronous diagnostics change timing.</remarks>
    public sealed class OriginalContentDiagnostics
    {
        private readonly Action<OriginalContentDiagnosticEvent> sink;
        /// <summary>First observer exception, retained for the lifetime of this diagnostic session; null before failure.</summary>
        public Exception Error { get; private set; }
        /// <summary>Creates an opt-in sink. The caller owns its lifetime, I/O and diagnostic-success decision.</summary>
        /// <param name="sink">Non-null synchronous phase observer, required to persist important boundaries before returning.</param>
        /// <exception cref="ArgumentNullException">The sink is null.</exception>
        public OriginalContentDiagnostics(Action<OriginalContentDiagnosticEvent> sink)
        { this.sink = sink ?? throw new ArgumentNullException(nameof(sink)); }
        internal void Emit(OriginalContentDiagnosticEvent record)
        {
            if (Error != null) return;
            try { sink(record); }
            catch (Exception error) { Error = error; }
        }
        internal void RetainError(Exception error) { if (Error == null) Error = error; }
    }
}
