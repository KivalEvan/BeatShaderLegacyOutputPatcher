using System;
using System.Collections.Generic;

namespace ShaderConversion.Unity
{
    internal static class OriginalPrivateObjectIdentity
    {
        // The existing private Shader allocation policy, shared with typed Mesh additions.
        internal static long Allocate(ISet<long> occupied)
        {
            if (occupied == null) throw new ArgumentNullException(nameof(occupied));
            long id = Allocate(occupied.Contains); occupied.Add(id); return id;
        }
        internal static long Allocate(Func<long, bool> occupied)
        {
            if (occupied == null) throw new ArgumentNullException(nameof(occupied));
            long id = long.MinValue;
            while (occupied(id)) id = checked(id + 1);
            return id;
        }
    }
}
