using System;
using IPA;
using UnityEngine;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace BeatShaderRuntime
{
    [Plugin(RuntimeOptions.SingleStartInit)]
    public sealed class Plugin
    {
        private Logger log;
        private RuntimePump pump;

        [Init]
        public void Init(Logger logger) { log = logger; }

        [OnStart]
        public void OnStart()
        {
            var service = new RuntimeService();
            GameObject root = null;
            try
            {
                root = new GameObject("Beat Shader Runtime");
                Object.DontDestroyOnLoad(root);
                pump = root.AddComponent<RuntimePump>();
                pump.Initialize(service, log);
                service.Publish();
            }
            catch
            {
                if (pump != null) pump.BeginStop();
                else { service.Stop(); if (root != null) Object.Destroy(root); }
                throw;
            }
            log.Info("Shared shader runtime available.");
        }

        [OnExit]
        public void OnExit() { if (pump != null) pump.BeginStop(); }
    }

    internal sealed class RuntimePump : MonoBehaviour
    {
        private RuntimeService service;
        private Logger log;
        private bool stopping;
        private string lastError;
        internal void Initialize(RuntimeService runtime, Logger logger) { service = runtime; log = logger; }
        internal void BeginStop() { stopping = true; TryStop(); }
        private void Update() { if (stopping) TryStop(); }
        private void TryStop()
        {
            try { if (service.Stop()) Object.Destroy(gameObject); }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            {
                string message = error.ToString();
                if (message == lastError) return;
                lastError = message;
                log.Error("Shared shader runtime cleanup is pending: " + message);
            }
        }
    }
}
