using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiAdditiveProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms");
            return vertices.Count == 2 && pixels.Count == 2 && vertices.All(r => Items(r, "m_ConstantBuffers")
                .Any(g => name(Number(g, "m_NameIndex")) == "$Globals" && Number(g, "m_Size") == 80));
        }

        private static bool RequireState(AssetTypeValueField state)
        {
            var blend = Field(state, "rtBlend0");
            bool multiply = Field(Field(blend, "srcBlend"), "val").AsFloat == 1;
            foreach (var value in new[] { Tuple.Create("srcBlend", multiply ? 1 : 5), Tuple.Create("destBlend", multiply ? 10 : 1),
                Tuple.Create("srcBlendAlpha", multiply ? 1 : 5), Tuple.Create("destBlendAlpha", multiply ? 10 : 1),
                Tuple.Create("blendOp", 0), Tuple.Create("blendOpAlpha", 0), Tuple.Create("colMask", 14) }) StateValue(blend, value.Item1, value.Item2);
            for (int i = 1; i < 8; i++)
                foreach (var value in new[] { Tuple.Create("srcBlend", 1), Tuple.Create("destBlend", 0), Tuple.Create("srcBlendAlpha", 1),
                    Tuple.Create("destBlendAlpha", 0), Tuple.Create("blendOp", 0), Tuple.Create("blendOpAlpha", 0), Tuple.Create("colMask", 15) })
                    StateValue(Field(state, "rtBlend" + i), value.Item1, value.Item2);
            foreach (var value in new[] { Tuple.Create("zClip", 1), Tuple.Create("zTest", 4), Tuple.Create("zWrite", 0), Tuple.Create("culling", 0),
                Tuple.Create("offsetFactor", 0), Tuple.Create("offsetUnits", 0), Tuple.Create("alphaToMask", 0),
                Tuple.Create("stencilReadMask", 255), Tuple.Create("stencilWriteMask", 255), Tuple.Create("stencilRef", 0) }) StateValue(state, value.Item1, value.Item2);
            foreach (string stencil in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (var value in new[] { Tuple.Create("pass", 0), Tuple.Create("fail", 0), Tuple.Create("zFail", 0), Tuple.Create("comp", 8) })
                    StateValue(Field(state, stencil), value.Item1, value.Item2);
            Require(!Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Text(state, "m_Name") == ""
                && Number(state, "m_LOD") == 0, "Unqualified additive original pass routing");
            var tags = Items(Field(state, "m_Tags"), "tags");
            Require(tags.Count == 4 && tags.Select(p => Text(p, "first") + "=" + Text(p, "second"))
                .SequenceEqual(new[] { "IGNOREPROJECTOR=true", "PreviewType=Plane", "QUEUE=Transparent", "RenderType=Transparent" }),
                "Unqualified additive original transparent tags");
            return multiply;
        }

        private static void StateValue(AssetTypeValueField parent, string field, int value)
        {
            var state = Field(parent, field);
            Require(Field(state, "val").AsFloat == value && Text(state, "name") == "<noninit>", "Unqualified additive original pass state: " + field);
        }

        internal const string SoftKeyword = "SOFTPARTICLES_ON", Depth = "_CameraDepthTexture";
        internal static bool Soft(AssetTypeValueField record) => Items(record, "m_GlobalKeywordIndices").Count == 1;

        internal static bool RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] pixels, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, IReadOnlyList<byte[]> originalPrograms)
        {
            Require((version == "2019.3.2f1" || version == "2019.3.15f1") && vertices.Length == 2 && pixels.Length == 2
                && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool && originalPrograms.Count == 4,
                "Unqualified original MONO additive owner");
            foreach (var records in new[] { vertices, pixels })
                for (int i = 0; i < records.Length; i++)
                {
                    var record = records[i];
                    Require(Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(i == 0 ? new string[0] : new[] { SoftKeyword })
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (records == vertices ? 15 : 17) && Number(record, "m_ShaderRequirements") == 1,
                        "Unqualified original MONO additive selectors/model/tier");
                }
            Require(Text(pass, "m_Name") == "" && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Items(Field(pass, "m_Tags"), "tags").Count == 0, "Unqualified additive original executable pass names/tags");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Unexpected additive executable stage");
            bool multiply = RequireState(Field(pass, "m_State"));
            Require(version != "2019.3.15f1" || !multiply, "Unqualified additive-multiply source version");
            bool vertexAlphaCoverage = multiply && properties.Keys.SequenceEqual(new[] { "_MainTex", "_InvFade" });
            Require(vertexAlphaCoverage || properties.Keys.SequenceEqual(new[] { "_TintColor", "_MainTex", "_InvFade" }),
                "Original particle program requires its complete ordered material property cohort");
            foreach (var property in properties.Values) Require(Items(property, "m_Attributes").Count == 0, "Unexpected additive material attributes");
            foreach (string native in new[] { "_ProjectionParams", "_ZBufferParams", Depth, "unity_ObjectToWorld", "unity_MatrixV", "unity_MatrixVP", "_MainTex_ST" })
                Require(!properties.ContainsKey(native), "Additive native/generated field cannot be material-owned: " + native);
            foreach (var field in new[] { Tuple.Create("_TintColor", 0), Tuple.Create("_MainTex", 4), Tuple.Create("_InvFade", 3) }
                .Where(field => !vertexAlphaCoverage || field.Item1 != "_TintColor"))
                Require(properties.TryGetValue(field.Item1, out var p) && Number(p, "m_Type") == field.Item2 && Number(p, "m_Flags") == 0,
                    "Unqualified additive material property: " + field.Item1);
            Require(Number(Field(properties["_MainTex"], "m_DefTexture"), "m_TexDim") == 2, "Additive material requires its original Texture2D");
            foreach (var record in vertices) Buffers(record, true, name);
            foreach (var record in pixels) Buffers(record, false, name, vertexAlphaCoverage);
            for (int i = 0; i < 2; i++)
            {
                Require(Number(vertices[i], "m_BlobIndex") == i && Number(pixels[i], "m_BlobIndex") == i + 2,
                    "Unqualified additive original program slot/alias graph");
                var pixel = PixelPlan(pixels[i], name, vertexAlphaCoverage);
                var sourcePixel = new ProgramRetargetingPlan(0, pixel.Buffers, pixel.Textures, pixel.Samplers,
                    new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
                var validation = D3D11MonoToSpiRetargeter.ValidateAdditiveSource(UnityProgram.Parse(originalPrograms[i]).Dxbc,
                    UnityProgram.Parse(originalPrograms[i + 2]).Dxbc, VertexPlan(vertices[i], name), sourcePixel, multiply, vertexAlphaCoverage);
                RequireProgram(validation.RejectionKind, string.Join("; ", validation.Diagnostics));
            }
            return vertexAlphaCoverage;
        }

        private static IReadOnlyList<ConstantBufferSlot> Buffers(AssetTypeValueField record, bool vertex, Func<long, string> name,
            bool vertexAlphaCoverage = false)
        {
            bool soft = Soft(record);
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported additive loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            string[] names = vertex ? soft ? new[] { "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" }
                : new[] { "$Globals", "UnityPerDraw", "UnityPerFrame" } : soft ? new[] { "$Globals", "UnityPerCamera" }
                : vertexAlphaCoverage ? System.Array.Empty<string>() : new[] { "$Globals" };
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(names), "Unqualified additive native/material groups");
            RequireValid(bindings.Count == groups.Count && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == groups.Count,
                "Invalid additive buffer binding count");
            var slots = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var group = groups[slot]; string semantic = names[slot];
                var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1, "Missing additive group binding");
                Require(Number(bound[0], "m_Index") == slot && Items(group, "m_StructParams").Count == 0, "Unqualified additive group slot/structure");
                int size = semantic == "$Globals" ? 80 : semantic == "UnityPerCamera" ? 144 : semantic == "UnityPerDraw" ? 176 : 368;
                Require(Number(group, "m_Size") == size, "Unqualified additive group size");
                var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
                var fields = new List<Tuple<string, int, int>>(); bool matrix = semantic == "UnityPerDraw" || semantic == "UnityPerFrame";
                if (semantic == "$Globals")
                {
                    if (vertex) fields.Add(Tuple.Create("_MainTex_ST", 48, 4));
                    else
                    {
                        if (!vertexAlphaCoverage) fields.Add(Tuple.Create("_TintColor", 32, 4));
                        if (soft) fields.Add(Tuple.Create("_InvFade", 64, 1));
                    }
                }
                else if (semantic == "UnityPerCamera") fields.Add(Tuple.Create(vertex ? "_ProjectionParams" : "_ZBufferParams", vertex ? 80 : 112, 4));
                else if (semantic == "UnityPerDraw") fields.Add(Tuple.Create("unity_ObjectToWorld", 0, 4));
                else { if (soft) fields.Add(Tuple.Create("unity_MatrixV", 144, 4)); fields.Add(Tuple.Create("unity_MatrixVP", 272, 4)); }
                var actual = matrix ? matrices : vectors;
                Require((matrix ? vectors.Count : matrices.Count) == 0 && actual.Count == fields.Count, "Unqualified additive field cohort");
                var masks = new int[size / 16];
                for (int i = 0; i < fields.Count; i++)
                {
                    var f = fields[i]; var p = actual[i];
                    Require(name(Number(p, "m_NameIndex")) == f.Item1 && Number(p, "m_Index") == f.Item2 && Number(p, "m_Type") == 0
                        && Number(p, "m_ArraySize") == 0 && Number(p, matrix ? "m_RowCount" : "m_Dim") == f.Item3,
                        "Unqualified additive Float32 field layout: " + f.Item1);
                    for (int row = 0; row < (matrix ? 4 : 1); row++)
                        masks[f.Item2 / 16 + row] = f.Item1 == "unity_MatrixV" ? 4 : f.Item1 == "_ProjectionParams" ? 1
                            : f.Item1 == "_ZBufferParams" ? 12 : (1 << f.Item3) - 1;
                }
                slots.Add(new ConstantBufferSlot(slot, size / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 25 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 3, 4 }[i] && Number(p, "target") == new[] { 0, 3, 5 }[i]).All(v => v),
                "Unqualified additive original mesh-channel metadata");
            var textures = Items(record, "m_TextureParams");
            var textureNames = vertex ? new string[0] : soft ? new[] { Depth, "_MainTex" } : new[] { "_MainTex" };
            Require(textures.Count == textureNames.Length, "Unqualified additive resource cohort");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == textureNames[i] && Number(textures[i], "m_Index") == i
                    && Number(textures[i], "m_SamplerIndex") == (soft && i == 0 ? 1 : 0) && Number(textures[i], "m_Dim") == 2
                    && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified additive texture/sampler layout");
            return slots;
        }

        internal static MonoToSpiAdditiveVertexPlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
            => new MonoToSpiAdditiveVertexPlan(Buffers(record, true, name), Soft(record));
        internal static ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name, bool vertexAlphaCoverage)
            => new ProgramRetargetingPlan(0, Buffers(record, false, name, vertexAlphaCoverage), Soft(record)
                ? new[] { new TextureSlot(0, 3, true), new TextureSlot(1, 3) } : new[] { new TextureSlot(0, 3) },
                Soft(record) ? new[] { 0, 1 } : new[] { 0 }, new BufferScalarLocation[0], null, new StereoRowMapping[0]);

        internal static void RewriteVertexMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var frame = Items(record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "UnityPerFrame");
            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(frame, "m_NameIndex"));
            foreach (var matrix in Items(frame, "m_MatrixParams"))
            {
                bool view = name(Number(matrix, "m_NameIndex")) == "unity_MatrixV";
                SetNumber(Field(matrix, "m_NameIndex"), index(view ? "unity_StereoMatrixV" : "unity_StereoMatrixVP"));
                SetNumber(Field(matrix, "m_Index"), view ? 256 : 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
            }
            SetNumber(Field(frame, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(frame, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), Number(frame, "m_NameIndex"));
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements(string version, bool vertexAlphaCoverage)
        {
            if (vertexAlphaCoverage)
                yield return new ShaderRuntimeRequirement("MonoToSpiPremultipliedParticleBindings", "OriginalPremultipliedParticleDraw",
                    "UNFULFILLED original " + version + " premultiplied particle draw. Preserve the authored RGB-only One/OneMinusSrcAlpha state, vertex color and UVs, _MainTex, and vertex-alpha coverage arithmetic. No fragment tint bank is read. Retain both original feature pairs, with the same native object, material, paired V/VP, camera, ordering and lifetime requirements. Soft particles additionally require actual frame-matched two-eye depth. Conversion does not supply resource ownership or admit runtime drawing.", 0, 0);
            else yield return new ShaderRuntimeRequirement("MonoToSpiAdditiveBindings", "OriginalAdditiveDraw",
                "UNFULFILLED original " + version + " static additive source draw/material/native values. Preserve paired global []/[SOFTPARTICLES_ON], local[], SM4 tier3 req1 selectors and false object/procedural capability flags. VS original material cb0/80 retains MainTex_ST at48, including unread words/padding. Plain Draw176 atcb1 and Frame368 atcb2; soft Draw176 atcb2 and Frame368 atcb3. Original ObjectToWorld at0 stays untouched. Only frame VP at272 and soft V at144 move to native1056 unity_StereoMatrixVP[2] at512 and unity_StereoMatrixV[2] at256, each64-byte eye stride. Preserve all original PS arithmetic, TintColor at32, soft InvFade at64 in original material80, original MainTex2D plain t0/s0 or soft t1/s0, vertex color/UV streams, every source material/default/native precedence, Additive versus AdditiveMultiply blend equations, color mask14, depth/stencil/culling and transparent ordering. No native matrices/materials/producer, reconstructed host draw, selection/layer service or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiAdditiveCamera", "OriginalSoftParticleCamera",
                "UNFULFILLED original soft-selector UnityPerCamera/144 values/lifetime. VS cb1 ProjectionParams Float32vec4 at80 consumes x; PS cb1 ZBufferParams Float32vec4 at112 consumes zw. Preserve each entire original144-byte group and all unread components/padding; exclude authored/renderer native overrides. The same consumed camera scalars must be source-equivalent for both eyes, the same source frame/projection/depth convention and resource; otherwise reject drawing. Do not zero, infer, replace or reconstruct native values. Metadata name/size does not prove native delivery.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiAdditiveDepth", Depth,
                "UNFULFILLED original soft depth t0/s1 producer and same-eye delivery. Added SPI changes only original2D depth sample to Texture2DArray (metadata5/D3D8) and same-eye slice0/1, preserving sampler and sampled Float32 value. Match the original normalized screenxy/clipw domain, orientation, viewport/extent, current V/VP and camera projection sign, ZBuffer depth convention, draw ordering/lifetime and render layer. Preserve original projected screen/view-depth producer, divide, sample, linearization, saturated InvFade, vertex color/tint/texture and " + (vertexAlphaCoverage ? "complete premultiplied particle arithmetic" : "complete Additive or AdditiveMultiply arithmetic") + ". Ordinary MainTex remains2D t1/s0. No packed atlas, default texture, invented copy/resource/camera values, depth producer/scheduler, provider approval or runtime admission is supplied.", 0, 0);
        }
    }
}
