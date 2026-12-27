using System.Collections.Generic;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // One exact per-view Material slot, published by its separately typed geometry owner.
    internal interface IPreparedRetainedCapturePublication
    {
        Renderer Renderer { get; }
        bool IsSealed { get; }
        void Seal(Material copy);
        void ValidateCopy(Material copy);
        void ValidateLive(Material copy);
        void ValidatePublishedNativeState();
        IReadOnlyDictionary<string, object> Diagnostics();
    }
}
