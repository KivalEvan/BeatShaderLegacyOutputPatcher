using System;
using System.Collections.Generic;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The two named vectors can move independently. Never expose the undeclared row.
    internal static class LegacyFogLayoutProfile
    {
        internal static int[] Readable(AssetTypeValueField buffer, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            if (name(Number(buffer, "m_NameIndex")) != "UnityFog" || Number(buffer, "m_Size") != 32
                || Items(buffer, "m_MatrixParams").Count != 0 || ShaderSerializationSchema.ConstantBufferStructures(buffer).Count != 0)
                return null;
            var fields = Items(buffer, "m_VectorParams");
            if (fields.Count < 1 || fields.Count > 2) return null;
            var masks = new int[2];
            foreach (var field in fields)
            {
                string semantic = name(Number(field, "m_NameIndex"));
                int row = semantic == "unity_FogColor" ? 0 : semantic == "unity_FogParams" ? 1 : -1;
                if (row < 0 || masks[row] != 0 || Number(field, "m_Index") != row * 16 || Number(field, "m_Dim") != 4
                    || Number(field, "m_Type") != 0 || Number(field, "m_ArraySize") != 0 || properties.ContainsKey(semantic))
                    return null;
                masks[row] = 15;
            }
            return masks;
        }
    }
}
