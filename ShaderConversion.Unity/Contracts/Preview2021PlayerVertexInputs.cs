using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderConversion.Core;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    internal static partial class Preview2021PlayerProgramReader
    {
        internal sealed class VertexSource
        {
            internal readonly int OriginalProgramIndex, SelectedProgramIndex;
            internal readonly byte[] OriginalDxbc, SelectedDxbc, ChannelBindings;
            internal readonly StageConversionReport Conversion;
            internal readonly bool StaticFirstEye;

            internal VertexSource(Variant selected, StageConversionReport conversion)
            {
                OriginalProgramIndex = selected.OriginalVariant.ProgramIndex;
                SelectedProgramIndex = selected.ProgramIndex;
                OriginalDxbc = (byte[])((byte[])Member(selected.OriginalProgram, "Dxbc")).Clone();
                SelectedDxbc = (byte[])((byte[])Member(selected.Program, "Dxbc")).Clone();
                ChannelBindings = (byte[])((byte[])Member(selected.OriginalProgram, "Bindings")).Clone();
                Conversion = conversion;
                StaticFirstEye = selected.OriginalSource.StaticFirstEye != null;
            }
        }

        internal sealed partial class OrderedCameraFamily
        {
            internal VertexSource[] ReadSelectedVertexSources(int passIndex, IReadOnlyDictionary<string, bool> states)
            {
                if (states == null) throw new ArgumentNullException(nameof(states));
                RequirePass(passIndex);
                var passStates = Passes[passIndex].Features.ToDictionary(feature => feature,
                    feature => states.TryGetValue(feature, out bool value) ? value
                        : throw new InvalidDataException("Player vertex selection lacks an authored feature: " + feature), StringComparer.Ordinal);
                ReadSelected(passIndex, passStates);
                var requirements = Report.RuntimeRequirements.Where(requirement => requirement.Original2021Source != null).ToArray();
                Require(requirements.Length == Report.StageConversions.Count,
                    "Player vertex source metadata lacks its complete stage-report association.");
                var pass = source.Candidates.Single(candidate => candidate.Item2 == passIndex).Item1;
                return SelectFeatures(source.Records(Get(pass, "progVertex")).Where(Added).ToArray(), passStates)
                    .Select(selected =>
                    {
                        int index = System.Array.FindIndex(requirements, requirement => ReferenceEquals(requirement.Original2021Source, selected.OriginalSource));
                        Require(index >= 0 && requirements[index].SubShaderIndex == 0 && requirements[index].PassIndex == passIndex
                            && Report.StageConversions[index].Stage == "Vertex" && Report.StageConversions[index].StereoInstancing
                            && Report.StageConversions[index].OriginalInputs != null,
                            "Player vertex selection lost its exact pass, source and converted stage association.");
                        return new VertexSource(selected, Report.StageConversions[index]);
                    }).ToArray();
            }
        }
    }

    internal static partial class NativeVertexInputAbi
    {
        // Player indices address a mixed program/parameter table. The source family
        // supplies authenticated occurrences; no flat original-program prefix is inferred.
        internal static object[] ProveOriginal2021Player(Preview2021PlayerProgramReader.VertexSource[] selected,
            int sourcePass, int executionPass, CancellationToken token, out int[] channels)
        {
            if (selected == null) throw new ArgumentNullException(nameof(selected));
            if (selected.Length == 0 || selected.Length > 2048)
                throw new InvalidDataException("Player vertex input proof has no bounded selected source cohort.");
            var sources = new HashSet<int>();
            var links = new List<object>();
            foreach (var stage in selected)
            {
                token.ThrowIfCancellationRequested();
                var bindings = stage.ChannelBindings;
                int count = BitConverter.ToInt32(bindings, 4);
                var maps = Enumerable.Range(0, count).Select(index => Tuple.Create(
                    BitConverter.ToInt32(bindings, 8 + index * 8), BitConverter.ToInt32(bindings, 12 + index * 8))).ToArray();
                if (maps.Select(map => map.Item1).Distinct().Count() != count || maps.Select(map => map.Item2).Distinct().Count() != count)
                    throw new InvalidDataException("Player vertex input channel bindings contain duplicate sources or targets.");
                foreach (var map in maps)
                {
                    if (map.Item1 < 0 || map.Item1 > 11 || !(map.Item2 >= 0 && map.Item2 <= 3 || map.Item2 >= 5 && map.Item2 <= 12))
                        throw new NotSupportedException("Player vertex input inheritance has an unknown native channel encoding.");
                    sources.Add(map.Item1);
                }
                foreach (var input in stage.Conversion.OriginalInputs.Where(input => input.ConsumedMask != 0 && input.SystemValue == 0))
                    if (maps.Count(map => TargetMatches(map.Item2, input.Semantic, input.SemanticIndex)) != 1)
                        throw new InvalidDataException("Consumed player vertex input has no unique original native channel.");
                string originalHash = Hash(stage.OriginalDxbc), selectedHash = Hash(stage.SelectedDxbc);
                if (stage.Conversion.OriginalProgramIndex.HasValue && stage.Conversion.OriginalProgramIndex != stage.OriginalProgramIndex
                    || stage.Conversion.OriginalProgramSha256 != null && stage.Conversion.OriginalProgramSha256 != originalHash
                    || stage.Conversion.OutputProgramSha256 != null && stage.Conversion.OutputProgramSha256 != selectedHash)
                    throw new InvalidDataException("Player vertex report disagrees with its authenticated mixed-table programs.");
                var abi = stage.StaticFirstEye
                    ? ProveCore(stage.OriginalDxbc, stage.SelectedDxbc, stage.Conversion,
                        stage.Conversion.OriginalInputs.Any(input => input.SystemValue == 8)
                            ? EyeInputLineage.ActivatedInstanceTail : EyeInputLineage.Appended)
                    : ProveOriginalSpi(stage.OriginalDxbc, stage.SelectedDxbc, stage.Conversion);
                links.Add(new Dictionary<string, object>
                {
                    ["OriginalBlobIndex"] = stage.OriginalProgramIndex,
                    ["SelectedSpiBlobIndex"] = stage.SelectedProgramIndex,
                    ["SourceOrdinaryPass"] = sourcePass,
                    ["DerivativeOrdinaryPass"] = executionPass,
                    ["OriginalDxbcSha256"] = originalHash,
                    ["SelectedSpiDxbcSha256"] = selectedHash,
                    ["OriginalProgramChannelBindingsSha256"] = Hash(bindings),
                    ["SerializedChannelEncoding"] = "Player program source channels and target semantics",
                    ["VertexInputAbi"] = abi
                });
            }
            channels = sources.OrderBy(source => source).ToArray();
            return links.ToArray();
        }
    }
}
