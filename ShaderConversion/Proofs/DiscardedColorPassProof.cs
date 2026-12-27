using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The caller authenticates the whole producer report and original/added program table.
    // A successful proof applies to the complete stored pass, independent of Material selection.
    internal static class DiscardedColorPassProof
    {
        internal static bool KeepsStencil(AssetTypeValueField state)
        {
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (string operation in new[] { "pass", "fail", "zFail" })
                    if (!IsLiteralZero(Field(Field(state, face), operation))) return false;
            return true;
        }

        internal static bool Matches(AssetTypeValueField pass, IReadOnlyList<byte[]> programs)
        {
            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                || Field(pass, "m_HasInstancingVariant").AsBool || ShaderSerializationSchema.ProceduralInstancing(pass)
                || Text(pass, "m_UseName").Length != 0 || Text(pass, "m_TextureName").Length != 0
                || !IsLiteralZero(Field(Field(pass, "m_State"), "zWrite"))
                || !KeepsStencil(Field(pass, "m_State"))) return false;
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                if (pass.Children.Any(field => field.FieldName == stage) && Items(Field(pass, stage), "m_SubPrograms").Count != 0)
                    return false;
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            if (vertices.Count == 0 || fragments.Count == 0) return false;
            return Verify(vertices, DxbcDiscardedColorPass.HasReadOnlyTransformVertex)
                && Verify(fragments, DxbcDiscardedColorPass.IsUnconditionalDiscard);

            bool Verify(List<AssetTypeValueField> records, Func<byte[], bool> matches)
            {
                foreach (int index in records.Select(record => checked((int)Number(record, "m_BlobIndex"))).Distinct())
                    if (index < 0 || index >= programs.Count || !matches(UnityProgram.Parse(programs[index]).Dxbc))
                        return false;
                return true;
            }
        }

        private static bool IsLiteralZero(AssetTypeValueField state)
        {
            string name = Text(state, "name");
            return Field(state, "val").AsFloat == 0 && (name.Length == 0 || name == "<noninit>");
        }
    }
}
