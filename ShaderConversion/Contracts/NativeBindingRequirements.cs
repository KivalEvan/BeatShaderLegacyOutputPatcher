using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ShaderConversion
{
    /// <summary>A preserved Unity-native parameter group containing both material and externally supplied properties.</summary>
    /// <remarks>This is not a custom constant-buffer binding. Keep Unity's native property resolution and authored material values; never bind a replacement buffer over this group.</remarks>
    public sealed class RuntimeNativeBufferPlan
    {
        internal RuntimeNativeBufferPlan(string source, int bytes, IReadOnlyList<RuntimeNativeBufferMember> members)
        {
            SourceBufferName = source; ByteSize = bytes; Members = members;
            var layout = new StringBuilder().Append(source).Append('\0').Append(bytes.ToString(CultureInfo.InvariantCulture));
            foreach (var member in members)
            {
                var p = member.Parameter;
                layout.Append('\0').Append(p.Semantic);
                foreach (var value in new[] { p.ByteOffset, p.ComponentCount, p.MatrixRows, p.ArrayCount, (int)p.NumericType, member.IsMaterialProperty ? 1 : 0 })
                    layout.Append(':').Append(value.ToString(CultureInfo.InvariantCulture));
            }
            using (var hash = SHA256.Create())
                LayoutId = string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(layout.ToString())).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }
        /// <summary>Unchanged native parameter group name, typically $Globals.</summary>
        public string SourceBufferName { get; }
        /// <summary>Original group size, in bytes. This does not authorize allocating or overriding the native buffer.</summary>
        public int ByteSize { get; }
        /// <summary>SHA-256 identity of the semantic layout and property classification, independent of shader names.</summary>
        public string LayoutId { get; }
        /// <summary>All declared group fields in byte-offset order. Only non-material members require external values; padding is not a value to supply.</summary>
        public IReadOnlyList<RuntimeNativeBufferMember> Members { get; }
    }

    /// <summary>One field in a preserved native group, including its source of values.</summary>
    public sealed class RuntimeNativeBufferMember
    {
        internal RuntimeNativeBufferMember(RuntimeBufferParameter parameter, bool material, string requiredValue)
        { Parameter = parameter; IsMaterialProperty = material; RequiredValue = requiredValue; }
        /// <summary>Exact serialized field layout, independently checked against the program envelope.</summary>
        public RuntimeBufferParameter Parameter { get; }
        /// <summary>True for an authored shader property or its texture transform. Preserve the existing material and renderer overrides.</summary>
        public bool IsMaterialProperty { get; }
        /// <summary>Required external semantic for a non-material field; null for a material field. A native binding does not prove that a runtime provider exists.</summary>
        public string RequiredValue { get; }
    }

    /// <summary>An externally supplied, unchanged native texture property, not a camera-color or GrabPass replacement.</summary>
    public sealed class RuntimeNativeTexturePlan
    {
        internal RuntimeNativeTexturePlan(string name, int dimension, string requiredValue)
        { BindingName = name; TextureDimension = dimension; RequiredValue = requiredValue; }
        /// <summary>Original native texture property name.</summary>
        public string BindingName { get; }
        /// <summary>Unity serialized texture dimension: 2 for Texture2D, 3 for Texture3D, 4 for TextureCube, 5 for Texture2DArray.</summary>
        public int TextureDimension { get; }
        /// <summary>Exact required source resource meaning. A dimension match or default texture is not fulfillment.</summary>
        public string RequiredValue { get; }
    }

    internal static class NativeBindingRequirements
    {
        private static readonly Dictionary<string, Tuple<int, string>> GameValues = new Dictionary<string, Tuple<int, string>>(StringComparer.Ordinal)
        {
            ["_Color"] = Tuple.Create(4, "Original game/renderer color vector, preserving source color-space encoding and renderer overrides."),
            ["_Bloom"] = Tuple.Create(1, "Original game bloom intensity scalar, not a URP post-processing setting."),
            ["_DitherMaskScale"] = Tuple.Create(1, "Original game dither-mask coordinate scale for the active render target."),
            ["_Alpha"] = Tuple.Create(1, "Original game/renderer alpha scalar, preserving renderer overrides."),
            ["_Cutout"] = Tuple.Create(1, "Original game/renderer cutout threshold scalar, preserving renderer overrides."),
            ["_CustomFogTextureToScreenRatio"] = Tuple.Create(2, "Original game custom-fog texture-to-screen coordinate ratio for the active camera. Verify the source coordinate convention separately for MONO and SPI."),
            ["_StereoCameraEyeOffset"] = Tuple.Create(1, "Original game eye-offset scalar in the source screen/fog coordinate convention. Verify its MONO and SPI interpretation; do not assume zero."),
            ["_CustomFogOffset"] = Tuple.Create(1, "Original game custom-fog offset scalar, not Unity or URP fog parameters."),
            ["_CustomFogAttenuation"] = Tuple.Create(1, "Original game custom-fog attenuation scalar, not Unity or URP fog parameters."),
            ["_CustomFogHeightFogStartY"] = Tuple.Create(1, "Original game custom height-fog start position in world-space units; retain the original producer and native precedence."),
            ["_CustomFogHeightFogHeight"] = Tuple.Create(1, "Original game custom height-fog height scalar; retain its original interpretation, producer and native precedence."),
            ["_UserColorLeft"] = Tuple.Create(4, "Original externally supplied left user-color vector; retain its source encoding, producer and native precedence."),
            ["_UserColorRight"] = Tuple.Create(4, "Original externally supplied right user-color vector; retain its source encoding, producer and native precedence.")
        };

        internal static bool IsDirectionalLightRadii(string name, long components, long type, long arrayCount)
            => name == "_DirectionalLightRadii" && type == 0 && components == 1 && arrayCount == 5;

        internal static bool HasGameValue(string name) => GameValues.ContainsKey(name)
            || name == "_DirectionalLightDirections" || name == "_DirectionalLightColors" || name == "_DirectionalLightRadii";

        internal static string GameValue(string name, int components, int type, int arrayCount)
            => GameValue(name, components, type, arrayCount, false, 0, 0, null);

        internal static string GameValue(string name, int components, int type, int arrayCount,
            bool unadmittedGraph, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            if (name == "_DirectionalLightRadii")
            {
                ShaderFields.Require(IsDirectionalLightRadii(name, components, type, arrayCount),
                    "Game directional-light radii require exactly five Float32 scalars.");
                return "Original game LightManager five-scalar array of directional-light radii. Preserve the current native global after camera refresh, including the producer's inactive entries.";
            }
            if (name == "_DirectionalLightDirections" || name == "_DirectionalLightColors")
            {
                ShaderFields.Require(components == 4 && type == 0 && arrayCount == 5,
                    "Game directional-light arrays require exactly five Float32 vectors: " + name);
                return name == "_DirectionalLightDirections"
                    ? "Original game LightManager five-vector array of negated world-space forward directions. Retain the current native globals after the camera-eligible producer refreshes this frame."
                    : "Original game LightManager five-vector array of linear (color * intensity) values. Inactive entries retain the producer's zero color. Retain native values after its current-frame camera refresh.";
            }
            bool known = GameValues.TryGetValue(name, out var value);
            if (!known && unadmittedGraph)
            {
                // No value or producer is inferred. The containing group's declarations,
                // ranges, overlap and actual DXBC reads are validated by the caller.
                string detail = "UNFULFILLED original externally supplied native field " + name
                    + ". Preserve its serialized numeric type, component/array layout, native register and exact source draw words,"
                    + " including native material/renderer/global resolution, unread lanes and group padding."
                    + " The source producer and semantic interpretation are unknown; do not infer defaults, alias a similarly named property,"
                    + " derive a value from host state or replace the native group. This offline-only descriptor does not authorize"
                    + " a generic native provider or runtime admission.";
                requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalGlobalValue", name, detail, subshader, pass));
                return detail;
            }
            ShaderFields.Require(known && value.Item1 == components && type == 0 && arrayCount == 0,
                "Non-material global has no verified native semantic/layout: " + name);
            return value.Item2;
        }

        internal static RuntimeNativeTexturePlan Texture(string name, int dimension)
        {
            if (name == "_GrabPass1" && (dimension == 2 || dimension == 5))
                return new RuntimeNativeTexturePlan(name, dimension,
                    "Preserve the game-supplied _GrabPass1 texture with its original view dimension, sampling and source-eye coordinate convention."
                    + " Retain native property precedence and the game's producer; do not replace it with a default or synthesize a capture."
                    + " Any separately authored capture pass still retains its own scheduling obligation.");
            if (name == LegacyBloomFogProfile.TextureName || name == "_AudioTexture")
            {
                ShaderFields.Require(dimension == 2, "Original game bloom/audio inputs must retain their Texture2D binding");
                return LegacySinglePassBloomFogProfile.Texture(name);
            }
            if (name != "_DitherMask") return null;
            ShaderFields.Require(dimension == 2, "Native game dither mask must retain its Texture2D binding");
            return new RuntimeNativeTexturePlan(name, dimension,
                "Supply the original game dither-mask Texture2D with the source encoding and sampling behavior. This is a shared mask, not scene color, camera depth, or a default white/black texture.");
        }
    }
}
