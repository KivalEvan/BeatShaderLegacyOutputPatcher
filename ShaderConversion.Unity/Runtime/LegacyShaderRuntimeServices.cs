using System;
using System.Threading;

namespace ShaderConversion.Unity
{
    /// <summary>Optional discovery point that does not require consumers to reference a game plugin assembly.</summary>
    public static class LegacyShaderRuntimeServices
    {
        private static ILegacyShaderRuntimeProvider current;

        /// <summary>The borrowed published provider, or null when no runtime mod is active. Use its APIs on Unity's main thread.</summary>
        public static ILegacyShaderRuntimeProvider Current => Volatile.Read(ref current);

        /// <summary>Publishes one provider. Dispose the returned publication before shutting the provider down.</summary>
        /// <remarks>Publication and removal run on the same Unity main thread. Removal does not dispose clients or the provider.
        /// Existing consumer handles retain their own lifetime obligations. A second active provider is rejected.</remarks>
        /// <exception cref="ArgumentNullException">The provider is null.</exception>
        /// <exception cref="InvalidOperationException">A provider is already published.</exception>
        public static IDisposable Register(ILegacyShaderRuntimeProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            var publication = new Publication(provider);
            if (Interlocked.CompareExchange(ref current, provider, null) != null)
                throw new InvalidOperationException("A shader runtime provider is already published.");
            return publication;
        }

        private sealed class Publication : IDisposable
        {
            private readonly int thread = Thread.CurrentThread.ManagedThreadId;
            private ILegacyShaderRuntimeProvider provider;
            internal Publication(ILegacyShaderRuntimeProvider provider) { this.provider = provider; }
            public void Dispose()
            {
                if (thread != Thread.CurrentThread.ManagedThreadId)
                    throw new InvalidOperationException("Remove the runtime publication on its creating Unity main thread.");
                if (provider == null) return;
                if (!ReferenceEquals(Interlocked.CompareExchange(ref current, null, provider), provider))
                    throw new InvalidOperationException("The runtime publication no longer owns its provider.");
                provider = null;
            }
        }
    }
}
