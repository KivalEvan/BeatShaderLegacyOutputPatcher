using System;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalStoredPassPrograms
    {
        private static readonly string[] Stages = { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };

        internal static bool IsOrdinaryEmpty(AssetTypeValueField pass, int entrySize)
            => Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Stages.Take(entrySize == 8 ? 5 : 6).All(stage => Items(Field(pass, stage), "m_SubPrograms").Count == 0);

        internal static OriginalEmptyPassData Describe(AssetTypeValueField pass)
        {
            string hash;
            using (var sha = SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(pass.WriteToByteArray(false))).Replace("-", "").ToLowerInvariant();
            return new OriginalEmptyPassData(Number(pass, "m_ProgramMask"), hash);
        }

        internal static ShaderRuntimeRequirement Requirement(AssetTypeValueField pass, int subshader, int passIndex)
            => new ShaderRuntimeRequirement("UnadmittedOriginalEmptyPass", Text(Field(pass, "m_State"), "m_Name"),
                "UNFULFILLED original programless pass selection, ordering, native execution, render state and scheduling. "
                + "Every stored stage/backend record is absent. Preserve the entire serialized pass byte-for-byte, including its program mask, "
                + "capability flags, selectors and depth/color state. No executable is recovered, reconstructed or converted for this pass. "
                + "Absence does not establish discard, no-op, fixed-function behavior or permission to omit the pass. "
                + "Qualify original-versus-target native selection and execution semantics before runtime admission.", subshader, passIndex)
            { OriginalEmptyPass = Describe(pass) };
    }
}
