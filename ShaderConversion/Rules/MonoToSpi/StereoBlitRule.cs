using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The consumer identifies the pass and texture that receive the live XR color array.
    // A declaration alone cannot distinguish a screen source from a saved 2D material texture.
    internal static partial class StereoBlitRule
    {
        private const string Stereo = "STEREO_INSTANCING_ON";
        private const string Globals = "m_GlobalKeywordIndices";
        private const string DoubleWide = "UNITY_SINGLE_PASS_STEREO";

        internal static bool HasStereoSelector(IList<AssetTypeValueField> rows, Func<long, string> name)
        {
            foreach (var row in rows)
                if (HasStereo(row, name)) return true;
            return false;
        }

        private static bool HasStereo(AssetTypeValueField row, Func<long, string> name)
        {
            foreach (var k in Items(row, Globals))
                if (name(Number(k)) == Stereo) return true;
            return false;
        }

        internal static UnityProgram ReadSelector(AssetTypeValueField row, bool isVertex,
            IReadOnlyList<byte[]> programs, Func<long, string> name)
            => ReadSelector(row, isVertex, programs, name, null, out _);

        internal static UnityProgram ReadSelector(AssetTypeValueField row, bool isVertex,
            IReadOnlyList<byte[]> programs, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> proceduralProperties, out OriginalSpiSourceLayout proceduralLayout, bool particleVertex = false)
        {
            proceduralLayout = null;
            long blob = Number(row, "m_BlobIndex");
            RequireValid(blob >= 0 && blob < programs.Count, "Invalid source program index");
            var bytes = programs[(int)blob];
            var program = UnityProgram.Parse(bytes);
            uint model = program.ProgramType;
            Require((isVertex ? model == 15 || model == 16 : model == 17 || model == 18)
                && model == Number(row, "m_GpuProgramType"), "Unexpected shader model");
            program.RequireMetadataModel();
            Require(program.Keywords.SequenceEqual(Items(row, Globals).Select(Number).Select(name)) &&
                program.LocalKeywords.SequenceEqual(Items(row, "m_LocalKeywordIndices").Select(Number).Select(name)),
                "Selector does not match its compiled program");
            if (particleVertex)
            {
                Require(isVertex && program.Keywords.Contains("PROCEDURAL_INSTANCING_ON"), "Unexpected structured source");
                UnityBindings.ValidateParticleVertex(program, row, name);
            }
            else if (proceduralProperties == null) UnityBindings.Validate(program, row, name);
            else
            {
                proceduralLayout = OriginalProceduralSourceProfile.ReadSpi(row, name, isVertex ? 1 : 0, true,
                    proceduralProperties, program.Dxbc);
                OriginalProceduralSourceProfile.RequireSpiBindings(program, row, name, proceduralLayout);
            }
            return program;
        }

        private static void AlignLayer(AssetTypeValueField vertex, AssetTypeValueField pixel, UnityProgram vs,
            UnityProgram ps, Func<long, string> name, List<byte[]> programs)
        {
            byte[] aligned;
            try
            {
                aligned = D3D11OriginalStaticFirstEyeSource.AlignFullscreenLayer(vs.Dxbc, ps.Dxbc);
                if (aligned == null) return;
                var vertexPlan = OriginalSpiSourceLayout.Read(vertex, name, 1, true).Plan;
                var pixelPlan = OriginalSpiSourceLayout.Read(pixel, name, 0, true).Plan;
                var original = D3D11Original2021Source.Preserve(ps.Dxbc, pixelPlan);
                if (!original.Success) return;
                var linked = D3D11Original2021Source.PreserveWithUnobservedCarrier(vs.Dxbc, vertexPlan,
                    new[] { aligned }, new[] { pixelPlan });
                if (!linked.Success) return;
            }
            catch (Exception error) when (error is UnsupportedProgramException || error is UnsupportedShaderException)
            {
                // A selector outside this optional proof keeps its existing program.
                return;
            }
            ps.Dxbc = aligned;
            SetNumber(Field(pixel, "m_BlobIndex"), programs.Count);
            programs.Add(ps.Encode());
            var reread = ReadSelector(pixel, false, programs, name);
            RequirePreserved(aligned.SequenceEqual(reread.Dxbc), "Fullscreen layer repair did not round-trip");
        }

        private sealed class BlitSelector : OriginalSpiSelector
        {
            internal AssetTypeValueField Record;
            internal bool Packed, Instanced, Procedural, Linked;
            internal int Texture = -1, Sampler = -1, Layer = -1;
            internal Dictionary<int, int> AdditionalColors;
            internal MonoToSpiNativeFieldsRule.Stage Prepared;
            internal byte[] Aligned;
            internal byte[] Output => Aligned ?? Prepared.Converted.Program;
        }

        private static void VerifyBlitLink(BlitSelector vs, BlitSelector ps)
        {
            var vertex = vs.Prepared;
            var pixel = ps.Prepared;
            Require(vs.Instanced == ps.Instanced && vs.Procedural == ps.Procedural, "Mismatched instance keywords");
            var pair = vertex.Plan.ProceduralParticle != null
                ? D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex.Envelope.Dxbc, vertex.Plan, pixel.Envelope.Dxbc, pixel.Plan)
                : vertex.Plan.InstanceStage != null && pixel.Plan.InstanceStage == null
                ? D3D11ProgramRetargeter.ValidateOriginalVertexInstanceStaticFragmentLink(vertex.Envelope.Dxbc, vertex.Plan, pixel.Envelope.Dxbc, pixel.Plan)
                : vertex.Plan.InstanceStage != null
                ? D3D11ProgramRetargeter.ValidateOriginalInstanceLink(vertex.Envelope.Dxbc, vertex.Plan, pixel.Envelope.Dxbc, pixel.Plan)
                : D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Envelope.Dxbc, vertex.Plan, pixel.Envelope.Dxbc, pixel.Plan);
            RequireProgram(pair.RejectionKind, string.Join(" ", pair.Diagnostics));

            int layer = vertex.Converted.Report.EyeOutputRegister;
            if (!ps.Linked)
            {
                ps.Layer = layer;
                if (pixel.Converted.Report.EyeInputRegister != layer)
                {
                    try { ps.Aligned = D3D11MonoToSpiRetargeter.AlignCaptureFrontFace(pixel.Converted.Program, layer); }
                    catch (UnsupportedProgramException error) { throw new UnsupportedShaderException(error.Message); }
                }
            }
            Require(ps.Layer == layer, "A shared fragment has conflicting vertex layer registers");
            if (ps.Texture >= 0)
            {
                void CheckColor(int texture, int sampler)
                {
                    var reads = D3D11NativeCaptureArrayContract.Validate(vs.Output, ps.Output, texture, sampler);
                    RequireProgram(reads.RejectionKind, string.Join(" ", reads.Diagnostics));
                }
                CheckColor(ps.Texture, ps.Sampler);
                if (ps.AdditionalColors != null)
                    foreach (var slots in ps.AdditionalColors) CheckColor(slots.Key, slots.Value);
            }
            else
            {
                var eyes = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(vs.Output, ps.Output);
                RequireProgram(eyes.RejectionKind, string.Join(" ", eyes.Diagnostics));
            }
            vs.Linked = ps.Linked = true;
        }

        internal static StereoBlitStatus Append(AssetTypeValueField pass, string source,
            Dictionary<string, AssetTypeValueField> properties, List<byte[]> programs, bool capturedScene = false,
            bool repairStaticEyes = false, Func<string, bool> retainUniform = null, bool instancedOwner = false,
            string[] additionalColors = null, bool doubleWide = false)
            => Append(pass, source, properties, programs, false, out _, capturedScene, repairStaticEyes,
                retainUniform, instancedOwner, additionalColors, doubleWide);

        internal static StereoBlitStatus Append(AssetTypeValueField pass, string source,
            Dictionary<string, AssetTypeValueField> properties, List<byte[]> programs, bool checkCameraBlend,
            out bool blendsCamera, bool capturedScene = false, bool repairStaticEyes = false,
            Func<string, bool> retainUniform = null, bool instancedOwner = false,
            string[] additionalColors = null, bool doubleWide = false)
        {
            blendsCamera = false;
            if (Number(pass, "m_Type") != 0) return StereoBlitStatus.Unsupported;
            var names = new Dictionary<long, string>();
            long free = 0;
            foreach (var item in Items(pass, "m_NameIndices"))
            {
                long id = Number(item, "second");
                RequireValid(id >= 0 && id <= ushort.MaxValue && !names.ContainsKey(id), "Invalid pass name index");
                names.Add(id, Text(item, "first"));
                free = Math.Max(free, id + 1);
            }
            string Name(long key)
            {
                if (names.TryGetValue(key, out string name)) return name;
                throw new ShaderValidationException("Unknown pass name index");
            }
            long Index(string name)
            {
                foreach (var kv in names) if (kv.Value == name) return kv.Key;
                Require(free <= ushort.MaxValue, "Pass keyword space exhausted");
                AppendPair(ShaderFields.Array(Field(pass, "m_NameIndices")), name, (int)free);
                names.Add(free, name);
                return free++;
            }

            var vs = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var ps = Items(Field(pass, "progFragment"), "m_SubPrograms");
            // Every advertised global must be a distinct pixel resource, with no
            // companion fields whose scale, size or sign the caller did not supply.
            void ReadColors(AssetTypeValueField row, bool vertex, BlitSelector selector, int dimension)
            {
                foreach (string binding in additionalColors)
                {
                    AssetTypeValueField input = null;
                    foreach (var t in Items(row, "m_TextureParams"))
                    {
                        if (Name(Number(t, "m_NameIndex")) != binding) continue;
                        Require(input == null && !vertex && Number(t, "m_Dim") == dimension &&
                            !ShaderSerializationSchema.MultisampledTexture(t), "Invalid additional camera binding");
                        input = t;
                    }
                    if (vertex) continue;
                    Require(input != null, "Missing additional camera binding");
                    int slot = checked((int)Number(input, "m_Index")), sampler = checked((int)Number(input, "m_SamplerIndex"));
                    var slots = selector.AdditionalColors ??= new Dictionary<int, int>();
                    Require((uint)slot < 128 && (uint)sampler < 16 && !slots.ContainsKey(slot) && slot != selector.Texture,
                        "Invalid camera color register");
                    slots.Add(slot, sampler);
                }
            }
            if (additionalColors != null)
                foreach (var color in additionalColors)
                    if (names.ContainsValue(color + "_TexelSize") || names.ContainsValue(color + "_ST") ||
                        names.ContainsValue(color + "_HDR")) return StereoBlitStatus.Unsupported;
            UnityProgram ReadBoundProgram(AssetTypeValueField row, bool isVertex)
                => ReadSelector(row, isVertex, programs, Name);
            int vertexStereo = 0, pixelStereo = 0;
            UnityProgram vertexProgram = null, pixelProgram = null;
            AssetTypeValueField vertexSelector = null, pixelSelector = null;
            foreach (var row in vs)
            {
                if (!HasStereo(row, Name)) continue;
                vertexProgram = ReadBoundProgram(row, true);
                if (additionalColors != null) ReadColors(row, true, null, 5);
                vertexSelector = row;
                vertexStereo++;
            }
            bool OnlyVertexAndFragment() =>
                Number(pass, "m_ProgramMask") == 6 &&
                Items(Field(pass, "progGeometry"), "m_SubPrograms").Count == 0 &&
                Items(Field(pass, "progHull"), "m_SubPrograms").Count == 0 &&
                Items(Field(pass, "progDomain"), "m_SubPrograms").Count == 0;

            // Some fullscreen passes generate color or read only a history buffer.
            // Allow one plain/stereo pair and its optional packed sibling at the same tier.
            // A misspelled property or a binding on any other stage stays unsupported.
            bool UnboundSource()
            {
                if (vertexStereo != 1 || vs.Count != ps.Count || (vs.Count != 2 && vs.Count != 3) || !OnlyVertexAndFragment() ||
                    properties == null || !properties.TryGetValue(source, out var property) || Number(property, "m_Type") != 4 ||
                    Number(Field(property, "m_DefTexture"), "m_TexDim") != 2) return false;
                long tier = Number(vertexSelector, "m_ShaderHardwareTier");
                return CheckStage(vs, vertexSelector, true) && CheckStage(ps, pixelSelector, false);

                bool CheckStage(IList<AssetTypeValueField> rows, AssetTypeValueField stereoRow, bool vertex)
                {
                    bool plain = false, packed = false;
                    foreach (var row in rows)
                    {
                        var keywords = Items(row, Globals);
                        if (Number(row, "m_ShaderHardwareTier") != tier || Items(row, "m_LocalKeywordIndices").Count != 0 ||
                            keywords.Count > 1) return false;
                        if (row == stereoRow)
                        {
                            if (keywords.Count != 1) return false;
                        }
                        else if (keywords.Count == 0 && !plain) plain = true;
                        else if (keywords.Count == 1 && !packed && Name(Number(keywords[0])) == DoubleWide) packed = true;
                        else return false;
                        foreach (var t in Items(row, "m_TextureParams"))
                            if (Name(Number(t, "m_NameIndex")) == source) return false;
                        if (row != stereoRow) ReadBoundProgram(row, vertex);
                    }
                    return plain;
                }
            }

            foreach (var row in ps)
            {
                if (!HasStereo(row, Name)) continue;
                pixelProgram = ReadBoundProgram(row, false);
                pixelSelector = row;
                bool declared = false;
                foreach (var textureParam in Items(row, "m_TextureParams"))
                {
                    if (Name(Number(textureParam, "m_NameIndex")) != source) continue;
                    if (declared || Number(textureParam, "m_Dim") != 5 ||
                        ShaderSerializationSchema.MultisampledTexture(textureParam)) return StereoBlitStatus.Unsupported;
                    declared = true;
                }
                if (additionalColors != null)
                {
                    if (!declared) return StereoBlitStatus.Unsupported;
                    ReadColors(row, false, new BlitSelector(), 5);
                }
                if (!declared)
                    return !capturedScene && UnboundSource() ? StereoBlitStatus.UnboundSource : StereoBlitStatus.Unsupported;
                pixelStereo++;
            }
            if (vertexStereo != 0 || pixelStereo != 0)
            {
                if (vertexStereo == 0 || pixelStereo == 0) return StereoBlitStatus.Unsupported;
                if ((repairStaticEyes || checkCameraBlend) && vertexStereo == 1 && pixelStereo == 1 && OnlyVertexAndFragment() &&
                    Number(vertexSelector, "m_ShaderHardwareTier") == Number(pixelSelector, "m_ShaderHardwareTier") &&
                    vertexProgram.Keywords.SequenceEqual(pixelProgram.Keywords) &&
                    vertexProgram.LocalKeywords.SequenceEqual(pixelProgram.LocalKeywords))
                {
                    if (repairStaticEyes) AlignLayer(vertexSelector, pixelSelector, vertexProgram, pixelProgram, Name, programs);
                    if (checkCameraBlend && vertexProgram.Keywords.Length == 1 && vertexProgram.LocalKeywords.Length == 0 &&
                        Items(vertexSelector, "m_TextureParams").Count == 0 && Items(pixelSelector, "m_TextureParams").Count == 1)
                    {
                        var texture = Items(pixelSelector, "m_TextureParams")[0];
                        long slot = Number(texture, "m_Index"), sampler = Number(texture, "m_SamplerIndex");
                        blendsCamera = (ulong)slot < 128 && (ulong)sampler < 16 &&
                            D3D11NativeCaptureArrayContract.Validate(vertexProgram.Dxbc, pixelProgram.Dxbc, (int)slot, (int)sampler).Success;
                    }
                }
                return StereoBlitStatus.PreservedStereoSelectors;
            }
            if (vs.Count == 0 || ps.Count == 0 || !OnlyVertexAndFragment()) return StereoBlitStatus.Unsupported;

            // Keep both original layouts. Generate from plain MONO only, since the
            // older single-pass programs already transform UVs for a packed viewport.
            var selectors = new List<BlitSelector>(vs.Count + ps.Count);
            bool mesh = doubleWide && !capturedScene;
            var meshVertices = mesh ? new Dictionary<long, AssetTypeValueField>() : null;
            bool readsSource = false, noSource = false;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            void ReadRows(IList<AssetTypeValueField> rows, bool vertex)
            {
                foreach (var row in rows)
                {
                    var program = vertex && (capturedScene || mesh && properties != null) && Items(row, "m_BufferParams").Count > 0
                        ? ReadSelector(row, true, programs, Name, null, out _, particleVertex: true)
                        : ReadBoundProgram(row, vertex);
                    keys.Clear();
                    foreach (string keyword in program.Keywords) Require(keys.Add(keyword), "Repeated global keyword");
                    bool packed = keys.Contains(DoubleWide);
                    bool instanced = keys.Contains("INSTANCING_ON");
                    bool procedural = keys.Contains("PROCEDURAL_INSTANCING_ON");
                    foreach (string keyword in program.LocalKeywords)
                        Require(keys.Add(keyword) && keyword != DoubleWide && keyword != "INSTANCING_ON" &&
                            keyword != "PROCEDURAL_INSTANCING_ON", "Ambiguous local keyword");
                    Require(!keys.Contains("DOTS_INSTANCING_ON") && !keys.Contains("STEREO_MULTIVIEW_ON") &&
                        !keys.Contains("STEREO_CUBEMAP_RENDER_ON") && !keys.Contains(Stereo), "Unsupported legacy stereo layout");
                    if (instanced || procedural)
                        Require((capturedScene || mesh && properties != null && (!procedural || source == null)) &&
                            !(instanced && procedural) && Field(pass, "m_HasInstancingVariant").AsBool &&
                            (!procedural || ShaderSerializationSchema.ProceduralInstancing(pass)), "Inconsistent instance variant");

                    var selector = new BlitSelector {
                        Program = program, Stage = vertex ? 1 : 0, Tier = checked((int)Number(row, "m_ShaderHardwareTier")),
                        Record = row, Packed = packed, Instanced = instanced, Procedural = procedural,
                        Global = packed ? program.Keywords.Where(k => k != DoubleWide).ToArray() : program.Keywords,
                        Local = program.LocalKeywords
                    };
                    foreach (var t in Items(row, "m_TextureParams"))
                    {
                        if (Name(Number(t, "m_NameIndex")) != source) continue;
                        Require(!vertex && selector.Texture < 0 && Number(t, "m_Dim") == 2 &&
                            !ShaderSerializationSchema.MultisampledTexture(t), "Invalid or repeated camera source");
                        selector.Texture = checked((int)Number(t, "m_Index"));
                        selector.Sampler = checked((int)Number(t, "m_SamplerIndex"));
                        Require((uint)selector.Texture < 128 && (uint)selector.Sampler < 16, "Invalid camera source slot");
                    }
                    if (additionalColors != null) ReadColors(row, vertex, selector, 2);
                    if (!vertex && !packed)
                    {
                        readsSource |= selector.Texture >= 0;
                        noSource |= selector.Texture < 0;
                    }
                    // Some light variants repeat the same vertex selector. Keep
                    // genuinely distinct rows for the ordinary family checks.
                    if (mesh && vertex)
                    {
                        long blob = Number(row, "m_BlobIndex");
                        if (!meshVertices.TryGetValue(blob, out var previous)) meshVertices.Add(blob, row);
                        else if (SameProgramField(previous, row)) continue;
                    }
                    selectors.Add(selector);
                }
            }
            ReadRows(vs, true);
            ReadRows(ps, false);
            // A scene material can turn refraction off for some feature states.
            // Fullscreen requests require a consistent source contract.
            if (!mesh && !capturedScene && (readsSource || additionalColors != null) && noSource) return StereoBlitStatus.Unsupported;
            if (!mesh && !readsSource && (capturedScene || properties == null ||
                !properties.TryGetValue(source, out var sourceProperty) || Number(sourceProperty, "m_Type") != 4 ||
                Number(Field(sourceProperty, "m_DefTexture"), "m_TexDim") != 2)) return StereoBlitStatus.Unsupported;

            // A stage-local feature can select several vertex programs for one
            // fragment program. Check every possible link, but emit each stage once.
            OriginalSpiSelector.PrepareKeys(selectors);
            var plainKeys = new Dictionary<string, bool>(StringComparer.Ordinal);
            var packedKeys = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool reachable = false;
            foreach (var s in selectors)
            {
                var families = s.Packed ? packedKeys : plainKeys;
                if (families.ContainsKey(s.FamilyKey)) return StereoBlitStatus.Unsupported;
                families.Add(s.FamilyKey, s.Texture >= 0);
                if (!s.Packed && s.Texture >= 0 && (!s.Instanced || instancedOwner)) reachable = true;
                if (!mesh && !readsSource && (s.Global.Length != 0 || s.Local.Length != 0)) return StereoBlitStatus.Unsupported;
            }
            if ((capturedScene && !reachable) || (!mesh && !readsSource && plainKeys.Count != 2) ||
                plainKeys.Count > UnityProgramTable.MaximumOutputProgramCount - programs.Count)
                return StereoBlitStatus.Unsupported;
            if (packedKeys.Count != 0 && packedKeys.Count != plainKeys.Count) return StereoBlitStatus.Unsupported;
            foreach (var feature in packedKeys)
                if (!plainKeys.TryGetValue(feature.Key, out bool bound) || bound != feature.Value)
                    return StereoBlitStatus.Unsupported;

            if (doubleWide)
            {
                Require((mesh || capturedScene) && !instancedOwner && plainKeys.Count == packedKeys.Count &&
                    selectors.All(s => mesh || !s.Instanced && !s.Procedural && (s.Stage == 1 || s.Texture >= 0)),
                    "Missing paired double-wide selectors");
                AppendDoubleWide(pass, selectors, source, programs, Name, Index(Stereo), properties, mesh);
                return StereoBlitStatus.Added;
            }
            int links = 0;
            var vertices = new Dictionary<string, List<BlitSelector>>(StringComparer.Ordinal);
            foreach (var s in selectors)
            {
                if (s.Packed) continue;
                if (s.Global.Length + s.Local.Length >= 256) return StereoBlitStatus.Unsupported;
                Require(s.Program.Encode().SequenceEqual(programs[(int)Number(s.Record, "m_BlobIndex")]),
                    "Source program did not round-trip");
                s.Prepared = MonoToSpiNativeFieldsRule.PrepareNativeCohort(s.Record, s.Program, s.Stage == 1, Name, properties,
                    captureBinding: capturedScene && s.Texture >= 0 ? source : null, blitSource: source,
                    captureSlot: s.Texture, retainUserUniform: s.Stage == 0 ? retainUniform : null, additionalColors: s.AdditionalColors);
                if (s.Stage == 1)
                {
                    if (!vertices.TryGetValue(s.LinkKey, out var group)) vertices.Add(s.LinkKey, group = new List<BlitSelector>());
                    group.Add(s);
                    continue;
                }
                if (!vertices.TryGetValue(s.LinkKey, out var matches)) return StereoBlitStatus.Unsupported;
                if (matches.Count > UnityProgramTable.MaximumOutputProgramCount - links) return StereoBlitStatus.Unsupported;
                links += matches.Count;
                foreach (var v in matches) VerifyBlitLink(v, s);
            }
            foreach (var s in selectors) if (!s.Packed && !s.Linked) return StereoBlitStatus.Unsupported;
            long spi = Index(Stereo);
            var textures = readsSource ? new HashSet<string>(StringComparer.Ordinal) { source } : null;
            if (additionalColors != null) textures.UnionWith(additionalColors);
            void Add(BlitSelector selector)
            {
                var stage = selector.Prepared;
                var record = stage.Record.Clone();
                var program = stage.Envelope.Clone();
                if (selector.Texture >= 0)
                {
                    program.Bindings = UnityBindings.Rewrite(program, stage.Record, Name, null, textures);
                    foreach (var t in Items(record, "m_TextureParams"))
                        if (textures.Contains(Name(Number(t, "m_NameIndex")))) SetNumber(Field(t, "m_Dim"), 5);
                }
                MonoToSpiNativeFieldsRule.AddNativeCohortMetadata(record, program, stage, Index);
                program.Dxbc = selector.Output;
                System.Array.Resize(ref program.Keywords, program.Keywords.Length + 1);
                program.Keywords[program.Keywords.Length - 1] = Stereo;
                var indices = ShaderFields.Array(Field(record, Globals));
                var element = indices.TemplateField.Children[1];
                Require(element.Type == "UInt16", "Unsupported keyword index representation");
                indices.Children.Add(new AssetTypeValueField { TemplateField = element, Value = new AssetTypeValue((ushort)spi),
                    Children = new List<AssetTypeValueField>() });
                ReplaceArray(indices, indices.Children);
                SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements")
                    | (1L << 11) | (stage.Vertex ? 1L << 21 : selector.Texture >= 0 ? 1L << 10 : 0));
                SetNumber(Field(record, "m_BlobIndex"), programs.Count);
                var encoded = program.Encode();
                programs.Add(encoded);
                var emitted = ReadSelector(record, stage.Vertex, programs, Name, null, out _,
                    particleVertex: stage.Plan.ProceduralParticle != null);
                RequirePreserved(program.Dxbc.SequenceEqual(emitted.Dxbc), "Generated stereo program did not round-trip");
                var records = ShaderFields.Array(Field(Field(pass, stage.Vertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                records.Children.Add(record);
                ReplaceArray(records, records.Children);
            }
            foreach (var s in selectors) if (!s.Packed) Add(s);
            var indices = ShaderFields.Array(Field(pass, "m_NameIndices"));
            indices.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
            return StereoBlitStatus.Added;
        }
    }
}
