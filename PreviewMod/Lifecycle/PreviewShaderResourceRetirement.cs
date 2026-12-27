using ShaderConversion.Unity;

namespace AssetBundlePreview
{
    // The runtime borrows these providers through input and queued-draw validation.
    // Retain their observations until every runtime-owned registration/resource drains.
    internal sealed class PreviewShaderResourceRetirement
    {
        private readonly PreviewMonoShaderRuntime runtime;
        private GameNativeShaderResources resources;

        internal PreviewShaderResourceRetirement(PreviewMonoShaderRuntime runtime, GameNativeShaderResources resources)
        {
            this.runtime = runtime;
            this.resources = resources;
        }

        internal bool TryRelease()
        {
            runtime.PumpCleanup();
            if (runtime.HasOutstandingOwnership) return false;
            resources?.Dispose(); resources = null;
            return true;
        }
    }
}
