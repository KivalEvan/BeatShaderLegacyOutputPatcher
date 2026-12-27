using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    // A disabled/destroyed controller cannot run deferred destruction itself.
    internal sealed class PreviewResourceCleanup : MonoBehaviour
    {
        internal static void DestroyWhenUnborrowed(GameObject root, PreviewShaderCompatibility compatibility)
        {
            if (!root) return;
            if (!compatibility.RequiresBorrowedRootDrain) { Object.Destroy(root); return; }
            // Preview/card wrappers live in DontDestroyOnLoad and retain their entire borrowed subtree,
            // including meshes and Materials, until the independent resource owner has drained it.
            var host = new GameObject("AssetBundlePreview.RootRetirement");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<PreviewResourceCleanup>().StartCoroutine(RetireRoot(root, compatibility, host));
        }

        private static IEnumerator RetireRoot(GameObject root, PreviewShaderCompatibility compatibility, GameObject host)
        {
            while (compatibility.RequiresBorrowedRootDrain) yield return null;
            if (root) Object.Destroy(root);
            while (root) yield return null;
            Object.Destroy(host);
        }

        internal static void Schedule(GameObject root, IEnumerable<PreviewLoadedBundle> bundles, IEnumerable<Material> materials,
            PreviewShaderCompatibility compatibility, PreviewDependencySession dependencies, Logger logger)
        {
            if (root != null) { root.SetActive(false); DestroyWhenUnborrowed(root, compatibility); }
            var ownedBundles = bundles.Where(bundle => bundle != null).ToArray();
            var ownedMaterials = materials.Where(material => material != null).ToArray();
            var host = new GameObject("AssetBundlePreview.DeferredCleanup");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<PreviewResourceCleanup>().StartCoroutine(Cleanup(root, ownedBundles, ownedMaterials,
                compatibility, dependencies, logger, host));
        }

        private static IEnumerator Cleanup(GameObject root, PreviewLoadedBundle[] bundles, Material[] materials,
            PreviewShaderCompatibility compatibility, PreviewDependencySession dependencies, Logger logger, GameObject host)
        {
            yield return null;
            while (root != null) yield return null;
            while (compatibility.HasPendingCleanup) yield return null;
            foreach (var material in materials) if (material != null) Object.Destroy(material);
            yield return null;
            while (materials.Any(material => material != null)) yield return null;
            foreach (var bundle in bundles)
            {
                if (bundle == null) continue;
                try { bundle.Dispose(); }
                catch (System.Exception exception) { logger.Error("Preview deferred bundle cleanup failed: " + exception.Message
                    + ". The owned bundle and cleanup host remain retained. Investigate this cleanup failure before restarting; no automatic release retry is performed."); }
            }
            dependencies?.Close();
            while (dependencies != null && dependencies.HasOutstandingOwnership) yield return null;
            while (bundles.Any(bundle => bundle != null && !bundle.IsReleaseComplete)) yield return null;
            Object.Destroy(host);
        }
    }
}
