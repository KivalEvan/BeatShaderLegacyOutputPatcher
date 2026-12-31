using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Maps a complete original constant buffer to two adjacent raw source-draw banks.</summary>
    public sealed class MonoOriginalBufferBank
    {
        /// <summary>Creates a mapping in sixteen-byte rows. The fresh target has exactly twice the original row count.</summary>
        /// <param name="sourceRegister">Original constant-buffer slot, from zero through fourteen.</param>
        /// <param name="targetRegister">Different constant-buffer slot, from zero through fourteen; conversion also checks that it is unused.</param>
        /// <param name="originalRows">Complete original extent, from one through 2,048 sixteen-byte rows.</param>
        /// <exception cref="ArgumentOutOfRangeException">A slot or row count is outside its supported range, or the slots are equal.</exception>
        public MonoOriginalBufferBank(int sourceRegister, int targetRegister, int originalRows)
            : this(sourceRegister, targetRegister, originalRows, false) { }

        private MonoOriginalBufferBank(int sourceRegister, int targetRegister, int originalRows, bool replacesSource)
        {
            if (sourceRegister < 0 || sourceRegister >= 15 || targetRegister < 0 || targetRegister >= 15
                || (sourceRegister == targetRegister) != replacesSource || originalRows < 1 || originalRows > 2048)
                throw new ArgumentOutOfRangeException();
            SourceRegister = sourceRegister; TargetRegister = targetRegister; OriginalRows = originalRows;
        }
        /// <summary>Creates a paired bank that replaces its own original declaration and binding only in the generated SPI program.</summary>
        /// <param name="sourceRegister">Original constant-buffer slot, from zero through fourteen.</param>
        /// <param name="originalRows">Complete original extent, from one through 2,048 sixteen-byte rows.</param>
        /// <returns>A source-slot mapping; conversion proves its complete declaration and read ownership before replacement.</returns>
        /// <remarks>The original source program and record remain immutable. All reads must select the same-eye paired bank; live instance
        /// arrays and base groups cannot be replaced. The caller must replace the generated record's matching binding/metadata and supply
        /// every original left/right word, including unread lanes and padding. This provides no native producer or admission.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The slot or row count is outside its supported range.</exception>
        public static MonoOriginalBufferBank ReuseSourceSlot(int sourceRegister, int originalRows)
            => new MonoOriginalBufferBank(sourceRegister, sourceRegister, originalRows, true);

        /// <summary>Original constant-buffer slot.</summary>
        public int SourceRegister { get; }
        /// <summary>Paired raw-bank slot; equal to the source only for an explicit source-slot replacement mapping.</summary>
        public int TargetRegister { get; }
        /// <summary>Complete original buffer size, in sixteen-byte rows.</summary>
        public int OriginalRows { get; }
    }

    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Retains original arithmetic and redirects every proved constant-buffer read to its same-eye raw source-draw bank.</summary>
        /// <param name="program">Complete original SM4/SM5 vertex or fragment DXBC, copied before rewriting.</param>
        /// <param name="sourcePlan">Complete original metadata, with all stereo and instance features disabled. Any signed-scalar range is an unchanged original input precondition for each source eye.</param>
        /// <param name="banks">One target for each complete original buffer; copied before rewriting. Targets are fresh unless explicitly created by ReuseSourceSlot.</param>
        /// <returns>Caller-owned SPI DXBC with bounded same-eye addressing, or a typed rejection without partial output.</returns>
        /// <remarks>The caller must independently qualify original camera/pass semantics and every stage link. Fresh mappings retain original
        /// declarations; explicit source-slot mappings replace only the generated program's fully redirected declaration. Original source programs remain intact;
        /// no original field, padding, resource, arithmetic or control flow is replaced. Relative reads require a complete source metadata/range proof;
        /// explicit signed-scalar ranges must be verified separately on each original eye's input before drawing and remain unfulfilled by conversion.
        /// fresh adjacent integer additions compose only the proved original row index with E*OriginalRows, retaining the original index and its bounds.
        /// Each target bank requires bit-exact complete original left-draw
        /// words followed by complete original right-draw words, including all padding and original eye-index values. Resources must have identical
        /// original SRV, sampler, extent and contents across the paired draw. This supplies no producer, draw scheduler or runtime admission.</remarks>
        /// <exception cref="ArgumentNullException">A program, source plan or bank sequence is null.</exception>
        public static StageConversionResult ConvertOriginalBanks(byte[] program, ProgramRetargetingPlan sourcePlan,
            IEnumerable<MonoOriginalBufferBank> banks)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (sourcePlan == null) throw new ArgumentNullException(nameof(sourcePlan));
            if (banks == null) throw new ArgumentNullException(nameof(banks));
            try { return RewriteOriginalBanks((byte[])program.Clone(), sourcePlan, banks.ToArray()); }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult RewriteOriginalBanks(byte[] data, ProgramRetargetingPlan sourcePlan, MonoOriginalBufferBank[] banks,
            bool vertexInstances = false, bool instanceBanks = false)
        {
            bool retainInstances = vertexInstances || instanceBanks;
            RequireValid((sourcePlan.Stage == 0 || sourcePlan.Stage == 1) && !sourcePlan.StereoInstancing && !sourcePlan.ForwardEye
                && sourcePlan.StereoBuffer == null && sourcePlan.StereoRows.Count == 0 && sourcePlan.EyeLocations.Count == 0
                && sourcePlan.ObjectInstancing == null && (retainInstances ? (!vertexInstances || sourcePlan.Stage == 1)
                    && (sourcePlan.InstanceStage == null || sourcePlan.InstanceStage.Mode == OriginalObjectInstanceMode.OriginalMono
                        && (!instanceBanks || sourcePlan.InstanceStage.Stage == sourcePlan.Stage)) : sourcePlan.InstanceStage == null) && sourcePlan.ProceduralParticle == null
                && sourcePlan.PerEyeScalarTail == null
                && sourcePlan.Textures.All(t => !t.StereoArray), vertexInstances ? "Original instance-bank source plan requires original MONO vertex metadata" : "Original-bank source plan requires static MONO metadata");
            RequireValid(banks.All(b => b != null) && (instanceBanks || (vertexInstances ? banks.Length == 1 : banks.Length == sourcePlan.Buffers.Count))
                && banks.Select(b => b.SourceRegister).Distinct().Count() == banks.Length
                && banks.Select(b => b.TargetRegister).Distinct().Count() == banks.Length,
                vertexInstances ? "Original instance-bank mapping must select one complete source buffer" : "Original-bank mappings must cover each source buffer exactly once");
            if (instanceBanks)
            {
                RequireValid(sourcePlan.Buffers.All(buffer => buffer != null)
                    && sourcePlan.Buffers.Select(buffer => buffer.Register).Distinct().Count() == sourcePlan.Buffers.Count,
                    "Original instance banks require unique complete source buffer slots");
                var retained = new HashSet<int>(sourcePlan.InstanceStage == null ? new int[0]
                    : sourcePlan.InstanceStage.Arrays.Select(array => array.Register));
                if (sourcePlan.InstanceStage?.BaseBufferRegister != null) retained.Add(sourcePlan.InstanceStage.BaseBufferRegister.Value);
                RequireValid(new HashSet<int>(banks.Select(bank => bank.SourceRegister)).SetEquals(sourcePlan.Buffers
                    .Where(buffer => !retained.Contains(buffer.Register)).Select(buffer => buffer.Register)),
                    "Original instance banks must cover every flat group and retain all instance/base groups");
            }
            foreach (var bank in banks)
            {
                var source = sourcePlan.Buffers.SingleOrDefault(b => b.Register == bank.SourceRegister);
                RequireValid(source != null && source.Rows == bank.OriginalRows && source.ReadableMasks != null
                    && (bank.TargetRegister == bank.SourceRegister || !sourcePlan.Buffers.Any(b => b.Register == bank.TargetRegister)),
                    "Original-bank target conflicts with another source group or source layout differs");
            }
            var reused = banks.Where(bank => bank.TargetRegister == bank.SourceRegister).ToArray();
            if (reused.Length != 0)
            {
                var retainedSlots = new HashSet<int>(sourcePlan.InstanceStage == null ? new int[0]
                    : sourcePlan.InstanceStage.Arrays.Select(array => array.Register));
                if (sourcePlan.InstanceStage?.BaseBufferRegister != null) retainedSlots.Add(sourcePlan.InstanceStage.BaseBufferRegister.Value);
                RequireValid(reused.All(bank => !retainedSlots.Contains(bank.SourceRegister)),
                    "Source-slot banks cannot replace original live instance arrays or base groups");
                var sourceValidation = D3D11ProgramRetargeter.Convert(data, sourcePlan);
                if (!sourceValidation.Success) return sourceValidation;
                RequireValid(sourceValidation.Program.SequenceEqual(data), "Source-slot bank validation changed the original program");
            }
            var originalSections = ParseContainer(data); var original = DecodeShader(DxbcProgramModel.ShaderSection(originalSections).Data);
            foreach (var bank in reused)
            {
                var declarations = original.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == bank.SourceRegister).ToArray();
                RequireValid(declarations.Length == 1 && declarations[0].Operands[0].Indices[1].Immediate > 0
                    && declarations[0].Operands[0].Indices[1].Immediate <= bank.OriginalRows,
                    "Source-slot bank lacks one bounded original declaration");
            }
            Require((original.Version >> 16) == sourcePlan.Stage && ((original.Version & 0xffffu) == 0x40u || (original.Version & 0xffffu) == 0x50u),
                "Original-bank conversion requires complete SM4 or SM5 stages");
            // Relative source addresses retain the ordinary metadata/range proof below. Only
            // top-level CB row indices may be composed with the generated same-eye bank base.
            Require(original.Instructions.All(i => i.Operands.All(o => o.Indices.All(x => x.Relative == null)
                    || o.Kind == Cb && o.Indices.Length == 2 && o.Indices[0].Relative == null
                        && o.Indices[1].Relative != null && IsRegister(o.Indices[1].Relative, Temp)
                        && o.Indices[1].Relative.Selection == 2 && o.Indices[1].Relative.Modifier == 0)),
                "Original-bank conversion supports relative indices only on proved constant-buffer rows");
            var sourceReadProof = D3D11ProgramRetargeter.Convert(data, sourcePlan);
            if (!sourceReadProof.Success) return sourceReadProof;
            RequireValid(sourceReadProof.Program.SequenceEqual(data), "Original-bank source range validation changed its program");
            Require(DecodeSignature(originalSections.Single(s => s.Tag == "ISGN").Data).All(s => (retainInstances || s.SystemValue != InstanceId) && s.SystemValue != RenderTargetArrayIndex)
                && DecodeSignature(originalSections.Single(s => s.Tag == "OSGN").Data).All(s => s.SystemValue != RenderTargetArrayIndex),
                "Original-bank conversion excludes existing instance and rasterizer-eye mechanisms");
            OriginalInstanceStagePlan paired = null;
            if (retainInstances)
            {
                var validated = D3D11ProgramRetargeter.Convert(data, sourcePlan);
                if (!validated.Success) return validated;
                RequireValid(validated.Program.SequenceEqual(data), "Original instance-bank MONO source validation changed its program");
                if (sourcePlan.InstanceStage != null)
                    paired = instanceBanks
                        ? new OriginalInstanceStagePlan(sourcePlan.Stage, OriginalObjectInstanceMode.PairedStereo, sourcePlan.InstanceStage.BaseBufferRegister,
                            sourcePlan.InstanceStage.Arrays, sourcePlan.InstanceStage.TransfersInstanceId, sourcePlan.InstanceStage.AllowsInstanceIndependentFragmentLoops)
                        : new OriginalInstanceStagePlan(1, OriginalObjectInstanceMode.PairedStereo, sourcePlan.InstanceStage.BaseBufferRegister,
                            sourcePlan.InstanceStage.Arrays, sourcePlan.InstanceStage.TransfersInstanceId);
            }
            var spi = new ProgramRetargetingPlan(sourcePlan.Stage, sourcePlan.Buffers, sourcePlan.Textures, sourcePlan.Samplers,
                new BufferScalarLocation[0], null, new StereoRowMapping[0], true, true, null, sourcePlan.SignedScalarInputRanges, null, paired);
            var converted = D3D11ProgramRetargeter.Convert(data, spi);
            if (!converted.Success) return converted;
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections); var shader = DecodeShader(code.Data);
            var declaration = shader.Instructions.Single(i => i.Opcode == DclTemps); uint eye = declaration.Suffix[0] - 1;
            int relativeTemporaries = original.Instructions.Where(i => !IsDeclaration(i.Opcode))
                .Select(i => i.Operands.Count(o => o.Kind == Cb && o.Indices[1].Relative != null
                    && banks.Any(b => b.SourceRegister == o.Indices[0].Immediate))).DefaultIfEmpty(0).Max();
            RequireValid((long)declaration.Suffix[0] + banks.Length + relativeTemporaries <= 4096, "Original-bank address temporaries exceed the supported limit");
            var addresses = banks.Select((b, i) => new { Bank = b, Temporary = declaration.Suffix[0] + (uint)i }).ToArray();
            var output = new List<Instruction>(); bool declarationsInserted = false, addressesInserted = false;
            uint relativeTemporary = declaration.Suffix[0] + (uint)banks.Length;
            int composedAddresses = 0;
            var relativePrefixes = new Dictionary<Instruction, List<Instruction>>();
            var replacedDeclarations = new HashSet<int>();
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var i in original.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                if (i.Operands.Any(o => o.Kind == Cb && banks.Any(b => b.SourceRegister == o.Indices[0].Immediate))) changed.Add(i.Offset);
            foreach (var bank in reused)
                changed.Add(original.Instructions.Single(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == bank.SourceRegister).Offset);
            foreach (var instruction in shader.Instructions)
            {
                if (!declarationsInserted && !IsDeclaration(instruction.Opcode))
                {
                    foreach (var address in addresses.Where(a => a.Bank.TargetRegister != a.Bank.SourceRegister))
                        output.Add(DecodeInstruction(new uint[] { 0x04000859u, 0x00208e46u, (uint)address.Bank.TargetRegister, (uint)(2 * address.Bank.OriginalRows) }));
                    declarationsInserted = true;
                }
                if (instruction.Opcode == DclCb)
                {
                    var bank = reused.SingleOrDefault(b => b.SourceRegister == instruction.Operands[0].Indices[0].Immediate);
                    if (bank != null)
                    {
                        RequireValid(replacedDeclarations.Add(bank.SourceRegister), "Source-slot bank declaration was replaced twice");
                        output.Add(DecodeInstruction(new uint[] { 0x04000859u, 0x00208e46u, (uint)bank.TargetRegister, (uint)(2 * bank.OriginalRows) }));
                        continue;
                    }
                }
                if (instruction.Opcode == DclTemps)
                {
                    var words = instruction.Words.ToArray(); words[1] += (uint)(banks.Length + relativeTemporaries); output.Add(DecodeOwnedInstruction(words)); continue;
                }
                var prefix = DxbcSampleExtensions.CopyPrefix(instruction.Words, instruction); bool edited = false;
                var composed = new List<Instruction>();
                foreach (var operand in instruction.Operands)
                {
                    if (IsDeclaration(instruction.Opcode) || operand.Kind != Cb) { prefix.AddRange(operand.Words); continue; }
                    var address = addresses.SingleOrDefault(a => a.Bank.SourceRegister == operand.Indices[0].Immediate);
                    if (retainInstances && address == null) { prefix.AddRange(operand.Words); continue; }
                    RequireValid(address != null && operand.Indices.Length == 2 && operand.Indices[1].Immediate >= 0
                        && operand.Indices[1].Immediate < address.Bank.OriginalRows, "Original-bank read leaves its complete source layout");
                    var relative = operand.Indices[1].Relative;
                    var words = (relative == null ? operand.Words : operand.Words.Take(relative.Start - operand.Start)).ToList();
                    words[0] |= 3u << 25;
                    words[operand.Indices[0].WordOffset - operand.Start] = (uint)address.Bank.TargetRegister;
                    uint rowTemporary = address.Temporary;
                    if (relative != null)
                    {
                        rowTemporary = relativeTemporary + (uint)composed.Count;
                        composed.Add(NewInstruction(30, new[] { Register(Temp, rowTemporary, true), relative.Words,
                            Register(Temp, address.Temporary, false) }));
                        composedAddresses++;
                    }
                    words.AddRange(Register(Temp, rowTemporary, false)); prefix.AddRange(words); edited = true;
                }
                prefix.AddRange(instruction.Suffix);
                if (edited) prefix[0] = prefix[0] & 0x80ffffffu | (uint)prefix.Count << 24;
                var rewritten = edited ? DecodeOwnedInstruction(prefix.ToArray()) : instruction;
                if (composed.Count != 0) { output.AddRange(composed); relativePrefixes.Add(rewritten, composed); }
                output.Add(rewritten);
                if (!addressesInserted && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, eye))
                {
                    RequireValid(instruction.Operands.Length == 3 && instruction.Operands[2].Kind == Immediate32
                        && instruction.Operands[2].Literals.SequenceEqual(new uint[] { 1 }), "Original-bank generated eye is not exact parity");
                    foreach (var address in addresses) output.Add(NewInstruction(Imad, new[] { Register(Temp, address.Temporary, true),
                        Register(Temp, eye, false), new uint[] { 0x4001, (uint)address.Bank.OriginalRows }, new uint[] { 0x4001, 0 } }));
                    addressesInserted = true;
                }
            }
            RequireValid(declarationsInserted && addressesInserted && replacedDeclarations.Count == reused.Length,
                "Missing generated original-bank declarations, replacements or parity addresses");
            foreach (var instruction in output.Where(i => !IsDeclaration(i.Opcode)))
            foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
            {
                var address = addresses.SingleOrDefault(a => a.Bank.TargetRegister == operand.Indices[0].Immediate);
                if (retainInstances && address == null) continue;
                RequireValid(address != null && operand.Indices[1].Immediate < address.Bank.OriginalRows
                    && operand.Indices[1].Relative != null && operand.Indices[1].Relative.Selection == 2
                    && operand.Indices[1].Relative.Components == 0,
                    "Final original-bank address does not select a bounded source eye");
                var relative = operand.Indices[1].Relative;
                if (IsRegister(relative, Temp, address.Temporary)) continue;
                // The original complete metadata/range proof bounds sourceRow+sourceIndex to
                // one source bank. An adjacent fresh IADD adds only eye*OriginalRows, without
                // modifying the original index or any original arithmetic/resource operand.
                RequireValid(relativePrefixes.TryGetValue(instruction, out var composed)
                    && composed.Any(add => IsRegister(add.Operands[0], Temp, relative.Indices[0].Immediate)
                        && add.Operands[0].Components == 1 && IsRegister(add.Operands[2], Temp, address.Temporary)
                        && add.Operands[2].Selection == 2 && add.Operands[2].Components == 0)
                    && composed.SequenceEqual(output.Skip(output.IndexOf(instruction) - composed.Count).Take(composed.Count)),
                    "Final original-bank relative index lacks its adjacent same-eye composition");
            }
            foreach (var address in addresses)
                RequireValid(output.Where(i => !IsDeclaration(i.Opcode)).Count(i => i.Operands.Length > 0
                    && IsRegister(i.Operands[0], Temp, address.Temporary)) == 1, "Generated source-bank address was overwritten");
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());
            var validation = D3D11ProgramValidator.Validate(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var report = converted.Report; report.InsertedInstructionCount += 2 * banks.Length - reused.Length + composedAddresses;
            report.ChangedOriginalInstructionOffsets = System.Array.AsReadOnly(changed.OrderBy(o => o).ToArray());
            report.UnchangedOriginalInstructionCount = original.Instructions.Length - changed.Count;
            RequireValid(output.Count == report.OriginalInstructionCount + report.InsertedInstructionCount, "Original-bank instruction evidence differs from output");
            return new StageConversionResult(bytes, report, new string[0]);
        }
    }
}
