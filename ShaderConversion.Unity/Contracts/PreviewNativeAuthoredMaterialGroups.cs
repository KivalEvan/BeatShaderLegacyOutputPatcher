using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal string[] NativeAuthoredMaterialGroups;
        internal bool HasLegacyFogEndpoints { get; private set; }

        internal bool IsLegacySceneVector(string buffer, Field field)
            => HasLegacyFogEndpoints && field.Type == 0 && field.Count == 1 && field.Rows == 0
                && field.Components == 4 && field.ArraySize == 0 && field.Offset == 0 && !field.RequiresUnreadProof
                && (buffer == "UnityFog" && field.Name == "unity_FogColor"
                    || buffer == "UnityPerFrame" && field.Name == "glstate_lightmodel_ambient");

        // A static source can mix Unity fog endpoints and ordinary Material values
        // in one native bank. Bind the endpoints on the private Material, never
        // replace the bank or claim an input exposed by the author.
        private static bool HasFogInputs(ShaderConversionReport report, IReadOnlyDictionary<string, int> properties)
        {
            if (properties.ContainsKey("unity_FogStart") || properties.ContainsKey("unity_FogEnd")
                || properties.ContainsKey("unity_FogColor") || properties.ContainsKey("glstate_lightmodel_ambient")) return false;
            bool start = false, end = false;
            foreach (var requirement in report.RuntimeRequirements)
            {
                if (requirement.Kind != "StaticMonoOriginalBuffer" || requirement.BindingName != "$Globals"
                    || requirement.NativeBuffer == null || requirement.NativeBuffer.SourceBufferName != "$Globals"
                    || requirement.SubShaderIndex != 0 || requirement.PassIndex != 0) continue;
                foreach (var member in requirement.NativeBuffer.Members)
                {
                    if (member.IsMaterialProperty) continue;
                    if (member.Parameter.Semantic == "unity_FogStart") start = true;
                    else if (member.Parameter.Semantic == "unity_FogEnd") end = true;
                    else return false;
                }
            }
            return start && end;
        }
        internal PreviewMaterialPassFamily NativeAuthoredMaterialOwnerFamily;
        internal bool NativeMixedMaterialGroupsDiagnostic;
        internal bool UsesNativeAuthoredMaterialGroups => NativeMaterialGlobals == NativeMaterialGroup.AuthoredGroups;
        internal bool RetainsNativeMaterialBuffer(string name) => OriginalSpiInstancedCamera != null && OriginalSpiInstancedCamera.Stages.SelectMany(stage => stage.Arrays).Any(array => array.SourceBufferName == name) || (UsesNativeAuthoredMaterialGroups
            ? NativeAuthoredMaterialGroups != null && NativeAuthoredMaterialGroups.Contains(name)
            : NativeMaterialGlobalsDiagnostic && name == "$Globals");

        /// <summary>Tests metadata eligibility for an ordinary converted Shader with exact original/added stage program associations.</summary>
        /// <param name="report">Converted report, or null.</param>
        /// <returns>Eligibility only; the family reader must still prove the complete source, selectors and authored groups.</returns>
        public static bool HasNativeAuthoredMaterialGroupReport(ShaderConversionReport report)
            => report != null && report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                && report.StageConversions.Count > 0 && report.OutputProgramCount - report.OriginalProgramCount == report.StageConversions.Count
                && report.StageConversions.All(stage => (stage.Stage == "Vertex" || stage.Stage == "Fragment")
                    && stage.OriginalProgramIndex.HasValue && stage.OriginalProgramIndex >= 0 && stage.OriginalProgramIndex < report.OriginalProgramCount
                    && stage.OriginalProgramSha256?.Length == 64 && stage.OutputProgramSha256?.Length == 64
                    && stage.OriginalInputs != null && !stage.OriginalInputs.Any(input => input.ConsumedMask != 0
                        && (input.SystemValue == 8 || input.Semantic.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))))
                && !report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null
                    || requirement.Original2021Source != null || requirement.Kind == "OriginalStereoModeSelection"
                    || requirement.ObjectInstancing != null || requirement.InstanceStage != null || requirement.OriginalInstanceSource != null
                    || requirement.OriginalMonoInstanceBank != null || requirement.Kind.StartsWith("OriginalProceduralParticle", StringComparison.Ordinal))
                && !PreviewCameraCaptureArtifact.DeclaresCapture(report);

        /// <summary>Reads an explicit static-renderer family retaining complete original named buffers of authored Material data.</summary>
        /// <param name="bytes">Verified converted artifact with the exact report member and Shader.</param>
        /// <param name="report">Complete ordinary MONO or structural SPS conversion report, with every added stage/program association.</param>
        /// <returns>A separate selector-guarded native static-renderer family; no native resources are allocated.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source/report, selector, layout or property typing is incomplete or conflicting.</exception>
        /// <exception cref="NotSupportedException">The source needs another topology, native input producer or object-instancing service.</exception>
        /// <remarks>Retained fields require exactly typed Material properties or their existing generated texture transforms.
        /// A complete mixed $Globals declaration may also retain native scalar controls with consistent serialized ownership.
        /// Original buffer names, complete contents and padding remain native-owned; no buffer is renamed or reconstructed. Other camera, view,
        /// resource and private-buffer policies keep their default checks. Rendering requires the complete controlled static DrawRenderer route,
        /// unchanged source properties and selectors, and existing renderer/slot/property-block guards. Resolve with the exact stored-owner getter
        /// and, where applicable, the existing checked tint-copy witness. Native group delivery still needs runtime verification.</remarks>
        public static PreviewMaterialPassFamily ReadNativeAuthoredMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report)
            => ReadNativeAuthoredMaterialGroupsFamily(bytes, report, null);

        internal static PreviewMaterialPassFamily ReadNativeAuthoredMaterialGroupsFamily(byte[] bytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
            => ReadNativeAuthoredMaterialGroupsFamily(bytes, report, snapshot, false);

        internal static PreviewMaterialPassFamily ReadEquivalentCameraSurfaceFamily(byte[] bytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot, bool timedSurface = false)
            => ReadNativeAuthoredMaterialGroupsFamily(bytes, report, snapshot, false,
                requireEquivalentCameraSurface: true, timedSurface: timedSurface);

        /// <summary>Reads complete native Material groups while deferring unsupported depth delivery to exact feature selection.</summary>
        /// <param name="bytes">Verified converted artifact retaining every source program, selector and local Material owner.</param>
        /// <param name="report">Complete ordinary source/stage association report for one primary pass.</param>
        /// <returns>An immutable feature family with at least one supported no-depth cohort; no native resources or values are supplied.</returns>
        /// <remarks>Every cohort must retain complete typed authored groups and a canonical object prefix. Only discovery of a fully typed
        /// depth cohort is deferred. Resolve rejects a selected depth cohort; effective Material/global keywords remain guarded until release.
        /// Exact native owners and complete controlled static renderer/submesh delivery are required independently. The strict group reader is unchanged.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">A source association, group, selector or primary topology is incomplete or conflicting.</exception>
        /// <exception cref="NotSupportedException">The source requires another topology, untyped input or unsupported producer.</exception>
        public static PreviewMaterialPassFamily ReadNativeAuthoredMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report)
            => ReadNativeAuthoredMaterialGroupsFamily(bytes, report, null, true);

        internal static PreviewMaterialPassFamily ReadNativeAuthoredMaterialFeatureFamily(byte[] bytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
            => ReadNativeAuthoredMaterialGroupsFamily(bytes, report, snapshot, true);

        private static PreviewMaterialPassFamily ReadNativeAuthoredMaterialGroupsFamily(byte[] bytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot, bool deferDepthSelection,
            bool requireEquivalentCameraSurface = false, bool timedSurface = false)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (!HasNativeAuthoredMaterialGroupReport(report))
                throw new NotSupportedException("Named authored groups require a complete ordinary converted source/stage association report.");
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(report.MonoToSpi == null || assets.file.Metadata.UnityVersion == report.MonoToSpi.SourceVersion,
                    "Named authored groups differ from their exact MONO source version.");
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1 && HasNoNonModifiableTextures(tree),
                    "Named authored groups require one complete primary pass without immutable texture overrides.");
                var pass = Items(subs[0], "m_Passes")[0];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && (!ReadSerializationSchema(tree).HasProceduralFlag || !Get(pass, "m_HasProceduralInstancingVariant").AsBool)
                    && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                    "Named authored groups require complete non-object-instanced vertex/fragment source stages.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                // A stored capability flag need not identify any executable object variant.
                // Prove actual selectors/consumed inputs independently; native Materials must still disable object instancing.
                Require(!new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms"))
                    .Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector)),
                    "Named authored groups retain an original object-instancing selector.");
                if (report.MonoToSpi != null) ValidateMonoFeatureAssociations(pass, report, legacy);
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                Require(!cohorts.RetainsInstancing, "Named authored groups have an original object-instancing selector.");
                var properties = ReadNativeMaterialPropertyTypes(parsed);
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Named authored groups have unsupported source property types.");
                bool mixed = report.RuntimeRequirements.Any(r => r.Kind == "StaticMonoRetainedMixedProps");
                var owners = mixed ? ReadStoredMaterialOwners(assets, manager, report.ShaderPathId) : null;
                ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, assets.file.Metadata.UnityVersion, properties,
                    mixedGroups: mixed, requireEquivalentCameraSurface: requireEquivalentCameraSurface, bigEndian: assets.file.Header.Endianness);
                bool noShadow = ProvesStandaloneMaterialOnlyMonoCamera(tree, pass, report);
                bool forceOffShadowless = ProvesFallbackOnlyForceOffShadowless(tree, parsed, pass, report, cohorts);
                bool supportedCohort = false;
                foreach (var states in cohorts.States)
                {
                    var contract = ReadTree(tree, report, legacy, 0, states);
                    if (mixed) QualifyNativeScalarControls(pass, legacy, states, contract, properties, owners);
                    contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
                    contract.RetainedNativePropertyTypes = properties;
                    contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties);
                    bool noDepth = !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth;
                    Require(IsNativeAuthoredMaterialGroups(contract) && PreviewMonoBindings.NativeStaticPrefix(contract)
                        && !contract.RequiresNativeGlobalArrayProvider && !contract.Original2021DiagnosticView
                        && (deferDepthSelection || noDepth),
                        "Named authored groups require complete typed Material groups and the canonical native object prefix without another native provider.");
                    if (requireEquivalentCameraSurface)
                        Require(contract.Textures.Length == 0 && (timedSurface ? CurrentMonoRainbowSurfaceRole.HasCurrentClock(contract)
                            : contract.Buffers.All(buffer => buffer.Fields.All(field =>
                                field.Name != "_Time" || field.UnreadByProgram || field.UnconsumedVarying))),
                            "Equivalent camera surface execution requires a resource-free cohort with its qualified clock inputs.");
                    supportedCohort |= noDepth && !contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture");
                }
                Require(!deferDepthSelection || supportedCohort, "Native authored feature discovery requires a complete no-depth cohort; depth delivery remains unsupported.");
                return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, Array.Empty<string>(),
                    nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups, nativePropertyTypes: properties,
                    retainOriginalInstancingCapability: mixed && HasNoObjectInstancingProgramsWithStereoCapability(tree, report),
                    nativeRendererPropertyBlocks: true, snapshot: snapshot, hasEquivalentCameraSurfaceSelectors: requireEquivalentCameraSurface,
                    hasNoShadowPassOrInputs: noShadow, suppressesForceOffShadowlessExecution: forceOffShadowless);
            });
        }

        // A force-off native-authored source still owns a named fallback. Its sole
        // authored pass is the only camera draw; a fallback ShadowCaster is never
        // submitted by the controlled DrawRenderer route or by a force-off source.
        // Admit only when the execution pass itself proves no shadow/lightmap input.
        private static bool ProvesFallbackOnlyForceOffShadowless(AssetTypeValueField tree, AssetTypeValueField parsed,
            AssetTypeValueField pass, ShaderConversionReport report, MaterialFeatureCohorts cohorts)
        {
            if (report.MonoToSpi != null || report.StructuralStageOccurrences != null
                || !ShaderDependencyRequirements.HasDeclarations(tree)) return false;
            var authored = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
            var primary = report.RuntimeRequirements.Where(requirement => requirement.Kind == "StaticMonoOriginalPassSelection").ToArray();
            if (authored.Length != 1 || authored[0].AuthoredSubshaderSelection is not { } selection
                || selection.AuthoredSubshaderCount != 1 || selection.AuthoredPasses.Count != 1
                || selection.AuthoredPasses[0].SubShaderIndex != 0 || selection.AuthoredPasses[0].PassIndex != 0
                || selection.AuthoredPasses[0].LightMode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) return false;
            var tags = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags");
            if (tags.Any(tag => Get(tag, "second").AsString.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))
                || !string.IsNullOrEmpty(ValueOrEmpty(Get(pass, "m_UseName"))) || !string.IsNullOrEmpty(ValueOrEmpty(Get(pass, "m_TextureName")))) return false;
            if (primary.Length != 1 || primary[0].SubShaderIndex != 0 || primary[0].PassIndex != 0
                || primary[0].BindingName.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) return false;
            if (cohorts.Features.Any(IsShadowOrLightmapSelector)) return false;
            foreach (var requirement in report.RuntimeRequirements)
            {
                if (requirement.PassIndex.HasValue && requirement.PassIndex != 0) continue;
                if (requirement.Kind.Contains("Shadow", StringComparison.OrdinalIgnoreCase)
                    || IsShadowOrLightmapSelector(requirement.BindingName)
                    || requirement.NativeTexture != null && IsShadowOrLightmapSelector(requirement.NativeTexture.BindingName)
                    || requirement.NativeBuffer != null && requirement.NativeBuffer.Members.Any(member => IsShadowOrLightmapSelector(member.Parameter.Semantic)))
                    return false;
            }
            return true;
        }

        private static string ValueOrEmpty(AssetTypeValueField field) => field == null || field.IsDummy ? "" : field.AsString;

        internal static bool IsShadowOrLightmapSelector(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.Contains("SHADOW", StringComparison.OrdinalIgnoreCase)
                || name.Equals("LIGHTMAP_ON", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("DIRLIGHTMAP", StringComparison.OrdinalIgnoreCase)
                || name.Equals("DYNAMICLIGHTMAP_ON", StringComparison.OrdinalIgnoreCase);
        }

        // The caller has already verified one physical VS/PS-only authored pass and
        // all original/added occurrences against the exact conversion result.
        private static bool ProvesStandaloneMaterialOnlyMonoCamera(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report)
        {
            var mono = report.MonoToSpi;
            if (mono == null || mono.Pass.SubShaderIndex != 0 || mono.Pass.PassIndex != 0 || mono.Pass.Lighting
                || !string.IsNullOrEmpty(mono.Pass.LightMode) || ShaderDependencyRequirements.HasDeclarations(tree)
                || !string.IsNullOrEmpty(Get(pass, "m_UseName").AsString) || !string.IsNullOrEmpty(Get(pass, "m_TextureName").AsString)
                || Items(Get(Get(pass, "m_State"), "m_Tags"), "tags").Any(tag =>
                    string.Equals(Get(tag, "first").AsString, "LightMode", StringComparison.OrdinalIgnoreCase)))
                return false;
            if (!mono.Variants.Any(variant => variant.Vertex) || !mono.Variants.Any(variant => !variant.Vertex)) return false;
            // The simple converter proves direct camera/object matrix reads in the
            // vertex stage and byte-identical material-only fragments. The unlit
            // Debris family keeps its byte-identical discard fragment and reads only
            // material and per-object values. Extra runtime obligations belong to
            // their existing lighting, draw or resource owners.
            bool materialOnly = mono.Variants.All(variant => variant.Vertex ? variant.StaticMatrixPair
                : variant.MaterialOnlyFragment && variant.FragmentProgramUnchanged);
            bool debris = !materialOnly && mono.Variants.All(variant => variant.Vertex ? variant.StaticMatrixPair
                : variant.FragmentProgramUnchanged && variant.UsesFragmentDiscard);
            if (!materialOnly && !debris) return false;
            bool stereoBinding = false, debrisBindings = false, debrisPassScheduling = false;
            foreach (var requirement in report.RuntimeRequirements)
            {
                if (requirement.Kind == "MonoToSpiNativeBinding" && requirement.BindingName == "UnityStereoViewBuffer"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0)
                { stereoBinding = true; continue; }
                if (requirement.Kind == "MaterialKeyword" && requirement.BindingName == SupportContract.Keyword
                    && !requirement.SubShaderIndex.HasValue && !requirement.PassIndex.HasValue)
                    continue;
                if (materialOnly && requirement.Kind == "OriginalTextureTransformDraw"
                    && requirement.BindingName == "Original2019_3TextureTransform"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0)
                    continue;
                if (debris && requirement.Kind == "MonoToSpiDebrisBindings" && requirement.BindingName == "UnityPerDraw"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0)
                { debrisBindings = true; continue; }
                if (debris && requirement.Kind == "MonoToSpiDebrisPassScheduling" && requirement.BindingName == "RenderTypeOpaque"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0)
                { debrisPassScheduling = true; continue; }
                return false;
            }
            return stereoBinding && (!debris || debrisBindings && debrisPassScheduling);
        }

        private static void ValidateAuthoredMaterialStageAssociations(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report, bool legacy, string version, IReadOnlyDictionary<string, int> properties, bool requireWholeShaderCoverage = true, bool mixedGroups = false, int passIndex = 0, bool retainTypedGlobals = false,
            bool requireEquivalentCameraSurface = false, bool bigEndian = false)
        {
            bool fogInputs = requireWholeShaderCoverage && passIndex == 0 && HasFogInputs(report, properties);
            var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Named authored groups differ from the complete physical program table.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var seen = new HashSet<int>(); var originals = new HashSet<int>();
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Get(pass, stage), "m_SubPrograms");
                if (requireEquivalentCameraSurface)
                    ProveEquivalentCameraSurfaceStage(records, names, programs, report, stage == "progVertex", bigEndian);
                foreach (var record in records)
                {
                    int index = Number(record, "m_BlobIndex");
                    Require(index >= 0 && index < programs.Length, "Named authored group record has no physical program.");
                    if (!Keywords(record, names, legacy).Contains(SupportContract.Keyword))
                    { Require(index < report.OriginalProgramCount, "An unmarked authored group record refers to an added program."); originals.Add(index); continue; }
                    int added = index - report.OriginalProgramCount;
                    Require(added >= 0 && added < report.StageConversions.Count && seen.Add(index), "Named authored group added occurrence is absent or ambiguous.");
                    var conversion = report.StageConversions[added];
                    int type = Number(record, "m_GpuProgramType"); bool vertex = stage == "progVertex";
                    Require(conversion.Stage == (vertex ? "Vertex" : "Fragment")
                        && (type == (vertex ? 15 : 17) || type == (vertex ? 16 : 18))
                        && conversion.VersionToken == ((vertex ? 0x10000u : 0u) | (type == (vertex ? 15 : 17) ? 0x40u : 0x50u)),
                        "Named authored group program stage/model differs from its exact report.");
                    var sourceRecords = records.Where(source => Number(source, "m_BlobIndex") == conversion.OriginalProgramIndex.Value
                        && !Keywords(source, names, legacy).Contains(SupportContract.Keyword)
                        && Number(source, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier")
                        && Number(source, "m_GpuProgramType") == type && SelectorsMatch(source, record, conversion.StereoInstancing)).ToArray();
                    Require(sourceRecords.Length > 0 && sourceRecords.Skip(1).All(source => source.WriteToByteArray(false).SequenceEqual(sourceRecords[0].WriteToByteArray(false))),
                        "Named authored group has no exact retained source selector/record.");
                    var original = sourceRecords[0];
                    Require(conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(Program(conversion.OriginalProgramIndex.Value))
                        && conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(Program(index)),
                        "Named authored group source/added DXBC hashes differ from their report associations.");
                    foreach (var buffer in Items(record, "m_ConstantBuffers"))
                    {
                        var raw = new Buffer { Name = Name(buffer, names), Bytes = Number(buffer, "m_Size"),
                            Fields = Items(buffer, "m_VectorParams").Select(field => ReadField(field, names, false, Name(buffer, names), Number(buffer, "m_Size"), nativeMaterialGroup: retainTypedGlobals ? NativeMaterialGroup.TypedGlobals : NativeMaterialGroup.None))
                                .Concat(Items(buffer, "m_MatrixParams").Select(field => ReadField(field, names, true, Name(buffer, names), Number(buffer, "m_Size")))).ToArray() };
                        if (buffer.Children.Any(child => child.FieldName == "m_StructParams") && Items(buffer, "m_StructParams").Count != 0
                            || !(IsNativeAuthoredMaterialGroup(raw, properties, fogInputs: fogInputs)
                                || mixedGroups && IsNativeMixedMaterialGroup(raw, properties, report, passIndex)
                                || retainTypedGlobals && raw.Name == "$Globals")) continue;
                        var sourceBuffers = Items(original, "m_ConstantBuffers").Where(source => Name(source, names) == raw.Name).ToArray();
                        var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == raw.Name).ToArray();
                        var sourceBindings = Items(original, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == raw.Name).ToArray();
                        Require(sourceBuffers.Length == 1 && bindings.Length == 1 && sourceBindings.Length == 1
                            && sourceBuffers[0].WriteToByteArray(false).SequenceEqual(buffer.WriteToByteArray(false))
                            && sourceBindings[0].WriteToByteArray(false).SequenceEqual(bindings[0].WriteToByteArray(false)),
                            "A retained authored group changes its complete original field layout or binding: " + raw.Name);
                    }
                }
            }
            Require(!requireWholeShaderCoverage || (seen.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.OutputProgramCount - report.OriginalProgramCount))
                && originals.SetEquals(Enumerable.Range(0, report.OriginalProgramCount))),
                "Named authored groups do not cover every original and added program association.");

            string[] Global(AssetTypeValueField record) => Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(value => names[(long)value.AsInt]).ToArray();
            string[] Local(AssetTypeValueField record) => legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(value => names[(long)value.AsInt]).ToArray();
            bool SelectorsMatch(AssetTypeValueField source, AssetTypeValueField added, bool stereo)
            {
                var keys = Global(source);
                if (keys.Any(key => key == "STEREO_INSTANCING_ON" || key == "STEREO_MULTIVIEW_ON")) return false;
                bool sourceSps = keys.Contains("UNITY_SINGLE_PASS_STEREO");
                if (sourceSps && !stereo) return false;
                var expected = sourceSps ? keys.Select(key => key == "UNITY_SINGLE_PASS_STEREO" ? "STEREO_INSTANCING_ON" : key)
                    : stereo ? keys.Concat(new[] { "STEREO_INSTANCING_ON" }) : keys;
                return expected.Concat(new[] { SupportContract.Keyword }).OrderBy(key => key, StringComparer.Ordinal)
                    .SequenceEqual(Global(added).OrderBy(key => key, StringComparer.Ordinal)) && Local(source).SequenceEqual(Local(added));
            }
            byte[] Program(int index) => ShaderMetadataAccess.ParseProgram(programs[index]).Dxbc;
        }

        private static void ProveEquivalentCameraSurfaceStage(IReadOnlyList<AssetTypeValueField> records,
            Dictionary<long, string> names, byte[][] programs, ShaderConversionReport report, bool vertex, bool bigEndian)
        {
            byte[] sourceProgram = null, sourceRecord = null, stereoProgram = null, stereoRecord = null;
            var originalIndices = new HashSet<int>();
            var stereoIndices = new HashSet<int>();
            foreach (var record in records)
            {
                int index = Number(record, "m_BlobIndex");
                Require(index >= 0 && index < programs.Length, "Camera surface selector has no stored program.");
                var global = Items(record, "m_GlobalKeywordIndices").Select(value => names[value.AsInt]).ToArray();
                bool stereo = index >= report.OriginalProgramCount;
                Require(Items(record, "m_LocalKeywordIndices").Count == 0 && global.Contains("DIRECTIONAL")
                    && global.Contains(SupportContract.Keyword) == stereo && global.Contains("STEREO_INSTANCING_ON") == stereo
                    && global.All(key => key == "DIRECTIONAL" || key == "LIGHTPROBE_SH" || key == "SHADOWS_SCREEN"
                        || vertex && key == "VERTEXLIGHT_ON" || stereo && (key == SupportContract.Keyword || key == "STEREO_INSTANCING_ON")),
                    "Camera surface selector is outside the known engine lighting labels.");
                var program = ShaderMetadataAccess.ParseProgram(programs[index]);
                Require(program.Keywords.SequenceEqual(global) && program.LocalKeywords.Length == 0
                    && ShaderMetadataAccess.EncodeProgram(program).AsSpan().SequenceEqual(programs[index]),
                    "Camera surface program envelope differs from its exact serialized selector.");
                program.Keywords = Array.Empty<string>();
                byte[] normalizedProgram = ShaderMetadataAccess.EncodeProgram(program);
                var normalized = record.Clone();
                Get(normalized, "m_BlobIndex").AsInt = 0;
                var selector = Get(normalized, "m_GlobalKeywordIndices");
                var values = selector.TemplateField.IsArray ? selector : Get(selector, "Array");
                values.Children = new List<AssetTypeValueField>();
                values.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(0));
                byte[] normalizedRecord = normalized.WriteToByteArray(bigEndian);
                if (stereo)
                {
                    Require(stereoIndices.Add(index), "Camera surface has ambiguous stereo stage records.");
                    Match(ref stereoProgram, ref stereoRecord, normalizedProgram, normalizedRecord);
                }
                else
                {
                    Require(originalIndices.Add(index), "Camera surface has ambiguous original stage records.");
                    Match(ref sourceProgram, ref sourceRecord, normalizedProgram, normalizedRecord);
                }
            }
            Require(originalIndices.Count > 0 && originalIndices.Count == stereoIndices.Count
                && originalIndices.SetEquals(stereoIndices.Select(index => report.StageConversions[index - report.OriginalProgramCount].OriginalProgramIndex ?? -1)),
                "Camera surface selector equivalence does not cover every original and stereo stage pair.");

            static void Match(ref byte[] expectedProgram, ref byte[] expectedRecord, byte[] program, byte[] record)
            {
                if (expectedProgram == null) { expectedProgram = program; expectedRecord = record; return; }
                Require(expectedProgram.AsSpan().SequenceEqual(program) && expectedRecord.AsSpan().SequenceEqual(record),
                    "Camera surface lighting selectors change executable or serialized binding metadata.");
            }
        }

        internal static string[] ReadNativeAuthoredMaterialGroupNames(PreviewMonoShaderContract contract,
            IReadOnlyDictionary<string, int> properties)
        {
            contract.HasLegacyFogEndpoints = contract.PassIndex == 0 && contract.PrimaryPassCount == 1
                && HasFogInputs(contract.Report, properties);
            var names = ArrayPool<string>.Shared.Rent(contract.Buffers.Length);
            try
            {
                int count = CollectNativeAuthoredMaterialGroupNames(contract, properties, names);
                if (contract.HasLegacyFogEndpoints)
                    Require(Array.IndexOf(names, "$Globals", 0, count) >= 0,
                        "Legacy fog inputs require a complete native material bank.");
                if (count == 0) return Array.Empty<string>();
                var result = new string[count];
                Array.Copy(names, result, count);
                return result;
            }
            finally { ArrayPool<string>.Shared.Return(names, clearArray: true); }
        }

        private HashSet<string> nativeTrailFields;

        private static int CollectNativeAuthoredMaterialGroupNames(PreviewMonoShaderContract contract,
            IReadOnlyDictionary<string, int> properties, string[] names)
        {
            int count = 0;
            foreach (var group in contract.Buffers)
            {
                var inputs = group.Name == "$Globals" ? contract.nativeTrailFields ?? contract.NativeCameraUnexposedInputs
                    : group.Name == "Props" ? contract.nativeTrailFields : null;
                bool qualified = contract.SourceControlGeometry != null
                    ? IsSourceControlMaterialGroup(group, properties, contract)
                    : IsNativeAuthoredMaterialGroup(group, properties, inputs,
                        group.Name == "$Globals" && contract.NativeCameraExecutionArtifact is OriginalSpiStaticCameraArtifact, contract.HasLegacyFogEndpoints, contract.UsesStaticMainLightColor);
                if (qualified) names[count++] = group.Name;
            }
            Array.Sort(names, 0, count, StringComparer.Ordinal);
            return count;
        }

        internal static PreviewMonoShaderContract[] ReadNativeAuthoredMaterialPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties, int selectedPass)
            => WithMaterialTree(bytes, report, (tree, assets, manager) => new[] {
                ReadNativeAuthoredMaterialPass(tree, assets, manager, report, states, properties, selectedPass) });

        private static PreviewMonoShaderContract ReadNativeAuthoredMaterialPass(AssetTypeValueField tree, AssetsFileInstance assets,
            AssetsManager manager, ShaderConversionReport report, IReadOnlyDictionary<string, bool> states,
            IReadOnlyDictionary<string, int> properties, int selectedPass, bool nativeTrail = false)
        {
            var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), selectedPass, states);
            contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract }, includeConsumedTextures: true);
            bool mixed = report.RuntimeRequirements.Any(r => r.Kind == "StaticMonoRetainedMixedProps");
            long[] storedIds = null;
            if (nativeTrail || mixed || Array.Exists(contract.Textures, IsOptionalGlobalAudioInput))
            {
                var owners = new Lazy<StoredMaterialOwner[]>(() => ReadStoredMaterialOwners(assets, manager, report.ShaderPathId));
                if (nativeTrail) QualifyNativeTrailInputs(contract, properties, owners.Value);
                if (mixed)
                {
                    var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[selectedPass];
                    QualifyNativeScalarControls(pass, UsesLegacyKeywordSchema(tree), states, contract, properties, owners.Value);
                }
                storedIds = Array.ConvertAll(owners.Value, owner => owner.PathId);
                ReadNativeLineTextureDefaults(contract, tree, assets, manager, owners);
                ReadOptionalNativeGlobalTextures(contract, tree, assets, manager, owners);
            }
            else ReadNativeLineTextureDefaults(contract, tree, assets, manager);
            QualifyNativeAuthoredMaterialContract(contract, tree, assets, manager, properties, storedIds);
            return contract;
        }

        private static void QualifyNativeTrailInputs(PreviewMonoShaderContract contract,
            IReadOnlyDictionary<string, int> properties, StoredMaterialOwner[] owners)
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            var textures = new HashSet<string>(StringComparer.Ordinal);
            var inputs = new HashSet<string>(StringComparer.Ordinal);
            var scalars = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in contract.Report.RuntimeRequirements)
            {
                if (r.SubShaderIndex != 0 || r.PassIndex != contract.PassIndex) continue;
                if (r.Kind == "UnadmittedOriginalTextureValue") textures.Add(r.BindingName);
                if (r.Kind == "NativeGlobalBuffer")
                    RequireSupported(contract.Buffers.Any(b => b.Name == r.NativeBuffer.SourceBufferName),
                        "An external particle bank is absent from the selected cohort.");
                if (r.Kind == "UnadmittedOriginalGlobalValue") inputs.Add(r.BindingName);
            }
            foreach (var group in contract.Buffers)
            {
                if (group.Name != "$Globals" && group.Name != "Props") continue;
                RequireSupported(IsNativeMixedMaterialGroup(group, properties, contract.Report, contract.PassIndex),
                    "Retained trail needs the unchanged source material layout: " + group.Name);
                foreach (var field in group.Fields)
                {
                    if (NativeGroupMaterialField(field, properties)) continue;
                    RequireSupported(!properties.ContainsKey(field.Name) && inputs.Contains(field.Name) && fields.Add(field.Name),
                        "Unexpected native particle field: " + field.Name);
                    if (field.Components == 1) scalars.Add(field.Name);
                    if (group.Name == "$Globals" || field.Name.EndsWith("_ST", StringComparison.Ordinal))
                        RequireSupported(group.Name == "$Globals" && field.Components == 4 && field.Name.EndsWith("_ST", StringComparison.Ordinal)
                            && textures.Contains(field.Name.Substring(0, field.Name.Length - 3)),
                            "Retained trail transform needs a paired external texture.");
                }
            }
            RequireSupported(fields.SetEquals(inputs) && textures.Count != 0 && owners.Length != 0,
                "Retained trail inputs disagree with the selected source and owners.");
            foreach (string name in textures)
                RequireSupported(!properties.ContainsKey(name) && fields.Contains(name + "_ST")
                    && contract.Textures.Any(t => t.Name == name && t.Dimension == 2)
                    && !PreviewMonoBindings.IsCurrentInput(name, true)
                    && !name.StartsWith("_Camera", StringComparison.Ordinal) && !name.StartsWith("_Grab", StringComparison.Ordinal)
                    && !name.StartsWith("_Shadow", StringComparison.Ordinal) && !name.StartsWith("_Light", StringComparison.Ordinal)
                    && !name.StartsWith("unity_", StringComparison.Ordinal), "Unexpected external trail texture: " + name);
            foreach (var texture in contract.Textures)
                RequireSupported(properties.ContainsKey(texture.Name) || textures.Contains(texture.Name), "Unowned native particle texture.");
            // Each slot keeps its own unchanged Material. A saved scalar on one
            // owner is not a default for a different owner that omitted it.
            inputs.UnionWith(textures);
            string conflict = NativeScalarOwnerConflict(owners, scalars, inputs);
            if (conflict != null) throw new NotSupportedException(conflict);
            contract.nativeTrailFields = fields;
        }

        private static void QualifyNativeScalarControls(AssetTypeValueField pass, bool legacy,
            IReadOnlyDictionary<string, bool> states, PreviewMonoShaderContract contract,
            IReadOnlyDictionary<string, int> properties, StoredMaterialOwner[] owners)
        {
            var names = ReadNativeMixedCameraGroupUnion(pass, contract.Report, legacy, states, contract, properties);
            Require(names.Length == 1 && names[0] == "$Globals", "A complete mixed global bank is required.");
            var fields = contract.Buffers.Single(b => b.Name == "$Globals").Fields;
            var scalars = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                if (NativeGroupMaterialField(field, properties)) continue;
                Require(field.Components == 1 && !properties.ContainsKey(field.Name), "Unsupported unexposed input " + field.Name);
                scalars.Add(field.Name);
            }
            Require(scalars.Count != 0 && owners.Length > 0, "A mixed scalar bank needs stored owners.");
            string conflict = NativeScalarOwnerConflict(owners, scalars);
            if (conflict != null) throw new System.IO.InvalidDataException(conflict);
            contract.NativeCameraUnexposedInputs = scalars;
        }

        private static string NativeScalarOwnerConflict(StoredMaterialOwner[] owners, HashSet<string> scalars,
            HashSet<string> trailInputs = null)
        {
            var stored = new HashSet<string>(StringComparer.Ordinal);
            // Static shared banks require the same saved names on every owner.
            // Individually bound trails may omit a scalar but cannot override a vector or texture.
            HashSet<string> expected = null;
            foreach (var owner in owners)
            {
                var saved = Get(owner.Tree, "m_SavedProperties");
                foreach (var bank in saved.Children)
                {
                    if (bank.FieldName != "m_Floats" && bank.FieldName != "m_Colors"
                        && bank.FieldName != "m_TexEnvs" && bank.FieldName != "m_Ints") continue;
                    foreach (var entry in Items(saved, bank.FieldName))
                    {
                        string name = Get(entry, "first").AsString;
                        if (!(trailInputs ?? scalars).Contains(name)) continue;
                        if (bank.FieldName != "m_Floats" || trailInputs != null && !scalars.Contains(name) || !stored.Add(name))
                            return "Conflicting scalar owner: " + name;
                        float value = Get(entry, "second").AsFloat;
                        if (float.IsInfinity(value) || float.IsNaN(value)) return "Non-finite authored scalar: " + name;
                    }
                }
                if (trailInputs == null)
                {
                    if (expected == null) expected = new HashSet<string>(stored, StringComparer.Ordinal);
                    else if (!expected.SetEquals(stored)) return "Inconsistent unexposed scalar owners.";
                }
                stored.Clear();
            }
            return null;
        }

        private static void QualifyNativeAuthoredMaterialContract(PreviewMonoShaderContract contract, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, IReadOnlyDictionary<string, int> properties, long[] storedIds = null)
        {
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
            contract.RetainedNativePropertyTypes = properties;
            contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties);
            contract.NativeRendererPropertyBlocks = true;
            // The shared helper reads only local Material-to-Shader PPtrs; it grants no Sprite or texture-default policy.
            contract.StoredMaterialOwners = storedIds ?? StoredSpriteMaterialOwners(assets, manager, contract.Report.ShaderPathId);
            // The aggregate flag may describe stored SPI records. Retain it only after
            // the complete selector/consumed-input proof excludes object instancing.
            contract.NativeAuthoredTrailHasNoObjectInstancingPrograms = HasNoObjectInstancingProgramsWithStereoCapability(tree, contract.Report);
            Require(IsNativeAuthoredMaterialGroups(contract) && PreviewMonoBindings.NativeStaticPrefix(contract)
                && !contract.RequiresNativeGlobalArrayProvider && !contract.RequiresCurrentCameraArrayDepth
                && !contract.Original2021DiagnosticView && !contract.LegacyParticleArrayDepth,
                "Selected authored native groups differ from the qualified static family.");
        }

        private static bool IsNativeAuthoredMaterialGroup(Buffer group, IReadOnlyDictionary<string, int> properties,
            ISet<string> unexposedInputs = null, bool retainLegacyScalarControls = false, bool fogInputs = false, bool lightColor = false)
        {
            // Existing engine/private buffer and current-input ownership is never replaced by this Material-only proof.
            if (PreviewMonoBindings.IsDiagnosticBuffer(group.Name) || group.DeferredOriginalInstancing || group.Bytes <= 0 || group.Bytes > 65536 || group.Bytes % 16 != 0 || group.Fields.Length == 0) return false;
            foreach (var field in group.Fields)
            {
                bool supplied = group.Name == "$Globals" && field.Components == 4 && field.Type == 0
                    && (fogInputs && (field.Name == "unity_FogStart" || field.Name == "unity_FogEnd")
                        || lightColor && field.Name == "_LightColor0");
                if (!supplied && (PreviewMonoBindings.IsCurrentInput(field.Name, true) || field.Name.StartsWith("unity_", StringComparison.Ordinal))
                    || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0 || field.Components < 1 || field.Components > 4
                    || field.Offset < 0 || field.Offset % 4 != 0 || field.Offset % 16 + field.Components * 4 > 16
                    || (long)field.Offset + field.Components * 4 > group.Bytes || field.RequiresUnreadProof) return false;
                // The original-SPI camera artifact retains the compiled bank and
                // property declarations. Unity continues to own these control words.
                if (supplied || retainLegacyScalarControls && IsLegacyScalarMaterialControl(field, properties)) continue;
                if (field.Type != 0) return false;
                bool property = properties.TryGetValue(field.Name, out int type)
                    && ((type == 0 || type == 1) || (type == 2 || type == 3) && field.Components == 1);
                if (property) continue;
                if (field.Components == 4 && field.Name.EndsWith("_ST", StringComparison.Ordinal)
                    && properties.TryGetValue(field.Name.Substring(0, field.Name.Length - 3), out int textureType) && textureType == 4) continue;
                if (unexposedInputs?.Contains(field.Name) != true) return false;
            }
            // One bit per four-byte field slot. Validated fields fit entirely inside one 16-byte row.
            Span<uint> occupied = stackalloc uint[(group.Bytes + 127) / 128];
            occupied.Clear();
            var names = ArrayPool<string>.Shared.Rent(group.Fields.Length);
            try
            {
                for (int i = 0; i < group.Fields.Length; i++)
                {
                    var field = group.Fields[i];
                    int word = field.Offset / 128;
                    uint mask = ((1u << field.Components) - 1) << ((field.Offset % 128) / 4);
                    if ((occupied[word] & mask) != 0) return false;
                    occupied[word] |= mask;
                    names[i] = field.Name;
                }
                Array.Sort(names, 0, group.Fields.Length, StringComparer.Ordinal);
                for (int i = 1; i < group.Fields.Length; i++)
                    if (string.Equals(names[i - 1], names[i], StringComparison.Ordinal)) return false;
                return true;
            }
            finally { ArrayPool<string>.Shared.Return(names, clearArray: true); }
        }

        private static bool IsLegacyScalarMaterialControl(Field field, IReadOnlyDictionary<string, int> properties)
            => IsLegacyIntegerMaterialField(field, properties) || field.Type == 2 && IsLegacyScalarProperty(field, properties);

        private static bool IsLegacyIntegerMaterialField(Field field, IReadOnlyDictionary<string, int> properties)
            => field.Type == 1 && IsLegacyScalarProperty(field, properties);

        private static bool IsLegacyScalarProperty(Field field, IReadOnlyDictionary<string, int> properties)
            => field.Components == 1 && properties.TryGetValue(field.Name, out int type)
                && (type == 2 || type == 3);

        internal static bool IsNativeAuthoredMaterialGroups(PreviewMonoShaderContract contract)
        {
            var expected = contract.NativeAuthoredMaterialGroups;
            var properties = contract.RetainedNativePropertyTypes;
            if (!contract.UsesNativeAuthoredMaterialGroups || !contract.HasNonInstancedViewer && contract.OriginalSpiInstancedCamera == null
                || properties == null || expected == null) return false;
            bool materialOnlyMono = contract.NativeCameraExecutionArtifact == null && contract.Report.MonoToSpi != null
                && contract.Report.MonoToSpi.Variants.Count != 0
                && contract.Report.MonoToSpi.Variants.All(variant => variant.Vertex
                    ? variant.StaticMatrixPair
                    : variant.MaterialOnlyFragment && variant.FragmentProgramUnchanged);
            if (expected.Length == 0 && !(contract.NativeCameraExecutionArtifact is OriginalSpiStaticCameraArtifact artifact
                    && artifact.OwnsExecutionContract(contract)
                    && contract.Buffers.All(buffer => buffer.Name == "UnityPerDraw" || PreviewMonoBindings.IsDiagnosticBuffer(buffer.Name))
                || materialOnlyMono
                    && contract.Buffers.All(buffer => buffer.Name == "UnityPerDraw" || PreviewMonoBindings.IsDiagnosticBuffer(buffer.Name))
                    && contract.Buffers.Any(buffer => buffer.Name == "UnityPerDraw"))) return false;
            if (contract.SourceControlGeometry == null && contract.NativeMixedMaterialGroupsDiagnostic)
                return expected.SequenceEqual(ReadNativeMixedMaterialGroupNames(contract, properties));

            var names = ArrayPool<string>.Shared.Rent(contract.Buffers.Length);
            try
            {
                int count = CollectNativeAuthoredMaterialGroupNames(contract, properties, names);
                if (count != expected.Length) return false;
                for (int i = 0; i < count; i++)
                    if (!string.Equals(names[i], expected[i], StringComparison.Ordinal)) return false;
                return true;
            }
            finally { ArrayPool<string>.Shared.Return(names, clearArray: true); }
        }

    }
}
