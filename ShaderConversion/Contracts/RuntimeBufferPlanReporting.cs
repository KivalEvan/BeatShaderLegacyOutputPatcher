using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion
{
    /// <summary>Immutable, complete ordered ABI identity of a runtime buffer requirement.</summary>
    /// <remarks>Equality preserves parameter order and numeric types. It does not establish a common producer or native ownership.</remarks>
    public sealed class RuntimeBufferPlanSchema : IEquatable<RuntimeBufferPlanSchema>
    {
        internal RuntimeBufferPlanSchema(RuntimeBufferPlan plan)
        {
            SourceBufferName = plan.SourceBufferName; BindingName = plan.BindingName; ByteSize = plan.ByteSize;
            Lifetime = plan.Lifetime; EyeStrideBytes = plan.EyeStrideBytes;
            Parameters = Array.AsReadOnly(plan.Parameters.Select(p => new RuntimeBufferParameter(p.Semantic,
                p.ByteOffset, p.ComponentCount, p.MatrixRows, p.ArrayCount, p.NumericType)).ToArray());
        }
        /// <summary>Original source ABI name.</summary>
        public string SourceBufferName { get; }
        /// <summary>Exact added-program binding name.</summary>
        public string BindingName { get; }
        /// <summary>Complete buffer size, including padding, in bytes.</summary>
        public int ByteSize { get; }
        /// <summary>Required refresh and binding lifetime.</summary>
        public RuntimeBufferLifetime Lifetime { get; }
        /// <summary>Per-eye ABI stride in bytes, or zero when not duplicated.</summary>
        public int EyeStrideBytes { get; }
        /// <summary>Complete fields in their declared order; unlisted bytes retain their existing obligations.</summary>
        public IReadOnlyList<RuntimeBufferParameter> Parameters { get; }
        /// <summary>Compares every ABI property and every ordered field.</summary>
        public bool Equals(RuntimeBufferPlanSchema other) => other != null
            && SourceBufferName == other.SourceBufferName && BindingName == other.BindingName && ByteSize == other.ByteSize
            && Lifetime == other.Lifetime && EyeStrideBytes == other.EyeStrideBytes && Parameters.Count == other.Parameters.Count
            && Parameters.Zip(other.Parameters, (a, b) => a.Semantic == b.Semantic && a.ByteOffset == b.ByteOffset
                && a.ComponentCount == b.ComponentCount && a.MatrixRows == b.MatrixRows && a.ArrayCount == b.ArrayCount
                && a.NumericType == b.NumericType).All(equal => equal);
        /// <summary>Compares complete ABI identity.</summary>
        public override bool Equals(object obj) => Equals(obj as RuntimeBufferPlanSchema);
        /// <summary>Hash of all ABI properties; not an artifact or ownership certificate.</summary>
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = SourceBufferName?.GetHashCode() ?? 0;
                hash = hash * 31 + (BindingName?.GetHashCode() ?? 0); hash = hash * 31 + ByteSize;
                hash = hash * 31 + (int)Lifetime; hash = hash * 31 + EyeStrideBytes;
                foreach (var p in Parameters)
                {
                    hash = hash * 31 + (p.Semantic?.GetHashCode() ?? 0); hash = hash * 31 + p.ByteOffset;
                    hash = hash * 31 + p.ComponentCount; hash = hash * 31 + p.MatrixRows;
                    hash = hash * 31 + p.ArrayCount; hash = hash * 31 + (int)p.NumericType;
                }
                return hash;
            }
        }
    }

    /// <summary>One reported buffer requirement and its exact containing Shader/report location.</summary>
    /// <remarks>Report and plan ordinals preserve repeated occurrences. Per-pass associations, where available, remain in the containing report;
    /// a buffer plan does not itself identify a pass. An occurrence is an obligation, not runtime admission.</remarks>
    public sealed class RuntimeBufferPlanOccurrence
    {
        internal RuntimeBufferPlanOccurrence(RuntimeBufferPlan plan, ShaderConversionReport report, int reportIndex, int planIndex,
            string sourceHash, string archive = null, string memberId = null)
        {
            Schema = new RuntimeBufferPlanSchema(plan); ShaderReportIndex = reportIndex; PlanIndex = planIndex;
            SourceSha256 = sourceHash; Archive = archive; MemberId = memberId;
            SerializedFile = report.SerializedFile; ShaderPathId = report.ShaderPathId; ShaderName = report.ShaderName;
        }
        /// <summary>Complete immutable ABI identity.</summary>
        public RuntimeBufferPlanSchema Schema { get; }
        /// <summary>Containing report ordinal in this result's Shader list.</summary>
        public int ShaderReportIndex { get; }
        /// <summary>Plan ordinal in the containing report, including repeated equal plans.</summary>
        public int PlanIndex { get; }
        /// <summary>Original bundle hash, or original member hash for a graph occurrence.</summary>
        public string SourceSha256 { get; }
        /// <summary>Graph archive role, or null for a standalone bundle.</summary>
        public string Archive { get; }
        /// <summary>Graph member binding key, or null for a standalone bundle.</summary>
        public string MemberId { get; }
        /// <summary>Exact containing serialized member.</summary>
        public string SerializedFile { get; }
        /// <summary>Original signed Shader object identity.</summary>
        public long ShaderPathId { get; }
        /// <summary>Diagnostic Shader name; never an eligibility key.</summary>
        public string ShaderName { get; }
    }

    /// <summary>Equal complete buffer schemas with every contributing occurrence retained.</summary>
    public sealed class RuntimeBufferPlanGroup
    {
        internal RuntimeBufferPlanGroup(RuntimeBufferPlanSchema schema, IReadOnlyList<RuntimeBufferPlanOccurrence> occurrences)
        { Schema = schema; Occurrences = occurrences; }
        /// <summary>Complete shared schema; does not certify shared allocation or ownership.</summary>
        public RuntimeBufferPlanSchema Schema { get; }
        /// <summary>All contributing owners, in report/plan order.</summary>
        public IReadOnlyList<RuntimeBufferPlanOccurrence> Occurrences { get; }
    }

    /// <summary>Unequal complete schemas reported at one exact binding name.</summary>
    /// <remarks>Conflicts are reported without merging fields or changing existing registration checks.</remarks>
    public sealed class RuntimeBufferPlanConflict
    {
        internal RuntimeBufferPlanConflict(string binding, IReadOnlyList<RuntimeBufferPlanGroup> groups)
        { BindingName = binding; Groups = groups; }
        /// <summary>Conflicting exact binding name.</summary>
        public string BindingName { get; }
        /// <summary>Every distinct schema and all its owners.</summary>
        public IReadOnlyList<RuntimeBufferPlanGroup> Groups { get; }
    }

    internal static class RuntimeBufferPlanReporting
    {
        internal static IReadOnlyList<RuntimeBufferPlanGroup> Groups(IReadOnlyList<RuntimeBufferPlanOccurrence> occurrences)
            => occurrences.GroupBy(o => o.Schema).Select(g => new RuntimeBufferPlanGroup(g.Key,
                g.ToList().AsReadOnly())).ToList().AsReadOnly();
        internal static IReadOnlyList<RuntimeBufferPlanConflict> Conflicts(IReadOnlyList<RuntimeBufferPlanGroup> groups)
            => groups.GroupBy(g => g.Schema.BindingName, StringComparer.Ordinal).Where(g => g.Count() > 1)
                .Select(g => new RuntimeBufferPlanConflict(g.Key, g.ToList().AsReadOnly())).ToList().AsReadOnly();
    }
}
