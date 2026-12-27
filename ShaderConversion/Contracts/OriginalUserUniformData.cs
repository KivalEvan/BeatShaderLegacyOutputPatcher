using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Exact original unexposed Float32 user-uniform field. It supplies no value or native execution proof.</summary>
    public sealed class OriginalUserUniformData
    {
        internal OriginalUserUniformData(string name, int slot, int groupBytes, RuntimeBufferParameter field,
            string groupMetadataHash, string propertyMetadataHash)
        {
            BindingName = name; Register = slot; GroupByteSize = groupBytes; Parameter = field;
            GroupMetadataSha256 = groupMetadataHash; PropertyMetadataSha256 = propertyMetadataHash;
        }

        /// <summary>Original unexposed user field name.</summary>
        public string BindingName { get; }
        /// <summary>Unchanged source group name.</summary>
        public string SourceBufferName => "$Globals";
        /// <summary>Original stage constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Complete original group extent in bytes.</summary>
        public int GroupByteSize { get; }
        /// <summary>Exact original field address, type and width.</summary>
        public RuntimeBufferParameter Parameter { get; }
        /// <summary>Hash of the complete original constant-buffer metadata.</summary>
        public string GroupMetadataSha256 { get; }
        /// <summary>Hash of the unchanged complete original property vector.</summary>
        public string PropertyMetadataSha256 { get; }

        // Source eligibility does not qualify actual native uniform resolution.
        /// <summary>False until an independent native resolution service qualifies this descriptor.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    internal static class OriginalUserUniformProfile
    {
        internal const string RequirementKind = "OriginalNativeUserUniformResolution";

        internal static bool IsCandidateName(string name, bool material,
            Func<string, bool> engineOwned)
        {
            if (engineOwned == null) throw new ArgumentNullException(nameof(engineOwned));
            return !material && !string.IsNullOrEmpty(name)
                && !name.StartsWith("_", StringComparison.Ordinal)
                && !name.StartsWith("unity_", StringComparison.Ordinal)
                && !name.StartsWith("Unity", StringComparison.Ordinal)
                && !name.StartsWith("glstate_", StringComparison.Ordinal)
                && !name.EndsWith("_TexelSize", StringComparison.Ordinal)
                && !NativeBindingRequirements.HasGameValue(name) && !engineOwned(name);
        }

        // The caller owns the complete engine-semantic catalog and existing property/ST classifier.
        // The surrounding structural plan still validates every other member, overlap and DXBC read.
        internal static OriginalUserUniformData Read(AssetTypeValueField record, AssetTypeValueField group,
            AssetTypeValueField parameter, AssetTypeValueField originalPropertyArray,
            Func<long, string> name, bool material, Func<string, bool> engineOwned)
        {
            string semantic = name(Number(parameter, "m_NameIndex"));
            Require(IsCandidateName(semantic, material, engineOwned), "Not an original user-uniform candidate");
            Require(name(Number(group, "m_NameIndex")) == "$Globals", "User uniforms retain only the original $Globals group");
            int bytes = checked((int)Number(group, "m_Size"));
            int offset = checked((int)Number(parameter, "m_Index"));
            int width = checked((int)Number(parameter, "m_Dim"));
            RequireValid(bytes > 0 && bytes % 16 == 0 && bytes <= 65536 && offset >= 0 && offset % 4 == 0
                && width >= 1 && width <= 4 && offset % 16 + width * 4 <= 16 && (long)offset + width * 4 <= bytes,
                "Invalid original native user-uniform extent");
            Require(Number(parameter, "m_Type") == 0 && Number(parameter, "m_ArraySize") == 0,
                "Original user-uniform resolution currently requires scalar/vector Float32 words");
            RequireValid(Items(group, "m_VectorParams").Count(field => Number(field, "m_NameIndex")
                == Number(parameter, "m_NameIndex")) == 1, "Missing or duplicate original user-uniform field");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Number(binding, "m_NameIndex")
                == Number(group, "m_NameIndex")).ToArray();
            RequireValid(bindings.Length == 1 && Number(bindings[0], "m_Index") >= 0 && Number(bindings[0], "m_Index") < 15,
                "Missing or invalid original user-uniform binding");
            return new OriginalUserUniformData(semantic, (int)Number(bindings[0], "m_Index"), bytes,
                new RuntimeBufferParameter(semantic, offset, width), Hash(group.WriteToByteArray(false)),
                Hash(originalPropertyArray.WriteToByteArray(false)));
        }

        internal static ShaderRuntimeRequirement Requirement(OriginalUserUniformData uniform,
            RuntimeNativeBufferPlan completeGroup, int subshader, int pass)
        {
            Require(completeGroup != null && completeGroup.SourceBufferName == "$Globals"
                && completeGroup.ByteSize == uniform.GroupByteSize && completeGroup.Members.Count(member =>
                    !member.IsMaterialProperty && member.Parameter.Semantic == uniform.BindingName
                    && member.Parameter.ByteOffset == uniform.Parameter.ByteOffset
                    && member.Parameter.ComponentCount == uniform.Parameter.ComponentCount
                    && member.Parameter.NumericType == uniform.Parameter.NumericType
                    && member.Parameter.ArrayCount == 0 && member.Parameter.MatrixRows == 0) == 1,
                "User-uniform requirement lost its complete original native group association");
            // Integration adds the typed UserUniform property on ShaderRuntimeRequirement.
            return new ShaderRuntimeRequirement(RequirementKind, uniform.BindingName,
                "Retain Unity native resolution for the original unexposed Float32 user uniform in this unchanged $Globals field. "
                + "Preserve complete group metadata, source register, property tree, authored Material data, renderer property blocks "
                + "and global precedence. Never expose a new Material property, populate the group, inject a numeric value, invent "
                + "a default, relocate this field or overwrite a user constant-buffer binding. Native input binding and selector "
                + "ownership still require separate qualified runtime proof; no original producer or value is inferred.",
                subshader, pass, nativeBuffer: completeGroup) { UserUniform = uniform };
        }

        private static string Hash(byte[] bytes)
        {
            using (var hash = SHA256.Create())
                return string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        }
    }
}
