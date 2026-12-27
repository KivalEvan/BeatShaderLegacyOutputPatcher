using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>One unchanged source read requiring the exact original native constant-buffer view.</summary>
    /// <remarks>This is a preservation obligation, not an in-bounds proof or a resource provider. Native delivery must retain
    /// resource identity, visible byte origin and extent (including range bindings), binding/null state, every accessible bit
    /// including padding and storage beyond the nominal layout, producer timing, draw/eye association and lifetime.
    /// Declaration size does not establish bound-view size. No clamping, default values or rebinding is authorized.</remarks>
    public sealed class OriginalConstantBufferViewRead : IEquatable<OriginalConstantBufferViewRead>
    {
        /// <summary>Copies exact validated declaration and read words; no caller collection is retained.</summary>
        /// <param name="register">Original constant-buffer slot in 0..14.</param>
        /// <param name="declarationRows">Compiled declaration extent in sixteen-byte rows, not the native view size.</param>
        /// <param name="instructionOffset">Read instruction's DWORD offset in the original shader token stream.</param>
        /// <param name="readMask">Original consumed source lanes, a nonzero four-bit mask.</param>
        /// <param name="declarationWords">Complete original constant-buffer declaration words.</param>
        /// <param name="instructionWords">Complete original read instruction words, including its unchanged address expression.</param>
        /// <exception cref="ArgumentNullException">A word collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A slot, extent, offset, mask or encoded length is invalid.</exception>
        public OriginalConstantBufferViewRead(int register, uint declarationRows, int instructionOffset, int readMask,
            IEnumerable<uint> declarationWords, IEnumerable<uint> instructionWords)
        {
            var declaration = (declarationWords ?? throw new ArgumentNullException(nameof(declarationWords))).ToArray();
            var instruction = (instructionWords ?? throw new ArgumentNullException(nameof(instructionWords))).ToArray();
            if (register < 0 || register >= 15 || declarationRows < 1 || declarationRows > 4096 || instructionOffset < 2
                || readMask < 1 || readMask > 15 || declaration.Length < 2 || declaration.Length > 127
                || instruction.Length < 2 || instruction.Length > 127) throw new ArgumentOutOfRangeException();
            Register = register; DeclarationRows = declarationRows; InstructionOffset = instructionOffset; ReadMask = readMask;
            DeclarationWords = Array.AsReadOnly(declaration); InstructionWords = Array.AsReadOnly(instruction);
        }
        /// <summary>Unchanged original CB slot.</summary>
        public int Register { get; }
        /// <summary>Nominal compiled declaration extent in sixteen-byte rows; never a bound-view extent.</summary>
        public uint DeclarationRows { get; }
        /// <summary>Original DWORD instruction offset, preserving occurrence identity.</summary>
        public int InstructionOffset { get; }
        /// <summary>Original consumed source component mask.</summary>
        public int ReadMask { get; }
        /// <summary>Immutable complete source declaration, including dynamic-indexing controls.</summary>
        public IReadOnlyList<uint> DeclarationWords { get; }
        /// <summary>Immutable complete original read, retaining index operands, addressing controls and arithmetic interpretation.</summary>
        public IReadOnlyList<uint> InstructionWords { get; }
        /// <summary>Compares the complete original declaration and read occurrence, without asserting native view delivery.</summary>
        public bool Equals(OriginalConstantBufferViewRead other)
            => other != null && Register == other.Register && DeclarationRows == other.DeclarationRows
                && InstructionOffset == other.InstructionOffset && ReadMask == other.ReadMask
                && DeclarationWords.SequenceEqual(other.DeclarationWords) && InstructionWords.SequenceEqual(other.InstructionWords);
        /// <summary>Compares a typed original-view read occurrence.</summary>
        public override bool Equals(object obj) => Equals(obj as OriginalConstantBufferViewRead);
        /// <summary>Hashes the declaration and read occurrence; native resource identity remains unfulfilled.</summary>
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = ((Register * 397 ^ (int)DeclarationRows) * 397 ^ InstructionOffset) * 397 ^ ReadMask;
                foreach (uint word in DeclarationWords) hash = hash * 397 ^ (int)word;
                foreach (uint word in InstructionWords) hash = hash * 397 ^ (int)word;
                return hash;
            }
        }
    }
}
