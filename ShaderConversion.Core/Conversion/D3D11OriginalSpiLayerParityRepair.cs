using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Explicit behavior repair, separate from all public source-preservation APIs.
    // The candidate differs only at one authenticated literal-zero layer instruction.
    internal static class D3D11OriginalSpiLayerParityRepair
    {
        internal sealed class Witness
        {
            internal int InstructionOffset, PhysicalInputRegister, LayerRegister, LayerMask;
            internal uint[] OriginalWords, ReplacementWords;
        }

        internal static StageConversionResult Convert(byte[] original, Original2021StagePlan plan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans, out Witness witness)
        {
            if (original == null || plan == null || fragments == null || fragmentPlans == null) throw new ArgumentNullException();
            witness = null;
            var bytes = (byte[])original.Clone(); var pixels = fragments.Select(p => p == null ? throw new ArgumentNullException(nameof(fragments)) : (byte[])p.Clone()).ToArray();
            var plans = fragmentPlans.ToArray();
            if (plans.Any(p => p == null)) throw new ArgumentNullException(nameof(fragmentPlans));
            try
            {
                Require(plan.Stage == 1 && plan.Stereo && pixels.Length > 0 && pixels.Length == plans.Length
                    && plans.All(p => p.Stage == 0 && p.Stereo), "Literal layer repair requires a complete original SPI VS/PS cohort");
                var valid = D3D11ProgramValidator.Validate(bytes);
                if (!valid.Success) throw new UnsupportedProgramException(string.Join("; ", valid.Diagnostics), valid.RejectionKind);
                var source = DxbcOriginalPipelineFormat.Parse(bytes, 1);
                var physical = source.Inputs.Where(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(physical.Length == 1 && physical[0].SystemValue == InstanceId && physical[0].Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                    && physical[0].SemanticIndex == 0 && physical[0].ComponentType == 1 && physical[0].Mask == 1 && physical[0].Register < 16,
                    "Literal layer repair requires one genuine scalar UInt32 physical instance input");
                var layers = source.Outputs.Where(s => s.SystemValue == RenderTargetArrayIndex || s.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(layers.Length == 1 && layers[0].SystemValue == RenderTargetArrayIndex && layers[0].Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                    && layers[0].SemanticIndex == 0 && layers[0].ComponentType == 1 && new[] { 1, 2, 4, 8 }.Contains(layers[0].Mask),
                    "Literal layer repair requires one existing scalar UInt32 rasterizer-layer output");
                var layer = layers[0]; var code = source.Shader.Instructions;
                var writes = code.Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode))
                    .Where(i => i.Operands.Take(DxbcStructuredControlFlow.DestinationCount(i.Opcode)).Any(o => o.Kind == Output
                        && o.Indices.Length == 1 && o.Indices[0].Relative == null && o.Indices[0].Immediate == layer.Register
                        && (o.Components & layer.Mask) != 0)).ToArray();
                Require(writes.Length == 1, "Literal layer repair requires a sole original layer write");
                var write = writes[0];
                Require(write.Opcode == Mov && write.Words.Length == 5 && write.Words[0] == (5u << 24 | Mov) && write.Operands.Length == 2
                    && write.Operands[0].Kind == Output && write.Operands[0].Selection == 0 && write.Operands[0].Components == layer.Mask
                    && write.Operands[0].Modifier == 0 && write.Operands[0].Words.SequenceEqual(new[] { 0x00102002u | (uint)layer.Mask << 4, layer.Register })
                    && write.Operands[1].Words.SequenceEqual(new[] { 0x00004001u, 0u }), "Literal layer repair accepts only an exact unmodified scalar MOV layer, UInt32 zero");
                var flow = DxbcStructuredControlFlow.Create(source.Shader);
                int site = Array.IndexOf(code, write), depth = 0;
                for (int i = 0; i < code.Length; i++)
                {
                    if (i == site) Require(depth == 0, "Conditional or loop-contained literal layer writes cannot be repaired");
                    if (code[i].Opcode == 31 || code[i].Opcode == 48 || code[i].Opcode == Switch) depth++;
                    else if (code[i].Opcode == 21 || code[i].Opcode == 22 || code[i].Opcode == EndSwitch) depth--;
                }
                var visited = new HashSet<int>(); var pending = new Stack<int>(); pending.Push(0);
                while (pending.Count > 0)
                {
                    int at = pending.Pop(); if (at == site || at == code.Length || !visited.Add(at)) continue;
                    Require(code[at].Opcode != Ret && code[at].Opcode != 63, "A return bypasses the sole literal layer write");
                    foreach (int successor in flow.Successors[at]) pending.Push(successor);
                }
                var replacement = new[] { 7u << 24 | And, write.Words[1], write.Words[2], 0x0010100au, physical[0].Register, 0x00004001u, 1u };
                var words = new List<uint> { source.Shader.Version, 0 }; var offsets = new Dictionary<int, Instruction>();
                foreach (var instruction in code)
                {
                    offsets.Add(words.Count, instruction); words.AddRange(instruction == write ? replacement : instruction.Words);
                }
                words[1] = (uint)words.Count;
                source.Sections.Single(s => s.Tag == "SHDR" || s.Tag == "SHEX").Data = words.SelectMany(BitConverter.GetBytes).ToArray();
                var candidate = SerializeContainer(source.Sections);
                // Strict complete-source validation now proves genuine P, every unchanged native read,
                // all outputs/returns and the newly repaired layer. No source read/resource is omitted.
                var converted = D3D11Original2021Source.Preserve(candidate, plan);
                if (!converted.Success) return converted;
                for (int i = 0; i < pixels.Length; i++)
                {
                    var pixel = D3D11Original2021Source.Preserve(pixels[i], plans[i]);
                    if (!pixel.Success) return pixel;
                    Require(pixel.Program.SequenceEqual(pixels[i]), "Literal layer repair cannot change a fragment companion");
                    Require(pixel.Report.OriginalInputs.Where(s => s.SystemValue == RenderTargetArrayIndex
                        || s.Semantic.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)).All(s => s.UsedMask == 0 && s.ConsumedMask == 0),
                        "Literal layer repair requires every fragment layer input to be unobserved");
                    var linked = D3D11Original2021Source.ValidateLink(candidate, plan, pixels[i], plans[i]);
                    if (!linked.Success) return new StageConversionResult(null, null, linked.Diagnostics.ToArray(), linked.RejectionKind);
                }
                converted.Report.OriginalInstructionCount = code.Length; converted.Report.UnchangedOriginalInstructionCount = code.Length - 1;
                converted.Report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(new[] { write.Offset }); converted.Report.InsertedInstructionCount = 0;
                converted.Report.EyeInputRegister = checked((int)physical[0].Register); converted.Report.EyeOutputRegister = checked((int)layer.Register);
                if (converted.Report.OriginalBufferViewReads != null)
                    converted.Report.OriginalBufferViewReads = Array.AsReadOnly(converted.Report.OriginalBufferViewReads.Select(r => {
                        var old = offsets[r.InstructionOffset];
                        Require(old != write && old.Words.SequenceEqual(r.InstructionWords), "Literal layer repair altered an original native read");
                        return new OriginalConstantBufferViewRead(r.Register, r.DeclarationRows, old.Offset, r.ReadMask, r.DeclarationWords, old.Words);
                    }).ToArray());
                witness = new Witness { InstructionOffset = write.Offset, PhysicalInputRegister = checked((int)physical[0].Register),
                    LayerRegister = checked((int)layer.Register), LayerMask = layer.Mask, OriginalWords = write.Words.ToArray(), ReplacementWords = replacement };
                return converted;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }
    }
}
