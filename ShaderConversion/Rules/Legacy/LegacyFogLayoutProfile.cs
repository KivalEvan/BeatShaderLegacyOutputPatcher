using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Layout proof only: selected fog programs still require their original draw producer.
    internal static class LegacyFogLayoutProfile
    {
        internal static bool IsCandidate(AssetTypeValueField buffer, string version,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (version != "2018.1.6f1" || name(Number(buffer, "m_NameIndex")) != "UnityFog"
                || Number(buffer, "m_Size") != 32 || Items(buffer, "m_MatrixParams").Count != 0
                || Items(buffer, "m_StructParams").Count != 0) return false;
            var fields = Items(buffer, "m_VectorParams");
            if (fields.Count < 1 || fields.Count > 2
                || fields.Select(field => name(Number(field, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() != fields.Count) return false;
            return fields.All(field =>
            {
                string semantic = name(Number(field, "m_NameIndex"));
                int offset = semantic == "unity_FogColor" ? 0 : semantic == "unity_FogParams" ? 16 : -1;
                return offset >= 0 && Number(field, "m_Index") == offset && Number(field, "m_Dim") == 4
                    && Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0
                    && !properties.ContainsKey(semantic);
            });
        }

        internal static OriginalUnadmittedNativeBuffer Read(AssetTypeValueField buffer, string version,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(IsCandidate(buffer, version, name, properties), "Unqualified original fog declarations");
            return OriginalUnadmittedNativeBuffer.Read(buffer, name);
        }
    }
}
