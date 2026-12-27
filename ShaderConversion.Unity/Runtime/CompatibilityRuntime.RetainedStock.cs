using System.Collections.Generic;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal sealed partial class CompatibilityRuntime
    {
        internal void ClaimRetainedStockSources(IEnumerable<Renderer> renderers)
        { CheckAccess(); ClaimRenderers(renderers); }
        internal void ReleaseRetainedStockSources(IEnumerable<Renderer> renderers)
        { CheckAccess(); ReleaseRenderers(renderers); }
    }
}
