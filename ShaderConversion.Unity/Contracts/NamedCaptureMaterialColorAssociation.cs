using System;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Borrowed creation-boundary provenance. Only the caller copy's _Color may change.
    internal sealed class NamedCaptureMaterialColorAssociation : IDisposable
    {
        internal readonly LoadedNamedCaptureMaterial Owner;
        internal readonly Material Copy;
        internal readonly PreviewMaterialColorCopy ColorCopy;
        private readonly Action remove;
        private readonly int thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private readonly string[] keywords, passes;
        private readonly bool[] keywordStates, passStates;
        private readonly int[] properties;
        private readonly ShaderPropertyType[] types;
        private readonly Value[] values;
        private readonly int queue;
        private readonly bool instancing, doubleSided;
        private readonly MaterialGlobalIlluminationFlags gi;
        private int users;
        private bool disposed;

        internal NamedCaptureMaterialColorAssociation(LoadedNamedCaptureMaterial owner, Material copy, Action remove)
        {
            Owner = owner; Copy = copy; this.remove = remove; owner.Validate();
            if (owner.Prepared.Shader.SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture)
                throw new NotSupportedException("Named-capture caller tint requires the explicit URP opaque-texture policy.");
            var source = owner.Source; var shader = owner.OriginalShader;
            ColorCopy = source.HasProperty("_Color") ? PreviewMaterialColorCopy.Borrow(source, copy)
                : PreviewMaterialColorCopy.BorrowUnchanged(source, copy);
            keywords = shader.keywordSpace.keywords.Select(keyword => keyword.name).ToArray();
            keywordStates = keywords.Select(source.IsKeywordEnabled).ToArray();
            passes = Enumerable.Range(0, source.passCount).Select(source.GetPassName)
                .Concat(Enumerable.Range(0, source.passCount).Select(pass => shader.FindPassTagValue(pass, new ShaderTagId("LightMode")).name))
                .Distinct(StringComparer.Ordinal).ToArray();
            passStates = passes.Select(source.GetShaderPassEnabled).ToArray();
            properties = Enumerable.Range(0, shader.GetPropertyCount()).Select(shader.GetPropertyNameId).ToArray();
            types = Enumerable.Range(0, properties.Length).Select(shader.GetPropertyType).ToArray();
            if (properties.Select((id, index) => new { id, type = types[index] }).GroupBy(property => property.id)
                .Any(group => group.Select(property => property.type).Distinct().Count() != 1))
                throw new NotSupportedException("Named-capture caller tint has conflicting native property types.");
            values = properties.Select((id, index) => Read(source, id, types[index])).ToArray();
            queue = source.renderQueue; instancing = source.enableInstancing; doubleSided = source.doubleSidedGI; gi = source.globalIlluminationFlags;
            Validate();
            for (int index = 0; index < properties.Length; index++)
                if (!Equal(values[index], Read(copy, properties[index], types[index])))
                    throw new NotSupportedException("Associate the actual named-capture Material copy before recoloring or changing any property.");
        }

        internal void Validate()
        {
            CheckThread();
            if (disposed) throw new ObjectDisposedException(nameof(NamedCaptureMaterialColorAssociation));
            Owner.Validate(); ColorCopy.Validate();
            var source = Owner.Source;
            if (source.renderQueue != queue || source.enableInstancing != instancing || source.doubleSidedGI != doubleSided
                || source.globalIlluminationFlags != gi)
                throw new NotSupportedException("The original named-capture Material render policy changed after copy creation.");
            for (int index = 0; index < keywords.Length; index++)
                if (source.IsKeywordEnabled(keywords[index]) != keywordStates[index])
                    throw new NotSupportedException("The original named-capture Material changed a feature selector.");
            for (int index = 0; index < passes.Length; index++)
                if (source.GetShaderPassEnabled(passes[index]) != passStates[index])
                    throw new NotSupportedException("The original named-capture Material changed a pass selector.");
            for (int index = 0; index < properties.Length; index++)
                if (!Equal(values[index], Read(source, properties[index], types[index])))
                    throw new NotSupportedException("The original named-capture Material changed after copy creation; only the caller copy's _Color may change.");
        }

        internal void Retain() { Validate(); users = checked(users + 1); }
        internal void Release()
        {
            CheckThread();
            if (users <= 0) throw new InvalidOperationException("A named-capture caller-copy use was released twice.");
            users--;
        }
        public void Dispose()
        {
            CheckThread();
            if (disposed) return;
            if (users != 0)
                throw new InvalidOperationException("The named-capture caller copy still has active or deferred submission owners; drain cleanup before releasing it.");
            remove(); disposed = true;
        }
        private void CheckThread()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != thread)
                throw new InvalidOperationException("Use named-capture Material associations on their creating Unity thread.");
        }
        private struct Value { internal float X, Y, Z, W; internal int Integer; internal Texture Texture; }
        private static Value Read(Material material, int id, ShaderPropertyType type)
        {
            switch (type)
            {
                case ShaderPropertyType.Float: case ShaderPropertyType.Range: return new Value { X = material.GetFloat(id) };
                case ShaderPropertyType.Int: return new Value { Integer = material.GetInteger(id) };
                case ShaderPropertyType.Color:
                    var color = material.GetColor(id); return new Value { X = color.r, Y = color.g, Z = color.b, W = color.a };
                case ShaderPropertyType.Vector:
                    var vector = material.GetVector(id); return new Value { X = vector.x, Y = vector.y, Z = vector.z, W = vector.w };
                case ShaderPropertyType.Texture:
                    var scale = material.GetTextureScale(id); var offset = material.GetTextureOffset(id);
                    return new Value { Texture = material.GetTexture(id), X = scale.x, Y = scale.y, Z = offset.x, W = offset.y };
                default: throw new NotSupportedException("Named-capture caller tint has an unsupported native property type.");
            }
        }
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Integer; }
        private static bool Same(float first, float second) => new Word { Float = first }.Integer == new Word { Float = second }.Integer;
        private static bool Equal(Value first, Value second) => first.Texture == second.Texture && first.Integer == second.Integer
            && Same(first.X, second.X) && Same(first.Y, second.Y) && Same(first.Z, second.Z) && Same(first.W, second.W);
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal NamedCaptureMaterialColorAssociation PreparedNamedCaptureColorCopy;
    }
}
