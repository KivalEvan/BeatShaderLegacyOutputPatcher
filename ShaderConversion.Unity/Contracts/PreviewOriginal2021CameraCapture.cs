using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal static bool IsOriginal2021CaptureRequirement(ShaderRuntimeRequirement requirement)
            => requirement.Kind == "NamedGrabPass" || requirement.Kind == "UnnamedGrabPass" || requirement.Kind == "PerObjectGrabPass"
                || requirement.Kind == "OriginalPerObjectPackedCapture";

        /// <summary>Reads a named Original-2021 player capture producer whose complete scheduled graph has no target or texel-size consumer.</summary>
        /// <param name="bytes">Exact full converted graph archive; original bytes are unchanged.</param>
        /// <param name="report">The same report object retained by the supplied graph.</param>
        /// <param name="graph">Complete immutable converted graph defining the scheduled Shader/name scope. Keep reports unchanged.</param>
        /// <returns>A selector-guarded current-camera capture family with exact native Material ownership still required.</returns>
        /// <remarks>The current camera copy, eye packing, UV origin, first-use lifetime and native pass projection use the existing capture service.
        /// No original capture shape or sampled-resource delivery is inferred. Other graph shaders must retain their independently validated routes;
        /// host-global publication and host consumers remain outside this controlled preview contract.</remarks>
        /// <exception cref="ArgumentNullException">An input or complete graph is absent.</exception>
        /// <exception cref="InvalidDataException">Report/archive identity, complete source links, capture lineage or stored input ownership differs.</exception>
        /// <exception cref="NotSupportedException">A target is consumed, the topology is unsupported, or a selected source input lacks a real provider.</exception>
        public static PreviewMaterialPassFamily ReadOriginal2021CameraCaptureFamily(byte[] bytes, ShaderConversionReport report,
            OriginalUnadmittedShaderGraphResult graph)
            => ReadOriginal2021CameraCaptureFamily(bytes, report, PreviewOriginalCaptureScope.Read(graph), null);

        internal static PreviewMaterialPassFamily ReadOriginal2021CameraCaptureFamily(byte[] bytes, ShaderConversionReport report,
            PreviewOriginalCaptureScope scope, PreviewMaterialArtifactSnapshot snapshot)
        {
            var source = ReadOriginal2021CameraCapture(bytes, report, null, scope);
            return new PreviewMaterialPassFamily(bytes, report, source.Item1.Select(contract => contract.Capture.SourceOrdinaryPass).ToArray(),
                source.Item2.Features, source.Item1.SelectMany(contract => contract.Capture.StoredUnexposedInputs).Distinct(StringComparer.Ordinal).ToArray(),
                cameraCapture: true, snapshot: snapshot, original2021Features: true, keywordOverridability: source.Item2.KeywordOverridability,
                original2021CaptureScope: scope);
        }

        internal static PreviewMonoShaderContract[] ReadOriginal2021CameraCapturePasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, PreviewOriginalCaptureScope scope)
            => ReadOriginal2021CameraCapture(bytes, report, states, scope).Item1;

        private static void RequireOriginal2021CaptureStoredInputs(string binding, AssetTypeValueField tree,
            AssetsFileInstance assets, AssetsManager manager, ShaderConversionReport report)
        {
            var declared = new HashSet<string>(Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
            foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Material))
            {
                var material = manager.GetBaseField(assets, info); var shader = Get(material, "m_Shader");
                if (Number(shader, "m_FileID") != 0 || Get(shader, "m_PathID").AsLong != report.ShaderPathId) continue;
                var saved = Get(material, "m_SavedProperties");
                foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    foreach (var entry in Items(saved, bank))
                    {
                        string name = Get(entry, "first").AsString;
                        Require(name != binding && name != binding + "_TexelSize", "An authored capture override cannot be replaced.");
                        Require(name != "_CameraDepthTexture" || declared.Contains(name), "An authored depth override requires its original producer.");
                    }
            }
        }

        private static Tuple<PreviewMonoShaderContract[], Preview2021PlayerProgramReader.FeatureFamily> ReadOriginal2021CameraCapture(
            byte[] bytes, ShaderConversionReport report, IReadOnlyDictionary<string, bool> selectedStates, PreviewOriginalCaptureScope scope)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (scope == null || !report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null))
                throw new NotSupportedException("Original-2021 capture needs its complete immutable graph consumer scope.");
            scope.RequireArtifact(bytes, report);
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                var passes = Items(subs[0], "m_Passes");
                var requirements = report.RuntimeRequirements.Where(IsOriginal2021CaptureRequirement).ToArray();
                Require(passes.Count >= 2 && passes.Count <= 64 && Number(passes[0], "m_Type") == 2
                    && passes.Skip(1).All(pass => Number(pass, "m_Type") == 0)
                    && requirements.Length == 1 && requirements[0].Kind == "NamedGrabPass"
                    && requirements[0].SubShaderIndex == 0 && requirements[0].PassIndex == 0
                    && !string.IsNullOrEmpty(Get(passes[0], "m_TextureName").AsString)
                    && requirements[0].BindingName == Get(passes[0], "m_TextureName").AsString,
                    "Original-2021 capture needs one exact initial named producer followed by ordinary passes.");
                Require(Number(passes[0], "m_ProgramMask") == 0 && passes[0].Children.Where(field => field.FieldName.StartsWith("prog", StringComparison.Ordinal))
                    .All(stage => Items(stage, "m_SubPrograms").Count == 0
                        && Items(stage, "m_PlayerSubPrograms").All(bucket => Items(bucket, "Array").Count == 0)),
                    "Original-2021 capture removal cannot discard any editor or player program.");
                RequireOriginal2021CaptureStoredInputs(requirements[0].BindingName, tree, assets, manager, report);
                var metadata = Preview2021PlayerProgramReader.ReadFeatureFamily(tree, report);
                Require(metadata.PassIndex > 0 && metadata.PassIndex < passes.Count, "Original-2021 capture has no exact ordinary camera continuation.");
                var capture = new PreviewCameraCapturePlan(requirements[0].BindingName, true, 0, metadata.PassIndex, metadata.PassIndex - 1,
                    PreviewCameraCaptureArtifact.Hash(passes[0].WriteToByteArray(assets.file.Header.Endianness)),
                    PreviewCameraCaptureArtifact.Hash(passes[metadata.PassIndex].WriteToByteArray(assets.file.Header.Endianness)));
                var states = selectedStates == null ? metadata.States.Where(state => !state.Any(feature => feature.Value
                    && (feature.Key == "INSTANCING_ON" || feature.Key == "PROCEDURAL_INSTANCING_ON" || feature.Key == "DOTS_INSTANCING_ON"
                        || feature.Key == "VERTEXLIGHT_ON"))).ToArray() : new[] { selectedStates };
                Require(states.Length != 0, "Original-2021 capture has no supported non-instanced selector cohort.");
                var contracts = new List<PreviewMonoShaderContract>();
                foreach (var state in states)
                {
                    var contract = ReadPlayerTree(tree, report, state);
                    Require(contract.PassIndex == metadata.PassIndex && contract.Original2021DiagnosticView && contract.HasNonInstancedViewer
                        && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing),
                        "Original-2021 capture requires the exact non-instanced selected player continuation.");
                    contract.Capture = capture; contract.PassIndex = capture.DerivativeOrdinaryPass;
                    contract.PrimaryPassCount = passes.Count - 1;
                    contract.SerializedPassTypes = passes.Skip(1).Select(pass => Number(pass, "m_Type")).ToArray();
                    contract.NativePassLayouts = ReadNativePassLayouts(tree, (sub, pass) => sub != 0 || pass != 0);
                    contract.AuthoredSubshaderPassCounts = subs.Select((sub, index) => Items(sub, "m_Passes").Count - (index == 0 ? 1 : 0)).ToArray();
                    contract.DeferredRequirements = contract.DeferredRequirements.Concat(new[] {
                        "Named capture producer retained through the existing current-camera service. Complete report-bound native names prove its target and texel-size input unobserved in this scheduled graph. Original capture shape, host-global publication and original BIRP pixels remain unqualified."
                    }).ToArray();
                    ReadStoredNullTextureOwners(contract, tree, assets, manager);
                    contracts.Add(contract);
                }
                RecordOriginallyUnexposedCaptureInputs(capture, tree, contracts, assets, manager);
                Require(!capture.StoredUnexposedInputs.Contains(capture.TextureName)
                    && !capture.StoredUnexposedInputs.Contains(capture.TextureName + "_TexelSize"),
                    "A producer-only capture cannot acquire an implicit target consumer.");
                return Tuple.Create(new[] { contracts[0] }, metadata);
            }, original2021Player: true);
        }
    }
}
