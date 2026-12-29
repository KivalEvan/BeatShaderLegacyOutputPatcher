using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>An explicit current-URP engine-input derivative of a replayed original ForwardBase pass.</summary>
    /// <remarks>The source artifact/report remain unchanged. Only selected appended pixel occurrences change;
    /// original programs and material/BRDF/geometry arithmetic remain retained. This is not source-native admission.
    /// Current camera, renderer, main Light, SH/reflection banks and frame-owned screen shadows require separate owners.</remarks>
    public sealed partial class CurrentUrpForwardAdapterProof
    {
        /// <summary>Distinct constant-buffer ABI; row0=(fade scale,bias,shadow enabled,0), row1=main color, row2=main direction.</summary>
        public const string BufferName = "SC_CurrentUrpForward";
        /// <summary>One Float32x4[3] parameter in the separately named engine buffer.</summary>
        public const string FieldName = "_SC_CurrentUrpForward";
        /// <summary>Separate camera engine bank; its only consumed word is the actual current GPU projection Y sign.</summary>
        public const string CameraBufferName = "SC_CurrentUrpCamera";
        /// <summary>Float32x4 at byte zero; only x is executable and supplied.</summary>
        public const string CameraFieldName = "_SC_CurrentUrpProjectionSign";
        private readonly PreparedShaderTreeSnapshot original, adapted;
        private readonly ShaderConversionReport report;
        private readonly string version;
        private readonly int[] pixels, vertices;
        private readonly Dictionary<Tuple<int, int>, int> associations;
        private ShaderRuntimeRequirement[] originalSpiReflection;
        private CurrentUrpForwardAdapterProof(AssetTypeValueField original, AssetTypeValueField adapted,
            ShaderConversionReport report, string version, int pass, int[] pixels, int[] vertices, Dictionary<Tuple<int, int>, int> associations)
        {
            this.original = new PreparedShaderTreeSnapshot(original);
            this.adapted = new PreparedShaderTreeSnapshot(adapted);
            this.report = report; this.version = version;
            PassIndex = pass; this.pixels = pixels; this.vertices = vertices; this.associations = associations;
            SourceShaderSha256 = this.original.Sha256; AdaptedShaderSha256 = this.adapted.Sha256;
        }
        /// <summary>Original authored ForwardBase pass index, unchanged in the derivative.</summary>
        public int PassIndex { get; }
        /// <summary>Exact source Player version used to decode and replay this artifact.</summary>
        internal string SourceVersion => version;
        /// <summary>Hash of the entire unchanged source-converted Shader tree.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Hash of the entire separately owned adapted Shader tree.</summary>
        public string AdaptedShaderSha256 { get; }
        /// <summary>Always false. The ordinary source-native admission route is not modified.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns a new complete derivative tree. No stored original or other caller tree is modified.</summary>
        public AssetTypeValueField CopyAdaptedTree() => adapted.CopyTree();
        internal bool MatchesSourcePayload(byte[] bytes) => original.Matches(bytes);
        /// <summary>Checks a selected appended pixel occurrence covered by raw-word replay.</summary>
        public bool ContainsPixelProgram(int index) => pixels.Contains(index);
        /// <summary>Checks an unchanged paired vertex occurrence covered by world-position linkage.</summary>
        public bool ContainsVertexProgram(int index) => vertices.Contains(index);
        /// <summary>Returns the replayed appended index for one exact original stage/program occurrence.</summary>
        /// <exception cref="ArgumentException">The occurrence is outside this adapter.</exception>
        public int GetAdaptedProgramIndex(int stage, int originalIndex) => associations.TryGetValue(Tuple.Create(stage, originalIndex), out int index)
            ? index : throw new ArgumentException("Original occurrence is outside the current-forward adapter.");

        /// <summary>Requires an actual complete original linked pair among the selected appended occurrences.</summary>
        public void ValidateSelection(int vertexIndex, int pixelIndex)
        {
            if (originalSpiUnshadowedPairs != null)
            {
                if (!originalSpiUnshadowedPairs.Contains(Tuple.Create(vertexIndex, pixelIndex)))
                    throw new System.IO.InvalidDataException("Selected original-SPI unshadowed stages are not one replayed same-tier source pair.");
                return;
            }
            if (typedMonoPair != null)
            {
                if (vertexIndex != typedMonoPair.Item1 || pixelIndex != typedMonoPair.Item2)
                    throw new System.IO.InvalidDataException("Typed static forward stages differ from the replayed non-instanced pair.");
                return;
            }
            if (monoStandardPairs != null)
            {
                if (!monoStandardPairs.Contains(Tuple.Create(vertexIndex, pixelIndex)))
                    throw new System.IO.InvalidDataException("Selected intrinsic Standard current-forward stages are not one replayed source pair.");
                return;
            }
            if (structuralPairs != null)
            {
                if (!structuralPairs.Contains(Tuple.Create(vertexIndex, pixelIndex)))
                    throw new System.IO.InvalidDataException("Selected structural current-forward stages are not one replayed source pair.");
                return;
            }
            var vertex = associations.SingleOrDefault(pair => pair.Key.Item1==1 && pair.Value==vertexIndex);
            var pixel = associations.SingleOrDefault(pair => pair.Key.Item1==0 && pair.Value==pixelIndex);
            if(vertex.Key==null || pixel.Key==null || !report.RuntimeRequirements.Any(requirement=>requirement.SubShaderIndex==0
                && requirement.PassIndex==PassIndex && requirement.OriginalSpiSource?.Plan.Stage==1
                && requirement.OriginalSpiSource.OriginalProgramIndex==vertex.Key.Item2
                && requirement.OriginalSpiSource.LinkedOriginalProgramIndices.Contains(pixel.Key.Item2)))
                throw new System.IO.InvalidDataException("Selected current forward stages are not one complete linked source pair.");
        }
        /// <summary>Returns exact typed original reflection fields/resources for the distinct native current-renderer service.</summary>
        /// <remarks>This describes required native banks, not supplied values or historical source admission.</remarks>
        public ShaderRuntimeRequirement[] CopyReflectionRequirements()
        {
            if (monoStandardReflection != null) return (ShaderRuntimeRequirement[])monoStandardReflection.Clone();
            if (structuralReflection != null) return (ShaderRuntimeRequirement[])structuralReflection.Clone();
            if (HasNoReflectionInputs) return System.Array.Empty<ShaderRuntimeRequirement>();
            return (ShaderRuntimeRequirement[])originalSpiReflection.Clone();
        }

        private ShaderRuntimeRequirement[] PrepareOriginalSpiReflection(AssetTypeValueField original, AssetTypeValueField adapted)
        {
            var sources=report.RuntimeRequirements.Where(requirement=>requirement.SubShaderIndex==0 && requirement.PassIndex==PassIndex
                && requirement.OriginalSpiSource?.Plan.Stage==0 && associations.ContainsKey(Tuple.Create(0,requirement.OriginalSpiSource.OriginalProgramIndex)))
                .Select(requirement=>requirement.OriginalSpiSource).ToArray();
            var banks=sources.Select(source=>source.Buffers.Single(bank=>bank.Layout.SourceBufferName=="UnityReflectionProbes").Layout).ToArray();
            if(banks.Length==0 || banks.Any(bank=>bank.LayoutId!=banks[0].LayoutId))throw new System.IO.InvalidDataException("Current forward reflection stage layouts differ.");
            var originalPrograms = ShaderProgramLayout.Read(original, ShaderSerializationSchema.Read(original).EntrySize, version, true).TargetPrograms;
            var adaptedPrograms = ShaderProgramLayout.Read(adapted, ShaderSerializationSchema.Read(adapted).EntrySize, version, true).TargetPrograms;
            foreach (var source in sources)
                ReadReflectionSamplers(UnityProgram.Parse(originalPrograms[source.OriginalProgramIndex]).Dxbc,
                    UnityProgram.Parse(adaptedPrograms[GetAdaptedProgramIndex(0, source.OriginalProgramIndex)]).Dxbc,
                    source.Plan, source.Textures, source.InlineSamplers);
            return new[]{new ShaderRuntimeRequirement("NativeReflectionProbeBuffer","UnityReflectionProbes",
                "Actual current RendererList retains this typed native legacy reflection bank.",0,0,nativeBuffer:banks[0])}
                .Concat(new[]{"unity_SpecCube0","unity_SpecCube1"}.Select(name=>new ShaderRuntimeRequirement("NativeReflectionProbeTexture",name,
                    "Actual current RendererList retains the native Cube resource and sampler.",0,0,
                    nativeTexture:new RuntimeNativeTexturePlan(name,4,"Actual current renderer-selected native reflection cube, without CPU replacement.")))).ToArray();
        }

        // A -1 texture sampler index means this record owns no sampler binding. Its
        // executable samples can use another exact texture's sampler without an alias guess.
        internal static IReadOnlyDictionary<string, int[]> ReadReflectionSamplers(byte[] originalProgram, byte[] adaptedProgram,
            Original2021StagePlan plan, IReadOnlyList<OriginalSpsSourceTexture> textures, IReadOnlyList<OriginalSpsSourceSampler> inlineSamplers)
        {
            var result = new Dictionary<string, int[]>(StringComparer.Ordinal);
            var names = new[] { "unity_SpecCube0", "unity_SpecCube1" };
            foreach (string name in names)
            {
                var matches = textures.Where(texture => texture.BindingName == name).ToArray();
                if (plan.Stage != 0 || matches.Length != 1 || matches[0].UnityDimension != 4 || matches[0].SamplerRegister < -1)
                    throw new System.IO.InvalidDataException("Current forward lacks an exact source cube binding: " + name);
                var texture = matches[0]; int[] originalSamplers, adaptedSamplers;
                try
                {
                    originalSamplers = D3D11TextureSamplerBindings.ReadPixelTextureSamplers(originalProgram, plan.Textures,
                        plan.Samplers, texture.Register, allowCubeResourceInfo: true).ToArray();
                    adaptedSamplers = D3D11TextureSamplerBindings.ReadPixelTextureSamplers(adaptedProgram, plan.Textures,
                        plan.Samplers, texture.Register, allowCubeResourceInfo: true).ToArray();
                }
                catch (UnsupportedProgramException error)
                { throw new System.IO.InvalidDataException("Current forward cube executable binding is unproved: " + name + ": " + error.Message, error); }
                if (!originalSamplers.SequenceEqual(adaptedSamplers)
                    || texture.SamplerRegister >= 0 && originalSamplers.Any(slot => slot != texture.SamplerRegister))
                    throw new System.IO.InvalidDataException("Current forward cube sampler differs from its source/derivative ownership: " + name);
                foreach (int slot in originalSamplers)
                {
                    var owners = textures.Where(owner => owner.SamplerRegister == slot).ToArray();
                    if (owners.Length != 1 || owners[0].UnityDimension != 4 || !names.Contains(owners[0].BindingName)
                        || inlineSamplers.Any(sampler => sampler.Register == slot))
                        throw new System.IO.InvalidDataException("Current forward cube sampler has no unique native cube metadata owner: " + name + "/s" + slot);
                }
                result.Add(name, originalSamplers);
            }
            return result;
        }

        /// <summary>Replays the source conversion and creates a distinct current-URP ForwardBase engine adapter.</summary>
        /// <param name="converted">Borrowed immutable source-converted Shader retaining its complete original prefix.</param>
        /// <param name="report">Exact original conversion report; remains associated with the unchanged source tree.</param>
        /// <param name="version">Owning serialized member Unity version.</param>
        /// <param name="passIndex">Explicit authored ForwardBase pass. No other pass is adapted.</param>
        /// <returns>A separate source/derivative witness. Caller owns loading and all native lifetimes.</returns>
        /// <exception cref="ArgumentNullException">A required input is absent.</exception>
        /// <exception cref="NotSupportedException">The pass, complete cohort, field, resource or engine expression is unsupported.</exception>
        /// <exception cref="System.IO.InvalidDataException">Intrinsic replay or byte preservation fails.</exception>
        public static CurrentUrpForwardAdapterProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version, int passIndex)
            => CreateOriginalSpiCore(converted, report, version, passIndex, OriginalSpiCurrentInput.ScreenShadow);

        private static CurrentUrpForwardAdapterProof CreateOriginalSpiCore(AssetTypeValueField converted, ShaderConversionReport report,
            string version, int passIndex, OriginalSpiCurrentInput input)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            bool unshadowed = input == OriginalSpiCurrentInput.Unshadowed;
            try
            {
                var source = converted.Clone(); var target = converted.Clone();
                var before = RebuildCompleteOriginal(source, report, version);
                OriginalSpiSourcePreservation.Verify(before, source, report, version);
                var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer, "Current URP forward requires its complete editor-schema source receipt");
                var passes = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                Require(passIndex >= 0 && passIndex < passes.Count, "Current URP forward pass is outside the original Shader");
                var pass = passes[passIndex];
                Require(Number(pass, "m_Type") == 0 && Items(Field(pass, "progVertex"), "m_SubPrograms").Count != 0
                    && Items(Field(pass, "progFragment"), "m_SubPrograms").Count != 0
                    && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Field(pass, stage), "m_SubPrograms").Count == 0)
                    && !ShaderSerializationSchema.ProceduralInstancing(pass)
                    && Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Count(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                        && Text(tag, "second").Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)) == 1,
                    "Current URP forward requires an authored ordinary VS/PS ForwardBase pass (type=" + Number(pass, "m_Type")
                    + ", retained mask=" + Number(pass, "m_ProgramMask") + ", tags=" + string.Join(",", Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                        .Select(tag => Text(tag, "first") + "=" + Text(tag, "second"))) + ")");
                var names = Items(pass, "m_NameIndices").ToDictionary(item => Number(item, "second"), item => Text(item, "first"));
                string Name(long index) => names[index];
                var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
                var sources = report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == passIndex
                    && requirement.OriginalSpiSource != null).Select(requirement => requirement.OriginalSpiSource).ToArray();
                Require(sources.Length != 0 && sources.All(item => item.Plan.Stage == 0 || item.Plan.Stage == 1),
                    "Current URP forward lacks ordinary SPI source occurrences");
                var appendedIndices = new Dictionary<OriginalSpiSourceData, int>();
                var originalRecords = new Dictionary<(int Stage, int Index), AssetTypeValueField>();
                AssetTypeValueField Record(OriginalSpiSourceData item, bool added)
                {
                    int index = added ? appendedIndices[item] : item.OriginalProgramIndex;
                    var records = Items(Field(pass, item.Plan.Stage == 0 ? "progFragment" : "progVertex"), "m_SubPrograms");
                    if (!added)
                    {
                        var key = (item.Plan.Stage, index);
                        if (!originalRecords.TryGetValue(key, out var originalRecord))
                        {
                            originalRecord = ReadEquivalentOriginalStageRecord(records, index);
                            originalRecords.Add(key, originalRecord);
                        }
                        return originalRecord;
                    }
                    AssetTypeValueField match = null;
                    foreach (var record in records)
                    {
                        if (Number(record, "m_BlobIndex") != index) continue;
                        RequirePreserved(match == null, "Current URP forward requires one appended stage record for program " + index);
                        match = record;
                    }
                    RequirePreserved(match != null, "Current URP forward is missing its stage record for program " + index);
                    return match;
                }
                int Added(OriginalSpiSourceData item) => appendedIndices[item];
                HashSet<string> Keys(AssetTypeValueField record) => new HashSet<string>(record.Children.Where(field => field.FieldName == "m_GlobalKeywordIndices"
                    || field.FieldName == "m_LocalKeywordIndices" || field.FieldName == "m_KeywordIndices").SelectMany(field => Items(record, field.FieldName)).Select(Number).Select(Name), StringComparer.Ordinal);
                bool Eligible(OriginalSpiSourceData item)
                {
                    var keys = Keys(Record(item, false));
                    if (unshadowed) return EligibleOriginalSpiUnshadowed(keys);
                    return keys.Contains("DIRECTIONAL") && keys.Contains("SHADOWS_SCREEN") && keys.Contains("STEREO_INSTANCING_ON")
                        && !keys.Overlaps(new[] { "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON",
                            "LIGHTMAP_SHADOW_MIXING", "SHADOWS_SHADOWMASK", "VERTEXLIGHT_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON" });
                }
                var selected = sources.Where(Eligible).ToArray();
                // Original records can be identical without identifying which separately
                // appended occurrence a selected program should use. Do not merge those.
                var selectedPrograms = new HashSet<(int Stage, int Index)>();
                foreach (var item in selected)
                    Require(selectedPrograms.Add((item.Plan.Stage, item.OriginalProgramIndex)),
                        "Current URP forward needs an occurrence-specific association for selected program " + item.OriginalProgramIndex);
                Require(selected.All(item => item.Plan.Stereo && item.StaticFirstEye == null && item.CameraPosition == null
                    && item.LayerParityRepair == null && item.ConstantCarrier == null && item.UniformClippedExit == null
                    && item.NativeFreeVaryingPair == null && item.OriginalBufferViewReads.Count == 0),
                    "Current URP forward selected cohort has another original input or derivative contract");
                Require(!unshadowed || selected.All(OriginalSpiUnshadowedSourceSupported),
                    "Original-SPI unshadowed execution requires exact static source occurrences without instance or repair services");
                foreach (var item in selected)
                {
                    var originalRecord = Record(item, false); var candidates = new List<int>();
                    foreach (var candidate in Items(Field(pass, item.Plan.Stage == 0 ? "progFragment" : "progVertex"), "m_SubPrograms")
                        .Where(record => Number(record, "m_BlobIndex") >= report.OriginalProgramCount))
                    {
                        var replay = candidate.Clone(); SetNumber(Field(replay, "m_BlobIndex"), item.OriginalProgramIndex);
                        string keyField = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
                        var keys = Items(replay, keyField);
                        if (keys.Count == 0 || Name(Number(keys.Last())) != "ASSET_PIPELINE_COMPATIBILITY") continue;
                        Replace(Array(Field(replay, keyField)), keys.Take(keys.Count - 1).ToList());
                        if (replay.WriteToByteArray(false).SequenceEqual(originalRecord.WriteToByteArray(false))) candidates.Add(checked((int)Number(candidate, "m_BlobIndex")));
                    }
                    RequirePreserved(candidates.Count == 1, "Current forward requires one exact metadata-preserving appended source occurrence");
                    int index = candidates.Single(); appendedIndices.Add(item, index);
                    var originalEnvelope = UnityProgram.Parse(programs[item.OriginalProgramIndex]); var appendedEnvelope = UnityProgram.Parse(programs[index]);
                    RequirePreserved(appendedEnvelope.Keywords.SequenceEqual(originalEnvelope.Keywords.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" })),
                        "Current forward appended selector differs");
                    appendedEnvelope.Keywords = originalEnvelope.Keywords;
                    RequirePreserved(appendedEnvelope.Encode().SequenceEqual(programs[item.OriginalProgramIndex]),
                        "Current forward appended source envelope or instructions changed before adaptation");
                }
                var selectedPixels = selected.Where(item => item.Plan.Stage == 0).ToArray();
                var selectedVertices = selected.Where(item => item.Plan.Stage == 1).ToArray();
                Require(selectedPixels.Length != 0 && selectedVertices.Length != 0, "Current URP forward has no complete directional/no-cookie/no-vertex-light SPI cohort");
                string[] KeyGroup(OriginalSpiSourceData item, string field) => Items(Record(item, false), field).Select(Number).Select(Name).ToArray();
                bool Compatible(OriginalSpiSourceData vertex, OriginalSpiSourceData pixel)
                {
                    var a = Record(vertex, false); var b = Record(pixel, false);
                    if (Number(a, "m_ShaderHardwareTier") != Number(b, "m_ShaderHardwareTier")
                        || UnityProgram.Parse(programs[vertex.OriginalProgramIndex]).ProgramType % 2 != UnityProgram.Parse(programs[pixel.OriginalProgramIndex]).ProgramType % 2) return false;
                    foreach (string field in schema.EntrySize == 8 ? new[] { "m_KeywordIndices" } : new[] { "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    {
                        var common = new HashSet<string>(sources.Where(item => item.Plan.Stage == 1).SelectMany(item => KeyGroup(item, field)), StringComparer.Ordinal);
                        common.IntersectWith(sources.Where(item => item.Plan.Stage == 0).SelectMany(item => KeyGroup(item, field)));
                        if (!KeyGroup(vertex, field).Where(common.Contains).OrderBy(key => key, StringComparer.Ordinal)
                            .SequenceEqual(KeyGroup(pixel, field).Where(common.Contains).OrderBy(key => key, StringComparer.Ordinal))) return false;
                    }
                    return true;
                }
                var selectedPairs = selectedVertices.SelectMany(vertex => selectedPixels.Where(pixel => Compatible(vertex, pixel))
                    .Select(pixel => Tuple.Create(vertex, pixel))).ToArray();
                Require(selectedPairs.Length != 0 && selected.All(item => selectedPairs.Any(pair => pair.Item1 == item || pair.Item2 == item)),
                    "Current forward requires every selected occurrence in a complete original tuple");
                foreach (var pair in selectedPairs)
                {
                    var entries = new[] { pair.Item1, pair.Item2 };
                    var code = entries.Select(item => UnityProgram.Parse(programs[item.OriginalProgramIndex]).Dxbc).ToArray();
                    var layouts = entries.Select((item, i) => OriginalSpiPipelineSourceLayout.Read(Record(item, false), Name, item.Plan.Stage, true, false, false, code[i])).ToArray();
                    Require(!unshadowed || layouts.Any(layout => layout.Buffers.Any(bank => bank.Layout.SourceBufferName == "UnityLighting"
                        && bank.Layout.Members.Any(member => IsStructuralSh(member.Parameter.Semantic)))),
                        "Original-SPI unshadowed current input needs its exact selected SH cohort");
                    var linked = D3D11OriginalSpiPipelineSource.ValidateLink(code, layouts.Select(layout => layout.Plan).ToArray(), out _);
                    Require(linked.Success, "Current forward original complete source link: " + string.Join("; ", linked.Diagnostics));
                    Require(entries.All(item => item.LinkedOriginalProgramIndices.Contains(entries.Single(peer => peer != item).OriginalProgramIndex)),
                        "Current forward report omits its actual compatible stage partner");
                }

                var targetPass = Items(Items(Field(target, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[passIndex];
                var targetNames = Array(Field(targetPass, "m_NameIndices"));
                long Index(string name)
                {
                    foreach (var pair in names) if (pair.Value == name) return pair.Key;
                    long next = names.Keys.Max() + 1; Require(next <= ushort.MaxValue, "Current URP forward name-index capacity exceeded");
                    names.Add(next, name); AppendPair(targetNames, name, (int)next); return next;
                }
                var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray();
                var cameraPrograms = new Dictionary<int,byte[]>();
                var properties = unshadowed ? IndexOriginalSpiProperties(
                    Items(Field(Field(source, "m_ParsedForm"), "m_PropInfo"), "m_Props")) : null;
                Require(!unshadowed || !properties.ContainsKey(StructuralMainColorFieldName),
                    "Current forward color cannot replace an authored property");
                bool bloomFog = unshadowed && selected.Any(HasBloomFogDemand);
                bool bloomOrtho = bloomFog && selectedPixels.Any(pixel =>
                    pixel.Buffers.Any(buffer => buffer.Layout.SourceBufferName == "UnityPerCamera"));
                if (bloomFog)
                {
                    Require(!properties.Keys.Any(name => IsBloomFogField(name) || name == BloomTextureName
                        || name == BloomCoordinatesName || name == BloomFogFieldName || name == BloomOrthoFieldName || name == CameraFieldName)
                        && ShaderSerializationSchema.NonModifiableTextures(source).Count == 0,
                        "Current bloom cannot replace an authored property or immutable texture binding");
                    foreach (var vertex in selectedVertices)
                        VerifyCurrentBloomFog(vertex, selectedPairs.Where(pair => pair.Item1 == vertex)
                            .Select(pair => pair.Item2).ToArray(), programs);
                }
                foreach (var pixel in selectedPixels)
                {
                    var record = Record(pixel, false); var appended = Record(pixel, true);
                    var originalProgram = UnityProgram.Parse(programs[pixel.OriginalProgramIndex]);
                    var generated = UnityProgram.Parse(programs[Added(pixel)]);
                    RequirePreserved(originalProgram.Dxbc.SequenceEqual(generated.Dxbc), "Forward engine adapter requires byte-identical original/generated pixel instructions before adaptation");
                    var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, 0, true, false, false, originalProgram.Dxbc);
                    if (unshadowed)
                    {
                        ReadOriginalSpiUnshadowedLayout(record, 0, layout, Name, properties, version, bloomFog);
                        var unshadowedRecord = Items(Field(targetPass, "progFragment"), "m_SubPrograms")
                            .Single(item => Number(item, "m_BlobIndex") == Added(pixel));
                        MigrateUnshadowedLighting(appended, unshadowedRecord, generated, layout, Name, Index);
                        if (bloomFog) RelocateCurrentBloomFog(generated, unshadowedRecord, Name, Index, layout, bloomOrtho);
                        RequirePreserved(UnityBindings.Rewrite(generated, unshadowedRecord, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(generated.Bindings),
                            "Original-SPI unshadowed derivative envelope and metadata disagree");
                        output[Added(pixel)] = generated.Encode();
                        continue;
                    }
                    var globals = NativeBuffer(layout, "$Globals");
                    var light = NativeBuffer(layout, "UnityLighting");
                    var shadow = NativeBuffer(layout, "UnityShadows");
                    var volume = NativeBuffer(layout, "UnityProbeVolume");
                    RuntimeBufferParameter Vector(OriginalSpsSourceBuffer buffer, string field, int? offset = null)
                    {
                        var members = buffer.Layout.Members.Where(item => item.Parameter.Semantic == field).ToArray();
                        Require(members.Length == 1, "Current forward requires one exact native field: " + field);
                        var member = members[0];
                        var value = member.Parameter;
                        Require(!member.IsMaterialProperty && value.NumericType == UnityShaderNumericType.Float32 && value.ComponentCount == 4
                            && value.MatrixRows == 0 && value.ArrayCount == 0 && value.ByteOffset % 16 == 0 && (!offset.HasValue || value.ByteOffset == offset),
                            "Current forward native field has another type/owner/layout: " + field);
                        return value;
                    }
                    var color = Vector(globals, "_LightColor0"); var direction = Vector(light, "_WorldSpaceLightPos0");
                    var selector = Vector(light, "unity_OcclusionMaskSelector");
                    Vector(shadow, "_LightShadowData", 384); Vector(shadow, "unity_ShadowFadeCenterAndType", 400);
                    Vector(volume, "unity_ProbeVolumeParams", 0);
                    Require(shadow.Layout.ByteSize == 416 && shadow.Layout.Members.Count == 2 && volume.Layout.ByteSize == 112,
                        "Current forward shadow/proxy bank is not the complete recognized layout");
                    var shadowTexture = NativeTexture(layout, "_ShadowMapTexture");
                    var proxyTexture = NativeTexture(layout, "unity_ProbeVolumeSH");
                    Require(shadowTexture.UnityDimension == 5 && proxyTexture.UnityDimension == 3 && shadowTexture.SamplerRegister >= 0,
                        "Current forward requires its actual original array-shadow and 3D-proxy resources");
                    var addresses = new D3D11CurrentUrpForwardAdapter.Addresses { Shadows = shadow.Register,
                        ColorBuffer = globals.Register, ColorRow = color.ByteOffset / 16, LightBuffer = light.Register, LightRow = direction.ByteOffset / 16,
                        Volume = volume.Register, SelectorBuffer = light.Register, SelectorRow = selector.ByteOffset / 16,
                        VolumeTexture = proxyTexture.Register, ShadowTexture = shadowTexture.Register, ShadowSampler = shadowTexture.SamplerRegister };
                    D3D11CurrentUrpForwardAdapter.Result changed;
                    try { changed = D3D11CurrentUrpForwardAdapter.Adapt(originalProgram.Dxbc, layout.Plan, addresses); }
                    catch(UnsupportedProgramException error) { throw new UnsupportedShaderException("Current forward original PS"+pixel.OriginalProgramIndex+": "+error.Message); }
                    foreach (var vertex in selectedPairs.Where(pair => pair.Item2 == pixel).Select(pair => pair.Item1))
                    {
                        var vertexRecord = Record(vertex, false); var vertexBytes = UnityProgram.Parse(programs[vertex.OriginalProgramIndex]).Dxbc;
                        var vertexLayout = OriginalSpiPipelineSourceLayout.Read(vertexRecord, Name, 1, true, false, false, vertexBytes);
                        var draw = NativeBuffer(vertexLayout, "UnityPerDraw");
                        Require(draw.Layout.Members.Any(member => member.Parameter.Semantic == "unity_ObjectToWorld" && member.Parameter.ByteOffset == 0
                            && member.Parameter.MatrixRows == 4 && member.Parameter.ComponentCount == 4 && member.Parameter.NumericType == UnityShaderNumericType.Float32
                            && member.Parameter.ArrayCount == 0 && !member.IsMaterialProperty), "World-position producer lacks its exact native ObjectToWorld field");
                        D3D11CurrentUrpForwardAdapter.VerifyWorldLink(vertexBytes, draw.Register, originalProgram.Dxbc, changed);
                        var camera = NativeBuffer(vertexLayout, "UnityPerCamera");
                        var cameraField = Vector(camera,"_ProjectionParams",64);
                        Require(camera.Layout.ByteSize==128 && camera.Layout.Members.Count==1,
                            "Current forward camera source is not the exact consumed Float32 projection-sign bank");
                        byte[] cameraProgram;
                        try { cameraProgram=D3D11CurrentUrpForwardAdapter.AdaptVertexCamera(vertexBytes,camera.Register,cameraField.ByteOffset/16,originalProgram.Dxbc,changed); }
                        catch(UnsupportedProgramException error) { throw new UnsupportedShaderException("Current forward original VS"+vertex.OriginalProgramIndex+" / PS"+pixel.OriginalProgramIndex+": "+error.Message); }
                        if(cameraPrograms.TryGetValue(vertex.OriginalProgramIndex,out var existingCamera))
                            RequirePreserved(existingCamera.SequenceEqual(cameraProgram),"Paired camera projection adaptations disagree");
                        else cameraPrograms.Add(vertex.OriginalProgramIndex,cameraProgram);
                        Require(vertexLayout.Buffers.All(buffer => buffer.Layout.Members.All(member => !new[] { "_LightColor0", "_WorldSpaceLightPos0",
                            "_LightShadowData", "unity_ShadowFadeCenterAndType", "unity_OcclusionMaskSelector", "unity_ProbeVolumeParams" }.Contains(member.Parameter.Semantic))),
                            "A paired vertex bank needs another current-forward input adaptation");
                    }
                    var edit = new BufferBindingEdit { SourceName = "UnityShadows", TargetName = BufferName, TargetSize = 48 };
                    edit.ParameterOffsets.Add("_LightShadowData", 0); edit.ParameterNames.Add("_LightShadowData", FieldName);
                    edit.ParameterArraySizes.Add("_LightShadowData", 3); edit.ParameterOffsets.Add("unity_ShadowFadeCenterAndType", null);
                    generated.Bindings = UnityBindings.RewriteTextureAlias(generated, appended, Name, new[] { edit },
                        "_ShadowMapTexture", "_ScreenSpaceShadowmapTexture", shadowTexture.Register);
                    generated.Dxbc = changed.Program;
                    var targetRecord = Items(Field(targetPass, "progFragment"), "m_SubPrograms").Single(item => Number(item, "m_BlobIndex") == Added(pixel));
                    var group = Items(targetRecord, "m_ConstantBuffers").Single(item => Name(Number(item, "m_NameIndex")) == "UnityShadows");
                    var binding = Items(targetRecord, "m_ConstantBufferBindings").Single(item => Number(item, "m_NameIndex") == Number(group, "m_NameIndex"));
                    SetNumber(Field(group, "m_NameIndex"), Index(BufferName)); SetNumber(Field(binding, "m_NameIndex"), Index(BufferName)); SetNumber(Field(group, "m_Size"), 48);
                    var field = Items(group, "m_VectorParams").Single(item => Name(Number(item, "m_NameIndex")) == "_LightShadowData").Clone();
                    SetNumber(Field(field, "m_NameIndex"), Index(FieldName)); SetNumber(Field(field, "m_Index"), 0); SetNumber(Field(field, "m_ArraySize"), 3);
                    Replace(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { field });
                    var targetTexture = Items(targetRecord, "m_TextureParams").Single(item => Name(Number(item, "m_NameIndex")) == "_ShadowMapTexture");
                    SetNumber(Field(targetTexture, "m_NameIndex"), Index("_ScreenSpaceShadowmapTexture"));
                    RequirePreserved(UnityBindings.Rewrite(generated, targetRecord, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(generated.Bindings),
                        "Current forward derivative envelope/metadata disagree");
                    output[Added(pixel)] = generated.Encode();
                }
                // The actual native renderer pushes the URP17.3 stereo bank. Change only
                // typed bank addresses and matching envelope/metadata in selected copies.
                foreach (var item in selected)
                {
                    var oldRecord = Record(item, false); var addedRecord = Record(item, true);
                    var layout = OriginalSpiPipelineSourceLayout.Read(oldRecord, Name, item.Plan.Stage, true, false, false,
                        UnityProgram.Parse(programs[item.OriginalProgramIndex]).Dxbc);
                    if (unshadowed && item.Plan.Stage == 1)
                        ReadOriginalSpiUnshadowedLayout(oldRecord, 1, layout, Name, properties, version, bloomFog);
                    // The proved stage pair can route both eyes in the vertex program alone.
                    // A fragment with no stereo bank keeps the lighting rewrite already in output.
                    if (unshadowed && item.Plan.Stage == 0 && !layout.Plan.StereoBuffer.HasValue)
                        continue;
                    int index = Added(item);
                    var program = UnityProgram.Parse(output[index]);
                    // For pixels the shadow edit is already in the target metadata.
                    var targetRecord = Items(Field(targetPass, item.Plan.Stage == 0 ? "progFragment" : "progVertex"), "m_SubPrograms")
                        .Single(record => Number(record, "m_BlobIndex") == index);
                    if (item.Plan.Stage == 1 && bloomFog)
                        RelocateCurrentBloomFog(program, targetRecord, Name, Index, layout, bloomOrtho);
                    if(item.Plan.Stage==1 && !unshadowed)
                    {
                        var cameraEdit=new BufferBindingEdit{SourceName="UnityPerCamera",TargetName=CameraBufferName,TargetSize=16};
                        cameraEdit.ParameterOffsets.Add("_ProjectionParams",0);cameraEdit.ParameterNames.Add("_ProjectionParams",CameraFieldName);
                        program.Bindings=UnityBindings.Rewrite(program,targetRecord,Name,new[]{cameraEdit},new HashSet<string>());
                        program.Dxbc=cameraPrograms[item.OriginalProgramIndex];
                        var cameraGroup=Items(targetRecord,"m_ConstantBuffers").Single(value=>Name(Number(value,"m_NameIndex"))==cameraEdit.SourceName);
                        var cameraBinding=Items(targetRecord,"m_ConstantBufferBindings").Single(value=>Number(value,"m_NameIndex")==Number(cameraGroup,"m_NameIndex"));
                        SetNumber(Field(cameraGroup,"m_NameIndex"),Index(CameraBufferName));SetNumber(Field(cameraBinding,"m_NameIndex"),Index(CameraBufferName));SetNumber(Field(cameraGroup,"m_Size"),16);
                        var cameraField=Items(cameraGroup,"m_VectorParams").Single();SetNumber(Field(cameraField,"m_NameIndex"),Index(CameraFieldName));SetNumber(Field(cameraField,"m_Index"),0);
                    }
                    RetargetNativeStereo(program, targetRecord, layout, item.Plan.Stage, Name, Index);
                    output[index] = program.Encode();
                }
                RequirePreserved(output.Take(report.OriginalProgramCount).Zip(programs.Take(report.OriginalProgramCount), (a, b) => a.SequenceEqual(b)).All(same => same),
                    "Current forward modified a retained original payload");
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
                var proof = new CurrentUrpForwardAdapterProof(source, target, report, version, passIndex,
                    selectedPixels.Select(item => Added(item)).ToArray(), selectedVertices.Select(item => Added(item)).ToArray(),
                    selected.ToDictionary(item => Tuple.Create(item.Plan.Stage, item.OriginalProgramIndex), Added));
                if (unshadowed)
                    proof.originalSpiUnshadowedPairs = new HashSet<Tuple<int, int>>(selectedPairs.Select(pair => Tuple.Create(Added(pair.Item1), Added(pair.Item2))));
                proof.UsesCurrentBloomFog = bloomFog;
                proof.UsesCurrentBloomOrtho = bloomOrtho;
                proof.PrepareReflectionAbsence(source, target);
                if (!proof.HasNoReflectionInputs)
                    proof.originalSpiReflection = proof.PrepareOriginalSpiReflection(source, target);
                return proof;
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        internal static AssetTypeValueField ReadEquivalentOriginalStageRecord(IReadOnlyList<AssetTypeValueField> records, int index)
        {
            AssetTypeValueField first = null;
            byte[] firstBytes = null;
            foreach (var record in records)
            {
                if (Number(record, "m_BlobIndex") != index) continue;
                if (first == null) first = record;
                else
                {
                    if (firstBytes == null) firstBytes = first.WriteToByteArray(false);
                    Require(firstBytes.SequenceEqual(record.WriteToByteArray(false)),
                        "Current URP forward found differing stage records for program " + index
                        + ". Repeated records need an occurrence-specific association.");
                }
            }
            RequirePreserved(first != null, "Current URP forward is missing its stage record for program " + index);
            return first;
        }

        internal static void MigrateUnshadowedLighting(AssetTypeValueField appended, AssetTypeValueField unshadowedRecord,
            UnityProgram generated, OriginalSpiPipelineSourceLayout layout, Func<long, string> Name, Func<string, long> Index,
            string targetBuffer = "UnityLighting", string targetColor = StructuralMainColorFieldName, int? instanceSh = null,
            bool hasDirection = true, D3D11CurrentUrpForwardAdapter.VolumeBounds volumeBounds = null, bool vertex = false)
        {
            var material = NativeBuffer(layout, "$Globals"); var lighting = NativeBuffer(layout, "UnityLighting");
            var colorField = material.Layout.Members.Single(member => member.Parameter.Semantic == "_LightColor0").Parameter;
            const int mainColorOffset = 736;
            bool appendColor = !lighting.Layout.Members.Any(member => member.Parameter.Semantic == "unity_OcclusionMaskSelector");
            var lightingEdit = new BufferBindingEdit { SourceName = "UnityLighting", TargetName = targetBuffer, TargetSize = 768 };
            if (vertex)
            {
                Require(appendColor && instanceSh == null && volumeBounds == null &&
                    !layout.Buffers.Any(b => b.Layout.SourceBufferName == "UnityProbeVolume"),
                    "Vertex color requires a free light row without a probe volume");
                generated.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptUnshadowedVertexColorAndSh(generated.Dxbc,
                    material.Register, colorField.ByteOffset / 16, lighting.Register, mainColorOffset / 16, lightingEdit.TargetSize / 16);
                lightingEdit.AppendedVector = new RuntimeBufferParameter(targetColor, mainColorOffset, 4);
            }
            else if (appendColor)
            {
                // The lighting row is unoccupied. Any proxy access must first be proved
                // unreachable under the actual non-proxy renderer policy.
                if (layout.Buffers.Any(b => b.Layout.SourceBufferName == "UnityProbeVolume"))
                    generated.Dxbc = DxbcCurrentNonProxyVolume.Adapt(generated.Dxbc, layout.Plan,
                        NativeBuffer(layout, "UnityProbeVolume").Register, NativeTexture(layout, "unity_ProbeVolumeSH").Register, out _);
                generated.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptUnshadowedColorAndSh(generated.Dxbc,
                    material.Register, colorField.ByteOffset / 16, lighting.Register, mainColorOffset / 16, lightingEdit.TargetSize / 16, volumeBounds);
                lightingEdit.AppendedVector = new RuntimeBufferParameter(targetColor, mainColorOffset, 4);
            }
            else
            {
                var proxy = NativeBuffer(layout, "UnityProbeVolume");
                var unshadowedProxyTexture = NativeTexture(layout, "unity_ProbeVolumeSH");
                generated.Dxbc = D3D11CurrentUrpForwardAdapter.AdaptStructuralUnshadowed(generated.Dxbc, layout.Plan,
                    new D3D11CurrentUrpForwardAdapter.Addresses { ColorBuffer = material.Register, ColorRow = colorField.ByteOffset / 16,
                        LightBuffer = lighting.Register, LightRow = 0, SelectorBuffer = lighting.Register, SelectorRow = mainColorOffset / 16,
                        Volume = proxy.Register, VolumeTexture = unshadowedProxyTexture.Register }, instanceSh, hasDirection, volumeBounds);
                lightingEdit.ParameterNames.Add("unity_OcclusionMaskSelector", targetColor);
            }
            generated.Bindings = UnityBindings.Rewrite(generated, appended, Name, new[] { lightingEdit }, new HashSet<string>());
            var unshadowedGroup = Items(unshadowedRecord, "m_ConstantBuffers").Single(item => Name(Number(item, "m_NameIndex")) == "UnityLighting");
            var vectors = Items(unshadowedGroup, "m_VectorParams");
            // The first lighting field can be an array, or the bank may contain only
            // matrices. Copy the verified singleton float4 that the DXBC actually read.
            var currentColor = appendColor
                ? Items(Items(unshadowedRecord, "m_ConstantBuffers").Single(item =>
                      Name(Number(item, "m_NameIndex")) == "$Globals"), "m_VectorParams")
                    .Single(item => Name(Number(item, "m_NameIndex")) == "_LightColor0").Clone()
                : vectors.Single(item => Name(Number(item, "m_NameIndex")) == "unity_OcclusionMaskSelector");
            SetNumber(Field(currentColor, "m_NameIndex"), Index(targetColor));
            if (appendColor)
            {
                SetNumber(Field(currentColor, "m_Index"), mainColorOffset);
                ReplaceArray(Array(Field(unshadowedGroup, "m_VectorParams")), vectors.Append(currentColor).ToList());
            }
        }

        // Rebind the same typed camera fields in the executable, Unity envelope
        // and serialized selector. Both native forward paths use this URP layout.
        internal static void RetargetNativeStereo(UnityProgram program, AssetTypeValueField targetRecord,
            OriginalSpiPipelineSourceLayout layout, int stage, Func<long, string> Name, Func<string, long> Index)
        {
            var stereo = NativeBuffer(layout, "UnityStereoGlobals");
            var edit = new BufferBindingEdit { SourceName = "UnityStereoGlobals", TargetName = "UnityStereoViewBuffer", TargetSize = 1056 };
            var rows = new Dictionary<int, int>();
            foreach (var member in stereo.Layout.Members)
            {
                var field = member.Parameter; int targetOffset;
                switch (field.Semantic)
                {
                    case "unity_StereoMatrixP": targetOffset = 0; break;
                    case "unity_StereoMatrixV": targetOffset = 256; break;
                    case "unity_StereoMatrixInvV": targetOffset = 384; break;
                    case "unity_StereoMatrixVP": targetOffset = 512; break;
                    case "unity_StereoCameraProjection": targetOffset = 768; break;
                    case "unity_StereoWorldSpaceCameraPos": targetOffset = 1024; break;
                    default: throw new UnsupportedShaderException("No identical current native stereo field: " + field.Semantic);
                }
                Require(!member.IsMaterialProperty && field.ArrayCount == 2 && field.NumericType == UnityShaderNumericType.Float32
                    && (field.MatrixRows == 4 && field.ComponentCount == 4 || field.Semantic == "unity_StereoWorldSpaceCameraPos"
                        && field.MatrixRows == 0 && field.ComponentCount == 3), "Current native stereo field shape differs");
                edit.ParameterOffsets[field.Semantic] = targetOffset;
                int count = field.MatrixRows == 0 ? 2 : 8;
                for (int row = 0; row < count; row++) rows.Add(field.ByteOffset / 16 + row, targetOffset / 16 + row);
            }
            program.Bindings = UnityBindings.Rewrite(program, targetRecord, Name, new[] { edit }, new HashSet<string>());
            program.Dxbc = D3D11CurrentUrpStereoAdapter.Relocate(program.Dxbc, stage, stereo.Register, rows);
            var group = Items(targetRecord, "m_ConstantBuffers").Single(value => Name(Number(value, "m_NameIndex")) == edit.SourceName);
            var binding = Items(targetRecord, "m_ConstantBufferBindings").Single(value => Number(value, "m_NameIndex") == Number(group, "m_NameIndex"));
            long cameraName = Index(edit.TargetName);
            SetNumber(Field(group, "m_NameIndex"), cameraName);
            SetNumber(Field(binding, "m_NameIndex"), cameraName);
            SetNumber(Field(group, "m_Size"), edit.TargetSize);
            foreach (var field in Items(group, "m_MatrixParams").Concat(Items(group, "m_VectorParams")))
                SetNumber(Field(field, "m_Index"), edit.ParameterOffsets[Name(Number(field, "m_NameIndex"))].Value);
            RequirePreserved(UnityBindings.Rewrite(program, targetRecord, Name, System.Array.Empty<BufferBindingEdit>(), new HashSet<string>()).SequenceEqual(program.Bindings),
                "Current native stereo envelope/metadata disagree");
        }

        private static OriginalSpsSourceBuffer NativeBuffer(OriginalSpiPipelineSourceLayout layout, string name)
        {
            var matches = layout.Buffers.Where(buffer => buffer.Layout.SourceBufferName == name).ToArray();
            Require(matches.Length == 1, "Current forward requires one exact native buffer: " + name);
            return matches[0];
        }

        private static OriginalSpsSourceTexture NativeTexture(OriginalSpiPipelineSourceLayout layout, string name)
        {
            var matches = layout.Textures.Where(texture => texture.BindingName == name).ToArray();
            Require(matches.Length == 1, "Current forward requires one exact native texture: " + name);
            return matches[0];
        }

        /// <summary>Rebuilds this derivative from retained source words and requires byte-identical complete output.</summary>
        /// <param name="candidate">Borrowed derivative tree that will actually be serialized/loaded.</param>
        /// <exception cref="System.IO.InvalidDataException">Tree bytes or deterministic engine replay disagree.</exception>
        public void Validate(AssetTypeValueField candidate)
        {
            ValidateAdaptedTreeIdentity(candidate);
            var source = original.CopyTree();
            var replay = UsesOriginalSpiUnshadowedInputs ? CreateOriginalSpiUnshadowed(source, report, version, PassIndex)
                : UsesTypedMonoInputs ? CreateTypedMonoUnshadowed(source, report, version)
                : UsesMonoStandardUnshadowedInputs ? CreateMonoStandardUnshadowed(source, report, version, PassIndex)
                : UsesStructuralMaterialUnshadowedInputs ? CreateStructuralMaterialUnshadowed(source, report, version, PassIndex)
                : UsesStructuralUnshadowedInputs ? CreateStructuralUnshadowed(source, report, version, PassIndex)
                : Create(source, report, version, PassIndex);
            if (replay.SourceShaderSha256 != SourceShaderSha256 || replay.AdaptedShaderSha256 != AdaptedShaderSha256
                || replay.ReportedOriginalShaderSha256 != ReportedOriginalShaderSha256
                || replay.ReconstructedIntrinsicSourceSha256 != ReconstructedIntrinsicSourceSha256)
                throw new System.IO.InvalidDataException("Current forward raw-word replay differs");
        }
        internal void ValidateAdaptedTreeIdentity(AssetTypeValueField candidate)
        {
            if (candidate == null || Hash(candidate.WriteToByteArray(false)) != AdaptedShaderSha256)
                throw new System.IO.InvalidDataException("Current forward derivative has another complete Shader identity");
        }

        internal static Dictionary<string, AssetTypeValueField> IndexOriginalSpiProperties(
            IReadOnlyList<AssetTypeValueField> declarations)
        {
            var properties = new Dictionary<string, AssetTypeValueField>(declarations.Count, StringComparer.Ordinal);
            foreach (var property in declarations)
            {
                string name = Text(property, "m_Name");
                if (!properties.TryGetValue(name, out var existing))
                {
                    properties.Add(name, property);
                    continue;
                }
                // This is only a binding index. Every authored row, including its display label, stays in the shader.
                Require(existing.Children.Count == property.Children.Count,
                    "Current forward repeated authored property has conflicting fields: " + name);
                for (int i = 0; i < property.Children.Count; i++)
                {
                    var left = existing.Children[i];
                    var right = property.Children[i];
                    Require(left.FieldName == right.FieldName && (left.FieldName == "m_Description"
                        || left.WriteToByteArray(false).SequenceEqual(right.WriteToByteArray(false))),
                        "Current forward repeated authored property has conflicting fields: " + name + "." + right.FieldName);
                }
            }
            return properties;
        }

        private static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static AssetTypeValueField RebuildCompleteOriginal(AssetTypeValueField converted, ShaderConversionReport report, string version)
        {
            var schema = ShaderSerializationSchema.Read(converted);
            var programs = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true).TargetPrograms;
            RequirePreserved(programs.Count == report.OutputProgramCount && report.OriginalProgramCount > 0
                && report.OriginalProgramCount <= programs.Count, "Current forward source prefix/report table differs");
            var before = converted.Clone();
            foreach (var subshader in Items(Field(before, "m_ParsedForm"), "m_SubShaders"))
            foreach (var pass in Items(subshader, "m_Passes"))
            {
                if (Number(pass, "m_Type") != 0 || OriginalProceduralSourceProfile.IsProgramless(pass)) continue;
                var names = Items(pass, "m_NameIndices");
                RequirePreserved(names.Count > 0 && Text(names.Last(), "first") == "ASSET_PIPELINE_COMPATIBILITY",
                    "Current forward source reconstruction lacks the exact appended compatibility selector");
                Replace(Array(Field(pass, "m_NameIndices")), names.Take(names.Count - 1).Select(item => item.Clone()).ToList());
                foreach (string stage in new[] { "progVertex", "progGeometry", "progFragment" })
                {
                    var records = Array(Field(Field(pass, stage), "m_SubPrograms"));
                    Replace(records, records.Children.Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                }
            }
            ShaderProgramLayout.Read(before, schema.EntrySize, version, true).Write(programs.Take(report.OriginalProgramCount).ToArray());
            return before;
        }
        private static void Replace(AssetTypeValueField array, List<AssetTypeValueField> values)
        { array.Children = values; array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(values.Count)); }
    }
}
