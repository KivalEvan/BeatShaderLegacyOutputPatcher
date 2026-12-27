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
    // Independent from the eight/four surface feature cohort. Eligibility follows
    // original selectors and binding layout, never a shader label or bytecode hash.
    internal static class MonoToSpiLitGlowProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            return vertices.Count == 1 && Items(Field(pass, "progFragment"), "m_SubPrograms").Count == 1
                && Items(vertices[0], "m_ConstantBuffers").Any(b => name(Number(b, "m_NameIndex")) == "UnityPerCamera")
                && Items(vertices[0], "m_ConstantBuffers").Any(b => Items(b, "m_MatrixParams")
                    .Any(p => name(Number(p, "m_NameIndex")) == "unity_WorldToObject"));
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 1 && fragments.Length == 1
                && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool,
                "Unqualified original Lit Glow owner cohort");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            Require(tags.Count == 1 && Text(tags[0], "first") == "RenderType" && Text(tags[0], "second") == "Opaque"
                && !Field(Field(pass, "m_State"), "lighting").AsBool,
                "Lit Glow requires its original untagged opaque pass routing");
            foreach (var r in vertices.Concat(fragments))
                Require(Items(r, "m_GlobalKeywordIndices").Count == 0 && Items(r, "m_LocalKeywordIndices").Count == 0
                    && Number(r, "m_ShaderHardwareTier") == 3 && Number(r, "m_GpuProgramType") == (r == vertices[0] ? 15 : 17)
                    && Number(r, "m_ShaderRequirements") == 33, "Unqualified Lit Glow selectors/model/tier/requirements");
            Require(properties.Count == 6, "Lit Glow requires its complete original material property cohort");
            foreach (var field in new[] { Tuple.Create("_Color", 0), Tuple.Create("_CustomColors", 2), Tuple.Create("_MainTex", 4),
                Tuple.Create("_Glow", 3), Tuple.Create("_Ambient", 3), Tuple.Create("_LightDir", 1) })
                Require(properties.TryGetValue(field.Item1, out var p) && Number(p, "m_Type") == field.Item2 && Number(p, "m_Flags") == 0,
                    "Unqualified Lit Glow material property: " + field.Item1);
            Require(Number(Field(properties["_MainTex"], "m_DefTexture"), "m_TexDim") == 2, "Lit Glow material requires Texture2D");
            VertexPlan(vertices[0], name);
            var fragment = fragments[0];
            var channels = Field(fragment, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 0 && Items(channels, "m_Channels").Count == 0,
                "Unqualified Lit Glow fragment channel metadata");
            var groups = Items(fragment, "m_ConstantBuffers"); var bindings = Items(fragment, "m_ConstantBufferBindings");
            Require(groups.Count == 1 && name(Number(groups[0], "m_NameIndex")) == "$Globals" && Number(groups[0], "m_Size") == 96
                && bindings.Count == 1 && Number(bindings[0], "m_NameIndex") == Number(groups[0], "m_NameIndex")
                && Number(bindings[0], "m_Index") == 0, "Unqualified Lit Glow fragment material group");
            RequireFields(groups[0], false, name, new[] { Tuple.Create("_Color", 32, 4), Tuple.Create("_Glow", 48, 1),
                Tuple.Create("_Ambient", 52, 1), Tuple.Create("_LightDir", 64, 4), Tuple.Create("_MainTex_ST", 80, 4) });
            var textures = Items(fragment, "m_TextureParams");
            Require(textures.Count == 1 && name(Number(textures[0], "m_NameIndex")) == "_MainTex"
                && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0,
                "Unqualified Lit Glow original material texture/sampler");
        }

        internal static MonoToSpiLitGlowVertexPlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_TextureParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported Lit Glow vertex loose/resource binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" })
                && bindings.Count == 3 && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == 3,
                "Unqualified Lit Glow source groups/bindings");
            int[] sizes = { 144, 176, 368 };
            var slots = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < 3; slot++)
            {
                var group = groups[slot]; var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == slot && Number(group, "m_Size") == sizes[slot],
                    "Unqualified Lit Glow source group layout");
                RequireFields(group, slot != 0, name, slot == 0 ? new[] { Tuple.Create("_WorldSpaceCameraPos", 64, 3) }
                    : slot == 1 ? new[] { Tuple.Create("unity_ObjectToWorld", 0, 4), Tuple.Create("unity_WorldToObject", 64, 4) }
                    : new[] { Tuple.Create("unity_MatrixVP", 272, 4) });
                var masks = Enumerable.Range(0, sizes[slot] / 16).Select(r => slot == 0 ? (r == 4 ? 7 : 0)
                    : slot == 1 ? (r < 4 ? 15 : r < 7 ? 7 : 0) : r >= 17 && r <= 20 ? 15 : 0);
                slots.Add(new ConstantBufferSlot(slot, sizes[slot] / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 19 && pairs.Count == 3
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 4, 1 }[i] && Number(p, "target") == new[] { 0, 5, 1 }[i]).All(v => v),
                "Unqualified Lit Glow mesh channel metadata");
            return new MonoToSpiLitGlowVertexPlan(slots);
        }

        private static void RequireFields(AssetTypeValueField group, bool matrix, Func<long, string> name, Tuple<string, int, int>[] fields)
        {
            var actual = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0 && actual.Count == fields.Length, "Unqualified Lit Glow field cohort");
            for (int i = 0; i < fields.Length; i++)
            {
                var f = fields[i]; var p = actual[i];
                Require(name(Number(p, "m_NameIndex")) == f.Item1 && Number(p, "m_Index") == f.Item2
                    && Number(p, "m_Type") == 0 && Number(p, "m_ArraySize") == 0 && Number(p, matrix ? "m_RowCount" : "m_Dim") == f.Item3,
                    "Unqualified Lit Glow Float32 field: " + f.Item1);
            }
        }

        internal static void AddCameraMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var source = Items(record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "UnityPerCamera");
            var camera = Items(source, "m_VectorParams")[0].Clone();
            SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos"));
            SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
            var target = Items(record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "UnityStereoViewBuffer");
            var vectors = Items(target, "m_VectorParams").ToList(); vectors.Add(camera);
            ReplaceArray(Array(Field(target, "m_VectorParams")), vectors);
        }

        // Source metadata/envelope agreement has already been checked. Add the
        // camera field to the rewritten frame group without reserializing other spans.
        internal static byte[] AddCameraBinding(byte[] original)
        {
            int cursor = 0;
            int Integer() { int n = BitConverter.ToInt32(original, cursor); cursor += 4; return n; }
            string Name() { int n = Integer(); string s = Encoding.UTF8.GetString(original, cursor, n); cursor = (cursor + n + 3) & ~3; return s; }
            Integer(); int channels = Integer(); cursor += channels * 8; int groups = Integer();
            for (int i = 0; i < groups; i++)
            {
                string group = Name(); Integer(); int countAt = cursor; int fields = Integer();
                for (int f = 0; f < fields; f++) { Name(); cursor += 24; }
                int insertion = cursor;
                RequireValid(Integer() == 0, "Unexpected Lit Glow envelope structures");
                if (group != "UnityStereoViewBuffer") continue;
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    writer.Write(original, 0, countAt); writer.Write(fields + 1);
                    writer.Write(original, countAt + 4, insertion - countAt - 4);
                    var bytes = Encoding.UTF8.GetBytes("unity_StereoWorldSpaceCameraPos"); writer.Write(bytes.Length); writer.Write(bytes);
                    while ((stream.Position & 3) != 0) writer.Write((byte)0);
                    foreach (int value in new[] { 0, 1, 3, 0, 2, 1024 }) writer.Write(value);
                    writer.Write(original, insertion, original.Length - insertion); return stream.ToArray();
                }
            }
            throw new ShaderValidationException("Missing rewritten Lit Glow stereo group");
        }

        internal static ShaderRuntimeRequirement Requirement() => new ShaderRuntimeRequirement("MonoToSpiLitGlowBindings", "UnityStereoViewBuffer",
            "UNFULFILLED original2019.3.2f1 native values, paired-eye selection and delivery. Preserve cb0 UnityPerCamera/144 including original camera xyz at64, unread words and padding, and cb1 UnityPerDraw/176 with ObjectToWorld Float32x4x4 at0 and WorldToObject at64. Only original vertex camera.xyz reads move to cb2 UnityStereoViewBuffer/1056 StereoWorldSpaceCameraPos[2] at1024 with16-byte eye stride; original VP at272 moves to StereoMatrixVP[2] at512 with64-byte eye stride in the same cb2. Camera and VP must match the same eye and layer. Keep every original world-position, camera-direction TEXCOORD2, normal DP3/RSQ and pixel calculation, including unconsumed outputs/properties, source native ownership/lifetime and all pass state. PS $Globals/96 and original MainTex t0/s0 stay unchanged. No inverse/transpose reconstruction, camera derivation, dead-output pruning, material substitution, value producer, native binding service or runtime admission is supplied. Prove paired instance parity and OPTIONS3 vertex layer delivery on the pinned target before drawing.", 0, 0);
    }
}
