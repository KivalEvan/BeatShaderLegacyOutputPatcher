using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class Unity2021MonoSourceLayout
    {
        internal Unity2021MonoSourcePlan Plan;
        internal IReadOnlyList<Unity2021MonoSourceBank> Banks;
        internal byte[] Parameters;

        internal static Unity2021MonoSourceLayout Read(Unity2021Parameters original, Unity2021OriginalSourceLayout source)
        {
            // Original2021StagePlan requires a base register for every strided or
            // structured instance source. A static eye pair cannot index these records.
            Require(!source.Plan.Stereo && !source.Plan.BaseBuffer.HasValue,
                "Player MONO source-eye banks require static source buffers without instance addressing");
            const int registerCount = 15;
            int count = source.Plan.Buffers.Count;
            Require(count <= registerCount - count,
                "Player MONO source has insufficient fresh constant-buffer slots for complete source-eye banks");
            int occupied = 0, next = 0;
            for (int i = 0; i < count; i++)
                occupied |= 1 << source.Plan.Buffers[i].Register;
            var bindings = new List<Unity2021MonoSourceBank>(count);
            var parameters = Unity2021Parameters.Parse(original.Encode());
            for (int index = 0; index < source.Plan.Buffers.Count; index++)
            {
                var buffer = source.Plan.Buffers[index];
                var metadata = source.Buffers.Single(item => item.Register == buffer.Register);
                int rows = Math.Max(metadata.VariantByteSize, metadata.CommonByteSize) / 16;
                Require(rows <= 2048, "Player MONO source bank exceeds the complete two-eye buffer extent");
                string name = "ASSET_PIPELINE_ORIGINAL_PLAYER_" + (source.Plan.Stage == 1 ? "VS" : "PS")
                    + "_CB" + buffer.Register + "_ROWS" + rows;
                Require(!parameters.Groups.Any(group => group.Name == name)
                    && !parameters.Bindings.Any(binding => binding.Name == name), "Player MONO source bank alias collides with original metadata");
                // Input registers are distinct and in [0,14]. Assign fresh slots in ascending order.
                while ((occupied & (1 << next)) != 0) next++;
                var bank = new MonoOriginalBufferBank(buffer.Register, next++, rows);
                bindings.Add(new Unity2021MonoSourceBank(name, bank));
                parameters.Groups.Add(new Unity2021Parameters.Group { Name = name, Size = checked(rows * 32),
                    Parameters = new List<Unity2021Parameters.Parameter> { new Unity2021Parameters.Parameter {
                        Name = "originalWords", Type = 1, Rows = 1, Columns = 4, Matrix = 0, ArraySize = checked(rows * 2), Offset = 0 } },
                    Structures = new List<Unity2021Parameters.Structure>() });
                parameters.Bindings.Add(new Unity2021Parameters.Binding { Name = name, Kind = 1, Slot = bank.TargetRegister, Extra = 0 });
            }
            var plan = new Unity2021MonoSourcePlan(source.Plan, bindings.Select(bank => bank.Mapping));
            var bytes = parameters.Encode();
            RequirePreserved(Unity2021Parameters.Parse(bytes).Encode().SequenceEqual(bytes), "Player MONO added parameter payload does not round-trip");
            return new Unity2021MonoSourceLayout { Plan = plan, Banks = bindings.AsReadOnly(), Parameters = bytes };
        }
    }
}
