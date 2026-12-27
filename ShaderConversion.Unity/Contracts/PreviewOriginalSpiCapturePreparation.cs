using System;
using System.Linq;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal static OriginalSpiCaptureCameraAliasProof ReadOriginalSpiCaptureCamera(PreparationArchive bytes, ShaderConversionReport report)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
                OriginalSpiCaptureCameraAliasProof.Create(tree, report, assets.file.Metadata.UnityVersion, assets.file.Header.Endianness));

        // The source family and stored Material owner stay original. Only the separately
        // proved execution camera bank has another name; its complete field layout is retained.
        internal static PreviewMonoShaderContract WithOriginalSpiCaptureCameraAlias(PreviewMonoShaderContract source,
            OriginalSpiCaptureCameraAliasProof proof)
        {
            if (source == null || proof == null) throw new ArgumentNullException();
            if (!ReferenceEquals(source.Report, proof.Report) || source.Capture == null
                || source.Capture.TextureName != proof.CaptureTextureName
                || source.Capture.TextureDimension != proof.CaptureTextureDimension)
                throw new NotSupportedException("Original-SPI capture camera alias belongs to another source family.");
            var result = source.ClonePreparedNamedCapture();
            result.Buffers = source.Buffers.Select(bank =>
            {
                var plans = proof.Banks.Where(plan => plan.SourceBufferName == bank.Name).ToArray();
                if (plans.Length == 0) return bank;
                if (plans.Length != 1 || source.Buffers.Any(other => other.Name == plans[0].BindingName))
                    throw new NotSupportedException("Original-SPI capture has an ambiguous camera-bank alias.");
                var plan = plans[0];
                PreparedNamedCaptureCameraClosure.RequireBank(bank, plan, false);
                return new Buffer { Name = plan.BindingName, Bytes = bank.Bytes, CommonBytes = bank.CommonBytes,
                    Fields = bank.Fields, RequiredKeywords = bank.RequiredKeywords,
                    DeferredOriginalInstancing = bank.DeferredOriginalInstancing, MergedDeclaredExtents = bank.MergedDeclaredExtents };
            }).ToArray();
            return result;
        }
    }
}
