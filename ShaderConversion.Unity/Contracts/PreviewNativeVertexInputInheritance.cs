using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Caches exact original/selected-SPI vertex ABI proofs for explicitly owned native renderer geometry.</summary>
    /// <remarks>This supplies no vertex values. Missing/default authored inputs remain Unity-owned and their numeric values are
    /// unverified. This ABI certificate grants no renderer route. Each diagnostic route must own the original renderer, unchanged input recipe and complete native geometry. Dispose after
    /// preparation to release borrowed artifact references; certificates retain only immutable metadata and hashes.</remarks>
    public sealed class PreviewNativeVertexInputInheritance : IDisposable
    {
        private sealed class Cached
        {
            internal object Artifact;
            internal PreviewNativeVertexInputProof Proof;
        }
        private readonly Dictionary<ShaderConversionReport, Dictionary<string, Cached>> reports = new Dictionary<ShaderConversionReport, Dictionary<string, Cached>>();
        private bool disposed;

        /// <summary>Certifies and copies one exact selected contract without changing its input or provider policy.</summary>
        /// <param name="artifact">Existing converted archive containing the exact original Shader and appended SPI programs. For capture contracts, supply the archive before capture removal. Do not mutate it during preparation.</param>
        /// <param name="contract">Exact selected vertex/fragment contract. Capture contracts retain their source capture and ordinary pass hashes and derivative pass mapping. Its existing source/report association remains required.</param>
        /// <param name="cancellationToken">Checked between records and program analyses; cancellation is propagated.</param>
        /// <returns>A contract copy carrying an immutable input-inheritance certificate, reusable for the same pass/cohort.</returns>
        /// <exception cref="NotSupportedException">The native input ABI, schema, selector or eye-input change is outside the bounded proof.</exception>
        /// <exception cref="InvalidDataException">Program, report, channel metadata or source associations disagree.</exception>
        public PreviewMonoShaderContract Apply(byte[] artifact, PreviewMonoShaderContract contract, CancellationToken cancellationToken = default)
            => Apply((PreparationArchive)artifact, contract, cancellationToken);

        internal PreviewMonoShaderContract Apply(PreparationArchive artifact, PreviewMonoShaderContract contract, CancellationToken cancellationToken = default)
        {
            if (disposed) throw new ObjectDisposedException(nameof(PreviewNativeVertexInputInheritance));
            if (artifact == null || contract == null) throw new ArgumentNullException();
            cancellationToken.ThrowIfCancellationRequested();
            string key = PreviewNativeVertexInputProof.CohortKey(contract);
            if (!reports.TryGetValue(contract.Report, out var cohorts)) reports.Add(contract.Report, cohorts = new Dictionary<string, Cached>(StringComparer.Ordinal));
            if (!cohorts.TryGetValue(key, out var cached) || !ReferenceEquals(cached.Artifact, artifact.Identity))
            {
                cached = new Cached { Artifact = artifact.Identity, Proof = PreviewMonoShaderContract.ReadNativeVertexInputProof(artifact, contract, cancellationToken) };
                cohorts[key] = cached;
            }
            if (!cached.Proof.Matches(contract)) throw new InvalidDataException("The native vertex input certificate differs from its selected contract.");
            var result = contract.WithNativeVertexInputProof(cached.Proof);
            if (contract.BillboardCameraCompanionDefault != null)
                result.BillboardCameraCompanionDefault = Apply(artifact, contract.BillboardCameraCompanionDefault, cancellationToken);
            return result;
        }

        /// <summary>Certifies every existing selected pass while preserving the exact borrowed source Material.</summary>
        /// <param name="artifact">Existing exact converted archive.</param>
        /// <param name="passes">Complete original Material pass set; no pass or source input is removed.</param>
        /// <param name="cancellationToken">Cancellation propagated between selected passes.</param>
        /// <returns>A pass-set copy carrying the source-bound certificates.</returns>
        public PreviewMaterialPassSet Apply(byte[] artifact, PreviewMaterialPassSet passes, CancellationToken cancellationToken = default)
            => Apply((PreparationArchive)artifact, passes, cancellationToken);

        internal PreviewMaterialPassSet Apply(PreparationArchive artifact, PreviewMaterialPassSet passes, CancellationToken cancellationToken = default)
        {
            if (passes == null) throw new ArgumentNullException(nameof(passes));
            return new PreviewMaterialPassSet(passes.Source, passes.Contracts.Select(contract => Apply(artifact, contract, cancellationToken)).ToArray());
        }

        /// <summary>Certifies unchanged inputs for an existing complete native static-renderer diagnostic with serialized absent normals.</summary>
        /// <param name="artifact">Exact converted archive containing the retained original and selected SPI programs.</param>
        /// <param name="passes">Exact selected noncapture native static-renderer pass set, retaining its source Material getter.</param>
        /// <param name="ownsSerializedMissingNormal">Live source witness. For each admitted clone/mesh/slot it must prove original serialized Normal absence, exact native source getters and clone origins, and unchanged original Mesh identity and schema. It must reject other uses and outlive registration.</param>
        /// <param name="cancellationToken">Cancellation propagated between selected passes.</param>
        /// <returns>A separate certified pass set; no geometry, input value, Material or renderer is changed.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="NotSupportedException">A selected contract lacks the existing complete native static profile or Normal input.</exception>
        /// <remarks>Only explicit diagnostic native DrawRenderer submission may retain the absent Normal binding. DrawMesh and default admission keep their existing checks. Native missing-input values and source-engine equivalence remain unverified.</remarks>
        public PreviewMaterialPassSet ApplyStatic(byte[] artifact, PreviewMaterialPassSet passes,
            Func<MeshRenderer, Mesh, int, bool> ownsSerializedMissingNormal, CancellationToken cancellationToken = default)
        {
            if (passes == null || ownsSerializedMissingNormal == null) throw new ArgumentNullException();
            if (passes.Contracts.Length == 0 || passes.Contracts.Any(contract => contract.Capture != null
                || !contract.Channels.Contains(1) || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(contract)))
                throw new NotSupportedException("Inherited static normals require the existing complete noncapture native static-renderer profile.");
            var certified = Apply(artifact, passes, cancellationToken);
            return new PreviewMaterialPassSet(passes.Source, certified.Contracts.Select(contract =>
                contract.WithSerializedMissingStaticNormals(ownsSerializedMissingNormal)).ToArray());
        }

        /// <summary>Certifies an exact serialized absent Tangent on an existing complete native static-renderer pass set.</summary>
        /// <param name="artifact">Unchanged converted archive containing the original and selected SPI programs.</param>
        /// <param name="passes">Complete selected noncapture native static-renderer family with its exact Material owner.</param>
        /// <param name="ownsSerializedMissingTangent">Borrowed live source witness for exact Renderer, MeshFilter, Mesh, source/clone origin,
        /// slot and serialized/packed/streamed Tangent absence. It must reject other uses and outlive registration.</param>
        /// <param name="cancellationToken">Cancellation propagated between selected passes.</param>
        /// <returns>A distinct certified complete pass set; no Tangent values, streams or geometry are created.</returns>
        /// <exception cref="ArgumentNullException">A pass set or source witness is absent.</exception>
        /// <exception cref="NotSupportedException">The set lacks a demanded Tangent or an existing complete native static contract.</exception>
        /// <remarks>Only qualified native DrawRenderer submission may retain the original absent binding. DrawMesh and ordinary
        /// channel checks stay strict. Actual native absent-input values and source-engine equivalence remain unverified.</remarks>
        public PreviewMaterialPassSet ApplyStaticTangents(byte[] artifact, PreviewMaterialPassSet passes,
            Func<MeshRenderer, Mesh, int, bool> ownsSerializedMissingTangent, CancellationToken cancellationToken = default)
        {
            if (passes == null || ownsSerializedMissingTangent == null) throw new ArgumentNullException();
            if (!passes.Contracts.Any(contract => contract.Channels.Contains(2))
                || passes.Contracts.Any(contract => contract.Capture != null || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(contract)))
                throw new NotSupportedException("Inherited static tangents require the complete noncapture native static-renderer family and exact Tangent demand.");
            var certified = Apply(artifact, passes, cancellationToken);
            return new PreviewMaterialPassSet(passes.Source, certified.Contracts.Select(contract =>
                contract.WithSerializedMissingStaticTangents(ownsSerializedMissingTangent)).ToArray());
        }

        /// <summary>Checks whether the existing CPU stream check would need an input-inheritance proof.</summary>
        /// <param name="renderer">Original particle renderer; no state is changed.</param>
        /// <param name="slot">Original body0 or enabled trail1 slot.</param>
        /// <param name="contract">Exact selected metadata.</param>
        /// <returns>True for an absent mapped attribute, an unmapped channel, or an unchanged native camera body with an unmapped packed recipe.</returns>
        public static bool IsRequired(ParticleSystemRenderer renderer, int slot, PreviewMonoShaderContract contract)
        {
            if (!renderer || contract == null || slot < 0 || slot > 1) throw new ArgumentException("An exact native particle body/trail slot is required.");
            var streams = new List<ParticleSystemVertexStream>();
            if (slot == 0) renderer.GetActiveVertexStreams(streams); else renderer.GetActiveTrailVertexStreams(streams);
            if (slot == 0 && PreviewNativeParticleProfiles.CameraPass(contract))
            {
                var particle = renderer.GetComponent<ParticleSystem>();
                if (particle && RequiresCameraBodyStreamProof(slot, renderer.renderMode, particle.trails.enabled, contract, streams)) return true;
            }
            foreach (int source in contract.Channels)
            {
                int channel = contract.LegacyParticleChannels?.Canonical(source) ?? source;
                ParticleSystemVertexStream stream;
                switch (channel)
                {
                    case 0: stream = ParticleSystemVertexStream.Position; break;
                    case 1: stream = ParticleSystemVertexStream.Normal; break;
                    case 3: stream = ParticleSystemVertexStream.Color; break;
                    case 4: stream = ParticleSystemVertexStream.UV; break;
                    default: return true;
                }
                if (!streams.Contains(stream)) return true;
            }
            return false;
        }

        internal static bool RequiresCameraBodyStreamProof(int slot, ParticleSystemRenderMode renderMode, bool trailsEnabled,
            PreviewMonoShaderContract contract, IReadOnlyList<ParticleSystemVertexStream> streams)
            // An extra packed stream can change semantic delivery even when every consumed
            // channel name is present. Retain that recipe only through the existing exact ABI proof.
            => slot == 0 && !trailsEnabled
                && PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(renderMode)
                && contract != null && contract.Capture == null && !contract.TriangleGeometryStage
                && PreviewNativeParticleProfiles.CameraPass(contract)
                && PreviewNativeParticleStreams.Classify(streams) == PreviewNativeParticleStreamLayout.Unmapped;

        /// <summary>Checks whether an original line needs the separate inherited-input diagnostic route.</summary>
        /// <param name="renderer">Borrowed original line renderer.</param>
        /// <param name="contract">Exact selected metadata; no renderer state is changed.</param>
        /// <returns>True when the existing line layout does not already provide the inputs.</returns>
        public static bool IsRequired(LineRenderer renderer, PreviewMonoShaderContract contract)
        {
            if (!renderer || contract == null) throw new ArgumentException("An exact native line renderer and contract are required.");
            return !PreviewNativeLineInputs.HasLayoutWithoutInheritance(contract);
        }

        /// <summary>Checks whether an explicitly owned native generated-geometry use needs a certificate.</summary>
        /// <param name="renderer">Borrowed original particle, line or trail renderer.</param>
        /// <param name="slot">Original Material slot; particles use body0 or enabled trail1.</param>
        /// <param name="contract">Exact selected metadata. Capture is limited to a source-certified native Billboard/Stretch body; reconstructed geometry is excluded.</param>
        /// <returns>True when this supported native route needs a separate input ABI certificate.</returns>
        public static bool IsRequired(Renderer renderer, int slot, PreviewMonoShaderContract contract)
        {
            if (!renderer || contract == null) throw new ArgumentException("An exact native renderer and contract are required.");
            if (contract.TriangleGeometryStage) return false;
            if (renderer is ParticleSystemRenderer particle)
            {
                var system = particle.GetComponent<ParticleSystem>();
                if (contract.Capture != null && (!system || !SupportsCaptureBody(slot, particle.renderMode, system.trails.enabled, contract))) return false;
                return IsRequired(particle, slot, contract);
            }
            if (contract.Capture != null) return false;
            if (renderer is LineRenderer line) return IsRequired(line, contract);
            return renderer is TrailRenderer;
        }

        // This only retains the native input recipe. The caller must still prove the
        // capture lineage/ABI and preserve the renderer, slots and stream state.
        internal static bool SupportsCaptureBody(int slot, ParticleSystemRenderMode renderMode, bool trailsEnabled,
            PreviewMonoShaderContract contract)
            => slot == 0 && !trailsEnabled
                && (renderMode == ParticleSystemRenderMode.Billboard || renderMode == ParticleSystemRenderMode.Stretch)
                && contract != null && contract.Capture != null && !contract.TriangleGeometryStage
                && PreviewNativeParticleProfiles.CameraPass(contract);

        /// <summary>Checks all selected passes without removing or replacing a pass.</summary>
        /// <param name="renderer">Borrowed original native renderer.</param>
        /// <param name="slot">Original Material slot.</param>
        /// <param name="passes">Complete exact selected pass set.</param>
        /// <returns>True when a supported native pass needs a certificate.</returns>
        public static bool IsRequired(Renderer renderer, int slot, PreviewMaterialPassSet passes)
        {
            if (passes == null) throw new ArgumentNullException(nameof(passes));
            return passes.Contracts.All(contract => !contract.TriangleGeometryStage
                && (contract.Capture == null || renderer is ParticleSystemRenderer particle
                    && particle.GetComponent<ParticleSystem>() is ParticleSystem system
                    && SupportsCaptureBody(slot, particle.renderMode, system.trails.enabled, contract)))
                && passes.Contracts.Any(contract => IsRequired(renderer, slot, contract));
        }

        /// <summary>Releases preparation-only borrowed archive references. Applied certificates remain usable.</summary>
        public void Dispose() { disposed = true; reports.Clear(); }
    }

    internal sealed class PreviewNativeVertexInputProof
    {
        private readonly ShaderConversionReport report;
        private readonly int pass;
        private readonly int[] channels;
        private readonly bool union;
        private readonly bool retainedCameraCohort;
        private readonly KeyValuePair<string, bool>[] states;
        private readonly object[] programs;
        private readonly string sourceVersion, shaderHash, captureLineage, variantLineage;
        private readonly int sourcePass;
        private readonly bool hasCapture, namedCapture;
        private readonly int sourceCapturePass, derivativeOrdinaryPass, textureDimension;
        private readonly string captureTextureName, capturePassSha256, ordinaryPassSha256;
        private readonly string originalSpiCaptureSource;
        private readonly int[] originalSpiCaptureVertices;
        internal PreviewNativeVertexInputProof(PreviewMonoShaderContract contract, object[] programs, string sourceVersion, string shaderHash)
        { report = contract.Report; pass = contract.PassIndex; channels = (int[])contract.Channels.Clone(); union = FeatureStates(contract) == null;
            retainedCameraCohort = contract.RetainedCameraSkinnedFeatureStates != null;
            states = union ? Array.Empty<KeyValuePair<string, bool>>() : FeatureStates(contract).ToArray();
            this.programs = programs; this.sourceVersion = sourceVersion; this.shaderHash = shaderHash;
            var capture = contract.Capture;
            hasCapture = capture != null; namedCapture = capture?.Named ?? false;
            var camera = contract.NativeCameraExecutionArtifact ?? contract.TypedCameraMaterialGroups?.Artifact;
            sourcePass = capture?.SourceOrdinaryPass ?? (camera == null ? pass : camera.SourcePassIndex(pass));
            sourceCapturePass = capture?.SourceCapturePass ?? 0;
            derivativeOrdinaryPass = capture?.DerivativeOrdinaryPass ?? 0; textureDimension = capture?.TextureDimension ?? 0;
            captureTextureName = capture?.TextureName; capturePassSha256 = capture?.CapturePassSha256; ordinaryPassSha256 = capture?.OrdinaryPassSha256;
            originalSpiCaptureSource = contract.OriginalSpiCaptureSourceSha256;
            originalSpiCaptureVertices = originalSpiCaptureSource == null ? null : (int[])contract.CaptureVertexPrograms.Clone();
            captureLineage = CaptureLineage(contract); variantLineage = VariantLineage(contract); }
        private static string CaptureLineage(PreviewMonoShaderContract contract)
        {
            var capture = contract.Capture;
            return capture == null ? "ordinary" : string.Join(":", capture.SourceCapturePass, capture.SourceOrdinaryPass,
                capture.DerivativeOrdinaryPass, capture.Named, capture.TextureName, capture.TextureDimension, capture.CapturePassSha256, capture.OrdinaryPassSha256);
        }
        private static string VariantLineage(PreviewMonoShaderContract contract)
            => (contract.NativeVariantSelection?.NativeVertexInputClassSha256 ?? "ordinary")
                + (contract.NativeCameraExecutionArtifact == null ? "" : ":camera:" + contract.NativeCameraExecutionArtifact.PrivateShaderSha256)
                + (contract.PreparedMonoCaptureRecipe == null ? "" : ":retained-mono-capture:" + contract.PreparedMonoCaptureRecipe.Artifact.Proof.MonoShaderSha256);
        internal static IReadOnlyDictionary<string, bool> FeatureStates(PreviewMonoShaderContract contract)
            => contract.PreparedMonoCaptureFeatureStates ?? contract.MaterialPassSelection?.States ?? contract.RetainedCameraSkinnedFeatureStates;
        internal static string CohortKey(PreviewMonoShaderContract contract)
            => CaptureLineage(contract) + ":" + VariantLineage(contract) + ":"
                + contract.TypedCameraMaterialGroups?.Artifact.PrivateShaderSha256 + ":" + contract.PassIndex + ":"
                + (contract.RetainedCameraSkinnedFeatureStates != null ? "retained-camera:" : "") + (FeatureStates(contract) == null ? "union" : string.Join(";", FeatureStates(contract)
                .OrderBy(state => state.Key, StringComparer.Ordinal).Select(state => state.Key + "=" + state.Value)))
                + ":" + string.Join(",", contract.Channels)
                + (contract.OriginalSpiCaptureSourceSha256 == null ? ""
                    : ":" + contract.OriginalSpiCaptureSourceSha256 + ":" + string.Join(",", contract.CaptureVertexPrograms));
        private bool MatchesCaptureLineage(PreviewCameraCapturePlan capture)
            => capture == null ? !hasCapture : hasCapture && capture.SourceCapturePass == sourceCapturePass
                && capture.SourceOrdinaryPass == sourcePass && capture.DerivativeOrdinaryPass == derivativeOrdinaryPass
                && capture.Named == namedCapture && capture.TextureName == captureTextureName && capture.TextureDimension == textureDimension
                && capture.CapturePassSha256 == capturePassSha256 && capture.OrdinaryPassSha256 == ordinaryPassSha256;
        internal bool Matches(PreviewMonoShaderContract contract)
            => contract != null && !contract.TriangleGeometryStage && MatchesCaptureLineage(contract.Capture)
                && originalSpiCaptureSource == contract.OriginalSpiCaptureSourceSha256
                && (originalSpiCaptureVertices == null || originalSpiCaptureVertices.SequenceEqual(contract.CaptureVertexPrograms))
                && variantLineage == VariantLineage(contract) && ReferenceEquals(report, contract.Report) && pass == contract.PassIndex
                && retainedCameraCohort == (contract.RetainedCameraSkinnedFeatureStates != null)
                && channels.SequenceEqual(contract.Channels) && (union ? FeatureStates(contract) == null
                    : FeatureStates(contract) != null && FeatureStates(contract).Count == states.Length
                        && states.All(state => FeatureStates(contract).TryGetValue(state.Key, out bool value) && value == state.Value));
        internal IReadOnlyDictionary<string, object> Diagnostics(string nativeRouteScope) => new Dictionary<string, object>
        {
            ["Scope"] = nativeRouteScope,
            ["SourceVersion"] = sourceVersion, ["ShaderObjectSha256"] = shaderHash, ["PassIndex"] = pass,
            ["SourceOrdinaryPass"] = sourcePass, ["CaptureLineage"] = captureLineage,
            ["SelectedVertexPrograms"] = programs, ["SourceChannels"] = (int[])channels.Clone(),
            ["MissingDefaultInputSemantics"] = "Authored missing/default inputs remain native-owned; no values, UV streams, normals or tangents are generated",
            ["NumericInputValuesVerified"] = false, ["ReconstructedGeometryPermitted"] = false,
            ["NativeGeometryDeliveryQualified"] = false, ["CaptureSchedulingQualified"] = false
        };
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNativeVertexInputProof NativeVertexInputInheritance;
        internal Func<MeshRenderer, Mesh, int, bool> SerializedMissingStaticNormals;
        internal Func<MeshRenderer, Mesh, int, bool> SerializedMissingStaticTangents;
        internal PreviewMonoShaderContract WithSerializedMissingStaticNormals(Func<MeshRenderer, Mesh, int, bool> owner)
        {
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.SerializedMissingStaticNormals = owner;
            return copy;
        }
        internal PreviewMonoShaderContract WithSerializedMissingStaticTangents(Func<MeshRenderer, Mesh, int, bool> owner)
        {
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.SerializedMissingStaticTangents = owner;
            return copy;
        }
        internal PreviewMonoShaderContract WithNativeVertexInputProof(PreviewNativeVertexInputProof proof)
        {
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.NativeVertexInputInheritance = proof;
            copy.TypedCameraMaterialOwner = TypedCameraMaterialOwner?.ForContractCopy(this, copy);
            return copy;
        }

        internal static PreviewNativeVertexInputProof ReadNativeVertexInputProof(PreparationArchive artifact, PreviewMonoShaderContract contract, CancellationToken token)
        {
            if (contract.TriangleGeometryStage || !contract.HasNonInstancedViewer)
                throw new NotSupportedException("Native vertex input inheritance requires an unchanged vertex/fragment contract and a separate native geometry owner.");
            bool playerCamera = contract.NativeCameraExecutionArtifact is Original2021PlayerCameraArtifact;
            return WithMaterialTree(artifact, contract.Report, (tree, assets, _) =>
                ReadNativeVertexInputProof(artifact, tree, assets, contract, token),
                original2021Player: playerCamera, structuralPlayerFeatures: playerCamera);
        }

        private static PreviewNativeVertexInputProof ReadNativeVertexInputProof(PreparationArchive artifact, AssetTypeValueField tree,
            AssetsFileInstance assets, PreviewMonoShaderContract contract, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var schema = ReadSerializationSchema(tree);
            if (schema.IsPlayer) return ReadOriginal2021PlayerVertexInputProof(tree, assets, contract, token);
            bool legacyChannels = NativeVertexInputAbi.UsesLegacyChannels(assets.file.Metadata.UnityVersion);
            Require(!legacyChannels || schema.EntrySize == 8 && !schema.HasLocalKeywordArrays && !schema.HasProceduralFlag,
                "Legacy native vertex channels require their complete original serialization schema.");
            var report = contract.Report;
            Require(report.OutputProgramCount > report.OriginalProgramCount && report.OriginalProgramCount > 0
                && report.StageConversions.Count == report.OutputProgramCount - report.OriginalProgramCount,
                "Native vertex input inheritance requires a complete appended-program report.");
            var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes").ToArray();
            contract.TypedCameraMaterialGroups?.Artifact.ValidateSource(tree, report);
            int sourcePass = NativeVertexInputSourcePass(passes, assets.file.Header.Endianness, contract);
            var pass = passes[sourcePass];
            Require(Number(pass, "m_Type") == 0, "Native vertex input selected source pass is not ordinary.");
            if (Number(pass, "m_ProgramMask") != 6) throw new NotSupportedException("Native vertex input inheritance requires ordinary vertex/fragment stages.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            bool legacy = UsesLegacyKeywordSchema(tree);
            var records = Items(Get(pass, "progVertex"), "m_SubPrograms");
            var selected = records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
            if (contract.NativeVariantSelection?.CompleteNativeAuthoredCameraPasses == true)
            {
                var receipt = contract.NativeVariantSelection;
                receipt.ValidateSource(artifact.Packed, report);
                Require(!receipt.IsCapture && contract.MaterialPassSelection != null && receipt.AcceptsStates(contract.MaterialPassSelection.States)
                    && contract.NativeAuthoredMaterialOwnerFamily != null
                    && receipt.NativeMaterialPolicy != null && receipt.NativeMaterialPolicy.Matches(contract.NativeAuthoredMaterialOwnerFamily)
                    && contract.NativeAuthoredMaterialOwnerFamily.OwnsNativeAuthoredMaterialContract(contract),
                    "Authored native vertex inheritance requires the complete class, input/owner policy and native selector snapshot.");
                var stages = receipt.Stages.Where(stage => stage.PassIndex == sourcePass && stage.Stage == "progVertex").ToArray();
                Require(stages.Length == 1, "Authored native vertex inheritance lost its exact complete camera-stage class.");
                var indices = new HashSet<int>(stages[0].ProgramIndices);
                selected = selected.Where(record => indices.Contains(Number(record, "m_BlobIndex"))).ToArray();
                Require(indices.SetEquals(selected.Select(record => Number(record, "m_BlobIndex"))),
                    "Authored native vertex inheritance lost a retained class candidate.");
            }
            else if (PreviewNativeVertexInputProof.FeatureStates(contract) is IReadOnlyDictionary<string, bool> featureStates)
            {
                var domain = new HashSet<string>(selected.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                selected = selected.Where(record => featureStates.All(state => !domain.Contains(state.Key)
                    || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
            }
            if (contract.OriginalSpiCaptureSourceSha256 != null)
            {
                var indices = new HashSet<int>(contract.CaptureVertexPrograms);
                selected = selected.Where(record => indices.Contains(Number(record, "m_BlobIndex"))).ToArray();
                Require(selected.Length == indices.Count && indices.SetEquals(selected.Select(record => Number(record, "m_BlobIndex"))),
                    "Native vertex input inheritance lost its exact proved capture vertex selection.");
            }
            if (selected.Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector)))
                throw new NotSupportedException("Native vertex input inheritance requires an exact non-object-instanced selected cohort.");
            Require(selected.Length > 0 && selected.Length <= 2048, "Native vertex input inheritance has no bounded selected vertex cohort.");
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false, failureContext: null);
            var blobs = layout.TargetPrograms.ToArray();
            Require(blobs.Length == report.OutputProgramCount, "Native vertex input program table differs from its exact report.");
            var nativeMonoCohorts = ValidateNativeMonoCohortAssociations(tree, report, legacy);
            var originalSpi = contract.NativeCameraExecutionArtifact as OriginalSpiStaticCameraArtifact;
            var originalSpiCapture = contract.PreparedNamedCaptureMaterial?.Prepared.Shader.OriginalSpiCamera;
            ShaderRuntimeRequirement[] originalSpiSources = null;
            if (originalSpi != null || originalSpiCapture != null || contract.OriginalSpiCaptureSourceSha256 != null)
            {
                if (originalSpi != null) originalSpi.ValidateSource(tree, report);
                else if (originalSpiCapture != null) originalSpiCapture.ValidateSource(tree, report);
                else Require(PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness))
                    == contract.OriginalSpiCaptureSourceSha256, "Native vertex inheritance lost its exact proved Original-SPI capture Shader.");
                originalSpiSources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
                Require(originalSpiSources.Length == report.StageConversions.Count
                    && originalSpiSources.All(requirement => requirement.SubShaderIndex == 0
                        && (originalSpi != null || requirement.PassIndex == sourcePass
                            || requirement.PassIndex == 2 && sourcePass == 1
                            && (originalSpiCapture?.ShadowPassSha256 != null || contract.Capture?.ShadowPassSha256 != null))),
                    "Native vertex input requires the complete independently replayed original-SPI source report.");
            }
            var sourceRequirements = report.RuntimeRequirements.Where(requirement => originalSpiSources == null && SelectedOriginalSource(requirement) != null
                && (nativeMonoCohorts == null || !IsRetainedOriginalSpsRequirement(requirement))).ToArray();
            Dictionary<Tuple<int, int, int, int>, ShaderRuntimeRequirement> sourceOccurrences = null;
            if (sourceRequirements.Length != 0)
            {
                Require(sourceRequirements.Length == report.StageConversions.Count,
                    "Native vertex input original source report coverage is incomplete.");
                if (sourceRequirements.Any(requirement => SelectedOriginalSource(requirement).CompatibilityOccurrence != null))
                    sourceOccurrences = ValidateOriginalSourceOccurrences(tree, report, sourceRequirements, legacy);
                else Require(report.OutputProgramCount - report.OriginalProgramCount == sourceRequirements.Length,
                    "Native vertex input original source append coverage is incomplete.");
            }
            var links = new List<object>(); var channels = new HashSet<int>();
            foreach (var added in selected)
            {
                token.ThrowIfCancellationRequested();
                int blob = Number(added, "m_BlobIndex"), conversion = blob - report.OriginalProgramCount;
                Require(conversion >= 0 && conversion < report.StageConversions.Count, "Native vertex input selected program has no append association.");
                var stage = report.StageConversions[conversion];
                Require(stage.Stage == "Vertex" && stage.StereoInstancing && stage.OriginalInputs != null,
                    "Native vertex input report does not describe the selected SPI vertex program.");
                int? sourceIndex = stage.OriginalProgramIndex;
                OriginalSpsSourceData associatedSource = null;
                if (nativeMonoCohorts != null)
                {
                    Require(nativeMonoCohorts.TryGetValue(Tuple.Create(0, sourcePass, 1, records.IndexOf(added)), out var cohort)
                        && contract.NativeMonoCohortView && cohort.TypedNativeFields
                        && cohort.CompatibilityProgramIndex == blob
                        && (!sourceIndex.HasValue || sourceIndex.Value == cohort.OriginalProgramIndex),
                        "Native vertex input typed MONO occurrence disagrees with its exact original/compatibility association.");
                    sourceIndex = cohort.OriginalProgramIndex;
                }
                if (sourceRequirements.Length != 0)
                {
                    ShaderRuntimeRequirement requirement;
                    if (sourceOccurrences != null)
                        Require(sourceOccurrences.TryGetValue(Tuple.Create(0, sourcePass, 1, records.IndexOf(added)), out requirement),
                            "Native vertex input selected occurrence has no exact original source association.");
                    else requirement = sourceRequirements[conversion];
                    associatedSource = SelectedOriginalSource(requirement);
                    Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == sourcePass
                        && associatedSource.Stage == 1 && associatedSource.StereoInstancing
                        && associatedSource.OriginalProgramIndex >= 0 && associatedSource.OriginalProgramIndex < report.OriginalProgramCount
                        && (!sourceIndex.HasValue || sourceIndex.Value == associatedSource.OriginalProgramIndex),
                        "Native vertex input typed source association disagrees with its selected pass, stage or program.");
                    sourceIndex = associatedSource.OriginalProgramIndex;
                }
                if (originalSpiSources != null)
                {
                    var requirement = originalSpiSources[conversion];
                    var source = requirement.OriginalSpiSource;
                    Require(requirement.PassIndex == sourcePass && source.Plan.Stage == 1 && source.Plan.Stereo && !source.Plan.BaseBuffer.HasValue
                        && !source.Plan.StructuredBufferRegister.HasValue && source.OriginalProgramIndex >= 0
                        && source.OriginalProgramIndex < report.OriginalProgramCount
                        && (!sourceIndex.HasValue || sourceIndex.Value == source.OriginalProgramIndex),
                        "Native vertex input lost its exact static original-SPI source program association.");
                    sourceIndex = source.OriginalProgramIndex;
                }
                string[] Features(AssetTypeValueField record, bool local = false) => (local
                    ? legacy ? Enumerable.Empty<AssetTypeValueField>() : Items(record, "m_LocalKeywordIndices")
                    : Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices")).Select(keyword => names[keyword.AsInt])
                    .Where(key => key != SupportContract.Keyword && key != "STEREO_INSTANCING_ON" && key != "UNITY_SINGLE_PASS_STEREO")
                    .OrderBy(key => key, StringComparer.Ordinal).ToArray();
                var originals = records.Where(record => Number(record, "m_BlobIndex") >= 0 && Number(record, "m_BlobIndex") < report.OriginalProgramCount
                    && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && (!sourceIndex.HasValue || Number(record, "m_BlobIndex") == sourceIndex.Value)
                    && Number(record, "m_GpuProgramType") == Number(added, "m_GpuProgramType")
                    && Number(record, "m_ShaderHardwareTier") == Number(added, "m_ShaderHardwareTier")
                    && Features(record).SequenceEqual(Features(added))
                    && Features(record, true).SequenceEqual(Features(added, true))).ToArray();
                var sourceGroups = originals.GroupBy(record => Number(record, "m_BlobIndex")).ToArray();
                if (sourceGroups.Length != 1) throw new NotSupportedException("Native vertex input source program association is absent or ambiguous.");
                var original = sourceGroups[0].First();
                Require(sourceGroups[0].All(record => record.WriteToByteArray(false).SequenceEqual(original.WriteToByteArray(false))),
                    "Native vertex input source occurrences disagree.");
                if (associatedSource != null)
                    Require(MatchesOriginalSourceRecord(original, added, names, legacy, associatedSource),
                        "Native vertex input exact original source metadata differs from its selected occurrence.");
                long originalRequirements = Convert.ToInt64(Get(original, "m_ShaderRequirements").AsObject);
                bool generatedEye = originalSpi != null && originalSpi.OriginalSpiExecutionProof(contract.PassIndex).ProjectsDepthVertex(blob);
                long expectedRequirements = originalSpiSources == null ? originalRequirements | 1L << 11 | 1L << 21
                    : generatedEye ? originalRequirements | 1L << 21 : originalRequirements;
                Require(Convert.ToInt64(Get(added, "m_ShaderRequirements").AsObject) == expectedRequirements,
                    "Native vertex input source/selected Shader requirements disagree.");
                channels.UnionWith(NativeVertexInputAbi.ReadChannelMap(original, added, stage, legacyChannels));
                int sourceBlob = Number(original, "m_BlobIndex");
                byte[] Dxbc(AssetTypeValueField record)
                {
                    var envelope = ShaderMetadataAccess.ParseProgram(blobs[Number(record, "m_BlobIndex")], failureContext: null);
                    Require(Convert.ToInt32(envelope.ProgramType) == Number(record, "m_GpuProgramType"),
                        "Native vertex input program envelope differs from its selected metadata type.");
                    return envelope.Dxbc;
                }
                var sourceBytes = Dxbc(original); var addedBytes = Dxbc(added);
                string sourceHash = NativeVertexInputAbi.Hash(sourceBytes), addedHash = NativeVertexInputAbi.Hash(addedBytes);
                Require((stage.OriginalProgramSha256 == null || stage.OriginalProgramSha256 == sourceHash)
                    && (stage.OutputProgramSha256 == null || stage.OutputProgramSha256 == addedHash),
                    "Native vertex input report hashes differ from the actual source/selected programs.");
                var abi = originalSpiSources == null || generatedEye ? NativeVertexInputAbi.Prove(sourceBytes, addedBytes, stage)
                    : NativeVertexInputAbi.ProveOriginalSpi(sourceBytes, addedBytes, stage);
                links.Add(new Dictionary<string, object>
                {
                    ["OriginalBlobIndex"] = sourceBlob, ["SelectedSpiBlobIndex"] = blob,
                    ["SourceOrdinaryPass"] = sourcePass, ["DerivativeOrdinaryPass"] = contract.PassIndex,
                    ["OriginalDxbcSha256"] = sourceHash, ["SelectedSpiDxbcSha256"] = addedHash,
                    ["SerializedChannelMapSha256"] = NativeVertexInputAbi.Hash(Get(original, "m_Channels").WriteToByteArray(false)),
                    ["SerializedChannelEncoding"] = legacyChannels ? "Unity2017 source channels and target semantics" : "Current source channels and target semantics",
                    ["VertexInputAbi"] = abi
                });
            }
            Require(channels.SetEquals(contract.Channels), "Native vertex input certificate does not cover the complete selected channel union.");
            return new PreviewNativeVertexInputProof(contract, links.ToArray(), assets.file.Metadata.UnityVersion,
                NativeVertexInputAbi.Hash(tree.WriteToByteArray(false)));
        }

        private static int NativeVertexInputSourcePass(AssetTypeValueField[] passes, bool bigEndian, PreviewMonoShaderContract contract)
        {
            var capture = contract.Capture;
            var camera = contract.NativeCameraExecutionArtifact ?? contract.TypedCameraMaterialGroups?.Artifact;
            int sourcePass = capture?.SourceOrdinaryPass ?? (camera == null ? contract.PassIndex : camera.SourcePassIndex(contract.PassIndex));
            Require(sourcePass >= 0 && sourcePass < passes.Length, "Native vertex input source pass is absent.");
            if (capture == null) return sourcePass;
            Require(capture.SourceCapturePass >= 0 && capture.SourceCapturePass < sourcePass
                && capture.DerivativeOrdinaryPass == contract.PassIndex
                && passes.All(pass => Number(pass, "m_Type") == 0 || Number(pass, "m_Type") == 2)
                && passes.Take(sourcePass).Count(pass => Number(pass, "m_Type") == 0) == contract.PassIndex
                && passes.Count(pass => Number(pass, "m_Type") == 0) == contract.PrimaryPassCount
                && Enumerable.Range(0, sourcePass).Where(index => Number(passes[index], "m_Type") == 2).DefaultIfEmpty(-1).Last() == capture.SourceCapturePass,
                "Native vertex input capture source-to-derivative pass mapping differs from its exact contract.");
            var sourceCapture = passes[capture.SourceCapturePass];
            string texture = Get(sourceCapture, "m_TextureName").AsString;
            Require(Number(sourceCapture, "m_Type") == 2 && Number(sourceCapture, "m_ProgramMask") == 0
                && new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                    .All(stage => Items(Get(sourceCapture, stage), "m_SubPrograms").Count == 0)
                && capture.Named == !string.IsNullOrEmpty(texture)
                && capture.TextureName == (string.IsNullOrEmpty(texture) ? "_GrabTexture" : texture)
                && NativeVertexInputAbi.Hash(sourceCapture.WriteToByteArray(bigEndian)) == capture.CapturePassSha256
                && NativeVertexInputAbi.Hash(passes[sourcePass].WriteToByteArray(bigEndian)) == capture.OrdinaryPassSha256,
                "Native vertex input capture or ordinary source record differs from its exact lineage hashes.");
            bool consumesCapture = false;
            foreach (var input in contract.Textures)
            {
                if (input.Name != capture.TextureName) continue;
                Require(input.Dimension == capture.TextureDimension,
                    "Native vertex input capture dimension differs from the exact consumed texture contract.");
                consumesCapture = true;
            }
            Require(capture.TextureDimension == 2
                    ? consumesCapture || capture.Named || contract.HasVerifiedCaptureConsumerInFamily
                    : capture.TextureDimension == 5 && consumesCapture,
                "Native vertex input capture dimension differs from the exact consumed texture contract.");
            return sourcePass;
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>True when a selected source vertex channel map requires the original Normal attribute.</summary>
        /// <remarks>This is metadata demand, not an input-value provider or a native rendering qualification.</remarks>
        public bool RequiresOriginalNormalChannel => Contracts.Any(contract => contract.Channels.Contains(1));

        /// <summary>True when a selected source vertex channel map requires the original Tangent attribute.</summary>
        /// <remarks>This describes exact metadata demand; it supplies no vertex value or rendering admission.</remarks>
        public bool RequiresOriginalTangentChannel => Contracts.Any(contract => contract.Channels.Contains(2));
    }

    internal static partial class NativeVertexInputAbi
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        internal static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        internal static object[] Sequence(object value) => ((IEnumerable)value).Cast<object>().ToArray();
        internal static object Member(object value, string name) => value.GetType().GetField(name, Flags)?.GetValue(value) ?? value.GetType().GetProperty(name, Flags)?.GetValue(value);
        private static int Number(object value, string name) => Convert.ToInt32(Member(value, name));
        internal static object Invoke(Assembly assembly, string type, string method, params object[] arguments)
        {
            try { return assembly.GetType(type, true).GetMethod(method, Flags).Invoke(null, arguments); }
            catch (TargetInvocationException error) when (error.InnerException != null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }
        private sealed class Program
        {
            internal object[] Inputs, Instructions;
            internal uint Version;
        }
        private static Program Read(byte[] bytes)
        {
            var validation = D3D11ProgramValidator.Validate(bytes);
            if (!validation.Success)
            {
                string reason = "Native vertex input DXBC validation: " + string.Join("; ", validation.Diagnostics);
                if (validation.RejectionKind == ProgramRejectionKind.Unsupported) throw new NotSupportedException(reason);
                throw new InvalidDataException(reason);
            }
            var core = typeof(D3D11ProgramValidator).Assembly;
            var sections = Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "ParseContainer", bytes));
            var code = sections.Single(section => (string)Member(section, "Tag") == "SHDR" || (string)Member(section, "Tag") == "SHEX");
            var shader = Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeShader", Member(code, "Data"));
            return new Program { Version = Convert.ToUInt32(Member(shader, "Version")), Instructions = Sequence(Member(shader, "Instructions")),
                Inputs = Sequence(Invoke(core, "ShaderConversion.Core.DxbcFormat", "DecodeSignature", Member(sections.Single(section => (string)Member(section, "Tag") == "ISGN"), "Data"))) };
        }
        private static string Signature(object input) => (string)Member(input, "Name") + ":" + Member(input, "SemanticIndex") + ":" + Member(input, "SystemValue")
            + ":" + Member(input, "ComponentType") + ":" + Member(input, "Register") + ":" + Member(input, "Mask") + ":" + Member(input, "UsedMask");
        private static bool InputDeclaration(object instruction) => Number(instruction, "Opcode") >= 95 && Number(instruction, "Opcode") <= 97;
        private static string Words(object value) => string.Join(",", (uint[])Member(value, "Words"));
        internal static bool TargetMatches(int target, string semantic, uint index)
            => TargetMatches(target, semantic, index, false);
        internal static bool UsesLegacyChannels(string version)
            => version != null && (version.StartsWith("2017.3.", StringComparison.Ordinal) || version.StartsWith("2017.4.", StringComparison.Ordinal));
        internal static int LegacyTarget(int source)
            => source == 0 ? 0 : source == 1 ? 2 : source == 2 ? 1 : source == 7 ? 3 : source >= 3 && source <= 6 ? source + 1 : -1;
        internal static bool TargetMatches(int target, string semantic, uint index, bool legacyChannels)
        {
            // Unity2017 predates the source-channel reorder and uses COLOR/NORMAL/
            // TANGENT at target1/2/3, with TEXCOORD0 beginning at4. These are metadata
            // interpretations only; source/added maps and every program stay byte-identical.
            string name = legacyChannels
                ? target == 0 ? "POSITION" : target == 1 ? "COLOR" : target == 2 ? "NORMAL" : target == 3 ? "TANGENT" : "TEXCOORD"
                : target == 0 ? "POSITION" : target == 1 ? "NORMAL" : target == 2 ? "TANGENT" : target == 3 ? "COLOR" : "TEXCOORD";
            int textureStart = legacyChannels ? 4 : 5;
            return semantic.Equals(name, StringComparison.OrdinalIgnoreCase) && index == (target >= textureStart ? (uint)(target - textureStart) : 0);
        }
        private static IEnumerable<object> Walk(object operand)
        {
            yield return operand;
            foreach (var index in Sequence(Member(operand, "Indices")))
                if (Member(index, "Relative") is object relative) foreach (var nested in Walk(relative)) yield return nested;
        }
        private static bool ReferencesInput(object instruction, uint register)
            => Sequence(Member(instruction, "Operands")).SelectMany(Walk).Where(operand => Number(operand, "Kind") == 1)
                .Any(operand =>
                {
                    var indices = Sequence(Member(operand, "Indices"));
                    return indices.Length != 1 || Member(indices[0], "Relative") != null
                        || Convert.ToUInt32(Member(indices[0], "Immediate")) == register;
                });
        internal static int[] ReadChannelMap(AssetTypeValueField original, AssetTypeValueField added,
            StageConversionReport stage, bool legacyChannels)
        {
            PreviewMonoShaderContract.Require(PreviewMonoShaderContract.Get(original, "m_Channels").WriteToByteArray(false).SequenceEqual(PreviewMonoShaderContract.Get(added, "m_Channels").WriteToByteArray(false)),
                "Native vertex input source/selected serialized channel maps differ.");
            var maps = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(original, "m_Channels"), "m_Channels");
            PreviewMonoShaderContract.Require(maps.Select(map => PreviewMonoShaderContract.Number(map, "source")).Distinct().Count() == maps.Count
                && maps.Select(map => PreviewMonoShaderContract.Number(map, "target")).Distinct().Count() == maps.Count,
                "Native vertex input channel map has duplicate source or target entries.");
            var channels = new HashSet<int>();
            foreach (var channel in maps)
            {
                int source = PreviewMonoShaderContract.Number(channel, "source"), target = PreviewMonoShaderContract.Number(channel, "target");
                if (source < 0 || source > (legacyChannels ? 7 : 11)
                    || (legacyChannels ? target < 0 || target > 7 : !(target >= 0 && target <= 3 || target >= 5 && target <= 12)))
                    throw new NotSupportedException("Native vertex input inheritance has an unknown serialized channel encoding.");
                PreviewMonoShaderContract.Require(!legacyChannels || target == NativeVertexInputAbi.LegacyTarget(source),
                    "Legacy native vertex channel source and target semantics disagree.");
                channels.Add(source);
            }
            foreach (var input in stage.OriginalInputs.Where(input => input.ConsumedMask != 0 && input.SystemValue == 0))
                PreviewMonoShaderContract.Require(maps.Count(map => NativeVertexInputAbi.TargetMatches(PreviewMonoShaderContract.Number(map, "target"), input.Semantic, input.SemanticIndex, legacyChannels)) == 1,
                    "Native particle consumed input has no unique serialized source channel.");
            return channels.OrderBy(value => value).ToArray();
        }

        private enum EyeInputLineage { Appended, OriginalSpi, RetainedMono, ActivatedInstanceTail }
        internal static object Prove(byte[] sourceBytes, byte[] selectedBytes, StageConversionReport report)
            => ProveCore(sourceBytes, selectedBytes, report, EyeInputLineage.Appended);
        internal static object ProveOriginalSpi(byte[] sourceBytes, byte[] selectedBytes, StageConversionReport report)
            => ProveCore(sourceBytes, selectedBytes, report, EyeInputLineage.OriginalSpi);
        internal static object ProveRetainedMono(byte[] sourceBytes, byte[] selectedBytes, PreparedMonoCaptureOccurrence occurrence)
        {
            if (occurrence == null || occurrence.Stage != 1 || occurrence.SourcePlan.Stage != 1 || occurrence.SourcePlan.Stereo
                || occurrence.SourcePlan.BaseBuffer.HasValue || occurrence.SourcePlan.StructuredBufferRegister.HasValue
                || occurrence.SourcePlan.Buffers.Any(bank => bank.ElementStrideRows != 0)
                || Hash(sourceBytes) != occurrence.DxbcSha256 || Hash(selectedBytes) != occurrence.DxbcSha256)
                throw new InvalidDataException("Retained-MONO vertex ABI requires its exact authenticated non-object source occurrence and unchanged DXBC.");
            return ProveCore(sourceBytes, selectedBytes, occurrence.SourceValidation, EyeInputLineage.RetainedMono);
        }
        private static object ProveCore(byte[] sourceBytes, byte[] selectedBytes, StageConversionReport report, EyeInputLineage lineage)
        {
            bool activateTail = lineage == EyeInputLineage.ActivatedInstanceTail;
            bool retainedEye = lineage == EyeInputLineage.OriginalSpi || activateTail;
            bool retainedMono = lineage == EyeInputLineage.RetainedMono;
            var source = Read(sourceBytes); var selected = Read(selectedBytes);
            if (source.Version >> 16 != 1 || selected.Version != source.Version || report.VersionToken != source.Version)
                throw new InvalidDataException("Native vertex input source/selected vertex versions differ.");
            int eyeRegister = report.EyeInputRegister;
            if (retainedEye)
            {
                var originalEyes = source.Inputs.Where(input => Number(input, "SystemValue") == 8
                    && ((string)Member(input, "Name")).Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (originalEyes.Length != 1)
                    throw new InvalidDataException("Native vertex input lost its original SPI instance-eye input.");
                eyeRegister = Number(originalEyes[0], "Register");
                if (source.Inputs.Count(input => Number(input, "Register") == eyeRegister) != 1
                    || report.EyeInputRegister >= 0 && report.EyeInputRegister != eyeRegister)
                    throw new InvalidDataException("Native vertex input original SPI eye register differs from its source signature or report.");
            }
            var systems = source.Inputs.Where(input => Number(input, "SystemValue") != 0
                || ((string)Member(input, "Name")).StartsWith("SV_", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (systems.Any(input => !(Number(input, "SystemValue") == 6
                    && ((string)Member(input, "Name")).Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase)
                    && Number(input, "UsedMask") == 0
                    || retainedEye && Number(input, "SystemValue") == 8
                        && ((string)Member(input, "Name")).Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                        && Number(input, "Register") == eyeRegister)
                || Number(input, "SemanticIndex") != 0 || Number(input, "ComponentType") != 1
                || Number(input, "Mask") != 1 || Convert.ToUInt32(Member(input, "Register")) >= 32))
                throw new NotSupportedException("Native vertex input inheritance has an original system input outside its selected eye-lineage proof.");
            // A signature-only VertexID requires no generated value. Its original row
            // stays intact, and neither executable may declare or address its register.
            foreach (var input in systems.Where(input => Number(input, "SystemValue") == 6))
            {
                uint register = Convert.ToUInt32(Member(input, "Register"));
                if (source.Inputs.Count(peer => Convert.ToUInt32(Member(peer, "Register")) == register) != 1
                    || source.Instructions.Any(instruction => ReferencesInput(instruction, register))
                    || selected.Instructions.Any(instruction => ReferencesInput(instruction, register)))
                    throw new NotSupportedException("Native vertex input inherited VertexID must remain signature-only and unreferenced.");
            }
            if (source.Inputs.GroupBy(input => (string)Member(input, "Name") + ":" + Member(input, "SemanticIndex"), StringComparer.OrdinalIgnoreCase)
                .Any(group => group.Count() != 1))
                throw new InvalidDataException("Native vertex input source signature has duplicate rows.");
            var eye = selected.Inputs.Where(input => Number(input, "SystemValue") == 8
                && (string)Member(input, "Name") == "SV_InstanceID").ToArray();
            if (retainedMono ? eye.Length != 0 : eye.Length != 1 || (string)Member(eye[0], "Name") != "SV_InstanceID" || Number(eye[0], "SemanticIndex") != 0
                || Number(eye[0], "SystemValue") != 8 || Number(eye[0], "ComponentType") != 1
                || Number(eye[0], "Mask") != 1 || Number(eye[0], "Register") != eyeRegister)
                throw new NotSupportedException("Native vertex input inheritance permits only the validated instance-eye input.");
            if (!retainedEye && !retainedMono && source.Inputs.Any(input => Number(input, "Register") == eyeRegister))
                throw new InvalidDataException("Native particle appended eye input aliases an original input register.");
            var inherited = retainedEye || retainedMono ? selected.Inputs : selected.Inputs.Where(input => !ReferenceEquals(input, eye[0])).ToArray();
            // A proved static first-eye rewrite can activate the final, signature-only
            // instance ID. Its register stays fixed. No user declaration or read may change.
            if (source.Inputs.Length != inherited.Length || report.OriginalInputs.Count != source.Inputs.Length
                || report.OriginalInstructionCount != source.Instructions.Length)
                throw new InvalidDataException("Native vertex input source report coverage differs from the actual program.");
            if (activateTail)
            {
                var tail = report.OriginalInputs[report.OriginalInputs.Count - 1];
                if (tail.SystemValue != 8 || tail.UsedMask != 0 || report.EyeInputRegister != eyeRegister
                    || source.Instructions.Any(instruction => ReferencesInput(instruction, (uint)eyeRegister)))
                    throw new InvalidDataException("Static first-eye conversion requires an unused instance input at the same final register.");
            }
            bool Matches(object input, StageInput fact, int usedMask)
                => fact.Semantic == (string)Member(input, "Name") && fact.SemanticIndex == Convert.ToUInt32(Member(input, "SemanticIndex"))
                    && fact.SystemValue == Convert.ToUInt32(Member(input, "SystemValue")) && fact.ComponentType == Convert.ToUInt32(Member(input, "ComponentType"))
                    && fact.Register == Convert.ToUInt32(Member(input, "Register")) && fact.SignatureMask == Number(input, "Mask")
                    && usedMask == Number(input, "UsedMask");
            for (int index = 0; index < source.Inputs.Length; index++)
            {
                var fact = report.OriginalInputs[index];
                if (!Matches(source.Inputs[index], fact, fact.UsedMask))
                    throw new InvalidDataException("Native vertex input source report signature differs from the actual program.");
                int selectedMask = activateTail && index == inherited.Length - 1 ? 1 : fact.UsedMask;
                if (!Matches(inherited[index], fact, selectedMask))
                    throw new InvalidDataException("Native vertex input source/selected user signatures differ.");
                var declarationsForInput = source.Instructions.Where(InputDeclaration).Where(instruction => Sequence(Member(instruction, "Operands"))
                    .Any(operand => Number(operand, "Kind") == 1 && Sequence(Member(operand, "Indices")).Length == 1
                        && Member(Sequence(Member(operand, "Indices"))[0], "Relative") == null
                        && Convert.ToUInt32(Member(Sequence(Member(operand, "Indices"))[0], "Immediate")) == fact.Register)).ToArray();
                int declarationMask = declarationsForInput.Aggregate(0, (mask, instruction) => mask | Number(Sequence(Member(instruction, "Operands"))[0], "Components"));
                int opcode = retainedEye && fact.SystemValue == 8 ? 96 : 95;
                if (declarationsForInput.Length > 1 || declarationsForInput.Any(instruction => Number(instruction, "Opcode") != opcode
                    || opcode == 96 && !((uint[])Member(instruction, "Suffix")).SequenceEqual(new[] { 8u }))
                    || (declarationMask & fact.SignatureMask) != fact.DeclaredMask
                    || (fact.ConsumedMask & ~fact.DeclaredMask) != 0)
                    throw new InvalidDataException("Native vertex input source declarations differ from the report's declared/consumed lanes.");
            }
            var declarations = selected.Instructions.Where(InputDeclaration).ToArray();
            var eyeDeclarations = declarations.Where(instruction => Sequence(Member(instruction, "Operands")).Any(operand =>
                Number(operand, "Kind") == 1 && Sequence(Member(operand, "Indices")).Length == 1
                    && Convert.ToUInt32(Member(Sequence(Member(operand, "Indices"))[0], "Immediate")) == eyeRegister)).ToArray();
            if (!retainedMono && (eyeDeclarations.Length != 1 || Number(eyeDeclarations[0], "Opcode") != 96
                || !((uint[])Member(eyeDeclarations[0], "Suffix")).SequenceEqual(new[] { 8u })))
                throw new InvalidDataException("Native vertex input eye declaration differs from its signature.");
            var inheritedDeclarations = lineage == EyeInputLineage.OriginalSpi || retainedMono
                ? declarations : declarations.Except(eyeDeclarations);
            if (!source.Instructions.Where(InputDeclaration).Select(Words).SequenceEqual(inheritedDeclarations.Select(Words)))
                throw new InvalidDataException("Native vertex input source/selected user declarations differ.");
            string[] Reads(Program program, bool omitEye) => program.Instructions.Where(instruction => !InputDeclaration(instruction))
                .Where(instruction => !(bool)Invoke(typeof(D3D11ProgramValidator).Assembly, "ShaderConversion.Core.DxbcFormat", "IsDeclaration", Number(instruction, "Opcode")))
                .SelectMany(instruction => Sequence(Member(instruction, "Operands"))).SelectMany(Walk).Where(operand => Number(operand, "Kind") == 1)
                .Where(operand => !omitEye || Sequence(Member(operand, "Indices")).Length != 1
                    || Convert.ToUInt32(Member(Sequence(Member(operand, "Indices"))[0], "Immediate")) != eyeRegister)
                .Select(Words).OrderBy(words => words, StringComparer.Ordinal).ToArray();
            if (!Reads(source, retainedEye).SequenceEqual(Reads(selected, !retainedMono)))
                throw new InvalidDataException("Native vertex input source/selected executable user input reads differ.");
            var evidence = new Dictionary<string, object> { ["OriginalUserSignatures"] = source.Inputs.Where(input => Number(input, "SystemValue") == 0).Select(Signature).ToArray(),
                ["RetainedUnusedSystemSignatures"] = systems.Where(input => Number(input, "SystemValue") == 6).Select(Signature).ToArray(),
                ["EyeInputLineage"] = lineage.ToString(),
                ["UserDeclarationsPreserved"] = true, ["ExecutableUserInputOperandsPreserved"] = true,
                [retainedMono ? "NoSystemEyeInputAddedOrRetained" : retainedEye ? "OriginalSystemEyeRegister" : "AppendedSystemEyeRegister"] = retainedMono ? (object)true : eyeRegister };
            return evidence;
        }
    }
}
