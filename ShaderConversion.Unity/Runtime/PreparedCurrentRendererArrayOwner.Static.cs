using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreparedCurrentRendererArrayOwner
    {
        private readonly CurrentForwardPropertyBlocks[] staticBlockInputs;
        private bool staticCameraSuppressed = true;

        internal static bool SupportsOpaquePublication(PreviewMaterialPassSet family)
            => family.Contracts.Length == 1
                && family.Contracts[0].CurrentUrpForward is PreviewCurrentUrpForwardProfile profile
                && profile.UsesUnshadowedCurrentInputs && profile.MonoCameraRole == null && !profile.UsesTransparentStock
                && (!family.Source.enableInstancing || profile.MatchesStaticSourceInstancing(family.Contracts[0]));

        internal void PrepareStaticCamera(bool expose)
        {
            if (expose && Renderer && Renderer.enabled && Renderer.gameObject.activeInHierarchy) ValidateStaticBeforeCull();
            staticCameraSuppressed = !expose;
            MaintainSuppression(false);
        }

        internal void ValidateStaticBeforeCull()
        {
            if (!staticFilter || staticFilter.sharedMesh != Mesh || !Mesh || Mesh.subMeshCount != published.Length
                || Renderer.renderingLayerMask != publishedLayers)
                throw new NotSupportedException("The current static renderer lost its original mesh or rendering layer.");
            Renderer.GetSharedMaterials(scratch);
            if (scratch.Count != published.Length)
                throw new NotSupportedException("The current static renderer changed its complete material array.");
            bool hasPropertyBlock = Renderer.HasPropertyBlock();
            for (int slot = 0; slot < published.Length; ++slot)
            {
                var material = published[slot];
                if (!material || scratch[slot] != material || material.shader != Slots[slot].Family.Contracts[0].CurrentUrpForward.PrivateShader)
                    throw new NotSupportedException("The current static renderer changed its private material slot " + slot + ".");
                if (hasPropertyBlock) staticBlockInputs[slot].Validate(Renderer, slot);
            }
        }

        private sealed class CurrentForwardPropertyBlocks
        {
            private readonly (int Id, string Name, ShaderPropertyType? Type)[] properties;
            private readonly (int Id, string Name)[] banks;
            private MaterialPropertyBlock block;
            private readonly List<Vector4> vectors = new List<Vector4>(1);
            private readonly List<float> scalars = new List<float>(1);

            internal CurrentForwardPropertyBlocks(PreviewMonoShaderContract contract, Material source)
            {
                var inputs = PreviewParticlePropertyBlockGuard.InputNames.Read(contract);
                var fields = contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields;
                var shader = source.shader;
                var types = new Dictionary<string, ShaderPropertyType>(StringComparer.Ordinal);
                for (int i = 0; i < shader.GetPropertyCount(); i++) types.Add(shader.GetPropertyName(i), shader.GetPropertyType(i));
                properties = inputs.Properties.Select(name =>
                {
                    ShaderPropertyType? allowed = null;
                    if (types.TryGetValue(name, out var type) && !inputs.StateProperties.Contains(name)
                        && !contract.Textures.Any(texture => texture.Name == name))
                    {
                        int components = type == ShaderPropertyType.Float || type == ShaderPropertyType.Range ? 1
                            : type == ShaderPropertyType.Color || type == ShaderPropertyType.Vector ? 4 : 0;
                        if (components != 0 && fields.Any(field => field.Name == name)
                            && contract.Buffers.Where(buffer => buffer.Name != "$Globals").All(buffer => buffer.Fields.All(field => field.Name != name))
                            && fields.Where(field => field.Name == name).All(field => field.Type == 0 && field.Components == components
                                && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0)) allowed = type;
                    }
                    return (Shader.PropertyToID(name), name, allowed);
                }).ToArray();
                banks = inputs.ConstantBuffers.Select(name => (Shader.PropertyToID(name), name)).ToArray();
            }

            internal void Validate(Renderer renderer, int slot)
            {
                block ??= new MaterialPropertyBlock();
                try
                {
                    renderer.GetPropertyBlock(block, slot);
                    // An empty slot readback may still suppress the whole block. Validate the possible
                    // whole-renderer inputs and let the original renderer select the effective block.
                    if (block.isEmpty) renderer.GetPropertyBlock(block);
                    foreach (var (id, name) in banks)
                        if (block.HasConstantBuffer(id)) throw Rejected(name);
                    foreach (var (id, name, type) in properties)
                        if ((block.HasProperty(id) || block.HasBuffer(id) || block.HasConstantBuffer(id)) && !Supports(id, type))
                            throw Rejected(name);
                }
                finally { block.Clear(); }
            }

            private bool Supports(int id, ShaderPropertyType? type)
            {
                if (type == null || block.HasBuffer(id) || block.HasConstantBuffer(id) || block.HasTexture(id)
                    || block.HasInteger(id) || block.HasMatrix(id)) return false;
                if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range)
                {
                    if (!block.HasFloat(id) || block.HasVector(id)) return false;
                    scalars.Clear(); block.GetFloatArray(id, scalars);
                    return scalars.Count == 1 && Finite(scalars[0]);
                }
                if (block.HasFloat(id) || (type == ShaderPropertyType.Color ? !block.HasColor(id) : !block.HasVector(id))) return false;
                vectors.Clear(); block.GetVectorArray(id, vectors);
                if (vectors.Count != 1) return false;
                var value = vectors[0];
                return Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w);
            }

            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
            private static NotSupportedException Rejected(string name)
                => new NotSupportedException("The original current renderer overrides an unsupported input: " + name + ".");
        }
    }
}
