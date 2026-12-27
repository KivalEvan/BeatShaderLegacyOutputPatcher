using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Source snapshots protect the recipe inputs. Mapped copies protect every native property.
    internal sealed class UrpFallbackMaterialSnapshot
    {
        private readonly Shader shader;
        private readonly int queue;
        private readonly bool instancing, doubleSided;
        private readonly MaterialGlobalIlluminationFlags gi;
        private readonly string[] keywords, passes;
        private readonly bool[] keywordStates, passStates;
        private readonly int[] ids;
        private readonly string[] propertyNames;
        private readonly ShaderPropertyType[] types;
        private readonly Value[] values;
        private readonly int colorIndex;
        // Bit comparisons also run during offline preparation. Resolve native
        // IDs only when the main thread actually reads a Unity material.
        private static class PropertyIds
        {
            internal static readonly int Color = Shader.PropertyToID("_Color");
            internal static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        }
        internal UrpFallbackMaterialSnapshot(Material material, IReadOnlyList<string> sourceInputs = null)
        {
            if (!material || !material.shader) throw new ArgumentException("A live native Material/Shader is required.");
            shader = material.shader; queue = material.renderQueue; instancing = material.enableInstancing;
            doubleSided = material.doubleSidedGI; gi = material.globalIlluminationFlags;
            keywords = shader.keywordSpace.keywords.Select(keyword => keyword.name).ToArray();
            keywordStates = keywords.Select(material.IsKeywordEnabled).ToArray();
            var passSelectors = new List<string>();
            var lightMode = new ShaderTagId("LightMode");
            for (int subshader = 0; subshader < shader.subshaderCount; subshader++)
                for (int pass = 0; pass < shader.GetPassCountInSubshader(subshader); pass++)
                    passSelectors.Add(shader.FindPassTagValue(subshader, pass, lightMode).name);
            passes = passSelectors.Concat(Enumerable.Range(0, material.passCount).Select(material.GetPassName))
                .Distinct(StringComparer.Ordinal).ToArray();
            passStates = passes.Select(material.GetShaderPassEnabled).ToArray();
            int count = sourceInputs?.Count ?? shader.GetPropertyCount();
            ids = new int[count];
            propertyNames = new string[count];
            types = new ShaderPropertyType[count];
            values = new Value[count];
            for (int index = 0; index < count; index++)
            {
                int property = sourceInputs == null ? index : shader.FindPropertyIndex(sourceInputs[index]);
                if (property < 0)
                    throw new NotSupportedException("A prepared fallback input is absent on the native Shader: " + sourceInputs[index] + ".");
                ids[index] = shader.GetPropertyNameId(property);
                propertyNames[index] = sourceInputs == null ? shader.GetPropertyName(property) : sourceInputs[index];
                types[index] = shader.GetPropertyType(property);
                values[index] = Read(material, ids[index], types[index]);
            }
            colorIndex = Array.IndexOf(ids, PropertyIds.Color);
        }
        internal void Validate(Material material, bool allowColor)
        {
            if (!material || material.shader != shader || material.renderQueue != queue || material.enableInstancing != instancing
                || material.doubleSidedGI != doubleSided || material.globalIlluminationFlags != gi)
                throw new NotSupportedException("A mapped native Material changed its Shader or feature selectors.");
            for (int index = 0; index < keywords.Length; index++)
                if (material.IsKeywordEnabled(keywords[index]) != keywordStates[index])
                    throw new NotSupportedException("A mapped native Material changed a local keyword selector.");
            for (int index = 0; index < passes.Length; index++)
                if (material.GetShaderPassEnabled(passes[index]) != passStates[index])
                    throw new NotSupportedException("A mapped native Material changed a pass selector.");
            for (int index = 0; index < ids.Length; index++)
            {
                var current = Read(material, ids[index], types[index]);
                if ((!allowColor || ids[index] != PropertyIds.Color) && !Equal(current, values[index]))
                    throw new NotSupportedException("Mapped Material '" + material.name + "' changed property '"
                        + propertyNames[index] + "' outside its declared tint override.");
            }
        }
        // The binding proves the exact Color/Vector kind before reading this captured property.
        internal Color CapturedColor
        {
            get
            {
                var value = values[colorIndex];
                return new Color(value.X, value.Y, value.Z, value.W);
            }
        }
        // Only the mapped copy's expected Color can advance. Keep the original
        // admission snapshot and every other property and selector immutable.
        internal bool TryUpdateSourceColor(Material original, Material copy, Color value, ref Color lastWrite)
        {
            if (!copy || copy.shader != shader || !copy.GetColor(PropertyIds.Color).Equals(CapturedColor)) return false;
            var expected = original.GetColor(PropertyIds.Color);
            if (!IsFinite(expected)) return false;
            if (value.Equals(lastWrite)) return MatchesMappedColorReadback(CapturedColor, expected);
            // Unity can round again on GetColor -> SetColor. Replay the setter input.
            copy.SetColor(PropertyIds.Color, value);
            var actual = copy.GetColor(PropertyIds.Color);
            if (!MatchesMappedColorReadback(actual, expected))
            {
                copy.SetColor(PropertyIds.Color, lastWrite);
                return false;
            }
            lastWrite = value;
            values[colorIndex] = new Value { X = actual.r, Y = actual.g, Z = actual.b, W = actual.a };
            return true;
        }
        internal static bool IsFinite(Color value) => Finite(value.r) && Finite(value.g) && Finite(value.b) && Finite(value.a);
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal Vector4 CapturedVector
        {
            get
            {
                var value = values[colorIndex];
                return new Vector4(value.X, value.Y, value.Z, value.W);
            }
        }
        internal static bool MatchesMappedColorReadback(Color actual, Color expected)
        {
            // Unity's Color setter can round RGB by one representable value.
            // Alpha and subsequent comparisons against the admitted snapshot stay exact.
            return Same(actual.a, expected.a) && WithinColorRounding(actual.r, expected.r)
                && WithinColorRounding(actual.g, expected.g) && WithinColorRounding(actual.b, expected.b);
        }
        private static bool WithinColorRounding(float actual, float expected)
        {
            if (float.IsNaN(actual) || float.IsInfinity(actual) || float.IsNaN(expected) || float.IsInfinity(expected)) return false;
            int actualBits = new Word { Float = actual }.Integer;
            int expectedBits = new Word { Float = expected }.Integer;
            return (actualBits < 0) == (expectedBits < 0) && Math.Abs((long)actualBits - expectedBits) <= 1;
        }
        internal static string DescribeColor(Color color) => "(" + Describe(color.r) + ", " + Describe(color.g) + ", " + Describe(color.b) + ", " + Describe(color.a) + ")";
        internal static string DescribeVector(Vector4 vector) => "(" + Describe(vector.x) + ", " + Describe(vector.y) + ", " + Describe(vector.z) + ", " + Describe(vector.w) + ")";
        private static string Describe(float value) => value.ToString("R", CultureInfo.InvariantCulture)
            + "/0x" + new Word { Float = value }.Integer.ToString("X8", CultureInfo.InvariantCulture);

        internal static bool Same(float first, float second) => new Word { Float = first }.Integer == new Word { Float = second }.Integer;
        private struct Value { internal float X, Y, Z, W; internal int Integer; internal Texture Texture; }
        private static Value Read(Material material, int id, ShaderPropertyType type)
        {
            Value result;
            switch (type)
            {
                case ShaderPropertyType.Float: case ShaderPropertyType.Range: result = new Value { X = material.GetFloat(id) }; break;
                case ShaderPropertyType.Int: result = new Value { Integer = material.GetInteger(id) }; break;
                case ShaderPropertyType.Color:
                    var color = material.GetColor(id); result = new Value { X = color.r, Y = color.g, Z = color.b, W = color.a }; break;
                case ShaderPropertyType.Vector:
                    var vector = material.GetVector(id); result = new Value { X = vector.x, Y = vector.y, Z = vector.z, W = vector.w }; break;
                case ShaderPropertyType.Texture:
                    var scale = material.GetTextureScale(id); var offset = material.GetTextureOffset(id);
                    result = new Value { Texture = material.GetTexture(id), X = scale.x, Y = scale.y, Z = offset.x, W = offset.y }; break;
                default: throw new NotSupportedException("A mapped/source native property type is unsupported.");
            }
            // Color and texture transforms also feed mapped material setters.
            if (id == PropertyIds.Color || id == PropertyIds.MainTexture)
            {
                if (!Finite(result.X) || !Finite(result.Y) || !Finite(result.Z) || !Finite(result.W))
                    throw new NotSupportedException("A mapped native color or texture transform is nonfinite.");
            }
            return result;
        }
        private static bool Equal(Value first, Value second) => (ReferenceEquals(first.Texture, null) || first.Texture)
            && (ReferenceEquals(second.Texture, null) || second.Texture) && first.Texture == second.Texture && first.Integer == second.Integer
            && Same(first.X, second.X) && Same(first.Y, second.Y) && Same(first.Z, second.Z) && Same(first.W, second.W);
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Integer; }
    }
}
