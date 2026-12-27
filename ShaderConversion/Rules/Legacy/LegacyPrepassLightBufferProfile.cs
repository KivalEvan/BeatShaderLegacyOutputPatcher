using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The original prepass buffer contains encoded accumulated lighting. An
    // eye-indexed view requires the retained ComputeScreenPos producer and its
    // matching projected consumer, not a same-sized native screen texture.
    internal sealed class LegacyPrepassLightBufferProfile
    {
        internal const string Semantic = "_LightBuffer";
        private readonly AssetTypeValueField sourceRecord;
        private readonly string recordHash;
        private readonly string[] selectors;
        private readonly bool stereo, hdr;
        private readonly RuntimeNativeTexturePlan texture;
        private string programHash;
        private bool linksValidated;

        private LegacyPrepassLightBufferProfile(AssetTypeValueField record, string[] keys, bool isStereo)
        {
            sourceRecord = record.Clone(); recordHash = Hash(record.WriteToByteArray()); selectors = keys; stereo = isStereo; hdr = keys.Contains("UNITY_HDR_ON");
            texture = new RuntimeNativeTexturePlan(Semantic, 2,
                "UNFULFILLED exact original Unity 2018.1.6f1 PrePassFinal lighting-buffer producer, camera/pass/source-eye assignment and scheduling at t1/s1. Retain original prepass geometry, normal/depth attachments, original lights and material/shadow inputs, viewport, projection, orientation, ownership, filtering, sample timing and render state. "
                + (hdr ? "The retained UNITY_HDR_ON consumer uses direct original RGB: preserve the original floating-point additive One/One light accumulation. "
                    : "The retained LDR consumer uses negative LOG2 of original RGB: preserve the original exp2(-light) encoding and DstColor/Zero accumulation, without substituting HDR, clamping, CPU decoding or recomputing light. ")
                + "Preserve original projected TEXCOORD2.xy/w sampling, subsequent original SH/albedo/color arithmetic and output alpha. "
                + (stereo ? "Compatibility SPI removes only the proved original packed-eye scale/offset and samples Texture2DArray slices corresponding exactly to the original left/right source-eye samples under those projected coordinates. Supply both original eyes and preserve the sampling footprint. "
                    : "Compatibility MONO retains the original ordinary Texture2D and projection. ")
                + "Preserve complete original native groups and unread words, resource/sampler/view encoding, mips, wrap and property/renderer override precedence. No scene-color image, host/URP lighting texture, default, inferred producer, buffer writer, resource delivery, scheduler or runtime admission is supplied. A generic native-resource provider or successful conversion cannot fulfill this contract.");
        }

        internal RuntimeNativeTexturePlan Texture
        {
            get { Require(programHash != null && linksValidated, "Original prepass resource lacks its complete program/producer proof"); return texture; }
        }
        internal bool ArrayScreenResource
        {
            get { Require(programHash != null && linksValidated, "Original prepass screen array lacks its source-link proof"); return stereo; }
        }
        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalPrepassLightBufferResource", Semantic, Texture.RequiredValue
                + " Preserve every original program, stage record, selector, pass state, dependency, fallback and capability flag. Static measured programs do not prove object instancing or fulfill any independent native lighting/pass producer.", subshader, pass);

        internal static LegacyPrepassLightBufferProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (version != "2018.1.6f1" || stage != 0 || !Items(record, "m_TextureParams").Any(t => name(Number(t, "m_NameIndex")) == Semantic)) return null;
            Require(!cubemap && Mode(pass) == "PREPASSFINAL" && Number(record, "m_GpuProgramType") == 17
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 33
                && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == ""
                && Text(pass, "m_TextureName") == "" && Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Unqualified original prepass resource stage/model/pass");
            var keys = Selectors(record, name); ValidateSelectors(keys, stereo);
            Require(properties.Count == 2 && properties.TryGetValue("_MainTex", out var main) && Number(main, "m_Type") == 4
                && properties.TryGetValue("_Color", out var color) && Number(color, "m_Type") == 0 && !properties.ContainsKey(Semantic),
                "Unqualified original prepass resource material/native ownership");
            var groups = Items(record, "m_ConstantBuffers");
            Require(groups.Count == 1 && name(Number(groups[0], "m_NameIndex")) == "$Globals"
                && Items(record, "m_ConstantBufferBindings").Count == 1, "Unqualified original prepass fragment group/order");
            NativeGroup(record, "$Globals", 112, new[] { V("_Color", 64, 4) }, name, 0);
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == 2 && Items(record, "m_Samplers").Count == 0, "Unqualified original prepass resource count");
            for (int index = 0; index < 2; index++) Require(name(Number(textures[index], "m_NameIndex")) == (index == 0 ? "_MainTex" : Semantic)
                && Number(textures[index], "m_Index") == index && Number(textures[index], "m_SamplerIndex") == index
                && Number(textures[index], "m_Dim") == 2 && !Field(textures[index], "m_MultiSampled").AsBool,
                "Unqualified original prepass texture/sampler layout");
            return new LegacyPrepassLightBufferProfile(record, keys, stereo);
        }

        internal void ValidateProgram(byte[] originalDxbc)
        {
            programHash = null; linksValidated = false;
            var p = Program.Read(originalDxbc, 0); p.RequireStraightLine();
            var ops = new List<int> { 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 14, 69 };
            if (!hdr) ops.Add(47);
            ops.AddRange(new[] { 0, 69, 56, 56, 54, 62 });
            Require(p.Instructions.Select(i => i.Opcode).SequenceEqual(ops), "Original prepass fragment executable/declaration order differs");
            Require(p.Instructions[0].Words.SequenceEqual(new[] { 0x4000059u, 0x208e46u, 0u, 5u }), "Original prepass fragment Globals declaration differs");
            for (int slot = 0; slot < 2; slot++)
            {
                Require(p.Instructions[1 + slot].Words.SequenceEqual(new[] { 0x300005au, 0x106000u, (uint)slot })
                    && p.Instructions[3 + slot].Words.SequenceEqual(new[] { 0x4001858u, 0x107000u, (uint)slot, 0x5555u }),
                    "Original prepass ordinary resource declaration/sampler differs");
            }
            var sample = p.Instructions[11]; Sample(sample, 1);
            ScreenInput(p, sample);
            int addIndex = hdr ? 12 : 13; var add = p.Instructions[addIndex]; var args = add.Operands;
            Require(add.Words[0] == (hdr ? 0x7000000u : 0x8000000u) && Destination(args[0], D.Temp, 7),
                "Original prepass lighting accumulation ADD differs");
            for (int lane = 0; lane < 3; lane++)
            {
                var value = p.Definition(args[1], lane, addIndex, !hdr);
                if (hdr) Require(value.Index == 11 && value.Lane == lane, "Original HDR lighting differs from sampled RGB");
                else
                {
                    Require(args[1].Modifier == 1 && value.Index == 12 && value.Lane == lane, "Original LDR decode must negate LOG2 RGB");
                    var log = p.Instructions[12];
                    Require(log.Words[0] == 0x500002fu && Destination(log.Operands[0], D.Temp, 7)
                        && p.Definition(log.Operands[1], lane, 12).Index == 11
                        && p.Definition(log.Operands[1], lane, 12).Lane == lane, "Original LDR lighting LOG2 decode differs");
                }
                Require(Input(args[2], lane, 5, lane), "Original prepass indirect lighting varying differs");
            }
            Signature(p, "ISGN", "TEXCOORD", 4, 5, 7);
            var albedoSample = p.Instructions[addIndex + 1]; Sample(albedoSample, 0);
            for (int lane = 0; lane < 2; lane++) Require(Input(albedoSample.Operands[1], lane, 1, lane), "Original prepass albedo UV differs");
            Signature(p, "ISGN", "TEXCOORD", 0, 1, 3);
            var material = p.Instructions[addIndex + 2]; var output = p.Instructions[addIndex + 3];
            Require(material.Words[0] == 0x8000038u && Destination(material.Operands[0], D.Temp, 7)
                && output.Words[0] == 0x7000038u && Destination(output.Operands[0], D.Output, 7) && Register(output.Operands[0]) == 0,
                "Original prepass albedo/material/output multiplication differs");
            for (int lane = 0; lane < 3; lane++)
            {
                Require(p.Definition(material.Operands[1], lane, addIndex + 2).Index == addIndex + 1
                    && p.Definition(material.Operands[1], lane, addIndex + 2).Lane == lane
                    && Buffer(material.Operands[2], lane, 0, 4, lane), "Original prepass material Color RGB differs");
                Require(p.Definition(output.Operands[1], lane, addIndex + 3).Index == addIndex
                    && p.Definition(output.Operands[1], lane, addIndex + 3).Lane == lane
                    && p.Definition(output.Operands[2], lane, addIndex + 3).Index == addIndex + 2
                    && p.Definition(output.Operands[2], lane, addIndex + 3).Lane == lane,
                    "Original prepass output differs from lighting times material albedo");
            }
            var alpha = p.Instructions[addIndex + 4];
            Require(alpha.Words[0] == 0x5000036u && Destination(alpha.Operands[0], D.Output, 8) && Register(alpha.Operands[0]) == 0
                && Literal(alpha.Operands[1], 3, 0x3f800000u), "Original prepass output alpha differs");
            programHash = Hash(originalDxbc);
        }

        internal void ValidateScreenLinks(AssetTypeValueField originalPass, Func<int, byte[]> originalDxbc, Func<long, string> name, bool hasCapture)
        {
            linksValidated = false;
            Require(programHash != null && !hasCapture && Mode(originalPass) == "PREPASSFINAL", "Original prepass resource lacks its pristine non-capture pass/program");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain" }) Require(Items(Field(originalPass, stage), "m_SubPrograms").Count == 0,
                "Original prepass screen proof requires a direct VS-to-PS link");
            int index = checked((int)Number(sourceRecord, "m_BlobIndex"));
            var fragments = Items(Field(originalPass, "progFragment"), "m_SubPrograms").Where(r => Number(r, "m_BlobIndex") == index && Hash(r.WriteToByteArray()) == recordHash).ToArray();
            Require(fragments.Length == 1 && Hash(originalDxbc(index)) == programHash, "Original prepass fragment differs from its source snapshot");
            var fragment = Program.Read(originalDxbc(index), 0); var input = ScreenInput(fragment, fragment.Instructions[11]);
            var vertices = Items(Field(originalPass, "progVertex"), "m_SubPrograms").Where(r => Number(r, "m_ShaderHardwareTier") == 3
                && Selectors(r, name).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(selectors.OrderBy(k => k, StringComparer.Ordinal))).ToArray();
            Require(vertices.Length > 0, "Original prepass fragment has no same-selector source producer");
            foreach (var vertex in vertices)
            {
                ValidateSelectors(Selectors(vertex, name), stereo);
                Require(Number(vertex, "m_GpuProgramType") == 15 && Number(vertex, "m_ShaderRequirements") == 33
                    && Items(vertex, "m_TextureParams").Count == 0 && Items(vertex, "m_Samplers").Count == 0,
                    "Unqualified original prepass producer stage/model/resources");
                var p = Program.Read(originalDxbc(checked((int)Number(vertex, "m_BlobIndex"))), 1); p.RequireStraightLine();
                var outputs = p.Signatures("OSGN").Where(e => e.Name == input.Name && e.SemanticIndex == input.SemanticIndex).ToArray();
                Require(outputs.Length == 1 && outputs[0].ComponentType == 3 && outputs[0].SystemValue == 0 && outputs[0].Mask == 15,
                    "Original prepass producer/consumer signature differs");
                ProveProducer(p, vertex, name, checked((int)outputs[0].Register));
            }
            linksValidated = true;
        }

        private void ProveProducer(Program p, AssetTypeValueField vertex, Func<long, string> name, int output)
        {
            var groups = Items(vertex, "m_ConstantBuffers"); var names = groups.Select(g => name(Number(g, "m_NameIndex"))).ToArray();
            var expected = stereo ? new[] { "$Globals", "UnityPerCamera", "UnityLighting", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                : new[] { "$Globals", "UnityPerCamera", "UnityLighting", "UnityPerDraw", "UnityPerFrame" };
            Require(names.SequenceEqual(expected) && Items(vertex, "m_ConstantBufferBindings").Count == expected.Length,
                "Unqualified original prepass producer buffer family/order");
            NativeGroup(vertex, "$Globals", 112, new[] { V("_MainTex_ST", 80, 4) }, name, 0);
            NativeGroup(vertex, "UnityPerCamera", stereo ? 128 : 144, new[] { V("_ProjectionParams", stereo ? 64 : 80, 4) }, name, 1);
            NativeGroup(vertex, "UnityLighting", 768, new[] { V("unity_SHAr", 624, 4), V("unity_SHAg", 640, 4), V("unity_SHAb", 656, 4),
                V("unity_SHBr", 672, 4), V("unity_SHBg", 688, 4), V("unity_SHBb", 704, 4), V("unity_SHC", 720, 4) }, name, 2);
            NativeGroup(vertex, "UnityPerDraw", 160, new[] { M("unity_ObjectToWorld", 0), M("unity_WorldToObject", 64) }, name, 3);
            if (stereo)
            {
                NativeGroup(vertex, "UnityStereoGlobals", 1088, new[] { M("unity_StereoMatrixVP", 384, 2), V("unity_StereoScaleOffset", 1056, 4, 2) }, name, 4);
                NativeGroup(vertex, "UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, name, 5);
            }
            else NativeGroup(vertex, "UnityPerFrame", 368, new[] { M("unity_MatrixVP", 272) }, name, 4);
            var positions = p.Signatures("OSGN").Where(e => e.SystemValue == 1 && e.Name.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(positions.Length == 1 && positions[0].ComponentType == 3 && positions[0].Mask == 15, "Original prepass producer lacks its Float32 clip position");
            int clipWrite = p.Writer(D.Output, checked((int)positions[0].Register), 0, p.Instructions.Length);
            var mov = p.Instructions[clipWrite];
            Require(mov.Opcode == D.Mov && Destination(mov.Operands[0], D.Output, 15), "Original prepass clip-position MOV differs");
            var source = mov.Operands[1];
            Require(source.Kind == D.Temp && Static(source) && source.Modifier == 0 && source.Selection == 1 && source.Components == 0xe4,
                "Original prepass clip-position source differs");
            var clip = Enumerable.Range(0, 4).Select(l => p.Origin(source, l, clipWrite)).ToArray();
            for (int lane = 0; lane < 2; lane++)
            {
                var d = p.OutputDefinition(output, lane);
                if (stereo)
                {
                    var mad = p.Instructions[d.Index];
                    Require(mad.Opcode == D.Mad && !Saturated(mad) && Scale(p, mad.Operands[2], d.Lane, d.Index, lane),
                        "Original prepass packed screen scale/MAD differs");
                    var offset = p.Definition(mad.Operands[3], d.Lane, d.Index); var mul = p.Instructions[offset.Index];
                    Require(mul.Opcode == D.Mul && !Saturated(mul) && p.Origin(mul.Operands[1], offset.Lane, offset.Index) == clip[3]
                        && Scale(p, mul.Operands[2], offset.Lane, offset.Index, lane + 2), "Original prepass screen offset/clip-w differs");
                    Require(NonStereo(p, p.Definition(mad.Operands[1], d.Lane, d.Index), lane, clip, stereo ? 4 : 5),
                        "Original prepass non-stereo screen arithmetic differs");
                }
                else Require(NonStereo(p, d, lane, clip, 5), "Original prepass MONO screen arithmetic differs");
            }
            for (int lane = 2; lane < 4; lane++)
            {
                int write = p.Writer(D.Output, output, lane, p.Instructions.Length); var instruction = p.Instructions[write];
                Require(instruction.Opcode == D.Mov && !Saturated(instruction)
                    && p.Origin(instruction.Operands[1], lane, write) == clip[lane], "Original prepass screen z/w differs from its clip-position producer");
            }
        }

        private static bool NonStereo(Program p, Definition d, int xy, string[] clip, int projectionRow)
        {
            var add = p.Instructions[d.Index]; if (add.Opcode != D.Add || Saturated(add)) return false;
            return Half(p, add.Operands[1], d.Lane, d.Index, xy, clip, projectionRow) && Half(p, add.Operands[2], d.Lane, d.Index, 3, clip, projectionRow)
                || Half(p, add.Operands[2], d.Lane, d.Index, xy, clip, projectionRow) && Half(p, add.Operands[1], d.Lane, d.Index, 3, clip, projectionRow);
        }
        private static bool Half(Program p, D.Operand o, int lane, int before, int component, string[] clip, int projectionRow)
        {
            var d = p.Definition(o, lane, before); var mul = p.Instructions[d.Index];
            if (mul.Opcode != D.Mul || Saturated(mul) || !Literal(mul.Operands[2], d.Lane, 0x3f000000u)) return false;
            if (component != 1) return p.Origin(mul.Operands[1], d.Lane, d.Index) == clip[component];
            var y = p.Definition(mul.Operands[1], d.Lane, d.Index); var projection = p.Instructions[y.Index];
            return projection.Opcode == D.Mul && !Saturated(projection) && p.Origin(projection.Operands[1], y.Lane, y.Index) == clip[1]
                && Buffer(projection.Operands[2], y.Lane, 1, projectionRow, 0);
        }
        private static bool Scale(Program p, D.Operand o, int lane, int before, int component)
            => o.Kind == D.Cb && o.Modifier == 0 && o.Indices.Length == 2 && o.Indices[0].Relative == null && o.Indices[0].Immediate == 4
                && o.Indices[1].Immediate == 66 && o.Indices[1].Relative != null && Component(o, lane) == component
                && p.Origin(o.Indices[1].Relative, 0, before) == "cb:5:0:0";
        private static D.SignatureElement ScreenInput(Program p, D.Instruction sample)
        {
            var x = p.Definition(sample.Operands[1], 0, 11); var y = p.Definition(sample.Operands[1], 1, 11);
            Require(x.Index == 10 && y.Index == 10, "Original prepass projection must use its direct source DIV");
            var div = p.Instructions[10];
            Require(div.Words[0] == 0x700000eu && Destination(div.Operands[0], D.Temp, 3)
                && Input(div.Operands[1], x.Lane, 3, 0) && Input(div.Operands[1], y.Lane, 3, 1)
                && Input(div.Operands[2], x.Lane, 3, 3) && Input(div.Operands[2], y.Lane, 3, 3),
                "Original prepass projection differs from TEXCOORD2.xy/w");
            return Signature(p, "ISGN", "TEXCOORD", 2, 3, 15);
        }
        private static void Sample(D.Instruction sample, int slot)
        {
            var args = sample.Operands;
            Require(sample.Words[0] == 0x9000045u && args.Length == 4 && Destination(args[0], D.Temp, 15)
                && args[1].Modifier == 0 && Static(args[1]) && (args[1].Kind == D.Temp || slot == 0 && args[1].Kind == D.Input)
                && args[2].Words[0] == 0x107e46u && Register(args[2]) == slot
                && args[3].Words[0] == 0x106000u && Register(args[3]) == slot,
                "Original prepass ordinary sample source/result/view/sampler differs");
        }
        private static D.SignatureElement Signature(Program p, string tag, string name, int index, int register, int mask)
        {
            var found = p.Signatures(tag).Where(e => e.Name == name && e.SemanticIndex == index && e.Register == register).ToArray();
            Require(found.Length == 1 && found[0].SystemValue == 0 && found[0].ComponentType == 3 && found[0].Mask == mask,
                "Original prepass stage signature differs: " + name + index.ToString(CultureInfo.InvariantCulture)); return found[0];
        }
        private static string Mode(AssetTypeValueField pass)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(modes.Length == 1, "Unqualified original prepass pass mode"); return Text(modes[0], "second").ToUpperInvariant();
        }
        private static string[] Selectors(AssetTypeValueField record, Func<long, string> name) => Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
        private static void ValidateSelectors(string[] keys, bool stereo)
            => Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.All(k => k == "UNITY_SINGLE_PASS_STEREO" || k == "LIGHTPROBE_SH" || k == "UNITY_HDR_ON")
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && (!keys.Contains("UNITY_HDR_ON") || keys.Contains("LIGHTPROBE_SH")), "Unqualified original prepass selectors");
        private static RuntimeBufferParameter V(string name, int offset, int width, int array = 0) => new RuntimeBufferParameter(name, offset, width, arrayCount: array);
        private static RuntimeBufferParameter M(string name, int offset, int array = 0) => new RuntimeBufferParameter(name, offset, 4, matrixRows: 4, arrayCount: array);
        private static void NativeGroup(AssetTypeValueField record, string semantic, int bytes, RuntimeBufferParameter[] fields, Func<long, string> name, int slot)
        {
            var groups = Items(record, "m_ConstantBuffers").Where(g => name(Number(g, "m_NameIndex")) == semantic).ToArray();
            var bindings = Items(record, "m_ConstantBufferBindings").Where(g => name(Number(g, "m_NameIndex")) == semantic).ToArray();
            Require(groups.Length == 1 && bindings.Length == 1 && Number(bindings[0], "m_Index") == slot && Number(groups[0], "m_Size") == bytes
                && Items(groups[0], "m_StructParams").Count == 0, "Original prepass native group differs: " + semantic);
            var actual = Items(groups[0], "m_VectorParams").Concat(Items(groups[0], "m_MatrixParams")).ToArray();
            Require(actual.Length == fields.Length, "Original prepass native field count differs: " + semantic);
            foreach (var field in fields)
            {
                var found = (field.MatrixRows == 0 ? Items(groups[0], "m_VectorParams") : Items(groups[0], "m_MatrixParams")).Where(f => name(Number(f, "m_NameIndex")) == field.Semantic).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == field.ByteOffset && Number(found[0], "m_Type") == (int)field.NumericType
                    && Number(found[0], "m_ArraySize") == field.ArrayCount && Number(found[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == field.ComponentCount,
                    "Original prepass native field differs: " + field.Semantic);
            }
        }
        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }
        private static bool Static(D.Operand o) => o.Indices.All(i => i.Relative == null);
        private static int Register(D.Operand o) => o.Indices.Length == 1 && Static(o) ? checked((int)o.Indices[0].Immediate) : -1;
        private static int Component(D.Operand o, int lane) => o.Selection == 2 ? o.Components : o.Selection == 1 ? o.Components >> (lane * 2) & 3 : lane;
        private static bool Saturated(D.Instruction i) => (i.Words[0] & 0x2000u) != 0;
        private static bool Destination(D.Operand o, int kind, int mask) => o.Kind == kind && Static(o) && o.Selection == 0 && o.Components == mask && o.Modifier == 0;
        private static bool Literal(D.Operand o, int lane, uint value) => o.Kind == D.Immediate32 && o.Modifier == 0 && o.Literals.Length > 0 && o.Literals[o.Literals.Length == 1 ? 0 : lane] == value;
        private static bool Input(D.Operand o, int lane, int register, int component) => o.Kind == D.Input && Register(o) == register && o.Modifier == 0 && Component(o, lane) == component;
        private static bool Buffer(D.Operand o, int lane, int slot, int row, int component) => o.Kind == D.Cb && o.Indices.Length == 2 && Static(o)
            && o.Modifier == 0 && o.Indices[0].Immediate == slot && o.Indices[1].Immediate == row && Component(o, lane) == component;
        private sealed class Definition { internal int Index, Lane; }
        private sealed class Program
        {
            internal D.Instruction[] Instructions;
            private D.Section[] sections;
            internal static Program Read(byte[] bytes, int stage)
            {
                var validation = D3D11ProgramValidator.Validate(bytes); RequireProgram(validation.RejectionKind, "Original prepass program: " + string.Join("; ", validation.Diagnostics));
                var sections = D.ParseContainer(bytes); var shader = D.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(shader.Version == ((uint)stage << 16 | 0x40u), "Original prepass proof requires its measured SM4 stage");
                return new Program { Instructions = shader.Instructions, sections = sections };
            }
            internal D.SignatureElement[] Signatures(string tag)
            {
                var found = sections.Where(s => s.Tag == tag).ToArray(); Require(found.Length == 1, "Original prepass signature is missing/duplicate"); return D.DecodeSignature(found[0].Data);
            }
            internal void RequireStraightLine()
                => Require(Instructions.Length > 0 && Instructions.Last().Words.SequenceEqual(new[] { 0x100003eu })
                    && !Instructions.Take(Instructions.Length - 1).Any(i => new[] { 2, 3, 6, 10, 13, 18, 19, 21, 22, 23, 31, 48, 62, 76 }.Contains(i.Opcode)),
                    "Original prepass proof requires straight-line execution with one final RET");
            internal int Writer(int kind, int register, int lane, int before)
            {
                for (int index = before - 1; index >= 0; index--)
                {
                    var i = Instructions[index]; if (D.IsDeclaration(i.Opcode) || i.Opcode == D.Ret) continue;
                    foreach (var o in i.Operands.Take(i.Opcode == 38 || i.Opcode == 77 || i.Opcode == 78 ? 2 : 1))
                        if (o.Kind == kind && Register(o) == register && (o.Components & 1 << lane) != 0) return index;
                }
                throw new NotSupportedException("Original prepass proof reads an undefined register component");
            }
            internal Definition OutputDefinition(int register, int lane)
            {
                int index = Writer(D.Output, register, lane, Instructions.Length); var i = Instructions[index];
                Require(!Saturated(i), "Original prepass output arithmetic is saturated");
                return i.Opcode == D.Mov ? Definition(i.Operands[1], lane, index) : new Definition { Index = index, Lane = lane };
            }
            internal Definition Definition(D.Operand o, int lane, int before, bool allowNegation = false)
            {
                Require(o.Modifier == 0 || allowNegation && o.Modifier == 1, "Original prepass value modifier differs");
                for (int count = 0; count < 32; count++)
                {
                    Require(o.Kind == D.Temp && Static(o), "Original prepass arithmetic requires a static source temporary");
                    lane = Component(o, lane); int index = Writer(D.Temp, Register(o), lane, before); var i = Instructions[index];
                    Require(!Saturated(i), "Original prepass source arithmetic is saturated");
                    if (i.Opcode != D.Mov) return new Definition { Index = index, Lane = lane };
                    o = i.Operands[1]; before = index; Require(o.Modifier == 0, "Original prepass MOV chain modifier differs");
                }
                throw new NotSupportedException("Original prepass MOV chain exceeds its closed proof limit");
            }
            internal string Origin(D.Operand o, int lane, int before)
            {
                for (int count = 0; count < 32; count++)
                {
                    Require(Static(o) && o.Modifier == 0, "Original prepass source value modifier/index differs");
                    int component = Component(o, lane);
                    if (o.Kind == D.Cb && o.Indices.Length == 2) return "cb:" + o.Indices[0].Immediate + ":" + o.Indices[1].Immediate + ":" + component;
                    Require(o.Kind == D.Temp, "Original prepass source value requires a temporary/native scalar");
                    int index = Writer(D.Temp, Register(o), component, before); var i = Instructions[index];
                    if (i.Opcode != D.Mov) return "definition:" + index + ":" + component;
                    Require(!Saturated(i), "Original prepass source MOV is saturated"); o = i.Operands[1]; lane = component; before = index;
                }
                throw new NotSupportedException("Original prepass source MOV chain exceeds its closed proof limit");
            }
        }
    }
}
