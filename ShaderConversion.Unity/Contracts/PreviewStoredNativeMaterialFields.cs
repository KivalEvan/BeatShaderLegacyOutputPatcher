using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // Storage ownership qualifies retaining the complete native group, never a reconstructed value.
    internal sealed class PreviewStoredNativeMaterialFields
    {
        internal readonly long Owner;
        internal readonly string[] Names;
        internal PreviewStoredNativeMaterialFields(long owner, IEnumerable<string> names)
        { Owner = owner; Names = names.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray(); }
    }

    internal sealed class PreviewStoredNativeMaterialOwner
    {
        private readonly Material original;
        private readonly Shader shader;
        private readonly Func<long, UnityEngine.Object> getMaterial;
        internal readonly PreviewStoredNativeMaterialFields Fields;
        internal PreviewStoredNativeMaterialOwner(Material original, Shader shader, Func<long, UnityEngine.Object> getMaterial,
            PreviewStoredNativeMaterialFields fields)
        { this.original = original; this.shader = shader; this.getMaterial = getMaterial; Fields = fields; Validate(); }
        internal Material Original => original;
        internal void Validate()
        {
            if (!original || !shader || original.shader != shader || getMaterial(Fields.Owner) != original)
                throw new System.IO.InvalidDataException("Stored native material-field ownership changed after exact source association.");
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewStoredNativeMaterialOwner StoredNativeMaterialOwner;

        internal static PreviewStoredNativeMaterialFields ReadStoredNativeMaterialFields(byte[] bytes,
            ShaderConversionReport report, long ownerPathId, PreviewMonoShaderContract[] selected)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var ownerInfo = assets.file.GetAssetsOfType(AssetsTools.NET.Extra.AssetClassID.Material)
                    .SingleOrDefault(info => info.PathId == ownerPathId);
                Require(ownerInfo != null, "Stored native material-field proof has no exact local Material owner.");
                var owner = manager.GetBaseField(assets, ownerInfo);
                Require(Number(Get(owner, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId,
                    "Stored native material-field owner belongs to another Shader.");
                return ReadStoredNativeMaterialFields(tree, owner, ownerPathId, selected);
            });

        private static PreviewStoredNativeMaterialFields ReadStoredNativeMaterialFields(AssetTypeValueField tree,
            AssetTypeValueField owner, long ownerPathId, PreviewMonoShaderContract[] selected)
        {
            var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
            var saved = Get(owner, "m_SavedProperties");
            var entries = new Dictionary<string, List<Tuple<string, AssetTypeValueField>>>(StringComparer.Ordinal);
            foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }
                .Where(name => saved.Children.Any(child => child.FieldName == name)))
            foreach (var entry in Items(saved, bank))
            {
                string name = Get(entry, "first").AsString;
                if (!entries.TryGetValue(name, out var banks)) entries.Add(name, banks = new List<Tuple<string, AssetTypeValueField>>());
                banks.Add(Tuple.Create(bank, Get(entry, "second")));
            }
            var fields = selected.SelectMany(contract => contract.Buffers.Where(buffer => buffer.Name == "$Globals")
                .SelectMany(buffer => buffer.Fields)).Where(field => !field.UnreadByProgram && !field.UnconsumedVarying
                    && !properties.ContainsKey(field.Name) && entries.ContainsKey(field.Name)).ToArray();
            foreach (var field in fields)
            {
                var banks = entries[field.Name];
                Require(banks.Count == 1 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0,
                    "Stored native material field has ambiguous storage or a matrix/array shape: " + field.Name);
                string bank = banks[0].Item1;
                var value = banks[0].Item2;
                bool scalar = field.Type == 0 && field.Components == 1 && bank == "m_Floats"
                    && value.TemplateField.ValueType == AssetValueType.Float && value.Children.Count == 0;
                bool vector = field.Type == 0 && field.Components >= 1 && field.Components <= 4 && bank == "m_Colors"
                    && value.Children.Select(child => child.FieldName).SequenceEqual(new[] { "r", "g", "b", "a" })
                    && value.Children.All(child => child.TemplateField.ValueType == AssetValueType.Float && child.Children.Count == 0);
                bool integer = field.Type == 1 && field.Components == 1 && bank == "m_Ints"
                    && value.TemplateField.ValueType == AssetValueType.Int32 && value.Children.Count == 0;
                Require(scalar || vector || integer, "Stored native material field has incompatible authored storage: " + field.Name);
            }
            return fields.Length == 0 ? null : new PreviewStoredNativeMaterialFields(ownerPathId, fields.Select(field => field.Name));
        }

        internal PreviewMonoShaderContract WithStoredNativeMaterialFieldOwner(Shader shader, Material original,
            Func<long, UnityEngine.Object> getMaterial, PreviewStoredNativeMaterialFields fields)
        {
            var owner = new PreviewStoredNativeMaterialOwner(original, shader, getMaterial, fields);
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = fields.Owner };
            copy.StoredNativeMaterialOwner = owner;
            return copy;
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        /// <summary>Tries retaining the complete native material group for a selected saved uniform omitted from the Shader Properties list.</summary>
        /// <param name="current">This family's unchanged selected pass set for the exact borrowed source Material.</param>
        /// <param name="storedOwnerPathId">Exact local Material PathID established by source-prefab traversal in the report member.</param>
        /// <param name="getStoredMaterial">Owning-object getter for that member; names and same-Shader identity are insufficient.</param>
        /// <param name="retained">A separate native static-renderer pass set on success; null when no selected field has saved unexposed ownership.</param>
        /// <param name="colorCopy">Existing checked _Color-only witness when current.Source is its copy; otherwise null.</param>
        /// <returns>True only after exact stored-bank ownership and every existing full-group/selector/native-matrix metadata check pass.</returns>
        /// <exception cref="ArgumentNullException">A pass set or getter is absent.</exception>
        /// <exception cref="System.IO.InvalidDataException">Pass, storage, Shader or exact native owner identity disagrees.</exception>
        /// <exception cref="NotSupportedException">The complete family requires another native provider or renderer profile.</exception>
        /// <remarks>Call on Unity's main thread outside rendering. Rendering still requires complete controlled static slots.
        /// Keep content, source, getter and any tint witness alive through release. No saved value is read into a native property or private buffer;
        /// native material/global/property-block precedence remains engine-owned. Complete native group bits and target delivery require runtime verification.</remarks>
        public bool TryResolveNativeStoredMaterialFields(PreviewMaterialPassSet current, long storedOwnerPathId,
            Func<long, UnityEngine.Object> getStoredMaterial, out PreviewMaterialPassSet retained, PreviewMaterialColorCopy colorCopy = null)
        {
            if (current == null || getStoredMaterial == null) throw new ArgumentNullException();
            retained = null;
            if (current.Contracts.Length != passes.Length
                || !current.Contracts.Select(contract => contract.Capture?.SourceOrdinaryPass ?? contract.PassIndex).SequenceEqual(passes)
                || current.Contracts.Any(contract => contract.Capture != null && contract.PassIndex != contract.Capture.DerivativeOrdinaryPass)
                || current.Contracts.Any(contract => !ReferenceEquals(contract.Report, Report)))
                throw new System.IO.InvalidDataException("Stored native material-field selection belongs to another exact family.");
            if (original2021Features || nativeSpriteFeatures || singlePassNativeInputs || associatedCameraMaterialOwners != null
                || nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.None
                || current.Contracts.Any(contract => contract.NativeRendererPropertyBlocks || contract.NativeMaterialGlobalsDiagnostic)) return false;
            foreach (var contract in current.Contracts) contract.MaterialPassSelection.Validate(current.Source);
            var fields = PreviewMonoShaderContract.ReadStoredNativeMaterialFields(artifact.Bytes, Report, storedOwnerPathId, current.Contracts);
            if (fields == null) return false;
            colorCopy?.Validate();
            var original = colorCopy?.Original ?? current.Source;
            if (!original || original.shader != current.Source.shader
                || colorCopy != null && colorCopy.Material != current.Source || getStoredMaterial(storedOwnerPathId) != original)
                throw new System.IO.InvalidDataException("Stored native material-field proof has no exact unchanged native Material owner.");
            var nativeFamily = WithNativeRendererPropertyBlocks();
            retained = nativeFamily.Resolve(current.Source, getStoredMaterial, colorCopy, storedOwnerPathId,
                storedNativeMaterialFields: fields);
            return true;
        }
    }
}
