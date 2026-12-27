using System;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMaterialPassFamily
    {
        /// <summary>Tries the compiled no-shadow-demand certificate on an exact ordinary native selection.</summary>
        /// <param name="source">Borrowed original Material or the exact checked color copy.</param>
        /// <param name="receipt">Complete source/class receipt whose stages already match the effective selectors exactly.</param>
        /// <param name="originalArtifact">Unchanged converted source archive for this report.</param>
        /// <param name="storedOwnerPathId">Exact stored local Material identity.</param>
        /// <param name="getStoredMaterial">Owning getter for the original Material and source Shader; keep its lease alive through release.</param>
        /// <param name="selected">Ordinary selected contracts with a compiled input and native owner certificate, or null.</param>
        /// <param name="colorCopy">Optional existing checked color-copy witness.</param>
        /// <returns>True for the existing None-trail input profile. Source Shader, selectors, passes and properties are unchanged.</returns>
        /// <remarks>This supplies no input and grants no draw admission. Registration still requires castsOff, unchanged source flags,
        /// complete native slots, streams and normal consumed property-block validation. Owner and selector checks continue through submission.</remarks>
        /// <exception cref="ArgumentNullException">A required receipt, artifact or owning getter is absent.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, receipt, selectors or native owner identity disagree.</exception>
        /// <exception cref="NotSupportedException">The existing family rejects the source or its selected inputs.</exception>
        public bool TryResolveNativeTrailNoShadowDemand(Material source, PreviewNativeVariantSelectionReceipt receipt,
            byte[] originalArtifact, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial,
            out PreviewMaterialPassSet selected, PreviewMaterialColorCopy colorCopy = null)
        {
            selected = null;
            if (receipt == null || originalArtifact == null || getStoredMaterial == null) throw new ArgumentNullException();
            if (receipt.IsCapture || receipt.MaterialGroup != PreviewMonoShaderContract.NativeMaterialGroup.None
                || !receipt.SinglePassNativeInputs || !MatchesNativeVariantPolicy(receipt)) return false;
            receipt.ValidateSource(artifact.Bytes, Report); receipt.ValidateSource(originalArtifact, Report);
            if (!HasExactNativeCameraVariantSelection(source, receipt)) return false;
            var ordinary = Resolve(source, getStoredMaterial, colorCopy, storedOwnerPathId);
            bool prepared = PreviewMonoShaderContract.WithNativeVariantTree(originalArtifact, Report, (tree, assets, manager) =>
            {
                PreviewMonoShaderContract.ReadNativeTrailNoShadowDemand(tree, assets, receipt, ordinary.Contracts);
                return ordinary.Contracts.All(contract => contract.NativeTrailNoShadow != null);
            });
            if (!prepared) return false;
            var original = colorCopy?.Original ?? source;
            if (!original || colorCopy != null && colorCopy.Material != source
                || !receipt.StoredLocalMaterialIds.Contains(storedOwnerPathId)
                || getStoredMaterial(storedOwnerPathId) != original || getStoredMaterial(receipt.ShaderPathId) != original.shader)
                throw new System.IO.InvalidDataException("Ordinary no-shadow trail selection lost its exact native Material/Shader owner.");
            foreach (var contract in ordinary.Contracts)
                contract.NativeTrailNoShadow = contract.NativeTrailNoShadow.WithOrdinaryOwner(contract,
                    original, storedOwnerPathId, getStoredMaterial, colorCopy);
            selected = ordinary;
            return true;
        }
    }
}
