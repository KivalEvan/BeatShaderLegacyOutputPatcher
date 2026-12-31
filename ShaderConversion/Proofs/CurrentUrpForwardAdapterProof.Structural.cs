using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class CurrentUrpForwardAdapterProof
    {
        /// <summary>Current main-light color in the separately adapted lighting bank, at the former unoccluded-selector address.</summary>
        public const string StructuralMainColorFieldName = "_SC_CurrentUrpMainColor";
        private HashSet<Tuple<int, int>> structuralPairs;
        private ShaderRuntimeRequirement[] structuralReflection;
        /// <summary>True only for the separate structural, realtime, unshadowed, no-proxy-volume camera derivative.</summary>
        /// <remarks>Every affecting shadow demand and additional-light role remains unsupported, including original caster demand.</remarks>
        public bool UsesStructuralUnshadowedInputs => structuralPairs != null;

        /// <summary>Creates a distinct engine-migration derivative from complete structural append-occurrence provenance.</summary>
        /// <remarks>This is independent of OriginalSpiSource preservation and never manufactures its receipt.
        /// Only authenticated directional/SH/no-screen-shadow Standard-layout cohorts are projected. Source programs,
        /// Materials, BRDF instructions, all other passes and their unsupplied runtime roles remain retained.</remarks>
        public static CurrentUrpForwardAdapterProof CreateStructuralUnshadowed(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex)
            => CreateStructuralUnshadowedCore(converted, report, version, passIndex, StructuralCurrentInput.Standard);

        private enum StructuralCurrentInput { Standard, Material }
        private static CurrentUrpForwardAdapterProof CreateStructuralUnshadowedCore(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex, StructuralCurrentInput input)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                var source = converted.Clone(); var target = converted.Clone();
                var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer, "Structural current forward requires its complete editor-schema source");
                var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
                VerifyStructuralReplay(source, report, version, programs);
                var passes = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                var authoredCount = report.RuntimeRequirements.SingleOrDefault(requirement => requirement.AuthoredSubshaderSelection != null)
                    ?.AuthoredSubshaderSelection.AuthoredSubshaderCount ?? Items(Field(source, "m_ParsedForm"), "m_SubShaders").Count;
                // Serialized authored scope only. A native Shader may expose additional
                // fallback SubShaders; this camera projection never grants their execution.
                var authoredSubs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
                for (int subIndex = 0; subIndex < authoredCount; subIndex++)
                for (int roleIndex = 0; roleIndex < Items(authoredSubs[subIndex], "m_Passes").Count; roleIndex++)
                {
                    var authoredPass = Items(authoredSubs[subIndex], "m_Passes")[roleIndex];
                    var modes = Items(Field(Field(authoredPass, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(tag => Text(tag, "second").ToUpperInvariant()).ToArray();
                    bool retainedMeta = modes.Length == 1 && modes[0] == "META" && report.RuntimeRequirements.Any(requirement =>
                        requirement.Kind == "LegacyMetaPassProducer" && requirement.SubShaderIndex == subIndex && requirement.PassIndex == roleIndex);
                    Require(Number(authoredPass, "m_Type") == 0 && modes.Length == 1
                        && (new[] { "FORWARDBASE", "FORWARDADD", "SHADOWCASTER", "DEFERRED" }.Contains(modes[0]) || retainedMeta),
                        "Structural current camera projection cannot exclude an unknown authored source role at " + subIndex + ":" + roleIndex
                        + " (" + string.Join(",", modes) + ")");
                }
                Require(passIndex >= 0 && passIndex < passes.Count, "Structural current forward pass is outside its source");
                var pass = passes[passIndex];
                Require(Number(pass, "m_Type") == 0 && !ShaderSerializationSchema.ProceduralInstancing(pass)
                    && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Field(pass, stage), "m_SubPrograms").Count == 0)
                    && Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Count(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                        && Text(tag, "second").Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)) == 1,
                    "Structural current forward requires one explicit ordinary primary ForwardBase VS/PS pass");
                var names = Items(pass, "m_NameIndices").ToDictionary(item => Number(item, "second"), item => Text(item, "first"));
                string Name(long index) => names[index];
                var properties = Items(Field(Field(source, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                    .ToDictionary(property => Text(property, "m_Name"), StringComparer.Ordinal);
                Require(!properties.ContainsKey(StructuralMainColorFieldName), "Structural current color cannot replace an authored property");
                var all = report.StructuralStageOccurrences.Stages.Where(item => item.SubShaderIndex == 0 && item.PassIndex == passIndex
                    && item.StereoInstancing && (item.Stage == "Vertex" || item.Stage == "Fragment")).ToArray();
                AssetTypeValueField Record(StructuralShaderStageOccurrence item, bool added)
                    => Items(Field(pass, item.Stage == "Vertex" ? "progVertex" : "progFragment"), "m_SubPrograms")
                        [added ? item.AddedRecordIndex : item.OriginalRecordIndex];
                string[] Keys(AssetTypeValueField record, string field = null)
                    => record.Children.Where(child => field == null
                        ? new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" }.Contains(child.FieldName)
                        : child.FieldName == field).SelectMany(child => Items(record, child.FieldName)).Select(Number).Select(Name).ToArray();
                bool Eligible(StructuralShaderStageOccurrence item)
                {
                    var keys = new HashSet<string>(Keys(Record(item, false)), StringComparer.Ordinal);
                    return keys.Contains("DIRECTIONAL") && keys.Contains("LIGHTPROBE_SH") && keys.Contains("UNITY_SINGLE_PASS_STEREO")
                        && !keys.Overlaps(new[] { "STEREO_CUBEMAP_RENDER_ON", "SHADOWS_SCREEN", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT", "VERTEXLIGHT_ON",
                            "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON", "LIGHTMAP_SHADOW_MIXING",
                            "SHADOWS_SHADOWMASK", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "FOG_EXP2" });
                }
                var selected = all.Where(Eligible).ToArray();
                var vertices = selected.Where(item => item.Stage == "Vertex").ToArray();
                var pixels = selected.Where(item => item.Stage == "Fragment").ToArray();
                Require(vertices.Length != 0 && pixels.Length != 0
                    && selected.Select(item => Tuple.Create(item.Stage, item.OriginalProgramIndex)).Distinct().Count() == selected.Length,
                    "Structural current forward requires unique complete directional/SH/unshadowed source occurrences");
                Dictionary<StructuralShaderStageOccurrence, LegacyStandardLightingProfile> profiles = null;
                if (input == StructuralCurrentInput.Standard)
                {
                    profiles = selected.ToDictionary(item => item, item => LegacyStandardLightingProfile.CreateIfPresent(Record(item, false),
                        item.Stage == "Vertex" ? 1 : 0, true, false, version, pass, Name, properties));
                    Require(profiles.Values.All(profile => profile?.Lighting != null && profile.Shadows == null),
                        "Structural current forward requires exact qualified Standard lighting/material/resource layouts");
                }
                var materialNativeInputs = input == StructuralCurrentInput.Material ? new HashSet<string>(StringComparer.Ordinal) : null;
                bool Compatible(StructuralShaderStageOccurrence vertex, StructuralShaderStageOccurrence pixel)
                {
                    if (Number(Record(vertex, false), "m_ShaderHardwareTier") != Number(Record(pixel, false), "m_ShaderHardwareTier")) return false;
                    foreach (string field in schema.EntrySize == 8 ? new[] { "m_KeywordIndices" } : new[] { "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    {
                        var common = new HashSet<string>(all.Where(item => item.Stage == "Vertex").SelectMany(item => Keys(Record(item, false), field)), StringComparer.Ordinal);
                        common.IntersectWith(all.Where(item => item.Stage == "Fragment").SelectMany(item => Keys(Record(item, false), field)));
                        if (!Keys(Record(vertex, false), field).Where(common.Contains).OrderBy(value => value, StringComparer.Ordinal)
                            .SequenceEqual(Keys(Record(pixel, false), field).Where(common.Contains).OrderBy(value => value, StringComparer.Ordinal))) return false;
                    }
                    return true;
                }
                var pairs = vertices.SelectMany(vertex => pixels.Where(pixel => Compatible(vertex, pixel)).Select(pixel => Tuple.Create(vertex, pixel))).ToArray();
                Require(selected.All(item => pairs.Any(pair => pair.Item1 == item || pair.Item2 == item)),
                    "Structural current forward selected stage lacks its exact compatible source partner");
                var targetPass = Items(Items(Field(target, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[passIndex];
                long Index(string name)
                {
                    var existing = names.Where(pair => pair.Value == name).ToArray();
                    if (existing.Length == 1) return existing[0].Key;
                    long value = names.Keys.Max() + 1; Require(value <= ushort.MaxValue, "Structural current name table is full");
                    names.Add(value, name); AppendPair(Array(Field(targetPass, "m_NameIndices")), name, (int)value); return value;
                }
                var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray();
                var reflections = new List<RuntimeNativeBufferPlan>();
                foreach (var item in selected)
                {
                    int stage = item.Stage == "Vertex" ? 1 : 0;
                    var originalRecord = Record(item, false); var addedRecord = Record(item, true);
                    var originalProgram = UnityProgram.Parse(programs[item.OriginalProgramIndex]);
                    var generated = UnityProgram.Parse(programs[item.AddedProgramIndex]);
                    var layout = OriginalSpiPipelineSourceLayout.Read(originalRecord, Name, stage, true, false, false, originalProgram.Dxbc);
                    var lighting = input == StructuralCurrentInput.Material
                        ? ReadStructuralMaterialLighting(originalRecord, stage, layout, Name, properties, version, materialNativeInputs)
                        : profiles[item].Lighting;
                    var edit = new BufferBindingEdit { SourceName = lighting.BindingName, TargetName = "UnityLighting", TargetSize = lighting.ByteSize };
                    var allowed = stage == 1 ? new[] { "$Globals", "UnityLighting", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                        : input == StructuralCurrentInput.Material
                            ? new[] { "$Globals", "UnityPerCamera", "UnityLighting", "UnityStereoGlobals", "UnityStereoEyeIndex", "UnityReflectionProbes", "UnityProbeVolume" }
                            : new[] { "$Globals", "UnityLighting", "UnityReflectionProbes", "UnityProbeVolume" };
                    Require(layout.Buffers.All(bank => allowed.Contains(bank.Layout.SourceBufferName)),
                        "Structural current forward has another native bank requiring an independent engine migration");
                    if (stage == 0)
                    {
                        if (input == StructuralCurrentInput.Material)
                            RequireStructuralMaterialFragmentMigrationBoundary(originalRecord, addedRecord, Name, lighting);
                        else
                            RequirePreserved(originalProgram.Dxbc.SequenceEqual(generated.Dxbc),
                                "Structural unshadowed fragment must be byte-identical before its separate engine migration");
                        var globals = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "$Globals");
                        var light = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "UnityLighting");
                        var volume = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "UnityProbeVolume");
                        RuntimeBufferParameter Vector(OriginalSpsSourceBuffer bank, string name, int offset)
                        {
                            var parameter = bank.Layout.Members.Single(member => member.Parameter.Semantic == name).Parameter;
                            Require(parameter.NumericType == UnityShaderNumericType.Float32 && parameter.ComponentCount == 4
                                && parameter.MatrixRows == 0 && parameter.ArrayCount == 0 && parameter.ByteOffset == offset,
                                "Structural current native field has another exact layout: " + name);
                            return parameter;
                        }
                        int colorOffset = input == StructuralCurrentInput.Material
                            ? globals.Layout.Members.Single(member => member.Parameter.Semantic == "_LightColor0").Parameter.ByteOffset : 32;
                        var color = Vector(globals, "_LightColor0", colorOffset); Vector(light, "_WorldSpaceLightPos0", 0);
                        Vector(light, "unity_OcclusionMaskSelector", 736); Vector(volume, "unity_ProbeVolumeParams", 0);
                        Require(light.Layout.ByteSize == 768 && volume.Layout.ByteSize == 112
                            && !layout.Textures.Any(texture => texture.BindingName == "_ShadowMapTexture"),
                            "Structural unshadowed current family has a shadow resource or another source lighting/proxy bank");
                        var proxy = layout.Textures.Single(texture => texture.BindingName == "unity_ProbeVolumeSH");
                        Require(proxy.UnityDimension == 3, "Structural current proxy declaration is not its exact retained 3D resource");
                        generated.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptStructuralUnshadowed(generated.Dxbc, layout.Plan,
                            new D3D11CurrentUrpForwardAdapter.Addresses { ColorBuffer = globals.Register, ColorRow = color.ByteOffset / 16,
                                LightBuffer = light.Register, LightRow = 0, SelectorBuffer = light.Register, SelectorRow = 46,
                                Volume = volume.Register, VolumeTexture = proxy.Register });
                        edit.ParameterNames.Add("unity_OcclusionMaskSelector", StructuralMainColorFieldName);
                        var reflectionBindings = new Original2021StagePlan(layout.Plan.Stage, layout.Plan.Stereo, layout.Plan.Buffers,
                            layout.Plan.Textures, layout.Plan.Samplers, layout.Plan.StereoBuffer, layout.Plan.StereoBanks,
                            layout.Plan.BaseBuffer, layout.Plan.StructuredBufferRegister, layout.Plan.StructuredBufferByteStride);
                        ReadReflectionSamplers(originalProgram.Dxbc, generated.Dxbc, reflectionBindings, layout.Textures, layout.Samplers);
                        if (input == StructuralCurrentInput.Material)
                            foreach (var eye in layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "UnityStereoEyeIndex"))
                                D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(generated.Dxbc, stage, eye.Register);
                        reflections.Add(layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "UnityReflectionProbes").Layout);
                    }
                    else
                    {
                        var eye = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "UnityStereoEyeIndex");
                        D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(generated.Dxbc, 1, eye.Register);
                        Require(!Items(addedRecord, "m_ConstantBuffers").Any(bank => Name(Number(bank, "m_NameIndex")) == "UnityPerCamera"),
                            "Structural unshadowed vertex unexpectedly consumes the camera-screen projection-sign bank");
                    }
                    generated.Bindings = UnityBindings.Rewrite(generated, addedRecord, Name, new[] { edit }, new HashSet<string>());
                    var targetRecord = Items(Field(targetPass, stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms")[item.AddedRecordIndex];
                    var group = Items(targetRecord, "m_ConstantBuffers").Single(bank => Name(Number(bank, "m_NameIndex")) == edit.SourceName);
                    var binding = Items(targetRecord, "m_ConstantBufferBindings").Single(bank => Number(bank, "m_NameIndex") == Number(group, "m_NameIndex"));
                    SetNumber(Field(group, "m_NameIndex"), Index("UnityLighting")); SetNumber(Field(binding, "m_NameIndex"), Index("UnityLighting"));
                    if (stage == 0) SetNumber(Field(Items(group, "m_VectorParams").Single(field => Name(Number(field, "m_NameIndex")) == "unity_OcclusionMaskSelector"), "m_NameIndex"), Index(StructuralMainColorFieldName));
                    RequirePreserved(UnityBindings.Rewrite(generated, targetRecord, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(generated.Bindings),
                        "Structural current derivative envelope/metadata differ");
                    output[item.AddedProgramIndex] = generated.Encode();
                }
                Require(reflections.Count != 0 && reflections.All(bank => bank.LayoutId == reflections[0].LayoutId),
                    "Structural current reflection fields differ across selected feature cohorts");
                RequirePreserved(output.Take(report.OriginalProgramCount).Zip(programs, (a, b) => a.SequenceEqual(b)).All(same => same),
                    "Structural current engine migration changed an original program");
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
                var result = new CurrentUrpForwardAdapterProof(source, target, report, version, passIndex,
                    pixels.Select(item => item.AddedProgramIndex).ToArray(), vertices.Select(item => item.AddedProgramIndex).ToArray(),
                    selected.ToDictionary(item => Tuple.Create(item.Stage == "Vertex" ? 1 : 0, item.OriginalProgramIndex), item => item.AddedProgramIndex));
                result.structuralPairs = new HashSet<Tuple<int, int>>(pairs.Select(pair => Tuple.Create(pair.Item1.AddedProgramIndex, pair.Item2.AddedProgramIndex)));
                if (materialNativeInputs != null)
                {
                    materialNativeInputs.Add(StructuralMainColorFieldName);
                    result.structuralMaterialNativeInputs = materialNativeInputs.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                }
                result.structuralReflection = new[] { new ShaderRuntimeRequirement("NativeReflectionProbeBuffer", "UnityReflectionProbes",
                    "Actual current RendererList retains the authenticated source reflection bank; historical native admission remains held.", 0, passIndex, nativeBuffer: reflections[0]) }
                    .Concat(new[] { "unity_SpecCube0", "unity_SpecCube1" }.Select(name => new ShaderRuntimeRequirement("NativeReflectionProbeTexture", name,
                        "Actual current renderer-selected native Cube and sampler, retaining the source resource arithmetic.", 0, passIndex,
                        nativeTexture: new RuntimeNativeTexturePlan(name, 4, "Current native renderer reflection cube, without a CPU replacement.")))).ToArray();
                return result;
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static long RestoreStructuralReplaySourceNames(AssetTypeValueField pass, Dictionary<long, string> names, string authoredPassHash)
        {
            var nameArray = Array(Field(pass, "m_NameIndices"));
            var records = nameArray.Children;
            var arrayValue = nameArray.Value;
            RequirePreserved(names.Keys.All(index => index >= 0) && names.Values.Distinct(StringComparer.Ordinal).Count() == names.Count,
                "Structural current source has duplicate or invalid name identities");
            var spi = names.Where(pair => pair.Value == "STEREO_INSTANCING_ON").ToArray();
            var compatibility = names.Where(pair => pair.Value == "ASSET_PIPELINE_COMPATIBILITY").ToArray();
            RequirePreserved(spi.Length == 1 && compatibility.Length == 1 && spi[0].Key < compatibility[0].Key,
                "Structural current source lacks its exact SPI/compatibility name identities");
            long spiIndex = spi[0].Key, compatibilityIndex = compatibility[0].Key;
            // SPI can be an authored selector reused by structural coexistence. Only the
            // compatibility marker is always generated; an adjacent SPI name may also be new.
            var candidates = spiIndex + 1 == compatibilityIndex ? new[] { spiIndex, compatibilityIndex } : new[] { compatibilityIndex };
            var qualified = new List<long>();
            foreach (long boundary in candidates)
            {
                var suffix = names.Keys.Where(index => index >= boundary).OrderBy(index => index).ToArray();
                if (names.Keys.Where(index => index < boundary).DefaultIfEmpty(-1).Max() != boundary - 1
                    || suffix.Where((index, at) => index != boundary + at).Any()
                    || !StructuralReplaySourceReferencesBelow(pass, boundary)) continue;
                if (authoredPassHash != null)
                {
                    // The pass belongs to the private replay tree. Only this array differs between candidates.
                    try
                    {
                        Replace(nameArray, records.Where(pair => Number(pair, "second") < boundary).ToList());
                        if (Hash(pass.WriteToByteArray(false)) != authoredPassHash) continue;
                    }
                    finally
                    {
                        nameArray.Children = records;
                        nameArray.Value = arrayValue;
                    }
                }
                qualified.Add(boundary);
            }
            // With no whole-pass witness, keep the established generated-pair boundary
            // unless a retained source reference proves that SPI was authored.
            long selected = authoredPassHash == null && qualified.Count == 2 ? spiIndex : qualified.Count == 1 ? qualified[0] : -1;
            RequirePreserved(selected >= 0 && (authoredPassHash == null || qualified.Count == 1),
                "Structural current source cannot recover one exact authored/generated name boundary");
            Replace(nameArray, records.Where(pair => Number(pair, "second") < selected).ToList());
            return selected;
        }

        private static bool StructuralReplaySourceReferencesBelow(AssetTypeValueField field, long boundary)
        {
            if (field.FieldName == "m_NameIndices") return true;
            if (field.FieldName == "m_NameIndex") return Number(field) >= 0 && Number(field) < boundary;
            if (field.FieldName == "m_KeywordIndices" || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                return Array(field).Children.All(value => Number(value) >= 0 && Number(value) < boundary);
            return field.Children.All(child => StructuralReplaySourceReferencesBelow(child, boundary));
        }

        private static Dictionary<(int, int), Dictionary<long, long>> VerifyStructuralReplayNameMaps(
            AssetTypeValueField converted, AssetTypeValueField replayed,
            IReadOnlyDictionary<(int, int), (long Boundary, OriginalAuthoredShaderPassData VerifiedWitness)> sourceBoundaries)
        {
            var remaps = new Dictionary<(int, int), Dictionary<long, long>>();
            var actualSubs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
            var replayedSubs = Items(Field(replayed, "m_ParsedForm"), "m_SubShaders");
            RequirePreserved(actualSubs.Count == replayedSubs.Count, "Structural current replay changed its full SubShader name scope");
            for (int sub = 0; sub < actualSubs.Count; sub++)
            {
                var actualPasses = Items(actualSubs[sub], "m_Passes"); var replayedPasses = Items(replayedSubs[sub], "m_Passes");
                RequirePreserved(actualPasses.Count == replayedPasses.Count, "Structural current replay changed its full pass name scope");
                for (int pass = 0; pass < actualPasses.Count; pass++)
                {
                    var actualNames = Items(actualPasses[pass], "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    var expectedNames = Items(replayedPasses[pass], "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    long boundary = sourceBoundaries.TryGetValue((sub, pass), out var found) ? found.Boundary : long.MaxValue;
                    RequirePreserved(actualNames.Count == expectedNames.Count && actualNames.Values.Distinct(StringComparer.Ordinal).Count() == actualNames.Count
                        && expectedNames.Values.Distinct(StringComparer.Ordinal).Count() == expectedNames.Count
                        && new HashSet<string>(actualNames.Values, StringComparer.Ordinal).SetEquals(expectedNames.Values)
                        && actualNames.Where(pair => pair.Key < boundary).All(pair => expectedNames.TryGetValue(pair.Key, out string name) && name == pair.Value),
                        "Structural current replay changed authored names or lacks the complete generated-name suffix");
                    var actualIndices = actualNames.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
                    remaps.Add((sub, pass), expectedNames.ToDictionary(pair => pair.Key, pair => actualIndices[pair.Value]));
                }
            }
            return remaps;
        }

        internal static ShaderConversionReport VerifyStructuralReplay(AssetTypeValueField converted, ShaderConversionReport report, string version, byte[][] programs)
        {
            using var measurement = ShaderConversion.Core.ConversionMeasurements.BeginSpan("preparation.proof.structural-replay");
            var proof = report.StructuralStageOccurrences;
            RequirePreserved(proof != null && proof.FormatVersion == 1 && proof.SourceUnityVersion == version
                && report.OriginalProgramCount > 0 && programs.Length == report.OutputProgramCount
                && proof.Stages.Count == report.StageConversions.Count && proof.Stages.Count == programs.Length - report.OriginalProgramCount,
                "Structural current forward requires complete exact-version append-occurrence provenance");
            var source = converted.Clone();
            var ownRequirements = report.RuntimeRequirements.Where(requirement => requirement.AuthoredSubshaderSelection != null).ToArray();
            RequirePreserved(ownRequirements.Length <= 1, "Structural current source has ambiguous authored-selection provenance");
            var own = ownRequirements.SingleOrDefault()?.AuthoredSubshaderSelection;
            var retainedRequirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == "RetainedObjectInstancingSelection"
                || requirement.ObjectInstancingSelection != null).ToArray();
            RequirePreserved(retainedRequirements.Length <= 1, "Structural current source has ambiguous retained-instancing provenance");
            var retainedRequirement = retainedRequirements.SingleOrDefault();
            var retained = retainedRequirement?.ObjectInstancingSelection;
            RequirePreserved(retainedRequirement == null || retainedRequirement.Kind == "RetainedObjectInstancingSelection"
                && retainedRequirement.BindingName == "ASSET_PIPELINE_COMPATIBILITY" && retainedRequirement.SubShaderIndex == null
                && retainedRequirement.PassIndex == null && retained != null && retained.FormatVersion == 1
                && retained.SourceUnityVersion == version && retained.RetainedStages.Count > 0 && retained.CompatibilityStages.Count > 0
                && Hash(Field(Field(source, "m_ParsedForm"), "m_PropInfo").WriteToByteArray(false)) == retained.OriginalPropertyMetadataSha256,
                "Structural current source lost its exact retained-instancing selection/property witness");
            var sourceSubs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
            if (own != null)
            {
                var form = Field(source, "m_ParsedForm");
                RequirePreserved(sourceSubs.Count == own.AuthoredSubshaderCount
                    && Hash(Field(source, "m_Dependencies").WriteToByteArray(false)) == own.DependenciesSha256
                    && Hash(Field(form, "m_Dependencies").WriteToByteArray(false)) == own.ParsedDependenciesSha256
                    && Text(form, "m_FallbackName") == own.FallbackName
                    && Field(form, "m_DisableNoSubshadersMessage").AsBool == own.DisableNoSubshadersMessage,
                    "Structural current source changed its retained authored dependency/fallback declarations");
                for (int sub = 0; sub < sourceSubs.Count; sub++)
                {
                    var tags = Items(Field(sourceSubs[sub], "m_Tags"), "tags");
                    RequirePreserved(tags.Count(tag => Text(tag, "first") == own.TagName && Text(tag, "second") == own.TagValues[sub]) == 1,
                        "Structural current source lost its exact authored selection tag");
                    Replace(Array(Field(Field(sourceSubs[sub], "m_Tags"), "tags")), tags.Where(tag => Text(tag, "first") != own.TagName).ToList());
                }
            }
            var sourceNameBoundaries = new Dictionary<(int, int), (long Boundary, OriginalAuthoredShaderPassData VerifiedWitness)>();
            for (int subIndex = 0; subIndex < sourceSubs.Count; subIndex++)
            {
                var sourcePasses = Items(sourceSubs[subIndex], "m_Passes");
                for (int passIndex = 0; passIndex < sourcePasses.Count; passIndex++)
                {
                    var pass = sourcePasses[passIndex];
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    foreach (string stage in new[] { "progVertex", "progGeometry", "progFragment" })
                        Replace(Array(Field(Field(pass, stage), "m_SubPrograms")), Items(Field(pass, stage), "m_SubPrograms")
                            .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                    if (names.Values.Contains("ASSET_PIPELINE_COMPATIBILITY"))
                    {
                        var witness = own?.AuthoredPasses.SingleOrDefault(item => item.SubShaderIndex == subIndex && item.PassIndex == passIndex);
                        long boundary = RestoreStructuralReplaySourceNames(pass, names, witness?.SourcePassSha256);
                        sourceNameBoundaries.Add((subIndex, passIndex), (boundary, witness?.SourcePassSha256 != null ? witness : null));
                    }
                }
            }
            if (own != null)
            {
                RequirePreserved(own.AuthoredPasses.Count == sourceSubs.Sum(sub => Items(sub, "m_Passes").Count),
                    "Structural current authored-pass witness is incomplete");
                foreach (var pass in own.AuthoredPasses)
                {
                    if (sourceNameBoundaries.TryGetValue((pass.SubShaderIndex, pass.PassIndex), out var restored)
                        && ReferenceEquals(restored.VerifiedWitness, pass)) continue;
                    RequirePreserved(Hash(Items(sourceSubs[pass.SubShaderIndex], "m_Passes")[pass.PassIndex].WriteToByteArray(false)) == pass.SourcePassSha256,
                        "Structural current original complete pass differs from its retained authored-source witness");
                }
            }
            var schema = ShaderSerializationSchema.Read(source);
            var layout = ShaderProgramLayout.Read(source, schema.EntrySize, version, true);
            var originalPrograms = new List<byte[]>(report.OriginalProgramCount);
            for (int index = 0; index < report.OriginalProgramCount; index++) originalPrograms.Add(programs[index]);
            if (layout.IsMixed)
            {
                layout.Write(originalPrograms);
                layout = null;
            }
            else layout.RestoreReplayPrograms(originalPrograms);
            // Replay the same conversion protocol that produced this receipt. A
            // preserved INSTANCING_ON record is not an instance execution plan.
            ShaderRewrite replay;
            using (DxbcParsingScope.BeginBorrowedShaderReads())
                replay = StructuralShaderRule.Replay(source, version, own != null, retained != null, layout);
            RequirePreserved(replay.OutputProgramViews.Count == programs.Length
                && replay.OutputProgramViews.Select((bytes, index) => bytes.Span.SequenceEqual(programs[index])).All(same => same),
                "Structural current source differs from the complete deterministic structural instruction/envelope replay");
            if (retained != null) VerifyRetainedInstancingReplay(report, replay.Report, retained);
            var nameRemaps = VerifyStructuralReplayNameMaps(converted, source, sourceNameBoundaries);
            RequirePreserved(report.RuntimeBufferPlans.Count == replay.Report.RuntimeBufferPlans.Count
                && report.RuntimeBufferPlans.Zip(replay.Report.RuntimeBufferPlans, (left, right) =>
                    new RuntimeBufferPlanSchema(left).Equals(new RuntimeBufferPlanSchema(right))).All(same => same),
                "Structural current runtime-buffer summary differs from its complete source replay");
            var seen = new HashSet<Tuple<int, int, string, int>>();
            for (int at = 0; at < proof.Stages.Count; at++)
            {
                var item = proof.Stages[at]; var conversion = report.StageConversions[at];
                RequirePreserved(item != null && conversion != null && item.AddedProgramIndex == report.OriginalProgramCount + at
                    && item.OriginalProgramIndex == conversion.OriginalProgramIndex && item.Stage == conversion.Stage
                    && item.StereoInstancing == conversion.StereoInstancing && item.OriginalProgramIndex >= 0
                    && item.OriginalProgramIndex < report.OriginalProgramCount,
                    "Structural current occurrence differs from its ordered stage association");
                var replayOccurrence = replay.Report.StructuralStageOccurrences.Stages[at];
                var replayConversion = replay.Report.StageConversions[at];
                if (item.RuntimeBufferPlans != null)
                {
                    var replayPlans = replayOccurrence.RuntimeBufferPlans;
                    RequirePreserved(replayPlans != null && item.RuntimeBufferPlans.Count == replayPlans.Count
                        && item.RuntimeBufferPlans.Zip(replayPlans, (left, right) =>
                            new RuntimeBufferPlanSchema(left).Equals(new RuntimeBufferPlanSchema(right))).All(same => same),
                        "Structural current per-program runtime plans differ from their deterministic source replay");
                }
                string stage = item.Stage == "Vertex" ? "progVertex" : item.Stage == "Fragment" ? "progFragment" : item.Stage == "Geometry" ? "progGeometry" : null;
                RequirePreserved(stage != null && seen.Add(Tuple.Create(item.SubShaderIndex, item.PassIndex, stage, item.AddedRecordIndex)),
                    "Structural current occurrence stage is unknown or repeated");
                var pass = Items(Items(Field(converted, "m_ParsedForm"), "m_SubShaders")[item.SubShaderIndex], "m_Passes")[item.PassIndex];
                var expectedPass = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders")[item.SubShaderIndex], "m_Passes")[item.PassIndex];
                var records = Items(Field(pass, stage), "m_SubPrograms");
                const string identityMismatch = "Structural current complete source/added record or executable identity differs";
                RequirePreserved(item.OriginalRecordIndex >= 0 && item.OriginalRecordIndex < item.AddedRecordIndex
                    && item.AddedRecordIndex < records.Count && Number(records[item.OriginalRecordIndex], "m_BlobIndex") == item.OriginalProgramIndex
                    && Number(records[item.AddedRecordIndex], "m_BlobIndex") == item.AddedProgramIndex
                    && Hash(records[item.OriginalRecordIndex].WriteToByteArray(false)) == item.OriginalRecordSha256, identityMismatch);
                var addedRecord = records[item.AddedRecordIndex].WriteToByteArray(false);
                // The program table already matched byte for byte. Reuse hashes only for the same table indices.
                RequirePreserved(Hash(addedRecord) == item.AddedRecordSha256
                    && (replayConversion.OriginalProgramIndex == item.OriginalProgramIndex ? replayConversion.OriginalProgramSha256
                        : Hash(UnityProgram.Parse(programs[item.OriginalProgramIndex]).Dxbc)) == conversion.OriginalProgramSha256
                    && (replayOccurrence.AddedProgramIndex == item.AddedProgramIndex ? replayConversion.OutputProgramSha256
                        : Hash(UnityProgram.Parse(programs[item.AddedProgramIndex]).Dxbc)) == conversion.OutputProgramSha256, identityMismatch);
                var normalized = Items(Field(expectedPass, stage), "m_SubPrograms")[item.AddedRecordIndex].Clone();
                var remap = nameRemaps[(item.SubShaderIndex, item.PassIndex)];
                void Remap(AssetTypeValueField field)
                {
                    if (field.FieldName == "m_NameIndex") SetNumber(field, remap[Number(field)]);
                    else if (field.FieldName == "m_KeywordIndices" || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                    { foreach (var key in Items(normalized, field.FieldName)) SetNumber(key, remap[Number(key)]); return; }
                    foreach (var child in field.Children) Remap(child);
                }
                Remap(normalized);
                RequirePreserved(normalized.WriteToByteArray(false).SequenceEqual(addedRecord),
                    "Structural current appended full metadata differs from its source replay");
            }
            return replay.Report;
        }

        private static void VerifyRetainedInstancingReplay(ShaderConversionReport report, ShaderConversionReport replay,
            RetainedObjectInstancingSelectionData retained)
        {
            var values = replay.RuntimeRequirements.Where(requirement => requirement.Kind == "RetainedObjectInstancingSelection"
                || requirement.ObjectInstancingSelection != null).ToArray();
            RequirePreserved(values.Length == 1 && values[0].ObjectInstancingSelection != null,
                "Structural current replay lost its retained-instancing protocol");
            var expected = values[0].ObjectInstancingSelection;
            RequirePreserved(retained.FormatVersion == expected.FormatVersion && retained.SourceUnityVersion == expected.SourceUnityVersion
                && retained.OriginalPropertyMetadataSha256 == expected.OriginalPropertyMetadataSha256
                && retained.RetainedStages.Count == expected.RetainedStages.Count
                && retained.RetainedStages.Zip(expected.RetainedStages, (left, right) => left != null
                    && left.SubShaderIndex == right.SubShaderIndex && left.PassIndex == right.PassIndex && left.Stage == right.Stage
                    && left.Mode == right.Mode && left.HardwareTier == right.HardwareTier && left.GpuProgramType == right.GpuProgramType
                    && left.OriginalProgramIndex == right.OriginalProgramIndex && left.OriginalRecordIndex == right.OriginalRecordIndex
                    && left.GlobalKeywords.SequenceEqual(right.GlobalKeywords) && left.LocalKeywords.SequenceEqual(right.LocalKeywords)
                    && left.OriginalRecordSha256 == right.OriginalRecordSha256 && left.OriginalProgramSha256 == right.OriginalProgramSha256
                    && left.OriginalDxbcSha256 == right.OriginalDxbcSha256).All(same => same),
                "Structural current retained instance records/programs/selectors differ from their complete source replay");
            // The ordinary replay below authenticates every occurrence and normalizes
            // generated name indices. This receipt must reference the same complete
            // ordered subset of those exact owning-report occurrence objects.
            RequirePreserved(retained.CompatibilityStages.Count == expected.CompatibilityStages.Count
                && retained.CompatibilityStages.Zip(expected.CompatibilityStages, (left, right) => left != null
                    && report.StructuralStageOccurrences.Stages.Any(value => ReferenceEquals(value, left))
                    && replay.StructuralStageOccurrences.Stages.Any(value => ReferenceEquals(value, right))
                    && left.SubShaderIndex == right.SubShaderIndex && left.PassIndex == right.PassIndex && left.Stage == right.Stage
                    && left.StereoInstancing == right.StereoInstancing && left.OriginalProgramIndex == right.OriginalProgramIndex
                    && left.AddedProgramIndex == right.AddedProgramIndex && left.OriginalRecordIndex == right.OriginalRecordIndex
                    && left.AddedRecordIndex == right.AddedRecordIndex).All(same => same),
                "Structural current retained-instancing compatibility lineage differs from its owning occurrence proof");
        }
    }
}
