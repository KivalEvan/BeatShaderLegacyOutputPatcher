using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Eligibility for the existing exact global-keyword layout checks, not native lighting admission.
    internal static class LegacyVertexSourceShape
    {
        internal static bool IsEstablishedVersion(string version)
            => version == "2018.1.6f1" || version == "2018.3.10f1" || version == "2019.4.28f1";

        internal static bool IsLocalSource(ShaderSerializationSchema schema, int envelopeVersion,
            AssetTypeValueField record, int stage)
            => schema != null && schema.EntrySize == 12 && !schema.IsPlayer && schema.HasLocalKeywordArrays
                && schema.HasProceduralFlag && schema.SupportsEnvelope(envelopeVersion)
                && stage == 1 && Number(record, "m_GpuProgramType") == 15
                && Number(record, "m_ShaderHardwareTier") == 3
                && record["m_KeywordIndices"].IsDummy && !record["m_GlobalKeywordIndices"].IsDummy
                && !record["m_LocalKeywordIndices"].IsDummy;

        internal static bool IsGlobalSource(ShaderSerializationSchema schema, int envelopeVersion,
            AssetTypeValueField record, int stage)
            => schema != null && schema.EntrySize == 8 && !schema.IsPlayer && !schema.HasLocalKeywordArrays
                && schema.HasProceduralFlag && envelopeVersion == 201802150 && schema.SupportsEnvelope(envelopeVersion)
                && (stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3
                && !record["m_KeywordIndices"].IsDummy && record["m_GlobalKeywordIndices"].IsDummy
                && record["m_LocalKeywordIndices"].IsDummy;
    }
}
