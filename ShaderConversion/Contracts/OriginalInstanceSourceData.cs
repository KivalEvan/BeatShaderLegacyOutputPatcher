using System.Collections.Generic;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Unfulfilled original ordinary-instance data and entry sequence for one retained source stage.</summary>
    /// <remarks>Preserve every native field and padding bit, producer, resource, source-eye association and lifetime.
    /// For a genuine-instance-indexed stage preserve Int32 B in {0,1}; nonempty original S,N require widened S+N-1&lt;=1-B.
    /// A non-null InstanceStage.ConstantCarrierValue is a separate consumer-qualified literal binding: fragment arrays use B,
    /// and TransfersInstanceId is false. Genuine vertex geometry still uses B+V. Paired entry IDs are P=2*V+E, with complete source-eye pairs and representable starts/counts. Metadata count2
    /// supplies no native capacity. Never clamp, split, reset offsets, broadcast authored values or infer defaults.</remarks>
    public sealed class OriginalInstanceSourceData
    {
        internal OriginalInstanceSourceData(OriginalSpsSourceData source, OriginalInstanceStagePlan stage, IReadOnlyList<OriginalInstanceSourceArray> arrays)
        { Source = source; InstanceStage = stage; Arrays = arrays; }
        /// <summary>Unchanged original flat groups, textures, samplers and every proved compatible source link.</summary>
        public OriginalSpsSourceData Source { get; }
        /// <summary>Exact original base, array-index and read-mask contract, or null for a stage with no instance-dependent inputs or addresses.</summary>
        /// <remarks>A non-null ConstantCarrierValue identifies literal flat varying bits rather than a genuine ID transfer;
        /// indexed fragments select B while genuine vertex geometry separately retains B+V.</remarks>
        public OriginalInstanceStagePlan InstanceStage { get; }
        /// <summary>Original interleaved array groups and members, including unread fields. No group is renamed or resized.</summary>
        public IReadOnlyList<OriginalInstanceSourceArray> Arrays { get; }
        /// <summary>Always false: native data, paired dispatch, source viewport delivery and admission remain unavailable.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Always true: preserve complete original groups and every native padding bit.</summary>
        public bool RequiresAllOriginalBufferBits => true;
    }

    /// <summary>One original two-element interleaved constant-buffer array with measured compiled reads.</summary>
    public sealed class OriginalInstanceSourceArray
    {
        internal OriginalInstanceSourceArray(string group, string structure, OriginalInstanceArrayBinding layout, IReadOnlyList<RuntimeBufferParameter> members)
        { SourceBufferName = group; StructureName = structure; Layout = layout; Members = members; }
        /// <summary>Exact original native group semantic.</summary>
        public string SourceBufferName { get; }
        /// <summary>Exact original array structure semantic, at byte0 with count2.</summary>
        public string StructureName { get; }
        /// <summary>Original slot, total extent, stride, declaration prefix and observed consumed lanes.</summary>
        public OriginalInstanceArrayBinding Layout { get; }
        /// <summary>Unchanged compiled cb register.</summary>
        public int Register => Layout.Register;
        /// <summary>All original member fields with offsets relative to each interleaved element.</summary>
        public IReadOnlyList<RuntimeBufferParameter> Members { get; }
    }
}
