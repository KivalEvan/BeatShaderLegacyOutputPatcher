using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Explicitly approved active-routing repair of an authored SPI literal-zero layer; not strict source equivalence.</summary>
    /// <remarks>Only the separately marked vertex derivative changes layer0 to physical P&amp;1. Every original program,
    /// opaque header, binding, resource, pass and fragment instruction stays intact. Native delivery remains unfulfilled.</remarks>
    public sealed class OriginalSpiLayerParityRepairData
    {
        internal const string Kind = "UnadmittedOriginalSpiLayerParityRepair";
        internal OriginalSpiLayerParityRepairData(D3D11OriginalSpiLayerParityRepair.Witness witness, string pass, string record,
            string envelope, string original, string generated, IEnumerable<OriginalSpiLayerParityConsumer> consumers)
        {
            InstructionOffset = witness.InstructionOffset; PhysicalInputRegister = witness.PhysicalInputRegister;
            LayerRegister = witness.LayerRegister; LayerMask = witness.LayerMask;
            OriginalInstructionWords = System.Array.AsReadOnly(witness.OriginalWords.ToArray());
            ReplacementInstructionWords = System.Array.AsReadOnly(witness.ReplacementWords.ToArray());
            OriginalPassSha256 = pass; OriginalRecordSha256 = record; OriginalEnvelopeSha256 = envelope;
            OriginalDxbcSha256 = original; GeneratedDxbcSha256 = generated; Consumers = System.Array.AsReadOnly(consumers.ToArray());
        }
        /// <summary>Original DWORD offset of the sole unconditional layer write.</summary>
        public int InstructionOffset { get; }
        /// <summary>Genuine UInt32 SV_InstanceID input register, independently proved from source signatures and declarations.</summary>
        public int PhysicalInputRegister { get; }
        /// <summary>Existing output register containing the rasterizer-layer lane.</summary>
        public int LayerRegister { get; }
        /// <summary>Existing scalar layer lane mask; packed companion lanes remain unchanged.</summary>
        public int LayerMask { get; }
        /// <summary>Exact original MOV layer, UInt32 zero words.</summary>
        public IReadOnlyList<uint> OriginalInstructionWords { get; }
        /// <summary>Exact replacement AND layer, genuine physical input, UInt32 one words.</summary>
        public IReadOnlyList<uint> ReplacementInstructionWords { get; }
        /// <summary>Complete original pass hash, including state, selectors and native records.</summary>
        public string OriginalPassSha256 { get; }
        /// <summary>Complete original source record hash.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Complete original SPI envelope hash, retaining its own opaque header and bindings.</summary>
        public string OriginalEnvelopeSha256 { get; }
        /// <summary>Complete original SPI DXBC hash.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Complete separately marked derivative DXBC hash.</summary>
        public string GeneratedDxbcSha256 { get; }
        /// <summary>Every compatible unchanged SPI fragment occurrence; each proves its layer lane unobserved.</summary>
        public IReadOnlyList<OriginalSpiLayerParityConsumer> Consumers { get; }
        /// <summary>Always true: odd physical instances change their target-layer selection from0 to1.</summary>
        public bool ChangesAuthoredLayerRouting => true;
        /// <summary>Always false: this explicitly approved repair is not claimed equivalent to authored SPI behavior.</summary>
        public bool ClaimsStrictSourceEquivalence => false;
        /// <summary>Always true: original physical draw/index/instance interpretation and all native inputs remain required.</summary>
        public bool RequiresOriginalPhysicalDrawAndNativeBindings => true;
        /// <summary>Always true: genuine source/target layer capability, original viewport/state and target delivery remain unfulfilled.</summary>
        public bool RequiresVerifiedNativeLayerDelivery => true;
        /// <summary>Always false: no producer, binding, native execution or runtime admission is supplied.</summary>
        public bool RuntimeAdmissionAllowed => false;

        internal bool Same(OriginalSpiLayerParityRepairData other) => other != null && InstructionOffset == other.InstructionOffset
            && PhysicalInputRegister == other.PhysicalInputRegister && LayerRegister == other.LayerRegister && LayerMask == other.LayerMask
            && OriginalInstructionWords.SequenceEqual(other.OriginalInstructionWords) && ReplacementInstructionWords.SequenceEqual(other.ReplacementInstructionWords)
            && OriginalPassSha256 == other.OriginalPassSha256 && OriginalRecordSha256 == other.OriginalRecordSha256
            && OriginalEnvelopeSha256 == other.OriginalEnvelopeSha256 && OriginalDxbcSha256 == other.OriginalDxbcSha256
            && GeneratedDxbcSha256 == other.GeneratedDxbcSha256 && Consumers.Count == other.Consumers.Count
            && Consumers.Zip(other.Consumers, (a, b) => a.Same(b)).All(v => v);

        internal static void RequireApproval(ShaderConversionReport report, bool allowed)
        {
            if (report == null) return;
            RequirePreserved(allowed || !report.RuntimeRequirements.Any(r => r.Kind == Kind || r.OriginalSpiSource?.LayerParityRepair != null),
                "Original SPI layer-parity repair requires explicit AllowOriginalSpiLayerParityRepair approval");
        }
    }

    /// <summary>Exact immutable source identity of one unchanged fragment in the complete layer-repair cohort.</summary>
    public sealed class OriginalSpiLayerParityConsumer
    {
        internal OriginalSpiLayerParityConsumer(int program, string record, string envelope, string code)
        { OriginalProgramIndex = program; OriginalRecordSha256 = record; OriginalEnvelopeSha256 = envelope; OriginalDxbcSha256 = code; }
        /// <summary>Original unchanged fragment-program index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Complete original fragment record hash, including native metadata and selectors.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Complete original fragment envelope hash, including its own opaque header and bindings.</summary>
        public string OriginalEnvelopeSha256 { get; }
        /// <summary>Complete unchanged fragment DXBC hash.</summary>
        public string OriginalDxbcSha256 { get; }
        internal bool Same(OriginalSpiLayerParityConsumer other) => other != null && OriginalProgramIndex == other.OriginalProgramIndex
            && OriginalRecordSha256 == other.OriginalRecordSha256 && OriginalEnvelopeSha256 == other.OriginalEnvelopeSha256 && OriginalDxbcSha256 == other.OriginalDxbcSha256;
    }
}
