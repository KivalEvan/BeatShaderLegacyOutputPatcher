using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // The consumer owns a single-slot renderer and its Animator for the full
    // binding lifetime. Only the declared transform vectors cross to the helper.
    internal sealed class RetainedTextureAnimation
    {
        internal readonly MeshRenderer Renderer;
        private readonly int[] transforms, protectedInputs, banks;
        private readonly MaterialPropertyBlock scratch = new MaterialPropertyBlock();
        private readonly MaterialPropertyBlock output = new MaterialPropertyBlock();
        private readonly List<Vector4> vector = new List<Vector4>(1);

        internal static RetainedTextureAnimation Prepare(MeshRenderer renderer, RetainedStockMaterialUse use,
            IReadOnlyList<string> names)
        {
            if (!renderer || names.Count == 0 || !use.Source || use.Source.enableInstancing
                || use.Shader == null || use.Source != renderer.sharedMaterial) return null;
            var contract = use.CaptureSelection?.Contracts[0];
            if (contract == null && use.Shader.PreparedShader.Role != RetainedStockCameraShaderRole.OrdinaryCamera) return null;
            var shader = use.Source.shader;
            // Material vector overrides cannot feed a CPU-uploaded bank. Permit
            // only the selected native material field, or no read in this variant.
            var inputs = new HashSet<int>();
            var banks = new HashSet<int>();
            var transforms = new int[names.Count];
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                inputs.Add(shader.GetPropertyNameId(i));
                if (shader.GetPropertyType(i) == ShaderPropertyType.Texture)
                    inputs.Add(Shader.PropertyToID(shader.GetPropertyName(i) + "_ST"));
            }
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                if (string.IsNullOrEmpty(name) || name.Length <= 3 || !name.EndsWith("_ST", StringComparison.Ordinal)
                    || shader.FindPropertyIndex(name) >= 0) return null;
                int index = shader.FindPropertyIndex(name.Substring(0, name.Length - 3));
                if (index >= 0 && (shader.GetPropertyType(index) != ShaderPropertyType.Texture ||
                    (shader.GetPropertyFlags(index) & ShaderPropertyFlags.NoScaleOffset) != 0)) return null;
                transforms[i] = Shader.PropertyToID(name);
                if (Array.IndexOf(transforms, transforms[i], 0, i) >= 0) return null;
                if (contract != null)
                {
                    foreach (string state in contract.StateProperties) if (state == name) return null;
                    foreach (var buffer in contract.Buffers)
                        foreach (var field in buffer.Fields)
                            if (field.Name == name && (index < 0 || buffer.Name != "$Globals" || field.Type != 0
                                || field.Components != 4 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0
                                || !contract.RetainsNativeMaterialBuffer(buffer.Name))) return null;
                }
            }
            if (contract != null)
            {
                var consumed = PreviewParticlePropertyBlockGuard.InputNames.Read(contract);
                foreach (string property in consumed.Properties) inputs.Add(Shader.PropertyToID(property));
                foreach (string bank in consumed.ConstantBuffers) banks.Add(Shader.PropertyToID(bank));
            }
            else
            {
                foreach (var bank in use.Shader.PreparedShader.CameraBufferPlans)
                {
                    banks.Add(Shader.PropertyToID(bank.BindingName));
                    banks.Add(Shader.PropertyToID(bank.SourceBufferName));
                }
                foreach (string input in use.Shader.PreparedShader.CameraGlobalWriteNames)
                {
                    int id = Shader.PropertyToID(input);
                    if (Array.IndexOf(transforms, id) >= 0) return null;
                    inputs.Add(id);
                }
            }
            foreach (int id in transforms) inputs.Remove(id);
            return new RetainedTextureAnimation(renderer, transforms, inputs, banks);
        }

        private RetainedTextureAnimation(MeshRenderer renderer, int[] transforms,
            HashSet<int> inputs, HashSet<int> buffers)
        {
            Renderer = renderer; this.transforms = transforms;
            protectedInputs = new int[inputs.Count]; inputs.CopyTo(protectedInputs);
            banks = new int[buffers.Count]; buffers.CopyTo(banks);
        }

        internal void Sample()
        {
            if (!Renderer) throw new NotSupportedException("The texture animation lost its renderer.");
            output.Clear();
            if (!Renderer.HasPropertyBlock()) return;
            Renderer.GetPropertyBlock(scratch, 0);
            if (!scratch.isEmpty) throw new NotSupportedException("An animated renderer acquired a per-slot override.");
            Renderer.GetPropertyBlock(scratch);
            if (scratch.isEmpty) return;
            foreach (int key in protectedInputs)
                if (scratch.HasProperty(key) || scratch.HasConstantBuffer(key) || scratch.HasBuffer(key))
                    throw new NotSupportedException("Another shader input changed on the animated renderer.");
            foreach (int key in banks)
                if (scratch.HasConstantBuffer(key)) throw new NotSupportedException("An animated renderer replaced a constant buffer.");
            foreach (int id in transforms)
            {
                if (!scratch.HasProperty(id)) continue;
                if (!scratch.HasVector(id) || scratch.HasFloat(id) || scratch.HasInteger(id) || scratch.HasMatrix(id)
                    || scratch.HasTexture(id) || scratch.HasBuffer(id) || scratch.HasConstantBuffer(id))
                    throw new NotSupportedException("The animated texture transform is not one vector.");
                vector.Clear(); scratch.GetVectorArray(id, vector);
                if (vector.Count != 1) throw new NotSupportedException("An animated texture transform cannot be an array.");
                Vector4 value = vector[0];
                for (int i = 0; i < 4; i++)
                    if (float.IsNaN(value[i]) || float.IsInfinity(value[i]))
                        throw new NotSupportedException("Nonfinite animated texture transform.");
                output.SetVector(id, value);
            }
            if (output.isEmpty) throw new NotSupportedException("No owned texture transform was found in the renderer block.");
        }

        internal void Publish(MeshRenderer helper) => helper.SetPropertyBlock(output.isEmpty ? null : output);
    }
}
