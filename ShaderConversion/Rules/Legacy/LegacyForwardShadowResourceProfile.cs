using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Pinned 2018.1.6 HLSLSupport/AutoLight/UnityShadowLibrary declarations.
    // A screen array additionally needs the retained ComputeScreenPos producer,
    // not just a native texture name or a compatible declaration.
    internal sealed class LegacyForwardShadowResourceProfile
    {
        internal const string Semantic = "_ShadowMapTexture";
        internal const string TexelSemantic = Semantic + "_TexelSize";
        private static readonly string[] NativeSourceSelectors =
        {
            "DIRECTIONAL", "DIRECTIONAL_COOKIE", "SPOT", "POINT", "POINT_COOKIE", "SHADOWS_SCREEN", "SHADOWS_DEPTH",
            "SHADOWS_CUBE", "SHADOWS_SOFT", "LIGHTPROBE_SH", "UNITY_SINGLE_PASS_STEREO"
        };
        private readonly AssetTypeValueField sourceRecord;
        private readonly string recordHash;
        private readonly string[] selectors;
        private readonly string passMode;
        private readonly bool screen, cube, soft, stereo;
        private readonly int textureSlot, samplerSlot, texelOffset, globalsBytes;
        private readonly RuntimeNativeTexturePlan texture;
        private string programHash;
        private bool screenLinksValidated;

        private LegacyForwardShadowResourceProfile(AssetTypeValueField record, string[] keys, bool isStereo,
            int slot, int sampler, int dimension, int texel, int bytes, string mode)
        {
            passMode = mode; sourceRecord = record.Clone(); recordHash = Hash(record.WriteToByteArray()); selectors = keys;
            screen = keys.Contains("SHADOWS_SCREEN"); cube = keys.Contains("SHADOWS_CUBE"); soft = keys.Contains("SHADOWS_SOFT");
            stereo = isStereo; textureSlot = slot; samplerSlot = sampler; texelOffset = texel; globalsBytes = bytes;
            string value = "UNFULFILLED exact original Unity 2018.1.6f1 "
                + (screen ? "screen attenuation" : cube ? "point cube-depth comparison" : "spot-depth comparison")
                + " resource at t" + slot.ToString(CultureInfo.InvariantCulture) + "/s" + sampler.ToString(CultureInfo.InvariantCulture) + ". ";
            value += screen
                ? (stereo ? "Compatibility SPI removes only the proved source packed-eye scale/offset and samples an eye-indexed Texture2DArray. Supply the corresponding original attenuation for both eyes, preserving every projected sample and original filtering footprint; dimensions or a copied depth image cannot prove equivalence. "
                    : "Compatibility MONO retains the original projected ordinary Texture2D attenuation sample. ")
                    + "This resource is computed red-channel attenuation, not depth. Preserve original projection, viewport, orientation, occluders, source-eye correspondence and sampling time. "
                : cube ? "Retain the original depth-comparison TextureCube and comparison sampler, all faces and orientations, original depth encoding, reference depth, reversed-Z projection and the complete compiled hard/soft sample footprint. Preserve exact _LightPositionRange and _LightProjectionParams words; do not reinterpret this as an encoded ordinary-color cube. "
                    : "Retain the original depth-comparison Texture2D and comparison sampler, source unity_WorldToShadow matrix array, projection/reference depth, reversed-Z behavior and complete compiled hard/soft PCF footprint. Preserve the original _ShadowMapTexture_TexelSize words where declared. ";
            value += "Preserve original shadow-strength/fade/occlusion arithmetic, native resource/property/renderer override precedence, view, lifetime, light/pass/draw assignment, attachments, ordering and state restoration. No host/URP shadow, regenerated resource, reconstructed matrix, inferred texel size, bias, default, producer, scheduler or runtime admission is supplied. Generic native-resource admission does not fulfill this contract.";
            texture = new RuntimeNativeTexturePlan(Semantic, dimension, value);
        }

        internal RuntimeNativeTexturePlan Texture
        {
            get { Require(programHash != null, "Original shadow resource program has not been qualified"); return texture; }
        }

        internal bool ArrayScreenShadow
        {
            get
            {
                Require(programHash != null && (!screen || !stereo || screenLinksValidated),
                    "Original screen shadow lacks its complete source producer/link proof");
                return screen && stereo;
            }
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalForwardShadowResource", Semantic, Texture.RequiredValue
                + " Preserve every original stage/selector/program, pass state, dependency, fallback and capability flag. This resource qualification supplies no independent camera, lighting, native group or object-instancing producer.", subshader, pass);

        internal string TexelSizeValue(RuntimeBufferParameter field)
        {
            if (field == null || field.Semantic != TexelSemantic) return null;
            Require(programHash != null && !screen && !cube && soft && texelOffset >= 0
                && field.ByteOffset == texelOffset && field.NumericType == UnityShaderNumericType.Float32
                && field.ComponentCount == 4 && field.ArrayCount == 0 && field.MatrixRows == 0,
                "Original soft spot shadow texel descriptor differs from its qualified native field");
            return "UNFULFILLED exact original Unity 2018.1.6f1 Float32 _ShadowMapTexture_TexelSize vector4 at $Globals byte"
                + texelOffset.ToString(CultureInfo.InvariantCulture) + " in the unchanged " + globalsBytes.ToString(CultureInfo.InvariantCulture)
                + "-byte mixed native group. Preserve all four original words, signs/orientation, resource-view dimensions, native/material/renderer overrides and compiled PCF arithmetic. Preserve the complete group and its unread words; never bind over authored values, recompute reciprocals, resize per eye, infer defaults or substitute a host resource. Its original producer and runtime admission remain unfulfilled.";
        }

        internal static LegacyForwardShadowResourceProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (version != "2018.1.6f1" || stage != 0) return null;
            var found = Items(record, "m_TextureParams").Where(t => name(Number(t, "m_NameIndex")) == Semantic).ToArray();
            if (found.Length == 0) return null;
            RequireValid(found.Length == 1, "Duplicate original forward shadow resource");
            Require(!cubemap && Number(record, "m_GpuProgramType") == 17 && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == 227 && Number(pass, "m_ProgramMask") == 6
                && Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool && Items(record, "m_Samplers").Count == 0,
                "Unqualified original forward shadow version/stage/pass/model");
            string mode = Mode(pass);
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            ValidateSelectors(keys, stereo, mode, false);
            Require(LegacyForwardLightColorProfile.CreateIfPresent(record, stage, stereo, cubemap, version, pass, name, properties) != null,
                "Original shadow resource lacks its complete native/material globals contract");
            Require(!properties.ContainsKey(Semantic), "Original forward shadow resource shadows an authored property");
            bool screen = keys.Contains("SHADOWS_SCREEN"), cube = keys.Contains("SHADOWS_CUBE"), soft = keys.Contains("SHADOWS_SOFT");
            var t = found[0]; int slot = checked((int)Number(t, "m_Index")), sampler = checked((int)Number(t, "m_SamplerIndex"));
            int dimension = checked((int)Number(t, "m_Dim"));
            Require(!Field(t, "m_MultiSampled").AsBool && dimension == (cube ? 4 : 2)
                && (screen ? sampler == 1 && new[] { 0, 1, 4 }.Contains(slot) || sampler == 2 && new[] { 1, 2, 3, 5 }.Contains(slot)
                    : sampler == 1 && (cube ? new[] { 2, 3, 4, 6, 7 } : new[] { 3, 4, 7 }).Contains(slot)),
                "Unqualified original forward shadow texture/sampler layout");
            var shadows = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "UnityShadows").ToArray();
            RequireValid(shadows.Length == 1, "Original forward shadow requires one native shadows group");
            var layout = LegacyShadowLayoutProfile.Create(shadows[0], version, name, properties);
            Require(layout.Buffer.Parameters.Any(p => p.Semantic == "unity_WorldToShadow") == keys.Contains("SHADOWS_DEPTH")
                && layout.Buffer.Parameters.Any(p => p.Semantic == "_LightShadowData"), "Original shadow selector/native group mismatch");
            var globals = Items(record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "$Globals");
            var texels = Items(globals, "m_VectorParams").Where(p => name(Number(p, "m_NameIndex")) == TexelSemantic).ToArray();
            Require(texels.Length == (!screen && !cube && soft ? 1 : 0), "Original shadow native texel/selector mismatch");
            int offset = texels.Length == 0 ? -1 : checked((int)Number(texels[0], "m_Index"));
            if (offset >= 0) Require((offset == 96 || offset == 128) && !properties.ContainsKey(TexelSemantic), "Unqualified original shadow texel ownership/packing");
            return new LegacyForwardShadowResourceProfile(record, keys, stereo, slot, sampler, dimension, offset, checked((int)Number(globals, "m_Size")), mode);
        }

        internal void ValidateProgram(byte[] originalDxbc)
        {
            programHash = null;
            screenLinksValidated = false;
            var program = Program.Read(originalDxbc);
            Require(program.Version == 0x40u, "Original forward shadow requires its exact SM4 pixel program");
            var declarations = program.Instructions.Where(i => i.Opcode == 88 && i.Arguments(1)[0].Register == textureSlot).ToArray();
            Require(declarations.Length == 1 && declarations[0].Words.SequenceEqual(new[] {
                cube ? 0x4003058u : 0x4001858u, 0x107000u, (uint)textureSlot, 0x5555u }), "Original shadow resource declaration differs from its native view");
            var samplers = program.Instructions.Where(i => i.Opcode == 90 && i.Arguments(1)[0].Register == samplerSlot).ToArray();
            Require(samplers.Length == 1 && samplers[0].Words.SequenceEqual(new[] {
                screen ? 0x300005au : 0x300085au, 0x106000u, (uint)samplerSlot }), "Original shadow requires its exact ordinary/comparison sampler");
            var samples = program.Instructions.Where(i => !i.Declaration && i.ResourceReferences(textureSlot)).ToArray();
            Require(samples.Length == (screen || !soft ? 1 : 4), "Unqualified original shadow sample footprint");
            foreach (var sample in samples)
            {
                Require(sample.Opcode == (screen ? 69 : 71) && (sample.Words[0] & 0x80fff800u) == 0,
                    "Unqualified original shadow sampling instruction");
                var args = sample.Arguments(screen ? 4 : 5);
                Require(args[2].Kind == 7 && args[2].Register == textureSlot && args[2].Static
                    && args[3].Kind == 6 && args[3].Register == samplerSlot && args[3].Word == 0x106000u
                    && args[1].Kind == 0 && args[1].Static && args[1].Modifier == 0,
                    "Original shadow sample uses an unqualified source/resource/sampler");
                if (!screen) Require(args[2].Word == 0x107006u && args[4].Kind == 0 && args[4].Static
                    && args[4].Selection == 2 && args[4].Modifier == 0, "Original shadow comparison requires its measured scalar reference depth");
            }
            if (screen) ScreenInput(program, samples[0]);
            programHash = Hash(originalDxbc);
        }

        internal void ValidateScreenLinks(AssetTypeValueField originalPass, Func<int, byte[]> originalDxbc, Func<long, string> name, bool hasCapture)
        {
            if (!screen) return;
            screenLinksValidated = false;
            Require(programHash != null && !hasCapture && Mode(originalPass) == passMode,
                "Original screen resource lacks its pristine non-capture pass/program");
            foreach (var stage in new[] { "progGeometry", "progHull", "progDomain" })
                Require(Items(Field(originalPass, stage), "m_SubPrograms").Count == 0, "Original screen proof requires a direct VS-to-PS link");
            int index = checked((int)Number(sourceRecord, "m_BlobIndex"));
            var fragments = Items(Field(originalPass, "progFragment"), "m_SubPrograms")
                .Where(r => Number(r, "m_BlobIndex") == index && Hash(r.WriteToByteArray()) == recordHash).ToArray();
            Require(fragments.Length == 1 && Hash(originalDxbc(index)) == programHash, "Original screen fragment differs from its source snapshot");
            var fragment = Program.Read(originalDxbc(index));
            var sample = fragment.Instructions.Single(i => i.Opcode == 69 && i.Arguments(4)[2].Register == textureSlot);
            var input = ScreenInput(fragment, sample);
            var vertices = Items(Field(originalPass, "progVertex"), "m_SubPrograms")
                .Where(r => Number(r, "m_ShaderHardwareTier") == 3 && Selector(r, name, true) == string.Join("|", selectors.OrderBy(k => k, StringComparer.Ordinal))).ToArray();
            Require(vertices.Length > 0, "Original screen fragment has no same-selector source producer");
            foreach (var vertex in vertices)
            {
                var keys = Items(vertex, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
                ValidateSelectors(keys, stereo, Mode(originalPass), true);
                Require(Number(vertex, "m_GpuProgramType") == 15 && Number(vertex, "m_ShaderRequirements") == 227
                    && Items(vertex, "m_TextureParams").Count == 0 && Items(vertex, "m_Samplers").Count == 0,
                    "Unqualified original screen producer stage/model/resources");
                var program = Program.Read(originalDxbc(checked((int)Number(vertex, "m_BlobIndex"))));
                Require(program.Version == 0x10040u, "Original screen producer requires its exact SM4 vertex program");
                var output = program.Signature("OSGN").Where(e => e.Name == input.Name && e.Index == input.Index).ToArray();
                Require(output.Length == 1 && output[0].System == 0 && output[0].Type == 3 && output[0].Mask == 15,
                    "Original screen consumer/producer signature mismatch");
                ProveScreenProducer(program, vertex, name, output[0]);
            }
            screenLinksValidated = true;
        }

        private void ProveScreenProducer(Program program, AssetTypeValueField vertex, Func<long, string> name, Signature output)
        {
            program.RequireStraightLineProducer();
            var position = program.Signature("OSGN").Where(e => e.System == 1 && e.Name.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(position.Length == 1 && position[0].Type == 3 && position[0].Mask == 15, "Original screen producer lacks its Float32 clip position");
            var clipWrite = program.Writer(2, position[0].Register, 0, program.Instructions.Length);
            Require(clipWrite.Opcode == 54 && clipWrite.Arguments(2)[0].Components == 15, "Original screen producer requires its measured clip-position MOV");
            var clipOperand = clipWrite.Arguments(2)[1];
            Require(clipOperand.Kind == 0 && clipOperand.Static && clipOperand.Selection == 1 && clipOperand.Components == 0xe4 && clipOperand.Modifier == 0,
                "Original screen clip position source differs");
            var clip = Enumerable.Range(0, 4).Select(l => program.Origin(clipOperand, l, clipWrite.Index)).ToArray();
            int projectionRow = stereo ? 4 : 5;
            int camera = NativeGroup(vertex, "UnityPerCamera", stereo ? 128 : 144,
                new[] { Vector("_ProjectionParams", projectionRow * 16, 4, 0, 0) }, new RuntimeBufferParameter[0], name);
            int bank = -1, eye = -1;
            if (stereo)
            {
                bank = NativeGroup(vertex, "UnityStereoGlobals", 1088, new[] { Vector("unity_StereoScaleOffset", 1056, 4, 2, 0) },
                    new[] { Matrix("unity_StereoMatrixVP", 384, 4, 2) }, name);
                eye = NativeGroup(vertex, "UnityStereoEyeIndex", 16, new[] { Vector("unity_StereoEyeIndex", 0, 1, 0, 1) }, new RuntimeBufferParameter[0], name);
            }
            for (int lane = 0; lane < 2; lane++)
            {
                var write = program.Writer(2, output.Register, lane, program.Instructions.Length);
                var definition = program.OutputDefinition(write, lane);
                if (stereo)
                {
                    var mad = definition;
                    Require(mad.Instruction.Opcode == 50 && !mad.Instruction.Saturated, "Original packed screen producer requires its exact MAD path");
                    var args = mad.Instruction.Arguments(4);
                    Require(Scale(program, args[2], mad.Lane, mad.Instruction.Index, bank, eye, lane), "Original screen producer scale/eye domain differs");
                    var offset = program.Definition(args[3], mad.Lane, mad.Instruction.Index);
                    Require(offset.Instruction.Opcode == 56 && !offset.Instruction.Saturated, "Original screen offset requires its exact MUL");
                    var mul = offset.Instruction.Arguments(3);
                    Require(program.Origin(mul[1], offset.Lane, offset.Instruction.Index) == clip[3]
                        && Scale(program, mul[2], offset.Lane, offset.Instruction.Index, bank, eye, lane + 2), "Original packed screen offset/clip-w domain differs");
                    Require(NonStereo(program, args[1], mad.Lane, mad.Instruction.Index, lane, clip, camera, projectionRow), "Original non-stereo screen position arithmetic differs");
                }
                else Require(NonStereoDefinition(program, definition, lane, clip, camera, projectionRow), "Original MONO screen position arithmetic differs");
            }
            for (int lane = 2; lane < 4; lane++)
            {
                var write = program.Writer(2, output.Register, lane, program.Instructions.Length); var value = program.Source(write, lane);
                Require(program.Origin(value.Operand, value.Lane, value.Before) == clip[lane], "Original screen z/w differs from its clip-position producer");
            }
        }

        private static bool NonStereo(Program p, Operand operand, int lane, int before, int xy, string[] clip, int camera, int projectionRow)
        {
            return NonStereoDefinition(p, p.Definition(operand, lane, before), xy, clip, camera, projectionRow);
        }

        private static bool NonStereoDefinition(Program p, Definition definition, int xy, string[] clip, int camera, int projectionRow)
        {
            var instruction = definition.Instruction;
            if (instruction.Opcode != 0 || instruction.Saturated) return false;
            var args = instruction.Arguments(3);
            return Half(p, args[1], definition.Lane, instruction.Index, xy, clip, camera, projectionRow)
                && Half(p, args[2], definition.Lane, instruction.Index, 3, clip, camera, projectionRow)
                || Half(p, args[1], definition.Lane, instruction.Index, 3, clip, camera, projectionRow)
                && Half(p, args[2], definition.Lane, instruction.Index, xy, clip, camera, projectionRow);
        }

        private static bool Half(Program p, Operand operand, int lane, int before, int component, string[] clip, int camera, int projectionRow)
        {
            var d = p.Definition(operand, lane, before);
            if (d.Instruction.Opcode != 56 || d.Instruction.Saturated) return false;
            var args = d.Instruction.Arguments(3);
            if (!args[2].Literal(d.Lane, 0x3f000000u)) return false;
            if (component != 1) return p.Origin(args[1], d.Lane, d.Instruction.Index) == clip[component];
            var y = p.Definition(args[1], d.Lane, d.Instruction.Index);
            if (y.Instruction.Opcode != 56 || y.Instruction.Saturated) return false;
            var mul = y.Instruction.Arguments(3);
            return p.Origin(mul[1], y.Lane, y.Instruction.Index) == clip[1]
                && mul[2].Buffer(camera, projectionRow, 0, y.Lane);
        }

        private static bool Scale(Program p, Operand o, int lane, int before, int bank, int eye, int component)
            => o.Kind == 8 && o.Modifier == 0 && o.Indices.Length == 2 && o.Indices[0].Relative == null && o.Indices[0].Immediate == bank
                && o.Indices[1].Immediate == 66 && o.Indices[1].Relative != null && o.Component(lane) == component
                && p.Origin(o.Indices[1].Relative, 0, before) == "cb:" + eye + ":0:0";

        private static Signature ScreenInput(Program p, Instruction sample)
        {
            var coordinate = sample.Arguments(4)[1];
            var x = p.Definition(coordinate, 0, sample.Index); var y = p.Definition(coordinate, 1, sample.Index);
            Require(x.Instruction == y.Instruction && x.Instruction.Opcode == 14 && !x.Instruction.Saturated,
                "Original screen sample requires its measured homogeneous input divide");
            var args = x.Instruction.Arguments(3);
            Require(args[1].Kind == 1 && args[2].Kind == 1 && args[1].Static && args[2].Static && args[1].Register == args[2].Register
                && args[1].Modifier == 0 && args[2].Modifier == 0 && args[1].Component(x.Lane) == 0 && args[1].Component(y.Lane) == 1
                && args[2].Component(x.Lane) == 3 && args[2].Component(y.Lane) == 3, "Original screen divide changes its source varying.xy/w domain");
            var signature = p.Signature("ISGN").Where(e => e.Register == args[1].Register).ToArray();
            Require(signature.Length == 1 && signature[0].Name == "TEXCOORD" && signature[0].System == 0 && signature[0].Type == 3
                && signature[0].Mask == 15 && new[] { 3, 4, 5, 6 }.Contains(signature[0].Index), "Original screen input signature differs");
            return signature[0];
        }

        private static string Mode(AssetTypeValueField pass)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            Require(modes.Length == 1 && (modes[0] == "FORWARDBASE" || modes[0] == "FORWARDADD"), "Unqualified original shadow pass mode");
            return modes[0];
        }

        private static string Selector(AssetTypeValueField record, Func<long, string> name, bool vertex)
            => string.Join("|", Items(record, "m_KeywordIndices").Select(k => name(Number(k))).Where(k => !vertex || k != "VERTEXLIGHT_ON").OrderBy(k => k, StringComparer.Ordinal));

        internal static bool IsHistoricalSourceSelector(string keyword)
            => NativeSourceSelectors.Contains(keyword) || keyword == "_CUSTOMCOLORS" || keyword == "_CUSTOMCOLORS_ON";

        internal static void ValidateRetainedSourceSelectors(AssetTypeValueField record, AssetTypeValueField pass,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length
                && keys.All(k => NativeSourceSelectors.Contains(k) || LegacySourceToggleSelectors.IsDeclared(properties, k)),
                "Retained original shadow selector lacks its native cohort or explicit scalar Toggle owner");
            ValidateSelectors(keys.Where(NativeSourceSelectors.Contains).ToArray(), keys.Contains("UNITY_SINGLE_PASS_STEREO"), Mode(pass), false);
        }

        private static void ValidateSelectors(string[] keys, bool stereo, string mode, bool vertex)
        {
            var lights = new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "SPOT", "POINT", "POINT_COOKIE" };
            var custom = new[] { "_CUSTOMCOLORS", "_CUSTOMCOLORS_ON" };
            var allowed = lights.Concat(custom).Concat(new[] { "SHADOWS_SCREEN", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT", "LIGHTPROBE_SH", "UNITY_SINGLE_PASS_STEREO" })
                .Concat(vertex ? new[] { "VERTEXLIGHT_ON" } : new string[0]).ToArray();
            var selected = keys.Where(lights.Contains).ToArray();
            bool screen = keys.Contains("SHADOWS_SCREEN"), depth = keys.Contains("SHADOWS_DEPTH"), cube = keys.Contains("SHADOWS_CUBE");
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.All(allowed.Contains) && keys.Count(custom.Contains) <= 1
                && selected.Length == 1 && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && (screen ? 1 : 0) + (depth ? 1 : 0) + (cube ? 1 : 0) == 1
                && (screen ? selected[0] == "DIRECTIONAL" || mode == "FORWARDADD" && selected[0] == "DIRECTIONAL_COOKIE"
                    : mode == "FORWARDADD" && (depth ? selected[0] == "SPOT" : selected[0] == "POINT" || selected[0] == "POINT_COOKIE"))
                && (!keys.Contains("SHADOWS_SOFT") || depth || cube) && (!keys.Contains("LIGHTPROBE_SH") || mode == "FORWARDBASE")
                && (!keys.Contains("VERTEXLIGHT_ON") || mode == "FORWARDBASE"), "Unqualified original forward shadow selectors");
        }

        private static RuntimeBufferParameter Vector(string name, int offset, int width, int array, int type)
            => new RuntimeBufferParameter(name, offset, width, arrayCount: array, numericType: (UnityShaderNumericType)type);
        private static RuntimeBufferParameter Matrix(string name, int offset, int rows, int array)
            => new RuntimeBufferParameter(name, offset, rows, matrixRows: rows, arrayCount: array);

        private static int NativeGroup(AssetTypeValueField record, string semantic, int bytes,
            RuntimeBufferParameter[] vectors, RuntimeBufferParameter[] matrices, Func<long, string> name)
        {
            var groups = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == semantic).ToArray();
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == semantic).ToArray();
            Require(groups.Length == 1 && bindings.Length == 1 && Number(groups[0], "m_Size") == bytes
                && Items(groups[0], "m_StructParams").Count == 0, "Original screen native group differs: " + semantic);
            void Fields(string kind, RuntimeBufferParameter[] expected)
            {
                var actual = Items(groups[0], kind);
                Require(actual.Count == expected.Length, "Original screen native field count differs: " + semantic);
                foreach (var field in expected)
                {
                    var found = actual.Where(p => name(Number(p, "m_NameIndex")) == field.Semantic).ToArray();
                    Require(found.Length == 1 && Number(found[0], "m_Index") == field.ByteOffset
                        && Number(found[0], "m_Type") == (int)field.NumericType && Number(found[0], "m_ArraySize") == field.ArrayCount
                        && Number(found[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == field.ComponentCount,
                        "Original screen native field differs: " + field.Semantic);
                }
            }
            Fields("m_VectorParams", vectors); Fields("m_MatrixParams", matrices);
            int slot = checked((int)Number(bindings[0], "m_Index"));
            Require(slot >= 0 && slot < 15, "Original screen native group slot is invalid"); return slot;
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private sealed class Signature
        {
            internal string Name;
            internal int Index, Register, System, Type, Mask;
        }
        private sealed class Index
        {
            internal uint Immediate;
            internal Operand Relative;
        }
        private sealed class Operand
        {
            internal uint Word;
            internal int Kind, Selection, Components, Modifier;
            internal Index[] Indices;
            internal uint[] Literals;
            internal bool Static => Indices.All(i => i.Relative == null);
            internal int Register => Indices.Length == 1 && Static ? checked((int)Indices[0].Immediate) : -1;
            internal int Component(int lane) => Selection == 2 ? Components : Selection == 1 ? Components >> (lane * 2) & 3 : lane;
            internal bool Literal(int lane, uint word) => Kind == 4 && Modifier == 0 && Literals.Length > 0 && Literals[Literals.Length == 1 ? 0 : lane] == word;
            internal bool Buffer(int slot, int row, int component, int lane) => Kind == 8 && Static && Modifier == 0 && Indices.Length == 2
                && Indices[0].Immediate == slot && Indices[1].Immediate == row && Component(lane) == component;
        }
        private sealed class Instruction
        {
            internal int Index, Opcode, Depth;
            internal uint[] Words;
            internal bool Saturated => (Words[0] & 0x2000u) != 0;
            internal bool Declaration => Opcode == 88 || Opcode == 89 || Opcode == 90 || Opcode >= 92 && Opcode <= 106;
            internal Operand[] Arguments(int count)
            {
                int cursor = 1; var args = new Operand[count];
                Require((Words[0] & 0x80000000u) == 0, "Original shadow proof does not accept extended instruction prefixes");
                for (int i = 0; i < count; i++) args[i] = ReadOperand(Words, ref cursor);
                return args;
            }
            internal Operand[] AllArguments()
            {
                int count;
                switch (Opcode)
                {
                    case 0: case 1: case 14: case 15: case 16: case 17: case 24: case 29: case 30: case 33:
                    case 32: case 34: case 36: case 39: case 87: case 41: case 42: case 49: case 51: case 52:
                    case 56: case 57: case 60: case 77: case 79: case 85: count = 3; break;
                    case 35: case 38: case 50: case 55: case 69: case 78: count = 4; break;
                    case 71: case 72: case 74: count = 5; break;
                    case 73: count = 6; break;
                    case 11: case 12: case 27: case 40: case 25: case 26: case 28: case 43: case 47:
                    case 54: case 64: case 65: case 66: case 67: case 68: case 75: case 86: count = 2; break;
                    case 6: case 76: case 3: case 13: case 31: case 88: case 89: case 90:
                    case 95: case 96: case 97: case 98: case 99: case 100: case 101: case 102: case 103: count = 1; break;
                    case 10: case 23: case 2: case 18: case 19: case 21: case 22: case 48: case 62:
                    case 92: case 93: case 94: case 104: case 105: case 106: count = 0; break;
                    default: throw new NotSupportedException("Unqualified original shadow proof opcode " + Opcode);
                }
                return Arguments(count);
            }
            internal bool ResourceReferences(int slot)
            {
                return AllArguments().Any(o => o.Kind == 7 && o.Register == slot);
            }
        }
        private sealed class Value
        {
            internal Operand Operand;
            internal int Lane, Before;
        }
        private sealed class Definition
        {
            internal Instruction Instruction;
            internal int Lane;
        }
        private sealed class Program
        {
            internal uint Version;
            internal Instruction[] Instructions;
            private readonly Dictionary<string, byte[]> signatures = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            internal static Program Read(byte[] bytes)
            {
                RequireValid(bytes != null, "Missing original shadow program");
                var result = D3D11ProgramValidator.Validate(bytes); RequireProgram(result.RejectionKind, string.Join("; ", result.Diagnostics));
                var p = new Program(); byte[] code = null;
                for (int i = 0; i < ReadWord(bytes, 28); i++)
                {
                    int offset = checked((int)ReadWord(bytes, 32 + i * 4)), length = checked((int)ReadWord(bytes, offset + 4));
                    string tag = Encoding.ASCII.GetString(bytes, offset, 4); var data = new byte[length]; System.Array.Copy(bytes, offset + 8, data, 0, length);
                    if (tag == "ISGN" || tag == "OSGN") p.signatures.Add(tag, data);
                    if (tag == "SHDR" || tag == "SHEX") { Require(code == null, "Duplicate original shader token stream"); code = data; }
                }
                Require(code != null, "Missing original shader token stream"); p.Version = ReadWord(code, 0);
                var instructions = new List<Instruction>(); int depth = 0;
                for (int cursor = 2; cursor < code.Length / 4;)
                {
                    uint word = ReadWord(code, cursor * 4); int length = checked((int)(word >> 24 & 0x7f)), opcode = (int)(word & 0x7ff);
                    var words = new uint[length]; for (int i = 0; i < length; i++) words[i] = ReadWord(code, (cursor + i) * 4);
                    if (opcode == 21 || opcode == 22 || opcode == 23) depth--;
                    instructions.Add(new Instruction { Index = instructions.Count, Opcode = opcode, Words = words, Depth = depth });
                    if (opcode == 31 || opcode == 48 || opcode == 76) depth++;
                    cursor += length;
                }
                p.Instructions = instructions.ToArray(); return p;
            }
            internal Signature[] Signature(string tag)
            {
                Require(signatures.TryGetValue(tag, out var bytes), "Missing original shadow stage signature");
                int count = checked((int)ReadWord(bytes, 0)); var result = new Signature[count];
                for (int i = 0; i < count; i++)
                {
                    int offset = 8 + i * 24, start = checked((int)ReadWord(bytes, offset)), end = start;
                    while (bytes[end] != 0) end++;
                    result[i] = new Signature { Name = Encoding.ASCII.GetString(bytes, start, end - start), Index = checked((int)ReadWord(bytes, offset + 4)),
                        System = checked((int)ReadWord(bytes, offset + 8)), Type = checked((int)ReadWord(bytes, offset + 12)), Register = checked((int)ReadWord(bytes, offset + 16)), Mask = bytes[offset + 20] };
                }
                return result;
            }
            internal void RequireStraightLineProducer()
            {
                Require(Instructions.Length > 0 && Instructions.Last().Words.SequenceEqual(new[] { 0x100003eu })
                    && !Instructions.Take(Instructions.Length - 1).Any(i => new[] { 2, 3, 6, 10, 13, 18, 19, 21, 22, 23, 31, 48, 62, 76 }.Contains(i.Opcode)),
                    "Original screen producer requires straight-line execution with one final RET");
            }
            internal Instruction Writer(int kind, int register, int component, int before)
            {
                for (int i = before - 1; i >= 0; i--)
                {
                    var instruction = Instructions[i]; int op = instruction.Opcode;
                    if (instruction.Declaration || new[] { 2, 3, 6, 10, 13, 18, 19, 21, 22, 23, 31, 48, 62, 76 }.Contains(op)) continue;
                    int count = op == 38 || op == 77 || op == 78 ? 2 : 1;
                    foreach (var destination in instruction.Arguments(count))
                        if (destination.Kind == kind && destination.Register == register && (destination.Components & 1 << component) != 0)
                        { Require(instruction.Depth == 0, "Original screen proof cannot use a conditional register definition"); return instruction; }
                }
                throw new NotSupportedException("Original screen proof reads an undefined register component");
            }
            internal Definition OutputDefinition(Instruction instruction, int lane)
            {
                Require(instruction.Depth == 0 && !instruction.Saturated, "Original screen output arithmetic is conditional or saturated");
                if (instruction.Opcode != 54) return new Definition { Instruction = instruction, Lane = lane };
                var value = Source(instruction, lane); return Definition(value.Operand, value.Lane, value.Before);
            }
            internal Value Source(Instruction instruction, int lane)
            {
                Require(instruction.Depth == 0 && !instruction.Saturated && instruction.Opcode == 54, "Original screen output requires its measured direct MOV path");
                return new Value { Operand = instruction.Arguments(2)[1], Lane = lane, Before = instruction.Index };
            }
            internal Definition Definition(Operand operand, int lane, int before)
            {
                for (int steps = 0; steps < 32; steps++)
                {
                    Require(operand.Kind == 0 && operand.Static && operand.Modifier == 0, "Original screen arithmetic requires an unmodified static temporary");
                    lane = operand.Component(lane); var writer = Writer(0, operand.Register, lane, before);
                    if (writer.Opcode != 54) return new Definition { Instruction = writer, Lane = lane };
                    var source = Source(writer, lane); operand = source.Operand; lane = source.Lane; before = source.Before;
                }
                throw new NotSupportedException("Original screen MOV chain exceeds its closed proof limit");
            }
            internal string Origin(Operand operand, int lane, int before)
            {
                for (int steps = 0; steps < 32; steps++)
                {
                    Require(operand.Modifier == 0 && operand.Static, "Original screen value uses an unqualified modifier/index");
                    int component = operand.Component(lane);
                    if (operand.Kind == 8 && operand.Indices.Length == 2) return "cb:" + operand.Indices[0].Immediate + ":" + operand.Indices[1].Immediate + ":" + component;
                    Require(operand.Kind == 0, "Original screen value requires a static source temporary/native scalar");
                    var writer = Writer(0, operand.Register, component, before);
                    if (writer.Opcode != 54) return "definition:" + writer.Index + ":" + operand.Register + ":" + component;
                    var source = Source(writer, component); operand = source.Operand; lane = source.Lane; before = source.Before;
                }
                throw new NotSupportedException("Original screen value MOV chain exceeds its closed proof limit");
            }
        }

        private static Operand ReadOperand(uint[] words, ref int cursor)
        {
            RequireValid(cursor < words.Length, "Truncated original shadow proof operand");
            uint token = words[cursor++]; int kind = (int)(token >> 12 & 255), dimensions = (int)(token >> 20 & 3), modifier = 0;
            if ((token & 0x80000000u) != 0)
            {
                RequireValid(cursor < words.Length, "Truncated original shadow proof operand extension");
                uint extension = words[cursor++];
                Require(extension == 0x1u || extension == 0x41u || extension == 0x81u || extension == 0xc1u,
                    "Original shadow proof does not accept chained or unknown operand extensions");
                modifier = (int)(extension >> 6 & 3);
            }
            var indices = new Index[dimensions];
            for (int i = 0; i < dimensions; i++)
            {
                int representation = (int)(token >> (22 + i * 3) & 7);
                Require(representation == 0 || representation == 2 || representation == 3,
                    "Original shadow proof does not accept 64-bit or unknown operand indices");
                RequireValid(representation == 2 || cursor < words.Length, "Truncated original shadow proof operand index");
                var index = new Index { Immediate = representation == 2 ? 0 : words[cursor++] };
                if (representation == 2 || representation == 3) index.Relative = ReadOperand(words, ref cursor);
                indices[i] = index;
            }
            int literals = kind == 4 ? (token & 3) == 1 ? 1 : 4 : 0;
            RequireValid(cursor + literals <= words.Length, "Truncated original shadow proof immediate operand");
            var values = new uint[literals]; for (int i = 0; i < literals; i++) values[i] = words[cursor++];
            return new Operand { Word = token, Kind = kind, Selection = (int)(token >> 2 & 3), Components = (int)(token >> 4 & 255),
                Modifier = modifier, Indices = indices, Literals = values };
        }

        private static uint ReadWord(byte[] bytes, int offset)
            => (uint)bytes[offset] | (uint)bytes[offset + 1] << 8 | (uint)bytes[offset + 2] << 16 | (uint)bytes[offset + 3] << 24;
    }
}
