using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // These original material cohorts share only their static matrix and native
    // time contracts. Projection/camera-position owners and the older Trail
    // profiles retain independent qualification.
    internal static class MonoToSpiRegularNativeTimeProfile
    {
        internal sealed class Family
        {
            internal readonly string Version;
            internal readonly Tuple<string, int, int>[] Properties;
            internal readonly Tuple<string, int, int>[] Fields;
            internal readonly string[] Textures;
            internal readonly int[] Samplers, Masks;
            internal readonly int Bytes, Pairs, Lod;
            internal readonly bool Color, Additive, AlphaBlend, PropertyCull, PremultipliedAlpha;

            internal Family(string version, Tuple<string, int, int>[] properties, Tuple<string, int, int>[] fields,
                int bytes, int[] masks, string[] textures, int[] samplers, int pairs = 1,
                bool color = false, bool additive = false, bool alphaBlend = false, bool propertyCull = false, bool premultipliedAlpha = false)
            {
                Version = version; Properties = properties; Fields = fields; Bytes = bytes; Masks = masks;
                Textures = textures; Samplers = samplers; Pairs = pairs; Color = color;
                Additive = additive; AlphaBlend = alphaBlend; PropertyCull = propertyCull; PremultipliedAlpha = premultipliedAlpha; Lod = additive || premultipliedAlpha ? 0 : 100;
            }
        }

        private static Tuple<string, int, int> P(string name, int type, int flags = 0) => Tuple.Create(name, type, flags);
        private static Tuple<string, int, int> F(string name, int offset, int dimension) => Tuple.Create(name, offset, dimension);
        private static readonly Family[] Families = {
            new Family("2019.3.15f1",
                new[] { P("_GlowColourTex", 4), P("_Glow", 2), P("_ColourIntensity", 2), P("_ScrollSpeed", 1),
                    P("_Red", 2), P("_Blue", 2), P("_Greem", 2), P("_CullMode2", 3) },
                new[] { F("_ColourIntensity", 36, 1), F("_ScrollSpeed", 40, 2), F("_GlowColourTex_ST", 48, 4),
                    F("_Red", 64, 1), F("_Greem", 68, 1), F("_Blue", 72, 1), F("_Glow", 76, 1) },
                80, new[] { 0, 0, 14, 15, 15 }, new[] { "_GlowColourTex" }, new[] { 0 }, propertyCull: true),
            new Family("2019.3.2f1",
                new[] { P("_PreviewColor", 0), P("_BaseTexture", 4), P("_FadeMask", 4), P("_Brightness", 2),
                    P("_Glow", 3), P("_GradientColour", 0), P("_GradientAngle", 3), P("_Offset", 3), P("_Falloff", 3),
                    P("_XDistortion", 4), P("_XIntensity", 3), P("_XSpeed", 1), P("_YDistortion", 4),
                    P("_YIntensity", 3), P("_YSpeed", 1), P("_texcoord", 4, 1) },
                new[] { F("_PreviewColor", 32, 4), F("_GradientColour", 48, 4), F("_GradientAngle", 64, 1),
                    F("_Falloff", 68, 1), F("_Offset", 72, 1), F("_Brightness", 76, 1), F("_XSpeed", 80, 2),
                    F("_XDistortion_ST", 96, 4), F("_XIntensity", 112, 1), F("_YSpeed", 116, 2),
                    F("_YDistortion_ST", 128, 4), F("_YIntensity", 144, 1), F("_BaseTexture_ST", 160, 4),
                    F("_FadeMask_ST", 176, 4), F("_Glow", 192, 1) },
                208, new[] { 0, 0, 7, 7, 15, 3, 15, 7, 15, 1, 15, 15, 1 },
                new[] { "_XDistortion", "_YDistortion", "_BaseTexture", "_FadeMask" }, new[] { 1, 2, 0, 3 },
                color: true, additive: true),
            new Family("2019.3.2f1",
                new[] { P("_CustomColors", 2), P("_Color", 0), P("_HaloTexture", 4), P("_Tiling", 1),
                    P("_Offset", 1), P("_FieldSpeed", 1), P("_Glow", 3), P("_alpha", 2) },
                new[] { F("_FieldSpeed", 32, 2), F("_Tiling", 40, 2), F("_Offset", 48, 2), F("_alpha", 56, 1),
                    F("_Color", 64, 4), F("_Glow", 80, 1) },
                96, new[] { 0, 0, 15, 7, 7, 1 }, new[] { "_HaloTexture" }, new[] { 0 }),
            new Family("2019.3.2f1",
                new[] { P("_Color", 0), P("_ColorIntensity", 3), P("_CustomColors", 2), P("_Texture", 4),
                    P("_Speed", 2), P("_ScrollDirection", 1), P("_Size", 3) },
                new[] { F("_Size", 32, 1), F("_ScrollDirection", 36, 2), F("_Speed", 44, 1),
                    F("_Color", 48, 4), F("_ColorIntensity", 64, 1) },
                80, new[] { 0, 0, 15, 15, 1 }, new[] { "_Texture" }, new[] { 0 }, pairs: 2),
            new Family("2019.3.2f1",
                new[] { P("_CustomColors", 2), P("_Trail", 4), P("_Tiling", 1), P("_DisplacementSpeed", 1),
                    P("_Speed", 1), P("_ofbackground", 1), P("_Glow", 3), P("_Backroundstrength", 3), P("_Displace", 4),
                    P("_Offset", 1), P("_displacementintensity", 3), P("_background", 4), P("_Color", 0) },
                new[] { F("_Color", 32, 4), F("_DisplacementSpeed", 48, 3), F("_Tiling", 64, 2), F("_Offset", 72, 2),
                    F("_displacementintensity", 80, 1), F("_Speed", 84, 3), F("_Glow", 96, 1),
                    F("_ofbackground", 100, 3), F("_Backroundstrength", 112, 1) },
                128, new[] { 0, 0, 7, 3, 15, 7, 7, 1 }, new[] { "_Displace", "_Trail", "_background" },
                new[] { 1, 0, 2 }, pairs: 2, alphaBlend: true),
            new Family("2019.3.15f1",
                new[] { P("_Color", 0), P("_CustomColors", 2), P("_Glow", 3), P("_RGBIntensity", 2),
                    P("_DistortionTexture", 4), P("_MainTexture", 4), P("_DistortionIntensity", 3),
                    P("_DistortionSpeed", 1), P("_DistortionSize", 1), P("_texcoord", 4, 1) },
                new[] { F("_DistortionSpeed", 32, 2), F("_DistortionSize", 40, 2), F("_DistortionIntensity", 48, 1),
                    F("_Color", 64, 4), F("_RGBIntensity", 80, 1), F("_MainTexture_ST", 96, 4), F("_Glow", 112, 1) },
                128, new[] { 0, 0, 15, 1, 15, 1, 15, 1 }, new[] { "_DistortionTexture", "_MainTexture" },
                new[] { 1, 0 }, color: true, premultipliedAlpha: true)
        };

        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms");
            if ((vertices.Count != 1 && vertices.Count != 2) || pixels.Count != vertices.Count) return false;
            if (!vertices.All(r => Number(r, "m_ShaderRequirements") == 227 && Number(r, "m_ShaderHardwareTier") == 3
                    && Number(r, "m_GpuProgramType") == 15)
                || !pixels.All(r => Number(r, "m_ShaderRequirements") == 227 && Number(r, "m_ShaderHardwareTier") == 3
                    && Number(r, "m_GpuProgramType") == 17)) return false;
            return vertices.All(r => Items(r, "m_ConstantBuffers").Select(g => name(Number(g, "m_NameIndex")))
                .SequenceEqual(new[] { "UnityPerDraw", "UnityPerFrame" }))
                && pixels.All(r => {
                    var groups = Items(r, "m_ConstantBuffers");
                    if (groups.Count != 2 || name(Number(groups[0], "m_NameIndex")) != "$Globals"
                        || !new[] { 80L, 96L, 128L, 208L }.Contains(Number(groups[0], "m_Size"))
                        || name(Number(groups[1], "m_NameIndex")) != "UnityPerCamera") return false;
                    var fields = Items(groups[1], "m_VectorParams");
                    return fields.Count == 1 && name(Number(fields[0], "m_NameIndex")) == "_Time";
                });
        }

        internal static QualifiedOwner RequireOwner(AssetTypeValueField tree, string version, AssetTypeValueField pass,
            AssetTypeValueField[] vertices, AssetTypeValueField[] pixels, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            var family = Families.SingleOrDefault(f => f.Version == version && MatchProperties(f, properties));
            Require(family != null, "Unqualified original regular native-time material cohort");
            var owner = new QualifiedOwner(family);
            var form = Field(tree, "m_ParsedForm"); var subshaders = Items(form, "m_SubShaders");
            Require(Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L })
                && subshaders.Count == 1 && Items(subshaders[0], "m_Passes").Count == 1
                && Items(tree, "m_Dependencies").Count == 0 && Items(form, "m_Dependencies").Count == 0
                && Text(form, "m_FallbackName") == "", "Unqualified regular native-time source/backend/dependency cohort");
            Require(Number(subshaders[0], "m_LOD") == family.Lod && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_Name") == "" && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified regular native-time pass/capability cohort");
            Require(vertices.Length == family.Pairs && pixels.Length == family.Pairs,
                "Incomplete regular native-time stage selector cohort");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Unqualified regular native-time executable stage");
            string[] subTags = family.Additive ? new[] { "IGNOREPROJECTOR", "true", "PreviewType", "Plane", "QUEUE", "Transparent", "RenderType", "Transparent" }
                : family.PremultipliedAlpha ? new[] { "QUEUE", "Transparent", "RenderType", "Transparent" }
                : new[] { "RenderType", "Opaque" };
            string[] passTags = family.Additive ? new[] { "IGNOREPROJECTOR", "true", "LIGHTMODE", "FORWARDBASE", "PreviewType", "Plane", "QUEUE", "Transparent", "RenderType", "Transparent" }
                : family.PremultipliedAlpha ? new[] { "LIGHTMODE", "FORWARDBASE", "QUEUE", "Transparent", "RenderType", "Transparent" }
                : new[] { "LIGHTMODE", "FORWARDBASE", "RenderType", "Opaque" };
            RequireTags(Field(subshaders[0], "m_Tags"), subTags);
            RequireTags(Field(Field(pass, "m_State"), "m_Tags"), passTags);
            RequireState(Field(pass, "m_State"), family);
            for (int i = 0; i < family.Pairs; i++)
                foreach (bool vertex in new[] { true, false })
                {
                    var record = (vertex ? vertices : pixels)[i];
                    string[] keys = i == 0 ? new string[0] : new[] { "_CUSTOMCOLORS_ON" };
                    Require(Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(keys)
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                        && Number(record, "m_BlobIndex") == (vertex ? i : family.Pairs + i),
                        "Unqualified regular native-time selectors/model/tier/program order");
                    if (vertex) RequireVertex(record, name, family.Color); else owner.PixelPlan(record, name);
                }
            return owner;
        }

        private static bool MatchProperties(Family family, Dictionary<string, AssetTypeValueField> properties)
            => properties.Count == family.Properties.Length && family.Properties.All(f => properties.TryGetValue(f.Item1, out var p)
                && Number(p, "m_Type") == f.Item2 && Number(p, "m_Flags") == f.Item3
                && Number(Field(p, "m_DefTexture"), "m_TexDim") == (f.Item2 == 4 ? 2 : 1));

        private static void RequireTags(AssetTypeValueField field, string[] expected)
        {
            var tags = Items(field, "tags");
            Require(tags.Count * 2 == expected.Length && tags.SelectMany(t => new[] { Text(t, "first"), Text(t, "second") })
                .SequenceEqual(expected), "Unqualified regular native-time ordered tags");
        }

        private static void RequireState(AssetTypeValueField state, Family family)
        {
            Require(!Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Number(state, "fogMode") == -1
                && Number(state, "m_LOD") == family.Lod, "Unqualified regular native-time lighting/fog/LOD state");
            foreach (var f in new[] { F("zClip", 1, 0), F("zTest", 4, 0), F("zWrite", family.Additive || family.AlphaBlend || family.PremultipliedAlpha ? 0 : 1, 0),
                F("culling", family.Additive || family.AlphaBlend || family.PropertyCull ? 0 : 2, 0), F("offsetFactor", 0, 0),
                F("offsetUnits", 0, 0), F("alphaToMask", 0, 0) })
                RequireValue(Field(state, f.Item1), f.Item2, f.Item1 == "culling" && family.PropertyCull ? "_CullMode2" : "<noninit>");
            for (int i = 0; i < 8; i++)
            {
                var blend = Field(state, "rtBlend" + i); bool first = i == 0;
                foreach (var f in new[] { F("srcBlend", first && family.AlphaBlend ? 5 : 1, 0),
                    F("destBlend", first ? family.AlphaBlend || family.PremultipliedAlpha ? 10 : family.Additive ? 1 : 0 : 0, 0),
                    F("srcBlendAlpha", first && family.AlphaBlend ? 5 : 1, 0),
                    F("destBlendAlpha", first ? family.AlphaBlend || family.PremultipliedAlpha ? 10 : family.Additive ? 1 : 0 : 0, 0),
                    F("blendOp", 0, 0), F("blendOpAlpha", 0, 0), F("colMask", 15, 0) }) RequireValue(Field(blend, f.Item1), f.Item2);
            }
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (string operation in new[] { "pass", "fail", "zFail", "comp" })
                    RequireValue(Field(Field(state, face), operation), operation == "comp" ? 8 : 0);
            RequireValue(Field(state, "stencilReadMask"), 255); RequireValue(Field(state, "stencilWriteMask"), 255);
            RequireValue(Field(state, "stencilRef"), 0);
            foreach (string field in new[] { "fogStart", "fogEnd", "fogDensity" })
                RequireValue(Field(state, field), 0, "unity_Fog" + field.Substring(3));
            var fog = Field(state, "fogColor");
            Require(Text(fog, "name") == "unity_FogColor", "Unqualified regular native-time fog color binding");
            foreach (string component in new[] { "x", "y", "z", "w" }) RequireValue(Field(fog, component), 0);
        }

        private static void RequireValue(AssetTypeValueField field, float value, string name = "<noninit>")
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == name,
                "Unqualified regular native-time state: " + field.FieldName);

        private static void NoLoose(AssetTypeValueField record)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported regular native-time loose/structured binding");
        }

        private static List<AssetTypeValueField> RequireGroups(AssetTypeValueField record, Func<long, string> name, string[] names, int[] sizes)
        {
            NoLoose(record); var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == names.Length && bindings.Count == names.Length, "Unqualified regular native-time group count");
            for (int i = 0; i < groups.Count; i++)
                Require(name(Number(groups[i], "m_NameIndex")) == names[i] && Number(groups[i], "m_Size") == sizes[i]
                    && Number(bindings[i], "m_NameIndex") == Number(groups[i], "m_NameIndex") && Number(bindings[i], "m_Index") == i
                    && Items(groups[i], "m_StructParams").Count == 0, "Unqualified regular native-time original group/binding");
            return groups;
        }

        private static void RequireFields(AssetTypeValueField group, Func<long, string> name, Tuple<string, int, int>[] expected, bool matrix = false)
        {
            var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(fields.Count == expected.Length && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                "Unqualified regular native-time field count");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], matrix ? "m_RowCount" : "m_Dim") == expected[i].Item3 && Number(fields[i], "m_Type") == 0
                    && Number(fields[i], "m_ArraySize") == 0, "Unqualified regular native-time Float32 field: " + expected[i].Item1);
        }

        private static void RequireChannels(AssetTypeValueField record, bool vertex, bool color)
        {
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            int[] sources = !vertex ? new int[0] : color ? new[] { 0, 3, 4 } : new[] { 0, 4 };
            int[] targets = !vertex ? new int[0] : color ? new[] { 0, 3, 5 } : new[] { 0, 5 };
            Require(Number(channels, "m_SourceMap") == (vertex ? 25 : 0) && pairs.Count == sources.Length
                && pairs.Select((p, i) => Number(p, "source") == sources[i] && Number(p, "target") == targets[i]).All(v => v),
                "Unqualified regular native-time mesh channel metadata");
        }

        private static void RequireVertex(AssetTypeValueField record, Func<long, string> name, bool color)
        {
            var groups = RequireGroups(record, name, new[] { "UnityPerDraw", "UnityPerFrame" }, new[] { 176, 368 });
            RequireFields(groups[0], name, new[] { F("unity_ObjectToWorld", 0, 4) }, true);
            RequireFields(groups[1], name, new[] { F("unity_MatrixVP", 272, 4) }, true);
            Require(Items(record, "m_TextureParams").Count == 0, "Regular native-time vertex resources are unqualified");
            RequireChannels(record, true, color);
        }

        internal sealed class QualifiedOwner
        {
            private readonly Family family;
            internal QualifiedOwner(Family family) { this.family = family; }

            internal ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name)
            {
                var groups = RequireGroups(record, name, new[] { "$Globals", "UnityPerCamera" }, new[] { family.Bytes, 144 });
                RequireFields(groups[0], name, family.Fields); RequireFields(groups[1], name, new[] { F("_Time", 0, 4) });
                RequireChannels(record, false, false);
                var textures = Items(record, "m_TextureParams");
                Require(textures.Count == family.Textures.Length, "Unqualified regular native-time resource count");
                for (int i = 0; i < textures.Count; i++)
                    Require(name(Number(textures[i], "m_NameIndex")) == family.Textures[i] && Number(textures[i], "m_Index") == i
                        && Number(textures[i], "m_SamplerIndex") == family.Samplers[i] && Number(textures[i], "m_Dim") == 2
                        && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified regular native-time ordinary Texture2D/sampler");
                return new ProgramRetargetingPlan(0, new[] { new ConstantBufferSlot(0, family.Bytes / 16, family.Masks),
                    new ConstantBufferSlot(1, 9, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }) },
                    family.Textures.Select((t, i) => new TextureSlot(i, 3)), family.Samplers,
                    new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            }

            internal void RequireInputs(StageConversionReport report, bool vertex)
            {
                var inputs = report.OriginalInputs;
                Require(!report.UsesFragmentDiscard && !report.WritesFragmentDepth && inputs != null
                    && inputs.Count == (vertex || family.Color ? 3 : 2), "Unqualified regular native-time consumed stage interface");
                for (int i = 0; i < inputs.Count; i++)
                {
                    string semantic = i == 0 ? vertex ? "POSITION" : "SV_POSITION" : vertex || family.Color ? i == 1 ? "COLOR" : "TEXCOORD" : "TEXCOORD";
                    int mask = i == 0 ? vertex ? 7 : 0 : semantic == "COLOR" ? family.Color ? vertex || family.PremultipliedAlpha ? 15 : 7 : 0 : 3;
                    var input = inputs[i];
                    Require(input.Semantic.Equals(semantic, StringComparison.OrdinalIgnoreCase) && input.SemanticIndex == (semantic == "TEXCOORD" && !vertex ? 1 : 0)
                        && input.Register == i && input.ComponentType == 3 && input.SystemValue == (!vertex && i == 0 ? 1 : 0)
                        && input.SignatureMask == 15 && input.UsedMask == mask && input.DeclaredMask == mask && input.ConsumedMask == mask,
                        "Unqualified regular native-time input: " + semantic);
                }
            }

            internal IReadOnlyList<ShaderRuntimeRequirement> Requirements() => new[] {
                new ShaderRuntimeRequirement("MonoToSpiRegularNativeTimeInputs", "UnityPerCamera",
                    "UNFULFILLED original " + family.Version + " native-time/material draw ownership. Preserve original PS cb1 UnityPerCamera/144 with the sole Float32 _Time vec4 at byte0, all144stored bytes including unread words/padding, and native frame, time-scale, pause, update and lifetime conventions. The compiled source reads only y; do not reconstruct a clock, override time from material/renderer values, supply defaults, zero unlisted words or bind a replacement/alias. Both eyes require the same original-frame native time after producer update and before this pass. Preserve all authored defaults/overrides, generated texture transforms, complete separate " + family.Bytes + "-byte material group, ordinary Texture2D identities/dimensions/samplers and original arithmetic. Retain native VS cb0 UnityPerDraw/176 and all its source words/padding; same-eye VP in cb1 UnityStereoViewBuffer/1056 at byte512 with64-byte eye stride remains an unfulfilled native producer/binding obligation. Preserve consumed position/UV and " + (family.Color ? "vertex color" : "the original unused color signature") + ", selector pairs, exact state/tags/ordering, targets and draw lifetime. PS stays byteexact with no invented eye/camera input. Native values, selection, same-eye targets/layer delivery and runtime admission remain unfulfilled.", 0, 0),
                new ShaderRuntimeRequirement("MonoToSpiRegularNativeTimeInstancingCapability", "m_HasInstancingVariant",
                    "UNFULFILLED original capability and variant selection. Preserve m_HasInstancingVariant=true and the complete " + family.Pairs + " original static MONO VS/PS selector pair(s) exactly; no procedural variant, source draw-generated inputs or instance-buffer reads is qualified. The capability flag does not establish executable object instancing or native delivery. Added SPI eye/layer mechanics do not authorize synthesizing missing object variants, changing source flags, generic native registration or runtime admission.", 0, 0)
            };

            internal void RequirePair(byte[] originalVertex, byte[] originalPixel, StageConversionResult vertex, StageConversionResult pixel)
            {
                RequirePreserved(originalPixel.SequenceEqual(pixel.Program) && pixel.Report.EyeInputRegister == -1,
                    "Regular native-time fragment changed or gained an invented eye input");
                var source = ReadProgram(originalVertex); var output = ReadProgram(vertex.Program);
                Require(source.Outputs.Count == (family.Color ? 3 : 2) && output.Outputs.Count == source.Outputs.Count + 1,
                    "Unqualified regular native-time output interface");
                for (int i = 0; i < source.Outputs.Count; i++)
                    Require(source.Outputs[i].Same(output.Outputs[i]), "Regular native-time original vertex output changed");
                foreach (var input in pixel.Report.OriginalInputs.Where(i => i.ConsumedMask != 0))
                {
                    var producer = source.Outputs.SingleOrDefault(s => s.Name.Equals(input.Semantic, StringComparison.OrdinalIgnoreCase) && s.Index == input.SemanticIndex);
                    Require(producer != null && producer.System == input.SystemValue && producer.Type == input.ComponentType
                        && (input.ConsumedMask & ~producer.Mask) == 0 && (input.ConsumedMask & producer.Unwritten) == 0
                        && source.Writes.TryGetValue(producer.Register, out var written) && (input.ConsumedMask & ~written) == 0,
                        "Regular native-time consumed varying has no actual original vertex write");
                }
                var layer = output.Outputs.Last();
                Require(layer.Name == "SV_RenderTargetArrayIndex" && layer.Index == 0 && layer.System == 4 && layer.Type == 1
                    && layer.Register == vertex.Report.EyeOutputRegister && layer.Mask == 1 && layer.Unwritten == 14
                    && output.LayerDeclared, "Unqualified regular native-time UInt32 vertex layer delivery");
            }
        }

        private sealed class Output
        {
            internal string Name;
            internal uint Index, System, Type, Register;
            internal int Mask, Unwritten;
            internal bool Same(Output other) => Name == other.Name && Index == other.Index && System == other.System
                && Type == other.Type && Register == other.Register && Mask == other.Mask && Unwritten == other.Unwritten;
        }

        private sealed class Program
        {
            internal readonly List<Output> Outputs = new List<Output>();
            internal readonly Dictionary<uint, int> Writes = new Dictionary<uint, int>();
            internal bool LayerDeclared;
        }

        private static Program ReadProgram(byte[] bytes)
        {
            RequireProgram(D3D11ProgramValidator.Validate(bytes).RejectionKind, "Invalid regular native-time interface proof input");
            var result = new Program();
            for (int i = 0; i < BitConverter.ToUInt32(bytes, 28); i++)
            {
                int at = checked((int)BitConverter.ToUInt32(bytes, 32 + 4 * i)); string tag = Encoding.ASCII.GetString(bytes, at, 4); int data = at + 8;
                if (tag == "OSGN")
                    for (int n = 0; n < BitConverter.ToUInt32(bytes, data); n++)
                    {
                        int row = data + 8 + 24 * n, text = data + checked((int)BitConverter.ToUInt32(bytes, row)), end = text;
                        while (bytes[end] != 0) end++;
                        result.Outputs.Add(new Output { Name = Encoding.ASCII.GetString(bytes, text, end - text), Index = BitConverter.ToUInt32(bytes, row + 4),
                            System = BitConverter.ToUInt32(bytes, row + 8), Type = BitConverter.ToUInt32(bytes, row + 12), Register = BitConverter.ToUInt32(bytes, row + 16),
                            Mask = bytes[row + 20], Unwritten = bytes[row + 21] });
                    }
                else if (tag == "SHDR" || tag == "SHEX")
                {
                    int words = checked((int)BitConverter.ToUInt32(bytes, at + 4)) / 4;
                    for (int n = 2; n < words;)
                    {
                        uint token = BitConverter.ToUInt32(bytes, data + n * 4); int opcode = (int)(token & 2047), length = (int)(token >> 24 & 127);
                        RequireValid(length > 0 && length <= words - n, "Invalid regular native-time instruction span");
                        if (opcode == 103 && length == 4 && (token & 0x00fff800) == 0
                            && (BitConverter.ToUInt32(bytes, data + (n + 1) * 4) & 0xfff) == 0x12
                            && BitConverter.ToUInt32(bytes, data + (n + 3) * 4) == 4) result.LayerDeclared = true;
                        if (opcode == 0 || opcode == 50 || opcode == 54 || opcode == 56)
                        {
                            uint operand = BitConverter.ToUInt32(bytes, data + (n + 1) * 4);
                            if ((operand >> 12 & 255) == 2)
                            {
                                Require((operand & 0xfff0000f) == 0x100002, "Unqualified regular native-time output write operand");
                                uint register = BitConverter.ToUInt32(bytes, data + (n + 2) * 4);
                                result.Writes.TryGetValue(register, out int mask); result.Writes[register] = mask | (int)(operand >> 4 & 15);
                            }
                        }
                        n += length;
                    }
                }
            }
            return result;
        }
    }
}
