using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewNativeShaderPropertyLookup
    {
        private sealed class PropertyGroup
        {
            internal readonly int FirstIndex;
            internal List<int> AdditionalIndices;
            // Shader metadata is immutable for the retained owner; check a name's alias set once.
            internal bool AliasesValidated;

            internal PropertyGroup(int firstIndex)
            {
                FirstIndex = firstIndex;
            }
        }

        private readonly Shader owner;
        private readonly Dictionary<string, PropertyGroup> properties = new Dictionary<string, PropertyGroup>(StringComparer.Ordinal);

        internal int DistinctPropertyCount => properties.Count;

        internal bool Contains(string name)
        {
            if (!owner) throw new NotSupportedException("The owning native Shader was destroyed; unregister and re-establish its identity.");
            return properties.ContainsKey(name);
        }

        internal PreviewNativeShaderPropertyLookup(Shader shader)
        {
            if (!shader) throw new NotSupportedException("A live native Shader is required for property lookup.");
            owner = shader;
            int count = shader.GetPropertyCount();
            for (int index = 0; index < count; index++)
            {
                string name = shader.GetPropertyName(index);
                if (string.IsNullOrEmpty(name))
                    throw new NotSupportedException("Native Shader property names must be non-empty.");
                if (!properties.TryGetValue(name, out var group))
                {
                    properties.Add(name, new PropertyGroup(index));
                    continue;
                }
                if (group.AdditionalIndices == null)
                {
                    group.AdditionalIndices = new List<int>();
                    group.AliasesValidated = false;
                }
                group.AdditionalIndices.Add(index);
            }
        }

        internal bool HasExactly(params string[] expectedNames)
        {
            if (expectedNames == null || expectedNames.Length != properties.Count) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in expectedNames)
                if (string.IsNullOrEmpty(name) || !seen.Add(name) || !properties.ContainsKey(name)) return false;
            return true;
        }

        internal int GetIndex(string name)
        {
            if (!owner) throw new NotSupportedException("The owning native Shader was destroyed; unregister and re-establish its identity.");
            if (string.IsNullOrEmpty(name) || !properties.TryGetValue(name, out var group))
                throw new NotSupportedException("Required native material property is missing: " + name + ".");

            if (!group.AliasesValidated)
            {
                var original = PreviewNativeShaderPropertyMetadata.Read(owner, group.FirstIndex);
                if (group.AdditionalIndices != null)
                {
                    foreach (int index in group.AdditionalIndices)
                    {
                        var duplicate = PreviewNativeShaderPropertyMetadata.Read(owner, index);
                        if (!original.EquivalentTo(duplicate))
                            throw new NotSupportedException("Native Shader property declarations named '" + name
                                + "' differ in type, rendering flags, defaults, range limits, or texture metadata.");
                    }
                }
                group.AliasesValidated = true;
            }
            return group.FirstIndex;
        }
    }

    internal struct PreviewNativeShaderPropertyMetadata
    {
        private readonly ShaderPropertyType type;
        private readonly int flags;
        private readonly int floatDefaultBits;
        private readonly int vectorXBits, vectorYBits, vectorZBits, vectorWBits;
        private readonly int intDefault;
        private readonly int rangeMinimumBits, rangeMaximumBits;
        private readonly TextureDimension textureDimension;
        private readonly string textureDefaultName;

        private PreviewNativeShaderPropertyMetadata(ShaderPropertyType type, ShaderPropertyFlags flags,
            int floatDefaultBits = 0, int vectorXBits = 0, int vectorYBits = 0, int vectorZBits = 0, int vectorWBits = 0,
            int intDefault = 0, int rangeMinimumBits = 0, int rangeMaximumBits = 0,
            TextureDimension textureDimension = TextureDimension.Unknown, string textureDefaultName = null)
        {
            this.type = type;
            this.flags = (int)flags;
            this.floatDefaultBits = floatDefaultBits;
            this.vectorXBits = vectorXBits;
            this.vectorYBits = vectorYBits;
            this.vectorZBits = vectorZBits;
            this.vectorWBits = vectorWBits;
            this.intDefault = intDefault;
            this.rangeMinimumBits = rangeMinimumBits;
            this.rangeMaximumBits = rangeMaximumBits;
            this.textureDimension = textureDimension;
            this.textureDefaultName = textureDefaultName;
        }

        internal static PreviewNativeShaderPropertyMetadata Float(ShaderPropertyFlags flags, float defaultValue)
            => new PreviewNativeShaderPropertyMetadata(ShaderPropertyType.Float, flags, floatDefaultBits: FloatBits(defaultValue));

        internal static PreviewNativeShaderPropertyMetadata Range(ShaderPropertyFlags flags, float defaultValue, Vector2 limits)
            => new PreviewNativeShaderPropertyMetadata(ShaderPropertyType.Range, flags, floatDefaultBits: FloatBits(defaultValue),
                rangeMinimumBits: FloatBits(limits.x), rangeMaximumBits: FloatBits(limits.y));

        internal static PreviewNativeShaderPropertyMetadata Vector(ShaderPropertyType type, ShaderPropertyFlags flags, Vector4 defaultValue)
        {
            if (type != ShaderPropertyType.Vector && type != ShaderPropertyType.Color)
                throw new NotSupportedException("Unknown native Shader property type for a vector default: " + (int)type + ".");
            return new PreviewNativeShaderPropertyMetadata(type, flags,
                vectorXBits: FloatBits(defaultValue.x), vectorYBits: FloatBits(defaultValue.y),
                vectorZBits: FloatBits(defaultValue.z), vectorWBits: FloatBits(defaultValue.w));
        }

        internal static PreviewNativeShaderPropertyMetadata Integer(ShaderPropertyFlags flags, int defaultValue)
            => new PreviewNativeShaderPropertyMetadata(ShaderPropertyType.Int, flags, intDefault: defaultValue);

        internal static PreviewNativeShaderPropertyMetadata Texture(ShaderPropertyFlags flags, TextureDimension dimension, string defaultName)
            => new PreviewNativeShaderPropertyMetadata(ShaderPropertyType.Texture, flags,
                textureDimension: dimension, textureDefaultName: defaultName);

        internal static PreviewNativeShaderPropertyMetadata ReadSerialized(AssetTypeValueField property)
        {
            var type = (ShaderPropertyType)PreviewMonoShaderContract.Number(property, "m_Type");
            var flags = (ShaderPropertyFlags)PreviewMonoShaderContract.Get(property, "m_Flags").AsUInt;
            float Default(int index) => PreviewMonoShaderContract.Get(property, "m_DefValue[" + index + "]").AsFloat;
            switch (type)
            {
                case ShaderPropertyType.Float:
                    return Float(flags, Default(0));
                case ShaderPropertyType.Range:
                    return Range(flags, Default(0), new Vector2(Default(1), Default(2)));
                case ShaderPropertyType.Vector:
                case ShaderPropertyType.Color:
                    return Vector(type, flags, new Vector4(Default(0), Default(1), Default(2), Default(3)));
                case ShaderPropertyType.Texture:
                    var texture = PreviewMonoShaderContract.Get(property, "m_DefTexture");
                    return Texture(flags, (TextureDimension)PreviewMonoShaderContract.Number(texture, "m_TexDim"),
                        PreviewMonoShaderContract.Get(texture, "m_DefaultName").AsString);
                default:
                    throw new NotSupportedException("Unsupported serialized Shader property type for duplicate declarations: " + (int)type + ".");
            }
        }

        internal static PreviewNativeShaderPropertyMetadata Read(Shader shader, int propertyIndex)
        {
            var type = shader.GetPropertyType(propertyIndex);
            var flags = shader.GetPropertyFlags(propertyIndex);
            switch (type)
            {
                case ShaderPropertyType.Float:
                    return Float(flags, shader.GetPropertyDefaultFloatValue(propertyIndex));
                case ShaderPropertyType.Range:
                    return Range(flags, shader.GetPropertyDefaultFloatValue(propertyIndex), shader.GetPropertyRangeLimits(propertyIndex));
                case ShaderPropertyType.Vector:
                case ShaderPropertyType.Color:
                    return Vector(type, flags, shader.GetPropertyDefaultVectorValue(propertyIndex));
                case ShaderPropertyType.Int:
                    return Integer(flags, shader.GetPropertyDefaultIntValue(propertyIndex));
                case ShaderPropertyType.Texture:
                    return Texture(flags, shader.GetPropertyTextureDimension(propertyIndex), shader.GetPropertyTextureDefaultName(propertyIndex));
                default:
                    throw new NotSupportedException("Unknown native Shader property type: " + (int)type + ".");
            }
        }

        internal bool EquivalentTo(PreviewNativeShaderPropertyMetadata other)
        {
            // Inspector descriptions and drawer attributes do not change native property inputs.
            if (type != other.type || ComparableFlags(flags) != ComparableFlags(other.flags)) return false;
            switch (type)
            {
                case ShaderPropertyType.Float:
                    return floatDefaultBits == other.floatDefaultBits;
                case ShaderPropertyType.Range:
                    return floatDefaultBits == other.floatDefaultBits
                        && rangeMinimumBits == other.rangeMinimumBits && rangeMaximumBits == other.rangeMaximumBits;
                case ShaderPropertyType.Vector:
                case ShaderPropertyType.Color:
                    return vectorXBits == other.vectorXBits && vectorYBits == other.vectorYBits
                        && vectorZBits == other.vectorZBits && vectorWBits == other.vectorWBits;
                case ShaderPropertyType.Int:
                    return intDefault == other.intDefault;
                case ShaderPropertyType.Texture:
                    return textureDimension == other.textureDimension
                        && string.Equals(textureDefaultName, other.textureDefaultName, StringComparison.Ordinal);
                default:
                    return false;
            }
        }

        private static int ComparableFlags(int value)
            => value & ~(int)ShaderPropertyFlags.HideInInspector;

        private static int FloatBits(float value)
        {
            var bits = new FloatInt32 { Value = value };
            return bits.Bits;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatInt32
        {
            [FieldOffset(0)] internal float Value;
            [FieldOffset(0)] internal int Bits;
        }
    }
}
