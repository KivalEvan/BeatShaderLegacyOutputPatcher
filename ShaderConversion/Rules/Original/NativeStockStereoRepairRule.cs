using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Repair an early SRP shader's camera variants without changing how URP schedules it.
    // The authored MONO, double-wide and auxiliary records stay available to their original draws.
    internal static class NativeStockStereoRepairRule
    {
        private const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON";
        private const string SourceStereo = "UnityStereoGlobals", TargetStereo = "UnityStereoViewBuffer";
        private const string ViewProjection = "unity_StereoMatrixVP", CameraPosition = "unity_StereoWorldSpaceCameraPos";
        private static readonly string[] StageNames = { "progFragment", "progVertex" };

        private enum Role { Color, Depth, Shadow }

        private sealed class Variant
        {
            internal AssetTypeValueField Record;
            internal UnityProgram Source;
            internal ProgramRetargetingPlan Plan;
            internal StageConversionResult Converted;
            internal int Index;
            internal (bool Stereo, bool DirectionalLightmap) Key;
            internal BufferBindingEdit StereoEdit;
        }

        internal static bool IsCandidate(AssetTypeValueField tree)
        {
            var form = tree["m_ParsedForm"];
            if (form.IsDummy || form["m_FallbackName"].IsDummy) return false;
            var fallback = Text(form, "m_FallbackName");
            if (fallback != "" && fallback != "Hidden/Shader Graph/FallbackError") return false;
            if (Items(tree, "m_Dependencies").Count != 0 || Items(form, "m_Dependencies").Count != 0) return false;
            var subshaders = Items(form, "m_SubShaders");
            if (subshaders.Count != 1 || Tag(subshaders[0], "RenderType") != "OPAQUE") return false;
            var passes = Items(subshaders[0], "m_Passes");
            // A DepthOnly role distinguishes this early stock pipeline family from legacy
            // unlit passes already supported by the ordinary converter or the private draw route.
            return passes.Count >= 2 && passes.Count <= 3 && passes.Any(p => PassMode(p) == "DEPTHONLY");
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, bool deferProgramTable)
        {
            Require(IsCandidate(tree), "Native stereo repair requires one dependency-free opaque camera/depth family");
            var schema = ShaderSerializationSchema.Read(tree);
            Require(schema.EntrySize == 8 && !schema.IsPlayer && !schema.HasLocalKeywordArrays,
                "Native stereo repair requires the original global-keyword serialization shape");
            var form = Field(tree, "m_ParsedForm");
            var subshader = Items(form, "m_SubShaders")[0];
            var passes = Items(subshader, "m_Passes");
            var pipeline = Tag(subshader, "RenderPipeline");
            Require(pipeline == "" || pipeline == "UNIVERSALPIPELINE", "Native stereo repair cannot change the authored render pipeline");
            var roles = passes.Select(pass => PassMode(pass) switch
            {
                "" => Role.Color,
                "SRPDEFAULTUNLIT" => Role.Color,
                "DEPTHONLY" => Role.Depth,
                "SHADOWCASTER" => Role.Shadow,
                _ => throw new UnsupportedShaderException("Native stereo repair encountered an unsupported authored pass role")
            }).ToArray();
            Require(roles.Distinct().Count() == roles.Length && roles.Contains(Role.Color) && roles.Contains(Role.Depth),
                "Native stereo repair requires unique authored color and depth roles");

            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            var layout = ShaderProgramLayout.Read(tree, schema.EntrySize, version);
            Require(!layout.IsMixed, "Native stereo repair currently requires a dedicated D3D11 table");
            var original = layout.TargetProgramViews;
            var output = new List<ReadOnlyMemory<byte>>(original);
            var converted = new List<StageConversionReport>();

            for (int passIndex = 0; passIndex < passes.Count; passIndex++)
            {
                var pass = passes[passIndex];
                Role role = roles[passIndex];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                    && !ShaderSerializationSchema.ProceduralInstancing(pass)
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                        .All(key => ShaderSerializationSchema.IsProgramStageEmpty(pass, key)),
                    "Native stereo repair only covers ordinary vertex/fragment draws");

                var nameArray = Array(Field(pass, "m_NameIndices"));
                var names = nameArray.Children.ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                Require(!names.Values.Any(name => name == Spi || name == TargetStereo || name == "ASSET_PIPELINE_COMPATIBILITY"),
                    "Native stereo repair would collide with an existing stereo or compatibility variant");
                var stages = new List<Variant>[2];
                for (int stage = 0; stage < StageNames.Length; stage++)
                {
                    var records = Items(Field(pass, StageNames[stage]), "m_SubPrograms");
                    Require(records.Count == 2 || role == Role.Color && records.Count == 4,
                        "Native stereo repair requires complete ordinary MONO/SPS feature pairs");
                    var variants = stages[stage] = new List<Variant>(records.Count);
                    var keys = new HashSet<(bool, bool)>();
                    foreach (var record in records)
                    {
                        Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                            && Number(record, "m_ShaderHardwareTier") == 3,
                            "Native stereo repair requires the ordinary SM4 tier 3 source cohort");
                        var selectors = Items(record, "m_KeywordIndices").Select(key => Name(Number(key))).ToArray();
                        bool stereo = selectors.Contains(Sps), lightmapSelector = selectors.Contains("DIRLIGHTMAP_COMBINED");
                        Require(selectors.Length == (stereo ? 1 : 0) + (lightmapSelector ? 1 : 0)
                            && (!lightmapSelector || role == Role.Color) && keys.Add((stereo, lightmapSelector)),
                            "Native stereo repair cannot select original instanced or unpaired feature variants");
                        int index = checked((int)Number(record, "m_BlobIndex"));
                        var source = UnityProgram.ParseView(original[index]);
                        RequireValid(schema.SupportsEnvelope(source.Version) && source.ProgramType == Number(record, "m_GpuProgramType")
                            && source.Keywords.SequenceEqual(selectors) && source.LocalKeywords.Length == 0,
                            "Native stereo source metadata/envelope differs");
                        UnityBindings.Validate(source, record, Name);
                        var plan = ReadPlan(record, Name, properties, stage, role, stereo, out var edit);
                        // Also validate every retained stage. We never replace a shadow vertex or route it to an eye target.
                        var result = D3D11ProgramRetargeter.Convert(source.Dxbc, plan);
                        RequireProgram(result.RejectionKind, "Native stereo stage: " + string.Join("; ", result.Diagnostics));
                        RequireValid(result.Report.VersionToken == (stage == 1 ? 0x10040u : 0x40u), "Native stereo shader model differs from its metadata");
                        Require(stage != 0 || !result.Report.WritesFragmentDepth && result.Program.SequenceEqual(source.Dxbc),
                            "Native stereo repair requires an unchanged fragment without explicit depth writes");
                        variants.Add(new Variant { Record = record, Source = source, Index = index, Plan = plan,
                            Converted = result, Key = (stereo, lightmapSelector), StereoEdit = edit });
                    }
                    Require(variants.All(v => keys.Contains((!v.Key.Stereo, v.Key.DirectionalLightmap))),
                        "Native stereo repair requires MONO and SPS counterparts for every source selector");
                }
                Require(stages[0].Count == stages[1].Count, "Native stereo source vertex and fragment cohorts differ");
                foreach (var vertex in stages[1])
                {
                    var fragment = stages[0].SingleOrDefault(v => v.Key == vertex.Key);
                    Require(fragment != null, "Native stereo source is missing a linked fragment cohort");
                    var link = D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Source.Dxbc, vertex.Plan,
                        fragment.Source.Dxbc, fragment.Plan);
                    RequireProgram(link.RejectionKind, "Native stereo stage link: " + string.Join("; ", link.Diagnostics));
                }
                if (role == Role.Shadow) continue;

                long spiIndex = AppendName(Spi), stereoIndex = AppendName(TargetStereo);
                // Keep the proven stage and pass order and append without a runtime-only material keyword.
                for (int stage = 1; stage >= 0; stage--)
                {
                    var array = Array(Field(Field(pass, StageNames[stage]), "m_SubPrograms"));
                    var newRecords = new List<AssetTypeValueField>(array.Children);
                    foreach (var variant in stages[stage].Where(value => value.Key.Stereo))
                    {
                        var added = variant.Record.Clone();
                        var envelope = variant.Source.Clone();
                        if (variant.StereoEdit != null)
                        {
                            envelope.Bindings = UnityBindings.Rewrite(envelope, variant.Record, Name, new[] { variant.StereoEdit }, null);
                            ApplyStereoEdit(added, Name, stereoIndex, variant.StereoEdit);
                        }
                        SetNumber(Items(added, "m_KeywordIndices").Single(key => Name(Number(key)) == Sps), spiIndex);
                        SetNumber(Field(added, "m_ShaderRequirements"), Number(added, "m_ShaderRequirements") | (1L << 11) | (stage == 1 ? 1L << 21 : 0));
                        RequireLimit(output.Count < UnityProgramTable.MaximumOutputProgramCount, "Native stereo program table exceeds the output limit");
                        SetNumber(Field(added, "m_BlobIndex"), output.Count);
                        envelope.Keywords = Items(added, "m_KeywordIndices").Select(key => Name(Number(key))).ToArray();
                        variant.Converted.Report.AssociatePrograms(variant.Index, envelope.Dxbc, variant.Converted.Program);
                        envelope.Dxbc = variant.Converted.Program;
                        UnityBindings.Validate(envelope, added, Name);
                        output.Add(envelope.Encode());
                        newRecords.Add(added);
                        converted.Add(variant.Converted.Report);
                    }
                    ReplaceArray(array, newRecords);
                }

                string Name(long key) => names[key];
                long AppendName(string name)
                {
                    long key = checked(names.Keys.Max() + 1);
                    RequireLimit(key <= ushort.MaxValue, "Native stereo keyword index exceeds source storage");
                    AppendPair(nameArray, name, (int)key);
                    names.Add(key, name);
                    return key;
                }
            }

            if (addTags)
            {
                if (TagOrNull(subshader, "RenderPipeline") == null)
                    AppendPair(Array(Field(Field(subshader, "m_Tags"), "tags")), "RenderPipeline", "UniversalPipeline");
                var color = Field(passes[System.Array.IndexOf(roles, Role.Color)], "m_State");
                if (TagOrNull(color, "LightMode") == null)
                    AppendPair(Array(Field(Field(color, "m_Tags"), "tags")), "LightMode", "SRPDEFAULTUNLIT");
            }

            bool defer = layout.TryDeferWrite(output, deferProgramTable);
            if (!defer) layout.WriteViews(output);
            var report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count,
                System.Array.Empty<ConversionReport>(), converted.AsReadOnly())
            {
                NativeStockStereoRepair = new NativeStockStereoRepairReport(System.Array.IndexOf(roles, Role.Color),
                    System.Array.IndexOf(roles, Role.Depth), System.Array.IndexOf(roles, Role.Shadow), Text(form, "m_FallbackName"))
            };
            return new ShaderRewrite { OriginalProgramViews = original, OutputProgramViews = new ProgramEntries(output), Report = report,
                DeferredProgramTable = defer ? layout : null };
        }

        private static ProgramRetargetingPlan ReadPlan(AssetTypeValueField record, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, int stage, Role role, bool stereo, out BufferBindingEdit edit)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Native stereo repair cannot infer a loose or structured binding");
            edit = null;
            int? stereoSlot = null;
            var eyeFields = new List<BufferScalarLocation>();
            var rows = new List<StereoRowMapping>();
            var buffers = new List<ConstantBufferSlot>();
            var slots = Items(record, "m_ConstantBufferBindings").ToDictionary(binding => Number(binding, "m_NameIndex"), binding => Number(binding, "m_Index"));
            var groups = Items(record, "m_ConstantBuffers");
            RequireValid(groups.Count == slots.Count && slots.Values.Distinct().Count() == slots.Count
                && slots.Values.All(slot => slot >= 0 && slot < 15), "Native stereo source constant-buffer slots differ from metadata");
            var groupNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in groups)
            {
                var key = Number(group, "m_NameIndex");
                RequireValid(slots.TryGetValue(key, out long register) && groupNames.Add(name(key)), "Missing or repeated source buffer binding");
                int slot = (int)register;
                var native = OriginalUnadmittedNativeBuffer.Read(group, name);
                var fields = native.Buffer.Members.Select(member => member.Parameter).ToArray();
                int size = native.Buffer.ByteSize;
                Require(fields.Length > 0, "Native stereo repair does not admit an unexplained empty buffer");
                Require(Items(group,"m_MatrixParams").All(field => Number(field,"m_Type") == 0), "Native stereo repair requires float matrix inputs");
                buffers.Add(new ConstantBufferSlot(slot, size / 16, native.ReadableMasks));

                switch (name(key))
                {
                    case "UnityPerDraw":
                        Require(stage == 1 && size >= 128 && fields.All(f => (f.Semantic == "unity_ObjectToWorld" || f.Semantic == "unity_WorldToObject")
                            && Matches(f, 4, 4) && f.ByteOffset == (f.Semantic == "unity_ObjectToWorld" ? 0 : 64)),
                            "Native stereo repair requires the stock object-transform prefix of UnityPerDraw");
                        break;
                    case SourceStereo:
                        Require(stage == 1 && stereo && size == 1088 && fields.Length == 2
                            && fields.Any(f => f.Semantic == ViewProjection && f.ByteOffset == 384 && Matches(f, 4, 4, 2))
                            && fields.Any(f => f.Semantic == CameraPosition && f.ByteOffset == 1024 && Matches(f, 3, 0, 2)),
                            "Native stereo repair requires the stock paired view-projection and camera position lanes");
                        stereoSlot = slot;
                        rows.Add(new StereoRowMapping(24, 8, 32));
                        rows.Add(new StereoRowMapping(64, 2, 64));
                        edit = new BufferBindingEdit { SourceName = SourceStereo, TargetName = TargetStereo, TargetSize = 1056 };
                        edit.ParameterOffsets.Add(ViewProjection, 512);
                        edit.ParameterOffsets.Add(CameraPosition, 1024);
                        break;
                    case "UnityStereoEyeIndex":
                        Require(stage == 1 && stereo && size == 16 && fields.Length == 1 && fields[0].Semantic == "unity_StereoEyeIndex"
                            && fields[0].ByteOffset == 0 && fields[0].NumericType == UnityShaderNumericType.Int32
                            && fields[0].ArrayCount == 0 && fields[0].MatrixRows == 0 && fields[0].ComponentCount == 1,
                            "Native stereo repair requires one original integer eye input");
                        eyeFields.Add(new BufferScalarLocation(slot, 0, 0));
                        break;
                    case "$Globals":
                        Require(fields.All(f => !properties.ContainsKey(f.Semantic) && (stage == 1
                            ? !stereo && (f.Semantic == "unity_MatrixVP" && Matches(f, 4, 4) || f.Semantic == "_WorldSpaceCameraPos" && Matches(f, 3))
                                || role == Role.Shadow && (f.Semantic == "_ShadowBias" && Matches(f, 4) || f.Semantic == "_LightDirection" && Matches(f, 3))
                            : role == Role.Color && f.Semantic == "_Time" && Matches(f, 4))),
                            "Native stereo repair encountered an external or unqualified original engine global");
                        break;
                    case "UnityPerMaterial":
                        Require(stage == 0 && role == Role.Color && fields.All(f => properties.TryGetValue(f.Semantic, out var property)
                            && Number(property, "m_Type") >= 0 && Number(property, "m_Type") <= 3 && Matches(f, f.ComponentCount)),
                            "Native stereo repair cannot supply a missing authored material field");
                        break;
                    default:
                        throw new UnsupportedShaderException("Native stereo repair cannot supply original group " + name(key));
                }
                if (name(key) != "UnityPerMaterial")
                    Require(fields.All(field => !properties.ContainsKey(field.Semantic)), "An authored property shadows a native stereo input");
            }
            Require(stage != 1 || groupNames.Contains("UnityPerDraw") && (stereo ? stereoSlot.HasValue && eyeFields.Count == 1
                : groupNames.Contains("$Globals")), "Native stereo repair requires the original native draw and camera groups");

            var textures = new List<TextureSlot>();
            var samplers = new HashSet<int>();
            foreach (var tex in Items(record, "m_TextureParams"))
            {
                string semantic = name(Number(tex, "m_NameIndex"));
                Require(stage == 0 && role == Role.Color && properties.TryGetValue(semantic, out var property)
                    && Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2
                    && Number(tex, "m_Dim") == 2 && !Field(tex, "m_MultiSampled").AsBool,
                    "Native stereo repair does not remap a non-authored or camera texture");
                int slot = checked((int)Number(tex, "m_Index")), sampler = checked((int)Number(tex, "m_SamplerIndex"));
                RequireValid(slot >= 0 && slot < 128 && sampler >= -1 && sampler < 16, "Invalid native stereo texture binding");
                textures.Add(new TextureSlot(slot, 3));
                if (sampler >= 0) samplers.Add(sampler);
            }
            return new ProgramRetargetingPlan(stage, buffers, textures, samplers.OrderBy(slot => slot), eyeFields, stereoSlot, rows,
                stereoInstancing: stereo);
        }

        private static void ApplyStereoEdit(AssetTypeValueField added, Func<long, string> name, long index, BufferBindingEdit edit)
        {
            var group = Items(added, "m_ConstantBuffers").Single(item => name(Number(item, "m_NameIndex")) == SourceStereo);
            var binding = Items(added, "m_ConstantBufferBindings").Single(item => name(Number(item, "m_NameIndex")) == SourceStereo);
            SetNumber(Field(group, "m_NameIndex"), index);
            SetNumber(Field(binding, "m_NameIndex"), index);
            SetNumber(Field(group, "m_Size"), edit.TargetSize);
            foreach (var value in Items(group, "m_MatrixParams").Concat(Items(group, "m_VectorParams")))
                SetNumber(Field(value, "m_Index"), edit.ParameterOffsets[name(Number(value, "m_NameIndex"))].Value);
        }

        private static bool Matches(RuntimeBufferParameter field, int components, int rows = 0, int count = 0)
            => field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == components && field.MatrixRows == rows && field.ArrayCount == count;

        private static string PassMode(AssetTypeValueField pass) => Tag(Field(pass, "m_State"), "LightMode");

        private static string Tag(AssetTypeValueField owner, string key) => TagOrNull(owner, key) ?? "";

        private static string TagOrNull(AssetTypeValueField owner, string key)
        {
            string value = null;
            foreach (var pair in Items(Field(owner, "m_Tags"), "tags"))
            {
                if (!Text(pair, "first").Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                Require(value == null, "Native stereo repair encountered duplicate " + key + " tags");
                value = Text(pair, "second").ToUpperInvariant();
            }
            return value;
        }
    }
}
