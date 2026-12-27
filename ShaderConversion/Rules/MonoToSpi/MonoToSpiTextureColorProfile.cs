using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiTextureColorProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            return vertices.Count == 1 && fragments.Count == 1 && Items(vertices[0], "m_ConstantBuffers")
                .Any(g => name(Number(g, "m_NameIndex")) == "$Globals" && Number(g, "m_Size") == 64
                    && Items(g, "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == "_MainTex_ST"));
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            IReadOnlyList<byte[]> originalPrograms)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 1 && fragments.Length == 1 && originalPrograms.Count == 2
                && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Unqualified original MONO texture/color owner");
            Require(Text(pass, "m_Name") == "" && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Items(Field(pass, "m_Tags"), "tags").Count == 0, "Unqualified texture/color pass names/tags");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Unexpected texture/color executable stage");
            foreach (var record in vertices.Concat(fragments))
                Require(Items(record, "m_GlobalKeywordIndices").Count == 0 && Items(record, "m_LocalKeywordIndices").Count == 0
                    && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 33
                    && Number(record, "m_GpuProgramType") == (record == vertices[0] ? 15 : 17), "Unqualified texture/color selector/model/tier");
            Require(Number(vertices[0], "m_BlobIndex") == 0 && Number(fragments[0], "m_BlobIndex") == 1,
                "Unqualified texture/color original program slots/aliases");
            Require(properties.Count == 3 && properties.Keys.SequenceEqual(new[] { "_MainTex", "_Color", "_CustomColors" }),
                "Texture/color requires its complete ordered original material properties");
            foreach (var p in new[] { Tuple.Create("_MainTex", 4), Tuple.Create("_Color", 0), Tuple.Create("_CustomColors", 2) })
                Require(Number(properties[p.Item1], "m_Type") == p.Item2 && Number(properties[p.Item1], "m_Flags") == 0
                    && Items(properties[p.Item1], "m_Attributes").Select(a => a.AsString).SequenceEqual(p.Item1 == "_CustomColors"
                        ? new[] { "MaterialToggle" } : new string[0]), "Unqualified texture/color material property: " + p.Item1);
            Require(Number(Field(properties["_MainTex"], "m_DefTexture"), "m_TexDim") == 2,
                "Texture/color requires the original authored Texture2D");
            RequireState(Field(pass, "m_State"));
            var plan = VertexPlan(vertices[0], name); PixelPlan(fragments[0], name);
            var proof = D3D11MonoToSpiRetargeter.ValidateTextureColorSource(UnityProgram.Parse(originalPrograms[0]).Dxbc,
                UnityProgram.Parse(originalPrograms[1]).Dxbc, plan);
            RequireProgram(proof.RejectionKind, string.Join("; ", proof.Diagnostics));
        }

        private static void StateValue(AssetTypeValueField parent, string field, int value)
        {
            var state = Field(parent, field);
            Require(Field(state, "val").AsFloat == value && Text(state, "name") == "<noninit>",
                "Unqualified texture/color original pass state: " + field);
        }

        private static void RequireState(AssetTypeValueField state)
        {
            for (int i = 0; i < 8; i++)
                foreach (var value in new[] { Tuple.Create("srcBlend", i == 0 ? 5 : 1), Tuple.Create("destBlend", i == 0 ? 10 : 0),
                    Tuple.Create("srcBlendAlpha", i == 0 ? 5 : 1), Tuple.Create("destBlendAlpha", i == 0 ? 10 : 0),
                    Tuple.Create("blendOp", 0), Tuple.Create("blendOpAlpha", 0), Tuple.Create("colMask", 15) })
                    StateValue(Field(state, "rtBlend" + i), value.Item1, value.Item2);
            foreach (var value in new[] { Tuple.Create("zClip", 1), Tuple.Create("zTest", 4), Tuple.Create("zWrite", 0), Tuple.Create("culling", 0),
                Tuple.Create("offsetFactor", 0), Tuple.Create("offsetUnits", 0), Tuple.Create("alphaToMask", 0),
                Tuple.Create("stencilReadMask", 255), Tuple.Create("stencilWriteMask", 255), Tuple.Create("stencilRef", 0) })
                StateValue(state, value.Item1, value.Item2);
            foreach (string stencil in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (var value in new[] { Tuple.Create("pass", 0), Tuple.Create("fail", 0), Tuple.Create("zFail", 0), Tuple.Create("comp", 8) })
                    StateValue(Field(state, stencil), value.Item1, value.Item2);
            Require(!Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Text(state, "m_Name") == ""
                && Number(state, "m_LOD") == 100 && Number(state, "fogMode") == -1, "Unqualified texture/color pass routing");
            Require(Items(Field(state, "m_Tags"), "tags").Select(p => Text(p, "first") + "=" + Text(p, "second"))
                .SequenceEqual(new[] { "PreviewType=Plane", "QUEUE=Transparent", "RenderType=Transparent" }),
                "Unqualified texture/color transparent tags");
        }

        private static IReadOnlyList<ConstantBufferSlot> Buffers(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            foreach (string key in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, key).Count == 0, "Unsupported texture/color loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            var semantics = vertex ? new[] { "$Globals", "UnityPerDraw", "UnityPerFrame" } : new[] { "$Globals" };
            int[] sizes = vertex ? new[] { 64, 176, 368 } : new[] { 64 };
            Require(groups.Count == semantics.Length && bindings.Count == groups.Count
                && groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(semantics)
                && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == groups.Count,
                "Unqualified texture/color original groups/bindings");
            var buffers = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var group = groups[slot]; var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                bool matrix = slot != 0; var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
                string fieldName = slot == 0 ? vertex ? "_MainTex_ST" : "_Color" : slot == 1 ? "unity_ObjectToWorld" : "unity_MatrixVP";
                int offset = slot == 0 ? vertex ? 32 : 48 : slot == 1 ? 0 : 272;
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == slot && Number(group, "m_Size") == sizes[slot]
                    && Items(group, "m_StructParams").Count == 0 && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0
                    && fields.Count == 1, "Unqualified texture/color field cohort");
                var f = fields[0];
                Require(name(Number(f, "m_NameIndex")) == fieldName && Number(f, "m_Index") == offset && Number(f, "m_Type") == 0
                    && Number(f, "m_ArraySize") == 0 && Number(f, matrix ? "m_RowCount" : "m_Dim") == 4,
                    "Unqualified texture/color original Float32 field: " + fieldName);
                var masks = new int[sizes[slot] / 16];
                for (int r = 0; r < (matrix ? 4 : 1); r++) masks[offset / 16 + r] = 15;
                buffers.Add(new ConstantBufferSlot(slot, sizes[slot] / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 25 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 4, 3 }[i] && Number(p, "target") == new[] { 0, 5, 3 }[i]).All(v => v),
                "Unqualified texture/color original mesh channels");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 1), "Unqualified texture/color resource count");
            if (!vertex) Require(name(Number(textures[0], "m_NameIndex")) == "_MainTex" && Number(textures[0], "m_Index") == 0
                && Number(textures[0], "m_SamplerIndex") == 0 && Number(textures[0], "m_Dim") == 2
                && !Field(textures[0], "m_MultiSampled").AsBool, "Unqualified texture/color original texture/sampler");
            return buffers;
        }

        internal static MonoToSpiTextureColorPlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
            => new MonoToSpiTextureColorPlan(Buffers(record, true, name));
        internal static ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name)
            => new ProgramRetargetingPlan(0, Buffers(record, false, name), new[] { new TextureSlot(0, 3) }, new[] { 0 },
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);

        internal static void RewriteVertexMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var frame = Items(record, "m_ConstantBuffers").Single(g => name(Number(g, "m_NameIndex")) == "UnityPerFrame");
            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(frame, "m_NameIndex"));
            var matrix = Items(frame, "m_MatrixParams").Single();
            SetNumber(Field(matrix, "m_NameIndex"), index("unity_StereoMatrixVP")); SetNumber(Field(matrix, "m_Index"), 512);
            SetNumber(Field(matrix, "m_ArraySize"), 2); SetNumber(Field(frame, "m_NameIndex"), index("UnityStereoViewBuffer"));
            SetNumber(Field(frame, "m_Size"), 1056); SetNumber(Field(binding, "m_NameIndex"), Number(frame, "m_NameIndex"));
        }

        internal static ShaderRuntimeRequirement Requirement(string version) => new ShaderRuntimeRequirement("MonoToSpiTextureColorBindings",
            "OriginalTextureColorDraw", "UNFULFILLED original " + version + " static texture/color source draw/frame/material values and lifetime. "
            + "Preserve empty global/local selectors, false instancing/procedural capability flags, all authored MainTex2D/Color/CustomColors properties, "
            + "MainTex_ST at32 in original VS material64, PS Color at48 in original material64 and ordinary MainTex t0/s0. Preserve entire Draw176 atcb1, "
            + "ObjectToWorld at0 and every unread word/component/padding/native/material precedence; preserve POSITION.xyz, UV.xy and even unused fragment "
            + "vertex color outputs, exact texture/color math and transparent SrcAlpha/OneMinusSrcAlpha state/scheduling. Only original VP at272 in Frame368 "
            + "cb2 moves to native1056 unity_StereoMatrixVP[2] at512, with64-byte eye stride. Original source matrix/frame producer, same-eye paired selection, "
            + "layer/draw delivery and original frame association remain required. No reconstructed host values, defaults, source draw producer, provider or runtime admission is supplied.", 0, 0);
    }
}
