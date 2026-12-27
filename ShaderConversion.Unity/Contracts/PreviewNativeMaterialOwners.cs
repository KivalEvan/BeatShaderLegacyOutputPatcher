using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private IReadOnlyDictionary<Material, long> nativeMaterialOwners;
        internal PreviewMaterialColorCopy NativeMaterialColorCopy;
        internal Func<long, UnityEngine.Object> OriginalSpsNativeMaterialGetter;
        internal Material OriginalSpsNativeMaterial;
        internal Shader OriginalSpsNativeMaterialShader;
        private IReadOnlyDictionary<Material, PreviewMaterialColorCopy> legacyDepthMaterialColorCopies;
        private PreviewStoredNativeMaterialOwner nativeAuthoredMaterialOwner;
        private IReadOnlyDictionary<Material, PreviewStoredNativeMaterialOwner> optionalGlobalTextureOwners;
        private IReadOnlyDictionary<long, PreviewStoredNativeMaterialOwner> nativeTextureTexelSizeOwners;

        /// <summary>Copies an Original-2021, capture, legacy depth, optional-global-texture or declared-white texel-default contract with exact native identities for its stored local Material owners.</summary>
        /// <param name="shader">The loaded Shader already associated with this contract's exact report identity.</param>
        /// <param name="getMaterial">Exact owning-object getter bound to Report.SerializedFile; receives each stored Material PathID. Names and load order must not resolve it.</param>
        /// <returns>A separate contract retaining those borrowed Material identities. The original contract remains unchanged.</returns>
        /// <exception cref="ArgumentNullException">The Shader or getter is unavailable.</exception>
        /// <exception cref="NotSupportedException">The contract has no qualified stored Material owner profile.</exception>
        /// <exception cref="InvalidDataException">An owner does not resolve to a unique live Material with the exact Shader.</exception>
        /// <remarks>Call on Unity's main thread outside rendering. Keep the owning native content and returned Materials alive through registration release.
        /// This qualifies that Material's stored input-absence proof. Native shader defaults still require matching type, dimension and default name,
        /// and a null current Material getter at registration and refresh. It does not synthesize textures or authorize XR or original instanced execution.</remarks>
        public PreviewMonoShaderContract WithNativeMaterialOwners(Shader shader, Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader) throw new ArgumentNullException(nameof(shader));
            if (getMaterial == null) throw new ArgumentNullException(nameof(getMaterial));
            if (!Original2021DiagnosticView && Capture == null && !UsesLegacyParticleArrayDepthLayout && !RequiresOptionalNativeGlobalTextureOwners
                && !RequiresNativeTextureTexelSizeDefaultOwners)
                throw new NotSupportedException("Exact native Material owners require a qualified stored-owner input profile.");
            return CopyNativeMaterialOwnerIdentities(shader, getMaterial);
        }

        private PreviewMonoShaderContract CopyNativeMaterialOwnerIdentities(Shader shader, Func<long, UnityEngine.Object> getMaterial)
        {
            var owners = new Dictionary<Material, long>();
            var optionalOwners = new Dictionary<Material, PreviewStoredNativeMaterialOwner>();
            var texelOwners = new Dictionary<long, PreviewStoredNativeMaterialOwner>();
            foreach (long pathId in StoredMaterialOwners ?? OptionalNativeGlobalMaterialOwners ?? Array.Empty<long>())
            {
                var material = getMaterial(pathId) as Material;
                if (!material || material.shader != shader || owners.ContainsKey(material))
                    throw new InvalidDataException("A stored Material owner does not resolve to a unique native Material with the exact report Shader: " + pathId + ".");
                owners.Add(material, pathId);
                if (RequiresNativeTextureTexelSizeDefaultOwners)
                {
                    var selectedNames = System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(MaterialTextureDefaults.Values,
                        input => input.StoredNullMaterialOwnerCandidates != null
                            && System.Linq.Enumerable.Contains(input.StoredNullMaterialOwnerCandidates, pathId)), input => input.Name);
                    var names = System.Linq.Enumerable.ToArray(selectedNames);
                    if (names.Length != 0) texelOwners.Add(pathId, new PreviewStoredNativeMaterialOwner(material, shader, getMaterial,
                        new PreviewStoredNativeMaterialFields(pathId, names)));
                }
                if (RequiresOptionalNativeGlobalTextureOwners && System.Linq.Enumerable.Contains(OptionalNativeGlobalMaterialOwners, pathId))
                    optionalOwners.Add(material, new PreviewStoredNativeMaterialOwner(material, shader, getMaterial,
                        new PreviewStoredNativeMaterialFields(pathId, System.Linq.Enumerable.Select(
                            System.Linq.Enumerable.Where(Textures, input => input.OptionalNativeGlobal), input => input.Name))));
            }
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = owners;
            copy.optionalGlobalTextureOwners = optionalOwners;
            copy.nativeTextureTexelSizeOwners = texelOwners;
            return copy;
        }

        /// <summary>Associates proved legacy depth, optional-global or declared-white texel-default owners and checked _Color-only copies with the exact owning native getter.</summary>
        /// <param name="shader">Live Shader independently associated with this contract's report.</param>
        /// <param name="getMaterial">Getter bound to Report.SerializedFile and its stored local Material PathIDs.</param>
        /// <param name="colorCopies">Exact existing tint witnesses. Each original must resolve through that getter; aliases and same-Shader copies do not qualify.</param>
        /// <returns>A separate contract borrowing all original owners and the checked copies, without changing the input or draw policy.</returns>
        /// <exception cref="ArgumentNullException">A Shader, getter, sequence or witness is absent.</exception>
        /// <exception cref="NotSupportedException">The contract lacks its owner profile or a tint witness changed beyond _Color.</exception>
        /// <exception cref="InvalidDataException">An owner or copy is missing, duplicated, ambiguous or associated with another Shader.</exception>
        /// <remarks>Call on Unity's main thread outside rendering. Keep the owning content, original Materials and witnesses alive and unchanged through release.
        /// Each checked copy is revalidated when its exact Material owner is queried, including before input refresh. No native resource or global provider is supplied.</remarks>
        public PreviewMonoShaderContract WithNativeMaterialOwners(Shader shader, Func<long, UnityEngine.Object> getMaterial,
            IEnumerable<PreviewMaterialColorCopy> colorCopies)
        {
            if (colorCopies == null) throw new ArgumentNullException(nameof(colorCopies));
            if (!UsesLegacyParticleArrayDepthLayout && !RequiresOptionalNativeGlobalTextureOwners && !RequiresNativeTextureTexelSizeDefaultOwners)
                throw new NotSupportedException("Multiple checked Material copies require a qualified stored-owner input profile.");
            var copy = WithNativeMaterialOwners(shader, getMaterial);
            var owners = new Dictionary<Material, long>();
            foreach (var owner in copy.nativeMaterialOwners) owners.Add(owner.Key, owner.Value);
            var witnesses = new Dictionary<Material, PreviewMaterialColorCopy>();
            foreach (var colorCopy in colorCopies)
            {
                if (colorCopy == null) throw new ArgumentNullException(nameof(colorCopies));
                colorCopy.Validate();
                if (!owners.TryGetValue(colorCopy.Original, out var owner) || witnesses.ContainsKey(colorCopy.Original)
                    || owners.ContainsKey(colorCopy.Material))
                    throw new InvalidDataException("Legacy depth color copy has no unique exact stored/native original Material owner.");
                owners.Add(colorCopy.Material, owner); witnesses.Add(colorCopy.Material, colorCopy);
            }
            copy.nativeMaterialOwners = owners;
            copy.legacyDepthMaterialColorCopies = witnesses;
            return copy;
        }

        internal PreviewMonoShaderContract WithNativeGlobalArrayOwner(Shader shader, long pathId, Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader || getMaterial == null) throw new ArgumentNullException();
            if (!RequiresNativeGlobalArrayProvider || StoredMaterialOwners == null || !System.Linq.Enumerable.Contains(StoredMaterialOwners, pathId))
                throw new InvalidDataException("The selected native external-array owner is absent from the exact stored report member.");
            var material = getMaterial(pathId) as Material;
            if (!material || material.shader != shader)
                throw new InvalidDataException("The selected stored external-array Material does not resolve with the exact report Shader.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [material] = pathId };
            return copy;
        }

        internal PreviewMonoShaderContract WithOriginal2021FeatureOwner(Shader shader, long pathId, Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader || getMaterial == null) throw new ArgumentNullException();
            if (!Original2021DiagnosticView || StoredMaterialOwners == null || !System.Linq.Enumerable.Contains(StoredMaterialOwners, pathId))
                throw new InvalidDataException("The selected Original-2021 Material owner is absent from the exact stored report member; external owners need their own source proof.");
            var material = getMaterial(pathId) as Material;
            if (!material || material.shader != shader)
                throw new InvalidDataException("The selected stored Original-2021 Material does not resolve with the exact report Shader.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [material] = pathId };
            if (VertexCamera != null) copy.VertexCameraOwner = new Preview2021VertexCameraOwner(material, shader, pathId, getMaterial);
            return copy;
        }

        internal PreviewMonoShaderContract WithNativeMaterialColorCopy(PreviewMaterialColorCopy colorCopy)
        {
            if (colorCopy == null) throw new ArgumentNullException(nameof(colorCopy));
            colorCopy.Validate();
            if (nativeMaterialOwners == null || !nativeMaterialOwners.TryGetValue(colorCopy.Original, out var owner))
                throw new InvalidDataException("Runtime color copy has no exact stored local original Material owner.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            var owners = new Dictionary<Material, long>();
            foreach (var ownerPair in nativeMaterialOwners) owners.Add(ownerPair.Key, ownerPair.Value);
            owners.Add(colorCopy.Material, owner);
            copy.nativeMaterialOwners = owners;
            copy.NativeMaterialColorCopy = colorCopy;
            return copy;
        }

        private long SelectNativeAuthoredMaterialOwner(Func<long, bool> matches)
        {
            long? selected = null;
            foreach (long pathId in StoredMaterialOwners)
            {
                if (!matches(pathId)) continue;
                if (selected.HasValue) throw new InvalidDataException("Authored native groups have ambiguous selected stored/native Material ownership.");
                selected = pathId;
            }
            if (!selected.HasValue) throw new InvalidDataException("Authored native groups have no exact selected stored/native Material owner.");
            return selected.Value;
        }

        internal PreviewMonoShaderContract WithNativeAuthoredMaterialGroupOwner(Shader shader, Material original,
            Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader || !original || getMaterial == null) throw new ArgumentNullException();
            if (NativeAuthoredMaterialOwnerFamily == null || !NativeAuthoredMaterialOwnerFamily.OwnsNativeAuthoredMaterialContract(this))
                throw new NotSupportedException("Authored native Material ownership requires its exact qualified immutable static family.");
            long pathId = SelectNativeAuthoredMaterialOwner(id => getMaterial(id) == original);
            var names = new List<string>();
            foreach (var buffer in Buffers)
                if (RetainsNativeMaterialBuffer(buffer.Name))
                    foreach (var field in buffer.Fields) names.Add(field.Name);
            var owner = new PreviewStoredNativeMaterialOwner(original, shader, getMaterial,
                new PreviewStoredNativeMaterialFields(pathId, names));
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = pathId };
            copy.nativeAuthoredMaterialOwner = owner;
            return copy;
        }

        internal PreviewMonoShaderContract WithOriginalSpsNativeGlobalsOwner(Shader shader, long pathId, Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader || getMaterial == null) throw new ArgumentNullException();
            if (NativeMaterialGlobals != NativeMaterialGroup.OriginalSpsGlobals || StoredMaterialOwners == null
                || !System.Linq.Enumerable.Contains(StoredMaterialOwners, pathId))
                throw new InvalidDataException("The selected original-SPS Material owner is absent from the exact stored report member.");
            var material = getMaterial(pathId) as Material;
            if (!material || material.shader != shader)
                throw new InvalidDataException("The selected stored original-SPS Material does not resolve with the exact report Shader.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [material] = pathId };
            // The optional particle camera-body capability needs the actual owning getter,
            // not just this already verified PathID. Static callers retain their existing checks.
            copy.OriginalSpsNativeMaterialGetter = getMaterial;
            copy.OriginalSpsNativeMaterial = material;
            copy.OriginalSpsNativeMaterialShader = shader;
            return copy;
        }

        internal PreviewStoredNativeMaterialOwner NativeTextureTexelSizeDefaultOwner(Material source, TextureInput input)
        {
            var pathId = NativeMaterialOwner(source);
            if (!RequiresNativeTextureTexelSizeDefaultOwners || !pathId.HasValue
                || input.StoredNullMaterialOwnerCandidates == null
                || !System.Linq.Enumerable.Contains(input.StoredNullMaterialOwnerCandidates, pathId.Value)
                || nativeTextureTexelSizeOwners == null || !nativeTextureTexelSizeOwners.TryGetValue(pathId.Value, out var owner))
                throw new NotSupportedException("Generated texel-size default has no exact stored/native null Material owner: " + input.Name + ".");
            owner.Validate();
            return owner;
        }

        internal long? NativeMaterialOwner(Material source)
        {
            if (!source || nativeMaterialOwners == null || !nativeMaterialOwners.TryGetValue(source, out var pathId)) return null;
            XrNativeArrayMaterialOwner?.Validate();
            StoredNativeMaterialOwner?.Validate();
            GraphNativeMaterialOwner?.Validate();
            NativeLineMaterialOwner?.Validate();
            ValidateInheritedNativeLineOwner(source);
            if (NativeLineMaterialOwner != null) NativeMaterialColorCopy?.Validate();
            nativeAuthoredMaterialOwner?.Validate();
            originalSpiNativeMaterialOwner?.Validate();
            if (optionalGlobalTextureOwners != null)
                foreach (var owner in optionalGlobalTextureOwners.Values) owner.Validate();
            if (legacyDepthMaterialColorCopies != null && legacyDepthMaterialColorCopies.TryGetValue(source, out var colorCopy)) colorCopy.Validate();
            return pathId;
        }
    }
}
