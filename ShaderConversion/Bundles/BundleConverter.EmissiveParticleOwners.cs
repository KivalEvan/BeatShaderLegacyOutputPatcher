using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private static long NextShaderId(MemberSnapshot member)
        {
            long id = long.MaxValue;
            while (member.Objects.ContainsKey(id)) --id;
            return id;
        }

        private static void AddDerivedShader(AssetsFile file, MemberSnapshot member, AssetFileInfo sourceInfo,
            long cloneId, AssetTypeValueField shader, string name, Action<AssetFileInfo, AssetTypeValueField> commit)
        {
            Field(shader, "m_Name").AsString = Field(Field(shader, "m_ParsedForm"), "m_Name").AsString = name;
            var info = new AssetFileInfo { PathId = cloneId, TypeIdOrIndex = sourceInfo.TypeIdOrIndex,
                OldTypeId = sourceInfo.OldTypeId, ScriptTypeIndex = sourceInfo.ScriptTypeIndex, Stripped = sourceInfo.Stripped };
            file.AssetInfos.Add(info);
            member.Objects.Add(cloneId, new ObjectSnapshot { Type = (int)AssetClassID.Shader,
                TypeIndex = info.TypeIdOrIndex, ScriptIndex = info.ScriptTypeIndex });
            commit(info, shader);
        }

        private sealed partial class DirectionalLightingPlan
        {
            private const string Emission = "_EMISSION";
            private const string EmissionMap = "_EmissionMap";
            private SortedDictionary<long, EmissiveMaterial> emissiveMaterials;
            private HashSet<long> excludedEmissiveShaders;

            private sealed class EmissiveMaterial
            {
                internal AssetFileInfo Info;
                internal AssetTypeValueField Tree;
                internal long Shader, Renderer;
            }

            internal bool HasEmissiveMaterials => emissiveMaterials?.Count > 0;

            internal void RecordEmissiveMaterial(AssetFileInfo info, AssetTypeValueField tree, long shader)
            {
                if (!billboardVertexLighting || !IsEmissiveParticleMaterial(tree)) return;
                emissiveMaterials ??= new SortedDictionary<long, EmissiveMaterial>();
                emissiveMaterials.Add(info.PathId, new EmissiveMaterial { Info = info, Tree = tree, Shader = shader });
            }

            internal bool TracksEmissiveMaterial(long id) => emissiveMaterials?.ContainsKey(id) == true;

            internal void ExcludeEmissiveShader(long id)
            {
                if (!HasEmissiveMaterials) return;
                excludedEmissiveShaders ??= new HashSet<long>();
                excludedEmissiveShaders.Add(id);
            }

            internal void RecordEmissiveReference(long id, long rendererId, string field, AssetTypeValueField renderer)
            {
                var material = emissiveMaterials[id];
                if (excludedEmissiveShaders?.Contains(material.Shader) == true) return;
                bool trail = field == "/m_Materials/Array/1";
                if (renderer == null || !trail && field != "/m_Materials/Array/0" ||
                    !QualifyEmissiveParticleRenderer(renderer, trail) ||
                    material.Renderer != 0 && material.Renderer != rendererId)
                {
                    ExcludeEmissiveShader(material.Shader);
                    return;
                }

                // A body and trail can both draw on a Billboard renderer. If one
                // slot is a conversion candidate, prove the complete two-slot cohort.
                var slots = Items(renderer, "m_Materials");
                if (slots.Count == 2 && Number(renderer, "m_RenderMode") == BillboardRenderMode)
                {
                    var peer = slots[trail ? 0 : 1];
                    if (Number(peer, "m_FileID") != 0 ||
                        !emissiveMaterials.TryGetValue(Number(peer, "m_PathID"), out var other) ||
                        other.Shader != material.Shader)
                    {
                        ExcludeEmissiveShader(material.Shader);
                        return;
                    }
                }
                material.Renderer = rendererId;
            }

            internal void IsolateEmissiveParticleOwners(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                byte[] original, Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                if (!HasEmissiveMaterials || member.Endianness) return;
                var file = assets.file;
                var archiveInfo = file.GetAssetsOfType(AssetClassID.AssetBundle).SingleOrDefault();
                if (archiveInfo == null || archiveInfo.Replacer != null) return;
                var archive = manager.GetBaseField(assets, archiveInfo);
                bool changedPreload = false;
                string suffix = null;
                foreach (var group in emissiveMaterials.Values.GroupBy(p => p.Shader))
                {
                    token.ThrowIfCancellationRequested();
                    if (excludedEmissiveShaders?.Contains(group.Key) == true ||
                        group.Any(p => p.Renderer == 0 || p.Info.Replacer != null) ||
                        group.Any(p => p.Renderer != group.First().Renderer)) continue;
                    var sourceInfo = file.GetAssetInfo(group.Key);
                    var shader = manager.GetBaseField(assets, sourceInfo).Clone();
                    if (!TryMakeEmissiveCandidate(shader, out var candidate)) continue;
                    long cloneId = NextShaderId(member);
                    var preload = ExtendShaderPreload(archive, group.Key, cloneId,
                        new HashSet<long>(group.Select(p => p.Info.PathId)));
                    if (preload == null || !TryPrepare(candidate, member.UnityVersion, null)) continue;
                    if (suffix == null)
                    {
                        using var hash = SHA256.Create();
                        suffix = BitConverter.ToString(hash.ComputeHash(original)).Replace("-", "").ToLowerInvariant();
                    }
                    string name = "Hidden/ShaderConversion/EmissiveParticle/" + suffix + "/" +
                        group.Key.ToString(CultureInfo.InvariantCulture);
                    AddDerivedShader(file, member, sourceInfo, cloneId, shader, name, commit);
                    foreach (var material in group)
                    {
                        SetNumber(Field(Field(material.Tree, "m_Shader"), "m_PathID"), cloneId);
                        commit(material.Info, material.Tree);
                    }
                    archive = preload;
                    changedPreload = true;
                }
                if (changedPreload) commit(archiveInfo, archive);
            }

            private static bool IsEmissiveParticleMaterial(AssetTypeValueField material)
            {
                if (Number(material, "m_CustomRenderQueue") != TransparentQueue || material["m_EnableInstancingVariants"].AsBool)
                    return false;
                var legacy = material["m_ShaderKeywords"];
                var valid = material["m_ValidKeywords"];
                var disabled = material["disabledShaderPasses"];
                if (legacy.IsDummy && valid.IsDummy ||
                    !legacy.IsDummy && !HasExactKeywords(legacy.AsString.Split(' ')) ||
                    !valid.IsDummy && !HasExactKeywords(Array(valid).Children.Select(item => item.AsString)) ||
                    !disabled.IsDummy && Array(disabled).Children.Any(item =>
                        item.AsString.Equals(ForwardModes[0], StringComparison.OrdinalIgnoreCase))) return false;
                var saved = Items(Field(material, "m_SavedProperties"), "m_Floats");
                return Value("_SrcBlend", 5) && Value("_DstBlend", 1) && Value("_BlendOp", 0) && Value("_ZWrite", 0) &&
                    Value("_SoftParticlesEnabled", 0) && Value("_CameraFadingEnabled", 0) && Value("_DistortionEnabled", 0);
                static bool HasExactKeywords(IEnumerable<string> words)
                {
                    string[] copy = words.ToArray();
                    return copy.Length == 2 && copy.Contains(AlphaBlend) && copy.Contains(Emission);
                }

                bool Value(string name, float expected)
                {
                    var entries = saved.Where(p => Text(p, "first") == name).ToArray();
                    return entries.Length == 1 && Field(entries[0], "second").AsFloat == expected;
                }
            }

            private static bool QualifyEmissiveParticleRenderer(AssetTypeValueField renderer, bool trail)
            {
                long mode = Number(renderer, "m_RenderMode");
                var streams = renderer["m_UseCustomVertexStreams"];
                var trailStreams = renderer["m_UseCustomTrailVertexStreams"];
                int slots = Items(renderer, "m_Materials").Count;
                return (trail ? slots == 2 && (mode == 0 || mode == 5) : mode == 0 && slots is 1 or 2) &&
                    !streams.IsDummy && !streams.AsBool && (trailStreams.IsDummy || !trailStreams.AsBool) &&
                    Number(renderer, "m_CastShadows") == 0 && Number(renderer, "m_ReceiveShadows") == 0 &&
                    Number(renderer, "m_LightProbeUsage") == 0 && Number(renderer, "m_ReflectionProbeUsage") == 0 &&
                    Empty("m_ProbeAnchor") && Empty("m_LightProbeVolumeOverride");
                bool Empty(string field) => Number(Field(renderer, field), "m_FileID") == 0 &&
                    Number(Field(renderer, field), "m_PathID") == 0;
            }

            private static bool TryMakeEmissiveCandidate(AssetTypeValueField shader, out Candidate candidate)
            {
                candidate = null;
                if (!ShaderSerializationSchema.TryRead(shader, out var schema) || schema.IsPlayer || !schema.HasLocalKeywordArrays)
                    return false;
                var platform = Items(shader, "platforms");
                var subs = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
                if (platform.Count != 1 || Number(platform[0]) != 4 || subs.Count != 1) return false;
                var passes = Items(subs[0], "m_Passes");
                if (!HasBillboardPassFamily(passes, null)) return false;
                var pass = passes[1];
                var names = ReadPassNames(pass);
                string Name(long index) => ResolveName(names, index);
                foreach (var stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Array(Field(Field(pass, stage), "m_SubPrograms"));
                    var selected = records.Children.Where(record =>
                        Items(record, "m_LocalKeywordIndices").Select(i => Name(Number(i))).SequenceEqual(new[] { AlphaBlend }) &&
                        Items(record, "m_GlobalKeywordIndices").Any(i => Name(Number(i)) == Emission)).ToList();
                    if (selected.Count == 0) return false;
                    ReplaceArray(records, selected);
                }
                var selectors = ReadAuthoredSelectors(pass, out bool instanced);
                if (instanced || selectors == null || selectors.Any(s => s.Local.Length != 1 || s.Local[0] != AlphaBlend ||
                    s.Global.Length == 0 || !s.Global.Contains(Emission) || s.Global.Any(k => k != Emission && k != SoftParticles)))
                    return false;
                candidate = new Candidate { Shader = shader, Schema = schema, Pass = pass,
                    Mode = Field(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Single(IsLightMode), "second"),
                    TargetMode = ForwardModes[0], Route = ForwardRoute.LitBillboard,
                    LitParticle = LitParticleRole.Emissive, AuthoredSelectors = selectors };
                return true;
            }

            internal static AssetTypeValueField ExtendShaderPreload(AssetTypeValueField original, long source,
                long derived, HashSet<long> materials)
            {
                var links = new Dictionary<long, (long, long)>(materials.Count);
                foreach (long id in materials) links.Add(id, (source, derived));
                return ExtendShaderPreload(original, links);
            }

            // Include each derived shader in every preload range that owns one of its
            // materials. Overlapping ranges share insertions at the same original row.
            internal static AssetTypeValueField ExtendShaderPreload(AssetTypeValueField original,
                Dictionary<long, (long Source, long Derived)> materials)
            {
                var table = Items(original, "m_PreloadTable");
                var entries = Items(original, "m_Container");
                var inserts = new Dictionary<int, long>();
                var seen = new HashSet<long>();
                var required = new Dictionary<long, long>();
                for (int i = 0; i <= entries.Count; ++i)
                {
                    var entry = i == entries.Count ? Field(original, "m_MainAsset") : Field(entries[i], "second");
                    long start = Number(entry, "preloadIndex"), size = Number(entry, "preloadSize");
                    if (start < 0 || size < 0 || start > table.Count || size > table.Count - start) return null;
                    int end = (int)(start + size);
                    for (int row = (int)start; row < end; ++row)
                    {
                        if (Number(table[row], "m_FileID") != 0) continue;
                        long id = Number(table[row], "m_PathID");
                        if (!materials.TryGetValue(id, out var link)) continue;
                        seen.Add(id);
                        required[link.Source] = link.Derived;
                    }
                    for (int row = (int)start; required.Count != 0 && row < end; ++row)
                    {
                        if (Number(table[row], "m_FileID") != 0) continue;
                        long id = Number(table[row], "m_PathID");
                        if (!required.TryGetValue(id, out long derived)) continue;
                        inserts[row] = derived;
                        required.Remove(id);
                    }
                    if (required.Count != 0) return null;
                }
                if (seen.Count != materials.Count) return null;

                var result = original.Clone();
                var data = Array(Field(result, "m_PreloadTable"));
                var rewritten = new List<AssetTypeValueField>(table.Count + inserts.Count);
                var offsets = new int[table.Count + 1];
                for (int row = 0; row < table.Count; ++row)
                {
                    rewritten.Add(data.Children[row]);
                    if (inserts.TryGetValue(row, out long derived))
                    {
                        var added = table[row].Clone();
                        SetNumber(Field(added, "m_PathID"), derived);
                        rewritten.Add(added);
                    }
                    offsets[row + 1] = rewritten.Count - row - 1;
                }
                var containers = Items(result, "m_Container");
                for (int i = 0; i <= containers.Count; ++i)
                {
                    var entry = i == containers.Count ? Field(result, "m_MainAsset") : Field(containers[i], "second");
                    int start = (int)Number(entry, "preloadIndex"), size = (int)Number(entry, "preloadSize");
                    SetNumber(Field(entry, "preloadIndex"), start + offsets[start]);
                    SetNumber(Field(entry, "preloadSize"), size + offsets[start + size] - offsets[start]);
                }
                ReplaceArray(data, rewritten);
                return result;
            }
        }
    }
}
