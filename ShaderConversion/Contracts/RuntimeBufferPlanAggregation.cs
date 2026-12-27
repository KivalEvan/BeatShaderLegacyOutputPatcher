using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Scopes share immutable schema objects without sharing occurrence ownership.
    internal sealed class RuntimeBufferPlanCollector
    {
        private readonly Dictionary<RuntimeBufferPlanSchema, RuntimeBufferPlan> schemas;
        private readonly List<RuntimeBufferPlan> values = new List<RuntimeBufferPlan>();
        internal RuntimeBufferPlanCollector() : this(new Dictionary<RuntimeBufferPlanSchema, RuntimeBufferPlan>()) { }
        private RuntimeBufferPlanCollector(Dictionary<RuntimeBufferPlanSchema, RuntimeBufferPlan> schemas) => this.schemas = schemas;
        internal RuntimeBufferPlanCollector CreateScope() => new RuntimeBufferPlanCollector(schemas);
        internal void Add(RuntimeBufferPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var schema = new RuntimeBufferPlanSchema(plan);
            if (!schemas.TryGetValue(schema, out var value)) { value = plan; schemas.Add(schema, plan); }
            values.Add(value);
        }
        internal IReadOnlyList<RuntimeBufferPlan> Snapshot()
            => System.Array.AsReadOnly(values.ToArray());
        internal void RequireCompatibleBindings()
        {
            var aggregate = RuntimeBufferPlanAggregation.Create(values);
            Require(aggregate.ConflictingBindings.Count == 0,
                "One added program assigns incompatible layouts to the same runtime buffer binding");
        }
    }

    internal sealed class RuntimeBufferPlanAggregation
    {
        internal IReadOnlyList<RuntimeBufferPlan> Plans { get; }
        internal IReadOnlyList<string> ConflictingBindings { get; }
        private RuntimeBufferPlanAggregation(IEnumerable<RuntimeBufferPlan> plans, IEnumerable<string> conflicts)
        {
            Plans = System.Array.AsReadOnly(plans.ToArray());
            ConflictingBindings = System.Array.AsReadOnly(conflicts.ToArray());
        }
        internal static RuntimeBufferPlanAggregation Create(IEnumerable<RuntimeBufferPlan> contributions)
        {
            var plans = new List<RuntimeBufferPlan>(); var conflicts = new List<string>();
            foreach (var group in contributions.GroupBy(plan => plan.BindingName, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                var ordered = group.ToArray();
                if (TryUnion(ordered, out var merged)) plans.Add(merged);
                else
                {
                    // Compatibility is not transitive. Do not invent partial cliques
                    // or claim that conflicting source occurrences are exclusive.
                    plans.AddRange(ordered.GroupBy(plan => new RuntimeBufferPlanSchema(plan)).Select(values => values.Last()));
                    conflicts.Add(group.Key);
                }
            }
            return new RuntimeBufferPlanAggregation(plans, conflicts);
        }

        internal static bool TryUnion(IReadOnlyList<RuntimeBufferPlan> plans, out RuntimeBufferPlan merged)
        {
            merged = null;
            if (plans == null || plans.Count == 0) return false;
            var first = plans[0];
            foreach (var plan in plans.Distinct()) Validate(plan);
            if (plans.Any(plan => plan.SourceBufferName != first.SourceBufferName || plan.BindingName != first.BindingName
                || plan.ByteSize != first.ByteSize || plan.Lifetime != first.Lifetime || plan.EyeStrideBytes != first.EyeStrideBytes)) return false;
            if (first.EyeStrideBytes != 0)
            {
                var schema = new RuntimeBufferPlanSchema(first);
                if (plans.Any(plan => !schema.Equals(new RuntimeBufferPlanSchema(plan)))) return false;
                merged = plans[plans.Count - 1]; return true;
            }
            var fields = new Dictionary<string, RuntimeBufferParameter>(StringComparer.Ordinal);
            var words = new HashSet<int>();
            foreach (var plan in plans.Distinct())
            foreach (var field in plan.Parameters)
            {
                if (fields.TryGetValue(field.Semantic, out var previous))
                {
                    if (!Same(previous, field)) return false;
                    continue;
                }
                foreach (int word in Footprint(field)) if (!words.Add(word)) return false;
                fields.Add(field.Semantic, field);
            }
            // Retain the old last complete schema/order when it already describes
            // the union. Only a genuinely larger union needs a new summary plan.
            for (int index = plans.Count - 1; index >= 0; index--)
                if (plans[index].Parameters.Count == fields.Count
                    && plans[index].Parameters.All(field => Same(field, fields[field.Semantic])))
                { merged = plans[index]; return true; }
            merged = new RuntimeBufferPlan(first.SourceBufferName, first.BindingName, first.ByteSize,
                fields.Values.OrderBy(field => field.ByteOffset).ThenBy(field => field.Semantic, StringComparer.Ordinal).ToList().AsReadOnly(),
                first.Lifetime, first.EyeStrideBytes);
            return true;
        }

        private static void Validate(RuntimeBufferPlan plan)
        {
            RequireValid(plan != null && !string.IsNullOrEmpty(plan.SourceBufferName) && !string.IsNullOrEmpty(plan.BindingName)
                && plan.ByteSize > 0 && plan.ByteSize <= 65536 && plan.ByteSize % 16 == 0
                && (plan.Lifetime == RuntimeBufferLifetime.Camera || plan.Lifetime == RuntimeBufferLifetime.Draw)
                && plan.EyeStrideBytes >= 0 && plan.Parameters != null,
                "Invalid complete runtime buffer plan");
            var semantics = new HashSet<string>(StringComparer.Ordinal); var words = new HashSet<int>();
            foreach (var field in plan.Parameters)
            {
                RequireValid(field != null && !string.IsNullOrEmpty(field.Semantic) && semantics.Add(field.Semantic)
                    && field.ByteOffset >= 0 && field.ByteOffset % 4 == 0 && field.ComponentCount >= 1 && field.ComponentCount <= 4
                    && field.MatrixRows >= 0 && field.MatrixRows <= 4 && field.ArrayCount >= 0 && field.ArrayCount <= 4096
                    && (field.NumericType == UnityShaderNumericType.Float32 || field.NumericType == UnityShaderNumericType.Int32 || field.NumericType == UnityShaderNumericType.Bool32)
                    && field.ByteOffset % 16 / 4 + field.ComponentCount <= 4
                    && (field.MatrixRows == 0 && field.ArrayCount == 0 || field.ByteOffset % 16 == 0)
                    && (long)field.ByteOffset + ((long)Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount) - 1) * 16
                        + field.ComponentCount * 4 <= plan.ByteSize,
                    "Invalid runtime buffer field footprint");
                foreach (int word in Footprint(field)) RequireValid(words.Add(word), "Overlapping runtime buffer field footprint");
            }
        }
        private static IEnumerable<int> Footprint(RuntimeBufferParameter field)
        {
            int rows = checked(Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount));
            for (int row = 0; row < rows; row++)
            for (int lane = 0; lane < field.ComponentCount; lane++)
                yield return checked(field.ByteOffset / 4 + row * 4 + lane);
        }
        private static bool Same(RuntimeBufferParameter left, RuntimeBufferParameter right)
            => left.Semantic == right.Semantic && left.ByteOffset == right.ByteOffset && left.ComponentCount == right.ComponentCount
                && left.MatrixRows == right.MatrixRows && left.ArrayCount == right.ArrayCount && left.NumericType == right.NumericType;
    }
}
