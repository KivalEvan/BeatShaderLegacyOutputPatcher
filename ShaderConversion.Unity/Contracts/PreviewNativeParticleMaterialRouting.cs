using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Unity
{
    // Select private contracts by original slot use, never by shared Material alone.
    // The caller establishes native renderer/module state and exact handoff ownership.
    internal static class PreviewNativeParticleMaterialRouting
    {
        internal static IReadOnlyDictionary<T, PreviewMaterialPassSet> Select<T>(
            IReadOnlyDictionary<T, PreviewMaterialPassSet> materialPasses, T[] originals,
            bool nativeTrail, bool billboardPair, Func<int, T, bool> ownsBillboardUse, bool nativeCameraBody = false) where T : class
        {
            var selected = new Dictionary<T, PreviewMaterialPassSet>();
            foreach (var pair in materialPasses)
            {
                bool billboardUse = billboardPair && originals.Length == 2
                    && Enumerable.Range(0, 2).Any(slot => EqualityComparer<T>.Default.Equals(originals[slot], pair.Key)
                        && ownsBillboardUse != null && ownsBillboardUse(slot, pair.Key));
                var contracts = pair.Value.Contracts;
                if (contracts.Length == 1 && contracts[0].IsSelectedBillboardCameraCompanion && !billboardUse)
                {
                    selected.Add(pair.Key, new PreviewMaterialPassSet(pair.Value.Source,
                        new[] { contracts[0].BillboardCameraCompanionDefault }));
                    continue;
                }
                var kinds = contracts.Where(contract => contract.NativeScheduling != null)
                    .Select(contract => contract.NativeScheduling.OwnerKind).Distinct().ToArray();
                if (kinds.Length == 0
                    || nativeTrail && originals.Length == 2 && EqualityComparer<T>.Default.Equals(originals[1], pair.Key)
                        && kinds.All(kind => kind == PreviewNativeSchedulingOwnerKind.NoneModeTrail)
                    || billboardUse && kinds.All(kind => kind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail))
                    selected.Add(pair.Key, pair.Value);
                else if (nativeCameraBody && originals.Length >= 1 && originals.Length <= 2
                    && EqualityComparer<T>.Default.Equals(originals[0], pair.Key) && pair.Value.NativeCurrentArrayDepthDefault != null)
                    selected.Add(pair.Key, pair.Value.NativeCurrentArrayDepthDefault);
            }
            return selected;
        }
    }
}
