using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The pinned 2018 AutoLight pixel path samples native cookies and radial
    // attenuation using the unchanged original per-light matrix result.
    internal sealed class LegacyForwardAddLightResourceProfile
    {
        private const string LightTexture = "_LightTexture0", AttenuationTexture = "_LightTextureB0";
        private readonly LegacyForwardAddPixelWorldToLightProfile matrix;
        private readonly string light;
        private readonly Resource[] resources;
        private bool validated;

        private sealed class Resource
        {
            internal string Semantic;
            internal int Slot, Sampler, Dimension, ReadMask;
            internal RuntimeNativeTexturePlan Texture;
        }

        private LegacyForwardAddLightResourceProfile(LegacyForwardAddPixelWorldToLightProfile nativeMatrix, string selectedLight, Resource[] nativeResources)
        { matrix = nativeMatrix; light = selectedLight; resources = nativeResources; }

        internal RuntimeNativeTexturePlan Texture(string semantic)
        {
            var resource = resources.SingleOrDefault(r => r.Semantic == semantic);
            if (resource == null) return null;
            Require(validated, "Original additive light resource lacks its compiled coordinate/result proof");
            return resource.Texture;
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
        {
            Require(validated, "Original additive light resources have not been qualified");
            return new ShaderRuntimeRequirement("OriginalForwardAddLightResources", string.Join("/", resources.Select(r => r.Semantic)),
                string.Join(" ", resources.Select(r => r.Texture.RequiredValue))
                + " Preserve every original program, selector, native group, property/default/renderer override, dependency, fallback, capability flag and additive blend/depth state. Preserve original light/pass/draw scheduling, camera/renderer assignment, timing, attachments and state restoration. This qualification does not supply or admit any native resource/matrix/light producer, object instancing, renderer service, original-reference equivalence or runtime admission.", subshader, pass);
        }

        internal static LegacyForwardAddLightResourceProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
            => CreateCore(record, stage, stereo, cubemap, version, pass, name, properties, null, 0);

        internal static LegacyForwardAddLightResourceProfile CreateWithSourceIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(record, stage, stereo, cubemap, version, pass, name, properties, schema, envelopeVersion);

        private static LegacyForwardAddLightResourceProfile CreateCore(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
        {
            bool globalSourceShape = LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage);
            bool sourceCandidate = LegacyForwardAddPixelWorldToLightProfile.IsRetainedSource(schema, envelopeVersion, record, stage);
            if (stage != 0) return null;
            var textures = Items(record, "m_TextureParams");
            var native = textures.Where(t => name(Number(t, "m_NameIndex")) == LightTexture || name(Number(t, "m_NameIndex")) == AttenuationTexture).ToArray();
            if (native.Length == 0) return null;
            if (!sourceCandidate)
                sourceCandidate = LegacyForwardAddPixelWorldToLightProfile.RetainedAuthoredSource(schema,
                    envelopeVersion, record, stage, stereo, cubemap, version, pass, name, properties) != null;
            if (version != "2018.1.6f1" && !globalSourceShape && !sourceCandidate) return null;
            var globals = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            RequireValid(globals.Length == 1, "Original additive light resources require one complete native/material group");
            var matrix = LegacyForwardAddPixelWorldToLightProfile.CreateWithSourceIfPresent(globals[0], record, stage, stereo, cubemap, version, pass, name, properties,
                schema, envelopeVersion);
            Require(matrix != null, "Original additive light resources lack their closed pixel matrix contract");
            bool retainedSource = matrix.SourceLayout;
            var keys = Items(record, retainedSource && schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            string light = keys.Single(k => k == "POINT" || k == "SPOT" || k == "POINT_COOKIE" || k == "DIRECTIONAL_COOKIE");
            bool attenuation = light == "SPOT" || light == "POINT_COOKIE";
            RequireValid(native.Select(t => name(Number(t, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == native.Length
                && textures.Select(t => Number(t, "m_Index")).Distinct().Count() == textures.Count, "Duplicate original additive light resource/view");
            Require(native.Length == (attenuation ? 2 : 1) && native.Any(t => name(Number(t, "m_NameIndex")) == LightTexture)
                && native.Any(t => name(Number(t, "m_NameIndex")) == AttenuationTexture) == attenuation,
                "Original additive light selector/resource family differs");
            var result = new List<Resource>();
            foreach (var texture in native)
            {
                string semantic = name(Number(texture, "m_NameIndex"));
                int dimension = checked((int)Number(texture, "m_Dim")), slot = checked((int)Number(texture, "m_Index")), sampler = checked((int)Number(texture, "m_SamplerIndex"));
                int expectedDimension = semantic == LightTexture && light == "POINT_COOKIE" ? 4 : 2;
                Require(!properties.ContainsKey(semantic) && !Field(texture, "m_MultiSampled").AsBool && dimension == expectedDimension,
                    "Original additive light resource requires its native non-MS view/ownership");
                Require(slot >= 0 && slot < 128 && sampler >= 0 && sampler < 16, "Original additive light resource binding is invalid");
                int readMask = semantic == AttenuationTexture || light == "POINT" ? 1 : 8;
                string value = "UNFULFILLED exact original Unity " + version + " ForwardAdd " + light + " native " + semantic
                    + " at t" + slot.ToString(CultureInfo.InvariantCulture) + "/s" + sampler.ToString(CultureInfo.InvariantCulture)
                    + ". Retain the original ordinary Float32 " + (dimension == 4 ? "TextureCube" : "Texture2D")
                    + " view, original non-comparison sampler/filtering/addressing/mip/derivative conventions, contents/encoding, orientation, lifetime and selected-light assignment. Preserve every sampled Float32 result word; the compiled lighting consumes "
                    + (readMask == 1 ? "red radial attenuation using dot(original matrix.xyz, original matrix.xyz).rr. "
                        : light == "SPOT" ? "alpha cookie using original matrix.xy/original matrix.w plus exact Float32(0.5), with original positive-z gating. "
                        : light == "POINT_COOKIE" ? "alpha cookie using original matrix.xyz, retaining all cube faces/orientations. "
                        : "alpha cookie using original matrix.xy. ")
                    + "Preserve the original SAMPLE and downstream multiply arithmetic, per-light matrix/coordinate units, native/material/renderer override precedence, source-eye correspondence and original draw timing. No host/URP cookie, reconstructed attenuation, replacement view/sampler, rescaling, color conversion, guessed dimensions, default texture, native producer or runtime admission is supplied. Generic native-resource admission does not fulfill this contract.";
                result.Add(new Resource { Semantic = semantic, Slot = slot, Sampler = sampler, Dimension = dimension, ReadMask = readMask,
                    Texture = new RuntimeNativeTexturePlan(semantic, dimension, value) });
            }
            var cookie = result.Single(r => r.Semantic == LightTexture);
            if (retainedSource) return new LegacyForwardAddLightResourceProfile(matrix, light, result.ToArray());
            if (light == "DIRECTIONAL_COOKIE")
                Require(cookie.Sampler == 1 && new[] { 0, 1, 4 }.Contains(cookie.Slot) || cookie.Sampler == 2 && new[] { 1, 2, 5 }.Contains(cookie.Slot),
                    "Unqualified original directional cookie binding tuple");
            else
            {
                int baseSlot = cookie.Slot - (light == "POINT_COOKIE" ? 1 : 0);
                Require(new[] { 0, 1, 4 }.Contains(baseSlot) && (cookie.Sampler == 1 || cookie.Sampler == 2),
                    "Unqualified original additive light binding tuple");
                if (attenuation)
                {
                    var radial = result.Single(r => r.Semantic == AttenuationTexture);
                    Require(radial.Slot == baseSlot + (light == "SPOT" ? 1 : 0) && radial.Sampler == cookie.Sampler + 1,
                        "Original cookie/radial attenuation binding relationship differs");
                }
            }
            return new LegacyForwardAddLightResourceProfile(matrix, light, result.ToArray());
        }

        internal void ValidateProgram(byte[] originalDxbc)
        {
            validated = false;
            matrix.ValidateProgram(originalDxbc, 0);
            var program = Program.Read(originalDxbc);
            Require(program.Version == 0x40u, "Original additive light resources require their exact SM4 pixel program");
            int firstRow = matrix.MatrixByteOffset / 16;
            var matrixAdd = program.Instructions.Single(i => i.Opcode == 0 && i.AllArguments().Skip(1).Any(o => o.Kind == 8 && o.Static
                && o.Indices.Length == 2 && o.Indices[0].Immediate == 0 && o.Indices[1].Immediate == firstRow + 3));
            foreach (var resource in resources)
            {
                var declarations = program.Instructions.Where(i => i.Opcode == 88 && i.Arguments(1)[0].Register == resource.Slot).ToArray();
                Require(declarations.Length == 1 && declarations[0].Words.SequenceEqual(new[] {
                    resource.Dimension == 4 ? 0x4003058u : 0x4001858u, 0x107000u, (uint)resource.Slot, 0x5555u }),
                    "Original additive light resource declaration differs from its Float32 view");
                var samplers = program.Instructions.Where(i => i.Opcode == 90 && i.Arguments(1)[0].Register == resource.Sampler).ToArray();
                Require(samplers.Length == 1 && samplers[0].Words.SequenceEqual(new[] { 0x300005au, 0x106000u, (uint)resource.Sampler }),
                    "Original additive light resource requires its exact ordinary sampler");
                var samples = program.Instructions.Where(i => !i.Declaration && i.AllArguments().Any(o => o.Kind == 7 && o.Register == resource.Slot)).ToArray();
                Require(samples.Length == 1 && samples[0].Words[0] == 0x9000045u && samples[0].Depth == 0,
                    "Original additive light resource requires its one unconditional ordinary SAMPLE");
                var sample = samples[0]; var args = sample.Arguments(4);
                Require(args[0].Kind == 0 && args[0].Static && args[0].Selection == 0 && args[0].Components == 15 && args[0].Modifier == 0
                    && args[1].Kind == 0 && args[1].Static && args[1].Modifier == 0
                    && args[2].Word == 0x107e46u && args[2].Register == resource.Slot
                    && args[3].Word == 0x106000u && args[3].Register == resource.Sampler,
                    "Original additive light sample source/result/resource/sampler differs");
                if (resource.ReadMask == 1) ProveRadius(program, args[1], sample.Index, matrixAdd);
                else if (light == "SPOT") ProveProjection(program, args[1], sample.Index, matrixAdd);
                else for (int lane = 0; lane < (resource.Dimension == 4 ? 3 : 2); lane++)
                    Require(MatrixOrigin(program, args[1], lane, sample.Index, matrixAdd, lane), "Original cookie coordinate differs from its native matrix result");
                ProveResult(program, sample, resource);
            }
            validated = true;
        }

        private bool MatrixOrigin(Program program, Operand operand, int lane, int before, Instruction matrixAdd, int matrixLane)
        {
            var definition = program.Definition(operand, lane, before);
            return definition.Instruction.Index == matrixAdd.Index && definition.Lane == matrix.ResultLane(matrixLane);
        }

        private void ProveRadius(Program program, Operand coordinate, int before, Instruction matrixAdd)
        {
            var x = program.Definition(coordinate, 0, before); var y = program.Definition(coordinate, 1, before);
            Require(x.Instruction.Index == y.Instruction.Index && x.Lane == y.Lane && x.Instruction.Words[0] == 0x7000010u,
                "Original radial attenuation requires its exact replicated DP3");
            var args = x.Instruction.Arguments(3);
            for (int source = 1; source < 3; source++) for (int lane = 0; lane < 3; lane++)
                Require(MatrixOrigin(program, args[source], lane, x.Instruction.Index, matrixAdd, lane),
                    "Original radial attenuation differs from dot(native matrix.xyz,native matrix.xyz)");
        }

        private void ProveProjection(Program program, Operand coordinate, int before, Instruction matrixAdd)
        {
            for (int lane = 0; lane < 2; lane++)
            {
                var add = program.Definition(coordinate, lane, before);
                Require(add.Instruction.Words[0] == 0xa000000u, "Original spot cookie requires its exact projection ADD");
                var args = add.Instruction.Arguments(3);
                Require(args[2].Literal(add.Lane, 0x3f000000u), "Original spot cookie requires exact Float32(0.5)");
                var div = program.Definition(args[1], add.Lane, add.Instruction.Index);
                Require(div.Instruction.Words[0] == 0x700000eu, "Original spot cookie requires its exact projection DIV");
                var projected = div.Instruction.Arguments(3);
                Require(MatrixOrigin(program, projected[1], div.Lane, div.Instruction.Index, matrixAdd, lane)
                    && MatrixOrigin(program, projected[2], div.Lane, div.Instruction.Index, matrixAdd, 3),
                    "Original spot cookie xy/w coordinate differs from its native matrix result");
            }
        }

        private static void ProveResult(Program program, Instruction sample, Resource resource)
        {
            int register = sample.Arguments(4)[0].Register, live = 15, reads = 0;
            for (int index = sample.Index + 1; index < program.Instructions.Length; index++)
            {
                var instruction = program.Instructions[index]; if (instruction.Declaration) continue;
                if (instruction.Opcode == 31 || instruction.Opcode == 48)
                    Require(!program.Source.ClobbersTemporary(index, register, live),
                        "Original light sample result crosses an opaque temporary write");
                var args = instruction.AllArguments();
                int destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                foreach (var operand in args)
                    RequireIndependentIndices(program, operand, instruction.Index, sample, register);
                for (int operand = destinations; operand < args.Length; operand++)
                {
                    var source = args[operand];
                    if (source.Kind != 0 || source.Register != register) continue;
                    int mask = program.ReadMask(instruction, operand) & live;
                    if (mask == 0) continue;
                    Require(source.Static && source.Modifier == 0 && source.Selection == 2 && mask == resource.ReadMask
                        && instruction.Depth == 0 && instruction.Words[0] == 0x7000038u,
                        "Original light sample result differs from its scalar attenuation/cookie MUL");
                    if (reads == 0) ProveFirstConsumer(program, sample, instruction, source);
                    reads++;
                }
                foreach (var destination in args.Take(destinations))
                    if (destination.Kind == 0 && destination.Register == register && instruction.Depth == 0) live &= ~destination.Components;
                if (live == 0) break;
            }
            Require(reads > 0, "Original light sample lacks its measured scalar consumer");
        }

        private static void ProveFirstConsumer(Program program, Instruction sample, Instruction consumer, Operand scalar)
        {
            Require(program.Writer(0, scalar.Register, scalar.Component(0), consumer.Index).Index == sample.Index,
                "Original light scalar consumer does not reach its exact source SAMPLE definition");
            for (int index = sample.Index + 1; index <= consumer.Index; index++)
            {
                var instruction = program.Instructions[index];
                Require(!instruction.Declaration && instruction.Depth == 0 && !NoDestination(instruction.Opcode),
                    "Original light sample consumer crosses an unqualified control-flow or declaration boundary");
            }
        }

        private static void RequireIndependentIndices(Program program, Operand operand, int before, Instruction sample, int register)
        {
            foreach (var index in operand.Indices)
            {
                var relative = index.Relative;
                if (relative == null) continue;
                Require(relative.Kind != 0 || relative.Register != register
                    || program.Writer(0, register, relative.Component(0), before).Index != sample.Index,
                    "Original light sample cannot feed relative addressing");
                RequireIndependentIndices(program, relative, before, sample, register);
            }
        }

        private static bool NoDestination(int opcode)
            => new[] { 2, 3, 6, 10, 13, 18, 19, 21, 22, 23, 31, 48, 62, 76 }.Contains(opcode);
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
            internal DxbcFormat.WordView Literals;
            internal bool Static => Indices.All(i => i.Relative == null);
            internal int Register => Indices.Length == 1 && Static ? checked((int)Indices[0].Immediate) : -1;
            internal int Component(int lane) => Selection == 2 ? Components : Selection == 1 ? Components >> (lane * 2) & 3 : lane;
            internal bool Literal(int lane, uint word) => Kind == 4 && Modifier == 0 && Literals.Length > 0 && Literals[Literals.Length == 1 ? 0 : lane] == word;
        }
        private sealed class Instruction
        {
            internal int Index, Opcode, Depth;
            internal DxbcFormat.WordView Words;
            internal bool Saturated => (Words[0] & 0x2000u) != 0;
            internal bool Declaration => Opcode == 88 || Opcode == 89 || Opcode == 90 || Opcode >= 92 && Opcode <= 106;
            internal Operand[] ParsedArguments;
            internal Operand[] Arguments(int count)
            {
                RequireValid(count >= 0 && count <= ParsedArguments.Length, "Original additive light proof operand count differs");
                return count == ParsedArguments.Length ? ParsedArguments : ParsedArguments.Take(count).ToArray();
            }
            internal Operand[] AllArguments() => ParsedArguments;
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
            internal LegacyForwardAddProofProgram.Decoded Source;
            private ProgramRetargetingPlan readPlan;

            internal int ReadMask(Instruction instruction, int operand)
                => D3D11ProgramRetargeter.ReadMask(Source.Instructions[instruction.Index], operand, readPlan);
            internal static Program Read(byte[] bytes)
            {
                RequireValid(bytes != null, "Missing original additive light program");
                var result = D3D11ProgramValidator.Validate(bytes); RequireProgram(result.RejectionKind, string.Join("; ", result.Diagnostics));
                var p = new Program(); byte[] code = null;
                for (int i = 0; i < ReadWord(bytes, 28); i++)
                {
                    int offset = checked((int)ReadWord(bytes, 32 + i * 4)), length = checked((int)ReadWord(bytes, offset + 4));
                    string tag = Encoding.ASCII.GetString(bytes, offset, 4); var data = new byte[length]; System.Array.Copy(bytes, offset + 8, data, 0, length);
                    if (tag == "SHDR" || tag == "SHEX") { Require(code == null, "Duplicate original shader token stream"); code = data; }
                }
                Require(code != null, "Missing original shader token stream"); p.Version = ReadWord(code, 0);
                var instructions = new List<Instruction>(); int depth = 0;
                p.Source = LegacyForwardAddProofProgram.Decode(code);
                var textures = p.Source.Instructions.Where(instruction => instruction.Opcode == 88).Select(instruction =>
                {
                    int slot = checked((int)instruction.Operands[0].Indices[0].Immediate);
                    int dimension = (int)(instruction.Words[0] >> 11 & 31);
                    Require(dimension == 3 || dimension == 5 || dimension == 6 || dimension == 8,
                        "Original additive light read proof requires its supported original resource view");
                    return dimension == 8 ? TextureSlot.ForOriginalTexture2DArray(slot) : new TextureSlot(slot, dimension);
                }).ToArray();
                p.readPlan = new ProgramRetargetingPlan(0, new ConstantBufferSlot[0], textures, new int[0],
                    new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false);
                foreach (var source in p.Source.Instructions)
                {
                    int opcode = source.Opcode;
                    if (opcode == 21 || opcode == 22 || opcode == 23) depth--;
                    instructions.Add(new Instruction { Index = instructions.Count, Opcode = opcode, Words = source.Words,
                        Depth = depth, ParsedArguments = source.Operands.Select(OperandFrom).ToArray() });
                    if (opcode == 31 || opcode == 48 || opcode == 76) depth++;
                }
                p.Instructions = instructions.ToArray(); return p;
            }
            internal Instruction Writer(int kind, int register, int component, int before)
            {
                for (int i = before - 1; i >= 0; i--)
                {
                    var instruction = Instructions[i]; int op = instruction.Opcode;
                    if (op == 21 || op == 22)
                    {
                        int opener = Source.Flow.Ends[i];
                        Require(!Source.ClobbersTemporary(opener, register, 1 << component),
                            "Original additive light proof crosses an opaque temporary write");
                        i = opener;
                        continue;
                    }
                    if (instruction.Declaration || NoDestination(op)) continue;
                    int count = op == 38 || op == 77 || op == 78 ? 2 : 1;
                    foreach (var destination in instruction.Arguments(count))
                        if (destination.Kind == kind && destination.Register == register && (destination.Components & 1 << component) != 0)
                        { Require(instruction.Depth == 0, "Original additive light proof cannot use a conditional register definition"); return instruction; }
                }
                throw new NotSupportedException("Original additive light proof reads an undefined register component");
            }
            internal Definition Definition(Operand operand, int lane, int before)
            {
                for (int steps = 0; steps < 32; steps++)
                {
                    Require(operand.Kind == 0 && operand.Static && operand.Modifier == 0, "Original additive light arithmetic requires an unmodified static temporary");
                    lane = operand.Component(lane); var writer = Writer(0, operand.Register, lane, before);
                    if (writer.Opcode != 54) return new Definition { Instruction = writer, Lane = lane };
                    Require(!writer.Saturated, "Original light coordinate MOV cannot saturate"); operand = writer.Arguments(2)[1]; before = writer.Index;
                }
                throw new NotSupportedException("Original additive light MOV chain exceeds its closed proof limit");
            }
        }

        private static Operand OperandFrom(D.Operand source)
            => new Operand { Word = source.Words[0], Kind = source.Kind, Selection = source.Selection,
                Components = source.Components, Modifier = source.Modifier, Literals = source.Literals,
                Indices = source.Indices.Select(index => new Index { Immediate = index.Immediate,
                    Relative = index.Relative == null ? null : OperandFrom(index.Relative) }).ToArray() };

        private static uint ReadWord(byte[] bytes, int offset)
            => (uint)bytes[offset] | (uint)bytes[offset + 1] << 8 | (uint)bytes[offset + 2] << 16 | (uint)bytes[offset + 3] << 24;
    }
}
