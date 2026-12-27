using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using ShaderConversion.Experimental.BundleIdentity;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        private IReadOnlyDictionary<ShaderConversionReport, PreviewNamedGlobalTexturePropertyReceipt> optionalAudioTextureProperties
            = new ReadOnlyDictionary<ShaderConversionReport, PreviewNamedGlobalTexturePropertyReceipt>(new Dictionary<ShaderConversionReport, PreviewNamedGlobalTexturePropertyReceipt>());
        private IReadOnlyDictionary<ShaderConversionReport, string> optionalAudioTexturePropertyFailures
            = new ReadOnlyDictionary<ShaderConversionReport, string>(new Dictionary<ShaderConversionReport, string>());
        /// <summary>Cold optional-input property projections; no Core root or runtime input is admitted by these receipts.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, PreviewNamedGlobalTexturePropertyReceipt> OptionalAudioTextureProperties => optionalAudioTextureProperties;
        /// <summary>Independent optional-property holds, without filtering original reports or other prepared roles.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, string> OptionalAudioTexturePropertyFailures => optionalAudioTexturePropertyFailures;

        private PreparedCurrentUrpForwardBundle WithOptionalAudioTextureProperties(CancellationToken cancellation)
        {
            var receipts = new Dictionary<ShaderConversionReport, PreviewNamedGlobalTexturePropertyReceipt>();
            var failures = new Dictionary<ShaderConversionReport, string>();
            var inputResults = new List<PreparedInputResolution>();
            if (Source.Graph != null)
            {
                foreach (var report in Source.NativeReports.Where(report => report.RuntimeRequirements.Any(requirement =>
                    requirement.BindingName == "_AudioTexture" && requirement.NativeTexture?.TextureDimension == 2)))
                {
                    cancellation.ThrowIfCancellationRequested();
                    const string reason = "Graph optional AudioLink properties require their separate typed added-Shader publication lineage.";
                    failures.Add(report, reason);
                    AddInputResolutions(inputResults, report, PreparedInputRole.OptionalAudioProperty, holdReason: reason);
                }
                var graphResult = (PreparedCurrentUrpForwardBundle)MemberwiseClone();
                graphResult.optionalAudioTexturePropertyFailures = new ReadOnlyDictionary<ShaderConversionReport, string>(failures);
                graphResult.CompleteInputResolutions(inputResults);
                return graphResult;
            }
            var addresses = NativeObjectAddresses.ToList(); var current = archive;
            foreach (var report in OriginalConversion.Shaders.Where(report => report.RuntimeRequirements.Any(requirement =>
                requirement.BindingName == "_AudioTexture" && requirement.NativeTexture?.TextureDimension == 2)))
            {
                cancellation.ThrowIfCancellationRequested();
                PreviewOptionalAudioTexturePropertyArtifact artifact;
                try { artifact = PreviewOptionalAudioTexturePropertyArtifact.Create(current.LegacyBytes, report); }
                catch (Exception failure) when (failure is NotSupportedException || failure is System.IO.InvalidDataException)
                {
                    failures.Add(report, failure.Message);
                    AddInputResolutions(inputResults, report, PreparedInputRole.OptionalAudioProperty, holdReason: failure.Message);
                    continue;
                }
                var receipt = artifact.Receipt;
                var wanted = new[] { new ConvertedObjectAddressIdentity(report.SerializedFile, report.ShaderPathId, ConvertedAddressObjectClass.Shader),
                    new ConvertedObjectAddressIdentity(report.SerializedFile, receipt.DerivedShaderPathId, ConvertedAddressObjectClass.Shader) }
                    .Concat(receipt.SourceMaterialSha256.Keys.Select(id => new ConvertedObjectAddressIdentity(report.SerializedFile, id, ConvertedAddressObjectClass.Material))).ToArray();
                var additions = new List<ConvertedObjectAddressIdentity>();
                foreach (var identity in wanted)
                {
                    var existing = addresses.SingleOrDefault(value => value.Identity.SerializedFile == identity.SerializedFile && value.Identity.PathId == identity.PathId);
                    if (existing == null) additions.Add(identity);
                    else if (existing.Identity.ObjectClass != identity.ObjectClass)
                        throw new System.IO.InvalidDataException("Optional AudioLink address conflicts with another original object class.");
                }
                var catalog = ConvertedObjectAddressCatalog.Create(artifact.CopyBytes(), additions.ToArray(), cancellationToken: cancellation);
                current = catalog.CopyBytes(); addresses.AddRange(catalog.Entries); receipts.Add(report, receipt);
                AddInputResolutions(inputResults, report, PreparedInputRole.OptionalAudioProperty,
                    privateShader: receipt.DerivedShaderPathId, privateShaderSha256: receipt.DerivedShaderSha256,
                    sourcePass: receipt.CameraPassIndex, materialIds: receipt.SourceMaterialSha256.Keys);
            }
            cancellation.ThrowIfCancellationRequested();
            var result = WithNativeArchive(current, addresses);
            result.optionalAudioTextureProperties = new ReadOnlyDictionary<ShaderConversionReport, PreviewNamedGlobalTexturePropertyReceipt>(receipts);
            result.optionalAudioTexturePropertyFailures = new ReadOnlyDictionary<ShaderConversionReport, string>(failures);
            result.CompleteInputResolutions(inputResults);
            return result;
        }
    }
}
