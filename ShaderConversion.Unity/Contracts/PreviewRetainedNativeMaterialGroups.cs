using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // This proves retention of a complete native group, never a numeric conversion or upload.
    internal sealed class PreviewRetainedNativeMaterialGroups
    {
        private readonly ShaderConversionReport report;
        private readonly long[] owners;
        private readonly Cohort[] cohorts;
        internal readonly IReadOnlyDictionary<string, PreviewNativeShaderPropertyMetadata> Properties;

        internal PreviewRetainedNativeMaterialGroups(ShaderConversionReport report, long[] owners,
            Dictionary<string, PreviewNativeShaderPropertyMetadata> properties,
            IEnumerable<Tuple<IReadOnlyDictionary<string, bool>, PreviewMonoShaderContract>> cohorts)
        {
            this.report = report;
            this.owners = (long[])owners.Clone();
            Properties = properties;
            this.cohorts = cohorts.Select(value => new Cohort(value.Item1, value.Item2)).ToArray();
        }

        private sealed class Cohort
        {
            private readonly KeyValuePair<string, bool>[] states;
            private readonly PreviewMonoShaderContract.Buffer[] buffers;
            internal Cohort(IReadOnlyDictionary<string, bool> states, PreviewMonoShaderContract contract)
            {
                this.states = states.ToArray();
                buffers = contract.Buffers.Select(buffer => new PreviewMonoShaderContract.Buffer {
                    Name = buffer.Name, Bytes = buffer.Bytes, CommonBytes = buffer.CommonBytes,
                    DeferredOriginalInstancing = buffer.DeferredOriginalInstancing, MergedDeclaredExtents = buffer.MergedDeclaredExtents,
                    RequiredKeywords = new HashSet<string>(buffer.RequiredKeywords, StringComparer.Ordinal),
                    Fields = buffer.Fields.Select(field => new PreviewMonoShaderContract.Field {
                        Name = field.Name, Offset = field.Offset, Components = field.Components, Rows = field.Rows, Count = field.Count,
                        Type = field.Type, ArraySize = field.ArraySize, RequiresUnreadProof = field.RequiresUnreadProof,
                        UnreadByProgram = field.UnreadByProgram, UnconsumedVarying = field.UnconsumedVarying }).ToArray() }).ToArray();
            }
            internal bool Matches(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> selected)
            {
                if (selected == null || selected.Count != states.Length || contract.Buffers.Length != buffers.Length) return false;
                foreach (var state in states)
                    if (!selected.TryGetValue(state.Key, out bool value) || value != state.Value) return false;
                for (int index = 0; index < buffers.Length; index++)
                {
                    var expected = buffers[index]; var actual = contract.Buffers[index];
                    if (actual.Name != expected.Name || actual.Bytes != expected.Bytes || actual.CommonBytes != expected.CommonBytes
                        || actual.DeferredOriginalInstancing != expected.DeferredOriginalInstancing || actual.MergedDeclaredExtents != expected.MergedDeclaredExtents
                        || !actual.RequiredKeywords.SetEquals(expected.RequiredKeywords) || actual.Fields.Length != expected.Fields.Length) return false;
                    for (int fieldIndex = 0; fieldIndex < expected.Fields.Length; fieldIndex++)
                    {
                        var a = actual.Fields[fieldIndex]; var b = expected.Fields[fieldIndex];
                        if (a.Name != b.Name || a.Offset != b.Offset || a.Components != b.Components || a.Rows != b.Rows || a.Count != b.Count
                            || a.Type != b.Type || a.ArraySize != b.ArraySize || a.RequiresUnreadProof != b.RequiresUnreadProof
                            || a.UnreadByProgram != b.UnreadByProgram || a.UnconsumedVarying != b.UnconsumedVarying) return false;
                    }
                }
                return true;
            }
        }

        internal bool Allows(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states)
            => contract != null && ReferenceEquals(contract.Report, report) && contract.PassIndex == 0
                && PreviewMonoShaderContract.IsNativeTypedGlobals(contract) && PreviewMonoBindings.NativeStaticPrefix(contract)
                && contract.Capture == null && !contract.SinglePassNativeInputs && !contract.RequiresNativeGlobalArrayProvider
                && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && !contract.Original2021DiagnosticView && !contract.RetainsOriginalInstancingCapability && contract.NativeVariantSelection == null
                && cohorts.Any(cohort => cohort.Matches(contract, states));

        internal PreviewMonoShaderContract Bind(PreviewMonoShaderContract contract, Material source, long? ownerId,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
        {
            var original = colorCopy?.Original ?? source;
            if (getter == null || !ownerId.HasValue || !owners.Contains(ownerId.Value) || !original || !source
                || original.shader != source.shader || source.enableInstancing || original.enableInstancing || getter(ownerId.Value) != original || getter(report.ShaderPathId) != source.shader
                || colorCopy != null && colorCopy.Material != source || !contract.NativeRendererPropertyBlocks
                || !Allows(contract, contract.MaterialPassSelection?.States))
                throw new System.IO.InvalidDataException("Retained native groups lost their exact local Material, Shader or complete selected cohort.");
            colorCopy?.Validate();
            // Keep the independently resolved Shader association in the retained getter as well.
            UnityEngine.Object ExactOwner(long id)
            {
                if (!source || getter(report.ShaderPathId) != source.shader)
                    throw new System.IO.InvalidDataException("Retained native groups lost their original native Shader owner.");
                return getter(id);
            }
            var fields = new PreviewStoredNativeMaterialFields(ownerId.Value,
                contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields.Select(field => field.Name));
            var result = contract.WithStoredNativeMaterialFieldOwner(source.shader, original, ExactOwner, fields);
            if (colorCopy != null) result = result.WithNativeMaterialColorCopy(colorCopy);
            result.RetainedNativeMaterialGroupOwner = new PreviewRetainedNativeMaterialGroupOwner(this, source.shader, result.StoredNativeMaterialOwner);
            result.RetainedNativeMaterialGroupOwner.Validate(result);
            return result;
        }
    }

    internal sealed class PreviewRetainedNativeMaterialGroupOwner
    {
        private readonly PreviewRetainedNativeMaterialGroups proof;
        private readonly Shader shader;
        private readonly PreviewStoredNativeMaterialOwner owner;
        internal PreviewRetainedNativeMaterialGroupOwner(PreviewRetainedNativeMaterialGroups proof, Shader shader, PreviewStoredNativeMaterialOwner owner)
        {
            this.proof = proof; this.shader = shader; this.owner = owner;
            var properties = new PreviewNativeShaderPropertyLookup(shader);
            if (properties.DistinctPropertyCount != proof.Properties.Count)
                throw new System.IO.InvalidDataException("Retained native group Shader property declarations changed.");
            // Native Shader metadata is immutable for this exact retained Shader object.
            foreach (var property in proof.Properties)
                if (!property.Value.EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(shader, properties.GetIndex(property.Key))))
                    throw new System.IO.InvalidDataException("Retained native group Shader property metadata changed: " + property.Key + ".");
        }
        internal void Validate(PreviewMonoShaderContract contract)
        {
            if (!shader || owner == null || !ReferenceEquals(contract.StoredNativeMaterialOwner, owner) || !contract.NativeRendererPropertyBlocks
                || !proof.Allows(contract, contract.MaterialPassSelection?.States))
                throw new System.IO.InvalidDataException("Retained native groups lost their immutable ABI, source owner or selected cohort.");
            contract.StoredNativeMaterialOwner.Validate();
            if (contract.StoredNativeMaterialOwner.Original.enableInstancing)
                throw new System.IO.InvalidDataException("Retained native groups cannot acquire an instancing capability.");
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewRetainedNativeMaterialGroupOwner RetainedNativeMaterialGroupOwner;

        /// <summary>Tries retaining a complete unchanged native material group containing compiled Int32 controls stored as legacy Float properties.</summary>
        /// <param name="bytes">Converted archive with complete structural occurrence provenance and local original Material owners.</param>
        /// <param name="report">Exact report belonging to that archive member and Shader.</param>
        /// <param name="family">Separate static-renderer family on success; otherwise null.</param>
        /// <returns>True after complete source/output ABI, selector, property and stored-bank ownership proof.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">A candidate's report, program, ABI or stored ownership proof disagrees.</exception>
        /// <remarks>No CPU value getter, cast, reinterpretation or upload is used. This is not the authored-only group certificate.
        /// Resolve with independently mapped native Material and Shader owners. Only the existing fully controlled static route is eligible;
        /// capture, instancing, missing streams and original input producers gain no permission. Native group delivery requires target-runtime verification.</remarks>
        public static bool TryReadRetainedNativeMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadRetainedNativeMaterialGroupsFamily(bytes, report, out family, null);

        internal static bool TryReadRetainedNativeMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (HasNativeMaterialGlobalReport(report) || report.StructuralStageOccurrences?.FormatVersion != 1) return false;
            PreviewRetainedNativeMaterialGroups proof;
            try
            {
                proof = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                    if (subs.Count != 1) return null;
                    var passes = Items(subs[0], "m_Passes");
                    if (passes.Count != 1 || Number(passes[0], "m_Type") != 0 || Number(passes[0], "m_ProgramMask") != 6) return null;
                    var pass = passes[0]; var properties = ReadNativeMaterialPropertyTypes(parsed);
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    bool candidate = new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms"))
                        .SelectMany(record => Items(record, "m_ConstantBuffers")).Where(buffer => Name(buffer, names) == "$Globals")
                        .SelectMany(buffer => Items(buffer, "m_VectorParams")).Any(field => Number(field, "m_Type") == 1
                            && properties.TryGetValue(Name(field, names), out int type) && type == 2);
                    if (!candidate) return null;
                    Require(HasNoNonModifiableTextures(tree), "Retained native groups cannot replace immutable texture ownership.");
                    var schema = ReadSerializationSchema(tree);
                    var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false);
                    var programs = layout.TargetPrograms.ToArray();
                    Require(ReadStructuralStageOccurrences(tree, assets, report, programs) != null,
                        "Retained native groups require complete source/added occurrence provenance.");
                    foreach (var occurrence in report.StructuralStageOccurrences.Stages)
                    {
                        string stage = occurrence.Stage == "Vertex" ? "progVertex" : occurrence.Stage == "Fragment" ? "progFragment" : null;
                        Require(occurrence.SubShaderIndex == 0 && occurrence.PassIndex == 0 && stage != null,
                            "Retained native groups require complete ordinary vertex/fragment occurrences.");
                        var records = Items(Get(pass, stage), "m_SubPrograms");
                        var original = records[occurrence.OriginalRecordIndex]; var added = records[occurrence.AddedRecordIndex];
                        foreach (string bank in new[] { "m_ConstantBuffers", "m_ConstantBufferBindings" })
                        foreach (string groupName in new[] { "$Globals", "UnityPerDraw" })
                        {
                            var before = Items(original, bank).Where(value => Name(value, names) == groupName).ToArray();
                            var after = Items(added, bank).Where(value => Name(value, names) == groupName).ToArray();
                            Require(before.Length <= 1 && before.Length == after.Length && (before.Length == 0
                                || before[0].WriteToByteArray(false).SequenceEqual(after[0].WriteToByteArray(false))),
                                "Retained native groups change their complete original group or matrix-prefix ABI.");
                        }
                    }
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var featureCohorts = ReadMaterialFeatureCohorts(pass, legacy);
                    Require(!featureCohorts.RetainsInstancing, "Retained native groups do not qualify object-instancing capabilities.");
                    var cohorts = featureCohorts.States.Select(states =>
                    {
                        var contract = ReadTree(tree, report, legacy, 0, states, NativeMaterialGroup.TypedGlobals);
                        contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                        Require(IsNativeTypedGlobals(contract) && PreviewMonoBindings.NativeStaticPrefix(contract)
                            && !contract.RequiresNativeGlobalArrayProvider && !contract.RequiresCurrentCameraArrayDepth
                            && !contract.LegacyParticleArrayDepth && contract.Capture == null,
                            "Retained native groups require complete scalar/vector cohorts and a canonical static matrix prefix.");
                        Require(contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields.All(field =>
                            IsAuthoredNativeMaterialField(field, properties) || field.Type == 1 && field.Components == 1
                                && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                                && properties.TryGetValue(field.Name, out int type) && type == 2),
                            "Retained native group field lacks an exact original authored property owner.");
                        return Tuple.Create(states, contract);
                    }).ToArray();
                    var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
                    {
                        var owner = manager.GetBaseField(assets, info); var pointer = Get(owner, "m_Shader");
                        return Number(pointer, "m_FileID") == 0 && Get(pointer, "m_PathID").AsLong == report.ShaderPathId;
                    }).ToArray();
                    Require(owners.Length != 0, "Retained native groups have no exact local Material owners.");
                    foreach (var owner in owners)
                        RequireRetainedNativeMaterialStorage(manager.GetBaseField(assets, owner), properties, cohorts.Select(value => value.Item2));
                    var metadata = Items(Get(parsed, "m_PropInfo"), "m_Props").GroupBy(property => Get(property, "m_Name").AsString, StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => PreviewNativeShaderPropertyMetadata.ReadSerialized(group.First()), StringComparer.Ordinal);
                    return new PreviewRetainedNativeMaterialGroups(report, owners.Select(info => info.PathId).ToArray(), metadata, cohorts);
                });
            }
            catch (NotSupportedException) { return false; }
            if (proof == null) return false;
            family = ReadNativeMaterialGlobalsFamily(bytes, report, snapshot, retainedGroups: proof)
                .WithNativeRendererPropertyBlocks().WithRetainedNativeMaterialGroups(proof);
            return true;
        }

        private static void RequireRetainedNativeMaterialStorage(AssetTypeValueField owner, IReadOnlyDictionary<string, int> properties,
            IEnumerable<PreviewMonoShaderContract> cohorts)
        {
            var saved = Get(owner, "m_SavedProperties");
            var entries = new Dictionary<string, List<Tuple<string, AssetTypeValueField>>>(StringComparer.Ordinal);
            foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
            foreach (var entry in Items(saved, bank))
            {
                string name = Get(entry, "first").AsString;
                if (!entries.TryGetValue(name, out var values)) entries.Add(name, values = new List<Tuple<string, AssetTypeValueField>>());
                values.Add(Tuple.Create(bank, Get(entry, "second")));
            }
            foreach (var field in cohorts.SelectMany(contract => contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields))
            {
                bool transform = field.Name.EndsWith("_ST", StringComparison.Ordinal) && !properties.ContainsKey(field.Name)
                    && properties.TryGetValue(field.Name.Substring(0, field.Name.Length - 3), out int parentType) && parentType == 4;
                string name = transform ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
                Require(!transform || !entries.ContainsKey(field.Name), "Retained native texture transform has conflicting direct stored ownership.");
                Require(entries.TryGetValue(name, out var values) && values.Count == 1,
                    "Retained native group has missing or ambiguous original storage: " + field.Name);
                string bank = values[0].Item1; var value = values[0].Item2;
                bool scalar = !transform && properties.TryGetValue(name, out int type) && (type == 2 || type == 3)
                    && bank == "m_Floats" && value.TemplateField.ValueType == AssetValueType.Float && value.Children.Count == 0;
                bool vector = !transform && properties.TryGetValue(name, out type) && (type == 0 || type == 1)
                    && bank == "m_Colors" && value.Children.Select(child => child.FieldName).SequenceEqual(new[] { "r", "g", "b", "a" })
                    && value.Children.All(child => child.TemplateField.ValueType == AssetValueType.Float && child.Children.Count == 0);
                bool texture = transform && bank == "m_TexEnvs"
                    && value.Children.Select(child => child.FieldName).SequenceEqual(new[] { "m_Texture", "m_Scale", "m_Offset" });
                Require(scalar || vector || texture, "Retained native group has incompatible original property storage: " + field.Name);
            }
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private PreviewRetainedNativeMaterialGroups retainedNativeMaterialGroups;
        internal PreviewMaterialPassFamily WithRetainedNativeMaterialGroups(PreviewRetainedNativeMaterialGroups proof)
        { var copy = (PreviewMaterialPassFamily)MemberwiseClone(); copy.retainedNativeMaterialGroups = proof; return copy; }

        /// <summary>True only for the separately certified whole native group requiring exact local Material and Shader ownership.</summary>
        public bool RequiresRetainedNativeMaterialGroupOwner => retainedNativeMaterialGroups != null;

        /// <summary>Resolves the certified group without reading or converting its scalar values.</summary>
        /// <param name="source">Borrowed original native Material, or the Material of colorCopy.</param>
        /// <param name="storedOwnerPathId">Exact local Material PathID in this family's report member.</param>
        /// <param name="getStoredObject">Independent owning getter for both that Material and the report's Shader PathID.</param>
        /// <param name="colorCopy">Existing checked _Color-only copy, or null.</param>
        /// <returns>Selector-guarded native static contracts; outputs retain the source and getter through release.</returns>
        /// <exception cref="NotSupportedException">This family has no retained-group certificate.</exception>
        /// <exception cref="ArgumentNullException">The owning getter is absent.</exception>
        /// <exception cref="System.IO.InvalidDataException">Native identity, property metadata, selectors or complete ABI differ.</exception>
        /// <remarks>Call on Unity's main thread. Keep original Material, Shader, owning getter and optional tint witness alive;
        /// no numeric provider, capture producer or Shader replacement is supplied. Renderer and submission guards remain required.</remarks>
        public PreviewMaterialPassSet ResolveRetainedNativeMaterialGroups(Material source, long storedOwnerPathId,
            Func<long, UnityEngine.Object> getStoredObject, PreviewMaterialColorCopy colorCopy = null)
        {
            if (retainedNativeMaterialGroups == null) throw new NotSupportedException("This family has no retained native-group certificate.");
            if (getStoredObject == null) throw new ArgumentNullException(nameof(getStoredObject));
            return Resolve(source, getStoredObject, colorCopy, storedOwnerPathId);
        }
    }
}
