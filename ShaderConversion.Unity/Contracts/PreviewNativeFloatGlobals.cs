using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal IReadOnlyDictionary<string, int> NativeFloatPropertyTypes;
        internal string[] NativeFloatExternalValues;

        /// <summary>True when the report declares unexposed values in a preserved native material group.</summary>
        public static bool HasNativeFloatGlobalReport(ShaderConversionReport report) => report != null
            && report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalGlobalValue")
            && report.RuntimeRequirements.Any(requirement => requirement.Kind == "NativeGlobalBuffer"
                && requirement.NativeBuffer?.SourceBufferName == "$Globals");

        /// <summary>Reads an FPFC static-mesh contract that retains Unity's complete native Float32 material group.</summary>
        /// <param name="bytes">Converted artifact with embedded Shader and local Material type trees.</param>
        /// <param name="report">Exact converted report declaring the unexposed global values.</param>
        /// <returns>A single-view contract whose native $Globals group is never replaced or populated by the preview.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Report, layout, properties or local ownership disagree.</exception>
        /// <exception cref="NotSupportedException">The artifact requires an unsupported pass or input service.</exception>
        /// <remarks>Current Unity material/global resolution is retained. Original producers, words and GPU delivery remain unqualified.</remarks>
        public static PreviewMonoShaderContract ReadNativeFloatGlobalsDiagnostic(byte[] bytes, ShaderConversionReport report)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            Require(HasNativeFloatGlobalReport(report), "No declared native external-value group.");
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree),
                    nativeMaterialGroup: NativeMaterialGroup.FloatGlobals);
                contract.NativeMaterialGlobals = NativeMaterialGroup.FloatGlobals;
                Require(contract.PrimaryPassCount == 1 && contract.HasNonInstancedViewer,
                    "Native float globals require one non-instanced viewer pass.");
                var properties = Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                contract.NativeFloatPropertyTypes = properties.ToDictionary(property => Get(property, "m_Name").AsString,
                    property => Number(property, "m_Type"), StringComparer.Ordinal);
                var requirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == "UnadmittedOriginalGlobalValue"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex).ToArray();
                contract.NativeFloatExternalValues = requirements.Select(requirement => requirement.BindingName).Distinct(StringComparer.Ordinal).ToArray();
                Require(contract.NativeFloatExternalValues.Length > 0 && IsNativeFloatGlobals(contract),
                    "Native external values require a complete non-overlapping Float32 $Globals layout.");
                var group = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
                foreach (var name in contract.NativeFloatExternalValues)
                {
                    var field = group.Fields.SingleOrDefault(value => value.Name == name);
                    Require(field != null && !contract.NativeFloatPropertyTypes.ContainsKey(name)
                        && !contract.Buffers.Where(buffer => buffer != group).Any(buffer => buffer.Fields.Any(value => value.Name == name)),
                        "External native value has no unique unexposed material-group field: " + name);
                    Require(report.RuntimeRequirements.Any(requirement => requirement.Kind == "NativeGlobalBuffer"
                        && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex
                        && requirement.NativeBuffer?.SourceBufferName == "$Globals" && requirement.NativeBuffer.ByteSize == group.Bytes
                        && requirement.NativeBuffer.Members.Any(member => !member.IsMaterialProperty
                            && member.Parameter.Semantic == name && member.Parameter.ByteOffset == field.Offset
                            && member.Parameter.ComponentCount == field.Components && member.Parameter.MatrixRows == 0
                            && member.Parameter.ArrayCount == 0 && (int)member.Parameter.NumericType == 0)),
                        "Native external value/report association differs: " + name);
                }
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material)
                    .Select(info => Tuple.Create(info.PathId, manager.GetBaseField(assets, info)))
                    .Where(owner => Number(Get(owner.Item2, "m_Shader"), "m_FileID") == 0
                        && Get(Get(owner.Item2, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length > 0, "Native float globals require stored local Material owners.");
                foreach (var owner in owners)
                {
                    var saved = Get(owner.Item2, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                        Require(!Items(saved, bank).Any(entry => contract.NativeFloatExternalValues.Contains(Get(entry, "first").AsString)),
                            "An unexposed external value has a stored Material override.");
                }
                contract.StoredMaterialOwners = owners.Select(owner => owner.Item1).ToArray();
                return contract;
            });
        }

        internal static bool IsNativeFloatGlobals(PreviewMonoShaderContract contract)
        {
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            if (contract.NativeMaterialGlobals != NativeMaterialGroup.FloatGlobals || group == null
                || group.Bytes <= 0 || group.Bytes % 16 != 0 || group.DeferredOriginalInstancing || group.Fields.Length == 0
                || group.Fields.Any(field => field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0
                    || field.Components < 1 || field.Components > 4 || field.Offset < 0 || field.Offset % 4 != 0
                    || field.Offset + field.Components * 4 > group.Bytes)) return false;
            var ordered = group.Fields.OrderBy(field => field.Offset).ToArray();
            return ordered.Zip(ordered.Skip(1), (left, right) => left.Offset + left.Components * 4 <= right.Offset).All(value => value);
        }
    }
}
