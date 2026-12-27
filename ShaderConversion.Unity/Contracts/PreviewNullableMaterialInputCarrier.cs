using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Unity
{
    // Select an existing complete input binding. Never merge layouts, synthesize
    // missing groups or refresh several pass bindings onto the same Material.
    internal static class PreviewNullableMaterialInputCarrier
    {
        internal static int Select(PreviewMonoShaderContract[] contracts)
        {
            if (contracts == null || contracts.Length == 0 || contracts.Length > PreviewNativeStockTagHandoff.MaximumCameraPasses)
                throw new NotSupportedException("Nullable inputs require a bounded complete camera-pass selection.");
            for (int index = 0; index < contracts.Length; index++)
                if (contracts.All(required => Contains(contracts[index], required))) return index;
            throw new NotSupportedException("Nullable camera passes have no existing binding covering all selected inputs.");
        }

        private static bool Contains(PreviewMonoShaderContract carrier, PreviewMonoShaderContract required)
        {
            if (carrier == null || required == null || !ReferenceEquals(carrier.Report, required.Report)
                || carrier.NativeMaterialGlobals != required.NativeMaterialGlobals
                || carrier.NativeRendererPropertyBlocks != required.NativeRendererPropertyBlocks
                || carrier.OriginalSpsView != required.OriginalSpsView
                || carrier.Capture != null || required.Capture != null
                || !required.Channels.All(carrier.Channels.Contains)
                || !required.StateProperties.All(carrier.StateProperties.Contains)
                || !new HashSet<string>(carrier.RequiredViewerKeywords, StringComparer.Ordinal).SetEquals(required.RequiredViewerKeywords)) return false;
            foreach (var bank in required.Buffers)
            {
                var available = carrier.Buffers.SingleOrDefault(value => value.Name == bank.Name);
                if (available == null || available.Bytes < bank.Bytes
                    || available.CommonBytes != bank.CommonBytes
                    || available.DeferredOriginalInstancing != bank.DeferredOriginalInstancing
                    || available.MergedDeclaredExtents != bank.MergedDeclaredExtents
                    || carrier.RetainsNativeMaterialBuffer(bank.Name) != required.RetainsNativeMaterialBuffer(bank.Name)
                    || !available.RequiredKeywords.SetEquals(bank.RequiredKeywords)
                    || !bank.Fields.All(field => available.Fields.Any(candidate => SameField(candidate, field)))) return false;
            }
            return required.Textures.All(input => carrier.Textures.Any(candidate => SameTexture(candidate, input)));
        }

        private static bool SameField(PreviewMonoShaderContract.Field first, PreviewMonoShaderContract.Field second)
            => first.Name == second.Name && first.Offset == second.Offset && first.Components == second.Components
                && first.Rows == second.Rows && first.Count == second.Count && first.Type == second.Type && first.ArraySize == second.ArraySize
                && first.UnconsumedVarying == second.UnconsumedVarying && first.UnreadByProgram == second.UnreadByProgram
                && first.RequiresUnreadProof == second.RequiresUnreadProof;

        private static bool SameTexture(PreviewMonoShaderContract.TextureInput first, PreviewMonoShaderContract.TextureInput second)
            => first.Name == second.Name && first.Dimension == second.Dimension && first.SerializedPropertyType == second.SerializedPropertyType
                && first.SerializedDefaultDimension == second.SerializedDefaultDimension && first.SerializedDefaultName == second.SerializedDefaultName
                && first.OptionalNativeGlobal == second.OptionalNativeGlobal && first.RequiredKeywords.SetEquals(second.RequiredKeywords)
                && SameOwners(first.StoredNullMaterialOwners, second.StoredNullMaterialOwners)
                && SameOwners(first.StoredNullMaterialOwnerCandidates, second.StoredNullMaterialOwnerCandidates)
                && !first.UsesCurrentCameraArrayDepth && !second.UsesCurrentCameraArrayDepth
                && first.CurrentCaptureArrayDepth == null && second.CurrentCaptureArrayDepth == null;

        private static bool SameOwners(long[] first, long[] second)
            => first == null || second == null ? first == second : first.SequenceEqual(second);
    }
}
