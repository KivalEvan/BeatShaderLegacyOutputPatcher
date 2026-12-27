using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Borrowed provenance for a caller-created retained-camera Material copy, allowing _Color initialization before registration.</summary>
    /// <remarks>Call at the actual copy factory before recoloring. Keep source/copy/bundle alive through registration and deferred cleanup.
    /// Tint is frozen while registered; changes require drain and registration again. Dispose removes only this association and never destroys either borrowed Material.</remarks>
    public sealed class RetainedCameraMaterialAssociation : IDisposable
    {
        internal readonly LoadedRetainedCameraMaterial Owner;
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
        private readonly List<Object> retired = new List<Object>();
        private int users;
        private Value usedColor;
        private readonly int colorId = Shader.PropertyToID("_Color");
        private bool disposed;
        internal RetainedCameraMaterialAssociation(LoadedRetainedCameraMaterial owner, Material copy, Action remove)
        {
            Owner = owner; Copy = copy; this.remove = remove; owner.Validate();
            var source = owner.Source; var shader = owner.OriginalShader;
            if (!copy || copy == source || copy.shader != shader) throw new ArgumentException("The caller copy has another original Shader owner.");
            keywords = shader.keywordSpace.keywords.Select(keyword => keyword.name).ToArray();
            keywordStates = keywords.Select(source.IsKeywordEnabled).ToArray();
            passes = Enumerable.Range(0, source.passCount).Select(source.GetPassName)
                .Concat(owner.Owner.Artifact.Proof.AuthoredSelection.AuthoredPasses.Select(pass =>
                    shader.FindPassTagValue(pass.SubShaderIndex, pass.PassIndex, new ShaderTagId("LightMode")).name))
                .Distinct(StringComparer.Ordinal).ToArray();
            passStates = passes.Select(source.GetShaderPassEnabled).ToArray();
            properties = Enumerable.Range(0, shader.GetPropertyCount()).Select(shader.GetPropertyNameId).ToArray();
            types = Enumerable.Range(0, properties.Length).Select(shader.GetPropertyType).ToArray();
            if (properties.Select((id, index) => new { id, type = types[index] }).GroupBy(property => property.id)
                .Any(group => group.Select(property => property.type).Distinct().Count() != 1))
                throw new NotSupportedException("Retained camera copy has conflicting native property types.");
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
            if (disposed) throw new ObjectDisposedException(nameof(RetainedCameraMaterialAssociation));
            Owner.Validate();
            int colorIndex = Array.IndexOf(properties, colorId);
            if (users != 0 && colorIndex >= 0 && !Equal(usedColor, Read(Copy, colorId, types[colorIndex])))
                throw new NotSupportedException("Retained camera tint changed during a registration; drain and re-register its new color.");
            for (int ownerIndex = 0; ownerIndex < 2; ownerIndex++)
            {
                var material = ownerIndex == 0 ? Owner.Source : Copy;
                if (!material || material.shader != Owner.OriginalShader || material.renderQueue != queue || material.enableInstancing != instancing
                    || material.doubleSidedGI != doubleSided || material.globalIlluminationFlags != gi)
                    throw new NotSupportedException("Retained camera copy changed its original Shader/render policy.");
                for (int index = 0; index < keywords.Length; index++)
                    if (material.IsKeywordEnabled(keywords[index]) != keywordStates[index])
                        throw new NotSupportedException("Retained camera copy/source changed an authored feature selector.");
                for (int index = 0; index < passes.Length; index++)
                    if (material.GetShaderPassEnabled(passes[index]) != passStates[index])
                        throw new NotSupportedException("Retained camera copy/source changed an authored pass selector.");
                for (int index = 0; index < properties.Length; index++)
                    if ((material == Owner.Source || properties[index] != colorId)
                        && !Equal(values[index], Read(material, properties[index], types[index])))
                        throw new NotSupportedException("Retained camera copy/source changed beyond its declared _Color override.");
            }
        }
        internal void Retain()
        {
            Validate();
            int index = Array.IndexOf(properties, colorId);
            if (users == 0 && index >= 0) usedColor = Read(Copy, colorId, types[index]);
            users = checked(users + 1);
        }
        internal void Release(Material submission, Material probe, Material originalProbe)
        {
            if (users <= 0) throw new InvalidOperationException("Retained camera copy use was released twice.");
            users--;
            if (submission) retired.Add(submission);
            if (probe) retired.Add(probe);
            if (originalProbe) retired.Add(originalProbe);
        }
        /// <summary>Removes the association after all uses and deferred native submission/probe destruction have drained.</summary>
        public void Dispose()
        {
            CheckThread();
            if (disposed) return;
            retired.RemoveAll(value => !value);
            if (users != 0 || retired.Count != 0)
                throw new InvalidOperationException("Retained camera copy still has live registrations or deferred native objects; finish runtime cleanup first.");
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
                default: throw new NotSupportedException("Retained camera copy has an unsupported native property type.");
            }
        }
        [StructLayout(LayoutKind.Explicit)] private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Integer; }
        private static bool Same(float first, float second) => new Word { Float = first }.Integer == new Word { Float = second }.Integer;
        private static bool Equal(Value first, Value second) => first.Texture == second.Texture && first.Integer == second.Integer
            && Same(first.X, second.X) && Same(first.Y, second.Y) && Same(first.Z, second.Z) && Same(first.W, second.W);
    }

    internal sealed class RetainedCameraMaterialUse
    {
        internal readonly LoadedRetainedCameraMaterial Owner;
        internal readonly Material Source;
        internal readonly RetainedCameraMaterialAssociation Association;
        private readonly string[] bufferNames;
        internal RetainedCameraMaterialUse(LoadedRetainedCameraMaterial owner, Material source, RetainedCameraMaterialAssociation association)
        {
            Owner = owner; Source = source; Association = association;
            bufferNames = owner.Owner.Artifact.Proof.CameraBufferPlans.SelectMany(plan => new[] { plan.BindingName, plan.SourceBufferName })
                .Concat(new[] { "$Globals", "UnityPerDraw", "UnityStereoViewBuffer", "UnityStereoEyeIndex" }).Distinct(StringComparer.Ordinal).ToArray();
        }
        internal void Validate()
        {
            Owner.Validate(); Association?.Validate();
            if (!Source || Source.shader != Owner.OriginalShader || (Association == null ? Source != Owner.Source : Source != Association.Copy))
                throw new NotSupportedException("Retained camera source/copy association changed before retirement.");
            foreach (string name in bufferNames)
                if (!Source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained camera cannot replace an authored native constant-buffer override: " + name);
        }
    }
}
