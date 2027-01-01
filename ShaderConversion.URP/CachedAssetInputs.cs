using System.Collections.Generic;
using UnityEngine;

namespace ShaderConversion.URP;

/// <summary>Scene input lifetime for an extracted asset. The cache can keep the source
/// between uses without scheduling its rendering passes. Use on the Unity thread.</summary>
public sealed class CachedAssetInputs
{
    private List<GameObject>? _instances;

    internal CachedAssetInputs() { }

    /// <summary>Register a live consumer once, including any separately reused parts.
    /// Hidden instances keep their registration and resume on activation.</summary>
    public void Track(GameObject? instance)
    {
        if (instance == null) return;
        _instances ??= new List<GameObject>(2);
        if (!_instances.Contains(instance)) _instances.Add(instance);
    }

    internal bool Active
    {
        get
        {
            if (_instances == null) return false;
            for (int i = 0; i < _instances.Count; ++i)
            {
                var instance = _instances[i];
                if (instance != null && instance.activeInHierarchy) return true;
            }
            return false;
        }
    }

    // An instance may outlive its prefab during a cache refresh.
    internal bool CollectInstances()
    {
        if (_instances == null) return false;
        for (int i = _instances.Count - 1; i >= 0; --i)
            if (_instances[i] == null) _instances.RemoveAt(i);
        return _instances.Count != 0;
    }
}
