using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using ShaderConversion;
using ShaderConversion.Unity;
using BeatShaderRuntime.Providers;

namespace BeatShaderRuntime
{
    internal sealed class RuntimeService : ILegacyShaderRuntimeProvider
    {
        // One explicitly shared reservation serves the active game camera. A different-camera
        // attachment requires that cohort to close first; native reservation/visibility guards remain authoritative.
        private const uint SharedRenderingLayerBit = 1u << 31;
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private readonly GameNativeShaderResources resources = new GameNativeShaderResources();
        private readonly LegacyShaderRuntimeHost host;
        private readonly LegacyShaderRuntime preflight;
        private IDisposable publication;
        private bool stopping, released;

        internal RuntimeService()
        {
            host = new LegacyShaderRuntimeHost(SharedRenderingLayerBit, resources);
            preflight = new LegacyShaderRuntime(SharedRenderingLayerBit, resources);
            CapabilityId = typeof(RuntimeService).Assembly.ManifestModule.ModuleVersionId.ToString("D")
                + ":" + typeof(LegacyShaderRuntimeHost).Assembly.ManifestModule.ModuleVersionId.ToString("D")
                + ":" + (AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => a.GetName().Name == "HMRendering")
                    ?.ManifestModule.ModuleVersionId.ToString("D") ?? "HMRendering-unavailable");
        }

        public string CapabilityId { get; }
        public uint ReservedRenderingLayerBits => SharedRenderingLayerBit;
        public INativeShaderResources NativeResources => resources;
        public ICurrentBloomFogSource BloomFogSource => resources;

        internal void Publish()
        {
            CheckOpen();
            if (publication != null) throw new InvalidOperationException("The runtime is already published.");
            publication = LegacyShaderRuntimeServices.Register(this);
        }

        public bool CanSupport(BundleConversionResult result, out string reason)
        {
            CheckOpen();
            return preflight.CanSupport(result, out reason);
        }

        public LegacyShaderRuntimeHost.Client CreateClient(string name)
        {
            CheckOpen();
            return host.CreateClient(name);
        }

        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            CheckThread();
            var result = new Dictionary<string, object>();
            foreach (var item in host.GetDiagnostics()) result.Add(item.Key, item.Value);
            result["ProviderCapabilityId"] = CapabilityId;
            result["ProviderStopping"] = stopping;
            result["ProviderReleased"] = released;
            result["NativeLights"] = resources.LightDiagnostics();
            result["NativeBloomFog"] = resources.BloomFogDiagnostics();
            return result;
        }

        internal bool Stop()
        {
            CheckThread();
            if (released) return true;
            stopping = true;
            publication?.Dispose();
            publication = null;
            host.Dispose();
            preflight.Dispose();
            if (host.HasPendingCleanup) return false;
            resources.Dispose();
            released = true;
            return true;
        }

        private void CheckThread()
        {
            if (thread != Thread.CurrentThread.ManagedThreadId)
                throw new InvalidOperationException("Use the shared shader runtime on its creating Unity main thread.");
        }

        private void CheckOpen()
        {
            CheckThread();
            if (stopping) throw new ObjectDisposedException(nameof(RuntimeService));
        }
    }
}
