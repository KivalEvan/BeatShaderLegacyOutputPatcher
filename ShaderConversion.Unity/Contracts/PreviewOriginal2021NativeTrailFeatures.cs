using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace ShaderConversion.Unity
{
    // This is selected-cohort evidence, never whole-Shader absence of instance programs.
    internal sealed class PreviewOriginal2021NativeTrailCohort
    {
        private readonly ShaderConversionReport report;
        private readonly string sourceShaderSha256;
        private readonly IReadOnlyDictionary<string, bool> states;
        internal PreviewOriginal2021NativeTrailCohort(ShaderConversionReport report, string sourceShaderSha256,
            IReadOnlyDictionary<string, bool> states)
        {
            this.report = report; this.sourceShaderSha256 = sourceShaderSha256;
            this.states = new ReadOnlyDictionary<string, bool>(states.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        }

        internal void RequireScheduling(PreviewNativeSchedulingReceipt receipt, PreviewMonoShaderContract contract)
        {
            if (!ReferenceEquals(contract.Report, report) || receipt.SourceShaderSha256 != sourceShaderSha256
                || receipt.SerializedFile != report.SerializedFile || receipt.ShaderPathId != report.ShaderPathId
                || !MatchesSelectedContract(contract))
                throw new InvalidDataException("Original-2021 native trail scheduling differs from its exact source Shader, report or selected non-instanced cohort.");
        }

        internal bool MatchesSelectedContract(PreviewMonoShaderContract contract)
            => ReferenceEquals(contract.Report, report) && contract.Original2021DiagnosticView
                && contract.Capture == null && contract.IsSoleUntaggedPrimaryPass && contract.PassIndex == 0
                && contract.HasNonInstancedViewer && PreviewNativeParticleProfiles.TrailOnly(contract)
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing
                    || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal) || buffer.Name == "UnityDrawCallInfo")
                && contract.MaterialPassSelection?.Original2021Features == true
                && contract.MaterialPassSelection.RetainsSourceInstancingCapability
                && states.Count == contract.MaterialPassSelection.States.Count
                && states.All(pair => contract.MaterialPassSelection.States.TryGetValue(pair.Key, out var value) && value == pair.Value)
                && !states.Any(pair => pair.Value && IsObjectInstancingFeature(pair.Key));

        internal static void RequireEmitter(bool trailOnly)
        {
            // Unity 6000.3 particle GPU instancing requires Mesh mode. None-mode
            // emits only the separately owned trail, retaining the authored capability flag.
            if (!trailOnly)
                throw new NotSupportedException("The selected Original-2021 native trail requires its actual enabled None-mode trail slot; Mesh and particle-body delivery remain unsupported.");
        }

        internal static void RequireEmitterState(bool trailOnly, bool gpuInstancing, bool originalGpuInstancing)
        {
            if (gpuInstancing != originalGpuInstancing)
                throw new NotSupportedException("The original selected trail emitter GPU-instancing flag changed before submission.");
            RequireEmitter(trailOnly);
        }

        internal static bool IsObjectInstancingFeature(string name)
            => name == "INSTANCING_ON" || name == "PROCEDURAL_INSTANCING_ON" || name == "DOTS_INSTANCING_ON";
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewOriginal2021NativeTrailCohort Original2021NativeTrailCohort;
        internal bool HasSelectedOriginal2021NativeTrailCapability => NativeScheduling != null
            && Original2021NativeTrailCohort != null && Original2021NativeTrailCohort.MatchesSelectedContract(this);

        /// <summary>Reads an explicit non-instanced Original-2021 native trail feature family without claiming absence of other Shader variants.</summary>
        /// <param name="convertedArtifactBytes">Complete converted source archive retaining every original program, selector and instance-bank obligation.</param>
        /// <param name="report">Exact converted report for a sole untagged primary trail pass.</param>
        /// <returns>A family requiring exact stored/native Material ownership, effective feature states and unchanged source capability.</returns>
        /// <remarks>ResolveOriginal2021Features selects only a complete non-instanced stage pair. Compose the resulting set with WithOriginal2021NativeScheduling
        /// and the exact private-Shader receipt. Native registration additionally requires a None-mode trail emitter whose actual render mode stays None and trail slot stays enabled; its authored GPU-instancing flag is retained.
        /// Unity 6000.3 particle GPU instancing requires Mesh mode; this route supplies no particle body or GPU instance producer.
        /// Source flags, selectors, programs and streams are unchanged; no original object-instance producer is supplied.</remarks>
        /// <exception cref="ArgumentNullException">Either input is absent.</exception>
        /// <exception cref="InvalidDataException">Source links, native layout, selector domain or trail topology disagree.</exception>
        /// <exception cref="NotSupportedException">A selected cohort needs an unsupported original provider.</exception>
        public static PreviewMaterialPassFamily ReadOriginal2021NativeTrailFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            return WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                var metadata = Preview2021PlayerProgramReader.ReadFeatureFamily(tree, report);
                var supported = metadata.States.Where(state => !state.Any(pair => pair.Value
                    && (PreviewOriginal2021NativeTrailCohort.IsObjectInstancingFeature(pair.Key) || pair.Key == "VERTEXLIGHT_ON"))).ToArray();
                Require(supported.Length != 0, "Original-2021 native trails have no complete supported non-instanced cohort.");
                foreach (var state in supported) ReadOriginal2021NativeTrailTree(tree, report, state);
                return new PreviewMaterialPassFamily(convertedArtifactBytes, report, new[] { metadata.PassIndex }, metadata.Features,
                    Array.Empty<string>(), retainOriginalInstancingCapability: true, original2021Features: true,
                    keywordOverridability: metadata.KeywordOverridability, original2021NativeTrail: true);
            }, original2021Player: true);
        }

        internal static PreviewMonoShaderContract[] ReadOriginal2021NativeTrailPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var metadata = Preview2021PlayerProgramReader.ReadFeatureFamily(tree, report);
                Require(states != null && new HashSet<string>(metadata.Features, StringComparer.Ordinal).SetEquals(states.Keys),
                    "Original-2021 native trails require the complete explicit feature domain.");
                var contract = ReadOriginal2021NativeTrailTree(tree, report, states);
                contract.Original2021NativeTrailCohort = new PreviewOriginal2021NativeTrailCohort(report,
                    PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)), states);
                ReadStoredNullTextureOwners(contract, tree, assets, manager);
                return new[] { contract };
            }, original2021Player: true);

        private static PreviewMonoShaderContract ReadOriginal2021NativeTrailTree(AssetsTools.NET.AssetTypeValueField tree,
            ShaderConversionReport report, IReadOnlyDictionary<string, bool> states)
        {
            Require(states != null && !states.Any(pair => pair.Value && PreviewOriginal2021NativeTrailCohort.IsObjectInstancingFeature(pair.Key)),
                "Original-2021 native trails cannot select original object-instanced execution.");
            var contract = ReadPlayerTree(tree, report, states);
            Require(contract.Original2021DiagnosticView && contract.PassIndex == 0 && contract.IsSoleUntaggedPrimaryPass
                && PreviewNativeParticleProfiles.TrailOnly(contract)
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing
                    || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal) || buffer.Name == "UnityDrawCallInfo"),
                "Original-2021 native trails require an exact sole untagged non-instanced stage pair and native matrix prefix.");
            return contract;
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private readonly bool original2021NativeTrail;
    }
}
