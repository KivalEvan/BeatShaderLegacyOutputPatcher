using System;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal ShaderRuntimeRequirement[] NativeGlobalArrayRequirements = Array.Empty<ShaderRuntimeRequirement>();

        /// <summary>True when the selected native material group needs a consumer-verified external array producer.</summary>
        public bool RequiresNativeGlobalArrayProvider => NativeGlobalArrayRequirements.Length != 0;

        /// <summary>Tests for typed non-material arrays in a retained native material group; this supplies no producer or runtime admission.</summary>
        public static bool HasNativeGlobalArrayReport(ShaderConversionReport report)
            => report != null && report.RuntimeRequirements.Any(requirement => requirement.Kind == "NativeGlobalBuffer"
                && requirement.NativeBuffer?.SourceBufferName == "$Globals"
                && requirement.NativeBuffer.Members.Any(member => !member.IsMaterialProperty && member.Parameter.ArrayCount > 0));

        private static void ReadNativeGlobalArrays(PreviewMonoShaderContract contract, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager)
        {
            contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            var arrays = group?.Fields.Where(field => field.Count != 1 || field.ArraySize != 0).ToArray() ?? Array.Empty<Field>();
            if (arrays.Length == 0) return;
            var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Select(property => Get(property, "m_Name").AsString).ToArray();
            var requirements = contract.Report.RuntimeRequirements.Where(requirement => requirement.Kind == "NativeGlobalBuffer"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex
                && requirement.NativeBuffer?.SourceBufferName == "$Globals" && requirement.NativeBuffer.ByteSize == group.Bytes
                && arrays.Any(field => requirement.NativeBuffer.Members.Any(member => !member.IsMaterialProperty
                    && SameNativeField(member.Parameter, field)))).ToArray();
            foreach (var field in arrays)
                Require(field.Type == 0 && field.Rows == 0 && field.Components == 4 && field.ArraySize > 0
                    && field.Count == field.ArraySize && field.Offset % 16 == 0 && !properties.Contains(field.Name)
                    && requirements.Any(requirement => requirement.NativeBuffer.Members.Any(member => !member.IsMaterialProperty
                        && SameNativeField(member.Parameter, field))),
                    "Native external array requires an exact unexposed non-material Float32x4 report association: " + field.Name);
            contract.NativeGlobalArrayRequirements = requirements;
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material)
                .Select(info => new { info.PathId, Tree = manager.GetBaseField(assets, info) })
                .Where(owner => Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == contract.Report.ShaderPathId).ToArray();
            Require(owners.Length != 0, "Native external arrays require stored local Material owners.");
            foreach (var owner in owners)
            {
                var saved = Get(owner.Tree, "m_SavedProperties");
                foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    Require(!Items(saved, bank).Any(entry => arrays.Any(field => field.Name == Get(entry, "first").AsString)),
                        "A native external array has a stored authored Material value.");
            }
            contract.StoredMaterialOwners = owners.Select(owner => owner.PathId).ToArray();
        }

        private static bool IsNativeGlobalArrayField(PreviewMonoShaderContract contract, Field field)
            => field.Type == 0 && field.Rows == 0 && field.Components == 4 && field.ArraySize > 0
                && field.Count == field.ArraySize && field.Offset % 16 == 0
                && contract.NativeGlobalArrayRequirements.Any(requirement => requirement.NativeBuffer.Members
                    .Any(member => !member.IsMaterialProperty && SameNativeField(member.Parameter, field)));

        internal bool CanSupportNativeGlobalArrayProvider(INativeShaderResources provider, out string reason)
        {
            reason = null;
            if (!RequiresNativeGlobalArrayProvider) return true;
            if (!IsNativeTypedGlobals(this)) { reason = "Native external arrays require the exact retained typed material group."; return false; }
            if (provider == null) { reason = "Native external arrays require a consumer-owned native resource provider."; return false; }
            foreach (var requirement in NativeGlobalArrayRequirements)
                if (!provider.CanSupport(requirement, out reason)) return false;
            return true;
        }

        internal static int NativeMaterialFieldBytes(Field field) => field.ArraySize > 0 ? checked(field.ArraySize * 16) : field.Components * 4;
    }
}
