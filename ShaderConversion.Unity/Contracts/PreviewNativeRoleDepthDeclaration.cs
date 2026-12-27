using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewNativeRoleDepthDeclaration
    {
        internal readonly ShaderConversionReport Report;
        internal readonly PreviewMonoShaderContract Contract;
        internal readonly string ShaderSha256, PropertySha256;
        internal readonly IReadOnlyDictionary<long, string> Materials;

        private PreviewNativeRoleDepthDeclaration(ShaderConversionReport report, PreviewMonoShaderContract contract,
            string shader, string property, IReadOnlyDictionary<long, string> materials)
        { Report = report; Contract = contract; ShaderSha256 = shader; PropertySha256 = property; Materials = materials; }

        internal static PreviewNativeRoleDepthDeclaration Read(byte[] source, ShaderConversionReport report,
            AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager)
        {
            if (!PreviewMonoShaderContract.TryReadCurrentSpiMonoDepthTrailSource(source, report, out var contract)) return null;
            // The complete family proves every cohort. This depth-consuming witness
            // qualifies the shared declaration, never the Material's effective selector.
            var array = PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(PreviewMonoShaderContract.Get(tree,
                "m_ParsedForm"), "m_PropInfo"), "m_Props");
            array = array.TemplateField.IsArray ? array : PreviewMonoShaderContract.Get(array, "Array");
            var property = PreviewNativeSchedulingArtifact.CreateCurrentArrayDepthProperty(array, contract);
            var owners = contract.StoredMaterialOwners.ToDictionary(id => id, id =>
                PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file,
                    assets.file.GetAssetsOfType(AssetClassID.Material).Single(info => info.PathId == id))));
            return new PreviewNativeRoleDepthDeclaration(report, contract,
                PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)),
                PreviewCameraCaptureArtifact.Hash(property.WriteToByteArray(false)), owners);
        }

        internal void ValidateRole(PreviewNativeParticleRoleRequest request, AssetsFileInstance assets, AssetsManager manager)
        {
            if (!ReferenceEquals(request.Report, Report) || request.StaticMaterialSlot || request.RendererFile != Report.SerializedFile
                || request.MaterialFile != Report.SerializedFile || !Materials.ContainsKey(request.MaterialPathId))
                throw new NotSupportedException("Current-depth particle roles require their exact local Shader, Material and renderer member owners.");
            var renderer = assets.file.GetAssetsOfType(AssetClassID.ParticleSystemRenderer).SingleOrDefault(info => info.PathId == request.RendererPathId);
            if (renderer == null) throw new InvalidDataException("Current-depth role has no exact source ParticleSystemRenderer.");
            var slots = PreviewMonoShaderContract.Items(manager.GetBaseField(assets, renderer), "m_Materials");
            if (slots.Count != 2 || request.Slot < 0 || request.Slot >= slots.Count
                || PreviewMonoShaderContract.Number(slots[request.Slot], "m_FileID") != 0
                || PreviewMonoShaderContract.Get(slots[request.Slot], "m_PathID").AsLong != request.MaterialPathId)
                throw new InvalidDataException("Current-depth role lost its complete original two-slot local Material association.");
        }

        internal void ValidateSource(byte[] source, ShaderConversionReport report, PreviewNativeParticleRoleRequest request)
        {
            if (source == null || !ReferenceEquals(report, Report) || !ReferenceEquals(request.Report, Report))
                throw new InvalidDataException("Current-depth role requires its exact source report and original archive.");
            PreviewMonoShaderContract.WithNativeVariantTree(source, Report, (tree, assets, manager) =>
            {
                ValidateRole(request, assets, manager);
                if (PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) != ShaderSha256)
                    throw new InvalidDataException("Current-depth role receipt belongs to another original Shader snapshot.");
                foreach (var owner in Materials)
                {
                    var info = assets.file.GetAssetsOfType(AssetClassID.Material).Single(value => value.PathId == owner.Key);
                    if (PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, info)) != owner.Value)
                        throw new InvalidDataException("Current-depth role receipt belongs to another original Material/default snapshot.");
                }
                var current = Read(source, Report, tree, assets, manager);
                if (current == null || current.PropertySha256 != PropertySha256)
                    throw new InvalidDataException("Current-depth role lost its complete source-cohort declaration proof.");
                return true;
            });
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        private Func<long, UnityEngine.Object> nativeRoleDepthGetter;
        private PreviewStoredNativeMaterialOwner nativeRoleDepthOwner;
        private PreviewMaterialColorCopy nativeRoleDepthColorCopy;

        private PreviewMonoShaderContract WithNativeRoleDepthDeclaration(Material source, byte[] artifact,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
        {
            var proof = ParticleRole.DepthDeclaration;
            if (!source || !source.shader || getter == null) throw new ArgumentException("Current-depth role requires its exact source Material and owning graph getter.");
            if (CurrentSpiMonoDepth == null || !CurrentSpiMonoDepth.Matches(this))
                throw new InvalidDataException("Current-depth role requires its complete exact selected source feature proof.");
            proof.ValidateSource(artifact, Report, ParticleRole.Request);
            colorCopy?.Validate();
            var original = colorCopy?.Original ?? source;
            if (getter(ParticleRole.Request.MaterialPathId) != original || getter(Report.ShaderPathId) != source.shader
                || getter(ParticleRole.DerivedShaderPathId) != ParticleRoleShader || ParticleRoleShader == source.shader
                || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Current-depth role lost its exact original Material, Shader or private Shader getter.");
            ValidateNativeDepthDeclaration(source.shader, ParticleRoleShader);
            StoredMaterialOwners = proof.Materials.Keys.ToArray();
            var copy = CopyNativeMaterialOwnerIdentities(source.shader, getter);
            if (colorCopy != null) copy = copy.WithNativeMaterialColorCopy(colorCopy);
            copy.nativeRoleDepthGetter = getter; copy.nativeRoleDepthColorCopy = colorCopy;
            copy.nativeRoleDepthOwner = new PreviewStoredNativeMaterialOwner(original, source.shader, getter,
                new PreviewStoredNativeMaterialFields(ParticleRole.Request.MaterialPathId, Array.Empty<string>()));
            if (!copy.NativeMaterialOwner(source).HasValue)
                throw new InvalidDataException("Current-depth role has no exact stored/native source Material owner.");
            return copy;
        }

        internal void ValidateNativeRoleDepthOwner(Material source, Material copy)
        {
            if (ParticleRole?.DepthDeclaration == null) return;
            nativeRoleDepthOwner?.Validate(); nativeRoleDepthColorCopy?.Validate();
            if (nativeRoleDepthOwner == null || nativeRoleDepthGetter == null || !source || !ParticleRoleShader
                || CurrentSpiMonoDepth == null || !CurrentSpiMonoDepth.Matches(this)
                || source.shader != nativeRoleDepthOwner.Original.shader
                || nativeRoleDepthGetter(Report.ShaderPathId) != source.shader
                || nativeRoleDepthGetter(ParticleRole.DerivedShaderPathId) != ParticleRoleShader
                || nativeRoleDepthGetter(ParticleRole.Request.MaterialPathId) != nativeRoleDepthOwner.Original
                || (nativeRoleDepthColorCopy?.Original ?? source) != nativeRoleDepthOwner.Original
                || !NativeMaterialOwner(source).HasValue || copy && copy.shader != ParticleRoleShader)
                throw new NotSupportedException("Current-depth role lost its selected source, original Material/Shader or private Shader owner; unregister the preview.");
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Associates an exact role and its optional current-depth declaration with source bytes and owning graph getters.</summary>
        /// <remarks>Call on the Unity main thread outside rendering. Borrow the unchanged converted archive, original Material/Shader,
        /// private Shader, getter and optional checked tint witness until release. This supplies no depth resource or renderer admission.</remarks>
        public PreviewMaterialPassSet WithNativeParticleRole(PreviewNativeParticleRoleReceipt receipt, Shader shader, Renderer renderer,
            byte[] originalConvertedArtifact, Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
            => new PreviewMaterialPassSet(Source, Contracts.Select(contract => contract.WithParticleRole(receipt, shader, renderer,
                Source, originalConvertedArtifact, getStoredOwner, colorCopy)).ToArray());

        /// <summary>Associates a complete source camera contract with an exact role and optional qualified current-depth declaration.</summary>
        /// <remarks>Ownership and lifetime match <see cref="WithNativeParticleRole(PreviewNativeParticleRoleReceipt, Shader, Renderer, byte[], Func{long, UnityEngine.Object}, PreviewMaterialColorCopy)"/>.</remarks>
        public static PreviewMaterialPassSet ForNativeParticleRole(Material source, PreviewMonoShaderContract contract,
            PreviewNativeParticleRoleReceipt receipt, Shader shader, Renderer renderer, byte[] originalConvertedArtifact,
            Func<long, UnityEngine.Object> getStoredOwner, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!source || contract == null) throw new ArgumentNullException();
            return new PreviewMaterialPassSet(source, new[] { contract.WithParticleRole(receipt, shader, renderer,
                source, originalConvertedArtifact, getStoredOwner, colorCopy) });
        }
    }
}
