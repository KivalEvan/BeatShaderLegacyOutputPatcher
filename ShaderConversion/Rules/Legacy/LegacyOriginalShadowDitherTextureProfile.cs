using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The native mask remains an ordinary Texture3D. The two authored coverage
    // programs are distinct from Standard alpha and the existing dither families.
    internal sealed class LegacyOriginalShadowDitherTextureProfile
    {
        private readonly bool animated;
        internal RuntimeNativeTexturePlan Texture { get; }

        private LegacyOriginalShadowDitherTextureProfile(bool animated, string version)
        {
            this.animated = animated;
            int slot = animated ? 1 : 0;
            Texture = new RuntimeNativeTexturePlan("_DitherMaskLOD", 3,
                "UNFULFILLED exact original Unity " + version + " shadow-draw _DitherMaskLOD ordinary Float4 Texture3D at t" + slot + "/s" + slot
                + ". Preserve the original 4x4x16 mask texels/alpha encoding, native SRV dimension/format/mips, ordinary sampler filtering/addressing, resource assignment and lifetime, property precedence, shadow viewport/pixel phase and attachments. Retain the original sample at float3(SV_POSITION.xy*0.25, original authored coverage*0.9375), alpha-channel read and discard(alphaRef-0.01); no generated pattern, replacement alpha, comparison texture, array retarget, native producer or runtime admission is supplied.");
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalAuthoredShadowDitherTexture", "_DitherMaskLOD", Texture.RequiredValue
                + (animated
                    ? " Preserve original _MainTexture t0/s0 and its authored transform, line/noise arithmetic, _LineWidth/_LineSpeed/_LineIntensity/_GlowIntensity values and exact original _Time.y from the complete native UnityPerCamera group. No host clock or alpha reconstruction is equivalent. "
                    : " Preserve the exact authored Float32 _AlphaGlow word at original $Globals byte124 and its original property range/default/renderer overrides; do not clamp, remap or substitute _Glow. ")
                + "Keep every complete original native/material group and unread field/padding, property tree, dependency/fallback pointer, selector, program/index, capability flag, pass state, culling/depth/blend state and schedule. The paired original normal-offset vertex retains its actual light position/bias/object matrices and current shadow light/face/slice VP, never viewer-eye projections. Require original source-eye/shadow-destination agreement for SPI eye/layer selection; eye layers are not face/cascade selectors. This fragment has no camera/VP/eye read and retains original UV producer/interpolation and zero color without SV_Depth. Original per-light draw, source values, resources/targets, update/lifetime and native delivery remain independently required and unfulfilled. Static records do not prove object instancing. No renderer service, provider or runtime admission is supplied.", subshader, pass);

        internal static bool IsPresent(AssetTypeValueField pass, string version, Func<long, string> name)
            => Identify(pass, version, name).HasValue;

        internal static LegacyOriginalShadowDitherTextureProfile CreateIfPresent(AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pristinePass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            var family = Identify(pristinePass, version, name);
            if (!family.HasValue || stage != 0) return null;
            Require(!cubemap, "Original authored shadow dither cannot use a viewer cubemap draw");
            RequireCohort(pristinePass, family.Value, name, properties);
            int selector = Selector(record, stage, family.Value, name);
            Require(((selector & 1) != 0) == stereo, "Original authored shadow dither source stereo differs");
            RequireRecord(record, stage, stereo, (selector & 2) != 0, family.Value, name);
            return new LegacyOriginalShadowDitherTextureProfile(family.Value, version);
        }

        // The coordinator must invoke this on its untouched source pass before
        // exposing the texture descriptor or appending any converted records.
        internal static void ValidateOriginalPassIfPresent(AssetTypeValueField pristinePass, string version, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, Func<long, byte[]> originalDxbc)
        {
            var family = Identify(pristinePass, version, name);
            if (!family.HasValue) return;
            RequireCohort(pristinePass, family.Value, name, properties);
            var fragments = Items(Field(pristinePass, "progFragment"), "m_SubPrograms");
            foreach (var vertex in Items(Field(pristinePass, "progVertex"), "m_SubPrograms"))
            {
                int selector = Selector(vertex, 1, family.Value, name);
                var fragment = fragments.Single(f => Selector(f, 0, family.Value, name) == selector);
                bool stereo = (selector & 1) != 0, cube = (selector & 2) != 0;
                var vertexPlan = RequireRecord(vertex, 1, stereo, cube, family.Value, name);
                var fragmentPlan = RequireRecord(fragment, 0, stereo, cube, family.Value, name);
                byte[] vs = originalDxbc(Number(vertex, "m_BlobIndex")), ps = originalDxbc(Number(fragment, "m_BlobIndex"));
                ValidateVertex(vs, vertexPlan, stereo, cube);
                ValidateFragment(ps, fragmentPlan, family.Value);
                var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vs, vertexPlan, ps, fragmentPlan);
                RequireProgram(link.RejectionKind, "Original authored shadow dither producer: " + string.Join("; ", link.Diagnostics));
            }
        }

        private static bool? Identify(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            if (version != "2019.3.15f1" && version != "2019.3.1f1") return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) return null;
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            if (!fragments.Any(r => Items(r, "m_TextureParams").Any(t => name(Number(t, "m_NameIndex")) == "_DitherMaskLOD"))) return null;
            bool Has(string semantic) => fragments.Any(r => Items(r, "m_ConstantBuffers").Any(b => name(Number(b, "m_NameIndex")) == "$Globals"
                && Items(b, "m_VectorParams").Any(f => name(Number(f, "m_NameIndex")) == semantic)));
            if (Has("_AlphaGlow")) return false;
            if (version == "2019.3.15f1" && Has("_LineWidth") && Has("_GlowIntensity")) return true;
            return null;
        }

        private static void RequireCohort(AssetTypeValueField pass, bool animated, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0),
                "Unqualified original authored shadow dither pristine stage/capability cohort");
            Require(!properties.ContainsKey("_DitherMaskLOD") && !properties.ContainsKey("_DitherMaskLOD_ST")
                && !properties.ContainsKey("_DitherMaskLOD_TexelSize"), "Original shadow dither cannot become authored material data");
            string[] names = animated
                ? new[] { "_Color", "_CustomColors", "_MainTexture", "_GlowIntensity", "_LineWidth", "_LineSpeed", "_LineIntensity", "_ChromaSmearIntensity", "_NoiseScale", "_NoiseTimeSpeed", "_NoiseIntensity", "_texcoord", "__dirty" }
                : new[] { "_CullMode", "_CustomColors", "_Color", "_Glow", "_AlphaGlow", "_UseTextureinstatofColor", "_ColorTexture", "_ColorTextureMovement", "_texcoord", "__dirty" };
            int[] types = animated ? new[] { 0, 2, 4, 2, 2, 2, 2, 2, 2, 2, 3, 4, 2 } : new[] { 2, 2, 0, 2, 3, 2, 4, 1, 4, 2 };
            Require(properties.Count == names.Length && names.Select((n, i) => properties.TryGetValue(n, out var p) && Number(p, "m_Type") == types[i]).All(v => v),
                "Unqualified original authored shadow dither property family");
            Require(Number(Field(properties[animated ? "_MainTexture" : "_ColorTexture"], "m_DefTexture"), "m_TexDim") == 2,
                "Original authored shadow texture must retain Texture2D property dimension");
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms"); var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            int[] expected = animated ? new[] { 0, 1, 2, 3 } : new[] { 0, 1, 6, 7, 2, 3, 4, 5 };
            Require(vertices.Count == expected.Length && fragments.Count == expected.Length
                && vertices.Select(v => Selector(v, 1, animated, name)).SequenceEqual(expected)
                && fragments.Select(f => Selector(f, 0, animated, name)).SequenceEqual(expected),
                "Unqualified original authored shadow dither paired selector order");
            var indices = vertices.Concat(fragments).Select(r => Number(r, "m_BlobIndex")).ToArray();
            RequireValid(indices.Distinct().Count() == indices.Length && indices.Select((v, i) => v == indices[0] + i).All(v => v),
                "Original authored shadow dither program indices must remain distinct and consecutive");
            foreach (var pair in new[] { Tuple.Create(vertices, 1), Tuple.Create(fragments, 0) })
                foreach (var record in pair.Item1)
                {
                    int selector = Selector(record, pair.Item2, animated, name);
                    RequireRecord(record, pair.Item2, (selector & 1) != 0, (selector & 2) != 0, animated, name);
                }
        }

        private static int Selector(AssetTypeValueField record, int stage, bool animated, Func<long, string> name)
        {
            var global = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            bool stereo = global.Contains("UNITY_SINGLE_PASS_STEREO"), cube = global.Contains("SHADOWS_CUBE");
            Require(global.SequenceEqual(new[] { cube ? "SHADOWS_CUBE" : "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }
                    .Concat(stereo ? new[] { "UNITY_SINGLE_PASS_STEREO" } : new string[0]))
                && (animated ? local.Length == 0 : local.SequenceEqual(new string[0]) || local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" })),
                "Unqualified original authored shadow dither selectors");
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                && Number(record, "m_ShaderHardwareTier") == 3 && Items(record, "m_Samplers").Count == 0
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }.All(k => Items(record, k).Count == 0),
                "Unqualified original authored shadow dither target or loose resource");
            var channels = Field(record, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (stage == 1 ? 255 : 0)
                && Items(channels, "m_Channels").Select(c => Number(c, "source") + ":" + Number(c, "target"))
                    .SequenceEqual(stage == 1 ? new[] { "0:0", "1:1", "4:5" } : new string[0]),
                "Unqualified original authored shadow dither source channels");
            return (stereo ? 1 : 0) | (cube ? 2 : 0) | (local.Length == 0 ? 0 : 4);
        }

        private sealed class BufferContract
        {
            internal readonly string Name;
            internal readonly int Size;
            internal readonly RuntimeBufferParameter[] Fields;
            internal readonly int[] Masks;
            internal BufferContract(string name, int size, RuntimeBufferParameter[] fields, params Tuple<int, int>[] reads)
            {
                Name = name; Size = size; Fields = fields; Masks = new int[size / 16];
                foreach (var read in reads) Masks[read.Item1] = read.Item2;
            }
        }

        private static BufferContract[] Buffers(int stage, bool stereo, bool cube, bool animated)
        {
            if (stage == 0)
                return animated ? new[] {
                    new BufferContract("$Globals", 144, new[] { new RuntimeBufferParameter("_MainTexture_ST", 80, 4),
                        new RuntimeBufferParameter("_LineWidth", 100, 1), new RuntimeBufferParameter("_LineSpeed", 104, 1),
                        new RuntimeBufferParameter("_LineIntensity", 108, 1), new RuntimeBufferParameter("_GlowIntensity", 128, 1) },
                        Tuple.Create(5,15), Tuple.Create(6,14), Tuple.Create(8,1)),
                    new BufferContract("UnityPerCamera", stereo ? 128 : 144, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, Tuple.Create(0,2))
                } : new[] { new BufferContract("$Globals", 128, new[] { new RuntimeBufferParameter("_AlphaGlow", 124, 1) }, Tuple.Create(7,8)) };
            var result = new List<BufferContract> {
                new BufferContract("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0",0,4) }, Tuple.Create(0,15)),
                new BufferContract("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias",80,4) }, Tuple.Create(5,cube ? 6 : 7)),
                new BufferContract("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_ObjectToWorld",0,4,matrixRows:4),
                    new RuntimeBufferParameter("unity_WorldToObject",64,4,matrixRows:4) }, Tuple.Create(0,15), Tuple.Create(1,15),
                    Tuple.Create(2,15), Tuple.Create(3,15), Tuple.Create(4,7), Tuple.Create(5,7), Tuple.Create(6,7))
            };
            result.Add(stereo
                ? new BufferContract("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoMatrixVP",384,4,matrixRows:4,arrayCount:2) },
                    Enumerable.Range(24,8).Select(r => Tuple.Create(r,15)).ToArray())
                : new BufferContract("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP",272,4,matrixRows:4) },
                    Enumerable.Range(17,4).Select(r => Tuple.Create(r,15)).ToArray()));
            if (stereo) result.Add(new BufferContract("UnityStereoEyeIndex",16,
                new[] { new RuntimeBufferParameter("unity_StereoEyeIndex",0,1,numericType:UnityShaderNumericType.Int32) },Tuple.Create(0,1)));
            return result.ToArray();
        }

        private static ProgramRetargetingPlan RequireRecord(AssetTypeValueField record, int stage, bool stereo, bool cube, bool animated,
            Func<long, string> name)
        {
            var specs = Buffers(stage, stereo, cube, animated); var groups = Items(record,"m_ConstantBuffers"); var bindings = Items(record,"m_ConstantBufferBindings");
            Require(groups.Select(g => name(Number(g,"m_NameIndex"))).SequenceEqual(specs.Select(s => s.Name)) && bindings.Count == specs.Length,
                "Unqualified original authored shadow dither complete buffer order or binding count");
            for (int i = 0; i < specs.Length; i++)
            {
                var spec = specs[i]; var group = groups[i]; var vectors = Items(group,"m_VectorParams"); var matrices = Items(group,"m_MatrixParams");
                Require(Number(group,"m_Size") == spec.Size && Items(group,"m_StructParams").Count == 0
                    && vectors.Select(v => name(Number(v,"m_NameIndex"))).SequenceEqual(spec.Fields.Where(f => f.MatrixRows == 0).Select(f => f.Semantic))
                    && matrices.Select(v => name(Number(v,"m_NameIndex"))).SequenceEqual(spec.Fields.Where(f => f.MatrixRows != 0).Select(f => f.Semantic)),
                    "Unqualified original authored shadow dither complete buffer declaration: " + spec.Name);
                foreach (var field in spec.Fields)
                {
                    var actual = vectors.Concat(matrices).Single(f => name(Number(f,"m_NameIndex")) == field.Semantic);
                    Require(Number(actual,"m_Index") == field.ByteOffset && Number(actual,"m_Type") == (int)field.NumericType
                        && Number(actual,"m_ArraySize") == field.ArrayCount
                        && Number(actual,field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows),
                        "Unqualified original authored shadow dither field tuple: " + field.Semantic);
                }
                var bound = bindings.Where(b => Number(b,"m_NameIndex") == Number(group,"m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0],"m_Index") == i,"Unqualified original authored shadow dither buffer slot");
            }
            var textures = Items(record,"m_TextureParams");
            int count = stage == 1 ? 0 : animated ? 2 : 1;
            Require(textures.Count == count,"Unqualified original authored shadow dither resource count");
            for (int i = 0; i < count; i++)
            {
                bool dither = !animated || i == 1; var t = textures[i];
                Require(name(Number(t,"m_NameIndex")) == (dither ? "_DitherMaskLOD" : "_MainTexture")
                    && Number(t,"m_Index") == i && Number(t,"m_SamplerIndex") == i && Number(t,"m_Dim") == (dither ? 3 : 2)
                    && !Field(t,"m_MultiSampled").AsBool,"Unqualified original authored shadow dither texture/sampler tuple");
            }
            return new ProgramRetargetingPlan(stage, specs.Select((s,i) => new ConstantBufferSlot(i,s.Size/16,s.Masks)),
                textures.Select((t,i) => new TextureSlot(i, !animated || i == 1 ? 5 : 3)),textures.Select(t => (int)Number(t,"m_SamplerIndex")),
                stage == 1 && stereo ? new[] { new BufferScalarLocation(4,0,0) } : new BufferScalarLocation[0],
                stage == 1 && stereo ? (int?)3 : null, stage == 1 && stereo ? new[] { new StereoRowMapping(24,8,32) } : new StereoRowMapping[0],false,stereo);
        }

        private static D.Section[] Sections(byte[] source)
        {
            RequireValid(source != null,"Missing original authored shadow dither program");
            var check = D3D11ProgramValidator.Validate(source);
            RequireProgram(check.RejectionKind,"Original authored shadow dither program: " + string.Join("; ",check.Diagnostics));
            return D.ParseContainer(source);
        }

        private static void ValidateVertex(byte[] source, ProgramRetargetingPlan plan, bool stereo, bool cube)
        {
            var sections = Sections(source); var code = DxbcProgramModel.ShaderSection(sections); var shader = D.DecodeShader(code.Data);
            var input = D.DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data); var output = D.DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            Require(input.Count(s => s.Name == "TEXCOORD" && s.SemanticIndex == 0 && s.ComponentType == 3 && s.SystemValue == 0
                && s.Register == 3 && s.Mask == 15 && s.UsedMask == 3) == 1
                && output.Count(s => s.Name == "TEXCOORD" && s.SemanticIndex == 1 && s.ComponentType == 3 && s.SystemValue == 0
                    && s.Register == 1 && s.Mask == 3 && s.UsedMask == 12) == 1,
                "Original authored shadow dither UV signatures differ");
            Require(shader.Instructions.Count(i => i.Opcode == D.DclInput && i.Words.SequenceEqual(new[] { 0x300005fu,0x101032u,3u })) == 1
                && shader.Instructions.Count(i => i.Opcode == D.DclOutput && i.Words.SequenceEqual(new[] { 0x3000065u,0x102032u,1u })) == 1,
                "Original authored shadow dither UV declarations differ");
            uint[] expected = { 0x5000036u,0x102032u,1u,0x101046u,3u };
            var writes = shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode) && i.Operands.Length > 0
                && i.Operands[0].Kind == D.Output && i.Operands[0].Indices[0].Immediate == 1).ToArray();
            Require(writes.Length == 1 && writes[0].Words.SequenceEqual(expected),"Original authored shadow dither requires its sole unmodified UV MOV");
            var uvReads = shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode)).SelectMany(i => i.Operands.SelectMany(o => o.Walk()))
                .Where(o => o.Kind == D.Input && o.Indices.Length == 1 && o.Indices[0].Immediate == 3).ToArray();
            Require(uvReads.Length == 1 && uvReads[0] == writes[0].Operands[1],
                "Original authored shadow dither UV input must have only its independent copy consumer");
            var native = D3D11RemainingShadowCasterContract.Validate(source,plan,RemainingShadowCasterFamily.TransparencyDither,stereo,cube);
            RequireProgram(native.RejectionKind,"Original authored shadow dither normal-offset vertex: " + string.Join("; ",native.Diagnostics));
        }

        private static void ValidateFragment(byte[] source, ProgramRetargetingPlan plan, bool animated)
        {
            var sections = Sections(source); var shader = D.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            int[] ops = animated ? new[] { 89,89,90,90,88,88,100,98,101,104,56,15,77,56,26,56,50,50,77,14,49,55,56,50,69,56,56,56,69,0,49,13,54,62 }
                : new[] { 89,90,88,100,101,104,56,56,69,0,49,13,54,62 };
            Require(shader.Version == 0x40u && shader.Instructions.Select(i => i.Opcode).SequenceEqual(ops),
                "Unqualified original authored shadow dither fragment sequence");
            var input = D.DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data); var output = D.DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            Require(input.Length == 3 && Signature(input[0],"SV_POSITION",0,1,0,15,3) && Signature(input[1],"TEXCOORD",1,0,1,3,animated ? 3 : 0)
                && Signature(input[2],"TEXCOORD",2,0,2,7,0) && output.Length == 1 && Signature(output[0],"SV_Target",0,0,0,15,0),
                "Unqualified original authored shadow dither fragment interpolation/output");
            var declarations = shader.Instructions.Where(i => i.Opcode == D.DclCb).ToArray();
            Require(declarations.Length == (animated ? 2 : 1) && declarations[0].Words.SequenceEqual(new[] { 0x4000059u,0x208e46u,0u,animated ? 9u : 8u })
                && (!animated || declarations[1].Words.SequenceEqual(new[] { 0x4000059u,0x208e46u,1u,1u })),
                "Unqualified original authored shadow dither static group declaration");
            var reads = plan.Buffers.ToDictionary(b => b.Register,b => new int[b.Rows]);
            foreach (var instruction in shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode)))
            for (int j = 0; j < instruction.Operands.Length; j++)
            {
                var o = instruction.Operands[j];
                Require(o.Indices.All(i => i.Relative == null),"Original authored shadow dither fragment requires static operands");
                if (o.Kind != D.Cb) continue;
                Require(o.Indices.Length == 2 && reads.TryGetValue((int)o.Indices[0].Immediate,out var mask) && o.Indices[1].Immediate < mask.Length,
                    "Original authored shadow dither source read leaves its group");
                reads[(int)o.Indices[0].Immediate][(int)o.Indices[1].Immediate] |= ReadMask(instruction,j);
            }
            Require(plan.Buffers.All(b => reads[b.Register].SequenceEqual(b.ReadableMasks)),"Original authored shadow dither exact field-read closure differs");
            int start = animated ? 26 : 6;
            uint[] xy = { 0xa000038u,0x100032u,0u,0x101046u,0u,0x4002u,0x3e800000u,0x3e800000u,0u,0u };
            uint[] z = animated ? new[] { 0x7000038u,0x100042u,0u,0x10000au,0u,0x4001u,0x3f700000u }
                : new[] { 0x8000038u,0x100042u,0u,0x20803au,0u,7u,0x4001u,0x3f700000u };
            uint[][] kernel = { animated ? z : xy, animated ? xy : z,
                new[] { 0x9000045u,0x1000f2u,0u,0x100246u,0u,0x107e46u,animated ? 1u : 0u,0x106000u,animated ? 1u : 0u },
                new[] { 0x7000000u,0x100012u,0u,0x10003au,0u,0x4001u,0xbc23d70au },
                new[] { 0x7000031u,0x100012u,0u,0x10000au,0u,0x4001u,0u },
                new[] { 0x304000du,0x10000au,0u },
                new[] { 0x8000036u,0x1020f2u,0u,0x4002u,0u,0u,0u,0u },new[] { 0x100003eu } };
            Require(shader.Instructions.Skip(start).Select(i => i.Words).Zip(kernel,(a,b) => a.SequenceEqual(b)).All(v => v)
                && shader.Instructions.Length-start == kernel.Length,"Original authored shadow dither sample/alpha/discard kernel differs");
            if (animated) Require(shader.Instructions[25].Words.SequenceEqual(new[] { 0x8000038u,0x100012u,0u,0x10003au,0u,0x20800au,0u,8u }),
                "Original animated shadow dither coverage must retain its authored texture-alpha multiplication");
        }

        private static bool Signature(D.SignatureElement s,string name,uint semantic,uint system,uint register,int mask,int used)
            => s.Name == name && s.SemanticIndex == semantic && s.SystemValue == system && s.ComponentType == 3
                && s.Register == register && s.Mask == mask && s.UsedMask == used;

        private static int ReadMask(D.Instruction instruction,int index)
        {
            var o = instruction.Operands[index];
            if (o.Selection == 2) return 1 << o.Components;
            Require(o.Selection == 1,"Original authored shadow dither requires source swizzles");
            int active = instruction.Opcode == 13 ? 1 : instruction.Opcode == 15 ? 3 : instruction.Operands[0].Kind == D.Null ? 0 : instruction.Operands[0].Components;
            if (instruction.Opcode == 77) active |= instruction.Operands[1].Kind == D.Null ? 0 : instruction.Operands[1].Components;
            int result = 0; for (int lane=0;lane<4;lane++) if ((active & 1<<lane) != 0) result |= 1 << (o.Components >> (2*lane) & 3);
            return result;
        }
    }
}
