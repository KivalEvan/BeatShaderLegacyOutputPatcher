using System;
using FieldKey = System.ValueTuple<string, string, int, int, int, int, int>;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>One exact native Material scalar whose positive-zero getter is a controlled-preview premise.</summary>
    /// <remarks>The compiled Int32 representation is retained. This records CPU ownership/layout evidence, never native integer marshaling or GPU bits.</remarks>
    public sealed class SourceControlPositiveZeroCondition
    {
        internal SourceControlPositiveZeroCondition(OriginalSpsSourceBuffer buffer, RuntimeBufferParameter field)
        { BufferName = buffer.Layout.SourceBufferName; BufferBytes = buffer.Layout.ByteSize; LayoutId = buffer.Layout.LayoutId;
            Name = field.Semantic; ByteOffset = field.ByteOffset; }
        /// <summary>Exact original native group name.</summary>
        public string BufferName { get; }
        /// <summary>Complete original group size in bytes.</summary>
        public int BufferBytes { get; }
        /// <summary>Complete source typed-layout identity.</summary>
        public string LayoutId { get; }
        /// <summary>Exact Float/Range property backing this original scalar Int32 guard.</summary>
        public string Name { get; }
        /// <summary>Original scalar byte offset.</summary>
        public int ByteOffset { get; }
    }

    /// <summary>Exact unchanged VS/PS source reads that are unreachable while the qualified native Material scalars stay positive zero.</summary>
    /// <remarks>Owned Material, Shader, property types, getters, overrides, camera and draw lifetimes require independent runtime validation.
    /// Original programs, resource declarations, report obligations and general admission remain unchanged.</remarks>
    public sealed class SourceControlConditionalInputProof
    {
        private readonly HashSet<FieldKey> fields;
        private readonly HashSet<(string Name, int Dimension)> textures;
        internal SourceControlConditionalInputProof(IEnumerable<SourceControlPositiveZeroCondition> conditions, IEnumerable<FieldKey> fields,
            IEnumerable<(string Name, int Dimension)> textures, bool worldTransformW, bool orthographicW)
        { Conditions = System.Array.AsReadOnly(conditions.ToArray()); this.fields = new HashSet<FieldKey>(fields);
            this.textures = new HashSet<(string, int)>(textures); WorldTransformParametersWOnly = worldTransformW; OrthographicParametersWOnly = orthographicW; }
        /// <summary>Every independently replayed native scalar premise; all must retain positive zero.</summary>
        public IReadOnlyList<SourceControlPositiveZeroCondition> Conditions { get; }
        /// <summary>True only when all selected original/generated reads of unity_WorldTransformParams omit xyz.</summary>
        public bool WorldTransformParametersWOnly { get; }
        /// <summary>True only when every selected original/generated unity_OrthoParams read omits xyz.</summary>
        public bool OrthographicParametersWOnly { get; }
        /// <summary>Checks the exact typed field against the complete-cohort conditional-read witness.</summary>
        public bool ContainsField(string buffer, string name, int offset, int components, int rows, int arraySize, int numericType)
            => fields.Contains(Key(buffer, name, offset, components, rows, arraySize, numericType));
        /// <summary>Checks an exact retained resource name and Unity dimension against the complete-cohort conditional-read witness.</summary>
        public bool ContainsTexture(string name, int dimension) => textures.Contains((name, dimension));
        private static FieldKey Key(string buffer, RuntimeBufferParameter field)
            => Key(buffer, field.Semantic, field.ByteOffset, field.ComponentCount, field.MatrixRows, field.ArrayCount, (int)field.NumericType);
        private static FieldKey Key(string buffer, string name, int offset, int components, int rows, int arraySize, int type)
            => (buffer, name, offset, components, rows, arraySize, type);

        internal static SourceControlConditionalInputProof Create(AssetsTools.NET.AssetTypeValueField pass,
            OriginalTessellationSourceData[] sources, byte[][] programs, int originalCount, IReadOnlyDictionary<string, int> properties)
        {
            Require(sources.Length != 0 && sources.All(source => source.Stage == 1 || source.Stage == 0),
                "Conditional source preview requires the complete exact VS/PS cohort");
            var names = Items(pass, "m_NameIndices").ToDictionary(value => Number(value, "second"), value => Text(value, "first"));
            string Name(long index) => names[index];
            var conditions = new List<SourceControlPositiveZeroCondition>(); var fields = new HashSet<FieldKey>();
            var textures = new HashSet<(string, int)>(); bool worldTransformSeen = false, worldTransformW = true, orthographicSeen = false, orthographicW = true;
            foreach (var source in sources)
            {
                int original = source.OriginalProgramIndex, added = source.SourceControl.CompatibilityProgramIndex;
                Require(original >= 0 && original < originalCount && added >= originalCount && added < programs.Length,
                    "Conditional source program identity differs from its retained prefix");
                var before = UnityProgram.Parse(programs[original]); var after = UnityProgram.Parse(programs[added]);
                Require(before.Dxbc.SequenceEqual(after.Dxbc), "Conditional preview requires unchanged original/generated stage instructions");
                var records = Items(Field(pass, source.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms");
                var record = records.Single(item => Number(item, "m_BlobIndex") == original
                    && OriginalPipelineSourceControlProfile.Hash(item.WriteToByteArray(false)) == source.SourceControl.OriginalRecordSha256);
                var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, source.Stage, source.StereoInstancing, false, false, before.Dxbc);
                var material = layout.Buffers.SingleOrDefault(buffer => buffer.Layout.SourceBufferName == "UnityPerMaterial");
                Require(material != null, "Conditional source preview requires its exact complete native Material group");
                bool Scalar(RuntimeBufferParameter field) => field.NumericType == UnityShaderNumericType.Int32 && field.ComponentCount == 1
                    && field.MatrixRows == 0 && field.ArrayCount == 0 && properties.TryGetValue(field.Semantic, out int type) && (type == 2 || type == 3);
                var guards = material.Layout.Members.Select(member => member.Parameter).Where(Scalar)
                    .Select(field => new DxbcPositiveZeroReadProof.Field(material.Register, field.ByteOffset, 1)).ToArray();
                var tuples = source.SourceControl.Tuples.Where(tuple => tuple.Programs.Any(program =>
                    program.Stage == source.Stage && program.OriginalProgramIndex == original
                    && program.RecordSha256 == source.SourceControl.OriginalRecordSha256)).ToArray();
                Require(tuples.Length != 0, "Conditional source occurrence has no independently replayed complete tuple");
                foreach (var tuple in tuples)
                {
                    Require(tuple.SourceViewportRoute == null && tuple.Programs.Count == 2 && tuple.Programs[0].Stage == 1 && tuple.Programs[1].Stage == 0,
                        "Conditional preview cannot supply source viewport routing or another stage topology");
                    var hidden = tuple.HiddenExits.Where(exit => exit.OriginalProgramIndex == original && exit.OriginalStage == source.Stage
                        && exit.RecordSha256 == source.SourceControl.OriginalRecordSha256).ToArray();
                    if (source.Stage == 1)
                    {
                        Require(hidden.Length == 1 && hidden[0].Reason == "PositiveWClipping" && hidden[0].Nonzero
                            && hidden[0].SourceBufferName == material.Layout.SourceBufferName && hidden[0].BufferBytes == material.Layout.ByteSize
                            && hidden[0].LayoutId == material.Layout.LayoutId,
                            "Conditional final-VS preview requires the independently replayed direct IF_NZ hidden exit");
                        var field = material.Layout.Members.Select(member => member.Parameter).Single(value => value.ByteOffset == hidden[0].ByteOffset);
                        Require(Scalar(field) && field.Semantic == hidden[0].SourceFieldName,
                            "Conditional hidden exit lacks its exact Float/Range native scalar property");
                        conditions.Add(new SourceControlPositiveZeroCondition(material, field));
                    }
                    else Require(hidden.Length == 0, "Conditional pixel preview cannot discharge a hidden pixel exit");
                }
                var targetFields = new List<DxbcPositiveZeroReadProof.Field>();
                foreach (var buffer in layout.Buffers)
                foreach (var member in buffer.Layout.Members)
                {
                    var field = member.Parameter;
                    bool unexposedMaterial = buffer == material && !properties.ContainsKey(field.Semantic)
                        && !(field.Semantic.EndsWith("_ST", StringComparison.Ordinal)
                            && properties.TryGetValue(field.Semantic.Substring(0, field.Semantic.Length - 3), out int type) && type == 4);
                    if (buffer.Layout.SourceBufferName == "UnityReflectionProbes" || unexposedMaterial)
                    {
                        Require(field.MatrixRows == 0 && field.ArrayCount == 0 && field.ComponentCount >= 1 && field.ComponentCount <= 4,
                            "Conditional native field requires one exact scalar/vector interval");
                        fields.Add(Key(buffer.Layout.SourceBufferName, field));
                        targetFields.Add(new DxbcPositiveZeroReadProof.Field(buffer.Register, field.ByteOffset, field.ComponentCount));
                    }
                    if (buffer.Layout.SourceBufferName == "UnityPerCamera" && field.Semantic == "unity_OrthoParams")
                    {
                        Require(buffer.Layout.ByteSize == 128 && field.ByteOffset == 112 && field.NumericType == UnityShaderNumericType.Float32
                            && field.ComponentCount == 4 && field.MatrixRows == 0 && field.ArrayCount == 0,
                            "Conditional orthographic mode requires the exact current-camera Float32x4 field");
                        orthographicSeen = true;
                        orthographicW &= DxbcPositiveZeroReadProof.ReadsOnlyW(before.Dxbc, layout.Plan, buffer.Register, field.ByteOffset);
                    }
                    if (buffer.Layout.SourceBufferName == "UnityPerDraw" && field.Semantic == "unity_WorldTransformParams")
                    {
                        Require(buffer.Layout.ByteSize == 176 && field.ByteOffset == 144 && field.NumericType == UnityShaderNumericType.Float32
                            && field.ComponentCount == 4 && field.MatrixRows == 0 && field.ArrayCount == 0,
                            "Conditional current determinant sign requires the exact native object field");
                        worldTransformSeen = true;
                        worldTransformW &= DxbcPositiveZeroReadProof.ReadsOnlyW(before.Dxbc, layout.Plan, buffer.Register, field.ByteOffset);
                    }
                }
                var cubes = layout.Textures.Where(texture => texture.UnityDimension == 4).ToArray();
                foreach (var cube in cubes) textures.Add((cube.BindingName, cube.UnityDimension));
                var condition = DxbcPositiveZeroReadProof.Read(before.Dxbc, layout.Plan, targetFields, cubes.Select(cube => cube.Register).ToArray(), guards);
                if (condition != null)
                {
                    Require(condition.Register == material.Register, "Conditional unread guard must retain the original Material owner");
                    var field = material.Layout.Members.Select(member => member.Parameter).Single(value => value.ByteOffset == condition.Offset);
                    Require(Scalar(field), "Conditional unread guard lacks its exact native scalar property");
                    conditions.Add(new SourceControlPositiveZeroCondition(material, field));
                }
            }
            Require(conditions.Count != 0 && worldTransformW && orthographicW, "Conditional preview lacks its direct zero predicate or w-only determinant proof");
            return new SourceControlConditionalInputProof(conditions.GroupBy(condition => condition.LayoutId + ":" + condition.Name + ":" + condition.ByteOffset)
                .Select(group => group.First()), fields, textures, worldTransformSeen && worldTransformW, orthographicSeen && orthographicW);
        }
    }
}
