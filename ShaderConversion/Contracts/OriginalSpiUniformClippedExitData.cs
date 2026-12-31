using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Conditional source routing proof at rasterizing exits, with an unchanged uniformly clipped entry arm.</summary>
    /// <remarks>The original carrier/layer bits on the clipped arm remain literal source values, not genuine instance/eye facts.
    /// Native original/target positive-W clipping, final VS-to-rasterizer delivery and uniform native bits remain unfulfilled.</remarks>
    public sealed class OriginalSpiUniformClippedExitData
    {
        internal OriginalSpiUniformClippedExitData(DxbcUniformClippedExitProof.Witness witness, OriginalSpiSourceLayout layout,
            string record, string original, string final, IEnumerable<OriginalSpiUniformClipConsumer> consumers)
        {
            Require(original == final, "Uniform clipped exit must retain complete original vertex bytecode");
            OriginalRecordSha256 = record; OriginalDxbcSha256 = original; FinalDxbcSha256 = final;
            PositionRegister = witness.PositionRegister;
            GuardFields = System.Array.AsReadOnly(witness.GuardReads.Select(read => new OriginalSpiUniformClipField(read, layout)).ToArray());
            Instructions = System.Array.AsReadOnly(witness.Instructions.Select(i => new OriginalSpiUniformClipInstruction(i.Offset, i.Words)).ToArray());
            RoutingWriteOffsets = System.Array.AsReadOnly(witness.RoutingWriteOffsets.ToArray());
            Consumers = System.Array.AsReadOnly(consumers.OrderBy(c => c.OriginalProgramIndex).ThenBy(c => c.RecordSha256, StringComparer.Ordinal).ToArray());
            Require(Consumers.Count > 0, "Uniform clipped exit requires its complete final fragment identities");
        }
        /// <summary>Whole original native record, including selectors, declarations and field metadata.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Complete original vertex DXBC hash.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Identical retained vertex DXBC hash.</summary>
        public string FinalDxbcSha256 { get; }
        /// <summary>Unique complete Float32 SV_Position register whose finite literal W is positive zero on the witnessed exit.</summary>
        public uint PositionRegister { get; }
        /// <summary>Actual direct scalar native leaves of the uniform entry predicate, in executable operand order.</summary>
        public IReadOnlyList<OriginalSpiUniformClipField> GuardFields { get; }
        /// <summary>Every unchanged predicate, branch, literal output write, return and ENDIF word in the witnessed entry arm.</summary>
        public IReadOnlyList<OriginalSpiUniformClipInstruction> Instructions { get; }
        /// <summary>Only these original output writes receive a routing-origin exemption; all visible paths remain strict.</summary>
        public IReadOnlyList<int> RoutingWriteOffsets { get; }
        /// <summary>Complete compatible final fragment record/program identities linked by the compound proof.</summary>
        public IReadOnlyList<OriginalSpiUniformClipConsumer> Consumers { get; }
        /// <summary>Routing origins are proved only at exits which can reach rasterization, never on every original path.</summary>
        public string RoutingOriginProofScope => "RasterizingExits";
        /// <summary>Always true: original and target native pipelines must both retain D3D11 strict positive homogeneous W clipping.</summary>
        public bool RequiresSourceAndTargetD3D11PositiveWClipping => true;
        /// <summary>Always true: no geometry/tessellation stage may transform or regenerate the witnessed vertex outputs before clipping.</summary>
        public bool RequiresFinalVertexToRasterizerDelivery => true;
        /// <summary>Always true: preserve each guard's exact native binding and bits, common to every invocation of the original draw.</summary>
        public bool RequiresUniformNativeGuardBitsPerDraw => true;
        /// <summary>Always false: source qualification supplies no native clipping, pipeline, values or draw permission.</summary>
        public bool RuntimeAdmissionAllowed => false;

        internal bool Same(OriginalSpiUniformClippedExitData other)
            => other != null && OriginalRecordSha256 == other.OriginalRecordSha256 && OriginalDxbcSha256 == other.OriginalDxbcSha256
                && FinalDxbcSha256 == other.FinalDxbcSha256 && PositionRegister == other.PositionRegister
                && RoutingWriteOffsets.SequenceEqual(other.RoutingWriteOffsets)
                && GuardFields.Count == other.GuardFields.Count && GuardFields.Zip(other.GuardFields, (a, b) => a.Same(b)).All(v => v)
                && Instructions.Count == other.Instructions.Count && Instructions.Zip(other.Instructions, (a, b) =>
                    a.Offset == b.Offset && a.Words.SequenceEqual(b.Words)).All(v => v)
                && Consumers.Count == other.Consumers.Count && Consumers.Zip(other.Consumers, (a, b) =>
                    a.OriginalProgramIndex == b.OriginalProgramIndex && a.RecordSha256 == b.RecordSha256
                    && a.OriginalDxbcSha256 == b.OriginalDxbcSha256 && a.FinalDxbcSha256 == b.FinalDxbcSha256).All(v => v);
    }

    /// <summary>One exact scalar Int32 native field read by the unchanged uniform predicate.</summary>
    public sealed class OriginalSpiUniformClipField
    {
        internal OriginalSpiUniformClipField(DxbcUniformClippedExitProof.GuardRead read, OriginalSpiSourceLayout layout)
        {
            Register = read.Register; ByteOffset = checked(read.Row * 16 + read.Component * 4);
            var buffer = layout.Buffers.SingleOrDefault(b => b.Register == Register);
            Require(buffer != null && ByteOffset + 4 <= buffer.Layout.ByteSize, "Uniform clip guard native group is absent or short");
            var members = buffer.Layout.Members.Where(m => m.Parameter.ByteOffset == ByteOffset).ToArray();
            Require(members.Length == 1 && members[0].Parameter.NumericType == UnityShaderNumericType.Int32
                && members[0].Parameter.ComponentCount == 1 && members[0].Parameter.MatrixRows == 0
                && members[0].Parameter.ArrayCount == 0, "Uniform clip guard requires its exact original scalar Int32 field");
            SourceBufferName = buffer.Layout.SourceBufferName; BufferBytes = buffer.Layout.ByteSize;
            LayoutId = buffer.Layout.LayoutId; SourceFieldName = members[0].Parameter.Semantic;
        }
        /// <summary>Unchanged original constant-buffer slot.</summary>
        public int Register { get; }
        /// <summary>Original scalar byte offset in the native group.</summary>
        public int ByteOffset { get; }
        /// <summary>Original whole native group extent.</summary>
        public int BufferBytes { get; }
        /// <summary>Original group semantic; names do not admit this proof.</summary>
        public string SourceBufferName { get; }
        /// <summary>Original scalar semantic, retained for native association rather than eligibility.</summary>
        public string SourceFieldName { get; }
        /// <summary>Whole original typed native layout identity.</summary>
        public string LayoutId { get; }
        /// <summary>Unchanged four-byte integer representation; no normalization or value is supplied.</summary>
        public UnityShaderNumericType NumericType => UnityShaderNumericType.Int32;
        internal bool Same(OriginalSpiUniformClipField other) => Register == other.Register && ByteOffset == other.ByteOffset
            && BufferBytes == other.BufferBytes && SourceBufferName == other.SourceBufferName
            && SourceFieldName == other.SourceFieldName && LayoutId == other.LayoutId;
    }

    /// <summary>Unchanged original DWORD instruction occurrence in a uniform clipped-exit witness.</summary>
    public sealed class OriginalSpiUniformClipInstruction
    {
        internal OriginalSpiUniformClipInstruction(int offset, DxbcFormat.WordView words) { Offset = offset; Words = System.Array.AsReadOnly(words.ToArray()); }
        /// <summary>Original shader token-stream DWORD offset.</summary>
        public int Offset { get; }
        /// <summary>All original instruction words, including the exact control/literal bits.</summary>
        public IReadOnlyList<uint> Words { get; }
    }

    /// <summary>One complete compatible final fragment selection required with the qualified producer.</summary>
    public sealed class OriginalSpiUniformClipConsumer
    {
        internal OriginalSpiUniformClipConsumer(int index, string record, string original, string final)
        { OriginalProgramIndex = index; RecordSha256 = record; OriginalDxbcSha256 = original; FinalDxbcSha256 = final; }
        /// <summary>Index in the retained original program table.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Whole original serialized fragment record hash, including selectors and native metadata.</summary>
        public string RecordSha256 { get; }
        /// <summary>Complete original fragment DXBC hash.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Exact final compatible fragment DXBC hash used by the compound source/link proof.</summary>
        public string FinalDxbcSha256 { get; }
    }
}
