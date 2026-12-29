using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Vivify.Managers;

// During bundle setup only. Preserve the exact target object, including material references.
internal sealed class LegacyCameraTargets
{
    private readonly List<Camera> _cameras = new();
    private int _prepared, _live;
    private readonly PostProcessing.LegacySceneInputs? _inputs;

    internal LegacyCameraTargets(PostProcessing.LegacySceneInputs? inputs) => _inputs = inputs;

    internal void Prepare(GameObject prefab)
    {
        prefab.GetComponentsInChildren(true, _cameras);
        foreach (var camera in _cameras)
        {
            var target = camera.targetTexture;
            if (target == null) continue;
            _inputs?.RegisterTarget(target);
            if (target.depthStencilFormat != GraphicsFormat.None ||
                target.graphicsFormat == GraphicsFormat.None)
                continue;

            // Recreating a live texture here would discard its content.
            if (target.IsCreated())
            {
                ++_live;
                continue;
            }

            // Use URP's own default before the camera first renders, without forcing creation.
            var format = SystemInfo.GetGraphicsFormat(DefaultFormat.DepthStencil);
            if (format == GraphicsFormat.None)
                continue;
            target.depthStencilFormat = format;
            ++_prepared;
        }
        _cameras.Clear();
    }

    internal void Report()
    {
        if (_live != 0 || _prepared != 0)
            Debug.Log($"[BSLOP] Prefab camera depth prepared={_prepared} skippedLive={_live}");
    }
}
