using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Complete static/procedural MONO/SPS source families. Native delivery is
    // deliberately separate from the compiled index and stage-link proofs.
    internal static class LegacyProceduralParticleProfile
    {
        private const string Stereo = "UNITY_SINGLE_PASS_STEREO", Procedural = "PROCEDURAL_INSTANCING_ON", Alpha = "_ALPHABLEND_ON";
        private const string Resource = "unity_ParticleInstanceData";
        private static readonly string[] OtherStages = { "progGeometry", "progHull", "progDomain", "progRayTracing" };
        private static readonly string[] PropertyNames = { "_MainTex", "_Color", "_Cutoff", "_BumpScale", "_BumpMap", "_EmissionColor", "_EmissionMap",
            "_DistortionStrength", "_DistortionBlend", "_SoftParticlesNearFadeDistance", "_SoftParticlesFarFadeDistance", "_CameraNearFadeDistance",
            "_CameraFarFadeDistance", "_Mode", "_ColorMode", "_FlipbookMode", "_LightingEnabled", "_DistortionEnabled", "_EmissionEnabled", "_BlendOp",
            "_SrcBlend", "_DstBlend", "_ZWrite", "_Cull", "_SoftParticlesEnabled", "_CameraFadingEnabled", "_SoftParticleFadeParams", "_CameraFadeParams",
            "_ColorAddSubDiff", "_DistortionStrengthScaled" };
        private static readonly int[] PropertyTypes = { 4, 0, 3, 2, 4, 0, 4, 2, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2 };

        private static bool IsSourceVersion(string version)
            => version == "2018.1.6f1" || version == "2019.3.1f1" || version == "2019.3.2f1" || version == "2019.3.14f1" || version == "2019.3.15f1";

        internal static bool IsOwnerShape(AssetTypeValueField tree, string version)
        {
            if (!IsSourceVersion(version)) return false;
            var properties = Items(Field(Field(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            if (properties.Count != PropertyNames.Length || !properties.Select(p => Text(p, "m_Name")).SequenceEqual(PropertyNames)
                || !properties.Select(p => (int)Number(p, "m_Type")).SequenceEqual(PropertyTypes)) return false;
            if (version == "2019.3.15f1") return true;
            if (version == "2018.1.6f1")
            {
                var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count != 1) return false; var cohort = Items(subs[0], "m_Passes");
                return cohort.Count == 3 && Number(cohort[0], "m_Type") == 2
                    && Mode(cohort[1]) == "SHADOWCASTER" && Mode(cohort[2]) == "FORWARDBASE"
                    && cohort.Skip(1).All(p => new[] { "progVertex", "progFragment" }.All(stage => Items(Field(p, stage), "m_SubPrograms")
                        .All(r => ValidSelector(Mode(p) == "SHADOWCASTER", Global(r, Names(p)), Local(r, Names(p)), true))));
            }
            var subshaders = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            if (subshaders.Count != 1) return false;
            var passes = Items(subshaders[0], "m_Passes");
            if (passes.Count != 3 || Number(passes[0], "m_Type") != 2
                || Mode(passes[1]) != "SHADOWCASTER" || Mode(passes[2]) != "FORWARDBASE") return false;
            return passes.Skip(1).All(pass =>
            {
                var name = Names(pass);
                return new[] { "progVertex", "progFragment" }.All(stage =>
                {
                    var records = Items(Field(pass, stage), "m_SubPrograms");
                    return records.Count == 16 && records.All(record => ValidSelector(Mode(pass) == "SHADOWCASTER",
                        Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray(),
                        Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray()));
                });
            });
        }

        internal static bool IsPass(AssetTypeValueField pass, string version)
            => IsSourceVersion(version) && Number(pass, "m_Type") == 0 && (Mode(pass) == "SHADOWCASTER" || Mode(pass) == "FORWARDBASE");

        internal static void RequireOwner(AssetTypeValueField tree, string version)
        {
            Require(IsOwnerShape(tree, version), "Unqualified original procedural particle material/version");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1, "Original procedural particles require one subshader");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count == 3 && Number(passes[0], "m_Type") == 2 && Text(passes[0], "m_TextureName") == "_GrabTexture"
                && Text(passes[0], "m_UseName") == "" && Number(passes[0], "m_ProgramMask") == 0
                && !Field(passes[0], "m_HasInstancingVariant").AsBool && !Field(passes[0], "m_HasProceduralInstancingVariant").AsBool
                && Mode(passes[1]) == "SHADOWCASTER" && Mode(passes[2]) == "FORWARDBASE", "Unqualified original procedural particle pass/capture sequence");
            foreach (string stage in Stages(version).Concat(new[] { "progVertex", "progFragment" }))
                Require(Items(Field(passes[0], stage), "m_SubPrograms").Count == 0, "Original particle capture contains executable programs");
            var indices = new HashSet<long>();
            var layout = ShaderProgramLayout.Read(tree, version == "2018.1.6f1" ? 8 : 12, version);
            int count = passes.Skip(1).Sum(p => new[] { "progVertex", "progFragment" }.Sum(stage => Items(Field(p, stage), "m_SubPrograms").Count));
            Require(version == "2018.1.6f1" ? count == 32 || count == 64 || count == 96 : count == 64, "Incomplete original particle program table");
            Require(layout.TargetPrograms.Count == count, "Original particle program table differs from its complete cohort");
            var props = Items(Field(form, "m_PropInfo"), "m_Props").ToDictionary(p => Text(p, "m_Name"), StringComparer.Ordinal);
            foreach (var pass in passes.Skip(1))
            {
                var name = Names(pass); RequireCohort(pass, version, name);
                var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms"); var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
                foreach (var vertex in vertices)
                {
                    var key = Selector(vertex, pass, 1, name);
                    var fragment = fragments.Single(f => Selector(f, pass, 0, name) == key);
                    var vp = Qualify(vertex, 1, (key & 1) != 0, false, version, pass, name, props,
                        new List<BufferBindingEdit>(), new HashSet<string>(), new RuntimeBufferPlanCollector(), new List<ShaderRuntimeRequirement>(), 0, passes.IndexOf(pass));
                    var fp = Qualify(fragment, 0, (key & 1) != 0, false, version, pass, name, props,
                        new List<BufferBindingEdit>(), new HashSet<string>(), new RuntimeBufferPlanCollector(), new List<ShaderRuntimeRequirement>(), 0, passes.IndexOf(pass));
                    int vi = (int)Number(vertex, "m_BlobIndex"), fi = (int)Number(fragment, "m_BlobIndex");
                    RequireValid(vi >= 0 && vi < count && fi >= 0 && fi < count && indices.Add(vi) && indices.Add(fi), "Invalid or repeated original particle program index");
                    var validation = D3D11ProgramRetargeter.ValidateOriginalParticleLink(UnityProgram.Parse(layout.TargetPrograms[vi]).Dxbc, vp,
                        UnityProgram.Parse(layout.TargetPrograms[fi]).Dxbc, fp);
                    RequireProgram(validation.RejectionKind, "Original particle stage link: " + string.Join("; ", validation.Diagnostics));
                }
            }
            Require(indices.SetEquals(Enumerable.Range(0, count).Select(i => (long)i)), "Incomplete original particle owner coverage");
        }

        internal static bool AllowsSelector(AssetTypeValueField pass, string version, int stage, string[] global, string[] local)
        {
            if (!IsPass(pass, version) || stage != 0 && stage != 1) return false;
            if (version == "2018.1.6f1")
            {
                local = global.Where(k => k == Alpha || k == "_COLORCOLOR_ON").ToArray();
                global = global.Where(k => k != Alpha && k != "_COLORCOLOR_ON").ToArray();
            }
            return ValidSelector(Mode(pass) == "SHADOWCASTER", global, local, version == "2018.1.6f1");
        }

        private static IEnumerable<string> Stages(string version) => version == "2018.1.6f1" ? OtherStages.Take(3) : OtherStages;

        private static string[] Global(AssetTypeValueField record, Func<long, string> name)
            => Items(record, record["m_GlobalKeywordIndices"].IsDummy ? "m_KeywordIndices" : "m_GlobalKeywordIndices")
                .Select(k => name(Number(k))).Where(k => !record["m_GlobalKeywordIndices"].IsDummy || k != Alpha && k != "_COLORCOLOR_ON").ToArray();
        private static string[] Local(AssetTypeValueField record, Func<long, string> name)
            => record["m_GlobalKeywordIndices"].IsDummy ? Items(record, "m_KeywordIndices").Select(k => name(Number(k))).Where(k => k == Alpha || k == "_COLORCOLOR_ON").ToArray()
                : Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();

        private static bool ValidSelector(bool shadow, string[] global, string[] local, bool independentColor = false)
            => global.Distinct(StringComparer.Ordinal).Count() == global.Length && local.Distinct(StringComparer.Ordinal).Count() == local.Length
                && local.All(k => k == Alpha || k == "_COLORCOLOR_ON") && (independentColor || !local.Contains("_COLORCOLOR_ON") || local.Contains(Alpha))
                && global.All(k => k == Stereo || k == Procedural || (shadow ? k == "SHADOWS_DEPTH" || k == "SHADOWS_CUBE" : k == "SOFTPARTICLES_ON"))
                && (!shadow || global.Count(k => k == "SHADOWS_DEPTH" || k == "SHADOWS_CUBE") == 1);

        private static int Selector(AssetTypeValueField record, AssetTypeValueField pass, int stage, Func<long, string> name)
        {
            var global = Global(record, name);
            var local = Local(record, name);
            Require(ValidSelector(Mode(pass) == "SHADOWCASTER", global, local, record["m_GlobalKeywordIndices"].IsDummy), "Unqualified original particle selector domain");
            bool proc = global.Contains(Procedural);
            Require((stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (stage == 1 ? proc ? 16 : 15 : proc ? 18 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == (proc ? 16417 : 33), "Unqualified original particle model/tier/requirements");
            return (global.Contains(Stereo) ? 1 : 0) | (proc ? 2 : 0) | (local.Contains(Alpha) ? 4 : 0)
                | (global.Contains("SHADOWS_CUBE") || global.Contains("SOFTPARTICLES_ON") ? 8 : 0) | (local.Contains("_COLORCOLOR_ON") ? 16 : 0);
        }

        private static void RequireCohort(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            Require(IsPass(pass, version) && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Unqualified original particle coexisting instancing capabilities");
            int[] vertexKeys = null;
            foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
            {
                var records = Items(Field(pass, stage.Item1), "m_SubPrograms");
                var keys = records.Select(r => Selector(r, pass, stage.Item2, name)).OrderBy(i => i).ToArray();
                var families = keys.Select(k => k & 20).Distinct().ToArray();
                var expected = families.SelectMany(f => new[] { 0, 1, 2, 3, 8, 9, 10, 11 }.Select(g => f | g)).OrderBy(i => i).ToArray();
                Require(families.Length >= 1 && families.Length <= (version == "2018.1.6f1" ? 3 : 2)
                    && (version == "2018.1.6f1" || records.Count == 16) && keys.SequenceEqual(expected)
                    && (vertexKeys == null || keys.SequenceEqual(vertexKeys)),
                    "Incomplete original particle static/procedural MONO/SPS selector pairing");
                vertexKeys = keys;
            }
            Require(Stages(version).All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0), "Unqualified original particle executable stage");
        }

        private static Func<long, string> Names(AssetTypeValueField pass)
        {
            var pairs = Items(pass, "m_NameIndices"); var result = new Dictionary<long, string>();
            foreach (var pair in pairs)
            {
                long index = Number(pair, "second");
                RequireValid(index >= 0 && !result.ContainsKey(index), "Duplicate or invalid original particle name index");
                result.Add(index, Text(pair, "first"));
            }
            RequireValid(result.Values.Distinct(StringComparer.Ordinal).Count() == result.Count, "Duplicate original particle semantic name");
            return i => { RequireValid(result.TryGetValue(i, out var value), "Unknown original particle name index"); return value; };
        }

        private static string Mode(AssetTypeValueField pass)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            return modes.Length == 1 ? modes[0] : "";
        }

        internal static ProgramRetargetingPlan Plan(AssetTypeValueField record, int stage, bool stereo, bool cubemap, string version, AssetTypeValueField originalPass,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, List<BufferBindingEdit> edits, HashSet<string> arrays,
            RuntimeBufferPlanCollector runtimeBuffers, List<ShaderRuntimeRequirement> requirements, int subshader, int pass)
        {
            RequireCohort(originalPass, version, Names(originalPass));
            return Qualify(record, stage, stereo, cubemap, version, originalPass, name, properties, edits, arrays, runtimeBuffers, requirements, subshader, pass);
        }

        private static ProgramRetargetingPlan Qualify(AssetTypeValueField record, int stage, bool stereo, bool cubemap, string version, AssetTypeValueField originalPass,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, List<BufferBindingEdit> edits, HashSet<string> arrays,
            RuntimeBufferPlanCollector runtimeBuffers, List<ShaderRuntimeRequirement> requirements, int subshader, int pass)
        {
            Require(IsSourceVersion(version) && !cubemap && arrays.Count == 0, "Unqualified original particle version/resource conversion");
            string nativeVersion = version == "2019.3.15f1" ? "2019.3.15" : version;
            int key = Selector(record, originalPass, stage, name); bool vertex = stage == 1, proc = (key & 2) != 0, alpha = (key & 4) != 0;
            bool shadow = Mode(originalPass) == "SHADOWCASTER", soft = !shadow && (key & 8) != 0;
            Require(((key & 1) != 0) == stereo, "Original particle stereo selection mismatch");
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unqualified original particle loose binding: " + field);
            var structured = Items(record, "m_BufferParams");
            Require(structured.Count == (vertex && proc ? 1 : 0) && (structured.Count == 0 || name(Number(structured[0], "m_NameIndex")) == Resource && Number(structured[0], "m_Index") == 0),
                "Unqualified original particle structured metadata");
            var channels = Field(record, "m_Channels"); var inputs = Items(channels, "m_Channels");
            int[] source = !vertex ? new int[0] : shadow ? alpha ? new[] { 0, 1, 3, 4 } : new[] { 0, 1 } : new[] { 0, 3, 4 };
            int[] target = source.Select(i => i == 4 ? 5 : i).ToArray();
            Require(Number(channels, "m_SourceMap") == (vertex ? 27 : 0) && inputs.Count == source.Length
                && inputs.Select((c, i) => Number(c, "source") == source[i] && Number(c, "target") == target[i]).All(b => b), "Unqualified original particle mesh channels");
            var textures = Items(record, "m_TextureParams"); bool dither = !vertex && shadow && alpha && proc;
            int textureCount = vertex || shadow && !alpha ? 0 : dither ? 2 : 1;
            Require(textures.Count == textureCount, "Unqualified original particle resources");
            for (int i = 0; i < textures.Count; i++)
            {
                var texture = textures[i]; string semantic = i == 0 ? "_MainTex" : "_DitherMaskLOD";
                Require(name(Number(texture, "m_NameIndex")) == semantic && Number(texture, "m_Index") == i && Number(texture, "m_SamplerIndex") == i
                    && Number(texture, "m_Dim") == (i == 0 ? 2 : 3) && !Field(texture, "m_MultiSampled").AsBool, "Unqualified original particle texture/sampler layout");
                Require(i != 0 || properties.TryGetValue("_MainTex", out var main) && Number(main, "m_Type") == 4 && Number(Field(main, "m_DefTexture"), "m_TexDim") == 2,
                    "Original particles require their authored Texture2D");
            }
            Require(!properties.ContainsKey(Resource) && !properties.ContainsKey("_DitherMaskLOD"), "Original particle native resource shadows a material property");

            var expected = new List<Tuple<string, int, RuntimeBufferParameter[]>>();
            RuntimeBufferParameter V(string n, int offset, int width = 4, int array = 0, UnityShaderNumericType type = UnityShaderNumericType.Float32)
                => new RuntimeBufferParameter(n, offset, width, arrayCount: array, numericType: type);
            RuntimeBufferParameter M(string n, int offset, int array = 0) => new RuntimeBufferParameter(n, offset, 4, matrixRows: 4, arrayCount: array);
            void Group(string n, int bytes, params RuntimeBufferParameter[] fields) => expected.Add(Tuple.Create(n, bytes, fields));
            if (!vertex)
            { if (!shadow) Group("$Globals", proc ? 208 : 176, V("_Color", proc ? 112 : 80)); }
            else
            {
                if (shadow)
                {
                    if (alpha) Group("$Globals", proc ? 96 : 64, proc ? version == "2018.1.6f1" ? new[] { V("_MainTex_ST", 64) } : new[] { V("unity_ParticleUVShiftData", 32), V("_MainTex_ST", 64) } : new[] { V("_MainTex_ST", 32) });
                    Group("UnityLighting", 768, V("_WorldSpaceLightPos0", 0)); Group("UnityShadows", 416, V("unity_LightShadowBias", 80));
                }
                else Group("$Globals", proc ? 208 : 176, proc ? new[] { V("unity_ParticleUVShiftData", 64), V("unity_ParticleUseMeshColors", 80, 1), V("_MainTex_ST", 96) } : new[] { V("_MainTex_ST", 64) });
                if (soft) Group("UnityPerCamera", stereo ? 128 : 144, V("_ProjectionParams", stereo ? 64 : 80));
                if (!proc) Group("UnityPerDraw", version == "2018.1.6f1" ? 160 : 176, shadow ? new[] { M("unity_ObjectToWorld", 0), M("unity_WorldToObject", 64) } : new[] { M("unity_ObjectToWorld", 0) });
                if (stereo)
                {
                    Group("UnityStereoGlobals", 1088, soft ? new[] { V("unity_StereoScaleOffset", 1056, array: 2), M("unity_StereoMatrixV", 128, 2), M("unity_StereoMatrixVP", 384, 2) } : new[] { M("unity_StereoMatrixVP", 384, 2) });
                    Group("UnityStereoEyeIndex", 16, V("unity_StereoEyeIndex", 0, 1, type: UnityShaderNumericType.Int32));
                }
                else Group("UnityPerFrame", 368, soft ? new[] { M("unity_MatrixV", 144), M("unity_MatrixVP", 272) } : new[] { M("unity_MatrixVP", 272) });
                if (proc) Group("UnityDrawCallInfo", 16, V("unity_BaseInstanceID", 0, 1, type: UnityShaderNumericType.Int32));
            }
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == expected.Count && groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected.Select(g => g.Item1)), "Unqualified original particle buffer cohort");
            RequireValid(bindings.Count == groups.Count, "Invalid original particle binding count");
            var buffers = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>(); var rows = new List<StereoRowMapping>(); int? stereoSlot = null, baseSlot = null;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; var shape = expected[i]; var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1 && Number(bound[0], "m_Index") == i, "Invalid original particle buffer register");
                var masks = ValidateGroup(group, shape.Item2, shape.Item3, name); buffers.Add(new ConstantBufferSlot(i, shape.Item2 / 16, masks));
                if (shape.Item1 == "UnityStereoEyeIndex") { eyes.Add(new BufferScalarLocation(i, 0, 0)); continue; }
                if (shape.Item1 == "UnityDrawCallInfo") baseSlot = i;
                var nativeMembers = shape.Item3.Select(p => new RuntimeNativeBufferMember(p, p.Semantic == "_Color" || p.Semantic == "_MainTex_ST",
                    p.Semantic == "_Color" || p.Semantic == "_MainTex_ST" ? null : "UNFULFILLED exact original particle native field bits and source draw/eye/material override precedence; no host-derived replacement.")).OrderBy(m => m.Parameter.ByteOffset).ToList().AsReadOnly();
                foreach (var member in nativeMembers.Where(m => !m.IsMaterialProperty)) Require(!properties.ContainsKey(member.Parameter.Semantic), "Original particle native field shadows material ownership");
                if (shape.Item1 == "$Globals" || shape.Item1 == "UnityPerDraw")
                {
                    requirements.Add(new ShaderRuntimeRequirement("OriginalProceduralParticleNativeGroup", shape.Item1,
                        "UNFULFILLED preserve the complete original native group, every declared/unread word and padding, material/renderer/native property precedence and draw lifetime. Do not bind a replacement buffer over this native group or reconstruct original matrices/values.", subshader, pass,
                        nativeBuffer: new RuntimeNativeBufferPlan(shape.Item1, shape.Item2, nativeMembers)));
                    continue;
                }
                string alias = "_ShaderConversion_OriginalParticle_" + shape.Item1 + "_" + shape.Item2 + (soft ? "_Soft" : "_Plain");
                int bytes = shape.Item2; var fields = shape.Item3;
                var edit = new BufferBindingEdit { SourceName = shape.Item1, TargetName = alias, TargetSize = bytes };
                if (shape.Item1 == "UnityStereoGlobals")
                {
                    stereoSlot = i; bytes = 1056; alias = "_ShaderConversion_OriginalParticleStereo_1056" + (soft ? "_Soft" : "_Plain");
                    fields = shape.Item3.Select(p => new RuntimeBufferParameter(p.Semantic, p.Semantic == "unity_StereoMatrixVP" ? 512 : p.Semantic == "unity_StereoMatrixV" ? 256 : 0,
                        p.ComponentCount, p.MatrixRows, p.ArrayCount, p.NumericType)).ToArray();
                    edit.TargetName = alias; edit.TargetSize = bytes;
                    foreach (var field in fields) edit.ParameterOffsets[field.Semantic] = field.ByteOffset;
                    rows.Add(new StereoRowMapping(24, 8, 32));
                    if (soft) { rows.Add(new StereoRowMapping(8, 8, 16)); rows.Add(new StereoRowMapping(66, 2, 0)); }
                }
                var runtime = new RuntimeBufferPlan(shape.Item1, alias, bytes, System.Array.AsReadOnly(fields), RuntimeBufferLifetime.Draw);
                runtimeBuffers.Add(runtime); edits.Add(edit);
                requirements.Add(new ShaderRuntimeRequirement("OriginalProceduralParticleSourceBuffer", alias,
                    "UNFULFILLED exact original Unity " + nativeVersion + " draw/camera/light/eye source producer and GPU delivery. Copy the complete original group before the draw, including unread words and padding; alias relocation maps only the reported stereo fields to their exact source-eye destinations. Retain actual packed stereo scale/offset even when its projected-position result is unused. Preserve base Int32 bits and original modulo-UInt32 addition, count/unlisted words, shadow-light matrices/bias and original draw order. No host matrices, reconstructed lights, identity scale/offset, defaults or ordinary provider admission is supplied.", subshader, pass));
            }
            if (dither)
            {
                var native = new RuntimeNativeTexturePlan("_DitherMaskLOD", 3, "UNFULFILLED exact original " + nativeVersion + " particle ShadowCaster Texture3D at t1/s1, view/content/mips/sampler/draw lifetime and property precedence. Preserve compiled screen-coordinate/dither sample and discard arithmetic; no generated texture or host dither replacement.");
                requirements.Add(new ShaderRuntimeRequirement("OriginalProceduralParticleDither", native.BindingName, native.RequiredValue, subshader, pass, nativeTexture: native));
            }
            requirements.Add(new ShaderRuntimeRequirement("OriginalProceduralParticleDraw", Resource,
                "UNFULFILLED complete original static/procedural selector/capability and native particle renderer draw contract. Keep both true flags and all MONO/SPS procedural/nonprocedural selectors; no static fallback or source object-instancing inference. Procedural VS consumes genuine UInt32 SV_InstanceID v4 plus unchanged original Int32 unity_BaseInstanceID bits through modulo-UInt32 IADD. Native t0 unity_ParticleInstanceData is the original structured SRV with stride56: float3x4 transform bytes0..47, packed UInt32 RGBA48 and Float32 animationFrame52. Preserve actual resource/view identity, content, capacity, element origin, source shader-entry instance sequence, base bits, draw count/order and read/OOB behavior without fixed capacity/base limits. Compatibility MONO keeps the original entry instance; SPI requires physical shader-entry IDs 2*logical+eye, consecutive paired-eye dispatch and unchanged original base addition after input>>1, with eye=input&1. Prove widened mapping representability for each actual draw. Preserve inverse/RCP, normal/bias, packed-color UBFE, mesh-color blend, flipbook UV, unused soft projected coordinates, texture/sample/discard and all material state arithmetic. Initial named capture, native groups, shadow scheduling, same-eye buffer/resource delivery and source stream/property overrides are independent obligations. No native producer, SRV/draw/base/capture supply, host reconstruction or runtime admission is provided; reject ordinary registration until every obligation is fulfilled.", subshader, pass));
            var particle = vertex && proc ? new OriginalProceduralParticleInstancingPlan(baseSlot.Value, shadow, alpha && version != "2018.1.6f1", stereo) : null;
            return new ProgramRetargetingPlan(stage, buffers, textures.Select(t => new TextureSlot((int)Number(t, "m_Index"), Number(t, "m_Dim") == 2 ? 3 : 5)),
                textures.Select(t => (int)Number(t, "m_SamplerIndex")), eyes, stereoSlot, rows, vertex && stereo, stereo, null,
                new SignedScalarInputRange[0], null, null, particle);
        }

        private static int[] ValidateGroup(AssetTypeValueField group, int bytes, RuntimeBufferParameter[] expected, Func<long, string> name)
        {
            var fields = Items(group, "m_VectorParams").Concat(Items(group, "m_MatrixParams")).ToArray();
            Require(Number(group, "m_Size") == bytes && Items(group, "m_StructParams").Count == 0 && fields.Length == expected.Length, "Unqualified original particle group size/fields");
            RequireValid(fields.Select(f => name(Number(f, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == fields.Length, "Duplicate original particle group field");
            var masks = new int[bytes / 16];
            foreach (var field in fields)
            {
                var descriptor = expected.SingleOrDefault(p => p.Semantic == name(Number(field, "m_NameIndex"))); bool matrix = field.Children.Any(c => c.FieldName == "m_RowCount");
                Require(descriptor != null && Number(field, "m_Index") == descriptor.ByteOffset && Number(field, "m_Type") == (int)descriptor.NumericType
                    && Number(field, "m_ArraySize") == descriptor.ArrayCount && (matrix ? Number(field, "m_RowCount") == descriptor.MatrixRows : descriptor.MatrixRows == 0 && Number(field, "m_Dim") == descriptor.ComponentCount),
                    "Unqualified original particle field layout");
                for (int row = 0; row < Math.Max(1, descriptor.MatrixRows) * Math.Max(1, descriptor.ArrayCount); row++)
                    masks[descriptor.ByteOffset / 16 + row] |= ((1 << descriptor.ComponentCount) - 1) << (descriptor.ByteOffset % 16 / 4);
            }
            return masks;
        }
    }
}
