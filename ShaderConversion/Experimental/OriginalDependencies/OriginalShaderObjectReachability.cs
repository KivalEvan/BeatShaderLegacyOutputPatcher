using System.Collections.Generic;
using System.Threading;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    // Consumes only resolved occurrences from ReadPointers. External binding, target identity,
    // font exclusivity and Shader dependency-cycle validation remain the coordinator's gates.
    internal static class OriginalShaderObjectReachability
    {
        internal static IEnumerable<OriginalGraphPointerOccurrence> Discover(IEnumerable<(string, long)> consumerObjects,
            IReadOnlyList<OriginalGraphPointerOccurrence> pointers, ISet<(string, long)> font, CancellationToken token)
        {
            var adjacency = new Dictionary<(string, long), List<OriginalGraphPointerOccurrence>>();
            foreach (var pointer in pointers)
            {
                token.ThrowIfCancellationRequested();
                var source = (pointer.SourceMemberId, pointer.OwnerPathId);
                var target = (pointer.TargetMemberId, pointer.PathId);
                if (pointer.RetentionOnlyPreload || font.Contains(source) || font.Contains(target)) continue;
                if (!adjacency.TryGetValue(source, out var children)) adjacency.Add(source, children = new List<OriginalGraphPointerOccurrence>());
                children.Add(pointer);
            }
            var reached = new HashSet<(string, long)>();
            var pending = new Queue<(string, long)>();
            foreach (var source in consumerObjects)
            {
                token.ThrowIfCancellationRequested();
                if (!font.Contains(source) && reached.Add(source)) pending.Enqueue(source);
            }
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                if (!adjacency.TryGetValue(pending.Dequeue(), out var children)) continue;
                foreach (var pointer in children)
                {
                    token.ThrowIfCancellationRequested();
                    var target = (pointer.TargetMemberId, pointer.PathId);
                    if (!reached.Add(target)) continue;
                    pending.Enqueue(target);
                    yield return pointer;
                }
            }
        }
    }
}
