using System;
using FieldKey = System.ValueTuple<string, string, int, int, int, int, int>;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Replayed directional additive consumers for a current realtime, unshadowed, no-proxy-volume light producer.</summary>
    /// <remarks>Original native words are not reconstructed. A live current renderer and actual additional Light set must independently
    /// establish the disabled-volume and unoccluded factor1 premises through submission. All original programs and ordinary admission remain unchanged.</remarks>
    public sealed class SourceControlDirectionalAdditiveProof
    {
        private readonly HashSet<FieldKey> unusedFields, volumes, selectors;
        private readonly HashSet<(string Name, int Dimension)> resources;
        private SourceControlDirectionalAdditiveProof(HashSet<FieldKey> unused, HashSet<FieldKey> volumes, HashSet<FieldKey> selectors, HashSet<(string, int)> resources)
        { unusedFields = unused; this.volumes = volumes; this.selectors = selectors; this.resources = resources; }
        /// <summary>Always false; current renderer/light ownership and physical delivery remain separate.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Checks an exact typed retained field proved unreachable when the live renderer has no selected proxy volume.</summary>
        public bool ContainsUnusedField(string buffer, string name, int offset, int components, int rows, int arraySize, int type)
            => unusedFields.Contains(Key(buffer, name, offset, components, rows, arraySize, type));
        /// <summary>Checks the exact Float32x4 enable field whose x lane is supplied as zero by the current no-proxy renderer premise.</summary>
        public bool SuppliesDisabledVolume(string buffer, string name, int offset, int components, int rows, int arraySize, int type)
            => volumes.Contains(Key(buffer, name, offset, components, rows, arraySize, type));
        /// <summary>Checks the sole DP4_SAT selector consumer of exact disabled-volume ones. Canonical(1,0,0,0) represents realtime unoccluded factor1, not source native words.</summary>
        public bool SuppliesUnoccludedSelector(string buffer, string name, int offset, int components, int rows, int arraySize, int type)
            => selectors.Contains(Key(buffer, name, offset, components, rows, arraySize, type));
        /// <summary>Checks a retained resource proved unreachable under the qualified disabled-proxy-volume branch.</summary>
        public bool ContainsUnusedTexture(string name, int dimension) => resources.Contains((name, dimension));
        private static FieldKey Key(string buffer, RuntimeBufferParameter field) => Key(buffer, field.Semantic, field.ByteOffset,
            field.ComponentCount, field.MatrixRows, field.ArrayCount, (int)field.NumericType);
        private static FieldKey Key(string buffer, string name, int offset, int components, int rows, int arraySize, int type)
            => (buffer, name, offset, components, rows, arraySize, type);
        internal static readonly string[] LightSelectors = { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" };

        internal static OriginalTessellationSourceData[] SelectSources(AssetTypeValueField pass, OriginalTessellationSourceData[] sources)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(tag => Text(tag, "second")).ToArray();
            Require(modes.Length == 1 && modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase),
                "Directional additive preview requires its explicit authored ForwardAdd pass");
            var names = Items(pass, "m_NameIndices").ToDictionary(value => Number(value, "second"), value => Text(value, "first"));
            var pixels = sources.Where(source => source.Stage == 0).Where(source =>
            {
                var record = Items(Field(pass, "progFragment"), "m_SubPrograms").Single(item => Number(item, "m_BlobIndex") == source.OriginalProgramIndex
                    && OriginalPipelineSourceControlProfile.Hash(item.WriteToByteArray(false)) == source.SourceControl.OriginalRecordSha256);
                var keys = RecordKeywords(record, names);
                return keys.Contains("DIRECTIONAL") && !LightSelectors.Where(key => key != "DIRECTIONAL").Any(keys.Contains)
                    && !keys.Any(key => key.StartsWith("SHADOWS_", StringComparison.Ordinal) || key == "LIGHTMAP_ON" || key == "DYNAMICLIGHTMAP_ON");
            }).ToArray();
            Require(pixels.Length != 0, "Directional additive preview has no exact no-cookie/no-shadow source cohort");
            var linked = new HashSet<int>(pixels.SelectMany(pixel => pixel.SourceControl.Tuples
                .Where(tuple => tuple.Programs.Any(program => program.Stage == 0 && program.OriginalProgramIndex == pixel.OriginalProgramIndex
                    && program.RecordSha256 == pixel.SourceControl.OriginalRecordSha256)).SelectMany(tuple => tuple.Programs.Select(program => program.OriginalProgramIndex))));
            var selected = sources.Where(source => source.Stage == 0 ? pixels.Contains(source) : linked.Contains(source.OriginalProgramIndex)).ToArray();
            Require(selected.Any(source => source.Stage == 1) && selected.All(source => source.Stage == 0 || source.Stage == 1 || source.Stage == 2),
                "Directional additive preview lacks its complete original camera-stage partners");
            return selected;
        }
        private static HashSet<string> RecordKeywords(AssetTypeValueField record, IReadOnlyDictionary<long, string> names)
            => new HashSet<string>(record.Children.Where(field => field.FieldName == "m_KeywordIndices" || field.FieldName == "m_GlobalKeywordIndices"
                || field.FieldName == "m_LocalKeywordIndices").SelectMany(field => Items(record, field.FieldName)).Select(index => names[index.AsLong]), StringComparer.Ordinal);

        private static void RequireNoNonPixelDischarges(OriginalSpiPipelineSourceLayout layout, ISet<FieldKey> unused,
            ISet<FieldKey> volumes, ISet<FieldKey> selectors, ISet<(string, int)> resources)
        {
            Require(layout.Buffers.All(buffer => buffer.Layout.Members.All(member =>
                !unused.Contains(Key(buffer.Layout.SourceBufferName, member.Parameter))
                && !volumes.Contains(Key(buffer.Layout.SourceBufferName, member.Parameter))
                && !selectors.Contains(Key(buffer.Layout.SourceBufferName, member.Parameter))))
                && layout.Textures.All(texture => !resources.Contains((texture.BindingName, texture.UnityDimension))),
                "Directional additive pixel-only discharge cannot qualify a matching non-pixel field or resource declaration");
        }

        internal static SourceControlDirectionalAdditiveProof Create(AssetTypeValueField pass, OriginalTessellationSourceData[] sources, byte[][] programs)
        {
            var unused = new HashSet<FieldKey>(); var volumes = new HashSet<FieldKey>();
            var selectors = new HashSet<FieldKey>(); var resources = new HashSet<(string, int)>();
            var names = Items(pass, "m_NameIndices").ToDictionary(value => Number(value, "second"), value => Text(value, "first"));
            foreach (var source in sources.Where(source => source.Stage == 0))
            {
                var record = Items(Field(pass, "progFragment"), "m_SubPrograms").Single(item => Number(item, "m_BlobIndex") == source.OriginalProgramIndex
                    && OriginalPipelineSourceControlProfile.Hash(item.WriteToByteArray(false)) == source.SourceControl.OriginalRecordSha256);
                var original = UnityProgram.Parse(programs[source.OriginalProgramIndex]).Dxbc;
                var generated = UnityProgram.Parse(programs[source.SourceControl.CompatibilityProgramIndex]).Dxbc;
                Require(original.SequenceEqual(generated), "Directional additive preview requires byte-identical retained/generated pixel instructions");
                var layout = OriginalSpiPipelineSourceLayout.Read(record, index => names[index], 0, source.StereoInstancing, false, false, original);
                var volume = layout.Buffers.SingleOrDefault(buffer => buffer.Layout.SourceBufferName == "UnityProbeVolume");
                var lighting = layout.Buffers.SingleOrDefault(buffer => buffer.Layout.SourceBufferName == "UnityLighting");
                Require(volume != null && volume.Layout.ByteSize == 112 && lighting != null,
                    "Directional additive requires the complete original proxy-volume and lighting layouts");
                var enabled = volume.Layout.Members.Select(member => member.Parameter).SingleOrDefault(field => field.Semantic == "unity_ProbeVolumeParams");
                var mask = lighting.Layout.Members.Select(member => member.Parameter).SingleOrDefault(field => field.Semantic == "unity_OcclusionMaskSelector");
                bool Vector(RuntimeBufferParameter field) => field != null && field.NumericType == UnityShaderNumericType.Float32
                    && field.ComponentCount == 4 && field.MatrixRows == 0 && field.ArrayCount == 0;
                Require(Vector(enabled) && enabled.ByteOffset == 0 && Vector(mask) && mask.ByteOffset % 16 == 0,
                    "Directional additive enable/occlusion fields differ from their exact Float32x4 layout");
                var texture = layout.Textures.SingleOrDefault(value => value.BindingName == "unity_ProbeVolumeSH");
                Require(texture != null && texture.UnityDimension == 3 && layout.Textures.All(value =>
                    value == texture || value.UnityDimension == 2 && !value.BindingName.StartsWith("_LightTexture", StringComparison.Ordinal)),
                    "Directional additive requires its no-cookie/no-attenuation resource cohort");
                DxbcDisabledProxyVolumeReadProof.Verify(original, layout.Plan, volume.Register, lighting.Register, mask.ByteOffset, texture.Register);
                volumes.Add(Key(volume.Layout.SourceBufferName, enabled)); selectors.Add(Key(lighting.Layout.SourceBufferName, mask));
                foreach (var field in volume.Layout.Members.Select(member => member.Parameter).Where(field => field != enabled))
                    unused.Add(Key(volume.Layout.SourceBufferName, field));
                resources.Add((texture.BindingName, texture.UnityDimension));
            }
            foreach (var source in sources.Where(source => source.Stage != 0))
            {
                string stage = source.Stage == 1 ? "progVertex" : "progGeometry";
                var record = Items(Field(pass, stage), "m_SubPrograms").Single(item => Number(item, "m_BlobIndex") == source.OriginalProgramIndex
                    && OriginalPipelineSourceControlProfile.Hash(item.WriteToByteArray(false)) == source.SourceControl.OriginalRecordSha256);
                var original = UnityProgram.Parse(programs[source.OriginalProgramIndex]).Dxbc;
                var layout = OriginalSpiPipelineSourceLayout.Read(record, index => names[index], source.Stage, source.StereoInstancing, false, false, original);
                RequireNoNonPixelDischarges(layout, unused, volumes, selectors, resources);
            }
            Require(volumes.Count != 0 && selectors.Count != 0 && resources.Count != 0, "Directional additive lacks its complete independently checked pixel consumers");
            return new SourceControlDirectionalAdditiveProof(unused, volumes, selectors, resources);
        }
    }
}
