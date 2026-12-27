using System;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Whole-source banks reuse the measured native controls, without a baking or camera alias.
    internal static class OriginalMonoSourceMetaControls
    {
        internal static RuntimeNativeBufferPlan ReadIfPresent(AssetTypeValueField record, AssetTypeValueField group,
            AssetTypeValueField pass, int stage, ShaderSerializationSchema schema, Func<long, string> name, byte[] dxbc)
        {
            if (!Items(group, "m_VectorParams").Any(field => Number(field, "m_Type") == 2)) return null;
            var roles = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(schema != null && !schema.IsPlayer && (schema.EntrySize == 8 || schema.EntrySize == 12)
                && roles.Length == 1 && Text(roles[0], "second").Equals("Meta", StringComparison.OrdinalIgnoreCase),
                "Original MONO banks require a recognized non-player source schema and unique Meta Bool32 role");
            LegacyMetaPassProfile.ValidateControlBounds(record, name);
            long type = Number(record, "m_GpuProgramType");
            bool sm4 = type == (stage == 1 ? 15 : 17), sm5 = type == (stage == 1 ? 16 : 18);
            Require((stage == 1 || stage == 0) && (sm4 || sm5) && Number(record, "m_ShaderHardwareTier") == 3,
                "Original MONO Meta controls require the measured source model/tier");
            var controlGroups = Items(record, "m_ConstantBuffers").Where(value => Items(value, "m_VectorParams")
                .Any(field => Number(field, "m_Type") == 2)).ToArray();
            Require(controlGroups.Length == 1 && ReferenceEquals(controlGroups[0], group)
                && name(Number(group, "m_NameIndex")) == "UnityMetaPass", "Original MONO Bool32 needs the unique source Meta group");
            var fields = Items(group, "m_VectorParams");
            string semantic = stage == 1 ? "unity_MetaVertexControl" : "unity_MetaFragmentControl";
            int offset = stage == 1 ? 0 : 16;
            Require(Number(group, "m_Size") == 48 && fields.Count == 1 && Items(group, "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0 && name(Number(fields[0], "m_NameIndex")) == semantic
                && Number(fields[0], "m_Index") == offset && Number(fields[0], "m_ArraySize") == 0
                && Number(fields[0], "m_Dim") == 4 && Number(fields[0], "m_Type") == 2,
                "Original MONO Meta controls differ from the measured source layout");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
            RequireValid(bindings.Length == 1, "Missing or duplicate original MONO Meta control binding");
            int slot = checked((int)Number(bindings[0], "m_Index"));
            var proof = DxbcMetaControlProof.ValidateSourceModel(dxbc, stage, slot, stage == 1 ? 0 : 1, sm5 ? 0x50u : 0x40u);
            RequireProgram(proof.RejectionKind, "Original MONO Meta controls: " + string.Join("; ", proof.Diagnostics));
            return new RuntimeNativeBufferPlan("UnityMetaPass", 48,
                new[] { new RuntimeNativeBufferMember(new RuntimeBufferParameter(semantic, offset, 4, numericType: UnityShaderNumericType.Bool32), false,
                    "UNFULFILLED exact original Meta Bool32 words, including unread z/w and group padding. Original ordered direct MOVC xxxx/yyyy conditions remain unchanged: zero is false and any set bit true. Preserve raw words without normalization, numeric conversion, inferred baking defaults or main-camera substitution.") });
        }
    }
}
