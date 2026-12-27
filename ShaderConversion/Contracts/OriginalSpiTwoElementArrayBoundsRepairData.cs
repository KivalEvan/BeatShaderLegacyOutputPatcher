using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Explicit compatibility choice: a reported camera Float3[2] lookup returns zero outside raw selectors0/1.</summary>
    /// <remarks>Original programs remain unchanged. Negative NaN wrap reads can change; this is not strict source equivalence.
    /// The descriptor authenticates a separately appended derivative and its complete original cohort, without native admission.</remarks>
    public sealed class OriginalSpiTwoElementArrayBoundsRepairData
    {
        internal const string Kind = "UnadmittedOriginalSpiTwoElementArrayBoundsRepair";
        internal OriginalSpiTwoElementArrayBoundsRepairData(D3D11OriginalTwoElementArrayBoundsRepair.Witness witness,
            string pass, string record, string envelope, IEnumerable<OriginalSpiArrayBoundsCompanion> companions)
        {
            Register = witness.Register; FirstRow = witness.FirstRow; ReadMask = witness.Mask;
            InstructionOffset = witness.ReadOffset; TemporaryDeclarationOffset = witness.TemporaryDeclarationOffset;
            AddInstructionOffset = witness.AddOffset; MaxInstructionOffset = witness.MaxOffset;
            ConditionRegister = witness.ConditionRegister; ValueRegister = witness.ValueRegister;
            OriginalDxbcSha256 = witness.OriginalSha256; GeneratedDxbcSha256 = witness.GeneratedSha256;
            OriginalPassSha256 = pass; OriginalRecordSha256 = record; OriginalEnvelopeSha256 = envelope;
            OriginalViewRead = witness.OriginalViewRead;
            AddInstructionWords = System.Array.AsReadOnly(witness.AddWords.ToArray());
            MaxInstructionWords = System.Array.AsReadOnly(witness.MaxWords.ToArray());
            OriginalInstructionWords = System.Array.AsReadOnly(witness.OriginalReadWords.ToArray());
            ReplacementInstructionWords = System.Array.AsReadOnly(witness.ReplacementReadWords.ToArray());
            DirectReadOffsets = System.Array.AsReadOnly(witness.DirectReadOffsets.ToArray());
            Companions = System.Array.AsReadOnly(companions.ToArray());
        }
        /// <summary>Original constant-buffer slot.</summary>
        public int Register { get; }
        /// <summary>First element address in sixteen-byte rows; the second is FirstRow+1.</summary>
        public int FirstRow { get; }
        /// <summary>Exactly XYZ; camera-vector W padding is never read.</summary>
        public int ReadMask { get; }
        /// <summary>Original DWORD offset of the modified ADD operand.</summary>
        public int InstructionOffset { get; }
        /// <summary>Original DWORD offset of the enlarged temporary declaration.</summary>
        public int TemporaryDeclarationOffset { get; }
        /// <summary>Original ABS-plus-ABS floating ADD producer.</summary>
        public int AddInstructionOffset { get; }
        /// <summary>Original MAX of that ADD's two lanes.</summary>
        public int MaxInstructionOffset { get; }
        /// <summary>Fresh temporary holding the integer equality masks.</summary>
        public int ConditionRegister { get; }
        /// <summary>Fresh temporary holding the selected unmodified DWORDs.</summary>
        public int ValueRegister { get; }
        /// <summary>Complete retained original native-view obligation; not silently reclassified as camera data.</summary>
        public OriginalConstantBufferViewRead OriginalViewRead { get; }
        /// <summary>Complete original ABS-plus-ABS ADD producer words.</summary>
        public IReadOnlyList<uint> AddInstructionWords { get; }
        /// <summary>Complete original MAX producer words.</summary>
        public IReadOnlyList<uint> MaxInstructionWords { get; }
        /// <summary>Original source ADD words.</summary>
        public IReadOnlyList<uint> OriginalInstructionWords { get; }
        /// <summary>Same ADD with only its repaired source operand changed to the fresh temporary.</summary>
        public IReadOnlyList<uint> ReplacementInstructionWords { get; }
        /// <summary>Generated direct MOVC read occurrences, authenticated only through whole-source replay.</summary>
        public IReadOnlyList<int> DirectReadOffsets { get; }
        /// <summary>Complete source pass identity.</summary>
        public string OriginalPassSha256 { get; }
        /// <summary>Complete source native record identity.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Complete retained source envelope identity.</summary>
        public string OriginalEnvelopeSha256 { get; }
        /// <summary>Complete original DXBC identity.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Complete appended derivative DXBC identity.</summary>
        public string GeneratedDxbcSha256 { get; }
        /// <summary>Every compatible unchanged original vertex occurrence.</summary>
        public IReadOnlyList<OriginalSpiArrayBoundsCompanion> Companions { get; }
        /// <summary>Always false: hidden-row wrap reads intentionally change.</summary>
        public bool ClaimsStrictSourceEquivalence => false;
        /// <summary>Always true: every raw selector other than0/1 now supplies three positive-zero DWORDs.</summary>
        public bool ReturnsZeroOutsideTwoElements => true;
        /// <summary>Always false: producers, camera ownership and native draw delivery remain separate.</summary>
        public bool RuntimeAdmissionAllowed => false;

        internal bool Same(OriginalSpiTwoElementArrayBoundsRepairData other) => other != null
            && Register == other.Register && FirstRow == other.FirstRow && ReadMask == other.ReadMask
            && InstructionOffset == other.InstructionOffset && TemporaryDeclarationOffset == other.TemporaryDeclarationOffset
            && AddInstructionOffset == other.AddInstructionOffset && MaxInstructionOffset == other.MaxInstructionOffset
            && ConditionRegister == other.ConditionRegister && ValueRegister == other.ValueRegister
            && OriginalViewRead.Equals(other.OriginalViewRead) && AddInstructionWords.SequenceEqual(other.AddInstructionWords)
            && MaxInstructionWords.SequenceEqual(other.MaxInstructionWords) && OriginalInstructionWords.SequenceEqual(other.OriginalInstructionWords)
            && ReplacementInstructionWords.SequenceEqual(other.ReplacementInstructionWords) && DirectReadOffsets.SequenceEqual(other.DirectReadOffsets)
            && OriginalPassSha256 == other.OriginalPassSha256 && OriginalRecordSha256 == other.OriginalRecordSha256
            && OriginalEnvelopeSha256 == other.OriginalEnvelopeSha256 && OriginalDxbcSha256 == other.OriginalDxbcSha256
            && GeneratedDxbcSha256 == other.GeneratedDxbcSha256 && Companions.Count == other.Companions.Count
            && Companions.Zip(other.Companions, (a, b) => a.Same(b)).All(value => value);

        internal static void RequireApproval(ShaderConversionReport report, bool allowed)
        {
            if (report == null) return;
            RequirePreserved(allowed || !report.RuntimeRequirements.Any(requirement => requirement.Kind == Kind
                || requirement.OriginalSpiSource?.ArrayBoundsRepair != null),
                "Two-element camera-array bounds repair requires explicit AllowOriginalSpiTwoElementArrayBoundsRepair approval");
        }
    }

    /// <summary>Exact source identity of one unchanged vertex in the complete camera-array repair cohort.</summary>
    public sealed class OriginalSpiArrayBoundsCompanion
    {
        internal OriginalSpiArrayBoundsCompanion(int program, string record, string envelope, string dxbc)
        { OriginalProgramIndex = program; OriginalRecordSha256 = record; OriginalEnvelopeSha256 = envelope; OriginalDxbcSha256 = dxbc; }
        /// <summary>Index in the immutable original program prefix.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Complete source record identity.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Complete source envelope identity.</summary>
        public string OriginalEnvelopeSha256 { get; }
        /// <summary>Complete original DXBC identity.</summary>
        public string OriginalDxbcSha256 { get; }
        internal bool Same(OriginalSpiArrayBoundsCompanion other) => other != null && OriginalProgramIndex == other.OriginalProgramIndex
            && OriginalRecordSha256 == other.OriginalRecordSha256 && OriginalEnvelopeSha256 == other.OriginalEnvelopeSha256
            && OriginalDxbcSha256 == other.OriginalDxbcSha256;
    }
}
