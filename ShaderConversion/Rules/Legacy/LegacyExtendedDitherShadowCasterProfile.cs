using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The two measured material packings share the original normal-offset shadow vertex contract.
    internal sealed class LegacyExtendedDitherShadowCasterProfile
    {
        private static readonly string[] GlowRemapKeywords = { "_GLOWREMAPMULTIPLIER_X1", "_GLOWREMAPMULTIPLIER_X5", "_GLOWREMAPMULTIPLIER_X10", "_GLOWREMAPMULTIPLIER_X20" };
        private readonly string version, prefix;
        private readonly bool glow, stereo, cube;
        private readonly int stage;
        private ProgramRetargetingPlan sourcePlan;
        private RuntimeNativeTexturePlan dither;
        private readonly Dictionary<string, int[]> masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        internal bool StereoView => false;
        internal bool StereoViewProjection => stereo && stage == 1;
        internal bool StereoScaleOffset => false;
        internal bool StereoCameraPosition => false;
        internal IReadOnlyList<int> ReadableMasks(string buffer) => masks[buffer];
        internal RuntimeNativeTexturePlan Texture(string semantic) => semantic == "_DitherMaskLOD" ? dither : null;
        internal static bool IsPresent(AssetTypeValueField pass, string version, Func<long, string> name) => Identify(pass, version, name).HasValue;

        private LegacyExtendedDitherShadowCasterProfile(bool glow, string version, int stage, bool stereo, bool cube)
        {
            this.glow = glow; this.version = version; this.stage = stage; this.stereo = stereo; this.cube = cube;
            prefix = "_ShaderConversion_ExtendedDitherShadow_" + version.Replace('.', '_') + (glow ? "_Glow" : "_Trail")
                + (cube ? "_CubeDepth" : "_Depth") + (stereo ? "_Spi" : "_Mono");
        }

        internal static LegacyExtendedDitherShadowCasterProfile CreateIfPresent(AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            var family = Identify(pass, version, name);
            if (!family.HasValue) return null;
            Require(!cubemap && (stage == 0 || stage == 1), "Unqualified extended dither shadow stage or camera cubemap mode");
            var remaps = RequireCohort(pass, version, family.Value, name, properties);
            int selector = Selector(record, stage, family.Value, name, remaps);
            Require((((selector & 1) != 0) == stereo), "Unqualified extended dither shadow stereo mode");
            return CreateRecord(record, family.Value, version, stage, stereo, (selector & 2) != 0, name, properties);
        }

        internal static void ValidateOriginalPassIfPresent(AssetTypeValueField pass, string version, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, Func<long, byte[]> originalDxbc)
        {
            var family = Identify(pass, version, name);
            if (!family.HasValue) return;
            var remaps = RequireCohort(pass, version, family.Value, name, properties);
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            for (int i = 0; i < vertices.Count; i++)
            {
                int selector = Selector(vertices[i], 1, family.Value, name, remaps);
                bool stereo = (selector & 1) != 0, cube = (selector & 2) != 0;
                var vp = CreateRecord(vertices[i], family.Value, version, 1, stereo, cube, name, properties);
                var fp = CreateRecord(fragments[i], family.Value, version, 0, stereo, cube, name, properties);
                var vs = originalDxbc(Number(vertices[i], "m_BlobIndex")); var ps = originalDxbc(Number(fragments[i], "m_BlobIndex"));
                var v = D3D11RemainingShadowCasterContract.Validate(vs, vp.sourcePlan, RemainingShadowCasterFamily.GlowTrailDither, stereo, cube);
                RequireProgram(v.RejectionKind, "Extended dither shadow vertex: " + string.Join("; ", v.Diagnostics));
                var f = D3D11ExtendedShadowSourceContract.ValidateFragment(ps, fp.sourcePlan, family.Value);
                RequireProgram(f.RejectionKind, "Extended dither shadow fragment: " + string.Join("; ", f.Diagnostics));
                var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vs, vp.sourcePlan, ps, fp.sourcePlan);
                RequireProgram(link.RejectionKind, "Extended dither shadow original producer: " + string.Join("; ", link.Diagnostics));
            }
        }

        private static bool? Identify(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            if (version != "2019.3.1f1" && version != "2019.3.2f1" && version != "2019.3.15f1") return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) return null;
            var groups = Items(Field(pass, "progFragment"), "m_SubPrograms").SelectMany(r => Items(r, "m_ConstantBuffers"));
            if ((version == "2019.3.1f1" || version == "2019.3.15f1") && groups.Any(g => name(Number(g, "m_NameIndex")) == "$Globals"
                && Number(g, "m_Size") == 208 && Items(g, "m_VectorParams").Any(f => name(Number(f, "m_NameIndex")) == "_Fademask_ST"))) return true;
            if (version == "2019.3.2f1" && groups.Any(g => name(Number(g, "m_NameIndex")) == "$Globals"
                && Number(g, "m_Size") == 192 && Items(g, "m_VectorParams").Any(f => name(Number(f, "m_NameIndex")) == "_FadeMask_ST"))) return false;
            return null;
        }

        private static string[] RequireCohort(AssetTypeValueField pass, string version, bool glow, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0),
                "Unqualified extended dither shadow pristine pass cohort");
            Properties(properties, glow);
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            var remaps = glow ? ActiveGlowRemaps(pass, name) : null;
            int levels = glow ? remaps.Length : vertices.Count / 4;
            Require(glow ? (version == "2019.3.15f1" || version == "2019.3.1f1") && levels >= 2 && levels <= GlowRemapKeywords.Length
                : version == "2019.3.2f1" && levels == 2, "Unqualified extended dither shadow source version/remap bank");
            var expected = new List<int> { 0, 1 };
            for (int remap = 1; remap < levels; remap++) { expected.Add(2 | remap << 2); expected.Add(3 | remap << 2); }
            expected.Add(2); expected.Add(3);
            for (int remap = 1; remap < levels; remap++) { expected.Add(remap << 2); expected.Add(1 | remap << 2); }
            Require(vertices.Count == expected.Count && fragments.Count == expected.Count
                && vertices.Select(r => Selector(r, 1, glow, name, remaps)).SequenceEqual(expected)
                && fragments.Select(r => Selector(r, 0, glow, name, remaps)).SequenceEqual(expected),
                "Unqualified extended dither shadow paired original selector order");
            var indices = vertices.Concat(fragments).Select(r => Number(r, "m_BlobIndex")).ToArray();
            RequireValid(indices.Distinct().Count() == indices.Length && indices.Select((v, i) => v == indices[0] + i).All(v => v),
                "Extended dither shadow requires distinct consecutive original paired program indices");
            foreach (var pair in new[] { Tuple.Create(vertices, 1), Tuple.Create(fragments, 0) })
            foreach (var record in pair.Item1)
            {
                int selector = Selector(record, pair.Item2, glow, name, remaps);
                CreateRecord(record, glow, version, pair.Item2, (selector & 1) != 0, (selector & 2) != 0, name, properties);
            }
            RequireState(Field(pass, "m_State"));
            return remaps;
        }

        // Stored cohorts may omit declared remap options. Number only the complete
        // active subset; retain every authored keyword and validate every original program.
        private static string[] ActiveGlowRemaps(AssetTypeValueField pass, Func<long, string> name)
        {
            var active = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Field(pass, stage), "m_SubPrograms")))
            {
                var local = Items(record, "m_LocalKeywordIndices").Select(index => name(Number(index))).ToArray();
                Require(local.Length != 0 && GlowRemapKeywords.Contains(local[local.Length - 1]),
                    "Extended glow shadow requires an exact declared active remap selector");
                active.Add(local[local.Length - 1]);
            }
            var remaps = GlowRemapKeywords.Where(active.Contains).ToArray();
            Require(remaps.Length >= 2 && remaps[0] == GlowRemapKeywords[0],
                "Extended glow shadow requires its base and complete paired active remap subset");
            return remaps;
        }

        private static int Selector(AssetTypeValueField record, int stage, bool glow, Func<long, string> name, string[] remaps)
        {
            var global = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            bool cube = global.Contains("SHADOWS_CUBE"), stereo = global.Contains("UNITY_SINGLE_PASS_STEREO");
            Require(global.SequenceEqual(new[] { cube ? "SHADOWS_CUBE" : "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }
                .Concat(stereo ? new[] { "UNITY_SINGLE_PASS_STEREO" } : new string[0])), "Unqualified extended dither shadow global selectors");
            int remap;
            if (glow)
            {
                remap = local.Length == 0 || remaps == null ? -1 : System.Array.IndexOf(remaps, local[local.Length - 1]);
                Require(remap >= 0 && local.SequenceEqual(remap == 0 ? new[] { remaps[0] } : new[] { "_CustomColors", remaps[remap] }),
                    "Unqualified extended glow shadow authored remap selectors");
            }
            else
            {
                remap = local.Length == 0 ? 0 : 1;
                Require(local.SequenceEqual(remap == 0 ? new string[0] : new[] { "_CUSTOMCOLORS_ON" }),
                    "Unqualified extended trail shadow authored selectors");
            }
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                && Number(record, "m_ShaderHardwareTier") == 3 && Items(record, "m_Samplers").Count == 0
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }.All(k => Items(record, k).Count == 0),
                "Unqualified extended dither shadow target/capability/loose resources");
            var channels = Field(record, "m_Channels");
            var actual = Items(channels, "m_Channels").Select(c => Number(c, "source") + ":" + Number(c, "target"));
            Require(Number(channels, "m_SourceMap") == (stage == 1 ? 255 : 0)
                && actual.SequenceEqual(stage == 1 ? new[] { "0:0", "1:1", "4:5", "3:3" } : new string[0]),
                "Unqualified extended dither shadow original channels");
            return (stereo ? 1 : 0) | (cube ? 2 : 0) | remap << 2;
        }

        private static LegacyExtendedDitherShadowCasterProfile CreateRecord(AssetTypeValueField record, bool glow, string version,
            int stage, bool stereo, bool cube, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var result = new LegacyExtendedDitherShadowCasterProfile(glow, version, stage, stereo, cube);
            var specs = Buffers(glow, stage, stereo, cube);
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(specs.Select(s => s.Name)) && bindings.Count == specs.Length,
                "Unqualified extended dither shadow original buffer order/bindings");
            for (int i = 0; i < specs.Length; i++)
            {
                var spec = specs[i]; var group = groups[i];
                var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == i, "Unqualified extended dither shadow buffer slot");
                ValidateBuffer(group, spec, name, properties);
                result.masks.Add(spec.Name, spec.Masks);
                if (spec.Name == "$Globals" || spec.Name == "UnityPerDraw" || spec.Name == "UnityStereoEyeIndex") continue;
                var fields = spec.Fields.Select(f => f.Semantic == "unity_StereoMatrixVP"
                    ? new RuntimeBufferParameter(f.Semantic, 512, 4, matrixRows: 4, arrayCount: 2) : f).ToArray();
                result.Aliases.Add(spec.Name, new RuntimeBufferPlan(spec.Name, result.prefix + "_" + spec.Name + "_" + spec.Size,
                    spec.Name == "UnityStereoGlobals" ? 1056 : spec.Size, System.Array.AsReadOnly(fields), RuntimeBufferLifetime.Draw));
            }
            var textures = Items(record, "m_TextureParams");
            string[] names = stage == 1 ? new string[0] : glow ? new[] { "_Fademask", "_Displacement", "_AlphaTexture", "_DitherMaskLOD" }
                : new[] { "_FadeMask", "_DisplacementTexture", "_AlphaTexture", "_DitherMaskLOD" };
            int[] samplers = { 0, 2, 1, 3 };
            Require(textures.Count == names.Length, "Unqualified extended dither shadow texture count");
            for (int i = 0; i < textures.Count; i++)
            {
                var t = textures[i];
                Require(name(Number(t, "m_NameIndex")) == names[i] && Number(t, "m_Index") == i && Number(t, "m_SamplerIndex") == samplers[i]
                    && Number(t, "m_Dim") == (i == 3 ? 3 : 2) && !Field(t, "m_MultiSampled").AsBool,
                    "Unqualified extended dither shadow original texture/sampler identity");
                if (i == 3)
                {
                    Require(!properties.ContainsKey(names[i]), "Authored property cannot replace original native shadow dither");
                    result.dither = new RuntimeNativeTexturePlan(names[i], 3, "UNFULFILLED original Unity " + version
                        + " shadow dither Texture3D t3/s3. Preserve exact original 4x4x16 contents/alpha encoding, view/mips, filtering/addressing, assignment and shadow viewport/pixel phase with the compiled sample/discard. No regenerated mask, substitute resource, native producer, shadow service or runtime admission is supplied.");
                }
                else Require(Number(Field(properties[names[i]], "m_DefTexture"), "m_TexDim") == 2, "Extended shadow authored texture must remain Texture2D");
            }
            result.sourcePlan = new ProgramRetargetingPlan(stage, specs.Select((s, i) => new ConstantBufferSlot(i, s.Size / 16, s.Masks)),
                textures.Select((t, i) => new TextureSlot(i, i == 3 ? 5 : 3)), textures.Select(t => (int)Number(t, "m_SamplerIndex")),
                stage == 1 && stereo ? new[] { new BufferScalarLocation(4, 0, 0) } : new BufferScalarLocation[0],
                stage == 1 && stereo ? (int?)3 : null, stage == 1 && stereo ? new[] { new StereoRowMapping(24, 8, 32) } : new StereoRowMapping[0], false, stereo);
            return result;
        }

        private sealed class BufferSpec
        {
            internal readonly string Name; internal readonly int Size; internal readonly RuntimeBufferParameter[] Fields; internal readonly int[] Masks;
            internal BufferSpec(string name, int size, RuntimeBufferParameter[] fields, params int[] rowMasks)
            {
                Name = name; Size = size; Fields = fields; Masks = new int[size / 16];
                for (int i = 0; i < rowMasks.Length; i += 2) Masks[rowMasks[i]] = rowMasks[i + 1];
            }
        }

        private static BufferSpec[] Buffers(bool glow, int stage, bool stereo, bool cube)
        {
            if (stage == 0)
            {
                var globals = glow ? new BufferSpec("$Globals", 208, new[] {
                    new RuntimeBufferParameter("_Fademask_ST",96,4), new RuntimeBufferParameter("_AlphaTexture_ST",128,4),
                    new RuntimeBufferParameter("_DisplacementSpeed",144,1), new RuntimeBufferParameter("_SeparateAxis2",148,1),
                    new RuntimeBufferParameter("_Displacement_ST",160,4), new RuntimeBufferParameter("_SeparateAxis1",176,1),
                    new RuntimeBufferParameter("_DisplacementIntensity",180,1), new RuntimeBufferParameter("_DisplacementOffset",184,2),
                    new RuntimeBufferParameter("_Opacity",192,1) }, 6,15,8,3,9,3,10,15,11,15,12,1)
                    : new BufferSpec("$Globals",192,new[] { new RuntimeBufferParameter("_FadeMask_ST",64,4),
                        new RuntimeBufferParameter("_SeperateAxis2",80,1),new RuntimeBufferParameter("_MovementSpeed",84,1),
                        new RuntimeBufferParameter("_DisplacementTexture_ST",96,4),new RuntimeBufferParameter("_SeperateAxis1",112,1),
                        new RuntimeBufferParameter("_DisplacementIntesity",116,1),new RuntimeBufferParameter("_AlphaTexture_ST",128,4),
                        new RuntimeBufferParameter("_DisplacementOffset",144,2),new RuntimeBufferParameter("_Brightness",152,1) },4,15,5,3,6,3,7,3,8,3,9,7);
                return new[] { globals, new BufferSpec("UnityPerCamera",stereo ? 128 : 144,new[] { new RuntimeBufferParameter("_Time",0,4) },0,2) };
            }
            var specs = new List<BufferSpec> {
                new BufferSpec("UnityLighting",768,new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0",0,4) },0,15),
                new BufferSpec("UnityShadows",416,new[] { new RuntimeBufferParameter("unity_LightShadowBias",80,4) },5,cube ? 6 : 7),
                new BufferSpec("UnityPerDraw",176,new[] { new RuntimeBufferParameter("unity_ObjectToWorld",0,4,matrixRows:4),new RuntimeBufferParameter("unity_WorldToObject",64,4,matrixRows:4) },0,15,1,15,2,15,3,15,4,7,5,7,6,7) };
            if (stereo)
            {
                specs.Add(new BufferSpec("UnityStereoGlobals",1088,new[] { new RuntimeBufferParameter("unity_StereoMatrixVP",384,4,matrixRows:4,arrayCount:2) },24,15,25,15,26,15,27,15,28,15,29,15,30,15,31,15));
                specs.Add(new BufferSpec("UnityStereoEyeIndex",16,new[] { new RuntimeBufferParameter("unity_StereoEyeIndex",0,1,numericType:UnityShaderNumericType.Int32) },0,1));
            }
            else specs.Add(new BufferSpec("UnityPerFrame",368,new[] { new RuntimeBufferParameter("unity_MatrixVP",272,4,matrixRows:4) },17,15,18,15,19,15,20,15));
            return specs.ToArray();
        }

        private static void ValidateBuffer(AssetTypeValueField group, BufferSpec spec, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var vectors = Items(group,"m_VectorParams"); var matrices = Items(group,"m_MatrixParams");
            Require(Number(group,"m_Size") == spec.Size && Items(group,"m_StructParams").Count == 0
                && vectors.Select(f => name(Number(f,"m_NameIndex"))).SequenceEqual(spec.Fields.Where(f => f.MatrixRows == 0).Select(f => f.Semantic))
                && matrices.Select(f => name(Number(f,"m_NameIndex"))).SequenceEqual(spec.Fields.Where(f => f.MatrixRows != 0).Select(f => f.Semantic)),
                "Unqualified extended dither shadow complete buffer declaration: " + spec.Name);
            foreach (var f in spec.Fields)
            {
                var a = vectors.Concat(matrices).Single(v => name(Number(v,"m_NameIndex")) == f.Semantic);
                Require(Number(a,"m_Index") == f.ByteOffset && Number(a,"m_Type") == (int)f.NumericType && Number(a,"m_ArraySize") == f.ArrayCount
                    && Number(a,f.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (f.MatrixRows == 0 ? f.ComponentCount : f.MatrixRows),
                    "Unqualified extended dither shadow field layout: " + f.Semantic);
                if (spec.Name != "$Globals") Require(!properties.ContainsKey(f.Semantic), "Authored property cannot replace native shadow input: " + f.Semantic);
            }
        }

        private static void Properties(Dictionary<string, AssetTypeValueField> properties, bool glow)
        {
            string[] names = glow ? new[] { "_UseVertexColor","_CustomColors","_Color","_AlphaTexture","_Displacement","_Fademask","_DisplacementIntensity","_DisplacementSpeed","_DisplacementOffset","_SeparateAxis1","_SeparateAxis2","_GlowRemapMultiplier","_Glow","_Opacity","_texcoord","__dirty" }
                : new[] { "_Color","_CustomColors","_BetterGlow","_ALTGlow","_Brightness","_AlphaTexture","_DisplacementTexture","_FadeMask","_DisplacementOffset","_DisplacementIntesity","_MovementSpeed","_SeperateAxis1","_SeperateAxis2","_texcoord","__dirty" };
            int[] types = glow ? new[] { 2,2,0,4,4,4,2,2,1,2,2,2,3,3,4,2 } : new[] { 0,2,2,2,2,4,4,4,1,2,2,2,2,4,2 };
            Require(properties.Keys.SequenceEqual(names), "Unqualified extended dither shadow complete authored property order");
            for (int i = 0; i < names.Length; i++)
            {
                var p = properties[names[i]];
                Require(Number(p,"m_Type") == types[i] && Number(p,"m_Flags") == (i >= names.Length - 2 ? 1 : 0),
                    "Unqualified extended dither shadow authored type/flags: " + names[i]);
                if (types[i] == 4) Require(Number(Field(p,"m_DefTexture"),"m_TexDim") == 2, "Extended shadow authored texture declaration must remain Texture2D");
            }
            Require(Items(properties["_CustomColors"],"m_Attributes").Select(p => p.AsString).SequenceEqual(new[] { glow ? "Toggle(_CustomColors)" : "Toggle(_CUSTOMCOLORS_ON)" }),
                "Unqualified extended dither shadow authored custom-color selector declaration");
            if (glow) Require(Items(properties["_GlowRemapMultiplier"],"m_Attributes").Select(p => p.AsString)
                .SequenceEqual(new[] { "Header(Glowl Settings)","KeywordEnum(X1,X5,X10,X20,X35)" }), "Unqualified original glow remap declaration");
        }

        private static void RequireState(AssetTypeValueField state)
        {
            string[] names = { "zClip","zTest","zWrite","culling","offsetFactor","offsetUnits","alphaToMask" };
            int[] values = { 1,4,1,0,0,0,0 };
            for (int i = 0; i < names.Length; i++) Require(Field(Field(state,names[i]),"val").AsFloat == values[i]
                && Text(Field(state,names[i]),"name") == "<noninit>", "Unqualified extended shadow original render state");
            Require(!Field(state,"rtSeparateBlend").AsBool, "Unqualified extended shadow separate blend state");
            string[] blendNames = { "srcBlend","destBlend","srcBlendAlpha","destBlendAlpha","blendOp","blendOpAlpha","colMask" };
            int[] blendValues = { 5,10,5,10,0,0,15 };
            for (int target = 0; target < 8; target++)
            for (int i = 0; i < blendNames.Length; i++)
            {
                int expected = target == 0 ? blendValues[i] : i == 0 || i == 2 ? 1 : i == 6 ? 15 : 0;
                var field = Field(Field(state,"rtBlend" + target),blendNames[i]);
                Require(Field(field,"val").AsFloat == expected && Text(field,"name") == "<noninit>", "Unqualified extended shadow original blend state");
            }
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("ExtendedDitherShadowCasterDraw",prefix,
                "UNFULFILLED original Unity " + version + (glow ? " glow" : " trail") + " normal-offset Depth/Cube shadow draw. Preserve original pass order/state, authored selectors/properties/defaults/overrides, dependencies, original programs, material arithmetic, interpolation, resources/samplers, attachments/formats, clipping/culling, depth clear/comparison, viewport/scissor and light/face/slice scheduling. "
                + (stage == 1 ? "Retain exact original object/world matrices, light Float32 words, bias.z normal offset, bias.y near-clamp blending" + (cube ? ". This cube depth-texture branch has no radial-distance color. " : " and bias.x clip-w clamp/addition. ")
                    + (stereo ? "Copy original shadow-draw VP bytes384/448 to private bytes512/576 without recomputation. " : "Copy original shadow-draw VP byte272 directly to the private alias. ")
                    : "Retain exact native _Time.y and complete original UnityPerCamera144/128, authored fade/displacement/alpha controls, compiled ordinary Texture2D samples and native Texture3D dither/discard NZ, zero Float32 color and no SV_Depth. The fragment has no camera/VP/eye read; preserve paired original interpolators and source-eye/destination correspondence. ")
                + "Retain COMPLETE original native groups, unrelated fields/unread lanes/padding and override precedence. Private aliases copy only listed original four-byte fields; zero only unlisted destination padding, never source words. Never substitute viewer camera/stereo globals, derived matrices, regenerated dither or invented defaults. "
                + (stereo ? "SPI replaces only actual original Int32 eye reads, carries instanceID&1 to destination layers0/1 and requires exact source-eye/current shadow-destination agreement for every instance/fragment; layers are not face/cascade selectors. " : "")
                + "Restore affected state before other passes. No native producer, shadow service, source snapshot/assembly, native delivery or runtime admission is supplied. Reject registration until every original obligation is fulfilled; original visual parity remains unproved.",subshader,pass);
    }
}
