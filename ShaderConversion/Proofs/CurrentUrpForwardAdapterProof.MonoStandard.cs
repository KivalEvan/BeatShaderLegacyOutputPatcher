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
        private HashSet<Tuple<int, int>> monoStandardPairs;
        private ShaderRuntimeRequirement[] monoStandardReflection;
        /// <summary>True only for the independently replayed intrinsic MONO Standard current-engine derivative.</summary>
        public bool UsesMonoStandardUnshadowedInputs => monoStandardPairs != null;
        /// <summary>True when a separately qualified source route uses current directional/SH/reflection inputs without shadows.</summary>
        /// <remarks>This common engine capability does not identify Structural provenance or fulfill original native input requirements.</remarks>
        public bool UsesUnshadowedCurrentInputs => UsesStructuralUnshadowedInputs || UsesMonoStandardUnshadowedInputs
            || UsesOriginalSpiUnshadowedInputs || UsesTypedMonoInputs;
        /// <summary>Original compressed Shader hash recorded by the unchanged authored-source obligation, or null on other routes.</summary>
        /// <remarks>This is a retained source-history witness, not equality with the reconstructed/recompressed intrinsic source.</remarks>
        public string ReportedOriginalShaderSha256 { get; private set; }
        /// <summary>Hash of this route's complete reconstructed intrinsic source before deterministic replay, or null on other routes.</summary>
        /// <remarks>Decoded original programs, complete source pass hashes and dependency/fallback declarations are authenticated.
        /// Recompression does not recover the historical compressed object/header representation.</remarks>
        public string ReconstructedIntrinsicSourceSha256 { get; private set; }

        private sealed class MonoStandardOccurrence
        {
            internal int Stage, Original, Added, OriginalRecordIndex, AddedRecordIndex;
        }

        /// <summary>Replays the existing intrinsic MONO Standard converter and creates a separate unshadowed current-engine camera derivative.</summary>
        /// <remarks>Requires the original Standard stereo-selection obligation, complete retained programs and exact intrinsic replay.
        /// No Structural receipt, OriginalSpiSource receipt or generic MonoToSpi descriptor is manufactured. Other authored passes,
        /// dependencies, fallback and historical producer requirements remain unchanged and unfulfilled.</remarks>
        public static CurrentUrpForwardAdapterProof CreateMonoStandardUnshadowed(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                var source = converted.Clone(); var target = converted.Clone();
                var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer && schema.EntrySize == 12 && schema.HasLocalKeywordArrays,
                    "Intrinsic MONO Standard current forward requires its complete editor-schema source");
                var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
                string originalHash, reconstructedHash;
                var intrinsic = VerifyMonoStandardReplay(source, report, version, programs, out originalHash, out reconstructedHash);
                var sourceSubs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
                var pass = Items(sourceSubs[0], "m_Passes").ElementAtOrDefault(passIndex);
                Require(passIndex == 0 && pass != null,
                    "Intrinsic MONO Standard current forward requires the replayed primary ForwardBase pass");
                var names = Items(pass, "m_NameIndices").ToDictionary(item => Number(item, "second"), item => Text(item, "first"));
                string Name(long index) => names[index];
                string[] Keys(AssetTypeValueField record, string field = null) => record.Children.Where(child => field == null
                    ? new[] { "m_GlobalKeywordIndices", "m_LocalKeywordIndices" }.Contains(child.FieldName)
                    : child.FieldName == field).SelectMany(child => Items(record, child.FieldName)).Select(Number).Select(Name).ToArray();
                var all = new List<MonoStandardOccurrence>();
                foreach (int stage in new[] { 1, 0 })
                {
                    var records = Items(Field(pass, stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms");
                    for (int at = 0; at < records.Count; at++)
                    {
                        int added = checked((int)Number(records[at], "m_BlobIndex"));
                        if (added < report.OriginalProgramCount) continue;
                        var conversion = report.StageConversions[added - report.OriginalProgramCount];
                        RequirePreserved(conversion.Stage == (stage == 1 ? "Vertex" : "Fragment") && conversion.StereoInstancing
                            && conversion.OriginalProgramIndex.HasValue,
                            "Intrinsic Standard primary occurrence differs from its complete ordered stage replay");
                        int old = conversion.OriginalProgramIndex.Value;
                        var originalRecords = records.Select((record, index) => new { record, index }).Where(item =>
                            Number(item.record, "m_BlobIndex") == old
                            && Number(item.record, "m_ShaderHardwareTier") == Number(records[at], "m_ShaderHardwareTier")
                            && Keys(item.record).OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(Keys(records[at])
                                .Where(value => value != "STEREO_INSTANCING_ON" && value != "ASSET_PIPELINE_COMPATIBILITY")
                                .OrderBy(value => value, StringComparer.Ordinal))).ToArray();
                        RequirePreserved(originalRecords.Length == 1, "Intrinsic Standard appended stage has no unique retained selector/record owner");
                        all.Add(new MonoStandardOccurrence { Stage = stage, Original = old, Added = added,
                            OriginalRecordIndex = originalRecords[0].index, AddedRecordIndex = at });
                    }
                }
                AssetTypeValueField Record(MonoStandardOccurrence item, bool added) => Items(Field(pass,
                    item.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms")[added ? item.AddedRecordIndex : item.OriginalRecordIndex];
                bool Eligible(MonoStandardOccurrence item)
                {
                    var keys = new HashSet<string>(Keys(Record(item, true)), StringComparer.Ordinal);
                    return keys.Contains("DIRECTIONAL") && keys.Contains("LIGHTPROBE_SH")
                        && keys.Contains("STEREO_INSTANCING_ON") && keys.Contains("ASSET_PIPELINE_COMPATIBILITY")
                        && !keys.Overlaps(new[] { "SHADOWS_SCREEN", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT", "VERTEXLIGHT_ON",
                            "FOG_LINEAR", "FOG_EXP", "FOG_EXP2", "POINT", "POINT_COOKIE", "SPOT", "DIRECTIONAL_COOKIE", "INSTANCING_ON",
                            "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON",
                            "SHADOWS_SHADOWMASK", "LIGHTMAP_SHADOW_MIXING" });
                }
                var selected = all.Where(Eligible).ToArray();
                var vertices = selected.Where(item => item.Stage == 1).ToArray(); var pixels = selected.Where(item => item.Stage == 0).ToArray();
                Require(vertices.Length != 0 && pixels.Length != 0
                    && selected.Select(item => Tuple.Create(item.Stage, item.Original)).Distinct().Count() == selected.Length,
                    "Intrinsic Standard current forward requires complete unique directional/SH/no-shadow/no-fog source occurrences");
                bool Compatible(MonoStandardOccurrence vertex, MonoStandardOccurrence pixel)
                {
                    if (Number(Record(vertex, false), "m_ShaderHardwareTier") != Number(Record(pixel, false), "m_ShaderHardwareTier")) return false;
                    foreach (string field in new[] { "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    {
                        var common = new HashSet<string>(all.Where(item => item.Stage == 1).SelectMany(item => Keys(Record(item, false), field)), StringComparer.Ordinal);
                        common.IntersectWith(all.Where(item => item.Stage == 0).SelectMany(item => Keys(Record(item, false), field)));
                        if (!Keys(Record(vertex, false), field).Where(common.Contains).OrderBy(value => value, StringComparer.Ordinal)
                            .SequenceEqual(Keys(Record(pixel, false), field).Where(common.Contains).OrderBy(value => value, StringComparer.Ordinal))) return false;
                    }
                    return true;
                }
                var pairs = vertices.SelectMany(vertex => pixels.Where(pixel => Compatible(vertex, pixel)).Select(pixel => Tuple.Create(vertex, pixel))).ToArray();
                Require(selected.All(item => pairs.Any(pair => pair.Item1 == item || pair.Item2 == item)),
                    "Intrinsic Standard current stage has no exact same-tier source-linked feature partner");
                var properties = Items(Field(Field(intrinsic, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                    .ToDictionary(property => Text(property, "m_Name"), StringComparer.Ordinal);
                Require(!properties.ContainsKey(StructuralMainColorFieldName), "Current main color cannot replace an authored Standard property");
                var profiles = selected.ToDictionary(item => item, item => LegacyStandardLightingProfile.CreateIfPresent(
                    Record(item, false), item.Stage, false, false, version, pass, Name, properties));
                Require(profiles.Values.All(profile => profile?.Lighting != null && profile.Shadows == null),
                    "Intrinsic Standard current forward lacks its exact qualified source lighting layout");
                var targetPass = Items(Items(Field(target, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[passIndex];
                long Index(string name)
                {
                    var existing = names.Where(pair => pair.Value == name).ToArray();
                    if (existing.Length == 1) return existing[0].Key;
                    long value = names.Keys.Max() + 1; Require(value <= ushort.MaxValue, "Intrinsic Standard current name table is full");
                    names.Add(value, name); AppendPair(Array(Field(targetPass, "m_NameIndices")), name, (int)value); return value;
                }
                var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray(); var reflections = new List<RuntimeNativeBufferPlan>();
                foreach (var item in selected)
                {
                    var addedRecord = Record(item, true); var generated = UnityProgram.Parse(programs[item.Added]);
                    // The intrinsic rewrite has already retargeted camera/VP and inserted the actual eye carrier.
                    // Its ADDED declarations, not invented SPS metadata, own this arithmetic recognizer plan.
                    var layout = OriginalSpiPipelineSourceLayout.Read(addedRecord, Name, item.Stage, true, false, false, generated.Dxbc);
                    var lighting = profiles[item].Lighting;
                    var light = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == lighting.BindingName);
                    var allowed = item.Stage == 1 ? new[] { "$Globals", "UnityPerCamera", lighting.BindingName, "UnityPerDraw", "UnityStereoViewBuffer" }
                        : new[] { "$Globals", lighting.BindingName, "UnityReflectionProbes", "UnityProbeVolume" };
                    Require(layout.Buffers.All(bank => allowed.Contains(bank.Layout.SourceBufferName)),
                        "Intrinsic Standard current forward has another native input requiring a separate producer");
                    var edit = new BufferBindingEdit { SourceName = lighting.BindingName, TargetName = "UnityLighting", TargetSize = lighting.ByteSize };
                    if (item.Stage == 0)
                    {
                        var globals = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "$Globals");
                        var volume = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "UnityProbeVolume");
                        void Vector(OriginalSpsSourceBuffer bank, string name, int offset)
                        {
                            var parameter = bank.Layout.Members.Single(member => member.Parameter.Semantic == name).Parameter;
                            Require(parameter.NumericType == UnityShaderNumericType.Float32 && parameter.ComponentCount == 4
                                && parameter.MatrixRows == 0 && parameter.ArrayCount == 0 && parameter.ByteOffset == offset,
                                "Intrinsic Standard current native field has another exact layout: " + name);
                        }
                        Vector(globals, "_LightColor0", 32); Vector(light, "_WorldSpaceLightPos0", 0);
                        Vector(light, "unity_OcclusionMaskSelector", 736); Vector(volume, "unity_ProbeVolumeParams", 0);
                        Require(light.Layout.ByteSize == 768 && volume.Layout.ByteSize == 112
                            && !layout.Textures.Any(texture => texture.BindingName == "_ShadowMapTexture" || texture.BindingName == "_ScreenSpaceShadowmapTexture"),
                            "Intrinsic Standard unshadowed family has another lighting/proxy/shadow input");
                        var proxy = layout.Textures.Single(texture => texture.BindingName == "unity_ProbeVolumeSH");
                        Require(proxy.UnityDimension == 3, "Intrinsic Standard proxy resource is not the authenticated 3D declaration");
                        var before = generated.Dxbc;
                        generated.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptStructuralUnshadowed(before, layout.Plan,
                            new D3D11CurrentUrpForwardAdapter.Addresses { ColorBuffer = globals.Register, ColorRow = 2,
                                LightBuffer = light.Register, LightRow = 0, SelectorBuffer = light.Register, SelectorRow = 46,
                                Volume = volume.Register, VolumeTexture = proxy.Register });
                        edit.ParameterNames.Add("unity_OcclusionMaskSelector", StructuralMainColorFieldName);
                        var reflectionBindings = new Original2021StagePlan(layout.Plan.Stage, layout.Plan.Stereo, layout.Plan.Buffers,
                            layout.Plan.Textures, layout.Plan.Samplers, layout.Plan.StereoBuffer, layout.Plan.StereoBanks,
                            layout.Plan.BaseBuffer, layout.Plan.StructuredBufferRegister, layout.Plan.StructuredBufferByteStride);
                        ReadReflectionSamplers(before, generated.Dxbc, reflectionBindings, layout.Textures, layout.Samplers);
                        reflections.Add(layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "UnityReflectionProbes").Layout);
                    }
                    else
                    {
                        var camera = layout.Buffers.Single(bank => bank.Layout.SourceBufferName == "UnityPerCamera");
                        Require(camera.Layout.ByteSize == 144 && !layout.Buffers.Any(bank => bank.Layout.SourceBufferName == "UnityStereoEyeIndex"),
                            "Intrinsic Standard vertex has another native camera or fabricated singleton-eye bank");
                        try { D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(generated.Dxbc, 1, camera.Register); }
                        catch (UnsupportedProgramException failure)
                        { throw new UnsupportedShaderException("Intrinsic Standard current vertex retains an executable original Camera144 read: " + failure.Message); }
                    }
                    generated.Bindings = UnityBindings.Rewrite(generated, addedRecord, Name, new[] { edit }, new HashSet<string>());
                    var targetRecord = Items(Field(targetPass, item.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms")[item.AddedRecordIndex];
                    var group = Items(targetRecord, "m_ConstantBuffers").Single(bank => Name(Number(bank, "m_NameIndex")) == lighting.BindingName);
                    var binding = Items(targetRecord, "m_ConstantBufferBindings").Single(bank => Number(bank, "m_NameIndex") == Number(group, "m_NameIndex"));
                    SetNumber(Field(group, "m_NameIndex"), Index("UnityLighting")); SetNumber(Field(binding, "m_NameIndex"), Index("UnityLighting"));
                    if (item.Stage == 0) SetNumber(Field(Items(group, "m_VectorParams").Single(field => Name(Number(field, "m_NameIndex")) == "unity_OcclusionMaskSelector"), "m_NameIndex"), Index(StructuralMainColorFieldName));
                    RequirePreserved(UnityBindings.Rewrite(generated, targetRecord, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(generated.Bindings),
                        "Intrinsic Standard current derivative envelope and typed metadata differ");
                    output[item.Added] = generated.Encode();
                }
                Require(reflections.Count != 0 && reflections.All(bank => bank.LayoutId == reflections[0].LayoutId),
                    "Intrinsic Standard current reflection layouts differ across selected features");
                var selectedIndices = new HashSet<int>(selected.Select(item => item.Added));
                RequirePreserved(output.Select((bytes, index) => selectedIndices.Contains(index) || bytes.SequenceEqual(programs[index])).All(same => same),
                    "Intrinsic Standard current migration changed an original or unselected program");
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
                var result = new CurrentUrpForwardAdapterProof(source, target, report, version, passIndex,
                    pixels.Select(item => item.Added).ToArray(), vertices.Select(item => item.Added).ToArray(),
                    selected.ToDictionary(item => Tuple.Create(item.Stage, item.Original), item => item.Added));
                result.monoStandardPairs = new HashSet<Tuple<int, int>>(pairs.Select(pair => Tuple.Create(pair.Item1.Added, pair.Item2.Added)));
                result.monoStandardReflection = new[] { new ShaderRuntimeRequirement("NativeReflectionProbeBuffer", "UnityReflectionProbes",
                    "Actual current RendererList retains this replayed intrinsic source reflection bank; historical native admission remains held.", 0, passIndex, nativeBuffer: reflections[0]) }
                    .Concat(new[] { "unity_SpecCube0", "unity_SpecCube1" }.Select(name => new ShaderRuntimeRequirement("NativeReflectionProbeTexture", name,
                        "Actual current renderer-selected native Cube and sampler, without CPU substitution.", 0, passIndex,
                        nativeTexture: new RuntimeNativeTexturePlan(name, 4, "Current native renderer reflection cube.")))).ToArray();
                result.ReportedOriginalShaderSha256 = originalHash; result.ReconstructedIntrinsicSourceSha256 = reconstructedHash;
                return result;
            }
            catch (UnsupportedProgramException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (UnsupportedShaderException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (ShaderValidationException failure) { throw new System.IO.InvalidDataException(failure.Message, failure); }
        }

        private static AssetTypeValueField VerifyMonoStandardReplay(AssetTypeValueField converted, ShaderConversionReport report,
            string version, byte[][] programs, out string originalHash, out string reconstructedHash)
        {
            Require(report.StructuralStageOccurrences == null && report.MonoToSpi == null
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalStandardStereoModeSelection"),
                "Intrinsic Standard requires its genuine distinct complete stereo-selection report, not another conversion lineage");
            RequirePreserved(report.OriginalProgramCount > 0 && programs.Length == report.OutputProgramCount
                && report.StageConversions.Count == programs.Length - report.OriginalProgramCount,
                "Intrinsic Standard current source has incomplete original/added table or ordered stage provenance");
            var ownRequirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
            RequirePreserved(ownRequirements.Length == 1 && ownRequirements[0].AuthoredSubshaderSelection != null,
                "Intrinsic Standard requires one complete original authored pass/dependency/fallback witness");
            var own = ownRequirements[0].AuthoredSubshaderSelection;
            originalHash = own.SourceShaderSha256;
            RequirePreserved(originalHash != null && originalHash.Length == 64 && originalHash.All(Uri.IsHexDigit)
                && !string.IsNullOrEmpty(own.TagName) && ownRequirements[0].BindingName == own.TagName
                && ownRequirements[0].SubShaderIndex == 0 && ownRequirements[0].PassIndex == 0,
                "Intrinsic Standard original compressed-object witness is malformed");
            var normalized = converted.Clone(); var form = Field(normalized, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            RequirePreserved(subs.Count == own.AuthoredSubshaderCount
                && own.AuthoredPasses.Count == subs.Sum(sub => Items(sub, "m_Passes").Count)
                && Hash(Field(normalized, "m_Dependencies").WriteToByteArray(false)) == own.DependenciesSha256
                && Items(normalized, "m_Dependencies").Count == own.DependencyRootCount
                && Hash(Field(form, "m_Dependencies").WriteToByteArray(false)) == own.ParsedDependenciesSha256
                && Text(form, "m_FallbackName") == own.FallbackName
                && Field(form, "m_DisableNoSubshadersMessage").AsBool == own.DisableNoSubshadersMessage,
                "Intrinsic Standard source changed authored scope, dependencies, fallback or warning declarations");
            for (int at = 0; at < subs.Count; at++)
            {
                var tags = Items(Field(subs[at], "m_Tags"), "tags");
                RequirePreserved(own.TagValues[at] == at + ":" + originalHash
                    && tags.Count(tag => Text(tag, "first").Equals(own.TagName, StringComparison.OrdinalIgnoreCase)) == 1
                    && tags.Count(tag => Text(tag, "first") == own.TagName && Text(tag, "second") == own.TagValues[at]) == 1,
                    "Intrinsic Standard source lost its exact authored-selection tag");
                Replace(Array(Field(Field(subs[at], "m_Tags"), "tags")), tags.Where(tag => Text(tag, "first") != own.TagName).ToList());
            }
            var intrinsic = normalized.Clone(); var sourceSubs = Items(Field(intrinsic, "m_ParsedForm"), "m_SubShaders");
            foreach (var sub in sourceSubs)
            foreach (var pass in Items(sub, "m_Passes"))
            {
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                var markers = names.Where(pair => pair.Value == "ASSET_PIPELINE_COMPATIBILITY").ToArray();
                RequirePreserved(markers.Length == 1, "Intrinsic Standard added names have no unique compatibility boundary");
                foreach (string stage in new[] { "progVertex", "progFragment" })
                    Replace(Array(Field(Field(pass, stage), "m_SubPrograms")), Items(Field(pass, stage), "m_SubPrograms")
                        .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                // This intrinsic converter allocates compatibility before SPI and aliases.
                Replace(Array(Field(pass, "m_NameIndices")), Items(pass, "m_NameIndices").Where(pair => Number(pair, "second") < markers[0].Key).ToList());
            }
            int witnessIndex = 0;
            for (int sub = 0; sub < sourceSubs.Count; sub++)
            for (int pass = 0; pass < Items(sourceSubs[sub], "m_Passes").Count; pass++, witnessIndex++)
            {
                var witness = own.AuthoredPasses[witnessIndex];
                RequirePreserved(witness.SubShaderIndex == sub && witness.PassIndex == pass
                    && Hash(Items(sourceSubs[sub], "m_Passes")[pass].WriteToByteArray(false)) == witness.SourcePassSha256,
                    "Intrinsic Standard original complete ordered pass differs from its source witness");
            }
            var schema = ShaderSerializationSchema.Read(intrinsic);
            ShaderProgramLayout.Read(intrinsic, schema.EntrySize, version, true).Write(programs.Take(report.OriginalProgramCount).ToArray());
            reconstructedHash = Hash(intrinsic.WriteToByteArray(false));
            var replayTree = intrinsic.Clone();
            var replay = MonoToSpiStandardRule.PrepareIntrinsic(replayTree, version, false);
            RequirePreserved(replay.OriginalPrograms.Count == report.OriginalProgramCount && replay.OutputPrograms.Count == programs.Length
                && replay.OutputPrograms.Select((bytes, index) => bytes.SequenceEqual(programs[index])).All(same => same)
                && replayTree.WriteToByteArray(false).SequenceEqual(normalized.WriteToByteArray(false)),
                "Intrinsic Standard complete program/envelope/selector/metadata/header replay differs from its retained converted source");
            RequirePreserved(replay.Report.StageConversions.Count == report.StageConversions.Count
                && replay.Report.RuntimeBufferPlans.Count == report.RuntimeBufferPlans.Count
                && replay.Report.RuntimeBufferPlans.Zip(report.RuntimeBufferPlans, (a, b) => new RuntimeBufferPlanSchema(a).Equals(new RuntimeBufferPlanSchema(b))).All(same => same),
                "Intrinsic Standard reported stage count or complete alias ABI differs from its exact source replay");
            for (int at = 0; at < report.StageConversions.Count; at++)
            {
                var actual = report.StageConversions[at]; var expected = replay.Report.StageConversions[at];
                RequirePreserved(actual != null && expected.OriginalProgramIndex.HasValue && actual.OriginalProgramIndex == expected.OriginalProgramIndex
                    && actual.Stage == expected.Stage && actual.StereoInstancing == expected.StereoInstancing
                    && actual.OriginalProgramSha256 == expected.OriginalProgramSha256 && actual.OutputProgramSha256 == expected.OutputProgramSha256
                    && actual.OriginalProgramSha256 == Hash(UnityProgram.Parse(programs[actual.OriginalProgramIndex.Value]).Dxbc)
                    && actual.OutputProgramSha256 == Hash(UnityProgram.Parse(programs[report.OriginalProgramCount + at]).Dxbc),
                    "Intrinsic Standard ordered stage association or original/added executable hash differs");
            }
            var actualRequirements = report.RuntimeRequirements.Where(requirement => requirement.Kind != "OriginalAuthoredSubshaderSelection").ToArray();
            RequirePreserved(actualRequirements.Length == replay.Report.RuntimeRequirements.Count
                && actualRequirements.Zip(replay.Report.RuntimeRequirements, (actual, expected) => actual.Kind == expected.Kind
                    && actual.BindingName == expected.BindingName && actual.Detail == expected.Detail
                    && actual.SubShaderIndex == expected.SubShaderIndex && actual.PassIndex == expected.PassIndex
                    && actual.NativeBuffer?.LayoutId == expected.NativeBuffer?.LayoutId
                    && actual.NativeTexture?.BindingName == expected.NativeTexture?.BindingName
                    && actual.NativeTexture?.TextureDimension == expected.NativeTexture?.TextureDimension
                    && actual.NativeTexture?.RequiredValue == expected.NativeTexture?.RequiredValue).All(same => same),
                "Intrinsic Standard original obligation set differs from its exact replay; additional or unknown producers remain held");
            return intrinsic;
        }
    }
}
