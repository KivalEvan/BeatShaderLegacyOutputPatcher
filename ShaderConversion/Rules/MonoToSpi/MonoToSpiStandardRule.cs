using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Complete original non-fog Standard viewer/shadow pass graph. Original table
    // aliasing is retained; appended records have distinct pass-scoped reports.
    internal static class MonoToSpiStandardRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class PassSource
        {
            internal AssetTypeValueField Tree;
            internal int Subshader, PassIndex;
            internal string Mode;
            internal bool LinearFog;
            internal Dictionary<long, string> Names;
            internal readonly List<StageSource> Stages = new List<StageSource>();
        }
        private sealed class StageSource
        {
            internal AssetTypeValueField Record;
            internal bool Vertex;
            internal MonoToSpiStandardProfile Profile;
            internal StageConversionReport Report;
            internal byte[] Added;
        }
        private sealed class Source
        {
            internal AssetTypeValueField Form;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
            internal bool LinearFog, Emission, NormalMap;
            internal readonly List<PassSource> Passes = new List<PassSource>();
        }

        internal static bool IsCandidate(AssetTypeValueField tree)
        {
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            return subs.Count == 2 && Items(subs[0], "m_Passes").Count == 4 && Items(subs[1], "m_Passes").Count == 3
                && Items(Field(form, "m_PropInfo"), "m_Props").Any(p => Text(p, "m_Name") == "_MetallicGlossMap");
        }
        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
        {
            var source = ReadSource(tree, version); ShaderDependencyRequirements.RequireStandalone(tree, version);
            return Prepare(tree, version, addTags, source);
        }
        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(tree, version, addTags, ReadSource(tree, version));
        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var source = ReadSource(tree, version); context.Validate(tree, version); return Prepare(tree, version, addTags, source);
        }

        private static Source ReadSource(AssetTypeValueField tree, string version)
        {
            Require(version == "2019.3.2f1" || version == "2019.3.15f1" || version == "2019.4.40f1", "Unqualified original MONO Standard source version");
            Require(LegacyUnlitRule.EntrySize(tree) == 12, "Unqualified MONO Standard program-table schema");
            var source = new Source { Form = Field(tree, "m_ParsedForm"), Layout = ShaderProgramLayout.Read(tree, 12, version) };
            Require(!source.Layout.IsMixed, "MONO Standard requires its complete D3D11-only source"); ShaderInputValidation.ValidateKnownLayout(tree, version);
            int programCount = source.Layout.TargetProgramViews.Count;
            source.LinearFog = version == "2019.3.2f1" && programCount == 132;
            source.Emission = version == "2019.3.2f1" && programCount == 98;
            source.NormalMap = version == "2019.3.2f1" && programCount == 140;
            Require(programCount == 72 || source.LinearFog || source.Emission || source.NormalMap, "Unqualified original MONO Standard program count; fog families require separate qualification");
            source.Programs = source.Layout.TargetProgramViews.Select(UnityProgram.ParseView).ToArray();
            var subs = Items(source.Form, "m_SubShaders"); Require(subs.Count == 2, "MONO Standard requires both original subshaders");
            var properties = Properties(source.Form, version); var covered = new HashSet<long>(); int recordsSeen = 0;
            int[][] indices;
            if (source.LinearFog) indices = new[] {
                Enumerable.Range(0,16).ToArray(), Enumerable.Range(16,8).ToArray(),
                Enumerable.Range(24,26).ToArray(), Enumerable.Range(50,26).ToArray(),
                new[] { 76,77 }, new[] { 78,79 }, Enumerable.Range(80,4).ToArray(), Enumerable.Range(84,4).ToArray(),
                new[] { 88,89,2,3,90,91,6,7,92,93,10,11,94,95,14,15 }, new[] { 96,97,18,19,98,99,22,23 },
                new[] { 100,101,102,103,104,105,31,32,106,107,108,109,110,111,112,113,44,45,114,115 },
                new[] { 116,117,118,119,120,121,57,58,122,123,124,125,126,127,128,129,70,71,130,131 },
                new[] { 76,77 }, new[] { 78,79 }
            };
            else if (source.Emission) indices = EmissionIndices();
            else if (source.NormalMap) indices = NormalMapIndices();
            else indices = new[] {
                new[] { 0,1,2,3,4,5,6,7 }, new[] { 8,9,10,11 },
                new[] { 12,13,14,15,16,17,18,19,20,21,22,23,24 }, new[] { 25,26,27,28,29,30,31,32,33,34,35,36,37 },
                new[] { 38,39 }, new[] { 40,41 }, new[] { 42,43,44,45 }, new[] { 46,47,48,49 },
                new[] { 50,51,2,3,52,53,6,7 }, new[] { 54,55,10,11 },
                new[] { 56,57,58,59,60,61,19,20,62,63 }, new[] { 64,65,66,67,68,69,32,33,70,71 },
                new[] { 38,39 }, new[] { 40,41 }
            };
            int sequence = 0;
            for (int s = 0; s < 2; s++)
            {
                var passes = Items(subs[s], "m_Passes"); Require(passes.Count == (s == 0 ? 4 : 3), "Incomplete original MONO Standard pass graph");
                for (int p = 0; p < passes.Count; p++)
                {
                    var pass = passes[p]; string mode = new[] { "FORWARDBASE", "FORWARDADD", "SHADOWCASTER", "DEFERRED" }[p];
                    Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == ""
                        && Text(pass, "m_TextureName") == "" && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                        && Field(pass, "m_HasInstancingVariant").AsBool == (s == 0 && p != 1), "Unqualified original MONO Standard pass/capabilities");
                    foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                        Require(!source.Layout.TargetRecords(pass, stage).Any(), "Unsupported MONO Standard stage: " + stage);
                    var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                        .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
                    Require(modes.SequenceEqual(new[] { mode }), "Unqualified original MONO Standard pass routing");
                    var names = new Dictionary<long, string>();
                    foreach (var pair in Items(pass, "m_NameIndices"))
                    {
                        long index = Number(pair, "second"); string value = Text(pair, "first");
                        RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(value), "Invalid MONO Standard name map"); names.Add(index, value);
                    }
                    Require(Items(pass, "m_NameIndices").Select(n => Text(n, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal)), "Unqualified MONO Standard name ordering");
                    Require(!names.Values.Intersect(new[] { Spi, Compatibility, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "FOG_EXP", "FOG_EXP2" }).Any()
                        && names.Values.Contains("FOG_LINEAR") == (source.LinearFog && p < 2)
                        && names.Values.Contains("_EMISSION") == (source.Emission && ((s == 0 && (p == 0 || p == 3)) || (s == 1 && p == 0)))
                        && names.Values.Contains("_NORMALMAP") == (source.NormalMap && p != 2),
                        "MONO Standard requires the qualified original static selectors");
                    string Name(long index) { RequireValid(names.TryGetValue(index, out var value), "Missing MONO Standard name index"); return value; }
                    var ps = new PassSource { Tree = pass, Subshader = s, PassIndex = p, Mode = mode, Names = names, LinearFog = source.LinearFog }; source.Passes.Add(ps);
                    for (int stage = 0; stage < 2; stage++, sequence++)
                    {
                        bool vertex = stage == 0; var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                        Require(records.Count == indices[sequence].Length, "Unqualified original MONO Standard stage family");
                        for (int i = 0; i < records.Count; i++)
                        {
                            var record = records[i]; var keys = Keywords(mode, s, vertex, i, source.LinearFog, source.Emission, source.NormalMap, out bool localNormalMap);
                            var localKeys = localNormalMap ? new[] { "_NORMALMAP" } : System.Array.Empty<string>();
                            long requirements = s == 0 || keys.Contains("SHADOWS_SCREEN") ? 227 : 1;
                            Require(Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(keys)
                                && Items(record, "m_LocalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(localKeys)
                                && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                                && Number(record, "m_ShaderRequirements") == requirements, "Unqualified original MONO Standard selector/model/tier/requirements");
                            long index = Number(record, "m_BlobIndex"); Require(index == indices[sequence][i], "Unqualified original Standard shared program-table link");
                            covered.Add(index); recordsSeen++; var envelope = source.Programs[index];
                            RequireValid(envelope.Version == 201806140 && envelope.ProgramType == (vertex ? 15 : 17) && envelope.Keywords.SequenceEqual(keys)
                                && envelope.LocalKeywords.SequenceEqual(localKeys), "Original MONO Standard metadata/envelope mismatch");
                            RequirePreserved(envelope.Encode().AsSpan().SequenceEqual(source.Layout.TargetProgramViews[(int)index].Span), "Original MONO Standard envelope cannot round-trip");
                            RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original MONO Standard binding mismatch");
                            ps.Stages.Add(new StageSource { Record = record, Vertex = vertex,
                                Profile = MonoToSpiStandardProfile.Create(record, vertex, mode == "SHADOWCASTER", version, pass, Name, properties, s, p, source.LinearFog) });
                        }
                    }
                }
            }
            RequireValid(recordsSeen == (source.LinearFog ? 156 : source.Emission ? 118 : source.NormalMap ? 164 : 86) && covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, source.Layout.TargetProgramViews.Count).Select(i => (long)i)), "Incomplete original Standard table/record coverage");
            return source;
        }

        private static int[][] EmissionIndices()
        {
            return new[] {
                Enumerable.Range(0,16).ToArray(), Enumerable.Range(16,8).ToArray(),
                Enumerable.Range(24,13).ToArray(), Enumerable.Range(37,13).ToArray(),
                new[] { 50,51 }, new[] { 52,53 }, Enumerable.Range(54,8).ToArray(), Enumerable.Range(62,8).ToArray(),
                new[] { 70,71,72,3,4,5,6,73,74,75,76,11,12,13,14,77 }, new[] { 78,79,80,19,20,21,22,81 },
                new[] { 82,83,84,85,86,87,31,32,88,89 }, new[] { 90,91,92,93,94,95,44,45,96,97 },
                new[] { 50,51 }, new[] { 52,53 }
            };
        }

        private static int[][] NormalMapIndices()
        {
            return new[] {
                Enumerable.Range(0,16).ToArray(), Enumerable.Range(16,8).ToArray(),
                Enumerable.Range(24,26).ToArray(), Enumerable.Range(50,26).ToArray(),
                new[] { 76,77 }, new[] { 78,79 }, Enumerable.Range(80,8).ToArray(), Enumerable.Range(88,8).ToArray(),
                new[] { 96,97,98,3,4,5,6,99,100,101,102,11,12,13,14,103 }, new[] { 104,105,106,19,20,21,22,107 },
                Enumerable.Range(108,11).Concat(new[] { 37,38,39,40 }).Concat(Enumerable.Range(119,5)).ToArray(),
                Enumerable.Range(124,11).Concat(new[] { 63,64,65,66 }).Concat(Enumerable.Range(135,5)).ToArray(),
                new[] { 76,77 }, new[] { 78,79 }
            };
        }

        private static string[] Keywords(string mode, int subshader, bool vertex, int index, bool linearFog, bool emission, bool normalMap, out bool localNormalMap)
        {
            localNormalMap = false;
            if (normalMap && mode != "SHADOWCASTER")
            {
                int baseCount = mode == "FORWARDBASE" ? (vertex ? 8 : 4) : mode == "DEFERRED" ? 4 : subshader == 0 ? 13 : 10;
                if (index == 2 * baseCount - 1) { localNormalMap = true; index = 0; }
                else if (index != 0) { localNormalMap = (index & 1) != 0; index = (index + 1) / 2; }
                return Keywords(mode, subshader, vertex, index, false, false, false, out _);
            }
            var keys = new List<string>();
            if (mode == "FORWARDBASE")
            {
                if (emission)
                {
                    int familyCount = vertex ? 16 : 8, baseIndex; bool lit;
                    if (index == 0) { baseIndex = 0; lit = false; }
                    else if (index == familyCount - 1) { baseIndex = 0; lit = true; }
                    else { baseIndex = (index + 1) / 2; lit = (index & 1) != 0; }
                    keys.Add("DIRECTIONAL"); if ((baseIndex & 1) != 0) keys.Add("LIGHTPROBE_SH");
                    if ((baseIndex & 2) != 0) keys.Add("SHADOWS_SCREEN"); if (vertex && (baseIndex & 4) != 0) keys.Add("VERTEXLIGHT_ON");
                    if (lit) keys.Add("_EMISSION");
                    return keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
                }
                int count = vertex ? 8 : 4; bool fog = linearFog && index >= count; index %= count;
                keys.Add("DIRECTIONAL"); if ((index & 1) != 0) keys.Add("LIGHTPROBE_SH");
                if ((index & 2) != 0) keys.Add("SHADOWS_SCREEN"); if (vertex && (index & 4) != 0) keys.Add("VERTEXLIGHT_ON");
                if (fog) keys.Add("FOG_LINEAR"); return keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            }
            if (mode == "DEFERRED")
            {
                if (emission)
                {
                    int baseIndex; bool lit;
                    if (index == 0) { baseIndex = 0; lit = false; }
                    else if (index == 7) { baseIndex = 0; lit = true; }
                    else { baseIndex = (index + 1) / 2; lit = (index & 1) != 0; }
                    if ((baseIndex & 1) != 0) keys.Add("LIGHTPROBE_SH");
                    if ((baseIndex & 2) != 0) keys.Add("UNITY_HDR_ON");
                    if (lit) keys.Add("_EMISSION");
                    return keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
                }
                if ((index & 1) != 0) keys.Add("LIGHTPROBE_SH"); if ((index & 2) != 0) keys.Add("UNITY_HDR_ON"); return keys.ToArray();
            }
            if (mode == "SHADOWCASTER") return new[] { index == 0 ? "SHADOWS_DEPTH" : "SHADOWS_CUBE" };
            string[] families = subshader == 0 ? new[] { "POINT", "DIRECTIONAL", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE", "SHADOWS_DEPTH,SPOT", "SHADOWS_DEPTH,SHADOWS_SOFT,SPOT", "DIRECTIONAL,SHADOWS_SCREEN", "DIRECTIONAL_COOKIE,SHADOWS_SCREEN", "POINT,SHADOWS_CUBE", "POINT,SHADOWS_CUBE,SHADOWS_SOFT", "POINT_COOKIE,SHADOWS_CUBE", "POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT" }
                : new[] { "POINT", "DIRECTIONAL", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE", "SHADOWS_DEPTH,SPOT", "DIRECTIONAL,SHADOWS_SCREEN", "DIRECTIONAL_COOKIE,SHADOWS_SCREEN", "POINT,SHADOWS_CUBE", "POINT_COOKIE,SHADOWS_CUBE" };
            var result = families[index % families.Length].Split(',');
            return linearFog && index >= families.Length ? result.Concat(new[] { "FOG_LINEAR" }).OrderBy(k => k, StringComparer.Ordinal).ToArray() : result;
        }

        private static Dictionary<string, AssetTypeValueField> Properties(AssetTypeValueField form, string version)
        {
            var records = Items(Field(form, "m_PropInfo"), "m_Props"); var properties = ShaderMaterialProperties.Read(records, version);
            string[] names = { "_Color", "_MainTex", "_Cutoff", "_Glossiness", "_GlossMapScale", "_SmoothnessTextureChannel", "_Metallic", "_MetallicGlossMap", "_SpecularHighlights", "_GlossyReflections", "_BumpScale", "_BumpMap", "_Parallax", "_ParallaxMap", "_OcclusionStrength", "_OcclusionMap", "_EmissionColor", "_EmissionMap", "_DetailMask", "_DetailAlbedoMap", "_DetailNormalMapScale", "_DetailNormalMap", "_UVSec", "_Mode", "_SrcBlend", "_DstBlend", "_ZWrite" };
            int[] types = { 0,4,3,3,3,2,3,4,2,2,2,4,3,4,3,4,0,4,4,4,2,4,2,2,2,2,2 };
            Require(properties.Count == 27 && records.Select(p => Text(p, "m_Name")).SequenceEqual(names), "Unqualified original MONO Standard material properties");
            for (int i = 0; i < names.Length; i++)
            {
                var property = properties[names[i]]; int flags = i == 6 ? 32 : i == 11 || i == 21 ? 8 : i >= 23 ? 1 : 0;
                Require(Number(property, "m_Type") == types[i] && Number(property, "m_Flags") == flags, "Unqualified original MONO Standard property type/flags");
                string[] attributes = i == 5 ? new[] { "Enum(Metallic Alpha,0,Albedo Alpha,1)" } : i == 8 || i == 9 ? new[] { "ToggleOff" }
                    : i == 22 ? new[] { "Enum(UV0,0,UV1,1)" } : new string[0];
                Require(Items(property, "m_Attributes").Select(a => a.AsString).SequenceEqual(attributes), "Unqualified original MONO Standard property attributes");
                if (types[i] == 4) Require(Number(Field(property, "m_DefTexture"), "m_TexDim") == 2, "MONO Standard requires original Texture2D properties");
                if (types[i] == 3) Require(Field(property, "m_DefValue[1]").AsFloat == (i == 12 ? .005f : 0f)
                    && Field(property, "m_DefValue[2]").AsFloat == (i == 12 ? .08f : 1f), "Unqualified original MONO Standard property range");
            }
            return properties;
        }

        private static ShaderRewrite Prepare(AssetTypeValueField tree, string version, bool addTags, Source source)
        {
            var original = source.Layout.TargetProgramViews; var output = new List<ReadOnlyMemory<byte>>(original); var reports = new List<StageConversionReport>();
            var buffers = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal); var requirements = new List<ShaderRuntimeRequirement>();
            foreach (var pass in source.Passes)
            {
                var names = pass.Names; var nameArray = Array(Field(pass.Tree, "m_NameIndices"));
                string Name(long index) { RequireValid(names.TryGetValue(index, out var value), "Missing MONO Standard name index"); return value; }
                long Index(string name)
                {
                    foreach (var pair in names) if (pair.Value == name) return pair.Key;
                    long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "MONO Standard name-index overflow");
                    names.Add(index, name); AppendPair(nameArray, name, (int)index); return index;
                }
                bool shadow = pass.Mode == "SHADOWCASTER"; long marker = Index(Compatibility), spi = shadow ? -1 : Index(Spi);
                foreach (bool vertex in new[] { true, false })
                {
                    var array = Array(Field(Field(pass.Tree, vertex ? "progVertex" : "progFragment"), "m_SubPrograms")); var records = array.Children.ToList();
                    foreach (var stage in pass.Stages.Where(s => s.Vertex == vertex))
                    {
                        var old = stage.Record; var record = old.Clone(); var envelope = source.Programs[(int)Number(old, "m_BlobIndex")].Clone(); var profile = stage.Profile;
                        envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, profile.Edits, profile.Arrays);
                        if (profile.FrameSlot.HasValue) envelope.Bindings = MonoToSpiStandardProfile.AddCameraBinding(envelope.Bindings);
                        var converted = shadow ? D3D11ProgramRetargeter.Convert(envelope.Dxbc, profile.Plan)
                            : profile.LinearFog ? D3D11MonoToSpiRetargeter.ConvertStandardLinearFog(envelope.Dxbc, new MonoToSpiStandardPlan(profile.Plan, profile.CameraSlot, profile.FrameSlot))
                            : D3D11MonoToSpiRetargeter.ConvertStandard(envelope.Dxbc, new MonoToSpiStandardPlan(profile.Plan, profile.CameraSlot, profile.FrameSlot));
                        RequireProgram(converted.RejectionKind, "MONO Standard DXBC: " + string.Join("; ", converted.Diagnostics));
                        converted.Report.AssociatePrograms((int)Number(old, "m_BlobIndex"), source.Programs[(int)Number(old, "m_BlobIndex")].Dxbc, converted.Program);
                        if (shadow) RequirePreserved(converted.Program.SequenceEqual(envelope.Dxbc), "Original Standard shadow arithmetic changed");
                        foreach (var edit in profile.Edits)
                        {
                            var group = Items(record, "m_ConstantBuffers").Single(g => Name(Number(g, "m_NameIndex")) == edit.SourceName);
                            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex"));
                            SetNumber(Field(group, "m_NameIndex"), Index(edit.TargetName)); SetNumber(Field(binding, "m_NameIndex"), Index(edit.TargetName)); SetNumber(Field(group, "m_Size"), edit.TargetSize);
                            foreach (var parameter in Items(group, "m_MatrixParams").Concat(Items(group, "m_VectorParams")))
                            {
                                string semantic = Name(Number(parameter, "m_NameIndex"));
                                if (edit.ParameterNames.TryGetValue(semantic, out var renamed)) SetNumber(Field(parameter, "m_NameIndex"), Index(renamed));
                                if (edit.ParameterOffsets.TryGetValue(semantic, out var offset)) SetNumber(Field(parameter, "m_Index"), offset.Value);
                                if (edit.ParameterArraySizes.TryGetValue(semantic, out var count)) SetNumber(Field(parameter, "m_ArraySize"), count);
                            }
                            if (edit.TargetName == MonoToSpiStandardProfile.StereoBuffer)
                            {
                                var camera = Items(Items(old, "m_ConstantBuffers")[profile.CameraSlot.Value], "m_VectorParams")
                                    .Single(v => Name(Number(v, "m_NameIndex")) == "_WorldSpaceCameraPos").Clone();
                                SetNumber(Field(camera, "m_NameIndex"), Index("unity_StereoWorldSpaceCameraPos")); SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
                                var vectors = Array(Field(group, "m_VectorParams")); var fields = vectors.Children.ToList(); fields.Add(camera); ReplaceArray(vectors, fields);
                            }
                        }
                        foreach (var texture in Items(record, "m_TextureParams")) if (profile.Arrays.Contains(Name(Number(texture, "m_NameIndex")))) SetNumber(Field(texture, "m_Dim"), 5);
                        envelope.Dxbc = converted.Program; envelope.Keywords = envelope.Keywords.Concat(shadow ? new[] { Compatibility } : new[] { Spi, Compatibility }).ToArray();
                        AppendKeywords(record, shadow ? new[] { marker } : new[] { spi, marker }); SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (!shadow) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | 1L << 11 | (vertex ? 1L << 21 : 0));
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Added Standard bindings disagree");
                        stage.Added = converted.Program; stage.Report = converted.Report; output.Add(envelope.Encode()); records.Add(record); reports.Add(converted.Report);
                        foreach (var buffer in profile.Buffers) buffers[buffer.BindingName] = buffer;
                        requirements.AddRange(profile.Requirements);
                    }
                    ReplaceArray(array, records);
                }
                foreach (var fragment in pass.Stages.Where(s => !s.Vertex))
                {
                    string Selector(StageSource stage) => string.Join(",", Items(stage.Record, "m_GlobalKeywordIndices").Select(k => Name(Number(k)))
                        .Where(k => !(stage.Vertex && pass.Mode == "FORWARDBASE" && k == "VERTEXLIGHT_ON")))
                        + "|" + string.Join(",", Items(stage.Record, "m_LocalKeywordIndices").Select(k => Name(Number(k))));
                    var producers = pass.Stages.Where(s => s.Vertex && Selector(s) == Selector(fragment)).ToArray(); Require(producers.Length == (pass.Mode == "FORWARDBASE" ? 2 : 1), "Missing original Standard producer link");
                    foreach (var producer in producers) RequirePair(source.Programs[(int)Number(producer.Record, "m_BlobIndex")].Dxbc, producer.Added,
                        fragment.Report, !shadow);
                }
                requirements.AddRange(Requirements(version, pass, source.Emission, source.NormalMap));
                ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            }
            if (addTags) foreach (var sub in Items(source.Form, "m_SubShaders"))
            {
                var tags = Array(Field(Field(sub, "m_Tags"), "tags")); Require(!tags.Children.Any(t => Text(t, "first").Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase)), "Existing RenderPipeline tag is preserved");
                AppendPair(tags, "RenderPipeline", "UniversalPipeline");
            }
            source.Layout.WriteViews(output);
            return new ShaderRewrite { OriginalProgramViews = original, OutputProgramViews = new ProgramEntries(output),
                Report = new ShaderConversionReport(Text(source.Form, "m_Name"), original.Count, output.Count, new List<ConversionReport>().AsReadOnly(),
                    reports.AsReadOnly(), buffers.Values.ToList().AsReadOnly(), requirements.AsReadOnly(), monoToSpi: null) };
        }

        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices"));
            Require(array.TemplateField.Children.Count == 2 && array.TemplateField.Children[1].Type == "UInt16" && !array.TemplateField.Children[1].IsArray,
                "Unsupported MONO Standard keyword schema"); var entries = array.Children.ToList();
            foreach (long index in indices) entries.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1], Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() }); ReplaceArray(array, entries);
        }

        private static void RequirePair(byte[] originalVertex, byte[] addedVertex, StageConversionReport pixel, bool spi)
        {
            byte[] Signature(byte[] program)
            {
                RequireProgram(D3D11ProgramValidator.Validate(program).RejectionKind, "Invalid Standard stage signature proof");
                for (int i = 0; i < BitConverter.ToUInt32(program, 28); i++)
                {
                    int offset = checked((int)BitConverter.ToUInt32(program, 32 + i * 4));
                    if (Encoding.ASCII.GetString(program, offset, 4) == "OSGN") return program.Skip(offset + 8).Take((int)BitConverter.ToUInt32(program, offset + 4)).ToArray();
                }
                throw new UnsupportedShaderException("Missing Standard vertex output signature");
            }
            string TextAt(byte[] bytes, int start) { int end = start; while (bytes[end] != 0) end++; return Encoding.ASCII.GetString(bytes, start, end - start); }
            var before = Signature(originalVertex); var after = Signature(addedVertex); int count = checked((int)BitConverter.ToUInt32(before, 0));
            Require(BitConverter.ToUInt32(after, 0) == count + (spi ? 1 : 0), "Added Standard output signature count differs");
            for (int i = 0; i < count; i++)
            {
                int row = 8 + i * 24; string semantic = TextAt(before, (int)BitConverter.ToUInt32(before, row));
                Require(semantic == TextAt(after, (int)BitConverter.ToUInt32(after, row)) && before.Skip(row + 4).Take(20).SequenceEqual(after.Skip(row + 4).Take(20)), "Original Standard vertex output changed");
            }
            foreach (var input in pixel.OriginalInputs.Where(i => i.ConsumedMask != 0))
            {
                var matches = Enumerable.Range(0, count).Select(i => 8 + i * 24).Where(row => input.Semantic.Equals(TextAt(before, (int)BitConverter.ToUInt32(before, row)), StringComparison.OrdinalIgnoreCase)
                    && input.SemanticIndex == BitConverter.ToUInt32(before, row + 4)).ToArray();
                Require(matches.Length == 1 && input.SystemValue == BitConverter.ToUInt32(before, matches[0] + 8) && input.ComponentType == BitConverter.ToUInt32(before, matches[0] + 12)
                    && (input.ConsumedMask & ~before[matches[0] + 20]) == 0 && (input.ConsumedMask & before[matches[0] + 21]) == 0, "Standard fragment input lacks original vertex producer");
            }
        }

        private static IEnumerable<ShaderRuntimeRequirement> Requirements(string version, PassSource pass, bool emission, bool normalMap)
        {
            int s = pass.Subshader, p = pass.PassIndex; bool shadow = pass.Mode == "SHADOWCASTER";
            yield return new ShaderRuntimeRequirement("OriginalStandardStereoModeSelection", Compatibility,
                "UNFULFILLED complete original " + version + " Standard pass selection. Preserve" + (pass.LinearFog ? "132 original table entries and156" : emission ? "98 original table entries and118" : normalMap ? "140 original table entries and164" : "72 original table entries and86") + " original stage records, shared indices, both subshaders, all feature/tier/model/requirement/capability flags,27 property trees, states, dependencies and fallback. Viewer records require STEREO_INSTANCING_ON + ASSET_PIPELINE_COMPATIBILITY; compatibility ShadowCaster records require ASSET_PIPELINE_COMPATIBILITY with viewer stereo modes disabled and remain MONO. Project only VS-only VERTEXLIGHT_ON when proving ForwardBase links; never drop it from original selectors. Preserve every original light/SH/HDR/shadow keyword and link."
                + (normalMap ? " Preserve every authored local _NORMALMAP selector and its exact matching viewer producer link." : "")
                + " No feature cross-product, object instancing, omitted Meta pass, generic MonoToSpiDescriptor admission, producer or runtime admission is supplied; MonoToSpi is intentionally null.", s, p);
            yield return new ShaderRuntimeRequirement("OriginalStandardPassRouting", pass.Mode,
                "UNFULFILLED original " + pass.Mode + " selection, native resource/attachment formats, viewport, depth convention, raster/blend/depth/stencil state, material/render-order overrides and explicit scheduling. Keep both original subshaders and their target/capability selection, including stored true instancing flags without inferring absent object-instance records. Stock URP LightMode routing does not establish this scheduling. "
                + (pass.Mode == "DEFERRED" ? "Retain all four original GBuffer color outputs, original BRDF/occlusion/emission encoding and compatible deferred consumers; do not reroute these outputs as ordinary forward color. " : "")
                + "No native scheduling, dependency owner, fallback resolver or runtime admission is supplied.", s, p);
            if (shadow)
                yield return new ShaderRuntimeRequirement("OriginalStandardShadowDraw", MonoToSpiStandardProfile.ShadowAlias(version, "UnityPerFrame"),
                    "UNFULFILLED original " + version + " renderer/light/face/slice/pass/draw producer. Copy complete original UnityLighting/768, UnityShadows/416, UnityPerDraw/176 and UnityPerFrame/368 groups to the reported private original-shadow aliases, preserving every word, unread lane, padding, type, native ownership and draw lifetime. Retain WorldSpaceLightPos0 at0, LightShadowBias at80, ObjectToWorld0, WorldToObject64 and the single original light/face/slice MatrixVP272. Original normal transform, normalized light direction, normal-offset bias.z, depth-bias/near-clamp x/y and cube-depth behavior remain byte-identical; fragments retain original zero-color math. Never use viewer-eye projections, duplicate shadow projections by eye, derive native values, fabricate bias or zero unlisted words. Preserve original shadow target, face/slice, depth encoding, viewport and pass state. No shadow producer, native delivery or runtime admission is supplied.", s, p);
            else
                yield return new ShaderRuntimeRequirement("OriginalStandardViewerNativeBinding", MonoToSpiStandardProfile.StereoBuffer,
                    "UNFULFILLED original " + version + " Standard viewer native ABI and paired-eye GPU delivery. Retain complete original Camera/144, Object/176, mixedGlobals/176/240/320 and every reported lighting/shadow/GI/resource group, all original words/padding/material/native override precedence and draw lifetime. Only source VS VP at272 maps to nativeStereoViewBuffer/1056 VP[2] at512; source camera.xyz at64 maps to camera.xyz[2] at1024 in that reused frame slot. Shadow-fade PS alone maps source V.z at144 to V[2] at256 and its camera.xyz to1024; fragments without camera/frame declarations gain neither field. Matrix eye stride64 bytes and camera stride16 bytes must match the same eye/parity/layer and original camera draw. Preserve native " + (pass.LinearFog ? "ProjectionParams.x/y/z, complete projection-only camera groups, original vertex/pixel FOG_LINEAR selection and clip-z/factor continuation" : "ProjectionParams.x") + ", original screen coordinate math, projection/viewport/orientation and per-eye equivalence/equality preconditions; no original SPS packing or identity scale-offset is fabricated. Original normals/tangents/SH/BRDF/probe/attenuation/occlusion/gamma/filter math is retained. Require pinned target native buffer ABI, producer ownership and OPTIONS3 layer support; names/offsets/probe success cannot establish delivery. No native producer, default values, camera/matrix derivation, scheduler or runtime admission is supplied.", s, p);
        }
    }
}
