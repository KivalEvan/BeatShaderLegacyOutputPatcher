using IPA;
using System.IO;
using System;
using UnityEngine;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    [Plugin(RuntimeOptions.SingleStartInit)]
    public sealed class Plugin
    {
        private Logger logger;
        private GameObject host;

        [Init]
        public void Init(Logger logger) => this.logger = logger;

        [OnStart]
        public void OnStart()
        {
            host = new GameObject("AssetBundlePreview.Host");
            Object.DontDestroyOnLoad(host);
            var modePath = Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserData", "AssetBundlePreview", "preview-mode.json");
            try
            {
                var options = new PreviewStartupOptions();
                if (File.Exists(modePath))
                    options = PreviewStartupOptions.Parse(PreviewControlFile.Read(modePath));
                Behaviour controller;
                if (options.Mode == "single")
                {
                    var preview = host.AddComponent<PreviewController>();
                    preview.Initialize(logger);
                    controller = preview;
                }
                else
                {
                    var gallery = host.AddComponent<GalleryController>();
                    gallery.Initialize(logger, options.Mode == "folders", options.PageSize, options.Layout);
                    controller = gallery;
                }
                if (controller.isActiveAndEnabled)
                    host.AddComponent<VrPreviewAutoAgree>().Initialize(() => controller != null && controller.isActiveAndEnabled,
                        message => logger.Info(message), message => logger.Warn(message), options.AutoAgreeInVr);
            }
            catch (Exception exception) { logger.Error("Preview not started: " + exception.Message + " Fix preview-mode.json and restart; no game settings were changed."); }
        }

        [OnExit]
        public void OnExit()
        {
            if (host != null) Object.Destroy(host);
        }
    }
}
