using System;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Stage masks are independent filters, not lists of programs that must exist.
    internal static class PlayerKeywordSelection
    {
        internal static readonly string[] Stages = { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };

        internal static long[] Read(AssetTypeValueField pass, string stage, ShaderSerializationSchema schema, int keywordCount)
        {
            var owner = schema.HasStageKeywordMasks ? Field(pass, stage) : pass;
            var indices = Items(owner, "m_SerializedKeywordStateMask").Select(Number).ToArray();
            RequireValid(indices.Distinct().Count() == indices.Length && indices.All(i => i >= 0 && i < keywordCount),
                "Invalid player keyword-selection mask");
            return indices;
        }

        internal static void AppendMarker(AssetTypeValueField pass, ShaderSerializationSchema schema, int marker,
            Unity2021PlayerVariant[] additions)
        {
            var owners = schema.HasStageKeywordMasks
                ? additions.Select(v => v.StageName).Distinct(StringComparer.Ordinal).Select(s => Field(pass, s)).ToArray()
                : new[] { pass };
            foreach (var owner in owners)
            {
                var array = Array(Field(owner, "m_SerializedKeywordStateMask"));
                var template = array.TemplateField.Children[1];
                RequireValid(template.ValueType == AssetValueType.UInt16, "Invalid player keyword-mask element type");
                var value = new AssetTypeValueField { TemplateField = template, Value = new AssetTypeValue(checked((ushort)marker)),
                    Children = new System.Collections.Generic.List<AssetTypeValueField>() };
                ReplaceArray(array, array.Children.Concat(new[] { value }).ToList());
            }
        }

        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderSerializationSchema schema,
            int marker, Unity2021PlayerVariant[] additions)
        {
            foreach (var stage in schema.HasStageKeywordMasks ? Stages : new[] { "progVertex" })
            {
                var oldMask = Read(before, stage, schema, marker);
                var newMask = Read(after, stage, schema, marker + 1);
                bool append = !schema.HasStageKeywordMasks || additions.Any(v => v.StageName == stage);
                RequirePreserved(newMask.SequenceEqual(append ? oldMask.Concat(new[] { (long)marker }) : oldMask),
                    "Player keyword-selection mask changed outside its participating stage append");
            }
        }
    }
}
