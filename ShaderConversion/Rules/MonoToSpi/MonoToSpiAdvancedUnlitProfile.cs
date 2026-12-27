using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiAdvancedUnlitProfile
    {
        private static readonly string[] PropertyNames = { "shader_is_using_thry_editor", "m_start_ShaderOptions", "_ThryEnumPreview", "m_end_ShaderOptions", "m_start_MainSettings", "_Color", "_CustomColors", "_BigTexturePreview", "_Glow1", "m_end_MainSettings", "m_start_Gradients", "_Gradient", "_ColorGradient1", "_GradientPreview1", "_GradientRotate1", "_GradientSpeed1", "_GradientSize1", "m_end_Gradients", "m_start_Fresnel", "_Fresnel", "_FresnelBias", "_FresnelPower", "_FresnelScale", "m_end_Fresnel", "_texcoord", "__dirty" };
        private static readonly int[] PropertyTypes = { 2, 2, 2, 2, 2, 0, 2, 4, 3, 2, 2, 2, 2, 4, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 4, 2 }, PropertyFlags = { 1, 1, 0, 1, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 1, 1 };
        private static readonly string[][] PropertyAttributes = { new string[] {  }, new string[] {  }, new string[] { "ThryWideEnum(Off, 0, Front, 1, Back, 2)" }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] { "Toggle(_CUSTOMCOLORS_ON)" }, new string[] { "BigTexture" }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] { "Toggle(_GRADIENT_ON)" }, new string[] { "Toggle(_COLORGRADIENT1_ON)" }, new string[] { "Gradient" }, new string[] { "Toggle" }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] { "Toggle(_FRESNEL_ON)" }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  }, new string[] {  } };

        internal sealed class Selector
        {
            internal Selector(int index, string[] global, bool gradient) { ProgramIndex = index; Global = global; Gradient = gradient; }
            internal int ProgramIndex; internal string[] Global; internal bool Gradient;
            internal string[] Local => Gradient ? new[] { "_GRADIENT_ON" } : new string[0];
        }
        private sealed class FieldSpec
        {
            internal FieldSpec(string name, int offset, int dimension, int array) { Name = name; Offset = offset; Dimension = dimension; Array = array; }
            internal string Name; internal int Offset, Dimension, Array;
        }
        private sealed class GroupSpec
        {
            internal GroupSpec(string name, int bytes, FieldSpec[] vectors, FieldSpec[] matrices)
            { Name = name; Bytes = bytes; Vectors = vectors; Matrices = matrices; }
            internal string Name; internal int Bytes; internal FieldSpec[] Vectors, Matrices;
        }

        internal static bool IsCandidate(AssetTypeValueField tree)
        {
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            return subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2
                && Items(Field(form, "m_PropInfo"), "m_Props").Select(p => Text(p, "m_Name")).SequenceEqual(PropertyNames);
        }

        internal static void RequireOwner(AssetTypeValueField tree, string version)
        {
            Require(version == "2019.3.2f1" && LegacyUnlitRule.EntrySize(tree) == 12
                && Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L })
                && Items(tree, "m_Dependencies").Count == 0 && ShaderSerializationSchema.NonModifiableTextures(tree).Count == 0,
                "Unqualified advanced unlit original source/backend/dependencies");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2 && Number(subs[0], "m_LOD") == 0
                && Items(form, "m_Dependencies").Count == 0 && Text(form, "m_FallbackName") == "",
                "Advanced unlit requires its complete original two-pass owner");
            RequireTags(Field(subs[0], "m_Tags"), new[] { "IsEmissive", "true", "QUEUE", "Geometry+2000", "RenderType", "Opaque" });
            var properties = Items(Field(form, "m_PropInfo"), "m_Props"); ShaderMaterialProperties.Read(properties, version);
            Require(properties.Count == PropertyNames.Length, "Unqualified advanced unlit complete material cohort");
            for (int i = 0; i < properties.Count; i++) Require(Text(properties[i], "m_Name") == PropertyNames[i]
                && Number(properties[i], "m_Type") == PropertyTypes[i] && Number(properties[i], "m_Flags") == PropertyFlags[i]
                && Items(properties[i], "m_Attributes").Select(a => a.AsString).SequenceEqual(PropertyAttributes[i])
                && Number(Field(properties[i], "m_DefTexture"), "m_TexDim") == (PropertyTypes[i] == 4 ? 2 : 1),
                "Unqualified advanced unlit original property: " + PropertyNames[i]);
            for (int i = 0; i < 2; i++) RequirePass(Items(subs[0], "m_Passes")[i], i);
        }

        private static void RequireTags(AssetTypeValueField tags, string[] expected)
            => Require(Items(tags, "tags").SelectMany(t => new[] { Text(t, "first"), Text(t, "second") }).SequenceEqual(expected),
                "Unqualified advanced unlit ordered tags");

        private static void Value(AssetTypeValueField field, float value, string name = "<noninit>")
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == name, "Unqualified advanced unlit state: " + field.FieldName);

        private static void RequirePass(AssetTypeValueField pass, int index)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_Name") == ""
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool == (index == 0) && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified advanced unlit pass/capability flags");
            RequireTags(Field(pass, "m_Tags"), new string[0]); var state = Field(pass, "m_State");
            Require(Text(state, "m_Name") == "FORWARD" && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool
                && Number(state, "m_LOD") == 0 && Number(state, "fogMode") == -1, "Unqualified advanced unlit original state selection");
            RequireTags(Field(state, "m_Tags"), new[] { "IsEmissive", "true", "LIGHTMODE", index == 0 ? "FORWARDBASE" : "FORWARDADD",
                "QUEUE", "Geometry+2000", "RenderType", "Opaque" });
            Value(Field(state, "zClip"), 1); Value(Field(state, "zTest"), 4); Value(Field(state, "zWrite"), index == 0 ? 1 : 0);
            Value(Field(state, "culling"), 0, "_ThryEnumPreview");
            foreach (string field in new[] { "offsetFactor", "offsetUnits", "alphaToMask" }) Value(Field(state, field), 0);
            for (int i = 0; i < 8; i++)
            {
                var blend = Field(state, "rtBlend" + i);
                Value(Field(blend, "srcBlend"), 1); Value(Field(blend, "srcBlendAlpha"), 1);
                Value(Field(blend, "destBlend"), index == 1 && i == 0 ? 1 : 0); Value(Field(blend, "destBlendAlpha"), index == 1 && i == 0 ? 1 : 0);
                Value(Field(blend, "blendOp"), 0); Value(Field(blend, "blendOpAlpha"), 0); Value(Field(blend, "colMask"), 15);
            }
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (string operation in new[] { "pass", "fail", "zFail", "comp" }) Value(Field(Field(state, face), operation), operation == "comp" ? 8 : 0);
            Value(Field(state, "stencilReadMask"), 255); Value(Field(state, "stencilWriteMask"), 255); Value(Field(state, "stencilRef"), 0);
            foreach (string field in new[] { "fogStart", "fogEnd", "fogDensity" }) Value(Field(state, field), 0, "unity_Fog" + field.Substring(3));
            var fog = Field(state, "fogColor"); Require(Text(fog, "name") == "unity_FogColor", "Unqualified advanced unlit fog binding");
            foreach (string component in new[] { "x", "y", "z", "w" }) Value(Field(fog, component), 0);
        }

        internal static Selector[] Selectors(int pass, bool vertex)
        {
            if (pass == 0 && vertex == true) return new[] { new Selector(0, new string[] { "DIRECTIONAL" }, false), new Selector(1, new string[] { "DIRECTIONAL", "LIGHTPROBE_SH" }, true), new Selector(2, new string[] { "DIRECTIONAL", "LIGHTPROBE_SH" }, false), new Selector(3, new string[] { "DIRECTIONAL", "VERTEXLIGHT_ON" }, true), new Selector(4, new string[] { "DIRECTIONAL", "VERTEXLIGHT_ON" }, false), new Selector(5, new string[] { "DIRECTIONAL", "LIGHTPROBE_SH", "VERTEXLIGHT_ON" }, true), new Selector(6, new string[] { "DIRECTIONAL", "LIGHTPROBE_SH", "VERTEXLIGHT_ON" }, false), new Selector(7, new string[] { "DIRECTIONAL" }, true) };
            if (pass == 0 && vertex == false) return new[] { new Selector(8, new string[] { "DIRECTIONAL" }, false), new Selector(9, new string[] { "DIRECTIONAL", "LIGHTPROBE_SH" }, true), new Selector(10, new string[] { "DIRECTIONAL", "LIGHTPROBE_SH" }, false), new Selector(11, new string[] { "DIRECTIONAL" }, true) };
            if (pass == 1 && vertex == true) return new[] { new Selector(12, new string[] { "POINT" }, false), new Selector(13, new string[] { "DIRECTIONAL" }, true), new Selector(14, new string[] { "DIRECTIONAL" }, false), new Selector(15, new string[] { "SPOT" }, true), new Selector(16, new string[] { "SPOT" }, false), new Selector(17, new string[] { "POINT_COOKIE" }, true), new Selector(18, new string[] { "POINT_COOKIE" }, false), new Selector(19, new string[] { "DIRECTIONAL_COOKIE" }, true), new Selector(20, new string[] { "DIRECTIONAL_COOKIE" }, false), new Selector(21, new string[] { "POINT" }, true) };
            if (pass == 1 && vertex == false) return new[] { new Selector(22, new string[] { "POINT" }, false), new Selector(23, new string[] { "DIRECTIONAL" }, true), new Selector(24, new string[] { "DIRECTIONAL" }, false), new Selector(25, new string[] { "SPOT" }, true), new Selector(26, new string[] { "SPOT" }, false), new Selector(27, new string[] { "POINT_COOKIE" }, true), new Selector(28, new string[] { "POINT_COOKIE" }, false), new Selector(29, new string[] { "DIRECTIONAL_COOKIE" }, true), new Selector(30, new string[] { "DIRECTIONAL_COOKIE" }, false), new Selector(31, new string[] { "POINT" }, true) };
            throw new UnsupportedShaderException("Unqualified advanced unlit stage/pass");
        }

        private static int Kind(MonoToSpiAdvancedUnlitPlan p)
            => p.Pass == 0 ? p.Stage == 1 ? p.LightProbe ? p.VertexLights ? 5 : 1 : p.VertexLights ? 3 : 0 : p.Gradient ? 9 : 8
                : p.Stage == 1 ? p.Light == "DIRECTIONAL" ? 13 : p.Light == "SPOT" ? 15 : p.Light == "DIRECTIONAL_COOKIE" ? 19 : 12
                    : p.Light == "DIRECTIONAL" ? 23 : p.Light == "SPOT" ? 25 : p.Light == "DIRECTIONAL_COOKIE" ? 29 : 22;

        internal static MonoToSpiAdvancedUnlitPlan Plan(AssetTypeValueField record, int pass, bool vertex, Selector selector, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unqualified advanced unlit loose/structured inputs");
            bool probe = selector.Global.Contains("LIGHTPROBE_SH"), lights = selector.Global.Contains("VERTEXLIGHT_ON");
            string light = selector.Global[0]; bool matrix = pass == 1 && light != "DIRECTIONAL", lighting = vertex && (probe || lights);
            int globals = matrix ? 13 : 9; int draw = lighting ? 2 : 1;
            int[] rows = vertex ? lighting ? new[] { globals, 48, 11, 23 } : new[] { globals, 11, 23 } : new[] { globals, 9 };
            var buffers = rows.Select((count, slot) => new ConstantBufferSlot(slot, count, Enumerable.Range(0, count).Select(row =>
            {
                if (!vertex) return slot == 1 ? row == 0 ? 2 : row == 4 ? 7 : 0 : row == (matrix ? 10 : 6) ? 15
                    : row == (matrix ? 11 : 7) ? 7 : pass == 0 && !selector.Gradient && row == 5 ? 7 : 0;
                if (slot == 0) return row == globals - 1 ? 15 : matrix && row >= 4 && row <= 7 ? light == "SPOT" ? 15
                    : light == "DIRECTIONAL_COOKIE" ? 3 : 7 : 0;
                if (lighting && slot == 1) return probe && row >= 39 && row <= 44 ? 15 : probe && row == 45 ? 7
                    : lights && row >= 3 && row <= 6 ? 15 : lights && row >= 7 && row <= 10 ? 7 : 0;
                return slot == draw ? row < 4 ? 15 : row < 7 ? 7 : 0 : row >= 17 && row <= 20 ? 15 : 0;
            }))).ToArray();
            var plan = new MonoToSpiAdvancedUnlitPlan(vertex ? 1 : 0, pass, light, probe, lights, selector.Gradient, buffers);
            var expected = Groups(Kind(plan)); var actual = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(actual.Count == expected.Length && bindings.Count == expected.Length, "Unqualified advanced unlit complete native groups");
            for (int i = 0; i < expected.Length; i++)
            {
                var group = actual[i]; var spec = expected[i];
                Require(name(Number(group, "m_NameIndex")) == spec.Name && Number(group, "m_Size") == spec.Bytes
                    && Number(bindings[i], "m_NameIndex") == Number(group, "m_NameIndex") && Number(bindings[i], "m_Index") == i
                    && Items(group, "m_StructParams").Count == 0, "Unqualified advanced unlit ordered native binding: " + spec.Name);
                Fields(group, spec.Vectors, false, name); Fields(group, spec.Matrices, true, name);
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 255 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 1, 4 }[i] && Number(p, "target") == new[] { 0, 1, 5 }[i]).All(b => b),
                "Unqualified advanced unlit preserved mesh channels");
            var textures = Items(record, "m_TextureParams"); Require(textures.Count == (vertex ? 0 : 2), "Unqualified advanced unlit original resource count");
            for (int i = 0; i < textures.Count; i++) Require(name(Number(textures[i], "m_NameIndex")) == new[] { "_BigTexturePreview", "_GradientPreview1" }[i]
                && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == i && Number(textures[i], "m_Dim") == 2
                && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified advanced unlit authored Texture2D/sampler");
            return plan;
        }

        private static void Fields(AssetTypeValueField group, FieldSpec[] expected, bool matrices, Func<long, string> name)
        {
            var fields = Items(group, matrices ? "m_MatrixParams" : "m_VectorParams"); Require(fields.Count == expected.Length, "Unqualified advanced unlit field count");
            for (int i = 0; i < fields.Count; i++) Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Name
                && Number(fields[i], "m_Index") == expected[i].Offset && Number(fields[i], "m_Type") == 0
                && Number(fields[i], "m_ArraySize") == expected[i].Array && Number(fields[i], matrices ? "m_RowCount" : "m_Dim") == expected[i].Dimension,
                "Unqualified advanced unlit Float32 field: " + expected[i].Name);
        }

        internal static void RewriteVertexMetadata(AssetTypeValueField record, MonoToSpiAdvancedUnlitPlan plan, Func<string, long> index)
        {
            var frame = Items(record, "m_ConstantBuffers")[plan.FrameSlot]; var binding = Items(record, "m_ConstantBufferBindings")[plan.FrameSlot];
            SetNumber(Field(frame, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(frame, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), Number(frame, "m_NameIndex")); var matrix = Items(frame, "m_MatrixParams").Single();
            SetNumber(Field(matrix, "m_NameIndex"), index("unity_StereoMatrixVP")); SetNumber(Field(matrix, "m_Index"), 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
        }

        internal static void AddCameraMetadata(AssetTypeValueField record, Func<string, long> index)
        {
            var group = Items(record, "m_ConstantBuffers")[1].Clone(); var camera = Items(group, "m_VectorParams")[1];
            SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos")); SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
            ReplaceArray(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { camera });
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
            var binding = Items(record, "m_ConstantBufferBindings")[1].Clone(); SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), 2);
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), Items(record, "m_ConstantBuffers").Concat(new[] { group }).ToList());
            ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), Items(record, "m_ConstantBufferBindings").Concat(new[] { binding }).ToList());
        }

        internal static byte[] AddCameraBinding(byte[] original, MonoToSpiAdvancedUnlitPlan plan)
        {
            Require(plan.Stage == 0, "Advanced unlit camera binding requires original fragment plan");
            int cursor = 0; var groups = Groups(Kind(plan));
            int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated advanced unlit binding"); int n = BitConverter.ToInt32(original, cursor); cursor += 4; return n; }
            string Name()
            {
                int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid advanced unlit binding string"); string name;
                try { name = new UTF8Encoding(false, true).GetString(original, cursor, count); }
                catch (DecoderFallbackException) { throw new ShaderValidationException("Invalid advanced unlit binding UTF-8"); }
                long end = ((long)cursor + count + 3) & ~3L; RequireValid(end <= original.Length, "Truncated advanced unlit binding padding"); cursor = (int)end; return name;
            }
            RequireValid(Integer() == 0 && Integer() == 0, "Unexpected advanced unlit fragment channels"); int groupAt = cursor;
            RequireValid(Integer() == 3, "Unexpected advanced unlit envelope group count");
            RequireValid(Name() == "" && Integer() == 0 && Integer() == 0 && Integer() == 0, "Unexpected advanced unlit empty envelope group");
            foreach (var group in groups)
            {
                RequireValid(Name() == group.Name && Integer() == group.Bytes && Integer() == group.Vectors.Length, "Unexpected advanced unlit envelope group");
                foreach (var field in group.Vectors) RequireValid(Name() == field.Name && Enumerable.Range(0, 6).Select(_ => Integer()).SequenceEqual(
                    new[] { 0, 1, field.Dimension, 0, field.Array, field.Offset }), "Unexpected advanced unlit envelope vector");
                RequireValid(Integer() == 0, "Unexpected advanced unlit envelope structures");
            }
            int bindingAt = cursor; RequireValid(Integer() == 4, "Unexpected advanced unlit envelope binding count");
            for (int i = 0; i < 2; i++) RequireValid(Name() == new[] { "_BigTexturePreview", "_GradientPreview1" }[i]
                && Integer() == 0 && Integer() == i && Integer() == i && Integer() == 4, "Unexpected advanced unlit envelope Texture2D binding");
            for (int i = 0; i < 2; i++) RequireValid(Name() == groups[i].Name && Integer() == 1 && Integer() == i && Integer() == 0,
                "Unexpected advanced unlit envelope constant-buffer binding");
            RequireValid(cursor == original.Length, "Unexpected advanced unlit trailing bindings");
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Text(string value) { byte[] bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupAt); writer.Write(4); writer.Write(original, groupAt + 4, bindingAt - groupAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1056); writer.Write(1); Text("unity_StereoWorldSpaceCameraPos");
                foreach (int word in new[] { 0, 1, 3, 0, 2, 1024 }) writer.Write(word);
                writer.Write(0); writer.Write(5); writer.Write(original, bindingAt + 4, original.Length - bindingAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(2); writer.Write(0); return stream.ToArray();
            }
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            for (int pass = 0; pass < 2; pass++)
            {
                yield return new ShaderRuntimeRequirement("AdvancedUnlitOriginalSelection", pass == 0 ? "FORWARDBASE" : "FORWARDADD",
                    "UNFULFILLED exact original2019.3.2f1 two-pass static selection, capability and ordered material/render state. Preserve32 original envelopes/records and every authored property, alias, native keyword domain and empty dependency/fallback. Base has true instancing capability, Add false, both procedural false; actual retained programs contain no instance input/selector. Project only VS VERTEXLIGHT_ON for Base links, preserve all SH/light/local-gradient selectors and add SPI+compatibility without a feature cross-product. Preserve source culling property _ThryEnumPreview, opaque Base and additive/depth-write-off Add scheduling. No executable object-instancing support, scheduler, provider or runtime admission is supplied.", 0, pass);
                yield return new ShaderRuntimeRequirement("AdvancedUnlitPairedEyeDraw", "UnityStereoViewBuffer",
                    "UNFULFILLED original full Draw176 ObjectToWorld0/WorldToObject64 and original Frame368 VP272 with source POSITION.w, normal, UV and all output math. Added VS nativeStereo1056 VP[2]512 has64-byte eye stride at original frame slot2/3. Added PS nativeStereo1056 CameraPos[2]1024 at slot2 has16-byte eye stride; only original camera.xyz operands change. PS is not material-only and added fragment DXBC is changed. Preserve full source Camera144 Time0/CameraPos64, Time.y clock/frame/pause/scale/lifetime, all native words/padding, and true same-eye VP/camera/varying/rasterizer-layer/instance parity/OPTIONS3 delivery. No reconstructed matrices/camera/time/defaults, native delivery or admission is supplied.", 0, pass);
            }
            foreach (int kind in new[] { 0, 1, 3, 5, 8, 9, 12, 13, 15, 19, 22, 23, 25, 29 })
                foreach (var group in Groups(kind))
                {
                    bool material = group.Name == "$Globals";
                    var fields = group.Vectors.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name, f.Offset, f.Dimension,
                        arrayCount: f.Array), material, material ? null : "UNFULFILLED exact original native producer and full buffer words/lifetime"))
                        .Concat(group.Matrices.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name, f.Offset, f.Dimension,
                            matrixRows: f.Dimension, arrayCount: f.Array), false, "UNFULFILLED original draw/light matrix producer; no replacement values")));
                    yield return new ShaderRuntimeRequirement("AdvancedUnlitOriginalBuffer", group.Name,
                        "UNFULFILLED complete original source native/material ownership and precedence, including unread words/lanes/padding. Preserve SH/four-light/eight-color values in UnityLighting768 and native WorldToLight64 in mixed Globals208 with authored texcoord_ST192, even where their outputs are not consumed. All shader arithmetic and ordinary samples remain unchanged except eye addressing; no native light-cookie/attenuation resource is inferred from selectors. Preserve native/material/renderer overrides, original authored textures, UV, gradient comparisons/MOVC/AND, Fresnel and original zero Add RGB/alpha math. No producer, reconstruction, defaults, runtime service or admission is supplied.", 0, kind < 12 ? 0 : 1,
                        nativeBuffer: new RuntimeNativeBufferPlan(group.Name, group.Bytes, fields.ToArray()));
                }
        }

        private static GroupSpec[] Groups(int kind)
        {
            switch (kind)
            {
                case 0: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_texcoord_ST", 128, 4, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 1: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_texcoord_ST", 128, 4, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityLighting", 768, new FieldSpec[] { new FieldSpec("unity_SHAr", 624, 4, 0), new FieldSpec("unity_SHAg", 640, 4, 0), new FieldSpec("unity_SHAb", 656, 4, 0), new FieldSpec("unity_SHBr", 672, 4, 0), new FieldSpec("unity_SHBg", 688, 4, 0), new FieldSpec("unity_SHBb", 704, 4, 0), new FieldSpec("unity_SHC", 720, 4, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 3: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_texcoord_ST", 128, 4, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityLighting", 768, new FieldSpec[] { new FieldSpec("unity_4LightPosX0", 48, 4, 0), new FieldSpec("unity_4LightPosY0", 64, 4, 0), new FieldSpec("unity_4LightPosZ0", 80, 4, 0), new FieldSpec("unity_4LightAtten0", 96, 4, 0), new FieldSpec("unity_LightColor", 112, 4, 8) }, new FieldSpec[] {  }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 5: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_texcoord_ST", 128, 4, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityLighting", 768, new FieldSpec[] { new FieldSpec("unity_4LightPosX0", 48, 4, 0), new FieldSpec("unity_4LightPosY0", 64, 4, 0), new FieldSpec("unity_4LightPosZ0", 80, 4, 0), new FieldSpec("unity_4LightAtten0", 96, 4, 0), new FieldSpec("unity_LightColor", 112, 4, 8), new FieldSpec("unity_SHAr", 624, 4, 0), new FieldSpec("unity_SHAg", 640, 4, 0), new FieldSpec("unity_SHAb", 656, 4, 0), new FieldSpec("unity_SHBr", 672, 4, 0), new FieldSpec("unity_SHBg", 688, 4, 0), new FieldSpec("unity_SHBb", 704, 4, 0), new FieldSpec("unity_SHC", 720, 4, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 8: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_Color", 80, 4, 0), new FieldSpec("_GradientSpeed1", 96, 1, 0), new FieldSpec("_GradientRotate1", 100, 1, 0), new FieldSpec("_GradientSize1", 104, 1, 0), new FieldSpec("_FresnelBias", 108, 1, 0), new FieldSpec("_FresnelScale", 112, 1, 0), new FieldSpec("_FresnelPower", 116, 1, 0), new FieldSpec("_Glow1", 120, 1, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_Time", 0, 4, 0), new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }) };
                case 9: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_GradientSpeed1", 96, 1, 0), new FieldSpec("_GradientRotate1", 100, 1, 0), new FieldSpec("_GradientSize1", 104, 1, 0), new FieldSpec("_FresnelBias", 108, 1, 0), new FieldSpec("_FresnelScale", 112, 1, 0), new FieldSpec("_FresnelPower", 116, 1, 0), new FieldSpec("_Glow1", 120, 1, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_Time", 0, 4, 0), new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }) };
                case 12: return new[] { new GroupSpec("$Globals", 208, new FieldSpec[] { new FieldSpec("_texcoord_ST", 192, 4, 0) }, new FieldSpec[] { new FieldSpec("unity_WorldToLight", 64, 4, 0) }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 13: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_texcoord_ST", 128, 4, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 15: return new[] { new GroupSpec("$Globals", 208, new FieldSpec[] { new FieldSpec("_texcoord_ST", 192, 4, 0) }, new FieldSpec[] { new FieldSpec("unity_WorldToLight", 64, 4, 0) }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 19: return new[] { new GroupSpec("$Globals", 208, new FieldSpec[] { new FieldSpec("_texcoord_ST", 192, 4, 0) }, new FieldSpec[] { new FieldSpec("unity_WorldToLight", 64, 4, 0) }), new GroupSpec("UnityPerDraw", 176, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_ObjectToWorld", 0, 4, 0), new FieldSpec("unity_WorldToObject", 64, 4, 0) }), new GroupSpec("UnityPerFrame", 368, new FieldSpec[] {  }, new FieldSpec[] { new FieldSpec("unity_MatrixVP", 272, 4, 0) }) };
                case 22: return new[] { new GroupSpec("$Globals", 208, new FieldSpec[] { new FieldSpec("_GradientSpeed1", 160, 1, 0), new FieldSpec("_GradientRotate1", 164, 1, 0), new FieldSpec("_GradientSize1", 168, 1, 0), new FieldSpec("_FresnelBias", 172, 1, 0), new FieldSpec("_FresnelScale", 176, 1, 0), new FieldSpec("_FresnelPower", 180, 1, 0), new FieldSpec("_Glow1", 184, 1, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_Time", 0, 4, 0), new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }) };
                case 23: return new[] { new GroupSpec("$Globals", 144, new FieldSpec[] { new FieldSpec("_GradientSpeed1", 96, 1, 0), new FieldSpec("_GradientRotate1", 100, 1, 0), new FieldSpec("_GradientSize1", 104, 1, 0), new FieldSpec("_FresnelBias", 108, 1, 0), new FieldSpec("_FresnelScale", 112, 1, 0), new FieldSpec("_FresnelPower", 116, 1, 0), new FieldSpec("_Glow1", 120, 1, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_Time", 0, 4, 0), new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }) };
                case 25: return new[] { new GroupSpec("$Globals", 208, new FieldSpec[] { new FieldSpec("_GradientSpeed1", 160, 1, 0), new FieldSpec("_GradientRotate1", 164, 1, 0), new FieldSpec("_GradientSize1", 168, 1, 0), new FieldSpec("_FresnelBias", 172, 1, 0), new FieldSpec("_FresnelScale", 176, 1, 0), new FieldSpec("_FresnelPower", 180, 1, 0), new FieldSpec("_Glow1", 184, 1, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_Time", 0, 4, 0), new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }) };
                case 29: return new[] { new GroupSpec("$Globals", 208, new FieldSpec[] { new FieldSpec("_GradientSpeed1", 160, 1, 0), new FieldSpec("_GradientRotate1", 164, 1, 0), new FieldSpec("_GradientSize1", 168, 1, 0), new FieldSpec("_FresnelBias", 172, 1, 0), new FieldSpec("_FresnelScale", 176, 1, 0), new FieldSpec("_FresnelPower", 180, 1, 0), new FieldSpec("_Glow1", 184, 1, 0) }, new FieldSpec[] {  }), new GroupSpec("UnityPerCamera", 144, new FieldSpec[] { new FieldSpec("_Time", 0, 4, 0), new FieldSpec("_WorldSpaceCameraPos", 64, 3, 0) }, new FieldSpec[] {  }) };
                default: throw new UnsupportedShaderException("Unqualified advanced unlit source layout");
            }
        }
    }
}
