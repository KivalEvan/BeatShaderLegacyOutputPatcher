using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiStaticParticleProfile
    {
        private sealed class FieldSpec
        {
            internal readonly string Name;
            internal readonly int Offset, Width;
            internal readonly bool Matrix;
            internal FieldSpec(string name, int offset, int width, bool matrix = false)
            { Name = name; Offset = offset; Width = width; Matrix = matrix; }
        }
        private sealed class GroupSpec
        {
            internal readonly string Name;
            internal readonly int Bytes;
            internal readonly FieldSpec[] Fields;
            internal readonly int[] Masks;
            internal GroupSpec(string name, int bytes, FieldSpec[] fields, int[] masks)
            { Name = name; Bytes = bytes; Fields = fields; Masks = masks; }
        }
        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            if (version != "2019.3.2f1") return false;
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            return subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1
                && Items(Field(form, "m_PropInfo"), "m_Props").Select(p => Text(p, "m_Name")).SequenceEqual(PropertyNames);
        }
        internal static void RequireOwner(AssetTypeValueField tree, string version)
        {
            Require(version == "2019.3.2f1" && LegacyUnlitRule.EntrySize(tree) == 12 && Field(tree, "m_ShaderIsBaked").AsBool
                && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L }) && ShaderSerializationSchema.NonModifiableTextures(tree).Count == 0,
                "Unqualified static particle original source/backend");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Number(subs[0], "m_LOD") == 0 && Items(subs[0], "m_Passes").Count == 1
                && Items(form, "m_Dependencies").Count == 0 && Text(form, "m_FallbackName") == "" && Items(tree, "m_Dependencies").Count == 0,
                "Static particle complete original owner/dependencies differ");
            RequireTags(Field(subs[0], "m_Tags"), Tags);
            var props = Items(Field(form, "m_PropInfo"), "m_Props"); ShaderMaterialProperties.Read(props, version);
            Require(props.Count == PropertyNames.Length, "Static particle complete original property count differs");
            for (int i = 0; i < props.Count; i++) Require(Text(props[i], "m_Name") == PropertyNames[i] && Number(props[i], "m_Type") == PropertyTypes[i]
                && Number(props[i], "m_Flags") == 0 && Items(props[i], "m_Attributes").Select(a => a.AsString).SequenceEqual(PropertyAttributes[i])
                && Number(Field(props[i], "m_DefTexture"), "m_TexDim") == (PropertyTypes[i] == 4 ? 2 : 1),
                "Static particle original property differs: " + PropertyNames[i]);
            var pass = Items(subs[0], "m_Passes")[0];
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool && Text(pass, "m_UseName") == "" && Text(pass, "m_Name") == ""
                && Text(pass, "m_TextureName") == "", "Static particle original executable pass/capabilities differ");
            RequireTags(Field(pass, "m_Tags"), new string[0]); var state = Field(pass, "m_State");
            Require(Text(state, "m_Name") == "" && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool
                && Number(state, "m_LOD") == 0 && Number(state, "fogMode") == -1, "Static particle original executable state differs");
            RequireTags(Field(state, "m_Tags"), Tags);
        }
        private static void RequireTags(AssetTypeValueField tags, string[] expected)
            => Require(Items(tags, "tags").SelectMany(t => new[] { Text(t, "first"), Text(t, "second") }).SequenceEqual(expected),
                "Static particle original ordered tags differ");

        internal static MonoToSpiStaticParticlePlan Plan(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            Require(Number(Field(record, "m_Channels"), "m_SourceMap") == (vertex ? 25 : 0)
                && Items(Field(record, "m_Channels"), "m_Channels").Select(c => Number(c, "source") + ":" + Number(c, "target"))
                    .SequenceEqual(vertex ? new[] { "0:0", "4:5", "3:3" } : new string[0]), "Static particle original channel metadata differs");
            foreach (string kind in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, kind).Count == 0, "Static particle loose/structured binding differs: " + kind);
            var expected = Groups(vertex); var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == expected.Length && bindings.Count == expected.Length, "Static particle complete buffer count differs");
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; var e = expected[i];
                Require(name(Number(group, "m_NameIndex")) == e.Name && Number(group, "m_Size") == e.Bytes
                    && Items(group, "m_StructParams").Count == 0 && Number(bindings[i], "m_NameIndex") == Number(group, "m_NameIndex")
                    && Number(bindings[i], "m_Index") == i, "Static particle complete original buffer order/slot differs");
                foreach (bool matrix in new[] { false, true })
                {
                    var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams"); var specs = e.Fields.Where(f => f.Matrix == matrix).ToArray();
                    Require(fields.Count == specs.Length, "Static particle complete original field count differs");
                    for (int n = 0; n < fields.Count; n++) Require(name(Number(fields[n], "m_NameIndex")) == specs[n].Name
                        && Number(fields[n], "m_Index") == specs[n].Offset && Number(fields[n], "m_Type") == 0 && Number(fields[n], "m_ArraySize") == 0
                        && Number(fields[n], matrix ? "m_RowCount" : "m_Dim") == specs[n].Width,
                        "Static particle complete original Float32 field differs: " + specs[n].Name);
                }
            }
            var textures = Items(record, "m_TextureParams"); var textureNames = vertex ? new string[0] : new[] { "_DistTex", "_MainTex", "_Mask" };
            Require(textures.Count == textureNames.Length, "Static particle original resource count differs");
            for (int i = 0; i < textures.Count; i++) Require(name(Number(textures[i], "m_NameIndex")) == textureNames[i]
                && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == new[] { 1, 0, 2 }[i]
                && Number(textures[i], "m_Dim") == 2 && !Field(textures[i], "m_MultiSampled").AsBool, "Static particle original ordinary2D resource differs");
            return new MonoToSpiStaticParticlePlan(vertex ? 1 : 0, expected.Select((g, i) => new ConstantBufferSlot(i, g.Bytes / 16, g.Masks)));
        }

        internal static BufferBindingEdit VertexEdit()
        {
            var edit = new BufferBindingEdit { SourceName = "UnityPerFrame", TargetName = "UnityStereoViewBuffer", TargetSize = 1056 };
            edit.ParameterNames.Add("unity_MatrixVP", "unity_StereoMatrixVP"); edit.ParameterOffsets.Add("unity_MatrixVP", 512); edit.ParameterArraySizes.Add("unity_MatrixVP", 2);
            return edit;
        }
        internal static void RewriteVertexMetadata(AssetTypeValueField record, Func<string, long> index)
        {
            var frame = Items(record, "m_ConstantBuffers")[2]; var binding = Items(record, "m_ConstantBufferBindings")[2];
            SetNumber(Field(frame, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(frame, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), Number(frame, "m_NameIndex"));
            var vp = Items(frame, "m_MatrixParams").Single(); SetNumber(Field(vp, "m_NameIndex"), index("unity_StereoMatrixVP"));
            SetNumber(Field(vp, "m_Index"), 512); SetNumber(Field(vp, "m_ArraySize"), 2);
        }
        internal static RuntimeBufferPlan StereoBuffer()
            => new RuntimeBufferPlan("UnityPerFrame", "UnityStereoViewBuffer", 1056,
                new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 512, 4, 4, 2) });
        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("StaticParticleOriginalDraw", "UnityStereoViewBuffer",
                "UNFULFILLED exact original2019.3.2f1 static particle draw/material/selector/state and transparent ordering. Retain both original programs/records, all properties/defaults/ranges/flags, native groups/resources and mesh inputs. Added variants are viewer SPI, with same-eye VP[2]512 at VS cb2/1056 and64-byte matrix stride. Preserve original object matrix, HSV/color/alpha, packed UV/offset/lifetime and fragment distortion/texture/mask/brightness/glow arithmetic. Supply source-equivalent per-eye VP, object/material/draw words and instance parity with matched eye carrier/rasterizer layer and OPTIONS3; no particle service, instance expansion, replacement math or generic MonoToSpi descriptor admission is provided.", 0, 0);
            foreach (bool vertex in new[] { true, false }) foreach (var group in Groups(vertex))
            {
                var members = group.Fields.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name, f.Offset, f.Width,
                    matrixRows: f.Matrix ? 4 : 0), group.Name == "$Globals" && !f.Name.EndsWith("_ST", StringComparison.Ordinal),
                    group.Name == "$Globals" && !f.Name.EndsWith("_ST", StringComparison.Ordinal) ? null
                        : "UNFULFILLED original native or generated material field words, precedence, producer/update and draw lifetime")).ToArray();
                yield return new ShaderRuntimeRequirement("StaticParticleOriginalBuffer", group.Name,
                    "UNFULFILLED complete original native/material group, slots/layout, all numeric words/unread components/padding and material/renderer override precedence. Preserve original time y from complete Camera144, material transforms/color/HSV/UV/lifetime and native object/VP words. No time/camera/default/texture-transform reconstruction, replacement group, provider or runtime admission is supplied.", 0, 0,
                    nativeBuffer: new RuntimeNativeBufferPlan(group.Name, group.Bytes, members));
            }
        }

        private static readonly string[] Tags = { "IGNOREPROJECTOR", "true", "PreviewType", "Plane", "QUEUE", "Transparent", "RenderType", "Transparent" };
        private static readonly string[] PropertyNames = { "_Color", "_CustomColors", "_Brightness", "_Glow", "_Hshift", "_InvertShift", "_lfOffset", "_MainTex", "_Mask", "_DistTex", "_DistSpeed", "_DistIntensity" };
        private static readonly int[] PropertyTypes = { 0, 2, 2, 3, 3, 2, 2, 4, 4, 4, 1, 3 };
        private static readonly string[][] PropertyAttributes = { new string[0], new[] { "MaterialToggle" }, new string[0], new string[0], new string[0],
            new[] { "Toggle(_INVERTSHIFT_ON)" }, new string[0], new string[0], new string[0], new[] { "Header(UV Distortion)" }, new string[0], new string[0] };
        private static GroupSpec[] Groups(bool vertex)
        {
            if (vertex) return new[] {
                new GroupSpec("$Globals", 128, new[] { new FieldSpec("_Color", 96, 4), new FieldSpec("_Hshift", 120, 1), new FieldSpec("_lfOffset", 124, 1) }, new[] { 0, 0, 0, 0, 0, 0, 7, 12 }),
                new GroupSpec("UnityPerDraw", 176, new[] { new FieldSpec("unity_ObjectToWorld", 0, 4, true) }, new[] { 15, 15, 15, 15, 0, 0, 0, 0, 0, 0, 0 }),
                new GroupSpec("UnityPerFrame", 368, new[] { new FieldSpec("unity_MatrixVP", 272, 4, true) }, new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 15, 15, 15, 15, 0, 0 }),
            };
            return new[] {
                new GroupSpec("$Globals", 128, new[] { new FieldSpec("_MainTex_ST", 32, 4), new FieldSpec("_DistTex_ST", 48, 4), new FieldSpec("_Mask_ST", 64, 4),
                    new FieldSpec("_DistIntensity", 80, 1), new FieldSpec("_DistSpeed", 84, 2), new FieldSpec("_Brightness", 112, 1), new FieldSpec("_Glow", 116, 1) }, new[] { 0, 0, 15, 15, 15, 7, 0, 3 }),
                new GroupSpec("UnityPerCamera", 144, new[] { new FieldSpec("_Time", 0, 4) }, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }),
            };
        }
    }
}
