using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Exact retained source-MONO vertex/pixel cohort for one authored depth ShadowCaster pass.</summary>
    /// <remarks>The complete source-control report replay authenticates the original prefix and paired SPI lineage.
    /// This proof selects unchanged original MONO records only. It supplies no Unity draw, shadow atlas, per-slice
    /// matrices, native values, Texture3D global or runtime admission.</remarks>
    public sealed partial class OriginalPipelineRetainedMonoShadowCasterProof
    {
        private readonly ShaderConversionReport report;
        private readonly string shaderHash;

        private OriginalPipelineRetainedMonoShadowCasterProof(ShaderConversionReport report, string shaderHash, int passIndex,
            OriginalPipelineRetainedMonoShadowCasterStage vertex, OriginalPipelineRetainedMonoShadowCasterStage pixel,
            OriginalPipelineRetainedMonoShadowCasterViewport sourceViewport,
            IReadOnlyDictionary<string, bool> states, IEnumerable<string> features,
            IEnumerable<string> globalFeatures, IEnumerable<string> localFeatures,
            IEnumerable<string> selectedGlobalKeywords, IEnumerable<string> selectedLocalKeywords, string passHash)
        {
            this.report = report; this.shaderHash = shaderHash; PassIndex = passIndex; Vertex = vertex; Pixel = pixel;
            SourceViewport = sourceViewport;
            FeatureKeywords = System.Array.AsReadOnly(features.ToArray()); SelectedFeatureStates =
                new ReadOnlyDictionary<string, bool>(states.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
            SelectedGlobalKeywords = System.Array.AsReadOnly(selectedGlobalKeywords.OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray());
            SelectedLocalKeywords = System.Array.AsReadOnly(selectedLocalKeywords.OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray());
            GlobalFeatureKeywords = System.Array.AsReadOnly(globalFeatures.OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray());
            LocalFeatureKeywords = System.Array.AsReadOnly(localFeatures.OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray());
            OriginalPassSha256 = passHash;
        }

        /// <summary>The explicitly selected authored pass index.</summary>
        public int PassIndex { get; }
        /// <summary>Whole original serialized pass identity.</summary>
        public string OriginalPassSha256 { get; }
        /// <summary>The exact retained original MONO vertex stage and complete input layouts.</summary>
        public OriginalPipelineRetainedMonoShadowCasterStage Vertex { get; }
        /// <summary>The exact retained original MONO pixel stage and complete input layouts.</summary>
        public OriginalPipelineRetainedMonoShadowCasterStage Pixel { get; }
        /// <summary>Exact source screen-position obligation, when the retained pixel program consumes SV_POSITION.x or .y.</summary>
        /// <remarks>The source VS selects implicit viewport zero. A consumer must apply the current actual shadow-slice viewport to the draw;
        /// this proof supplies neither the slice rectangle nor a target attachment.</remarks>
        public OriginalPipelineRetainedMonoShadowCasterViewport SourceViewport { get; }
        /// <summary>Complete variable non-stereo feature-keyword domain for this pass.</summary>
        public IReadOnlyList<string> FeatureKeywords { get; }
        /// <summary>Exact caller-selected selector state validated against both original stage records.</summary>
        public IReadOnlyDictionary<string, bool> SelectedFeatureStates { get; }
        /// <summary>Exact union of the selected original VS and PS global keyword records.</summary>
        public IReadOnlyList<string> SelectedGlobalKeywords { get; }
        /// <summary>Exact union of the selected original VS and PS local keyword records.</summary>
        public IReadOnlyList<string> SelectedLocalKeywords { get; }
        /// <summary>Variable selector keywords declared as global in the source records.</summary>
        public IReadOnlyList<string> GlobalFeatureKeywords { get; }
        /// <summary>Variable selector keywords declared as local in the source records.</summary>
        public IReadOnlyList<string> LocalFeatureKeywords { get; }
        /// <summary>Always false; complete per-slice shadow inputs, atlas ownership and actual submission remain unfulfilled.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Rebuilds the original program prefix, independently replays the full source-control report, and selects one exact MONO depth cohort.</summary>
        /// <param name="converted">Unchanged converted Shader tree containing the retained source program prefix.</param>
        /// <param name="report">The exact conversion report used for this Shader.</param>
        /// <param name="version">The Shader's serialized Unity version.</param>
        /// <param name="passIndex">Explicit authored pass index.</param>
        /// <param name="featureStates">Complete values for the returned variable feature domain.</param>
        /// <returns>An immutable source proof with exact MONO stage records and retained native binding layouts.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="NotSupportedException">The pass, source-control family, stage topology or selectors are outside this route.</exception>
        /// <exception cref="System.IO.InvalidDataException">The reconstructed prefix, replay, typed source or selected stage link disagrees.</exception>
        public static OriginalPipelineRetainedMonoShadowCasterProof Create(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex, IReadOnlyDictionary<string, bool> featureStates)
        {
            if (converted == null || report == null || version == null || featureStates == null) throw new ArgumentNullException();
            try
            {
                var schema = ShaderSerializationSchema.Read(converted);
                var subshaders = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
                Require(!schema.IsPlayer && subshaders.Count == 1, "Retained-MONO shadow proof requires one editor-schema source subshader");
                var original = OriginalPipelineSourceControlReplay.RebuildOriginalPrefix(converted, report, version);
                OriginalPipelineSourceControlReplay.Verify(original, converted, report, version);
                var sources = report.RuntimeRequirements.Where(requirement => requirement.Kind == OriginalPipelineSourceControlProfile.Kind
                    || requirement.OriginalTessellationSource?.SourceControl != null).ToArray();
                Require(sources.Length != 0 && sources.Length == report.StageConversions.Count
                    && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                    && sources.All(requirement => requirement.Kind == OriginalPipelineSourceControlProfile.Kind
                        && requirement.SubShaderIndex == 0 && requirement.PassIndex.HasValue
                        && requirement.OriginalTessellationSource?.SourceControl != null
                        && requirement.OriginalTessellationSource.PairedStaticGeometryCorrection == null
                        && !requirement.OriginalTessellationSource.RuntimeAdmissionAllowed)
                    && !report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null || requirement.OriginalSpsSource != null
                        || requirement.OriginalInstanceSource != null || requirement.Original2021Source != null || requirement.ObjectInstancing != null
                        || requirement.InstanceStage != null || requirement.OriginalMonoInstanceBank != null),
                    "Retained-MONO shadow proof requires a complete, unmixed source-control report");
                var passSources = sources.Where(requirement => requirement.PassIndex == passIndex)
                    .Select(requirement => new MonoLineage(requirement.OriginalTessellationSource.Stage,
                        requirement.OriginalTessellationSource.PairedMonoProgramIndices)).ToArray();
                return SelectRetainedMono(converted, report, version, passIndex, featureStates, original, passSources);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static OriginalPipelineRetainedMonoShadowCasterProof SelectRetainedMono(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex, IReadOnlyDictionary<string, bool> featureStates,
            AssetTypeValueField original, IReadOnlyList<MonoLineage> passSources, bool sourceControl = true)
        {
            var schema = ShaderSerializationSchema.Read(original);
            var passes = Items(Items(Field(original, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
            Require(passIndex >= 0 && passIndex < passes.Count, "Retained-MONO shadow pass index is outside the original shader");
            var pass = passes[passIndex];
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Text(tag, "second")).ToArray();
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && tags.Length == 1
                && tags[0].Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(stage =>
                    !pass.Children.Any(field => field.FieldName == stage) || Items(Field(pass, stage), "m_SubPrograms").Count == 0),
                "Retained-MONO route requires one authored executable VS/PS ShadowCaster without GS, tessellation or ray stages");

            Require(passSources.Count != 0 && passSources.All(source => source.Stage == 1 || source.Stage == 0),
                "Retained-MONO ShadowCaster lacks complete replayed vertex/pixel lineage");
            string keywordField = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var names = Items(pass, "m_NameIndices").ToDictionary(item => Number(Field(item, "second")), item => Text(item, "first"));
            string Name(long index)
            {
                Require(names.TryGetValue(index, out var value), "Retained-MONO source selector name is missing");
                return value;
            }
            var storage = ShaderProgramLayout.Read(original, schema.EntrySize, version);
            var programs = storage.TargetPrograms;
            var vertexIndices = new HashSet<int>(passSources.Where(source => source.Stage == 1).SelectMany(source => source.PairedMonoProgramIndices));
            var pixelIndices = new HashSet<int>(passSources.Where(source => source.Stage == 0).SelectMany(source => source.PairedMonoProgramIndices));
            var vertex = ReadMonoEntries(pass, storage, programs, "progVertex", 1, keywordField, schema.EntrySize, Name, vertexIndices);
            var pixel = ReadMonoEntries(pass, storage, programs, "progFragment", 0, keywordField, schema.EntrySize, Name, pixelIndices);
            Require(vertex.Length != 0 && pixel.Length != 0, "Retained-MONO depth shadow has no source vertex/pixel variants");
            ValidateMonoLineage(passSources, vertex, 1);
            ValidateMonoLineage(passSources, pixel, 0);

            var vertexGlobalFeatures = VariableKeywords(vertex, global: true);
            var pixelGlobalFeatures = VariableKeywords(pixel, global: true);
            var vertexLocalFeatures = VariableKeywords(vertex, global: false);
            var pixelLocalFeatures = VariableKeywords(pixel, global: false);
            var globalFeatures = vertexGlobalFeatures.Concat(pixelGlobalFeatures).Distinct(StringComparer.Ordinal).ToArray();
            var localFeatures = vertexLocalFeatures.Concat(pixelLocalFeatures).Distinct(StringComparer.Ordinal).ToArray();
            RequirePreserved(!globalFeatures.Intersect(localFeatures, StringComparer.Ordinal).Any(),
                "Retained-MONO source feature is classified as both local and global");
            var vertexFeatures = vertexGlobalFeatures.Concat(vertexLocalFeatures).Distinct(StringComparer.Ordinal)
                .OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
            var pixelFeatures = pixelGlobalFeatures.Concat(pixelLocalFeatures).Distinct(StringComparer.Ordinal)
                .OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
            var features = globalFeatures.Concat(localFeatures).Distinct(StringComparer.Ordinal)
                .OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
            Require(features.Length <= 256 && (long)features.Length * Math.Max(vertex.Length, pixel.Length) <= 32768
                && featureStates.Count == features.Length && features.All(featureStates.ContainsKey),
                "Retained-MONO shadow selector state is incomplete or exceeds the bounded source domain");

            var vertexDomain = new HashSet<string>(vertex.SelectMany(entry => entry.Keywords), StringComparer.Ordinal);
            var pixelDomain = new HashSet<string>(pixel.SelectMany(entry => entry.Keywords), StringComparer.Ordinal);
            var pairs = (from v in vertex where Matches(v, vertexFeatures, featureStates)
                         from p in pixel where Matches(p, pixelFeatures, featureStates)
                         where v.Tier == p.Tier && v.Program.ProgramType % 2 == p.Program.ProgramType % 2
                             && v.Keywords.Contains("SHADOWS_DEPTH") && p.Keywords.Contains("SHADOWS_DEPTH")
                             && !v.Keywords.Contains("SHADOWS_CUBE") && !p.Keywords.Contains("SHADOWS_CUBE")
                             && !v.Keywords.Any(IsStereoOrInstancingKeyword) && !p.Keywords.Any(IsStereoOrInstancingKeyword)
                             && !vertexDomain.Intersect(pixelDomain).Any(keyword => v.Keywords.Contains(keyword) != p.Keywords.Contains(keyword))
                         select (Vertex: v, Pixel: p)).ToArray();
            Require(pairs.Length == 1, "Retained-MONO SHADOWS_DEPTH selector must resolve one exact complete original VS/PS pair");
            var selected = pairs[0];
            var sourcePrograms = new[] { selected.Vertex.Program.Dxbc, selected.Pixel.Program.Dxbc };
            var sourcePlans = new[] { selected.Vertex.Layout.Plan, selected.Pixel.Layout.Plan };
            var link = sourceControl
                ? D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(sourcePrograms, sourcePlans, out _, out _)
                : D3D11Original2021Source.ValidateLink(sourcePrograms[0],
                    OriginalSpiSourceLayout.Read(selected.Vertex.Record, Name, 1, false).Plan, sourcePrograms[1],
                    OriginalSpiSourceLayout.Read(selected.Pixel.Record, Name, 0, false).Plan);
            DxbcOriginalPipelineViewportProof sourceViewport = null;
            if (!link.Success && sourceControl)
            {
                var viewportLink = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlViewportLink(
                    sourcePrograms, sourcePlans, out _, out _, out sourceViewport);
                if (viewportLink.Success) link = viewportLink;
            }
            RequirePreserved(link.Success, "Retained-MONO source stage link: " + string.Join("; ", link.Diagnostics));
            if (sourceViewport != null)
                RequirePreserved(!sourceViewport.StereoInstancing && sourceViewport.VertexSha256 == Hash(sourcePrograms[0])
                    && sourceViewport.PixelSha256 == Hash(sourcePrograms[1]),
                    "Retained-MONO source viewport witness does not identify the exact selected VS/PS pair");

            var vertexData = selected.Vertex.ToData();
            var pixelData = selected.Pixel.ToData();
            var viewportData = sourceViewport == null ? null
                : new OriginalPipelineRetainedMonoShadowCasterViewport(vertexData, pixelData,
                    sourceViewport.PositionInputRegister, sourceViewport.PositionConsumedMask);
            var selectedGlobalKeywords = MergeKeywordRecords(selected.Vertex.Global, selected.Pixel.Global);
            var selectedLocalKeywords = MergeKeywordRecords(selected.Vertex.Local, selected.Pixel.Local);
            RequirePreserved(!selectedGlobalKeywords.Intersect(selectedLocalKeywords, StringComparer.Ordinal).Any(),
                "Retained-MONO source stages classify a selected keyword as both local and global");
            return new OriginalPipelineRetainedMonoShadowCasterProof(report, Hash(converted.WriteToByteArray(false)), passIndex,
                vertexData, pixelData, viewportData, featureStates, features,
                globalFeatures, localFeatures,
                selectedGlobalKeywords, selectedLocalKeywords, Hash(pass.WriteToByteArray(false)));
        }

        private sealed class MonoLineage
        {
            internal MonoLineage(int stage, IReadOnlyList<int> paired) { Stage = stage; PairedMonoProgramIndices = paired; }
            internal readonly int Stage;
            internal readonly IReadOnlyList<int> PairedMonoProgramIndices;
        }

        /// <summary>Revalidates that the source proof still belongs to this exact tree/report pair.</summary>
        public void Validate(AssetTypeValueField converted, ShaderConversionReport candidate)
        {
            if (converted == null || !ReferenceEquals(report, candidate) || shaderHash != Hash(converted.WriteToByteArray(false)))
                throw new System.IO.InvalidDataException("Retained-MONO shadow proof belongs to another exact tree or report");
        }

        private static RetainedEntry[] ReadMonoEntries(AssetTypeValueField pass, ShaderProgramLayout storage, IReadOnlyList<byte[]> programs,
            string stageName, int stage, string keywordField, int entrySize, Func<long, string> name, HashSet<int> expectedIndices)
        {
            var result = new List<RetainedEntry>();
            foreach (var record in storage.TargetRecords(pass, stageName))
            {
                int index = checked((int)Number(record, "m_BlobIndex"));
                if (!expectedIndices.Contains(index)) continue;
                RequirePreserved(index >= 0 && index < programs.Count, "Retained-MONO source record points outside its original program table");
                string[] global = Items(record, keywordField).Select(item => name(Number(item))).ToArray();
                string[] local = entrySize == 8 ? System.Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(item => name(Number(item))).ToArray();
                var keywords = new HashSet<string>(global.Concat(local), StringComparer.Ordinal);
                Require(!keywords.Any(IsStereoKeyword), "Retained-MONO source record unexpectedly carries a stereo selector");
                var program = UnityProgram.Parse(programs[index]);
                RequirePreserved(program.ProgramType == Number(record, "m_GpuProgramType")
                    && program.Keywords.SequenceEqual(global) && program.LocalKeywords.SequenceEqual(local)
                    && UnityBindings.Rewrite(program, record, name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                    "Retained-MONO source record metadata or native bindings changed");
                var layout = OriginalSpiPipelineSourceLayout.Read(record, name, stage, false, false, false, program.Dxbc);
                result.Add(new RetainedEntry(index, global, local, keywords, record, program, layout));
            }
            return result.ToArray();
        }

        private static void ValidateMonoLineage(IReadOnlyList<MonoLineage> sources, IReadOnlyList<RetainedEntry> entries, int stage)
        {
            var expected = sources.Where(source => source.Stage == stage).SelectMany(source => source.PairedMonoProgramIndices).Distinct().OrderBy(index => index).ToArray();
            var actual = entries.Select(entry => entry.Index).Distinct().OrderBy(index => index).ToArray();
            RequirePreserved(expected.Length != 0 && actual.SequenceEqual(expected), "Retained-MONO source-control pair indices do not cover the exact original stage records");
        }

        private static string[] VariableKeywords(IReadOnlyList<RetainedEntry> entries, bool global)
        {
            IEnumerable<string> Keywords(RetainedEntry entry) => global ? entry.Global : entry.Local;
            var common = new HashSet<string>(Keywords(entries[0]), StringComparer.Ordinal);
            foreach (var entry in entries) common.IntersectWith(Keywords(entry));
            return entries.SelectMany(Keywords).Distinct(StringComparer.Ordinal)
                .Where(keyword => !common.Contains(keyword)).OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
        }

        private static bool Matches(RetainedEntry entry, IReadOnlyList<string> features, IReadOnlyDictionary<string, bool> states)
        {
            for (int index = 0; index < features.Count; index++)
                if (entry.Keywords.Contains(features[index]) != states[features[index]]) return false;
            return true;
        }

        private static string[] MergeKeywordRecords(IEnumerable<string> vertex, IEnumerable<string> pixel)
        {
            var vertexKeywords = new HashSet<string>(vertex, StringComparer.Ordinal);
            var pixelKeywords = new HashSet<string>(pixel, StringComparer.Ordinal);
            return vertexKeywords.Union(pixelKeywords, StringComparer.Ordinal).OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
        }

        private static bool IsStereoKeyword(string keyword) => keyword == "STEREO_INSTANCING_ON"
            || keyword == "UNITY_SINGLE_PASS_STEREO" || keyword == "STEREO_MULTIVIEW_ON";
        private static bool IsStereoOrInstancingKeyword(string keyword) => IsStereoKeyword(keyword)
            || keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON";

        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }

        private sealed class RetainedEntry
        {
            internal RetainedEntry(int index, string[] global, string[] local, HashSet<string> keywords, AssetTypeValueField record,
                UnityProgram program, OriginalSpiPipelineSourceLayout layout)
            { Index = index; Global = global; Local = local; Keywords = keywords; Record = record; Program = program; Layout = layout; }
            internal int Index { get; }
            internal int Tier => checked((int)Number(Record, "m_ShaderHardwareTier"));
            internal string[] Global { get; }
            internal string[] Local { get; }
            internal HashSet<string> Keywords { get; }
            internal AssetTypeValueField Record { get; }
            internal UnityProgram Program { get; }
            internal OriginalSpiPipelineSourceLayout Layout { get; }
            internal OriginalPipelineRetainedMonoShadowCasterStage ToData() => new OriginalPipelineRetainedMonoShadowCasterStage(
                Index, checked((int)Program.ProgramType), Hash(Record.WriteToByteArray(false)), Hash(Program.Encode()), Hash(Program.Dxbc), Global, Local,
                Layout.Buffers, Layout.Textures, Layout.Samplers);
        }
    }

    /// <summary>An exact unchanged original-MONO stage record and all of its native binding descriptors.</summary>
    public sealed class OriginalPipelineRetainedMonoShadowCasterStage
    {
        internal OriginalPipelineRetainedMonoShadowCasterStage(int index, int programType, string recordHash, string envelopeHash,
            string dxbcHash, IEnumerable<string> global, IEnumerable<string> local, IReadOnlyList<OriginalSpsSourceBuffer> buffers,
            IReadOnlyList<OriginalSpsSourceTexture> textures, IReadOnlyList<OriginalSpsSourceSampler> samplers)
        {
            OriginalProgramIndex = index; ProgramType = programType; RecordSha256 = recordHash; EnvelopeSha256 = envelopeHash;
            DxbcSha256 = dxbcHash; GlobalKeywords = System.Array.AsReadOnly(global.ToArray()); LocalKeywords = System.Array.AsReadOnly(local.ToArray());
            Buffers = System.Array.AsReadOnly(buffers.ToArray()); Textures = System.Array.AsReadOnly(textures.ToArray()); InlineSamplers = System.Array.AsReadOnly(samplers.ToArray());
        }
        /// <summary>Original source program-table index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Exact original Unity subprogram type.</summary>
        public int ProgramType { get; }
        /// <summary>Hash of the whole original serialized stage record.</summary>
        public string RecordSha256 { get; }
        /// <summary>Hash of the whole original Unity program envelope.</summary>
        public string EnvelopeSha256 { get; }
        /// <summary>Hash of the unchanged original D3D11 program bytes.</summary>
        public string DxbcSha256 { get; }
        /// <summary>Exact original global keyword selectors.</summary>
        public IReadOnlyList<string> GlobalKeywords { get; }
        /// <summary>Exact original local keyword selectors.</summary>
        public IReadOnlyList<string> LocalKeywords { get; }
        /// <summary>Every original bound buffer group, register, full extent and typed layout.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> Buffers { get; }
        /// <summary>Every original texture register, dimension and associated sampler slot.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>Every original inline sampler register and descriptor.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> InlineSamplers { get; }
    }

    /// <summary>Exact original-MONO pixel screen-position requirement for a retained ShadowCaster.</summary>
    /// <remarks>This source VS has no SV_ViewportArrayIndex, so it uses implicit source viewport zero. The consumer must set
    /// the real selected shadow-slice viewport for the matching atlas attachment before drawing. Slice selection, rect,
    /// scissor, matrices and raster state remain separate runtime inputs.</remarks>
    public sealed class OriginalPipelineRetainedMonoShadowCasterViewport
    {
        internal OriginalPipelineRetainedMonoShadowCasterViewport(OriginalPipelineRetainedMonoShadowCasterStage vertex,
            OriginalPipelineRetainedMonoShadowCasterStage pixel, int positionInputRegister, int positionConsumedMask)
        {
            if (vertex == null || pixel == null || positionInputRegister < 0 || (positionConsumedMask & 3) == 0
                || (positionConsumedMask & ~15) != 0) throw new ArgumentException("Retained-MONO source viewport witness is invalid.");
            VertexProgramIndex = vertex.OriginalProgramIndex; VertexRecordSha256 = vertex.RecordSha256;
            VertexEnvelopeSha256 = vertex.EnvelopeSha256; VertexDxbcSha256 = vertex.DxbcSha256;
            PixelProgramIndex = pixel.OriginalProgramIndex; PixelRecordSha256 = pixel.RecordSha256;
            PixelEnvelopeSha256 = pixel.EnvelopeSha256; PixelDxbcSha256 = pixel.DxbcSha256;
            PixelPositionInputRegister = positionInputRegister; PixelPositionConsumedMask = positionConsumedMask;
        }

        /// <summary>Source selector is implicit viewport zero; no viewport-array index is emitted by this MONO vertex program.</summary>
        public int SourceViewportIndex => 0;
        /// <summary>Exact original vertex program-table index.</summary>
        public int VertexProgramIndex { get; }
        /// <summary>Hash of the exact original vertex stage record.</summary>
        public string VertexRecordSha256 { get; }
        /// <summary>Hash of the exact original vertex Unity program envelope.</summary>
        public string VertexEnvelopeSha256 { get; }
        /// <summary>Hash of the exact original vertex DXBC.</summary>
        public string VertexDxbcSha256 { get; }
        /// <summary>Exact original pixel program-table index.</summary>
        public int PixelProgramIndex { get; }
        /// <summary>Hash of the exact original pixel stage record.</summary>
        public string PixelRecordSha256 { get; }
        /// <summary>Hash of the exact original pixel Unity program envelope.</summary>
        public string PixelEnvelopeSha256 { get; }
        /// <summary>Hash of the exact original pixel DXBC.</summary>
        public string PixelDxbcSha256 { get; }
        /// <summary>Original pixel SV_POSITION input register.</summary>
        public int PixelPositionInputRegister { get; }
        /// <summary>Consumed SV_POSITION lane mask; bit0 is x and bit1 is y.</summary>
        public int PixelPositionConsumedMask { get; }
        /// <summary>Always true: runtime must set the actual target shadow slice's viewport before this draw.</summary>
        public bool RequiresExactShadowSliceViewport => true;
        /// <summary>Always false: no slice values or native viewport provider are included.</summary>
        public bool RuntimeValuesSupplied => false;
    }
}
