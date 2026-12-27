using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Tests whether an original-SPS report may need its unchanged native scalar/vector material group.</summary>
        /// <remarks>Eligibility only. This does not establish Material ownership, unchanged converted metadata, an encoding, or native delivery.</remarks>
        public static bool HasOriginalSpsNativeGlobalsReport(ShaderConversionReport report)
            => report != null && report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null
                && SelectedOriginalSource(requirement).StereoInstancing && requirement.SubShaderIndex == 0
                && SelectedOriginalSource(requirement).Buffers.Any(buffer => buffer.Layout.SourceBufferName == "$Globals"
                    && !buffer.ContainsAdaptedInt32Eye && buffer.Layout.Members.Any(member => member.Parameter.NumericType == UnityShaderNumericType.Int32
                        || member.Parameter.NumericType == UnityShaderNumericType.Float32)));

        /// <summary>Tries a separate original-SPS material family that leaves the complete unchanged $Globals group on Unity's Material copy.</summary>
        /// <param name="bytes">Converted artifact containing the exact report member and its stored local Materials.</param>
        /// <param name="report">Report for that exact Shader object.</param>
        /// <param name="family">Qualified metadata family, or null outside this single-viewer profile or when its selected pass needs neither Float/Range-backed Int32 nor unexposed Float32 retention.</param>
        /// <returns>True when every ordinary non-instanced cohort qualifies. ResolveOriginalSpsNativeGlobals must then establish its exact stored/native Material owner.</returns>
        /// <remarks>Original-instance reports may retain their ordinary cohorts; selecting object instancing still rejects.
        /// No field values or padding are reconstructed. Other camera buffers retain their independent checks; original producers and GPU delivery remain unverified.</remarks>
        /// <exception cref="ArgumentNullException">The artifact or report is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">An eligible source/report/converted layout, selector or stored-owner proof disagrees.</exception>
        /// <exception cref="NotSupportedException">An eligible family needs unsupported stages, instancing, native fields or scheduling.</exception>
        public static bool TryReadOriginalSpsNativeGlobalsFamily(byte[] bytes, ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => TryReadOriginalSpsNativeGlobalsFamily(bytes, report, out family, null);

        internal static bool TryReadOriginalSpsNativeGlobalsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!HasOriginalSpsNativeGlobalsReport(report)) return false;
            family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm");
                var properties = ReadNativeMaterialPropertyTypes(parsed);
                var subs = Items(parsed, "m_SubShaders");
                if (subs.Count != 1) return null;
                var passes = Items(subs[0], "m_Passes");
                if (!passes.All(pass => Number(pass, "m_Type") == 0)) return null;
                var viewers = passes.Select((pass, index) => new { pass, index }).Where(value =>
                {
                    var modes = Items(Get(Get(value.pass, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Get(tag, "second").AsString).ToArray();
                    return modes.Length == 0 || modes.Length == 1 && (modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                        || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));
                }).ToArray();
                if (viewers.Length != 1) return null;
                var viewer = viewers[0]; bool legacy = UsesLegacyKeywordSchema(tree);
                // A different authored pass cannot change an already-supported viewer's input route.
                bool instanceSource = report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource != null);
                var globals = report.RuntimeRequirements.Where(requirement => SelectedOriginalSource(requirement) != null
                        && requirement.SubShaderIndex == 0 && requirement.PassIndex == viewer.index && SelectedOriginalSource(requirement).StereoInstancing
                        && (requirement.OriginalInstanceSource == null || requirement.OriginalInstanceSource.InstanceStage == null
                            && requirement.OriginalInstanceSource.Arrays.Count == 0))
                    .SelectMany(requirement => SelectedOriginalSource(requirement).Buffers)
                    .Where(buffer => buffer.Layout.SourceBufferName == "$Globals").SelectMany(buffer => buffer.Layout.Members)
                    .Select(member => member.Parameter).ToArray();
                // Wrapped source profiles with matrices, arrays or other numeric kinds keep
                // their prior readers; complete native retention here is scalar/vector only.
                if (instanceSource && globals.Any(parameter => parameter.MatrixRows != 0 || parameter.ArrayCount != 0
                    || parameter.ComponentCount < 1 || parameter.ComponentCount > 4
                    || parameter.NumericType != UnityShaderNumericType.Float32 && parameter.NumericType != UnityShaderNumericType.Int32)) return null;
                bool retainsInt32 = globals.Any(parameter => parameter.NumericType == UnityShaderNumericType.Int32
                    && properties.TryGetValue(parameter.Semantic, out int type) && (type == 2 || type == 3));
                // Optional discovery must decline fully authored inputs before attempting
                // this route's stricter group reader, so existing families remain reachable.
                bool potentialUnexposedFloat = globals.Any(parameter => parameter.NumericType == UnityShaderNumericType.Float32
                    && parameter.MatrixRows == 0 && parameter.ArrayCount == 0 && parameter.ComponentCount >= 1 && parameter.ComponentCount <= 4
                    && !properties.ContainsKey(parameter.Semantic) && !PreviewMonoBindings.IsCurrentInput(parameter.Semantic, true)
                    && !(parameter.Semantic.EndsWith("_ST", StringComparison.Ordinal)
                        && properties.ContainsKey(parameter.Semantic.Substring(0, parameter.Semantic.Length - 3))));
                if (!retainsInt32 && !potentialUnexposedFloat) return null;
                var cohorts = ReadMaterialFeatureCohorts(viewer.pass, legacy);
                if (!instanceSource)
                {
                    if (!retainsInt32 && cohorts.RetainsInstancing) return null;
                    Require(!cohorts.RetainsInstancing, "Original-SPS native globals do not qualify original object-instancing cohorts.");
                }
                // Original-instance reports also describe their ordinary cohorts. Retain only
                // those exact sources here; effective object instancing still needs its producer.
                var statesToRead = cohorts.States.Where(states => !instanceSource || states.All(state => !IsObjectInstancingSelector(state.Key) || !state.Value)).ToArray();
                if (statesToRead.Length == 0) return null;
                var contracts = statesToRead.Select(states => ReadTree(tree, report, legacy, viewer.index, states, NativeMaterialGroup.OriginalSpsGlobals)).ToArray();
                if (!retainsInt32)
                {
                    // A missing authored getter does not define a value. Only a live scalar/vector
                    // word in a complete native group needs this route; unread fields and generated
                    // texture transforms leave their already-supported input profiles unchanged.
                    if (contracts.Any(contract => !OriginalSpsNativeGlobalsShape(contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals")))
                        || !contracts.SelectMany(contract => contract.Buffers.Where(buffer => buffer.Name == "$Globals"))
                            .SelectMany(buffer => buffer.Fields).Any(field => field.Type == 0 && !field.UnreadByProgram && !field.UnconsumedVarying
                                && !properties.ContainsKey(field.Name)
                                && !(field.Name.EndsWith("_ST", StringComparison.Ordinal)
                                    && properties.ContainsKey(field.Name.Substring(0, field.Name.Length - 3))))) return null;
                }
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Unsupported serialized native Material property type.");
                var unexposed = new HashSet<string>(StringComparer.Ordinal);
                for (int index = 0; index < contracts.Length; index++)
                {
                    var contract = contracts[index];
                    QualifyOriginalSpsNativeGlobals(tree, contract, statesToRead[index], legacy);
                    foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                        .Concat(contract.Textures.Select(texture => texture.Name)))
                        if (!properties.ContainsKey(name)) unexposed.Add(name);
                }
                ReadOriginalSpsNativeGlobalsOwners(tree, assets, manager, report, unexposed);
                return new PreviewMaterialPassFamily(bytes, report, new[] { viewer.index }, cohorts.Features, unexposed.ToArray(),
                    nativeMaterialGlobals: NativeMaterialGroup.OriginalSpsGlobals, nativePropertyTypes: properties,
                    retainOriginalInstancingCapability: instanceSource && cohorts.RetainsInstancing, snapshot: snapshot,
                    originalSpsTextureHdrInputs: ReadOriginalSpsTextureHdrInputs(tree, assets, manager, report, contracts));
            });
            return family != null;
        }

        internal static PreviewMonoShaderContract[] ReadOriginalSpsNativeGlobalsPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                if (report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource != null))
                    Require(states != null && states.All(state => !IsObjectInstancingSelector(state.Key) || !state.Value),
                        "Retained native material groups cannot select original object-instancing producers.");
                var contracts = passes.Select(index =>
                {
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var contract = ReadTree(tree, report, legacy, index, states, NativeMaterialGroup.OriginalSpsGlobals);
                    contract.NativeMaterialGlobals = NativeMaterialGroup.OriginalSpsGlobals;
                    QualifyOriginalSpsNativeGlobals(tree, contract, states, legacy);
                    var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                    var unexposed = new HashSet<string>(contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                        .Concat(contract.Textures.Select(texture => texture.Name)).Where(name => !properties.ContainsKey(name)), StringComparer.Ordinal);
                    contract.StoredMaterialOwners = ReadOriginalSpsNativeGlobalsOwners(tree, assets, manager, report, unexposed);
                    return contract;
                }).ToArray();
                var defaults = ReadMaterialTextureDefaults(tree, contracts);
                foreach (var contract in contracts) contract.MaterialTextureDefaults = defaults;
                return contracts;
            });

        private static long[] ReadOriginalSpsNativeGlobalsOwners(AssetTypeValueField tree, AssetsFileInstance assets,
            AssetsManager manager, ShaderConversionReport report, HashSet<string> unexposed)
        {
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => new { info.PathId, Tree = manager.GetBaseField(assets, info) })
                .Where(owner => Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
            Require(owners.Length != 0 && Items(tree, "m_NonModifiableTextures").Count == 0,
                "Original-SPS native globals require stored local Material owners without immutable texture overrides.");
            foreach (var owner in owners)
            {
                var saved = Get(owner.Tree, "m_SavedProperties");
                foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    Require(!Items(saved, bank).Any(entry => unexposed.Contains(Get(entry, "first").AsString)),
                        "An original-SPS unexposed input has a saved Material override.");
            }
            return owners.Select(owner => owner.PathId).ToArray();
        }

        private static void QualifyOriginalSpsNativeGlobals(AssetTypeValueField tree, PreviewMonoShaderContract contract,
            IReadOnlyDictionary<string, bool> states, bool legacy, IReadOnlyDictionary<string, int[]> classPrograms = null)
            => QualifyOriginalSpsMaterialInputs(tree, contract, states, legacy, classPrograms, false);

        private static void QualifyOriginalSpsMaterialInputs(AssetTypeValueField tree, PreviewMonoShaderContract contract,
            IReadOnlyDictionary<string, bool> states, bool legacy, IReadOnlyDictionary<string, int[]> classPrograms,
            bool allowAbsentGlobals)
        {
            var report = contract.Report;
            var requirements = report.RuntimeRequirements.Where(requirement => SelectedOriginalSource(requirement) != null).ToArray();
            Require(requirements.Length != 0 && requirements.Length == report.StageConversions.Count
                && requirements.All(requirement => requirement.OriginalSpsSource != null || requirement.OriginalInstanceSource != null),
                "Original-SPS native globals need complete typed original-source reports.");
            Require(contract.OriginalSpsView && contract.HasNonInstancedViewer && !contract.CurrentCameraViewport0Diagnostic
                && contract.Capture == null && contract.Buffers.All(buffer => !buffer.DeferredOriginalInstancing),
                "Original-SPS native globals require the independently qualified non-instanced current-camera route.");
            var groups = contract.Buffers.Where(buffer => buffer.Name == "$Globals").ToArray();
            Require(groups.Length == 1 && OriginalSpsNativeGlobalsShape(groups[0]) || allowAbsentGlobals && groups.Length == 0,
                "Original-SPS native globals require a complete nonoverlapping scalar/vector material group without camera words.");
            var group = groups.SingleOrDefault();
            var occurrences = requirements.Any(requirement => SelectedOriginalSource(requirement).CompatibilityOccurrence != null)
                ? ValidateOriginalSourceOccurrences(tree, report, requirements, legacy) : null;
            if (occurrences == null) Require(report.OutputProgramCount - report.OriginalProgramCount == requirements.Length,
                "Original-SPS native globals have no complete positional source association.");
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[contract.PassIndex];
            var names = Items(pass, "m_NameIndices").ToDictionary(value => (long)Number(value, "second"), value => Get(value, "first").AsString);
            var declared = new Dictionary<string, Field>(StringComparer.Ordinal);
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Get(pass, stage), "m_SubPrograms");
                var domain = new HashSet<string>(records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                Require(classPrograms == null || classPrograms.TryGetValue(stage, out var retainedPrograms)
                    && retainedPrograms != null && retainedPrograms.Length != 0
                    && retainedPrograms.Distinct().Count() == retainedPrograms.Length,
                    "Original-SPS native class requires a complete unique selected stage program map.");
                var remaining = classPrograms == null ? null : new HashSet<int>(classPrograms[stage]);
                int selectedRecords = 0;
                for (int position = 0; position < records.Count; position++)
                {
                    var added = records[position]; var keys = Keywords(added, names, legacy);
                    if (!keys.Contains(SupportContract.Keyword) || !keys.Contains("STEREO_INSTANCING_ON")
                        || (classPrograms == null
                            ? !states.All(state => !domain.Contains(state.Key) || keys.Contains(state.Key) == state.Value)
                            : !classPrograms[stage].Contains(Number(added, "m_BlobIndex")))) continue;
                    selectedRecords++;
                    remaining?.Remove(Number(added, "m_BlobIndex"));
                    ShaderRuntimeRequirement requirement;
                    if (occurrences != null)
                        Require(occurrences.TryGetValue(Tuple.Create(0, contract.PassIndex, stage == "progVertex" ? 1 : 0, position), out requirement), "Original-SPS native group has no exact selected occurrence.");
                    else
                    {
                        int index = Number(added, "m_BlobIndex") - report.OriginalProgramCount;
                        Require(index >= 0 && index < requirements.Length, "Original-SPS native group has no positional source report.");
                        requirement = requirements[index];
                    }
                    var source = SelectedOriginalSource(requirement);
                    Require(requirement.OriginalInstanceSource == null || requirement.OriginalInstanceSource.InstanceStage == null
                        && requirement.OriginalInstanceSource.Arrays.Count == 0,
                        "Retained native material groups cannot replace an original instance-dependent stage or array.");
                    Require(source != null && source.StereoInstancing && source.Stage == (stage == "progVertex" ? 1 : 0)
                        && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex,
                        "Original-SPS native group has a mismatched selected source identity.");
                    var originals = records.Where(original => Number(original, "m_BlobIndex") == source.OriginalProgramIndex
                        && !Keywords(original, names, legacy).Contains(SupportContract.Keyword)
                        && MatchesOriginalSourceRecord(original, added, names, legacy, source)).ToArray();
                    Require(originals.Length != 0 && originals.All(original => original.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false))),
                        "Original-SPS native group lacks complete unchanged original/converted metadata proof.");
                    var sourceGroups = source.Buffers.Where(buffer => buffer.Layout.SourceBufferName == "$Globals").ToArray();
                    var metadata = Items(added, "m_ConstantBuffers").Where(buffer => Name(buffer, names) == "$Globals").ToArray();
                    Require(sourceGroups.Length == metadata.Length && metadata.Length <= 1, "Original-SPS native group report/declaration ownership differs.");
                    if (group == null)
                    {
                        // Absence is a selected-stage fact, not an empty substitute buffer.
                        // Prove it in both directions, including bindings with no declaration.
                        Require(sourceGroups.Length == 0 && metadata.Length == 0
                            && !Items(added, "m_ConstantBufferBindings").Any(binding => Name(binding, names) == "$Globals")
                            && originals.All(original => new[] { "m_ConstantBuffers", "m_ConstantBufferBindings" }
                                .All(bank => !Items(original, bank).Any(value => Name(value, names) == "$Globals"))),
                            "Original-SPS material-group absence differs from a selected original, added or reported stage.");
                        continue;
                    }
                    if (metadata.Length == 0) continue;
                    var bindings = Items(added, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == "$Globals").ToArray();
                    var native = sourceGroups[0]; var layout = native.Layout;
                    Require(!native.ContainsAdaptedInt32Eye && bindings.Length == 1 && Number(bindings[0], "m_Index") == native.Register
                        && Number(metadata[0], "m_Size") == layout.ByteSize && layout.ByteSize == group.Bytes
                        && Items(metadata[0], "m_MatrixParams").Count == 0 && Items(metadata[0], "m_StructParams").Count == 0,
                        "Original-SPS native material register, extent or unchanged non-eye layout differs.");
                    var fields = Items(metadata[0], "m_VectorParams").Select(field => ReadField(field, names, false, "$Globals", group.Bytes, true, NativeMaterialGroup.OriginalSpsGlobals)).ToArray();
                    Require(fields.Length == layout.Members.Count && fields.All(field => layout.Members.Count(member => SameNativeField(member.Parameter, field)) == 1),
                        "Original-SPS native material typed fields differ from the original report.");
                    foreach (var field in fields)
                    {
                        if (declared.TryGetValue(field.Name, out var previous)) Require(previous.Key == field.Key && previous.ArraySize == field.ArraySize, "Original-SPS native material field packing differs across selected stages.");
                        else declared.Add(field.Name, field);
                    }
                }
                Require(remaining == null || remaining.Count == 0, "Original-SPS native class lost an exact selected stage program.");
                Require(group != null || selectedRecords != 0,
                    "Original-SPS material-group absence requires an exact selected record in both stages.");
            }
            Require(group == null ? declared.Count == 0 : declared.Count == group.Fields.Length
                && group.Fields.All(field => declared.TryGetValue(field.Name, out var original)
                    && original.Key == field.Key && original.ArraySize == field.ArraySize),
                "Original-SPS native group union differs from its complete selected source declarations.");
        }

        internal static bool OriginalSpsNativeGlobalsShape(Buffer group)
        {
            if (group == null || group.Name != "$Globals" || group.Bytes <= 0 || group.Bytes > 65536 || group.Bytes % 16 != 0
                || group.DeferredOriginalInstancing || group.MergedDeclaredExtents || group.Fields.Length == 0
                || group.Fields.Any(field => string.IsNullOrEmpty(field.Name) || field.Type < 0 || field.Type > 1 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0
                    || field.Components < 1 || field.Components > 4 || field.Type == 1 && field.Components != 1
                    || field.Offset < 0 || field.Offset % 4 != 0 || field.Offset % 16 + field.Components * 4 > 16
                    || (long)field.Offset + field.Components * 4 > group.Bytes
                    || field.Name.StartsWith("unity_", StringComparison.Ordinal) || field.Name.StartsWith("_ShaderConversion_", StringComparison.Ordinal)
                    || PreviewMonoBindings.IsCurrentInput(field.Name, true))) return false;
            var ordered = group.Fields.OrderBy(field => field.Offset).ToArray();
            return ordered.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() == ordered.Length
                && ordered.Zip(ordered.Skip(1), (left, right) => left.Offset + left.Components * 4 <= right.Offset).All(value => value);
        }
    }
}
