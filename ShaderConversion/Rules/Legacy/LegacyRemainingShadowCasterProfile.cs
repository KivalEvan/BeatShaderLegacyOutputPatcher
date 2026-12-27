using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Independently qualified original shadow draws; their native producers remain absent.
    internal sealed class LegacyRemainingShadowCasterProfile
    {
        private readonly RemainingShadowCasterFamily family;
        private readonly RemainingShadowCasterSourceVariant sourceVariant;
        private readonly string version, aliasPrefix;
        private readonly int stage;
        private readonly bool stereo, cube;
        private readonly Dictionary<string, int[]> masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        internal bool StereoView => stereo && stage == 1 && family == RemainingShadowCasterFamily.Snap;
        internal bool StereoViewProjection => stereo && stage == 1;
        internal bool StereoScaleOffset => stereo && stage == 1 && (family == RemainingShadowCasterFamily.GalaxyDither
            || family == RemainingShadowCasterFamily.CosmicDither || family == RemainingShadowCasterFamily.ParallaxDither);
        internal bool StereoCameraPosition => stereo && (stage == 1 && family == RemainingShadowCasterFamily.Snap
            || stage == 0 && (family == RemainingShadowCasterFamily.Fresnel || family == RemainingShadowCasterFamily.MatcapDither
                || family == RemainingShadowCasterFamily.CosmicDither || family == RemainingShadowCasterFamily.TextureFresnel || family == RemainingShadowCasterFamily.ParallaxDither));
        private ProgramRetargetingPlan sourcePlan;
        private RuntimeNativeTexturePlan dither;

        private LegacyRemainingShadowCasterProfile(RemainingShadowCasterFamily family, string version, int stage, bool stereo, bool cube,
            RemainingShadowCasterSourceVariant sourceVariant = RemainingShadowCasterSourceVariant.Original)
        {
            Require(sourceVariant == RemainingShadowCasterSourceVariant.Original
                || sourceVariant == RemainingShadowCasterSourceVariant.MaskedTrailTextureTilingOnly && family == RemainingShadowCasterFamily.MaskedTrailDither,
                "Unqualified remaining ShadowCaster source variant");
            this.family = family; this.sourceVariant = sourceVariant; this.version = version; this.stage = stage; this.stereo = stereo; this.cube = cube;
            aliasPrefix = "_ShaderConversion_RemainingShadow" + version.Replace(".", "_").Replace("f1", "")
                + "_" + family + (cube ? "CubeDepth" : "Depth") + (stereo ? "Spi" : "Mono");
        }

        internal IReadOnlyList<int> ReadableMasks(string buffer) => masks[buffer];
        internal RuntimeNativeTexturePlan Texture(string semantic) => semantic == "_DitherMaskLOD" ? dither : null;

        internal static LegacyRemainingShadowCasterProfile CreateIfPresent(AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties,
            RemainingShadowCasterSourceVariant sourceVariant = RemainingShadowCasterSourceVariant.Original)
        {
            var family = Identify(pass, version, name);
            if (!family.HasValue) return null;
            Require(!cubemap && (stage == 0 || stage == 1), "Unqualified remaining ShadowCaster stage or camera cubemap mode");
            RequireCohort(pass, version, family.Value, name, properties);
            int selector = Selector(record, stage, version, family.Value, name);
            Require(((selector & 1) != 0) == stereo, "Unqualified remaining ShadowCaster stereo mode");
            return CreateRecord(record, family.Value, version, stage, stereo, (selector & 2) != 0, name, properties, sourceVariant);
        }

        // Called on the pristine pass before any appended records or name-table edits.
        internal static RemainingShadowCasterSourceVariant ValidateOriginalPassIfPresent(AssetTypeValueField pass, string version, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, Func<long, byte[]> originalDxbc)
        {
            var family = Identify(pass, version, name);
            if (!family.HasValue) return RemainingShadowCasterSourceVariant.Original;
            RequireCohort(pass, version, family.Value, name, properties);
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            var sourceVariant = family == RemainingShadowCasterFamily.MaskedTrailDither
                && D3D11RemainingShadowCasterContract.IsMaskedTrailTextureTilingOnlySource(originalDxbc(Number(fragments[0], "m_BlobIndex")))
                ? RemainingShadowCasterSourceVariant.MaskedTrailTextureTilingOnly : RemainingShadowCasterSourceVariant.Original;
            foreach (var vertex in Items(Field(pass, "progVertex"), "m_SubPrograms"))
            {
                int selector = Selector(vertex, 1, version, family.Value, name);
                var fragment = fragments.Single(f => Selector(f, 0, version, family.Value, name) == selector);
                bool stereo = (selector & 1) != 0, cube = (selector & 2) != 0;
                var vp = CreateRecord(vertex, family.Value, version, 1, stereo, cube, name, properties, sourceVariant);
                var fp = CreateRecord(fragment, family.Value, version, 0, stereo, cube, name, properties, sourceVariant);
                var vs = originalDxbc(Number(vertex, "m_BlobIndex")); var ps = originalDxbc(Number(fragment, "m_BlobIndex"));
                foreach (var pair in new[] { Tuple.Create(vp, vs), Tuple.Create(fp, ps) })
                {
                    var validation = D3D11RemainingShadowCasterContract.Validate(pair.Item2, pair.Item1.sourcePlan, family.Value, stereo, cube, sourceVariant);
                    RequireProgram(validation.RejectionKind, "Remaining ShadowCaster source: " + string.Join("; ", validation.Diagnostics));
                }
                var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vs, vp.sourcePlan, ps, fp.sourcePlan);
                RequireProgram(link.RejectionKind, "Remaining ShadowCaster original producer link: " + string.Join("; ", link.Diagnostics));
            }
            return sourceVariant;
        }

        private static RemainingShadowCasterFamily? Identify(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            if (version != "2018.1.6f1" && version != "2019.3.1f1" && version != "2019.3.2f1" && version != "2019.3.5f1" && version != "2019.3.15f1") return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) return null;
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            bool HasField(IEnumerable<AssetTypeValueField> records, string semantic) => records.Any(r => Items(r, "m_ConstantBuffers")
                .Any(b => Items(b, "m_VectorParams").Concat(Items(b, "m_MatrixParams")).Any(f => name(Number(f, "m_NameIndex")) == semantic)));
            if (version == "2018.1.6f1" && fragments.All(fragment =>
                Items(fragment, "m_ConstantBuffers").Count == 0 && Items(fragment, "m_TextureParams").Count == 0)
                && !vertices.Any(r => Items(r, "m_KeywordIndices").Any(k => name(Number(k)) == "UNITY_PASS_SHADOWCASTER"))
                && vertices.Any(r => Items(r, "m_KeywordIndices")
                .Any(k => name(Number(k)) == "_CUSTOMCOLORS_ON" || name(Number(k)) == "_CUSTOMCOLORS")))
                return RemainingShadowCasterFamily.CustomNormal;
            if (version == "2019.3.1f1" && HasField(fragments, "_FadeMask_ST")) return RemainingShadowCasterFamily.Trail;
            if (version == "2019.3.1f1" && HasField(fragments, "_Power") && HasField(fragments, "_Whiteout")) return RemainingShadowCasterFamily.Fresnel;
            // The fixed snap contract owns only the two-scalar Props layout. A larger
            // authored block must prove its own fields and reads via the source layout.
            if (version == "2019.3.2f1" && HasField(vertices, "_Resolution") && HasField(vertices, "_SnapIntensity")
                && vertices.Any(vertex => Items(vertex, "m_ConstantBuffers").Any(buffer =>
                    name(Number(buffer, "m_NameIndex")) == "Props" && Items(buffer, "m_VectorParams").Count == 2)))
                return RemainingShadowCasterFamily.Snap;
            if (version == "2019.3.5f1" && vertices.Count == 4 && !HasField(vertices, "unity_WorldToObject")
                && HasField(vertices, "unity_ObjectToWorld") && HasField(vertices, "unity_LightShadowBias") && !HasField(vertices, "_WorldSpaceCameraPos"))
                return RemainingShadowCasterFamily.LegacyPosition;
            if (version == "2018.1.6f1")
            {
                if (HasField(fragments, "_FresnelRadius") && HasField(fragments, "_Cutoff")) return RemainingShadowCasterFamily.TextureFresnel;
                if (HasField(fragments, "_Parallax") && HasField(vertices, "_ProjectionParams")) return RemainingShadowCasterFamily.ParallaxDither;
                // Screen-projected vertices also carry a tangent basis. Their projection
                // and stereo fields belong to the general source layout proof.
                if (HasField(vertices, "unity_WorldTransformParams") && !HasField(vertices, "_ProjectionParams") && fragments.Count != 0
                    && fragments.All(f => Items(f, "m_ConstantBuffers").Count == 0 && Items(f, "m_TextureParams").Count == 0))
                    return RemainingShadowCasterFamily.TangentNormal;
            }
            if (version == "2019.3.15f1")
            {
                if (HasField(fragments, "_FadeMask_ST") && HasField(fragments, "_AlphaTexture_ST") && HasField(fragments, "_DisplacementIntesity")) return RemainingShadowCasterFamily.MaskedTrailDither;
                if (HasField(fragments, "_AlphaTexture_ST") && HasField(fragments, "_DisplacementIntesity")) return RemainingShadowCasterFamily.TrailLite;
                if (HasField(fragments, "_UseTextureBloom") && HasField(fragments, "_Bloomintensity")) return RemainingShadowCasterFamily.MatcapDither;
                if (HasField(fragments, "_Transparency")) return RemainingShadowCasterFamily.TransparencyDither;
                if (HasField(fragments, "_Frontbrightness") && HasField(fragments, "_Contrast")) return RemainingShadowCasterFamily.GalaxyDither;
                if (HasField(fragments, "_FieldSize") && HasField(fragments, "_FresnelIntensity")) return RemainingShadowCasterFamily.CosmicDither;
                if (HasField(fragments, "_Fademask_ST") && HasField(fragments, "_Opacity")) return RemainingShadowCasterFamily.GlowTrailDither;
            }
            return null;
        }

        private static void RequireCohort(AssetTypeValueField pass, string version, RemainingShadowCasterFamily family,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (AdditionalFamily(family)) { RequireAdditionalCohort(pass, version, family, name, properties); return; }
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Field(pass, "m_HasInstancingVariant").AsBool == (family == RemainingShadowCasterFamily.CustomNormal || family == RemainingShadowCasterFamily.Snap)
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && new[] { "progGeometry", "progHull", "progDomain" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0)
                && (version == "2018.1.6f1" ? pass["progRayTracing"].IsDummy : Items(Field(pass, "progRayTracing"), "m_SubPrograms").Count == 0),
                "Unqualified remaining ShadowCaster pass cohort");
            if (family == RemainingShadowCasterFamily.CustomNormal)
                Require(Items(Field(pass, "progVertex"), "m_SubPrograms").Concat(Items(Field(pass, "progFragment"), "m_SubPrograms"))
                    .SelectMany(r => Items(r, "m_KeywordIndices")).Select(k => name(Number(k)))
                    .Where(k => k == "_CUSTOMCOLORS_ON" || k == "_CUSTOMCOLORS").Distinct(StringComparer.Ordinal).Count() == 1,
                    "Remaining ShadowCaster custom selector spelling must agree across original stages");
            int[] expected = family == RemainingShadowCasterFamily.CustomNormal || family == RemainingShadowCasterFamily.Trail
                ? new[] { 0, 1, 6, 7, 2, 3, 4, 5 } : new[] { 0, 1, 2, 3 };
            var allIndices = new HashSet<long>();
            foreach (string stageName in new[] { "progVertex", "progFragment" })
            {
                int stage = stageName == "progVertex" ? 1 : 0;
                var records = Items(Field(pass, stageName), "m_SubPrograms");
                Require(records.Select(r => Selector(r, stage, version, family, name)).SequenceEqual(expected),
                    "Incomplete or reordered remaining ShadowCaster Depth/Cube MONO/SPS selector cohort");
                foreach (var record in records)
                {
                    int selector = Selector(record, stage, version, family, name);
                    RequireValid(allIndices.Add(Number(record, "m_BlobIndex")), "Repeated remaining ShadowCaster program index");
                    CreateRecord(record, family, version, stage, (selector & 1) != 0, (selector & 2) != 0, name, properties);
                }
            }
            if (family == RemainingShadowCasterFamily.CustomNormal || family == RemainingShadowCasterFamily.Trail)
                Property(properties, "_CustomColors", 2);
        }

        private static int Selector(AssetTypeValueField record, int stage, string version, RemainingShadowCasterFamily family, Func<long, string> name)
        {
            if (AdditionalFamily(family)) return AdditionalSelector(record, stage, version, family, name);
            bool old = version == "2018.1.6f1";
            var global = Items(record, old ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = old ? new string[0] : Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            bool trail = family == RemainingShadowCasterFamily.Trail, custom = family == RemainingShadowCasterFamily.CustomNormal;
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                && Number(record, "m_ShaderHardwareTier") == 3
                && global.Distinct(StringComparer.Ordinal).Count() == global.Length && local.Distinct(StringComparer.Ordinal).Count() == local.Length
                && global.All(k => k == "SHADOWS_DEPTH" || k == "SHADOWS_CUBE" || k == "UNITY_SINGLE_PASS_STEREO"
                    || trail && k == "UNITY_PASS_SHADOWCASTER" || custom && (k == "_CUSTOMCOLORS_ON" || k == "_CUSTOMCOLORS"))
                && global.Contains("SHADOWS_DEPTH") != global.Contains("SHADOWS_CUBE")
                && global.Contains("UNITY_PASS_SHADOWCASTER") == trail && local.All(k => trail && k == "_CUSTOMCOLORS_ON")
                && global.Count(k => k == "_CUSTOMCOLORS_ON" || k == "_CUSTOMCOLORS") <= 1
                && Items(record, "m_Samplers").Count == 0
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }.All(k => Items(record, k).Count == 0),
                "Unqualified remaining ShadowCaster target, selector or loose resource");
            return (global.Contains("UNITY_SINGLE_PASS_STEREO") ? 1 : 0) | (global.Contains("SHADOWS_CUBE") ? 2 : 0)
                | (global.Any(k => k == "_CUSTOMCOLORS_ON" || k == "_CUSTOMCOLORS") || local.Length != 0 ? 4 : 0);
        }

        private static LegacyRemainingShadowCasterProfile CreateRecord(AssetTypeValueField record, RemainingShadowCasterFamily family,
            string version, int stage, bool stereo, bool cube, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            RemainingShadowCasterSourceVariant sourceVariant = RemainingShadowCasterSourceVariant.Original)
        {
            if (AdditionalFamily(family)) return CreateAdditionalRecord(record, family, version, stage, stereo, cube, name, properties, sourceVariant);
            var result = new LegacyRemainingShadowCasterProfile(family, version, stage, stereo, cube, sourceVariant);
            bool snap = family == RemainingShadowCasterFamily.Snap;
            bool normal = family == RemainingShadowCasterFamily.CustomNormal || family == RemainingShadowCasterFamily.Trail || family == RemainingShadowCasterFamily.Fresnel;
            string[] expected = stage == 0 ? family == RemainingShadowCasterFamily.Trail ? new[] { "$Globals", "UnityPerCamera" }
                : family == RemainingShadowCasterFamily.Fresnel ? stereo ? new[] { "$Globals", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                    : new[] { "$Globals", "UnityPerCamera" } : new string[0]
                : snap ? stereo ? new[] { "UnityShadows", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex", "Props" }
                    : new[] { "UnityPerCamera", "UnityShadows", "UnityPerDraw", "UnityPerFrame", "Props" }
                : normal ? stereo ? new[] { "UnityLighting", "UnityShadows", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                    : new[] { "UnityLighting", "UnityShadows", "UnityPerDraw", "UnityPerFrame" }
                : stereo ? new[] { "UnityShadows", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                    : new[] { "UnityShadows", "UnityPerDraw", "UnityPerFrame" };
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(expected) && bindings.Count == groups.Count,
                "Unqualified remaining ShadowCaster buffer order or binding count");
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var group = groups[slot]; string source = expected[slot];
                var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "m_Index") == slot, "Unqualified remaining ShadowCaster binding slot");
                int size; string suffix = null; RuntimeBufferParameter[] fields;
                switch (source)
                {
                    case "UnityLighting": size = 768; fields = new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }; suffix = "Light"; break;
                    case "UnityShadows": size = 416; fields = new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }; suffix = "Bias"; break;
                    case "UnityPerDraw": size = version == "2018.1.6f1" ? 160 : 176; fields = normal
                        ? new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }
                        : new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4) }; break;
                    case "UnityPerFrame": size = 368; fields = snap
                        ? new[] { new RuntimeBufferParameter("unity_MatrixV", 144, 4, matrixRows: 4), new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }
                        : new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }; suffix = snap ? "ViewVP" : "VP"; break;
                    case "UnityStereoGlobals": size = 1088; fields = stage == 0
                        ? new[] { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) }
                        : snap ? new[] { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2),
                            new RuntimeBufferParameter("unity_StereoMatrixV", 128, 4, matrixRows: 4, arrayCount: 2), new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }
                        : new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }; suffix = snap ? "CameraViewVP" : stage == 0 ? "Camera" : "VP"; break;
                    case "UnityStereoEyeIndex": size = 16; fields = new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }; break;
                    case "UnityPerCamera": size = stereo ? 128 : 144; fields = family == RemainingShadowCasterFamily.Trail
                        ? new[] { new RuntimeBufferParameter("_Time", 0, 4) } : new[] { new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3) };
                        suffix = family == RemainingShadowCasterFamily.Trail ? "Time" : "Camera"; break;
                    case "Props": size = 16; fields = new[] { new RuntimeBufferParameter("_Resolution", 0, 1), new RuntimeBufferParameter("_SnapIntensity", 4, 1) }; break;
                    default: size = family == RemainingShadowCasterFamily.Trail ? 192 : 96;
                        fields = family == RemainingShadowCasterFamily.Trail ? new[] { new RuntimeBufferParameter("_FadeMask_ST", 64, 4),
                            new RuntimeBufferParameter("_SeperateAxis2", 80, 1), new RuntimeBufferParameter("_MovementSpeed", 84, 1),
                            new RuntimeBufferParameter("_DisplacementTexture_ST", 96, 4), new RuntimeBufferParameter("_SeperateAxis1", 112, 1),
                            new RuntimeBufferParameter("_DisplacementIntesity", 116, 1), new RuntimeBufferParameter("_AlphaTexture_ST", 128, 4),
                            new RuntimeBufferParameter("_DisplacementOffset", 144, 2), new RuntimeBufferParameter("_Brightness", 152, 1) }
                            : new[] { new RuntimeBufferParameter("_Power", 32, 1), new RuntimeBufferParameter("_Color", 48, 4),
                                new RuntimeBufferParameter("_Whiteout", 64, 4), new RuntimeBufferParameter("_Glow", 80, 1) }; break;
                }
                result.AddBuffer(group, source, size, fields, suffix, name, properties, normal);
            }
            var textures = Items(record, "m_TextureParams");
            string[] textureNames = stage == 0 && family == RemainingShadowCasterFamily.Trail
                ? new[] { "_FadeMask", "_DisplacementTexture", "_AlphaTexture", "_DitherMaskLOD" } : new string[0];
            Require(textures.Count == textureNames.Length, "Unqualified remaining ShadowCaster texture count");
            int[] samplerSlots = { 0, 2, 1, 3 };
            for (int i = 0; i < textures.Count; i++)
            {
                var texture = textures[i];
                Require(name(Number(texture, "m_NameIndex")) == textureNames[i] && Number(texture, "m_Index") == i
                    && Number(texture, "m_SamplerIndex") == samplerSlots[i] && Number(texture, "m_Dim") == (i == 3 ? 3 : 2)
                    && !Field(texture, "m_MultiSampled").AsBool, "Unqualified remaining ShadowCaster texture/sampler identity");
                if (i != 3) { Property(properties, textureNames[i], 4); Require(Number(Field(properties[textureNames[i]], "m_DefTexture"), "m_TexDim") == 2, "Shadow authored texture must retain Texture2D dimension"); }
                else
                {
                    Require(!properties.ContainsKey("_DitherMaskLOD"), "Original native dither cannot shadow an authored property");
                    result.dither = new RuntimeNativeTexturePlan("_DitherMaskLOD", 3,
                        "UNFULFILLED original Unity 2019.3.1f1 shadow dither Texture3D at t3/s3. Preserve the exact original 4x4x16 contents, alpha encoding, view/mips, ordinary filtering/addressing, assignment and shadow viewport/pixel phase. Preserve the compiled sample/discard and original authored fade/displacement/alpha inputs. No regenerated mask, substitute resource, native producer, shadow service or runtime admission is supplied.");
                }
            }
            var buffers = groups.Select((g, i) => new ConstantBufferSlot(i, (int)Number(g, "m_Size") / 16, result.masks[expected[i]])).ToArray();
            var slots = textures.Select(t => new TextureSlot((int)Number(t, "m_Index"), Number(t, "m_Dim") == 3 ? 5 : 3)).ToArray();
            var eyes = expected.Contains("UnityStereoEyeIndex") ? new[] { new BufferScalarLocation(System.Array.IndexOf(expected, "UnityStereoEyeIndex"), 0, 0) } : new BufferScalarLocation[0];
            var rows = new List<StereoRowMapping>();
            if (result.StereoView) rows.Add(new StereoRowMapping(8, 8, 16));
            if (result.StereoViewProjection) rows.Add(new StereoRowMapping(24, 8, 32));
            if (result.StereoCameraPosition) rows.Add(new StereoRowMapping(64, 2, 64));
            result.sourcePlan = new ProgramRetargetingPlan(stage, buffers, slots, textures.Select(t => (int)Number(t, "m_SamplerIndex")), eyes,
                expected.Contains("UnityStereoGlobals") ? (int?)System.Array.IndexOf(expected, "UnityStereoGlobals") : null, rows, false, stereo);
            return result;
        }

        private void AddBuffer(AssetTypeValueField buffer, string source, int size, RuntimeBufferParameter[] fields, string suffix,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool normal)
        {
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(Number(buffer, "m_Size") == size && Items(buffer, "m_StructParams").Count == 0
                && vectors.Select(f => name(Number(f, "m_NameIndex"))).SequenceEqual(fields.Where(f => f.MatrixRows == 0).Select(f => f.Semantic))
                && matrices.Select(f => name(Number(f, "m_NameIndex"))).SequenceEqual(fields.Where(f => f.MatrixRows != 0).Select(f => f.Semantic)),
                "Unqualified remaining ShadowCaster buffer size or field order: " + source);
            var readable = new int[size / 16];
            foreach (var field in fields)
            {
                var actual = (field.MatrixRows == 0 ? vectors : matrices).Single(f => name(Number(f, "m_NameIndex")) == field.Semantic);
                Require(Number(actual, "m_Index") == field.ByteOffset && Number(actual, "m_Type") == (int)field.NumericType
                    && Number(actual, "m_ArraySize") == field.ArrayCount
                    && Number(actual, field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows),
                    "Unqualified remaining ShadowCaster field layout: " + field.Semantic);
                if (source == "$Globals" || source == "Props")
                {
                    string property = field.Semantic.EndsWith("_ST", StringComparison.Ordinal) ? field.Semantic.Substring(0, field.Semantic.Length - 3) : field.Semantic;
                    int type = field.Semantic.EndsWith("_ST", StringComparison.Ordinal) ? 4 : field.Semantic == "_Color" ? 0 : field.Semantic == "_Whiteout" || field.Semantic == "_DisplacementOffset" ? 1 : field.Semantic == "_Glow" ? 3 : 2;
                    Property(properties, property, type);
                }
                else Require(!properties.ContainsKey(field.Semantic), "Native shadow input cannot shadow an authored property: " + field.Semantic);
                int mask = field.Semantic == "_Time" ? 2 : field.Semantic == "unity_MatrixV" || field.Semantic == "unity_StereoMatrixV" ? 3
                    : source == "$Globals" && family == RemainingShadowCasterFamily.Fresnel ? 1 : (1 << field.ComponentCount) - 1;
                for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++)
                    readable[field.ByteOffset / 16 + row] |= mask << (field.ByteOffset % 16 / 4);
            }
            if (source == "UnityShadows") readable[5] = normal ? cube ? 6 : 7 : cube ? 2 : 3;
            if (source == "UnityPerDraw" && normal) { readable[4] = readable[5] = readable[6] = 7; readable[7] = 0; }
            if (source == "$Globals" && family == RemainingShadowCasterFamily.Trail) { readable[6] = readable[8] = 3; }
            masks.Add(source, readable);
            if (suffix == null) return;
            var destination = source == "UnityStereoGlobals" ? fields.Select(f => f.Semantic == "unity_StereoMatrixV"
                ? new RuntimeBufferParameter(f.Semantic, 256, 4, matrixRows: 4, arrayCount: 2)
                : f.Semantic == "unity_StereoMatrixVP" ? new RuntimeBufferParameter(f.Semantic, 512, 4, matrixRows: 4, arrayCount: 2) : f).ToArray() : fields;
            Aliases.Add(source, new RuntimeBufferPlan(source, aliasPrefix + "_" + suffix + "_" + size,
                source == "UnityStereoGlobals" ? 1056 : size, System.Array.AsReadOnly(destination), RuntimeBufferLifetime.Draw));
        }

        private static bool AdditionalFamily(RemainingShadowCasterFamily value) => value >= RemainingShadowCasterFamily.TangentNormal;

        private static void RequireAdditionalCohort(AssetTypeValueField pass, string version, RemainingShadowCasterFamily family,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            bool old = version == "2018.1.6f1";
            Require((old && (family == RemainingShadowCasterFamily.TangentNormal || family == RemainingShadowCasterFamily.TextureFresnel
                    || family == RemainingShadowCasterFamily.ParallaxDither) || version == "2019.3.15f1" && family != RemainingShadowCasterFamily.TangentNormal
                    && family != RemainingShadowCasterFamily.TextureFresnel && family != RemainingShadowCasterFamily.ParallaxDither)
                && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && new[] { "progGeometry", "progHull", "progDomain" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0)
                && (old ? pass["progRayTracing"].IsDummy : Items(Field(pass, "progRayTracing"), "m_SubPrograms").Count == 0),
                "Unqualified remaining dither/texture ShadowCaster pass or source version");
            AdditionalProperties(family, properties);
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            bool expanded = family == RemainingShadowCasterFamily.MaskedTrailDither || family == RemainingShadowCasterFamily.TrailLite || family == RemainingShadowCasterFamily.CosmicDither
                || family == RemainingShadowCasterFamily.GlowTrailDither || family == RemainingShadowCasterFamily.TextureFresnel
                || family == RemainingShadowCasterFamily.ParallaxDither || family == RemainingShadowCasterFamily.TangentNormal && vertices.Count == 8;
            int[] expected = expanded ? new[] { 0, 1, 6, 7, 2, 3, 4, 5 } : new[] { 0, 1, 2, 3 };
            var indices = new HashSet<long>();
            foreach (string stageName in new[] { "progVertex", "progFragment" })
            {
                int stage = stageName == "progVertex" ? 1 : 0;
                var records = Items(Field(pass, stageName), "m_SubPrograms");
                Require(records.Select(r => AdditionalSelector(r, stage, version, family, name)).SequenceEqual(expected),
                    "Unqualified remaining dither/texture ShadowCaster original selector cohort/order");
                foreach (var record in records)
                {
                    int selector = AdditionalSelector(record, stage, version, family, name);
                    RequireValid(indices.Add(Number(record, "m_BlobIndex")), "Repeated remaining dither/texture ShadowCaster program index");
                    CreateAdditionalRecord(record, family, version, stage, (selector & 1) != 0, (selector & 2) != 0, name, properties);
                }
            }
        }

        private static int AdditionalSelector(AssetTypeValueField record, int stage, string version, RemainingShadowCasterFamily family, Func<long, string> name)
        {
            bool old = version == "2018.1.6f1";
            var global = Items(record, old ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = old ? new string[0] : Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            int selector = (global.Contains("UNITY_SINGLE_PASS_STEREO") ? 1 : 0) | (global.Contains("SHADOWS_CUBE") ? 2 : 0)
                | (global.Concat(local).Any(k => k == "_CUSTOMCOLORS_ON" || k == "_CUSTOMCOLORS" || k == "_CustomColors") ? 4 : 0);
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                && Number(record, "m_ShaderHardwareTier") == 3 && AdditionalKeywords(family, selector, global, local)
                && Items(record, "m_Samplers").Count == 0
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }.All(k => Items(record, k).Count == 0),
                "Unqualified remaining dither/texture ShadowCaster target, selectors or loose resources");
            return selector;
        }

        private sealed class AdditionalTexture
        {
            internal readonly string Name;
            internal readonly int Register, Sampler, Dimension;
            internal AdditionalTexture(string name, int register, int sampler, int dimension)
            { Name = name; Register = register; Sampler = sampler; Dimension = dimension; }
        }

        private static LegacyRemainingShadowCasterProfile CreateAdditionalRecord(AssetTypeValueField record, RemainingShadowCasterFamily family,
            string version, int stage, bool stereo, bool cube, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            RemainingShadowCasterSourceVariant sourceVariant = RemainingShadowCasterSourceVariant.Original)
        {
            var result = new LegacyRemainingShadowCasterProfile(family, version, stage, stereo, cube, sourceVariant);
            var specs = AdditionalBuffers(family, stage, stereo, cube, sourceVariant);
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(specs.Select(s => s.Name)) && bindings.Count == specs.Length,
                "Unqualified remaining dither/texture ShadowCaster buffer order or binding count");
            for (int slot = 0; slot < specs.Length; slot++)
            {
                var spec = specs[slot]; var group = groups[slot];
                var bound = bindings.Where(v => Number(v, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == slot, "Unqualified remaining dither/texture ShadowCaster native slot");
                var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
                Require(Number(group, "m_Size") == spec.Size && Items(group, "m_StructParams").Count == 0
                    && vectors.Select(f => name(Number(f, "m_NameIndex"))).SequenceEqual(spec.Fields.Where(f => f.MatrixRows == 0).Select(f => f.Semantic))
                    && matrices.Select(f => name(Number(f, "m_NameIndex"))).SequenceEqual(spec.Fields.Where(f => f.MatrixRows != 0).Select(f => f.Semantic)),
                    "Unqualified remaining dither/texture ShadowCaster field order/size: " + spec.Name);
                foreach (var field in spec.Fields)
                {
                    var actual = (field.MatrixRows == 0 ? vectors : matrices).Single(f => name(Number(f, "m_NameIndex")) == field.Semantic);
                    Require(Number(actual, "m_Index") == field.ByteOffset && Number(actual, "m_Type") == (int)field.NumericType
                        && Number(actual, "m_ArraySize") == field.ArrayCount
                        && Number(actual, field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows),
                        "Unqualified remaining dither/texture ShadowCaster field layout: " + field.Semantic);
                    if (spec.Name != "$Globals") Require(!properties.ContainsKey(field.Semantic), "Authored property cannot replace original native shadow words: " + field.Semantic);
                }
                result.masks.Add(spec.Name, spec.Masks);
                if (spec.Name == "$Globals" || spec.Name == "UnityPerDraw" || spec.Name == "UnityStereoEyeIndex") continue;
                var destination = spec.Fields.Select(f => f.Semantic == "unity_StereoMatrixVP"
                    ? new RuntimeBufferParameter(f.Semantic, 512, 4, matrixRows: 4, arrayCount: 2)
                    : f.Semantic == "unity_StereoScaleOffset" ? new RuntimeBufferParameter(f.Semantic, 0, 4, arrayCount: 2) : f).ToArray();
                result.Aliases.Add(spec.Name, new RuntimeBufferPlan(spec.Name, result.aliasPrefix + "_" + spec.Name + "_" + spec.Size,
                    spec.Name == "UnityStereoGlobals" ? 1056 : spec.Size, System.Array.AsReadOnly(destination), RuntimeBufferLifetime.Draw));
            }
            var expectedTextures = stage == 0 ? AdditionalTextures(family) : new AdditionalTexture[0];
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == expectedTextures.Length, "Unqualified remaining dither/texture ShadowCaster texture count");
            for (int i = 0; i < textures.Count; i++)
            {
                var texture = textures[i]; var spec = expectedTextures[i];
                Require(name(Number(texture, "m_NameIndex")) == spec.Name && Number(texture, "m_Index") == spec.Register
                    && Number(texture, "m_SamplerIndex") == spec.Sampler && Number(texture, "m_Dim") == spec.Dimension
                    && !Field(texture, "m_MultiSampled").AsBool, "Unqualified remaining dither/texture ShadowCaster resource identity");
                if (spec.Name == "_DitherMaskLOD")
                {
                    Require(!properties.ContainsKey(spec.Name), "Authored property cannot replace original native shadow dither");
                    result.dither = new RuntimeNativeTexturePlan(spec.Name, 3, "UNFULFILLED original Unity " + version
                        + " shadow dither Texture3D at t" + spec.Register + "/s" + spec.Sampler
                        + ". Retain exact original 4x4x16 texels/alpha encoding, view/mips, filtering/addressing, assignment and shadow viewport/pixel phase with the compiled sample/discard. No regenerated mask, substitute resource, native producer, shadow service or runtime admission is supplied.");
                }
                else Require(Number(Field(properties[spec.Name], "m_DefTexture"), "m_TexDim") == 2, "Shadow authored texture must retain Texture2D dimension");
            }
            var buffers = specs.Select((s, i) => new ConstantBufferSlot(i, s.Size / 16, s.Masks)).ToArray();
            var eyes = specs.Any(s => s.Name == "UnityStereoEyeIndex") ? new[] { new BufferScalarLocation(System.Array.FindIndex(specs, s => s.Name == "UnityStereoEyeIndex"), 0, 0) } : new BufferScalarLocation[0];
            var rows = new List<StereoRowMapping>();
            if (result.StereoViewProjection) rows.Add(new StereoRowMapping(24, 8, 32));
            if (result.StereoScaleOffset) rows.Add(new StereoRowMapping(66, 2, 0));
            if (result.StereoCameraPosition) rows.Add(new StereoRowMapping(64, 2, 64));
            result.sourcePlan = new ProgramRetargetingPlan(stage, buffers, expectedTextures.Select(t => new TextureSlot(t.Register, t.Dimension == 3 ? 5 : 3)),
                expectedTextures.Select(t => t.Sampler), eyes, specs.Any(s => s.Name == "UnityStereoGlobals")
                    ? (int?)System.Array.FindIndex(specs, s => s.Name == "UnityStereoGlobals") : null, rows, false, stereo);
            return result;
        }

        private string AdditionalRequirement()
        {
            string detail = "UNFULFILLED original Unity " + version + " D3D11 " + family
                + (sourceVariant == RemainingShadowCasterSourceVariant.Original ? "" : " " + sourceVariant)
                + " ShadowCaster draw. Preserve all original pass order/state, Depth/Cube selectors, material properties/defaults/overrides, dependency pointers, original programs, resources/samplers, interpolation, arithmetic/control/discard, attachments/formats, depth clear/comparison, clipping/culling, viewport/scissor and light/face/slice scheduling. No shadow service or native producer is supplied. ";
            if (stage == 1)
            {
                detail += "Retain original object/world matrices, compiled normal-offset and exact light Float32 words, bias.z and bias.y near-clamp blending"
                    + (cube ? ". This original cube depth-texture branch has no radial-distance color. " : ", bias.x clip-w clamp/addition. ")
                    + (stereo ? "Copy original current shadow-draw VP bytes384/448 directly to private bytes512/576. " : "Copy original current shadow-draw VP byte272 directly to its private alias. ");
                if (family == RemainingShadowCasterFamily.TangentNormal || family == RemainingShadowCasterFamily.MatcapDither || family == RemainingShadowCasterFamily.ParallaxDither)
                    detail += "Retain original tangent/normal producer arithmetic, including native WorldTransformParams.w at byte156 and executable paired interpolator writes. ";
                if (family == RemainingShadowCasterFamily.GalaxyDither || family == RemainingShadowCasterFamily.CosmicDither || family == RemainingShadowCasterFamily.ParallaxDither)
                    detail += "Preserve original Projection.x at MONO byte80/SPS byte64 and compiled screen packing. "
                        + (stereo ? "Copy original ScaleOffset two-eye bytes1056/1072 to private bytes0/16 without recomputation; retain every Float32 word, including nonidentity scale/offset. " : "Preserve original MONO screen coordinates and producer link. ");
            }
            else
            {
                detail += "Retain original zero Float32 color, no SV_Depth, and all actually compiled Texture2D/Texture3D samples/discards, camera normalization, Fresnel/parallax/material arithmetic and authored ST/vector/scalar controls. ";
                if (family == RemainingShadowCasterFamily.MaskedTrailDither || family == RemainingShadowCasterFamily.TrailLite || family == RemainingShadowCasterFamily.GlowTrailDither || family == RemainingShadowCasterFamily.GalaxyDither
                    || family == RemainingShadowCasterFamily.CosmicDither || family == RemainingShadowCasterFamily.TextureFresnel || family == RemainingShadowCasterFamily.ParallaxDither)
                    detail += "Copy original complete Time-containing UnityPerCamera144/128 group and exact _Time.y words; no host clock or default is equivalent. ";
                if (family == RemainingShadowCasterFamily.MatcapDither || family == RemainingShadowCasterFamily.CosmicDither || family == RemainingShadowCasterFamily.TextureFresnel || family == RemainingShadowCasterFamily.ParallaxDither)
                    detail += stereo ? "Preserve original shadow camera xyz bytes1024/1040 in the private alias at those same offsets. " : "Preserve original shadow camera xyz at native byte64 in its private alias. ";
                else detail += "This fragment has no camera/VP/eye read; preserve actual paired interpolators and source-eye/destination correspondence. ";
                if (family == RemainingShadowCasterFamily.GalaxyDither) detail += "Preserve original Projection.x at MONO byte80/SPS byte64 and the linked packed screen coordinates. ";
                if (dither != null) detail += "Original native _DitherMaskLOD remains unfulfilled in its exact reported Texture3D/sampler slots. ";
            }
            detail += "Retain COMPLETE original native groups, unrelated fields/unread lanes/padding and property precedence. Private aliases copy only listed original four-byte fields directly; zero only unlisted destination padding, never source words. Never bind viewer camera/stereo globals or derived matrices as shadow substitutes. ";
            if (stereo) detail += "SPI replaces only actual original Int32 eye reads and carries instanceID&1 to destination layers0/1. Require exact source-eye/current shadow-destination agreement for every instance/fragment; layers are not face/cascade selectors. Reject draws lacking that correspondence. ";
            return detail + "Restore affected state before other passes. Aliases and PassRouting supply no source snapshot/assembly, native delivery or targets. Runtime admission and original visual parity remain unproved; reject registration until every original obligation is fulfilled.";
        }
        private sealed class AdditionalBuffer
        {
            internal readonly string Name;
            internal readonly int Size;
            internal readonly RuntimeBufferParameter[] Fields;
            internal readonly int[] Masks;
            internal AdditionalBuffer(string name, int size, RuntimeBufferParameter[] fields, Tuple<int, int>[] reads)
            {
                Name = name; Size = size; Fields = fields; Masks = new int[size / 16];
                foreach (var read in reads) Masks[read.Item1] = read.Item2;
            }
        }

        private static AdditionalBuffer[] AdditionalBuffers(RemainingShadowCasterFamily family, int stage, bool stereo, bool cube,
            RemainingShadowCasterSourceVariant sourceVariant = RemainingShadowCasterSourceVariant.Original)
        {
            int displacementTextureMask = sourceVariant == RemainingShadowCasterSourceVariant.MaskedTrailTextureTilingOnly ? 3 : 15;
            switch (family + ":" + stage + ":" + (stereo ? 1 : 0))
            {
                case "TangentNormal:1:0":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 160, new[] { new RuntimeBufferParameter("unity_WorldTransformParams", 144, 4), new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7), Tuple.Create(9, 8) }),
                        new AdditionalBuffer("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }, new[] { Tuple.Create(17, 15), Tuple.Create(18, 15), Tuple.Create(19, 15), Tuple.Create(20, 15) })
                    };
                case "TangentNormal:1:1":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 160, new[] { new RuntimeBufferParameter("unity_WorldTransformParams", 144, 4), new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7), Tuple.Create(9, 8) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }, new[] { Tuple.Create(24, 15), Tuple.Create(25, 15), Tuple.Create(26, 15), Tuple.Create(27, 15), Tuple.Create(28, 15), Tuple.Create(29, 15), Tuple.Create(30, 15), Tuple.Create(31, 15) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "TangentNormal:0:0":
                case "TangentNormal:0:1":
                    return new AdditionalBuffer[0];
                case "MaskedTrailDither:1:0":
                case "TrailLite:1:0":
                case "TransparencyDither:1:0":
                case "GlowTrailDither:1:0":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7) }),
                        new AdditionalBuffer("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }, new[] { Tuple.Create(17, 15), Tuple.Create(18, 15), Tuple.Create(19, 15), Tuple.Create(20, 15) })
                    };
                case "MaskedTrailDither:1:1":
                case "TrailLite:1:1":
                case "TransparencyDither:1:1":
                case "GlowTrailDither:1:1":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }, new[] { Tuple.Create(24, 15), Tuple.Create(25, 15), Tuple.Create(26, 15), Tuple.Create(27, 15), Tuple.Create(28, 15), Tuple.Create(29, 15), Tuple.Create(30, 15), Tuple.Create(31, 15) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "TrailLite:0:0":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 176, new[] { new RuntimeBufferParameter("_AlphaTexture_ST", 64, 4), new RuntimeBufferParameter("_SeperateAxis2", 80, 1), new RuntimeBufferParameter("_MovementSpeed", 84, 1), new RuntimeBufferParameter("_DisplacementTexture_ST", 96, 4), new RuntimeBufferParameter("_SeperateAxis1", 112, 1), new RuntimeBufferParameter("_DisplacementIntesity", 116, 1), new RuntimeBufferParameter("_DisplacementOffset", 120, 2), new RuntimeBufferParameter("_Brightness", 128, 1) }, new[] { Tuple.Create(4, 3), Tuple.Create(5, 3), Tuple.Create(6, 15), Tuple.Create(7, 15), Tuple.Create(8, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) })
                    };
                case "TrailLite:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 176, new[] { new RuntimeBufferParameter("_AlphaTexture_ST", 64, 4), new RuntimeBufferParameter("_SeperateAxis2", 80, 1), new RuntimeBufferParameter("_MovementSpeed", 84, 1), new RuntimeBufferParameter("_DisplacementTexture_ST", 96, 4), new RuntimeBufferParameter("_SeperateAxis1", 112, 1), new RuntimeBufferParameter("_DisplacementIntesity", 116, 1), new RuntimeBufferParameter("_DisplacementOffset", 120, 2), new RuntimeBufferParameter("_Brightness", 128, 1) }, new[] { Tuple.Create(4, 3), Tuple.Create(5, 3), Tuple.Create(6, 15), Tuple.Create(7, 15), Tuple.Create(8, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) })
                    };
                case "MatcapDither:1:0":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_WorldTransformParams", 144, 4), new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7), Tuple.Create(9, 8) }),
                        new AdditionalBuffer("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }, new[] { Tuple.Create(17, 15), Tuple.Create(18, 15), Tuple.Create(19, 15), Tuple.Create(20, 15) })
                    };
                case "MatcapDither:1:1":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_WorldTransformParams", 144, 4), new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7), Tuple.Create(9, 8) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }, new[] { Tuple.Create(24, 15), Tuple.Create(25, 15), Tuple.Create(26, 15), Tuple.Create(27, 15), Tuple.Create(28, 15), Tuple.Create(29, 15), Tuple.Create(30, 15), Tuple.Create(31, 15) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "MatcapDither:0:0":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 144, new[] { new RuntimeBufferParameter("_Bloomintensity", 96, 1), new RuntimeBufferParameter("_CustomGlowTextureunmatcapped_ST", 112, 4), new RuntimeBufferParameter("_UseTextureBloom", 128, 1) }, new[] { Tuple.Create(6, 1), Tuple.Create(7, 15), Tuple.Create(8, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3) }, new[] { Tuple.Create(4, 7) })
                    };
                case "MatcapDither:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 144, new[] { new RuntimeBufferParameter("_Bloomintensity", 96, 1), new RuntimeBufferParameter("_CustomGlowTextureunmatcapped_ST", 112, 4), new RuntimeBufferParameter("_UseTextureBloom", 128, 1) }, new[] { Tuple.Create(6, 1), Tuple.Create(7, 15), Tuple.Create(8, 1) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) }, new[] { Tuple.Create(64, 7), Tuple.Create(65, 7) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "TransparencyDither:0:0":
                case "TransparencyDither:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 112, new[] { new RuntimeBufferParameter("_Transparency", 96, 1) }, new[] { Tuple.Create(6, 1) })
                    };
                case "GalaxyDither:1:0":
                case "CosmicDither:1:0":
                    return new[]
                    {
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_ProjectionParams", 80, 4) }, new[] { Tuple.Create(5, 1) }),
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7) }),
                        new AdditionalBuffer("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }, new[] { Tuple.Create(17, 15), Tuple.Create(18, 15), Tuple.Create(19, 15), Tuple.Create(20, 15) })
                    };
                case "GalaxyDither:1:1":
                case "CosmicDither:1:1":
                    return new[]
                    {
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_ProjectionParams", 64, 4) }, new[] { Tuple.Create(4, 1) }),
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 176, new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoScaleOffset", 1056, 4, arrayCount: 2), new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }, new[] { Tuple.Create(24, 15), Tuple.Create(25, 15), Tuple.Create(26, 15), Tuple.Create(27, 15), Tuple.Create(28, 15), Tuple.Create(29, 15), Tuple.Create(30, 15), Tuple.Create(31, 15), Tuple.Create(66, 15), Tuple.Create(67, 15) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "GalaxyDither:0:0":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 112, new[] { new RuntimeBufferParameter("_Contrast", 64, 1), new RuntimeBufferParameter("_Frontbrightness", 68, 1), new RuntimeBufferParameter("_Glow", 96, 1) }, new[] { Tuple.Create(4, 3), Tuple.Create(6, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_Time", 0, 4), new RuntimeBufferParameter("_ProjectionParams", 80, 4) }, new[] { Tuple.Create(0, 2), Tuple.Create(5, 1) })
                    };
                case "GalaxyDither:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 112, new[] { new RuntimeBufferParameter("_Contrast", 64, 1), new RuntimeBufferParameter("_Frontbrightness", 68, 1), new RuntimeBufferParameter("_Glow", 96, 1) }, new[] { Tuple.Create(4, 3), Tuple.Create(6, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_Time", 0, 4), new RuntimeBufferParameter("_ProjectionParams", 64, 4) }, new[] { Tuple.Create(0, 2), Tuple.Create(4, 1) })
                    };
                case "CosmicDither:0:0":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 192, new[] { new RuntimeBufferParameter("_FieldSpeed", 68, 2), new RuntimeBufferParameter("_FieldSize", 76, 1), new RuntimeBufferParameter("_FieldIntensity", 80, 1), new RuntimeBufferParameter("_StarSpeed", 84, 2), new RuntimeBufferParameter("_StarSize", 92, 1), new RuntimeBufferParameter("_StarIntensity", 96, 1), new RuntimeBufferParameter("_FresnelBias", 100, 1), new RuntimeBufferParameter("_FresnelScale", 104, 1), new RuntimeBufferParameter("_FresnelPower", 108, 1), new RuntimeBufferParameter("_FresnelIntensity", 112, 1), new RuntimeBufferParameter("_FresnelSpeed", 116, 2), new RuntimeBufferParameter("_FresnelTexture_ST", 128, 4), new RuntimeBufferParameter("_OverallIntensity", 144, 1), new RuntimeBufferParameter("_Glow", 176, 1) }, new[] { Tuple.Create(4, 14), Tuple.Create(5, 15), Tuple.Create(6, 15), Tuple.Create(7, 7), Tuple.Create(8, 15), Tuple.Create(9, 1), Tuple.Create(11, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_Time", 0, 4), new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3) }, new[] { Tuple.Create(0, 2), Tuple.Create(4, 7) })
                    };
                case "CosmicDither:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 192, new[] { new RuntimeBufferParameter("_FieldSpeed", 68, 2), new RuntimeBufferParameter("_FieldSize", 76, 1), new RuntimeBufferParameter("_FieldIntensity", 80, 1), new RuntimeBufferParameter("_StarSpeed", 84, 2), new RuntimeBufferParameter("_StarSize", 92, 1), new RuntimeBufferParameter("_StarIntensity", 96, 1), new RuntimeBufferParameter("_FresnelBias", 100, 1), new RuntimeBufferParameter("_FresnelScale", 104, 1), new RuntimeBufferParameter("_FresnelPower", 108, 1), new RuntimeBufferParameter("_FresnelIntensity", 112, 1), new RuntimeBufferParameter("_FresnelSpeed", 116, 2), new RuntimeBufferParameter("_FresnelTexture_ST", 128, 4), new RuntimeBufferParameter("_OverallIntensity", 144, 1), new RuntimeBufferParameter("_Glow", 176, 1) }, new[] { Tuple.Create(4, 14), Tuple.Create(5, 15), Tuple.Create(6, 15), Tuple.Create(7, 7), Tuple.Create(8, 15), Tuple.Create(9, 1), Tuple.Create(11, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) }, new[] { Tuple.Create(64, 7), Tuple.Create(65, 7) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "GlowTrailDither:0:0":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 176, new[] { new RuntimeBufferParameter("_Fademask_ST", 96, 4), new RuntimeBufferParameter("_DisplacementSpeed", 116, 1), new RuntimeBufferParameter("_SeparateAxis2", 120, 1), new RuntimeBufferParameter("_Displacement_ST", 128, 4), new RuntimeBufferParameter("_SeparateAxis1", 144, 1), new RuntimeBufferParameter("_DisplacementIntensity", 148, 1), new RuntimeBufferParameter("_DisplacementOffset", 152, 2), new RuntimeBufferParameter("_Opacity", 160, 1) }, new[] { Tuple.Create(6, 15), Tuple.Create(7, 6), Tuple.Create(8, 15), Tuple.Create(9, 15), Tuple.Create(10, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) })
                    };
                case "GlowTrailDither:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 176, new[] { new RuntimeBufferParameter("_Fademask_ST", 96, 4), new RuntimeBufferParameter("_DisplacementSpeed", 116, 1), new RuntimeBufferParameter("_SeparateAxis2", 120, 1), new RuntimeBufferParameter("_Displacement_ST", 128, 4), new RuntimeBufferParameter("_SeparateAxis1", 144, 1), new RuntimeBufferParameter("_DisplacementIntensity", 148, 1), new RuntimeBufferParameter("_DisplacementOffset", 152, 2), new RuntimeBufferParameter("_Opacity", 160, 1) }, new[] { Tuple.Create(6, 15), Tuple.Create(7, 6), Tuple.Create(8, 15), Tuple.Create(9, 15), Tuple.Create(10, 1) }),
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) })
                    };
                case "TextureFresnel:1:0":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 160, new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7) }),
                        new AdditionalBuffer("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }, new[] { Tuple.Create(17, 15), Tuple.Create(18, 15), Tuple.Create(19, 15), Tuple.Create(20, 15) })
                    };
                case "TextureFresnel:1:1":
                    return new[]
                    {
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 160, new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }, new[] { Tuple.Create(24, 15), Tuple.Create(25, 15), Tuple.Create(26, 15), Tuple.Create(27, 15), Tuple.Create(28, 15), Tuple.Create(29, 15), Tuple.Create(30, 15), Tuple.Create(31, 15) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "TextureFresnel:0:0":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 112, new[] { new RuntimeBufferParameter("_FresnelRadius", 64, 1), new RuntimeBufferParameter("_FresnelIntensity", 68, 1), new RuntimeBufferParameter("_FresnelSpeed", 72, 2), new RuntimeBufferParameter("_Cutoff", 100, 1) }, new[] { Tuple.Create(4, 15), Tuple.Create(6, 2) }),
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_Time", 0, 4), new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3) }, new[] { Tuple.Create(0, 2), Tuple.Create(4, 7) })
                    };
                case "TextureFresnel:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 112, new[] { new RuntimeBufferParameter("_FresnelRadius", 64, 1), new RuntimeBufferParameter("_FresnelIntensity", 68, 1), new RuntimeBufferParameter("_FresnelSpeed", 72, 2), new RuntimeBufferParameter("_Cutoff", 100, 1) }, new[] { Tuple.Create(4, 15), Tuple.Create(6, 2) }),
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) }, new[] { Tuple.Create(64, 7), Tuple.Create(65, 7) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "ParallaxDither:1:0":
                    return new[]
                    {
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_ProjectionParams", 80, 4) }, new[] { Tuple.Create(5, 1) }),
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 160, new[] { new RuntimeBufferParameter("unity_WorldTransformParams", 144, 4), new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7), Tuple.Create(9, 8) }),
                        new AdditionalBuffer("UnityPerFrame", 368, new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }, new[] { Tuple.Create(17, 15), Tuple.Create(18, 15), Tuple.Create(19, 15), Tuple.Create(20, 15) })
                    };
                case "ParallaxDither:1:1":
                    return new[]
                    {
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_ProjectionParams", 64, 4) }, new[] { Tuple.Create(4, 1) }),
                        new AdditionalBuffer("UnityLighting", 768, new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }, new[] { Tuple.Create(0, 15) }),
                        new AdditionalBuffer("UnityShadows", 416, new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }, new[] { Tuple.Create(5, cube ? 6 : 7) }),
                        new AdditionalBuffer("UnityPerDraw", 160, new[] { new RuntimeBufferParameter("unity_WorldTransformParams", 144, 4), new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }, new[] { Tuple.Create(0, 15), Tuple.Create(1, 15), Tuple.Create(2, 15), Tuple.Create(3, 15), Tuple.Create(4, 7), Tuple.Create(5, 7), Tuple.Create(6, 7), Tuple.Create(9, 8) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoScaleOffset", 1056, 4, arrayCount: 2), new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }, new[] { Tuple.Create(24, 15), Tuple.Create(25, 15), Tuple.Create(26, 15), Tuple.Create(27, 15), Tuple.Create(28, 15), Tuple.Create(29, 15), Tuple.Create(30, 15), Tuple.Create(31, 15), Tuple.Create(66, 15), Tuple.Create(67, 15) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "ParallaxDither:0:0":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 112, new[] { new RuntimeBufferParameter("_tiling", 64, 1), new RuntimeBufferParameter("_Speed", 68, 1), new RuntimeBufferParameter("_Displacementintensity", 72, 1), new RuntimeBufferParameter("_Parallax", 76, 1) }, new[] { Tuple.Create(4, 15) }),
                        new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_Time", 0, 4), new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3) }, new[] { Tuple.Create(0, 2), Tuple.Create(4, 7) })
                    };
                case "ParallaxDither:0:1":
                    return new[]
                    {
                        new AdditionalBuffer("$Globals", 112, new[] { new RuntimeBufferParameter("_tiling", 64, 1), new RuntimeBufferParameter("_Speed", 68, 1), new RuntimeBufferParameter("_Displacementintensity", 72, 1), new RuntimeBufferParameter("_Parallax", 76, 1) }, new[] { Tuple.Create(4, 15) }),
                        new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) }),
                        new AdditionalBuffer("UnityStereoGlobals", 1088, new[] { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) }, new[] { Tuple.Create(64, 7), Tuple.Create(65, 7) }),
                        new AdditionalBuffer("UnityStereoEyeIndex", 16, new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }, new[] { Tuple.Create(0, 1) })
                    };
                case "MaskedTrailDither:0:0": return new[] { new AdditionalBuffer("$Globals", 192, new[] { new RuntimeBufferParameter("_FadeMask_ST", 64, 4), new RuntimeBufferParameter("_SeperateAxis2", 80, 1), new RuntimeBufferParameter("_MovementSpeed", 84, 1), new RuntimeBufferParameter("_DisplacementTexture_ST", 96, 4), new RuntimeBufferParameter("_SeperateAxis1", 112, 1), new RuntimeBufferParameter("_DisplacementIntesity", 116, 1), new RuntimeBufferParameter("_AlphaTexture_ST", 128, 4), new RuntimeBufferParameter("_DisplacementOffset", 144, 2), new RuntimeBufferParameter("_Brightness", 152, 1) }, new[] { Tuple.Create(4, 15), Tuple.Create(5, 3), Tuple.Create(6, displacementTextureMask), Tuple.Create(7, 3), Tuple.Create(8, 3), Tuple.Create(9, 7) }), new AdditionalBuffer("UnityPerCamera", 144, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) }) };
                case "MaskedTrailDither:0:1": return new[] { new AdditionalBuffer("$Globals", 192, new[] { new RuntimeBufferParameter("_FadeMask_ST", 64, 4), new RuntimeBufferParameter("_SeperateAxis2", 80, 1), new RuntimeBufferParameter("_MovementSpeed", 84, 1), new RuntimeBufferParameter("_DisplacementTexture_ST", 96, 4), new RuntimeBufferParameter("_SeperateAxis1", 112, 1), new RuntimeBufferParameter("_DisplacementIntesity", 116, 1), new RuntimeBufferParameter("_AlphaTexture_ST", 128, 4), new RuntimeBufferParameter("_DisplacementOffset", 144, 2), new RuntimeBufferParameter("_Brightness", 152, 1) }, new[] { Tuple.Create(4, 15), Tuple.Create(5, 3), Tuple.Create(6, displacementTextureMask), Tuple.Create(7, 3), Tuple.Create(8, 3), Tuple.Create(9, 7) }), new AdditionalBuffer("UnityPerCamera", 128, new[] { new RuntimeBufferParameter("_Time", 0, 4) }, new[] { Tuple.Create(0, 2) }) };
                default: throw new UnsupportedShaderException("Unqualified additional remaining ShadowCaster buffer family");
            }
        }

        private static void AdditionalProperties(RemainingShadowCasterFamily family, Dictionary<string, AssetTypeValueField> properties)
        {
            switch (family)
            {
                case RemainingShadowCasterFamily.TangentNormal:
                    Property(properties, "_CustomColors", 2);
                    break;
                case RemainingShadowCasterFamily.TrailLite:
                    Property(properties, "_CustomColors", 2);
                    Property(properties, "_Brightness", 2);
                    Property(properties, "_AlphaTexture", 4);
                    Property(properties, "_DisplacementTexture", 4);
                    Property(properties, "_DisplacementOffset", 1);
                    Property(properties, "_DisplacementIntesity", 3);
                    Property(properties, "_MovementSpeed", 2);
                    Property(properties, "_SeperateAxis1", 2);
                    Property(properties, "_SeperateAxis2", 2);
                    break;
                case RemainingShadowCasterFamily.MatcapDither:
                    Property(properties, "_Bloomintensity", 3);
                    Property(properties, "_CustomGlowTexturematcapped", 4);
                    Property(properties, "_CustomGlowTextureunmatcapped", 4);
                    Property(properties, "_UseTextureBloom", 3);
                    break;
                case RemainingShadowCasterFamily.TransparencyDither:
                    Property(properties, "_Transparency", 3);
                    break;
                case RemainingShadowCasterFamily.GalaxyDither:
                    Property(properties, "_Front", 4);
                    Property(properties, "_Middle", 4);
                    Property(properties, "_Back", 4);
                    Property(properties, "_Contrast", 2);
                    Property(properties, "_Frontbrightness", 2);
                    Property(properties, "_Glow", 2);
                    break;
                case RemainingShadowCasterFamily.CosmicDither:
                    Property(properties, "_CustomColors", 2);
                    Property(properties, "_Glow", 3);
                    Property(properties, "_OverallIntensity", 2);
                    Property(properties, "_CosmicFieldTexture", 4);
                    Property(properties, "_FieldIntensity", 2);
                    Property(properties, "_FieldSize", 2);
                    Property(properties, "_FieldSpeed", 1);
                    Property(properties, "_StarMapTexture", 4);
                    Property(properties, "_StarIntensity", 2);
                    Property(properties, "_StarSize", 2);
                    Property(properties, "_StarSpeed", 1);
                    Property(properties, "_FresnelTexture", 4);
                    Property(properties, "_FresnelIntensity", 2);
                    Property(properties, "_FresnelSpeed", 1);
                    Property(properties, "_FresnelBias", 2);
                    Property(properties, "_FresnelScale", 2);
                    Property(properties, "_FresnelPower", 2);
                    break;
                case RemainingShadowCasterFamily.GlowTrailDither:
                    Property(properties, "_CustomColors", 2);
                    Property(properties, "_AlphaTexture", 4);
                    Property(properties, "_Displacement", 4);
                    Property(properties, "_Fademask", 4);
                    Property(properties, "_DisplacementIntensity", 2);
                    Property(properties, "_DisplacementSpeed", 2);
                    Property(properties, "_DisplacementOffset", 1);
                    Property(properties, "_SeparateAxis1", 2);
                    Property(properties, "_SeparateAxis2", 2);
                    Property(properties, "_GlowRemapMultiplier", 2);
                    Property(properties, "_Opacity", 3);
                    break;
                case RemainingShadowCasterFamily.TextureFresnel:
                    Property(properties, "_CustomColors", 2);
                    Property(properties, "_Cutoff", 2);
                    Property(properties, "_fresneltexture", 4);
                    Property(properties, "_FresnelIntensity", 2);
                    Property(properties, "_FresnelRadius", 2);
                    Property(properties, "_FresnelSpeed", 1);
                    break;
                case RemainingShadowCasterFamily.ParallaxDither:
                    Property(properties, "_tiling", 2);
                    Property(properties, "_HeightMap", 4);
                    Property(properties, "_Parallax", 3);
                    Property(properties, "_MainTex", 4);
                    Property(properties, "_Speed", 2);
                    Property(properties, "_Displacementintensity", 2);
                    Property(properties, "_CustomColors", 2);
                    break;
                case RemainingShadowCasterFamily.MaskedTrailDither:
                    Property(properties, "_CustomColors", 2);
                    Property(properties, "_Brightness", 2);
                    Property(properties, "_AlphaTexture", 4);
                    Property(properties, "_DisplacementTexture", 4);
                    Property(properties, "_FadeMask", 4);
                    Property(properties, "_DisplacementOffset", 1);
                    Property(properties, "_DisplacementIntesity", 3);
                    Property(properties, "_MovementSpeed", 2);
                    Property(properties, "_SeperateAxis1", 2);
                    Property(properties, "_SeperateAxis2", 2);
                    break;
                default: throw new UnsupportedShaderException("Unqualified remaining ShadowCaster authored property family");
            }
        }

        private static AdditionalTexture[] AdditionalTextures(RemainingShadowCasterFamily family)
        {
            switch (family)
            {
                case RemainingShadowCasterFamily.TangentNormal: return new AdditionalTexture[0];
                case RemainingShadowCasterFamily.TrailLite: return new[] { new AdditionalTexture("_AlphaTexture", 0, 0, 2), new AdditionalTexture("_DisplacementTexture", 1, 1, 2), new AdditionalTexture("_DitherMaskLOD", 2, 2, 3) };
                case RemainingShadowCasterFamily.MatcapDither: return new[] { new AdditionalTexture("_CustomGlowTexturematcapped", 0, 0, 2), new AdditionalTexture("_CustomGlowTextureunmatcapped", 1, 1, 2), new AdditionalTexture("_DitherMaskLOD", 2, 2, 3) };
                case RemainingShadowCasterFamily.TransparencyDither: return new[] { new AdditionalTexture("_DitherMaskLOD", 0, 0, 3) };
                case RemainingShadowCasterFamily.GalaxyDither: return new[] { new AdditionalTexture("_Front", 0, 0, 2), new AdditionalTexture("_Middle", 1, 1, 2), new AdditionalTexture("_Back", 2, 2, 2), new AdditionalTexture("_DitherMaskLOD", 3, 3, 3) };
                case RemainingShadowCasterFamily.CosmicDither: return new[] { new AdditionalTexture("_CosmicFieldTexture", 0, 0, 2), new AdditionalTexture("_StarMapTexture", 1, 1, 2), new AdditionalTexture("_FresnelTexture", 2, 2, 2), new AdditionalTexture("_DitherMaskLOD", 3, 3, 3) };
                case RemainingShadowCasterFamily.GlowTrailDither: return new[] { new AdditionalTexture("_Fademask", 0, 0, 2), new AdditionalTexture("_Displacement", 1, 2, 2), new AdditionalTexture("_AlphaTexture", 2, 1, 2), new AdditionalTexture("_DitherMaskLOD", 3, 3, 3) };
                case RemainingShadowCasterFamily.TextureFresnel: return new[] { new AdditionalTexture("_fresneltexture", 0, 0, 2) };
                case RemainingShadowCasterFamily.ParallaxDither: return new[] { new AdditionalTexture("_HeightMap", 0, 0, 2), new AdditionalTexture("_MainTex", 1, 1, 2), new AdditionalTexture("_DitherMaskLOD", 2, 2, 3) };
                case RemainingShadowCasterFamily.MaskedTrailDither: return new[] { new AdditionalTexture("_FadeMask", 0, 0, 2), new AdditionalTexture("_DisplacementTexture", 1, 2, 2), new AdditionalTexture("_AlphaTexture", 2, 1, 2), new AdditionalTexture("_DitherMaskLOD", 3, 3, 3) };
                default: throw new UnsupportedShaderException("Unqualified remaining ShadowCaster texture family");
            }
        }

        private static bool AdditionalKeywords(RemainingShadowCasterFamily family, int selector, string[] global, string[] local)
        {
            switch (family + ":" + selector)
            {
                case "TangentNormal:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TangentNormal:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TangentNormal:6": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TangentNormal:7": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_SINGLE_PASS_STEREO", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TangentNormal:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TangentNormal:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TangentNormal:4": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TangentNormal:5": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_SINGLE_PASS_STEREO", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TrailLite:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TrailLite:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "TrailLite:6": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                case "TrailLite:7": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                case "TrailLite:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TrailLite:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "TrailLite:4": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                case "TrailLite:5": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                case "MatcapDither:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "MatcapDither:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "MatcapDither:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "MatcapDither:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "TransparencyDither:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TransparencyDither:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "TransparencyDither:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TransparencyDither:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "GalaxyDither:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "GalaxyDither:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "GalaxyDither:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "GalaxyDither:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:6": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "_CUSTOMCOLORS_ON" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:7": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO", "_CUSTOMCOLORS_ON" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:4": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "_CUSTOMCOLORS_ON" }) && local.SequenceEqual(new string[0]);
                case "CosmicDither:5": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO", "_CUSTOMCOLORS_ON" }) && local.SequenceEqual(new string[0]);
                case "GlowTrailDither:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_GLOWREMAPMULTIPLIER_X1" });
                case "GlowTrailDither:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_GLOWREMAPMULTIPLIER_X1" });
                case "GlowTrailDither:6": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_CustomColors", "_GLOWREMAPMULTIPLIER_X5" });
                case "GlowTrailDither:7": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_CustomColors", "_GLOWREMAPMULTIPLIER_X5" });
                case "GlowTrailDither:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_GLOWREMAPMULTIPLIER_X1" });
                case "GlowTrailDither:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_GLOWREMAPMULTIPLIER_X1" });
                case "GlowTrailDither:4": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_CustomColors", "_GLOWREMAPMULTIPLIER_X5" });
                case "GlowTrailDither:5": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_CustomColors", "_GLOWREMAPMULTIPLIER_X5" });
                case "TextureFresnel:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TextureFresnel:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TextureFresnel:6": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "_CUSTOMCOLORS" }) && local.SequenceEqual(new string[0]);
                case "TextureFresnel:7": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER", "_CUSTOMCOLORS" }) && local.SequenceEqual(new string[0]);
                case "TextureFresnel:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TextureFresnel:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "TextureFresnel:4": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "_CUSTOMCOLORS" }) && local.SequenceEqual(new string[0]);
                case "TextureFresnel:5": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER", "_CUSTOMCOLORS" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:6": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:7": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_SINGLE_PASS_STEREO", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_SINGLE_PASS_STEREO", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:4": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "ParallaxDither:5": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_SINGLE_PASS_STEREO", "_CUSTOMCOLORS_ON", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "MaskedTrailDither:0": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "MaskedTrailDither:1": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "MaskedTrailDither:6": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                case "MaskedTrailDither:7": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                case "MaskedTrailDither:2": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new string[0]);
                case "MaskedTrailDither:3": return global.SequenceEqual(new[] { "SHADOWS_CUBE", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new string[0]);
                case "MaskedTrailDither:4": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                case "MaskedTrailDither:5": return global.SequenceEqual(new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER", "UNITY_SINGLE_PASS_STEREO" }) && local.SequenceEqual(new[] { "_CUSTOMCOLORS_ON" });
                default: return false;
            }
        }

        private static void Property(Dictionary<string, AssetTypeValueField> properties, string semantic, int type)
            => Require(properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == type && Number(property, "m_Flags") == 0,
                "Remaining ShadowCaster requires exact authored property type/flags: " + semantic);

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
        {
            if (AdditionalFamily(family)) return new ShaderRuntimeRequirement("RemainingShadowCasterDraw", aliasPrefix, AdditionalRequirement(), subshader, pass);
            string detail = "UNFULFILLED original Unity " + version + " D3D11 " + family + " ShadowCaster draw. Retain all original pass order/state, selectors, material defaults/overrides, dependency pointers, resources, sampler assignment, shader math/control/discard, attachments/formats, depth clear/comparison, clipping/culling, viewport/scissor and light/face/slice scheduling. No shadow service or native producer is supplied. ";
            if (stage == 1)
            {
                bool normal = family == RemainingShadowCasterFamily.CustomNormal || family == RemainingShadowCasterFamily.Trail || family == RemainingShadowCasterFamily.Fresnel;
                detail += normal ? "Retain the compiled normal-offset path and exact original light-position Float32 words, object/world matrices and bias.z arithmetic. "
                    : "Retain the compiled legacy-position path with no normal-offset, world-to-object or light-position input. ";
                detail += cube ? "Preserve original bias.y near-clamp blending" + (normal ? " and bias.z" : "") + "; this is the depth-texture cube branch, with no radial-distance color. "
                    : "Preserve original bias.x clip-w clamp/addition, bias.y near-clamp blending" + (normal ? " and bias.z" : "") + ". ";
                detail += stereo ? "Copy source shadow-draw VP bytes384/448 to the independent draw alias512/576 without transposition/recomputation. "
                    : "Copy the exact original current shadow-draw VP at byte272 to its draw alias unchanged. ";
                if (family == RemainingShadowCasterFamily.Snap)
                    detail += "Retain the compiled snap/round/displacement arithmetic and authored _Resolution/_SnapIntensity. Preserve original shadow-draw camera xyz and view xy rows; MONO view remains byte144, SPS view128/192 maps directly to alias256/320 and camera1024/1040 remains at those offsets. No host camera, derived matrix or default is equivalent. ";
            }
            else if (family == RemainingShadowCasterFamily.Trail)
                detail += "Preserve all original192 material bytes and fade/displacement/alpha ordinary Texture2D samples, exactST/vector/scalar controls and original discard/zero color, with no SV_Depth. Copy the complete original UnityPerCamera144/128 group to its draw alias, retaining unread words/padding/property precedence; only original _Time.y is readable. No host clock, alpha reconstruction or replacement dither is equivalent. This fragment has no camera/VP/eye read; retain its paired vertex's original interpolators and source-eye/destination correspondence. ";
            else if (family == RemainingShadowCasterFamily.Fresnel)
                detail += "Preserve original96 material bytes with exact _Power/_Color/_Whiteout/_Glow authored types/defaults/overrides. Only their x lanes are read. Preserve camera-direction normalization, dot/log2/exp2, comparisons/discard and zero color, with no SV_Depth/textures. Preserve original shadow-draw camera xyz; MONO nativeCamera144 bytes64 remain at64; SPS nativecamera1024/1040 remains at1024/1040 in the private alias. No host camera substitute. ";
            else detail += "Retain the original resource-free zero Float32 fragment color and no SV_Depth/discard. No fragment camera/VP/light input is invented; retain the original paired producer links and coverage. ";
            detail += "Retain COMPLETE original native groups, including unrelated fields/unread lanes/padding and original property-resolution precedence. Private aliases copy only their listed original four-byte fields directly; zero only unlisted destination padding, never source words. Do not overwrite originals or bind viewer-camera/stereo globals as shadow substitutes. ";
            if (stereo)
                detail += "The SPI rewrite replaces only actual original Int32 eye reads and carries instanceID&1 to destination layers0/1. Require exact agreement with source-eye and current shadow-destination correspondence for every instance/fragment; layers are not face/cascade selectors. If correspondence cannot be established, reject the draw. ";
            detail += "Restore affected state before other passes. Aliases and PassRouting do not supply original source snapshotting/assembly, targets or native delivery. Runtime admission and original visual parity remain unproved; reject registration until every original draw obligation is fulfilled.";
            return new ShaderRuntimeRequirement("RemainingShadowCasterDraw", aliasPrefix, detail, subshader, pass);
        }
    }
}
