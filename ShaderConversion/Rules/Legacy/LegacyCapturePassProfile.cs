using System;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class LegacyCapturePassProfile
    {
        internal static void RequireCapture(AssetTypeValueField pass, int entrySize)
        {
            string name = Text(pass, "m_TextureName");
            Require(Number(pass, "m_Type") == 2 && Text(pass, "m_UseName") == ""
                && name.Length <= 256 && name.IndexOf('\0') < 0,
                "Invalid original capture pass identity");
            Require(Number(pass, "m_ProgramMask") == 0
                && !Field(pass, "m_HasInstancingVariant").AsBool
                && !LegacyUnlitRule.HasProceduralInstancingVariant(pass),
                "Original capture contains executable or instanced program metadata");
            var stages = entrySize == 8
                ? new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                : new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };
            foreach (string stage in stages)
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0,
                    "GrabPass contains unexpected executable programs");
        }

        // The specialized displacement/BRDF plan applies only to its measured native
        // layout. Other captures retain their side effect and use independent draw proofs.
        internal static bool IsPackedContinuation(AssetTypeValueField pass, ShaderSerializationSchema schema,
            Func<long, string> name, AssetTypeValueField form)
        {
            if (!LegacyPackedCaptureProfile.SupportsSchema(schema)) return false;
            if (Number(pass, "m_ProgramMask") != 6 || Field(pass, "m_HasInstancingVariant").AsBool
                || LegacyUnlitRule.HasProceduralInstancingVariant(pass)
                || Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                    .Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))) return false;
            var properties = Items(Field(form, "m_PropInfo"), "m_Props");
            foreach (string semantic in new[] { "_MainTex", "_NormalTex" })
            {
                var matches = properties.Where(p => Text(p, "m_Name") == semantic).ToArray();
                if (matches.Length != 1 || Number(matches[0], "m_Type") != 4
                    || Number(Field(matches[0], "m_DefTexture"), "m_TexDim") != 2
                    || Number(matches[0], "m_Flags") != (semantic == "_NormalTex" ? 4 : 0)) return false;
            }
            int count = Items(Field(pass, "progVertex"), "m_SubPrograms").Count;
            if (count != 2 && count != 4) return false;
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Field(pass, stage), "m_SubPrograms");
                if (records.Count != count) return false;
                foreach (var record in records)
                {
                    var keywords = Items(record, schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices")
                        .Select(k => name(Number(k))).ToArray();
                    if (keywords.Any(k => k != "UNITY_SINGLE_PASS_STEREO" && (count != 4 || k != "_GLOW"))) return false;
                    var globals = Items(record, "m_ConstantBuffers").Where(g => name(Number(g, "m_NameIndex")) == "$Globals").ToArray();
                    if (globals.Length != 1 || Number(globals[0], "m_Size") != 176) return false;
                }
            }
            return true;
        }
    }
}
