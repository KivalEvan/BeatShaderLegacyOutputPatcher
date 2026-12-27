using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // These are relocation descriptions, not replacement engine buffers. The caller must
    // merge groups sharing UnityPerDraw and relocate DXBC reads/declarations atomically.
    internal sealed class LegacyNativePerDrawProfile
    {
        internal string SourceName { get; }
        internal int SourceByteSize { get; }
        internal IReadOnlyList<LegacyNativePerDrawField> Fields { get; }
        internal IReadOnlyList<int> SourceReadableMasks { get; }
        internal RuntimeNativeBufferPlan NativeBuffer { get; }

        internal LegacyNativePerDrawProfile(string source, int bytes, List<LegacyNativePerDrawField> fields)
        {
            SourceName = source; SourceByteSize = bytes; Fields = fields.AsReadOnly();
            var masks = new int[bytes / 16];
            foreach (var field in fields)
                for (int row = 0; row < Math.Max(1, field.Source.MatrixRows); row++)
                    masks[field.Source.ByteOffset / 16 + row] = field.ReadableMask;
            SourceReadableMasks = System.Array.AsReadOnly(masks);
            NativeBuffer = LegacyNativePerDrawProfiles.Merge(new[] { this });
        }
    }

    internal sealed class LegacyNativePerDrawField
    {
        internal RuntimeBufferParameter Source { get; }
        internal RuntimeBufferParameter Target { get; }
        internal int ReadableMask { get; }
        internal LegacyNativePerDrawField(RuntimeBufferParameter source, int offset, int mask)
        {
            Source = source; ReadableMask = mask;
            Target = new RuntimeBufferParameter(source.Semantic, offset, source.ComponentCount, source.MatrixRows);
        }
    }

    internal static class LegacyNativePerDrawProfiles
    {
        // Installed Unity 6000.3.13f1 / URP 17.3 UnityInput.hlsl, non-DOTS D3D11
        // layout. Target-player binding/selection still requires native acceptance.
        internal const int NativeByteSize = 752;

        private sealed class FieldLayout
        {
            internal readonly int Source, Target, Components, Rows, Mask;
            internal FieldLayout(int source, int target, int components = 4, int rows = 0, int mask = 15)
            { Source = source; Target = target; Components = components; Rows = rows; Mask = mask; }
        }

        internal static LegacyNativePerDrawProfile Create(AssetTypeValueField buffer, Func<long, string> name)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (name == null) throw new ArgumentNullException(nameof(name));
            string source = name(Number(buffer, "m_NameIndex"));
            int bytes = checked((int)Number(buffer, "m_Size"));
            Require(Items(buffer, "m_StructParams").Count == 0, "Structured legacy per-object group is unsupported: " + source);
            var parameters = Items(buffer, "m_VectorParams").Select(p => Read(p, name, false))
                .Concat(Items(buffer, "m_MatrixParams").Select(p => Read(p, name, true))).ToArray();
            return Create(source, bytes, parameters);
        }

        internal static LegacyNativePerDrawProfile Create(string source, int bytes, IEnumerable<RuntimeBufferParameter> parameters)
        {
            var layouts = Layout(source, bytes);
            var fields = new List<LegacyNativePerDrawField>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in parameters ?? throw new ArgumentNullException(nameof(parameters)))
            {
                Require(p != null && seen.Add(p.Semantic), "Missing or duplicate legacy per-object field");
                Require(layouts.TryGetValue(p.Semantic, out var layout), Unfulfilled(source, p.Semantic));
                Require(p.ByteOffset == layout.Source && p.ComponentCount == layout.Components && p.MatrixRows == layout.Rows
                    && p.ArrayCount == 0 && p.NumericType == UnityShaderNumericType.Float32,
                    "Legacy per-object field differs from the exact source ABI: " + source + "." + p.Semantic);
                fields.Add(new LegacyNativePerDrawField(p, layout.Target, layout.Mask));
            }
            Require(fields.Count > 0, "Empty legacy per-object group: " + source);
            return new LegacyNativePerDrawProfile(source, bytes, fields.OrderBy(f => f.Source.ByteOffset).ToList());
        }

        internal static RuntimeNativeBufferPlan Merge(IEnumerable<LegacyNativePerDrawProfile> profiles)
        {
            var fields = profiles.SelectMany(p => p.Fields).Select(f => f.Target).ToArray();
            var members = new List<RuntimeNativeBufferMember>();
            foreach (var group in fields.GroupBy(p => p.Semantic, StringComparer.Ordinal))
            {
                var p = group.First();
                Require(group.All(q => q.ByteOffset == p.ByteOffset && q.ComponentCount == p.ComponentCount
                    && q.MatrixRows == p.MatrixRows && q.ArrayCount == p.ArrayCount && q.NumericType == p.NumericType),
                    "Conflicting native per-object field: " + p.Semantic);
                members.Add(new RuntimeNativeBufferMember(p, false,
                    "Unity native renderer-list per-object value; preserve renderer/material overrides. No custom engine buffer may be bound."));
            }
            return new RuntimeNativeBufferPlan("UnityPerDraw", NativeByteSize,
                members.OrderBy(m => m.Parameter.ByteOffset).ToList().AsReadOnly());
        }

        // The current player's built-in compiled records also retain this legacy group
        // (see target-native-perdraw.json). This route changes neither rows nor group names.
        // PerObjectData.ReflectionProbes requests values; a target draw must prove delivery.
        internal static RuntimeNativeBufferPlan PreserveReflection(LegacyNativePerDrawProfile profile)
        {
            Require(profile != null && profile.SourceName == "UnityReflectionProbes" && profile.SourceByteSize == 128,
                "Only the exact legacy reflection group has a preserved native profile");
            return new RuntimeNativeBufferPlan(profile.SourceName, profile.SourceByteSize,
                profile.Fields.Select(f => new RuntimeNativeBufferMember(f.Source, false,
                    "Preserved Unity native reflection-probe group. Request PerObjectData.ReflectionProbes on the actual renderer list; retain native selection, HDR/blending and property overrides. Do not bind a replacement buffer; native draw delivery is not established by metadata."))
                    .ToList().AsReadOnly());
        }

        internal static RuntimeNativeTexturePlan Texture(string semantic, int dimension)
        {
            if (semantic != "unity_SpecCube0" && semantic != "unity_SpecCube1") return null;
            Require(dimension == 4, "Native reflection probe must retain its original cube dimension: " + semantic);
            return new RuntimeNativeTexturePlan(semantic, dimension,
                "Request native PerObjectData.ReflectionProbes on the actual camera culling renderer list. Preserve its selected cube, blend/HDR values and authored overrides; an atlas, sky replacement or closest-light heuristic is not this resource. Native texture binding requires acceptance evidence.");
        }

        private static RuntimeBufferParameter Read(AssetTypeValueField p, Func<long, string> name, bool matrix)
            => new RuntimeBufferParameter(name(Number(p, "m_NameIndex")), checked((int)Number(p, "m_Index")),
                matrix ? 4 : checked((int)Number(p, "m_Dim")), matrix ? checked((int)Number(p, "m_RowCount")) : 0,
                checked((int)Number(p, "m_ArraySize")), (UnityShaderNumericType)Number(p, "m_Type"));

        private static Dictionary<string, FieldLayout> Layout(string source, int bytes)
        {
            var result = new Dictionary<string, FieldLayout>(StringComparer.Ordinal);
            switch (source)
            {
                case "UnityPerDraw":
                    Require(bytes == 160 || bytes == 176, "Unsupported legacy UnityPerDraw size: " + bytes);
                    result.Add("unity_ObjectToWorld", new FieldLayout(0, 0, rows: 4));
                    result.Add("unity_WorldToObject", new FieldLayout(64, 64, rows: 4));
                    result.Add("unity_LODFade", new FieldLayout(128, 128, mask: 3));
                    result.Add("unity_WorldTransformParams", new FieldLayout(144, 144));
                    if (bytes == 176) result.Add("unity_RenderingLayer", new FieldLayout(160, 160, mask: 1));
                    break;
                case "UnityLighting":
                    Require(bytes == 768, "Unsupported legacy UnityLighting size: " + bytes);
                    string[] sh = { "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb", "unity_SHC" };
                    for (int i = 0; i < sh.Length; i++) result.Add(sh[i], new FieldLayout(624 + i * 16, 432 + i * 16));
                    result.Add("unity_ProbesOcclusion", new FieldLayout(752, 224));
                    break;
                case "UnityReflectionProbes":
                    Require(bytes == 128, "Unsupported legacy UnityReflectionProbes size: " + bytes);
                    result.Add("unity_SpecCube0_BoxMax", new FieldLayout(0, 272, mask: 7));
                    result.Add("unity_SpecCube0_BoxMin", new FieldLayout(16, 288));
                    result.Add("unity_SpecCube0_ProbePosition", new FieldLayout(32, 304));
                    result.Add("unity_SpecCube0_HDR", new FieldLayout(48, 240));
                    result.Add("unity_SpecCube1_BoxMax", new FieldLayout(64, 336, mask: 7));
                    result.Add("unity_SpecCube1_BoxMin", new FieldLayout(80, 352, mask: 7));
                    result.Add("unity_SpecCube1_ProbePosition", new FieldLayout(96, 368));
                    result.Add("unity_SpecCube1_HDR", new FieldLayout(112, 256));
                    break;
                case "UnityProbeVolume":
                    Require(bytes == 112, "Unsupported legacy UnityProbeVolume size: " + bytes);
                    throw new UnsupportedShaderException("UnityProbeVolume112 cannot be remapped into URP UnityPerDraw. Use the separate exact preserved-native LPPV profile and per-object volume service; APV is not equivalent.");
                default: throw new UnsupportedShaderException("No exact native per-object profile for " + source);
            }
            return result;
        }

        private static string Unfulfilled(string source, string semantic)
            => source == "UnityLighting"
                ? "Legacy lighting field has no faithful native per-object provider: " + semantic
                    + ". Four-light/residual-SH and selected ForwardBase/ForwardAdd light selection must use the original renderer/camera culling contract; URP light indices or nearest lights are not a replacement."
                : "Unsupported legacy per-object field: " + source + "." + semantic;
    }
}
