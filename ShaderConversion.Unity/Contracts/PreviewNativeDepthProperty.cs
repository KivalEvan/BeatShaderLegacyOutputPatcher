using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNativeDepthPropertyReceipt NativeDepthProperty;
        internal Shader NativeDepthPropertySourceShader, NativeDepthPropertyShader;
        private Func<long, UnityEngine.Object> nativeDepthPropertyGetter;
        private PreviewStoredNativeMaterialOwner nativeDepthPropertyOwner;
        private PreviewMaterialColorCopy nativeDepthPropertyColorCopy;

        /// <summary>True only for an existing source-proved native particle array-depth declaration profile.</summary>
        /// <remarks>Metadata eligibility only; no texture, native Material ownership, renderer admission or scheduling change is supplied.</remarks>
        public bool HasNativeCurrentArrayDepthPropertySource => CanExposeNativeCurrentArrayDepth(this);

        // This qualifies a declaration only. Existing diagnostic native trail and
        // camera-pass registrations still prove renderer, slot, geometry and depth ownership.
        internal static bool CanExposeNativeCurrentArrayDepth(PreviewMonoShaderContract contract)
            => contract != null && contract.UsesLegacyParticleArrayDepthLayout
                && contract.LegacyParticleArrayDepthUnexposed && contract.NativeScheduling == null
                && contract.NativeVariantSelection == null && contract.SubshaderIdentity == null && contract.Capture == null
                && contract.PrimaryPassCount == 1 && contract.PassIndex == 0
                && (contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                        && PreviewNativeParticleProfiles.TrailOnly(contract)
                    || PreviewNativeParticleProfiles.CameraPass(contract))
                && contract.Textures.Count(input => input.UsesCurrentCameraArrayDepth) == 1
                && contract.Textures.Any(input => input.UsesCurrentCameraArrayDepth && input.Name == "_CameraDepthTexture" && input.Dimension == 5)
                && contract.StoredMaterialOwners != null && contract.StoredMaterialOwners.Length != 0;

        internal PreviewMonoShaderContract WithNativeDepthProperty(PreviewNativeDepthPropertyReceipt receipt,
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
                throw new InvalidDataException("Current depth exposure requires its exact original Material, source Shader and private Shader graph getters.");
            ValidateNativeDepthDeclaration(source.shader, derived);
            var copy = WithNativeMaterialOwners(source.shader, getter);
            if (colorCopy != null) copy = copy.WithNativeMaterialColorCopy(colorCopy);
            copy.NativeDepthProperty = receipt;
            copy.NativeDepthPropertySourceShader = source.shader; copy.NativeDepthPropertyShader = derived;
            copy.nativeDepthPropertyGetter = getter; copy.nativeDepthPropertyColorCopy = colorCopy;
            copy.nativeDepthPropertyOwner = new PreviewStoredNativeMaterialOwner(original, source.shader, getter,
                new PreviewStoredNativeMaterialFields(materialPathId, Array.Empty<string>()));
            if (!copy.NativeMaterialOwner(source).HasValue)
                throw new InvalidDataException("Current depth exposure lost its exact stored/native source Material owner.");
            return copy;
        }

        private static void ValidateNativeDepthDeclaration(Shader source, Shader derived)
        {
            int count = source.GetPropertyCount();
            if (derived.GetPropertyCount() != count + 1)
                throw new NotSupportedException("Current depth exposure requires exactly one added native Shader property.");
            for (int index = 0; index < count; index++)
            {
                if (source.GetPropertyName(index) == "_CameraDepthTexture"
                    || source.GetPropertyName(index) != derived.GetPropertyName(index)
                    || source.GetPropertyFlags(index) != derived.GetPropertyFlags(index)
                    || !PreviewNativeShaderPropertyMetadata.Read(source, index).EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(derived, index)))
                    throw new NotSupportedException("Current depth exposure changed an authored native property or replaced an authored depth input.");
            }
            if (derived.GetPropertyName(count) != "_CameraDepthTexture"
                || derived.GetPropertyType(count) != ShaderPropertyType.Texture
                || derived.GetPropertyTextureDimension(count) != TextureDimension.Tex2DArray
                || derived.GetPropertyFlags(count) != ShaderPropertyFlags.HideInInspector)
                throw new NotSupportedException("Current depth exposure lacks its exact hidden Texture2DArray declaration.");
        }

        internal void ValidateNativeDepthPropertyOwner(Material material, Material copy = null)
        {
            if (NativeDepthProperty == null) return;
            nativeDepthPropertyOwner.Validate(); nativeDepthPropertyColorCopy?.Validate();
            var original = nativeDepthPropertyColorCopy?.Original ?? material;
            if (!material || material.shader != NativeDepthPropertySourceShader || !NativeDepthPropertyShader
                || !NativeDepthPropertySourceShader || NativeDepthPropertyShader == NativeDepthPropertySourceShader
                || NativeDepthPropertyShader.name != NativeDepthProperty.NativeShaderName
                || original != nativeDepthPropertyOwner.Original
                || nativeDepthPropertyGetter(NativeDepthProperty.ShaderPathId) != NativeDepthPropertySourceShader
                || nativeDepthPropertyGetter(NativeDepthProperty.DerivedShaderPathId) != NativeDepthPropertyShader
                || !NativeMaterialOwner(material).HasValue || copy && copy.shader != NativeDepthPropertyShader)
                throw new NotSupportedException("Current depth exposure lost its exact source Material/Shader, private Shader or owning graph getter; unregister the preview.");
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        internal PreviewMaterialPassSet NativeCurrentArrayDepthDefault { get; private set; }

        /// <summary>Checks whether the existing Billboard selection can retain a separate source-default particle depth contract.</summary>
        /// <param name="contract">Exact unselected Shader-default contract for the same report and source pass.</param>
        /// <returns>True only for a single source-proved current-array-depth default and an existing Billboard scheduling selection.</returns>
        /// <remarks>Metadata eligibility only; the declaration receipt, source Material and native route ownership remain required.</remarks>
        public bool CanRetainNativeCurrentArrayDepthDefault(PreviewMonoShaderContract contract)
            => HasNativeBillboardBodyTrailProfile && contract != null && contract.MaterialPassSelection == null
                && contract.HasNativeCurrentArrayDepthPropertySource
                && ReferenceEquals(Contracts[0].Report, contract.Report)
                && Contracts[0].PassIndex == contract.PassIndex && Contracts[0].PrimaryPassCount == contract.PrimaryPassCount;

        /// <summary>Retains this Billboard scheduling set while associating its separate no-trails body camera default.</summary>
        /// <param name="cameraDefault">Receipt-bound depth-property pass set for this exact original Material and Shader default.</param>
        /// <returns>A set retaining the same selected contracts and a separate default selected only for a no-trails body0 use.</returns>
        /// <remarks>Keep both receipts, Shaders, Material and owning getters alive until registration release. This changes no
        /// selectors, inputs or native geometry. Registration validates the default against the exact registered Shader contract;
        /// the existing body camera route and its current-frame depth guards still apply.</remarks>
        /// <exception cref="ArgumentNullException">The default set is absent.</exception>
        /// <exception cref="NotSupportedException">Material, report, source pass, scheduling or private declaration ownership differs.</exception>
        public PreviewMaterialPassSet WithNativeCurrentArrayDepthDefault(PreviewMaterialPassSet cameraDefault)
        {
            if (cameraDefault == null) throw new ArgumentNullException(nameof(cameraDefault));
            if (!Source || Source != cameraDefault.Source || NativeCurrentArrayDepthDefault != null
                || cameraDefault.NativeCurrentArrayDepthDefault != null || cameraDefault.Contracts.Length != 1
                || !CanRetainNativeCurrentArrayDepthDefault(cameraDefault.Contracts[0])
                || cameraDefault.Contracts[0].NativeDepthProperty == null
                || Contracts[0].NativeSchedulingSourceShader != cameraDefault.Contracts[0].NativeDepthPropertySourceShader)
                throw new NotSupportedException("A native particle camera default requires its exact original Material, source report/pass and separate depth-property receipt while retaining Billboard scheduling.");
            cameraDefault.Contracts[0].ValidateNativeDepthPropertyOwner(Source);
            return new PreviewMaterialPassSet(Source, Contracts) { NativeCurrentArrayDepthDefault = cameraDefault };
        }

        /// <summary>True when this set retains one source-qualified native particle array-depth contract.</summary>
        /// <remarks>Metadata eligibility only; original native ownership, rendering route and current depth delivery remain required.</remarks>
        public bool HasNativeCurrentArrayDepthPropertySource => Contracts.Length == 1 && Contracts[0].HasNativeCurrentArrayDepthPropertySource;

        internal bool CanCoexistWithNativeDepthPropertyDefault(PreviewMonoShaderContract contract)
            => Contracts.Length == 1 && Contracts[0].NativeDepthProperty != null
                && Contracts[0].MaterialPassSelection == null && contract != null && contract.MaterialPassSelection == null
                && contract.NativeDepthProperty == null && contract.NativeScheduling == null && contract.NativeVariantSelection == null
                && contract.SubshaderIdentity == null && contract.Capture == null
                && ReferenceEquals(Contracts[0].Report, contract.Report)
                && Contracts[0].PassIndex == contract.PassIndex && Contracts[0].PrimaryPassCount == contract.PrimaryPassCount
                && ReferenceEquals(Contracts[0].Buffers, contract.Buffers) && ReferenceEquals(Contracts[0].Textures, contract.Textures)
                && ReferenceEquals(Contracts[0].Channels, contract.Channels);

        /// <summary>Associates one existing native particle input contract with a private hidden current-depth declaration.</summary>
        /// <param name="source">Borrowed original Material, or an independently checked _Color-only copy.</param>
        /// <param name="contract">Exact original input contract. Renderer, input and selector policies are retained.</param>
        /// <param name="receipt">Source/report-bound property-only Shader lineage.</param>
        /// <param name="originalConvertedArtifact">Unchanged converted report archive used to check complete Shader and Material hashes.</param>
        /// <param name="nativeShader">Added Shader resolved through the receipt's exact owning member getter.</param>
        /// <param name="storedMaterialId">Exact local original Material PathID.</param>
        /// <param name="getStoredOwner">Getter bound to the receipt's member. Retain it and all borrowed objects until registration release.</param>
        /// <param name="colorCopy">Optional retained, validated tint-copy witness.</param>
        /// <returns>A separate exact-Material pass set; authored pass scheduling and input providers are unchanged.</returns>
        /// <exception cref="ArgumentNullException">A required artifact, contract, native object or getter is absent.</exception>
        /// <exception cref="InvalidDataException">The receipt, source objects or input proof disagree.</exception>
        /// <exception cref="NotSupportedException">The actual native property declaration differs or source ownership changes.</exception>
        /// <remarks>Call on Unity's main thread outside rendering. This supplies no depth texture or production admission;
        /// the existing explicit diagnostic native particle route must still supply current-camera, current-frame array depth.</remarks>
        public static PreviewMaterialPassSet ForNativeDepthProperty(Material source, PreviewMonoShaderContract contract,
            PreviewNativeDepthPropertyReceipt receipt, byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (contract == null) throw new ArgumentNullException(nameof(contract));
            return new PreviewMaterialPassSet(source, new[] { contract.WithNativeDepthProperty(receipt, originalConvertedArtifact,
                source, nativeShader, storedMaterialId, getStoredOwner, colorCopy) });
        }

        /// <summary>Retains a selected single camera contract while adding its exact private current-depth property association.</summary>
        /// <param name="receipt">Exact source/report and unchanged camera-pass lineage.</param>
        /// <param name="originalConvertedArtifact">Unchanged converted report archive.</param>
        /// <param name="nativeShader">Borrowed private Shader from its exact owning member/PathID getter.</param>
        /// <param name="storedMaterialId">Local original Material PathID.</param>
        /// <param name="getStoredOwner">Owning member getter, retained through registration release.</param>
        /// <param name="colorCopy">Optional separately validated tint-copy witness.</param>
        /// <returns>A distinct pass set preserving source, selectors, pass order and input policy.</returns>
        /// <exception cref="NotSupportedException">The set is not a single qualified native particle camera contract.</exception>
        public PreviewMaterialPassSet WithNativeDepthProperty(PreviewNativeDepthPropertyReceipt receipt,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (Contracts.Length != 1) throw new NotSupportedException("Current-depth exposure retains exactly one qualified native particle camera pass.");
            return ForNativeDepthProperty(Source, Contracts[0], receipt, originalConvertedArtifact, nativeShader, storedMaterialId, getStoredOwner, colorCopy);
        }
    }
}
