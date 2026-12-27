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
        internal PreviewSharedViewport0Receipt SharedViewport0;
        internal Shader SharedViewport0SourceShader, SharedViewport0Shader;
        private Func<long, UnityEngine.Object> sharedViewport0Getter;
        private PreviewStoredNativeMaterialOwner[] sharedViewport0Owners;
        private PreviewMaterialColorCopy[] sharedViewport0ColorCopies;

        internal static bool CanUseSharedViewport0(PreviewMonoShaderContract contract)
        {
            if (contract == null || !contract.HasNonInstancedViewer || contract.PrimaryPassCount != 1 || contract.PassIndex != 0
                || contract.OriginalSpsView || contract.Original2021DiagnosticView
                || contract.CurrentCameraViewport0Diagnostic || contract.TriangleGeometryStage || contract.Tessellation != null
                || contract.Capture != null || contract.NativeScheduling != null || contract.NativeVariantSelection != null
                || contract.SubshaderIdentity != null || contract.ConsumerSubshaderOwnership != null || contract.ParticleRole != null
                || contract.NativeDepthProperty != null || contract.VertexBloomProperty != null || contract.NamedGlobalTextureProperty != null
                || contract.RequiresNativeGlobalArrayProvider) return false;
            var requirements = contract.Report.RuntimeRequirements;
            for (int index = 0; index < requirements.Count; index++)
                if (requirements[index].OriginalSpiSource?.StaticFirstEye != null) return true;
            return false;
        }

        internal static T WithSharedViewport0Tree<T>(byte[] bytes, ShaderConversionReport report, PreviewMonoShaderContract contract,
            Func<AssetsTools.NET.AssetTypeValueField, AssetsTools.NET.Extra.AssetsFileInstance, AssetsTools.NET.Extra.AssetsManager, T> read)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(ReferenceEquals(contract.Report, report) && CanUseSharedViewport0(contract), "Shared viewport0 requires its unchanged selected source contract.");
                var owners = assets.file.GetAssetsOfType(AssetsTools.NET.Extra.AssetClassID.Material)
                    .Where(info => { var material = manager.GetBaseField(assets, info); var shader = Get(material, "m_Shader");
                        return Number(shader, "m_FileID") == 0 && Convert.ToInt64(Get(shader, "m_PathID").AsObject) == report.ShaderPathId; })
                    .Select(info => info.PathId).ToArray();
                Require(owners.Length != 0, "Shared viewport0 requires exact local stored Material owners.");
                contract.StoredMaterialOwners = owners;
                return read(tree, assets, manager);
            });

        /// <summary>Associates an authenticated private shared-viewport0 Shader with its exact unchanged source and owning member getter.</summary>
        /// <param name="receipt">Immutable source/report, selected cohort and private object lineage.</param>
        /// <param name="originalConvertedArtifact">Unchanged converted report archive; keep it independent of preview derivatives.</param>
        /// <param name="sourceShader">Original native Shader resolved by the same owning getter.</param>
        /// <param name="derivedShader">Added native Shader resolved only by receipt member/PathID.</param>
        /// <param name="getStoredOwner">Borrowed exact member getter, retained with the native content through deferred release.</param>
        /// <param name="colorCopies">Optional independently checked _Color-only copies of those exact stored owners.</param>
        /// <returns>A distinct controlled contract. General native admission and original source requirements remain unchanged.</returns>
        /// <exception cref="ArgumentNullException">A required input is unavailable.</exception>
        /// <exception cref="InvalidDataException">The report, archive, getter or native object identity disagrees.</exception>
        /// <exception cref="NotSupportedException">The contract is outside the supported source or renderer profile.</exception>
        /// <remarks>Call on Unity's creating thread outside rendering. Only the adapter-owned Material uses this Shader.
        /// Rendering additionally requires a direct static DrawMesh and an unchanged current-frame two-eye array camera,
        /// complete full viewports, layers0/1, target geometry and uploaded eye projections. A sole unexposed reflection Cube
        /// without HDR/box inputs uses the current default scene Cubemap or a sole weight1 Baked/Custom probe texture for an exact owner without saved overrides;
        /// renderer probe selection, resource lifetime and effective property blocks are checked for each draw.
        /// No external array producer or original-lighting parity is supplied.</remarks>
        public PreviewMonoShaderContract WithSharedViewport0(PreviewSharedViewport0Receipt receipt, byte[] originalConvertedArtifact,
            Shader sourceShader, Shader derivedShader, Func<long, UnityEngine.Object> getStoredOwner,
            IEnumerable<PreviewMaterialColorCopy> colorCopies = null)
        {
            if (receipt == null || originalConvertedArtifact == null || !sourceShader || !derivedShader || getStoredOwner == null)
                throw new ArgumentNullException();
            if (SharedViewport0 != null) throw new NotSupportedException("Shared viewport0 is already associated.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            receipt.ValidateSource(originalConvertedArtifact, copy);
            if (sourceShader == derivedShader || derivedShader.name != receipt.NativeShaderName
                || getStoredOwner(receipt.ShaderPathId) != sourceShader || getStoredOwner(receipt.DerivedShaderPathId) != derivedShader)
                throw new InvalidDataException("Shared viewport0 requires the exact owning source and private Shader getters.");
            int originalProperties = sourceShader.GetPropertyCount();
            int addedProperties = receipt.ReflectionCubePropertySha256 == null ? 0 : 1;
            if (derivedShader.GetPropertyCount() != originalProperties + addedProperties)
                throw new NotSupportedException("Shared viewport0 changes properties outside its authenticated private Cube addition.");
            for (int index = 0; index < sourceShader.GetPropertyCount(); index++)
                if (sourceShader.GetPropertyName(index) != derivedShader.GetPropertyName(index)
                    || sourceShader.GetPropertyFlags(index) != derivedShader.GetPropertyFlags(index)
                    || !PreviewNativeShaderPropertyMetadata.Read(sourceShader, index).EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(derivedShader, index)))
                    throw new NotSupportedException("Shared viewport0 changes an authored native Shader property.");
            if (addedProperties != 0 && (Enumerable.Range(0, originalProperties).Any(index => sourceShader.GetPropertyName(index) == PreviewCurrentSceneReflectionProfile.CubeName)
                || derivedShader.GetPropertyName(originalProperties) != PreviewCurrentSceneReflectionProfile.CubeName
                || derivedShader.GetPropertyType(originalProperties) != ShaderPropertyType.Texture
                || derivedShader.GetPropertyTextureDimension(originalProperties) != TextureDimension.Cube
                || derivedShader.GetPropertyFlags(originalProperties) != ShaderPropertyFlags.HideInInspector
                || derivedShader.GetPropertyTextureDefaultName(originalProperties) != ""
                || derivedShader.GetPropertyAttributes(originalProperties).Length != 0))
                throw new NotSupportedException("Shared viewport0 lacks its exact hidden Cube declaration.");
            copy = copy.CopyNativeMaterialOwnerIdentities(sourceShader, getStoredOwner);
            var colors = (colorCopies ?? Enumerable.Empty<PreviewMaterialColorCopy>()).ToArray();
            foreach (var color in colors) copy = copy.WithNativeMaterialColorCopy(color);
            copy.SharedViewport0 = receipt; copy.SharedViewport0SourceShader = sourceShader; copy.SharedViewport0Shader = derivedShader;
            copy.sharedViewport0Getter = getStoredOwner; copy.sharedViewport0ColorCopies = colors;
            copy.sharedViewport0Owners = receipt.SourceMaterialSha256.Keys.Select(id => new PreviewStoredNativeMaterialOwner(
                getStoredOwner(id) as Material, sourceShader, getStoredOwner, new PreviewStoredNativeMaterialFields(id, Array.Empty<string>()))).ToArray();
            copy.ReadCurrentSceneReflectionInputs(originalConvertedArtifact);
            return copy;
        }

        internal void ValidateSharedViewport0Owner(Material material, Material copy = null)
        {
            if (SharedViewport0 == null) return;
            foreach (var owner in sharedViewport0Owners) owner.Validate();
            foreach (var color in sharedViewport0ColorCopies) color.Validate();
            if (!CanUseSharedViewport0(this) || !material || material.shader != SharedViewport0SourceShader
                || !SharedViewport0SourceShader || !SharedViewport0Shader || SharedViewport0SourceShader == SharedViewport0Shader
                || SharedViewport0Shader.name != SharedViewport0.NativeShaderName || !NativeMaterialOwner(material).HasValue
                || sharedViewport0Getter(SharedViewport0.ShaderPathId) != SharedViewport0SourceShader
                || sharedViewport0Getter(SharedViewport0.DerivedShaderPathId) != SharedViewport0Shader
                || copy && copy.shader != SharedViewport0Shader)
                throw new NotSupportedException("Shared viewport0 lost its exact native source/private Shader or stored Material owner; unregister the preview.");
        }
    }

    internal interface ISharedViewport0Targets
    {
        void ValidateUpload(UnityEngine.Rendering.Universal.UniversalCameraData camera);
        IReadOnlyDictionary<string, object> Diagnostics();
    }

    internal sealed partial class PreviewMonoBindings
    {
        internal PreviewXrNativeArrayCameraState SharedViewport0Camera;
        internal ISharedViewport0Targets SharedViewport0Targets;
        private PreviewSourcePass[][] sharedViewport0PassLayouts;
        private string[] sharedViewport0PassNames;
        private HashSet<string> sharedViewport0ExpectedKeywords;

        private void PreserveSharedViewport0State(bool refresh)
        {
            if (contract.SharedViewport0 == null) return;
            var layouts = contract.NativePassLayouts;
            if (sharedViewport0PassNames == null || !ReferenceEquals(sharedViewport0PassLayouts, layouts))
            {
                sharedViewport0PassNames = layouts.SelectMany(sub => sub).SelectMany(pass => new[] { pass.Name, pass.LightMode })
                    .Distinct(StringComparer.Ordinal).ToArray();
                sharedViewport0PassLayouts = layouts;
            }
            foreach (string name in sharedViewport0PassNames)
            {
                if (refresh) Copy.SetShaderPassEnabled(name, source.GetShaderPassEnabled(name));
                else if (Copy.GetShaderPassEnabled(name) != source.GetShaderPassEnabled(name)) throw new NotSupportedException("Shared viewport0 changed an authored pass state.");
            }
            if (refresh) Copy.renderQueue = source.rawRenderQueue;
            else
            {
                if (Copy.rawRenderQueue != source.rawRenderQueue) throw new NotSupportedException("Shared viewport0 changed the authored render queue.");
                var expected = sharedViewport0ExpectedKeywords ??= new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    foreach (string keyword in source.shaderKeywords) expected.Add(keyword);
                    expected.Add(SupportContract.Keyword); expected.Add("STEREO_INSTANCING_ON");
                    foreach (string keyword in contract.RequiredViewerKeywords) expected.Add(keyword);
                    if (!expected.SetEquals(Copy.shaderKeywords)) throw new NotSupportedException("Shared viewport0 changed the complete original/compatibility selector state.");
                }
                finally { expected.Clear(); }
            }
        }
    }
}
