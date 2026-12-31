using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Only the converter can supply this map. The original binding plan still validates
    // every source instruction before either the stereo or global edits are applied.
    internal sealed class NativeGlobalLayout
    {
        internal readonly int Register;
        internal int Rows;
        private readonly Dictionary<uint, int[]> movedRows = new Dictionary<uint, int[]>();

        internal NativeGlobalLayout(int register, int rows)
        {
            Register = register;
            Rows = rows;
        }

        internal void Add(int register, int[] destinationRows)
            => movedRows.Add((uint)register, destinationRows);

        // D3D11 allows holes between occupied b-slots. Never compact unrelated registers.
        internal bool KeepDeclaration(Instruction instruction, ref uint[] words)
        {
            var declaration = instruction.Operands[0];
            uint slot = declaration.Indices[0].Immediate;
            if (slot != Register) return !movedRows.ContainsKey(slot);
            if (declaration.Indices[1].Immediate != Rows)
            {
                words ??= instruction.Words.ToArray();
                words[declaration.Indices[1].WordOffset] = (uint)Rows;
            }
            return true;
        }

        internal void Rebind(Operand operand, Dictionary<int, uint[]> replacements)
        {
            uint slot = operand.Indices[0].Immediate;
            if (!movedRows.TryGetValue(slot, out var rows))
            {
                // An unchecked relative read beyond the old end could now expose a new field.
                Require(slot != Register || operand.Indices[1].Relative == null, "Relative indexing into expanded global buffer");
                return;
            }
            var index = operand.Indices[1];
            Require(index.Relative == null && index.Immediate < rows.Length && rows[index.Immediate] >= 0,
                "Camera access lacks a fixed native global field");
            int row = rows[index.Immediate];
            RequireValid(row < Rows, "Native global row is out of bounds");
            if (slot == Register && row == index.Immediate) return;
            var words = operand.Words.ToArray();
            words[operand.Indices[0].WordOffset - operand.Start] = (uint)Register;
            words[index.WordOffset - operand.Start] = (uint)row;
            replacements.Add(operand.Start, words);
        }
    }
}
