using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private enum ForwardValue { Float, Vector, Color, Texture, GeneratedVector, Unexposed }
        private (int Id, ForwardValue Kind)[] forwardValues;

        // Only the private, single-pass projection has a complete selected read set.
        // A published slot can itself be the live author and must keep its own refresh rules.
        private void PrepareForwardValues()
        {
            var role = contract.CurrentUrpForward;
            if (!role.SharedService || !role.UsesUnshadowedCurrentInputs || role.UsesCurrentBloomFog
                || role.UsesTransparentStock || role.MonoCameraRole != null || contract.PublishedCurrentRendererSlot != null
                || !Copy || Copy.shader != role.PrivateShader || Copy.passCount != 1) return;

            var values = new List<(int, ForwardValue)>();
            bool Add(string name, bool generated = false)
            {
                int index = shader.FindPropertyIndex(name);
                int target = role.PrivateShader.FindPropertyIndex(name);
                ForwardValue value;
                if (index < 0 && target < 0)
                    value = generated ? ForwardValue.GeneratedVector : ForwardValue.Unexposed;
                else
                {
                    if (index < 0 || target < 0 || shader.GetPropertyType(index) != role.PrivateShader.GetPropertyType(target)) return false;
                    switch (shader.GetPropertyType(index))
                    {
                        case ShaderPropertyType.Float:
                        case ShaderPropertyType.Range: value = ForwardValue.Float; break;
                        case ShaderPropertyType.Vector: value = ForwardValue.Vector; break;
                        case ShaderPropertyType.Color: value = ForwardValue.Color; break;
                        case ShaderPropertyType.Texture: value = ForwardValue.Texture; break;
                        default: return false;
                    }
                }
                values.Add((Shader.PropertyToID(name), value));
                return true;
            }
            foreach (var bank in contract.Buffers)
                if (bank.Name == "$Globals")
                    foreach (var field in bank.Fields)
                        if (!Add(field.Name, field.Components == 4)) return;
            foreach (var texture in contract.Textures)
                if (!Add(texture.Name)) return;
            foreach (string name in contract.StateProperties)
                if (!Add(name)) return;
            forwardValues = values.ToArray();
        }

        // ComputeCRC misses assignments to uniforms outside ShaderLab Properties.
        // Preserve Unity's complete copy on any difference or unexposed override.
        private bool ForwardValuesUnchanged()
        {
            if (forwardValues == null || RequiresStructuralValidation || source.renderQueue != Copy.renderQueue
                || source.doubleSidedGI != Copy.doubleSidedGI || source.globalIlluminationFlags != Copy.globalIlluminationFlags)
                return false;
            foreach (var input in forwardValues)
            {
                int id = input.Id;
                switch (input.Kind)
                {
                    case ForwardValue.Float:
                        if (new Int32Word { Word = source.GetFloat(id) }.Integer != new Int32Word { Word = Copy.GetFloat(id) }.Integer) return false;
                        break;
                    case ForwardValue.Color:
                        if (!SameWords(source.GetColor(id), Copy.GetColor(id))) return false;
                        break;
                    case ForwardValue.GeneratedVector:
                        bool present = source.HasVector(id);
                        if (present != Copy.HasVector(id)) return false;
                        if (!present) break;
                        goto case ForwardValue.Vector;
                    case ForwardValue.Vector:
                        if (!SameWords(source.GetVector(id), Copy.GetVector(id))) return false;
                        break;
                    case ForwardValue.Texture:
                        var texture = source.GetTexture(id);
                        if (texture is RenderTexture || !ReferenceEquals(texture, Copy.GetTexture(id))
                            || !SameWords(source.GetTextureScale(id), Copy.GetTextureScale(id))
                            || !SameWords(source.GetTextureOffset(id), Copy.GetTextureOffset(id))) return false;
                        break;
                    case ForwardValue.Unexposed:
                        if (HasOverride(source, id) || HasOverride(Copy, id)) return false;
                        break;
                    default: return false;
                }
            }
            return true;
        }

        private static bool HasOverride(Material material, int id)
            => material.HasFloat(id) || material.HasVector(id) || material.HasTexture(id) || material.HasInteger(id);
    }
}
