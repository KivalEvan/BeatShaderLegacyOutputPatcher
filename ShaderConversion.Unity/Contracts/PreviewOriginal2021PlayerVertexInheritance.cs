using System;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private static PreviewNativeVertexInputProof ReadOriginal2021PlayerVertexInputProof(AssetTypeValueField tree,
            AssetsFileInstance assets, PreviewMonoShaderContract contract, CancellationToken token)
        {
            if (!(contract.NativeCameraExecutionArtifact is Original2021PlayerCameraArtifact artifact)
                || !artifact.OwnsExecutionContract(contract))
                throw new NotSupportedException("Player vertex inheritance requires its exact qualified native camera family.");
            artifact.ValidateSource(tree, contract.Report);
            var states = PreviewNativeVertexInputProof.FeatureStates(contract);
            if (states == null) throw new NotSupportedException("Player vertex inheritance requires the resolved native Material selector state.");
            int sourcePass = artifact.SourcePassIndex(contract.PassIndex);
            var selected = artifact.SourceFamily.ReadSelectedVertexSources(sourcePass, states);
            var links = NativeVertexInputAbi.ProveOriginal2021Player(selected, sourcePass, contract.PassIndex, token, out var channels);
            if (!channels.SequenceEqual(contract.Channels.OrderBy(channel => channel)))
                throw new InvalidDataException("Player vertex certificate does not cover the complete selected native channel union.");
            return new PreviewNativeVertexInputProof(contract, links, assets.file.Metadata.UnityVersion,
                NativeVertexInputAbi.Hash(tree.WriteToByteArray(false)));
        }
    }
}
