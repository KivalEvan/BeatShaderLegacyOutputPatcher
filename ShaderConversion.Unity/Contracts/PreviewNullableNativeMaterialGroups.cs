using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // A separate native ownership proof, not an authored-property or numeric-value provider.
    internal sealed class PreviewNullableNativeMaterialGroups
    {
        private readonly ShaderConversionReport report;
        private readonly int pass;
        private readonly long[] owners;
        private readonly Cohort[] cohorts;
        internal readonly string ShaderSha256;
        internal PreviewNullableNativeMaterialGroups(ShaderConversionReport report, int pass, long[] owners,
            string shaderSha256, IEnumerable<Tuple<IReadOnlyDictionary<string, bool>, PreviewMonoShaderContract>> cohorts)
        { this.report = report; this.pass = pass; this.owners = (long[])owners.Clone(); ShaderSha256 = shaderSha256;
            this.cohorts = cohorts.Select(value => new Cohort(value.Item1, value.Item2)).ToArray(); }

        internal sealed class Cohort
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
            internal bool Matches(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> selectedStates = null,
                bool allowAdditionalFeatureStates = false)
            {
                var selected = selectedStates ?? contract.MaterialPassSelection?.States;
                if (selected == null || (!allowAdditionalFeatureStates && selected.Count != states.Length)
                    || selected.Count < states.Length || contract.Buffers.Length != buffers.Length) return false;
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
        internal bool Owns(PreviewNativeParticleRoleRequest request)
            => request != null && request.StaticMaterialSlot && ReferenceEquals(request.Report, report)
                && request.MaterialFile == report.SerializedFile && owners.Contains(request.MaterialPathId);
        internal PreviewMonoShaderContract Bind(PreviewMonoShaderContract contract, Material source,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
        {
            if (getter == null) throw new System.IO.InvalidDataException("Nullable native groups require their exact stored Material getter.");
            var original = colorCopy?.Original ?? source;
            var selected = owners.Where(id => getter(id) == original).ToArray();
            if (selected.Length != 1 || !original || !source || original.shader != source.shader
                || source.enableInstancing || original.enableInstancing || getter(report.ShaderPathId) != source.shader
                || colorCopy != null && colorCopy.Material != source || !Matches(contract))
                throw new System.IO.InvalidDataException("Nullable native groups lost their exact local Material, Shader or selected cohort.");
            colorCopy?.Validate();
            UnityEngine.Object ExactOwner(long id)
            {
                if (!source || getter(report.ShaderPathId) != source.shader)
                    throw new System.IO.InvalidDataException("Nullable native groups lost their original Shader getter.");
                return getter(id);
            }
            var result = contract.WithStoredNativeMaterialFieldOwner(source.shader, original, ExactOwner,
                new PreviewStoredNativeMaterialFields(selected[0], contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields.Select(field => field.Name)));
            if (colorCopy != null) result = result.WithNativeMaterialColorCopy(colorCopy);
            result.NullableNativeMaterialGroups = this;
            return result;
        }
        private bool Matches(PreviewMonoShaderContract contract)
            => contract != null && ReferenceEquals(contract.Report, report) && contract.PassIndex == pass
                && contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals
                && contract.NativeRendererPropertyBlocks && PreviewMonoShaderContract.IsNativeTypedGlobals(contract)
                && PreviewMonoBindings.NativeStaticPrefix(contract) && contract.Capture == null && !contract.SinglePassNativeInputs
                && !contract.RequiresNativeGlobalArrayProvider && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && !contract.Original2021DiagnosticView && !contract.RetainsOriginalInstancingCapability
                && contract.NativeVariantSelection == null && cohorts.Any(cohort => cohort.Matches(contract));
        internal bool Validates(PreviewMonoShaderContract contract)
        {
            if (!Matches(contract) || contract.StoredNativeMaterialOwner == null
                || !owners.Contains(contract.StoredNativeMaterialOwner.Fields.Owner)) return false;
            contract.StoredNativeMaterialOwner.Validate();
            return !contract.StoredNativeMaterialOwner.Original.enableInstancing;
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNullableNativeMaterialGroups NullableNativeMaterialGroups;
        internal static bool HasNullableNativeMaterialGroups(PreviewMonoShaderContract contract)
            => contract.NullableNativeMaterialGroups?.Validates(contract) == true;

        internal static bool TryReadNativeNullableStaticMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (PreviewCameraCaptureArtifact.DeclaresCapture(report)) return false;
            if (!HasNativeMaterialGlobalReport(report) || report.StructuralStageOccurrences?.FormatVersion != 1)
                return TryReadNativeRendererAuthoredMaterialGroupsFamily(bytes, report, out family, snapshot)
                    || TryReadOriginalSpsNullableAuthoredGroups(bytes, report, out family, snapshot)
                    || TryReadNullableOriginalSpsMaterialGroups(bytes, report, out family, snapshot);
            try
            {
                var typed = ReadNativeMaterialGlobalsFamily(bytes, report, snapshot).WithNativeRendererPropertyBlocks();
                if (typed.CameraPassIndices.Count != 1)
                    throw new NotSupportedException("Nullable native groups require one ordinary camera pass.");
                int passIndex = typed.CameraPassIndices.Single();
                var proof = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var schema = ReadSerializationSchema(tree);
                    var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false);
                    var programs = layout.TargetPrograms.ToArray();
                    Require(ReadStructuralStageOccurrences(tree, assets, report, programs) != null,
                        "Nullable native groups require complete source/added occurrence provenance.");
                    var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[passIndex];
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    foreach (var occurrence in report.StructuralStageOccurrences.Stages.Where(value => value.SubShaderIndex == 0 && value.PassIndex == passIndex))
                    {
                        string stage = occurrence.Stage == "Vertex" ? "progVertex" : occurrence.Stage == "Fragment" ? "progFragment" : null;
                        Require(stage != null, "Nullable native groups require ordinary vertex/fragment occurrences.");
                        var records = Items(Get(pass, stage), "m_SubPrograms");
                        var original = records[occurrence.OriginalRecordIndex]; var added = records[occurrence.AddedRecordIndex];
                        foreach (string bank in new[] { "m_ConstantBuffers", "m_ConstantBufferBindings" })
                        foreach (string group in new[] { "$Globals", "UnityPerDraw" })
                        {
                            var before = Items(original, bank).Where(value => Name(value, names) == group).ToArray();
                            var after = Items(added, bank).Where(value => Name(value, names) == group).ToArray();
                            Require(before.Length <= 1 && before.Length == after.Length && (before.Length == 0
                                || before[0].WriteToByteArray(false).SequenceEqual(after[0].WriteToByteArray(false))),
                                "Nullable native groups change their complete original Material or object-prefix layout or register binding.");
                        }
                    }
                    var featureCohorts = ReadMaterialFeatureCohorts(pass, UsesLegacyKeywordSchema(tree));
                    if (featureCohorts.RetainsInstancing)
                        throw new NotSupportedException("Nullable native groups do not supply object-instancing capabilities.");
                    var cohorts = featureCohorts.States.Select(states => {
                        var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), passIndex, states, NativeMaterialGroup.TypedGlobals);
                        contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                        contract.NativeRendererPropertyBlocks = true;
                        Require(IsNativeTypedGlobals(contract) && PreviewMonoBindings.NativeStaticPrefix(contract),
                            "Nullable native groups lost a complete cohort or canonical native matrix prefix.");
                        return Tuple.Create(states, contract);
                    }).ToArray();
                    var owners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
                    Require(owners.Length != 0, "Nullable native groups have no exact local Material owners.");
                    foreach (long owner in owners)
                        ReadStoredNativeMaterialFields(tree, manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Material)
                            .Single(info => info.PathId == owner)), owner, cohorts.Select(value => value.Item2).ToArray());
                    return new PreviewNullableNativeMaterialGroups(report, passIndex, owners,
                        PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)), cohorts);
                });
                family = typed.WithNullableNativeMaterialGroups(proof);
                return true;
            }
            catch (NotSupportedException)
            { return TryReadNativeRendererAuthoredMaterialGroupsFamily(bytes, report, out family, snapshot)
                || TryReadNullableOriginalSpsMaterialGroups(bytes, report, out family, snapshot); }
        }

        private static bool TryReadOriginalSpsNullableAuthoredGroups(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            family = null;
            if (!HasOriginalSpsNativeMaterialReport(report)) return false;
            try
            {
                var selected = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                    if (subs.Count != 1 || !HasNoNonModifiableTextures(tree))
                        throw new NotSupportedException("Nullable original-SPS groups require one complete primary subshader without immutable texture overrides.");
                    var passes = Items(subs[0], "m_Passes"); bool legacy = UsesLegacyKeywordSchema(tree);
                    if (passes.Any(pass => Number(pass, "m_Type") != 0))
                        throw new NotSupportedException("Nullable original-SPS groups do not supply capture or UsePass ownership.");
                    var viewers = passes.Select((pass, index) => new { pass, index })
                        .Where(value => IsAssociatedCameraPass(value.pass, legacy)).ToArray();
                    if (viewers.Length != 1 || Number(viewers[0].pass, "m_ProgramMask") != 6
                        || ReadSerializationSchema(tree).HasProceduralFlag && Get(viewers[0].pass, "m_HasProceduralInstancingVariant").AsBool
                        || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(viewers[0].pass, stage), "m_SubPrograms").Count != 0))
                        throw new NotSupportedException("Nullable original-SPS groups require one ordinary vertex/fragment camera pass.");
                    var pass = viewers[0].pass; int index = viewers[0].index;
                    var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                    if (cohorts.RetainsInstancing)
                        throw new NotSupportedException("Nullable original-SPS groups do not supply object-instancing selectors.");
                    var proof = ReadNativeRendererMaterialGroupProof(tree, assets, manager, report, new[] { index }, false, true);
                    foreach (var states in cohorts.States)
                    {
                        var contract = ReadTree(tree, report, legacy, index, states, NativeMaterialGroup.OriginalSpsGlobals);
                        if (!contract.OriginalSpsView || contract.CurrentCameraViewport0Diagnostic
                            || !OriginalSpsNativeGlobalsShape(contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals")))
                            throw new NotSupportedException("Nullable original-SPS groups require their existing scalar/vector current-camera source profile.");
                        QualifyOriginalSpsNativeGlobals(tree, contract, states, legacy);
                    }
                    // Reuse exact source/added selector, DXBC, complete group and binding
                    // associations before composing the existing native static owner.
                    ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy,
                        assets.file.Metadata.UnityVersion, proof.Properties, requireWholeShaderCoverage: false);
                    return Tuple.Create(index, proof);
                });
                family = new PreviewMaterialPassFamily(bytes, report, new[] { selected.Item1 }, selected.Item2.Features, Array.Empty<string>(),
                    nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups, nativePropertyTypes: selected.Item2.Properties,
                    nativeRendererPropertyBlocks: true, snapshot: snapshot);
                return true;
            }
            catch (NotSupportedException) { return false; }
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private PreviewNullableNativeMaterialGroups nullableNativeMaterialGroups;
        internal PreviewMaterialPassFamily WithNullableNativeMaterialGroups(PreviewNullableNativeMaterialGroups proof)
        { var copy = (PreviewMaterialPassFamily)MemberwiseClone(); copy.nullableNativeMaterialGroups = proof; return copy; }
        internal bool OwnsNullableNativeMaterialRole(PreviewNativeParticleRoleRequest request)
            => (nullableNativeMaterialGroups == null || nullableNativeMaterialGroups.Owns(request))
                && (NullableOriginalSpsMaterialGroups == null || NullableOriginalSpsMaterialGroups.Owns(request));
    }
}
