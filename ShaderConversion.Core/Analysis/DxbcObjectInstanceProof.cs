using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // A single qualified index definition, not a general UInt32 range interpreter.
    internal static class DxbcObjectInstanceProof
    {
        internal static Instruction RequireReadable(Shader shader, ProgramRetargetingPlan plan,
            Dictionary<uint, Tuple<uint, bool>> declarations, Func<Instruction, int, int> readMask)
        {
            var instance = plan.ObjectInstancing;
            if (instance == null) return null;
            Require(plan.Stage == 1 && plan.Textures.Count == 0 && plan.Samplers.Count == 0
                && plan.PerEyeScalarTail == null && plan.SignedScalarInputRanges.Count == 0
                && plan.StereoInstancing == (instance.Mode == OriginalObjectInstanceMode.PairedStereo),
                "Original object instancing requires its exact vertex dispatch mode and buffer-only plan");
            Require(!plan.StereoInstancing || plan.StereoBuffer.HasValue && plan.EyeLocations.Count == 1
                && plan.EyeLocations[0].Row == 0 && plan.EyeLocations[0].Component == 0
                && plan.StereoRows.Count == 1 && plan.StereoRows[0].SourceRow == 24 && plan.StereoRows[0].RowCount == 8
                && plan.StereoRows[0].TargetRow == 32 && !plan.StereoRows[0].IdentityScaleOffset,
                "Paired object instancing requires the original separate SPS eye and shadow VP bank");
            Require(plan.StereoBuffer != instance.BaseBufferRegister && plan.StereoBuffer != instance.ObjectBufferRegister
                && plan.EyeLocations.All(e => e.Register != instance.BaseBufferRegister && e.Register != instance.ObjectBufferRegister),
                "Object instancing overlaps an eye or stereo buffer");
            var source = plan.Buffers.SingleOrDefault(b => b.Register == instance.ObjectBufferRegister);
            var baseSource = plan.Buffers.SingleOrDefault(b => b.Register == instance.BaseBufferRegister);
            Require(source != null && source.Rows == 16 && source.ReadableMasks != null && source.ReadableMasks.SequenceEqual(instance.ReadableMasks)
                && baseSource != null && baseSource.Rows == 1 && baseSource.ReadableMasks != null && baseSource.ReadableMasks.SequenceEqual(new[] { 1 }),
                "Object instancing requires exact interleaved member masks and scalar base metadata");
            Require(declarations.TryGetValue((uint)instance.ObjectBufferRegister, out var array) && array.Item1 == 15 && array.Item2
                && declarations.TryGetValue((uint)instance.BaseBufferRegister, out var info) && info.Item1 == 1 && !info.Item2,
                "Object instancing requires its original 15-row array prefix and one-row base declaration");
            var body = shader.Instructions.Where(i => !IsDeclaration(i.Opcode)).ToArray();
            Require(body.Length >= 3 && body.Count(i => i.Opcode == Ret) == 1
                && !body.Any(i => i.Opcode == 48 || DxbcStructuredControlFlow.IsSwitchToken(i.Opcode)),
                "Object instancing requires an acyclic index lifetime and one terminal return");
            var add = body[0]; var shift = body[1];
            Require(add.Opcode == 30 && shift.Opcode == Ishl, "Object index requires the original leading IADD and ISHL");
            var destination = add.Operands[0];
            Require(IsRegister(destination, Temp) && destination.Components == 1 && destination.Modifier == 0
                && IsScalar(add.Operands[1], Input, (uint)instance.InputRegister)
                && add.Operands[2].Kind == Cb && add.Operands[2].Indices.All(i => i.Relative == null)
                && add.Operands[2].Indices[0].Immediate == instance.BaseBufferRegister && add.Operands[2].Indices[1].Immediate == 0
                && ScalarX(add.Operands[2]) && add.Operands[2].Modifier == 0,
                "Object index requires scalar genuine input plus unchanged Int32 base at byte zero");
            var indexRegister = destination.Indices[0].Immediate;
            Require(IsRegister(shift.Operands[0], Temp, indexRegister) && shift.Operands[0].Components == 1
                && IsScalar(shift.Operands[1], Temp, indexRegister) && shift.Operands[2].Kind == Immediate32
                && shift.Operands[2].Modifier == 0 && shift.Operands[2].Literals.SequenceEqual(new uint[] { 3 }),
                "Object index must retain the original eight-row element stride");
            bool indexLive = true; var rowsRead = 0; var instanceReads = 0; var baseReads = 0;
            foreach (var instruction in body)
            {
                for (int position = 0; position < instruction.Operands.Length; position++)
                {
                    var operand = instruction.Operands[position];
                    foreach (var nested in operand.Walk())
                    {
                        if (nested.Kind == Input && nested.Indices.Last().Immediate == instance.InputRegister)
                        {
                            Require(instruction == add && position == 1 && nested == operand, "Unqualified additional original instance input use");
                            instanceReads++;
                        }
                        if (nested.Kind != Cb) continue;
                        if (nested.Indices[0].Immediate == instance.BaseBufferRegister)
                        {
                            Require(instruction == add && position == 2 && nested == operand, "Unqualified additional instance base read");
                            baseReads++;
                        }
                        if (nested.Indices[0].Immediate != instance.ObjectBufferRegister) continue;
                        Require(instruction != add && instruction != shift && nested == operand && indexLive
                            && nested.Indices[0].Relative == null && nested.Indices[1].Relative != null
                            && IsScalar(nested.Indices[1].Relative, Temp, indexRegister), "Object array index is not the preserved leading instance definition");
                        var row = nested.Indices[1].Immediate; var mask = readMask(instruction, position);
                        Require(row <= 6, "Object array read is outside a reported matrix member");
                        // The approved draw domain proves B+V is exactly 0 or 1 before
                        // UInt32 addition/shift. Check both, not a wrapping row interval.
                        for (uint element = 0; element < 2; element++)
                        {
                            var address = (ulong)row + element * 8UL;
                            Require(address < array.Item1 && address < (ulong)source.Rows
                                && (mask & ~source.ReadableMasks[(int)address]) == 0,
                                "Object array read exceeds its original declared prefix or readable member lanes");
                        }
                        rowsRead |= 1 << (int)row;
                    }
                }
                // In acyclic IF/ELSE flow this deliberately keeps the union of all
                // textual writes. It cannot learn a branch-local replacement index.
                if (instruction != add && instruction != shift && instruction.Operands
                    .Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode))
                    .Any(o => IsRegister(o, Temp, indexRegister) && (o.Components & 1) != 0)) indexLive = false;
            }
            Require(instanceReads == 1 && baseReads == 1 && rowsRead == 127, "Incomplete original object-instance arithmetic or matrix reads");
            return add;
        }

        private static bool IsScalar(Operand operand, int kind, uint register)
            => operand != null && IsRegister(operand, kind, register) && ScalarX(operand) && operand.Modifier == 0;
    }
}
