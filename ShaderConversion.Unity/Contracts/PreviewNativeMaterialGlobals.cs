using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>True when the report retains a typed native material constant-buffer descriptor, regardless of its diagnostic category.</summary>
        /// <param name="report">Converted shader report, or null.</param>
        /// <returns>Metadata eligibility only; the reader still validates every selected variant and stored owner.</returns>
        public static bool HasNativeMaterialGlobalReport(ShaderConversionReport report)
            => report != null && report.RuntimeRequirements.Any(requirement => requirement.NativeBuffer?.SourceBufferName == "$Globals");

        /// <summary>Tests whether this default viewer has a live unexposed field in its reported native material group.</summary>
        /// <param name="source">Borrowed Material independently associated with this contract's exact Shader report.</param>
        /// <returns>Metadata/input eligibility for the separate retained-group family; no rendering admission is granted.</returns>
        /// <remarks>Current camera inputs and generated texture transforms retain their existing providers. The family reader must still
        /// qualify every selected layout, selector and native property. This method does not read, replace or infer field values. Call on Unity's main thread.</remarks>
        /// <exception cref="ArgumentNullException">The Material is unavailable.</exception>
        public bool NeedsNativeMaterialGlobals(Material source)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            if (Capture != null || Original2021DiagnosticView || MaterialPassSelection != null || NativeMaterialGlobalsDiagnostic)
                return false;
            var group = Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals" && !buffer.DeferredOriginalInstancing);
            if (group == null) return false;
            return group.Fields.Any(field => !field.UnreadByProgram && !field.UnconsumedVarying
                && field.Type == 0 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                && !PreviewMonoBindings.IsCurrentInput(field.Name, OriginalSpsView) && !source.HasProperty(field.Name)
                && !(field.Name.EndsWith("_ST", StringComparison.Ordinal) && source.HasProperty(field.Name.Substring(0, field.Name.Length - 3)))
                && Report.RuntimeRequirements.Any(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == PassIndex
                    && requirement.NativeBuffer?.SourceBufferName == "$Globals" && requirement.NativeBuffer.ByteSize == group.Bytes
                    && requirement.NativeBuffer.Members.Any(member => !member.IsMaterialProperty && SameNativeField(member.Parameter, field))));
        }

        /// <summary>Reads authored-order ordinary camera passes from typed scalar/vector material layouts, reported external vector arrays and compatible keyword cohorts.</summary>
        /// <param name="bytes">Converted artifact containing the exact report member and local Material owners.</param>
        /// <param name="report">Converted report with retained native material-buffer requirements.</param>
        /// <returns>A family that leaves the complete native material buffer on Unity's refreshed owned Material.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Stored layouts, variants, report associations or material ownership disagree.</exception>
        /// <exception cref="NotSupportedException">The artifact requires an unavailable pass, authored array, matrix or resource service.</exception>
        /// <remarks>No field values are synthesized or numerically coerced. Original producers and GPU delivery remain unqualified.
        /// A wholly authored camera material group needs no external-value report. Compiled Int32 Range controls retain their
        /// complete native Material storage and Shader property declarations; the preview never converts their values.
        /// Each camera pass keeps its own layout and selector cohorts; the family guards the complete feature domain without enabling missing variants.
        /// External arrays additionally require an exact native stored-owner association and a consumer verifier at registration and current-camera submission.
        /// Renderer admission remains separate. Static meshes and the explicitly enabled native skinned prefix can retain scalar/vector groups; external arrays keep their static FPFC provider contract.
        /// A legacy family with a complete structural occurrence receipt may retain an enabled source instancing capability
        /// through its exact stored/native Material getter while every selected object-instancing selector stays false.
        /// This validates converter-report lineage and ownership; it supplies no original instance producer. Existing specialized routes retain their contracts.</remarks>
        public static PreviewMaterialPassFamily ReadNativeMaterialGlobalsFamily(byte[] bytes, ShaderConversionReport report)
            => ReadNativeMaterialGlobalsFamily(bytes, report, null);

        internal static PreviewMaterialPassFamily ReadNativeMaterialGlobalsFamily(byte[] bytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot, PreviewNativeMaterialGraphOwners graphOwners = null,
            PreviewRetainedNativeMaterialGroups retainedGroups = null, bool xrArrays = false)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            Require(HasNativeMaterialGlobalReport(report) || retainedGroups != null, "No typed native material-buffer report.");
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                bool legacy = UsesLegacyKeywordSchema(tree);
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                Require(subs.Count == 1, "Native material globals require one primary subshader.");
                var passes = Items(subs[0], "m_Passes");
                Require(passes.All(pass => Number(pass, "m_Type") == 0), "Native material globals cannot replace capture or UsePass services.");
                var viewers = passes.Select((pass, index) => new { pass, index }).Where(value =>
                {
                    var modes = Items(Get(Get(value.pass, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Get(tag, "second").AsString).ToArray();
                    return modes.Length == 0 || modes.Length == 1 && (modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                        || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));
                }).ToArray();
                Require(viewers.Length > 0, "Native material globals require an ordinary camera pass.");
                Require(viewers.All(viewer => Number(viewer.pass, "m_ProgramMask") == 6), "Native material globals require vertex/fragment stages.");
                var cameraCohorts = viewers.Select(viewer => new { viewer.index, Cohorts = ReadMaterialFeatureCohorts(viewer.pass, legacy) }).ToArray();
                var properties = ReadNativeMaterialPropertyTypes(parsed);
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Unsupported serialized material property type.");
                if (xrArrays)
                {
                    if (!HasNativeAuthoredMaterialGroupReport(report) || viewers.Length != 1 || passes.Count != 1)
                        throw new NotSupportedException("XR native arrays require one complete ordinary source/added stage family.");
                    ValidateAuthoredMaterialStageAssociations(tree, viewers[0].pass, report, legacy,
                        assets.file.Metadata.UnityVersion, properties, retainTypedGlobals: true);
                }
                var unexposed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var camera in cameraCohorts)
                foreach (var states in camera.Cohorts.States)
                {
                    var contract = ReadTree(tree, report, legacy, camera.index, states, NativeMaterialGroup.TypedGlobals);
                    ReadNativeGlobalArrays(contract, tree, assets, manager);
                    if (xrArrays)
                        Require(contract.Buffers.Where(buffer => buffer.Name != "$Globals").SelectMany(buffer => buffer.Fields)
                            .All(field => !properties.ContainsKey(field.Name)),
                            "XR native arrays cannot replace authored object or camera-bank properties.");
                    Require(IsNativeTypedGlobals(contract), "Native material globals require non-overlapping scalar/vector fields with proved numeric types.");
                    var group = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
                    var reports = report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == camera.index
                        && requirement.NativeBuffer?.SourceBufferName == "$Globals" && requirement.NativeBuffer.ByteSize == group.Bytes)
                        .Select(requirement => requirement.NativeBuffer).ToArray();
                    Require(reports.Length > 0 || group.Fields.All(field => IsAuthoredNativeMaterialField(field, properties))
                        || retainedGroups != null && retainedGroups.Allows(contract, states),
                        "Selected material layout has no matching native-buffer report or complete authored-property ownership.");
                    foreach (var field in group.Fields)
                    {
                        Require(IsAuthoredNativeMaterialField(field, properties)
                            || retainedGroups != null && retainedGroups.Allows(contract, states)
                            || reports.Any(buffer => buffer.Members.Any(member => SameNativeField(member.Parameter, field))),
                            "Native material field has no exact typed report association: " + field.Name);
                    }
                    // The complete native material group is retained on the owned copy. Its
                    // stored values remain material-owned, including uniforms omitted from
                    // the exposed Properties list. Only reconstructed inputs need absence.
                    foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields
                            .Where(field => buffer != group || field.ArraySize != 0).Select(field => field.Name))
                        .Concat(contract.Textures.Select(texture => texture.Name)))
                        if (!properties.ContainsKey(name)) unexposed.Add(name);
                }
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                    .Where(material => Number(Get(material, "m_Shader"), "m_FileID") == 0
                        && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require((graphOwners != null || owners.Length != 0) && HasNoNonModifiableTextures(tree),
                    "Native material globals require stored local owners without immutable texture overrides.");
                foreach (var owner in owners)
                {
                    var saved = Get(owner, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                        Require(!Items(saved, bank).Any(entry => unexposed.Contains(Get(entry, "first").AsString)),
                            "An unexposed native material input has a stored authored override.");
                }
                graphOwners?.RequireAbsent(unexposed);
                var cameraPasses = viewers.Select(viewer => viewer.index).ToArray();
                var legacyCapability = cameraCohorts.Any(camera => camera.Cohorts.RetainsInstancing)
                    ? ReadLegacyMaterialInstancingCapability(tree, assets, report, cameraPasses,
                        assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
                        { var owner = manager.GetBaseField(assets, info); return Number(Get(owner, "m_Shader"), "m_FileID") == 0
                            && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId; }).Select(info => info.PathId).ToArray()) : null;
                var family = new PreviewMaterialPassFamily(bytes, report, cameraPasses,
                    cameraCohorts.SelectMany(camera => camera.Cohorts.Features).Distinct(StringComparer.Ordinal)
                        .OrderBy(feature => feature, StringComparer.Ordinal).ToArray(), unexposed.ToArray(),
                    nativeMaterialGlobals: NativeMaterialGroup.TypedGlobals, nativePropertyTypes: properties,
                    retainOriginalInstancingCapability: cameraCohorts.Any(camera => camera.Cohorts.RetainsInstancing), snapshot: snapshot,
                    legacyMaterialInstancingCapability: legacyCapability, xrNativeArraySourceProved: xrArrays);
                return graphOwners == null ? family : family.WithGraphNativeMaterialOwners(graphOwners);
            });
        }

        private static Dictionary<string, int> ReadNativeMaterialPropertyTypes(AssetTypeValueField parsed)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var group in Items(Get(parsed, "m_PropInfo"), "m_Props").GroupBy(property => Get(property, "m_Name").AsString, StringComparer.Ordinal))
            {
                var declarations = group.ToArray();
                if (declarations.Length > 1)
                {
                    var metadata = PreviewNativeShaderPropertyMetadata.ReadSerialized(declarations[0]);
                    Require(declarations.Skip(1).All(property => metadata.EquivalentTo(PreviewNativeShaderPropertyMetadata.ReadSerialized(property))),
                        "Serialized Shader property declarations named '" + group.Key
                            + "' differ in type, rendering flags, defaults, range limits, or texture metadata.");
                }
                // Equivalence is established before the common type represents this name.
                // All source declarations remain in the immutable artifact.
                result.Add(group.Key, Number(declarations[0], "m_Type"));
            }
            return result;
        }

        private static bool SameNativeField(RuntimeBufferParameter parameter, Field field)
            => parameter.Semantic == field.Name && parameter.ByteOffset == field.Offset && parameter.ComponentCount == field.Components
                && parameter.MatrixRows == field.Rows && parameter.ArrayCount == field.ArraySize && (int)parameter.NumericType == field.Type;

        private static bool IsAuthoredNativeMaterialField(Field field, IReadOnlyDictionary<string, int> properties)
        {
            if (field.Rows != 0 || field.Count != 1 || field.ArraySize != 0) return false;
            // These are ownership checks for an untouched native group, not rules for
            // uploading Range values into Int32 slots or constructing texture transforms.
            if (field.Type == 0 && field.Components == 4 && field.Name.EndsWith("_ST", StringComparison.Ordinal)
                && properties.TryGetValue(field.Name.Substring(0, field.Name.Length - 3), out var textureType) && textureType == 4)
                return true;
            if (!properties.TryGetValue(field.Name, out var propertyType)) return false;
            return field.Type == 0 && ((propertyType == 0 || propertyType == 1) && field.Components >= 1 && field.Components <= 4
                    || (propertyType == 2 || propertyType == 3) && field.Components == 1)
                || field.Type == 1 && field.Components == 1 && propertyType == 3;
        }

        private NativeTypedGlobalsFieldOrder nativeTypedGlobalsFieldOrder;
        private sealed class NativeTypedGlobalsFieldOrder
        {
            private readonly PreviewMonoShaderContract owner;
            private readonly Field[] fields;
            private readonly (Field Field, string Name, int Offset)[] members;
            internal readonly Field[] Ordered;
            internal readonly bool UniqueNames;

            internal NativeTypedGlobalsFieldOrder(PreviewMonoShaderContract owner, Field[] fields)
            {
                this.owner = owner; this.fields = fields;
                members = fields.Select(field => (field, field.Name, field.Offset)).ToArray();
                Ordered = fields.OrderBy(field => field.Offset).ToArray();
                UniqueNames = members.Select(member => member.Name).Distinct(StringComparer.Ordinal).Count() == members.Length;
            }

            internal bool Matches(PreviewMonoShaderContract current, Field[] currentFields)
            {
                if (!ReferenceEquals(owner, current) || !ReferenceEquals(fields, currentFields) || members.Length != currentFields.Length) return false;
                for (int index = 0; index < members.Length; index++)
                    if (!ReferenceEquals(members[index].Field, currentFields[index]) || members[index].Name != currentFields[index].Name
                        || members[index].Offset != currentFields[index].Offset) return false;
                return true;
            }
        }

        internal static bool IsNativeTypedGlobals(PreviewMonoShaderContract contract)
        {
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            if (contract.NativeMaterialGlobals != NativeMaterialGroup.TypedGlobals || !contract.HasNonInstancedViewer || group == null
                || group.Bytes <= 0 || group.Bytes > 65536 || group.Bytes % 16 != 0 || group.DeferredOriginalInstancing || group.Fields.Length == 0) return false;
            foreach (var buffer in contract.Buffers)
                if (buffer.DeferredOriginalInstancing || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                    || buffer.Name == "UnityDrawCallInfo") return false;
            foreach (var field in group.Fields)
                if (field.Type < 0 || field.Type > 2 || field.Rows != 0
                    || (field.Count != 1 || field.ArraySize != 0) && !IsNativeGlobalArrayField(contract, field)
                    || field.Components < 1 || field.Components > 4 || field.Type != 0 && field.Components != 1
                    || field.Offset < 0 || field.Offset % 4 != 0 || field.ArraySize == 0 && field.Offset % 16 + field.Components * 4 > 16
                    || (long)field.Offset + NativeMaterialFieldBytes(field) > group.Bytes) return false;
            var layout = contract.nativeTypedGlobalsFieldOrder;
            if (layout == null || !layout.Matches(contract, group.Fields))
                contract.nativeTypedGlobalsFieldOrder = layout = new NativeTypedGlobalsFieldOrder(contract, group.Fields);
            if (!layout.UniqueNames) return false;
            var ordered = layout.Ordered;
            for (int index = 1; index < ordered.Length; index++)
                if (ordered[index - 1].Offset + NativeMaterialFieldBytes(ordered[index - 1]) > ordered[index].Offset) return false;
            return true;
        }
    }
}
