using System.Collections.Generic;

namespace ShaderConversion.Unity
{
    /// <summary>Borrowed app-scoped runtime supplied by an optional game integration mod.</summary>
    /// <remarks>Use on Unity's main thread, outside rendering callbacks. Consumers own their clients, camera
    /// attachments and registrations, and retain their assets through deferred cleanup. Never dispose the provider
    /// or its borrowed resource sources. The provider owns one shared host; closing a client leaves other clients active.</remarks>
    public interface ILegacyShaderRuntimeProvider
    {
        /// <summary>Stable identity for the installed implementation and its supported producer modules, for metadata cache invalidation.</summary>
        string CapabilityId { get; }
        /// <summary>Explicit rendering-layer pool reserved for the shared host. Keep waiting/failed owned ForwardBase clones clear of these bits.</summary>
        uint ReservedRenderingLayerBits { get; }
        /// <summary>Borrowed verifier for implemented native game inputs; does not imply support for every reported requirement.</summary>
        INativeShaderResources NativeResources { get; }
        /// <summary>Borrowed current-game bloom/fog publication observer; explicit routes must check its capability and freshness.</summary>
        ICurrentBloomFogSource BloomFogSource { get; }
        /// <summary>Checks ordinary runtime requirements before loading converted bytes. Registration approves structural bindings; frame services update current inputs.</summary>
        bool CanSupport(BundleConversionResult result, out string reason);
        /// <summary>Creates an independently disposable consumer handle. The label is diagnostic, not an ownership key.</summary>
        LegacyShaderRuntimeHost.Client CreateClient(string name);
        /// <summary>Returns the shared host's detached diagnostic snapshot; no rendering or GPU-completion claim is implied.</summary>
        IReadOnlyDictionary<string, object> GetDiagnostics();
    }
}
