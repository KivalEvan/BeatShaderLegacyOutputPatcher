using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Internal borrowed provenance for a caller-created native-authored camera Material copy, allowing _Color initialization before registration.</summary>
    /// <remarks>Call at the actual copy factory before recoloring. Keep source/copy/bundle alive through registration and deferred cleanup.
    /// The existing per-frame refresh follows only caller-copy _Color; release occurs only after the existing binding has drained queued draws and native objects. Dispose removes only this association and never destroys either borrowed Material.</remarks>
    internal sealed class NativeAuthoredCameraMaterialAssociation : IDisposable
    {
        internal readonly LoadedNativeAuthoredCameraMaterial Owner;
        internal readonly Material Copy;
        private readonly Action remove;
        private readonly int ownerThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private readonly string[] keywords, passes;
        private readonly bool[] keywordStates, passStates;
        private readonly int[] properties;
        private readonly ShaderPropertyType[] types;
        private readonly Value[] values;
        private readonly int queue;
        private readonly bool instancing, doubleSided;
        private readonly MaterialGlobalIlluminationFlags gi;
        private int users;
        private readonly int colorId = Shader.PropertyToID("_Color");
        private bool disposed;
        internal NativeAuthoredCameraMaterialAssociation(LoadedNativeAuthoredCameraMaterial owner, Material copy, Action remove)
        {
            Owner = owner; Copy = copy; this.remove = remove; owner.Validate();
            var source = owner.Source; var shader = owner.OriginalShader;
            if (!copy || copy == source || copy.shader != shader) throw new ArgumentException("The caller copy has another original Shader owner.");
            keywords = shader.keywordSpace.keywords.Select(keyword => keyword.name).ToArray();
            keywordStates = keywords.Select(source.IsKeywordEnabled).ToArray();
            passes = Enumerable.Range(0, source.passCount).Select(source.GetPassName)
                .Concat(Enumerable.Range(0, source.passCount).Select(pass =>
                    shader.FindPassTagValue(pass, new ShaderTagId("LightMode")).name))
                .Distinct(StringComparer.Ordinal).ToArray();
            passStates = passes.Select(source.GetShaderPassEnabled).ToArray();
            properties = Enumerable.Range(0, shader.GetPropertyCount()).Select(shader.GetPropertyNameId).ToArray();
            types = Enumerable.Range(0, properties.Length).Select(shader.GetPropertyType).ToArray();
            if (properties.Select((id, index) => new { id, type = types[index] }).GroupBy(property => property.id)
                .Any(group => group.Select(property => property.type).Distinct().Count() != 1))
                throw new NotSupportedException("Native-authored camera copy has conflicting native property types.");
            values = properties.Select((id, index) => Read(source, id, types[index])).ToArray();
            queue = source.renderQueue; instancing = source.enableInstancing; doubleSided = source.doubleSidedGI; gi = source.globalIlluminationFlags;
            Validate();
            for (int index = 0; index < properties.Length; index++)
                if (!Equal(values[index], Read(copy, properties[index], types[index])))
                    throw new NotSupportedException("Associate the actual new Material copy before changing any authored property.");
        }
        internal void Validate()
        {
            CheckThread();
            if (disposed) throw new ObjectDisposedException(nameof(NativeAuthoredCameraMaterialAssociation));
            Owner.Validate();
            for (int ownerIndex = 0; ownerIndex < 2; ownerIndex++)
            {
                var material = ownerIndex == 0 ? Owner.Source : Copy;
                if (!material || material.shader != Owner.OriginalShader || material.renderQueue != queue || material.enableInstancing != instancing
                    || material.doubleSidedGI != doubleSided || material.globalIlluminationFlags != gi)
                    throw new NotSupportedException("Native-authored camera copy changed its original Shader/render policy.");
                for (int index = 0; index < keywords.Length; index++)
                    if (material.IsKeywordEnabled(keywords[index]) != keywordStates[index])
                        throw new NotSupportedException("Native-authored camera copy/source changed an authored feature selector.");
                for (int index = 0; index < passes.Length; index++)
                    if (material.GetShaderPassEnabled(passes[index]) != passStates[index])
                        throw new NotSupportedException("Native-authored camera copy/source changed an authored pass selector.");
                for (int index = 0; index < properties.Length; index++)
                    if ((material == Owner.Source || properties[index] != colorId)
                        && !Equal(values[index], Read(material, properties[index], types[index])))
                        throw new NotSupportedException("Native-authored camera copy/source changed beyond its declared _Color override.");
            }
        }
        internal void Retain()
        {
            Validate();
            users = checked(users + 1);
        }
        internal void Release()
        {
            if (users <= 0) throw new InvalidOperationException("Native-authored camera copy use was released twice.");
            users--;
        }
        /// <summary>Removes the association after all uses and deferred native submission/probe destruction have drained.</summary>
        public void Dispose()
        {
            CheckThread();
            if (disposed) return;
            if (users != 0)
                throw new InvalidOperationException("Native-authored camera copy still has live registrations or deferred native objects; finish runtime cleanup first.");
            remove(); disposed = true;
        }
        private void CheckThread()
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != ownerThread) throw new InvalidOperationException("Use native Material associations on their creating Unity thread.");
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
                default: throw new NotSupportedException("Native-authored camera copy has an unsupported native property type.");
            }
        }
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Integer; }
        private static bool Same(float first, float second) => new Word { Float = first }.Integer == new Word { Float = second }.Integer;
        private static bool Equal(Value first, Value second) => first.Texture == second.Texture && first.Integer == second.Integer
            && Same(first.X, second.X) && Same(first.Y, second.Y) && Same(first.Z, second.Z) && Same(first.W, second.W);
    }

}
