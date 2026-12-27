using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact measured 2018.1.6, 2018.3.10 and 2019.4.28 Vertex layouts and token reads.
    // No native count domain is inferred: the signed range is an unfulfilled input precondition.
    internal sealed class LegacyVertexLightingProfile
    {
        internal const string CountSemantic = "unity_VertexLightParams";
        internal const string CountValue = "Original selected-light count in Int32 x at byte 96. Require the unchanged signed value in [-2147483648,8] for this draw; reject values above 8 before drawing. Negative and zero values retain zero loop iterations. Do not clamp, replace, cast to float or infer a default. Preserve unread y/z/w bits and all authored material fields/overrides in this mixed $Globals group.";
        internal SignedScalarInputRange CountRange { get; }
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }
        private readonly string family;
        internal string SourceVersion { get; }

        private LegacyVertexLightingProfile(int countSlot, string family, List<RuntimeBufferParameter> fields, int[] masks, string version)
        {
            CountRange = new SignedScalarInputRange(countSlot, 6, 0, int.MinValue, 8);
            this.family = family;
            SourceVersion = version;
            Buffer = new RuntimeBufferPlan("UnityLighting", "_ShaderConversion_LegacyVertexLighting" + (version == "2019.4.28f1" ? "2019" : version == "2018.1.6f1" ? "2018_1" : "") + "_" + family + "_768", 768,
                fields.AsReadOnly(), RuntimeBufferLifetime.Draw);
            ReadableMasks = System.Array.AsReadOnly(masks);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyVertexLightingRangeProducer", Buffer.BindingName,
                "UNFULFILLED conditional signed-input and original lighting producer obligation: Unity " + SourceVersion + " Vertex " + family
                + " family; $Globals register b" + CountRange.Register + ", row 6, component x, byte 96, one non-array Int32 vector of width 4. "
                + CountValue + " Before this renderer/camera/pass/draw, verify and retain the exact original selected-light family, ordering, count, colors, view-space positions, attenuation and spot directions for every reported array. "
                + "Bind those exact original Float32 bits only to the reported draw-lifetime lighting alias, not host UnityLighting or URP globals. Preserve original source color encoding, distance units and gamma/specular/attenuation arithmetic. "
                + "SPS-to-SPI retains the original shared lighting values with the existing eye-matrix relocation; do not infer per-eye arrays, URP light selection, zero entries, or one target camera's view-space values. "
                + "No producer, range validator, lightmap/shadow service, pass scheduling or native delivery is supplied. Reject runtime registration until every obligation is fulfilled.", subshader, pass);

        internal ShaderRuntimeRequirement OriginalBankRequirement(int original, int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyVertexLightingRangeProducer", "OriginalProgram" + original,
                "UNFULFILLED conditional signed-input and original lighting producer obligation for each original source eye: Unity " + SourceVersion + " Vertex " + family
                + " family; $Globals register b" + CountRange.Register + ", row 6, component x, byte 96, one non-array Int32 vector of width 4. "
                + CountValue + " Before this renderer/camera/pass/draw, verify and retain each eye's exact original selected-light family, ordering, count, colors, view-space positions, attenuation and spot directions for every reported array. "
                + "Retain every complete original group word in the separately reported source-eye banks, including padding, unread lanes and material overrides. The range applies to each unchanged original count before banking; no declaration, array length or generated eye address supplies that guarantee. "
                + "Preserve original color encoding, distance units and gamma/specular/attenuation arithmetic. No producer, range validator, light selection, default, clamping, source pass scheduling or native delivery is supplied. Reject runtime registration until every obligation is fulfilled.", subshader, pass);

        internal static LegacyVertexLightingProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name, bool countIsMaterial)
            => CreateCore(record, stage, stereo, version, pass, name, countIsMaterial, false, false);

        internal static LegacyVertexLightingProfile CreateWithSourceIfPresent(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name, bool countIsMaterial,
            ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(record, stage, stereo, version, pass, name, countIsMaterial,
                !LegacyVertexSourceShape.IsEstablishedVersion(version)
                    && LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage), false);

        internal static LegacyVertexLightingProfile CreateForOriginalBank(AssetTypeValueField record, int stage,
            string version, AssetTypeValueField pass, Func<long, string> name, bool countIsMaterial,
            ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(record, stage, false, version, pass, name, countIsMaterial, false,
                !LegacyVertexSourceShape.IsEstablishedVersion(version)
                    && LegacyVertexSourceShape.IsLocalSource(schema, envelopeVersion, record, stage));

        private static LegacyVertexLightingProfile CreateCore(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name, bool countIsMaterial, bool globalSourceShape, bool localSourceShape)
        {
            var buffers = Items(record, "m_ConstantBuffers");
            var counts = buffers.SelectMany(b => Items(b, "m_VectorParams").Where(p => name(Number(p, "m_NameIndex")) == CountSemantic)
                .Select(p => Tuple.Create(b, p))).ToArray();
            if (counts.Length == 0) return null;
            RequireValid(counts.Length == 1, "Duplicate vertex-light count field");
            bool localKeywordSource = version == "2019.4.28f1" || localSourceShape;
            Require((version == "2018.1.6f1" || version == "2018.3.10f1" || localKeywordSource || globalSourceShape) && stage == 1 && !countIsMaterial, "Vertex-light range requires the exact original non-material vertex field");
            if (version == "2018.1.6f1") Require(Number(record, "m_GpuProgramType") == 15 && Number(record, "m_ShaderHardwareTier") == 3
                && Number(counts[0].Item1, "m_Size") == 128, "Unqualified 2018.1 Vertex stage or material/count group");
            if (globalSourceShape) Require(Number(record, "m_GpuProgramType") == 15 && Number(record, "m_ShaderHardwareTier") == 3
                && (Number(counts[0].Item1, "m_Size") == 128 || Number(counts[0].Item1, "m_Size") == 144),
                "Unqualified global-schema Vertex stage or material/count group");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            Require(modes.Length == 1 && modes[0].Equals("Vertex", StringComparison.OrdinalIgnoreCase), "Vertex-light range requires the original Vertex pass");
            var keywords = Items(record, localKeywordSource ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            if (localKeywordSource) Require(Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_GpuProgramType") == 15
                && Number(record, "m_ShaderHardwareTier") == 3, "Unqualified 2019 Vertex stage or local selector");
            Require(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length
                && keywords.All(k => k == "POINT" || k == "SPOT" || k == "FOG_LINEAR" || k == "UNITY_SINGLE_PASS_STEREO")
                && !(keywords.Contains("POINT") && keywords.Contains("SPOT"))
                && keywords.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified vertex-light keyword family");
            var family = keywords.Contains("SPOT") ? "Spot" : keywords.Contains("POINT") ? "Point" : "Directional";
            var globals = counts[0].Item1; var count = counts[0].Item2;
            CheckBuffer(globals);
            if (localKeywordSource) Require(Number(globals, "m_Size") == 128, "Unqualified 2019 Vertex material/count group");
            Require(name(Number(globals, "m_NameIndex")) == "$Globals" && (Number(globals, "m_Size") == 128 || Number(globals, "m_Size") == 144)
                && Number(count, "m_Index") == 96 && Number(count, "m_Type") == 1 && Number(count, "m_Dim") == 4 && Number(count, "m_ArraySize") == 0,
                "Vertex-light count differs from the exact signed Int32 source layout");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(globals, "m_NameIndex")).ToArray();
            RequireValid(bindings.Length == 1 && Number(bindings[0], "m_Index") >= 0 && Number(bindings[0], "m_Index") < 15, "Invalid vertex-light count buffer binding");
            var lighting = buffers.Where(b => name(Number(b, "m_NameIndex")) == "UnityLighting").ToArray();
            RequireValid(lighting.Length == 1, "Vertex-light count requires exactly one matching UnityLighting group");
            CheckBuffer(lighting[0]);
            Require(Number(lighting[0], "m_Size") == 768, "Unqualified vertex-light UnityLighting byte size");
            var expected = new[] { "unity_LightColor", "unity_LightPosition", "unity_LightAtten", "unity_SpotDirection" };
            var fieldCount = family == "Spot" ? 4 : family == "Point" ? 3 : 2;
            var vectors = Items(lighting[0], "m_VectorParams");
            RequireValid(vectors.Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == vectors.Count,
                "Duplicate vertex-light array field");
            Require(vectors.Count == fieldCount, "Missing or extra vertex-light array field");
            var fields = new List<RuntimeBufferParameter>(); var masks = new int[48];
            for (int i = 0; i < fieldCount; i++)
            {
                var p = vectors.SingleOrDefault(v => name(Number(v, "m_NameIndex")) == expected[i]);
                Require(p != null && Number(p, "m_Index") == 112 + i * 128 && Number(p, "m_Type") == 0
                    && Number(p, "m_Dim") == 4 && Number(p, "m_ArraySize") == 8, "Vertex-light array differs from the exact Float32 source layout: " + expected[i]);
                fields.Add(new RuntimeBufferParameter(expected[i], 112 + i * 128, 4, arrayCount: 8));
                var mask = i == 0 || i == 3 || i == 1 && family == "Directional" ? 7 : i == 2 && family == "Point" ? 12 : 15;
                for (int element = 0; element < 8; element++) masks[7 + i * 8 + element] = mask;
            }
            return new LegacyVertexLightingProfile((int)Number(bindings[0], "m_Index"), family, fields, masks, version);
        }

        private static void CheckBuffer(AssetTypeValueField buffer)
        {
            var size = Number(buffer, "m_Size");
            RequireValid(size > 0 && size % 16 == 0, "Invalid vertex-light buffer layout");
            RequireLimit(size <= 65536, "Vertex-light buffer exceeds the constant-buffer byte limit");
            Require(Items(buffer, "m_MatrixParams").Count == 0 && Items(buffer, "m_StructParams").Count == 0, "Unqualified vertex-light matrix or structured field");
        }
    }
}
