using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class ShaderHardwareTierPairing
    {
        internal static string Family(long tier, IEnumerable<long> global, IEnumerable<long> local)
            => tier.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(",", global.OrderBy(i => i))
                + "|" + string.Join(",", local.OrderBy(i => i));

        internal static void RequireStageCoverage<T>(IReadOnlyList<T> vertices, IReadOnlyList<T> fragments,
            Func<T, long> tier, Func<T, long[]> global, Func<T, long[]> local)
        {
            // A stage-only keyword does not restrict the other stage's selection.
            // Hardware tier still has to agree for every compatible shared selector.
            var commonGlobal = new HashSet<long>(vertices.SelectMany(global));
            commonGlobal.IntersectWith(fragments.SelectMany(global));
            var commonLocal = new HashSet<long>(vertices.SelectMany(local));
            commonLocal.IntersectWith(fragments.SelectMany(local));
            string Selector(T variant) => Family(tier(variant), global(variant).Where(commonGlobal.Contains),
                local(variant).Where(commonLocal.Contains));
            var vertexSelectors = new HashSet<string>(vertices.Select(Selector), StringComparer.Ordinal);
            Require(vertexSelectors.SetEquals(fragments.Select(Selector)),
                "Unpaired vertex/fragment hardware-tier feature family");
        }
    }
}
