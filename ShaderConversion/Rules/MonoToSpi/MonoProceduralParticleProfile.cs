using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Original complete MONO-only capture/static/procedural particle family.
    internal static class MonoProceduralParticleProfile
    {
        private const string Procedural = "PROCEDURAL_INSTANCING_ON", Alpha = "_ALPHABLEND_ON", Overlay = "_COLOROVERLAY_ON", Resource = "unity_ParticleInstanceData";
        private static readonly string[] OtherStages = { "progGeometry", "progHull", "progDomain", "progRayTracing" };
        private static readonly string[] PropertyNames = { "_MainTex", "_Color", "_Cutoff", "_BumpScale", "_BumpMap", "_EmissionColor", "_EmissionMap",
            "_DistortionStrength", "_DistortionBlend", "_SoftParticlesNearFadeDistance", "_SoftParticlesFarFadeDistance", "_CameraNearFadeDistance",
            "_CameraFarFadeDistance", "_Mode", "_ColorMode", "_FlipbookMode", "_LightingEnabled", "_DistortionEnabled", "_EmissionEnabled", "_BlendOp",
            "_SrcBlend", "_DstBlend", "_ZWrite", "_Cull", "_SoftParticlesEnabled", "_CameraFadingEnabled", "_SoftParticleFadeParams", "_CameraFadeParams",
            "_ColorAddSubDiff", "_DistortionStrengthScaled" };
        private static readonly int[] PropertyTypes = { 4, 0, 3, 2, 4, 0, 4, 2, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2 };


        internal sealed class Record
        {
            internal AssetTypeValueField Field;
            internal UnityProgram Envelope;
            internal ProgramRetargetingPlan Plan;
            internal RuntimeNativeBufferPlan[] NativeGroups;
            internal bool Shadow, Procedural, Alpha, Cube, Soft, Overlay;
            internal int FrameRegister, BlobIndex;
        }
        internal sealed class Owner
        {
            internal AssetTypeValueField Form, Subshader;
            internal AssetTypeValueField[] Passes;
            internal Dictionary<long, string>[] Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
            internal Record[][][] Records;
        }
        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            if (!ShaderSerializationSchema.TryRead(tree, out var schema) || schema.IsPlayer
                || schema.EntrySize != 12 || !schema.HasProceduralFlag) return false;
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            var properties = Items(Field(form, "m_PropInfo"), "m_Props");
            if (subs.Count != 1 || properties.Count != PropertyNames.Length
                || !properties.Select(p => Text(p, "m_Name")).SequenceEqual(PropertyNames)) return false;
            var passes = Items(subs[0], "m_Passes");
            return passes.Count == 3 && Number(passes[0], "m_Type") == 2
                && passes.Skip(1).All(p => Items(Field(p, "progVertex"), "m_SubPrograms").Count > 0
                    && Items(Field(p, "progFragment"), "m_SubPrograms").Count > 0)
                && passes.Skip(1).All(p =>
                {
                    var names = new Dictionary<long, string>();
                    foreach (var pair in Items(p, "m_NameIndices"))
                    {
                        long index = Number(pair, "second");
                        RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index), "Invalid MONO particle candidate name index");
                        names.Add(index, Text(pair, "first"));
                    }
                    return new[] { "progVertex", "progFragment" }.All(s => Items(Field(p, s), "m_SubPrograms").All(r =>
                        Items(r, "m_GlobalKeywordIndices").All(k => names.TryGetValue(Number(k), out var name) && name != "UNITY_SINGLE_PASS_STEREO")
                        && Items(r, "m_LocalKeywordIndices").All(k => names.TryGetValue(Number(k), out var name) && (name == Alpha || name == Overlay))));
                });
        }
        internal static Owner RequireOwner(AssetTypeValueField tree, string version)
        {
            Require(IsCandidate(tree, version), "Unqualified original MONO procedural particle owner");
            Require(LegacyUnlitRule.EntrySize(tree) == 12, "Unqualified original MONO particle table schema");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var form = Field(tree, "m_ParsedForm"); var subshader = Items(form, "m_SubShaders").Single();
            var passes = Items(subshader, "m_Passes").ToArray();
            Require(Number(passes[0], "m_Type") == 2 && Text(passes[0], "m_TextureName") == "_GrabTexture"
                && Text(passes[0], "m_UseName") == "" && Number(passes[0], "m_ProgramMask") == 0
                && !Field(passes[0], "m_HasInstancingVariant").AsBool && !Field(passes[0], "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original MONO particle named capture");
            Require(OtherStages.Concat(new[] { "progVertex", "progFragment" }).All(s => Items(Field(passes[0], s), "m_SubPrograms").Count == 0),
                "Original MONO particle capture contains executable programs");
            var propertyRecords = Items(Field(form, "m_PropInfo"), "m_Props");
            var properties = ShaderMaterialProperties.Read(propertyRecords, version);
            for (int i = 0; i < PropertyNames.Length; i++)
            {
                var property = properties[PropertyNames[i]];
                Require(Number(property, "m_Type") == PropertyTypes[i] && Number(property, "m_Flags") == (i >= 13 ? 1 : 0)
                    && Items(property, "m_Attributes").Count == 0, "Unqualified original MONO particle property contract: " + PropertyNames[i]);
                if (PropertyTypes[i] == 4) Require(Number(Field(property, "m_DefTexture"), "m_TexDim") == 2,
                    "Original MONO particle material texture must remain Texture2D");
            }
            var layout = ShaderProgramLayout.Read(tree, 12, version);
            int sourceCount = passes.Skip(1).Sum(p => Items(Field(p, "progVertex"), "m_SubPrograms").Count
                + Items(Field(p, "progFragment"), "m_SubPrograms").Count);
            Require(!layout.IsMixed && layout.TargetPrograms.Count == sourceCount, "Unqualified complete original MONO particle program table");
            var programs = layout.TargetPrograms.Select(UnityProgram.Parse).ToArray();
            var used = new HashSet<int>();
            var maps = new Dictionary<long, string>[3]; var records = new Record[3][][]; records[0] = new Record[0][];
            for (int pi = 1; pi < 3; pi++)
            {
                var pass = passes[pi];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                    && Field(pass, "m_HasInstancingVariant").AsBool && Field(pass, "m_HasProceduralInstancingVariant").AsBool
                    && Mode(pass) == (pi == 1 ? "SHADOWCASTER" : "FORWARDBASE"), "Unqualified original MONO particle pass/capabilities");
                Require(OtherStages.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0), "Unqualified original MONO particle other stage");
                maps[pi] = NameMap(pass); string Name(long index) { RequireValid(maps[pi].TryGetValue(index, out var value), "Missing original MONO particle name index"); return value; }
                records[pi] = new Record[2][];
                for (int si = 0; si < 2; si++)
                {
                    bool vertex = si == 0; var source = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                    var selectors = source.Select(r => Selector(r, pi == 1, vertex, Name)).ToArray();
                    var expected = selectors.Select(k => k & 4).Distinct()
                        .SelectMany(alpha => new[] { alpha, alpha | 2, alpha | 8, alpha | 10 }).ToArray();
                    RequireValid(selectors.Distinct().Count() == selectors.Length, "Duplicate original MONO particle selector");
                    Require(selectors.Length > 0 && selectors.OrderBy(k => k).SequenceEqual(expected.OrderBy(k => k)),
                        "Original MONO particles require complete stored static/procedural and depth/cube or soft selector cohorts");
                    Require(source.Select(r => string.Join("\u001f", Items(r, "m_LocalKeywordIndices").Select(k => Name(Number(k))).OrderBy(k => k, StringComparer.Ordinal)))
                        .Where(k => k.Length != 0).Distinct(StringComparer.Ordinal).Count() <= 1,
                        "Original MONO particle local family changes across native draw/stereo selectors");
                    records[pi][si] = source.Select((record, index) =>
                    {
                        int blob = (int)Number(record, "m_BlobIndex");
                        RequireValid(blob >= 0 && blob < programs.Length && used.Add(blob), "Invalid original MONO particle program association");
                        var qualified = Qualify(record, vertex, pi == 1, Name, properties); qualified.Envelope = programs[blob]; qualified.BlobIndex = blob;
                        var envelope = qualified.Envelope;
                        RequireValid(envelope.Version == 201806140 && envelope.ProgramType == Number(record, "m_GpuProgramType")
                            && envelope.Keywords.SequenceEqual(Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))))
                            && envelope.LocalKeywords.SequenceEqual(Items(record, "m_LocalKeywordIndices").Select(k => Name(Number(k)))),
                            "Original MONO particle metadata/envelope selector mismatch");
                        RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[blob]), "Original MONO particle envelope cannot round-trip");
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>(), qualified.Plan.ProceduralParticle)
                            .SequenceEqual(envelope.Bindings), "Original MONO particle metadata/envelope binding mismatch");
                        return qualified;
                    }).ToArray();
                }
                Require(records[pi][0].Length == records[pi][1].Length, "Original MONO particle stage cohort sizes differ");
                foreach (var v in records[pi][0])
                {
                    var f = PairedFragment(v, records[pi][1]);
                    var validation = D3D11MonoToSpiRetargeter.ValidateMonoProceduralParticle(v.Envelope.Dxbc, f.Envelope.Dxbc, VertexPlan(v, f));
                    RequireProgram(validation.RejectionKind, "Original MONO particle source/link: " + string.Join("; ", validation.Diagnostics));
                }
            }
            RequireValid(used.Count == programs.Length, "Original MONO particle program table contains unassociated entries");
            return new Owner { Form = form, Subshader = subshader, Passes = passes, Names = maps, Layout = layout, Programs = programs, Records = records };
        }
        internal static MonoProceduralParticleVertexPlan VertexPlan(Record vertex, Record fragment)
            => new MonoProceduralParticleVertexPlan(vertex.Plan, fragment.Plan, vertex.FrameRegister, vertex.Shadow, vertex.Alpha, vertex.Cube, vertex.Soft, vertex.Overlay);
        internal static Record PairedFragment(Record vertex, Record[] fragments)
        {
            // Each envelope retains its own metadata order; cross-stage selection uses distinct keyword sets.
            var matches = fragments.Where(f => SameKeywordSet(vertex.Envelope.Keywords, f.Envelope.Keywords)
                && SameKeywordSet(vertex.Envelope.LocalKeywords, f.Envelope.LocalKeywords)).ToArray();
            Require(matches.Length == 1, "Original MONO particle stage selectors do not match uniquely");
            return matches[0];
        }
        private static bool SameKeywordSet(string[] left, string[] right)
            => left.Length == right.Length && left.Distinct(StringComparer.Ordinal).Count() == left.Length
                && right.Distinct(StringComparer.Ordinal).Count() == right.Length
                && new HashSet<string>(left, StringComparer.Ordinal).SetEquals(right);
        private static Dictionary<long, string> NameMap(AssetTypeValueField pass)
        {
            var map = new Dictionary<long, string>();
            foreach (var pair in Items(pass, "m_NameIndices"))
            {
                long index = Number(pair, "second"); string value = Text(pair, "first");
                RequireValid(index >= 0 && index <= ushort.MaxValue && !map.ContainsKey(index) && !map.ContainsValue(value), "Invalid original MONO particle name map"); map.Add(index, value);
            }
            Require(Items(pass, "m_NameIndices").Select(p => Text(p, "first")).SequenceEqual(map.Values.OrderBy(v => v, StringComparer.Ordinal)),
                "Unqualified original MONO particle name-map order");
            Require(!map.Values.Intersect(new[] { "STEREO_INSTANCING_ON", "ASSET_PIPELINE_COMPATIBILITY", "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(),
                "MONO particle source contains another stereo/instance family");
            return map;
        }
        private static string Mode(AssetTypeValueField pass)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(t => Text(t, "second").ToUpperInvariant()).ToArray(); return modes.Length == 1 ? modes[0] : "";
        }
        private static int Selector(AssetTypeValueField record, bool shadow, bool vertex, Func<long, string> name)
        {
            var global = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            bool proc = global.Contains(Procedural);
            var expected = new List<string>(); if (proc) expected.Add(Procedural);
            if (shadow) expected.Add(global.Contains("SHADOWS_CUBE") ? "SHADOWS_CUBE" : "SHADOWS_DEPTH");
            else if (global.Contains("SOFTPARTICLES_ON")) expected.Add("SOFTPARTICLES_ON");
            Require(SameKeywordSet(global, expected.ToArray()) && (local.Length == 0 || SameKeywordSet(local, new[] { Alpha }) || SameKeywordSet(local, new[] { Alpha, Overlay }))
                && Number(record, "m_GpuProgramType") == (vertex ? proc ? 16 : 15 : proc ? 18 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == (proc ? 16417 : 33),
                "Unqualified original MONO particle selector/model/tier/requirements");
            return (proc ? 2 : 0) | (local.Length != 0 ? 4 : 0) | (global.Contains("SHADOWS_CUBE") || global.Contains("SOFTPARTICLES_ON") ? 8 : 0);
        }
        private static Record Qualify(AssetTypeValueField record, bool vertex, bool shadow, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            int key = Selector(record, shadow, vertex, name); bool proc = (key & 2) != 0, alpha = (key & 4) != 0, soft = !shadow && (key & 8) != 0;
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unqualified original particle loose binding: " + field);
            var structured = Items(record, "m_BufferParams");
            Require(structured.Count == (vertex && proc ? 1 : 0) && (structured.Count == 0 || name(Number(structured[0], "m_NameIndex")) == Resource && Number(structured[0], "m_Index") == 0),
                "Unqualified original particle structured metadata");
            var channels = Field(record, "m_Channels"); var inputs = Items(channels, "m_Channels");
            int[] source = !vertex ? new int[0] : shadow ? alpha ? new[] { 0, 1, 3, 4 } : new[] { 0, 1 } : new[] { 0, 3, 4 };
            int[] target = source.Select(i => i == 4 ? 5 : i).ToArray();
            Require(Number(channels, "m_SourceMap") == (vertex ? 27 : 0) && inputs.Count == source.Length
                && inputs.Select((c, i) => Number(c, "source") == source[i] && Number(c, "target") == target[i]).All(b => b), "Unqualified original particle mesh channels");
            var textures = Items(record, "m_TextureParams"); bool dither = !vertex && shadow && alpha && proc;
            int textureCount = vertex || shadow && !alpha ? 0 : dither ? 2 : 1;
            Require(textures.Count == textureCount, "Unqualified original particle resources");
            for (int i = 0; i < textures.Count; i++)
            {
                var texture = textures[i]; string semantic = i == 0 ? "_MainTex" : "_DitherMaskLOD";
                Require(name(Number(texture, "m_NameIndex")) == semantic && Number(texture, "m_Index") == i && Number(texture, "m_SamplerIndex") == i
                    && Number(texture, "m_Dim") == (i == 0 ? 2 : 3) && !Field(texture, "m_MultiSampled").AsBool, "Unqualified original particle texture/sampler layout");
                Require(i != 0 || properties.TryGetValue("_MainTex", out var main) && Number(main, "m_Type") == 4 && Number(Field(main, "m_DefTexture"), "m_TexDim") == 2,
                    "Original particles require their authored Texture2D");
            }
            Require(!properties.ContainsKey(Resource) && !properties.ContainsKey("_DitherMaskLOD"), "Original particle native resource shadows a material property");

            var expected = new List<Tuple<string, int, RuntimeBufferParameter[]>>();
            RuntimeBufferParameter V(string n, int offset, int width = 4, int array = 0, UnityShaderNumericType type = UnityShaderNumericType.Float32)
                => new RuntimeBufferParameter(n, offset, width, arrayCount: array, numericType: type);
            RuntimeBufferParameter M(string n, int offset, int array = 0) => new RuntimeBufferParameter(n, offset, 4, matrixRows: 4, arrayCount: array);
            void Group(string n, int bytes, params RuntimeBufferParameter[] fields) => expected.Add(Tuple.Create(n, bytes, fields));
            if (!vertex)
            { if (!shadow) Group("$Globals", proc ? 208 : 176, V("_Color", proc ? 112 : 80)); }
            else
            {
                if (shadow)
                {
                    if (alpha) Group("$Globals", proc ? 96 : 64, proc ? new[] { V("unity_ParticleUVShiftData", 32), V("_MainTex_ST", 64) } : new[] { V("_MainTex_ST", 32) });
                    Group("UnityLighting", 768, V("_WorldSpaceLightPos0", 0)); Group("UnityShadows", 416, V("unity_LightShadowBias", 80));
                }
                else Group("$Globals", proc ? 208 : 176, proc ? new[] { V("unity_ParticleUVShiftData", 64), V("unity_ParticleUseMeshColors", 80, 1), V("_MainTex_ST", 96) } : new[] { V("_MainTex_ST", 64) });
                if (soft) Group("UnityPerCamera", 144, V("_ProjectionParams", 80));
                if (!proc) Group("UnityPerDraw", 176, shadow ? new[] { M("unity_ObjectToWorld", 0), M("unity_WorldToObject", 64) } : new[] { M("unity_ObjectToWorld", 0) });
                Group("UnityPerFrame", 368, soft ? new[] { M("unity_MatrixV", 144), M("unity_MatrixVP", 272) } : new[] { M("unity_MatrixVP", 272) });
                if (proc) Group("UnityDrawCallInfo", 16, V("unity_BaseInstanceID", 0, 1, type: UnityShaderNumericType.Int32));
            }
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == expected.Count && groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected.Select(g => g.Item1)),
                "Unqualified original MONO particle complete buffer cohort");
            RequireValid(bindings.Count == groups.Count, "Invalid original MONO particle binding count");
            var buffers = new List<ConstantBufferSlot>(); var native = new List<RuntimeNativeBufferPlan>(); int frame = -1, baseSlot = -1;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; var shape = expected[i]; var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1 && Number(bound[0], "m_Index") == i, "Invalid original MONO particle buffer slot");
                buffers.Add(new ConstantBufferSlot(i, shape.Item2 / 16, ValidateGroup(group, shape.Item2, shape.Item3, name)));
                if (shape.Item1 == "UnityPerFrame") frame = i;
                if (shape.Item1 == "UnityDrawCallInfo") baseSlot = i;
                var members = shape.Item3.Select(p => new RuntimeNativeBufferMember(p, p.Semantic == "_Color" || p.Semantic == "_MainTex_ST",
                    p.Semantic == "_Color" || p.Semantic == "_MainTex_ST" ? null : "UNFULFILLED exact original native field bits, source draw/renderer precedence and lifetime; no producer or host reconstruction."))
                    .OrderBy(m => m.Parameter.ByteOffset).ToArray();
                foreach (var member in members.Where(m => !m.IsMaterialProperty)) Require(!properties.ContainsKey(member.Parameter.Semantic), "MONO particle native field shadows material ownership");
                native.Add(new RuntimeNativeBufferPlan(shape.Item1, shape.Item2, members));
            }
            var particle = vertex && proc ? new OriginalProceduralParticleInstancingPlan(baseSlot, shadow, alpha, false) : null;
            var plan = new ProgramRetargetingPlan(vertex ? 1 : 0, buffers, textures.Select(t => new TextureSlot((int)Number(t, "m_Index"), Number(t, "m_Dim") == 2 ? 3 : 5)),
                textures.Select(t => (int)Number(t, "m_SamplerIndex")), new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false, null,
                new SignedScalarInputRange[0], null, null, particle);
            return new Record { Field = record, Plan = plan, NativeGroups = native.ToArray(), Shadow = shadow, Procedural = proc, Alpha = alpha,
                Cube = shadow && (key & 8) != 0, Soft = soft, FrameRegister = frame,
                Overlay = Items(record, "m_LocalKeywordIndices").Any(k => name(Number(k)) == Overlay) };
        }
        private static int[] ValidateGroup(AssetTypeValueField group, int bytes, RuntimeBufferParameter[] expected, Func<long, string> name)
        {
            var fields = Items(group, "m_VectorParams").Concat(Items(group, "m_MatrixParams")).ToArray();
            Require(Number(group, "m_Size") == bytes && Items(group, "m_StructParams").Count == 0 && fields.Length == expected.Length, "Unqualified original particle group size/fields");
            RequireValid(fields.Select(f => name(Number(f, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == fields.Length, "Duplicate original particle group field");
            var masks = new int[bytes / 16];
            foreach (var field in fields)
            {
                var descriptor = expected.SingleOrDefault(p => p.Semantic == name(Number(field, "m_NameIndex"))); bool matrix = field.Children.Any(c => c.FieldName == "m_RowCount");
                Require(descriptor != null && Number(field, "m_Index") == descriptor.ByteOffset && Number(field, "m_Type") == (int)descriptor.NumericType
                    && Number(field, "m_ArraySize") == descriptor.ArrayCount && (matrix ? Number(field, "m_RowCount") == descriptor.MatrixRows : descriptor.MatrixRows == 0 && Number(field, "m_Dim") == descriptor.ComponentCount),
                    "Unqualified original particle field layout");
                for (int row = 0; row < Math.Max(1, descriptor.MatrixRows) * Math.Max(1, descriptor.ArrayCount); row++)
                    masks[descriptor.ByteOffset / 16 + row] |= ((1 << descriptor.ComponentCount) - 1) << (descriptor.ByteOffset % 16 / 4);
            }
            return masks;
        }
    }
}
