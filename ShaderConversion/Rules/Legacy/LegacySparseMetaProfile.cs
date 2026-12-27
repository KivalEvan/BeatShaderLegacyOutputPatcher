using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The source declares object-to-world for Meta without requiring an inverse matrix.
    internal sealed class LegacySparseMetaProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal bool StereoViewProjection => stage == 1;
        internal string NativeGlobalsDescription => "UNFULFILLED exact original Meta output-boost and maximum-value words in the unchanged mixed Globals192 group. Preserve authored material/default/renderer overrides and every original group word; never bind over this group, derive a boost/clamp value or infer baking defaults.";
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int[]> Masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private int stage, controlSlot;
        private string sourceVersion;

        internal void ValidateProgram(byte[] originalDxbc)
        {
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, "Source Meta192 program: " + string.Join("; ", validation.Diagnostics));
            var controls = DxbcMetaControlProof.Validate(originalDxbc, stage, controlSlot, stage == 1 ? 0 : 1);
            RequireProgram(controls.RejectionKind, "Source Meta192 controls: " + string.Join("; ", controls.Diagnostics));
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyMetaPassProducer", "OriginalGlobalSchemaSparseMeta192",
                "UNFULFILLED exact original Unity " + sourceVersion + " source Meta192 draw, native input and GI-target producer. Preserve all source programs, variants, properties, dependency/fallback identities, original pass selection, states, attachment formats, viewport, timing and renderer/camera association. "
                + "This pass extracts original GI albedo rather than ordinary forward color. Preserve original mesh positions, secondary/tertiary UV streams, batching, original z comparison/epsilon, both atlas transforms, original MONO or paired SPS Meta view-projection bits, and only the object matrices actually declared by this source. No inverse matrix is inferred or injected when absent. "
                + "Retain all four raw Bool32 words of each declared Meta vertex/fragment control vector, including unread z/w. The checked original ordered direct MOVC xxxx/yyyy conditions interpret zero as false and any set bit as true; do not normalize words or infer baking defaults. "
                + "Preserve original texture samples, view, mip/filter/addressing conventions, color/metallic/smoothness arithmetic, boost/power/clamp calculation, alpha and every native/material/renderer override. Supply the exact original declared Float32 output-boost and maximum-value bits; no absent emission/gamma field may be fabricated. "
                + "Copy each complete original native object/frame/lightmap/control/stereo group, including every original unread word and padding, through its reported draw-lifetime alias. Only declared paired Meta VP384 moves to512 for SPI; do not invent a camera position, inverse matrix or additional projection field. "
                + "The original raw input values, renderer lightmap assignments, GI targets, pass scheduling and native delivery remain unfulfilled. No baking service, default, main-camera/URP substitution or runtime admission is supplied; reject runtime registration until all obligations are fulfilled.",
                subshader, pass);

        internal static LegacySparseMetaProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
        {
            if (schema == null || schema.EntrySize != 8 || schema.IsPlayer || schema.HasLocalKeywordArrays
                || envelopeVersion != 201708220 || !schema.SupportsEnvelope(envelopeVersion)) return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (!modes.Any(mode => Text(mode, "second").Equals("Meta", StringComparison.OrdinalIgnoreCase))) return null;
            var groups = Items(record, "m_ConstantBuffers");
            var globals = groups.Where(group => name(Number(group, "m_NameIndex")) == "$Globals").ToArray();
            if (!globals.Any(group => Number(group, "m_Size") == 192)) return null;
            RequireValid(globals.Length == 1, "Duplicate source Meta192 Globals group");
            Require(modes.Length == 1 && !cubemap && (stage == 0 || stage == 1)
                && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 33
                && Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasInstancingVariant").AsBool && !ShaderSerializationSchema.ProceduralInstancing(pass),
                "Unsupported source Meta192 stage/model/pass/capability");
            Require(!record["m_KeywordIndices"].IsDummy && record["m_GlobalKeywordIndices"].IsDummy
                && record["m_LocalKeywordIndices"].IsDummy, "Source Meta192 needs the complete global keyword representation");
            var keys = Items(record, "m_KeywordIndices").Select(index => name(Number(index))).ToArray();
            Require(keys.SequenceEqual(stereo ? new[] { "UNITY_SINGLE_PASS_STEREO" } : System.Array.Empty<string>()),
                "Unsupported source Meta192 selector family");
            foreach (var property in new[] { (Name: "_Color", Type: 0L), (Name: "_MainTex", Type: 4L),
                (Name: "_Metallic", Type: 3L), (Name: "_Glossiness", Type: 3L),
                (Name: "_DetailAlbedoMap", Type: 4L), (Name: "_UVSec", Type: 2L) })
                Require(properties.TryGetValue(property.Name, out var source) && Number(source, "m_Type") == property.Type,
                    "Source Meta192 lacks its declared material owner: " + property.Name);
            LegacyMetaPassProfile.ValidateControlBounds(record, name);
            bool vertex = stage == 1;
            var expected = vertex
                ? stereo ? new[] { "$Globals", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex", "UnityLightmaps", "UnityMetaPass" }
                    : new[] { "$Globals", "UnityPerDraw", "UnityPerFrame", "UnityLightmaps", "UnityMetaPass" }
                : new[] { "$Globals", "UnityMetaPass" };
            var names = groups.Select(group => name(Number(group, "m_NameIndex"))).ToArray();
            RequireValid(names.Distinct(StringComparer.Ordinal).Count() == names.Length, "Duplicate source Meta192 group");
            Require(names.SequenceEqual(expected) && Items(record, "m_ConstantBufferBindings").Count == groups.Count,
                "Unsupported source Meta192 complete group/order");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 1) && Items(record, "m_Samplers").Count == 0,
                "Unsupported source Meta192 resource family");
            if (!vertex)
                Require(name(Number(textures[0], "m_NameIndex")) == "_MainTex" && Number(textures[0], "m_Dim") == 2
                    && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0
                    && !ShaderSerializationSchema.MultisampledTexture(textures[0]),
                    "Source Meta192 needs its original material Texture2D t0/s0");

            var result = new LegacySparseMetaProfile { stage = stage, sourceVersion = version };
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index]; string semantic = names[index];
                int bytes;
                var fields = new List<RuntimeBufferParameter>();
                switch (semantic)
                {
                    case "$Globals":
                        bytes = 192;
                        if (vertex) fields.AddRange(new[] { V("_MainTex_ST", 96, 4), V("_DetailAlbedoMap_ST", 112, 4), V("_UVSec", 156, 1) });
                        else fields.AddRange(new[] { V("_Color", 64, 4), V("_Metallic", 136, 1), V("_Glossiness", 140, 1),
                            V("unity_OneOverOutputBoost", 176, 1), V("unity_MaxOutputValue", 180, 1) });
                        break;
                    case "UnityPerDraw":
                        bytes = 160;
                        fields.Add(M("unity_ObjectToWorld", 0));
                        if (Items(group, "m_MatrixParams").Any(matrix => name(Number(matrix, "m_NameIndex")) == "unity_WorldToObject"))
                            fields.Add(M("unity_WorldToObject", 64));
                        break;
                    case "UnityPerFrame": bytes = 368; fields.Add(M("unity_MatrixVP", 272)); break;
                    case "UnityStereoGlobals": bytes = 1088; fields.Add(M("unity_StereoMatrixVP", 384, 2)); break;
                    case "UnityStereoEyeIndex":
                        bytes = 16; fields.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32)); break;
                    case "UnityLightmaps":
                        bytes = 32; fields.AddRange(new[] { V("unity_LightmapST", 0, 4), V("unity_DynamicLightmapST", 16, 4) }); break;
                    default:
                        bytes = 48; result.controlSlot = index;
                        fields.Add(new RuntimeBufferParameter(vertex ? "unity_MetaVertexControl" : "unity_MetaFragmentControl",
                            vertex ? 0 : 16, 4, numericType: UnityShaderNumericType.Bool32)); break;
                }
                var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1, "Missing or duplicate source Meta192 binding");
                Require(Number(bindings[0], "m_Index") == index, "Unsupported source Meta192 original register");
                var masks = LegacyMetaPassProfile.Validate(group, bytes, fields, name);
                if (semantic == "UnityMetaPass") masks[vertex ? 0 : 1] = 3;
                result.Masks.Add(semantic, masks);
                foreach (var field in fields)
                {
                    bool native = field.Semantic.StartsWith("unity_", StringComparison.Ordinal);
                    Require(!native || !properties.ContainsKey(field.Semantic), "Source Meta192 native input shadows an authored property");
                }
                if (semantic == "$Globals")
                {
                    result.Globals = new RuntimeNativeBufferPlan(semantic, bytes, fields.Select(field =>
                        new RuntimeNativeBufferMember(field, !field.Semantic.StartsWith("unity_", StringComparison.Ordinal),
                            field.Semantic.StartsWith("unity_", StringComparison.Ordinal)
                                ? "UNFULFILLED exact original Float32 " + field.Semantic + " for this Meta draw; preserve its original word and native/material/renderer override resolution. No derived value, default or replacement group is supplied."
                                : null)).ToList().AsReadOnly());
                }
                else if (semantic != "UnityStereoEyeIndex")
                {
                    if (semantic == "UnityStereoGlobals") fields = new List<RuntimeBufferParameter> { M("unity_StereoMatrixVP", 512, 2) };
                    result.Aliases.Add(semantic, new RuntimeBufferPlan(semantic,
                        "_ShaderConversion_LegacySparseMetaGlobal_" + (vertex ? "Vertex" : "Fragment") + (stereo ? "Spi_" : "Mono_") + semantic,
                        semantic == "UnityStereoGlobals" ? 1056 : bytes, fields.AsReadOnly(), RuntimeBufferLifetime.Draw));
                }
            }
            return result;
        }

        private static RuntimeBufferParameter V(string semantic, int offset, int width)
            => new RuntimeBufferParameter(semantic, offset, width);
        private static RuntimeBufferParameter M(string semantic, int offset, int count = 0)
            => new RuntimeBufferParameter(semantic, offset, 4, matrixRows: 4, arrayCount: count);
    }
}
