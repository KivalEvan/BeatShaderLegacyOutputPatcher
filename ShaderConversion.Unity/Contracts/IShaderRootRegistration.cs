using System;

namespace ShaderConversion.Unity
{
    /// <summary>Owns one scene root's shader publication and deferred cleanup.</summary>
    /// <remarks>Use on the creating main thread, outside rendering callbacks. Camera-set readiness describes its primary camera;
    /// query that registration's camera-specific methods for additional views. Keep source assets alive until disposal succeeds
    /// and pending cleanup ends. Structural changes require retirement and registration again.</remarks>
    public interface IShaderRootRegistration : IDisposable
    {
        /// <summary>True after publication ownership has been released successfully.</summary>
        bool IsDisposed { get; }
        /// <summary>True while owned deferred destruction or restoration remains.</summary>
        bool HasPendingCleanup { get; }
        /// <summary>True when the primary camera has current successful service.</summary>
        bool IsReady { get; }
        /// <summary>Primary-camera or root ownership failure, or null.</summary>
        string Error { get; }
        /// <summary>Number of owned compatibility Material copies.</summary>
        int AppliedMaterialCount { get; }
        /// <summary>Successful primary-camera executions since admission.</summary>
        int BoundFrameCount { get; }
        /// <summary>Number of verified legacy ForwardBase renderers.</summary>
        int LegacyPassRendererCount { get; }
        /// <summary>Number of current-forward camera-role renderers.</summary>
        int CurrentForwardPassRendererCount { get; }
        /// <summary>Structural validation policy selected at admission.</summary>
        PreparedShaderValidationPolicy ValidationPolicy { get; }
        /// <summary>Maintains only the registration's owned source suppression.</summary>
        void MaintainOwnedSuppression();
    }
}
