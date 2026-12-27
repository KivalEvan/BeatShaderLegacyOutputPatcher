using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Complete original capture/continuation ownership, not a Standard-name rule.
    internal static class LegacyPackedCaptureProfile
    {
        private const string Stereo = "UNITY_SINGLE_PASS_STEREO";
        private const string Glow = "_GLOW";
        private const string Alias = "_ShaderConversion_OriginalCaptureStereo_1056";

        internal static bool SupportsSchema(ShaderSerializationSchema schema)
            => schema != null && !schema.IsPlayer && schema.HasProceduralFlag
                && schema.EntrySize == (schema.HasLocalKeywordArrays ? 12 : 8);

        private static bool IsVersionSibling(string version)
            => version == "2018.1.0f2" || version == "2018.1.9f2";

        private static bool Is2018Source(string version)
            => version == "2018.1.6f1" || IsVersionSibling(version);

        internal static bool IsVersionSiblingCandidate(AssetTypeValueField tree, string version)
        {
            if (!IsVersionSibling(version)) return false;
            var subshaders = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            if (subshaders.Count != 1) return false;
            var passes = Items(subshaders[0], "m_Passes");
            return passes.Count == 2 && Number(passes[0], "m_Type") == 2 && Text(passes[0], "m_TextureName") == ""
                && Number(passes[1], "m_Type") == 0 && Items(Field(passes[1], "progVertex"), "m_SubPrograms").Count == 4
                && Items(Field(passes[1], "progFragment"), "m_SubPrograms").Count == 4;
        }

        internal static void RequireVersionSiblingOwner(AssetTypeValueField tree, string version)
        {
            Require(IsVersionSiblingCandidate(tree, version), "Unqualified original packed capture version sibling owner");
            Require(Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Count == 1 && Number(Items(tree, "platforms")[0]) == 4,
                "Unqualified original packed capture version sibling backend");
            var form = Field(tree, "m_ParsedForm"); var subshader = Items(form, "m_SubShaders")[0];
            Require(Number(subshader, "m_LOD") == 0 && Items(tree, "m_Dependencies").Count == 0
                && Items(form, "m_Dependencies").Count == 0 && Text(form, "m_FallbackName") == "",
                "Unqualified original packed capture version sibling dependency/subshader shape");
            var names = new[] { "_GlowTex", "_Color", "_MainTex", "_NormalTex", "_BumpScale", "_Scale", "_Power", "_Ambient",
                "_LightIntensity", "_LightDir", "_MetalTex", "_Metallic", "_Smoothness" };
            var types = new[] { 4, 0, 4, 4, 2, 3, 3, 3, 2, 1, 4, 3, 3 };
            var flags = new[] { 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 4, 32, 0 };
            var properties = Items(Field(form, "m_PropInfo"), "m_Props");
            Require(properties.Count == names.Length && properties.Select(p => Text(p, "m_Name")).SequenceEqual(names)
                && properties.Select(p => (int)Number(p, "m_Type")).SequenceEqual(types)
                && properties.Select(p => (int)Number(p, "m_Flags")).SequenceEqual(flags)
                && properties.Select((p, i) => Number(Field(p, "m_DefTexture"), "m_TexDim") == (types[i] == 4 ? 2 : 1)).All(b => b),
                "Unqualified original packed capture version sibling material declarations");
            var passes = Items(subshader, "m_Passes"); var capture = passes[0]; var draw = passes[1];
            Require(Text(capture, "m_Name") == "" && Text(draw, "m_Name") == "" && Text(draw, "m_UseName") == ""
                && Text(draw, "m_TextureName") == "", "Unqualified original packed capture version sibling pass identity");
            RequireCapture(capture, version, true);
            Require(!capture.Children.Any(f => f.FieldName == "progRayTracing") && !draw.Children.Any(f => f.FieldName == "progRayTracing"),
                "Unqualified original packed capture version sibling ray field");
            var pairs = Items(draw, "m_NameIndices");
            RequireValid(pairs.Select(p => Number(p, "second")).Distinct().Count() == pairs.Count
                && pairs.Select(p => Text(p, "first")).Distinct(StringComparer.Ordinal).Count() == pairs.Count,
                "Duplicate original packed capture version sibling semantic index");
            var semanticNames = pairs.ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
            string Name(long index)
            {
                RequireValid(semanticNames.TryGetValue(index, out var value), "Unknown original packed capture version sibling semantic index");
                return value;
            }
            var schema = ShaderSerializationSchema.Read(tree);
            RequireCohort(draw, version, schema, Name);
            var layout = ShaderProgramLayout.Read(tree, 8, version);
            Require(layout.TargetPrograms.Count == 8, "Incomplete original packed capture version sibling program table");
            var material = properties.ToDictionary(p => Text(p, "m_Name"), StringComparer.Ordinal);
            var indices = new HashSet<long>(); var vertices = Items(Field(draw, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(draw, "progFragment"), "m_SubPrograms");
            int Selector(AssetTypeValueField record) => ReadKeywords(record, schema, Name).Aggregate(0, (key, keyword) => key | (keyword == Stereo ? 1 : 2));
            foreach (var vertex in vertices)
            {
                int selector = Selector(vertex); var fragment = fragments.Single(f => Selector(f) == selector); bool stereo = (selector & 1) != 0;
                ProgramRetargetingPlan OriginalPlan(AssetTypeValueField record, int stage) => Plan(record, stage, stereo, version, schema, Name, material,
                    new List<BufferBindingEdit>(), new RuntimeBufferPlanCollector(), new List<ShaderRuntimeRequirement>(), 0, 1);
                var vp = OriginalPlan(vertex, 1); var fp = OriginalPlan(fragment, 0);
                long vi = Number(vertex, "m_BlobIndex"), fi = Number(fragment, "m_BlobIndex");
                RequireValid(vi >= 0 && vi < 8 && fi >= 0 && fi < 8 && indices.Add(vi) && indices.Add(fi),
                    "Invalid or repeated original packed capture version sibling program index");
                var vs = UnityProgram.Parse(layout.TargetPrograms[(int)vi]); var ps = UnityProgram.Parse(layout.TargetPrograms[(int)fi]);
                var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vs.Dxbc, vp, ps.Dxbc, fp);
                RequireProgram(link.RejectionKind, "Original packed capture version sibling stage link: " + string.Join("; ", link.Diagnostics));
                foreach (var stage in new[] { Tuple.Create(1, vs.Dxbc, vp), Tuple.Create(0, ps.Dxbc, fp) })
                {
                    var converted = D3D11ProgramRetargeter.Convert(stage.Item2, stage.Item3);
                    RequireProgram(converted.RejectionKind, "Original packed capture version sibling DXBC: " + string.Join("; ", converted.Diagnostics));
                    ValidateProgram(stage.Item1, stage.Item2, converted.Report);
                }
            }
            Require(indices.SetEquals(Enumerable.Range(0, 8).Select(i => (long)i)), "Incomplete original packed capture version sibling owner coverage");
        }

        internal static void RequireCapture(AssetTypeValueField capture, string version, bool versionSiblingQualified = false)
        {
            Require((version == "2018.1.6f1" || version == "2019.3.15f1" || versionSiblingQualified && IsVersionSibling(version))
                && Text(capture, "m_TextureName") == "" && Text(capture, "m_UseName") == ""
                && Number(capture, "m_ProgramMask") == 0 && !Field(capture, "m_HasInstancingVariant").AsBool
                && !Field(capture, "m_HasProceduralInstancingVariant").AsBool, "Unqualified original packed capture pass");
            foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" })
                Require(Items(Field(capture, stage), "m_SubPrograms").Count == 0, "Original packed capture contains executable programs");
            if (version == "2019.3.15f1")
                Require(Items(Field(capture, "progRayTracing"), "m_SubPrograms").Count == 0, "Original packed capture contains executable programs");
        }

        internal static void RequireCohort(AssetTypeValueField pass, string version, ShaderSerializationSchema schema, Func<long, string> name)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && !Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)),
                "Unqualified original packed capture continuation");
            int count = Items(Field(pass, "progVertex"), "m_SubPrograms").Count;
            Require(IsVersionSibling(version) ? count == 4 : count == 2 || version == "2018.1.6f1" && count == 4,
                "Incomplete original packed capture MONO/SPS cohort");
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Field(pass, stage), "m_SubPrograms");
                Require(records.Count == count, "Incomplete original packed capture MONO/SPS cohort");
                var selectors = new HashSet<int>();
                foreach (var record in records)
                {
                    var keywords = ReadKeywords(record, schema, name);
                    Require(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length
                        && keywords.All(k => k == Stereo || count == 4 && k == Glow),
                        "Incomplete original packed capture MONO/SPS cohort");
                    Require(selectors.Add((keywords.Contains(Stereo) ? 1 : 0) | (keywords.Contains(Glow) ? 2 : 0)),
                        "Incomplete original packed capture MONO/SPS cohort");
                }
                Require(selectors.SetEquals(Enumerable.Range(0, count)), "Incomplete original packed capture MONO/SPS cohort");
            }
            Require(new[] { "progGeometry", "progHull", "progDomain" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0),
                "Unqualified original packed capture stage");
            if (schema.EntrySize == 12)
                Require(Items(Field(pass, "progRayTracing"), "m_SubPrograms").Count == 0, "Unqualified original packed capture stage");
        }

        private static string[] ReadKeywords(AssetTypeValueField record, ShaderSerializationSchema schema, Func<long, string> name)
        {
            Require(SupportsSchema(schema), "Unqualified original packed capture serialization schema");
            if (schema.HasLocalKeywordArrays)
                Require(Items(record, "m_LocalKeywordIndices").Count == 0, "Unqualified original packed capture local keywords");
            return Items(record, schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices")
                .Select(k => name(Number(k))).ToArray();
        }

        internal static ShaderRuntimeRequirement CaptureRequirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalPerObjectPackedCapture", "_GrabTexture",
                "UNFULFILLED original per-object unnamed capture service. SubShader/Pass indices identify the original serialized side effect, not a resource identity or executable pass. Preserve its complete bytes, state and ordering and capture all original prior pixels for EACH object, even if its continuation has no read. Keep the original source-equivalent packed Texture2D, actual sampler/addressing, format, view orientation, camera/object/eye correspondence and full capture/draw lifetime. Preserve actual two-eye scale/offset and all four _GrabTexture_TexelSize words. No half-width, horizontal-packing or eye-order assumption, cross-eye clamp, reciprocal recomputation, array conversion, opaque/pre-transparent copy or once-per-frame deduplication is equivalent. Added rendering remains SPI with eye/layer selection; this is not SPS output or two MONO draws. The documented binding name is not resource identity. No producer, native delivery, generic-provider approval or runtime admission is supplied.", subshader, pass);

        internal static ShaderRuntimeRequirement DrawRequirement(int subshader, int pass, string version)
            => new ShaderRuntimeRequirement("OriginalPackedCaptureDraw", version == "2019.3.15f1" ? "Original2019_3PackedCapture" : Is2018Source(version) ? "Original2018_1PackedCapture" : "OriginalPackedCapture",
                "UNFULFILLED original custom draw and native ownership. Preserve original position, tangent, normal and UV0 streams, matrices, camera/eye correspondence, every authored material/default/renderer override, original texture/sampler identities, pass state, order, target and lifetime. Keep the ten capture samples and displacement/lighting/lookup arithmetic unchanged. Preserve every byte of the native 176-byte $Globals group including unread lanes and padding; never bind over it, guess missing values or rebuild lighting. The custom source is unknown: a shader label or builtin Standard declaration is not lineage or native resource identity. OriginalPerObjectPackedCapture, original BRDF resource and source-group retention remain separate unfulfilled obligations. Reject generic, default, MONO and owned-multipass runtime routes even when a provider flag is set."
                    + (IsVersionSibling(version) || !Is2018Source(version) && version != "2019.3.15f1" ? " UNFULFILLED exact original Unity " + version + " native draw/camera/capture/eye producers and all source-word ownership; equal compiled layouts do not prove native producer equivalence across versions." : ""), subshader, pass);

        internal static ProgramRetargetingPlan Plan(AssetTypeValueField record, int stage, bool stereo, string version, ShaderSerializationSchema schema, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, List<BufferBindingEdit> edits,
            RuntimeBufferPlanCollector runtimeBuffers, List<ShaderRuntimeRequirement> requirements, int subshader, int pass)
        {
            bool vertex = stage == 1;
            bool glow = ReadKeywords(record, schema, name).Contains(Glow);
            Require((vertex || stage == 0) && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 33,
                "Unqualified original packed capture model/tier");
            foreach (string key in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, key).Count == 0, "Unqualified original packed capture loose/structured binding");
            foreach (string field in new[] { "_GrabTexture", "_GrabTexture_TexelSize", "unity_NHxRoughness", "_MainTex_ST" })
                Require(!properties.ContainsKey(field), "Original packed capture native/material ownership mismatch: " + field);
            foreach (string field in glow ? new[] { "_MainTex", "_NormalTex", "_GlowTex" } : new[] { "_MainTex", "_NormalTex" })
                Require(properties.TryGetValue(field, out var property) && Number(property, "m_Type") == 4
                    && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2 && Number(property, "m_Flags") == (field == "_NormalTex" ? 4 : 0),
                    "Unqualified original packed capture material texture: " + field);
            var channels = Field(record, "m_Channels"); var inputs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 255 : 0) && inputs.Count == (vertex ? 4 : 0)
                && inputs.Select((c, i) => Number(c, "source") == new[] { 0, 2, 1, 4 }[i] && Number(c, "target") == new[] { 0, 2, 1, 5 }[i]).All(x => x),
                "Unqualified original packed capture mesh channels");
            var textureNames = glow ? new[] { "_NormalTex", "_GrabTexture", "_MainTex", "unity_NHxRoughness", "_GlowTex" }
                : new[] { "_NormalTex", "_GrabTexture", "_MainTex", "unity_NHxRoughness" };
            var samplerSlots = glow ? new[] { 3, 4, 2, 0, 1 } : new[] { 2, 3, 1, 0 };
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : textureNames.Length), "Unqualified original packed capture resource cohort");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == textureNames[i] && Number(textures[i], "m_Index") == i
                    && Number(textures[i], "m_SamplerIndex") == samplerSlots[i] && Number(textures[i], "m_Dim") == 2
                    && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified original packed capture texture/sampler layout");

            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            var expected = !vertex ? new[] { "$Globals" } : stereo
                ? new[] { "$Globals", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                : new[] { "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" };
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected), "Unqualified original packed capture buffer cohort");
            RequireValid(bindings.Count == groups.Count, "Invalid original packed capture binding count");
            var buffers = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>(); var rows = new List<StereoRowMapping>(); int? stereoSlot = null;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; string semantic = expected[i];
                var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1, "Invalid original packed capture buffer binding");
                Require(Number(bound[0], "m_Index") == i && Items(group, "m_StructParams").Count == 0, "Unqualified original packed capture buffer register/structure");
                int storedSize = (int)Number(group, "m_Size");
                // Keyword serialization does not determine UnityPerDraw padding.
                // The exact two matrices below and the DXBC read masks still
                // cover every used word; preserve the stored bank length.
                int size = semantic == "$Globals" ? 176 : semantic == "UnityPerDraw" ? PerDrawSize(storedSize) : semantic == "UnityPerCamera" ? 144
                    : semantic == "UnityPerFrame" ? 368 : semantic == "UnityStereoGlobals" ? 1088 : 16;
                Require(storedSize == size, "Unqualified original packed capture buffer size");
                var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
                var fields = new List<RuntimeBufferParameter>();
                if (semantic == "$Globals")
                {
                    if (vertex) fields.Add(new RuntimeBufferParameter("_MainTex_ST", 80, 4));
                    else
                    {
                        fields.Add(new RuntimeBufferParameter("_Color", 64, 4));
                        fields.Add(new RuntimeBufferParameter("_Metallic", 100, 1)); fields.Add(new RuntimeBufferParameter("_Smoothness", 104, 1));
                        fields.Add(new RuntimeBufferParameter("_Ambient", 108, 1)); fields.Add(new RuntimeBufferParameter("_LightIntensity", 112, 1));
                        fields.Add(new RuntimeBufferParameter("_LightDir", 128, 4)); fields.Add(new RuntimeBufferParameter("_Scale", 144, 1));
                        fields.Add(new RuntimeBufferParameter("_Power", 148, 1)); fields.Add(new RuntimeBufferParameter("_GrabTexture_TexelSize", 160, 4));
                        foreach (var field in fields.Where(f => f.Semantic != "_GrabTexture_TexelSize"))
                            Require(properties.TryGetValue(field.Semantic, out var property) && Number(property, "m_Type") == (field.Semantic == "_Color" ? 0 : field.Semantic == "_LightDir" ? 1 : field.Semantic == "_LightIntensity" ? 2 : 3),
                                "Unqualified original packed capture authored field: " + field.Semantic);
                        var members = fields.Select(f => new RuntimeNativeBufferMember(f, f.Semantic != "_GrabTexture_TexelSize", f.Semantic == "_GrabTexture_TexelSize"
                            ? "Original capture's complete Float32 four-vector at byte160. Preserve every word and its original native/resource assignment; all xyzw components are consumed by the retained displacement code. No reciprocal inference, dimension clamp, sign/orientation change, array-slice rescaling or default establishes equivalence. Delivery remains unfulfilled." : null)).ToList().AsReadOnly();
                        requirements.Add(new ShaderRuntimeRequirement("OriginalPackedCaptureNativeGlobals", "$Globals", "UNFULFILLED original mixed-group property resolution. Retain all176bytes, native binding, material precedence, declared unread components and padding without replacement.", subshader, pass,
                            nativeBuffer: new RuntimeNativeBufferPlan("$Globals", 176, members)));
                    }
                }
                else if (semantic == "UnityPerDraw")
                { fields.Add(new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4)); fields.Add(new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4)); }
                else if (semantic == "UnityPerCamera") fields.Add(new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3));
                else if (semantic == "UnityPerFrame")
                { fields.Add(new RuntimeBufferParameter("unity_MatrixInvV", 208, 4, matrixRows: 4)); fields.Add(new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4)); }
                else if (semantic == "UnityStereoEyeIndex")
                { fields.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32)); eyes.Add(new BufferScalarLocation(i, 0, 0)); }
                else
                {
                    fields.Add(new RuntimeBufferParameter("unity_StereoMatrixInvV", 256, 4, matrixRows: 4, arrayCount: 2));
                    fields.Add(new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2));
                    fields.Add(new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2));
                    fields.Add(new RuntimeBufferParameter("unity_StereoScaleOffset", 1056, 4, arrayCount: 2));
                    stereoSlot = i;
                    rows.AddRange(new[] { new StereoRowMapping(16, 8, 24), new StereoRowMapping(24, 8, 32), new StereoRowMapping(64, 2, 64), new StereoRowMapping(66, 2, 0) });
                    var alias = new RuntimeBufferPlan(semantic, Alias, 1056, new List<RuntimeBufferParameter> {
                        new RuntimeBufferParameter("unity_StereoScaleOffset", 0, 4, arrayCount: 2),
                        new RuntimeBufferParameter("unity_StereoMatrixInvV", 384, 4, matrixRows: 4, arrayCount: 2),
                        new RuntimeBufferParameter("unity_StereoMatrixVP", 512, 4, matrixRows: 4, arrayCount: 2),
                        new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) }.AsReadOnly(), RuntimeBufferLifetime.Draw);
                    runtimeBuffers.Add(alias);
                    var edit = new BufferBindingEdit { SourceName = semantic, TargetName = Alias, TargetSize = 1056 };
                    foreach (var field in alias.Parameters) edit.ParameterOffsets.Add(field.Semantic, field.ByteOffset);
                    edits.Add(edit);
                    requirements.Add(new ShaderRuntimeRequirement("OriginalPackedCaptureSourceRetention", semantic,
                        "UNFULFILLED retain the COMPLETE original1088-byte UnityStereoGlobals source group, all unrelated values, declared unread components and padding for the entire associated capture/draw lifetime. Independently assemble the draw-lifetime private alias by direct four-byte word copies: scaleOffset source1056 to dest0, two float4s; invV source256 to dest384, two4x4matrices; VP source384 to dest512, two4x4matrices; cameraPos source1024 to dest1024, two float3s at16-byte stride. Preserve matrix storage and every declared word without numerical conversion, inversion, normalization or recomputation. Zero ONLY unlisted destination alias padding; never zero, replace or discard source padding. No invented fourth camera component. Never bind this alias as host UnityStereoViewBuffer or overwrite global UnityStereoGlobals. No source snapshotter, alias assembler, native producer or runtime admission is supplied.", subshader, pass));
                }
                var ordered = vectors.Concat(matrices).ToArray();
                Require(ordered.Length == fields.Count, "Unqualified original packed capture field count");
                var masks = new int[size / 16];
                foreach (var field in fields)
                {
                    var matches = ordered.Where(f => name(Number(f, "m_NameIndex")) == field.Semantic).ToArray();
                    Require(matches.Length == 1, "Unqualified original packed capture field: " + field.Semantic);
                    var actual = matches[0]; bool matrix = matrices.Contains(actual);
                    Require(matrix == (field.MatrixRows != 0) && Number(actual, "m_Index") == field.ByteOffset && Number(actual, "m_Type") == (int)field.NumericType
                        && Number(actual, "m_ArraySize") == field.ArrayCount && Number(actual, matrix ? "m_RowCount" : "m_Dim") == (matrix ? field.MatrixRows : field.ComponentCount),
                        "Unqualified original packed capture field layout: " + field.Semantic);
                    for (int element = 0; element < Math.Max(1, field.ArrayCount); element++)
                    for (int row = 0; row < Math.Max(1, field.MatrixRows); row++)
                        masks[field.ByteOffset / 16 + element * Math.Max(1, field.MatrixRows) + row] |= ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4);
                }
                buffers.Add(new ConstantBufferSlot(i, size / 16, masks));
                if (semantic == "UnityPerCamera" || semantic == "UnityPerFrame")
                {
                    var alias = semantic == "UnityPerCamera" ? LegacyCameraProfiles.Create(size) : LegacyCameraProfiles.PerFrame();
                    runtimeBuffers.Add(alias);
                    edits.Add(new BufferBindingEdit { SourceName = semantic, TargetName = alias.BindingName, TargetSize = size });
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", alias.BindingName, "Exact original MONO camera values only; OriginalPackedCaptureDraw and native capture remain unfulfilled."));
                }
            }
            if (!vertex)
            {
                var native = new RuntimeNativeTexturePlan("unity_NHxRoughness", 2,
                    "UNFULFILLED separately qualified original custom draw's non-material Texture2D at t3/s0. Preserve actual native resource identity, every texel, encoding, sampler and override/lifetime resolution. Compiled lookup consumes R times16; "
                    + (version == "2018.1.6f1" ? "exact2018.1.6f1 BRDF3 declarations are consistent but do not prove custom-source lineage or actual resource identity. "
                        : IsVersionSibling(version) ? "the measured" + version + " binding layout does not prove custom-source lineage or actual resource identity. "
                        : version == "2019.3.15f1" ? "the measured2019.3.15f1 binding layout does not prove custom-source lineage or actual resource identity. "
                        : "recognized serialization and validated source binding layouts do not prove custom-source lineage or actual resource identity. ")
                    + "No generated LUT, names-only lookup, default, reconstructed lighting or provider is supplied. This is NOT the capture service.");
                requirements.Add(new ShaderRuntimeRequirement("OriginalPackedCaptureBrdfResource", native.BindingName, native.RequiredValue, subshader, pass, nativeTexture: native));
                if (glow)
                    requirements.Add(new ShaderRuntimeRequirement("OriginalPackedCaptureGlow", Glow,
                        "UNFULFILLED original authored glow selection and material ownership. Retain all eight original MONO/SPS x _GLOW absent/present records, including identical vertex bytecode, and select the corresponding added compatibility MONO/SPI records without forcing _GLOW. Preserve the original _GlowTex material Texture2D at t4/s1, UV input, sample and RGB/alpha calculations, including sampled green target alpha. Keep every authored default and renderer/material override; the declared name is not a native resource identity. The enabled fragment retains ten original packed capture samples at t1/s4, normal at t0/s3, albedo at t2/s2 and BRDF at t3/s0; the disabled fragment retains its original sampler layout and alpha calculation. Both retain the complete native176-byte $Globals group and the same original capture-coordinate contract. No synthesized texture, glow value, native binding, provider approval or runtime admission is supplied.", subshader, pass));
            }
            return new ProgramRetargetingPlan(stage, buffers, textures.Select(t => new TextureSlot((int)Number(t, "m_Index"), 3)),
                textures.Select(t => (int)Number(t, "m_SamplerIndex")), eyes, stereoSlot, rows, vertex && stereo, stereo);
        }

        private static int PerDrawSize(int storedSize)
        {
            Require(storedSize == 160 || storedSize == 176, "Unqualified original packed capture UnityPerDraw buffer size");
            return storedSize;
        }

        // Called after Core's declaration, resource, model and read proofs. Both
        // selectors use this fixed producer/consumer interface; no label/hash gate.
        internal static void ValidateProgram(int stage, byte[] dxbc, StageConversionReport report)
        {
            bool vertex = stage == 1;
            var expected = vertex ? new[] { "POSITION:0:0:15:15", "TANGENT:0:1:15:15", "NORMAL:0:2:7:7", "TEXCOORD:0:3:15:3", "TEXCOORD:1:4:15:0", "TEXCOORD:2:5:15:0", "TEXCOORD:3:6:15:0", "COLOR:0:7:15:0" }
                : new[] { "SV_POSITION:0:0:15:0", "TEXCOORD:0:1:3:3", "TEXCOORD:1:2:15:11", "TEXCOORD:2:3:15:15", "NORMAL:0:4:7:7", "TEXCOORD:3:5:7:7", "TEXCOORD:4:6:7:7" };
            Require(report.OriginalInputs.All(i => i.ComponentType == 3 && i.SystemValue == (i.Semantic.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
                && report.OriginalInputs.Select(i => i.Semantic.ToUpperInvariant() + ":" + i.SemanticIndex + ":" + i.Register + ":" + i.SignatureMask + ":" + i.ConsumedMask).SequenceEqual(expected)
                && !report.UsesFragmentDiscard && !report.WritesFragmentDepth, "Unqualified original packed capture compiled input interface");
            var outputs = new List<string>();
            for (int chunk = 0; chunk < BitConverter.ToUInt32(dxbc, 28); chunk++)
            {
                int start = checked((int)BitConverter.ToUInt32(dxbc, 32 + chunk * 4));
                if (Encoding.ASCII.GetString(dxbc, start, 4) != "OSGN") continue;
                int data = start + 8, count = checked((int)BitConverter.ToUInt32(dxbc, data));
                for (int i = 0; i < count; i++)
                {
                    int p = data + 8 + i * 24, text = data + checked((int)BitConverter.ToUInt32(dxbc, p)); int end = text;
                    while (dxbc[end] != 0) end++;
                    Require((dxbc[p + 21] & dxbc[p + 20]) == 0 && BitConverter.ToUInt32(dxbc, p + 12) == 3, "Original packed capture output has unwritten/non-float components");
                    outputs.Add(Encoding.ASCII.GetString(dxbc, text, end - text).ToUpperInvariant() + ":" + BitConverter.ToUInt32(dxbc, p + 4) + ":" + BitConverter.ToUInt32(dxbc, p + 8) + ":" + BitConverter.ToUInt32(dxbc, p + 16) + ":" + dxbc[p + 20]);
                }
            }
            Require(outputs.SequenceEqual(vertex ? new[] { "SV_POSITION:0:1:0:15", "TEXCOORD:0:0:1:3", "TEXCOORD:1:0:2:15", "TEXCOORD:2:0:3:15", "NORMAL:0:0:4:7", "TEXCOORD:3:0:5:7", "TEXCOORD:4:0:6:7" } : new[] { "SV_TARGET:0:0:0:15" }),
                "Unqualified original packed capture output/link interface");
        }
    }
}
