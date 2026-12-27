using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Stored material identity and candidate SPI pairs, with any preparation hold scoped to this owner.</summary>
    public sealed class PreparedParticleForwardMaterial
    {
        internal PreparedParticleForwardMaterial(PreparedMaterialSourceOwner owner)
        {
            Report = owner.Report; MemberId = owner.Material.MemberId; PathId = owner.Material.PathId;
        }
        /// <summary>Conversion report of the Shader referenced by this stored particle Material.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Graph member ID of the serialized file that owns the Material.</summary>
        public string MemberId { get; }
        /// <summary>Signed PathID of the Material within its owning graph member.</summary>
        public long PathId { get; }
        /// <summary>Original vertex and fragment program table indices eligible for the Material's selected role.</summary>
        public IReadOnlyList<(int Vertex, int Fragment)> OriginalProgramPairs { get; internal set; }
            = Array.Empty<(int Vertex, int Fragment)>();
        /// <summary>Candidate pairs whose source records declare camera depth. The consuming draw must qualify that input.</summary>
        public IReadOnlyList<(int Vertex, int Fragment)> SceneDepthProgramPairs { get; internal set; }
            = Array.Empty<(int Vertex, int Fragment)>();
        internal IReadOnlyDictionary<string, bool> MaterialKeywordStates { get; set; }
        /// <summary>Source vertex signature inputs that any retained pair reads. Matching these to a live producer is separate.</summary>
        public IReadOnlyList<Core.StageInput> ConsumedVertexInputs { get; internal set; } = Array.Empty<Core.StageInput>();
        /// <summary>Cold preparation hold. No hold does not imply runtime admission.</summary>
        public string HoldReason { get; internal set; }
    }

    internal sealed class PreparedParticleForwardSelection
    {
        internal readonly List<PreparedParticleForwardMaterial> Owners = new List<PreparedParticleForwardMaterial>();
        internal readonly Dictionary<ShaderConversionReport, IReadOnlyList<(int Vertex, int Fragment)>> Requests
            = new Dictionary<ShaderConversionReport, IReadOnlyList<(int Vertex, int Fragment)>>();

        internal static PreparedParticleForwardSelection Read(OriginalPreparedGraphContentPlan source, PreviewOriginalCaptureScope scope,
            CancellationToken token, bool nativeTransparent = false)
        {
            var result = new PreparedParticleForwardSelection();
            if (scope == null) return result;
            var manager = new AssetsManager();
            var files = new Dictionary<string, AssetsFileInstance>(StringComparer.Ordinal);
            var archives = new Dictionary<PreparedBundleArchiveKind, BundleFileInstance>();
            ILookup<(string MemberId, long PathId), ShaderConversion.Experimental.OriginalDependencies.OriginalGraphPointerOccurrence> pointers = null;
            try
            {
                foreach (var report in source.NativeOriginalReports.OrderBy(item => source.Source.Shader(item).MemberId, StringComparer.Ordinal)
                    .ThenBy(item => item.ShaderPathId))
                {
                    token.ThrowIfCancellationRequested();
                    var omission = scope.FindOmission(report);
                    if (omission == null) continue;
                    var owners = source.Source.NativeMaterialOwners(report).OrderBy(owner => owner.Material.MemberId, StringComparer.Ordinal)
                        .ThenBy(owner => owner.Material.PathId).ToArray();
                    if (owners.Length == 0) continue;
                    if (pointers == null)
                        pointers = source.Source.Graph.Pointers.Where(edge => edge.OwnerClassId == (int)AssetClassID.Material
                            && edge.Field == "/m_Shader").ToLookup(edge => (edge.SourceMemberId, edge.OwnerPathId));
                    var shader = ReadTree(source.Source.Shader(report), out bool shaderBigEndian);
                    if (shaderBigEndian || PreviewCameraCaptureArtifact.Hash(shader.WriteToByteArray(false)) != omission.SourceShaderSha256)
                        throw new InvalidDataException("Particle selection requires the exact retained Shader in the omission proof.");

                    PreviewMonoShaderContract.ParticleForwardSelectors selectors = null;
                    string shaderHold = null;
                    try { selectors = new PreviewMonoShaderContract.ParticleForwardSelectors(shader, report); }
                    catch (InvalidDataException failure) { shaderHold = failure.Message; }
                    var pairs = new HashSet<(int Vertex, int Fragment)>();
                    foreach (var owner in owners)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = new PreparedParticleForwardMaterial(owner) { HoldReason = shaderHold };
                        result.Owners.Add(entry);
                        if (shaderHold != null) continue;
                        var material = ReadTree(owner.Material, out _);
                        var pointer = PreviewMonoShaderContract.Get(material, "m_Shader");
                        var expected = pointers[(owner.Material.MemberId, owner.Material.PathId)].Single();
                        if (expected.TargetMemberId != owner.Shader.MemberId || expected.PathId != owner.Shader.PathId
                            || pointer["m_PathID"].AsLong != expected.PathId || pointer["m_FileID"].AsInt != expected.FileId)
                            throw new InvalidDataException("Stored Material does not have its exact retained Shader association.");
                        try
                        {
                            var selected = selectors.ForMaterial(material, token, out var keywordStates);
                            if (nativeTransparent) selected = selectors.ProveNativeTransparent(material, selected);
                            var inputs = selectors.ConsumedVertexInputs(selected);
                            pairs.UnionWith(selected);
                            entry.OriginalProgramPairs = Array.AsReadOnly(selected);
                            entry.SceneDepthProgramPairs = Array.AsReadOnly(selected.Where(selectors.DeclaresSceneDepth).ToArray());
                            entry.MaterialKeywordStates = keywordStates;
                            entry.ConsumedVertexInputs = Array.AsReadOnly(inputs);
                        }
                        catch (InvalidDataException failure) { entry.HoldReason = failure.Message; }
                    }
                    if (pairs.Count != 0)
                        result.Requests.Add(report, pairs.OrderBy(pair => pair.Vertex).ThenBy(pair => pair.Fragment).ToArray());
                }
                return result;
            }
            finally { manager.UnloadAll(); }

            AssetTypeValueField ReadTree(PreparedSourceObjectIdentity identity, out bool bigEndian)
            {
                if (!files.TryGetValue(identity.MemberId, out var file))
                {
                    if (!archives.TryGetValue(identity.Archive, out var archive))
                    {
                        PreparationArchive bytes = identity.Archive == PreparedBundleArchiveKind.Consumer
                            ? source.Data.ConsumerBytes : source.Data.SharedBytes;
                        archive = bytes.OpenBundle(manager, "particle-material-source-" + identity.Archive);
                        archives.Add(identity.Archive, archive);
                    }
                    int index = Enumerable.Range(0, archive.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(i => archive.file.GetFileName(i) == identity.MemberName);
                    files.Add(identity.MemberId, file = manager.LoadAssetsFileFromBundle(archive, index, false));
                }
                var info = file.file.GetAssetInfo(identity.PathId);
                if (info == null || info.GetTypeId(file.file) != identity.ClassId || !file.file.Metadata.TypeTreeEnabled)
                    throw new InvalidDataException("Particle selection requires an exact typed retained object.");
                bigEndian = file.file.Header.Endianness;
                return manager.GetBaseField(file, info);
            }
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal sealed class ParticleForwardSelectors
        {
            private const string SoftParticles = "SOFTPARTICLES_ON";
            private sealed class Record
            {
                internal int Index;
                internal HashSet<string> Keys;
                internal int Lighting;
            }
            private readonly Record[] vertices, fragments;
            private readonly HashSet<string> vertexFeatures, fragmentFeatures;
            private readonly Dictionary<int, OriginalSpiSourceData> sources;
            private readonly Dictionary<int, Core.StageConversionReport> stageReports;

            internal ParticleForwardSelectors(AssetTypeValueField shader, ShaderConversionReport report)
            {
                var pass = ReadParticleForwardPass(shader, ReadSerializationSchema(shader).IsPlayer, out int ordinal);
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                bool legacy = UsesLegacyKeywordSchema(shader);
                vertices = Read("progVertex");
                fragments = Read("progFragment");
                vertexFeatures = Domain(vertices);
                fragmentFeatures = Domain(fragments);
                sources = report.RuntimeRequirements.Where(r => r.SubShaderIndex == 0 && r.PassIndex == ordinal && r.OriginalSpiSource != null)
                    .Select(r => r.OriginalSpiSource).ToDictionary(data => data.OriginalProgramIndex);
                stageReports = report.StageConversions.Where(stage => stage.OriginalProgramIndex.HasValue
                    && sources.ContainsKey(stage.OriginalProgramIndex.Value)).ToDictionary(stage => stage.OriginalProgramIndex.Value);

                Record[] Read(string field) => Items(Get(pass, field), "m_SubPrograms").Select(row => (row, index: Number(row, "m_BlobIndex")))
                    .Where(entry => entry.index >= 0 && entry.index < report.OriginalProgramCount)
                    .Select(entry => new Record { Index = entry.index, Keys = new HashSet<string>(Keywords(entry.row, names, legacy), StringComparer.Ordinal) })
                    .Where(entry =>
                    {
                        entry.Lighting = entry.Keys.Contains("DIRECTIONAL") && entry.Keys.Contains("LIGHTPROBE_SH") ? 1
                            : !entry.Keys.Contains("DIRECTIONAL") && !entry.Keys.Contains("LIGHTPROBE_SH") ? 0 : -1;
                        return entry.Lighting >= 0 && entry.Keys.Contains("STEREO_INSTANCING_ON")
                            && !entry.Keys.Any(UnsupportedParticleSelector);
                    }).ToArray();
            }

            internal (int Vertex, int Fragment)[] ForMaterial(AssetTypeValueField material, CancellationToken token,
                out IReadOnlyDictionary<string, bool> keywordStates)
            {
                Require(!Get(material, "m_EnableInstancingVariants").AsBool,
                    "Stored particle Material enables GPU object instancing.");
                var stored = new HashSet<string>(Items(material, "m_ValidKeywords").Select(key => key.AsString), StringComparer.Ordinal);
                Require(!stored.Any(UnsupportedParticleSelector), "Stored particle Material selects an unqualified feature.");
                bool explicitlySoft = stored.Contains(SoftParticles);
                var requestedVertex = new HashSet<string>(stored, StringComparer.Ordinal); requestedVertex.IntersectWith(vertexFeatures);
                var requestedFragment = new HashSet<string>(stored, StringComparer.Ordinal); requestedFragment.IntersectWith(fragmentFeatures);
                keywordStates = new System.Collections.ObjectModel.ReadOnlyDictionary<string, bool>(vertexFeatures.Concat(fragmentFeatures)
                    .Distinct(StringComparer.Ordinal).ToDictionary(key => key, key => stored.Contains(key), StringComparer.Ordinal));
                for (int lighting = 1; lighting >= 0; lighting--)
                {
                    var v = vertices.Where(record => record.Lighting == lighting && Matches(record, requestedVertex, explicitlySoft)).ToArray();
                    var f = fragments.Where(record => record.Lighting == lighting && Matches(record, requestedFragment, explicitlySoft)).ToArray();
                    if (v.Length == 0 && f.Length == 0) continue;
                    Require(v.Length != 0 && f.Length != 0 && (long)v.Length * f.Length <= 65536,
                        "Stored particle Material has incomplete or excessive selector cohorts.");
                    var pairs = new HashSet<(int Vertex, int Fragment)>();
                    foreach (var vertex in v)
                    {
                        token.ThrowIfCancellationRequested();
                        Require(sources.ContainsKey(vertex.Index), "Selected particle vertex lacks original provenance.");
                        foreach (var fragment in f)
                        {
                            Require(sources.ContainsKey(fragment.Index), "Selected particle fragment lacks original provenance.");
                            if (sources[vertex.Index].LinkedOriginalProgramIndices.Contains(fragment.Index)
                                && sources[fragment.Index].LinkedOriginalProgramIndices.Contains(vertex.Index))
                                pairs.Add((vertex.Index, fragment.Index));
                        }
                    }
                    Require(pairs.Select(pair => pair.Vertex).Distinct().Count() == v.Length
                        && pairs.Select(pair => pair.Fragment).Distinct().Count() == f.Length,
                        "Selected particle Material variants do not all have exact reciprocal links.");
                    return pairs.OrderBy(pair => pair.Vertex).ThenBy(pair => pair.Fragment).ToArray();
                }
                throw new InvalidDataException("Stored particle Material has no supported stereo ForwardBase selector.");
            }

            internal bool DeclaresSceneDepth((int Vertex, int Fragment) pair)
                => sources[pair.Vertex].Textures.Any(texture => texture.BindingName == "_CameraDepthTexture")
                    || sources[pair.Fragment].Textures.Any(texture => texture.BindingName == "_CameraDepthTexture");

            internal (int Vertex, int Fragment)[] ProveNativeTransparent(AssetTypeValueField material,
                (int Vertex, int Fragment)[] selected)
            {
                var soft = Items(Get(material, "m_SavedProperties"), "m_Floats")
                    .Where(property => Get(property, "first").AsString == "_SoftParticlesEnabled").ToArray();
                Require(soft.Length == 1 && Get(soft[0], "second").AsFloat == 0f,
                    "The native particle color route needs an explicitly disabled stored soft-particle input.");
                var result = selected.Where(pair => !vertices.Single(stage => stage.Index == pair.Vertex).Keys.Contains(SoftParticles)
                    && !fragments.Single(stage => stage.Index == pair.Fragment).Keys.Contains(SoftParticles)).ToArray();
                Require(result.Length == 1 && !DeclaresSceneDepth(result[0]), "The native particle color route needs one exact soft-off pair without scene depth.");
                var stages = new[] { sources[result[0].Vertex], sources[result[0].Fragment] };
                Require(stages.All(stage => stage.Textures.All(texture => texture.BindingName == "_MainTex" && texture.UnityDimension == 2)
                    && stage.Buffers.All(bank => NativeColorBank(bank.Layout)) && stage.OriginalBufferViewReads.Count == 0),
                    "The particle reads a buffer or texture outside the verified native unlit color role.");
                return result;
            }

            private static bool NativeColorBank(RuntimeNativeBufferPlan bank)
            {
                if (bank.Members.Count == 0) return false;
                foreach (var member in bank.Members)
                {
                    var field = member.Parameter;
                    if (field.NumericType != UnityShaderNumericType.Float32 || field.ComponentCount != 4) return false;
                    int offset = field.ByteOffset, rows = field.MatrixRows, count = field.ArrayCount;
                    switch (bank.SourceBufferName)
                    {
                        case "$Globals" when bank.ByteSize == 176 && rows == 0 && count == 0
                            && (field.Semantic == "_MainTex_ST" && offset == 64 || field.Semantic == "_Color" && offset == 80):
                        case "UnityPerDraw" when bank.ByteSize == 176 && rows == 4 && count == 0
                            && field.Semantic == "unity_ObjectToWorld" && offset == 0:
                        case "UnityStereoGlobals" when bank.ByteSize == 1088 && rows == 4 && count == 2
                            && (field.Semantic == "unity_StereoMatrixV" && offset == 128 || field.Semantic == "unity_StereoMatrixVP" && offset == 384):
                            break;
                        default: return false;
                    }
                }
                return true;
            }
            internal Core.StageInput[] ConsumedVertexInputs(IEnumerable<(int Vertex, int Fragment)> pairs) => pairs.Select(pair => pair.Vertex)
                .Distinct().SelectMany(vertex =>
                {
                    Require(stageReports.TryGetValue(vertex, out var stage) && stage.OriginalInputs != null,
                        "Selected particle vertex lacks its executable input signature.");
                    return stage.OriginalInputs.Where(input => input.ConsumedMask != 0);
                }).GroupBy(InputKey, StringComparer.Ordinal).Select(group => group.First()).ToArray();
            private static bool Matches(Record record, HashSet<string> requested, bool explicitlySoft)
                => (!explicitlySoft || record.Keys.Contains(SoftParticles)) && requested.SetEquals(record.Keys.Where(MaterialSelector));
            private static HashSet<string> Domain(IEnumerable<Record> records)
                => new HashSet<string>(records.SelectMany(record => record.Keys).Where(MaterialSelector), StringComparer.Ordinal);
            private static bool MaterialSelector(string key)
                => key != "STEREO_INSTANCING_ON" && key != "DIRECTIONAL" && key != "LIGHTPROBE_SH" && key != SoftParticles;
            private static bool UnsupportedParticleSelector(string key)
            {
                string engine = key.TrimStart('_');
                return IsObjectInstancingSelector(key) || engine == "UNITY_SINGLE_PASS_STEREO" || engine == "STEREO_MULTIVIEW_ON"
                    || engine.StartsWith("SHADOWS_", StringComparison.Ordinal) || engine.StartsWith("MAIN_LIGHT_SHADOWS", StringComparison.Ordinal)
                    || engine == "SCREEN_SPACE_SHADOWS" || engine == "LIGHT_COOKIES" || engine.EndsWith("_COOKIE", StringComparison.Ordinal)
                    || engine.EndsWith("_COOKIES", StringComparison.Ordinal) || engine == "POINT" || engine == "SPOT"
                    || engine == "VERTEXLIGHT_ON" || engine.IndexOf("LIGHTMAP", StringComparison.Ordinal) >= 0
                    || engine == "FOG_LINEAR" || engine == "FOG_EXP" || engine == "FOG_EXP2";
            }
        }
    }
}
