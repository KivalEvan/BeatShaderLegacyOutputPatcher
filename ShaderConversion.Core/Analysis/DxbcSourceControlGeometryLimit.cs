using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Source/body identity is checked by deterministic regeneration; this is not an authored loop bound.
    internal static class DxbcSourceControlGeometryLimit
    {
        internal static StageConversionResult Convert(byte[] bytes, bool stereo)
        {
            var source = DxbcOriginalPipelineFormat.Parse(bytes, 2);
            Require(source.OutputStream == 0, "Source-control invocation termination requires stream zero");
            var temps = source.Shader.Instructions.SingleOrDefault(i => i.Opcode == DclTemps);
            uint counter = temps == null ? 0 : temps.Suffix[0], condition = counter + 1;
            RequireLimit(counter <= 4094, "Source-control invocation counter exceeds the temporary budget");
            uint maximum = source.Shader.Instructions.Single(i => i.Opcode == 94).Suffix[0];
            Require(maximum > 0 && maximum <= 1024, "Source-control GS declaration has an unsupported limit");
            var original = source.Shader.Instructions;
            int start = Array.FindIndex(original, i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode));
            Require(start >= 0, "Source-control GS lacks executable code");
            // Keep the complete leading hidden no-input/no-EMIT arm at its original offsets.
            int initialize = start;
            if (original[start].Opcode == 31)
            {
                var flow = DxbcStructuredControlFlow.Create(source.Shader);
                int end = flow.Ends[start];
                if (end == start + 2 && original[start + 1].Opcode == Ret && original[end].Opcode == 21)
                    initialize = end + 1;
            }
            var code = new List<Instruction>(); int inserted = 0, emissions = 0;
            var changed = new List<int>();
            void Add(Instruction instruction) { code.Add(instruction); inserted++; }
            for (int at = 0; at < original.Length; at++)
            {
                var instruction = original[at];
                if (at == start && temps == null) Add(NewInstruction(DclTemps, new uint[0][], new[] { counter + 2 }));
                if (at == initialize) Add(NewInstruction(Mov, new[] { Register(Temp, counter, true), new uint[] { 0x4001u, 0u } }));
                if (instruction.Opcode == DclTemps)
                {
                    var words = (uint[])instruction.Words.Clone(); words[1] += 2;
                    code.Add(DxbcOriginalPipelineFormat.DecodeInstruction(words, 2)); changed.Add(instruction.Offset);
                }
                else code.Add(instruction);
                if (instruction.Opcode != 19 && instruction.Opcode != 117 && instruction.Opcode != 119) continue;
                emissions++;
                Add(NewInstruction(30, new[] { Register(Temp, counter, true), Register(Temp, counter, false), new uint[] { 0x4001u, 1u } }));
                Add(NewInstruction(Ieq, new[] { Register(Temp, condition, true), Register(Temp, counter, false), new uint[] { 0x4001u, maximum } }));
                Add(DxbcOriginalPipelineFormat.DecodeInstruction(new[] { 3u << 24 | 0x40000u | 63u, Register(Temp, condition, false)[0], condition }, 2));
            }
            Require(emissions > 0, "Source-control invocation limit requires an original stream-zero emission");
            var wordsOut = new List<uint> { source.Shader.Version, 0 };
            foreach (var instruction in code) wordsOut.AddRange(instruction.Words);
            wordsOut[1] = (uint)wordsOut.Count;
            var data = new byte[wordsOut.Count * 4];
            for (int at = 0; at < wordsOut.Count; at++) WriteUInt32(data, at * 4, wordsOut[at]);
            var result = SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, data) : section).ToArray());
            return new StageConversionResult(result, new StageConversionReport { VersionToken = source.Shader.Version,
                Stage = "Geometry", StereoInstancing = stereo, OriginalInstructionCount = original.Length,
                UnchangedOriginalInstructionCount = original.Length - changed.Count, ChangedOriginalInstructionOffsets = changed.AsReadOnly(),
                InsertedInstructionCount = inserted, RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = false }, new string[0]);
        }

        internal static void Validate(byte[] source, byte[] target)
        {
            var expected = Convert(source, true);
            Require(expected.Program.SequenceEqual(target), "Source-control GS differs from complete explicit invocation-termination replay");
            var original = DxbcOriginalPipelineFormat.Parse(source, 2);
            var generated = DxbcOriginalPipelineFormat.Parse(target, 2);
            uint counter = original.Shader.Instructions.SingleOrDefault(i => i.Opcode == DclTemps)?.Suffix[0] ?? 0;
            var owned = new HashSet<int>();
            var body = generated.Shader.Instructions.Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode)).ToArray();
            int initialized = 0;
            for (int at = 0; at < body.Length; at++)
            {
                if (body[at].Opcode == Mov && body[at].Words.SequenceEqual(NewInstruction(Mov,
                    new[] { Register(Temp, counter, true), new uint[] { 0x4001u, 0u } }).Words))
                { owned.Add(at); initialized++; }
                if (body[at].Opcode != 19 && body[at].Opcode != 117 && body[at].Opcode != 119) continue;
                owned.Add(at + 1); owned.Add(at + 2); owned.Add(at + 3);
            }
            Require(initialized == 1, "Source-control invocation counter must have one initialization");
            for (int at = 0; at < body.Length; at++)
                Require(owned.Contains(at) || !body[at].Operands.SelectMany(operand => operand.Walk()).Any(operand => operand.Kind == Temp
                    && operand.Indices.Length == 1 && operand.Indices[0].Immediate >= counter),
                    "Source-control invocation counter is observed or reset outside its owned guard");
        }
    }
}
