using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Offline SPS eye adaptation with unchanged original native resource addresses and shader arithmetic.</summary>
    /// <remarks>No native values, camera interpretation or resource producers are supplied. Plans must retain whole original
    /// groups, with no semantic relocation or array conversion. Only proved base/array fields have closed readable masks. Relative addresses remain the
    /// original GPU expressions; only direct scalar eye reads become the paired draw's 0/1 eye. Success is unadmitted.</remarks>
    public static class D3D11OriginalInstanceSource
    {
        /// <summary>Validates an original VS/PS stage and proves that every original instruction survives except scalar eye operands and temporary allocation.</summary>
        /// <param name="program">Original DXBC, copied and never modified.</param>
        /// <param name="plan">Whole-source plan; the caller proves each eye field is a singleton Int32 at scalar x in an exclusive sixteen-byte group.</param>
        /// <param name="routeOriginalSourceViewports">True appends a fresh UInt32 SV_ViewportArrayIndex=E alongside layer E for every qualified vertex exit; the caller must link every consumer and supply exact original indexed viewport transforms.</param>
        /// <returns>Converted bytes and structural evidence, or a typed rejection with no output.</returns>
        public static StageConversionResult Convert(byte[] program, ProgramRetargetingPlan plan, bool routeOriginalSourceViewports = false)
        {
            if (program == null || plan == null) throw new ArgumentNullException();
            try
            {
                Require((plan.Stage == 0 || plan.Stage == 1) && plan.StereoInstancing && !plan.StereoBuffer.HasValue
                    && plan.StereoRows.Count == 0 && plan.Buffers.All(b => b.ReadableMasks == null || plan.InstanceStage != null && (b.Register == plan.InstanceStage.BaseBufferRegister || plan.InstanceStage.Arrays.Any(a => a.Register == b.Register)))
                    && plan.Textures.All(t => !t.StereoArray) && plan.PerEyeScalarTail == null
                    && plan.SignedScalarInputRanges.Count == 0 && plan.ObjectInstancing == null
                    && plan.ProceduralParticle == null,
                    "Original instance source adaptation rejects resource relocation or incompatible instance contracts");
                var source = Read(program);
                Require(!source.Inputs.Concat(source.Outputs).Any(s => s.SystemValue == InstanceId && plan.InstanceStage == null || s.SystemValue == RenderTargetArrayIndex),
                    "Original instance source adaptation rejects existing instance/layer signatures");
                bool Eye(Operand o) => o.Kind == Cb && plan.EyeLocations.Any(e => e.Register == o.Indices[0].Immediate);
                foreach (var instruction in source.Shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                foreach (var operand in instruction.Operands.SelectMany(o => o.Walk()).Where(Eye))
                    Require(instruction.Operands.Contains(operand) && operand.Indices.All(i => i.Relative == null)
                        && plan.EyeLocations.Any(e => e.Component == 0 && e.Register == operand.Indices[0].Immediate && e.Row == operand.Indices[1].Immediate)
                        && (ScalarX(operand) || operand.Selection == 1 && operand.Components == 0)
                        && (operand.Modifier == 0 || operand.Modifier == 1 && instruction.Opcode == 30 && ScalarX(operand)),
                        "Original instance source eye requires a direct scalar Int32 x read");
                var result = D3D11ProgramRetargeter.Convert(program, plan);
                if (!result.Success) return result;
                Require(routeOriginalSourceViewports || plan.Stage != 0 || !result.Report.OriginalInputs.Any(i => i.SystemValue == Position && (i.ConsumedMask & 3) != 0),
                    "Original instance source pixel x/y rasterizer coordinates need a proved packed-eye viewport transformation");
                if (routeOriginalSourceViewports && plan.Stage == 1)
                {
                    result = D3D11OriginalSourceViewport.Convert(result);
                    if (!result.Success) return result;
                }
                var target = Read(result.Program);
                uint inputRegister = source.Inputs.Where(i => i.SystemValue == InstanceId).Select(i => i.Register).DefaultIfEmpty(uint.MaxValue).Single();
                var changed = new HashSet<int>(result.Report.ChangedOriginalInstructionOffsets);
                int cursor = 0;
                foreach (var original in source.Shader.Instructions)
                {
                    while (cursor < target.Shader.Instructions.Length && !Matches(original, target.Shader.Instructions[cursor], changed.Contains(original.Offset), Eye, plan.InstanceStage, inputRegister)) cursor++;
                    RequireValid(cursor < target.Shader.Instructions.Length, "Original instance source instruction/address preservation failed");
                    cursor++;
                }
                RequireValid(result.Report.IdentityScaleOffsetReadCount == 0 && result.Report.StereoTextureSampleCount == 0,
                    "Original instance source adaptation changed packed-screen or resource arithmetic");
                return result;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private sealed class Program
        { internal Shader Shader; internal SignatureElement[] Inputs, Outputs; }

        private static Program Read(byte[] bytes)
        {
            var sections = ParseContainer((byte[])bytes.Clone()); ValidateChecksum(bytes);
            return new Program { Shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data),
                Inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data), Outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data) };
        }

        private static bool Matches(Instruction source, Instruction target, bool changed, Func<Operand, bool> eye, OriginalInstanceStagePlan instance, uint inputRegister)
        {
            if (!changed) return source.Words.SequenceEqual(target.Words);
            if (source.Opcode == DclTemps) return target.Opcode == DclTemps && target.Suffix[0] == source.Suffix[0] + 1;
            if (source.Opcode != target.Opcode || source.Operands.Length != target.Operands.Length || !source.Suffix.SequenceEqual(target.Suffix)) return false;
            // Instruction length may shrink when cb#[] becomes r#. All controls and modifiers otherwise survive.
            if ((source.Words[0] & 0x80ffffffu) != (target.Words[0] & 0x80ffffffu)) return false;
            for (int i = 0; i < source.Operands.Length; i++)
            {
                var before = source.Operands[i]; var after = target.Operands[i];
                if (eye(before) || instance != null && instance.RequiresGenuineVertexInstanceId && (source.Opcode == 30 || instance.TransfersInstanceId && source.Opcode == Mov)
                    && i == 1 && before.Kind == Input && before.Indices[0].Immediate == inputRegister)
                {
                    if (after.Kind != Temp || after.Selection != before.Selection || after.Components != (before.Kind == Input ? 1 : before.Components)
                        || after.Modifier != before.Modifier || after.Indices.Any(x => x.Relative != null)) return false;
                }
                else if (!before.Words.SequenceEqual(after.Words)) return false;
            }
            return true;
        }
    }
}
