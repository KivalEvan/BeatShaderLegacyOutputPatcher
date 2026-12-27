using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A shared vertex producer cannot switch viewport policy between linked fragment selectors.
    internal static class OriginalSourceViewportRouting
    {
        internal sealed class Stage
        {
            internal Stage(int program, StageConversionReport report, IEnumerable<int> linkedPrograms)
            {
                Program = program;
                ConsumesPixelCoordinates = report.Stage == "Fragment" && report.OriginalInputs.Any(input =>
                    input.SystemValue == DxbcFormat.Position && (input.ConsumedMask & 3) != 0);
                LinkedPrograms = linkedPrograms.ToArray();
            }

            internal int Program { get; }
            internal bool ConsumesPixelCoordinates { get; }
            internal int[] LinkedPrograms { get; }
        }

        internal static HashSet<int> Resolve(IEnumerable<Stage> qualifiedStereoStages)
        {
            var stages = qualifiedStereoStages.ToArray();
            var neighbors = stages.GroupBy(stage => stage.Program).ToDictionary(group => group.Key,
                group => new HashSet<int>(group.SelectMany(stage => stage.LinkedPrograms)));
            foreach (var edge in neighbors.SelectMany(pair => pair.Value.Select(linked => new { Source = pair.Key, Linked = linked })).ToArray())
            {
                RequireValid(neighbors.ContainsKey(edge.Linked), "Original source viewport link leaves its qualified SPI stage cohort");
                neighbors[edge.Linked].Add(edge.Source);
            }
            var required = new HashSet<int>(stages.Where(stage => stage.ConsumesPixelCoordinates).Select(stage => stage.Program));
            var pending = new Queue<int>(required);
            while (pending.Count != 0)
                foreach (int linked in neighbors[pending.Dequeue()])
                    if (required.Add(linked)) pending.Enqueue(linked);
            return required;
        }
    }
}
