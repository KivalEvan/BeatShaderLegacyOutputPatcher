using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal IReadOnlyDictionary<string, TextureInput> MaterialTextureDefaults;

        /// <summary>True when an ordinary consumed generated texel-size field has an exact declared Texture2D default and stored-null Material owners.</summary>
        /// <remarks>Associate exact owning-object getters before using a null default. Assigned Texture2D inputs retain their existing provider;
        /// this metadata certificate supplies no pixels, dimensions, vector words or renderer/property-block ownership.</remarks>
        public bool RequiresNativeTextureTexelSizeDefaultOwners => MaterialPassSelection == null && !RequiresSingleViewDiagnostic
            && MaterialTextureDefaults != null && MaterialTextureDefaults.Count != 0;

        private static void ReadNativeTextureTexelSizeDefaults(PreviewMonoShaderContract contract, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager)
        {
            if (contract.RequiresSingleViewDiagnostic || contract.NativeSpriteFeatures
                || tree["m_NonModifiableTextures"].IsDummy || Items(tree, "m_NonModifiableTextures").Count != 0) return;
            var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            var implicitFields = contract.Buffers.SelectMany(buffer => buffer.Fields)
                .Where(field => !field.UnreadByProgram && !field.UnconsumedVarying
                    && field.Name.Length > 10 && field.Name.EndsWith("_TexelSize", StringComparison.Ordinal)
                    && !properties.Any(property => Get(property, "m_Name").AsString == field.Name))
                .GroupBy(field => field.Name, StringComparer.Ordinal)
                .Where(group => group.All(field => field.Type == 0 && field.Rows == 0 && field.Components == 4
                    && field.Count == 1 && field.ArraySize == 0))
                .Select(group => group.Key.Substring(0, group.Key.Length - 10)).ToArray();
            var defaults = ReadMaterialTextureDefaults(tree, new[] { contract });
            var candidates = contract.Textures.Where(input => implicitFields.Contains(input.Name)
                && input.Dimension == 2 && defaults.TryGetValue(input.Name, out var declaration)
                && declaration.SerializedPropertyType == 4 && declaration.SerializedDefaultDimension == 2
                && declaration.SerializedDefaultName != null).ToArray();
            if (candidates.Length == 0) return;
            ReadStoredNullTextureOwners(contract, tree, assets, manager);
            var qualified = new Dictionary<string, TextureInput>(StringComparer.Ordinal);
            foreach (var input in candidates.Where(input => input.StoredNullMaterialOwnerCandidates?.Length > 0))
            {
                var declaration = defaults[input.Name];
                input.SerializedPropertyType = declaration.SerializedPropertyType;
                input.SerializedDefaultDimension = declaration.SerializedDefaultDimension;
                input.SerializedDefaultName = declaration.SerializedDefaultName;
                qualified.Add(input.Name, input);
            }
            if (qualified.Count != 0) contract.MaterialTextureDefaults = qualified;
        }

        private static IReadOnlyDictionary<string, TextureInput> ReadMaterialTextureDefaults(AssetTypeValueField tree, IEnumerable<PreviewMonoShaderContract> contracts,
            bool includeConsumedTextures = false)
        {
            var result = new Dictionary<string, TextureInput>(StringComparer.Ordinal);
            var needed = new HashSet<string>(contracts.SelectMany(contract => contract.Buffers).SelectMany(buffer => buffer.Fields)
                .Where(field => field.Name.EndsWith("_TexelSize", StringComparison.Ordinal))
                .Select(field => field.Name.Substring(0, field.Name.Length - 10)), StringComparer.Ordinal);
            if (includeConsumedTextures) needed.UnionWith(contracts.SelectMany(contract => contract.Textures).Select(input => input.Name));
            // An immutable texture binding can supersede the declared default token.
            if (needed.Count == 0 || !HasNoNonModifiableTextures(tree)) return result;
            var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Where(property => (includeConsumedTextures || Number(property, "m_Type") == 4) && needed.Contains(Get(property, "m_Name").AsString))
                .GroupBy(property => Get(property, "m_Name").AsString, StringComparer.Ordinal);
            foreach (var property in properties.Where(group => group.Count() == 1).Select(group => group.Single()).Where(property => Number(property, "m_Type") == 4))
            {
                var texture = Get(property, "m_DefTexture");
                string name = Get(property, "m_Name").AsString;
                result.Add(name, new TextureInput { Name = name, Dimension = Number(texture, "m_TexDim"),
                    SerializedPropertyType = 4, SerializedDefaultDimension = Number(texture, "m_TexDim"),
                    SerializedDefaultName = Get(texture, "m_DefaultName").AsString });
            }
            return result;
        }
    }
}
