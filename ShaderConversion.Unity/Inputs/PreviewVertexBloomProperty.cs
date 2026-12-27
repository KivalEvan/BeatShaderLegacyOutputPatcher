using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewVertexBloomPropertyReceipt VertexBloomProperty;
        internal Shader VertexBloomPropertySourceShader, VertexBloomPropertyShader;
        private Func<long, UnityEngine.Object> vertexBloomPropertyGetter;
        private PreviewStoredNativeMaterialOwner vertexBloomPropertyOwner;
        private PreviewMaterialColorCopy vertexBloomPropertyColorCopy;

        /// <summary>Whether this exact selected contract can use a property-only Vertex bloom derivative.</summary>
        /// <remarks>Metadata eligibility only. Native declaration, stored owner, renderer and current borrowed RT proof remain required.</remarks>
        public bool HasVertexBloomPropertySource => CanExposeVertexBloomProperty(this);

        internal static bool CanExposeVertexBloomProperty(PreviewMonoShaderContract contract)
            => contract != null && contract.VertexCamera != null && contract.VertexCamera.Matches(contract)
                && contract.NativeDepthProperty == null
                && contract.NativeScheduling == null && contract.NativeVariantSelection == null
                && contract.SubshaderIdentity == null && contract.ConsumerSubshaderOwnership == null && contract.ParticleRole == null
                && contract.Capture == null && contract.PrimaryPassCount == 1 && contract.PassIndex == 0
                && contract.Textures.Count(input => input.Name == BloomTextureName) == 1
                && contract.Textures.Any(input => input.Name == BloomTextureName && input.Dimension == 2)
                && contract.StoredMaterialOwners != null && contract.StoredMaterialOwners.Length != 0;

        internal static T WithVertexBloomPropertyTree<T>(byte[] bytes, ShaderConversionReport report, PreviewMonoShaderContract contract,
            Func<AssetsTools.NET.AssetTypeValueField, AssetsTools.NET.Extra.AssetsFileInstance, AssetsTools.NET.Extra.AssetsManager, T> read)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(CanExposeVertexBloomProperty(contract) && ReferenceEquals(contract.Report, report),
                    "Bloom exposure requires its exact selected source proof before reading stored owners.");
                ReadVertexCameraStoredInputs(contract, tree, assets, manager);
                return read(tree, assets, manager);
            }, original2021Player: true, structuralPlayerFeatures: true);

        internal PreviewMonoShaderContract WithVertexBloomProperty(PreviewVertexBloomPropertyReceipt receipt,
            byte[] originalConvertedArtifact, Material source, Shader derived, long materialPathId,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
        {
            if (receipt == null || originalConvertedArtifact == null || !source || !source.shader || !derived || getter == null)
                throw new ArgumentNullException();
            receipt.ValidateSource(originalConvertedArtifact, this);
            colorCopy?.Validate();
            var original = colorCopy?.Original ?? source;
            if (derived == source.shader || derived.name != receipt.NativeShaderName
                || !receipt.SourceMaterialSha256.ContainsKey(materialPathId)
                || getter(materialPathId) != original || getter(receipt.ShaderPathId) != source.shader
                || getter(receipt.DerivedShaderPathId) != derived || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Vertex bloom exposure requires its exact original Material, source Shader and private Shader graph getters.");
            ValidateVertexBloomDeclaration(source.shader, derived);
            var copy = WithNativeMaterialOwners(source.shader, getter);
            if (colorCopy != null) copy = copy.WithNativeMaterialColorCopy(colorCopy);
            copy.VertexBloomProperty = receipt;
            copy.VertexBloomPropertySourceShader = source.shader; copy.VertexBloomPropertyShader = derived;
            copy.vertexBloomPropertyGetter = getter; copy.vertexBloomPropertyColorCopy = colorCopy;
            copy.vertexBloomPropertyOwner = new PreviewStoredNativeMaterialOwner(original, source.shader, getter,
                new PreviewStoredNativeMaterialFields(materialPathId, Array.Empty<string>()));
            if (!copy.NativeMaterialOwner(source).HasValue)
                throw new InvalidDataException("Vertex bloom exposure lost its exact stored/native source Material owner.");
            return copy;
        }

        private static void ValidateVertexBloomDeclaration(Shader source, Shader derived)
        {
            int count = source.GetPropertyCount();
            if (derived.GetPropertyCount() != count + 1)
                throw new NotSupportedException("Vertex bloom exposure requires exactly one added native Shader property.");
            for (int index = 0; index < count; index++)
            {
                if (source.GetPropertyName(index) == "_BloomPrePassTexture"
                    || source.GetPropertyName(index) != derived.GetPropertyName(index)
                    || source.GetPropertyFlags(index) != derived.GetPropertyFlags(index)
                    || !PreviewNativeShaderPropertyMetadata.Read(source, index).EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(derived, index)))
                    throw new NotSupportedException("Vertex bloom exposure changed an authored native property or replaced an authored bloom input.");
            }
            if (derived.GetPropertyName(count) != "_BloomPrePassTexture"
                || derived.GetPropertyType(count) != ShaderPropertyType.Texture
                || derived.GetPropertyTextureDimension(count) != TextureDimension.Tex2D
                || derived.GetPropertyFlags(count) != ShaderPropertyFlags.HideInInspector
                || derived.GetPropertyTextureDefaultName(count) != "")
                throw new NotSupportedException("Vertex bloom exposure lacks its exact hidden Texture2D declaration.");
        }

        internal void ValidateVertexBloomPropertyOwner(Material material, Material copy = null)
        {
            if (VertexBloomProperty == null) return;
            vertexBloomPropertyOwner.Validate(); vertexBloomPropertyColorCopy?.Validate();
            var original = vertexBloomPropertyColorCopy?.Original ?? material;
            if (!material || material.shader != VertexBloomPropertySourceShader || !VertexBloomPropertyShader
                || !VertexBloomPropertySourceShader || VertexBloomPropertyShader == VertexBloomPropertySourceShader
                || VertexBloomPropertyShader.name != VertexBloomProperty.NativeShaderName
                || original != vertexBloomPropertyOwner.Original
                || vertexBloomPropertyGetter(VertexBloomProperty.ShaderPathId) != VertexBloomPropertySourceShader
                || vertexBloomPropertyGetter(VertexBloomProperty.DerivedShaderPathId) != VertexBloomPropertyShader
                || !CanExposeVertexBloomProperty(this) || !NativeMaterialOwner(material).HasValue
                || copy && copy.shader != VertexBloomPropertyShader)
                throw new NotSupportedException("Vertex bloom exposure lost its exact source Material/Shader, private Shader or owning graph getter; unregister the preview.");
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Whether this single selected pass has the exact source proof for explicit bloom exposure.</summary>
        public bool HasVertexBloomPropertySource => Contracts.Length == 1 && PreviewMonoShaderContract.CanExposeVertexBloomProperty(Contracts[0]);

        /// <summary>Explicitly associates one qualified Vertex bloom contract with an added property-only Shader.</summary>
        /// <param name="receipt">Exact report/pass, original-object and private-property lineage.</param>
        /// <param name="originalConvertedArtifact">Unchanged converted report archive, retained independently of the derivative.</param>
        /// <param name="nativeShader">Added Shader resolved by the exact owning member/PathID getter.</param>
        /// <param name="storedMaterialId">Local original Material PathID.</param>
        /// <param name="getStoredOwner">Borrowed owning member getter; keep it, its archive and native objects alive through deferred release.</param>
        /// <param name="colorCopy">Optional independently validated _Color-only copy witness.</param>
        /// <returns>A distinct pass set. Source objects, selection, renderer and provider contracts remain unchanged.</returns>
        /// <exception cref="NotSupportedException">The selected set or native property is not the exact supported profile.</exception>
        /// <exception cref="InvalidDataException">Receipt, source objects or owning getters disagree.</exception>
        /// <remarks>Call on Unity's creating thread outside rendering. This opt-in supplies no texture or default input.
        /// The controlled copy cannot draw until its existing current-camera RT setter and exact readback succeed.
        /// Registration/caller release retains the normal deferred owner lifetime. Other private derivatives are unsupported.</remarks>
        public PreviewMaterialPassSet WithVertexBloomProperty(PreviewVertexBloomPropertyReceipt receipt,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (Contracts.Length != 1 || Contracts[0].VertexBloomProperty != null)
                throw new NotSupportedException("Bloom exposure requires one unassociated qualified Vertex camera pass.");
            return new PreviewMaterialPassSet(Source, new[] { Contracts[0].WithVertexBloomProperty(receipt, originalConvertedArtifact,
                Source, nativeShader, storedMaterialId, getStoredOwner, colorCopy) });
        }
    }
    internal sealed partial class PreviewMonoBindings
    {
        private string[] vertexBloomPassStateNames;

        private void PreserveVertexBloomPassState(bool refresh)
        {
            if (contract.VertexBloomProperty == null) return;
            if (vertexBloomPassStateNames == null)
                vertexBloomPassStateNames = contract.NativePassLayouts.SelectMany(subshader => subshader)
                    .SelectMany(pass => new[] { pass.Name, pass.LightMode }).Distinct(StringComparer.Ordinal).ToArray();
            foreach (string name in vertexBloomPassStateNames)
            {
                if (refresh) Copy.SetShaderPassEnabled(name, source.GetShaderPassEnabled(name));
                else if (Copy.GetShaderPassEnabled(name) != source.GetShaderPassEnabled(name))
                    throw new NotSupportedException("The private bloom Material changed an authored pass-enabled state.");
            }
            if (refresh) Copy.renderQueue = source.rawRenderQueue;
            else
            {
                if (Copy.rawRenderQueue != source.rawRenderQueue)
                    throw new NotSupportedException("The private bloom Material changed the authored render queue.");
                var expected = new HashSet<string>(source.shaderKeywords, StringComparer.Ordinal);
                expected.UnionWith(new[] { SupportContract.Keyword, "STEREO_INSTANCING_ON" }.Concat(contract.RequiredViewerKeywords));
                if (!expected.SetEquals(Copy.shaderKeywords))
                    throw new NotSupportedException("The private bloom Material changed original local keyword state beyond the required compatibility selectors.");
            }
        }
    }

}
