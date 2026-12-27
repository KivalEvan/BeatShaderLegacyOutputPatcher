using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNamedGlobalTexturePropertyReceipt NamedGlobalTextureProperty;
        internal Shader NamedGlobalTexturePropertySourceShader, NamedGlobalTexturePropertyShader;
        private Func<long, UnityEngine.Object> namedGlobalTexturePropertyGetter;

        internal static bool CanExposeNamedGlobalTextureProperty(PreviewMonoShaderContract value)
            => value != null && value.NamedGlobalCameraInputs != null && value.NamedGlobalCameraInputs.Matches(value)
                && value.AssociatedCameraFeatureSelection && value.PrimaryPassCount > 0
                && value.NativeDepthProperty == null && value.VertexBloomProperty == null
                && value.NativeScheduling == null && value.NativeVariantSelection == null && value.ParticleRole == null
                && value.SubshaderIdentity == null && value.ConsumerSubshaderOwnership == null
                && value.Capture == null && !value.OriginalSpsView && !value.Original2021DiagnosticView
                && !value.CurrentBloomFog && value.HasNonInstancedViewer
                && !value.Buffers.Any(buffer => buffer.DeferredOriginalInstancing);

        internal static PreviewMonoShaderContract[] ReadNamedGlobalPropertyContracts(byte[] bytes, ShaderConversionReport report)
        {
            if (!HasNamedGlobalCameraInputs(report)
                || !TryReadAssociatedCameraMaterialFeatureFamily(bytes, report, out var family))
                return Array.Empty<PreviewMonoShaderContract>();
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                Require(family.CameraPassIndices.Count == 1, "Named global property exposure requires one exact associated camera pass.");
                int cameraPass = family.CameraPassIndices[0];
                Require(cameraPass >= 0 && cameraPass < passes.Count, "Named global property camera pass is outside its exact source topology.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var cohorts = ReadMaterialFeatureCohorts(passes[cameraPass], legacy);
                var contracts = new List<PreviewMonoShaderContract>();
                foreach (var states in cohorts.States)
                {
                    var contract = ReadTree(tree, report, legacy, cameraPass, states, namedGlobalCameraInputs: true);
                    contract.NamedGlobalCameraInputs = ReadNamedGlobalCameraInputs(tree, report, contract, assets, manager);
                    contract.AssociatedCameraFeatureSelection = true;
                    RequireAssociatedCameraFieldProviders(contract, Get(tree, "m_ParsedForm"), states);
                    Require(CanExposeNamedGlobalTextureProperty(contract), "Named global property exposure lost its exact ordinary source contract.");
                    contracts.Add(contract);
                }
                Require(contracts.Count != 0, "Named global property exposure has no complete source cohort.");
                var first = contracts[0];
                var globals = first.Buffers.Single(buffer => buffer.Name == "$Globals");
                foreach (var contract in contracts)
                {
                    Require(contract.NamedGlobalCameraInputs.Textures.SequenceEqual(first.NamedGlobalCameraInputs.Textures),
                        "Named global texture ownership differs across source cohorts.");
                    var current = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
                    Require(current.Bytes == globals.Bytes && current.Fields.Length == globals.Fields.Length
                        && current.Fields.OrderBy(field => field.Name, StringComparer.Ordinal).Select(field => field.Key + ":" + field.ArraySize)
                            .SequenceEqual(globals.Fields.OrderBy(field => field.Name, StringComparer.Ordinal).Select(field => field.Key + ":" + field.ArraySize)),
                        "Named global full-bank layout differs across source cohorts.");
                }
                return contracts.ToArray();
            });
        }

        internal static T WithNamedGlobalPropertyTree<T>(byte[] bytes, ShaderConversionReport report,
            Func<AssetTypeValueField, AssetsFileInstance, AssetsManager, PreviewMonoShaderContract[], T> read)
        {
            var contracts = ReadNamedGlobalPropertyContracts(bytes, report);
            Require(contracts.Length != 0, "Named global property exposure requires its complete source family.");
            return WithMaterialTree(bytes, report, (tree, assets, manager) => read(tree, assets, manager, contracts));
        }

        internal PreviewMonoShaderContract WithNamedGlobalTextureProperty(PreviewNamedGlobalTexturePropertyReceipt receipt,
            byte[] originalConvertedArtifact, Material source, Shader derived, long materialPathId,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
        {
            if (receipt == null || originalConvertedArtifact == null || !source || !source.shader || !derived || getter == null)
                throw new ArgumentNullException();
            receipt.ValidateSource(originalConvertedArtifact, this);
            AssociatedCameraMaterialOwner?.Validate(); AssociatedCameraColorCopy?.Validate(); colorCopy?.Validate();
            var original = receipt.IsOptionalAudio ? getter(materialPathId) as Material : colorCopy?.Original ?? source;
            bool ownsSource = receipt.IsOptionalAudio
                ? CanExposeOptionalAudioTextureProperty(this) && NativeMaterialOwner(source) == materialPathId
                : AssociatedCameraMaterialOwner != null && AssociatedCameraMaterialOwner.Original == original;
            if (!ownsSource || !original || original.shader != source.shader
                || derived == source.shader || derived.name != receipt.NativeShaderName
                || !receipt.SourceMaterialSha256.ContainsKey(materialPathId)
                || getter(materialPathId) != original || getter(receipt.ShaderPathId) != source.shader
                || getter(receipt.DerivedShaderPathId) != derived || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Named global property exposure requires its exact source Material, original/private Shaders and owning graph getters.");
            ValidateNamedGlobalTextureDeclaration(source.shader, derived, receipt.TextureNames);
            if (receipt.IsOptionalAudio)
                foreach (long ownerId in receipt.SourceMaterialSha256.Keys)
                {
                    var owner = getter(ownerId) as Material;
                    if (!owner || owner.shader != source.shader || NativeMaterialOwner(owner) != ownerId)
                        throw new InvalidDataException("Optional AudioLink property requires every certified stored/native Material owner from the exact member getter.");
                }
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            if (!receipt.IsOptionalAudio) copy.NamedGlobalCameraInputs = new PreviewNamedGlobalCameraInputs(copy, NamedGlobalCameraInputs.Textures);
            copy.NamedGlobalTextureProperty = receipt;
            copy.NamedGlobalTexturePropertySourceShader = source.shader; copy.NamedGlobalTexturePropertyShader = derived;
            copy.namedGlobalTexturePropertyGetter = getter;
            return copy;
        }

        internal static void ValidateNamedGlobalTextureDeclaration(Shader source, Shader derived, IReadOnlyList<string> names,
            string extraHiddenFloat = null)
        {
            int count = source.GetPropertyCount();
            int afterTextures = count + names.Count;
            if (derived.GetPropertyCount() != afterTextures + (extraHiddenFloat == null ? 0 : 1))
                throw new NotSupportedException("Named global exposure requires exactly its proved added native texture properties.");
            for (int index = 0; index < count; index++)
                if (names.Contains(source.GetPropertyName(index))
                    || source.GetPropertyName(index) != derived.GetPropertyName(index)
                    || source.GetPropertyFlags(index) != derived.GetPropertyFlags(index)
                    || !PreviewNativeShaderPropertyMetadata.Read(source, index).EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(derived, index)))
                    throw new NotSupportedException("Named global exposure changed an authored native property.");
            for (int index = 0; index < names.Count; index++)
                if (derived.GetPropertyName(count + index) != names[index]
                    || derived.GetPropertyType(count + index) != ShaderPropertyType.Texture
                    || derived.GetPropertyTextureDimension(count + index) != TextureDimension.Tex2D
                    || derived.GetPropertyFlags(count + index) != ShaderPropertyFlags.HideInInspector
                    || derived.GetPropertyTextureDefaultName(count + index) != "")
                    throw new NotSupportedException("Named global exposure lacks its exact hidden Texture2D declaration.");
            if (extraHiddenFloat != null && (source.FindPropertyIndex(extraHiddenFloat) >= 0
                || derived.GetPropertyName(afterTextures) != extraHiddenFloat
                || derived.GetPropertyType(afterTextures) != ShaderPropertyType.Float
                || derived.GetPropertyFlags(afterTextures) != ShaderPropertyFlags.HideInInspector))
                throw new NotSupportedException("Saved native scalar exposure lacks its exact appended hidden Float declaration.");
        }

        internal void ValidateNamedGlobalTexturePropertyOwner(Material material, Material copy = null)
        {
            if (NamedGlobalTextureProperty == null) return;
            if (NamedGlobalTextureProperty.IsOptionalAudio)
            {
                if (!material || nativeMaterialOwners == null || !nativeMaterialOwners.TryGetValue(material, out long ownerId)
                    || !NamedGlobalTextureProperty.SourceMaterialSha256.ContainsKey(ownerId)
                    || !(namedGlobalTexturePropertyGetter(ownerId) is Material original) || !original
                    || original.shader != NamedGlobalTexturePropertySourceShader)
                    throw new NotSupportedException("Optional AudioLink property lost its exact source Material owner.");
            }
            else { AssociatedCameraMaterialOwner.Validate(); AssociatedCameraColorCopy?.Validate(); }
            if (!material || material.shader != NamedGlobalTexturePropertySourceShader || !NamedGlobalTexturePropertyShader
                || !NamedGlobalTexturePropertySourceShader || NamedGlobalTexturePropertyShader == NamedGlobalTexturePropertySourceShader
                || NamedGlobalTexturePropertyShader.name != NamedGlobalTextureProperty.NativeShaderName
                || namedGlobalTexturePropertyGetter(NamedGlobalTextureProperty.ShaderPathId) != NamedGlobalTexturePropertySourceShader
                || namedGlobalTexturePropertyGetter(NamedGlobalTextureProperty.DerivedShaderPathId) != NamedGlobalTexturePropertyShader
                || !NamedGlobalTextureProperty.IsOptionalAudio && !CanExposeNamedGlobalTextureProperty(this)
                || copy && copy.shader != NamedGlobalTexturePropertyShader)
                throw new NotSupportedException("Named global exposure lost its exact original/private Shader, source Material or owning graph getter.");
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Whether the selected ordinary camera pass retains its exact typed named-global source proof.</summary>
        public bool HasNamedGlobalTexturePropertySource => Contracts.Length == 1 && PreviewMonoShaderContract.CanExposeNamedGlobalTextureProperty(Contracts[0]);

        /// <summary>Associates private texture declarations with the exact stored/native named-global Material owner.</summary>
        /// <param name="receipt">Immutable original/private Shader, program-preservation and property lineage.</param>
        /// <param name="originalConvertedArtifact">Unchanged report archive retained before private preview derivatives.</param>
        /// <param name="nativeShader">Added Shader from the exact owning member/PathID getter.</param>
        /// <param name="storedMaterialId">Exact local source Material PathID.</param>
        /// <param name="getStoredOwner">Borrowed graph getter; keep its native objects and archive alive through deferred release.</param>
        /// <param name="colorCopy">Optional independently validated _Color-only copy witness.</param>
        /// <returns>A distinct selected set; source objects, programs, selectors and current input values are unchanged.</returns>
        /// <exception cref="InvalidDataException">Source/report, stored owner or private Shader identity disagrees.</exception>
        /// <exception cref="NotSupportedException">The selected family, property metadata or input ABI is unsupported.</exception>
        /// <remarks>Call on Unity's creating thread outside rendering. No texture/default is supplied by this association.
        /// Drawing still requires exact current global texture readback and complete current-frame constant-buffer uploads.</remarks>
        public PreviewMaterialPassSet WithNamedGlobalTextureProperty(PreviewNamedGlobalTexturePropertyReceipt receipt,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!HasNamedGlobalTexturePropertySource || Contracts[0].NamedGlobalTextureProperty != null)
                throw new NotSupportedException("Named global exposure requires one unassociated qualified camera pass.");
            return new PreviewMaterialPassSet(Source, new[] { Contracts[0].WithNamedGlobalTextureProperty(receipt,
                originalConvertedArtifact, Source, nativeShader, storedMaterialId, getStoredOwner, colorCopy) });
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private string[] namedGlobalPassStateNames;
        private void PreserveNamedGlobalPassState(bool refresh)
        {
            if (contract.NamedGlobalTextureProperty == null) return;
            if (namedGlobalPassStateNames == null)
                namedGlobalPassStateNames = contract.NativePassLayouts.SelectMany(subshader => subshader)
                    .SelectMany(pass => new[] { pass.Name, pass.LightMode }).Distinct(StringComparer.Ordinal).ToArray();
            foreach (string name in namedGlobalPassStateNames)
                if (refresh) Copy.SetShaderPassEnabled(name, source.GetShaderPassEnabled(name));
                else if (Copy.GetShaderPassEnabled(name) != source.GetShaderPassEnabled(name))
                    throw new NotSupportedException("The private named-global Material changed an authored pass-enabled state.");
            if (refresh) Copy.renderQueue = source.rawRenderQueue;
            else
            {
                if (Copy.rawRenderQueue != source.rawRenderQueue)
                    throw new NotSupportedException("The private named-global Material changed the authored render queue.");
                var expected = new HashSet<string>(source.shaderKeywords, StringComparer.Ordinal);
                expected.UnionWith(new[] { SupportContract.Keyword, "STEREO_INSTANCING_ON" }.Concat(contract.RequiredViewerKeywords));
                if (!expected.SetEquals(Copy.shaderKeywords))
                    throw new NotSupportedException("The private named-global Material changed original local keyword state beyond required compatibility selectors.");
            }
        }
    }
}
