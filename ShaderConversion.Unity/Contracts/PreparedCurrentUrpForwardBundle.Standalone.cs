using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderConversion.Core;
using ShaderConversion.Experimental.BundleIdentity;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        /// <summary>Converts and prepares a standalone asset, preserving script objects and publishing the main archive once.</summary>
        /// <remarks>The unpacked path shares the final conversion across the update, Shader catalog and particle receipts.
        /// Packed-only proofs reuse the verified conversion when it can be published independently. A stock fallback
        /// companion remains a separate archive. Direct static camera preparation prefers a complete Original-2021
        /// source replay when the compact SPI conversion and the retained source both qualify.</remarks>
        public static (BundleUpdateResult Update, ConvertedShaderAddressCatalog Catalog, PreparedCurrentUrpForwardBundle Forward,
            PreparedUrpMaterialFallbackBundle Fallback, PreparedParticleShapeTextureInputs ParticleTextures)
            PrepareStandaloneAsset(byte[] bundle, BundleConversionOptions options, PreparedShaderInputPolicy policy,
                byte[] stockPack, byte[] premultipliedPack, CancellationToken cancellationToken = default)
            => PrepareStandaloneAssetCore(bundle, options, policy, stockPack, premultipliedPack, cancellationToken, false);

        /// <summary>Prepares a standalone asset strictly, recovering owned groups only when some Shaders are unsupported.</summary>
        /// <remarks>Complete output uses the normal strict path. Before publishing partial output, every original
        /// Shader must pass known-layout validation, and held Material pointers must be provably local. This method
        /// replaces a strict preparation followed by an unsupported-Shader-only retry. A partial result is never a
        /// direct load: use the prepared forward owner to hold affected renderer groups and descriptor occurrences.</remarks>
        public static (BundleUpdateResult Update, ConvertedShaderAddressCatalog Catalog, PreparedCurrentUrpForwardBundle Forward,
            PreparedUrpMaterialFallbackBundle Fallback, PreparedParticleShapeTextureInputs ParticleTextures)
            PrepareStandaloneAssetWithLocalShaderRecovery(byte[] bundle, BundleConversionOptions options, PreparedShaderInputPolicy policy,
                byte[] stockPack, byte[] premultipliedPack, CancellationToken cancellationToken = default)
            => PrepareStandaloneAssetCore(bundle, options, policy, stockPack, premultipliedPack, cancellationToken, true);

        private static (BundleUpdateResult Update, ConvertedShaderAddressCatalog Catalog, PreparedCurrentUrpForwardBundle Forward,
            PreparedUrpMaterialFallbackBundle Fallback, PreparedParticleShapeTextureInputs ParticleTextures)
            PrepareStandaloneAssetCore(byte[] bundle, BundleConversionOptions options, PreparedShaderInputPolicy policy,
                byte[] stockPack, byte[] premultipliedPack, CancellationToken cancellationToken, bool recoverUnsupportedShaders)
        {
            if (bundle == null) throw new ArgumentNullException(nameof(bundle));
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            options = BundleConverter.SnapshotOptions(options);
            if (recoverUnsupportedShaders) options.AllowPartialConversion = false;
            options.PreferOriginalPlayerCamera = policy.MonoCameraPolicy == PreparedMonoCameraPolicy.DirectStatic;
            var scene = options.PreferNativeUrp && policy.AllowUnlitColorProjection &&
                policy.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                    ? new BundleConverter.StandaloneScene() : null;
            BundleUpdateResult packedUpdate = null;
            PreparationArchive convertedArchive = null;
            BundleConversionResult conversion = null;
            try
            {
                conversion = BundleConverter.ConvertForPreparation(bundle, options, cancellationToken,
                    output => convertedArchive = PreparationArchive.CaptureConverted(output, cancellationToken), recoverUnsupportedShaders, scene);
                if (conversion.IsPartial)
                {
                    // The converter already published and checked this packed predecessor. Do not convert again.
                    packedUpdate = Describe(conversion, false);
                }
                else if (!conversion.Success)
                {
                    return (Describe(conversion, bundle.Length > options.MaximumInputBytes), null, null, null, null);
                }
                else if (convertedArchive != null)
                {
                    var archive = convertedArchive;
                    PreparedParticleShapeTextureInputs particles;
                    using (ConversionMeasurements.BeginSpan("preparation.particle-shape-texture-inputs"))
                        particles = PreparedParticleShapeTextureInputs.PrepareExpanded(conversion, archive,
                            options.MaximumDecompressedBundleBytes, cancellationToken);
                    ConvertedShaderAddressCatalog catalog = null;
                    PreparedCurrentUrpForwardBundle forward = null;
                    PreparedUrpMaterialFallbackBundle materialFallback = null;
                    byte[] native;
                    if (NeedsRuntime(conversion))
                    {
                        using (ConversionMeasurements.BeginSpan("preparation.shader-catalog"))
                            archive = archive.AddShaderCatalog(conversion, options.MaximumDecompressedBundleBytes, cancellationToken, out catalog);
                        forward = PrepareStages(catalog, particles, policy, stockPack, premultipliedPack, true,
                            out materialFallback, cancellationToken, archive, scene);
                        native = forward.CopyNativeBytes();
                    }
                    else
                    {
                        using (ConversionMeasurements.BeginSpan("preparation.unpacked.final-publication"))
                            native = archive.Publish(cancellationToken);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    conversion.Publish(native, forward?.NativeLoadSha256 ?? PreviewCameraCaptureArtifact.Hash(native),
                        replacedNonShaderObjects: catalog == null ? 0 : 1);
                    return (Describe(conversion, false), catalog, forward, materialFallback, particles);
                }
                else
                {
                    // Shader-free assets keep their original bundle and still run optional particle inspection.
                    return PreparePacked(Describe(conversion, false));
                }
            }
            catch (UnpackedPreparationUnavailableException) when (convertedArchive != null && conversion?.Success == true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // The initial archive precedes any private catalog and runtime projections.
                    var native = convertedArchive.Publish(cancellationToken);
                    conversion.Publish(native, PreviewCameraCaptureArtifact.Hash(native), replacedNonShaderObjects: 0);
                    packedUpdate = Describe(conversion, false);
                    ConversionMeasurements.Add("preparation.unpacked.conversion-reuses");
                }
                catch (Exception failure) when (NeedsPackedPreparation(failure) || failure is ConversionOutputLimitException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ConversionMeasurements.Add("preparation.unpacked.conversion-fallbacks");
                }
            }
            catch (Exception failure) when (NeedsPackedPreparation(failure))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ConversionMeasurements.Add("preparation.unpacked.conversion-fallbacks");
            }

            if (packedUpdate == null)
            {
                // A real retry creates new report identities. No previous private
                // shader or owner proof can be carried into that conversion.
                scene?.Clear();
                packedUpdate = Describe(BundleConverter.ConvertForPreparation(bundle, options, cancellationToken,
                    null, recoverUnsupportedShaders, scene), bundle.Length > options.MaximumInputBytes);
            }
            return PreparePacked(packedUpdate);

            (BundleUpdateResult Update, ConvertedShaderAddressCatalog Catalog, PreparedCurrentUrpForwardBundle Forward,
                PreparedUrpMaterialFallbackBundle Fallback, PreparedParticleShapeTextureInputs ParticleTextures)
                PreparePacked(BundleUpdateResult update)
            {
                bool partial = (options.AllowPartialConversion || recoverUnsupportedShaders) && update.IsPartial;
                if (!update.Success && !partial) return (update, null, null, null, null);
                PreparedParticleShapeTextureInputs particles;
                using (ConversionMeasurements.BeginSpan("preparation.particle-shape-texture-inputs"))
                    particles = partial
                        ? PreparedParticleShapeTextureInputs.PrepareStandalonePartial(update.ShaderConversion,
                            options.MaximumDecompressedBundleBytes, cancellationToken)
                        : PreparedParticleShapeTextureInputs.Prepare(update.ShaderConversion,
                            options.MaximumDecompressedBundleBytes, cancellationToken);
                var conversion = particles.Conversion;
                if (!partial && !NeedsRuntime(conversion)) return (Describe(conversion, false), null, null, null, particles);
                ConvertedShaderAddressCatalog catalog;
                using (ConversionMeasurements.BeginSpan("preparation.shader-catalog"))
                    catalog = partial
                        ? ConvertedShaderAddressCatalog.CreateForConvertedSubsetWithLocalMaterialHolds(conversion,
                            options.MaximumDecompressedBundleBytes, cancellationToken)
                        : ConvertedShaderAddressCatalog.Create(conversion, options.MaximumDecompressedBundleBytes, cancellationToken);
                var forward = PrepareStandaloneCompatibility(catalog, particles, policy, stockPack, premultipliedPack,
                    out var materialFallback, cancellationToken, scene);
                return (Describe(catalog.Conversion, false), catalog, forward, materialFallback, particles);
            }
        }

        private static BundleUpdateResult Describe(BundleConversionResult conversion, bool oversized)
        {
            var stage = oversized ? BundleUpdateStage.Input : BundleUpdateStage.ShaderConversion;
            return new BundleUpdateResult(conversion.BundleBytes, conversion.SourceSha256, conversion.OutputSha256, null,
                oversized ? null : conversion, Array.AsReadOnly(conversion.Diagnostics.Select(d => new BundleUpdateDiagnostic(
                    stage, d.Code, d.Message, d.SerializedFile, d.ShaderPathId, d.RuleAttempts)).ToArray()));
        }

        private static bool NeedsRuntime(BundleConversionResult conversion) => conversion.Shaders.Any(report =>
            report.RuntimeRequirements.Count != 0 || report.RuntimeBufferPlans.Count != 0);

        private static bool NeedsPackedPreparation(Exception error)
            => error is UnpackedPreparationUnavailableException || error is InvalidDataException || error is NotSupportedException;

        /// <summary>Prepares the standalone compatibility roles together and publishes their native archive at the end.</summary>
        /// <remarks>The converted Shader catalog remains independently owned. Routes requiring packed-source
        /// proofs use the existing ordered preparation. The optional fallback companion is a separate archive.</remarks>
        public static PreparedCurrentUrpForwardBundle PrepareStandaloneCompatibility(ConvertedShaderAddressCatalog catalog,
            PreparedParticleShapeTextureInputs particleTextures, PreparedShaderInputPolicy policy, byte[] stockPack,
            byte[] premultipliedPack, out PreparedUrpMaterialFallbackBundle fallback, CancellationToken cancellationToken = default)
            => PrepareStandaloneCompatibility(catalog, particleTextures, policy, stockPack, premultipliedPack,
                out fallback, cancellationToken, null);

        private static PreparedCurrentUrpForwardBundle PrepareStandaloneCompatibility(ConvertedShaderAddressCatalog catalog,
            PreparedParticleShapeTextureInputs particleTextures, PreparedShaderInputPolicy policy, byte[] stockPack,
            byte[] premultipliedPack, out PreparedUrpMaterialFallbackBundle fallback, CancellationToken cancellationToken,
            BundleConverter.StandaloneScene scene)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (particleTextures == null) throw new ArgumentNullException(nameof(particleTextures));
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            try
            {
                return PrepareStages(catalog, particleTextures, policy, stockPack, premultipliedPack, true, out fallback, cancellationToken, scene: scene);
            }
            catch (Exception error) when (NeedsPackedPreparation(error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ConversionMeasurements.Add("preparation.unpacked.fallbacks");
                return PrepareStages(catalog, particleTextures, policy, stockPack, premultipliedPack, false, out fallback, cancellationToken, scene: scene);
            }
        }

        private static PreparedCurrentUrpForwardBundle PrepareStages(ConvertedShaderAddressCatalog catalog,
            PreparedParticleShapeTextureInputs particleTextures, PreparedShaderInputPolicy policy, byte[] stockPack, byte[] premultipliedPack,
            bool unpack, out PreparedUrpMaterialFallbackBundle materialFallback, CancellationToken cancellationToken,
            PreparationArchive converted = null, BundleConverter.StandaloneScene scene = null)
        {
            PreparedCurrentUrpForwardBundle result;
            using (ConversionMeasurements.BeginSpan("preparation.forward-bundle"))
            {
                var source = PreparedBundleSource.FromCatalog(catalog, cancellationToken, unpack, out var expanded, converted);
                result = PrepareCore(source, policy, cancellationToken, expanded);
                if (policy.OptionalAudioTexture == OptionalAudioTexturePolicy.InactiveAudioLinkFallback)
                    result = result.WithOptionalAudioTextureProperties(cancellationToken);
            }
            using (ConversionMeasurements.BeginSpan("preparation.ordinary-projections"))
                result = result.WithOrdinaryCameraProjections(catalog.Conversion.Shaders, cancellationToken);
            using (ConversionMeasurements.BeginSpan("preparation.particle-projections"))
                result = result.WithParticleTrailCameraSources(cancellationToken);
            bool hasStockScope = result.RetainedCameraMaterials.Count != 0 || result.HasNativeAuthoredSoleCameraSources
                || result.HasPreparedNamedCaptureStockSources || result.HasRetainedStockStereoSelectionSources
                || result.RetainedStockCameraShaders.Count != 0 || result.HasRetainableCurrentMaterial()
                || result.NeedsShellCompanion(catalog.Conversion.Shaders);
            if (hasStockScope || scene?.Count > 0)
            {
                using (ConversionMeasurements.BeginSpan("preparation.retained-stock-projections"))
                    result = result.WithRetainedStockCameraProjections(catalog.Conversion.Shaders, cancellationToken,
                        publishPerReport: false, scene: scene, sceneOnly: !hasStockScope);
            }
            result = result.WithParticleShapeTextureInputs(particleTextures, cancellationToken);
            if (policy.StockParticleColorProjections)
            {
                using (ConversionMeasurements.BeginSpan("preparation.stock-particle-color"))
                    result = result.WithStockParticleColorProjections(cancellationToken);
            }
            materialFallback = null;
            if (stockPack != null)
            {
                using (ConversionMeasurements.BeginSpan("preparation.material-fallback"))
                    materialFallback = PreparedUrpMaterialFallbackBundle.Prepare(result, stockPack, premultipliedPack,
                        policy.BloomInCameraTargetAlpha ? UrpMaterialFallbackPolicy.BaseColorWithoutBloom
                            : UrpMaterialFallbackPolicy.BaseColorWithNeutralWhite, cancellationToken);
                result = materialFallback.Source;
            }
            cancellationToken.ThrowIfCancellationRequested();
            result.archive = IsolateAuthoredFallbacks(result.archive, catalog.Conversion.Shaders, cancellationToken);
            if (result.archive.IsUnpacked)
            {
                using (ConversionMeasurements.BeginSpan("preparation.unpacked.final-publication"))
                    result.archive = result.archive.Publish(cancellationToken);
            }
            return result;
        }

        // A current-forward material can itself require the retained camera set,
        // even when no unrelated shader in this archive needs a stock companion.
        private bool HasRetainableCurrentMaterial()
        {
            for (int i = 0; i < Materials.Count; i++)
            {
                var material = Materials[i];
                if (material.Artifact.UsesUnshadowedCurrentInputs && MonoCameraCompanions.ContainsKey(material.Report))
                    return true;
            }
            return false;
        }
    }
}
